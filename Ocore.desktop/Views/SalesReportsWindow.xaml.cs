
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Ocore.desktop.Services;
using Ocore.desktop.Models;

namespace Ocore.desktop.Views
{
    public partial class SalesReportsWindow : Window
    {
        private readonly int currentUserId;
        private readonly SalesReportsService reportsService;

        private List<SalesDailySales> currentDailySales;

        public SalesReportsWindow(int userId)
        {
            InitializeComponent();

            currentUserId = userId;
            reportsService = new SalesReportsService();

            currentDailySales = new List<SalesDailySales>();

            FromDatePicker.SelectedDate = DateTime.Today;
            ToDatePicker.SelectedDate = DateTime.Today;

            Loaded += SalesReportsWindow_Loaded;
            DailySalesChartCanvas.SizeChanged +=
                DailySalesChartCanvas_SizeChanged;
        }

        private void SalesReportsWindow_Loaded(
            object sender,
            RoutedEventArgs e)
        {
            LoadCategorySalesCategories();
            LoadReport();
        }

        private void SearchProductSalesButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            SearchProductSalesProducts();
        }

        private void ProductSalesSearchTextBox_TextChanged(
            object sender,
            TextChangedEventArgs e)
        {
            SearchProductSalesProducts();
        }

        private void SearchProductSalesProducts()
        {
            try
            {
                string searchText =
                    (ProductSalesSearchTextBox.Text ?? string.Empty).Trim();

                if (searchText.Length == 0)
                {
                    ProductSalesComboBox.ItemsSource = null;
                    ProductSalesComboBox.SelectedItem = null;
                    ProductSalesComboBox.IsDropDownOpen = false;
                    ProductSalesCostStatusTextBlock.Text =
                        "اكتب حرفًا واحدًا على الأقل لعرض الأصناف.";
                    ProductSalesCostStatusTextBlock.Foreground =
                        new SolidColorBrush(Color.FromRgb(100, 116, 139));
                    return;
                }

                var products = reportsService.SearchProductsForSalesReport(
                    currentUserId,
                    searchText);

                ProductSalesComboBox.ItemsSource = products;
                ProductSalesComboBox.SelectedItem = products.Count == 1
                    ? products[0]
                    : null;
                ProductSalesComboBox.IsDropDownOpen = products.Count > 0;

                ProductSalesCostStatusTextBlock.Text = products.Count == 0
                    ? "لم يتم العثور على أصناف مطابقة."
                    : "تم العثور على " + products.Count.ToString("N0") +
                      " صنف. اختر الصنف المطلوب ثم اعرض التقرير.";

                ProductSalesCostStatusTextBlock.Foreground =
                    new SolidColorBrush(Color.FromRgb(100, 116, 139));
            }
            catch (UnauthorizedAccessException ex)
            {
                MessageBox.Show(ex.Message, "صلاحيات غير كافية",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                Close();
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("البحث عن صنف لتقرير المبيعات", ex);
            }
        }

        private void LoadProductSalesButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            try
            {
                if (!FromDatePicker.SelectedDate.HasValue ||
                    !ToDatePicker.SelectedDate.HasValue)
                {
                    MessageBox.Show("من فضلك اختر تاريخ البداية والنهاية.",
                        "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                DateTime fromDate = FromDatePicker.SelectedDate.Value.Date;
                DateTime toDate = ToDatePicker.SelectedDate.Value.Date;
                if (toDate < fromDate)
                {
                    MessageBox.Show("تاريخ النهاية يجب ألا يسبق تاريخ البداية.",
                        "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (ProductSalesComboBox.SelectedValue == null)
                {
                    MessageBox.Show("ابحث عن الصنف واختره أولاً.",
                        "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                int productId = Convert.ToInt32(ProductSalesComboBox.SelectedValue);
                var report = reportsService.GetProductSalesReport(
                    currentUserId, fromDate, toDate, productId);

                string unitName = string.IsNullOrWhiteSpace(report.UnitName)
                    ? "P" : report.UnitName;
                string smallUnitName = string.IsNullOrWhiteSpace(report.SmallUnitName)
                    ? "U" : report.SmallUnitName;

                ProductSalesReportTitleTextBlock.Text =
                    report.ProductName + " (" + report.ProductCode + ")";

                ProductNetPQuantityLabelTextBlock.Text = unitName + " (P)";
                ProductNetPQuantityTextBlock.Text =
                    report.NetPQuantity.ToString("N2");

                ProductNetUQuantityLabelTextBlock.Text = smallUnitName + " (U)";
                ProductNetUQuantityTextBlock.Text =
                    report.NetUQuantity.ToString("N2");
                ProductInvoiceCountTextBlock.Text =
                    report.InvoiceCount.ToString("N0");
                ProductNetSalesTextBlock.Text = report.NetSales.ToString("N2") + " ج.م";
                ProductSalesChangeTextBlock.Text =
                    report.SalesChangePercentage.ToString("N2") + "%";
                ProductSalesAmountTextBlock.Text =
                    report.SalesAmount.ToString("N2") + " ج.م";
                ProductReturnsAmountTextBlock.Text =
                    report.ReturnsAmount.ToString("N2") + " ج.م";
                ProductSoldCostTextBlock.Text =
                    report.SoldCost.ToString("N2") + " ج.م";
                ProductRestockedReturnCostTextBlock.Text =
                    report.RestockedReturnCost.ToString("N2") + " ج.م";
                ProductNetCostTextBlock.Text =
                    report.NetCost.ToString("N2") + " ج.م";
                ProductPreviousSalesTextBlock.Text =
                    report.PreviousNetSales.ToString("N2") + " ج.م";

                ProductGrossProfitTextBlock.Text = report.IsCostComplete
                    ? report.GrossProfit.ToString("N2") + " ج.م"
                    : "غير متاح";

                ProductGrossProfitTextBlock.Foreground =
                    report.IsCostComplete
                    ? new SolidColorBrush(Color.FromRgb(22, 163, 74))
                    : new SolidColorBrush(Color.FromRgb(220, 38, 38));

                ProductSalesCostStatusTextBlock.Text = report.IsCostComplete
                    ? "التكلفة مكتملة. الربح المعروض هو الربح الإجمالي قبل المصروفات التشغيلية."
                    : "لا يمكن اعتماد الربح: توجد " +
                      report.IncompleteCostRows.ToString("N0") +
                      " حركة تكلفة غير مكتملة. تم عرض المبيعات والتكلفة المسجلة دون تخمين.";
                ProductSalesCostStatusTextBlock.Foreground =
                    report.IsCostComplete
                    ? new SolidColorBrush(Color.FromRgb(22, 163, 74))
                    : new SolidColorBrush(Color.FromRgb(220, 38, 38));
            }
            catch (UnauthorizedAccessException ex)
            {
                MessageBox.Show(ex.Message, "صلاحيات غير كافية",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                Close();
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("تحميل تقرير مبيعات الصنف", ex);
            }
        }

        private void LoadReportButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            LoadReport();
        }

        private void LoadCategorySalesButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            try
            {
                if (!FromDatePicker.SelectedDate.HasValue ||
                    !ToDatePicker.SelectedDate.HasValue)
                {
                    MessageBox.Show(
                        "من فضلك اختر تاريخ البداية والنهاية.",
                        "تنبيه",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                DateTime fromDate = FromDatePicker.SelectedDate.Value.Date;
                DateTime toDate = ToDatePicker.SelectedDate.Value.Date;

                if (toDate < fromDate)
                {
                    MessageBox.Show(
                        "تاريخ النهاية يجب ألا يسبق تاريخ البداية.",
                        "تنبيه",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                if (CategorySalesComboBox.SelectedValue == null)
                {
                    MessageBox.Show(
                        "من فضلك اختر التصنيف أولاً.",
                        "تنبيه",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                int categoryId = Convert.ToInt32(
                    CategorySalesComboBox.SelectedValue);

                var contribution = reportsService.GetCategorySalesContribution(
                    currentUserId,
                    fromDate,
                    toDate,
                    categoryId);

                CategoryNetSalesTextBlock.Text =
                    contribution.CategoryNetSales.ToString("N2") + " ج.م";

                TotalNetSalesTextBlock.Text =
                    contribution.TotalNetSales.ToString("N2") + " ج.م";

                CategoryContributionTextBlock.Text =
                    contribution.ContributionPercentage.ToString("N2") + "%";

                var rows = reportsService.GetCategorySalesReport(
                    currentUserId,
                    fromDate,
                    toDate,
                    categoryId);

                CategorySalesDataGrid.ItemsSource = rows;

                ReportStatusText.Text = rows.Count == 0
                    ? "لا توجد مبيعات أو مرتجعات لهذا التصنيف خلال الفترة المحددة."
                    : "تم تحميل تقرير التصنيف بنجاح.";
                ReportStatusText.Foreground = new SolidColorBrush(
                    Color.FromRgb(22, 163, 74));
            }
            catch (UnauthorizedAccessException ex)
            {
                MessageBox.Show(
                    ex.Message,
                    "صلاحيات غير كافية",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                Close();
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show(
                    "تحميل تقرير المبيعات حسب التصنيف",
                    ex);
            }
        }

        private void LoadCategorySalesCategories()
        {
            try
            {
                var categories =
                    reportsService.GetCategoriesForSalesReport(currentUserId);

                CategorySalesComboBox.ItemsSource = categories;
                LoadCategorySalesButton.IsEnabled =
                    categories != null && categories.Count > 0;

                if (categories == null || categories.Count == 0)
                {
                    ReportStatusText.Text =
                        "لا توجد تصنيفات نشطة. أضف تصنيفًا من صفحة الأصناف والمخزن أولاً.";
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                MessageBox.Show(
                    ex.Message,
                    "صلاحيات غير كافية",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                Close();
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show(
                    "تحميل تصنيفات تقرير المبيعات",
                    ex);
            }
        }

        private void LoadReport()
        {
            try
            {
                if (!FromDatePicker.SelectedDate.HasValue ||
                    !ToDatePicker.SelectedDate.HasValue)
                {
                    MessageBox.Show(
                        "من فضلك اختر تاريخ البداية والنهاية.",
                        "تنبيه",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return;
                }

                DateTime fromDate =
                    FromDatePicker.SelectedDate.Value;

                DateTime toDate =
                    ToDatePicker.SelectedDate.Value;

                if (toDate.Date < fromDate.Date)
                {
                    MessageBox.Show(
                        "تاريخ النهاية يجب ألا يسبق تاريخ البداية.",
                        "تنبيه",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return;
                }

                var summary = reportsService.GetSummary(
                    currentUserId,
                    fromDate,
                    toDate);

                var topProducts =
                    reportsService.GetTopSellingProducts(
                        currentUserId,
                        fromDate,
                        toDate);

                var employees =
                    reportsService.GetEmployeePerformance(
                        currentUserId,
                        fromDate,
                        toDate);

                var dailySales =
                    reportsService.GetDailySales(
                        currentUserId,
                        fromDate,
                        toDate);

                TotalSalesText.Text =
                    summary.TotalSales.ToString("N2") + " ج.م";

                InvoiceCountText.Text =
                    summary.InvoiceCount.ToString("N0");

                TotalCostText.Text =
                    summary.IsCostComplete
                    ? summary.TotalCost.ToString("N2") + " ج.م"
                    : "غير مكتملة";

                InventoryShortageLossText.Text =
                    summary.IsInventoryShortageCostComplete
                    ? summary.TotalInventoryShortageLoss.ToString("N2") + " ج.م"
                    : "غير مكتملة";

                bool canCalculateNetProfit =
                    summary.IsCostComplete &&
                    summary.IsInventoryShortageCostComplete;

                NetProfitText.Text =
                    canCalculateNetProfit
                    ? summary.NetProfit.ToString("N2") + " ج.م"
                    : "غير متاح";

                NetProfitText.Foreground =
                    canCalculateNetProfit
                    ? new SolidColorBrush(
                        Color.FromRgb(22, 163, 74))
                    : new SolidColorBrush(
                        Color.FromRgb(220, 38, 38));

                TopProductsDataGrid.ItemsSource = topProducts;
                EmployeesDataGrid.ItemsSource = employees;

                currentDailySales = dailySales ??
                    new List<SalesDailySales>();

                DrawDailySalesChart(currentDailySales);

                if (canCalculateNetProfit)
                {
                    ReportStatusText.Text =
                        "تم تحميل التقرير بنجاح.";

                    ReportStatusText.Foreground =
                        new SolidColorBrush(
                            Color.FromRgb(22, 163, 74));
                }
                else
                {
                    var incompleteReasons = new List<string>();

                    if (!summary.IsCostComplete)
                    {
                        incompleteReasons.Add(
                            "توجد أصناف لم تكتمل بيانات تكلفة مبيعاتها أو مرتجعاتها");
                    }

                    if (!summary.IsInventoryShortageCostComplete)
                    {
                        incompleteReasons.Add(
                            "توجد فروق عجز جرد لم تكتمل بيانات تكلفتها");
                    }

                    ReportStatusText.Text =
                        "تنبيه: " + string.Join("، ", incompleteReasons) +
                        "؛ لذلك لم يتم احتساب صافي الربح.";

                    ReportStatusText.Foreground =
                        new SolidColorBrush(
                            Color.FromRgb(220, 38, 38));
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                MessageBox.Show(
                    ex.Message,
                    "صلاحيات غير كافية",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                Close();
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show(
                    "تحميل تقرير المبيعات",
                    ex);
            }
        }

        // رسم المبيعات اليومية
        private void DrawDailySalesChart(
            List<SalesDailySales> dailySales)
        {
            DailySalesChartCanvas.Children.Clear();

            if (dailySales == null || dailySales.Count == 0)
            {
                DailySalesEmptyText.Visibility = Visibility.Visible;
                return;
            }

            double chartWidth = DailySalesChartCanvas.ActualWidth;
            double chartHeight = DailySalesChartCanvas.ActualHeight;

            if (chartWidth <= 0 || chartHeight <= 0)
            {
                DailySalesEmptyText.Visibility = Visibility.Visible;
                return;
            }

            DailySalesEmptyText.Visibility = Visibility.Collapsed;

            double leftMargin = 55;
            double rightMargin = 15;
            double topMargin = 35;
            double bottomMargin = 40;

            double drawingWidth =
                chartWidth - leftMargin - rightMargin;

            double drawingHeight =
                chartHeight - topMargin - bottomMargin;

            if (drawingWidth <= 0 || drawingHeight <= 0)
                return;

            double maxSales = 0;

            foreach (var item in dailySales)
            {
                if (item.TotalSales > maxSales)
                    maxSales = item.TotalSales;
            }

            if (maxSales <= 0)
                maxSales = 1;

            maxSales = maxSales * 1.2;

            // خطوط الشبكة والقيم
            for (int i = 0; i <= 4; i++)
            {
                double y =
                    topMargin + (drawingHeight / 4) * i;

                double value =
                    maxSales - (maxSales / 4) * i;

                Line gridLine = new Line
                {
                    X1 = leftMargin,
                    Y1 = y,
                    X2 = chartWidth - rightMargin,
                    Y2 = y,
                    Stroke = new SolidColorBrush(
                        Color.FromRgb(226, 232, 240)),
                    StrokeThickness = 1
                };

                DailySalesChartCanvas.Children.Add(gridLine);

                TextBlock valueText = new TextBlock
                {
                    Text = value.ToString("N0"),
                    FontSize = 10,
                    Foreground = new SolidColorBrush(
                        Color.FromRgb(100, 116, 139)),
                    Width = leftMargin - 8,
                    TextAlignment = TextAlignment.Right
                };

                Canvas.SetLeft(valueText, 0);
                Canvas.SetTop(valueText, y - 7);

                DailySalesChartCanvas.Children.Add(valueText);
            }

            double slotWidth =
                drawingWidth / dailySales.Count;

            double barWidth =
                Math.Max(5, Math.Min(35, slotWidth * 0.55));

            for (int i = 0; i < dailySales.Count; i++)
            {
                var item = dailySales[i];

                double barHeight =
                    (item.TotalSales / maxSales) * drawingHeight;

                double x =
                    leftMargin +
                    (slotWidth * i) +
                    ((slotWidth - barWidth) / 2);

                double y =
                    topMargin + drawingHeight - barHeight;

                Rectangle bar = new Rectangle
                {
                    Width = barWidth,
                    Height = Math.Max(2, barHeight),
                    RadiusX = 4,
                    RadiusY = 4,
                    Fill = new SolidColorBrush(
                        Color.FromRgb(37, 99, 235)),
                    ToolTip =
                        item.SaleDate + "\n" +
                        item.TotalSales.ToString("N2") + " ج.م"
                };

                Canvas.SetLeft(bar, x);
                Canvas.SetTop(bar, y);

                DailySalesChartCanvas.Children.Add(bar);

                // قيمة المبيعات أعلى العمود
                if (slotWidth >= 45)
                {
                    TextBlock salesValue = new TextBlock
                    {
                        Text = item.TotalSales.ToString("N0"),
                        FontSize = 9,
                        Foreground = new SolidColorBrush(
                            Color.FromRgb(51, 65, 85)),
                        Width = slotWidth,
                        TextAlignment = TextAlignment.Center
                    };

                    Canvas.SetLeft(
                        salesValue,
                        leftMargin + (slotWidth * i));

                    Canvas.SetTop(
                        salesValue,
                        Math.Max(0, y - 18));

                    DailySalesChartCanvas.Children.Add(salesValue);
                }

                // تاريخ اليوم أسفل العمود
                DateTime parsedDate;

                string dateLabel = item.SaleDate;

                if (DateTime.TryParseExact(
                    item.SaleDate,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out parsedDate))
                {
                    dateLabel = parsedDate.ToString("MM/dd");
                }

                TextBlock dateText = new TextBlock
                {
                    Text = dateLabel,
                    FontSize = 9,
                    Foreground = new SolidColorBrush(
                        Color.FromRgb(100, 116, 139)),
                    Width = slotWidth,
                    TextAlignment = TextAlignment.Center
                };

                Canvas.SetLeft(
                    dateText,
                    leftMargin + (slotWidth * i));

                Canvas.SetTop(
                    dateText,
                    topMargin + drawingHeight + 8);

                DailySalesChartCanvas.Children.Add(dateText);
            }
        }

        // إعادة رسم الرسم البياني عند تغيير حجمه
        private void DailySalesChartCanvas_SizeChanged(
            object sender,
            SizeChangedEventArgs e)
        {
            if (currentDailySales == null ||
                currentDailySales.Count == 0)
            {
                return;
            }

            DrawDailySalesChart(currentDailySales);
        }
    }
}
