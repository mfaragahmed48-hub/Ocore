using System;
using System.Globalization;
using System.Windows.Controls;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Ocore.desktop.Models;

namespace Ocore.desktop.Views
{
    public partial class DeliveryReceiptPreviewWindow : Window
    {
        private readonly SaleInvoiceDetails invoice;
        private readonly PharmacySettings settings;
        private FlowDocument receiptDocument;

        public DeliveryReceiptPreviewWindow(SaleInvoiceDetails selectedInvoice, PharmacySettings pharmacySettings)
        {
            InitializeComponent();

            invoice = selectedInvoice ?? throw new ArgumentNullException(nameof(selectedInvoice));
            settings = pharmacySettings ?? throw new ArgumentNullException(nameof(pharmacySettings));

            if (!invoice.IsDelivery)
                throw new InvalidOperationException("الفاتورة المحددة ليست فاتورة توصيل.");

            receiptDocument = BuildReceiptDocument();
            ReceiptDocumentViewer.Document = receiptDocument;
        }

        private FlowDocument BuildReceiptDocument()
        {
            var document = new FlowDocument
            {
                PageWidth = 280,
                PageHeight = 900,
                PagePadding = new Thickness(8),
                ColumnWidth = 280,
                FlowDirection = FlowDirection.RightToLeft,
                FontFamily = new FontFamily("Tahoma"),
                FontSize = 11,
                TextAlignment = TextAlignment.Right
            };

            AddLine(document, settings.PharmacyName, 17, true, TextAlignment.Center);
            AddLine(document, settings.Address, 10, false, TextAlignment.Center);
            AddLine(document, settings.Phone, 10, false, TextAlignment.Center);
            AddLine(document, "إيصال توصيل", 15, true, TextAlignment.Center);
            AddLine(document, "رقم الفاتورة: " + invoice.InvoiceNumber, 10, true);
            AddLine(document, "التاريخ: " + invoice.CreatedAt.ToString("dd/MM/yyyy HH:mm"), 10);
            AddLine(document, "العميل: " + invoice.DeliveryCustomerName, 11, true);
            AddLine(document, "الهاتف: " + invoice.DeliveryPhone, 10);
            AddLine(document, "العنوان: " + invoice.DeliveryAddress, 10);
            AddLine(document, "----------------------------------------", 10, false, TextAlignment.Center);

            foreach (SaleInvoiceItem item in invoice.Items)
            {
                AddLine(document,
                    (item.ItemName ?? string.Empty) + "  × " +
                    item.Quantity.ToString("0.##", CultureInfo.CurrentCulture) +
                    " " + (item.UnitName ?? string.Empty),
                    10, true);
                AddLine(document,
                    "سعر الوحدة: " + Money(item.UnitPrice) +
                    "    الصافي: " + Money(item.NetTotal),
                    9, false);
            }

            AddLine(document, "----------------------------------------", 10, false, TextAlignment.Center);
            AddTotal(document, "إجمالي الأصناف", invoice.Subtotal);
            AddTotal(document, "الخصومات", -invoice.DiscountAmount);
            AddTotal(document, "رسوم التوصيل", invoice.DeliveryFee);
            AddLine(document, "الإجمالي شامل التوصيل: " + Money(invoice.NetTotal), 14, true, TextAlignment.Center);
            AddTotal(document, "المدفوع", invoice.PaidAmount);
            AddTotal(document, "المتبقي", invoice.RemainingAmount);
            AddLine(document, "حالة السداد: " + PaymentStatusText(invoice.PaymentStatus), 10, true);
            AddLine(document, "شكرًا لثقتكم بنا", 11, true, TextAlignment.Center);

            return document;
        }

        private static void AddLine(FlowDocument document, string text, double size, bool bold = false, TextAlignment alignment = TextAlignment.Right)
        {
            var paragraph = new Paragraph(new Run(text ?? string.Empty))
            {
                FontSize = size,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                TextAlignment = alignment,
                Margin = new Thickness(0, 2, 0, 2)
            };
            document.Blocks.Add(paragraph);
        }

        private static void AddTotal(FlowDocument document, string label, double amount)
        {
            AddLine(document, label + ": " + Money(amount), 10, true);
        }

        private static string Money(double value)
        {
            return value.ToString("N2", CultureInfo.CurrentCulture);
        }

        private static string PaymentStatusText(string status)
        {
            switch ((status ?? string.Empty).Trim())
            {
                case "Paid": return "مدفوع بالكامل";
                case "Partial": return "مدفوع جزئيًا";
                case "Unpaid": return "غير مدفوع";
                default: return string.IsNullOrWhiteSpace(status) ? "غير محدد" : status;
            }
        }

        private void PrintButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new PrintDialog();
                if (dialog.ShowDialog() != true)
                    return;

                IDocumentPaginatorSource paginator = receiptDocument;
                dialog.PrintDocument(paginator.DocumentPaginator, "O CORE - Delivery Receipt");
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("طباعة إيصال التوصيل", ex);
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}