
using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using Ocore.desktop.Data;
using Ocore.desktop.Models;

namespace Ocore.desktop.Services
{
    public class SalesReportsService
    {
        private readonly DatabaseManager databaseManager;
        private readonly PermissionService permissionService;

        public SalesReportsService()
        {
            databaseManager = new DatabaseManager();
            databaseManager.InitializeDatabase();

            permissionService = new PermissionService();
        }

        // ملخص المبيعات والتكلفة والأرباح، بنفس قواعد KPI
        public SalesReportSummary GetSummary(
            int userId,
            DateTime fromDate,
            DateTime toDate)
        {
            ValidateReportPermission(userId);
            ValidateDates(fromDate, toDate);

            var result = new SalesReportSummary
            {
                FromDate = fromDate.Date,
                ToDate = toDate.Date
            };

            string connectionString =
                "Data Source=" + databaseManager.GetDatabasePath() +
                ";Version=3;";

            // تهيئة جدول المصروفات قبل قراءة ملخص التقرير.
            ExpenseService.EnsureDatabaseSchema(connectionString);

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                // إجمالي الفواتير المكتملة قبل خصم المرتجعات.
                string salesSql = @"
SELECT
    COUNT(*) AS InvoiceCount,
    COALESCE(SUM(Total), 0) AS TotalSales
FROM SalesInvoices
WHERE Status = 'Completed'
AND CreatedAt >= @FromDate
AND CreatedAt < @ToDate;";

                using (var command = new SQLiteCommand(salesSql, connection))
                {
                    AddDateParameters(command, fromDate, toDate);
                    using (var reader = command.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            result.InvoiceCount = Convert.ToInt32(reader["InvoiceCount"]);
                            result.TotalSales = Convert.ToDouble(reader["TotalSales"]);
                        }
                    }
                }

                // قيمة المرتجعات المكتملة خلال الفترة، بنفس طريقة KPI.
                string returnsSql = @"
SELECT COALESCE(SUM(
    CASE
        WHEN LOWER(COALESCE(sri.TaxStatus, 'Legacy')) = 'calculated'
        THEN COALESCE(sri.TaxableAmount, 0)
           + COALESCE(sri.VatAmount, 0)
           + COALESCE(sri.ScheduleTaxAmount, 0)
        ELSE COALESCE(sri.Total, 0) - COALESCE(sri.DiscountAmount, 0)
    END
), 0)
FROM SalesReturnItems sri
INNER JOIN SalesReturns sr ON sr.Id = sri.ReturnId
WHERE sr.Status = 'Completed'
AND sr.CreatedAt >= @FromDate
AND sr.CreatedAt < @ToDate;";

                using (var command = new SQLiteCommand(returnsSql, connection))
                {
                    AddDateParameters(command, fromDate, toDate);
                    result.TotalReturns = Convert.ToDouble(command.ExecuteScalar());
                }

                // تكلفة الكميات المباعة خلال الفترة.
                string costSql = @"
SELECT COALESCE(SUM(sca.Quantity * sca.UnitCost),0)
FROM SalesInvoiceBatchAllocations a
INNER JOIN SalesInvoiceItems si ON si.Id = a.InvoiceItemId
INNER JOIN SalesInvoices inv ON inv.Id = si.InvoiceId
LEFT JOIN SalesInvoiceCostAllocations sca
    ON sca.InvoiceBatchAllocationId = a.Id
WHERE inv.Status = 'Completed'
AND inv.CreatedAt >= @FromDate
AND inv.CreatedAt < @ToDate;";

                using (var command = new SQLiteCommand(costSql, connection))
                {
                    AddDateParameters(command, fromDate, toDate);
                    result.TotalCost = Convert.ToDouble(command.ExecuteScalar());
                }

                // عكس تكلفة المرتجعات التي أعيدت فعليًا إلى المخزون فقط.
                string returnedCostSql = @"
SELECT COALESCE(SUM(rca.Quantity * rca.UnitCost),0)
FROM SalesReturnBatchAllocations a
INNER JOIN SalesReturnItems sri ON sri.Id = a.ReturnItemId
INNER JOIN SalesReturns sr ON sr.Id = sri.ReturnId
INNER JOIN SalesReturnCostAllocations rca
    ON rca.ReturnBatchAllocationId = a.Id
   AND rca.Restocked = 1
WHERE sr.Status = 'Completed'
AND sr.CreatedAt >= @FromDate
AND sr.CreatedAt < @ToDate
AND a.Restocked = 1;";

                using (var command = new SQLiteCommand(returnedCostSql, connection))
                {
                    AddDateParameters(command, fromDate, toDate);
                    result.TotalCost -= Convert.ToDouble(command.ExecuteScalar());
                }

                // مصروفات الفترة غير الملغاة، بنفس شرط KPI.
                string expensesSql = @"
SELECT COALESCE(SUM(Amount), 0)
FROM ExpenseTransactions
WHERE IsVoided = 0
AND CreatedAt >= @FromDate
AND CreatedAt < @ToDate;";

                using (var command = new SQLiteCommand(expensesSql, connection))
                {
                    AddDateParameters(command, fromDate, toDate);
                    result.TotalExpenses = Convert.ToDouble(command.ExecuteScalar());
                }

                // خسائر عجز الجرد المعتمد خلال الفترة حسب تاريخ إغلاق الجلسة.
                // تجمع قرارات التكلفة الموقعة لكل بند حتى تعكس إعادة المراجعة
                // فروق الاعتماد السابقة بدل تكرارها.
                string inventoryShortageSql = @"
SELECT COALESCE(SUM(
    CASE
        WHEN item_cost.NetVarianceValue < -0.000001
        THEN -item_cost.NetVarianceValue
        ELSE 0
    END
), 0)
FROM
(
    SELECT
        i.Id AS CountItemId,
        SUM(d.DifferenceQuantity * d.UnitCost) AS NetVarianceValue
    FROM InventoryCountItems i
    INNER JOIN InventoryCountSessions s
        ON s.Id = i.SessionId
    INNER JOIN InventoryCountItemCostDecisions d
        ON d.CountItemId = i.Id
       AND d.SessionId = i.SessionId
    WHERE i.ItemStatus = 'Approved'
      AND s.Status = 'Closed'
      AND s.ClosedAt >= @FromDate
      AND s.ClosedAt < @ToDate
    GROUP BY i.Id
) item_cost;";

                using (var command = new SQLiteCommand(inventoryShortageSql, connection))
                {
                    AddDateParameters(command, fromDate, toDate);
                    result.TotalInventoryShortageLoss =
                        Convert.ToDouble(command.ExecuteScalar());
                }

