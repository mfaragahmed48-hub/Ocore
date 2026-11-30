
using Ocore.desktop.Data;
using Ocore.desktop.Models;
using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using System.Globalization;
namespace Ocore.desktop.Services
{
    public class ProductService
    {
        private readonly string connectionString;
        private readonly PermissionService permissionService;

        public ProductService()
        {
            var database = new DatabaseManager();

            connectionString =
                "Data Source=" + database.GetDatabasePath() + ";Version=3;";

            permissionService = new PermissionService();
        }

        #region Automatic Product Code And Barcode

        private void EnsureProductCodeSequence(
            SQLiteConnection connection,
            SQLiteTransaction transaction)
        {
            using (var command = new SQLiteCommand(@"
                CREATE TABLE IF NOT EXISTS ProductCodeSequence
                (
                    Id INTEGER PRIMARY KEY CHECK (Id = 1),
                    LastValue INTEGER NOT NULL
                );",
                connection, transaction))
            {
                command.ExecuteNonQuery();
            }

            long maximumExistingCode;

            using (var command = new SQLiteCommand(@"
                SELECT COALESCE(MAX(CAST(ProductCode AS INTEGER)), 0)
                FROM Products
                WHERE ProductCode <> ''
                  AND ProductCode NOT GLOB '*[^0-9]*';",
                connection, transaction))
            {
                maximumExistingCode =
                    Convert.ToInt64(command.ExecuteScalar());
            }

            using (var command = new SQLiteCommand(@"
                INSERT OR IGNORE INTO ProductCodeSequence (Id, LastValue)
                VALUES (1, @InitialValue);

                UPDATE ProductCodeSequence
                SET LastValue = MAX(LastValue, @InitialValue)
                WHERE Id = 1;",
                connection, transaction))
            {
                command.Parameters.AddWithValue(
                    "@InitialValue", maximumExistingCode);

                command.ExecuteNonQuery();
            }
        }

        private void GenerateProductIdentifiers(
            SQLiteConnection connection,
            SQLiteTransaction transaction,
            out string productCode,
            out string barcode)
        {
            EnsureProductCodeSequence(connection, transaction);

            while (true)
            {
                using (var command = new SQLiteCommand(@"
                    UPDATE ProductCodeSequence
                    SET LastValue = LastValue + 1
                    WHERE Id = 1;",
                    connection, transaction))
                {
                    command.ExecuteNonQuery();
                }

                long serial;

                using (var command = new SQLiteCommand(
                    "SELECT LastValue FROM ProductCodeSequence WHERE Id = 1;",
                    connection, transaction))
                {
                    serial = Convert.ToInt64(command.ExecuteScalar());
                }

                if (serial > 9999999999L)
                {
                    throw new InvalidOperationException(
                        "وصل تسلسل الباركود إلى الحد الأقصى المسموح به.");
                }

                string candidateCode = serial.ToString(
    CultureInfo.InvariantCulture);

                string barcodeBase = "20" + serial.ToString("D10");

                string candidateBarcode =
                    barcodeBase + CalculateEan13CheckDigit(barcodeBase);

                bool codeExists;
                bool barcodeExists;

                using (var command = new SQLiteCommand(@"
                    SELECT COUNT(*)
                    FROM Products
                    WHERE ProductCode = @Code;",
                    connection, transaction))
                {
                    command.Parameters.AddWithValue(
                        "@Code", candidateCode);

                    codeExists =
                        Convert.ToInt32(command.ExecuteScalar()) > 0;
                }

                using (var command = new SQLiteCommand(@"
                    SELECT COUNT(*)
                    FROM ProductBarcodes
                    WHERE Barcode = @Barcode;",
                    connection, transaction))
                {
                    command.Parameters.AddWithValue(
                        "@Barcode", candidateBarcode);

                    barcodeExists =
                        Convert.ToInt32(command.ExecuteScalar()) > 0;
                }

                if (!codeExists && !barcodeExists)
                {
                    productCode = candidateCode;
                    barcode = candidateBarcode;
                    return;
                }
            }
        }

        private int CalculateEan13CheckDigit(string barcodeBase)
        {
            if (barcodeBase == null || barcodeBase.Length != 12)
            {
                throw new ArgumentException(
                    "قاعدة باركود EAN-13 يجب أن تتكون من 12 رقمًا.");
            }

            int sum = 0;

            for (int i = 0; i < barcodeBase.Length; i++)
            {
                int digit = barcodeBase[i] - '0';

                sum += digit * (i % 2 == 0 ? 1 : 3);
            }

            return (10 - (sum % 10)) % 10;
        }

