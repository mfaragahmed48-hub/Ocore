using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Globalization;
using Ocore.desktop.Data;
using Ocore.desktop.Models;

namespace Ocore.desktop.Services
{
    /// <summary>
    /// Loads returnable purchase invoice lines and posts purchase returns.
    /// Inventory, original cost layers and supplier account entries are updated
    /// atomically in one SQLite transaction.
    /// </summary>
    public sealed class PurchaseReturnsService
    {
        private readonly string connectionString;

        private const double QuantityTolerance = 0.00000001;

        public PurchaseReturnsService()
        {
            var database = new DatabaseManager();
            database.InitializeDatabase();
            connectionString = "Data Source=" + database.GetDatabasePath() + ";Version=3;";
        }

        private static bool IsInvalidNumber(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value);
        }

        private static double RoundQuantity(double value)
        {
            return Math.Round(value, 8, MidpointRounding.AwayFromZero);
        }

        private static double RoundMoney(double value)
        {
            return Math.Round(value, 2, MidpointRounding.AwayFromZero);
        }

        private static string FormatDate(DateTime value)
        {
            return value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private static string FormatTimestamp(DateTime value)
        {
            return value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        private static void EnsureReturnPermission(
            SQLiteConnection connection,
            SQLiteTransaction transaction,
            int userId)
        {
            using (var command = new SQLiteCommand(@"
SELECT COUNT(*)
FROM Users u
INNER JOIN Roles r ON r.RoleCode=u.Role
INNER JOIN RolePermissions rp ON rp.RoleId=r.Id
INNER JOIN Permissions p ON p.Id=rp.PermissionId
WHERE u.Id=@UserId
  AND u.IsActive=1
  AND p.PermissionCode='Purchases.Return'
  AND rp.IsAllowed=1;", connection, transaction))
            {
                command.Parameters.AddWithValue("@UserId", userId);
                if (Convert.ToInt32(command.ExecuteScalar()) != 1)
                    throw new InvalidOperationException("ليس لديك صلاحية تنفيذ مرتجعات الشراء.");
            }
        }

        /// <summary>
        /// Returns the original invoice header and its remaining returnable quantities.
        /// All quantities are expressed internally in package units.
        /// </summary>
        public PurchaseReturn GetReturnableInvoice(int userId, int purchaseInvoiceId)
        {
            if (userId <= 0)
                throw new ArgumentOutOfRangeException("userId");
            if (purchaseInvoiceId <= 0)
                throw new ArgumentOutOfRangeException("purchaseInvoiceId");

            var result = new PurchaseReturn();

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction(IsolationLevel.Serializable))
                {
                    try
                    {
                        EnsureReturnPermission(connection, transaction, userId);

                        using (var command = new SQLiteCommand(@"
SELECT pi.Id,pi.InvoiceNumber,pi.SupplierId,s.Name AS SupplierName,
       pi.UserId,pi.Status,pi.Total,
       COALESCE(NULLIF(pi.InvoiceDate,''),substr(pi.CreatedAt,1,10)) AS InvoiceDate
FROM PurchaseInvoices pi
INNER JOIN Suppliers s ON s.Id=pi.SupplierId
WHERE pi.Id=@InvoiceId;", connection, transaction))
                        {
                            command.Parameters.AddWithValue("@InvoiceId", purchaseInvoiceId);
                            using (var reader = command.ExecuteReader())
                            {
                                if (!reader.Read())
                                    throw new InvalidOperationException("فاتورة الشراء الأصلية غير موجودة.");

                                if (!string.Equals(Convert.ToString(reader["Status"]), "Completed",
                                    StringComparison.OrdinalIgnoreCase))
                                    throw new InvalidOperationException("لا يمكن إرجاع أصناف من فاتورة شراء غير مكتملة.");

                                result.PurchaseInvoiceId = Convert.ToInt32(reader["Id"]);
                                result.PurchaseInvoiceNumber = Convert.ToString(reader["InvoiceNumber"]);
                                result.SupplierId = Convert.ToInt32(reader["SupplierId"]);
                                result.SupplierName = Convert.ToString(reader["SupplierName"]);
                                result.UserId = userId;
                            }
                        }

                        using (var command = new SQLiteCommand(@"
SELECT
    pii.Id AS PurchaseItemId,
    pii.ProductId,
    pii.BatchId,
    pii.ItemName,
    COALESCE(NULLIF(pii.BatchNumber,''),COALESCE(b.BatchNumber,'')) AS BatchNumber,
    COALESCE(NULLIF(pii.ExpiryDate,''),COALESCE(b.ExpiryDate,'')) AS ExpiryDate,
    COALESCE(pii.PackageQuantity,0) AS PaidPackageQuantity,
    COALESCE(pii.FreePackageQuantity,0) AS FreePackageQuantity,
    COALESCE(pii.Total,0) AS LineTotal,
    COALESCE(NULLIF(pii.PurchaseUnitName,''),COALESCE(p.UnitName,'')) AS PurchaseUnitName,
    COALESCE(NULLIF(pii.PackageUnitName,''),COALESCE(p.UnitName,'')) AS PackageUnitName,
    COALESCE(NULLIF(pii.SmallUnitName,''),COALESCE(p.SmallUnitName,'')) AS SmallUnitName,
    CASE WHEN COALESCE(pii.UnitsPerPackage,0)>0
         THEN pii.UnitsPerPackage
         WHEN COALESCE(p.UnitsPerPackage,0)>0 THEN p.UnitsPerPackage
         ELSE 1 END AS UnitsPerPackage,
    l.Id AS CostLayerId,
    l.UnitCost,
    l.OriginalQuantity,
    l.RemainingQuantity,
    (SELECT COUNT(*) FROM InventoryCostLayers lx
     WHERE lx.SourceType='Purchase'
       AND lx.SourceRecordId=pii.InvoiceId
       AND lx.SourceItemId=pii.Id
       AND lx.ProductId=pii.ProductId
       AND lx.BatchId=pii.BatchId) AS MatchingLayerCount,
    COALESCE((
        SELECT SUM(ri.PaidPackageQuantity)
        FROM PurchaseReturnItems ri
        WHERE ri.PurchaseInvoiceItemId=pii.Id
    ),0) AS PreviouslyReturnedPaid,
    COALESCE((
        SELECT SUM(ri.FreePackageQuantity)
        FROM PurchaseReturnItems ri
        WHERE ri.PurchaseInvoiceItemId=pii.Id
    ),0) AS PreviouslyReturnedFree
FROM PurchaseInvoiceItems pii
INNER JOIN Products p ON p.Id=pii.ProductId
INNER JOIN Batches b ON b.Id=pii.BatchId AND b.ProductId=pii.ProductId
LEFT JOIN InventoryCostLayers l
    ON l.Id=(
        SELECT MIN(lx.Id)
        FROM InventoryCostLayers lx
        WHERE lx.SourceType='Purchase'
          AND lx.SourceRecordId=pii.InvoiceId
          AND lx.SourceItemId=pii.Id
          AND lx.ProductId=pii.ProductId
          AND lx.BatchId=pii.BatchId
    )
WHERE pii.InvoiceId=@InvoiceId
ORDER BY pii.Id;", connection, transaction))
                        {
                            command.Parameters.AddWithValue("@InvoiceId", purchaseInvoiceId);
                            using (var reader = command.ExecuteReader())
                            {
                                while (reader.Read())
                                {
                                    int layerCount = Convert.ToInt32(reader["MatchingLayerCount"]);
                                    if (layerCount != 1 || reader["CostLayerId"] == DBNull.Value)
                                        throw new InvalidOperationException(
                                            "لا توجد طبقة تكلفة أصلية واحدة مطابقة لبند الشراء رقم " +
                                            Convert.ToString(reader["PurchaseItemId"]) +
                                            "؛ لا يمكن عرض كميات المرتجع بأمان.");

                                    double originalPaid = Convert.ToDouble(reader["PaidPackageQuantity"]);
                                    double originalFree = Convert.ToDouble(reader["FreePackageQuantity"]);
                                    double previousPaid = Convert.ToDouble(reader["PreviouslyReturnedPaid"]);
                                    double previousFree = Convert.ToDouble(reader["PreviouslyReturnedFree"]);
                                    double remainingPaid = RoundQuantity(originalPaid - previousPaid);
                                    double remainingFree = RoundQuantity(originalFree - previousFree);
                                    double layerRemaining = Convert.ToDouble(reader["RemainingQuantity"]);
                                    double layerOriginal = Convert.ToDouble(reader["OriginalQuantity"]);
                                    double expectedOriginal = originalPaid + originalFree;

                                    if (originalPaid < -QuantityTolerance ||
                                        originalFree < -QuantityTolerance ||
                                        previousPaid < -QuantityTolerance ||
                                        previousFree < -QuantityTolerance ||
                                        remainingPaid < -QuantityTolerance ||
                                        remainingFree < -QuantityTolerance ||
                                        Math.Abs(layerOriginal - expectedOriginal) > QuantityTolerance)
                                        throw new InvalidOperationException(
                                            "بيانات الكميات أو طبقة التكلفة غير متطابقة لبند الشراء رقم " +
                                            Convert.ToString(reader["PurchaseItemId"]) + ".");

                                    // Layer quantity may be lower than invoice quantity after sales,
                                    // but it must never exceed its original received quantity.
                                    if (layerRemaining < -QuantityTolerance ||
                                        layerRemaining - layerOriginal > QuantityTolerance)
                                        throw new InvalidOperationException("رصيد طبقة التكلفة الأصلية غير صالح.");

                                    if (remainingPaid <= QuantityTolerance &&
                                        remainingFree <= QuantityTolerance)
                                        continue;

                                    DateTime expiry;
                                    DateTime? expiryDate = null;
                                    string expiryText = Convert.ToString(reader["ExpiryDate"]);
                                    if (!string.IsNullOrWhiteSpace(expiryText) &&
                                        DateTime.TryParse(expiryText, CultureInfo.InvariantCulture,
                                            DateTimeStyles.None, out expiry))
                                        expiryDate = expiry.Date;

                                    var item = new PurchaseReturnItem
                                    {
                                        PurchaseInvoiceItemId = Convert.ToInt32(reader["PurchaseItemId"]),
                                        ProductId = Convert.ToInt32(reader["ProductId"]),
                                        BatchId = Convert.ToInt32(reader["BatchId"]),
                                        CostLayerId = Convert.ToInt32(reader["CostLayerId"]),
                                        ItemName = Convert.ToString(reader["ItemName"]),
                                        BatchNumber = Convert.ToString(reader["BatchNumber"]),
                                        ExpiryDate = expiryDate,
                                        OriginalPaidPackageQuantity = originalPaid,
                                        OriginalFreePackageQuantity = originalFree,
                                        PreviouslyReturnedPaidPackageQuantity = previousPaid,
                                        PreviouslyReturnedFreePackageQuantity = previousFree,
                                        RemainingPaidPackageQuantity = Math.Max(0, remainingPaid),
                                        RemainingFreePackageQuantity = Math.Max(0, remainingFree),
                                        AvailableCostLayerQuantity = Math.Max(0, layerRemaining),
                                        UnitCost = Convert.ToDouble(reader["UnitCost"]),
                                        PurchaseUnitName = Convert.ToString(reader["PurchaseUnitName"]),
                                        PackageUnitName = Convert.ToString(reader["PackageUnitName"]),
                                        SmallUnitName = Convert.ToString(reader["SmallUnitName"]),
                                        UnitsPerPackage = Convert.ToDouble(reader["UnitsPerPackage"])
                                    };

                                    item.ReturnUnitName = item.PackageUnitName;
                                    item.ReturnUnitQuantity = item.RemainingPaidPackageQuantity +
                                                               item.RemainingFreePackageQuantity;
                                    double paidPackages = originalPaid;
                                    // Keep the source unit price unrounded. The UI and posting service
                                    // round each returned invoice line, not the unit price.
                                    item.ReturnUnitPrice = paidPackages > QuantityTolerance
                                        ? Convert.ToDouble(reader["LineTotal"]) / paidPackages
                                        : 0;
                                    item.AvailableUnits = new List<string>();
                                    if (!string.IsNullOrWhiteSpace(item.PackageUnitName))
                                        item.AvailableUnits.Add(item.PackageUnitName);
                                    if (!string.IsNullOrWhiteSpace(item.SmallUnitName) &&
                                        !item.AvailableUnits.Exists(x => string.Equals(x,
                                            item.SmallUnitName, StringComparison.OrdinalIgnoreCase)))
                                        item.AvailableUnits.Add(item.SmallUnitName);

                                    result.Items.Add(item);
                                }
                            }
                        }

                        transaction.Commit();
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Saves and posts a purchase return. The caller supplies selected package
        /// quantities; all source values and costs are re-read and revalidated in the transaction.
        /// </summary>
        public int SaveReturn(PurchaseReturn purchaseReturn)
        {
            if (purchaseReturn == null)
                throw new ArgumentNullException("purchaseReturn");
            if (purchaseReturn.UserId <= 0)
                throw new ArgumentOutOfRangeException("UserId");
            if (purchaseReturn.PurchaseInvoiceId <= 0)
                throw new ArgumentOutOfRangeException("PurchaseInvoiceId");
            if (purchaseReturn.Items == null || purchaseReturn.Items.Count == 0)
                throw new InvalidOperationException("يجب اختيار صنف واحد على الأقل للمرتجع.");
            if (purchaseReturn.ReturnDate == DateTime.MinValue ||
                purchaseReturn.ReturnDate.Date > DateTime.Today)
                throw new InvalidOperationException("تاريخ المرتجع غير صحيح أو يقع في المستقبل.");

            double paidAmount = RoundMoney(purchaseReturn.PaidAmount);
            if (IsInvalidNumber(paidAmount) || paidAmount < 0)
                throw new InvalidOperationException("المبلغ المسترد من المورد غير صحيح.");

            string paymentMethod = (purchaseReturn.PaymentMethod ?? string.Empty).Trim();
            string reason = (purchaseReturn.Reason ?? string.Empty).Trim();
            var seenItems = new HashSet<int>();

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();
                using (var pragma = new SQLiteCommand("PRAGMA foreign_keys=ON;", connection))
                    pragma.ExecuteNonQuery();

                using (var transaction = connection.BeginTransaction(IsolationLevel.Serializable))
                {
                    try
                    {
                        EnsureReturnPermission(connection, transaction, purchaseReturn.UserId);

                        int supplierId;
                        string invoiceNumber;
                        string invoiceStatus;
                        using (var command = new SQLiteCommand(@"
SELECT SupplierId,InvoiceNumber,Status
FROM PurchaseInvoices
WHERE Id=@InvoiceId;", connection, transaction))
                        {
                            command.Parameters.AddWithValue("@InvoiceId", purchaseReturn.PurchaseInvoiceId);
                            using (var reader = command.ExecuteReader())
                            {
                                if (!reader.Read())
                                    throw new InvalidOperationException("فاتورة الشراء الأصلية غير موجودة.");
                                supplierId = Convert.ToInt32(reader["SupplierId"]);
                                invoiceNumber = Convert.ToString(reader["InvoiceNumber"]);
                                invoiceStatus = Convert.ToString(reader["Status"]);
                            }
                        }

                        if (!string.Equals(invoiceStatus, "Completed", StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("لا يمكن إرجاع أصناف من فاتورة شراء غير مكتملة.");

                        if (purchaseReturn.SupplierId > 0 && purchaseReturn.SupplierId != supplierId)
                            throw new InvalidOperationException("المورد المحدد لا يطابق مورد فاتورة الشراء الأصلية.");

                        string username;
                        using (var command = new SQLiteCommand(
                            "SELECT Username FROM Users WHERE Id=@UserId AND IsActive=1;",
                            connection, transaction))
                        {
                            command.Parameters.AddWithValue("@UserId", purchaseReturn.UserId);
                            object value = command.ExecuteScalar();
                            if (value == null || value == DBNull.Value)
                                throw new InvalidOperationException("المستخدم غير موجود أو غير نشط.");
                            username = Convert.ToString(value);
                        }

                        string returnNumber = "PR-" +
                            DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) +
                            "-" + Guid.NewGuid().ToString("N").Substring(0, 6).ToUpperInvariant();
                        string createdAt = FormatTimestamp(DateTime.Now);
                        string returnDate = FormatDate(purchaseReturn.ReturnDate);
                        int returnId;

                        // Insert the header first; all following writes are in this transaction.
                        using (var command = new SQLiteCommand(@"
INSERT INTO PurchaseReturns
(ReturnNumber,PurchaseInvoiceId,SupplierId,UserId,Total,PaidAmount,
 PaymentMethod,Reason,Status,ReturnDate,CreatedAt)
VALUES(@Number,@InvoiceId,@SupplierId,@UserId,0,0,'',@Reason,
 'Completed',@ReturnDate,@CreatedAt);
SELECT last_insert_rowid();", connection, transaction))
                        {
                            command.Parameters.AddWithValue("@Number", returnNumber);
                            command.Parameters.AddWithValue("@InvoiceId", purchaseReturn.PurchaseInvoiceId);
                            command.Parameters.AddWithValue("@SupplierId", supplierId);
                            command.Parameters.AddWithValue("@UserId", purchaseReturn.UserId);
                            command.Parameters.AddWithValue("@Reason", reason);
                            command.Parameters.AddWithValue("@ReturnDate", returnDate);
                            command.Parameters.AddWithValue("@CreatedAt", createdAt);
                            returnId = Convert.ToInt32(command.ExecuteScalar());
                        }

                        double totalRefund = 0;

                        foreach (PurchaseReturnItem requested in purchaseReturn.Items)
                        {
                            if (requested == null || requested.PurchaseInvoiceItemId <= 0)
                                throw new InvalidOperationException("يوجد بند مرتجع غير صحيح.");
                            if (!seenItems.Add(requested.PurchaseInvoiceItemId))
                                throw new InvalidOperationException("لا يمكن تكرار بند فاتورة الشراء داخل نفس المرتجع.");

                            double paidQuantity = RoundQuantity(requested.PaidPackageQuantity);
                            double freeQuantity = RoundQuantity(requested.FreePackageQuantity);
                            if (IsInvalidNumber(paidQuantity) || IsInvalidNumber(freeQuantity) ||
                                paidQuantity < -QuantityTolerance || freeQuantity < -QuantityTolerance ||
                                paidQuantity + freeQuantity <= QuantityTolerance)
                                throw new InvalidOperationException("كمية المرتجع يجب أن تكون موجبة وصحيحة.");

                            if (paidQuantity < 0) paidQuantity = 0;
                            if (freeQuantity < 0) freeQuantity = 0;

                            int productId, batchId, costLayerId;
                            string itemName, batchNumber, expiryDate;
                            double originalPaid, originalFree, previouslyPaid, previouslyFree;
                            double unitCost, originalLayerQuantity, remainingLayerQuantity, lineTotal;

                            using (var command = new SQLiteCommand(@"
SELECT
    pii.ProductId,pii.BatchId,pii.ItemName,
    COALESCE(NULLIF(pii.BatchNumber,''),COALESCE(b.BatchNumber,'')) AS BatchNumber,
    COALESCE(NULLIF(pii.ExpiryDate,''),COALESCE(b.ExpiryDate,'')) AS ExpiryDate,
    COALESCE(pii.PackageQuantity,0) AS PaidQuantity,
    COALESCE(pii.FreePackageQuantity,0) AS FreeQuantity,
    COALESCE(pii.Total,0) AS LineTotal,
    l.Id AS CostLayerId,l.UnitCost,l.OriginalQuantity,l.RemainingQuantity,
    (SELECT COUNT(*) FROM InventoryCostLayers lx
     WHERE lx.SourceType='Purchase' AND lx.SourceRecordId=pii.InvoiceId
       AND lx.SourceItemId=pii.Id AND lx.ProductId=pii.ProductId
       AND lx.BatchId=pii.BatchId) AS LayerCount,
    COALESCE((SELECT SUM(ri.PaidPackageQuantity) FROM PurchaseReturnItems ri
              WHERE ri.PurchaseInvoiceItemId=pii.Id),0) AS PreviouslyPaid,
    COALESCE((SELECT SUM(ri.FreePackageQuantity) FROM PurchaseReturnItems ri
              WHERE ri.PurchaseInvoiceItemId=pii.Id),0) AS PreviouslyFree
FROM PurchaseInvoiceItems pii
INNER JOIN Batches b ON b.Id=pii.BatchId AND b.ProductId=pii.ProductId
LEFT JOIN InventoryCostLayers l ON l.Id=(
    SELECT MIN(lx.Id) FROM InventoryCostLayers lx
    WHERE lx.SourceType='Purchase' AND lx.SourceRecordId=pii.InvoiceId
      AND lx.SourceItemId=pii.Id AND lx.ProductId=pii.ProductId
      AND lx.BatchId=pii.BatchId)
WHERE pii.Id=@ItemId AND pii.InvoiceId=@InvoiceId;", connection, transaction))
                            {
                                command.Parameters.AddWithValue("@ItemId", requested.PurchaseInvoiceItemId);
                                command.Parameters.AddWithValue("@InvoiceId", purchaseReturn.PurchaseInvoiceId);
                                using (var reader = command.ExecuteReader())
                                {
                                    if (!reader.Read())
                                        throw new InvalidOperationException("بند المرتجع لا ينتمي إلى فاتورة الشراء الأصلية.");

                                    if (Convert.ToInt32(reader["LayerCount"]) != 1 ||
                                        reader["CostLayerId"] == DBNull.Value)
                                        throw new InvalidOperationException("طبقة تكلفة بند الشراء الأصلية غير موجودة أو غير مطابقة.");

                                    productId = Convert.ToInt32(reader["ProductId"]);
                                    batchId = Convert.ToInt32(reader["BatchId"]);
                                    itemName = Convert.ToString(reader["ItemName"]);
                                    batchNumber = Convert.ToString(reader["BatchNumber"]);
                                    expiryDate = Convert.ToString(reader["ExpiryDate"]);
                                    originalPaid = Convert.ToDouble(reader["PaidQuantity"]);
                                    originalFree = Convert.ToDouble(reader["FreeQuantity"]);
                                    lineTotal = Convert.ToDouble(reader["LineTotal"]);
                                    costLayerId = Convert.ToInt32(reader["CostLayerId"]);
                                    unitCost = Convert.ToDouble(reader["UnitCost"]);
                                    originalLayerQuantity = Convert.ToDouble(reader["OriginalQuantity"]);
                                    remainingLayerQuantity = Convert.ToDouble(reader["RemainingQuantity"]);
                                    previouslyPaid = Convert.ToDouble(reader["PreviouslyPaid"]);
                                    previouslyFree = Convert.ToDouble(reader["PreviouslyFree"]);
                                }
                            }

                            if (Math.Abs(originalLayerQuantity - (originalPaid + originalFree)) > QuantityTolerance)
                                throw new InvalidOperationException("كمية طبقة التكلفة لا تطابق كمية بند الشراء الأصلي.");

                            double remainingPaid = RoundQuantity(originalPaid - previouslyPaid);
                            double remainingFree = RoundQuantity(originalFree - previouslyFree);
                            if (remainingPaid < -QuantityTolerance || remainingFree < -QuantityTolerance)
                                throw new InvalidOperationException("المرتجعات السابقة تجاوزت الكمية الأصلية لبند الشراء.");

                            if (paidQuantity - remainingPaid > QuantityTolerance ||
                                freeQuantity - remainingFree > QuantityTolerance)
                                throw new InvalidOperationException(
                                    "كمية المرتجع تتجاوز الكمية المتبقية المسموح بها بعد المرتجعات السابقة للصنف: " +
                                    itemName);

                            double totalQuantity = RoundQuantity(paidQuantity + freeQuantity);
                            if (remainingLayerQuantity + QuantityTolerance < totalQuantity)
                                throw new InvalidOperationException(
                                    "طبقة تكلفة الشراء لا تحتوي على كمية كافية للمرتجع. قد تكون الكمية قد بيعت أو استهلكت.");

                            if (IsInvalidNumber(unitCost) || unitCost < 0 ||
                                IsInvalidNumber(lineTotal) || lineTotal < 0 ||
                                IsInvalidNumber(originalPaid) || originalPaid < 0)
                                throw new InvalidOperationException("بيانات تكلفة أو قيمة بند الشراء الأصلي غير صحيحة.");

                            InventoryAuditService.EnsureBatchNotFrozen(
                                connection, transaction, batchId, "مرتجع الشراء");

                            double refundPerPaidPackage = originalPaid > QuantityTolerance
                                ? lineTotal / originalPaid
                                : 0;
                            double lineRefund = RoundMoney(paidQuantity * refundPerPaidPackage);
                            totalRefund = RoundMoney(totalRefund + lineRefund);

                            using (var command = new SQLiteCommand(@"
INSERT INTO PurchaseReturnItems
(ReturnId,PurchaseInvoiceItemId,ProductId,BatchId,CostLayerId,
 ItemName,BatchNumber,ExpiryDate,PaidPackageQuantity,FreePackageQuantity,
 PackageQuantity,UnitCost,RefundAmount)
VALUES(@ReturnId,@PurchaseItemId,@ProductId,@BatchId,@LayerId,
 @ItemName,@BatchNumber,@ExpiryDate,@Paid,@Free,@TotalQuantity,@UnitCost,@Refund);",
                                connection, transaction))
                            {
                                command.Parameters.AddWithValue("@ReturnId", returnId);
                                command.Parameters.AddWithValue("@PurchaseItemId", requested.PurchaseInvoiceItemId);
                                command.Parameters.AddWithValue("@ProductId", productId);
                                command.Parameters.AddWithValue("@BatchId", batchId);
                                command.Parameters.AddWithValue("@LayerId", costLayerId);
                                command.Parameters.AddWithValue("@ItemName", itemName);
                                command.Parameters.AddWithValue("@BatchNumber", batchNumber ?? "");
                                command.Parameters.AddWithValue("@ExpiryDate", expiryDate ?? "");
                                command.Parameters.AddWithValue("@Paid", paidQuantity);
                                command.Parameters.AddWithValue("@Free", freeQuantity);
                                command.Parameters.AddWithValue("@TotalQuantity", totalQuantity);
                                command.Parameters.AddWithValue("@UnitCost", unitCost);
                                command.Parameters.AddWithValue("@Refund", lineRefund);
                                command.ExecuteNonQuery();
                            }

                            int returnItemId;
                            using (var command = new SQLiteCommand(
                                "SELECT last_insert_rowid();", connection, transaction))
                                returnItemId = Convert.ToInt32(command.ExecuteScalar());

                            // This validates the current batch/layer balance before changing either.
                            InventoryCostLayerService.RecordPurchaseReturnCostLayer(
                                connection, transaction, productId, batchId,
                                purchaseReturn.PurchaseInvoiceId,
                                requested.PurchaseInvoiceItemId, costLayerId,
                                returnId, returnItemId, totalQuantity, createdAt);

                            // Keep the batch balance synchronized after every returned source line.
                            using (var command = new SQLiteCommand(@"
UPDATE Batches
SET Quantity=CASE WHEN Quantity-@Quantity<=0.00000001 THEN 0 ELSE Quantity-@Quantity END,
    PurchasePrice=COALESCE((
        SELECT CASE WHEN SUM(RemainingQuantity)>0.00000001
                    THEN SUM(RemainingQuantity*UnitCost)/SUM(RemainingQuantity)
                    ELSE 0 END
        FROM InventoryCostLayers
        WHERE ProductId=@ProductId AND BatchId=@BatchId
    ),0)
WHERE Id=@BatchId AND ProductId=@ProductId
  AND Quantity+0.00000001>=@Quantity;", connection, transaction))
                            {
                                command.Parameters.AddWithValue("@Quantity", totalQuantity);
                                command.Parameters.AddWithValue("@ProductId", productId);
                                command.Parameters.AddWithValue("@BatchId", batchId);
                                if (command.ExecuteNonQuery() != 1)
                                    throw new InvalidOperationException("تعذر تحديث رصيد التشغيلة بعد مرتجع الشراء.");
                            }
                        }

                        // Free quantities may be returned without any cash refund.
                        // In that case Total and PaidAmount are both validly zero.

                        if (paidAmount > totalRefund + 0.00000001)
                            throw new InvalidOperationException("المبلغ المسترد نقديًا لا يمكن أن يتجاوز إجمالي قيمة المرتجع.");

                        if (paidAmount > 0 &&
                            paymentMethod != "Cash" &&
                            paymentMethod != "Card" &&
                            paymentMethod != "InstaPay" &&
                            paymentMethod != "BankTransfer")
                            throw new InvalidOperationException("يجب اختيار وسيلة صحيحة للمبلغ المسترد من المورد.");

                        if (paidAmount <= 0)
                        {
                            paidAmount = 0;
                            paymentMethod = string.Empty;
                        }

                        using (var command = new SQLiteCommand(@"
UPDATE PurchaseReturns
SET Total=@Total,PaidAmount=@PaidAmount,PaymentMethod=@PaymentMethod
WHERE Id=@ReturnId;", connection, transaction))
                        {
                            command.Parameters.AddWithValue("@Total", totalRefund);
                            command.Parameters.AddWithValue("@PaidAmount", paidAmount);
                            command.Parameters.AddWithValue("@PaymentMethod", paymentMethod);
                            command.Parameters.AddWithValue("@ReturnId", returnId);
                            if (command.ExecuteNonQuery() != 1)
                                throw new InvalidOperationException("تعذر استكمال حفظ رأس مرتجع الشراء.");
                        }

                        // A purchase return reduces the supplier's payable balance.
                        using (var command = new SQLiteCommand(@"
INSERT INTO SupplierAccountTransactions
(SupplierId,TransactionType,Amount,ReferenceType,ReferenceId,
 PaymentMethod,ReferenceNumber,Notes,UserId,TransactionDate,CreatedAt)
VALUES(@SupplierId,'PurchaseReturn',@Amount,'PurchaseReturn',
 @ReturnId,'',@ReturnNumber,@Notes,@UserId,@TransactionDate,@CreatedAt);",
                            connection, transaction))
                        {
                            command.Parameters.AddWithValue("@SupplierId", supplierId);
                            command.Parameters.AddWithValue("@Amount", -totalRefund);
                            command.Parameters.AddWithValue("@ReturnId", returnId);
                            command.Parameters.AddWithValue("@ReturnNumber", returnNumber);
                            command.Parameters.AddWithValue("@Notes", "إثبات قيمة مرتجع مشتريات للفاتورة " + invoiceNumber);
                            command.Parameters.AddWithValue("@UserId", purchaseReturn.UserId);
                            command.Parameters.AddWithValue("@TransactionDate", returnDate + " 00:00:00");
                            command.Parameters.AddWithValue("@CreatedAt", createdAt);
                            command.ExecuteNonQuery();
                        }

                        // Any amount actually refunded by the supplier is a positive account credit.
                        if (paidAmount > 0)
                        {
                            using (var command = new SQLiteCommand(@"
INSERT INTO SupplierAccountTransactions
(SupplierId,TransactionType,Amount,ReferenceType,ReferenceId,
 PaymentMethod,ReferenceNumber,Notes,UserId,TransactionDate,CreatedAt)
VALUES(@SupplierId,'Payment',@Amount,'PurchaseReturnRefund',
 @ReturnId,@PaymentMethod,@ReturnNumber,@Notes,@UserId,@TransactionDate,@CreatedAt);",
                                connection, transaction))
                            {
                                command.Parameters.AddWithValue("@SupplierId", supplierId);
                                command.Parameters.AddWithValue("@Amount", paidAmount);
                                command.Parameters.AddWithValue("@ReturnId", returnId);
                                command.Parameters.AddWithValue("@PaymentMethod", paymentMethod);
                                command.Parameters.AddWithValue("@ReturnNumber", returnNumber);
                                command.Parameters.AddWithValue("@Notes", "استرداد نقدي من المورد عن مرتجع شراء");
                                command.Parameters.AddWithValue("@UserId", purchaseReturn.UserId);
                                command.Parameters.AddWithValue("@TransactionDate", returnDate + " 00:00:00");
                                command.Parameters.AddWithValue("@CreatedAt", createdAt);
                                command.ExecuteNonQuery();
                            }
                        }

                        using (var command = new SQLiteCommand(@"
INSERT INTO AuditLogs
(UserId,Username,ActionType,EntityType,EntityId,Details,DeviceName,CreatedAt)
VALUES(@UserId,@Username,'Create','PurchaseReturn',@ReturnId,@Details,@DeviceName,@CreatedAt);",
                            connection, transaction))
                        {
                            command.Parameters.AddWithValue("@UserId", purchaseReturn.UserId);
                            command.Parameters.AddWithValue("@Username", username);
                            command.Parameters.AddWithValue("@ReturnId", returnId);
                            command.Parameters.AddWithValue("@Details",
                                "إنشاء مرتجع شراء رقم " + returnNumber +
                                " للفاتورة " + invoiceNumber +
                                " بإجمالي " + totalRefund.ToString("0.00", CultureInfo.InvariantCulture));
                            command.Parameters.AddWithValue("@DeviceName", Environment.MachineName);
                            command.Parameters.AddWithValue("@CreatedAt", createdAt);
                            command.ExecuteNonQuery();
                        }

                        transaction.Commit();
                        return returnId;
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }
        }
    }
}