                // التحقق من اكتمال تقييم تكلفة العجز في جلسات الجرد المغلقة.
                string inventoryShortageCompletenessSql = @"
SELECT COUNT(*)
FROM InventoryCountItems i
INNER JOIN InventoryCountSessions s
    ON s.Id = i.SessionId
WHERE i.ItemStatus = 'Approved'
  AND s.Status = 'Closed'
  AND s.ClosedAt >= @FromDate
  AND s.ClosedAt < @ToDate
  AND i.NetVarianceQuantity < -0.000001
  AND
  (
      NOT EXISTS
      (
          SELECT 1
          FROM InventoryCountItemCostDecisions d
          WHERE d.CountItemId = i.Id
            AND d.SessionId = i.SessionId
      )
      OR ABS(
          i.NetVarianceQuantity - COALESCE(
              (
                  SELECT SUM(d.DifferenceQuantity)
                  FROM InventoryCountItemCostDecisions d
                  WHERE d.CountItemId = i.Id
                    AND d.SessionId = i.SessionId
              ), 0
          )
      ) > 0.000001
      OR EXISTS
      (
          SELECT 1
          FROM InventoryCountItemCostDecisions d
          WHERE d.CountItemId = i.Id
            AND d.SessionId = i.SessionId
            AND (d.UnitCost <= 0 OR d.SourceBatchId IS NULL)
      )
  );";

                int incompleteInventoryShortages;
                using (var command = new SQLiteCommand(
                    inventoryShortageCompletenessSql, connection))
                {
                    AddDateParameters(command, fromDate, toDate);
                    incompleteInventoryShortages =
                        Convert.ToInt32(command.ExecuteScalar());
                }

                // التحقق من اكتمال تخصيص تكلفة جميع الأصناف المباعة.
                string salesCompletenessSql = @"
SELECT COUNT(*)
FROM SalesInvoiceItems si
INNER JOIN SalesInvoices inv ON inv.Id = si.InvoiceId
LEFT JOIN InventoryProductTracking ipt ON ipt.ProductId=si.ProductId
WHERE inv.Status = 'Completed'
AND inv.CreatedAt >= @FromDate
AND inv.CreatedAt < @ToDate
AND (
    si.PackageQuantity <= 0
    OR ipt.ProductId IS NULL
    OR ABS(
        si.PackageQuantity - COALESCE((
            SELECT SUM(a.Quantity)
            FROM SalesInvoiceBatchAllocations a
            WHERE a.InvoiceItemId=si.Id
        ),0)
    ) > 0.000001
    OR EXISTS (SELECT 1 FROM SalesInvoiceBatchAllocations a
        WHERE a.InvoiceItemId=si.Id
          AND ABS(a.Quantity-COALESCE((SELECT SUM(sca.Quantity) FROM SalesInvoiceCostAllocations sca WHERE sca.InvoiceBatchAllocationId=a.Id),0))>0.000001)
    OR EXISTS (SELECT 1 FROM SalesInvoiceBatchAllocations a
        INNER JOIN SalesInvoiceCostAllocations sca ON sca.InvoiceBatchAllocationId=a.Id
        LEFT JOIN InventoryCostLayers scl ON scl.Id=sca.CostLayerId
        WHERE a.InvoiceItemId=si.Id
          AND (scl.Id IS NULL OR scl.ProductId<>si.ProductId OR scl.BatchId<>a.BatchId
               OR ABS(scl.UnitCost-sca.UnitCost)>0.00000001))
);";

                int incompleteSales;
                using (var command = new SQLiteCommand(salesCompletenessSql, connection))
                {
                    AddDateParameters(command, fromDate, toDate);
                    incompleteSales = Convert.ToInt32(command.ExecuteScalar());
                }

                // التحقق من اكتمال تخصيص كل مرتجع في الفترة.
                string returnsCompletenessSql = @"
SELECT COUNT(*)
FROM SalesReturnItems sri
INNER JOIN SalesReturns sr ON sr.Id = sri.ReturnId
INNER JOIN SalesInvoiceItems si ON si.Id=sri.InvoiceItemId
LEFT JOIN InventoryProductTracking ipt ON ipt.ProductId=si.ProductId
WHERE sr.Status = 'Completed'
AND sr.CreatedAt >= @FromDate
AND sr.CreatedAt < @ToDate
AND (
    sri.PackageQuantity <= 0
    OR ipt.ProductId IS NULL
    OR ABS(
        sri.PackageQuantity - COALESCE((
            SELECT SUM(a.Quantity)
            FROM SalesReturnBatchAllocations a
            WHERE a.ReturnItemId=sri.Id
        ),0)
    ) > 0.000001
    OR EXISTS (SELECT 1 FROM SalesReturnBatchAllocations rba
        WHERE rba.ReturnItemId=sri.Id
          AND ABS(rba.Quantity-COALESCE((SELECT SUM(rca.Quantity) FROM SalesReturnCostAllocations rca WHERE rca.ReturnBatchAllocationId=rba.Id),0))>0.000001)
    OR EXISTS (
        SELECT 1 FROM SalesReturnBatchAllocations rba
        INNER JOIN SalesReturnCostAllocations rca ON rca.ReturnBatchAllocationId=rba.Id
        LEFT JOIN InventoryCostLayers scl ON scl.Id=rca.CostLayerId
        LEFT JOIN SalesInvoiceCostAllocations sca ON sca.Id=rca.SourceSalesCostAllocationId
        LEFT JOIN SalesInvoiceBatchAllocations sba ON sba.Id=sca.InvoiceBatchAllocationId
        WHERE rba.ReturnItemId=sri.Id
          AND (rca.Restocked<>rba.Restocked OR scl.Id IS NULL
               OR scl.ProductId<>si.ProductId OR scl.BatchId<>rba.BatchId
               OR sca.Id IS NULL OR sba.Id IS NULL
               OR sba.InvoiceItemId<>sri.InvoiceItemId OR sba.BatchId<>rba.BatchId
               OR sca.CostLayerId<>rca.CostLayerId
               OR ABS(scl.UnitCost-rca.UnitCost)>0.00000001
                           OR ABS(sca.UnitCost-rca.UnitCost)>0.00000001)
    ));
";

                int incompleteReturns;
                using (var command = new SQLiteCommand(returnsCompletenessSql, connection))
                {
                    AddDateParameters(command, fromDate, toDate);
                    incompleteReturns = Convert.ToInt32(command.ExecuteScalar());
                }

                result.IsCostComplete = incompleteSales == 0 && incompleteReturns == 0;
                result.IsInventoryShortageCostComplete =
                    incompleteInventoryShortages == 0;
            }

            // إجمالي المبيعات الصافي بعد المرتجعات، ثم الربح بعد التكلفة والمصروفات.
            result.TotalSales -= result.TotalReturns;
            result.NetProfit =
                result.IsCostComplete &&
                result.IsInventoryShortageCostComplete
                ? Math.Round(
                    result.TotalSales -
                    result.TotalCost -
                    result.TotalExpenses -
                    result.TotalInventoryShortageLoss,
                    2,
                    MidpointRounding.AwayFromZero)
                : 0;

