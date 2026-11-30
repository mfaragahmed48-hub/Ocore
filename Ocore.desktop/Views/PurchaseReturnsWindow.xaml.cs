using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ocore.desktop.Models;
using Ocore.desktop.Services;

namespace Ocore.desktop.Views
{
    public partial class PurchaseReturnsWindow : Window
    {
        private readonly int currentUserId;
        private readonly PurchaseReturnLookupService lookupService;
        private readonly PurchaseReturnsService returnsService;

        private bool isResetting;
        private bool isLoadingInvoices;
        private bool isOpeningInvoice;

        public PurchaseReturnsWindow(int userId)
        {
            if (userId <= 0)
                throw new ArgumentOutOfRangeException("userId");

            InitializeComponent();

            currentUserId = userId;
            lookupService = new PurchaseReturnLookupService();
            returnsService = new PurchaseReturnsService();

            Loaded += PurchaseReturnsWindow_Loaded;
        }

        private void PurchaseReturnsWindow_Loaded(
            object sender,
            RoutedEventArgs e)
        {
            LoadReturnableInvoices();
        }

        // ==========================================
        // البحث أثناء الكتابة
        // ==========================================

        private void SearchTextBox_TextChanged(
            object sender,
            TextChangedEventArgs e)
        {
            if (IsLoaded && !isResetting)
                LoadReturnableInvoices();
        }

        // ==========================================
        // البحث والتصفية بالتاريخ
        // ==========================================

        private void SearchButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            LoadReturnableInvoices();
        }

        private void DatePicker_SelectedDateChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            if (IsLoaded && !isResetting)
                LoadReturnableInvoices();
        }

        // ==========================================
        // تحميل الفواتير القابلة للمرتجع
        // ==========================================

        private void LoadReturnableInvoices()
        {
            if (isLoadingInvoices)
                return;

            try
            {
                isLoadingInvoices = true;

                DateTime? fromDate = FromDatePicker.SelectedDate;
                DateTime? toDate = ToDatePicker.SelectedDate;

                if (fromDate.HasValue &&
                    toDate.HasValue &&
                    fromDate.Value.Date > toDate.Value.Date)
                {
                    ItemsStatusText.Text =
                        "تاريخ البداية يجب أن يكون قبل تاريخ النهاية.";

                    InvoicesDataGrid.ItemsSource = null;
                    InvoicesCountText.Text = "عدد الفواتير: 0";
                    return;
                }

                string searchText =
                    (SearchTextBox.Text ?? string.Empty).Trim();

                List<PurchaseInvoice> invoices =
                    lookupService.GetReturnableInvoices(
                        currentUserId,
                        searchText,
                        fromDate,
                        toDate);

                InvoicesDataGrid.SelectedItem = null;
                InvoicesDataGrid.ItemsSource = invoices;

                InvoicesCountText.Text =
                    "عدد الفواتير: " + invoices.Count.ToString("N0");

                if (invoices.Count == 0)
                {
                    ItemsStatusText.Text =
                        "لا توجد فواتير شراء مكتملة مطابقة للبحث وبها كميات متاحة للمرتجع.";
                    return;
                }

                ItemsStatusText.Text =
                    (string.IsNullOrWhiteSpace(searchText)
                        ? "الفواتير المكتملة المتاحة للمرتجع: "
                        : "عدد نتائج البحث: ") +
                    invoices.Count.ToString("N0") +
                    " | انقر مرتين على الفاتورة أو حددها ثم اضغط فتح تفاصيل المرتجع.";
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show(
                    "البحث عن فواتير مرتجعات الشراء",
                    ex);
            }
            finally
            {
                isLoadingInvoices = false;
            }
        }

        // ==========================================
        // إعادة ضبط البحث والتواريخ
        // ==========================================

        private void ResetButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            isResetting = true;

            try
            {
                SearchTextBox.Clear();
                FromDatePicker.SelectedDate = null;
                ToDatePicker.SelectedDate = null;
            }
            finally
            {
                isResetting = false;
            }

            LoadReturnableInvoices();
        }

        // ==========================================
        // تحديث البيانات
        // ==========================================

        private void RefreshButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            LoadReturnableInvoices();
        }

        // ==========================================
        // فتح تفاصيل الفاتورة
        // ==========================================

        private void InvoicesDataGrid_MouseDoubleClick(
            object sender,
            MouseButtonEventArgs e)
        {
            if (isLoadingInvoices || isOpeningInvoice)
                return;

            DependencyObject source =
                e.OriginalSource as DependencyObject;

            DataGridRow clickedRow =
                FindVisualParent<DataGridRow>(source);

            if (clickedRow == null)
                return;

            PurchaseInvoice invoice =
                clickedRow.Item as PurchaseInvoice;

            if (invoice == null)
                return;

            InvoicesDataGrid.SelectedItem = invoice;
            OpenSelectedInvoice();
        }

        private void ViewInvoiceButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            OpenSelectedInvoice();
        }

        private void OpenSelectedInvoice()
        {
            if (isOpeningInvoice)
                return;

            PurchaseInvoice selectedInvoice =
                InvoicesDataGrid.SelectedItem as PurchaseInvoice;

            if (selectedInvoice == null)
            {
                MessageBox.Show(
                    "من فضلك اختر فاتورة شراء أولاً.",
                    "مرتجعات الشراء",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            isOpeningInvoice = true;

            try
            {
                // يعيد تحميل تفاصيل الفاتورة ويتحقق من طبقات التكلفة
                // والصلاحية والكميات قبل الانتقال إلى شاشة تنفيذ المرتجع.
                PurchaseReturn returnDetails =
                    returnsService.GetReturnableInvoice(
                        currentUserId,
                        selectedInvoice.Id);

                MessageBox.Show(
                    "تم التحقق من الفاتورة بنجاح.\n\n" +
                    "رقم الفاتورة: " + returnDetails.PurchaseInvoiceNumber + "\n" +
                    "المورد: " + returnDetails.SupplierName + "\n" +
                    "عدد البنود: " + returnDetails.Items.Count.ToString("N0") + "\n\n" +
                    "سيتم في الخطوة التالية ربط هذه البيانات بشاشة تحديد كميات المرتجع وطريقة التسوية.",
                    "تم تحميل الفاتورة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show(
                    "تحميل تفاصيل فاتورة مرتجع الشراء",
                    ex);
            }
            finally
            {
                isOpeningInvoice = false;
            }
        }

        // ==========================================
        // البحث عن العنصر الأب داخل شجرة عناصر WPF
        // ==========================================

        private static T FindVisualParent<T>(
            DependencyObject child)
            where T : DependencyObject
        {
            while (child != null)
            {
                T parent = child as T;
                if (parent != null)
                    return parent;

                child = VisualTreeHelper.GetParent(child);
            }

            return null;
        }

        // ==========================================
        // إغلاق الشاشة
        // ==========================================

        private void CloseButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            Close();
        }
    }
}