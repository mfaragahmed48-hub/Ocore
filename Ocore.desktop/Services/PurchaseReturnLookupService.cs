using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using Ocore.desktop.Data;
using Ocore.desktop.Models;

namespace Ocore.desktop.Services
{
    /// <summary>
    /// Finds completed purchase invoices that still contain quantities eligible for return.
    /// The actual quantities and cost-layer integrity are revalidated when invoice details load.
    /// </summary>
    public sealed class PurchaseReturnLookupService
    {
        private readonly string connectionString;

        public PurchaseReturnLookupService()
        {
            var database = new DatabaseManager();
            database.InitializeDatabase();
            connectionString = "Data Source=" + database.GetDatabasePath() + ";Version=3;";
        }

        public List<PurchaseInvoice> GetReturnableInvoices(
            int userId,
            string searchText,
            DateTime? fromDate,
            DateTime? toDate)
        {
            if (userId <= 0)
                throw new ArgumentOutOfRangeException("userId");

            if (fromDate.HasValue && toDate.HasValue &&
                fromDate.Value.Date > toDate.Value.Date)
                throw new InvalidOperationException(
                    "تاريخ البداية يجب أن يكون قبل تاريخ النهاية.");

            var invoices = new List<PurchaseInvoice>();

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                using (var command = new SQLiteCommand(@"
SELECT
    pi.Id,
    pi.InvoiceNumber,
    pi.SupplierId,
    s.Name AS SupplierName,
    pi.UserId,
    pi.Total,
    pi.Status,
    pi.CreatedAt,
    COALESCE(NULLIF(pi.InvoiceDate,''),substr(pi.CreatedAt,1,10)) AS EffectiveInvoiceDate
FROM PurchaseInvoices pi
INNER JOIN Suppliers s ON s.Id=pi.SupplierId
WHERE pi.Status='Completed'
  AND EXISTS
  (
      SELECT 1
      FROM Users u
      INNER JOIN Roles r ON r.RoleCode=u.Role
      INNER JOIN Permissions p ON p.PermissionCode='Purchases.Return'
      LEFT JOIN RolePermissions rp
        ON rp.RoleId=r.Id
       AND rp.PermissionId=p.Id
      LEFT JOIN UserPermissions up
        ON up.UserId=u.Id
       AND up.PermissionId=p.Id
      WHERE u.Id=@UserId
        AND u.IsActive=1
        AND COALESCE(up.IsAllowed,rp.IsAllowed,0)=1
  )
  AND (
      @SearchText=''
      OR pi.InvoiceNumber LIKE @SearchPattern
      OR s.Name LIKE @SearchPattern
  )
  AND (
      @FromDate IS NULL
      OR date(COALESCE(NULLIF(pi.InvoiceDate,''),substr(pi.CreatedAt,1,10))) >= date(@FromDate)
  )
  AND (
      @ToDate IS NULL
      OR date(COALESCE(NULLIF(pi.InvoiceDate,''),substr(pi.CreatedAt,1,10))) <= date(@ToDate)
  )
  AND EXISTS
  (
      SELECT 1
      FROM PurchaseInvoiceItems pii
      WHERE pii.InvoiceId=pi.Id
        AND (
            COALESCE(pii.PackageQuantity,0) -
            COALESCE((
                SELECT SUM(ri.PaidPackageQuantity)
                FROM PurchaseReturnItems ri
                WHERE ri.PurchaseInvoiceItemId=pii.Id
            ),0) > 0.00000001
            OR
            COALESCE(pii.FreePackageQuantity,0) -
            COALESCE((
                SELECT SUM(ri.FreePackageQuantity)
                FROM PurchaseReturnItems ri
                WHERE ri.PurchaseInvoiceItemId=pii.Id
            ),0) > 0.00000001
        )
  )
ORDER BY pi.Id DESC;", connection))
                {
                    string search = (searchText ?? string.Empty).Trim();

                    command.Parameters.AddWithValue("@UserId", userId);
                    command.Parameters.AddWithValue("@SearchText", search);
                    command.Parameters.AddWithValue("@SearchPattern", "%" + search + "%");
                    command.Parameters.AddWithValue(
                        "@FromDate",
                        fromDate.HasValue
                            ? fromDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                            : (object)DBNull.Value);
                    command.Parameters.AddWithValue(
                        "@ToDate",
                        toDate.HasValue
                            ? toDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                            : (object)DBNull.Value);

                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            DateTime invoiceDate;
                            DateTime createdAt;

                            DateTime.TryParse(
                                Convert.ToString(reader["EffectiveInvoiceDate"]),
                                CultureInfo.InvariantCulture,
                                DateTimeStyles.None,
                                out invoiceDate);

                            DateTime.TryParse(
                                Convert.ToString(reader["CreatedAt"]),
                                CultureInfo.InvariantCulture,
                                DateTimeStyles.None,
                                out createdAt);

                            invoices.Add(new PurchaseInvoice
                            {
                                Id = Convert.ToInt32(reader["Id"]),
                                InvoiceNumber = Convert.ToString(reader["InvoiceNumber"]),
                                SupplierId = Convert.ToInt32(reader["SupplierId"]),
                                SupplierName = Convert.ToString(reader["SupplierName"]),
                                UserId = Convert.ToInt32(reader["UserId"]),
                                Total = Convert.ToDouble(reader["Total"]),
                                Status = Convert.ToString(reader["Status"]),
                                InvoiceDate = invoiceDate,
                                CreatedAt = createdAt
                            });
                        }
                    }
                }
            }

            return invoices;
        }
    }
}