            return result;
        }

        // تقرير الأصناف التي بيعت أو أُرجعت خلال الفترة.
        // الكميات موحدة على PackageQuantity.
        // المرتجعات تُحسب بتاريخ إتمامها داخل الفترة، حتى لو كانت الفاتورة الأصلية أقدم.
        public List<TopSellingProduct> GetTopSellingProducts(
            int userId,
            DateTime fromDate,
            DateTime toDate)
        {
            ValidateReportPermission(userId);
            ValidateDates(fromDate, toDate);

            var result = new List<TopSellingProduct>();

            string sql = @"
WITH SalesLines AS
(
    SELECT
        si.Id AS InvoiceItemId,
        si.ProductId,
        si.InvoiceId,
        si.ItemName,
        COALESCE(si.PackageQuantity, 0) AS PackageQuantity,

        CASE
            WHEN LOWER(COALESCE(si.TaxStatus, 'Legacy')) = 'calculated'
            THEN
                COALESCE(si.TaxableAmount, 0)
                + COALESCE(si.VatAmount, 0)
                + COALESCE(si.ScheduleTaxAmount, 0)
            ELSE
                COALESCE(si.Total, 0)
                - COALESCE(si.DiscountAmount, 0)
        END AS NetLineValue

    FROM SalesInvoiceItems si
    INNER JOIN SalesInvoices inv
        ON inv.Id = si.InvoiceId

    WHERE inv.Status = 'Completed'
      AND inv.CreatedAt >= @FromDate
      AND inv.CreatedAt < @ToDate
),

SalesByProduct AS
(
    SELECT
        ProductId,
        MAX(ItemName) AS HistoricalProductName,
        SUM(PackageQuantity) AS TotalQuantity,
        SUM(NetLineValue) AS TotalSales,
        COUNT(DISTINCT InvoiceId) AS InvoiceCount
    FROM SalesLines
    GROUP BY ProductId
),

ReturnsByProduct AS
(
    SELECT
        sri.ProductId,
        MAX(COALESCE(sri.ItemName, '')) AS HistoricalProductName,
        SUM(COALESCE(sri.PackageQuantity, 0)) AS ReturnedQuantity,

        SUM(
            CASE
                WHEN LOWER(COALESCE(sri.TaxStatus, 'Legacy')) = 'calculated'
                THEN
                    COALESCE(sri.TaxableAmount, 0)
                    + COALESCE(sri.VatAmount, 0)
                    + COALESCE(sri.ScheduleTaxAmount, 0)
                ELSE
                    COALESCE(sri.Total, 0)
                    - COALESCE(sri.DiscountAmount, 0)
            END
        ) AS ReturnedSales

    FROM SalesReturnItems sri
    INNER JOIN SalesReturns sr
        ON sr.Id = sri.ReturnId

    WHERE sr.Status = 'Completed'
      AND sr.CreatedAt >= @FromDate
      AND sr.CreatedAt < @ToDate

    GROUP BY sri.ProductId
),

ProductActivity AS
(
    SELECT ProductId FROM SalesByProduct
    UNION
    SELECT ProductId FROM ReturnsByProduct
),

StockByProduct AS
(
    SELECT
        p.Id AS ProductId,

        COALESCE(
            SUM(
                CASE
                    WHEN b.Quantity > 0
                     AND (
                        COALESCE(b.ExpiryDate, '') = ''
                        OR b.ExpiryDate >= @Today
                     )
                    THEN b.Quantity
                    ELSE 0
                END
            ),
            0
        ) AS CurrentStock,

        COALESCE(
            SUM(
                CASE
                    WHEN b.Quantity > 0
                     AND COALESCE(b.ExpiryDate, '') <> ''
                     AND b.ExpiryDate < @Today
                    THEN b.Quantity
                    ELSE 0
                END
            ),
            0
        ) AS ExpiredQuantity

    FROM Products p
    LEFT JOIN Batches b
        ON b.ProductId = p.Id

    GROUP BY p.Id
)

SELECT
    activity.ProductId,

    COALESCE(
        NULLIF(p.Name, ''),
        s.HistoricalProductName,
        r.HistoricalProductName,
        ''
    ) AS ProductName,

    COALESCE(s.TotalQuantity, 0) AS TotalQuantity,

    COALESCE(r.ReturnedQuantity, 0) AS ReturnedQuantity,

    (
        COALESCE(s.TotalQuantity, 0)
        - COALESCE(r.ReturnedQuantity, 0)
    ) AS NetQuantity,

    COALESCE(s.TotalSales, 0) AS TotalSales,

    COALESCE(r.ReturnedSales, 0) AS ReturnedSales,

    (
        COALESCE(s.TotalSales, 0)
        - COALESCE(r.ReturnedSales, 0)
    ) AS NetSales,

    COALESCE(s.InvoiceCount, 0) AS InvoiceCount,

    COALESCE(st.CurrentStock, 0) AS CurrentStock,

    COALESCE(st.ExpiredQuantity, 0) AS ExpiredQuantity

FROM ProductActivity activity

LEFT JOIN SalesByProduct s
    ON s.ProductId = activity.ProductId

LEFT JOIN ReturnsByProduct r
    ON r.ProductId = activity.ProductId

LEFT JOIN Products p
    ON p.Id = activity.ProductId

LEFT JOIN StockByProduct st
    ON st.ProductId = activity.ProductId

ORDER BY
    NetQuantity DESC,
    TotalQuantity DESC,
    ProductName COLLATE NOCASE;";

            string connectionString =
                "Data Source=" + databaseManager.GetDatabasePath() +
                ";Version=3;";

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                using (var command = new SQLiteCommand(sql, connection))
                {
                    AddDateParameters(command, fromDate, toDate);

                    command.Parameters.AddWithValue(
                        "@Today",
                        DateTime.Today.ToString(
                            "yyyy-MM-dd",
                            CultureInfo.InvariantCulture));

                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            result.Add(new TopSellingProduct
                            {
                                ProductId =
                                    Convert.ToInt32(reader["ProductId"]),

                                ProductName =
                                    Convert.ToString(reader["ProductName"]),

                                TotalQuantity =
                                    Convert.ToDouble(reader["TotalQuantity"]),

                                ReturnedQuantity =
                                    Convert.ToDouble(reader["ReturnedQuantity"]),

                                NetQuantity =
                                    Convert.ToDouble(reader["NetQuantity"]),

                                TotalSales =
                                    Convert.ToDouble(reader["TotalSales"]),

                                ReturnedSales =
                                    Convert.ToDouble(reader["ReturnedSales"]),

                                NetSales =
                                    Convert.ToDouble(reader["NetSales"]),

                                InvoiceCount =
                                    Convert.ToInt32(reader["InvoiceCount"]),

                                CurrentStock =
                                    Convert.ToDouble(reader["CurrentStock"]),

                                ExpiredQuantity =
                                    Convert.ToDouble(reader["ExpiredQuantity"])
                            });
                        }
                    }
                }
            }

            return result;
        }


        // البحث عن الأصناف لاختيار صنف التقرير بالاسم أو الكود أو الباركود.
        public List<ProductSalesReportLookup> SearchProductsForSalesReport(
            int userId,
            string searchText)
        {
            ValidateReportPermission(userId);

            var result = new List<ProductSalesReportLookup>();
            string pattern = "%" + (searchText ?? string.Empty).Trim() + "%";
            const string sql = @"
SELECT
    p.Id,
    p.ProductCode,
    p.Name,
    p.UnitName,
    p.SmallUnitName,
    p.UnitsPerPackage,
    COALESCE((
        SELECT GROUP_CONCAT(pb.Barcode, ' / ')
        FROM ProductBarcodes pb
        WHERE pb.ProductId = p.Id
    ), '') AS Barcodes
FROM Products p
WHERE
    @Search = '%%'
    OR p.Name LIKE @Search
    OR p.ProductCode LIKE @Search
    OR EXISTS (
        SELECT 1 FROM ProductBarcodes pb
        WHERE pb.ProductId = p.Id
          AND pb.Barcode LIKE @Search
    )
ORDER BY p.Name COLLATE NOCASE
LIMIT 100;";

            string connectionString =
                "Data Source=" + databaseManager.GetDatabasePath() +
                ";Version=3;";

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();
                using (var command = new SQLiteCommand(sql, connection))
                {
                    command.Parameters.AddWithValue("@Search", pattern);
                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            result.Add(new ProductSalesReportLookup
                            {
                                ProductId = Convert.ToInt32(reader["Id"]),
                                ProductCode = Convert.ToString(reader["ProductCode"]),
                                ProductName = Convert.ToString(reader["Name"]),
                                UnitName = Convert.ToString(reader["UnitName"]),
                                SmallUnitName = Convert.ToString(reader["SmallUnitName"]),
                                UnitsPerPackage = Math.Max(1, Convert.ToInt32(reader["UnitsPerPackage"])),
                                Barcodes = Convert.ToString(reader["Barcodes"])
                            });
                        }
                    }
                }
            }

            return result;
        }

        // تقرير حركة صنف واحد. التكلفة مأخوذة من تخصيصات FIFO الفعلية،
        // وتُعكس تكلفة المرتجع فقط إذا أعيدت كميته إلى المخزون.
        public ProductSalesReport GetProductSalesReport(
            int userId,
            DateTime fromDate,
            DateTime toDate,
            int productId)
        {
            ValidateReportPermission(userId);
            ValidateDates(fromDate, toDate);
            if (productId <= 0)
                throw new ArgumentOutOfRangeException("productId");

            var result = new ProductSalesReport
            {
                ProductId = productId,
                FromDate = fromDate.Date,
                ToDate = toDate.Date
            };

            string connectionString =
                "Data Source=" + databaseManager.GetDatabasePath() +
                ";Version=3;";

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                const string productSql = @"
SELECT Id, ProductCode, Name, UnitName, SmallUnitName, UnitsPerPackage
FROM Products
WHERE Id = @ProductId
LIMIT 1;";

                using (var command = new SQLiteCommand(productSql, connection))
                {
                    command.Parameters.AddWithValue("@ProductId", productId);
                    using (var reader = command.ExecuteReader())
                    {
                        if (!reader.Read())
                            throw new ArgumentException("الصنف المحدد غير موجود.");

                        result.ProductCode = Convert.ToString(reader["ProductCode"]);
                        result.ProductName = Convert.ToString(reader["Name"]);
                        result.UnitName = Convert.ToString(reader["UnitName"]);
                        result.SmallUnitName = Convert.ToString(reader["SmallUnitName"]);
                        result.UnitsPerPackage = Math.Max(1, Convert.ToInt32(reader["UnitsPerPackage"]));
                    }
                }

                const string activitySql = @"
WITH Sales AS
(
    SELECT
        si.Id,
        si.InvoiceId,
        COALESCE(si.PackageQuantity, 0) AS PackageQuantity,
        COALESCE(si.Quantity, 0) AS EnteredQuantity,
        COALESCE(si.UnitName, '') AS UnitName,
        CASE
            WHEN LOWER(COALESCE(si.TaxStatus, 'Legacy')) = 'calculated'
            THEN COALESCE(si.TaxableAmount, 0)
               + COALESCE(si.VatAmount, 0)
               + COALESCE(si.ScheduleTaxAmount, 0)
            ELSE COALESCE(si.Total, 0) - COALESCE(si.DiscountAmount, 0)
        END AS NetValue
    FROM SalesInvoiceItems si
    INNER JOIN SalesInvoices inv ON inv.Id = si.InvoiceId
    WHERE si.ProductId = @ProductId
      AND inv.Status = 'Completed'
      AND inv.CreatedAt >= @FromDate
      AND inv.CreatedAt < @ToDate
),
Returns AS
(
    SELECT
        sri.Id,
        COALESCE(sri.PackageQuantity, 0) AS PackageQuantity,
        COALESCE(sri.ReturnUnitQuantity, 0) AS EnteredQuantity,
        COALESCE(sri.ReturnUnitName, '') AS UnitName,
        CASE
            WHEN LOWER(COALESCE(sri.TaxStatus, 'Legacy')) = 'calculated'
            THEN COALESCE(sri.TaxableAmount, 0)
               + COALESCE(sri.VatAmount, 0)
               + COALESCE(sri.ScheduleTaxAmount, 0)
            ELSE COALESCE(sri.Total, 0) - COALESCE(sri.DiscountAmount, 0)
        END AS NetValue
    FROM SalesReturnItems sri
    INNER JOIN SalesReturns sr ON sr.Id = sri.ReturnId
    WHERE sri.ProductId = @ProductId
      AND sr.Status = 'Completed'
      AND sr.CreatedAt >= @FromDate
      AND sr.CreatedAt < @ToDate
)
SELECT
    (SELECT COALESCE(SUM(PackageQuantity), 0) FROM Sales) AS SoldPackageQuantity,
    (SELECT COALESCE(SUM(CASE WHEN UnitName = @UnitName THEN EnteredQuantity ELSE 0 END), 0) FROM Sales) AS SoldPQuantity,
    (SELECT COALESCE(SUM(CASE WHEN UnitName = @SmallUnitName THEN EnteredQuantity ELSE 0 END), 0) FROM Sales) AS SoldUQuantity,
    (SELECT COALESCE(SUM(NetValue), 0) FROM Sales) AS SalesAmount,
    (SELECT COUNT(DISTINCT InvoiceId) FROM Sales) AS InvoiceCount,
    (SELECT COALESCE(SUM(PackageQuantity), 0) FROM Returns) AS ReturnedPackageQuantity,
    (SELECT COALESCE(SUM(CASE WHEN UnitName = @UnitName THEN EnteredQuantity ELSE 0 END), 0) FROM Returns) AS ReturnedPQuantity,
    (SELECT COALESCE(SUM(CASE WHEN UnitName = @SmallUnitName THEN EnteredQuantity ELSE 0 END), 0) FROM Returns) AS ReturnedUQuantity,
    (SELECT COALESCE(SUM(NetValue), 0) FROM Returns) AS ReturnsAmount;";

                using (var command = new SQLiteCommand(activitySql, connection))
                {
                    AddDateParameters(command, fromDate, toDate);
                    command.Parameters.AddWithValue("@ProductId", productId);
                    command.Parameters.AddWithValue("@UnitName", result.UnitName ?? string.Empty);
                    command.Parameters.AddWithValue("@SmallUnitName", result.SmallUnitName ?? string.Empty);

                    using (var reader = command.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            result.SoldPackageQuantity = Convert.ToDouble(reader["SoldPackageQuantity"]);
                            result.SoldPQuantity = Convert.ToDouble(reader["SoldPQuantity"]);
                            result.SoldUQuantity = Convert.ToDouble(reader["SoldUQuantity"]);
                            result.SalesAmount = Convert.ToDouble(reader["SalesAmount"]);
                            result.InvoiceCount = Convert.ToInt32(reader["InvoiceCount"]);
                            result.ReturnedPackageQuantity = Convert.ToDouble(reader["ReturnedPackageQuantity"]);
                            result.ReturnedPQuantity = Convert.ToDouble(reader["ReturnedPQuantity"]);
                            result.ReturnedUQuantity = Convert.ToDouble(reader["ReturnedUQuantity"]);
                            result.ReturnsAmount = Convert.ToDouble(reader["ReturnsAmount"]);
                        }
                    }
                }

                const string costSql = @"
