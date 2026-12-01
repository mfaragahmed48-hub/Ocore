
using System;
using System.Collections.Generic;

namespace Ocore.desktop.Models
{
    public class SaleInvoiceDetails
    {
        public long Id { get; set; }

        public string InvoiceNumber { get; set; }

        public string EmployeeName { get; set; }

        public string CustomerName { get; set; }

        public string Status { get; set; }

        public DateTime CreatedAt { get; set; }

        // إجمالي الأصناف قبل الخصم
        public double Subtotal { get; set; }

        // بيانات الخصم
        public string DiscountType { get; set; }

        public double DiscountValue { get; set; }

        public double DiscountAmount { get; set; }

        // إجمالي القيمة الخاضعة للضريبة بعد الخصم
        public double TaxableAmount { get; set; }

        // ضريبة القيمة المضافة
        public double VatAmount { get; set; }

        // ضريبة الجدول
        public double ScheduleTaxAmount { get; set; }

        // إجمالي الضرائب
        public double TaxTotal { get; set; }

        // حالة حساب الضريبة
        public string TaxStatus { get; set; }

        // صافي الفاتورة بعد الخصم والضرائب
        public double NetTotal { get; set; }

        // إجمالي المدفوع والمتبقي
        public double PaidAmount { get; set; }

        public double RemainingAmount { get; set; }

        public string PaymentStatus { get; set; }

        public bool IsDelivery { get; set; }
        public double DeliveryFee { get; set; }
        public string DeliveryCustomerName { get; set; }
        public string DeliveryPhone { get; set; }
        public string DeliveryAddress { get; set; }

        // التوافق مع الفواتير القديمة
        public double Total { get; set; }

        public List<SaleInvoiceItem> Items { get; set; }

        public List<SaleInvoicePaymentDetails> Payments { get; set; }

        public SaleInvoiceDetails()
        {
            InvoiceNumber = string.Empty;
            EmployeeName = string.Empty;
            CustomerName = string.Empty;
            Status = string.Empty;
            DiscountType = string.Empty;
            TaxStatus = string.Empty;
            PaymentStatus = string.Empty;
            DeliveryCustomerName = string.Empty;
            DeliveryPhone = string.Empty;
            DeliveryAddress = string.Empty;

            Items = new List<SaleInvoiceItem>();
            Payments = new List<SaleInvoicePaymentDetails>();
        }
    }

    public class SaleInvoicePaymentDetails
    {
        public long Id { get; set; }

        public string PaymentMethod { get; set; }

        public double Amount { get; set; }

        public string ReferenceNumber { get; set; }

        public string Notes { get; set; }

        public DateTime CreatedAt { get; set; }

        public SaleInvoicePaymentDetails()
        {
            PaymentMethod = string.Empty;
            ReferenceNumber = string.Empty;
            Notes = string.Empty;
        }
    }
}
