using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Ocore.desktop.Models;
using Ocore.desktop.Services;

namespace Ocore.desktop.Views
{
    public partial class SupplierAccountWindow : Window
    {
        private readonly int currentUserId;
        private readonly Supplier supplier;
        private readonly SupplierAccountService accountService;

        public SupplierAccountWindow(int userId, Supplier selectedSupplier)
        {
            if (selectedSupplier == null)
                throw new ArgumentNullException("selectedSupplier");
            InitializeComponent();
            currentUserId = userId;
            supplier = selectedSupplier;
            accountService = new SupplierAccountService();
            SupplierNameTextBlock.Text = "حساب المورد: " + (supplier.Name ?? string.Empty);
            LoadAccount();
        }

        private void LoadAccount()
        {
            try
            {
                double balance = accountService.GetSupplierBalance(currentUserId, supplier.Id);
                List<SupplierAccountService.StatementRow> rows = accountService.GetStatement(
                    currentUserId, supplier.Id, FromDatePicker.SelectedDate, ToDatePicker.SelectedDate);

                BalanceTextBlock.Text = Math.Abs(balance).ToString("N2") + " ج.م";
                if (balance > 0.005)
                {
                    BalanceStatusTextBlock.Text = "مستحق للمورد على الصيدلية";
                    BalanceTextBlock.Foreground = new SolidColorBrush(Color.FromRgb(183, 65, 55));
                }
                else if (balance < -0.005)
                {
                    BalanceStatusTextBlock.Text = "رصيد مقدم / مستحق للصيدلية";
                    BalanceTextBlock.Foreground = new SolidColorBrush(Color.FromRgb(22, 134, 93));
                }
                else
                {
                    BalanceStatusTextBlock.Text = "الحساب متوازن";
                    BalanceTextBlock.Foreground = new SolidColorBrush(Color.FromRgb(24, 63, 54));
                }

                TotalCreditTextBlock.Text = rows.Sum(row => row.Credit).ToString("N2") + " ج.م";
                TotalDebitTextBlock.Text = rows.Sum(row => row.Debit).ToString("N2") + " ج.م";
                StatementDataGrid.ItemsSource = null;
                StatementDataGrid.ItemsSource = rows;
            }
            catch (UnauthorizedAccessException ex)
            {
                MessageBox.Show(ex.Message, "الصلاحيات", MessageBoxButton.OK, MessageBoxImage.Warning);
                Close();
            }
            catch (ArgumentException ex)
            {
                MessageBox.Show(ex.Message, "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("تحميل حساب المورد", ex);
            }
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            if (FromDatePicker.SelectedDate.HasValue && ToDatePicker.SelectedDate.HasValue &&
                FromDatePicker.SelectedDate.Value.Date > ToDatePicker.SelectedDate.Value.Date)
            {
                MessageBox.Show("تاريخ البداية يجب أن يكون قبل تاريخ النهاية.", "تنبيه",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            LoadAccount();
        }

        private void ShowAllButton_Click(object sender, RoutedEventArgs e)
        {
            FromDatePicker.SelectedDate = null;
            ToDatePicker.SelectedDate = null;
            LoadAccount();
        }
    }
}