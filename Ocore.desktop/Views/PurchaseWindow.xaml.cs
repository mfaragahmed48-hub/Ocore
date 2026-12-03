using Ocore.desktop.Models;
using Ocore.desktop.Services;
using ClosedXML.Excel;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ocore.desktop.Views
{
    public partial class PurchaseWindow : Window
    {
        private readonly int currentUserId;
        private readonly bool bulkEntryMode;
        private string lastBulkPasteShortcutText;
        private DateTime lastBulkPasteShortcutUtc = DateTime.MinValue;
        private PurchaseInvoiceItem bulkInsertAnchorItem;

        private readonly SupplierService supplierService;
        private readonly ProductService productService;
        private readonly PurchaseService purchaseService;

        private readonly ObservableCollection<PurchaseInvoiceItem> invoiceItems;

        private List<Product> allProducts;
        private ICollectionView productsView;
        private TextBox productEditableTextBox;

        private readonly Dictionary<ComboBox, DispatcherTimer>
            invoiceProductSearchTimers =
                new Dictionary<ComboBox, DispatcherTimer>();
        private readonly HashSet<ComboBox>
    invoiceProductExplicitSelection =
        new HashSet<ComboBox>();
        private string pendingInternationalBarcode;
        private int? scannedProductId;
        private readonly Dictionary<PurchaseInvoiceItem, string>
            pendingInvoiceBarcodeLinks =
                new Dictionary<PurchaseInvoiceItem, string>();
        private readonly Dictionary<PurchaseInvoiceItem, double>
            packagePrices = new Dictionary<PurchaseInvoiceItem, double>();

        private ScaleTransform zoomTransform;

        private const double MinimumZoom = 0.75;
        private const double MaximumZoom = 1.50;
        private const double ZoomStep = 0.10;

        public PurchaseWindow(int userId)
            : this(userId, false)
        {
        }

        public PurchaseWindow(int userId, bool openInBulkMode)
        {
            InitializeComponent();

            currentUserId = userId;
            bulkEntryMode = openInBulkMode;

            if (bulkEntryMode)
            {
                Title = "O CORE - فاتورة شراء جماعية";
                BulkPurchaseOpenButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                BulkPurchaseOpenButton.Visibility = Visibility.Visible;
            }

            InitializeZoom();

            supplierService = new SupplierService();
            productService = new ProductService();
            purchaseService = new PurchaseService();

            invoiceItems = new ObservableCollection<PurchaseInvoiceItem>();
            if (bulkEntryMode)
            {
                invoiceItems.Add(new PurchaseInvoiceItem
                {
                    Quantity = 1,
                    FreeQuantity = 0,
                    DiscountPercent = 0,
                    TaxPercent = 0,
                    IsTaxDeductible = false,
                    BarcodeInput = "",
                    BatchNumber = "",
                    Notes = ""
                });
            }
            allProducts = new List<Product>();

            InvoiceDatePicker.SelectedDate = DateTime.Today;

            InvoiceItemsGrid.ItemsSource = invoiceItems;

            ProductComboBox.SelectionChanged +=
                ProductComboBox_SelectionChanged;

            ProductComboBox.Loaded +=
                ProductComboBox_Loaded;

            PurchaseUnitComboBox.SelectionChanged +=
                PurchaseUnitComboBox_SelectionChanged;

            InvoiceItemsGrid.CellEditEnding +=
                InvoiceItemsGrid_CellEditEnding;

            if (bulkEntryMode)
            {
                BulkPasteButton.Visibility = Visibility.Visible;
                BulkInsertRowButton.Visibility = Visibility.Visible;
                BulkImportExcelButton.Visibility = Visibility.Visible;
                BulkExportExcelButton.Visibility = Visibility.Visible;
                BulkCopyHintTextBlock.Visibility = Visibility.Visible;
                BulkHelpTextBlock.Visibility = Visibility.Visible;
                InvoiceItemsGrid.SelectionUnit = DataGridSelectionUnit.CellOrRowHeader;

                BulkPasteButton.Click += BulkPasteButton_Click;
                BulkInsertRowButton.Click += BulkInsertRowButton_Click;
                BulkInsertRowButton.PreviewMouseLeftButtonDown += BulkInsertRowButton_PreviewMouseLeftButtonDown;
                BulkImportExcelButton.Click += ImportBulkExcelButton_Click;
                BulkExportExcelButton.Click += BulkExportExcelButton_Click;
                InvoiceItemsGrid.PreviewKeyDown += InvoiceItemsGrid_BulkPreviewKeyDown;
                InvoiceItemsGrid.ClipboardCopyMode = DataGridClipboardCopyMode.ExcludeHeader;
            }

            LoadSuppliers();
            LoadProducts();
            UpdateTotal();
            UpdatePaymentControls();
        }

        private void InitializeZoom()
        {
            zoomTransform = new ScaleTransform(1.0, 1.0);
            InvoiceItemsGrid.LayoutTransform = zoomTransform;
            PreviewMouseWheel += PurchaseWindow_PreviewMouseWheel;
        }

        private void PurchaseWindow_PreviewMouseWheel(
            object sender,
            System.Windows.Input.MouseWheelEventArgs e)
        {
            if ((System.Windows.Input.Keyboard.Modifiers &
                 System.Windows.Input.ModifierKeys.Control) !=
                System.Windows.Input.ModifierKeys.Control)
                return;

            if (zoomTransform == null)
                return;

            double newZoom = zoomTransform.ScaleX;

            if (e.Delta > 0)
                newZoom += ZoomStep;
            else if (e.Delta < 0)
                newZoom -= ZoomStep;

            newZoom = Math.Max(
                MinimumZoom,
                Math.Min(MaximumZoom, newZoom));

            zoomTransform.ScaleX = newZoom;
            zoomTransform.ScaleY = newZoom;

            e.Handled = true;
        }

        private void LoadSuppliers()
        {
            try
            {
                SupplierComboBox.ItemsSource =
                    supplierService.GetSuppliers(currentUserId);

                if (SupplierComboBox.Items.Count > 0)
                    SupplierComboBox.SelectedIndex = 0;
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("تحميل الموردين", ex);
            }
        }

        private void LoadProducts()
        {
            try
            {
                allProducts =
                    productService.GetActiveProducts(currentUserId);

                productsView =
                    CollectionViewSource.GetDefaultView(allProducts);

                productsView.Filter = FilterProducts;

                ProductComboBox.ItemsSource = productsView;
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("تحميل أصناف فاتورة الشراء", ex);
            }
        }

        private bool FilterProducts(object item)
        {
            var product = item as Product;

            if (product == null)
                return false;

            string searchText =
                (ProductComboBox.Text ?? "").Trim();

            if (string.IsNullOrWhiteSpace(searchText))
                return true;

            bool nameMatches =
                !string.IsNullOrWhiteSpace(product.Name) &&
                product.Name.IndexOf(
                    searchText,
                    StringComparison.CurrentCultureIgnoreCase) >= 0;

            bool codeMatches =
                !string.IsNullOrWhiteSpace(product.ProductCode) &&
                product.ProductCode.IndexOf(
                    searchText,
                    StringComparison.CurrentCultureIgnoreCase) >= 0;

            return nameMatches || codeMatches;
        }

        private void ProductComboBox_Loaded(
            object sender,
            RoutedEventArgs e)
        {
            ProductComboBox.ApplyTemplate();

            productEditableTextBox =
                ProductComboBox.Template.FindName(
                    "PART_EditableTextBox",
                    ProductComboBox) as TextBox;

            if (productEditableTextBox != null)
            {
                productEditableTextBox.TextChanged -=
                    ProductSearchTextBox_TextChanged;

                productEditableTextBox.TextChanged +=
                    ProductSearchTextBox_TextChanged;
            }
        }

        private void ProductSearchTextBox_TextChanged(
            object sender,
            TextChangedEventArgs e)
        {
            if (productsView == null)
                return;

            productsView.Refresh();

            if (ProductComboBox.Items.Count > 0)
                ProductComboBox.IsDropDownOpen = true;
        }

        private void BarcodeScanTextBox_KeyDown(
            object sender,
            System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                e.Handled = true;
                ProcessScannedBarcode();
            }
        }

        private void ReadBarcodeButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            ProcessScannedBarcode();
        }

        private void ProcessScannedBarcode()
        {
            string scannedValue =
                (BarcodeScanTextBox.Text ?? "").Trim();

            if (string.IsNullOrWhiteSpace(scannedValue))
            {
                BarcodeStatusTextBlock.Text =
                    "امسح الباركود أولاً.";

                BarcodeScanTextBox.Focus();
                return;
            }

            pendingInternationalBarcode = null;
            scannedProductId = null;
            LinkPendingBarcodeButton.IsEnabled = false;

            try
            {
                GS1BarcodeData barcodeData =
                    GS1BarcodeService.Parse(scannedValue);

                int? productId =
                    productService.FindProductIdByBarcode(
                        barcodeData.GTIN);

                if (productId.HasValue)
                {
                    Product product = allProducts.Find(
                        p => p.Id == productId.Value);

                    if (product == null)
                    {
                        LoadProducts();

                        product = allProducts.Find(
                            p => p.Id == productId.Value);
                    }

                    if (product == null)
                    {
                        throw new InvalidOperationException(
                            "تم العثور على الباركود، لكن تعذر تحميل بيانات الصنف.");
                    }

                    scannedProductId = product.Id;

                    ProductComboBox.SelectedItem = product;
                    ProductComboBox.Text = product.Name;

                    if (!string.IsNullOrWhiteSpace(
                        barcodeData.BatchNumber))
                    {
                        BatchNumberTextBox.Text =
                            barcodeData.BatchNumber;
                    }

                    if (barcodeData.ExpiryDate.HasValue)
                    {
                        ExpiryDatePicker.SelectedDate =
                            barcodeData.ExpiryDate.Value.Date;
                    }

                    BarcodeStatusTextBlock.Text =
                        "تم التعرف على الصنف: " +
                        product.Name +
                        " - GTIN: " +
                        barcodeData.GTIN +
                        (barcodeData.BatchNumber != null
                            ? " - التشغيلة: " + barcodeData.BatchNumber
                            : "") +
                        (barcodeData.ExpiryDate.HasValue
                            ? " - الصلاحية: " +
                              barcodeData.ExpiryDate.Value.ToString("yyyy-MM-dd")
                            : "");

                    BarcodeScanTextBox.Clear();
                    ProductComboBox.Focus();
                }
                else
                {
                    pendingInternationalBarcode =
                        barcodeData.GTIN;

                    BarcodeStatusTextBlock.Text =
                        "هذا الباركود غير مرتبط بأي صنف. اختر الصنف يدويًا، ثم اضغط (ربط بالصنف المحدد)."
                        + " GTIN: " + barcodeData.GTIN;

                    if (!string.IsNullOrWhiteSpace(
                        barcodeData.BatchNumber))
                    {
                        BatchNumberTextBox.Text =
                            barcodeData.BatchNumber;
                    }

                    if (barcodeData.ExpiryDate.HasValue)
                    {
                        ExpiryDatePicker.SelectedDate =
                            barcodeData.ExpiryDate.Value.Date;
                    }

                    LinkPendingBarcodeButton.IsEnabled = true;

                    BarcodeScanTextBox.Clear();
                    ProductComboBox.Focus();
                }
            }
            catch (Exception ex)
            {
                scannedProductId = null;
                pendingInternationalBarcode = null;
                LinkPendingBarcodeButton.IsEnabled = false;

                BarcodeStatusTextBlock.Text =
                    "تعذر قراءة الباركود: " + ex.Message;

                MessageBox.Show(
                    "تعذر قراءة الباركود:\n" + ex.Message,
                    "باركود غير صالح",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                BarcodeScanTextBox.Focus();
                BarcodeScanTextBox.SelectAll();
            }
        }
        private void LinkPendingBarcodeButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(
                pendingInternationalBarcode))
            {
                MessageBox.Show(
                    "لا يوجد باركود جديد ينتظر الربط.");
                return;
            }

            Product selectedProduct =
                ProductComboBox.SelectedItem as Product;

            if (selectedProduct == null ||
                !string.Equals(
                    (ProductComboBox.Text ?? "").Trim(),
                    (selectedProduct.Name ?? "").Trim(),
                    StringComparison.CurrentCultureIgnoreCase))
            {
                MessageBox.Show(
                    "اختر الصنف الصحيح من القائمة أولاً.",
                    "اختيار الصنف",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                ProductComboBox.Focus();
                return;
            }

            string barcodeToLink =
                pendingInternationalBarcode;

            var confirmation = MessageBox.Show(
                "هل تريد ربط الباركود التالي بالصنف المحدد؟\n\n"
                + "الصنف: " + selectedProduct.Name + "\n"
                + "الباركود: " + barcodeToLink + "\n\n"
                + "لن يمكن ربط هذا الباركود بصنف آخر بعد تأكيد العملية.",
                "تأكيد ربط الباركود",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirmation != MessageBoxResult.Yes)
                return;

            try
            {
                productService.LinkInternationalBarcode(
                    currentUserId,
                    selectedProduct.Id,
                    barcodeToLink);

                scannedProductId = selectedProduct.Id;
                pendingInternationalBarcode = null;
                LinkPendingBarcodeButton.IsEnabled = false;

                BarcodeStatusTextBlock.Text =
                    "تم ربط الباركود بنجاح بالصنف: " +
                    selectedProduct.Name;

                MessageBox.Show(
                    "تم ربط الباركود بالصنف بنجاح.",
                    "نجاح",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                BarcodeScanTextBox.Focus();
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("ربط الباركود بالصنف", ex);
            }
        }

        private void ProductComboBox_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            var product =
                ProductComboBox.SelectedItem as Product;

            PurchaseUnitComboBox.ItemsSource = null;
            PurchaseUnitComboBox.IsEnabled = false;
            UnitPriceTextBox.Clear();
            SalePriceTextBox.Clear();

            if (product == null)
                return;

            string packageUnit =
                string.IsNullOrWhiteSpace(product.UnitName)
                    ? "وحدة"
                    : product.UnitName.Trim();

            string smallUnit =
                product.SmallUnitName == null
                    ? ""
                    : product.SmallUnitName.Trim();

            var units = new List<string>
            {
                packageUnit
            };

            if (!string.IsNullOrWhiteSpace(smallUnit)
                && !string.Equals(
                    packageUnit,
                    smallUnit,
                    StringComparison.OrdinalIgnoreCase))
            {
                units.Add(smallUnit);
            }

            PurchaseUnitComboBox.ItemsSource = units;
            PurchaseUnitComboBox.SelectedIndex = 0;
            PurchaseUnitComboBox.IsEnabled = true;

            UnitPriceTextBox.Text =
                product.PurchasePrice.ToString(
                    "0.00",
                    CultureInfo.CurrentCulture);

            SalePriceTextBox.Text =
                product.SalePrice.ToString(
                    "0.00",
                    CultureInfo.CurrentCulture);
        }

        private void PurchaseUnitComboBox_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            var product =
                ProductComboBox.SelectedItem as Product;

            if (product == null ||
                PurchaseUnitComboBox.SelectedItem == null)
                return;

            string selectedUnit =
                PurchaseUnitComboBox.SelectedItem.ToString();

            bool buyingSmallUnit =
                IsSmallUnit(product, selectedUnit);

            double price = product.PurchasePrice;

            if (buyingSmallUnit)
            {
                int unitsPerPackage =
                    product.UnitsPerPackage;

                if (unitsPerPackage <= 0)
                    unitsPerPackage = 1;

                price =
                    product.PurchasePrice / unitsPerPackage;
            }

            UnitPriceTextBox.Text =
                price.ToString(
                    "0.00",
                    CultureInfo.CurrentCulture);
        }

        private static bool IsSmallUnit(
            Product product,
            string selectedUnit)
        {
            return product != null
                && !string.IsNullOrWhiteSpace(product.SmallUnitName)
                && !string.IsNullOrWhiteSpace(selectedUnit)
                && string.Equals(
                    selectedUnit.Trim(),
                    product.SmallUnitName.Trim(),
                    StringComparison.OrdinalIgnoreCase);
        }

        private void AddNewProductButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            var choice = MessageBox.Show(
                "اختر طريقة إضافة الصنف:\n\n"
                + "نعم: إضافة دواء من دليل الأدوية.\n"
                + "لا: إضافة صنف يدوي.\n"
                + "إلغاء: الرجوع دون إجراء أي تغيير.",
                "إضافة صنف جديد",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (choice == MessageBoxResult.Cancel)
                return;

            if (choice == MessageBoxResult.Yes)
                AddDrugFromCatalog();
            else if (choice == MessageBoxResult.No)
                AddManualProduct();
        }

        private void AddDrugFromCatalog()
        {
            try
            {
                var searchWindow =
                    new DrugCatalogSearchWindow();

                searchWindow.Owner = this;

                bool? searchResult =
                    searchWindow.ShowDialog();

                if (searchResult != true ||
                    searchWindow.SelectedDrug == null)
                    return;

                var addWindow = new AddCatalogDrugWindow(
                    currentUserId,
                    searchWindow.SelectedDrug);

                addWindow.Owner = this;

                bool? addResult =
                    addWindow.ShowDialog();

                if (addResult != true)
                    return;

                LoadAndSelectProduct(
                    addWindow.CreatedProductId);
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("إضافة الدواء من دليل الأدوية", ex);
            }
        }

        private void AddManualProduct()
        {
            try
            {
                var window =
                    new AddManualProductWindow(currentUserId);

                window.Owner = this;

                bool? result = window.ShowDialog();

                if (result != true)
                    return;

                LoadAndSelectProduct(
                    window.CreatedProductId);
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("إضافة الصنف", ex);
            }
        }

        private void LoadAndSelectProduct(int productId)
        {
            LoadProducts();

            if (productsView != null)
                productsView.Refresh();

            Product newProduct = allProducts.Find(
                p => p.Id == productId);

            if (newProduct == null)
            {
                MessageBox.Show(
                    "تم حفظ الصنف، لكن تعذر العثور عليه في قائمة الأصناف.\n"
                    + "حاول تحديث الشاشة.",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            ProductComboBox.SelectedItem = newProduct;
            ProductComboBox.Text = newProduct.Name;

            QuantityTextBox.Text = "1";
            BatchNumberTextBox.Clear();
            ExpiryDatePicker.SelectedDate = null;
            ProductComboBox.Focus();

            MessageBox.Show(
                "تمت إضافة الصنف وتحديده في فاتورة الشراء.\n"
                + "اختر وحدة الشراء وأدخل الكمية والتشغيلة والصلاحية ثم اضغط إضافة.",
                "تمت إضافة الصنف",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        private void AddItemButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            var product =
                ProductComboBox.SelectedItem as Product;

            if (product == null ||
                !string.Equals(
                    (ProductComboBox.Text ?? "").Trim(),
                    (product.Name ?? "").Trim(),
                    StringComparison.CurrentCultureIgnoreCase))
            {
                MessageBox.Show(
                    "اختر صنفاً من القائمة أولاً، ولا تكتفِ بكتابة اسمه.");

                ProductComboBox.Focus();
                return;
            }

            if (scannedProductId.HasValue &&
                product.Id != scannedProductId.Value)
            {
                MessageBox.Show(
                    "تنبيه: الصنف المحدد لا يطابق الصنف الذي تم التعرف عليه من الباركود.\n\n"
                    + "الصنف الصحيح هو: "
                    + (allProducts.Find(
                        p => p.Id == scannedProductId.Value)?.Name
                        ?? "غير معروف")
                    + "\n\n"
                    + "أعد قراءة باركود الصنف المطلوب قبل إضافته إلى الفاتورة.",
                    "عدم تطابق الباركود والصنف",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                ProductComboBox.Focus();
                return;
            }

            if (PurchaseUnitComboBox.SelectedItem == null)
            {
                MessageBox.Show("اختر وحدة الشراء أولاً.");
                PurchaseUnitComboBox.Focus();
                return;
            }

            if (!TryReadNumber(
                QuantityTextBox.Text,
                out double quantity)
                || quantity <= 0
                || !IsWholeNumber(quantity))
            {
                MessageBox.Show(
                    "أدخل كمية صحيحة أكبر من صفر، بدون كسور.");

                QuantityTextBox.Focus();
                return;
            }

            if (!TryReadNumber(
                UnitPriceTextBox.Text,
                out double unitPrice)
                || unitPrice < 0
                || IsInvalidNumber(unitPrice))
            {
                MessageBox.Show("أدخل سعر شراء صحيحاً.");
                UnitPriceTextBox.Focus();
                return;
            }

            bool requiresExpiryDate = product.RequiresExpiryDate;

            DateTime? expiryDate = null;

            if (ExpiryDatePicker.SelectedDate.HasValue)
            {
                expiryDate =
                    ExpiryDatePicker.SelectedDate.Value.Date;

                if (expiryDate.Value < DateTime.Today)
                {
                    MessageBox.Show(
                        "لا يمكن إضافة صنف منتهي الصلاحية.");
                    return;
                }
            }
            else if (requiresExpiryDate)
            {
                MessageBox.Show(
                    "هذا الصنف يتطلب تاريخ صلاحية، لذلك يجب إدخال تاريخ الصلاحية قبل إضافته إلى الفاتورة.");

                ExpiryDatePicker.Focus();
                return;
            }

            string packageUnit =
                string.IsNullOrWhiteSpace(product.UnitName)
                    ? "وحدة"
                    : product.UnitName.Trim();

            string smallUnit =
                product.SmallUnitName == null
                    ? ""
                    : product.SmallUnitName.Trim();

            string selectedUnit =
                PurchaseUnitComboBox.SelectedItem.ToString();

            int unitsPerPackage =
                product.UnitsPerPackage;

            if (unitsPerPackage <= 0)
                unitsPerPackage = 1;

            string batchNumber =
                (BatchNumberTextBox.Text ?? "").Trim();

            var item = new PurchaseInvoiceItem
            {
                ProductId = product.Id,
                DrugCatalogId = product.DrugCatalogId,
                ItemName = product.Name,
                ProductCode = product.ProductCode ?? "",
                Manufacturer = "",
                UnitName = selectedUnit,
                PackageUnitName = packageUnit,
                SmallUnitName = smallUnit,
                UnitsPerPackage = unitsPerPackage,
                BatchNumber = batchNumber,
                ExpiryDate = expiryDate,
                ExpiryDateText = expiryDate.HasValue
                    ? expiryDate.Value.ToString(
                        "yyyy-MM-dd",
                        CultureInfo.InvariantCulture)
                    : "",
                Quantity = quantity,
                UnitPrice = unitPrice,
                FreeQuantity = 0,
                DiscountPercent = 0,
                TaxPercent = 0,
                Notes = ""
            };

            invoiceItems.Add(item);
            packagePrices[item] = product.PurchasePrice;

            scannedProductId = null;
            RefreshInvoiceGrid();
            UpdateTotal();

            BatchNumberTextBox.Clear();
            QuantityTextBox.Text = "1";
            ExpiryDatePicker.SelectedDate = null;
            ProductComboBox.SelectedIndex = -1;
            ProductComboBox.Text = "";
            PurchaseUnitComboBox.ItemsSource = null;
            PurchaseUnitComboBox.IsEnabled = false;
            UnitPriceTextBox.Clear();
            SalePriceTextBox.Clear();
            ProductComboBox.Focus();
        }

        private void InvoiceProductComboBox_Loaded(
            object sender,
            RoutedEventArgs e)
        {
            var comboBox = sender as ComboBox;

            if (comboBox == null || allProducts == null)
                return;

            comboBox.ApplyTemplate();

            var textBox = comboBox.Template.FindName(
                "PART_EditableTextBox",
                comboBox) as TextBox;

            if (textBox == null)
                return;

            var existingView =
                comboBox.Tag as ListCollectionView;

            if (existingView == null)
            {
                var view = new ListCollectionView(allProducts);

                view.Filter = product =>
                {
                    var p = product as Product;

                    if (p == null)
                        return false;

                    string search =
                        (comboBox.Text ?? "").Trim();

                    if (string.IsNullOrWhiteSpace(search))
                        return true;

                    return
                        (!string.IsNullOrWhiteSpace(p.Name) &&
                         p.Name.IndexOf(
                             search,
                             StringComparison.CurrentCultureIgnoreCase) >= 0)
                        ||
                        (!string.IsNullOrWhiteSpace(p.ProductCode) &&
                         p.ProductCode.IndexOf(
                             search,
                             StringComparison.CurrentCultureIgnoreCase) >= 0);
                };

                comboBox.Tag = view;
                comboBox.ItemsSource = view;
            }

            textBox.Tag = comboBox;

            textBox.TextChanged -=
                InvoiceProductSearchTextBox_TextChanged;

            textBox.TextChanged +=
                InvoiceProductSearchTextBox_TextChanged;

            if (!invoiceProductSearchTimers.ContainsKey(comboBox))
            {
                var timer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(150)
                };

                timer.Tick += (timerSender, timerArgs) =>
                {
                    timer.Stop();

                    var currentView =
                        comboBox.Tag as ListCollectionView;

                    if (currentView == null)
                        return;

                    currentView.Refresh();

                    if (!string.IsNullOrWhiteSpace(comboBox.Text) &&
                        comboBox.Items.Count > 0)
                    {
                        comboBox.IsDropDownOpen = true;
                    }
                };

                invoiceProductSearchTimers[comboBox] = timer;
            }
        }

        private void InvoiceProductSearchTextBox_TextChanged(
            object sender,
            TextChangedEventArgs e)
        {
            var textBox = sender as TextBox;
            var comboBox = textBox?.Tag as ComboBox;
            var view = comboBox?.Tag as ListCollectionView;

            if (textBox == null || comboBox == null || view == null)
                return;

            var selectedProduct =
                comboBox.SelectedItem as Product;

            if (selectedProduct != null &&
                !string.Equals(
                    (textBox.Text ?? "").Trim(),
                    (selectedProduct.Name ?? "").Trim(),
                    StringComparison.CurrentCultureIgnoreCase))
            {
                comboBox.SelectedIndex = -1;
            }

            DispatcherTimer timer;

            if (invoiceProductSearchTimers.TryGetValue(
                comboBox,
                out timer))
            {
                timer.Stop();
                timer.Start();
            }
        }

        private void InvoiceProductComboBoxItem_PreviewMouseLeftButtonDown(
            object sender,
            System.Windows.Input.MouseButtonEventArgs e)
        {
            var comboBoxItem = sender as ComboBoxItem;

            if (comboBoxItem == null)
                return;

            var comboBox =
                ItemsControl.ItemsControlFromItemContainer(comboBoxItem)
                as ComboBox;

            if (comboBox == null)
                return;

            // تسجيل أن المستخدم اختار نتيجة بالماوس.
            invoiceProductExplicitSelection.Add(comboBox);
        }


        private void InvoiceProductComboBox_PreviewKeyDown(
            object sender,
            System.Windows.Input.KeyEventArgs e)
        {
            var comboBox = sender as ComboBox;

            if (comboBox == null || !comboBox.IsDropDownOpen)
                return;

            if (e.Key == System.Windows.Input.Key.Up ||
                e.Key == System.Windows.Input.Key.Down)
            {
                invoiceProductExplicitSelection.Add(comboBox);
                return;
            }

            if (e.Key != System.Windows.Input.Key.Enter)
                return;

            // لا نعتمد أي نتيجة إلا بعد تنقل المستخدم إليها بالأسهم.
            if (!invoiceProductExplicitSelection.Remove(comboBox))
                return;

            var product = comboBox.SelectedItem as Product;
            var item = comboBox.DataContext as PurchaseInvoiceItem;

            if (product == null || item == null)
                return;

            CommitInvoiceProductSelection(comboBox, item, product);

            comboBox.IsDropDownOpen = false;
            e.Handled = true;
        }

        private void InvoiceProductComboBox_DropDownClosed(
            object sender,
            EventArgs e)
        {
            var comboBox = sender as ComboBox;

            if (comboBox != null)
                invoiceProductExplicitSelection.Remove(comboBox);
        }

        private void InvoiceProductComboBox_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            var comboBox = sender as ComboBox;

            if (comboBox == null ||
                !invoiceProductExplicitSelection.Remove(comboBox) ||
                e.AddedItems == null ||
                e.AddedItems.Count == 0)
                return;

            var product = e.AddedItems[0] as Product;
            var item = comboBox.DataContext as PurchaseInvoiceItem;

            if (product == null || item == null)
                return;

            CommitInvoiceProductSelection(comboBox, item, product);
        }

        private void CommitInvoiceProductSelection(
            ComboBox comboBox,
            PurchaseInvoiceItem item,
            Product product)
        {
            if (comboBox == null || item == null || product == null)
                return;

            ApplyProductToInvoiceItem(item, product);
            TryLinkPendingInvoiceBarcode(item, product);

            comboBox.Text = product.Name ?? "";

            UpdateTotal();
        }

        private void InvoiceItemsGrid_BulkPreviewKeyDown(
            object sender,
            KeyEventArgs e)
        {
            if (!bulkEntryMode)
                return;

            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control &&
                e.Key == Key.V)
            {
                e.Handled = true;
                if (e.IsRepeat) return;
                string clipboardText = Clipboard.ContainsText() ? Clipboard.GetText() : "";
                DateTime now = DateTime.UtcNow;
                if (!string.IsNullOrEmpty(clipboardText) && string.Equals(clipboardText, lastBulkPasteShortcutText, StringComparison.Ordinal) && (now - lastBulkPasteShortcutUtc).TotalMilliseconds < 900) return;
                lastBulkPasteShortcutText = clipboardText;
                lastBulkPasteShortcutUtc = now;
                PasteBulkRowsFromClipboard();
                return;
            }

            if (e.Key == Key.Delete)
            {
                if (Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is ComboBox) return;
                PurchaseInvoiceItem selectedItem = InvoiceItemsGrid.CurrentCell.Item as PurchaseInvoiceItem;
                if (selectedItem == null) selectedItem = InvoiceItemsGrid.SelectedItem as PurchaseInvoiceItem;
                if (selectedItem == null) return;
                e.Handled = true;
                packagePrices.Remove(selectedItem);
                pendingInvoiceBarcodeLinks.Remove(selectedItem);
                invoiceItems.Remove(selectedItem);
                UpdateTotal();
            }
        }

        private void BulkInsertRowButton_PreviewMouseLeftButtonDown(
            object sender,
            System.Windows.Input.MouseButtonEventArgs e)
        {
            if (!bulkEntryMode)
                return;

            // التقط الصف قبل أن ينقل الضغط على الزر التركيز بعيدًا عن الجدول.
            PurchaseInvoiceItem anchorItem =
                InvoiceItemsGrid.CurrentCell.Item as PurchaseInvoiceItem;

            if (anchorItem == null)
                anchorItem = InvoiceItemsGrid.SelectedItem as PurchaseInvoiceItem;

            if (anchorItem == null && InvoiceItemsGrid.SelectedCells.Count > 0)
                anchorItem = InvoiceItemsGrid.SelectedCells[0].Item as PurchaseInvoiceItem;

            bulkInsertAnchorItem =
                anchorItem != null && invoiceItems.Contains(anchorItem)
                    ? anchorItem
                    : null;
        }

        private void BulkInsertRowButton_Click(object sender, RoutedEventArgs e)
        {
            if (!bulkEntryMode)
                return;

            // استخدم الصف الذي التقطناه قبل انتقال التركيز إلى الزر.
            PurchaseInvoiceItem anchorItem = bulkInsertAnchorItem;
            bulkInsertAnchorItem = null;

            if (anchorItem == null || !invoiceItems.Contains(anchorItem))
            {
                anchorItem =
                    InvoiceItemsGrid.CurrentCell.Item as PurchaseInvoiceItem;

                if (anchorItem == null || !invoiceItems.Contains(anchorItem))
                    anchorItem = InvoiceItemsGrid.SelectedItem as PurchaseInvoiceItem;
            }

            InvoiceItemsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            InvoiceItemsGrid.CommitEdit(DataGridEditingUnit.Row, true);

            int insertIndex = anchorItem != null
                ? invoiceItems.IndexOf(anchorItem)
                : invoiceItems.Count;

            if (insertIndex < 0)
                insertIndex = invoiceItems.Count;

            var newItem = new PurchaseInvoiceItem
            {
                ProductId = 0,
                ItemName = "",
                ProductCode = "",
                Manufacturer = "",
                UnitName = "",
                PackageUnitName = "",
                SmallUnitName = "",
                UnitsPerPackage = 1,
                BatchNumber = "",
                ExpiryDate = null,
                ExpiryDateText = "",
                Quantity = 1,
                FreeQuantity = 0,
                DiscountPercent = 0,
                TaxPercent = 0,
                IsTaxDeductible = false,
                BarcodeInput = "",
                Notes = ""
            };

            invoiceItems.Insert(insertIndex, newItem);
            RefreshInvoiceGrid();
            InvoiceItemsGrid.ScrollIntoView(newItem);
            InvoiceItemsGrid.SelectedItem = newItem;

            DataGridColumn firstColumn = InvoiceItemsGrid.Columns
                .FirstOrDefault(column =>
                    !column.IsReadOnly &&
                    string.Equals(
                        Convert.ToString(column.Header),
                        "كود الصنف",
                        StringComparison.CurrentCultureIgnoreCase));

            if (firstColumn == null)
            {
                firstColumn = InvoiceItemsGrid.Columns
                    .FirstOrDefault(column => !column.IsReadOnly);
            }

            if (firstColumn != null)
            {
                InvoiceItemsGrid.CurrentCell =
                    new DataGridCellInfo(newItem, firstColumn);

                Dispatcher.BeginInvoke(
                    new Action(() =>
                    {
                        InvoiceItemsGrid.Focus();
                        InvoiceItemsGrid.BeginEdit();
                    }),
                    DispatcherPriority.Background);
            }

            UpdateTotal();
        }

        private void BulkPurchaseOpenButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (bulkEntryMode)
                return;

            var window = new PurchaseWindow(currentUserId, true)
            {
                Owner = this
            };

            window.ShowDialog();
        }

        private void BulkPasteButton_Click(object sender, RoutedEventArgs e)
        {
            PasteBulkRowsFromClipboard();
        }

        private void PasteBulkRowsFromClipboard()
        {
            if (!Clipboard.ContainsText())
            {
                MessageBox.Show("الحافظة لا تحتوي على بيانات نصية من Excel.");
                return;
            }

            string clipboardText = Clipboard.GetText();
            if (string.IsNullOrWhiteSpace(clipboardText))
                return;

            string normalized = clipboardText.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = normalized.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            string[][] rows = lines.Select(line => line.Split('\t')).ToArray();

            // إذا كان أول صف يحتوي على عناوين الأعمدة، نربط كل قيمة باسم عمودها
            // حتى لو كان ترتيب أعمدة Excel مختلفًا عن ترتيب جدول الفاتورة.
            string[] firstRowHeaders = rows[0]
                .Select(cell => (cell ?? "").Trim())
                .ToArray();

            bool hasHeaders = firstRowHeaders.Any(IsBulkPasteHeader);
            if (hasHeaders)
            {
                string[][] dataRows = rows.Skip(1).ToArray();
                if (dataRows.Length == 0)
                    return;

                PasteBulkCells(dataRows, firstRowHeaders);
                return;
            }

            bool hasMultipleColumns = rows.Any(row => row.Length > 1);
            if (!hasMultipleColumns)
            {
                // عند لصق عمود واحد، نحترم الخلية المحددة حاليًا.
                // إذا لم توجد خلية محددة نستخدم اسم الصنف كاختيار افتراضي.
                DataGridColumn selectedColumn = InvoiceItemsGrid.CurrentCell.Column;

                if (selectedColumn == null)
                {
                    selectedColumn = InvoiceItemsGrid.Columns.FirstOrDefault(column =>
                        NormalizeBulkHeader(Convert.ToString(column.Header)) ==
                        NormalizeBulkHeader("اسم الصنف"));
                }

                if (selectedColumn == null)
                {
                    MessageBox.Show("حدد الخلية التي تريد بدء اللصق منها.");
                    return;
                }

                string selectedHeader = NormalizeBulkHeader(
                    Convert.ToString(selectedColumn.Header));

                if (selectedHeader == NormalizeBulkHeader("اسم الصنف"))
                {
                    PasteBulkProductNames(lines);
                    return;
                }

                PasteBulkCells(rows);
                return;
            }

            PasteBulkCells(rows);
        }

        private bool IsBulkPasteHeader(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;

            string normalized = NormalizeBulkHeader(value);
            return InvoiceItemsGrid.Columns.Any(column =>
                !column.IsReadOnly &&
                NormalizeBulkHeader(Convert.ToString(column.Header)) == normalized);
        }

        private void PasteBulkProductNames(string[] names)
        {
            int added = 0;
            var unknownNames = new List<string>();

            foreach (string rawName in names)
            {
                string name = (rawName ?? "").Trim();
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                Product product = FindProductForInvoiceEntry(name, false);
                var item = new PurchaseInvoiceItem
                {
                    Quantity = 1,
                    FreeQuantity = 0,
                    DiscountPercent = 0,
                    TaxPercent = 0,
                    IsTaxDeductible = false,
                    BarcodeInput = "",
                    BatchNumber = "",
                    Notes = ""
                };

                if (product != null)
                {
                    ApplyProductToInvoiceItem(item, product);
                    packagePrices[item] = product.PurchasePrice;
                }
                else
                {
                    item.ItemName = name;
                    item.ProductCode = "";
                    item.ProductId = 0;
                    item.IsUnregistered = true;
                    unknownNames.Add(name);
                }

                invoiceItems.Add(item);
                added++;
            }

            RefreshInvoiceGrid();
            UpdateTotal();

            string summary = "تم إدراج " + added + " صف مع الحفاظ على ترتيب اللصق.";
            if (unknownNames.Count > 0)
                summary += "\n\nأصناف غير مسجلة (تحتاج إلى تصحيح أو حذف يدوي):\n" +
                    string.Join("\n", unknownNames.Take(15)) +
                    (unknownNames.Count > 15 ? "\n... وباقي " + (unknownNames.Count - 15) + " أصناف." : "");

            MessageBox.Show(summary, "لصق أسماء الأصناف",
                MessageBoxButton.OK,
                unknownNames.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }

        private void PasteBulkCells(string[][] pastedRows, string[] sourceHeaders = null)
        {
            if (pastedRows == null || pastedRows.Length == 0)
                return;

            InvoiceItemsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            InvoiceItemsGrid.CommitEdit(DataGridEditingUnit.Row, true);

            int startColumn = InvoiceItemsGrid.CurrentCell.Column != null
                ? InvoiceItemsGrid.CurrentCell.Column.DisplayIndex
                : -1;
            var startItem = InvoiceItemsGrid.CurrentCell.Item as PurchaseInvoiceItem;

            if (startItem == null)
                startItem = InvoiceItemsGrid.SelectedItem as PurchaseInvoiceItem;

            if (sourceHeaders == null && startColumn < 0)
            {
                MessageBox.Show("حدد أول خلية تريد بدء اللصق منها داخل الجدول.");
                return;
            }

            int startRow = startItem != null
                ? invoiceItems.IndexOf(startItem)
                : sourceHeaders != null
                    ? Math.Max(0, invoiceItems.ToList().FindIndex(item => item == null || item.ProductId <= 0))
                    : invoiceItems.Count;

            if (startRow < 0)
                startRow = invoiceItems.Count;

            var errors = new List<string>();
            int changed = 0;

            for (int rowOffset = 0; rowOffset < pastedRows.Length; rowOffset++)
            {
                int targetRow = startRow + rowOffset;
                PurchaseInvoiceItem item;

                if (targetRow < invoiceItems.Count)
                    item = invoiceItems[targetRow];
                else
                {
                    item = new PurchaseInvoiceItem
                    {
                        Quantity = 1,
                        FreeQuantity = 0,
                        DiscountPercent = 0,
                        TaxPercent = 0,
                        IsTaxDeductible = false,
                        BarcodeInput = "",
                        BatchNumber = "",
                        Notes = ""
                    };
                    invoiceItems.Add(item);
                }

                string[] cells = pastedRows[rowOffset];
                Product matchedProduct = null;
                bool productIdentityWasPasted = false;
                bool unregisteredIdentityWasPasted = false;

                for (int colOffset = 0; colOffset < cells.Length; colOffset++)
                {
                    DataGridColumn column;

                    if (sourceHeaders != null)
                    {
                        if (colOffset >= sourceHeaders.Length)
                            continue;

                        string sourceHeader = NormalizeBulkHeader(sourceHeaders[colOffset] ?? "");
                        column = InvoiceItemsGrid.Columns.FirstOrDefault(c =>
                            NormalizeBulkHeader(Convert.ToString(c.Header)) == sourceHeader);
                    }
                    else
                    {
                        int displayIndex = startColumn + colOffset;
                        if (displayIndex < 0 || displayIndex >= InvoiceItemsGrid.Columns.Count)
                            continue;

                        column = InvoiceItemsGrid.Columns
                            .FirstOrDefault(c => c.DisplayIndex == displayIndex);
                    }

                    if (column == null || column.IsReadOnly)
                        continue;

                    string header = NormalizeBulkHeader(Convert.ToString(column.Header));
                    string value = (cells[colOffset] ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(value))
                        continue;

                    if (header == NormalizeBulkHeader("كود الصنف"))
                    {
                        productIdentityWasPasted = true;
                        matchedProduct = FindProductForInvoiceEntry(value, true);
                        if (matchedProduct == null)
                        {
                            item.ProductCode = value;
                            unregisteredIdentityWasPasted = true;
                            errors.Add("الصف " + (targetRow + 1) + ": كود الصنف غير مسجل: " + value);
                        }
                        else
                        {
                            ApplyProductToInvoiceItem(item, matchedProduct);
                        }
                    }
                    else if (header == NormalizeBulkHeader("اسم الصنف"))
                    {
                        productIdentityWasPasted = true;
                        matchedProduct = FindProductForInvoiceEntry(value, false);
                        if (matchedProduct == null)
                        {
                            item.ItemName = value;
                            unregisteredIdentityWasPasted = true;
                            errors.Add("الصف " + (targetRow + 1) + ": اسم الصنف غير مسجل: " + value);
                        }
                        else
                        {
                            ApplyProductToInvoiceItem(item, matchedProduct);
                        }
                    }
                    else if (header == NormalizeBulkHeader("رقم التشغيلة"))
                        item.BatchNumber = value;
                    else if (header == NormalizeBulkHeader("باركود / GS1"))
                        item.BarcodeInput = value;
                    else if (header == NormalizeBulkHeader("الصلاحية"))
                    {
                        DateTime expiry;
                        if (DateTime.TryParse(value, CultureInfo.CurrentCulture, DateTimeStyles.None, out expiry) ||
                            DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out expiry))
                            item.ExpiryDate = expiry.Date;
                        else
                            errors.Add("الصف " + (targetRow + 1) + ": تاريخ الصلاحية غير صحيح: " + value);
                    }
                    else if (header == NormalizeBulkHeader("الكمية"))
                    {
                        double number;
                        if (TryReadBulkNumber(value, item.Quantity, out number) && number > 0)
                            item.Quantity = number;
                        else
                            errors.Add("الصف " + (targetRow + 1) + ": الكمية غير صحيحة: " + value);
                    }
                    else if (header == NormalizeBulkHeader("المجاني"))
                    {
                        double number;
                        if (TryReadBulkNumber(value, item.FreeQuantity, out number) && number >= 0)
                            item.FreeQuantity = number;
                        else
                            errors.Add("الصف " + (targetRow + 1) + ": الكمية المجانية غير صحيحة: " + value);
                    }
                    else if (header == NormalizeBulkHeader("الوحدة"))
                    {
                        string unit = item.AvailableUnits.FirstOrDefault(x =>
                            string.Equals(x, value, StringComparison.CurrentCultureIgnoreCase));
                        if (unit != null)
                            item.UnitName = unit;
                        else
                            errors.Add("الصف " + (targetRow + 1) + ": الوحدة لا تطابق وحدات الصنف: " + value);
                    }
                    else if (header == NormalizeBulkHeader("سعر الوحدة") ||
                             header == NormalizeBulkHeader("خصم %") ||
                             header == NormalizeBulkHeader("ضريبة %"))
                    {
                        double number;
                        if (!TryReadBulkNumber(value, 0, out number) || number < 0 ||
                            (header != NormalizeBulkHeader("سعر الوحدة") && number > 100))
                        {
                            errors.Add("الصف " + (targetRow + 1) + ": قيمة رقمية غير صحيحة في العمود " + Convert.ToString(column.Header));
                            continue;
                        }

                        if (header == NormalizeBulkHeader("سعر الوحدة"))
                            item.UnitPrice = number;
                        else if (header == NormalizeBulkHeader("خصم %"))
                            item.DiscountPercent = number;
                        else
                            item.TaxPercent = number;
                    }
                    else if (header == NormalizeBulkHeader("الضريبة غير قابلة للخصم"))
                        item.IsTaxNonDeductible = ParseBulkBoolean(value);
                    else if (header == NormalizeBulkHeader("ملاحظات"))
                        item.Notes = value;
                }

                if (matchedProduct != null)
                {
                    packagePrices[item] = matchedProduct.PurchasePrice;
                    item.IsUnregistered = false;
                }
                else if (productIdentityWasPasted && unregisteredIdentityWasPasted)
                {
                    item.ProductId = 0;
                    item.IsUnregistered = true;
                    packagePrices.Remove(item);
                }

                changed++;
            }

            RefreshInvoiceGrid();
            UpdateTotal();

            string summary = "تم لصق البيانات في " + changed + " صف.";
            if (errors.Count > 0)
                summary += "\n\nيرجى مراجعة البيانات التالية:\n" +
                    string.Join("\n", errors.Take(15)) +
                    (errors.Count > 15 ? "\n... وباقي " + (errors.Count - 15) + " ملاحظات." : "");

            MessageBox.Show(summary, "لصق من Excel",
                MessageBoxButton.OK,
                errors.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }

        private void ImportBulkExcelButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "اختيار ملف فاتورة شراء Excel",
                Filter = "Excel Workbook (*.xlsx)|*.xlsx",
                CheckFileExists = true
            };

            if (dialog.ShowDialog() != true)
                return;

            try
            {
                using (var workbook = new XLWorkbook(dialog.FileName))
                {
                    var sheet = workbook.Worksheets.FirstOrDefault();
                    if (sheet == null)
                    {
                        MessageBox.Show("ملف Excel لا يحتوي على ورقة عمل.");
                        return;
                    }

                    var rows = new List<string>();
                    int lastRow = sheet.LastRowUsed()?.RowNumber() ?? 0;
                    int lastColumn = sheet.LastColumnUsed()?.ColumnNumber() ?? 0;

                    for (int row = 1; row <= lastRow; row++)
                    {
                        var values = new List<string>();
                        for (int col = 1; col <= lastColumn; col++)
                            values.Add(sheet.Cell(row, col).GetFormattedString());

                        rows.Add(string.Join("\t", values));
                    }

                    ImportBulkText(string.Join(Environment.NewLine, rows), "استيراد Excel");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "تعذر قراءة ملف Excel:\n" + ex.Message,
                    "استيراد فاتورة شراء",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void ExportBulkExcelButton_Click(object sender, RoutedEventArgs e)
        {
            InvoiceItemsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            InvoiceItemsGrid.CommitEdit(DataGridEditingUnit.Row, true);

            var dialog = new SaveFileDialog
            {
                Title = "تصدير فاتورة الشراء إلى Excel",
                Filter = "Excel Workbook (*.xlsx)|*.xlsx",
                FileName = "فاتورة_شراء_جماعية.xlsx",
                AddExtension = true,
                DefaultExt = ".xlsx"
            };

            if (dialog.ShowDialog() != true)
                return;

            try
            {
                using (var workbook = new XLWorkbook())
                {
                    var sheet = workbook.Worksheets.Add("فاتورة الشراء");
                    string[] headers =
                    {
                        "كود الصنف", "اسم الصنف", "رقم التشغيلة", "باركود / GS1",
                        "الصلاحية", "الكمية", "المجاني", "الوحدة", "سعر الوحدة",
                        "خصم %", "ضريبة %", "الضريبة غير قابلة للخصم", "ملاحظات"
                    };

                    for (int col = 0; col < headers.Length; col++)
                    {
                        sheet.Cell(1, col + 1).Value = headers[col];
                        sheet.Cell(1, col + 1).Style.Font.Bold = true;
                    }

                    for (int row = 0; row < invoiceItems.Count; row++)
                    {
                        var item = invoiceItems[row];
                        int r = row + 2;

                        sheet.Cell(r, 1).Value = item.ProductCode ?? "";
                        sheet.Cell(r, 2).Value = item.ItemName ?? "";
                        sheet.Cell(r, 3).Value = item.BatchNumber ?? "";
                        sheet.Cell(r, 4).Value = item.BarcodeInput ?? "";
                        if (item.ExpiryDate.HasValue)
                            sheet.Cell(r, 5).Value = item.ExpiryDate.Value;
                        sheet.Cell(r, 6).Value = item.Quantity;
                        sheet.Cell(r, 7).Value = item.FreeQuantity;
                        sheet.Cell(r, 8).Value = item.UnitName ?? "";
                        sheet.Cell(r, 9).Value = item.UnitPrice;
                        sheet.Cell(r, 10).Value = item.DiscountPercent;
                        sheet.Cell(r, 11).Value = item.TaxPercent;
                        sheet.Cell(r, 12).Value = item.IsTaxNonDeductible;
                        sheet.Cell(r, 13).Value = item.Notes ?? "";
                    }

                    sheet.Columns().AdjustToContents();
                    workbook.SaveAs(dialog.FileName);
                }

                MessageBox.Show(
                    "تم تصدير " + invoiceItems.Count +
                    " صف إلى ملف Excel بنجاح.",
                    "تصدير فاتورة الشراء",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "تعذر تصدير ملف Excel:\n" + ex.Message,
                    "تصدير فاتورة الشراء",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void ImportBulkText(string text, string operationName)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;

            InvoiceItemsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            InvoiceItemsGrid.CommitEdit(DataGridEditingUnit.Row, true);

            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n')
                .Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);

            if (lines.Length == 0)
                return;

            int startLine = 0;
            string firstCell = GetBulkCell(lines[0], 0).Trim();
            if (NormalizeBulkHeader(firstCell) == NormalizeBulkHeader("كود الصنف"))
                startLine = 1;

            int added = 0;
            var errors = new List<string>();

            for (int lineIndex = startLine; lineIndex < lines.Length; lineIndex++)
            {
                string line = lines[lineIndex];
                string[] cells = line.Split('\t');
                if (cells.All(string.IsNullOrWhiteSpace))
                    continue;

                var item = new PurchaseInvoiceItem
                {
                    Quantity = 1,
                    FreeQuantity = 0,
                    DiscountPercent = 0,
                    TaxPercent = 0,
                    IsTaxDeductible = false,
                    BarcodeInput = "",
                    BatchNumber = "",
                    ExpiryDate = null,
                    Notes = ""
                };

                string code = GetBulkCell(cells, 0).Trim();
                string name = GetBulkCell(cells, 1).Trim();

                Product product = null;
                if (!string.IsNullOrWhiteSpace(code))
                    product = FindProductForInvoiceEntry(code, true);
                if (product == null && !string.IsNullOrWhiteSpace(name))
                    product = FindProductForInvoiceEntry(name, false);

                if (product == null)
                {
                    item.ProductId = 0;
                    item.ProductCode = code;
                    item.ItemName = !string.IsNullOrWhiteSpace(name) ? name : code;
                    item.IsUnregistered = true;
                    errors.Add("الصف " + (lineIndex + 1) +
                        ": الصنف غير المسجل (الكود: " +
                        code + "، الاسم: " + name + ").");
                }
                else
                {
                    ApplyProductToInvoiceItem(item, product);
                }

                item.BatchNumber = GetBulkCell(cells, 2).Trim();
                item.BarcodeInput = GetBulkCell(cells, 3).Trim();

                string expiryText = GetBulkCell(cells, 4).Trim();
                if (!string.IsNullOrWhiteSpace(expiryText))
                {
                    DateTime expiry;
                    if (!DateTime.TryParse(expiryText, CultureInfo.CurrentCulture,
                            DateTimeStyles.None, out expiry) &&
                        !DateTime.TryParse(expiryText, CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out expiry))
                    {
                        errors.Add("الصف " + (lineIndex + 1) +
                            ": تاريخ الصلاحية غير صحيح.");
                        continue;
                    }
                    item.ExpiryDate = expiry.Date;
                }

                double number;
                if (!TryReadBulkNumber(GetBulkCell(cells, 5), 1, out number) || number <= 0)
                {
                    errors.Add("الصف " + (lineIndex + 1) + ": الكمية غير صحيحة.");
                    continue;
                }
                item.Quantity = number;

                if (!TryReadBulkNumber(GetBulkCell(cells, 6), 0, out number) || number < 0)
                {
                    errors.Add("الصف " + (lineIndex + 1) + ": الكمية المجانية غير صحيحة.");
                    continue;
                }
                item.FreeQuantity = number;

                string unit = GetBulkCell(cells, 7).Trim();
                if (!string.IsNullOrWhiteSpace(unit))
                {
                    if (item.IsUnregistered)
                    {
                        item.UnitName = unit;
                    }
                    else
                    {
                        if (!item.AvailableUnits.Any(x =>
                            string.Equals(x, unit, StringComparison.CurrentCultureIgnoreCase)))
                        {
                            errors.Add("الصف " + (lineIndex + 1) +
                                ": الوحدة لا تطابق وحدات الصنف المسجل (" + unit + ").");
                            continue;
                        }
                        item.UnitName = item.AvailableUnits.First(x =>
                            string.Equals(x, unit, StringComparison.CurrentCultureIgnoreCase));
                    }
                }

                if (!TryReadBulkNumber(GetBulkCell(cells, 8), item.UnitPrice, out number) || number < 0)
                {
                    errors.Add("الصف " + (lineIndex + 1) + ": سعر الوحدة غير صحيح.");
                    continue;
                }
                item.UnitPrice = number;

                if (!TryReadBulkNumber(GetBulkCell(cells, 9), 0, out number) || number < 0 || number > 100)
                {
                    errors.Add("الصف " + (lineIndex + 1) + ": نسبة الخصم يجب أن تكون بين 0 و100.");
                    continue;
                }
                item.DiscountPercent = number;

                if (!TryReadBulkNumber(GetBulkCell(cells, 10), 0, out number) || number < 0 || number > 100)
                {
                    errors.Add("الصف " + (lineIndex + 1) + ": نسبة الضريبة يجب أن تكون بين 0 و100.");
                    continue;
                }
                item.TaxPercent = number;

                string nonDeductible = GetBulkCell(cells, 11).Trim();
                if (!string.IsNullOrWhiteSpace(nonDeductible))
                    item.IsTaxNonDeductible = ParseBulkBoolean(nonDeductible);

                item.Notes = GetBulkCell(cells, 12).Trim();

                invoiceItems.Add(item);
                if (product != null)
                    packagePrices[item] = product.PurchasePrice;
                added++;
            }

            RefreshInvoiceGrid();
            UpdateTotal();

            string summary = "تمت إضافة " + added + " صف بنجاح.";
            if (errors.Count > 0)
                summary += "\n\nلم تتم إضافة " + errors.Count +
                    " صفوف بسبب أخطاء:\n" +
                    string.Join("\n", errors.Take(12)) +
                    (errors.Count > 12 ? "\n... وباقي " + (errors.Count - 12) + " أخطاء." : "");

            MessageBox.Show(
                summary,
                operationName,
                MessageBoxButton.OK,
                errors.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }

        private string GetBulkCell(string[] cells, int index)
        {
            return cells != null && index >= 0 && index < cells.Length
                ? cells[index] ?? ""
                : "";
        }

        private string GetBulkCell(string line, int index)
        {
            return GetBulkCell((line ?? "").Split('\t'), index);
        }

        private string NormalizeBulkHeader(string value)
        {
            return (value ?? "").Trim().Replace(" ", "").Replace("ـ", "")
                .Replace("أ", "ا").Replace("إ", "ا").Replace("آ", "ا");
        }

        private bool TryReadBulkNumber(string value, double defaultValue, out double result)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                result = defaultValue;
                return true;
            }

            value = value.Trim().Replace("٬", "").Replace(",", "");
            return double.TryParse(value, NumberStyles.Any, CultureInfo.CurrentCulture, out result) ||
                   double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out result);
        }

        private bool ParseBulkBoolean(string value)
        {
            string normalized = NormalizeBulkHeader(value).ToLowerInvariant();
            return normalized == "true" || normalized == "1" ||
                   normalized == "yes" || normalized == "نعم" ||
                   normalized == "نعمغيرقابلةللخصم";
        }

        private void AddInvoiceRowButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            var item = new PurchaseInvoiceItem
            {
                Quantity = 1,
                FreeQuantity = 0,
                DiscountPercent = 0,
                TaxPercent = 0,
                IsTaxDeductible = false,
                BarcodeInput = "",
                BatchNumber = "",
                ExpiryDate = null,
                Notes = ""
            };

            invoiceItems.Add(item);
            RefreshInvoiceGrid();
            UpdateTotal();

            InvoiceItemsGrid.SelectedItem = item;
            InvoiceItemsGrid.ScrollIntoView(item);
            InvoiceItemsGrid.Focus();
        }

        private void BulkExportExcelButton_Click(object sender, RoutedEventArgs e)
        {
            ExportBulkExcelButton_Click(sender, e);
        }

        private void RemoveInvoiceRowButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            var selectedItem =
                InvoiceItemsGrid.SelectedItem as PurchaseInvoiceItem;

            if (selectedItem == null)
            {
                MessageBox.Show(
                    "حدد الصف الذي تريد حذفه أولاً.",
                    "حذف صف",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var result = MessageBox.Show(
                "هل تريد حذف الصف المحدد من الفاتورة؟",
                "تأكيد حذف الصف",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes)
                return;

            invoiceItems.Remove(selectedItem);
            packagePrices.Remove(selectedItem);
            pendingInvoiceBarcodeLinks.Remove(selectedItem);
            RefreshInvoiceGrid();
            UpdateTotal();
        }

        private Product FindProductForInvoiceEntry(
            string value,
            bool searchByCode)
        {
            string search = (value ?? "").Trim();

            if (string.IsNullOrWhiteSpace(search))
                return null;

            if (searchByCode)
            {
                return allProducts.FirstOrDefault(p =>
                    !string.IsNullOrWhiteSpace(p.ProductCode) &&
                    string.Equals(
                        p.ProductCode.Trim(),
                        search,
                        StringComparison.CurrentCultureIgnoreCase));
            }

            return allProducts.FirstOrDefault(p =>
                !string.IsNullOrWhiteSpace(p.Name) &&
                string.Equals(
                    p.Name.Trim(),
                    search,
                    StringComparison.CurrentCultureIgnoreCase));
        }

        private void ResolveInvoiceItemProduct(
            PurchaseInvoiceItem item,
            string enteredValue,
            bool searchByCode)
        {
            if (item == null)
                return;

            string search = (enteredValue ?? "").Trim();

            if (string.IsNullOrWhiteSpace(search))
            {
                item.ProductId = 0;
                item.IsUnregistered = false;
                item.DrugCatalogId = null;
                item.UnitName = "";
                item.PackageUnitName = "";
                item.SmallUnitName = "";
                item.UnitsPerPackage = 1;
                item.UnitPrice = 0;

                packagePrices.Remove(item);
                UpdateTotal();
                return;
            }

            Product product =
                FindProductForInvoiceEntry(search, searchByCode);

            if (product == null)
            {
                item.ProductId = 0;
                item.IsUnregistered = true;
                if (searchByCode)
                    item.ProductCode = search;
                else
                    item.ItemName = search;
                item.DrugCatalogId = null;
                item.UnitName = "";
                item.PackageUnitName = "";
                item.SmallUnitName = "";
                item.UnitsPerPackage = 1;
                item.UnitPrice = 0;

                packagePrices.Remove(item);

                UpdateTotal();
                return;
            }

            ApplyProductToInvoiceItem(item, product);
            TryLinkPendingInvoiceBarcode(item, product);
        }

        private void ApplyProductToInvoiceItem(
            PurchaseInvoiceItem item,
            Product product)
        {
            if (item == null || product == null)
                return;

            item.ProductId = product.Id;
            item.IsUnregistered = false;
            item.DrugCatalogId = product.DrugCatalogId;
            item.ProductCode = product.ProductCode ?? "";
            item.ItemName = product.Name ?? "";

            item.PackageUnitName =
                string.IsNullOrWhiteSpace(product.UnitName)
                    ? "وحدة"
                    : product.UnitName.Trim();

            item.SmallUnitName =
                string.IsNullOrWhiteSpace(product.SmallUnitName)
                    ? ""
                    : product.SmallUnitName.Trim();

            item.UnitsPerPackage =
                product.UnitsPerPackage > 0
                    ? product.UnitsPerPackage
                    : 1;

            item.UnitName = item.PackageUnitName;
            item.UnitPrice = product.PurchasePrice;

            packagePrices[item] = product.PurchasePrice;

            UpdateTotal();
        }

        private void TryLinkPendingInvoiceBarcode(
            PurchaseInvoiceItem item,
            Product product)
        {
            if (item == null || product == null)
                return;

            string barcode;

            if (!pendingInvoiceBarcodeLinks.TryGetValue(
                item,
                out barcode))
                return;

            var confirmation = MessageBox.Show(
                "تم اختيار الصنف: " + product.Name +
                "\nيوجد باركود GS1 غير مربوط بهذا الصنف:\n" + barcode +
                "\n\nهل تريد ربط هذا الباركود بالصنف؟",
                "تأكيد ربط الباركود",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirmation != MessageBoxResult.Yes)
            {
                pendingInvoiceBarcodeLinks.Remove(item);
                return;
            }

            try
            {
                productService.LinkInternationalBarcode(
                    currentUserId,
                    product.Id,
                    barcode);

                pendingInvoiceBarcodeLinks.Remove(item);

                MessageBox.Show(
                    "تم ربط الباركود بالصنف بنجاح.",
                    "نجاح",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                pendingInvoiceBarcodeLinks.Remove(item);

                MessageBox.Show(
                    "تعذر ربط الباركود:\n" + ex.Message,
                    "خطأ",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        private void InvoiceRowBarcodeTextBox_KeyDown(
            object sender,
            System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter)
                return;

            e.Handled = true;

            var textBox = sender as TextBox;
            var item = textBox?.DataContext as PurchaseInvoiceItem;

            if (textBox == null || item == null)
                return;

            string scannedValue =
                (textBox.Text ?? "").Trim();

            if (string.IsNullOrWhiteSpace(scannedValue))
                return;

            item.BarcodeInput = scannedValue;

            ProcessInvoiceRowBarcode(item, scannedValue);
        }

        private void ProcessInvoiceRowBarcode(
            PurchaseInvoiceItem item,
            string scannedValue)
        {
            if (item == null ||
                string.IsNullOrWhiteSpace(scannedValue))
                return;

            bool offerBarcodeLink = false;
            GS1BarcodeData barcodeData = null;
            Product matchedProduct = null;
            string parseError = null;

            try
            {
                barcodeData =
                    GS1BarcodeService.Parse(scannedValue);

                if (!string.IsNullOrWhiteSpace(barcodeData.GTIN))
                {
                    int? productId =
                        productService.FindProductIdByBarcode(
                            barcodeData.GTIN);

                    if (productId.HasValue)
                    {
                        matchedProduct = allProducts.FirstOrDefault(
                            p => p.Id == productId.Value);
                    }

                    if (matchedProduct == null)
                    {
                        matchedProduct = allProducts.FirstOrDefault(p =>
                            !string.IsNullOrWhiteSpace(p.Barcode) &&
                            (string.Equals(
                                p.Barcode.Trim(),
                                barcodeData.GTIN,
                                StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(
                                p.Barcode.Trim(),
                                scannedValue,
                                StringComparison.OrdinalIgnoreCase)));
                    }
                }
            }
            catch (Exception ex)
            {
                parseError = ex.Message;
            }

            // دعم الباركود العادي المخزن مباشرة في بيانات الصنف.
            if (matchedProduct == null)
            {
                matchedProduct = allProducts.FirstOrDefault(p =>
                    (!string.IsNullOrWhiteSpace(p.Barcode) &&
                     string.Equals(
                        p.Barcode.Trim(),
                        scannedValue,
                        StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(p.ProductCode) &&
                     string.Equals(
                        p.ProductCode.Trim(),
                        scannedValue,
                        StringComparison.OrdinalIgnoreCase)));
            }

            // الاحتفاظ بباركود GS1 غير المرتبط لعرض خيار ربطه
            // بعد اختيار الصنف يدويًا داخل نفس الصف.
            if (matchedProduct == null &&
                barcodeData != null &&
                barcodeData.IsGS1 &&
                !string.IsNullOrWhiteSpace(barcodeData.GTIN))
            {
                offerBarcodeLink = true;
            }

            if (matchedProduct != null)
            {
                ApplyProductToInvoiceItem(item, matchedProduct);
                pendingInvoiceBarcodeLinks.Remove(item);
            }
            else if (offerBarcodeLink)
            {
                pendingInvoiceBarcodeLinks[item] = barcodeData.GTIN;
            }

            // لا نستبدل البيانات اليدوية إذا لم يرسلها الباركود.
            if (barcodeData != null &&
                !string.IsNullOrWhiteSpace(barcodeData.BatchNumber))
            {
                item.BatchNumber = barcodeData.BatchNumber;
            }

            if (barcodeData != null &&
                barcodeData.ExpiryDate.HasValue)
            {
                item.ExpiryDate = barcodeData.ExpiryDate.Value.Date;
            }

            item.BarcodeInput = "";

            RefreshInvoiceGrid();
            UpdateTotal();

            if (matchedProduct != null)
            {
                MessageBox.Show(
                    "تم التعرف على الصنف داخل الصف: " +
                    matchedProduct.Name +
                    (barcodeData != null &&
                     !string.IsNullOrWhiteSpace(barcodeData.BatchNumber)
                        ? "\nالتشغيلة: " + barcodeData.BatchNumber
                        : "") +
                    (barcodeData != null &&
                     barcodeData.ExpiryDate.HasValue
                        ? "\nالصلاحية: " +
                          barcodeData.ExpiryDate.Value.ToString("yyyy-MM-dd")
                        : ""),
                    "تمت قراءة الباركود",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            else if (barcodeData != null)
            {
                MessageBox.Show(
                    "تمت قراءة بيانات GS1، لكن رقم GTIN غير مرتبط بصنف في النظام. اختر الصنف يدويًا في نفس الصف. تم الاحتفاظ بالتشغيلة والصلاحية إن وُجدتا.",
                    "الصنف غير مربوط",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            else
            {
                MessageBox.Show(
                    "تعذر التعرف على الباركود كصنف معروف." +
                    (string.IsNullOrWhiteSpace(parseError)
                        ? ""
                        : "\nتفاصيل القراءة: " + parseError) +
                    "\nيمكنك اختيار الصنف يدويًا بالكود أو الاسم.",
                    "باركود غير معروف",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            InvoiceItemsGrid.Focus();
        }

        private void UpdateItemUnitPrice(
            PurchaseInvoiceItem item)
        {
            if (item == null)
                return;

            if (!packagePrices.TryGetValue(
                item,
                out double packagePrice))
            {
                return;
            }

            bool buyingSmallUnit =
                !string.IsNullOrWhiteSpace(item.SmallUnitName)
                && string.Equals(
                    (item.UnitName ?? "").Trim(),
                    item.SmallUnitName.Trim(),
                    StringComparison.OrdinalIgnoreCase);

            if (buyingSmallUnit)
            {
                if (item.UnitsPerPackage <= 0)
                {
                    MessageBox.Show(
                        "عدد الوحدات داخل العبوة غير صحيح.",
                        "تنبيه",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return;
                }

                item.UnitPrice =
                    packagePrice / item.UnitsPerPackage;
            }
            else
            {
                item.UnitPrice = packagePrice;
            }
        }

        private void RemoveItemButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            var selectedItem =
                InvoiceItemsGrid.SelectedItem as PurchaseInvoiceItem;

            if (selectedItem == null)
            {
                MessageBox.Show(
                    "اختر الصنف الذي تريد حذفه من الفاتورة.");
                return;
            }

            var result = MessageBox.Show(
                "هل تريد حذف الصنف المحدد بالكامل من الفاتورة؟",
                "تأكيد الحذف",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes)
                return;

            invoiceItems.Remove(selectedItem);
            packagePrices.Remove(selectedItem);
            pendingInvoiceBarcodeLinks.Remove(selectedItem);
            RefreshInvoiceGrid();
            UpdateTotal();
        }

        private void InvoiceItemsGrid_CellEditEnding(
            object sender,
            DataGridCellEditEndingEventArgs e)
        {
            var item =
                e.Row.Item as PurchaseInvoiceItem;

            string columnHeader =
                e.Column.Header == null
                    ? ""
                    : e.Column.Header.ToString();

            bool unitColumn = columnHeader == "الوحدة";
            bool codeColumn = columnHeader == "كود الصنف";

            string editedText = null;

            if (codeColumn)
            {
                var textBox = e.EditingElement as TextBox;

                if (textBox != null)
                    editedText = textBox.Text;
            }

            Dispatcher.BeginInvoke(
                new Action(() =>
                {
                    if (item != null && unitColumn)
                        UpdateItemUnitPrice(item);

                    if (item != null && codeColumn)
                        ResolveInvoiceItemProduct(
                            item,
                            editedText,
                            true);

                    // لا يتم ربط الصنف من النص المكتوب في خانة الاسم.
                    // الربط يتم فقط عند اختيار نتيجة من القائمة.
                    UpdateTotal();
                }),
                DispatcherPriority.Background);
        }

        private void InvoiceItemsGrid_RowEditEnding(
            object sender,
            DataGridRowEditEndingEventArgs e)
        {
            Dispatcher.BeginInvoke(
                new Action(() =>
                {
                    UpdateTotal();
                }),
                DispatcherPriority.Background);
        }
        private void SaveInvoiceButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            InvoiceItemsGrid.CommitEdit(
                DataGridEditingUnit.Cell,
                true);

            InvoiceItemsGrid.CommitEdit(
                DataGridEditingUnit.Row,
                true);

            // وضع الفاتورة الجماعية يبدأ بصف فارغ لتسهيل اللصق.
            // لا نعتبر هذا الصف الفارغ صنفًا غير مربوط عند الحفظ.
            if (bulkEntryMode)
            {
                var emptyPlaceholderRows = invoiceItems
                    .Where(item =>
                        item != null &&
                        item.ProductId <= 0 &&
                        string.IsNullOrWhiteSpace(item.ProductCode) &&
                        string.IsNullOrWhiteSpace(item.ItemName) &&
                        string.IsNullOrWhiteSpace(item.BatchNumber) &&
                        string.IsNullOrWhiteSpace(item.BarcodeInput) &&
                        !item.ExpiryDate.HasValue &&
                        string.IsNullOrWhiteSpace(item.ExpiryDateText) &&
                        string.IsNullOrWhiteSpace(item.UnitName) &&
                        string.IsNullOrWhiteSpace(item.Notes) &&
                        Math.Abs(item.Quantity - 1) < 0.000001 &&
                        item.FreeQuantity == 0 &&
                        item.UnitPrice == 0 &&
                        item.DiscountPercent == 0 &&
                        item.TaxPercent == 0 &&
                        item.IsTaxDeductible != true)
                    .ToList();

                foreach (var emptyRow in emptyPlaceholderRows)
                    invoiceItems.Remove(emptyRow);
            }

            if (SupplierComboBox.SelectedValue == null)
            {
                MessageBox.Show("اختر المورد أولاً.");
                return;
            }

            if (invoiceItems.Count == 0)
            {
                MessageBox.Show(
                    "أضف صنفاً واحداً على الأقل للفاتورة.");
                return;
            }

            if (InvoiceDatePicker.SelectedDate == null)
            {
                MessageBox.Show("حدد تاريخ فاتورة الشراء.");
                return;
            }

            foreach (var item in invoiceItems)
            {
                if (item == null)
                {
                    MessageBox.Show(
                        "يوجد بند غير صالح في الفاتورة.");
                    return;
                }

                if (item.ProductId <= 0)
                {
                    MessageBox.Show(
                        "يوجد صف لم يتم ربطه بصنف صحيح. أدخل كود الصنف أو اختر اسمه من الجدول قبل حفظ الفاتورة.",
                        "صنف غير محدد",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    InvoiceItemsGrid.SelectedItem = item;
                    InvoiceItemsGrid.ScrollIntoView(item);
                    return;
                }

                if (item.Quantity <= 0 ||
                    IsInvalidNumber(item.Quantity) ||
                    !IsWholeNumber(item.Quantity))
                {
                    MessageBox.Show(
                        "توجد كمية مشتراة غير صحيحة في الفاتورة.\n"
                        + "يجب أن تكون عددًا صحيحًا أكبر من صفر.");
                    return;
                }

                if (item.FreeQuantity < 0 ||
                    IsInvalidNumber(item.FreeQuantity) ||
                    !IsWholeNumber(item.FreeQuantity))
                {
                    MessageBox.Show(
                        "توجد كمية مجانية غير صحيحة.\n"
                        + "يجب أن تكون عددًا صحيحًا غير سالب.");
                    return;
                }

                if (item.UnitPrice < 0 ||
                    IsInvalidNumber(item.UnitPrice))
                {
                    MessageBox.Show(
                        "يوجد سعر شراء غير صحيح في الفاتورة.");
                    return;
                }

                if (item.DiscountPercent < 0 ||
                    item.DiscountPercent > 100 ||
                    IsInvalidNumber(item.DiscountPercent))
                {
                    MessageBox.Show(
                        "نسبة الخصم يجب أن تكون بين صفر و100.");
                    return;
                }

                if (item.TaxPercent < 0 ||
                    item.TaxPercent > 100 ||
                    IsInvalidNumber(item.TaxPercent))
                {
                    MessageBox.Show(
                        "نسبة الضريبة يجب أن تكون بين صفر و100.");
                    return;
                }

                if (IsInvalidNumber(item.Total) ||
                    item.Total < 0)
                {
                    MessageBox.Show(
                        "إجمالي أحد الأصناف غير صحيح.");
                    return;
                }

                if (item.ExpiryDate.HasValue &&
                    item.ExpiryDate.Value.Date < DateTime.Today)
                {
                    MessageBox.Show(
                        "يوجد صنف بتاريخ صلاحية منتهٍ.");
                    return;
                }

                if (item.ExpiryDate == null &&
                    FindProductRequiresExpiry(item.ProductId))
                {
                    MessageBox.Show(
                        "يوجد صنف يتطلب تاريخ صلاحية ولم يتم إدخال التاريخ في الفاتورة.");
                    return;
                }
            }

            double invoiceTotal = invoiceItems
                .Where(item => item != null)
                .Sum(item => item.Total);

            string paymentType = GetSelectedPaymentType();
            string paymentMethod = "";
            double paidAmount = 0;

            if (paymentType == "Paid")
            {
                paidAmount = invoiceTotal;
                paymentMethod = GetSelectedPaymentMethod();
            }
            else if (paymentType == "Partial")
            {
                if (!TryReadNumber(PaidAmountTextBox.Text, out paidAmount) ||
                    IsInvalidNumber(paidAmount) ||
                    paidAmount <= 0 ||
                    paidAmount >= invoiceTotal)
                {
                    MessageBox.Show(
                        "في السداد الجزئي، يجب أن يكون المبلغ المدفوع أكبر من صفر وأقل من إجمالي الفاتورة.",
                        "مبلغ السداد غير صحيح",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    PaidAmountTextBox.Focus();
                    PaidAmountTextBox.SelectAll();
                    return;
                }

                paymentMethod = GetSelectedPaymentMethod();
            }

            if (paidAmount > 0 &&
                string.IsNullOrWhiteSpace(paymentMethod))
            {
                MessageBox.Show(
                    "اختر وسيلة الدفع للمبلغ المدفوع.",
                    "وسيلة الدفع مطلوبة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                PaymentMethodComboBox.Focus();
                return;
            }

            int supplierId =
                Convert.ToInt32(SupplierComboBox.SelectedValue);

            var result = MessageBox.Show(
                "إجمالي الفاتورة: "
                + TotalTextBlock.Text
                + "\nنوع السداد: "
                + (paymentType == "Credit"
                    ? "آجل بالكامل"
                    : paymentType == "Paid"
                        ? "نقدي بالكامل"
                        : "سداد جزئي")
                + "\nالمبلغ المدفوع: "
                + paidAmount.ToString("N2", CultureInfo.CurrentCulture)
                + " جنيه"
                + "\nوسيلة الدفع: "
                + (paidAmount > 0 ? paymentMethod : "لا يوجد")
                + "\n\nهل تريد حفظ فاتورة الشراء وإضافة الكميات إلى المخزون؟",
                "تأكيد الحفظ",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes)
                return;

            try
            {
                int invoiceId = purchaseService.SaveInvoice(
                    currentUserId,
                    supplierId,
                    InvoiceDatePicker.SelectedDate.Value,
                    invoiceItems.ToList(),
                    SplitByBatchNumberCheckBox.IsChecked == true,
                    paidAmount,
                    paymentMethod);

                MessageBox.Show(
                    "تم حفظ فاتورة الشراء بنجاح.\nرقم الفاتورة الداخلي: "
                    + invoiceId,
                    "نجاح",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                invoiceItems.Clear();
                packagePrices.Clear();
                pendingInvoiceBarcodeLinks.Clear();
                scannedProductId = null;
                pendingInternationalBarcode = null;
                LinkPendingBarcodeButton.IsEnabled = false;

                InvoiceDatePicker.SelectedDate = DateTime.Today;
                PaymentTypeComboBox.SelectedIndex = 1;
                PaymentMethodComboBox.SelectedIndex = 0;
                PaidAmountTextBox.Text = "0.00";
                UpdatePaymentControls();

                RefreshInvoiceGrid();
                UpdateTotal();

                BatchNumberTextBox.Clear();
                SplitByBatchNumberCheckBox.IsChecked = false;
                QuantityTextBox.Text = "1";
                UnitPriceTextBox.Clear();
                SalePriceTextBox.Clear();
                ExpiryDatePicker.SelectedDate = null;

                ProductComboBox.SelectedIndex = -1;
                ProductComboBox.Text = "";

                PurchaseUnitComboBox.ItemsSource = null;
                PurchaseUnitComboBox.IsEnabled = false;
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("حفظ فاتورة الشراء", ex);
            }
        }

        private bool FindProductRequiresExpiry(int productId)
        {
            Product product = allProducts.Find(
                p => p.Id == productId);

            return product != null &&
                   product.RequiresExpiryDate;
        }

        private bool TryReadNumber(
            string text,
            out double value)
        {
            if (double.TryParse(
                text,
                NumberStyles.Number,
                CultureInfo.CurrentCulture,
                out value))
            {
                return true;
            }

            return double.TryParse(
                text,
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out value);
        }

        private static bool IsInvalidNumber(double value)
        {
            return double.IsNaN(value) ||
                   double.IsInfinity(value);
        }

        private static bool IsWholeNumber(double value)
        {
            return Math.Abs(
                value - Math.Round(
                    value,
                    0,
                    MidpointRounding.AwayFromZero)) < 0.0000001;
        }

        private void RefreshInvoiceGrid()
        {
            // ObservableCollection and PurchaseInvoiceItem notifications update the grid automatically.
            // Avoid Items.Refresh() while the DataGrid is in an AddNew/EditItem transaction.
            InvoiceItemsGrid.UpdateLayout();

            if (invoiceItems.Count > 0)
            {
                PurchaseInvoiceItem lastItem =
                    invoiceItems[invoiceItems.Count - 1];

                InvoiceItemsGrid.ScrollIntoView(lastItem);
            }
        }

        private void UpdateTotal()
        {
            double total = 0;

            foreach (var item in invoiceItems)
            {
                if (item != null)
                    total += item.Total;
            }

            TotalTextBlock.Text =
                total.ToString(
                    "N2",
                    CultureInfo.CurrentCulture)
                + " جنيه";

            if (GetSelectedPaymentType() == "Paid" &&
                PaidAmountTextBox != null)
            {
                PaidAmountTextBox.Text =
                    total.ToString("N2", CultureInfo.CurrentCulture);
            }
        }

        private void PaymentTypeComboBox_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            UpdatePaymentControls();
        }

        private string GetSelectedPaymentType()
        {
            var selectedItem =
                PaymentTypeComboBox == null
                    ? null
                    : PaymentTypeComboBox.SelectedItem as ComboBoxItem;

            return selectedItem == null
                ? "Credit"
                : Convert.ToString(selectedItem.Tag);
        }

        private string GetSelectedPaymentMethod()
        {
            var selectedItem =
                PaymentMethodComboBox == null
                    ? null
                    : PaymentMethodComboBox.SelectedItem as ComboBoxItem;

            return selectedItem == null
                ? ""
                : Convert.ToString(selectedItem.Tag);
        }

        private void UpdatePaymentControls()
        {
            if (PaymentTypeComboBox == null ||
                PaidAmountTextBox == null ||
                PaymentMethodComboBox == null)
            {
                return;
            }

            string paymentType = GetSelectedPaymentType();
            bool paymentRequired =
                paymentType == "Paid" ||
                paymentType == "Partial";

            PaidAmountTextBox.IsEnabled =
                paymentType == "Partial";

            PaymentMethodComboBox.IsEnabled =
                paymentRequired;

            if (paymentType == "Credit")
            {
                PaidAmountTextBox.Text = "0.00";
            }
            else if (paymentType == "Paid")
            {
                double total = invoiceItems == null
                    ? 0
                    : invoiceItems.Where(item => item != null)
                        .Sum(item => item.Total);

                PaidAmountTextBox.Text =
                    total.ToString("N2", CultureInfo.CurrentCulture);
            }
        }

        private void CloseButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            Close();
        }
    }
}