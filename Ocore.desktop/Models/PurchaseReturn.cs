using System;
using System.Collections.Generic;

namespace Ocore.desktop.Models
{
    /// <summary>
    /// Represents a completed purchase return linked to its original purchase invoice.
    /// </summary>
    public class PurchaseReturn
    {
        public int Id { get; set; }

        public string ReturnNumber { get; set; } = string.Empty;

        public int PurchaseInvoiceId { get; set; }

        public string PurchaseInvoiceNumber { get; set; } = string.Empty;

        public int SupplierId { get; set; }

        public string SupplierName { get; set; } = string.Empty;

        public int UserId { get; set; }

        public double Total { get; set; }

        public double PaidAmount { get; set; }

        /// <summary>
        /// Cash, Card, InstaPay, or BankTransfer.
        /// An empty value is used when no cash refund is paid immediately.
        /// </summary>
        public string PaymentMethod { get; set; } = string.Empty;

        public string Reason { get; set; } = string.Empty;

        public string Status { get; set; } = "Completed";

        public DateTime ReturnDate { get; set; } = DateTime.Today;

        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public List<PurchaseReturnItem> Items { get; set; }
            = new List<PurchaseReturnItem>();
    }
}
