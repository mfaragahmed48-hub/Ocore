using System.Data.SQLite;

namespace Ocore.desktop.Data
{
    /// <summary>
    /// Schema for supplier balances, payments and payment allocations.
    /// Positive Amount means the pharmacy owes the supplier.
    /// Negative Amount means the supplier owes the pharmacy.
    /// </summary>
    public static class SupplierAccountSchema
    {
        public static void Ensure(SQLiteConnection connection)
        {
            if (connection == null)
                throw new System.ArgumentNullException(nameof(connection));

            const string sql = @"
CREATE TABLE IF NOT EXISTS SupplierAccountTransactions
(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    SupplierId INTEGER NOT NULL,
    TransactionType TEXT NOT NULL
        CHECK (TransactionType IN
            ('OpeningBalance', 'PurchaseInvoice', 'Payment', 'PurchaseReturn', 'Adjustment')),
    Amount REAL NOT NULL CHECK (Amount <> 0),
    ReferenceType TEXT NOT NULL DEFAULT '',
    ReferenceId INTEGER NULL,
    PaymentMethod TEXT NOT NULL DEFAULT ''
        CHECK (PaymentMethod IN ('', 'Cash', 'Card', 'InstaPay', 'BankTransfer')),
    ReferenceNumber TEXT NOT NULL DEFAULT '',
    Notes TEXT NOT NULL DEFAULT '',
    UserId INTEGER NOT NULL,
    TransactionDate TEXT NOT NULL,
    CreatedAt TEXT NOT NULL,
    FOREIGN KEY (SupplierId) REFERENCES Suppliers(Id),
    FOREIGN KEY (UserId) REFERENCES Users(Id)
);

CREATE INDEX IF NOT EXISTS IX_SupplierAccountTransactions_SupplierDate
ON SupplierAccountTransactions(SupplierId, TransactionDate, Id);

CREATE INDEX IF NOT EXISTS IX_SupplierAccountTransactions_Reference
ON SupplierAccountTransactions(ReferenceType, ReferenceId);

CREATE UNIQUE INDEX IF NOT EXISTS UX_SupplierAccountTransactions_PurchaseInvoice
ON SupplierAccountTransactions(ReferenceId)
WHERE TransactionType = 'PurchaseInvoice'
  AND ReferenceType = 'PurchaseInvoice'
  AND ReferenceId IS NOT NULL;

CREATE UNIQUE INDEX IF NOT EXISTS UX_SupplierAccountTransactions_PurchaseReturn
ON SupplierAccountTransactions(ReferenceId)
WHERE TransactionType = 'PurchaseReturn'
  AND ReferenceType = 'PurchaseReturn'
  AND ReferenceId IS NOT NULL;

CREATE UNIQUE INDEX IF NOT EXISTS UX_SupplierAccountTransactions_OpeningBalance
ON SupplierAccountTransactions(SupplierId)
WHERE TransactionType = 'OpeningBalance';

CREATE TABLE IF NOT EXISTS SupplierPaymentAllocations
(
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    PaymentTransactionId INTEGER NOT NULL,
    PurchaseInvoiceId INTEGER NOT NULL,
    Amount REAL NOT NULL CHECK (Amount > 0),
    CreatedAt TEXT NOT NULL,
    FOREIGN KEY (PaymentTransactionId)
        REFERENCES SupplierAccountTransactions(Id),
    FOREIGN KEY (PurchaseInvoiceId)
        REFERENCES PurchaseInvoices(Id),
    UNIQUE (PaymentTransactionId, PurchaseInvoiceId)
);

CREATE INDEX IF NOT EXISTS IX_SupplierPaymentAllocations_Invoice
ON SupplierPaymentAllocations(PurchaseInvoiceId);

CREATE INDEX IF NOT EXISTS IX_SupplierPaymentAllocations_Payment
ON SupplierPaymentAllocations(PaymentTransactionId);
";

            using (var command = new SQLiteCommand(sql, connection))
            {
                command.ExecuteNonQuery();
            }
        }
    }
}