SELECT
    COALESCE((
        SELECT SUM(sca.Quantity * sca.UnitCost)
        FROM SalesInvoiceBatchAllocations a
        INNER JOIN SalesInvoiceItems si ON si.Id = a.InvoiceItemId
        INNER JOIN SalesInvoices inv ON inv.Id = si.InvoiceId
        INNER JOIN SalesInvoiceCostAllocations sca
            ON sca.InvoiceBatchAllocationId = a.Id
        WHERE si.ProductId = @ProductId
          AND inv.Status = 'Completed'
          AND inv.CreatedAt >= @FromDate
          AND inv.CreatedAt < @ToDate
    ), 0) AS SoldCost,
    COALESCE((
        SELECT SUM(rca.Quantity * rca.UnitCost)
        FROM SalesReturnBatchAllocations a
        INNER JOIN SalesReturnItems sri ON sri.Id = a.ReturnItemId
        INNER JOIN SalesReturns sr ON sr.Id = sri.ReturnId
        INNER JOIN SalesReturnCostAllocations rca
            ON rca.ReturnBatchAllocationId = a.Id
           AND rca.Restocked = 1
        WHERE sri.ProductId = @ProductId
          AND sr.Status = 'Completed'
          AND sr.CreatedAt >= @FromDate
          AND sr.CreatedAt < @ToDate
          AND a.Restocked = 1
    ), 0) AS RestockedReturnCost;";

                using (var command = new SQLiteCommand(costSql, connection))
                {
                    AddDateParameters(command, fromDate, toDate);
                    command.Parameters.AddWithValue("@ProductId", productId);
                    using (var reader = command.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            result.SoldCost = Convert.ToDouble(reader["SoldCost"]);
                            result.RestockedReturnCost = Convert.ToDouble(reader["RestockedReturnCost"]);
                        }
                    }
                }

                const string completenessSql = @"
