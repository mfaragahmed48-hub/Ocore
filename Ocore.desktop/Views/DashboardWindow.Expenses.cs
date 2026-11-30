using System;
using System.Data.SQLite;
using System.Globalization;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Ocore.desktop.Data;
using Ocore.desktop.Services;

namespace Ocore.desktop.Views
{
    public partial class DashboardWindow
    {
        private void ExpensesButton_Loaded(object sender, RoutedEventArgs e)
        {
            bool canUseExpenses =
                string.Equals(currentRole, "Manager", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(currentRole, "Pharmacist", StringComparison.OrdinalIgnoreCase);

            ExpensesButton.Visibility =
                canUseExpenses ? Visibility.Visible : Visibility.Collapsed;

            // ربط الزر الثابت الموجود في XAML دون إنشاء زر KPI مكرر.
            KpiDashboardButton.Click -= KpiButton_Click;
            KpiDashboardButton.Click += KpiButton_Click;
        }

        private void KpiButton_Click(object sender, RoutedEventArgs e)
        {
            if (!string.Equals(
                currentRole,
                "Manager",
                StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(
                    "مؤشرات الأداء مخصصة لمدير النظام فقط.",
                    "صلاحيات المستخدم",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            try
            {
                OpenIndependentWindow(
                    new KpiDashboardWindow(currentUserId));
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show(
                    "فتح لوحة مؤشرات الأداء",
                    ex);
            }
        }

        private void ExpensesButton_Click(object sender, RoutedEventArgs e)
        {
            if (!string.Equals(currentRole, "Manager", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(currentRole, "Pharmacist", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show("ليس لديك صلاحية الدخول إلى شاشة المصروفات.",
                    "صلاحيات المستخدم", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try { OpenIndependentWindow(new ExpensesWindow(currentUserId, currentRole)); }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("فتح شاشة المصروفات", ex);
            }
        }
    }

    internal sealed class KpiDashboardWindow : Window
    {
        private readonly int userId;
        private readonly KpiDashboardService service = new KpiDashboardService();
        private ComboBox period;
        private DatePicker fromPicker, toPicker;
        private StackPanel customPanel, cards, daily, comparisonChart, topProducts, alerts, lowStock, expiry;
        private TextBlock comparison, warning;

        public KpiDashboardWindow(int userId)
        {
            this.userId = userId;
            Title = "O CORE - مؤشرات الأداء KPI";
            Width = 1100; Height = 740; MinWidth = 820; MinHeight = 600;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FlowDirection = FlowDirection.RightToLeft;
            Background = B("#F3F6F8");
            BuildUi();
            RefreshData();
        }

        private void BuildUi()
        {
            var root = new DockPanel { Margin = new Thickness(18) };
            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            header.Children.Add(new TextBlock
            {
                Text = "مؤشرات الأداء الرئيسية",
                FontSize = 25,
                FontWeight = FontWeights.Bold,
                Foreground = B("#183F36")
            });
            header.Children.Add(new TextBlock
            {
                Text = "تحليل مالي وتشغيلي حسب الفترة المحددة",
                Foreground = B("#64736F"),
                Margin = new Thickness(0, 5, 0, 0)
            });
            DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);

            var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            filters.Children.Add(new TextBlock
            {
                Text = "الفترة:",
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            period = new ComboBox { Width = 160, Height = 32, Margin = new Thickness(0, 0, 10, 0) };
            period.Items.Add("اليوم"); period.Items.Add("آخر 7 أيام");
            period.Items.Add("الشهر الحالي"); period.Items.Add("فترة مخصصة");
            period.SelectedIndex = 0; period.SelectionChanged += PeriodChanged; filters.Children.Add(period);

            customPanel = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
            fromPicker = new DatePicker { Width = 140, SelectedDate = DateTime.Today };
            toPicker = new DatePicker { Width = 140, SelectedDate = DateTime.Today };
            customPanel.Children.Add(new TextBlock { Text = "من", VerticalAlignment = VerticalAlignment.Center });
            customPanel.Children.Add(fromPicker);
            customPanel.Children.Add(new TextBlock { Text = "إلى", VerticalAlignment = VerticalAlignment.Center });
            customPanel.Children.Add(toPicker); filters.Children.Add(customPanel);

            var refresh = new Button
            {
                Content = "تحديث المؤشرات",
                Padding = new Thickness(14, 7, 14, 7),
                Margin = new Thickness(8, 0, 0, 0),
                Background = B("#246B58"),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0)
            };
            refresh.Click += (s, e) => RefreshData(); filters.Children.Add(refresh);
            DockPanel.SetDock(filters, Dock.Top); root.Children.Add(filters);

            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var body = new StackPanel(); cards = new StackPanel(); body.Children.Add(cards);
            comparison = new TextBlock
            {
                FontWeight = FontWeights.SemiBold,
                Foreground = B("#183F36"),
                Margin = new Thickness(2, 6, 2, 12)
            }; body.Children.Add(comparison);
            warning = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Foreground = B("#9A6418"),
                Background = B("#FFF7E6"),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 14)
            };
            body.Children.Add(warning);
            body.Children.Add(new TextBlock
            {
                Text = "المبيعات اليومية داخل الفترة",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = B("#183F36"),
                Margin = new Thickness(0, 4, 0, 8)
            });
            daily = new StackPanel(); body.Children.Add(daily);
            body.Children.Add(new TextBlock
            {
                Text = "مقارنة المؤشرات المالية",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = B("#183F36"),
                Margin = new Thickness(0, 18, 0, 8)
            });
            comparisonChart = new StackPanel(); body.Children.Add(comparisonChart);
            body.Children.Add(new TextBlock
            {
                Text = "أفضل 5 منتجات مبيعًا",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = B("#183F36"),
                Margin = new Thickness(0, 18, 0, 8)
            });
            topProducts = new StackPanel(); body.Children.Add(topProducts);
            body.Children.Add(new TextBlock
            {
                Text = "الأصناف منخفضة المخزون",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = B("#183F36"),
                Margin = new Thickness(0, 18, 0, 8)
            });
            lowStock = new StackPanel();
            body.Children.Add(lowStock);

            body.Children.Add(new TextBlock
            {
                Text = "الأدوية القريبة من انتهاء الصلاحية",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = B("#183F36"),
                Margin = new Thickness(0, 18, 0, 8)
            });
            expiry = new StackPanel();
            body.Children.Add(expiry);

            body.Children.Add(new TextBlock
            {
                Text = "التنبيهات الذكية",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = B("#183F36"),
                Margin = new Thickness(0, 18, 0, 8)
            });
            alerts = new StackPanel(); body.Children.Add(alerts);
            body.Children.Add(new TextBlock
            {
                Text = "ملاحظة: المرتجعات تخصم في تاريخ تسجيلها. تكلفة المرتجع تخصم من تكلفة البضاعة فقط عند إعادته للمخزون. قيمة المخزون بالتكلفة تشمل التشغيلات المنتهية إن وجدت.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = B("#64736F"),
                Margin = new Thickness(0, 14, 0, 8)
            });
            scroll.Content = body; root.Children.Add(scroll); Content = root;
        }

        private void PeriodChanged(object sender, SelectionChangedEventArgs e)
        {
            if (customPanel != null) customPanel.Visibility = period.SelectedIndex == 3
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void GetDates(out DateTime from, out DateTime to)
        {
            DateTime today = DateTime.Today;
            switch (period.SelectedIndex)
            {
                case 1: from = today.AddDays(-6); to = today; break;
                case 2: from = new DateTime(today.Year, today.Month, 1); to = today; break;
                case 3: from = fromPicker.SelectedDate ?? today; to = toPicker.SelectedDate ?? today; break;
                default: from = today; to = today; break;
            }
        }

        private void RefreshData()
        {
            try
            {
                DateTime from, to; GetDates(out from, out to);
                if (to.Date < from.Date)
                {
                    MessageBox.Show("تاريخ النهاية يجب ألا يسبق تاريخ البداية.");
                    return;
                }
                var d = service.Get(userId, from, to);
                int span = (to.Date - from.Date).Days + 1;
                var prev = service.Get(userId, from.AddDays(-span), from.AddDays(-1));

                cards.Children.Clear();
                AddRow(Card("صافي المبيعات", d.NetSales, "#16865D", prev.NetSales, true),
                    Card("تكلفة البضاعة المباعة", d.Cost, "#B7791F", prev.Cost, false),
                    Card("المصروفات التشغيلية", d.Expenses, "#B7791F", prev.Expenses, false));
                AddRow(d.Complete
                        ? Card(
                            "صافي الربح الفعلي",
                            d.NetProfit,
                            d.NetProfit >= 0 ? "#16865D" : "#A83232",
                            prev.Complete ? (double?)prev.NetProfit : null,
                            true)
                        : Card(
                            "صافي الربح الفعلي",
                            "غير مكتمل",
                            "#B7791F"),
                    Card("عدد فواتير البيع", d.Invoices.ToString("N0"), "#183F36", d.Invoices, prev.Invoices, true),
                    Card("متوسط الفاتورة", d.Average, "#183F36", prev.Average, true));
                AddRow(Card("إجمالي المرتجعات", d.Returns, "#A83232", prev.Returns, false),
                    Card(
                        "القيمة الدفترية للمخزون",
                        d.StockValueComplete
                            ? d.StockValue.ToString("N2")
                            : "غير مكتمل",
                        "#183F36"),
                    Card("المبيعات قبل المرتجعات", d.GrossSales, "#183F36", prev.GrossSales, true));

                comparison.Text = "تتم مقارنة كل مؤشر بالفترة السابقة المماثلة في عدد الأيام.";
                warning.Text = d.Complete
                    ? "اكتملت مطابقة تكلفة المبيعات والمرتجعات مع طبقات التكلفة الفعلية."
                    : "تنبيه: توجد بنود بيع أو مرتجعات غير مكتملة التخصيص على طبقات التكلفة؛ صافي الربح غير نهائي.";

                if (!d.StockValueComplete)
                {
                    warning.Text += " كما أن قيمة المخزون غير مكتملة بسبب اختلاف رصيد بعض التشغيلات عن طبقات تكلفتها.";
                }
                DrawDaily(d);
                DrawComparison(d);
                DrawTopProducts(from, to);
                DrawOperationalAlerts(d);
                DrawAlerts(d, prev);
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("حساب مؤشرات الأداء KPI", ex);
            }
        }

        private void AddRow(params Border[] items)
        {
            var row = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 8) };
            foreach (var item in items) row.Children.Add(item);
            cards.Children.Add(row);
        }

        private Border Card(string title, double value, string color)
        {
            return BuildCard(title, value.ToString("N2"), color, null, null, true);
        }

        private Border Card(string title, string value, string color)
        {
            return BuildCard(title, value, color, null, null, true);
        }

        private Border Card(string title, double value, string color, double? previousValue, bool increaseIsPositive)
        {
            return BuildCard(title, value.ToString("N2"), color, value, previousValue, increaseIsPositive);
        }

        private Border Card(string title, string value, string color, double currentValue,
            double? previousValue, bool increaseIsPositive)
        {
            return BuildCard(title, value, color, currentValue, previousValue, increaseIsPositive);
        }

        private Border BuildCard(string title, string value, string color, double? currentValue,
            double? previousValue, bool increaseIsPositive)
        {
            var stack = new StackPanel();
            stack.Children.Add(new Border
            {
                Height = 4,
                Width = 38,
                Background = B(color),
                CornerRadius = new CornerRadius(2),
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 0, 10)
            });
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13,
                Foreground = B("#64736F"),
                TextWrapping = TextWrapping.Wrap
            });
            stack.Children.Add(new TextBlock
            {
                Text = value,
                FontSize = 22,
                FontWeight = FontWeights.Bold,
                Foreground = B(color),
                Margin = new Thickness(0, 8, 0, 0)
            });

            if (currentValue.HasValue && previousValue.HasValue)
                stack.Children.Add(BuildTrend(currentValue.Value, previousValue.Value, increaseIsPositive));

            return new Border
            {
                Background = Brushes.White,
                BorderBrush = B("#E1EAE5"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16),
                Margin = new Thickness(5),
                MinHeight = 112,
                Child = stack
            };
        }

        private TextBlock BuildTrend(double current, double previous, bool increaseIsPositive)
        {
            string text;
            string foreground;
            string background;

            if (Math.Abs(current - previous) < 0.000001)
            {
                text = "• دون تغيير عن الفترة السابقة";
                foreground = "#64736F";
                background = "#F1F4F2";
            }
            else if (Math.Abs(previous) < 0.000001)
            {
                text = "جديد مقارنة بالفترة السابقة";
                bool positive = current > 0 ? increaseIsPositive : !increaseIsPositive;
                foreground = positive ? "#16865D" : "#A83232";
                background = positive ? "#EAF6F0" : "#FCEEEE";
            }
            else
            {
                bool increased = current > previous;
                double change = Math.Abs((current - previous) / Math.Abs(previous) * 100.0);
                bool positive = increased == increaseIsPositive;
                text = (increased ? "▲ " : "▼ ") + change.ToString("N1") + "% عن الفترة السابقة";
                foreground = positive ? "#16865D" : "#A83232";
                background = positive ? "#EAF6F0" : "#FCEEEE";
            }

            return new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B(foreground),
                Background = B(background),
                Padding = new Thickness(7, 4, 7, 4),
                Margin = new Thickness(0, 9, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
        }

        private void DrawDaily(KpiData d)
        {
            daily.Children.Clear();
            if (d.Days.Count == 0)
            {
                daily.Children.Add(new TextBlock
                {
                    Text = "لا توجد مبيعات مسجلة في الفترة المحددة.",
                    Foreground = B("#64736F")
                }); return;
            }
            double max = 1; foreach (var item in d.Days) if (item.Amount > max) max = item.Amount;
            foreach (var item in d.Days)
            {
                var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(95) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                var date = new TextBlock { Text = item.Date, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(date, 0); row.Children.Add(date);
                var track = new Border
                {
                    Height = 12,
                    Background = B("#E8EFEC"),
                    CornerRadius = new CornerRadius(6),
                    VerticalAlignment = VerticalAlignment.Center
                };
                track.Child = new Border
                {
                    Width = Math.Max(2, 400 * item.Amount / max),
                    Height = 12,
                    Background = B("#16865D"),
                    CornerRadius = new CornerRadius(6),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                Grid.SetColumn(track, 1); row.Children.Add(track);
                var amount = new TextBlock
                {
                    Text = item.Amount.ToString("N2"),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                Grid.SetColumn(amount, 2); row.Children.Add(amount); daily.Children.Add(row);
            }
        }


        private void DrawComparison(KpiData d)
        {
            comparisonChart.Children.Clear();

            double max = Math.Max(1, Math.Max(
                Math.Max(d.GrossSales, d.Cost),
                Math.Max(d.Expenses, Math.Abs(d.NetProfit))));

            AddComparisonBar("المبيعات قبل المرتجعات", d.GrossSales, max, "#16865D");
            AddComparisonBar("تكلفة البضاعة", d.Cost, max, "#B7791F");
            AddComparisonBar("المصروفات", d.Expenses, max, "#64736F");

            if (d.Complete)
                AddComparisonBar("صافي الربح", d.NetProfit, max,
                    d.NetProfit >= 0 ? "#16865D" : "#A83232");
            else
                comparisonChart.Children.Add(new TextBlock
                {
                    Text = "صافي الربح غير معروض لأن توزيع بعض البنود على التشغيلات غير مكتمل.",
                    Foreground = B("#A83232"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 5, 2, 8)
                });
        }

        private void AddComparisonBar(string title, double value, double max, string color)
        {
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(115) });

            var label = new TextBlock
            {
                Text = title,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(label, 0);
            row.Children.Add(label);

            var track = new Border
            {
                Height = 13,
                Background = B("#E8EFEC"),
                CornerRadius = new CornerRadius(6),
                VerticalAlignment = VerticalAlignment.Center
            };
            track.Child = new Border
            {
                Width = Math.Max(2, 320 * Math.Abs(value) / max),
                Height = 13,
                Background = B(color),
                CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            Grid.SetColumn(track, 1);
            row.Children.Add(track);

            var amount = new TextBlock
            {
                Text = value.ToString("N2"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(8, 0, 0, 0)
            };
            Grid.SetColumn(amount, 2);
            row.Children.Add(amount);
            comparisonChart.Children.Add(row);
        }

        private void DrawOperationalAlerts(KpiData data)
        {
            lowStock.Children.Clear();
            expiry.Children.Clear();

            AddOperationalSectionEmptyState(
                lowStock,
                data.LowStockItems.Count == 0
                    ? "لا توجد أصناف أقل من الحد الأدنى المحدد للمخزون."
                    : "عدد الأصناف منخفضة المخزون: " +
                        data.LowStockItems.Count.ToString("N0"));

            int lowCount = 0;
            foreach (var item in data.LowStockItems)
            {
                if (lowCount++ >= 10) break;

                AddOperationalItem(
                    lowStock,
                    item.ProductName,
                    "الرصيد المتاح: " + item.AvailableQuantity.ToString("N2") +
                    " " + item.UnitName +
                    "  |  الحد الأدنى: " + item.MinimumQuantity.ToString("N2") +
                    " " + item.UnitName,
                    "#B7791F");
            }

            AddOperationalSectionEmptyState(
                expiry,
                data.ExpiryItems.Count == 0
                    ? "لا توجد تشغيلات منتهية أو ستنتهي خلال 90 يومًا."
                    : "عدد التشغيلات المنتهية أو القريبة من الانتهاء: " +
                        data.ExpiryItems.Count.ToString("N0"));

            int expiryCount = 0;
            foreach (var item in data.ExpiryItems)
            {
                if (expiryCount++ >= 15) break;

                string status = item.DaysRemaining < 0
                    ? "منتهي منذ " + Math.Abs(item.DaysRemaining) + " يوم"
                    : item.DaysRemaining == 0
                        ? "ينتهي اليوم"
                        : "متبقي " + item.DaysRemaining + " يوم";

                AddOperationalItem(
                    expiry,
                    item.ProductName,
                    "الصلاحية: " + item.ExpiryDate.ToString(
                        "yyyy-MM-dd", CultureInfo.InvariantCulture) +
                    "  |  " + status +
                    "  |  الكمية: " + item.Quantity.ToString("N2") +
                    (string.IsNullOrWhiteSpace(item.BatchNumber)
                        ? string.Empty
                        : "  |  التشغيلة: " + item.BatchNumber),
                    item.DaysRemaining < 0 ? "#A83232" : "#B7791F");
            }
        }

        private void AddOperationalSectionEmptyState(
            StackPanel panel,
            string message)
        {
            panel.Children.Add(new TextBlock
            {
                Text = message,
                Foreground = B("#64736F"),
                Background = Brushes.White,
                Padding = new Thickness(10),
                Margin = new Thickness(2, 2, 2, 6),
                TextWrapping = TextWrapping.Wrap
            });
        }

        private void AddOperationalItem(
            StackPanel panel,
            string title,
            string detail,
            string color)
        {
            var content = new StackPanel();
            content.Children.Add(new TextBlock
            {
                Text = title,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("#183F36"),
                TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(new TextBlock
            {
                Text = detail,
                Foreground = B("#64736F"),
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });

            panel.Children.Add(new Border
            {
                Background = Brushes.White,
                BorderBrush = B("#E1EAE5"),
                BorderThickness = new Thickness(1, 1, 4, 1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10),
                Margin = new Thickness(2, 2, 2, 5),
                Child = content
            });
        }

        private void DrawAlerts(KpiData current, KpiData previous)
        {
            alerts.Children.Clear();
            int count = 0;

            if (previous.NetSales > 0 &&
                current.NetSales < previous.NetSales * 0.80)
            {
                double decrease = (previous.NetSales - current.NetSales) / previous.NetSales * 100.0;
                AddAlert("انخفاض المبيعات",
                    "انخفض صافي المبيعات بنسبة " + decrease.ToString("N1", CultureInfo.CurrentCulture) +
                    "% مقارنة بالفترة السابقة.",
                    "#A83232");
                count++;
            }

            if (previous.Expenses > 0 &&
                current.Expenses > previous.Expenses * 1.20)
            {
                double increase = (current.Expenses - previous.Expenses) / previous.Expenses * 100.0;
                AddAlert("ارتفاع المصروفات",
                    "زادت المصروفات التشغيلية بنسبة " + increase.ToString("N1", CultureInfo.CurrentCulture) +
                    "% مقارنة بالفترة السابقة.",
                    "#B7791F");
                count++;
            }

            if (current.Complete && previous.Complete && previous.NetProfit > 0 &&
                current.NetProfit < previous.NetProfit * 0.80)
            {
                double decrease = (previous.NetProfit - current.NetProfit) / previous.NetProfit * 100.0;
                AddAlert("انخفاض صافي الربح",
                    "انخفض صافي الربح بنسبة " + decrease.ToString("N1", CultureInfo.CurrentCulture) +
                    "% مقارنة بالفترة السابقة.",
                    "#A83232");
                count++;
            }

            if (current.GrossSales > 0 &&
                current.Returns / current.GrossSales > 0.10)
            {
                double ratio = current.Returns / current.GrossSales * 100.0;
                AddAlert("ارتفاع المرتجعات",
                    "تمثل المرتجعات " + ratio.ToString("N1", CultureInfo.CurrentCulture) +
                    "% من إجمالي المبيعات خلال الفترة المحددة.",
                    "#B7791F");
                count++;
            }

            if (count == 0)
            {
                alerts.Children.Add(new TextBlock
                {
                    Text = "لا توجد تنبيهات وفق الحدود المحددة للفترة الحالية.",
                    Foreground = B("#64736F"),
                    Background = Brushes.White,
                    Padding = new Thickness(12),
                    TextWrapping = TextWrapping.Wrap
                });
            }
        }

        private void AddAlert(string title, string detail, string color)
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontWeight = FontWeights.Bold,
                Foreground = B(color),
                FontSize = 14
            });
            stack.Children.Add(new TextBlock
            {
                Text = detail,
                Foreground = B("#4B5B55"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            });

            alerts.Children.Add(new Border
            {
                Background = Brushes.White,
                BorderBrush = B(color),
                BorderThickness = new Thickness(1, 1, 4, 1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12),
                Margin = new Thickness(2, 3, 2, 3),
                Child = stack
            });
        }

        private void DrawTopProducts(DateTime from, DateTime to)
        {
            topProducts.Children.Clear();

            var reportService = new SalesReportsService();
            var products = reportService.GetTopSellingProducts(userId, from, to);

            if (products == null || products.Count == 0)
            {
                topProducts.Children.Add(new TextBlock
                {
                    Text = "لا توجد منتجات مباعة في الفترة المحددة.",
                    Foreground = B("#64736F")
                });
                return;
            }

            int shown = 0;
            foreach (var product in products)
            {
                if (shown >= 5) break;

                var card = new Border
                {
                    Background = Brushes.White,
                    BorderBrush = B("#E1EAE5"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(12),
                    Margin = new Thickness(2, 3, 2, 3)
                };

                var stack = new StackPanel();
                stack.Children.Add(new TextBlock
                {
                    Text = (shown + 1).ToString() + ". " + product.ProductName,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = B("#183F36"),
                    TextWrapping = TextWrapping.Wrap
                });
                stack.Children.Add(new TextBlock
                {
                    Text = "صافي الكمية: " + product.NetQuantity.ToString("N2")
                        + "    |    صافي المبيعات: " + product.NetSales.ToString("N2"),
                    Foreground = B("#64736F"),
                    Margin = new Thickness(0, 5, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                });

                card.Child = stack;
                topProducts.Children.Add(card);
                shown++;
            }
        }

        private static SolidColorBrush B(string hex)

        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }
    }

    internal sealed class KpiDashboardService
    {
        private readonly string cs;

        public KpiDashboardService()
        {
            var db = new DatabaseManager();
            db.InitializeDatabase();

            cs = "Data Source=" + db.GetDatabasePath() + ";Version=3;";

            // تهيئة جدول المصروفات قبل قراءة المؤشرات.
            ExpenseService.EnsureDatabaseSchema(cs);
        }

        public KpiData Get(int userId, DateTime fromDate, DateTime toDate)
        {
            if (userId <= 0)
                throw new UnauthorizedAccessException(
                    "رقم المستخدم غير صحيح.");

            if (toDate.Date < fromDate.Date)
                throw new ArgumentException(
                    "نطاق التاريخ غير صحيح.");

            // حماية مستقلة على مستوى الخدمة: المدير فقط.
            using (var connection = new SQLiteConnection(cs))
            {
                connection.Open();

                using (var command = new SQLiteCommand(@"
                    SELECT Role, IsActive
                    FROM Users
                    WHERE Id = @UserId
                    LIMIT 1;",
                    connection))
                {
                    command.Parameters.AddWithValue("@UserId", userId);

                    using (var reader = command.ExecuteReader())
                    {
                        if (!reader.Read() ||
                            Convert.ToInt32(reader["IsActive"]) != 1 ||
                            !string.Equals(
                                Convert.ToString(reader["Role"]),
                                "Manager",
                                StringComparison.OrdinalIgnoreCase))
                        {
                            throw new UnauthorizedAccessException(
                                "مؤشرات الأداء مخصصة لمدير النظام فقط.");
                        }
                    }
                }
            }

            var data = new KpiData();

            // الاعتماد على خدمة التقارير الموحدة لحساب صافي المبيعات
            // وتكلفة طبقات الشراء الفعلية وتكلفة المرتجعات والمصروفات.
            var summary = new SalesReportsService().GetSummary(
                userId,
                fromDate,
                toDate);

            data.Invoices = summary.InvoiceCount;
            data.Returns = summary.TotalReturns;
            data.NetSales = summary.TotalSales;
            data.GrossSales = summary.TotalSales + summary.TotalReturns;
            data.Cost = summary.TotalCost;
            data.Expenses = summary.TotalExpenses;
            data.NetProfit = summary.NetProfit;
            data.CostComplete = summary.IsCostComplete;
            data.Average = data.Invoices == 0
                ? 0
                : data.GrossSales / data.Invoices;

            string from = fromDate.Date.ToString(
                "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture);

            string to = toDate.Date.AddDays(1).ToString(
                "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture);

            using (var connection = new SQLiteConnection(cs))
            {
                connection.Open();

                Action<SQLiteCommand> addDates = command =>
                {
                    command.Parameters.AddWithValue("@FromDate", from);
                    command.Parameters.AddWithValue("@ToDate", to);
                };

                // المبيعات اليومية الإجمالية قبل خصم المرتجعات.
                using (var command = new SQLiteCommand(@"
                    SELECT
                        substr(CreatedAt, 1, 10) AS SaleDate,
                        COALESCE(SUM(Total), 0) AS TotalSales
                    FROM SalesInvoices
                    WHERE Status = 'Completed'
                      AND CreatedAt >= @FromDate
                      AND CreatedAt < @ToDate
                    GROUP BY substr(CreatedAt, 1, 10)
                    ORDER BY SaleDate;",
                    connection))
                {
                    addDates(command);

                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            data.Days.Add(new KpiDay
                            {
                                Date = Convert.ToString(reader["SaleDate"]),
                                Amount = Convert.ToDouble(reader["TotalSales"])
                            });
                        }
                    }
                }

                // قيمة المخزون من المتبقي الفعلي في طبقات التكلفة،
                // وليس من متوسط سعر الشراء المخزن في Batches.
                using (var command = new SQLiteCommand(@"
                    SELECT COALESCE(
                        SUM(RemainingQuantity * UnitCost),
                        0)
                    FROM InventoryCostLayers
                    WHERE RemainingQuantity > 0;",
                    connection))
                {
                    data.StockValue = Convert.ToDouble(
                        command.ExecuteScalar());
                }

                // لا نعرض القيمة الدفترية باعتبارها مكتملة إذا لم تتطابق
                // كميات التشغيلات مع مجموع كميات طبقات تكلفتها.
                using (var command = new SQLiteCommand(@"
                    SELECT COUNT(*)
                    FROM Batches b
                    WHERE ABS(
                        COALESCE(b.Quantity, 0) -
                        COALESCE((
                            SELECT SUM(l.RemainingQuantity)
                            FROM InventoryCostLayers l
                            WHERE l.BatchId = b.Id
                        ), 0)
                    ) > 0.000001;",
                    connection))
                {
                    data.StockValueComplete =
                        Convert.ToInt32(command.ExecuteScalar()) == 0;
                }

                // الأصناف التي لها حد أدنى محدد ورصيد صالح للبيع أقل منه.
                using (var command = new SQLiteCommand(@"
                    SELECT
                        stock.ProductName,
                        stock.UnitName,
                        stock.MinimumStockLevel,
                        stock.AvailableQuantity
                    FROM (
                        SELECT
                            p.Name AS ProductName,
                            COALESCE(p.UnitName, '') AS UnitName,
                            p.MinimumStockLevel,
                            COALESCE((
                                SELECT SUM(b.Quantity)
                                FROM Batches b
                                WHERE b.ProductId = p.Id
                                  AND b.Quantity > 0
                                  AND (
                                      COALESCE(TRIM(b.ExpiryDate), '') = ''
                                      OR date(b.ExpiryDate) >= date(@Today)
                                  )
                            ), 0) AS AvailableQuantity
                        FROM Products p
                        WHERE p.IsArchived = 0
                          AND p.MinimumStockLevel > 0
                    ) stock
                    WHERE stock.AvailableQuantity < stock.MinimumStockLevel
                    ORDER BY
                        (stock.MinimumStockLevel - stock.AvailableQuantity) DESC,
                        stock.ProductName COLLATE NOCASE ASC;",
                    connection))
                {
                    command.Parameters.AddWithValue(
                        "@Today",
                        DateTime.Today.ToString(
                            "yyyy-MM-dd",
                            CultureInfo.InvariantCulture));

                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            data.LowStockItems.Add(new KpiLowStockItem
                            {
                                ProductName = Convert.ToString(reader["ProductName"]),
                                UnitName = Convert.ToString(reader["UnitName"]),
                                MinimumQuantity = Convert.ToDouble(
                                    reader["MinimumStockLevel"]),
                                AvailableQuantity = Convert.ToDouble(
                                    reader["AvailableQuantity"])
                            });
                        }
                    }
                }

                // التشغيلات المنتهية أو التي ستنتهي خلال 90 يومًا.
                using (var command = new SQLiteCommand(@"
                    SELECT
                        p.Name AS ProductName,
                        COALESCE(b.BatchNumber, '') AS BatchNumber,
                        b.ExpiryDate,
                        b.Quantity,
                        CAST(
                            julianday(date(b.ExpiryDate)) -
                            julianday(date(@Today))
                            AS INTEGER
                        ) AS DaysRemaining
                    FROM Batches b
                    INNER JOIN Products p ON p.Id = b.ProductId
                    WHERE p.IsArchived = 0
                      AND b.Quantity > 0
                      AND TRIM(COALESCE(b.ExpiryDate, '')) <> ''
                      AND date(b.ExpiryDate) IS NOT NULL
                      AND date(b.ExpiryDate) <= date(@LastAlertDate)
                    ORDER BY
                        date(b.ExpiryDate) ASC,
                        p.Name COLLATE NOCASE ASC,
                        b.Id ASC;",
                    connection))
                {
                    command.Parameters.AddWithValue(
                        "@Today",
                        DateTime.Today.ToString(
                            "yyyy-MM-dd",
                            CultureInfo.InvariantCulture));
                    command.Parameters.AddWithValue(
                        "@LastAlertDate",
                        DateTime.Today.AddDays(90).ToString(
                            "yyyy-MM-dd",
                            CultureInfo.InvariantCulture));

                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            DateTime expiryDate;
                            if (!DateTime.TryParseExact(
                                Convert.ToString(reader["ExpiryDate"]).Trim(),
                                "yyyy-MM-dd",
                                CultureInfo.InvariantCulture,
                                DateTimeStyles.None,
                                out expiryDate))
                            {
                                continue;
                            }

                            data.ExpiryItems.Add(new KpiExpiryItem
                            {
                                ProductName = Convert.ToString(reader["ProductName"]),
                                BatchNumber = Convert.ToString(reader["BatchNumber"]),
                                ExpiryDate = expiryDate,
                                Quantity = Convert.ToDouble(reader["Quantity"]),
                                DaysRemaining = Convert.ToInt32(
                                    reader["DaysRemaining"])
                            });
                        }
                    }
                }
            }

            return data;
        }
    }

    internal sealed class KpiData
    {
        public int Invoices;
        public double GrossSales, Returns, NetSales, Cost, Expenses,
            NetProfit, Average, StockValue;

        public bool CostComplete;
        public bool StockValueComplete;

        public List<KpiLowStockItem> LowStockItems =
            new List<KpiLowStockItem>();

        public List<KpiExpiryItem> ExpiryItems =
            new List<KpiExpiryItem>();

        public bool Complete
        {
            get { return CostComplete; }
        }

        public System.Collections.Generic.List<KpiDay> Days =
            new System.Collections.Generic.List<KpiDay>();
    }
    internal sealed class KpiDay { public string Date; public double Amount; }

    internal sealed class KpiLowStockItem
    {
        public string ProductName;
        public string UnitName;
        public double MinimumQuantity;
        public double AvailableQuantity;
    }

    internal sealed class KpiExpiryItem
    {
        public string ProductName;
        public string BatchNumber;
        public DateTime ExpiryDate;
        public double Quantity;
        public int DaysRemaining;
    }
}