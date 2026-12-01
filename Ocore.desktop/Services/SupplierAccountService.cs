using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Globalization;
using Ocore.desktop.Data;

namespace Ocore.desktop.Services
{
    /// <summary>
    /// Manages supplier account transactions.
    /// Positive account amounts mean the pharmacy owes the supplier.
    /// Negative account amounts mean the supplier owes the pharmacy.
    /// </summary>
    public class SupplierAccountService
    {
        private readonly string connectionString;

        public SupplierAccountService()
        {
            var database = new DatabaseManager();
            database.InitializeDatabase();

            connectionString =
                "Data Source=" + database.GetDatabasePath() + ";Version=3;";
        }

        public sealed class PaymentAllocationRequest
        {
            public int PurchaseInvoiceId { get; set; }
            public double Amount { get; set; }
        }

        public sealed class OutstandingInvoice
        {
            public int PurchaseInvoiceId { get; set; }
            public string InvoiceNumber { get; set; }
            public DateTime InvoiceDate { get; set; }
            public double InvoiceTotal { get; set; }
            public double PaidAmount { get; set; }
            public double OutstandingAmount { get; set; }
        }

        public sealed class StatementRow
        {
            public int Id { get; set; }
            public DateTime TransactionDate { get; set; }
            public string TransactionType { get; set; }
            public string Description { get; set; }
            public string ReferenceNumber { get; set; }
            public string PaymentMethod { get; set; }
            public double Debit { get; set; }
            public double Credit { get; set; }
            public double RunningBalance { get; set; }
            public string Notes { get; set; }
        }

        private static double RoundMoney(double value)
        {
            return Math.Round(value, 2, MidpointRounding.AwayFromZero);
        }

        private static bool IsInvalidNumber(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value);
        }