        #endregion

        #region Permissions

        private string GetActiveUserRole(
            SQLiteConnection connection,
            int userId)
        {
            using (var command = new SQLiteCommand(
                @"SELECT Role FROM Users
                  WHERE Id = @UserId AND IsActive = 1;",
                connection))
            {
                command.Parameters.AddWithValue("@UserId", userId);

                object result = command.ExecuteScalar();

                if (result == null)
                {
                    throw new UnauthorizedAccessException(
                        "المستخدم غير موجود أو حسابه غير نشط.");
                }

                return result.ToString();
            }
        }

        private void CheckProductCreatePermission(
            SQLiteConnection connection,
            int currentUserId)
        {
            if (!permissionService.HasPermission(currentUserId, "Products.Create"))
            {
                throw new UnauthorizedAccessException(
                    "ليس لديك صلاحية إدارة التصنيفات.");
            }
        }

        private void CheckPermission(
            int currentUserId,
            string permissionCode,
            string errorMessage)
        {
            if (!permissionService.HasPermission(currentUserId, permissionCode))
                throw new UnauthorizedAccessException(errorMessage);
        }

        #endregion

        #region Product Discount Limit

        // تغيير الحد الأقصى للخصم عملية مستقلة ومخصصة للمدير فقط.
        // لا يتم تغيير هذا الحد من خلال UpdateProduct العادي.
        public void SetProductMaxDiscountPercentage(
            int currentUserId,
            int productId,
            double maxDiscountPercentage)
        {
            if (productId <= 0)
            {
                throw new ArgumentException(
                    "الصنف المحدد غير صحيح.");
            }

            if (double.IsNaN(maxDiscountPercentage) ||
                double.IsInfinity(maxDiscountPercentage) ||
                maxDiscountPercentage < 0 ||
                maxDiscountPercentage > 100)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(maxDiscountPercentage),
                    "الحد الأقصى للخصم يجب أن يكون من 0 إلى 100%.");
            }

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                using (var transaction = connection.BeginTransaction())
                {
                    try
                    {
                        CheckPermission(currentUserId, "Products.SetDiscountLimit", "ليس لديك صلاحية تعديل الحد الأقصى للخصم.");

                        string productName;
                        double oldMaxDiscountPercentage;

                        using (var command = new SQLiteCommand(
                            @"SELECT Name, MaxDiscountPercentage
                              FROM Products
                              WHERE Id = @ProductId;",
                            connection,
                            transaction))
                        {
                            command.Parameters.AddWithValue(
                                "@ProductId", productId);

                            using (var reader = command.ExecuteReader())
                            {
                                if (!reader.Read())
                                {
                                    throw new InvalidOperationException(
                                        "الصنف غير موجود.");
                                }

                                productName = Convert.ToString(
                                    reader["Name"]);

                                oldMaxDiscountPercentage = Convert.ToDouble(
                                    reader["MaxDiscountPercentage"]);
                            }
                        }

                        if (Math.Abs(
                            oldMaxDiscountPercentage -
                            maxDiscountPercentage) < 0.00000001)
                        {
                            transaction.Commit();
                            return;
                        }

                        using (var command = new SQLiteCommand(
                            @"UPDATE Products
                              SET MaxDiscountPercentage = @MaxDiscountPercentage
                              WHERE Id = @ProductId;",
                            connection,
                            transaction))
                        {
                            command.Parameters.AddWithValue(
                                "@MaxDiscountPercentage",
                                maxDiscountPercentage);

                            command.Parameters.AddWithValue(
                                "@ProductId", productId);

                            if (command.ExecuteNonQuery() != 1)
                            {
                                throw new InvalidOperationException(
                                    "تعذر تحديث حد الخصم للصنف.");
                            }
                        }

                        string oldValue = oldMaxDiscountPercentage.ToString(
                            "0.##",
                            System.Globalization.CultureInfo.InvariantCulture);

                        string newValue = maxDiscountPercentage.ToString(
                            "0.##",
                            System.Globalization.CultureInfo.InvariantCulture);

                        WriteProductAudit(
                            connection,
                            transaction,
                            currentUserId,
                            productId,
                            "UpdateDiscountLimit",
                            "تعديل الحد الأقصى للخصم للصنف: " +
                            productName +
                            " - القيمة القديمة: " + oldValue + "%" +
                            " - القيمة الجديدة: " + newValue + "%");

                        transaction.Commit();
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }
        }

