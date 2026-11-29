using System;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Input;
using Ocore.desktop.Services;

namespace Ocore.desktop.Views
{
    public sealed class InventoryAuditWindow : Window
    {
        private readonly int currentUserId;
        private readonly InventoryAuditService auditService;
        private readonly InventoryAuditQueryService queryService;
        private DataGrid sessionsGrid, itemsGrid, pendingGrid, eventsGrid;
        private TextBox reasonBox, noteBox;
        private DataView itemsView;
        private DataTable availableBatchesTable, availableProductsTable;
        private readonly Dictionary<ComboBox, DataView> auditProductViews = new Dictionary<ComboBox, DataView>();
        private TextBlock progressText, selectedSessionText;
        private int selectedSessionId;

        public InventoryAuditWindow(int userId, string role)
        {
            if (!string.Equals(role, "Manager", StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("شاشة الجرد متاحة للمدير فقط.");

            currentUserId = userId;
            auditService = new InventoryAuditService();
            queryService = new InventoryAuditQueryService();
            Title = "إدارة الجرد ومراجعة الفروق";
            Width = 1320;
            Height = 850;
            MinWidth = 1050;
            MinHeight = 700;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FlowDirection = FlowDirection.RightToLeft;
            Background = new SolidColorBrush(Color.FromRgb(243, 246, 248));
            Content = BuildLayout();
            Closing += InventoryAuditWindow_Closing;
            Loaded += (sender, args) => Dispatcher.BeginInvoke(new Action(FocusEntrySearchRow), DispatcherPriority.Loaded);
            LoadAvailableProducts();
            LoadSessions();
            StartNewInvoice();
        }

        private UIElement BuildLayout()
        {
            var root = new Grid
            {
                Margin = new Thickness(8),
                Background = new SolidColorBrush(Color.FromRgb(238, 242, 240))
            };

            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(125) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var primary = new SolidColorBrush(Color.FromRgb(36, 75, 65));
            var line = new SolidColorBrush(Color.FromRgb(205, 214, 210));
            var headerBackground = new SolidColorBrush(Color.FromRgb(229, 235, 232));

            // شريط علوي بسيط بدل تصميم الفاتورة والبطاقات.
            var toolbar = new DockPanel
            {
                LastChildFill = false,
                Margin = new Thickness(0, 0, 0, 6)
            };

            var title = new TextBlock
            {
                Text = "الجرد — جدول الأصناف",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = primary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 14, 0)
            };
            DockPanel.SetDock(title, Dock.Right);
            toolbar.Children.Add(title);

            var toolbarButtons = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            toolbarButtons.Children.Add(MakeButton("جلسة جرد جديدة", StartNewInvoice));
            toolbarButtons.Children.Add(MakeButton("إضافة صف", AddInvoiceSearchRow));
            toolbarButtons.Children.Add(MakeButton("تحديث", RefreshAll));
            toolbarButtons.Children.Add(MakeButton("التقارير", OpenInventoryReports));
            toolbarButtons.Children.Add(MakeButton("إعدادات التتبع", OpenTrackingSettings));
            DockPanel.SetDock(toolbarButtons, Dock.Left);
            toolbar.Children.Add(toolbarButtons);
            Grid.SetRow(toolbar, 0);
            root.Children.Add(toolbar);

            // معلومات الجلسة في سطر واحد لتوفير مساحة أكبر للجدول.
            var sessionBar = new Grid
            {
                Background = Brushes.White,
                Margin = new Thickness(0, 0, 0, 5)
            };
            sessionBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            sessionBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            sessionBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sessionBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });

            selectedSessionText = new TextBlock
            {
                Text = "اختر جلسة جرد أو ابدأ جلسة جديدة",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = primary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 5, 8, 5),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(selectedSessionText, 0);
            sessionBar.Children.Add(selectedSessionText);

            progressText = new TextBlock
            {
                Text = "التقدم: —",
                FontSize = 11,
                Foreground = primary,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(5)
            };
            Grid.SetColumn(progressText, 1);
            sessionBar.Children.Add(progressText);

            reasonBox = new TextBox
            {
                Width = 185,
                Height = 28,
                Margin = new Thickness(4),
                Padding = new Thickness(6, 2, 6, 2),
                FontSize = 11,
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = "سبب بدء الجرد أو سبب إلغاء الجلسة"
            };
            Grid.SetColumn(reasonBox, 2);
            sessionBar.Children.Add(reasonBox);

            sessionsGrid = CreateGrid();
            sessionsGrid.Height = 64;
            sessionsGrid.MinHeight = 58;
            sessionsGrid.MaxHeight = 68;
            sessionsGrid.Margin = new Thickness(4, 2, 4, 2);
            sessionsGrid.SelectionChanged += SessionsGrid_SelectionChanged;
            sessionsGrid.Background = Brushes.White;
            sessionsGrid.BorderBrush = line;
            sessionsGrid.BorderThickness = new Thickness(1);
            Grid.SetColumn(sessionsGrid, 3);
            sessionBar.Children.Add(sessionsGrid);

            Grid.SetRow(sessionBar, 1);
            root.Children.Add(sessionBar);

            // مساحة العمل الرئيسية: جدول فقط، بخطوط واضحة ورؤوس ثابتة.
            var gridHost = new Border
            {
                Background = Brushes.White,
                BorderBrush = line,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(1)
            };

            itemsGrid = CreateItemsGrid();
            itemsGrid.SelectionMode = DataGridSelectionMode.Extended;
            itemsGrid.SelectionChanged += ItemsGrid_SelectionChanged;
            itemsGrid.CellEditEnding += ItemsGrid_CellEditEnding;
            itemsGrid.PreviewKeyDown += ItemsGrid_PreviewKeyDown;
            itemsGrid.MinHeight = 220;
            itemsGrid.RowHeight = 31;
            itemsGrid.FontSize = 11;
            itemsGrid.Background = Brushes.White;
            itemsGrid.Foreground = new SolidColorBrush(Color.FromRgb(35, 45, 40));
            itemsGrid.BorderThickness = new Thickness(0);
            itemsGrid.HorizontalGridLinesBrush = line;
            itemsGrid.VerticalGridLinesBrush = line;
            itemsGrid.AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(247, 249, 248));
            itemsGrid.GridLinesVisibility = DataGridGridLinesVisibility.All;
            itemsGrid.HeadersVisibility = DataGridHeadersVisibility.Column;
            itemsGrid.CanUserReorderColumns = true;
            itemsGrid.CanUserResizeColumns = true;
            itemsGrid.CanUserSortColumns = true;
            itemsGrid.IsReadOnly = false;
            gridHost.Child = itemsGrid;
            Grid.SetRow(gridHost, 2);
            root.Children.Add(gridHost);

            var actions = new WrapPanel
            {
                Margin = new Thickness(0, 6, 0, 4),
                Orientation = Orientation.Horizontal
            };
            actions.Children.Add(MakeButton("اعتماد الجرد", ApproveWholeSession));
            actions.Children.Add(MakeButton("إلغاء الجلسة", CancelSelectedSession));
            actions.Children.Add(MakeButton("معالجة الحركات", RetryPending));
            Grid.SetRow(actions, 3);
            root.Children.Add(actions);

            var activityTabs = new TabControl
            {
                Height = 125,
                Margin = new Thickness(0, 2, 0, 4),
                FontSize = 10
            };
            var pendingTab = new TabItem { Header = "الحركات المعلقة" };
            pendingGrid = CreateGrid();
            pendingTab.Content = pendingGrid;
            activityTabs.Items.Add(pendingTab);

            var eventsTab = new TabItem { Header = "سجل الأحداث" };
            eventsGrid = CreateGrid();
            eventsTab.Content = eventsGrid;
            activityTabs.Items.Add(eventsTab);

            Grid.SetRow(activityTabs, 4);
            root.Children.Add(activityTabs);

