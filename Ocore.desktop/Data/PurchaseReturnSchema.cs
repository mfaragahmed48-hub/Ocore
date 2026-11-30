
using System;
using System.Data.SQLite;

namespace Ocore.desktop.Data
{
    /// <summary>
    /// Schema for purchase returns. A return is always linked to an original
    /// purchase invoice and each returned line points to its original purchase
    /// item, batch and inventory cost layer.
    /// </summary>
    public static class PurchaseReturnSchema
    {
        public static void Ensure(SQLiteConnection connection)
        {
            if (connection == null)
                throw new ArgumentNullException(nameof(connection));

            const string sql = @"
CREATE TABLE IF NOT EXISTS PurchaseReturns
(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    ReturnNumber TEXT NOT NULL UNIQUE,
    PurchaseInvoiceId INTEGER NOT NULL,
    SupplierId INTEGER NOT NULL,
    UserId INTEGER NOT NULL,
    Total REAL NOT NULL DEFAULT 0 CHECK (Total >= 0),
    PaidAmount REAL NOT NULL DEFAULT 0
        CHECK (PaidAmount >= 0 AND PaidAmount <= Total + 0.00000001),
    PaymentMethod TEXT NOT NULL DEFAULT ''
        CHECK (PaymentMethod IN ('', 'Cash', 'Card', 'InstaPay', 'BankTransfer')),
    Reason TEXT NOT NULL DEFAULT '',
    Status TEXT NOT NULL DEFAULT 'Completed'
        CHECK (Status IN ('Completed')),
    ReturnDate TEXT NOT NULL,
    CreatedAt TEXT NOT NULL,
    FOREIGN KEY (PurchaseInvoiceId) REFERENCES PurchaseInvoices(Id),
    FOREIGN KEY (SupplierId) REFERENCES Suppliers(Id),
    FOREIGN KEY (UserId) REFERENCES Users(Id)
);

CREATE INDEX IF NOT EXISTS IX_PurchaseReturns_PurchaseInvoiceId
ON PurchaseReturns(PurchaseInvoiceId);

CREATE INDEX IF NOT EXISTS IX_PurchaseReturns_SupplierDate
ON PurchaseReturns(SupplierId, ReturnDate, Id);

CREATE TABLE IF NOT EXISTS PurchaseReturnItems
(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    ReturnId INTEGER NOT NULL,
    PurchaseInvoiceItemId INTEGER NOT NULL,
    ProductId INTEGER NOT NULL,
    BatchId INTEGER NOT NULL,
    CostLayerId INTEGER NOT NULL,
    ItemName TEXT NOT NULL,
    BatchNumber TEXT NOT NULL DEFAULT '',
    ExpiryDate TEXT NOT NULL DEFAULT '',
    PaidPackageQuantity REAL NOT NULL DEFAULT 0
        CHECK (PaidPackageQuantity >= 0),
    FreePackageQuantity REAL NOT NULL DEFAULT 0
        CHECK (FreePackageQuantity >= 0),
    PackageQuantity REAL NOT NULL
        CHECK (PackageQuantity > 0),
    UnitCost REAL NOT NULL CHECK (UnitCost >= 0),
    RefundAmount REAL NOT NULL DEFAULT 0 CHECK (RefundAmount >= 0),
    CHECK (ABS(PackageQuantity -
        (PaidPackageQuantity + FreePackageQuantity)) <= 0.00000001),
    CHECK (PaidPackageQuantity > 0 OR FreePackageQuantity > 0),
    FOREIGN KEY (ReturnId) REFERENCES PurchaseReturns(Id),
    FOREIGN KEY (PurchaseInvoiceItemId) REFERENCES PurchaseInvoiceItems(Id),
    FOREIGN KEY (ProductId) REFERENCES Products(Id),
    FOREIGN KEY (BatchId) REFERENCES Batches(Id),
    FOREIGN KEY (CostLayerId) REFERENCES InventoryCostLayers(Id),
    UNIQUE (ReturnId, PurchaseInvoiceItemId)
);

CREATE INDEX IF NOT EXISTS IX_PurchaseReturnItems_ReturnId
ON PurchaseReturnItems(ReturnId);

CREATE INDEX IF NOT EXISTS IX_PurchaseReturnItems_PurchaseItem
ON PurchaseReturnItems(PurchaseInvoiceItemId);

CREATE INDEX IF NOT EXISTS IX_PurchaseReturnItems_CostLayer
ON PurchaseReturnItems(CostLayerId);
";

            using (var command = new SQLiteCommand(sql, connection))
            {
                command.ExecuteNonQuery();
            }
        }
    }
}
