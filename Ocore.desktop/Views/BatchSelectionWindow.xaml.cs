
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ocore.desktop.Models;

namespace Ocore.desktop.Views
{
    public partial class BatchSelectionWindow : Window
    {
        private const double QuantityEpsilon = 0.000001;

        private readonly double requiredQuantity;

        private readonly ObservableCollection<SaleInvoiceBatchAllocation>
            availableBatchAllocations;

        private int previouslySelectedBatchId;
        private bool isUntrackedProduct;

        public List<SaleInvoiceBatchAllocation> ConfirmedAllocations
        {
            get;
            private set;
        }

        public BatchSelectionWindow(
            SaleInvoiceItem invoiceItem,
            List<ProductBatch> availableBatches)
        {
            InitializeComponent();

            if (invoiceItem == null)
                throw new ArgumentNullException(nameof(invoiceItem));

            requiredQuantity = invoiceItem.PackageQuantity;
            isUntrackedProduct = availableBatches != null && availableBatches.Count > 0 &&
                availableBatches.All(batch => batch != null && batch.IsUntrackedProduct);

            availableBatchAllocations =
                new ObservableCollection<SaleInvoiceBatchAllocation>();

            ProductNameText.Text = invoiceItem.ItemName;

            RequiredQuantityText.Text =
                requiredQuantity.ToString("0.###");

            SummaryRequiredText.Text =
                requiredQuantity.ToString("0.###");

            previouslySelectedBatchId = 0;

            if (invoiceItem.BatchAllocations != null && invoiceItem.BatchAllocations.Count > 0)
                previouslySelectedBatchId = invoiceItem.BatchAllocations
                    .Where(a => a != null && a.BatchId > 0).Select(a => a.BatchId).FirstOrDefault();

            BuildAvailableBatches(availableBatches);

            BatchesDataGrid.ItemsSource =
                availableBatchAllocations;

            UpdateSummary();

            Loaded += BatchSelectionWindow_Loaded;
        }




