
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Ocore.desktop.Models;
using Ocore.desktop.Services;

namespace Ocore.desktop.Views
{
    public partial class DeliveryWindow : Window
    {
        private readonly int currentUserId;

        private readonly SalesProductSearchService searchService;
        private readonly SalesService salesService;
        private readonly CustomerService customerService;
        private readonly ProductService productService;
        private readonly PharmacySettingsService pharmacySettingsService;
        private double defaultDeliveryFee;

        private List<SalesProductSearchResult> allSearchResults;
        private ObservableCollection<SaleInvoiceItem> invoiceItems;

        private SalesProductSearchResult selectedSearchResult;
        private Product selectedProduct;

        private bool isSaving;
        private bool isUpdatingInvoice;
        private bool isLoadingCustomers;
        private bool isUpdatingCustomerSearch;

        private List<Customer> allCustomers;
        private ICollectionView customersView;

        // تحسين البحث:
        // تجهيز حقول البحث مرة واحدة لكل صنف.
        private DispatcherTimer searchDebounceTimer;
        private List<SalesProductSearchEntry> indexedSearchResults;

        private class SalesProductSearchEntry
        {
            public SalesProductSearchResult Result { get; set; }

            public string[] SearchFields { get; set; }
        }

        private const double BatchQuantityEpsilon = 0.000001;

        public DeliveryWindow(int userId)
        {
            InitializeComponent();

            currentUserId = userId;

            searchService = new SalesProductSearchService();
            salesService = new SalesService();
            customerService = new CustomerService();
            productService = new ProductService();
            pharmacySettingsService = new PharmacySettingsService();
            defaultDeliveryFee = 0;

            allSearchResults = new List<SalesProductSearchResult>();
            indexedSearchResults = new List<SalesProductSearchEntry>();
            invoiceItems = new ObservableCollection<SaleInvoiceItem>();

            // مؤقت البحث: لا ينفذ البحث مع كل حرف.
            searchDebounceTimer = new DispatcherTimer();
            searchDebounceTimer.Interval =
                TimeSpan.FromMilliseconds(200);

            searchDebounceTimer.Tick += (s, e) =>
            {
                searchDebounceTimer.Stop();
                ApplySearchFilter();
            };

            // ربط جدول الفاتورة بالقائمة الأصلية مباشرة.
            InvoiceDataGrid.ItemsSource = invoiceItems;

            // تحديث الإجمالي تلقائيًا عند إضافة أو حذف أو تفريغ القائمة.
            invoiceItems.CollectionChanged += (s, e) =>
            {
                UpdateGrandTotal();
            };

            Loaded += SalesWindow_Loaded;

            // اختصارات حفظ الفاتورة من أي عنصر داخل شاشة المبيعات.
            PreviewKeyDown += SalesWindow_PreviewKeyDown;

            SearchTextBox.TextChanged += SearchTextBox_TextChanged;

            SearchTextBox.PreviewKeyDown +=
                EnterToAddProduct_PreviewKeyDown;

            ItemsDataGrid.PreviewKeyDown +=
                EnterToAddProduct_PreviewKeyDown;

            SaleQuantityTextBox.PreviewKeyDown +=
                EnterToAddProduct_PreviewKeyDown;

            ItemsDataGrid.SelectionChanged +=
                ItemsDataGrid_SelectionChanged;

            SaleUnitComboBox.SelectionChanged +=
                SaleUnitComboBox_SelectionChanged;

            AddToInvoiceButton.Click +=
                AddToInvoiceButton_Click;

            RemoveInvoiceItemButton.Click +=
                RemoveInvoiceItemButton_Click;

            SaveInvoiceButton.Click +=
                SaveInvoiceButton_Click;

            NewInvoiceButton.Click +=
                NewInvoiceButton_Click;

            CloseWindowButton.Click +=
                CloseWindowButton_Click;

            InvoiceDataGrid.CellEditEnding +=
                InvoiceDataGrid_CellEditEnding;

            InvoiceDataGrid.CurrentCellChanged +=
                InvoiceDataGrid_CurrentCellChanged;

            InvoiceDataGrid.SelectionChanged +=
                InvoiceDataGrid_SelectionChanged;

            InvoiceDataGrid.PreviewKeyDown +=
                InvoiceDataGrid_PreviewKeyDown;

            CustomerComboBox.SelectionChanged +=
                CustomerComboBox_SelectionChanged;
            ManageCustomersButton.Click +=
    ManageCustomersButton_Click;
            CustomerComboBox.AddHandler(
                TextBox.TextChangedEvent,
                new TextChangedEventHandler(CustomerComboBox_TextChanged));

            DiscountValueTextBox.TextChanged +=
                AccountingInput_TextChanged;

            DiscountTypeComboBox.SelectionChanged +=
                AccountingInput_SelectionChanged;

            PaidAmountTextBox.TextChanged +=
                AccountingInput_TextChanged;

            PaymentMethodComboBox.SelectionChanged +=
                PaymentMethodComboBox_SelectionChanged;

            CashAmountTextBox.TextChanged +=
                AccountingInput_TextChanged;

            CardAmountTextBox.TextChanged +=
                AccountingInput_TextChanged;

            CardReferenceTextBox.TextChanged +=
                AccountingInput_TextChanged;

            InstaPayAmountTextBox.TextChanged +=
                AccountingInput_TextChanged;

            AddToInvoiceButton.IsEnabled = false;
            SaleUnitComboBox.IsEnabled = false;
            SaveInvoiceButton.IsEnabled = false;

            UpdatePaymentFieldsVisibility();
        }

        private async void SalesWindow_Loaded(
            object sender,
            RoutedEventArgs e)
        {
            UpdatePaymentFieldsVisibility();
            LoadDefaultDeliveryFee();

            LoadCustomers();
            RefreshInvoice();

            // تحميل الأصناف في الخلفية حتى لا تتجمد الواجهة.
            await LoadProductsAsync();
        }

        private async Task LoadProductsAsync()
        {
            try
            {
                List<SalesProductSearchResult> loadedResults =
                    await Task.Run(
                        () => searchService.GetSearchResults(currentUserId));

                // قد تكون النافذة أُغلقت أثناء تحميل البيانات.
                if (!IsLoaded)
                    return;

                allSearchResults =
                    loadedResults ??
                    new List<SalesProductSearchResult>();

                BuildProductSearchIndex();

                ApplySearchFilter();
            }
            catch (UnauthorizedAccessException ex)
            {
                if (!IsLoaded)
                    return;

                MessageBox.Show(
                    ex.Message,
                    "الصلاحيات",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                Close();
            }
            catch (Exception ex)
            {
                if (!IsLoaded)
                    return;

                Ocore.desktop.ErrorDialog.Show(
                    "تحميل الأدوية والأصناف",
                    ex);
            }
        }

        private void LoadDefaultDeliveryFee()
        {
            try
            {
                PharmacySettings settings = pharmacySettingsService.GetSettingsForPrinting(currentUserId);
                defaultDeliveryFee = settings == null ? 0 : Math.Max(0, settings.DefaultDeliveryFee);
                DeliveryFeeTextBox.Text = defaultDeliveryFee.ToString("0.##", CultureInfo.CurrentCulture);
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("تحميل رسوم التوصيل الافتراضية", ex);
            }
        }

        private void DeliveryCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            // قد يُطلق حدث Checked أثناء InitializeComponent قبل إنشاء بقية عناصر XAML.
            // لا نستخدم أي عنصر من عناصر التوصيل إلا بعد اكتمال تهيئتها جميعًا.
            if (DeliveryDetailsPanel == null ||
                DeliveryCheckBox == null ||
                DeliveryFeeTextBox == null ||
                DeliveryPhoneTextBox == null ||
                DeliveryAddressTextBox == null)
            {
                return;
            }

            if (DeliveryCheckBox.IsChecked == true)
            {
                Customer customer = GetSelectedCustomer();
                if (customer != null)
                {
                    if (string.IsNullOrWhiteSpace(DeliveryPhoneTextBox.Text)) DeliveryPhoneTextBox.Text = customer.Phone ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(DeliveryAddressTextBox.Text)) DeliveryAddressTextBox.Text = customer.Address ?? string.Empty;
                }
                if (string.IsNullOrWhiteSpace(DeliveryFeeTextBox.Text) || DeliveryFeeTextBox.Text == "0")
                    DeliveryFeeTextBox.Text = defaultDeliveryFee.ToString("0.##", CultureInfo.CurrentCulture);
            }
            UpdateGrandTotal();
        }

