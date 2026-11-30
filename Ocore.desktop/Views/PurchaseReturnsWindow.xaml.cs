using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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

                var detailsWindow = new PurchaseReturnDetailsWindow(
                    currentUserId, returnDetails, returnsService)
                { Owner = this };
                if (detailsWindow.ShowDialog() == true)
                    LoadReturnableInvoices();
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

    internal sealed class PurchaseReturnDetailsWindow : Window
    {
        private const double Epsilon = 0.00000001;
        private readonly int userId;
        private readonly PurchaseReturn invoice;
        private readonly PurchaseReturnsService service;
        private readonly ObservableCollection<PurchaseReturnLineRow> rows = new ObservableCollection<PurchaseReturnLineRow>();
        private DataGrid grid;
        private DatePicker datePicker;
        private TextBox amountBox;
        private TextBox reasonBox;
        private ComboBox methodBox;
        private TextBlock totalText;
        private TextBlock quantityText;
        private bool saving;

        public PurchaseReturnDetailsWindow(int currentUserId, PurchaseReturn details, PurchaseReturnsService returnsService)
        {
            if (currentUserId <= 0) throw new ArgumentOutOfRangeException("currentUserId");
            if (details == null) throw new ArgumentNullException("details");
            if (returnsService == null) throw new ArgumentNullException("returnsService");
            userId = currentUserId;
            invoice = details;
            service = returnsService;

            Title = "O CORE - تفاصيل مرتجع الشراء";
            Width = 1400; Height = 800; MinWidth = 1050; MinHeight = 620;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FlowDirection = FlowDirection.RightToLeft;
            Background = new SolidColorBrush(Color.FromRgb(243, 245, 248));
            BuildUi();

            foreach (PurchaseReturnItem item in invoice.Items)
            {
                var row = new PurchaseReturnLineRow(item);
                row.Changed += UpdateTotals;
                rows.Add(row);
            }
            grid.ItemsSource = rows;
            UpdateTotals();
        }

        private void BuildUi()
        {
            var root = new Grid { Margin = new Thickness(14) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Content = root;

            var header = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 10) };
            var headerGrid = new UniformGrid { Columns = 3 };
            headerGrid.Children.Add(HeaderValue("فاتورة الشراء", invoice.PurchaseInvoiceNumber));
            headerGrid.Children.Add(HeaderValue("المورد", invoice.SupplierName));
            headerGrid.Children.Add(HeaderValue("عدد البنود", invoice.Items.Count.ToString("N0")));
            header.Child = headerGrid;
            Grid.SetRow(header, 0); root.Children.Add(header);

            var body = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 10) };
            var bodyGrid = new Grid();
            bodyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bodyGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            bodyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.Child = bodyGrid;
            Grid.SetRow(body, 1); root.Children.Add(body);

            var heading = new TextBlock { Text = "أصناف الفاتورة - أدخل الكميات المراد إرجاعها", FontSize = 17, FontWeight = FontWeights.Bold, Margin = new Thickness(4, 0, 4, 10), Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59)) };
            Grid.SetRow(heading, 0); bodyGrid.Children.Add(heading);

            grid = new DataGrid
            {
                AutoGenerateColumns = false,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                IsReadOnly = false,
                SelectionMode = DataGridSelectionMode.Single,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                RowHeight = 40,
                FontSize = 12,
                Background = Brushes.White,
                AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(248, 250, 252))
            };
            grid.Columns.Add(MakeColumn("الصنف", "ItemName", 1.7, true));
            grid.Columns.Add(MakeColumn("التشغيلة", "BatchNumber", 0.9, true));
            grid.Columns.Add(MakeColumn("الصلاحية", "ExpiryText", 0.9, true));
            grid.Columns.Add(MakeColumn("متبقي مدفوع P", "PaidRemainingText", 1.0, true));
            grid.Columns.Add(MakeColumn("متبقي مجاني P", "FreeRemainingText", 1.0, true));
            grid.Columns.Add(MakeColumn("متاح بالتكلفة P", "LayerAvailableText", 1.0, true));
            grid.Columns.Add(MakeColumn("مرتجع مدفوع P", "PaidQuantity", 1.0, false));
            grid.Columns.Add(MakeColumn("مرتجع مجاني P", "FreeQuantity", 1.0, false));
            grid.CellEditEnding += delegate { Dispatcher.BeginInvoke(new Action(UpdateTotals), System.Windows.Threading.DispatcherPriority.Background); };
            Grid.SetRow(grid, 1); bodyGrid.Children.Add(grid);

            var foot = new StackPanel();
            quantityText = new TextBlock { FontWeight = FontWeights.SemiBold, Margin = new Thickness(3, 6, 3, 2), Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)) };
            foot.Children.Add(quantityText);
            foot.Children.Add(new TextBlock { Text = "الكميات بوحدة P. يمكن إدخال جزء عشري من P لتمثيل وحدات U.", Margin = new Thickness(3), Foreground = Brushes.Gray });
            Grid.SetRow(foot, 2); bodyGrid.Children.Add(foot);

            var bottom = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(8), Padding = new Thickness(10) };
            var fields = new Grid();
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bottom.Child = fields; Grid.SetRow(bottom, 2); root.Children.Add(bottom);

            var datePanel = Field(fields, 0, "تاريخ المرتجع");
            datePicker = new DatePicker { SelectedDate = DateTime.Today, Height = 32, Margin = new Thickness(0, 5, 5, 0) };
            datePanel.Children.Add(datePicker);

            var totalPanel = Field(fields, 1, "قيمة المرتجع المدفوع");
            totalText = new TextBlock { Text = "0.00", FontSize = 18, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 7, 0, 0), Foreground = new SolidColorBrush(Color.FromRgb(22, 101, 52)) };
            totalPanel.Children.Add(totalText);

            var settle = Field(fields, 2, "المبلغ المسترد فعليًا من المورد");
            amountBox = new TextBox { Text = "0.00", Height = 32, Margin = new Thickness(0, 5, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
            methodBox = new ComboBox
            {
                Height = 30,
                Margin = new Thickness(0, 5, 0, 0),
                DisplayMemberPath = "Name",
                SelectedIndex = 0,
                ItemsSource = new[] { new PaymentOption("نقدي", "Cash"), new PaymentOption("بطاقة", "Card"), new PaymentOption("InstaPay", "InstaPay"), new PaymentOption("تحويل بنكي", "BankTransfer") }
            };
            reasonBox = new TextBox { Height = 30, Margin = new Thickness(0, 5, 0, 0), ToolTip = "سبب المرتجع - اختياري" };
            settle.Children.Add(amountBox); settle.Children.Add(methodBox); settle.Children.Add(reasonBox);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10, 0, 0, 0) };
            var save = new Button { Content = "حفظ وترحيل المرتجع", Width = 155, Height = 40, Margin = new Thickness(4), FontWeight = FontWeights.Bold, Background = new SolidColorBrush(Color.FromRgb(22, 134, 93)), Foreground = Brushes.White, BorderThickness = new Thickness(0) };
            save.Click += Save_Click;
            var cancel = new Button { Content = "إلغاء", Width = 80, Height = 40, Margin = new Thickness(4) };
            cancel.Click += delegate { DialogResult = false; };
            buttons.Children.Add(save); buttons.Children.Add(cancel); Grid.SetColumn(buttons, 3); fields.Children.Add(buttons);
        }

        private double CalculateRefundTotal()
        {
            double total = 0;
            foreach (PurchaseReturnLineRow row in rows)
            {
                double paidQuantity = Math.Round(
                    Math.Max(0, row.PaidQuantity),
                    8,
                    MidpointRounding.AwayFromZero);
                double lineRefund = Math.Round(
                    paidQuantity * row.Source.ReturnUnitPrice,
                    2,
                    MidpointRounding.AwayFromZero);
                total = Math.Round(total + lineRefund, 2, MidpointRounding.AwayFromZero);
            }

            return total;
        }

        private void UpdateTotals()
        {
            if (totalText == null) return;
            double total = CalculateRefundTotal();
            totalText.Text = total.ToString("N2");
            quantityText.Text = "إجمالي الكمية المحددة: " + rows.Sum(x => x.PaidQuantity + x.FreeQuantity).ToString("N4") + " P | المجاني لا يدخل في قيمة الاسترداد.";
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (saving) return;
            try
            {
                grid.CommitEdit(DataGridEditingUnit.Cell, true);
                grid.CommitEdit(DataGridEditingUnit.Row, true);
                if (!datePicker.SelectedDate.HasValue || datePicker.SelectedDate.Value.Date > DateTime.Today)
                    throw new InvalidOperationException("تاريخ المرتجع غير صحيح.");

                var selected = new List<PurchaseReturnItem>();
                foreach (PurchaseReturnLineRow row in rows)
                {
                    double paid = row.PaidQuantity, free = row.FreeQuantity;
                    if (double.IsNaN(paid) || double.IsInfinity(paid) || double.IsNaN(free) || double.IsInfinity(free) || paid < -Epsilon || free < -Epsilon)
                        throw new InvalidOperationException("كمية المرتجع غير صحيحة للصنف: " + row.ItemName);
                    if (paid - row.Source.RemainingPaidPackageQuantity > Epsilon)
                        throw new InvalidOperationException("الكمية المدفوعة تتجاوز المتبقي من الفاتورة للصنف: " + row.ItemName);
                    if (free - row.Source.RemainingFreePackageQuantity > Epsilon)
                        throw new InvalidOperationException("الكمية المجانية تتجاوز المتبقي من الفاتورة للصنف: " + row.ItemName);
                    if (paid + free - row.Source.AvailableCostLayerQuantity > Epsilon)
                        throw new InvalidOperationException("إجمالي الكمية يتجاوز رصيد طبقة التكلفة للصنف: " + row.ItemName);
                    if (paid + free > Epsilon)
                        selected.Add(new PurchaseReturnItem
                        {
                            PurchaseInvoiceItemId = row.Source.PurchaseInvoiceItemId,
                            PaidPackageQuantity = Math.Round(Math.Max(0, paid), 8, MidpointRounding.AwayFromZero),
                            FreePackageQuantity = Math.Round(Math.Max(0, free), 8, MidpointRounding.AwayFromZero)
                        });
                }
                if (selected.Count == 0) throw new InvalidOperationException("أدخل كمية مدفوعة أو مجانية لصنف واحد على الأقل.");

                double paidAmount;
                if (!ParseAmount(amountBox.Text, out paidAmount) || double.IsNaN(paidAmount) || double.IsInfinity(paidAmount) || paidAmount < 0)
                    throw new InvalidOperationException("المبلغ المسترد من المورد غير صحيح.");
                double totalRefund = CalculateRefundTotal();
                if (paidAmount - totalRefund > Epsilon)
                    throw new InvalidOperationException("المبلغ المسترد لا يمكن أن يتجاوز قيمة المرتجع المدفوع: " + totalRefund.ToString("N2"));
                var method = methodBox.SelectedItem as PaymentOption;
                if (paidAmount > 0 && method == null) throw new InvalidOperationException("اختر وسيلة استرداد المبلغ.");

                var request = new PurchaseReturn
                {
                    PurchaseInvoiceId = invoice.PurchaseInvoiceId,
                    PurchaseInvoiceNumber = invoice.PurchaseInvoiceNumber,
                    SupplierId = invoice.SupplierId,
                    SupplierName = invoice.SupplierName,
                    UserId = userId,
                    ReturnDate = datePicker.SelectedDate.Value.Date,
                    Reason = (reasonBox.Text ?? "").Trim(),
                    PaidAmount = paidAmount,
                    PaymentMethod = paidAmount > 0 ? method.Value : "",
                    Items = selected
                };
                saving = true;
                int returnId = service.SaveReturn(request);
                MessageBox.Show("تم حفظ وترحيل مرتجع الشراء بنجاح.\\nرقم العملية: " + returnId,
                    "تم الحفظ", MessageBoxButton.OK, MessageBoxImage.Information);
                DialogResult = true;
            }
            catch (Exception ex) { Ocore.desktop.ErrorDialog.Show("حفظ مرتجع الشراء", ex); }
            finally { saving = false; }
        }

        private static bool ParseAmount(string value, out double amount)
        {
            return double.TryParse(value, NumberStyles.Number, CultureInfo.CurrentCulture, out amount) ||
                   double.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out amount);
        }
        private static DataGridTextColumn MakeColumn(string header, string path, double width, bool readOnly)
        {
            return new DataGridTextColumn
            {
                Header = header,
                Binding = new System.Windows.Data.Binding(path)
                { StringFormat = readOnly ? null : "N4", UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.LostFocus },
                Width = new DataGridLength(width, DataGridLengthUnitType.Star),
                IsReadOnly = readOnly
            };
        }
        private static StackPanel Field(Grid grid, int col, string label)
        {
            var panel = new StackPanel { Margin = new Thickness(6, 0, 6, 0) };
            panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Foreground = Brushes.Gray });
            Grid.SetColumn(panel, col); grid.Children.Add(panel); return panel;
        }
        private static StackPanel HeaderValue(string label, string value)
        {
            var panel = new StackPanel { Margin = new Thickness(6) };
            panel.Children.Add(new TextBlock { Text = label, Foreground = Brushes.Gray });
            panel.Children.Add(new TextBlock { Text = value ?? "-", FontSize = 16, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 4, 0, 0) });
            return panel;
        }
    }

    internal sealed class PurchaseReturnLineRow : INotifyPropertyChanged
    {
        private double paid, free;
        public event PropertyChangedEventHandler PropertyChanged;
        public event Action Changed;
        public PurchaseReturnItem Source { get; private set; }
        public string ItemName { get { return Source.ItemName; } }
        public string BatchNumber { get { return string.IsNullOrWhiteSpace(Source.BatchNumber) ? "-" : Source.BatchNumber; } }
        public string ExpiryText { get { return Source.ExpiryDate.HasValue ? Source.ExpiryDate.Value.ToString("dd/MM/yyyy") : "-"; } }
        public string PaidRemainingText { get { return Source.RemainingPaidPackageQuantity.ToString("N4"); } }
        public string FreeRemainingText { get { return Source.RemainingFreePackageQuantity.ToString("N4"); } }
        public string LayerAvailableText { get { return Source.AvailableCostLayerQuantity.ToString("N4"); } }
        public double PaidQuantity { get { return paid; } set { if (Math.Abs(paid - value) > 0.000000001) { paid = value; Notify(); Raise(); } } }
        public double FreeQuantity { get { return free; } set { if (Math.Abs(free - value) > 0.000000001) { free = value; Notify(); Raise(); } } }
        public PurchaseReturnLineRow(PurchaseReturnItem source) { Source = source ?? throw new ArgumentNullException("source"); }
        private void Notify([CallerMemberName] string name = null) { var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs(name)); }
        private void Raise() { var h = Changed; if (h != null) h(); }
    }

    internal sealed class PaymentOption
    {
        public string Name { get; private set; }
        public string Value { get; private set; }
        public PaymentOption(string name, string value) { Name = name; Value = value; }
    }

}