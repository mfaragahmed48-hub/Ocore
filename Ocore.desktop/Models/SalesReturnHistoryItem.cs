namespace Ocore.desktop.Models
{
    public class SalesReturnHistoryItem
    {
        public int Id { get; set; }

        public string ReturnNumber { get; set; }

        public string InvoiceNumber { get; set; }

        public string EmployeeName { get; set; }

        // إجمالي قيمة الأصناف المرتجعة قبل الخصم والضريبة.
        public double Total { get; set; }

        // صافي القيمة المحاسبية للمرتجع بعد الخصم والضريبة.
        public double AccountingTotal { get; set; }

        // المبلغ الذي تم رده فعليًا إلى العميل.
        public double RefundAmount { get; set; }

        public string RefundPaymentMethod { get; set; }

        public string RefundPaymentMethodDisplay
        {
            get
            {
                if (RefundAmount <= 0 || string.IsNullOrWhiteSpace(RefundPaymentMethod))
                    return "—";

                switch (RefundPaymentMethod.Trim())
                {
                    case "Cash": return "نقدي";
                    case "Card": return "بطاقة";
                    case "InstaPay": return "إنستا باي";
                    case "Transfer": return "تحويل";
                    default: return RefundPaymentMethod;
                }
            }
        }

        public string Reason { get; set; }

        public string Status { get; set; }

        public string CreatedAt { get; set; }
    }
}