        #endregion

        #region Product Minimum Stock Level

        public void SetProductMinimumStockLevel(
            int currentUserId,
            int productId,
            double minimumStockLevel)
        {
            if (productId <= 0)
            {
                throw new ArgumentException(
                    "الصنف المحدد غير صحيح.");
            }

            if (double.IsNaN(minimumStockLevel) ||
                double.IsInfinity(minimumStockLevel) ||
                minimumStockLevel < 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(minimumStockLevel),
                    "الحد الأدنى للمخزون لا يمكن أن يكون سالبًا.");
            }

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                using (var transaction = connection.BeginTransaction())
                {
                    try
                    {
                        CheckPermission(currentUserId, "Products.Edit", "ليس لديك صلاحية تعديل الحد الأدنى للمخزون.");

                        string productName;
                        double oldMinimumStockLevel;

                        using (var command = new SQLiteCommand(
                            @"SELECT Name, MinimumStockLevel
                              FROM Products
                              WHERE Id = @ProductId;",
                            connection,
                            transaction))
                        {
                            command.Parameters.AddWithValue(
                                "@ProductId", productId);

                            using (var reader = command.ExecuteReader())
                            {
                                if (!reader.Read())
                                {
                                    throw new InvalidOperationException(
                                        "الصنف غير موجود.");
                                }

                                productName = Convert.ToString(
                                    reader["Name"]);

                                oldMinimumStockLevel = Convert.ToDouble(
                                    reader["MinimumStockLevel"]);
                            }
                        }

                        if (Math.Abs(
                            oldMinimumStockLevel -
                            minimumStockLevel) < 0.00000001)
                        {
                            transaction.Commit();
                            return;
                        }

                        using (var command = new SQLiteCommand(
                            @"UPDATE Products
                              SET MinimumStockLevel = @MinimumStockLevel
                              WHERE Id = @ProductId;",
                            connection,
                            transaction))
                        {
                            command.Parameters.AddWithValue(
                                "@MinimumStockLevel",
                                minimumStockLevel);

                            command.Parameters.AddWithValue(
                                "@ProductId", productId);

                            if (command.ExecuteNonQuery() != 1)
                            {
                                throw new InvalidOperationException(
                                    "تعذر تحديث الحد الأدنى للمخزون.");
                            }
                        }

                        string oldValue = oldMinimumStockLevel.ToString(
                            "0.##",
                            System.Globalization.CultureInfo.InvariantCulture);

                        string newValue = minimumStockLevel.ToString(
                            "0.##",
                            System.Globalization.CultureInfo.InvariantCulture);

                        WriteProductAudit(
                            connection,
                            transaction,
                            currentUserId,
                            productId,
                            "UpdateMinimumStockLevel",
                            "تعديل الحد الأدنى للمخزون للصنف: " +
                            productName +
                            " - القيمة القديمة: " + oldValue +
                            " - القيمة الجديدة: " + newValue);

                        transaction.Commit();
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }
        }

        #endregion

        #region Archive Product