        private void BatchSelectionWindow_Loaded(
            object sender,
            RoutedEventArgs e)
        {
            SaleInvoiceBatchAllocation targetBatch = null;

            if (previouslySelectedBatchId > 0)
            {
                targetBatch = availableBatchAllocations.FirstOrDefault(x =>
                    x.BatchId == previouslySelectedBatchId ||
                    (x.GroupAllocations != null &&
                     x.GroupAllocations.Any(b => b.BatchId == previouslySelectedBatchId)));
            }

            // لا نحدد تاريخ صلاحية تلقائيًا للصنف المتتبع؛ يجب أن يختاره المستخدم.
            if (targetBatch == null && isUntrackedProduct && availableBatchAllocations.Count > 0)
                targetBatch = availableBatchAllocations[0];

            if (targetBatch != null)
            {
                BatchesDataGrid.SelectedItem = targetBatch;
                if (BatchesDataGrid.Columns.Count > 0)
                {
                    BatchesDataGrid.CurrentCell = new DataGridCellInfo(targetBatch, BatchesDataGrid.Columns[0]);
                    BatchesDataGrid.ScrollIntoView(targetBatch, BatchesDataGrid.Columns[0]);
                }
            }
            else
            {
                BatchesDataGrid.SelectedItem = null;
            }

            UpdateSummary();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (targetBatch == null)
                    return;

                BatchesDataGrid.UpdateLayout();
                BatchesDataGrid.Focus();

                if (BatchesDataGrid.Columns.Count > 0)
                {
                    DataGridRow row = BatchesDataGrid.ItemContainerGenerator
                        .ContainerFromItem(targetBatch) as DataGridRow;
                    if (row != null)
                    {
                        FrameworkElement cellContent = BatchesDataGrid.Columns[0].GetCellContent(targetBatch);
                        DataGridCell cell = cellContent?.Parent as DataGridCell;
                        if (cell != null)
                        {
                            BatchesDataGrid.CurrentCell = new DataGridCellInfo(targetBatch, BatchesDataGrid.Columns[0]);
                            cell.Focus();
                            Keyboard.Focus(cell);
                            return;
                        }
                    }
                }

                Keyboard.Focus(BatchesDataGrid);
            }), System.Windows.Threading.DispatcherPriority.ContextIdle);
        }

        private void BuildAvailableBatches(List<ProductBatch> availableBatches)
        {
            var ids = new HashSet<int>();
            if (availableBatches == null)
                return;

            var batches = availableBatches.Where(b => b != null && b.Id > 0 &&
                ids.Add(b.Id) && IsFinite(b.Quantity) && b.Quantity > QuantityEpsilon)
                .OrderBy(b => b.Id).ToList();

            if (isUntrackedProduct)
            {
                if (batches.Any(b => !b.IsUntrackedProduct ||
                    !string.IsNullOrWhiteSpace(b.BatchNumber) ||
                    !string.IsNullOrWhiteSpace(b.ExpiryDate) || !b.SalePrice.HasValue))
                    return;

                foreach (var group in batches.GroupBy(b => Math.Round(b.SalePrice.Value, 6))
                    .OrderBy(g => g.Min(b => b.Id)))
                {
                    var members = group.OrderBy(b => b.Id).Select(CreateAllocation).ToList();
                    availableBatchAllocations.Add(new SaleInvoiceBatchAllocation
                    {
                        BatchId = 0,
                        BatchNumber = "مجموعة سعر (" + members.Count + " تشغيلة)",
                        ExpiryDate = "غير متتبع",
                        SalePrice = group.First().SalePrice,
                        AvailableQuantity = members.Sum(m => m.AvailableQuantity),
                        IsUntrackedGroup = true,
                        GroupAllocations = members
                    });
                }
                return;
            }

            // التجميع للعرض والاختيار حسب تاريخ الصلاحية فقط.
            // كل Batch أصلي يظل مستقلًا داخل GroupAllocations.
            foreach (var group in batches
                .GroupBy(b => NormalizeExpiryDate(b.ExpiryDate), StringComparer.Ordinal)
                .OrderBy(g => string.IsNullOrEmpty(g.Key) ? 1 : 0)
                .ThenBy(g => g.Key, StringComparer.Ordinal))
            {
                var members = group.OrderBy(b => b.Id).Select(CreateAllocation).ToList();
                bool samePrice = HaveSameSalePrice(members);

                availableBatchAllocations.Add(new SaleInvoiceBatchAllocation
                {
                    BatchId = 0,
                    BatchNumber = "مجموعة الصلاحية (" + members.Count + " تشغيلة)",
                    ExpiryDate = string.IsNullOrEmpty(group.Key) ? "بدون تاريخ صلاحية" : group.Key,
                    SalePrice = samePrice ? members[0].SalePrice : null,
                    AvailableQuantity = members.Sum(m => m.AvailableQuantity),
                    IsExpiryGroup = true,
                    GroupAllocations = members
                });
            }
        }

        private static SaleInvoiceBatchAllocation CreateAllocation(ProductBatch batch)
        {
            return new SaleInvoiceBatchAllocation
            {
                BatchId = batch.Id,
                BatchNumber = batch.BatchNumber,
                ExpiryDate = batch.ExpiryDate,
                SalePrice = batch.SalePrice,
                AvailableQuantity = batch.Quantity,
                AllocatedQuantity = 0
            };
        }

        private static string NormalizeExpiryDate(string expiryDate)
        {
            return string.IsNullOrWhiteSpace(expiryDate) ? string.Empty : expiryDate.Trim();
        }

        private static bool HaveSameSalePrice(IList<SaleInvoiceBatchAllocation> allocations)
        {
            if (allocations == null || allocations.Count == 0)
                return false;

            double? firstPrice = allocations[0].SalePrice;
            return allocations.All(a => a != null &&
                a.SalePrice.HasValue == firstPrice.HasValue &&
                (!firstPrice.HasValue ||
                 Math.Abs(a.SalePrice.Value - firstPrice.Value) <= QuantityEpsilon));
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) &&
                   !double.IsInfinity(value);
        }

        private static bool TryGetExpiryDate(
            string expiryDate,
            out DateTime parsedDate)
        {
            parsedDate = DateTime.MinValue;

            if (string.IsNullOrWhiteSpace(expiryDate) || string.Equals(expiryDate.Trim(), "بدون تاريخ صلاحية", StringComparison.Ordinal))
                return false;

            return DateTime.TryParseExact(
                expiryDate.Trim(),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out parsedDate);
        }

        private static bool IsExpiredOrInvalid(
            string expiryDate)
        {
            // عدم وجود تاريخ صلاحية يعني أن الصنف بلا صلاحية،
            // وبالتالي لا يمنع بيعه.
            if (string.IsNullOrWhiteSpace(expiryDate) || string.Equals(expiryDate.Trim(), "بدون تاريخ صلاحية", StringComparison.Ordinal))
                return false;

            DateTime parsedDate;

            if (!TryGetExpiryDate(expiryDate, out parsedDate))
                return true;

            // البيع مسموح في يوم انتهاء الصلاحية نفسه.
            return parsedDate.Date < DateTime.Today;
        }

        private SaleInvoiceBatchAllocation GetSelectedBatch()
        {
            return BatchesDataGrid.SelectedItem
                as SaleInvoiceBatchAllocation;
        }

        private void UpdateSummary()
        {
            SaleInvoiceBatchAllocation selected = GetSelectedBatch();
            SummaryRequiredText.Text = requiredQuantity.ToString("0.###");

            if (selected == null)
            {
                SummaryAllocatedText.Text = "0";
                RemainingQuantityText.Text = requiredQuantity.ToString("0.###");
                AllocationStatusText.Text = "اختر تاريخ الصلاحية أو مجموعة السعر";
                AllocationStatusText.Foreground = Brushes.DarkOrange;
                return;
            }

            SummaryAllocatedText.Text = requiredQuantity.ToString("0.###");
            RemainingQuantityText.Text = "0";

            if (!IsFinite(requiredQuantity) || requiredQuantity <= 0)
            {
                AllocationStatusText.Text = "الكمية المطلوبة غير صحيحة";
                AllocationStatusText.Foreground = Brushes.DarkRed;
                return;
            }

            if (!IsFinite(selected.AvailableQuantity) || selected.AvailableQuantity < 0)
            {
                AllocationStatusText.Text = "الرصيد المتاح غير صحيح";
                AllocationStatusText.Foreground = Brushes.DarkRed;
                return;
            }

            if (!selected.IsUntrackedGroup && IsExpiredOrInvalid(selected.ExpiryDate))
            {
                AllocationStatusText.Text = "مجموعة الصلاحية منتهية أو تاريخها غير صحيح";
                AllocationStatusText.Foreground = Brushes.DarkRed;
                return;
            }

            if (selected.IsExpiryGroup &&
                (selected.GroupAllocations == null || !HaveSameSalePrice(selected.GroupAllocations)))
            {
                AllocationStatusText.Text = "أسعار البيع مختلفة داخل هذا التاريخ؛ لا يمكن جمعها في اختيار واحد";
                AllocationStatusText.Foreground = Brushes.DarkRed;
                return;
            }

            if (requiredQuantity > selected.AvailableQuantity + QuantityEpsilon)
            {
                AllocationStatusText.Text = "الرصيد المتاح غير كافٍ";
                AllocationStatusText.Foreground = Brushes.DarkRed;
                return;
            }

            AllocationStatusText.Text = selected.IsUntrackedGroup
                ? "مجموعة السعر جاهزة للاختيار"
                : selected.IsExpiryGroup
                    ? "تاريخ الصلاحية جاهز؛ سيتم توزيع الكمية على تشغيلاته"
                    : "التشغيلة جاهزة للاختيار";
            AllocationStatusText.Foreground = Brushes.ForestGreen;
        }

        private bool ValidateSelectedBatch(
            SaleInvoiceBatchAllocation selected,
            out string errorMessage)
        {
            errorMessage = string.Empty;

            if (selected == null)
            {
                errorMessage = "اختر تاريخ الصلاحية أو مجموعة السعر من الجدول أولاً.";
                return false;
            }

            if (!IsFinite(requiredQuantity) || requiredQuantity <= 0)
            {
                errorMessage = "الكمية المطلوبة للصنف غير صحيحة.";
                return false;
            }

            if (selected.IsUntrackedGroup)
            {
                if (!isUntrackedProduct || selected.GroupAllocations == null ||
                    selected.GroupAllocations.Count == 0 || !selected.SalePrice.HasValue ||
                    selected.GroupAllocations.Any(b => b == null || b.BatchId <= 0 ||
                        !b.SalePrice.HasValue ||
                        Math.Abs(b.SalePrice.Value - selected.SalePrice.Value) > QuantityEpsilon ||
                        !IsFinite(b.AvailableQuantity) || b.AvailableQuantity < 0 ||
                        !string.IsNullOrWhiteSpace(b.BatchNumber) ||
                        !string.IsNullOrWhiteSpace(b.ExpiryDate)))
                {
                    errorMessage = "بيانات مجموعة السعر غير صحيحة أو تحتوي على أسعار مختلفة.";
                    return false;
                }
            }
            else if (selected.IsExpiryGroup)
            {
                string expectedExpiry = selected.ExpiryDate == "بدون تاريخ صلاحية"
                    ? string.Empty
                    : NormalizeExpiryDate(selected.ExpiryDate);

                if (isUntrackedProduct || selected.BatchId != 0 ||
                    selected.GroupAllocations == null || selected.GroupAllocations.Count == 0 ||
                    selected.GroupAllocations.Any(b => b == null || b.BatchId <= 0 ||
                        b.IsUntrackedProduct ||
                        !string.Equals(NormalizeExpiryDate(b.ExpiryDate), expectedExpiry, StringComparison.Ordinal) ||
                        !IsFinite(b.AvailableQuantity) || b.AvailableQuantity <= 0) ||
                    !HaveSameSalePrice(selected.GroupAllocations))
                {
                    errorMessage = "بيانات مجموعة تاريخ الصلاحية غير صحيحة أو تحتوي على أسعار بيع مختلفة.";
                    return false;
                }
            }
            else if (selected.BatchId <= 0)
            {
                errorMessage = "بيانات التشغيلة المختارة غير صحيحة.";
                return false;
            }

            if (!IsFinite(selected.AvailableQuantity) || selected.AvailableQuantity < 0)
            {
                errorMessage = "الرصيد المتاح للتشغيلة غير صحيح.";
                return false;
            }

            if (!selected.IsUntrackedGroup && IsExpiredOrInvalid(selected.ExpiryDate))
            {
                errorMessage = "لا يمكن البيع من مجموعة/تشغيلة منتهية الصلاحية أو تاريخ صلاحيتها غير صحيح.\n\n" +
                    "الصلاحية: " + selected.ExpiryDate;
                return false;
            }

            if (requiredQuantity > selected.AvailableQuantity + QuantityEpsilon)
            {
                errorMessage = "الكمية المطلوبة أكبر من الرصيد المتاح.\n\n" +
                    "الكمية المطلوبة: " + requiredQuantity.ToString("0.###") +
                    "\nالرصيد المتاح: " + selected.AvailableQuantity.ToString("0.###");
                return false;
            }

            return true;
        }

        private void BatchesDataGrid_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            UpdateSummary();
        }

        private void ConfirmButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            SaleInvoiceBatchAllocation selected = GetSelectedBatch();
            string errorMessage;

            if (!ValidateSelectedBatch(selected, out errorMessage))
            {
                MessageBox.Show(errorMessage, "اختيار التشغيلة",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                UpdateSummary();
                return;
            }

            ConfirmedAllocations = new List<SaleInvoiceBatchAllocation>();

            if (selected.IsUntrackedGroup || selected.IsExpiryGroup)
            {
                double remaining = requiredQuantity;

                // التوزيع داخل المجموعة حسب رقم السجل، وليس باختيار تاريخ انتهاء تلقائي.
                foreach (var batch in selected.GroupAllocations.OrderBy(x => x.BatchId))
                {
                    double take = Math.Min(batch.AvailableQuantity, remaining);
                    if (take > QuantityEpsilon)
                    {
                        ConfirmedAllocations.Add(new SaleInvoiceBatchAllocation
                        {
                            BatchId = batch.BatchId,
                            BatchNumber = batch.BatchNumber,
                            ExpiryDate = batch.ExpiryDate,
                            SalePrice = batch.SalePrice,
                            AvailableQuantity = batch.AvailableQuantity,
                            AllocatedQuantity = take
                        });
                    }

                    remaining = Math.Max(0, remaining - take);
                    if (remaining <= QuantityEpsilon)
                        break;
                }

                if (remaining > QuantityEpsilon)
                {
                    ConfirmedAllocations = null;
                    MessageBox.Show("تعذر توزيع الكمية كاملة على التشغيلات التابعة للمجموعة.",
                        "توزيع التشغيلات", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }
            else
            {
                ConfirmedAllocations.Add(new SaleInvoiceBatchAllocation
                {
                    BatchId = selected.BatchId,
                    BatchNumber = selected.BatchNumber,
                    ExpiryDate = selected.ExpiryDate,
                    SalePrice = selected.SalePrice,
                    AvailableQuantity = selected.AvailableQuantity,
                    AllocatedQuantity = requiredQuantity
                });
            }

            DialogResult = true;
            Close();
        }

        private void CancelButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            ConfirmedAllocations = null;

            DialogResult = false;
            Close();
        }

        private void Window_PreviewKeyDown(
            object sender,
            KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;

                ConfirmedAllocations = null;
                DialogResult = false;
                Close();

                return;
            }

            if (e.Key == Key.Enter)
            {
                e.Handled = true;

                ConfirmButton_Click(
                    sender,
                    new RoutedEventArgs(Button.ClickEvent));
            }
        }
    }
}