        private static string FormatDate(DateTime value)
        {
            if (value == DateTime.MinValue)
                throw new ArgumentException("التاريخ المحدد غير صحيح.");

            return value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        private static void ValidatePositiveId(int id, string message)
        {
            if (id <= 0)
                throw new ArgumentException(message);
        }

        private static void ValidateSupplier(
            SQLiteConnection connection,
            SQLiteTransaction transaction,
            int supplierId)
        {
            using (var command = new SQLiteCommand(
                "SELECT COUNT(*) FROM Suppliers WHERE Id = @SupplierId;",
                connection,
                transaction))
            {
                command.Parameters.AddWithValue("@SupplierId", supplierId);

                if (Convert.ToInt32(command.ExecuteScalar()) == 0)
                    throw new InvalidOperationException("المورد غير موجود.");
            }
        }

        private static string GetActiveUserRole(
            SQLiteConnection connection,
            SQLiteTransaction transaction,
            int userId,
            string requiredPermission)
        {
            const string sql = @"
                SELECT u.Role
                FROM Users u
                INNER JOIN Roles r ON r.RoleCode = u.Role
                INNER JOIN Permissions p ON p.PermissionCode = @PermissionCode
                LEFT JOIN RolePermissions rp
                    ON rp.RoleId = r.Id
                   AND rp.PermissionId = p.Id
                LEFT JOIN UserPermissions up
                    ON up.UserId = u.Id
                   AND up.PermissionId = p.Id
                WHERE u.Id = @UserId
                  AND u.IsActive = 1
                  AND COALESCE(up.IsAllowed, rp.IsAllowed, 0) = 1
                LIMIT 1;";

            using (var command = new SQLiteCommand(sql, connection, transaction))
            {
                command.Parameters.AddWithValue("@UserId", userId);
                command.Parameters.AddWithValue("@PermissionCode", requiredPermission);

                object result = command.ExecuteScalar();

                if (result == null || result == DBNull.Value)
                    throw new UnauthorizedAccessException(
                        requiredPermission == "Purchases.View"
                            ? "ليس لديك صلاحية عرض حسابات الموردين."
                            : "ليس لديك صلاحية إدارة حسابات الموردين.");

                return Convert.ToString(result);
            }
        }

        /// <summary>
        /// Adds the supplier's opening balance once.
        /// Positive = payable to supplier; negative = supplier credit.
        /// </summary>
        public int SetOpeningBalance(
            int userId,
            int supplierId,
            double amount,
            DateTime transactionDate,
            string notes)
        {
            ValidatePositiveId(userId, "رقم المستخدم غير صحيح.");
            ValidatePositiveId(supplierId, "رقم المورد غير صحيح.");

            amount = RoundMoney(amount);

            if (IsInvalidNumber(amount) || amount == 0)
                throw new ArgumentException("الرصيد الافتتاحي يجب أن يكون مبلغًا غير صفري.");

            string dateText = FormatDate(transactionDate);
            string safeNotes = (notes ?? string.Empty).Trim();
            string createdAt = FormatDate(DateTime.Now);

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                using (var transaction = connection.BeginTransaction(IsolationLevel.Serializable))
                {
                    try
                    {
                        GetActiveUserRole(
                            connection, transaction, userId, "Purchases.Create");
                        ValidateSupplier(connection, transaction, supplierId);

                        using (var existsCommand = new SQLiteCommand(@"
                            SELECT COUNT(*)
                            FROM SupplierAccountTransactions
                            WHERE SupplierId = @SupplierId
                              AND TransactionType = 'OpeningBalance';",
                            connection, transaction))
                        {
                            existsCommand.Parameters.AddWithValue("@SupplierId", supplierId);

                            if (Convert.ToInt32(existsCommand.ExecuteScalar()) > 0)
                                throw new InvalidOperationException(
                                    "تم تسجيل الرصيد الافتتاحي لهذا المورد من قبل. استخدم حركة تسوية بدلًا منه.");
                        }

                        int transactionId;

                        using (var command = new SQLiteCommand(@"
                            INSERT INTO SupplierAccountTransactions
                            (
                                SupplierId, TransactionType, Amount,
                                ReferenceType, ReferenceId, PaymentMethod,
                                ReferenceNumber, Notes, UserId,
                                TransactionDate, CreatedAt
                            )
                            VALUES
                            (
                                @SupplierId, 'OpeningBalance', @Amount,
                                'OpeningBalance', NULL, '',
                                '', @Notes, @UserId,
                                @TransactionDate, @CreatedAt
                            );

                            SELECT last_insert_rowid();",
                            connection, transaction))
                        {
                            command.Parameters.AddWithValue("@SupplierId", supplierId);
                            command.Parameters.AddWithValue("@Amount", amount);
                            command.Parameters.AddWithValue("@Notes", safeNotes);
                            command.Parameters.AddWithValue("@UserId", userId);
                            command.Parameters.AddWithValue("@TransactionDate", dateText);
                            command.Parameters.AddWithValue("@CreatedAt", createdAt);

                            transactionId = Convert.ToInt32(command.ExecuteScalar());
                        }

                        transaction.Commit();
                        return transactionId;
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }
        }

        /// <summary>
        /// Records a supplier payment. When allocations are omitted or empty,
        /// the payment is allocated FIFO to the oldest outstanding invoices.
        /// Any remaining amount stays as supplier advance credit.
        /// </summary>
        public int RecordPayment(
            int userId,
            int supplierId,
            double amount,
            string paymentMethod,
            DateTime paymentDate,
            string referenceNumber,
            string notes,
            IList<PaymentAllocationRequest> allocations = null)
        {
            ValidatePositiveId(userId, "رقم المستخدم غير صحيح.");
            ValidatePositiveId(supplierId, "رقم المورد غير صحيح.");

            amount = RoundMoney(amount);

            if (IsInvalidNumber(amount) || amount <= 0)
                throw new ArgumentException("قيمة الدفعة يجب أن تكون أكبر من صفر.");

            paymentMethod = (paymentMethod ?? string.Empty).Trim();

            if (paymentMethod != "Cash" &&
                paymentMethod != "Card" &&
                paymentMethod != "InstaPay" &&
                paymentMethod != "BankTransfer")
            {
                throw new ArgumentException("وسيلة الدفع غير صحيحة.");
            }

            string dateText = FormatDate(paymentDate);
            string createdAt = FormatDate(DateTime.Now);
            string safeReference = (referenceNumber ?? string.Empty).Trim();
            string safeNotes = (notes ?? string.Empty).Trim();

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                using (var transaction = connection.BeginTransaction(IsolationLevel.Serializable))
                {
                    try
                    {
                        GetActiveUserRole(
                            connection, transaction, userId, "Purchases.Create");
                        ValidateSupplier(connection, transaction, supplierId);

                        int paymentTransactionId;

                        using (var command = new SQLiteCommand(@"
                            INSERT INTO SupplierAccountTransactions
                            (
                                SupplierId, TransactionType, Amount,
                                ReferenceType, ReferenceId, PaymentMethod,
                                ReferenceNumber, Notes, UserId,
                                TransactionDate, CreatedAt
                            )
                            VALUES
                            (
                                @SupplierId, 'Payment', @Amount,
                                'Payment', NULL, @PaymentMethod,
                                @ReferenceNumber, @Notes, @UserId,
                                @TransactionDate, @CreatedAt
                            );

                            SELECT last_insert_rowid();",
                            connection, transaction))
                        {
                            command.Parameters.AddWithValue("@SupplierId", supplierId);
                            command.Parameters.AddWithValue("@Amount", -amount);
                            command.Parameters.AddWithValue("@PaymentMethod", paymentMethod);
                            command.Parameters.AddWithValue("@ReferenceNumber", safeReference);
                            command.Parameters.AddWithValue("@Notes", safeNotes);
                            command.Parameters.AddWithValue("@UserId", userId);
                            command.Parameters.AddWithValue("@TransactionDate", dateText);
                            command.Parameters.AddWithValue("@CreatedAt", createdAt);

                            paymentTransactionId = Convert.ToInt32(command.ExecuteScalar());
                        }

                        if (allocations == null || allocations.Count == 0)
                        {
                            AllocatePaymentFifo(
                                connection,
                                transaction,
                                paymentTransactionId,
                                supplierId,
                                amount,
                                createdAt);
                        }
                        else
                        {
                            AllocatePaymentManually(
                                connection,
                                transaction,
                                paymentTransactionId,
                                supplierId,
                                amount,
                                allocations,
                                createdAt);
                        }

                        transaction.Commit();
                        return paymentTransactionId;
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }
        }

        private static void AllocatePaymentFifo(
            SQLiteConnection connection,
            SQLiteTransaction transaction,
            int paymentTransactionId,
            int supplierId,
            double paymentAmount,
            string createdAt)
        {
            var invoices = GetOutstandingInvoicesInternal(
                connection, transaction, supplierId);

            double remainingPayment = RoundMoney(paymentAmount);

            foreach (var invoice in invoices)
            {
                if (remainingPayment <= 0.009)
                    break;

                double allocationAmount = RoundMoney(
                    Math.Min(remainingPayment, invoice.OutstandingAmount));

                if (allocationAmount <= 0)
                    continue;

                InsertAllocation(
                    connection,
                    transaction,
                    paymentTransactionId,
                    invoice.PurchaseInvoiceId,
                    allocationAmount,
                    createdAt);

                remainingPayment = RoundMoney(remainingPayment - allocationAmount);
            }
        }

        private static void AllocatePaymentManually(
            SQLiteConnection connection,
            SQLiteTransaction transaction,
            int paymentTransactionId,
            int supplierId,
            double paymentAmount,
            IList<PaymentAllocationRequest> allocations,
            string createdAt)
        {
            var outstandingByInvoice = new Dictionary<int, double>();

            foreach (var invoice in GetOutstandingInvoicesInternal(
                connection, transaction, supplierId))
            {
                outstandingByInvoice[invoice.PurchaseInvoiceId] =
                    invoice.OutstandingAmount;
            }

            var aggregated = new Dictionary<int, double>();

            foreach (var allocation in allocations)
            {
                if (allocation == null || allocation.PurchaseInvoiceId <= 0)
                    throw new ArgumentException("يوجد توزيع دفعة على فاتورة غير صحيح.");

                if (IsInvalidNumber(allocation.Amount) || allocation.Amount <= 0)
                    throw new ArgumentException("قيمة توزيع الدفعة يجب أن تكون أكبر من صفر.");

                double current;
                aggregated.TryGetValue(allocation.PurchaseInvoiceId, out current);
                aggregated[allocation.PurchaseInvoiceId] =
                    RoundMoney(current + allocation.Amount);
            }

            double totalAllocated = 0;

            foreach (var pair in aggregated)
            {
                double outstanding;

                if (!outstandingByInvoice.TryGetValue(pair.Key, out outstanding))
                    throw new InvalidOperationException(
                        "إحدى الفواتير المحددة غير مستحقة أو لا تخص هذا المورد.");

                if (pair.Value - outstanding > 0.009)
                    throw new InvalidOperationException(
                        "قيمة التوزيع أكبر من المتبقي على إحدى الفواتير.");

                totalAllocated = RoundMoney(totalAllocated + pair.Value);
            }

            if (totalAllocated - paymentAmount > 0.009)
                throw new InvalidOperationException(
                    "إجمالي التوزيعات أكبر من قيمة الدفعة.");

            foreach (var pair in aggregated)
            {
                InsertAllocation(
                    connection,
                    transaction,
                    paymentTransactionId,
                    pair.Key,
                    pair.Value,
                    createdAt);
            }
        }

        private static void InsertAllocation(
            SQLiteConnection connection,
            SQLiteTransaction transaction,
            int paymentTransactionId,
            int purchaseInvoiceId,
            double amount,
            string createdAt)
        {
            using (var command = new SQLiteCommand(@"
                INSERT INTO SupplierPaymentAllocations
                (
                    PaymentTransactionId,
                    PurchaseInvoiceId,
                    Amount,
                    CreatedAt
                )
                VALUES
                (
                    @PaymentTransactionId,
                    @PurchaseInvoiceId,
                    @Amount,
                    @CreatedAt
                );",
                connection, transaction))
            {
                command.Parameters.AddWithValue("@PaymentTransactionId", paymentTransactionId);
                command.Parameters.AddWithValue("@PurchaseInvoiceId", purchaseInvoiceId);
                command.Parameters.AddWithValue("@Amount", RoundMoney(amount));
                command.Parameters.AddWithValue("@CreatedAt", createdAt);
                command.ExecuteNonQuery();
            }
        }

        private static List<OutstandingInvoice> GetOutstandingInvoicesInternal(
            SQLiteConnection connection,
            SQLiteTransaction transaction,
            int supplierId)
        {
            var result = new List<OutstandingInvoice>();

            using (var command = new SQLiteCommand(@"
                SELECT
                    pi.Id,
                    pi.InvoiceNumber,
                    COALESCE(
                        NULLIF(pi.InvoiceDate, ''),
                        substr(pi.CreatedAt, 1, 10)
                    ) AS EffectiveInvoiceDate,
                    pi.Total,
                    COALESCE((
                        SELECT SUM(a.Amount)
                        FROM SupplierPaymentAllocations a
                        INNER JOIN SupplierAccountTransactions payment
                            ON payment.Id = a.PaymentTransactionId
                        WHERE a.PurchaseInvoiceId = pi.Id
                          AND payment.SupplierId = pi.SupplierId
                          AND payment.TransactionType = 'Payment'
                    ), 0) AS PaidAmount
                FROM PurchaseInvoices pi
                WHERE pi.SupplierId = @SupplierId
                  AND pi.Status = 'Completed'
                ORDER BY date(COALESCE(
                    NULLIF(pi.InvoiceDate, ''),
                    substr(pi.CreatedAt, 1, 10)
                )), pi.Id;",
                connection, transaction))
            {
                command.Parameters.AddWithValue("@SupplierId", supplierId);

                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        double total = RoundMoney(Convert.ToDouble(reader["Total"]));
                        double paid = RoundMoney(Convert.ToDouble(reader["PaidAmount"]));
                        double outstanding = RoundMoney(Math.Max(0, total - paid));

                        if (outstanding <= 0.009)
                            continue;

                        DateTime invoiceDate;
                        DateTime.TryParse(
                            Convert.ToString(reader["EffectiveInvoiceDate"]),
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.None,
                            out invoiceDate);

                        result.Add(new OutstandingInvoice
                        {
                            PurchaseInvoiceId = Convert.ToInt32(reader["Id"]),
                            InvoiceNumber = Convert.ToString(reader["InvoiceNumber"]),
                            InvoiceDate = invoiceDate,
                            InvoiceTotal = total,
                            PaidAmount = paid,
                            OutstandingAmount = outstanding
                        });
                    }
                }
            }

            return result;
        }

        public List<OutstandingInvoice> GetOutstandingInvoices(
            int userId,
            int supplierId)
        {
            ValidatePositiveId(userId, "رقم المستخدم غير صحيح.");
            ValidatePositiveId(supplierId, "رقم المورد غير صحيح.");

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                using (var transaction = connection.BeginTransaction())
                {
                    try
                    {
                        GetActiveUserRole(
                            connection, transaction, userId, "Purchases.View");
                        ValidateSupplier(connection, transaction, supplierId);

                        var result = GetOutstandingInvoicesInternal(
                            connection, transaction, supplierId);

                        transaction.Commit();
                        return result;
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }
        }

        public double GetSupplierBalance(int userId, int supplierId)
        {
            ValidatePositiveId(userId, "رقم المستخدم غير صحيح.");
            ValidatePositiveId(supplierId, "رقم المورد غير صحيح.");

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                using (var transaction = connection.BeginTransaction())
                {
                    try
                    {
                        GetActiveUserRole(
                            connection, transaction, userId, "Purchases.View");
                        ValidateSupplier(connection, transaction, supplierId);

                        using (var command = new SQLiteCommand(@"
                            SELECT COALESCE(SUM(Amount), 0)
                            FROM SupplierAccountTransactions
                            WHERE SupplierId = @SupplierId;",
                            connection, transaction))
                        {
                            command.Parameters.AddWithValue("@SupplierId", supplierId);

                            double balance = RoundMoney(
                                Convert.ToDouble(command.ExecuteScalar()));

                            transaction.Commit();
                            return balance;
                        }
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }
        }

        public List<StatementRow> GetStatement(
            int userId,
            int supplierId,
            DateTime? fromDate = null,
            DateTime? toDate = null)
        {
            ValidatePositiveId(userId, "رقم المستخدم غير صحيح.");
            ValidatePositiveId(supplierId, "رقم المورد غير صحيح.");

            if (fromDate.HasValue && toDate.HasValue &&
                fromDate.Value.Date > toDate.Value.Date)
            {
                throw new ArgumentException("تاريخ البداية يجب أن يكون قبل تاريخ النهاية.");
            }

            var result = new List<StatementRow>();

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();

                using (var transaction = connection.BeginTransaction())
                {
                    try
                    {
                        GetActiveUserRole(
                            connection, transaction, userId, "Purchases.View");
                        ValidateSupplier(connection, transaction, supplierId);

                        string sql = @"
                            SELECT
                                Id,
                                TransactionDate,
                                TransactionType,
                                ReferenceNumber,
                                PaymentMethod,
                                ReferenceType,
                                Amount,
                                Notes,
                                ReferenceId,
                                CASE WHEN TransactionType = 'PurchaseInvoice' THEN COALESCE((
                                    SELECT SUM(ABS(payment.Amount))
                                    FROM SupplierAccountTransactions payment
                                    WHERE payment.SupplierId = SupplierAccountTransactions.SupplierId
                                      AND payment.TransactionType = 'Payment'
                                      AND payment.ReferenceType = 'PurchaseInvoicePayment'
                                      AND payment.ReferenceId = SupplierAccountTransactions.ReferenceId
                                ), 0) ELSE 0 END AS InvoicePaidAmount,
                                CASE WHEN TransactionType = 'PurchaseInvoice' THEN COALESCE((
                                    SELECT MAX(payment.PaymentMethod)
                                    FROM SupplierAccountTransactions payment
                                    WHERE payment.SupplierId = SupplierAccountTransactions.SupplierId
                                      AND payment.TransactionType = 'Payment'
                                      AND payment.ReferenceType = 'PurchaseInvoicePayment'
                                      AND payment.ReferenceId = SupplierAccountTransactions.ReferenceId
                                ), '') ELSE '' END AS InvoicePaymentMethod,
                                CASE WHEN TransactionType = 'Payment'
                                  AND ReferenceType = 'PurchaseInvoicePayment'
                                  THEN COALESCE((SELECT Total FROM PurchaseInvoices
                                    WHERE Id = SupplierAccountTransactions.ReferenceId), 0)
                                  ELSE 0 END AS RelatedInvoiceTotal
                            FROM SupplierAccountTransactions
                            WHERE SupplierId = @SupplierId
                              AND (@FromDate IS NULL OR date(TransactionDate) >= date(@FromDate))
                              AND (@ToDate IS NULL OR date(TransactionDate) <= date(@ToDate))
                            ORDER BY date(TransactionDate), TransactionDate, Id;";

                        using (var command = new SQLiteCommand(sql, connection, transaction))
                        {
                            command.Parameters.AddWithValue("@SupplierId", supplierId);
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

                            double runningBalance = 0;

                            if (fromDate.HasValue)
                            {
                                using (var openingBalanceCommand = new SQLiteCommand(@"
                                    SELECT COALESCE(SUM(Amount), 0)
                                    FROM SupplierAccountTransactions
                                    WHERE SupplierId = @SupplierId
                                      AND date(TransactionDate) < date(@FromDate);",
                                    connection, transaction))
                                {
                                    openingBalanceCommand.Parameters.AddWithValue("@SupplierId", supplierId);
                                    openingBalanceCommand.Parameters.AddWithValue(
                                        "@FromDate",
                                        fromDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                                    runningBalance = RoundMoney(
                                        Convert.ToDouble(openingBalanceCommand.ExecuteScalar()));
                                }
                            }

                            using (var reader = command.ExecuteReader())
                            {
                                while (reader.Read())
                                {
                                    double amount = RoundMoney(Convert.ToDouble(reader["Amount"]));
                                    string type = Convert.ToString(reader["TransactionType"]);
                                    string referenceType = Convert.ToString(reader["ReferenceType"]);

                                    // إخفاء صف الدفعة التلقائية عند سداد الفاتورة بالكامل؛ أثرها يظهر في صف الفاتورة.
                                    if (type == "Payment" &&
                                        string.Equals(referenceType, "PurchaseInvoicePayment",
                                            StringComparison.OrdinalIgnoreCase))
                                    {
                                        double relatedInvoiceTotal = RoundMoney(
                                            Convert.ToDouble(reader["RelatedInvoiceTotal"]));
                                        if (relatedInvoiceTotal > 0 &&
                                            Math.Abs(amount) + 0.009 >= relatedInvoiceTotal)
                                            continue;
                                    }

                                    double displayedDebit = amount < 0 ? Math.Abs(amount) : 0;
                                    double displayedCredit = amount > 0 ? amount : 0;
                                    double balanceChange = amount;
                                    string description = GetTransactionDescription(type, amount, referenceType);
                                    string paymentMethod = Convert.ToString(reader["PaymentMethod"]);

                                    if (type == "PurchaseInvoice" && amount > 0)
                                    {
                                        double invoicePaidAmount = RoundMoney(
                                            Convert.ToDouble(reader["InvoicePaidAmount"]));
                                        if (invoicePaidAmount > 0 && invoicePaidAmount + 0.009 >= amount)
                                        {
                                            displayedDebit = invoicePaidAmount;
                                            displayedCredit = amount;
                                            balanceChange = RoundMoney(amount - invoicePaidAmount);
                                            description = "فاتورة شراء مدفوعة بالكامل";
                                            string invoicePaymentMethod = Convert.ToString(reader["InvoicePaymentMethod"]);
                                            if (!string.IsNullOrWhiteSpace(invoicePaymentMethod))
                                                paymentMethod = invoicePaymentMethod;
                                        }
                                    }

                                    runningBalance = RoundMoney(runningBalance + balanceChange);

                                    DateTime transactionDate;
                                    DateTime.TryParse(
                                        Convert.ToString(reader["TransactionDate"]),
                                        CultureInfo.InvariantCulture,
                                        DateTimeStyles.None,
                                        out transactionDate);

                                    result.Add(new StatementRow
                                    {
                                        Id = Convert.ToInt32(reader["Id"]),
                                        TransactionDate = transactionDate,
                                        TransactionType = type,
                                        Description = description,
                                        ReferenceNumber = Convert.ToString(reader["ReferenceNumber"]),
                                        PaymentMethod = paymentMethod,
                                        Debit = displayedDebit,
                                        Credit = displayedCredit,
                                        RunningBalance = runningBalance,
                                        Notes = Convert.ToString(reader["Notes"])
                                    });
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

            // تم حساب الرصيد الجاري بترتيب زمني تصاعدي لضمان صحة كل رصيد؛
            // نعكس الصفوف بعد اكتمال الحساب لعرض أحدث العمليات أولاً.
            result.Reverse();

            return result;
        }

        private static string GetTransactionDescription(
            string transactionType,
            double amount,
            string referenceType)
        {
            switch (transactionType)
            {
                case "OpeningBalance":
                    return "رصيد افتتاحي";
                case "PurchaseInvoice":
                    return "فاتورة شراء";
                case "Payment":
                    if (string.Equals(
                        referenceType,
                        "PurchaseReturnRefund",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        return "استرداد نقدي من المورد";
                    }

                    return amount > 0
                        ? "استرداد من المورد"
                        : "دفعة للمورد";
                case "PurchaseReturn":
                    return "مرتجع مشتريات";
                case "Adjustment":
                    return "تسوية حساب";
                default:
                    return transactionType ?? string.Empty;
            }
        }
    }
}