        public void ArchiveProduct(int currentUserId, int productId)
        {
            if (productId <= 0)
                throw new ArgumentException("الصنف المحدد غير صحيح.");

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                using (var transaction = connection.BeginTransaction())
                {
                    try
                    {
                        CheckPermission(currentUserId, "Products.Delete", "ليس لديك صلاحية أرشفة الأصناف.");

                        string productName;

                        using (var command = new SQLiteCommand(
                            "SELECT Name FROM Products WHERE Id = @Id;",
                            connection, transaction))
                        {
                            command.Parameters.AddWithValue("@Id", productId);

                            productName = Convert.ToString(
                                command.ExecuteScalar());

                            if (string.IsNullOrEmpty(productName))
                                throw new InvalidOperationException(
                                    "الصنف غير موجود.");
                        }

                        using (var command = new SQLiteCommand(
                            @"UPDATE Products
                              SET IsArchived = 1
                              WHERE Id = @Id AND IsArchived = 0;",
                            connection, transaction))
                        {
                            command.Parameters.AddWithValue("@Id", productId);

                            if (command.ExecuteNonQuery() == 0)
                                throw new InvalidOperationException(
                                    "الصنف مؤرشف بالفعل.");
                        }

                        WriteProductAudit(
                            connection,
                            transaction,
                            currentUserId,
                            productId,
                            "Archive",
                            "أرشفة الصنف: " + productName);

                        transaction.Commit();
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }
        }

        #endregion

        #region Delete Product

        public void DeleteProduct(int currentUserId, int productId)
        {
            if (productId <= 0)
                throw new ArgumentException("الصنف المحدد غير صحيح.");

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                using (var transaction = connection.BeginTransaction())
                {
                    try
                    {
                        CheckPermission(currentUserId, "Products.Delete", "ليس لديك صلاحية حذف الأصناف.");

                        string productName;

                        using (var command = new SQLiteCommand(
                            "SELECT Name FROM Products WHERE Id = @Id;",
                            connection, transaction))
                        {
                            command.Parameters.AddWithValue("@Id", productId);

                            productName = Convert.ToString(
                                command.ExecuteScalar());

                            if (string.IsNullOrEmpty(productName))
                                throw new InvalidOperationException(
                                    "الصنف غير موجود.");
                        }

                        using (var command = new SQLiteCommand(
                            @"SELECT
                                (SELECT COUNT(*) FROM Batches
                                 WHERE ProductId = @Id) +
                                (SELECT COUNT(*) FROM SalesInvoiceItems
                                 WHERE ProductId = @Id) +
                                (SELECT COUNT(*) FROM PurchaseInvoiceItems
                                 WHERE ProductId = @Id) +
                                (SELECT COUNT(*) FROM SalesReturnItems
                                 WHERE ProductId = @Id);",
                            connection, transaction))
                        {
                            command.Parameters.AddWithValue("@Id", productId);

                            if (Convert.ToInt32(command.ExecuteScalar()) > 0)
                            {
                                throw new InvalidOperationException(
                                    "لا يمكن حذف هذا الصنف نهائيًا لوجود تشغيلات أو " +
                                    "فواتير أو مرتجعات مرتبطة به. يمكنك أرشفته بدلًا من ذلك.");
                            }
                        }

                        using (var command = new SQLiteCommand(
                            "DELETE FROM ProductBarcodes WHERE ProductId = @Id;",
                            connection, transaction))
                        {
                            command.Parameters.AddWithValue("@Id", productId);
                            command.ExecuteNonQuery();
                        }

                        WriteProductAudit(
                            connection,
                            transaction,
                            currentUserId,
                            productId,
                            "Delete",
                            "حذف الصنف نهائيًا: " + productName);

                        using (var command = new SQLiteCommand(
                            "DELETE FROM Products WHERE Id = @Id;",
                            connection, transaction))
                        {
                            command.Parameters.AddWithValue("@Id", productId);
                            command.ExecuteNonQuery();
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
        }

        #endregion

        #region Audit

        private void WriteProductAudit(
            SQLiteConnection connection,
            SQLiteTransaction transaction,
            int userId,
            int productId,
            string actionType,
            string details)
        {
            string username;

            using (var command = new SQLiteCommand(
                "SELECT Username FROM Users WHERE Id = @UserId;",
                connection, transaction))
            {
                command.Parameters.AddWithValue("@UserId", userId);
                username = Convert.ToString(command.ExecuteScalar());
            }

            using (var command = new SQLiteCommand(
                @"INSERT INTO AuditLogs
                  (UserId, Username, ActionType, EntityType,
                   EntityId, Details, DeviceName, CreatedAt)
                  VALUES
                  (@UserId, @Username, @ActionType, 'Product',
                   @EntityId, @Details, @DeviceName, @CreatedAt);",
                connection, transaction))
            {
                command.Parameters.AddWithValue("@UserId", userId);
                command.Parameters.AddWithValue("@Username", username);
                command.Parameters.AddWithValue("@ActionType", actionType);
                command.Parameters.AddWithValue("@EntityId", productId);
                command.Parameters.AddWithValue("@Details", details);
                command.Parameters.AddWithValue("@DeviceName", Environment.MachineName);
                command.Parameters.AddWithValue(
                    "@CreatedAt",
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

                command.ExecuteNonQuery();
            }
        }

        #endregion
    }
}