        private void DeliveryInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!isSaving) UpdateGrandTotal();
        }

        private bool TryGetDeliveryValues(out bool isDelivery, out double fee, out string phone, out string address, out string error)
        {
            isDelivery = DeliveryCheckBox.IsChecked == true;
            fee = 0;
            phone = (DeliveryPhoneTextBox.Text ?? string.Empty).Trim();
            address = (DeliveryAddressTextBox.Text ?? string.Empty).Trim();
            error = string.Empty;
            if (!isDelivery) return true;
            if (GetSelectedCustomer() == null)
            {
                error = "اختر عميلًا مسجلًا قبل تفعيل التوصيل.";
                return false;
            }
            if (!TryParseMoney(DeliveryFeeTextBox.Text, out fee) || fee < 0)
            {
                error = "رسوم التوصيل غير صحيحة.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(phone) || string.IsNullOrWhiteSpace(address))
            {
                error = "أدخل هاتف العميل وعنوان التوصيل التفصيلي.";
                return false;
            }
            return true;
        }

        #region Customers

        private void ManageCustomersButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            try
            {
                Customer createdCustomer = ShowAddCustomerDialog();

                if (createdCustomer == null)
                    return;

                // إعادة تحميل القائمة ثم اختيار العميل الجديد تلقائيًا.
                LoadCustomers();

                if (allCustomers != null)
                {
                    Customer savedCustomer = allCustomers.FirstOrDefault(
                        x => x.Id == createdCustomer.Id);

                    if (savedCustomer != null)
                    {
                        CustomerComboBox.SelectedItem = savedCustomer;
                        DeliveryPhoneTextBox.Text =
                            savedCustomer.Phone ?? string.Empty;
                        DeliveryAddressTextBox.Text =
                            savedCustomer.Address ?? string.Empty;
                    }
                }

                UpdateGrandTotal();

                MessageBox.Show(
                    "تم تسجيل العميل وإضافته إلى قائمة العملاء.",
                    "تمت إضافة العميل",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (UnauthorizedAccessException ex)
            {
                MessageBox.Show(
                    "ليس لديك صلاحية إضافة عميل جديد.\n\n" + ex.Message,
                    "صلاحيات العملاء",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show(
                    "إضافة عميل جديد من صفحة الدليفري",
                    ex);
            }
        }

        private Customer ShowAddCustomerDialog()
        {
            Customer createdCustomer = null;

            Window dialog = new Window
            {
                Title = "إضافة عميل جديد",
                Width = 470,
                Height = 690,
                MinWidth = 430,
                MinHeight = 600,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.CanResize,
                FlowDirection = FlowDirection.RightToLeft,
                Background = System.Windows.Media.Brushes.White,
                Owner = this
            };

            Grid root = new Grid
            {
                Margin = new Thickness(16)
            };

            root.RowDefinitions.Add(new RowDefinition
            {
                Height = GridLength.Auto
            });
            root.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(1, GridUnitType.Star)
            });
            root.RowDefinitions.Add(new RowDefinition
            {
                Height = GridLength.Auto
            });

            TextBlock heading = new TextBlock
            {
                Text = "بيانات العميل الجديد",
                FontSize = 19,
                FontWeight = FontWeights.Bold,
                Foreground = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(24, 63, 54)),
                Margin = new Thickness(0, 0, 0, 12)
            };
            Grid.SetRow(heading, 0);
            root.Children.Add(heading);

            StackPanel fields = new StackPanel
            {
                Margin = new Thickness(0, 0, 4, 0)
            };

            TextBox nameBox = CreateCustomerDialogTextBox();
            TextBox phoneBox = CreateCustomerDialogTextBox();
            TextBox houseNumberBox = CreateCustomerDialogTextBox();
            TextBox streetBox = CreateCustomerDialogTextBox();
            TextBox areaBox = CreateCustomerDialogTextBox();
            TextBox floorBox = CreateCustomerDialogTextBox();
            TextBox apartmentBox = CreateCustomerDialogTextBox();
            TextBox notesBox = CreateCustomerDialogTextBox();
            notesBox.Height = 58;
            notesBox.AcceptsReturn = true;
            notesBox.TextWrapping = TextWrapping.Wrap;
            notesBox.VerticalContentAlignment = VerticalAlignment.Top;

            AddCustomerDialogField(fields, "اسم العميل *", nameBox);
            AddCustomerDialogField(fields, "رقم الهاتف *", phoneBox);
            AddCustomerDialogField(fields, "رقم المنزل", houseNumberBox);
            AddCustomerDialogField(fields, "الشارع *", streetBox);
            AddCustomerDialogField(fields, "المنطقة *", areaBox);
            AddCustomerDialogField(fields, "الدور", floorBox);
            AddCustomerDialogField(fields, "الشقة", apartmentBox);
            AddCustomerDialogField(fields, "ملاحظات", notesBox);

            ScrollViewer scrollViewer = new ScrollViewer
            {
                Content = fields,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            Grid.SetRow(scrollViewer, 1);
            root.Children.Add(scrollViewer);

            StackPanel buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 12, 0, 0)
            };

            Button saveButton = new Button
            {
                Content = "حفظ العميل",
                Width = 125,
                Height = 36,
                Margin = new Thickness(0, 0, 8, 0),
                Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(36, 107, 88)),
                Foreground = System.Windows.Media.Brushes.White,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true
            };

            Button cancelButton = new Button
            {
                Content = "إلغاء",
                Width = 95,
                Height = 36,
                IsCancel = true
            };

            saveButton.Click += (s, e) =>
            {
                string customerName = (nameBox.Text ?? string.Empty).Trim();
                string customerPhone = (phoneBox.Text ?? string.Empty).Trim();
                string street = (streetBox.Text ?? string.Empty).Trim();
                string area = (areaBox.Text ?? string.Empty).Trim();

                if (string.IsNullOrWhiteSpace(customerName))
                {
                    MessageBox.Show(
                        "أدخل اسم العميل.",
                        "بيانات مطلوبة",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    nameBox.Focus();
                    return;
                }

                if (string.IsNullOrWhiteSpace(customerPhone))
                {
                    MessageBox.Show(
                        "أدخل رقم هاتف العميل.",
                        "بيانات مطلوبة",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    phoneBox.Focus();
                    return;
                }

                if (string.IsNullOrWhiteSpace(street) ||
                    string.IsNullOrWhiteSpace(area))
                {
                    MessageBox.Show(
                        "أدخل الشارع والمنطقة لاستكمال عنوان التوصيل.",
                        "العنوان التفصيلي مطلوب",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    streetBox.Focus();
                    return;
                }

                string normalizedPhone =
                    NormalizeCustomerPhone(customerPhone);

                Customer duplicate = allCustomers == null
                    ? null
                    : allCustomers.FirstOrDefault(x =>
                        NormalizeCustomerPhone(x.Phone) == normalizedPhone);

                if (duplicate != null)
                {
                    MessageBox.Show(
                        "رقم الهاتف مسجل بالفعل للعميل: " +
                        duplicate.Name +
                        ". أغلق نافذة الإضافة وابحث عن العميل من القائمة.",
                        "العميل مسجل بالفعل",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                Customer customer = new Customer
                {
                    Name = customerName,
                    Phone = customerPhone,
                    HouseNumber = (houseNumberBox.Text ?? string.Empty).Trim(),
                    Street = street,
                    Area = area,
                    Floor = (floorBox.Text ?? string.Empty).Trim(),
                    Apartment = (apartmentBox.Text ?? string.Empty).Trim(),
                    Notes = (notesBox.Text ?? string.Empty).Trim()
                };

                try
                {
                    createdCustomer =
                        customerService.AddCustomer(currentUserId, customer);

                    dialog.DialogResult = true;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        ex.Message,
                        "تعذر حفظ العميل",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            };

            buttons.Children.Add(saveButton);
            buttons.Children.Add(cancelButton);
            Grid.SetRow(buttons, 2);
            root.Children.Add(buttons);

            dialog.Content = root;
            dialog.ShowDialog();

            return createdCustomer;
        }

        private TextBox CreateCustomerDialogTextBox()
        {
            return new TextBox
            {
                Height = 32,
                FontSize = 13,
                Padding = new Thickness(7, 4, 7, 4),
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 0)
            };
        }

        private void AddCustomerDialogField(
            Panel parent,
            string label,
            TextBox textBox)
        {
            StackPanel field = new StackPanel
            {
                Margin = new Thickness(0, 0, 0, 8)
            };

            field.Children.Add(new TextBlock
            {
                Text = label,
                FontWeight = FontWeights.SemiBold,
                Foreground = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(45, 66, 60))
            });

            field.Children.Add(textBox);
            parent.Children.Add(field);
        }

        private void LoadCustomers()
        {
            isLoadingCustomers = true;

            try
            {
                allCustomers = customerService.GetCustomers(
                    currentUserId,
                    false,
                    "");

                customersView =
                    CollectionViewSource.GetDefaultView(allCustomers);

                customersView.Filter = CustomerSearchFilter;

                CustomerComboBox.ItemsSource = customersView;
                CustomerComboBox.SelectedValuePath = "Id";
                CustomerComboBox.SelectedIndex = -1;
                CustomerComboBox.Text = string.Empty;
            }
            catch (UnauthorizedAccessException ex)
            {
                CustomerComboBox.ItemsSource = null;
                allCustomers = null;
                customersView = null;

                MessageBox.Show(
                    "يمكنك متابعة البيع، لكن لا توجد لديك صلاحية عرض العملاء.\n\n" +
                    ex.Message,
                    "صلاحيات العملاء",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                CustomerComboBox.ItemsSource = null;
                allCustomers = null;
                customersView = null;

                Ocore.desktop.ErrorDialog.Show(
                    "تحميل قائمة العملاء",
                    ex);
            }
            finally
            {
                isLoadingCustomers = false;
            }
        }

        private void CustomerComboBox_TextChanged(
            object sender,
            TextChangedEventArgs e)
        {
            if (isLoadingCustomers || isUpdatingCustomerSearch)
                return;

            if (customersView == null)
                return;

            // نتجاهل فقط حدث النص الناتج عن اختيار العميل نفسه.
            // أما إذا بدأ المستخدم في كتابة بحث جديد، فنلغي الاختيار السابق
            // ونحتفظ بالنص المكتوب حتى يتم تحديث نتائج البحث فورًا.
            string searchText = CustomerComboBox.Text ?? string.Empty;
            Customer selectedCustomer = CustomerComboBox.SelectedItem as Customer;

            if (selectedCustomer != null &&
                string.Equals(
                    searchText,
                    selectedCustomer.Name ?? string.Empty,
                    StringComparison.CurrentCulture))
            {
                return;
            }

            if (CustomerComboBox.SelectedIndex != -1)
            {
                isUpdatingCustomerSearch = true;

                try
                {
                    CustomerComboBox.SelectedIndex = -1;
                    CustomerComboBox.Text = searchText;
                }
                finally
                {
                    isUpdatingCustomerSearch = false;
                }
            }

            customersView.Refresh();

            if (!string.IsNullOrWhiteSpace(CustomerComboBox.Text))
                CustomerComboBox.IsDropDownOpen = true;
        }

        private bool CustomerSearchFilter(object item)
        {
            Customer customer = item as Customer;

            if (customer == null)
                return false;

            string searchText =
                (CustomerComboBox.Text ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(searchText))
                return true;

            bool nameMatches =
                !string.IsNullOrWhiteSpace(customer.Name) &&
                customer.Name.IndexOf(
                    searchText,
                    StringComparison.CurrentCultureIgnoreCase) >= 0;

            bool codeMatches =
                !string.IsNullOrWhiteSpace(customer.CustomerCode) &&
                customer.CustomerCode.IndexOf(
                    searchText,
                    StringComparison.CurrentCultureIgnoreCase) >= 0;

            string normalizedSearch =
                NormalizeCustomerPhone(searchText);

            string normalizedPhone =
                NormalizeCustomerPhone(customer.Phone);

            bool phoneMatches =
                normalizedSearch.Length > 0 &&
                normalizedPhone.Length > 0 &&
                normalizedPhone.Contains(normalizedSearch);

            return nameMatches || codeMatches || phoneMatches;
        }

        private string NormalizeCustomerPhone(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            return value
                .Replace(" ", "")
                .Replace("-", "")
                .Replace("+", "")
                .Replace("(", "")
                .Replace(")", "")
                .Trim();
        }

        private void CustomerComboBox_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            if (isLoadingCustomers)
                return;

            if (DeliveryCheckBox.IsChecked == true)
            {
                Customer selected = GetSelectedCustomer();
                if (selected != null)
                {
                    DeliveryPhoneTextBox.Text = selected.Phone ?? string.Empty;
                    DeliveryAddressTextBox.Text = selected.Address ?? string.Empty;
                }
            }

            UpdateGrandTotal();
        }

        private Customer GetSelectedCustomer()
        {
            return CustomerComboBox.SelectedItem as Customer;
        }

        #endregion

        #region Accounting



        private void AccountingInput_TextChanged(
            object sender,
            TextChangedEventArgs e)
        {
            if (sender == DiscountValueTextBox)
            {
                foreach (SaleInvoiceItem item in invoiceItems)
                {
                    item.HasManualDiscountOverride = false;
                    item.DiscountPercentage = 0;
                }
            }

            UpdateGrandTotal();
        }



        private void AccountingInput_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            UpdateGrandTotal();
        }

        private void PaymentMethodComboBox_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            UpdatePaymentFieldsVisibility();
            UpdateGrandTotal();
        }

        private bool IsSplitPaymentMethod(string paymentMethod)
        {
            switch ((paymentMethod ?? string.Empty).Trim())
            {
                case "Cash":
                case "Card":
                case "InstaPay":
                case "CashCard":
                case "CashInstaPay":
                case "CardInstaPay":
                case "CashCardInstaPay":
                    return true;

                default:
                    return false;
            }
        }

        private void UpdatePaymentFieldsVisibility()
        {
            string paymentMethod = GetPaymentMethod();

            bool showCash =
                paymentMethod == "CashCard" ||
                paymentMethod == "CashInstaPay" ||
                paymentMethod == "CashCardInstaPay";

            bool showCard =
                paymentMethod == "Card" ||
                paymentMethod == "CashCard" ||
                paymentMethod == "CardInstaPay" ||
                paymentMethod == "CashCardInstaPay";

            bool showCardReference = showCard;

            bool showInstaPay =
                paymentMethod == "InstaPay" ||
                paymentMethod == "CashInstaPay" ||
                paymentMethod == "CardInstaPay" ||
                paymentMethod == "CashCardInstaPay";

            CashAmountPanel.Visibility =
                showCash
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            CardAmountPanel.Visibility =
                showCard
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            CardReferencePanel.Visibility =
                showCardReference
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            InstaPayAmountPanel.Visibility =
                showInstaPay
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }

        private bool TryParseMoney(
            string value,
            out double amount)
        {
            amount = 0;

            if (string.IsNullOrWhiteSpace(value))
                return true;

            if (double.TryParse(
                value.Trim(),
                NumberStyles.Number,
                CultureInfo.CurrentCulture,
                out amount))
            {
                return IsFinite(amount);
            }

            if (double.TryParse(
                value.Trim(),
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out amount))
            {
                return IsFinite(amount);
            }

            return false;
        }

        private bool TryGetRequiredPaymentAmount(
            TextBox textBox,
            string fieldName,
            out double amount,
            out string errorMessage)
        {
            amount = 0;
            errorMessage = string.Empty;

            if (textBox == null ||
                string.IsNullOrWhiteSpace(textBox.Text))
            {
                errorMessage =
                    "أدخل " + fieldName + ".";

                return false;
            }

            if (!TryParseMoney(textBox.Text, out amount))
            {
                errorMessage =
                    "قيمة " + fieldName + " غير صحيحة.";

                return false;
            }

            if (amount <= 0)
            {
                errorMessage =
                    "يجب أن يكون " + fieldName + " أكبر من صفر.";

                return false;
            }

            amount = RoundMoney(amount);

            return true;
        }

        private bool TryGetSplitPaymentAmounts(
            string paymentMethod,
            double netTotal,
            out double cashAmount,
            out double cardAmount,
            out double instaPayAmount,
            out string cardReference,
            out string errorMessage)
        {
            cashAmount = 0;
            cardAmount = 0;
            instaPayAmount = 0;
            cardReference = string.Empty;
            errorMessage = string.Empty;

            bool usesCash = false;
            bool usesCard = false;
            bool usesInstaPay = false;

            switch ((paymentMethod ?? string.Empty).Trim())
            {
                case "Cash":
                    usesCash = true;
                    break;

                case "Card":
                    usesCard = true;
                    break;

                case "InstaPay":
                    usesInstaPay = true;
                    break;

                case "CashCard":
                    usesCash = true;
                    usesCard = true;
                    break;

                case "CashInstaPay":
                    usesCash = true;
                    usesInstaPay = true;
                    break;

                case "CardInstaPay":
                    usesCard = true;
                    usesInstaPay = true;
                    break;

                case "CashCardInstaPay":
                    usesCash = true;
                    usesCard = true;
                    usesInstaPay = true;
                    break;

                default:
                    errorMessage = "اختر طريقة دفع صحيحة.";
                    return false;
            }

            if (paymentMethod == "Cash")
            {
                if (netTotal <= 0)
                {
                    errorMessage =
                        "صافي الفاتورة يجب أن يكون أكبر من صفر.";

                    return false;
                }

                cashAmount = RoundMoney(netTotal);
            }

            if (usesCash && paymentMethod != "Cash")
            {
                if (!TryGetRequiredPaymentAmount(
                    CashAmountTextBox,
                    "مبلغ النقدي",
                    out cashAmount,
                    out errorMessage))
                    return false;
            }

            if (usesCard)
            {
                if (!TryGetRequiredPaymentAmount(
                    CardAmountTextBox,
                    "مبلغ الفيزا",
                    out cardAmount,
                    out errorMessage))
                    return false;

                cardReference =
                    (CardReferenceTextBox.Text ?? string.Empty).Trim();

                if (string.IsNullOrWhiteSpace(cardReference))
                {
                    errorMessage =
                        "يجب إدخال رقم عملية الفيزا من إيصال الماكينة.";

                    return false;
                }
            }

            if (usesInstaPay)
            {
                if (!TryGetRequiredPaymentAmount(
                    InstaPayAmountTextBox,
                    "مبلغ إنستا باي",
                    out instaPayAmount,
                    out errorMessage))
                    return false;
            }

            double totalPayments = RoundMoney(
                cashAmount + cardAmount + instaPayAmount);

            if (Math.Abs(totalPayments - netTotal) > 0.005)
            {
                errorMessage =
                    "مجموع مبالغ الدفع لا يساوي صافي الفاتورة.\n\n" +
                    "صافي الفاتورة: " + netTotal.ToString("0.00") +
                    "\nمجموع المدفوعات: " + totalPayments.ToString("0.00") +
                    "\n\nراجع المبالغ المدخلة.";

                return false;
            }

            return true;
        }

        private bool IsFinite(double value)
        {
            return !double.IsNaN(value) &&
                   !double.IsInfinity(value);
        }

        private double RoundMoney(double value)
        {
            return Math.Round(
                value,
                2,
                MidpointRounding.AwayFromZero);
        }

        private long ToCents(double value)
        {
            return (long)Math.Round(
                value * 100.0,
                MidpointRounding.AwayFromZero);
        }

        private double FromCents(long value)
        {
            return value / 100.0;
        }

        private double CalculateSubtotal()
        {
            if (invoiceItems == null || invoiceItems.Count == 0)
                return 0;

            return RoundMoney(
                invoiceItems.Sum(x => x.Total));
        }

        private double GetManualDiscountAmount(
            SaleInvoiceItem item)
        {
            if (item == null ||
                !IsFinite(item.Total) ||
                !IsFinite(item.DiscountPercentage))
                return 0;

            return RoundMoney(
                item.Total * item.DiscountPercentage / 100.0);
        }

        private double CalculateManualDiscountTotal()
        {
            return RoundMoney(
                invoiceItems.Sum(GetManualDiscountAmount));
        }

        private string GetDiscountType()
        {
            ComboBoxItem selected =
                DiscountTypeComboBox.SelectedItem as ComboBoxItem;

            if (selected == null || selected.Tag == null)
                return "Amount";

            return selected.Tag.ToString();
        }

        private string GetPaymentMethod()
        {
            ComboBoxItem selected =
                PaymentMethodComboBox.SelectedItem as ComboBoxItem;

            if (selected == null || selected.Tag == null)
                return string.Empty;

            return selected.Tag.ToString();
        }

        private bool ValidateItemDiscounts(
            out string errorMessage)
        {
            errorMessage = string.Empty;

            foreach (SaleInvoiceItem item in invoiceItems)
            {
                if (!IsFinite(item.Total) || item.Total < 0)
                {
                    errorMessage =
                        "إجمالي الصنف " + item.ItemName +
                        " غير صحيح.";

                    return false;
                }

                if (!IsFinite(item.DiscountPercentage) ||
                    item.DiscountPercentage < 0)
                {
                    errorMessage =
                        "نسبة الخصم للصنف " + item.ItemName +
                        " غير صحيحة.";

                    return false;
                }

                if (!IsFinite(item.MaxDiscountPercentage) ||
                    item.MaxDiscountPercentage < 0 ||
                    item.MaxDiscountPercentage > 100)
                {
                    errorMessage =
                        "الحد الأقصى للخصم للصنف " + item.ItemName +
                        " غير صحيح.";

                    return false;
                }

                if (item.DiscountPercentage >
                    item.MaxDiscountPercentage + 0.000001)
                {
                    errorMessage =
                        "نسبة الخصم للصنف " + item.ItemName +
                        " تتجاوز الحد الأقصى المسموح به.\n\n" +
                        "الحد الأقصى: " +
                        item.MaxDiscountPercentage.ToString("0.##") +
                        "%";

                    return false;
                }
            }

            return true;
        }


        private double CalculateMaximumDiscountCapacity()
        {
            double capacity = 0;

            foreach (SaleInvoiceItem item in invoiceItems)
            {
                // الصنف الذي تم تعديل خصمه يدويًا
                // لا يدخل ضمن سعة الخصم العام.
                if (item.HasManualDiscountOverride)
                    continue;

                double maximumDiscount =
                    RoundMoney(
                        item.Total *
                        item.MaxDiscountPercentage / 100.0);

                double manualDiscount =
                    GetManualDiscountAmount(item);

                capacity += Math.Max(
                    0,
                    maximumDiscount - manualDiscount);
            }

            return RoundMoney(capacity);
        }


        private bool TryGetAccountingValues(
            out double subtotal,
            out double discountValue,
            out double discountAmount,
            out double netTotal,
            out double paidAmount,
            out double remainingAmount,
            out string errorMessage)
        {
            subtotal = CalculateSubtotal();
            discountValue = 0;
            discountAmount = 0;
            netTotal = 0;
            paidAmount = 0;
            remainingAmount = 0;
            errorMessage = string.Empty;

            if (!ValidateItemDiscounts(out errorMessage))
                return false;

            if (!TryParseMoney(
                DiscountValueTextBox.Text,
                out discountValue))
            {
                errorMessage = "قيمة الخصم العام غير صحيحة.";
                return false;
            }

            if (discountValue < 0)
            {
                errorMessage =
                    "قيمة الخصم العام لا يمكن أن تكون سالبة.";

                return false;
            }

            double manualDiscount =
                CalculateManualDiscountTotal();

            if (manualDiscount > subtotal + 0.005)
            {
                errorMessage =
                    "إجمالي خصومات الأصناف غير صحيح.";

                return false;
            }

            double subtotalAfterItemDiscount =
                RoundMoney(subtotal - manualDiscount);

            string discountType = GetDiscountType();

            if (discountType == "Percentage")
            {
                if (discountValue > 100)
                {
                    errorMessage =
                        "نسبة الخصم العام لا يمكن أن تتجاوز 100%.";

                    return false;
                }
            }
            else
            {
                if (discountValue >
                    subtotalAfterItemDiscount + 0.005)
                {
                    errorMessage =
                        "قيمة الخصم العام لا يمكن أن تتجاوز " +
                        "الإجمالي بعد خصومات الأصناف.";

                    return false;
                }
            }

            Dictionary<SaleInvoiceItem, long> allocations =
                CalculateGeneralDiscountAllocation(
                    discountType,
                    discountValue);

            long generalDiscountCents =
                allocations.Values.Sum();

            double generalDiscountAmount =
                FromCents(generalDiscountCents);

            discountAmount = RoundMoney(
                manualDiscount + generalDiscountAmount);

            if (discountAmount > subtotal)
                discountAmount = subtotal;

            bool isDelivery;
            double deliveryFee;
            string deliveryPhone;
            string deliveryAddress;
            string deliveryError;
            if (!TryGetDeliveryValues(out isDelivery, out deliveryFee, out deliveryPhone, out deliveryAddress, out deliveryError))
            {
                errorMessage = deliveryError;
                return false;
            }
            netTotal = RoundMoney(
                subtotal - discountAmount + deliveryFee);

            if (IsSplitPaymentMethod(GetPaymentMethod()))
            {
                paidAmount = netTotal;
                remainingAmount = 0;

                return true;
            }

            if (!TryParseMoney(
                PaidAmountTextBox.Text,
                out paidAmount))
            {
                errorMessage = "المبلغ المدفوع غير صحيح.";
                return false;
            }

            if (paidAmount < 0)
            {
                errorMessage =
                    "المبلغ المدفوع لا يمكن أن يكون سالبًا.";

                return false;
            }

            if (paidAmount > netTotal + 0.005)
            {
                errorMessage =
                    "المبلغ المدفوع لا يمكن أن يتجاوز صافي الفاتورة.";

                return false;
            }

            paidAmount = RoundMoney(
                Math.Min(paidAmount, netTotal));

            remainingAmount = RoundMoney(
                netTotal - paidAmount);

            if (remainingAmount < 0.005)
                remainingAmount = 0;

            return true;
        }




        private Dictionary<SaleInvoiceItem, long>
            CalculateGeneralDiscountAllocation(
                string discountType,
                double discountValue)
        {
            Dictionary<SaleInvoiceItem, long> allocations =
                new Dictionary<SaleInvoiceItem, long>();

            foreach (SaleInvoiceItem item in invoiceItems)
                allocations[item] = 0;

            if (discountValue <= 0 || invoiceItems.Count == 0)
                return allocations;

            // الخصم العام بالنسبة المئوية.
            if (discountType == "Percentage")
            {
                foreach (SaleInvoiceItem item in invoiceItems)
                {
                    // الصنف المعدل يدويًا لا يحصل على خصم عام إضافي.
                    if (item.HasManualDiscountOverride)
                    {
                        allocations[item] = 0;
                        continue;
                    }

                    long manualDiscountCents =
                        ToCents(GetManualDiscountAmount(item));

                    double allowedPercentage =
                        Math.Min(
                            discountValue,
                            item.MaxDiscountPercentage);

                    long maximumTotalDiscountCents =
                        ToCents(
                            RoundMoney(
                                item.Total *
                                allowedPercentage / 100.0));

                    long additionalDiscountCents =
                        Math.Max(
                            0,
                            maximumTotalDiscountCents -
                            manualDiscountCents);

                    allocations[item] = additionalDiscountCents;
                }

                return allocations;
            }

            // الخصم العام بالمبلغ الثابت.
            var capacities =
                new Dictionary<SaleInvoiceItem, long>();

            var weights =
                new Dictionary<SaleInvoiceItem, long>();

            foreach (SaleInvoiceItem item in invoiceItems)
            {
                if (item.HasManualDiscountOverride)
                {
                    capacities[item] = 0;
                    weights[item] = 0;
                    continue;
                }

                long lineTotalCents =
                    ToCents(item.Total);

                long manualDiscountCents =
                    ToCents(GetManualDiscountAmount(item));

                long maximumDiscountCents =
                    ToCents(
                        RoundMoney(
                            item.Total *
                            item.MaxDiscountPercentage / 100.0));

                capacities[item] =
                    Math.Max(
                        0,
                        maximumDiscountCents - manualDiscountCents);

                weights[item] =
                    Math.Max(
                        0,
                        lineTotalCents - manualDiscountCents);
            }

            long requestedTotalCents =
                ToCents(RoundMoney(discountValue));

            if (requestedTotalCents <= 0)
                return allocations;

            List<SaleInvoiceItem> eligibleItems =
                invoiceItems
                    .Where(x =>
                        capacities[x] > 0 &&
                        weights[x] > 0)
                    .ToList();

            if (eligibleItems.Count == 0)
                return allocations;

            long totalWeight =
                eligibleItems.Sum(x => weights[x]);

            if (totalWeight <= 0)
                return allocations;

            var fractions =
                new List<DiscountFraction>();

            long totalFloorCents = 0;

            for (int i = 0; i < eligibleItems.Count; i++)
            {
                SaleInvoiceItem item = eligibleItems[i];

                decimal exactShare =
                    (decimal)requestedTotalCents *
                    weights[item] /
                    totalWeight;

                long floorShare =
                    (long)Math.Floor(exactShare);

                decimal fraction =
                    exactShare - Math.Floor(exactShare);

                long appliedShare =
                    Math.Min(floorShare, capacities[item]);

                allocations[item] = appliedShare;

                totalFloorCents += floorShare;

                fractions.Add(
                    new DiscountFraction
                    {
                        Item = item,
                        Fraction = fraction,
                        OriginalOrder = i
                    });
            }

            long remainingRemainderCents =
                requestedTotalCents - totalFloorCents;

            fractions.Sort(delegate (
                DiscountFraction first,
                DiscountFraction second)
            {
                int fractionComparison =
                    second.Fraction.CompareTo(first.Fraction);

                if (fractionComparison != 0)
                    return fractionComparison;

                return first.OriginalOrder.CompareTo(
                    second.OriginalOrder);
            });

            foreach (DiscountFraction fraction in fractions)
            {
                if (remainingRemainderCents <= 0)
                    break;

                SaleInvoiceItem item = fraction.Item;

                if (allocations[item] >= capacities[item])
                    continue;

                allocations[item]++;
                remainingRemainderCents--;
            }

            return allocations;
        }






        private void UpdateLineDiscountDisplays(
            string discountType,
            double discountValue)
        {
            Dictionary<SaleInvoiceItem, long> allocations =
                CalculateGeneralDiscountAllocation(
                    discountType,
                    discountValue);

            foreach (SaleInvoiceItem item in invoiceItems)
            {
                double manualDiscount =
                    GetManualDiscountAmount(item);

                double generalAllocation =
                    allocations.ContainsKey(item)
                        ? FromCents(allocations[item])
                        : 0;

                item.DiscountAmount = RoundMoney(
                    manualDiscount + generalAllocation);
            }
        }



        private void UpdateGrandTotal()
        {
            // أحداث الواجهة قد تعمل أثناء InitializeComponent قبل اكتمال تحميل النافذة.
            if (!IsLoaded || invoiceItems == null)
                return;

            double subtotal = CalculateSubtotal();

            GrandTotalText.Text =
                subtotal.ToString("0.00");

            double discountValue;
            double discountAmount;
            double netTotal;
            double paidAmount;
            double remainingAmount;
            string errorMessage;

            bool valid = TryGetAccountingValues(
                out subtotal,
                out discountValue,
                out discountAmount,
                out netTotal,
                out paidAmount,
                out remainingAmount,
                out errorMessage);

            if (!valid)
            {
                UpdateLineDiscountDisplays("Amount", 0);

                DiscountAmountText.Text = "—";
                NetTotalText.Text = "—";
                RemainingAmountText.Text = "—";

                SaveInvoiceButton.IsEnabled = false;

                return;
            }

            UpdateLineDiscountDisplays(
                GetDiscountType(),
                discountValue);

            DiscountAmountText.Text =
                discountAmount.ToString("0.00");

            NetTotalText.Text =
                netTotal.ToString("0.00");

            RemainingAmountText.Text =
                remainingAmount.ToString("0.00");

            RemainingAmountText.Foreground =
                remainingAmount > 0
                    ? System.Windows.Media.Brushes.DarkOrange
                    : System.Windows.Media.Brushes.ForestGreen;

            bool paymentValid = true;

            if (IsSplitPaymentMethod(GetPaymentMethod()))
            {
                double cashAmount;
                double cardAmount;
                double instaPayAmount;
                string cardReference;
                string paymentError;

                paymentValid = TryGetSplitPaymentAmounts(
                    GetPaymentMethod(),
                    netTotal,
                    out cashAmount,
                    out cardAmount,
                    out instaPayAmount,
                    out cardReference,
                    out paymentError);
            }

            bool allocationsComplete =
                invoiceItems.Count > 0;

            foreach (SaleInvoiceItem item in invoiceItems)
            {
                double allocatedTotal;
                string allocationError;

                if (!AreBatchAllocationsValid(
                    item,
                    out allocatedTotal,
                    out allocationError))
                {
                    allocationsComplete = false;
                    break;
                }
            }

            SaveInvoiceButton.IsEnabled =
                invoiceItems.Count > 0 &&
                !isSaving &&
                paymentValid &&
                allocationsComplete;
        }

        private bool ValidateAccountingBeforeSave(
            out int? customerId,
            out double discountValue,
            out double paidAmount,
            out string discountType,
            out string paymentMethod,
            out string paymentReference,
            out double cashAmount,
            out double cardAmount,
            out double instaPayAmount,
            out string cardReference)
        {
            customerId = null;
            discountValue = 0;
            paidAmount = 0;
            discountType = GetDiscountType();
            paymentMethod = GetPaymentMethod();
            paymentReference =
                (PaymentReferenceTextBox.Text ?? string.Empty).Trim();

            cashAmount = -1;
            cardAmount = -1;
            instaPayAmount = -1;
            cardReference = string.Empty;

            double subtotal;
            double discountAmount;
            double netTotal;
            double remainingAmount;
            string errorMessage;

            if (!TryGetAccountingValues(
                out subtotal,
                out discountValue,
                out discountAmount,
                out netTotal,
                out paidAmount,
                out remainingAmount,
                out errorMessage))
            {
                MessageBox.Show(
                    errorMessage,
                    "مراجعة الحسابات",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return false;
            }

            if (IsSplitPaymentMethod(paymentMethod))
            {
                if (!TryGetSplitPaymentAmounts(
                    paymentMethod,
                    netTotal,
                    out cashAmount,
                    out cardAmount,
                    out instaPayAmount,
                    out cardReference,
                    out errorMessage))
                {
                    MessageBox.Show(
                        errorMessage,
                        "مراجعة بيانات الدفع",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return false;
                }

                paymentReference = string.Empty;
            }

            Customer selectedCustomer = GetSelectedCustomer();

            if (selectedCustomer != null)
                customerId = selectedCustomer.Id;

            if (remainingAmount > 0 && !customerId.HasValue)
            {
                MessageBox.Show(
                    "يوجد مبلغ متبقٍ على الفاتورة.\n\n" +
                    "يجب اختيار عميل مسجل حتى يتم تسجيل المديونية على حسابه.",
                    "اختيار العميل مطلوب",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                CustomerComboBox.Focus();
                return false;
            }

            if (paidAmount > 0 &&
                !IsSplitPaymentMethod(paymentMethod) &&
                paymentMethod != "Cash" &&
                paymentMethod != "Card" &&
                paymentMethod != "Transfer")
            {
                MessageBox.Show(
                    "اختر طريقة دفع صحيحة.",
                    "طريقة الدفع",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                PaymentMethodComboBox.Focus();
                return false;
            }

            return true;
        }


        private void ResetAccountingInputs()
        {
            CustomerComboBox.SelectedIndex = -1;
            CustomerComboBox.Text = string.Empty;

            DiscountValueTextBox.Text = "0";
            DiscountTypeComboBox.SelectedIndex = 1;

            PaidAmountTextBox.Text = "0";
            PaymentMethodComboBox.SelectedIndex = 0;

            PaymentReferenceTextBox.Clear();

            CashAmountTextBox.Clear();
            CardAmountTextBox.Clear();
            CardReferenceTextBox.Clear();
            InstaPayAmountTextBox.Clear();

            UpdatePaymentFieldsVisibility();
            DeliveryCheckBox.IsChecked = true;
            DeliveryFeeTextBox.Text = defaultDeliveryFee.ToString("0.##", CultureInfo.CurrentCulture);
            DeliveryPhoneTextBox.Clear();
            DeliveryAddressTextBox.Clear();
            UpdateGrandTotal();
        }

        #endregion

        #region Product Search


        private void EnterToAddProduct_PreviewKeyDown(
            object sender,
            KeyEventArgs e)
        {
            if (e.Key != Key.Enter &&
                e.Key != Key.Return)
                return;

            e.Handled = true;

            if (sender == SearchTextBox)
            {
                // قارئ الباركود يرسل Enter:
                // نفّذ البحث فورًا دون انتظار المؤقت.
                if (searchDebounceTimer != null)
                    searchDebounceTimer.Stop();

                if (allSearchResults == null ||
                    allSearchResults.Count == 0)
                    return;

                string searchText =
                    (SearchTextBox.Text ?? string.Empty).Trim();

                // إعطاء الأولوية للتطابق الكامل مع كود الكارت أو الباركود.
                List<SalesProductSearchResult> exactMatches =
                    allSearchResults
                        .Where(p =>
                            p != null &&
                            (
                                string.Equals(
                                    (p.ProductCode ?? string.Empty).Trim(),
                                    searchText,
                                    StringComparison.OrdinalIgnoreCase)
                                ||
                                string.Equals(
                                    (p.Barcode ?? string.Empty).Trim(),
                                    searchText,
                                    StringComparison.OrdinalIgnoreCase)
                            ))
                        .GroupBy(p =>
                            p.Product == null ? 0 : p.Product.Id)
                        .Select(g => g.First())
                        .ToList();

                if (exactMatches.Count == 1)
                {
                    // نتيجة واحدة مطابقة تمامًا:
                    // نعرض الكارت المقصود وحده ونحدده مباشرة.
                    ItemsDataGrid.ItemsSource = exactMatches;
                    ItemsDataGrid.SelectedIndex = 0;
                }
                else
                {
                    // لا يوجد تطابق كامل أو توجد أكثر من نتيجة مطابقة:
                    // نحتفظ بسلوك البحث المعتاد دون اختيار عشوائي.
                    ApplySearchFilter();

                    if (ItemsDataGrid.SelectedItem == null &&
                        ItemsDataGrid.Items.Count > 0)
                    {
                        ItemsDataGrid.SelectedIndex = 0;
                    }
                }
            }

            if (selectedSearchResult == null)
            {
                if (ItemsDataGrid.SelectedItem != null)
                {
                    selectedSearchResult =
                        ItemsDataGrid.SelectedItem
                        as SalesProductSearchResult;

                    selectedProduct =
                        selectedSearchResult == null
                            ? null
                            : selectedSearchResult.Product;
                }
                else if (ItemsDataGrid.Items.Count > 0)
                {
                    ItemsDataGrid.SelectedIndex = 0;
                }
            }

            if (selectedSearchResult == null)
                return;

            AddToInvoiceButton_Click(
                AddToInvoiceButton,
                new RoutedEventArgs(Button.ClickEvent));

            SearchTextBox.Focus();
            SearchTextBox.SelectAll();
        }

        private void BuildProductSearchIndex()
        {
            indexedSearchResults =
                new List<SalesProductSearchEntry>();

            if (allSearchResults == null)
                return;

            foreach (SalesProductSearchResult result in allSearchResults)
            {
                if (result == null)
                    continue;

                indexedSearchResults.Add(
                    new SalesProductSearchEntry
                    {
                        Result = result,

                        SearchFields = new[]
                        {
                            NormalizeSearchField(result.Name),
                            NormalizeSearchField(result.TradeNameArabic),
                            NormalizeSearchField(result.GenericName),
                            NormalizeSearchField(result.ProductCode),
                            NormalizeSearchField(result.Barcode)
                        }
                    });
            }
        }

        private string NormalizeSearchField(string value)
        {
            return (value ?? string.Empty).ToUpperInvariant();
        }

        private void SearchTextBox_TextChanged(
            object sender,
            TextChangedEventArgs e)
        {
            if (searchDebounceTimer == null)
                return;

            // عند مسح مربع البحث نعرض القائمة فورًا.
            if (string.IsNullOrWhiteSpace(SearchTextBox.Text))
            {
                searchDebounceTimer.Stop();
                ApplySearchFilter();
                return;
            }

            // لا نبحث قبل انتهاء تحميل الأصناف.
            if (allSearchResults == null ||
                allSearchResults.Count == 0)
                return;

            searchDebounceTimer.Stop();
            searchDebounceTimer.Start();
        }

        private void ApplySearchFilter()
        {
            if (allSearchResults == null)
                return;

            ItemsDataGrid.SelectedItem = null;

            selectedSearchResult = null;
            selectedProduct = null;

            ResetSelectedProduct();

            string searchText =
                (SearchTextBox.Text ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(searchText))
            {
                ItemsDataGrid.ItemsSource =
                    allSearchResults.ToList();

                return;
            }

            string searchPattern =
                NormalizeWildcardPattern(searchText)
                    .ToUpperInvariant();

            if (indexedSearchResults == null)
                BuildProductSearchIndex();

            var filteredResults = indexedSearchResults
                .Where(entry =>
                    entry.SearchFields.Any(field =>
                        ContainsNormalizedText(
                            field,
                            searchPattern)))
                .Select(entry => entry.Result)
                .ToList();

            ItemsDataGrid.ItemsSource = filteredResults;
        }

        private string NormalizeWildcardPattern(string pattern)
        {
            if (string.IsNullOrEmpty(pattern))
                return "*";

            StringBuilder result = new StringBuilder();

            bool previousWasWildcard = false;

            foreach (char character in pattern)
            {
                if (character == '*')
                {
                    if (!previousWasWildcard)
                        result.Append('*');

                    previousWasWildcard = true;
                }
                else
                {
                    result.Append(character);
                    previousWasWildcard = false;
                }
            }

            if (result.Length == 0 || result[0] != '*')
                result.Insert(0, '*');

            if (result[result.Length - 1] != '*')
                result.Append('*');

            return result.ToString();
        }

        // البحث هنا يقارن نصوصًا تم تجهيزها مسبقًا
        // بحروف كبيرة، لذلك لا يعيد تحويل الأحرف لكل صنف.
        private bool ContainsNormalizedText(
            string source,
            string searchPattern)
        {
            if (string.IsNullOrEmpty(source))
                return false;

            if (string.IsNullOrEmpty(searchPattern))
                return true;

            int sourceIndex = 0;
            int patternIndex = 0;

            int lastWildcardIndex = -1;
            int lastWildcardSourceIndex = -1;

            while (sourceIndex < source.Length)
            {
                if (patternIndex < searchPattern.Length &&
                    searchPattern[patternIndex] != '*' &&
                    source[sourceIndex] == searchPattern[patternIndex])
                {
                    sourceIndex++;
                    patternIndex++;
                }
                else if (patternIndex < searchPattern.Length &&
                         searchPattern[patternIndex] == '*')
                {
                    lastWildcardIndex = patternIndex;
                    lastWildcardSourceIndex = sourceIndex;
                    patternIndex++;
                }
                else if (lastWildcardIndex != -1)
                {
                    patternIndex = lastWildcardIndex + 1;
                    lastWildcardSourceIndex++;
                    sourceIndex = lastWildcardSourceIndex;
                }
                else
                {
                    return false;
                }
            }

            while (patternIndex < searchPattern.Length &&
                   searchPattern[patternIndex] == '*')
            {
                patternIndex++;
            }

            return patternIndex == searchPattern.Length;
        }

        // الإبقاء على الدالة القديمة تحسبًا لأي استخدام آخر داخل الملف.
        private bool ContainsText(
            string source,
            string searchPattern)
        {
            if (string.IsNullOrEmpty(source))
                return false;

            if (string.IsNullOrEmpty(searchPattern))
                return true;

            return ContainsNormalizedText(
                source.ToUpperInvariant(),
                searchPattern.ToUpperInvariant());
        }

        private void ItemsDataGrid_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            selectedSearchResult =
                ItemsDataGrid.SelectedItem as SalesProductSearchResult;

            selectedProduct =
                selectedSearchResult == null
                    ? null
                    : selectedSearchResult.Product;

            if (selectedSearchResult == null)
            {
                ResetSelectedProduct();
                return;
            }

            if (selectedProduct == null)
            {
                SelectedProductNameText.Text =
                    selectedSearchResult.Name +
                    (
                        string.IsNullOrWhiteSpace(
                            selectedSearchResult.TradeNameArabic)
                            ? ""
                            : " - " +
                              selectedSearchResult.TradeNameArabic
                    ) +
                    " - غير مضاف للمخزون";

                SelectedUnitPriceText.Text = "غير مسجل";
                SaleQuantityTextBox.Text = "1";

                SaleUnitComboBox.IsEnabled = false;
                AddToInvoiceButton.IsEnabled = false;

                return;
            }

            SelectedProductNameText.Text =
                selectedProduct.Name +
                (
                    string.IsNullOrWhiteSpace(
                        selectedSearchResult.TradeNameArabic)
                        ? ""
                        : " - " +
                          selectedSearchResult.TradeNameArabic
                );

            SaleQuantityTextBox.Text = "1";

            SaleUnitComboBox.IsEnabled = true;

            AddToInvoiceButton.IsEnabled =
                selectedProduct.Quantity > 0;

            UpdateSaleUnitNames();

            SaleUnitComboBox.SelectedIndex = 0;

            UpdateSaleUnitPrice();
        }

        private void ResetSelectedProduct()
        {
            SelectedProductNameText.Text = "لم يتم اختيار صنف";
            SelectedUnitPriceText.Text = "0.00";
            SaleQuantityTextBox.Text = "1";

            SaleUnitComboBox.IsEnabled = false;
            AddToInvoiceButton.IsEnabled = false;
        }

        private void UpdateSaleUnitNames()
        {
            if (selectedProduct == null ||
                SaleUnitComboBox.Items.Count < 2)
                return;

            ComboBoxItem packageItem =
                SaleUnitComboBox.Items[0] as ComboBoxItem;

            ComboBoxItem smallUnitItem =
                SaleUnitComboBox.Items[1] as ComboBoxItem;

            if (packageItem != null)
            {
                packageItem.Content =
                    string.IsNullOrWhiteSpace(selectedProduct.UnitName)
                        ? "العبوة"
                        : selectedProduct.UnitName;
            }

            if (smallUnitItem != null)
            {
                smallUnitItem.Content =
                    string.IsNullOrWhiteSpace(selectedProduct.SmallUnitName)
                        ? "الوحدة الصغيرة"
                        : selectedProduct.SmallUnitName;
            }
        }

        private void SaleUnitComboBox_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            if (selectedProduct == null)
                return;

            UpdateSaleUnitPrice();
        }

        private void UpdateSaleUnitPrice()
        {
            if (selectedProduct == null)
                return;

            ComboBoxItem selectedUnit =
                SaleUnitComboBox.SelectedItem as ComboBoxItem;

            if (selectedUnit == null)
                return;

            string unitType =
                selectedUnit.Tag == null
                    ? ""
                    : selectedUnit.Tag.ToString();

            double unitPrice = selectedProduct.SalePrice;

            if (unitType == "SmallUnit")
            {
                int unitsPerPackage =
                    Math.Max(1, selectedProduct.UnitsPerPackage);

                unitPrice =
                    selectedProduct.SalePrice / unitsPerPackage;
            }

            SelectedUnitPriceText.Text =
                unitPrice.ToString("0.00");
        }

        private void AddToInvoiceButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (selectedProduct == null)
            {
                MessageBox.Show(
                    "اختر صنفًا أولًا.",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            double quantity;

            if (!double.TryParse(
                SaleQuantityTextBox.Text,
                NumberStyles.Any,
                CultureInfo.CurrentCulture,
                out quantity) &&
                !double.TryParse(
                    SaleQuantityTextBox.Text,
                    NumberStyles.Any,
                    CultureInfo.InvariantCulture,
                    out quantity))
            {
                MessageBox.Show(
                    "أدخل كمية صحيحة.",
                    "كمية غير صحيحة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                SaleQuantityTextBox.Focus();
                SaleQuantityTextBox.SelectAll();
                return;
            }

            if (!IsFinite(quantity) || quantity <= 0)
            {
                MessageBox.Show(
                    "يجب أن تكون الكمية أكبر من صفر.",
                    "كمية غير صحيحة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                SaleQuantityTextBox.Focus();
                SaleQuantityTextBox.SelectAll();
                return;
            }

            ComboBoxItem selectedUnit =
                SaleUnitComboBox.SelectedItem as ComboBoxItem;

            if (selectedUnit == null)
            {
                MessageBox.Show(
                    "اختر وحدة البيع.",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            string unitName =
                selectedUnit.Content == null
                    ? string.Empty
                    : selectedUnit.Content.ToString();

            string unitType =
                selectedUnit.Tag == null
                    ? string.Empty
                    : selectedUnit.Tag.ToString();

            int unitsPerPackage =
                Math.Max(1, selectedProduct.UnitsPerPackage);

            bool isSmallUnit = unitType == "SmallUnit";

            double unitPrice = isSmallUnit
                ? selectedProduct.SalePrice / unitsPerPackage
                : selectedProduct.SalePrice;

            double packageQuantity = isSmallUnit
                ? quantity / unitsPerPackage
                : quantity;

            packageQuantity =
                Math.Round(packageQuantity, 8);

            double alreadyAdded =
                invoiceItems
                    .Where(x => x.ProductId == selectedProduct.Id)
                    .Sum(x => x.PackageQuantity);

            double availableQuantity =
                selectedProduct.Quantity;

            if (packageQuantity + alreadyAdded >
                availableQuantity + BatchQuantityEpsilon)
            {
                MessageBox.Show(
                    "الكمية المطلوبة أكبر من الرصيد المتاح.\n" +
                    "الرصيد الحالي: " +
                    availableQuantity.ToString("0.###"),
                    "رصيد غير كافٍ",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                SaleQuantityTextBox.Focus();
                SaleQuantityTextBox.SelectAll();
                return;
            }

            string packageUnitName =
                string.IsNullOrWhiteSpace(selectedProduct.UnitName)
                    ? "العبوة"
                    : selectedProduct.UnitName;

            List<string> unitOptions = new List<string>
{
    packageUnitName
};

            if (!string.IsNullOrWhiteSpace(selectedProduct.SmallUnitName) &&
                !string.Equals(
                    packageUnitName,
                    selectedProduct.SmallUnitName,
                    StringComparison.OrdinalIgnoreCase))
            {
                unitOptions.Add(selectedProduct.SmallUnitName);
            }

            SaleInvoiceItem invoiceItem =
                new SaleInvoiceItem
                {
                    UnitOptions = unitOptions,
                    ProductId = selectedProduct.Id,
                    ItemName = selectedProduct.Name,
                    UnitName = unitName,
                    Quantity = quantity,
                    UnitPrice = unitPrice,
                    Total = RoundMoney(quantity * unitPrice),
                    PackageQuantity = packageQuantity,

                    UnitsPerPackage = unitsPerPackage,
                    PackageUnitName = packageUnitName,
                    SmallUnitName = selectedProduct.SmallUnitName,
                    IsSmallUnit = isSmallUnit,
                    MaxDiscountPercentage =
                        selectedProduct.MaxDiscountPercentage,

                    BatchAllocations =
                        new ObservableCollection<SaleInvoiceBatchAllocation>()
                };

            invoiceItem.PropertyChanged +=
                InvoiceItem_PropertyChanged;

            invoiceItems.Add(invoiceItem);

            RefreshInvoice(invoiceItem);

            // اختيار تشغيلة واحدة لهذا الصف الجديد.
            OpenBatchSelectionWindow(invoiceItem, true);

            SaleQuantityTextBox.Text = "1";
        }

        #endregion

        #region Invoice Items

        private void InvoiceItem_PropertyChanged(
            object sender,
            PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "UnitName")
                return;

            SaleInvoiceItem item = sender as SaleInvoiceItem;

            if (item == null)
                return;

            bool newIsSmallUnit =
                !string.IsNullOrWhiteSpace(item.SmallUnitName) &&
                string.Equals(
                    item.UnitName,
                    item.SmallUnitName,
                    StringComparison.OrdinalIgnoreCase);

            if (newIsSmallUnit == item.IsSmallUnit)
                return;

            int unitsPerPackage = Math.Max(1, item.UnitsPerPackage);
            double packageQuantity = item.PackageQuantity;
            double oldTotal = item.Total;

            double newQuantity = newIsSmallUnit
                ? packageQuantity * unitsPerPackage
                : packageQuantity;

            double newUnitPrice = newQuantity > 0
                ? oldTotal / newQuantity
                : item.UnitPrice;

            item.IsSmallUnit = newIsSmallUnit;
            item.Quantity = newQuantity;
            item.UnitPrice = newUnitPrice;
            item.PackageQuantity = packageQuantity;
            item.Total = oldTotal;

            // تغيير وحدة العرض لا يغيّر كمية العبوة المصروفة
            // ولا يغيّر تخصيص التشغيلة المرتبط بالصف.
            UpdateGrandTotal();
        }

        private void InvoiceDataGrid_CellEditEnding(
            object sender,
            DataGridCellEditEndingEventArgs e)
        {
            if (e.EditAction != DataGridEditAction.Commit)
                return;

            SaleInvoiceItem item =
                e.Row.Item as SaleInvoiceItem;

            if (item == null)
                return;

            TextBox editor =
                e.EditingElement as TextBox;

            if (editor == null)
                return;

            string columnHeader =
                e.Column.Header == null
                    ? string.Empty
                    : e.Column.Header.ToString();

            if (columnHeader == "خصم %")
            {
                double newDiscountPercentage;

                if (!TryParseQuantity(
                    editor.Text,
                    out newDiscountPercentage) ||
                    !IsFinite(newDiscountPercentage) ||
                    newDiscountPercentage < 0)
                {
                    MessageBox.Show(
                        "أدخل نسبة خصم صحيحة لا تقل عن صفر.",
                        "نسبة خصم غير صحيحة",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    e.Cancel = true;
                    return;
                }

                if (!IsFinite(item.MaxDiscountPercentage) ||
                    item.MaxDiscountPercentage < 0 ||
                    item.MaxDiscountPercentage > 100)
                {
                    MessageBox.Show(
                        "الحد الأقصى للخصم لهذا الصنف غير صحيح.",
                        "حد الخصم",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    e.Cancel = true;
                    return;
                }

                if (newDiscountPercentage >
                    item.MaxDiscountPercentage + 0.000001)
                {
                    MessageBox.Show(
                        "لا يمكن تجاوز الحد الأقصى للخصم لهذا الصنف.\n\n" +
                        "الحد الأقصى المسموح: " +
                        item.MaxDiscountPercentage.ToString("0.##") +
                        "%",
                        "تجاوز حد الخصم",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    e.Cancel = true;
                    return;
                }

                Dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(() =>
                    {
                        item.HasManualDiscountOverride = true;

                        item.DiscountPercentage =
                            newDiscountPercentage;

                        RefreshInvoice(item);
                    }));

                return;
            }

            if (columnHeader != "الكمية")
                return;

            double newQuantity;

            if (!TryParseQuantity(
                editor.Text,
                out newQuantity) ||
                newQuantity <= 0 ||
                !IsFinite(newQuantity))
            {
                MessageBox.Show(
                    "أدخل كمية صحيحة أكبر من صفر.",
                    "كمية غير صحيحة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                e.Cancel = true;
                return;
            }

            if (!IsWholeQuantity(newQuantity))
            {
                MessageBox.Show(
                    "يجب أن تكون كمية البيع عددًا صحيحًا من الوحدات.",
                    "كمية غير صحيحة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                e.Cancel = true;
                return;
            }

            SalesProductSearchResult searchResult =
                allSearchResults.FirstOrDefault(
                    p => p.Product != null &&
                         p.Product.Id == item.ProductId);

            if (searchResult == null)
            {
                MessageBox.Show(
                    "تعذر التحقق من رصيد الصنف.",
                    "خطأ",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                e.Cancel = true;
                return;
            }

            double unitsPerPackage =
                Math.Max(1, item.UnitsPerPackage);

            bool isSmallUnit = item.IsSmallUnit;

            double newPackageQuantity =
                isSmallUnit
                    ? newQuantity / unitsPerPackage
                    : newQuantity;

            newPackageQuantity =
                Math.Round(newPackageQuantity, 8);

            double otherItemsQuantity =
                invoiceItems
                    .Where(x => x.ProductId == item.ProductId &&
                                !ReferenceEquals(x, item))
                    .Sum(x => x.PackageQuantity);

            double availableQuantity =
                searchResult.Product.Quantity;

            if (newPackageQuantity + otherItemsQuantity >
                availableQuantity + BatchQuantityEpsilon)
            {
                MessageBox.Show(
                    "الكمية المطلوبة أكبر من الرصيد المتاح.\n" +
                    "الرصيد الحالي: " +
                    availableQuantity.ToString("0.###"),
                    "رصيد غير كافٍ",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                e.Cancel = true;
                return;
            }

            List<SaleInvoiceBatchAllocation> updatedTrackedAllocations = null;

            if (!item.IsUntrackedProduct &&
                item.BatchAllocations != null &&
                item.BatchAllocations.Count > 0)
            {
                List<SaleInvoiceBatchAllocation> currentTrackedAllocations =
                    item.BatchAllocations
                        .Where(allocation => allocation != null &&
                            allocation.AllocatedQuantity > BatchQuantityEpsilon)
                        .ToList();

                if (currentTrackedAllocations.Count == 0 ||
                    currentTrackedAllocations.Select(allocation =>
                        NormalizeAllocationExpiryDate(allocation.ExpiryDate))
                        .Distinct(StringComparer.Ordinal).Count() != 1)
                {
                    MessageBox.Show(
                        "تخصيصات الصف لا تنتمي إلى تاريخ صلاحية واحد. أعد اختيار تاريخ الصلاحية.",
                        "تخصيص التشغيلات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    e.Cancel = true;
                    return;
                }

                List<ProductBatch> currentBatches =
                    productService.GetAvailableBatches(currentUserId, item.ProductId) ??
                    new List<ProductBatch>();

                string allocationError;
                if (!TryBuildTrackedExpiryAllocations(
                    item, currentBatches, currentTrackedAllocations[0].ExpiryDate,
                    newPackageQuantity, out updatedTrackedAllocations, out allocationError))
                {
                    MessageBox.Show(allocationError, "تحديث توزيع التشغيلات",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    e.Cancel = true;
                    return;
                }
            }

            List<SaleInvoiceBatchAllocation> updatedUntrackedAllocations = null;
            if (item.IsUntrackedProduct && item.BatchAllocations != null && item.BatchAllocations.Count > 0)
            {
                double? price = item.BatchAllocations.Where(a => a != null &&
                    a.AllocatedQuantity > BatchQuantityEpsilon).Select(a => a.SalePrice).FirstOrDefault();
                if (!price.HasValue)
                {
                    MessageBox.Show("تعذر تحديد سعر مجموعة التشغيلات الحالية.",
                        "تخصيص التشغيلات", MessageBoxButton.OK, MessageBoxImage.Warning);
                    e.Cancel = true;
                    return;
                }

                List<ProductBatch> currentBatches = productService.GetAvailableBatches(currentUserId, item.ProductId);
                if (currentBatches == null) currentBatches = new List<ProductBatch>();
                var available = currentBatches.Where(b => b != null && b.IsUntrackedProduct &&
                    string.IsNullOrWhiteSpace(b.BatchNumber) && string.IsNullOrWhiteSpace(b.ExpiryDate) &&
                    b.SalePrice.HasValue && Math.Abs(b.SalePrice.Value - price.Value) <= 0.000001)
                    .OrderBy(b => b.Id)
                    .Select(b => new
                    {
                        Batch = b,
                        Other = invoiceItems.Where(row => row != null && !ReferenceEquals(row, item) &&
                            row.ProductId == item.ProductId && row.BatchAllocations != null)
                            .SelectMany(row => row.BatchAllocations)
                            .Where(a => a != null && a.BatchId == b.Id && IsFinite(a.AllocatedQuantity) &&
                                a.AllocatedQuantity > 0).Sum(a => a.AllocatedQuantity)
                    })
                    .Select(x => new { x.Batch, Available = Math.Max(0, x.Batch.Quantity - x.Other) })
                    .Where(x => x.Available > BatchQuantityEpsilon).ToList();

                double totalAvailable = available.Sum(x => x.Available);
                if (newPackageQuantity > totalAvailable + BatchQuantityEpsilon)
                {
                    MessageBox.Show("الكمية الجديدة تتجاوز رصيد مجموعة السعر نفسها. المتاح: " +
                        totalAvailable.ToString("0.###"), "رصيد غير كافٍ",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    e.Cancel = true;
                    return;
                }

                updatedUntrackedAllocations = new List<SaleInvoiceBatchAllocation>();
                double remaining = newPackageQuantity;
                foreach (var entry in available)
                {
                    double take = Math.Min(entry.Available, remaining);
                    if (take > BatchQuantityEpsilon)
                        updatedUntrackedAllocations.Add(new SaleInvoiceBatchAllocation
                        {
                            BatchId = entry.Batch.Id,
                            BatchNumber = entry.Batch.BatchNumber,
                            ExpiryDate = entry.Batch.ExpiryDate,
                            SalePrice = entry.Batch.SalePrice,
                            AvailableQuantity = entry.Available,
                            AllocatedQuantity = take
                        });
                    remaining = Math.Max(0, remaining - take);
                    if (remaining <= BatchQuantityEpsilon) break;
                }
            }

            double newTotal =
                RoundMoney(newQuantity * item.UnitPrice);

            Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() =>
                {
                    item.Quantity = newQuantity;
                    item.PackageQuantity = newPackageQuantity;

                    item.Total = newTotal;

                    if (updatedTrackedAllocations != null)
                    {
                        item.BatchAllocations.Clear();
                        foreach (SaleInvoiceBatchAllocation allocation in updatedTrackedAllocations)
                            item.BatchAllocations.Add(allocation);
                    }
                    else if (updatedUntrackedAllocations != null)
                    {
                        item.BatchAllocations.Clear();
                        foreach (SaleInvoiceBatchAllocation allocation in updatedUntrackedAllocations)
                            item.BatchAllocations.Add(allocation);
                    }

                    RefreshInvoice(item);
                }));
        }

        private void InvoiceDataGrid_CurrentCellChanged(
            object sender,
            EventArgs e)
        {
            if (!isUpdatingInvoice)
                return;

            UpdateGrandTotal();
        }

        private bool TryParseQuantity(
            string value,
            out double quantity)
        {
            if (double.TryParse(
                value,
                NumberStyles.Any,
                CultureInfo.CurrentCulture,
                out quantity))
                return true;

            return double.TryParse(
                value,
                NumberStyles.Any,
                CultureInfo.InvariantCulture,
                out quantity);
        }

        private bool IsWholeQuantity(double quantity)
        {
            return Math.Abs(
                quantity - Math.Round(quantity)) < 0.000001;
        }

        private void RemoveInvoiceItemButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            var selectedItem =
                InvoiceDataGrid.SelectedItem as SaleInvoiceItem;

            if (selectedItem == null)
            {
                MessageBox.Show(
                    "اختر صنفًا من الفاتورة لحذفه.",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            selectedItem.PropertyChanged -= InvoiceItem_PropertyChanged;

            invoiceItems.Remove(selectedItem);

            RefreshInvoice();
        }

        #endregion

        #region Batch Allocation

        private SaleInvoiceItem GetSelectedInvoiceItem()
        {
            return InvoiceDataGrid.SelectedItem as SaleInvoiceItem;
        }


        private static string NormalizeAllocationExpiryDate(string expiryDate)
        {
            return (expiryDate ?? string.Empty).Trim();
        }

        private bool TryBuildTrackedExpiryAllocations(
            SaleInvoiceItem item,
            List<ProductBatch> currentBatches,
            string expiryDate,
            double requestedQuantity,
            out List<SaleInvoiceBatchAllocation> allocations,
            out string errorMessage)
        {
            allocations = new List<SaleInvoiceBatchAllocation>();
            errorMessage = string.Empty;

            if (item == null || currentBatches == null ||
                !IsFinite(requestedQuantity) || requestedQuantity <= 0)
            {
                errorMessage = "بيانات الصنف أو الكمية غير صحيحة.";
                return false;
            }

            string expiryKey = NormalizeAllocationExpiryDate(expiryDate);
            if (IsBatchExpiredOrInvalid(expiryKey))
            {
                errorMessage = "لا يمكن البيع من تاريخ صلاحية منتهٍ أو غير صحيح.";
                return false;
            }

            List<ProductBatch> matchingBatches = currentBatches
                .Where(batch => batch != null && batch.Id > 0 &&
                    string.Equals(NormalizeAllocationExpiryDate(batch.ExpiryDate),
                        expiryKey, StringComparison.Ordinal))
                .GroupBy(batch => batch.Id)
                .Select(group => group.First())
                .OrderBy(batch => batch.Id)
                .ToList();

            if (matchingBatches.Count == 0)
            {
                errorMessage = "لم تعد هناك تشغيلات متاحة بتاريخ الصلاحية المختار.";
                return false;
            }

            bool priceInitialized = false;
            bool? commonPriceHasValue = null;
            double commonPrice = 0;
            var availableBatches = new List<Tuple<ProductBatch, double>>();

            foreach (ProductBatch batch in matchingBatches)
            {
                if (!IsFinite(batch.Quantity) || batch.Quantity < 0)
                {
                    errorMessage = "يوجد رصيد غير صحيح في إحدى التشغيلات.";
                    return false;
                }

                double allocatedByOtherRows = invoiceItems
                    .Where(row => row != null && !ReferenceEquals(row, item) &&
                        row.ProductId == item.ProductId && row.BatchAllocations != null)
                    .SelectMany(row => row.BatchAllocations)
                    .Where(allocation => allocation != null &&
                        allocation.BatchId == batch.Id &&
                        IsFinite(allocation.AllocatedQuantity) &&
                        allocation.AllocatedQuantity > 0)
                    .Sum(allocation => allocation.AllocatedQuantity);

                double available = Math.Max(0, batch.Quantity - allocatedByOtherRows);
                if (available <= BatchQuantityEpsilon)
                    continue;

                if (!priceInitialized)
                {
                    priceInitialized = true;
                    commonPriceHasValue = batch.SalePrice.HasValue;
                    if (batch.SalePrice.HasValue)
                        commonPrice = batch.SalePrice.Value;
                }
                else if (commonPriceHasValue != batch.SalePrice.HasValue ||
                         (batch.SalePrice.HasValue &&
                          Math.Abs(commonPrice - batch.SalePrice.Value) > BatchQuantityEpsilon))
                {
                    errorMessage = "توجد أسعار بيع مختلفة للتشغيلات المتاحة التي تحمل تاريخ الصلاحية نفسه.";
                    return false;
                }

                availableBatches.Add(Tuple.Create(batch, available));
            }

            double totalAvailable = availableBatches.Sum(entry => entry.Item2);
            if (requestedQuantity > totalAvailable + BatchQuantityEpsilon)
            {
                errorMessage = "الرصيد المتبقي لتاريخ الصلاحية المختار لا يكفي الكمية المطلوبة.\n" +
                    "المتاح: " + totalAvailable.ToString("0.###");
                return false;
            }

            double remaining = requestedQuantity;
            foreach (Tuple<ProductBatch, double> entry in availableBatches)
            {
                double take = Math.Min(entry.Item2, remaining);
                if (take > BatchQuantityEpsilon)
                {
                    allocations.Add(new SaleInvoiceBatchAllocation
                    {
                        BatchId = entry.Item1.Id,
                        BatchNumber = entry.Item1.BatchNumber,
                        ExpiryDate = entry.Item1.ExpiryDate,
                        SalePrice = entry.Item1.SalePrice,
                        AvailableQuantity = entry.Item2,
                        AllocatedQuantity = take
                    });
                }

                remaining = Math.Max(0, remaining - take);
                if (remaining <= BatchQuantityEpsilon)
                    break;
            }

            if (remaining > BatchQuantityEpsilon)
            {
                allocations.Clear();
                errorMessage = "تعذر توزيع الكمية كاملة على التشغيلات التابعة لتاريخ الصلاحية المختار.";
                return false;
            }

            return allocations.Count > 0;
        }

        private void BatchSelectionButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            SaleInvoiceItem item = GetSelectedInvoiceItem();

            if (item == null)
            {
                MessageBox.Show(
                    "اختر صنفًا من الفاتورة أولًا.",
                    "اختيار التشغيلات",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            OpenBatchSelectionWindow(item);
        }


        private void OpenBatchSelectionWindow(
            SaleInvoiceItem item,
            bool removeItemOnCancel = false)
        {
            if (item == null)
                return;

            try
            {
                List<ProductBatch> availableBatches =
                    productService.GetAvailableBatches(
                        currentUserId,
                        item.ProductId);

                if (availableBatches == null)
                    availableBatches = new List<ProductBatch>();

                item.IsUntrackedProduct = availableBatches.Count > 0 &&
                    availableBatches.All(b => b != null && b.IsUntrackedProduct);

                availableBatches = availableBatches
                    .Where(x => x != null && x.Id > 0)
                    .GroupBy(x => x.Id)
                    .Select(x => x.First())
                    .ToList();

                // خصم الكميات المخصصة لنفس التشغيلة في الصفوف الأخرى.
                // يتم استثناء الصف الحالي حتى لا تخصم كميته مرتين
                // عند إعادة فتح نافذة اختيار التشغيلة.
                foreach (ProductBatch batch in availableBatches)
                {
                    double allocatedByOtherRows = invoiceItems
                        .Where(x =>
                            x != null &&
                            !ReferenceEquals(x, item) &&
                            x.ProductId == item.ProductId &&
                            x.BatchAllocations != null)
                        .SelectMany(x => x.BatchAllocations)
                        .Where(allocation =>
                            allocation != null &&
                            allocation.BatchId == batch.Id &&
                            IsFinite(allocation.AllocatedQuantity) &&
                            allocation.AllocatedQuantity > 0)
                        .Sum(allocation =>
                            allocation.AllocatedQuantity);

                    double originalBatchQuantity =
                        IsFinite(batch.Quantity)
                            ? batch.Quantity
                            : 0;

                    batch.Quantity = Math.Max(
                        0,
                        originalBatchQuantity - allocatedByOtherRows);
                }

                // استبعاد التشغيلات التي لم يعد لها رصيد متاح
                // بعد احتساب الصفوف الأخرى.
                availableBatches = availableBatches
                    .Where(x =>
                        IsFinite(x.Quantity) &&
                        x.Quantity > BatchQuantityEpsilon)
                    .ToList();

                // لا نفتح نافذة اختيار فارغة.
                // يظل الصف موجودًا، لكن لن يسمح بالحفظ قبل تخصيص تشغيلة.
                if (availableBatches.Count == 0)
                {
                    UpdateBatchAllocationSummary(item);
                    UpdateGrandTotal();

                    MessageBox.Show(
                        "لا توجد تشغيلات متاحة لهذا الصنف بالكمية المطلوبة حاليًا.\n\n" +
                        "تمت إضافة الصنف إلى الفاتورة، لكن لا يمكن حفظ الفاتورة " +
                        "قبل تخصيص تشغيلة يتوفر بها رصيد كافٍ.",
                        "لا توجد تشغيلات متاحة",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return;
                }

                BatchSelectionWindow window =
                    new BatchSelectionWindow(
                        item,
                        availableBatches);

                window.Owner = this;

                bool? result = window.ShowDialog();

                // معالجة الإلغاء أولًا قبل قراءة ConfirmedAllocations.
                if (result != true)
                {
                    // إذا كان الصنف جديدًا، نحذفه عند إلغاء اختيار التشغيلة.
                    if (removeItemOnCancel)
                    {
                        item.PropertyChanged -= InvoiceItem_PropertyChanged;

                        invoiceItems.Remove(item);

                        RefreshInvoice();

                        return;
                    }

                    // إذا كان الصنف موجودًا بالفعل، نحتفظ به
                    // وبأي تخصيص سابق دون تغييره.
                    UpdateBatchAllocationSummary(item);
                    UpdateGrandTotal();

                    return;
                }

                // التأكيد دون بيانات تخصيص حالة غير صحيحة.
                if (window.ConfirmedAllocations == null)
                {
                    MessageBox.Show(
                        "لم يتم استلام بيانات التشغيلة المختارة.\n\n" +
                        "أعد فتح نافذة اختيار التشغيلة وحاول مرة أخرى.",
                        "بيانات تخصيص غير صحيحة",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    UpdateBatchAllocationSummary(item);
                    UpdateGrandTotal();

                    return;
                }

                List<SaleInvoiceBatchAllocation> confirmedAllocations =
                    window.ConfirmedAllocations.Where(a => a != null && a.BatchId > 0 &&
                        IsFinite(a.AllocatedQuantity) && a.AllocatedQuantity > 0).ToList();
                double confirmedTotal = confirmedAllocations.Sum(a => a.AllocatedQuantity);
                bool samePrice = confirmedAllocations.Count > 0 &&
                    confirmedAllocations.All(a =>
                        a.SalePrice.HasValue == confirmedAllocations[0].SalePrice.HasValue &&
                        (!a.SalePrice.HasValue ||
                         Math.Abs(a.SalePrice.Value - confirmedAllocations[0].SalePrice.Value) <= BatchQuantityEpsilon));

                bool uniqueBatches = confirmedAllocations.Select(a => a.BatchId)
                    .Distinct().Count() == confirmedAllocations.Count;

                bool sameExpiryDate = item.IsUntrackedProduct ||
                    confirmedAllocations.Select(a => NormalizeAllocationExpiryDate(a.ExpiryDate))
                        .Distinct(StringComparer.Ordinal).Count() == 1;

                if (confirmedAllocations.Count == 0 ||
                    !uniqueBatches ||
                    Math.Abs(confirmedTotal - item.PackageQuantity) > BatchQuantityEpsilon ||
                    !sameExpiryDate ||
                    !samePrice ||
                    (item.IsUntrackedProduct && confirmedAllocations.Any(a => !a.SalePrice.HasValue)))
                {
                    MessageBox.Show("بيانات التشغيلات لا تطابق كمية الصف أو سعر المجموعة.",
                        "بيانات تخصيص غير صحيحة", MessageBoxButton.OK, MessageBoxImage.Warning);
                    UpdateBatchAllocationSummary(item);
                    UpdateGrandTotal();
                    return;
                }

                if (item.BatchAllocations == null)
                    item.BatchAllocations = new ObservableCollection<SaleInvoiceBatchAllocation>();
                item.BatchAllocations.Clear();
                foreach (var a in confirmedAllocations)
                    item.BatchAllocations.Add(new SaleInvoiceBatchAllocation
                    {
                        BatchId = a.BatchId,
                        BatchNumber = a.BatchNumber,
                        ExpiryDate = a.ExpiryDate,
                        SalePrice = a.SalePrice,
                        AvailableQuantity = a.AvailableQuantity,
                        AllocatedQuantity = a.AllocatedQuantity
                    });

                double fallbackPackageSalePrice = item.UnitPrice *
                    (item.IsSmallUnit ? Math.Max(1, item.UnitsPerPackage) : 1);
                SalesProductSearchResult currentProductResult = allSearchResults == null ? null :
                    allSearchResults.FirstOrDefault(r => r != null && r.Product != null &&
                        r.Product.Id == item.ProductId);
                if (currentProductResult != null)
                    fallbackPackageSalePrice = currentProductResult.Product.SalePrice;
                double selectedBatchUnitPrice = confirmedAllocations[0].SalePrice ?? fallbackPackageSalePrice;
                if (item.IsSmallUnit)
                    selectedBatchUnitPrice /= Math.Max(1, item.UnitsPerPackage);
                item.UnitPrice = selectedBatchUnitPrice;
                item.Total = RoundMoney(item.Quantity * item.UnitPrice);

                UpdateBatchAllocationSummary(item);
                UpdateGrandTotal();
            }
            catch (UnauthorizedAccessException ex)
            {
                MessageBox.Show(
                    ex.Message,
                    "الصلاحيات",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show(
                    "فتح نافذة اختيار التشغيلات",
                    ex);
            }
        }

        private void InvoiceDataGrid_PreviewKeyDown(
            object sender,
            KeyEventArgs e)
        {
            if (e.Key != Key.Q ||
                Keyboard.Modifiers != ModifierKeys.None)
                return;

            SaleInvoiceItem item = GetSelectedInvoiceItem();

            if (item == null)
                return;

            e.Handled = true;
            PromptForSmallUnitQuantity(item);
        }

        private void PromptForSmallUnitQuantity(SaleInvoiceItem item)
        {
            if (item == null)
                return;

            if (string.IsNullOrWhiteSpace(item.SmallUnitName) ||
                item.UnitsPerPackage <= 1)
            {
                MessageBox.Show(
                    "هذا الصنف لا يحتوي على وحدات صغيرة قابلة للبيع.",
                    "بيع بالوحدة الصغيرة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var quantityTextBox = new TextBox
            {
                Text = item.IsSmallUnit
                    ? item.Quantity.ToString("0", CultureInfo.CurrentCulture)
                    : "1",
                MinWidth = 150,
                FontSize = 16,
                Margin = new Thickness(0, 8, 0, 12),
                HorizontalContentAlignment = HorizontalAlignment.Center
            };

            var confirmButton = new Button
            {
                Content = "تأكيد",
                Width = 90,
                MinHeight = 32,
                IsDefault = true,
                Margin = new Thickness(5, 0, 0, 0)
            };

            var cancelButton = new Button
            {
                Content = "إلغاء",
                Width = 90,
                MinHeight = 32,
                IsCancel = true,
                Margin = new Thickness(5, 0, 0, 0)
            };

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            buttons.Children.Add(confirmButton);
            buttons.Children.Add(cancelButton);

            var layout = new StackPanel
            {
                Margin = new Thickness(18),
                FlowDirection = FlowDirection.RightToLeft
            };
            layout.Children.Add(new TextBlock
            {
                Text = "أدخل عدد الوحدات الصغيرة (" + item.SmallUnitName + ") للصنف:",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13
            });
            layout.Children.Add(quantityTextBox);
            layout.Children.Add(buttons);

            var dialog = new Window
            {
                Title = "بيع بالوحدة الصغيرة - " + item.ItemName,
                Content = layout,
                Width = 370,
                Height = 175,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ShowInTaskbar = false,
                FlowDirection = FlowDirection.RightToLeft
            };

            confirmButton.Click += (s, e) => dialog.DialogResult = true;

            dialog.Loaded += (s, e) =>
            {
                quantityTextBox.Focus();
                quantityTextBox.SelectAll();
            };

            if (dialog.ShowDialog() != true)
                return;

            double smallUnitQuantity;

            if (!TryParseQuantity(quantityTextBox.Text, out smallUnitQuantity) ||
                !IsFinite(smallUnitQuantity) ||
                smallUnitQuantity <= 0 ||
                !IsWholeQuantity(smallUnitQuantity))
            {
                MessageBox.Show(
                    "أدخل عددًا صحيحًا من الوحدات الصغيرة أكبر من صفر.",
                    "كمية غير صحيحة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            ApplySmallUnitQuantity(item, smallUnitQuantity);
        }

        private void ApplySmallUnitQuantity(
            SaleInvoiceItem item,
            double smallUnitQuantity)
        {
            if (item == null ||
                !invoiceItems.Contains(item) ||
                !IsFinite(smallUnitQuantity) ||
                smallUnitQuantity <= 0 ||
                !IsWholeQuantity(smallUnitQuantity))
                return;

            int unitsPerPackage = item.UnitsPerPackage;

            if (unitsPerPackage <= 1 ||
                string.IsNullOrWhiteSpace(item.SmallUnitName))
                return;

            double newPackageQuantity = Math.Round(
                smallUnitQuantity / unitsPerPackage, 8);

            SalesProductSearchResult searchResult =
                allSearchResults == null
                    ? null
                    : allSearchResults.FirstOrDefault(
                        p => p != null &&
                             p.Product != null &&
                             p.Product.Id == item.ProductId);

            if (searchResult == null || searchResult.Product == null)
            {
                MessageBox.Show(
                    "تعذر التحقق من رصيد الصنف الحالي.",
                    "بيع بالوحدة الصغيرة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            double otherRowsQuantity = invoiceItems
                .Where(x => x != null &&
                            x.ProductId == item.ProductId &&
                            !ReferenceEquals(x, item))
                .Sum(x => x.PackageQuantity);

            double availableProductQuantity =
                searchResult.Product.Quantity;

            if (newPackageQuantity + otherRowsQuantity >
                availableProductQuantity + BatchQuantityEpsilon)
            {
                MessageBox.Show(
                    "الكمية المطلوبة تتجاوز رصيد الصنف.\n" +
                    "المطلوب: " + newPackageQuantity.ToString("0.########") +
                    " من الوحدة الأساسية P\n" +
                    "الرصيد الحالي: " + availableProductQuantity.ToString("0.###"),
                    "رصيد غير كافٍ",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            List<SaleInvoiceBatchAllocation> currentAllocations =
                item.BatchAllocations == null
                    ? new List<SaleInvoiceBatchAllocation>()
                    : item.BatchAllocations
                        .Where(a => a != null &&
                                    a.AllocatedQuantity > BatchQuantityEpsilon)
                        .ToList();

            if (currentAllocations.Count == 0)
            {
                MessageBox.Show(
                    "يجب تحديد التشغيلة أو مجموعة السعر للصنف أولًا.",
                    "تخصيص المخزون",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            List<ProductBatch> currentBatches =
                productService.GetAvailableBatches(
                    currentUserId,
                    item.ProductId);

            if (currentBatches == null)
                currentBatches = new List<ProductBatch>();

            var updatedAllocations =
                new List<SaleInvoiceBatchAllocation>();

            double packageSalePrice = searchResult.Product.SalePrice;

            if (!item.IsUntrackedProduct)
            {
                string selectedExpiry = currentAllocations[0].ExpiryDate;

                if (currentAllocations.Select(allocation =>
                    NormalizeAllocationExpiryDate(allocation.ExpiryDate))
                    .Distinct(StringComparer.Ordinal).Count() != 1)
                {
                    MessageBox.Show(
                        "تخصيصات الصنف لا تنتمي إلى تاريخ صلاحية واحد. أعد اختيار تاريخ الصلاحية.",
                        "تخصيص التشغيلات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                string allocationError;
                if (!TryBuildTrackedExpiryAllocations(
                    item, currentBatches, selectedExpiry, newPackageQuantity,
                    out updatedAllocations, out allocationError))
                {
                    MessageBox.Show(allocationError, "تحديث توزيع التشغيلات",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                SaleInvoiceBatchAllocation firstAllocation = updatedAllocations[0];
                packageSalePrice = firstAllocation.SalePrice.HasValue
                    ? firstAllocation.SalePrice.Value
                    : (currentAllocations[0].SalePrice.HasValue
                        ? currentAllocations[0].SalePrice.Value
                        : searchResult.Product.SalePrice);
            }
            else
            {
                double? selectedPrice = currentAllocations[0].SalePrice;

                if (!selectedPrice.HasValue)
                {
                    MessageBox.Show(
                        "تعذر تحديد سعر مجموعة التشغيلات المختارة.",
                        "تخصيص المخزون",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                packageSalePrice = selectedPrice.Value;

                var availableBatches = currentBatches
                    .Where(b => b != null &&
                                b.Id > 0 &&
                                b.IsUntrackedProduct &&
                                string.IsNullOrWhiteSpace(b.BatchNumber) &&
                                string.IsNullOrWhiteSpace(b.ExpiryDate) &&
                                b.SalePrice.HasValue &&
                                Math.Abs(b.SalePrice.Value - packageSalePrice) <= 0.000001)
                    .OrderBy(b => b.Id)
                    .Select(b => new
                    {
                        Batch = b,
                        Available = Math.Max(
                            0,
                            b.Quantity - invoiceItems
                                .Where(row => row != null &&
                                              !ReferenceEquals(row, item) &&
                                              row.ProductId == item.ProductId &&
                                              row.BatchAllocations != null)
                                .SelectMany(row => row.BatchAllocations)
                                .Where(a => a != null &&
                                            a.BatchId == b.Id &&
                                            IsFinite(a.AllocatedQuantity) &&
                                            a.AllocatedQuantity > 0)
                                .Sum(a => a.AllocatedQuantity))
                    })
                    .Where(x => IsFinite(x.Available) &&
                                x.Available > BatchQuantityEpsilon)
                    .ToList();

                double totalAvailable = availableBatches.Sum(x => x.Available);

                if (newPackageQuantity >
                    totalAvailable + BatchQuantityEpsilon)
                {
                    MessageBox.Show(
                        "رصيد مجموعة السعر المختارة لا يكفي.\n" +
                        "المتاح: " + totalAvailable.ToString("0.###") +
                        " من الوحدة الأساسية P",
                        "رصيد غير كافٍ",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                double remaining = newPackageQuantity;

                foreach (var entry in availableBatches)
                {
                    double take = Math.Min(entry.Available, remaining);

                    if (take > BatchQuantityEpsilon)
                    {
                        updatedAllocations.Add(new SaleInvoiceBatchAllocation
                        {
                            BatchId = entry.Batch.Id,
                            BatchNumber = entry.Batch.BatchNumber,
                            ExpiryDate = entry.Batch.ExpiryDate,
                            SalePrice = entry.Batch.SalePrice,
                            AvailableQuantity = entry.Available,
                            AllocatedQuantity = take
                        });
                    }

                    remaining = Math.Max(0, remaining - take);

                    if (remaining <= BatchQuantityEpsilon)
                        break;
                }
            }

            double smallUnitPrice = packageSalePrice / unitsPerPackage;

            if (!IsFinite(smallUnitPrice) || smallUnitPrice < 0)
            {
                MessageBox.Show(
                    "سعر الوحدة الصغيرة غير صحيح.",
                    "السعر",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            // تغيير اسم الوحدة قد يطلق معالج تغيير الوحدة القديم؛
            // لذلك نضبط بعدها كل القيم النهائية صراحةً.
            item.UnitName = item.SmallUnitName;
            item.IsSmallUnit = true;
            item.Quantity = smallUnitQuantity;
            item.UnitPrice = smallUnitPrice;
            item.PackageQuantity = newPackageQuantity;
            item.Total = RoundMoney(smallUnitQuantity * smallUnitPrice);

            item.BatchAllocations.Clear();

            foreach (SaleInvoiceBatchAllocation allocation in updatedAllocations)
                item.BatchAllocations.Add(allocation);

            RefreshInvoice(item);
        }

        private void InvoiceDataGrid_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            if (isUpdatingInvoice)
                return;

            UpdateBatchAllocationSummary(GetSelectedInvoiceItem());
        }

        private static bool TryGetBatchExpiryDate(
            string expiryDate,
            out DateTime parsedDate)
        {
            parsedDate = DateTime.MinValue;

            if (string.IsNullOrWhiteSpace(expiryDate))
                return false;

            return DateTime.TryParseExact(
                expiryDate.Trim(),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out parsedDate);
        }


        private static bool IsBatchExpiredOrInvalid(string expiryDate)
        {
            // السماح ببيع التشغيلات التي ليس لها تاريخ صلاحية.
            if (string.IsNullOrWhiteSpace(expiryDate))
                return false;

            DateTime parsedDate;

            // رفض التاريخ المكتوب بصيغة غير صحيحة.
            if (!TryGetBatchExpiryDate(expiryDate, out parsedDate))
                return true;

            // السماح بالبيع في يوم انتهاء الصلاحية نفسه.
            return parsedDate.Date < DateTime.Today;
        }


        private bool AreBatchAllocationsValid(
            SaleInvoiceItem item,
            out double allocatedTotal,
            out string errorMessage)
        {
            allocatedTotal = 0;
            errorMessage = string.Empty;
            if (item == null || !IsFinite(item.PackageQuantity) || item.PackageQuantity <= 0)
            {
                errorMessage = "بيانات الصنف أو الكمية غير صحيحة.";
                return false;
            }
            if (item.BatchAllocations == null || item.BatchAllocations.Count == 0)
            {
                errorMessage = "لم يتم اختيار مجموعة سعر أو تشغيلة للصنف: " + item.ItemName;
                return false;
            }
            var ids = new HashSet<int>();
            string commonExpiryDate = null;
            bool priceInitialized = false;
            bool? commonPriceHasValue = null;
            double commonPrice = 0;

            foreach (SaleInvoiceBatchAllocation a in item.BatchAllocations)
            {
                if (a == null || a.BatchId <= 0 || !IsFinite(a.AllocatedQuantity) ||
                    a.AllocatedQuantity <= 0 || !IsFinite(a.AvailableQuantity) ||
                    a.AvailableQuantity < 0 || a.AllocatedQuantity > a.AvailableQuantity + BatchQuantityEpsilon ||
                    !ids.Add(a.BatchId))
                {
                    errorMessage = "بيانات إحدى التشغيلات أو كمية الصرف غير صحيحة للصنف: " + item.ItemName;
                    return false;
                }
                if (!item.IsUntrackedProduct)
                {
                    if (IsBatchExpiredOrInvalid(a.ExpiryDate))
                    {
                        errorMessage = "لا يمكن البيع من تشغيلة منتهية الصلاحية أو تاريخها غير صحيح: " + a.BatchNumber;
                        return false;
                    }

                    string allocationExpiry = NormalizeAllocationExpiryDate(a.ExpiryDate);
                    if (commonExpiryDate == null)
                        commonExpiryDate = allocationExpiry;
                    else if (!string.Equals(commonExpiryDate, allocationExpiry, StringComparison.Ordinal))
                    {
                        errorMessage = "يجب أن تكون جميع التشغيلات المخصصة للصف من تاريخ الصلاحية نفسه.";
                        return false;
                    }
                }

                if (!priceInitialized)
                {
                    priceInitialized = true;
                    commonPriceHasValue = a.SalePrice.HasValue;
                    if (a.SalePrice.HasValue)
                        commonPrice = a.SalePrice.Value;
                }
                else if (commonPriceHasValue != a.SalePrice.HasValue ||
                         (a.SalePrice.HasValue &&
                          Math.Abs(commonPrice - a.SalePrice.Value) > BatchQuantityEpsilon))
                {
                    errorMessage = "لا يمكن جمع تشغيلات مختلفة السعر في صف بيع واحد.";
                    return false;
                }

                if (item.IsUntrackedProduct && !a.SalePrice.HasValue)
                {
                    errorMessage = "سعر البيع غير محدد لإحدى تشغيلات الصنف: " + item.ItemName;
                    return false;
                }
                allocatedTotal = Math.Round(allocatedTotal + a.AllocatedQuantity, 8);
            }
            if (Math.Abs(allocatedTotal - item.PackageQuantity) > BatchQuantityEpsilon)
            {
                errorMessage = "إجمالي الكمية الموزعة لا يساوي كمية الصف للصنف: " + item.ItemName;
                return false;
            }
            return true;
        }

        private void UpdateBatchAllocationSummary(SaleInvoiceItem item)
        {
            if (item == null)
            {
                BatchRequiredText.Text = "0"; BatchAllocatedText.Text = "0"; BatchRemainingText.Text = "0";
                BatchAllocationStatusText.Text = "اختر صنفًا من الفاتورة";
                BatchAllocationStatusText.Foreground = System.Windows.Media.Brushes.Gray;
                return;
            }
            double required = item.PackageQuantity, allocated = 0;
            bool valid = IsFinite(required) && required > 0, expired = false;
            bool has = item.BatchAllocations != null && item.BatchAllocations.Count > 0;
            var positive = has ? item.BatchAllocations.Where(a => a != null &&
                IsFinite(a.AllocatedQuantity) && a.AllocatedQuantity > 0).ToList()
                : new List<SaleInvoiceBatchAllocation>();
            var ids = new HashSet<int>();
            double? commonPrice = null;
            foreach (var a in positive)
            {
                allocated += a.AllocatedQuantity;
                if (a.BatchId <= 0 || !ids.Add(a.BatchId) || !IsFinite(a.AvailableQuantity) ||
                    a.AvailableQuantity < a.AllocatedQuantity - BatchQuantityEpsilon) valid = false;
                if (!item.IsUntrackedProduct && IsBatchExpiredOrInvalid(a.ExpiryDate))
                {
                    expired = true; valid = false;
                }
                if (item.IsUntrackedProduct)
                {
                    if (!a.SalePrice.HasValue) valid = false;
                    else if (!commonPrice.HasValue) commonPrice = a.SalePrice.Value;
                    else if (Math.Abs(commonPrice.Value - a.SalePrice.Value) > 0.000001) valid = false;
                }
            }
            if (positive.Count == 0 || Math.Abs(allocated - required) > BatchQuantityEpsilon) valid = false;
            if (!item.IsUntrackedProduct && positive.Count > 1 &&
                positive.Select(a => NormalizeAllocationExpiryDate(a.ExpiryDate))
                    .Distinct(StringComparer.Ordinal).Count() != 1)
                valid = false;

            BatchRequiredText.Text = IsFinite(required) ? required.ToString("0.###") : "—";
            BatchAllocatedText.Text = IsFinite(allocated) ? allocated.ToString("0.###") : "—";
            BatchRemainingText.Text = IsFinite(required) && IsFinite(allocated) ? (required - allocated).ToString("0.###") : "—";
            if (expired)
            {
                BatchAllocationStatusText.Text = "التشغيلة منتهية الصلاحية أو تاريخها غير صحيح";
                BatchAllocationStatusText.Foreground = System.Windows.Media.Brushes.DarkRed;
            }
            else if (!has)
            {
                BatchAllocationStatusText.Text = "لم يتم اختيار مجموعة سعر أو تشغيلة";
                BatchAllocationStatusText.Foreground = System.Windows.Media.Brushes.DarkOrange;
            }
            else if (!valid)
            {
                BatchAllocationStatusText.Text = "بيانات التخصيص أو الكمية غير متطابقة";
                BatchAllocationStatusText.Foreground = System.Windows.Media.Brushes.DarkRed;
            }
            else
            {
                BatchAllocationStatusText.Text = item.IsUntrackedProduct
                    ? "مجموعة السعر موزعة على " + positive.Count + " تشغيلة"
                    : "تاريخ الصلاحية محدد وموزع على " + positive.Count + " تشغيلة";
                BatchAllocationStatusText.Foreground = System.Windows.Media.Brushes.ForestGreen;
            }
        }

        private bool ValidateBatchAllocationsBeforeSave(
            out string errorMessage)
        {
            errorMessage = string.Empty;

            foreach (SaleInvoiceItem item in invoiceItems)
            {
                double allocatedTotal;
                string itemError;

                if (!AreBatchAllocationsValid(
                    item,
                    out allocatedTotal,
                    out itemError))
                {
                    errorMessage = itemError;
                    return false;
                }
            }

            return true;
        }

        #endregion

        #region Save Invoice

        private void SaveInvoiceButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            // نحافظ على سلوك زر الحفظ الحالي: حفظ ثم فتح تفاصيل الفاتورة.
            SaveInvoice(true, true);
        }

        private void SalesWindow_PreviewKeyDown(
            object sender,
            KeyEventArgs e)
        {
            if (e.Key != Key.S)
                return;

            ModifierKeys modifiers = Keyboard.Modifiers;

            if (modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                SaveInvoice(false, false);
            }
            else if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                e.Handled = true;
                SaveInvoice(true, true);
            }
        }

        private void SaveInvoice(
            bool printReceipt,
            bool showInvoiceDetails)
        {
            if (isSaving)
                return;

            isSaving = true;
            SaveInvoiceButton.IsEnabled = false;

            try
            {
                InvoiceDataGrid.CommitEdit(
                    DataGridEditingUnit.Cell, true);

                InvoiceDataGrid.CommitEdit(
                    DataGridEditingUnit.Row, true);

                if (invoiceItems.Count == 0)
                {
                    MessageBox.Show(
                        "لا يمكن حفظ فاتورة فارغة.",
                        "تنبيه",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return;
                }

                string batchAllocationError;

                if (!ValidateBatchAllocationsBeforeSave(
                    out batchAllocationError))
                {
                    MessageBox.Show(
                        batchAllocationError,
                        "مراجعة توزيع التشغيلات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return;
                }

                int? customerId;
                double discountValue;
                double paidAmount;
                string discountType;
                string paymentMethod;
                string paymentReference;

                double cashAmount;
                double cardAmount;
                double instaPayAmount;
                string cardReference;

                if (!ValidateAccountingBeforeSave(
                    out customerId,
                    out discountValue,
                    out paidAmount,
                    out discountType,
                    out paymentMethod,
                    out paymentReference,
                    out cashAmount,
                    out cardAmount,
                    out instaPayAmount,
                    out cardReference))
                {
                    return;
                }

                MessageBoxResult confirmation =
                    MessageBox.Show(
                        "هل تريد تأكيد حفظ الفاتورة وخصم الكميات من المخزون؟",
                        "تأكيد البيع",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);

                if (confirmation != MessageBoxResult.Yes)
                    return;

                bool invoiceSaved = false;
                string invoiceNumber = null;

                try
                {
                    if (IsSplitPaymentMethod(paymentMethod))
                    {
                        invoiceNumber =
                            salesService.SaveInvoice(
                                currentUserId,
                                invoiceItems.ToList(),
                                customerId,
                                discountType,
                                discountValue,
                                paidAmount,
                                paymentMethod,
                                paymentReference,
                                cardAmount,
                                cardReference,
                                cashAmount,
                                instaPayAmount,
                                DeliveryCheckBox.IsChecked == true,
                                ReadDeliveryFee(),
                                DeliveryPhoneTextBox.Text,
                                DeliveryAddressTextBox.Text);
                    }
                    else
                    {
                        invoiceNumber =
                            salesService.SaveInvoice(
                                currentUserId,
                                invoiceItems.ToList(),
                                customerId,
                                discountType,
                                discountValue,
                                paidAmount,
                                paymentMethod,
                                paymentReference,
                                -1,
                                "",
                                -1,
                                -1,
                                DeliveryCheckBox.IsChecked == true,
                                ReadDeliveryFee(),
                                DeliveryPhoneTextBox.Text,
                                DeliveryAddressTextBox.Text);
                    }

                    invoiceSaved = true;

                    ClearSavedInvoice();

                    // إعادة تحميل الأصناف بالخلفية دون تجميد الواجهة.
                    LoadProductsAsync();

                    MessageBox.Show(
                        "تم حفظ الفاتورة بنجاح.\n\n" +
                        "رقم الفاتورة: " + invoiceNumber,
                        "نجاح طلب التوصيل",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);

                    if (showInvoiceDetails)
                    {
                        SaleInvoiceDetailsWindow detailsWindow =
                            new SaleInvoiceDetailsWindow(
                                currentUserId,
                                invoiceNumber,
                                printReceipt);

                        detailsWindow.Owner = this;
                        detailsWindow.ShowDialog();
                    }
                }
                catch (UnauthorizedAccessException ex)
                {
                    if (invoiceSaved)
                    {
                        ShowPostSaveWarning(invoiceNumber, ex.Message);
                    }
                    else
                    {
                        MessageBox.Show(
                            ex.Message,
                            "الصلاحيات",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                }
                catch (InvalidOperationException ex)
                {
                    if (invoiceSaved)
                    {
                        ShowPostSaveWarning(invoiceNumber, ex.Message);
                    }
                    else if (ex.Message.StartsWith(
                        "تغير سعر الصنف ",
                        StringComparison.Ordinal))
                    {
                        RefreshInvoicePricesAfterConfirmation();
                    }
                    else
                    {
                        MessageBox.Show(
                            ex.Message,
                            "تعذر حفظ الفاتورة",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                }
                catch (Exception ex)
                {
                    if (invoiceSaved)
                    {
                        ShowPostSaveWarning(invoiceNumber, ex.Message);
                    }
                    else
                    {
                        Ocore.desktop.ErrorDialog.Show(
                            "حفظ فاتورة البيع",
                            ex);
                    }
                }
            }
            finally
            {
                isSaving = false;
                UpdateGrandTotal();
            }
        }

        private double ReadDeliveryFee()
        {
            double fee;
            if (DeliveryCheckBox.IsChecked != true) return 0;
            if (!TryParseMoney(DeliveryFeeTextBox.Text, out fee) || fee < 0)
                throw new InvalidOperationException("رسوم التوصيل غير صحيحة.");
            return fee;
        }

        private void ClearSavedInvoice()
        {
            foreach (SaleInvoiceItem item in invoiceItems)
            {
                item.PropertyChanged -= InvoiceItem_PropertyChanged;
            }

            invoiceItems.Clear();

            selectedSearchResult = null;
            selectedProduct = null;

            ResetSelectedProduct();

            ItemsDataGrid.SelectedItem = null;

            SaleUnitComboBox.SelectedIndex = 0;

            SearchTextBox.Clear();

            ResetAccountingInputs();

            RefreshInvoice();
        }

        private void ShowPostSaveWarning(
            string invoiceNumber,
            string errorMessage)
        {
            MessageBox.Show(
                "تم حفظ الفاتورة بنجاح، لكن حدثت مشكلة بعد الحفظ.\n\n" +
                "رقم الفاتورة: " + invoiceNumber + "\n\n" +
                errorMessage +
                "\n\nلا تحاول حفظ الفاتورة مرة أخرى.",
                "تم الحفظ",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        private void RefreshInvoicePricesAfterConfirmation()
        {
            MessageBoxResult result = MessageBox.Show(
                "تغير سعر صنف واحد أو أكثر بعد إضافته للفاتورة.\n\n" +
                "هل تريد تحديث أسعار جميع الأصناف الموجودة في الفاتورة " +
                "بالأسعار الحالية؟\n\n" +
                "لن يتم حفظ الفاتورة تلقائيًا.",
                "تحديث أسعار الفاتورة",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes)
                return;

            try
            {
                List<SalesProductSearchResult> refreshedResults =
                    searchService.GetSearchResults(currentUserId);

                var updatedPrices =
                    new Dictionary<int, double>();

                var updatedDiscountLimits =
                    new Dictionary<int, double>();

                foreach (SaleInvoiceItem item in invoiceItems)
                {
                    SalesProductSearchResult searchResult =
                        refreshedResults.FirstOrDefault(
                            p => p.Product != null &&
                                 p.Product.Id == item.ProductId);

                    if (searchResult == null ||
                        searchResult.Product.Quantity <= 0)
                    {
                        throw new InvalidOperationException(
                            "الصنف " + item.ItemName +
                            " لم يعد متاحًا للبيع أو أصبح رصيده صفرًا.");
                    }

                    Product product = searchResult.Product;

                    double totalPackageQuantity =
                        invoiceItems
                            .Where(x => x.ProductId == item.ProductId)
                            .Sum(x => x.PackageQuantity);

                    if (totalPackageQuantity >
                        product.Quantity + 0.000001)
                    {
                        throw new InvalidOperationException(
                            "الرصيد الحالي للصنف " + item.ItemName +
                            " لا يكفي الكمية الموجودة في الفاتورة.\n" +
                            "الرصيد المتاح: " +
                            product.Quantity.ToString("0.###") +
                            "\nالكمية المطلوبة: " +
                            totalPackageQuantity.ToString("0.###"));
                    }

                    if (product.UnitsPerPackage != item.UnitsPerPackage ||
                        !string.Equals(
                            product.UnitName,
                            item.PackageUnitName,
                            StringComparison.Ordinal) ||
                        !string.Equals(
                            product.SmallUnitName ?? "",
                            item.SmallUnitName ?? "",
                            StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException(
                            "تغيرت بيانات وحدات الصنف " +
                            item.ItemName +
                            ". يرجى إزالة الصنف وإضافته مرة أخرى.");
                    }

                    double newUnitPrice;

                    double packageSalePrice = product.SalePrice;
                    SaleInvoiceBatchAllocation selectedAllocation =
                        item.BatchAllocations == null ? null :
                        item.BatchAllocations.FirstOrDefault(allocation =>
                            allocation != null && allocation.AllocatedQuantity > BatchQuantityEpsilon);
                    if (selectedAllocation != null && selectedAllocation.SalePrice.HasValue)
                        packageSalePrice = selectedAllocation.SalePrice.Value;

                    if (string.Equals(item.UnitName, product.UnitName, StringComparison.Ordinal))
                    {
                        newUnitPrice = packageSalePrice;
                    }
                    else if (!string.IsNullOrWhiteSpace(product.SmallUnitName) &&
                             string.Equals(item.UnitName, product.SmallUnitName, StringComparison.Ordinal))
                    {
                        newUnitPrice = packageSalePrice / product.UnitsPerPackage;
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            "وحدة الصنف " + item.ItemName +
                            " لم تعد متاحة.");
                    }

                    if (!IsFinite(newUnitPrice) ||
                        newUnitPrice < 0)
                    {
                        throw new InvalidOperationException(
                            "السعر الحالي للصنف " +
                            item.ItemName + " غير صحيح.");
                    }

                    if (!IsFinite(product.MaxDiscountPercentage) ||
                        product.MaxDiscountPercentage < 0 ||
                        product.MaxDiscountPercentage > 100)
                    {
                        throw new InvalidOperationException(
                            "حد الخصم الحالي للصنف " +
                            item.ItemName + " غير صحيح.");
                    }

                    if (item.DiscountPercentage >
                        product.MaxDiscountPercentage + 0.000001)
                    {
                        throw new InvalidOperationException(
                            "تم تخفيض الحد الأقصى للخصم للصنف " +
                            item.ItemName + ".\n" +
                            "النسبة الحالية في الفاتورة: " +
                            item.DiscountPercentage.ToString("0.##") +
                            "%\nالحد الجديد: " +
                            product.MaxDiscountPercentage.ToString("0.##") +
                            "%\n\nراجع نسبة الخصم قبل متابعة البيع.");
                    }

                    updatedPrices[item.ProductId] = newUnitPrice;

                    updatedDiscountLimits[item.ProductId] =
                        product.MaxDiscountPercentage;
                }

                allSearchResults = refreshedResults;

                // إعادة بناء الفهرس لأن نتائج الأصناف تغيرت.
                BuildProductSearchIndex();

                foreach (SaleInvoiceItem item in invoiceItems)
                {
                    item.UnitPrice = updatedPrices[item.ProductId];

                    item.MaxDiscountPercentage =
                        updatedDiscountLimits[item.ProductId];

                    item.Total = RoundMoney(
                        item.Quantity * item.UnitPrice);
                }

                ApplySearchFilter();
                RefreshInvoice();

                MessageBox.Show(
                    "تم تحديث أسعار الأصناف وحدود الخصم في الفاتورة.\n\n" +
                    "راجع الإجمالي الجديد واضغط حفظ مرة أخرى عند التأكد.",
                    "تم تحديث الأسعار",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show(
                    "تحديث أسعار الفاتورة. لم يتم حفظ الفاتورة.",
                    ex);
            }
        }

        #endregion

        #region New Invoice

        private void NewInvoiceButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (invoiceItems.Count > 0)
            {
                MessageBoxResult result =
                    MessageBox.Show(
                        "هل تريد بدء فاتورة جديدة؟ سيتم حذف الأصناف الحالية من الفاتورة.",
                        "فاتورة جديدة",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);

                if (result != MessageBoxResult.Yes)
                    return;
            }

            foreach (SaleInvoiceItem item in invoiceItems)
            {
                item.PropertyChanged -= InvoiceItem_PropertyChanged;
            }

            invoiceItems.Clear();

            selectedSearchResult = null;
            selectedProduct = null;

            ItemsDataGrid.SelectedItem = null;

            ResetSelectedProduct();

            SearchTextBox.Clear();

            SaleUnitComboBox.SelectedIndex = 0;

            ResetAccountingInputs();

            RefreshInvoice();
        }

        private void CloseWindowButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (searchDebounceTimer != null)
                searchDebounceTimer.Stop();

            Close();
        }

        #endregion

        #region Invoice Display

        private void RefreshInvoice(
            SaleInvoiceItem itemToSelect = null)
        {
            isUpdatingInvoice = true;

            try
            {
                if (itemToSelect == null)
                    itemToSelect = GetSelectedInvoiceItem();

                // لا نعيد إنشاء مصدر بيانات جديد.
                // InvoiceDataGrid مرتبط بالفعل بـ invoiceItems.
                if (itemToSelect != null &&
                    invoiceItems.Contains(itemToSelect))
                {
                    InvoiceDataGrid.SelectedItem = itemToSelect;
                }
                else
                {
                    InvoiceDataGrid.SelectedItem = null;
                }

                UpdateGrandTotal();
            }
            finally
            {
                isUpdatingInvoice = false;
            }

            UpdateBatchAllocationSummary(GetSelectedInvoiceItem());
        }

        #endregion
    }

}