            var footer = new DockPanel { Margin = new Thickness(0, 1, 0, 0) };
            noteBox = new TextBox
            {
                Height = 28,
                MinWidth = 260,
                Margin = new Thickness(0, 0, 5, 0),
                Padding = new Thickness(6, 2, 6, 2),
                FontSize = 11,
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = "ملاحظة المدير أو سبب فرق الجرد"
            };
            footer.Children.Add(noteBox);
            var closeButton = MakeButton("إغلاق الشاشة", () => Close());
            DockPanel.SetDock(closeButton, Dock.Left);
            footer.Children.Add(closeButton);
            Grid.SetRow(footer, 5);
            root.Children.Add(footer);

            return root;
        }


        private void InventoryAuditWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (selectedSessionId <= 0) return;
            var selectedRow = sessionsGrid.SelectedItem as DataRowView;
            if (selectedRow == null ||
                !string.Equals(Convert.ToString(selectedRow["Status"]), "Open", StringComparison.OrdinalIgnoreCase))
                return;
            try
            {
                auditService.CancelSession(currentUserId, selectedSessionId,
                    "إلغاء تلقائي عند إغلاق شاشة الجرد.");
            }
            catch (Exception ex)
            {
                e.Cancel = true;
                Ocore.desktop.ErrorDialog.Show("إلغاء جلسة الجرد عند إغلاق الشاشة", ex);
            }
        }

        private DataGrid CreateItemsGrid()
        {
            var grid = new DataGrid
            {
                AutoGenerateColumns = true,
                IsReadOnly = false,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                SelectionUnit = DataGridSelectionUnit.FullRow,
                SelectionMode = DataGridSelectionMode.Extended,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.All,
                RowHeight = 38,
                FontSize = 11,
                Margin = new Thickness(0, 5, 0, 0),
                AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(246, 249, 247)),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            grid.AutoGeneratingColumn += ItemsGrid_AutoGeneratingColumn;
            return grid;
        }

        private void ItemsGrid_AutoGeneratingColumn(object sender, DataGridAutoGeneratingColumnEventArgs args)
        {
            string name = args.PropertyName;
            if (name == "IsEntryRow") { args.Cancel = true; return; }
            if (name == "ProductName")
            {
                args.Cancel = true;

                // احتفظ بعمود واحد فقط للصنف حتى لو أعاد WPF توليد الأعمدة عند تغيير مصدر البيانات.
                // الأعمدة الموجودة قد تكون DataGridTextColumn؛ احذفها وأنشئ عمود قالب صريحًا.
                var existingProductColumns = itemsGrid.Columns
                    .Where(column => string.Equals(column.SortMemberPath, "ProductName", StringComparison.Ordinal))
                    .ToList();
                foreach (var existingColumn in existingProductColumns)
                    itemsGrid.Columns.Remove(existingColumn);

                var productColumn = new DataGridTemplateColumn
                {
                    Header = "اسم الصنف / بحث",
                    Width = new DataGridLength(2.2, DataGridLengthUnitType.Star),
                    MinWidth = 230,
                    IsReadOnly = false,
                    CellTemplate = CreateAuditProductSearchTemplate("ProductName"),
                    CellEditingTemplate = CreateAuditProductSearchTemplate("ProductName"),
                    SortMemberPath = "ProductName"
                };

                itemsGrid.Columns.Add(productColumn);
                productColumn.DisplayIndex = 0;
                return;
            }
            if (name == "ProductCode")
            {
                args.Cancel = true;
                // لا نعدل خصائص قالب على DataGridColumn عام؛ ننشئ DataGridTemplateColumn صريحًا.
                var existingCodeColumns = itemsGrid.Columns
                    .Where(column => string.Equals(column.SortMemberPath, "ProductCode", StringComparison.Ordinal))
                    .ToList();
                foreach (var existingColumn in existingCodeColumns)
                    itemsGrid.Columns.Remove(existingColumn);
                var codeColumn = new DataGridTemplateColumn
                {
                    Header = "كود الصنف / بحث",
                    Width = new DataGridLength(1.15, DataGridLengthUnitType.Star),
                    MinWidth = 155,
                    CellTemplate = CreateAuditProductSearchTemplate("ProductCode"),
                    CellEditingTemplate = CreateAuditProductSearchTemplate("ProductCode"),
                    SortMemberPath = "ProductCode"
                };
                itemsGrid.Columns.Add(codeColumn);
                codeColumn.DisplayIndex = Math.Min(1, itemsGrid.Columns.Count - 1);
                return;
            }

            if (name == "Barcode")
            {
                args.Cancel = true;
                // استبدال أي عمود مولد تلقائيًا بعمود قالب قابل للبحث.
                var existingBarcodeColumns = itemsGrid.Columns
                    .Where(column => string.Equals(column.SortMemberPath, "Barcode", StringComparison.Ordinal))
                    .ToList();
                foreach (var existingColumn in existingBarcodeColumns)
                    itemsGrid.Columns.Remove(existingColumn);

                var barcodeColumn = new DataGridTemplateColumn
                {
                    Header = "باركود الصنف / بحث",
                    Width = new DataGridLength(1.25, DataGridLengthUnitType.Star),
                    MinWidth = 170,
                    IsReadOnly = false,
                    CellTemplate = CreateAuditProductSearchTemplate("Barcode"),
                    CellEditingTemplate = CreateAuditProductSearchTemplate("Barcode"),
                    SortMemberPath = "Barcode"
                };
                itemsGrid.Columns.Add(barcodeColumn);
                barcodeColumn.DisplayIndex = Math.Min(2, itemsGrid.Columns.Count - 1);
                return;
            }

            if (name == "PUnitName" || name == "UUnitName" || name == "UnitsPerPackageSnapshot" ||
                name == "ActualPQuantity" || name == "ActualUQuantity" ||
                name == "Id" || name == "ProductId" || name == "BatchId" ||
                name == "TargetType" || name == "TargetKey" || name == "AssignedUserId" ||
                name == "CountedBy" || name == "PurchasePriceSnapshot" ||
                name == "SourceRecordId" || name == "SessionId" || name == "EmployeeUserId")
            { args.Cancel = true; return; }

            args.Column.SortMemberPath = name;
            args.Column.IsReadOnly = name != "ActualQuantity";
            if (name == "Unit" || name == "UnitSnapshot") args.Column.Header = "الوحدات (P/U)";
            else if (name == "BookQuantity") args.Column.Header = "رصيد التشغيلة / الصلاحية";
            else if (name == "ActualQuantity") args.Column.Header = "الفعلي المكافئ P";
            else if (name == "VarianceQuantity") args.Column.Header = "الفرق";
            else if (name == "ItemStatus") args.Column.Header = "حالة البند";
            else if (name == "BatchNumber") args.Column.Header = "رقم التشغيلة";
            else if (name == "ExpiryDate") args.Column.Header = "الصلاحية";
            else if (name == "ProductCode") args.Column.Header = "كود الصنف";
            else if (name == "TargetKind") args.Column.Header = "نوع التتبع";
            else if (name == "AssignedEmployee") args.Column.Header = "المسؤول";
            else if (name == "CountedByName") args.Column.Header = "تم العد بواسطة";
            else if (name == "ManagerNote") args.Column.Header = "ملاحظة المدير";
        }

        private DataTemplate CreateAuditProductDisplayTemplate()
        {
            var panel = new FrameworkElementFactory(typeof(StackPanel));
            panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            panel.SetValue(StackPanel.VerticalAlignmentProperty, VerticalAlignment.Center);

            var name = new FrameworkElementFactory(typeof(TextBlock));
            name.SetBinding(TextBlock.TextProperty, new Binding("ProductName"));
            name.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            name.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            name.SetValue(TextBlock.MarginProperty, new Thickness(5, 3, 5, 3));
            panel.AppendChild(name);


            return new DataTemplate { VisualTree = panel };
        }

        private DataTemplate CreateAuditProductCodeDisplayTemplate()
        {
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding("ProductCode"));
            text.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            text.SetValue(TextBlock.MarginProperty, new Thickness(5, 3, 5, 3));
            return new DataTemplate { VisualTree = text };
        }

        private DataTemplate CreateAuditProductBarcodeDisplayTemplate()
        {
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding("Barcode"));
            text.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            text.SetValue(TextBlock.MarginProperty, new Thickness(5, 3, 5, 3));
            return new DataTemplate { VisualTree = text };
        }

        private DataTemplate CreateAuditProductSearchTemplate(string searchField)
        {
            var factory = new FrameworkElementFactory(typeof(ComboBox));
            factory.SetValue(FrameworkElement.UidProperty, searchField);
            factory.SetValue(ComboBox.IsEditableProperty, true);
            factory.SetValue(ComboBox.IsTextSearchEnabledProperty, false);
            factory.SetValue(ComboBox.StaysOpenOnEditProperty, true);
            factory.SetValue(ComboBox.DisplayMemberPathProperty, searchField);
            factory.SetBinding(ComboBox.TextProperty, new Binding(searchField)
            {
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
            });
            factory.SetValue(ComboBox.SelectedValuePathProperty, "ProductId");
            factory.SetValue(ComboBox.MinWidthProperty, 130.0);
            factory.SetValue(ComboBox.HeightProperty, 30.0);
            factory.SetValue(ComboBox.VerticalContentAlignmentProperty, VerticalAlignment.Center);

            var itemPanel = new FrameworkElementFactory(typeof(StackPanel));
            itemPanel.SetValue(StackPanel.OrientationProperty, Orientation.Vertical);
            var productName = new FrameworkElementFactory(typeof(TextBlock));
            productName.SetBinding(TextBlock.TextProperty, new Binding("ProductName"));
            productName.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            itemPanel.AppendChild(productName);

            var productCode = new FrameworkElementFactory(typeof(TextBlock));
            productCode.SetBinding(TextBlock.TextProperty, new Binding("ProductCode"));
            productCode.SetValue(TextBlock.FontSizeProperty, 10.0);
            productCode.SetValue(TextBlock.ForegroundProperty, Brushes.DimGray);
            itemPanel.AppendChild(productCode);

            var productBarcode = new FrameworkElementFactory(typeof(TextBlock));
            productBarcode.SetBinding(TextBlock.TextProperty, new Binding("Barcode"));
            productBarcode.SetValue(TextBlock.FontSizeProperty, 10.0);
            productBarcode.SetValue(TextBlock.ForegroundProperty, Brushes.Gray);
            itemPanel.AppendChild(productBarcode);

            factory.SetValue(ComboBox.ItemTemplateProperty, new DataTemplate { VisualTree = itemPanel });
            factory.AddHandler(FrameworkElement.LoadedEvent, new RoutedEventHandler(AuditProductComboBox_Loaded));
            return new DataTemplate { VisualTree = factory };
        }

        private static string EscapeDataViewLikeValue(string value)
        {
            return (value ?? string.Empty).Replace("'", "''")
                .Replace("[", "[[]").Replace("%", "[%]").Replace("*", "[*]");
        }

        private void LoadAvailableProducts()
        {
            try
            {
                availableBatchesTable = queryService.GetAvailableAuditTargets(currentUserId);
                availableProductsTable = queryService.GetAllActiveAuditProducts(currentUserId);
            }
            catch (Exception ex) { Ocore.desktop.ErrorDialog.Show("تحميل قائمة أصناف الجرد", ex); }
        }

        private void AuditProductComboBox_Loaded(object sender, RoutedEventArgs e)
        {
            var combo = sender as ComboBox;
            var row = combo == null ? null : combo.DataContext as DataRowView;
            if (combo == null || row == null || availableProductsTable == null) return;
            combo.Tag = "initializing";
            combo.IsEnabled = IsEntryRow(row);

            // اربط حدث الاختيار مباشرةً بالـ ComboBox بعد تحميله.
            combo.SelectionChanged -= AuditProductComboBox_SelectionChanged;

            var view = new DataView(availableProductsTable);
            auditProductViews[combo] = view;
            combo.ItemsSource = view;
            if (!IsEntryRow(row) && row.Row.Table.Columns.Contains("ProductId"))
                combo.SelectedValue = row["ProductId"] == DBNull.Value ? null : row["ProductId"];

            combo.ApplyTemplate();
            var editor = combo.Template.FindName("PART_EditableTextBox", combo) as TextBox;
            if (editor != null)
            {
                editor.TextChanged -= AuditProductSearchTextChanged;
                editor.TextChanged += AuditProductSearchTextChanged;
                editor.PreviewKeyDown -= AuditProductSearchKeyDown;
                editor.PreviewKeyDown += AuditProductSearchKeyDown;
            }

            // ابدأ استقبال الاختيارات بعد اكتمال تهيئة القائمة.
            combo.SelectionChanged += AuditProductComboBox_SelectionChanged;
            combo.Tag = "ready";
        }

        private void AuditProductSearchTextChanged(object sender, TextChangedEventArgs e)
        {
            var editor = sender as TextBox;
            var combo = editor == null ? null : FindAncestorComboBox(editor);
            if (combo == null || !auditProductViews.ContainsKey(combo)) return;
            var row = combo.DataContext as DataRowView;
            if (row == null || !IsEntryRow(row)) return;
            string term = EscapeDataViewLikeValue(editor.Text.Trim());
            string searchField = combo.Uid;
            if (searchField != "ProductName" && searchField != "ProductCode" && searchField != "Barcode")
                return;
            auditProductViews[combo].RowFilter = string.IsNullOrWhiteSpace(term)
                ? ""
                : searchField + " LIKE '%" + term + "%'";
            if (combo.Items.Count > 0) combo.IsDropDownOpen = true;
        }

        private void AuditProductSearchKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter && e.Key != Key.Tab) return;
            var editor = sender as TextBox;
            var combo = editor == null ? null : FindAncestorComboBox(editor);
            if (editor == null || combo == null || availableProductsTable == null) return;

            string scanned = editor.Text.Trim();
            if (string.IsNullOrWhiteSpace(scanned)) return;

            string searchField = combo.Uid;
            if (searchField != "ProductName" && searchField != "ProductCode" && searchField != "Barcode")
                return;

            var exactMatches = availableProductsTable.Rows.Cast<DataRow>()
                .Where(row =>
                {
                    string value = Convert.ToString(row[searchField]).Trim();
                    if (searchField == "Barcode")
                        return value.Split('|').Any(code =>
                            string.Equals(code.Trim(), scanned, StringComparison.OrdinalIgnoreCase));
                    return string.Equals(value, scanned, StringComparison.OrdinalIgnoreCase);
                })
                .GroupBy(row => Convert.ToInt32(row["ProductId"]))
                .Select(group => group.First())
                .ToList();

            if (exactMatches.Count == 1)
            {
                int productId = Convert.ToInt32(exactMatches[0]["ProductId"]);
                combo.SelectedValue = productId;
                combo.Text = Convert.ToString(exactMatches[0][searchField]);
                combo.IsDropDownOpen = false;
                e.Handled = true;
            }
        }

        private static ComboBox FindAncestorComboBox(DependencyObject child)
        {
            DependencyObject parent = child;
            while (parent != null && !(parent is ComboBox))
                parent = System.Windows.Media.VisualTreeHelper.GetParent(parent);
            return parent as ComboBox;
        }

        private void AuditProductComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var combo = sender as ComboBox;
            if (combo == null || !string.Equals(Convert.ToString(combo.Tag), "ready", StringComparison.Ordinal)) return;

            var entryRow = combo.DataContext as DataRowView;
            var product = combo.SelectedItem as DataRowView;
            if (entryRow == null || !IsEntryRow(entryRow) || product == null) return;

            int productId = Convert.ToInt32(product["ProductId"]);
            string productName = Convert.ToString(product["ProductName"]);

            entryRow["ProductId"] = productId;
            entryRow["ProductName"] = productName;
            if (entryRow.Row.Table.Columns.Contains("ProductCode"))
                entryRow["ProductCode"] = Convert.ToString(product["ProductCode"]);
            if (entryRow.Row.Table.Columns.Contains("Barcode"))
                entryRow["Barcode"] = Convert.ToString(product["Barcode"]);

            string productCode = Convert.ToString(product["ProductCode"]);
            string searchField = combo.Uid;
            combo.Text = searchField == "ProductName" ? productName :
                searchField == "ProductCode" ? productCode :
                Convert.ToString(product["Barcode"]);
            combo.Tag = "opening";
            AddProductToInvoiceRow(productId, combo);
        }

        private void AuditProductBatchPicker_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            if (button == null) return;

            int productId;
            if (button.Tag == null ||
                !int.TryParse(Convert.ToString(button.Tag), out productId) ||
                productId <= 0)
            {
                Warn("اختر الصنف أولًا من خانة الصنف.");
                return;
            }

            AddProductToInvoiceRow(productId, null);
        }

        private void AddProductToInvoiceRow(int productId, ComboBox sourceCombo)
        {
            if (availableBatchesTable == null)
            {
                if (sourceCombo != null) sourceCombo.Tag = "ready";
                Warn("قائمة الأصناف غير جاهزة. اضغط تحديث ثم حاول مرة أخرى.");
                return;
            }

            var selectedSession = sessionsGrid.SelectedItem as DataRowView;
            if (selectedSessionId > 0 &&
                (selectedSession == null || !string.Equals(Convert.ToString(selectedSession["Status"]), "Open", StringComparison.OrdinalIgnoreCase)))
            {
                if (sourceCombo != null) sourceCombo.Tag = "ready";
                Warn("هذه الجلسة ليست مفتوحة. اضغط «فاتورة جرد جديدة» لبدء جرد جديد.");
                return;
            }

            var productTargets = availableBatchesTable.AsEnumerable()
                .Where(row => Convert.ToInt32(row["ProductId"]) == productId).ToList();

            if (productTargets.Count == 0)
            {
                if (sourceCombo != null) sourceCombo.Tag = "ready";
                Warn("لا توجد تشغيلات أو كارتة صنف متاحة لهذا الصنف؛ ربما أُضيف بالفعل إلى جلسة جرد نشطة.");
                return;
            }

            var picker = new Window
            {
                Title = "اختيار التشغيلات وتواريخ الصلاحية",
                Width = 900,
                Height = 540,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FlowDirection = FlowDirection.RightToLeft,
                Background = Brushes.White
            };

            var layout = new DockPanel { Margin = new Thickness(12) };
            var heading = new TextBlock
            {
                Text = "الصنف: " + Convert.ToString(productTargets[0]["ProductName"]) +
                       " — حدد التشغيلة بالضغط عليها ثم اضغط Enter للإضافة",
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 10)
            };
            DockPanel.SetDock(heading, Dock.Top);
            layout.Children.Add(heading);

            var pickerTable = productTargets.CopyToDataTable();

            var choose = new DataGrid
            {
                AutoGenerateColumns = false,
                IsReadOnly = false,
                IsEnabled = true,
                Focusable = true,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                SelectionMode = DataGridSelectionMode.Extended,
                SelectionUnit = DataGridSelectionUnit.FullRow,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.All,
                RowHeight = 36,
                FontSize = 12,
                ItemsSource = pickerTable.DefaultView
            };
            choose.Columns.Add(new DataGridTextColumn { Header = "الكود", Binding = new Binding("ProductCode"), IsReadOnly = true, Width = 95 });
            choose.Columns.Add(new DataGridTextColumn { Header = "رقم التشغيلة", Binding = new Binding("BatchNumber"), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            choose.Columns.Add(new DataGridTextColumn { Header = "تاريخ الصلاحية", Binding = new Binding("ExpiryDate"), IsReadOnly = true, Width = 145 });
            choose.Columns.Add(new DataGridTextColumn { Header = "الرصيد", Binding = new Binding("Quantity"), IsReadOnly = true, Width = 95 });
            choose.Columns.Add(new DataGridTextColumn { Header = "الوحدة", Binding = new Binding("Unit"), IsReadOnly = true, Width = 100 });
            choose.Columns.Add(new DataGridTextColumn { Header = "النوع", Binding = new Binding("TargetKind"), IsReadOnly = true, Width = 120 });
            layout.Children.Add(choose);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 10, 0, 0)
            };
            Action addSelectedAction = () =>
            {
                choose.CommitEdit(DataGridEditingUnit.Cell, true);
                choose.CommitEdit(DataGridEditingUnit.Row, true);

                var selectedRows = choose.SelectedItems.Cast<object>()
                    .OfType<DataRowView>()
                    .Distinct()
                    .ToList();

                if (selectedRows.Count == 0 && choose.CurrentItem is DataRowView currentRow)
                    selectedRows.Add(currentRow);
                if (selectedRows.Count == 0)
                {
                    Warn("اختر تشغيلة واحدة أو أكثر، أو اختر كارتة الصنف إذا لم توجد تشغيلات.");
                    return;
                }

                bool productOnly = selectedRows.Any(row => row["BatchId"] == DBNull.Value);
                if (productOnly && selectedRows.Count != 1)
                {
                    Warn("كارتة الصنف تُضاف كبند واحد فقط.");
                    return;
                }

                var batchIds = selectedRows.Where(row => row["BatchId"] != DBNull.Value)
                    .Select(row => Convert.ToInt32(row["BatchId"])).Where(id => id > 0).Distinct().ToList();

                try
                {
                    int sessionId;
                    if (selectedSessionId <= 0)
                    {
                        string reason = string.IsNullOrWhiteSpace(reasonBox.Text)
                            ? "جرد سريع من فاتورة الجرد"
                            : reasonBox.Text.Trim();
                        sessionId = auditService.CreateSession(currentUserId, reason, batchIds, true, productId);
                    }
                    else
                    {
                        auditService.AddTargetsToOpenSession(currentUserId, selectedSessionId, batchIds, true, productId);
                        sessionId = selectedSessionId;
                    }

                    LoadSessions(sessionId);
                    LoadAvailableProducts();
                    picker.DialogResult = true;
                }
                catch (UnauthorizedAccessException ex) { Warn(ex.Message); }
                catch (Exception ex) { Ocore.desktop.ErrorDialog.Show("تنفيذ عملية الجرد", ex); }
            };
            buttons.Children.Add(MakeButton("إضافة المحدد للجرد", addSelectedAction));
            choose.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Enter) return;
                args.Handled = true;
                addSelectedAction();
            };
            choose.Focus();
            choose.SelectedIndex = 0;
            buttons.Children.Add(MakeButton("إلغاء", () => picker.DialogResult = false));
            DockPanel.SetDock(buttons, Dock.Bottom);
            layout.Children.Add(buttons);

            picker.Content = layout;
            picker.ShowDialog();

            if (sourceCombo != null)
            {
                sourceCombo.Tag = "ready";
            }
        }

        private static bool IsEntryRow(DataRowView row)
        {
            return row != null && row.Row.Table.Columns.Contains("IsEntryRow") &&
                   row["IsEntryRow"] != DBNull.Value && Convert.ToBoolean(row["IsEntryRow"]);
        }

        private DataTable CreateEmptyEntryTable()
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("ProductName", typeof(string));
            table.Columns.Add("ProductCode", typeof(string));
            table.Columns.Add("Barcode", typeof(string));
            table.Columns.Add("TargetKind", typeof(string));
            table.Columns.Add("BatchNumber", typeof(string));
            table.Columns.Add("ExpiryDate", typeof(string));
            table.Columns.Add("Unit", typeof(string));
            table.Columns.Add("PUnitName", typeof(string));
            table.Columns.Add("UUnitName", typeof(string));
            table.Columns.Add("UnitsPerPackageSnapshot", typeof(int));
            table.Columns.Add("BookQuantity", typeof(double));
            table.Columns.Add("ActualQuantity", typeof(double));
            table.Columns.Add("ActualPQuantity", typeof(int));
            table.Columns.Add("ActualUQuantity", typeof(int));
            table.Columns.Add("VarianceQuantity", typeof(double));
            table.Columns.Add("ItemStatus", typeof(string));
            table.Columns.Add("AssignedUserId", typeof(int));
            table.Columns.Add("AssignedEmployee", typeof(string));
            table.Columns.Add("CountedBy", typeof(int));
            table.Columns.Add("CountedByName", typeof(string));
            table.Columns.Add("ManagerNote", typeof(string));
            table.Columns.Add("PurchasePriceSnapshot", typeof(double));
            table.Columns.Add("BatchId", typeof(int));
            table.Columns.Add("ProductId", typeof(int));
            table.Columns.Add("TargetType", typeof(string));
            table.Columns.Add("TargetKey", typeof(string));
            table.Columns.Add("IsEntryRow", typeof(bool));
            AppendEntryRow(table);
            return table;
        }

        private void AppendEntryRow(DataTable table)
        {
            if (table == null) return;
            if (!table.Columns.Contains("IsEntryRow")) table.Columns.Add("IsEntryRow", typeof(bool));
            var row = table.NewRow();
            foreach (DataColumn column in table.Columns)
            {
                if (column.ColumnName == "IsEntryRow") row[column] = true;
                else if (column.ColumnName == "Id" || column.ColumnName == "ProductId" || column.ColumnName == "BatchId")
                    row[column] = Convert.ChangeType(-1, column.DataType, CultureInfo.InvariantCulture);
                else if (column.DataType == typeof(string)) row[column] = "";
                else if (column.DataType == typeof(bool)) row[column] = false;
                else if (column.DataType.IsValueType) row[column] = Activator.CreateInstance(column.DataType);
            }
            if (table.Columns.Contains("ItemStatus")) row["ItemStatus"] = "";
            if (table.Columns.Contains("ProductName")) row["ProductName"] = "";
            table.Rows.Add(row);
        }

        private void AddInvoiceSearchRow()
        {
            if (selectedSessionId > 0)
            {
                var session = sessionsGrid.SelectedItem as DataRowView;
                if (session == null || !string.Equals(Convert.ToString(session["Status"]), "Open", StringComparison.OrdinalIgnoreCase))
                {
                    Warn("إضافة سطر بحث متاحة في الجلسة المفتوحة فقط.");
                    return;
                }
            }
            if (itemsView == null)
            {
                itemsView = CreateEmptyEntryTable().DefaultView;
                itemsGrid.ItemsSource = itemsView;
            }
            var entry = itemsGrid.Items.Cast<object>().OfType<DataRowView>().LastOrDefault(IsEntryRow);
            if (entry == null)
            {
                AppendEntryRow(itemsView.Table);
                entry = itemsGrid.Items.Cast<object>().OfType<DataRowView>().LastOrDefault(IsEntryRow);
            }
            if (entry != null)
            {
                itemsGrid.SelectedItem = entry;
                itemsGrid.ScrollIntoView(entry);
                var searchColumn = itemsGrid.Columns.FirstOrDefault(c =>
                    string.Equals(Convert.ToString(c.SortMemberPath), "ProductName", StringComparison.Ordinal));
                if (searchColumn != null)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        itemsGrid.CurrentCell = new DataGridCellInfo(entry, searchColumn);
                        itemsGrid.BeginEdit();
                    }), DispatcherPriority.Background);
                }
            }
        }

        private void FocusEntrySearchRow()
        {
            var entry = itemsGrid.Items.Cast<object>().OfType<DataRowView>().LastOrDefault(IsEntryRow);
            if (entry == null) return;
            var searchColumn = itemsGrid.Columns.FirstOrDefault(c =>
                string.Equals(Convert.ToString(c.SortMemberPath), "ProductName", StringComparison.Ordinal));
            if (searchColumn == null) return;
            itemsGrid.SelectedItem = entry;
            itemsGrid.ScrollIntoView(entry);
            itemsGrid.CurrentCell = new DataGridCellInfo(entry, searchColumn);
            itemsGrid.BeginEdit();
        }

        private void StartNewInvoice()
        {
            selectedSessionId = 0;
            sessionsGrid.SelectedItem = null;
            selectedSessionText.Text = "فاتورة جرد جديدة — اختر أول صنف من سطر البحث";
            progressText.Text = "لم تبدأ الجلسة بعد";
            itemsView = CreateEmptyEntryTable().DefaultView;
            itemsGrid.ItemsSource = itemsView;
            pendingGrid.ItemsSource = null;
            eventsGrid.ItemsSource = null;
            Dispatcher.BeginInvoke(new Action(FocusEntrySearchRow), DispatcherPriority.Loaded);
        }

        private void ItemsGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
        {
            if (e.EditAction != DataGridEditAction.Commit) return;
            string property = e.Column.SortMemberPath;
            if (property != "ActualQuantity") return;
            var row = e.Row.Item as DataRowView;
            if (row == null || IsEntryRow(row)) return;
            Dispatcher.BeginInvoke(new Action(() => SaveEditedCount(row)), DispatcherPriority.Background);
        }

        private void SaveEditedCount(DataRowView row)
        {
            try
            {
                string quantityText = Convert.ToString(row["ActualQuantity"]);
                decimal actualEquivalent;
                bool parsed = decimal.TryParse(quantityText, NumberStyles.Number,
                    CultureInfo.CurrentCulture, out actualEquivalent);
                if (!parsed)
                    parsed = decimal.TryParse(quantityText, NumberStyles.Number,
                        CultureInfo.InvariantCulture, out actualEquivalent);
                if (!parsed || actualEquivalent < 0)
                {
                    Warn("أدخل كمية فعلية صحيحة غير سالبة.");
                    return;
                }

                int factor = Convert.ToInt32(row["UnitsPerPackageSnapshot"]);
                if (factor < 1)
                    throw new InvalidOperationException("معامل تحويل الوحدات للصنف غير صحيح.");

                decimal totalSmallUnits = actualEquivalent * factor;
                if (decimal.Truncate(totalSmallUnits) != totalSmallUnits)
                {
                    Warn("الكمية المكافئة لا يمكن تحويلها إلى عدد صحيح من وحدات U لهذا الصنف.");
                    return;
                }

                int actualP = decimal.ToInt32(decimal.Floor(totalSmallUnits / factor));
                int actualU = decimal.ToInt32(totalSmallUnits % factor);
                int itemId = Convert.ToInt32(row["Id"]);
                auditService.SaveCount(currentUserId, selectedSessionId, itemId, actualP, actualU);
                LoadSessions(selectedSessionId);
                SelectNextUncountedItem(itemId);
            }
            catch (Exception ex) { Ocore.desktop.ErrorDialog.Show("حفظ كمية بند الجرد", ex); }
        }

        private static DataGrid CreateGrid()
        {
            var grid = new DataGrid
            {
                AutoGenerateColumns = true,
                IsReadOnly = true,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                SelectionUnit = DataGridSelectionUnit.FullRow,
                SelectionMode = DataGridSelectionMode.Single,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                RowHeight = 31,
                FontSize = 12,
                Margin = new Thickness(0, 5, 0, 0)
            };
            grid.AutoGeneratingColumn += (sender, args) =>
            {
                string name = args.PropertyName;
                if (name == "PUnitName" || name == "UUnitName" || name == "UnitsPerPackageSnapshot")
                {
                    args.Cancel = true;
                    return;
                }
                if (name == "Id" || name == "ProductId" || name == "BatchId" ||
                    name == "TargetType" || name == "TargetKey" || name == "AssignedUserId" ||
                    name == "CountedBy" || name == "PurchasePriceSnapshot" ||
                    name == "SourceRecordId" || name == "SessionId" || name == "EmployeeUserId")
                {
                    args.Cancel = true;
                    return;
                }
                if (name == "Unit" || name == "UnitSnapshot") args.Column.Header = "الوحدات (P/U)";
                else if (name == "BookQuantity") args.Column.Header = "الرصيد الدفتري (مكافئ P)";
                else if (name == "ActualQuantity") args.Column.Header = "الفعلي (مكافئ P)";
                else if (name == "ActualPQuantity") args.Column.Header = "الفعلي P";
                else if (name == "ActualUQuantity") args.Column.Header = "الفعلي U";
                else if (name == "VarianceQuantity") args.Column.Header = "الفرق (مكافئ P)";
                else if (name == "ItemStatus") args.Column.Header = "حالة البند";
                else if (name == "BatchNumber") args.Column.Header = "رقم التشغيلة";
                else if (name == "ExpiryDate") args.Column.Header = "الصلاحية";
                else if (name == "ProductName") args.Column.Header = "الصنف";
                else if (name == "ProductCode") args.Column.Header = "كود الصنف";
                else if (name == "PUnitName") args.Column.Header = "اسم الوحدة P";
                else if (name == "UUnitName") args.Column.Header = "اسم الوحدة U";
                else if (name == "UnitsPerPackageSnapshot" || name == "UnitsPerPackage") args.Column.Header = "معامل التحويل";
            };
            return grid;
        }

        private static Border MakePanel(string title, UIElement child)
        {
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(24, 63, 54))
            });
            panel.Children.Add(child);
            return new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(220, 228, 225)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9),
                Child = panel
            };
        }

        private static Button MakeButton(string caption, Action action)
        {
            var button = new Button
            {
                Content = caption,
                Height = 34,
                MinWidth = 105,
                Margin = new Thickness(3),
                Padding = new Thickness(9, 4, 9, 4),
                Background = new SolidColorBrush(Color.FromRgb(31, 105, 85)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                FontWeight = FontWeights.SemiBold
            };
            button.Click += (sender, args) => action();
            return button;
        }





        private void LoadSessions(int preferredId = 0)
        {
            sessionsGrid.ItemsSource = queryService.GetSessions(currentUserId, true).DefaultView;
            if (sessionsGrid.Items.Count == 0)
            {
                selectedSessionId = 0;
                selectedSessionText.Text = "فاتورة جرد جديدة — اختر أول صنف من سطر البحث";
                progressText.Text = "لم تبدأ الجلسة بعد";
                itemsView = CreateEmptyEntryTable().DefaultView;
                itemsGrid.ItemsSource = itemsView;
                pendingGrid.ItemsSource = null;
                eventsGrid.ItemsSource = null;
                Dispatcher.BeginInvoke(new Action(FocusEntrySearchRow), DispatcherPriority.Loaded);
                return;
            }
            DataRowView selected = null;
            foreach (var value in sessionsGrid.Items)
            {
                var row = value as DataRowView;
                if (row != null && Convert.ToInt32(row["Id"]) == (preferredId > 0 ? preferredId : selectedSessionId))
                { selected = row; break; }
            }
            sessionsGrid.SelectedItem = selected ?? sessionsGrid.Items[0];
            if (sessionsGrid.SelectedItem != null) LoadSelectedSession();
        }

        private void SessionsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            LoadSelectedSession();
        }

        private void ItemsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // يتم إدخال P وU مباشرة داخل صف التشغيلة.
        }



        private void LoadSelectedSession()
        {
            var row = sessionsGrid.SelectedItem as DataRowView;
            if (row == null) return;
            selectedSessionId = Convert.ToInt32(row["Id"]);
            selectedSessionText.Text = "الجلسة: " + row["SessionNumber"] +
                " | الحالة: " + row["Status"] + " | السبب: " + row["Reason"];

            DataTable itemTable = queryService.GetItems(selectedSessionId, currentUserId);
            if (!itemTable.Columns.Contains("IsEntryRow")) itemTable.Columns.Add("IsEntryRow", typeof(bool));
            bool isOpen = string.Equals(Convert.ToString(row["Status"]), "Open", StringComparison.OrdinalIgnoreCase);
            if (isOpen) AppendEntryRow(itemTable);
            itemsView = itemTable.DefaultView;
            // البنود الملغاة/المحذوفة تبقى محفوظة في السجل ولا تظهر ضمن جدول العمل.
            itemsView.RowFilter = "ItemStatus IS NULL OR ItemStatus <> 'Cancelled'";
            itemsGrid.ItemsSource = itemsView;

            pendingGrid.ItemsSource = queryService.GetPendingMovements(selectedSessionId, currentUserId).DefaultView;
            eventsGrid.ItemsSource = queryService.GetSessionEvents(selectedSessionId, currentUserId).DefaultView;
            int total = Convert.ToInt32(row["TotalItems"]);
            int counted = Convert.ToInt32(row["CountedItems"]);
            int approved = Convert.ToInt32(row["ApprovedItems"]);
            int pending = Convert.ToInt32(row["PendingMovements"]);
            int failed = Convert.ToInt32(row["FailedMovements"]);
            double percent = total == 0 ? 0 : counted * 100.0 / total;
            progressText.Text = string.Format(CultureInfo.CurrentCulture,
                "الإنجاز: {0:0.0}% | تم عدها: {1}/{2} | معتمد: {3} | حركات معلقة: {4} | فاشلة: {5}",
                percent, counted, total, approved, pending, failed);
        }

        private void RefreshAll() { LoadAvailableProducts(); LoadSessions(selectedSessionId); }

        private void CreateFullSession()
        {
            if (string.IsNullOrWhiteSpace(reasonBox.Text))
            {
                Warn("اكتب سبب بدء الجرد أولًا.");
                return;
            }
            RunAction(() =>
            {
                int id = auditService.CreateSession(currentUserId, reasonBox.Text.Trim());
                reasonBox.Clear();
                LoadSessions(id);
                Info("تم إنشاء جلسة الجرد الشامل. أدخل العدد الفعلي P وU في كل سطر.");
            });
        }

        private void CreateSelectedSession()
        {
            if (string.IsNullOrWhiteSpace(reasonBox.Text))
            {
                Warn("اكتب سبب بدء الجرد أولًا.");
                return;
            }
            var picker = new Window
            {
                Title = "اختيار التشغيلات للجرد المحدد",
                Width = 950,
                Height = 600,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FlowDirection = FlowDirection.RightToLeft,
                Background = Brushes.White
            };
            var layout = new DockPanel { Margin = new Thickness(12) };
            var choose = CreateGrid();
            choose.SelectionMode = DataGridSelectionMode.Extended;
            choose.ItemsSource = queryService.GetAvailableBatches(currentUserId).DefaultView;
            DockPanel.SetDock(choose, Dock.Top);
            layout.Children.Add(choose);
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            Action addSelectedAction = () =>
            {
                var ids = choose.SelectedItems.Cast<DataRowView>()
                    .Select(x => Convert.ToInt32(x["BatchId"])).Distinct().ToList();
                if (ids.Count == 0)
                {
                    Warn("حدد تشغيلة واحدة على الأقل.");
                    return;
                }
                try
                {
                    int id = auditService.CreateSession(currentUserId, reasonBox.Text.Trim(), ids);
                    reasonBox.Clear();
                    picker.DialogResult = true;
                    LoadSessions(id);
                }
                catch (Exception ex) { Ocore.desktop.ErrorDialog.Show("إنشاء جلسة الجرد", ex); }
            };
            buttons.Children.Add(MakeButton("إنشاء الجرد المحدد", addSelectedAction));
            choose.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Enter) return;
                args.Handled = true;
                addSelectedAction();
            };
            choose.Focus();
            choose.SelectedIndex = 0;
            buttons.Children.Add(MakeButton("إلغاء", () => picker.DialogResult = false));
            DockPanel.SetDock(buttons, Dock.Bottom);
            layout.Children.Add(buttons);
            picker.Content = layout;
            picker.ShowDialog();
        }


        private void AddItemsToOpenSession()
        {
            var session = sessionsGrid.SelectedItem as DataRowView;
            if (session == null || selectedSessionId <= 0)
            {
                Warn("اختر جلسة جرد مفتوحة أولًا.");
                return;
            }
            if (!string.Equals(Convert.ToString(session["Status"]), "Open", StringComparison.OrdinalIgnoreCase))
            {
                Warn("إضافة أصناف جديدة متاحة فقط قبل إرسال الجلسة للمراجعة.");
                return;
            }

            var available = queryService.GetAvailableBatches(currentUserId);
            var view = available.DefaultView;
            var picker = new Window
            {
                Title = "إضافة أصناف وتشغيلات إلى الجرد الحالي",
                Width = 1050,
                Height = 650,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FlowDirection = FlowDirection.RightToLeft,
                Background = Brushes.White
            };

            var layout = new DockPanel { Margin = new Thickness(12) };
            var search = new TextBox
            {
                Height = 36,
                Margin = new Thickness(0, 0, 0, 8),
                Padding = new Thickness(8),
                FontSize = 14,
                ToolTip = "ابحث باسم الصنف أو الكود أو الباركود أو رقم التشغيلة"
            };
            search.TextChanged += (sender, args) =>
            {
                string term = search.Text.Trim().Replace("'", "''");
                if (string.IsNullOrWhiteSpace(term))
                    view.RowFilter = "";
                else
                    view.RowFilter =
                        "ProductName LIKE '%" + term + "%' OR " +
                        "ProductCode LIKE '%" + term + "%' OR " +
                        "Barcode LIKE '%" + term + "%' OR " +
                        "BatchNumber LIKE '%" + term + "%' OR " +
                        "ExpiryDate LIKE '%" + term + "%'";
            };
            DockPanel.SetDock(search, Dock.Top);
            layout.Children.Add(search);

            var choose = CreateGrid();
            choose.SelectionMode = DataGridSelectionMode.Extended;
            choose.ItemsSource = view;
            DockPanel.SetDock(choose, Dock.Top);
            layout.Children.Add(choose);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 8, 0, 0)
            };
            Action addSelectedAction = () =>
            {
                var ids = choose.SelectedItems.Cast<object>()
                    .OfType<DataRowView>()
                    .Select(x => Convert.ToInt32(x["BatchId"]))
                    .Where(x => x > 0)
                    .Distinct()
                    .ToList();

                if (ids.Count == 0)
                {
                    Warn("حدد صنفًا أو تشغيلة واحدة على الأقل.");
                    return;
                }

                try
                {
                    int added = auditService.AddTargetsToOpenSession(
                        currentUserId, selectedSessionId, ids);
                    LoadSessions(selectedSessionId);
                    SelectNextUncountedItem(0);
                    progressText.Text += " | تمت إضافة " + added + " هدفًا";
                    picker.DialogResult = true;
                }
                catch (UnauthorizedAccessException ex) { Warn(ex.Message); }
                catch (Exception ex) { Ocore.desktop.ErrorDialog.Show("إضافة الأهداف إلى جلسة الجرد", ex); }
            };
            buttons.Children.Add(MakeButton("إضافة المحدد للجرد", addSelectedAction));
            choose.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Enter) return;
                args.Handled = true;
                addSelectedAction();
            };
            choose.Focus();
            choose.SelectedIndex = 0;
            buttons.Children.Add(MakeButton("إلغاء", () => picker.DialogResult = false));
            DockPanel.SetDock(buttons, Dock.Bottom);
            layout.Children.Add(buttons);

            picker.Content = layout;
            picker.ShowDialog();
        }



        private void SelectNextUncountedItem(int previousItemId)
        {
            foreach (var value in itemsGrid.Items)
            {
                var row = value as DataRowView;
                if (row == null || IsEntryRow(row)) continue;
                string status = Convert.ToString(row["ItemStatus"]);
                int id = Convert.ToInt32(row["Id"]);
                if (id != previousItemId && (status == "Pending" || status == "RecountRequired"))
                {
                    itemsGrid.SelectedItem = row;
                    itemsGrid.ScrollIntoView(row);
                    var pColumn = itemsGrid.Columns.FirstOrDefault(column => column.SortMemberPath == "ActualPQuantity");
                    if (pColumn != null)
                    {
                        itemsGrid.CurrentCell = new DataGridCellInfo(row, pColumn);
                        itemsGrid.BeginEdit();
                    }
                    return;
                }
            }
        }

        private void ApproveWholeSession()
        {
            if (selectedSessionId <= 0) { Warn("اختر جلسة جرد أولًا."); return; }
            var session = sessionsGrid.SelectedItem as DataRowView;
            if (session == null || !string.Equals(Convert.ToString(session["Status"]), "Open", StringComparison.OrdinalIgnoreCase))
            { Warn("اعتماد الجرد متاح للجلسات المفتوحة فقط."); return; }
            if (MessageBox.Show("سيتم اعتماد جميع بنود الجلسة وتطبيق العجز والزيادة على المخزون ثم إغلاق الجلسة تلقائيًا. عند حدوث خطأ لن يتم تطبيق أي جزء. هل تريد المتابعة؟",
                "تأكيد اعتماد الجرد بالكامل", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            RunAction(() =>
            {
                auditService.ApproveAndCloseSession(currentUserId, selectedSessionId, noteBox.Text.Trim());
                noteBox.Clear();
                LoadSessions(selectedSessionId);
                LoadAvailableProducts();
                StartNewInvoice();
                Info("تم اعتماد جميع بنود الجرد وتحديث المخزون وإغلاق الجلسة بنجاح.");
            });
        }

        private void SubmitSelectedSession()
        {
            if (selectedSessionId <= 0) return;
            RunAction(() =>
            {
                auditService.SubmitSession(currentUserId, selectedSessionId);
                LoadSessions(selectedSessionId);
                Info("تم إرسال الجلسة للمراجعة.");
            });
        }

        private void ApproveSelectedItem()
        {
            var item = itemsGrid.SelectedItem as DataRowView;
            if (item == null || IsEntryRow(item)) { Warn("حدد بند جرد فعليًا للمراجعة."); return; }
            RunAction(() =>
            {
                auditService.ApproveItem(currentUserId, selectedSessionId,
                    Convert.ToInt32(item["Id"]), noteBox.Text.Trim());
                noteBox.Clear();
                LoadSessions(selectedSessionId);
                LoadAvailableProducts();
            });
        }

        private void ApproveSelectedItems()
        {
            var selected = itemsGrid.SelectedItems.Cast<object>().OfType<DataRowView>().Where(x => !IsEntryRow(x)).ToList();
            if (selected.Count == 0) { Warn("حدد بندًا واحدًا على الأقل للاعتماد الجماعي."); return; }
            if (MessageBox.Show("سيتم اعتماد " + selected.Count +
                " بندًا في معاملة واحدة. إذا تعذر اعتماد أي بند فلن يتم اعتماد أي بند. هل تريد المتابعة؟",
                "تأكيد الاعتماد الجماعي", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            RunAction(() =>
            {
                auditService.ApproveItems(currentUserId, selectedSessionId,
                    selected.Select(x => Convert.ToInt32(x["Id"])), noteBox.Text.Trim());
                noteBox.Clear();
                LoadSessions(selectedSessionId);
                LoadAvailableProducts();
                Info("تم اعتماد البنود المحددة.");
            });
        }

        private void ItemsGrid_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Delete) return;
            // لا نعترض Delete أثناء تحرير نص داخل خلية أو قائمة اختيار.
            if (Keyboard.FocusedElement is TextBoxBase || Keyboard.FocusedElement is ComboBox) return;
            var selected = itemsGrid.SelectedItems.Cast<object>().OfType<DataRowView>()
                .Where(row => !IsEntryRow(row)).ToList();
            if (selected.Count == 0) return;
            e.Handled = true;
            DeleteSelectedItems();
        }

        private void DeleteSelectedItems()
        {
            var selected = itemsGrid.SelectedItems.Cast<object>().OfType<DataRowView>()
                .Where(row => !IsEntryRow(row)).ToList();
            if (selected.Count == 0 || selectedSessionId <= 0) return;
            var session = sessionsGrid.SelectedItem as DataRowView;
            if (session == null || !string.Equals(Convert.ToString(session["Status"]), "Open", StringComparison.OrdinalIgnoreCase))
            {
                Warn("يمكن حذف البنود من جلسة جرد مفتوحة فقط.");
                return;
            }
            if (MessageBox.Show(
                "سيتم حذف البنود المحددة من جدول الجرد. لن تتغير أرصدة المخزون أو بيانات التشغيل. هل تريد المتابعة؟",
                "تأكيد حذف بنود الجرد", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            var itemIds = selected.Select(row => Convert.ToInt32(row["Id"])).ToList();
            RunAction(() =>
            {
                auditService.DeleteItems(currentUserId, selectedSessionId, itemIds);
                LoadSessions(selectedSessionId);
                LoadAvailableProducts();
                Info("تم حذف " + itemIds.Count + " بند من جدول الجرد.");
            });
        }

        private void CancelSelectedItems()
        {
            var selected = itemsGrid.SelectedItems.Cast<object>().OfType<DataRowView>().Where(x => !IsEntryRow(x)).ToList();
            if (selected.Count == 0 || string.IsNullOrWhiteSpace(noteBox.Text))
            {
                Warn("حدد البنود المطلوب إلغاؤها واكتب سبب الإلغاء.");
                return;
            }
            if (MessageBox.Show("سيتم إلغاء البنود المحددة وتحرير التجميد المرتبط بها. هل تريد المتابعة؟",
                "تأكيد إلغاء البنود", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            RunAction(() =>
            {
                auditService.CancelItems(currentUserId, selectedSessionId,
                    selected.Select(x => Convert.ToInt32(x["Id"])), noteBox.Text.Trim());
                noteBox.Clear();
                LoadSessions(selectedSessionId);
                LoadAvailableProducts();
            });
        }

        private void RequestSelectedRecount()
        {
            var item = itemsGrid.SelectedItem as DataRowView;
            if (item == null || IsEntryRow(item) || string.IsNullOrWhiteSpace(noteBox.Text))
            {
                Warn("حدد بندًا واكتب سبب طلب إعادة العد.");
                return;
            }
            RunAction(() =>
            {
                auditService.RequestRecount(currentUserId, selectedSessionId,
                    Convert.ToInt32(item["Id"]), noteBox.Text.Trim());
                noteBox.Clear();
                LoadSelectedSession();
            });
        }

        private void ReopenSelectedItems()
        {
            var selected = itemsGrid.SelectedItems.Cast<object>().OfType<DataRowView>().Where(x => !IsEntryRow(x)).ToList();
            if (selected.Count == 0 || string.IsNullOrWhiteSpace(noteBox.Text))
            {
                Warn("حدد البنود المعتمدة واكتب سبب إعادة المراجعة.");
                return;
            }
            RunAction(() =>
            {
                auditService.ReopenSelectedItems(currentUserId, selectedSessionId,
                    selected.Select(x => Convert.ToInt32(x["Id"])), noteBox.Text.Trim());
                noteBox.Clear();
                LoadSessions(selectedSessionId);
                LoadAvailableProducts();
            });
        }

        private void CancelReopenedSelectedItems()
        {
            var selected = itemsGrid.SelectedItems.Cast<object>().OfType<DataRowView>().Where(x => !IsEntryRow(x)).ToList();
            if (selected.Count == 0 || string.IsNullOrWhiteSpace(noteBox.Text))
            {
                Warn("حدد البنود التي أُعيدت مراجعتها واكتب سبب إلغاء المراجعة.");
                return;
            }

            if (MessageBox.Show(
                "سيتم إرجاع البنود المحددة إلى حالة الاعتماد السابقة، مع الإبقاء على تسوية المخزون القديمة دون عكسها أو تكرارها. هل تريد المتابعة؟",
                "تأكيد إلغاء المراجعة",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            RunAction(() =>
            {
                auditService.CancelReopenedItems(
                    currentUserId,
                    selectedSessionId,
                    selected.Select(x => Convert.ToInt32(x["Id"])),
                    noteBox.Text.Trim());

                noteBox.Clear();
                LoadSessions(selectedSessionId);
                LoadAvailableProducts();
                Info("تم إلغاء المراجعة والعودة للاعتماد السابق دون عكس تسوية المخزون.");
            });
        }

        private void CloseSelectedSession()
        {
            if (selectedSessionId <= 0) return;
            if (MessageBox.Show("هل تريد إغلاق جلسة الجرد المحددة؟", "تأكيد الإغلاق",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            RunAction(() =>
            {
                auditService.CloseSession(currentUserId, selectedSessionId);
                LoadSessions(selectedSessionId);
                LoadAvailableProducts();
                Info("تم إغلاق الجلسة.");
            });
        }

        private void CancelSelectedSession()
        {
            if (selectedSessionId <= 0)
            {
                Warn("اختر جلسة جرد أولًا.");
                return;
            }
            if (MessageBox.Show("سيتم إلغاء الجلسة ورفع التجميد المرتبط بها. هل تريد المتابعة؟",
                "تأكيد الإلغاء", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            RunAction(() =>
            {
                auditService.CancelSession(currentUserId, selectedSessionId, string.Empty);
                LoadSessions(selectedSessionId);
                LoadAvailableProducts();
            });
        }

        private void RetryPending()
        {
            if (selectedSessionId <= 0) return;
            RunAction(() =>
            {
                auditService.RetryFailedPendingMovements(currentUserId, selectedSessionId);
                LoadSessions(selectedSessionId);
            });
        }

        private void OpenInventoryReports()
        {
            if (selectedSessionId <= 0) { Warn("اختر جلسة جرد أولًا لعرض تقاريرها."); return; }
            try
            {
                var window = new InventoryAuditReportsWindow(selectedSessionId, currentUserId);
                window.Owner = this;
                window.ShowDialog();
            }
            catch (UnauthorizedAccessException ex) { Warn(ex.Message); }
            catch (Exception ex) { Ocore.desktop.ErrorDialog.Show("فتح تقارير الجرد", ex); }
        }

        private void OpenTrackingSettings()
        {
            var window = new InventoryProductTrackingWindow(currentUserId);
            window.Owner = this;
            window.ShowDialog();
        }

        private void RunAction(Action action)
        {
            try { action(); }
            catch (UnauthorizedAccessException ex) { Warn(ex.Message); }
            catch (Exception ex) { Ocore.desktop.ErrorDialog.Show("تنفيذ عملية الجرد", ex); }
        }

        private void Warn(string message)
        {
            MessageBox.Show(this, message, "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void Info(string message)
        {
            MessageBox.Show(this, message, "الجرد", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}