SELECT
    (
        SELECT COUNT(*)
        FROM SalesInvoiceItems si
        INNER JOIN SalesInvoices inv ON inv.Id = si.InvoiceId
        LEFT JOIN InventoryProductTracking ipt ON ipt.ProductId = si.ProductId
        WHERE si.ProductId = @ProductId
          AND inv.Status = 'Completed'
          AND inv.CreatedAt >= @FromDate
          AND inv.CreatedAt < @ToDate
          AND (
              si.PackageQuantity <= 0
              OR ipt.ProductId IS NULL
              OR ABS(si.PackageQuantity - COALESCE((
                  SELECT SUM(a.Quantity)
                  FROM SalesInvoiceBatchAllocations a
                  WHERE a.InvoiceItemId = si.Id
              ), 0)) > 0.000001
              OR EXISTS (
                  SELECT 1
                  FROM SalesInvoiceBatchAllocations a
                  WHERE a.InvoiceItemId = si.Id
                    AND ABS(a.Quantity - COALESCE((
                        SELECT SUM(sca.Quantity)
                        FROM SalesInvoiceCostAllocations sca
                        WHERE sca.InvoiceBatchAllocationId = a.Id
                    ), 0)) > 0.000001
              )
          )
    )
    +
    (
        SELECT COUNT(*)
        FROM SalesReturnItems sri
        INNER JOIN SalesReturns sr ON sr.Id = sri.ReturnId
        LEFT JOIN InventoryProductTracking ipt ON ipt.ProductId = sri.ProductId
        WHERE sri.ProductId = @ProductId
          AND sr.Status = 'Completed'
          AND sr.CreatedAt >= @FromDate
          AND sr.CreatedAt < @ToDate
          AND (
              sri.PackageQuantity <= 0
              OR ipt.ProductId IS NULL
              OR ABS(sri.PackageQuantity - COALESCE((
                  SELECT SUM(a.Quantity)
                  FROM SalesReturnBatchAllocations a
                  WHERE a.ReturnItemId = sri.Id
              ), 0)) > 0.000001
              OR EXISTS (
                  SELECT 1
                  FROM SalesReturnBatchAllocations a
                  WHERE a.ReturnItemId = sri.Id
                    AND ABS(a.Quantity - COALESCE((
                        SELECT SUM(rca.Quantity)
                        FROM SalesReturnCostAllocations rca
                        WHERE rca.ReturnBatchAllocationId = a.Id
                    ), 0)) > 0.000001
              )
          )
    );";

                using (var command = new SQLiteCommand(completenessSql, connection))
                {
                    AddDateParameters(command, fromDate, toDate);
                    command.Parameters.AddWithValue("@ProductId", productId);
                    result.IncompleteCostRows = Convert.ToInt32(command.ExecuteScalar());
                }

                // مقارنة نفس عدد الأيام السابقة مباشرةً.
                DateTime periodDaysStart = fromDate.Date.AddDays(-(toDate.Date - fromDate.Date).TotalDays + -1);
                DateTime periodDaysEnd = fromDate.Date.AddDays(-1);
                const string comparisonSql = @"
SELECT
    COALESCE((
        SELECT SUM(CASE
            WHEN LOWER(COALESCE(si.TaxStatus, 'Legacy')) = 'calculated'
            THEN COALESCE(si.TaxableAmount, 0) + COALESCE(si.VatAmount, 0) + COALESCE(si.ScheduleTaxAmount, 0)
            ELSE COALESCE(si.Total, 0) - COALESCE(si.DiscountAmount, 0)
        END)
        FROM SalesInvoiceItems si
        INNER JOIN SalesInvoices inv ON inv.Id = si.InvoiceId
        WHERE si.ProductId = @ProductId AND inv.Status = 'Completed'
          AND inv.CreatedAt >= @PreviousFrom AND inv.CreatedAt < @PreviousTo
    ), 0)
    -
    COALESCE((
        SELECT SUM(CASE
            WHEN LOWER(COALESCE(sri.TaxStatus, 'Legacy')) = 'calculated'
            THEN COALESCE(sri.TaxableAmount, 0) + COALESCE(sri.VatAmount, 0) + COALESCE(sri.ScheduleTaxAmount, 0)
            ELSE COALESCE(sri.Total, 0) - COALESCE(sri.DiscountAmount, 0)
        END)
        FROM SalesReturnItems sri
        INNER JOIN SalesReturns sr ON sr.Id = sri.ReturnId
        WHERE sri.ProductId = @ProductId AND sr.Status = 'Completed'
          AND sr.CreatedAt >= @PreviousFrom AND sr.CreatedAt < @PreviousTo
    ), 0) AS PreviousNetSales;";

                using (var command = new SQLiteCommand(comparisonSql, connection))
                {
                    command.Parameters.AddWithValue("@ProductId", productId);
                    command.Parameters.AddWithValue("@PreviousFrom", periodDaysStart.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                    command.Parameters.AddWithValue("@PreviousTo", periodDaysEnd.AddDays(1).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                    result.PreviousNetSales = Convert.ToDouble(command.ExecuteScalar());
                }
            }

            result.NetPackageQuantity = result.SoldPackageQuantity - result.ReturnedPackageQuantity;
            result.NetPQuantity = result.SoldPQuantity - result.ReturnedPQuantity;
            result.NetUQuantity = result.SoldUQuantity - result.ReturnedUQuantity;
            result.NetSales = result.SalesAmount - result.ReturnsAmount;
            result.NetCost = result.SoldCost - result.RestockedReturnCost;
            result.IsCostComplete = result.IncompleteCostRows == 0;
            result.GrossProfit = result.IsCostComplete
                ? Math.Round(result.NetSales - result.NetCost, 2, MidpointRounding.AwayFromZero)
                : 0;
            result.SalesChangePercentage = Math.Abs(result.PreviousNetSales) > 0.000001
                ? Math.Round(((result.NetSales - result.PreviousNetSales) / Math.Abs(result.PreviousNetSales)) * 100.0, 2, MidpointRounding.AwayFromZero)
                : (result.NetSales > 0 ? 100.0 : 0.0);

            return result;
        }

        public class ProductSalesReportLookup
        {
            public int ProductId { get; set; }
            public string ProductCode { get; set; }
            public string ProductName { get; set; }
            public string UnitName { get; set; }
            public string SmallUnitName { get; set; }
            public int UnitsPerPackage { get; set; }
            public string Barcodes { get; set; }
            public string DisplayName
            {
                get
                {
                    return string.IsNullOrWhiteSpace(ProductCode)
                        ? ProductName
                        : ProductName + " (" + ProductCode + ")";
                }
            }
        }

        public class ProductSalesReport
        {
            public int ProductId { get; set; }
            public string ProductCode { get; set; }
            public string ProductName { get; set; }
            public string UnitName { get; set; }
            public string SmallUnitName { get; set; }
            public int UnitsPerPackage { get; set; }
            public DateTime FromDate { get; set; }
            public DateTime ToDate { get; set; }
            public double SoldPackageQuantity { get; set; }
            public double SoldPQuantity { get; set; }
            public double SoldUQuantity { get; set; }
            public double ReturnedPackageQuantity { get; set; }
            public double ReturnedPQuantity { get; set; }
            public double ReturnedUQuantity { get; set; }
            public double NetPackageQuantity { get; set; }
            public double NetPQuantity { get; set; }
            public double NetUQuantity { get; set; }
            public double SalesAmount { get; set; }
            public double ReturnsAmount { get; set; }
            public double NetSales { get; set; }
            public int InvoiceCount { get; set; }
            public double SoldCost { get; set; }
            public double RestockedReturnCost { get; set; }
            public double NetCost { get; set; }
            public double GrossProfit { get; set; }
            public double PreviousNetSales { get; set; }
            public double SalesChangePercentage { get; set; }
            public int IncompleteCostRows { get; set; }
            public bool IsCostComplete { get; set; }
        }

        // التصنيفات النشطة بنفس مصدر صفحة إضافة صنف.
        public List<KeyValuePair<int, string>> GetCategoriesForSalesReport(
            int userId)
        {
            ValidateReportPermission(userId);

            var result = new List<KeyValuePair<int, string>>();
            string connectionString =
                "Data Source=" + databaseManager.GetDatabasePath() +
                ";Version=3;";

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                const string sql = @"
SELECT Id, Name
FROM Categories
WHERE IsActive = 1
ORDER BY Name;";

                using (var command = new SQLiteCommand(sql, connection))
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        result.Add(new KeyValuePair<int, string>(
                            Convert.ToInt32(reader["Id"]),
                            Convert.ToString(reader["Name"])));
                    }
                }
            }

            return result;
        }

        // مبيعات التصنيف المختار. المرتجعات تُحسب بتاريخ إتمامها
        // وتُنسب إلى تصنيف بند الفاتورة الأصلي المحفوظ وقت البيع.
        public List<CategorySalesReportRow> GetCategorySalesReport(
            int userId,
            DateTime fromDate,
            DateTime toDate,
            int categoryId)
        {
            ValidateReportPermission(userId);
            ValidateDates(fromDate, toDate);

            if (categoryId <= 0)
                throw new ArgumentOutOfRangeException("categoryId");

            var result = new List<CategorySalesReportRow>();

            const string sql = @"
WITH SalesByProduct AS
(
    SELECT
        si.ProductId,
        MAX(si.ItemName) AS HistoricalProductName,
        SUM(COALESCE(si.PackageQuantity, 0)) AS SoldQuantity,
        SUM(
            CASE
                WHEN LOWER(COALESCE(si.TaxStatus, 'Legacy')) = 'calculated'
                THEN COALESCE(si.TaxableAmount, 0)
                   + COALESCE(si.VatAmount, 0)
                   + COALESCE(si.ScheduleTaxAmount, 0)
                ELSE COALESCE(si.Total, 0) - COALESCE(si.DiscountAmount, 0)
            END
        ) AS SalesAmount,
        COUNT(DISTINCT si.InvoiceId) AS InvoiceCount
    FROM SalesInvoiceItems si
    INNER JOIN SalesInvoices inv ON inv.Id = si.InvoiceId
    WHERE si.CategoryId = @CategoryId
      AND inv.Status = 'Completed'
      AND inv.CreatedAt >= @FromDate
      AND inv.CreatedAt < @ToDate
    GROUP BY si.ProductId
),
ReturnsByProduct AS
(
    SELECT
        sri.ProductId,
        MAX(COALESCE(sri.ItemName, '')) AS HistoricalProductName,
        SUM(COALESCE(sri.PackageQuantity, 0)) AS ReturnedQuantity,
        SUM(
            CASE
                WHEN LOWER(COALESCE(sri.TaxStatus, 'Legacy')) = 'calculated'
                THEN COALESCE(sri.TaxableAmount, 0)
                   + COALESCE(sri.VatAmount, 0)
                   + COALESCE(sri.ScheduleTaxAmount, 0)
                ELSE COALESCE(sri.Total, 0) - COALESCE(sri.DiscountAmount, 0)
            END
        ) AS ReturnsAmount
    FROM SalesReturnItems sri
    INNER JOIN SalesReturns sr ON sr.Id = sri.ReturnId
    INNER JOIN SalesInvoiceItems originalItem
        ON originalItem.Id = sri.InvoiceItemId
    WHERE originalItem.CategoryId = @CategoryId
      AND sr.Status = 'Completed'
      AND sr.CreatedAt >= @FromDate
      AND sr.CreatedAt < @ToDate
    GROUP BY sri.ProductId
),
ProductActivity AS
(
    SELECT ProductId FROM SalesByProduct
    UNION
    SELECT ProductId FROM ReturnsByProduct
)
SELECT
    activity.ProductId,
    COALESCE(NULLIF(p.Name, ''),
             s.HistoricalProductName,
             r.HistoricalProductName,
             '') AS ProductName,
    COALESCE(s.SoldQuantity, 0) AS SoldQuantity,
    COALESCE(s.SalesAmount, 0) AS SalesAmount,
    COALESCE(r.ReturnedQuantity, 0) AS ReturnedQuantity,
    COALESCE(r.ReturnsAmount, 0) AS ReturnsAmount,
    COALESCE(s.SoldQuantity, 0) - COALESCE(r.ReturnedQuantity, 0)
        AS NetQuantity,
    COALESCE(s.SalesAmount, 0) - COALESCE(r.ReturnsAmount, 0)
        AS NetSales,
    COALESCE(s.InvoiceCount, 0) AS InvoiceCount
FROM ProductActivity activity
LEFT JOIN SalesByProduct s ON s.ProductId = activity.ProductId
LEFT JOIN ReturnsByProduct r ON r.ProductId = activity.ProductId
LEFT JOIN Products p ON p.Id = activity.ProductId
ORDER BY NetSales DESC, ProductName COLLATE NOCASE;";

            string connectionString =
                "Data Source=" + databaseManager.GetDatabasePath() +
                ";Version=3;";

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                using (var command = new SQLiteCommand(sql, connection))
                {
                    AddDateParameters(command, fromDate, toDate);
                    command.Parameters.AddWithValue("@CategoryId", categoryId);

                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            result.Add(new CategorySalesReportRow
                            {
                                ProductId = Convert.ToInt32(reader["ProductId"]),
                                ProductName = Convert.ToString(reader["ProductName"]),
                                SoldQuantity = Convert.ToDouble(reader["SoldQuantity"]),
                                SalesAmount = Convert.ToDouble(reader["SalesAmount"]),
                                ReturnedQuantity = Convert.ToDouble(reader["ReturnedQuantity"]),
                                ReturnsAmount = Convert.ToDouble(reader["ReturnsAmount"]),
                                NetQuantity = Convert.ToDouble(reader["NetQuantity"]),
                                NetSales = Convert.ToDouble(reader["NetSales"]),
                                InvoiceCount = Convert.ToInt32(reader["InvoiceCount"])
                            });
                        }
                    }
                }
            }

            return result;
        }

        // ملخص مساهمة التصنيف المختار مقارنة بصافي مبيعات جميع الأصناف خلال الفترة.
        // يشمل المقام الأصناف غير المصنفة، ويُحسب بعد الخصومات والمرتجعات.
        public CategorySalesContribution GetCategorySalesContribution(
            int userId,
            DateTime fromDate,
            DateTime toDate,
            int categoryId)
        {
            ValidateReportPermission(userId);
            ValidateDates(fromDate, toDate);

            if (categoryId <= 0)
                throw new ArgumentOutOfRangeException("categoryId");

            const string sql = @"
WITH CategorySales AS
(
    SELECT COALESCE(SUM(
        CASE
            WHEN LOWER(COALESCE(si.TaxStatus, 'Legacy')) = 'calculated'
            THEN COALESCE(si.TaxableAmount, 0)
               + COALESCE(si.VatAmount, 0)
               + COALESCE(si.ScheduleTaxAmount, 0)
            ELSE COALESCE(si.Total, 0) - COALESCE(si.DiscountAmount, 0)
        END
    ), 0) AS SalesAmount
    FROM SalesInvoiceItems si
    INNER JOIN SalesInvoices inv ON inv.Id = si.InvoiceId
    WHERE si.CategoryId = @CategoryId
      AND inv.Status = 'Completed'
      AND inv.CreatedAt >= @FromDate
      AND inv.CreatedAt < @ToDate
),
CategoryReturns AS
(
    SELECT COALESCE(SUM(
        CASE
            WHEN LOWER(COALESCE(sri.TaxStatus, 'Legacy')) = 'calculated'
            THEN COALESCE(sri.TaxableAmount, 0)
               + COALESCE(sri.VatAmount, 0)
               + COALESCE(sri.ScheduleTaxAmount, 0)
            ELSE COALESCE(sri.Total, 0) - COALESCE(sri.DiscountAmount, 0)
        END
    ), 0) AS ReturnsAmount
    FROM SalesReturnItems sri
    INNER JOIN SalesReturns sr ON sr.Id = sri.ReturnId
    INNER JOIN SalesInvoiceItems originalItem
        ON originalItem.Id = sri.InvoiceItemId
    WHERE originalItem.CategoryId = @CategoryId
      AND sr.Status = 'Completed'
      AND sr.CreatedAt >= @FromDate
      AND sr.CreatedAt < @ToDate
),
AllSales AS
(
    SELECT COALESCE(SUM(
        CASE
            WHEN LOWER(COALESCE(si.TaxStatus, 'Legacy')) = 'calculated'
            THEN COALESCE(si.TaxableAmount, 0)
               + COALESCE(si.VatAmount, 0)
               + COALESCE(si.ScheduleTaxAmount, 0)
            ELSE COALESCE(si.Total, 0) - COALESCE(si.DiscountAmount, 0)
        END
    ), 0) AS SalesAmount
    FROM SalesInvoiceItems si
    INNER JOIN SalesInvoices inv ON inv.Id = si.InvoiceId
    WHERE inv.Status = 'Completed'
      AND inv.CreatedAt >= @FromDate
      AND inv.CreatedAt < @ToDate
),
AllReturns AS
(
    SELECT COALESCE(SUM(
        CASE
            WHEN LOWER(COALESCE(sri.TaxStatus, 'Legacy')) = 'calculated'
            THEN COALESCE(sri.TaxableAmount, 0)
               + COALESCE(sri.VatAmount, 0)
               + COALESCE(sri.ScheduleTaxAmount, 0)
            ELSE COALESCE(sri.Total, 0) - COALESCE(sri.DiscountAmount, 0)
        END
    ), 0) AS ReturnsAmount
    FROM SalesReturnItems sri
    INNER JOIN SalesReturns sr ON sr.Id = sri.ReturnId
    WHERE sr.Status = 'Completed'
      AND sr.CreatedAt >= @FromDate
      AND sr.CreatedAt < @ToDate
)
SELECT
    CategorySales.SalesAmount - CategoryReturns.ReturnsAmount AS CategoryNetSales,
    AllSales.SalesAmount - AllReturns.ReturnsAmount AS TotalNetSales
FROM CategorySales, CategoryReturns, AllSales, AllReturns;";

            string connectionString =
                "Data Source=" + databaseManager.GetDatabasePath() +
                ";Version=3;";

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                using (var command = new SQLiteCommand(sql, connection))
                {
                    AddDateParameters(command, fromDate, toDate);
                    command.Parameters.AddWithValue("@CategoryId", categoryId);

                    using (var reader = command.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            double categoryNetSales =
                                Convert.ToDouble(reader["CategoryNetSales"]);
                            double totalNetSales =
                                Convert.ToDouble(reader["TotalNetSales"]);

                            double contributionPercentage =
                                totalNetSales > 0.000001
                                ? (categoryNetSales / totalNetSales) * 100.0
                                : 0.0;

                            return new CategorySalesContribution
                            {
                                CategoryNetSales = categoryNetSales,
                                TotalNetSales = totalNetSales,
                                ContributionPercentage = Math.Round(
                                    contributionPercentage,
                                    2,
                                    MidpointRounding.AwayFromZero)
                            };
                        }
                    }
                }
            }

            return new CategorySalesContribution();
        }

        public class CategorySalesContribution
        {
            public double CategoryNetSales { get; set; }
            public double TotalNetSales { get; set; }
            public double ContributionPercentage { get; set; }
        }

        public class CategorySalesReportRow
        {
            public int ProductId { get; set; }
            public string ProductName { get; set; }
            public double SoldQuantity { get; set; }
            public double SalesAmount { get; set; }
            public double ReturnedQuantity { get; set; }
            public double ReturnsAmount { get; set; }
            public double NetQuantity { get; set; }
            public double NetSales { get; set; }
            public int InvoiceCount { get; set; }
        }

        // أداء الموظفين
        public List<SalesEmployeePerformance> GetEmployeePerformance(
            int userId,
            DateTime fromDate,
            DateTime toDate)
        {
            ValidateReportPermission(userId);
            ValidateDates(fromDate, toDate);

            var result = new List<SalesEmployeePerformance>();

            string sql = @"
SELECT
    u.Id AS UserId,
    u.FullName AS EmployeeName,
    COUNT(inv.Id) AS InvoiceCount,
    COALESCE(SUM(inv.Total), 0) AS TotalSales,
    CASE
        WHEN COUNT(inv.Id) > 0
        THEN SUM(inv.Total) / COUNT(inv.Id)
        ELSE 0
    END AS AverageInvoiceValue
FROM SalesInvoices inv
INNER JOIN Users u
    ON u.Id = inv.UserId
WHERE inv.Status = 'Completed'
AND inv.CreatedAt >= @FromDate
AND inv.CreatedAt < @ToDate
GROUP BY u.Id, u.FullName
ORDER BY TotalSales DESC;";

            string connectionString =
                "Data Source=" + databaseManager.GetDatabasePath() +
                ";Version=3;";

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                using (var command = new SQLiteCommand(sql, connection))
                {
                    AddDateParameters(command, fromDate, toDate);

                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            result.Add(new SalesEmployeePerformance
                            {
                                UserId =
                                    Convert.ToInt32(reader["UserId"]),

                                EmployeeName =
                                    reader["EmployeeName"].ToString(),

                                InvoiceCount =
                                    Convert.ToInt32(reader["InvoiceCount"]),

                                TotalSales =
                                    Convert.ToDouble(reader["TotalSales"]),

                                AverageInvoiceValue =
                                    Convert.ToDouble(
                                        reader["AverageInvoiceValue"])
                            });
                        }
                    }
                }
            }

            return result;
        }

        // حركة المبيعات اليومية
        public List<SalesDailySales> GetDailySales(
            int userId,
            DateTime fromDate,
            DateTime toDate)
        {
            ValidateReportPermission(userId);
            ValidateDates(fromDate, toDate);

            var result = new List<SalesDailySales>();

            string sql = @"
SELECT
    substr(CreatedAt, 1, 10) AS SaleDate,
    COALESCE(SUM(Total), 0) AS TotalSales
FROM SalesInvoices
WHERE Status = 'Completed'
AND CreatedAt >= @FromDate
AND CreatedAt < @ToDate
GROUP BY substr(CreatedAt, 1, 10)
ORDER BY SaleDate;";

            string connectionString =
                "Data Source=" + databaseManager.GetDatabasePath() +
                ";Version=3;";

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                using (var command = new SQLiteCommand(sql, connection))
                {
                    AddDateParameters(command, fromDate, toDate);

                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            result.Add(new SalesDailySales
                            {
                                SaleDate =
                                    reader["SaleDate"].ToString(),

                                TotalSales =
                                    Convert.ToDouble(reader["TotalSales"])
                            });
                        }
                    }
                }
            }

            return result;
        }

        // التحقق من الصلاحية الفعلية للمستخدم قبل كل عملية تقرير.
        // تشمل الصلاحية الافتراضية للدور وأي تجاوز فردي بالسماح أو المنع.
        private void ValidateReportPermission(int userId)
        {
            if (userId <= 0 ||
                !permissionService.HasPermission(
                    userId,
                    "Reports.Sales.View"))
            {
                throw new UnauthorizedAccessException(
                    "ليس لديك صلاحية عرض تقارير المبيعات.");
            }
        }

        // التحقق من صحة الفترة الزمنية
        private void ValidateDates(
            DateTime fromDate,
            DateTime toDate)
        {
            if (toDate.Date < fromDate.Date)
            {
                throw new ArgumentException(
                    "تاريخ النهاية يجب ألا يسبق تاريخ البداية.");
            }
        }

        // إضافة معاملات التاريخ للاستعلام
        private void AddDateParameters(
            SQLiteCommand command,
            DateTime fromDate,
            DateTime toDate)
        {
            command.Parameters.AddWithValue(
                "@FromDate",
                fromDate.Date.ToString(
                    "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture));

            command.Parameters.AddWithValue(
                "@ToDate",
                toDate.Date.AddDays(1).ToString(
                    "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture));
        }
    }
}
