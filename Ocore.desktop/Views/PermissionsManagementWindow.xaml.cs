using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ocore.desktop.Models;
using Ocore.desktop.Services;

namespace Ocore.desktop.Views
{
    public partial class PermissionsManagementWindow : Window
    {
        private readonly PermissionService permissionService;
        private readonly UserService userService;
        private readonly int currentUserId;
        private readonly List<CheckBox> permissionCheckBoxes;
        private bool isLoading;

        private sealed class UserChoice
        {
            public int Id { get; set; }
            public string DisplayName { get; set; }
            public string Role { get; set; }
        }

        public PermissionsManagementWindow()
            : this(GetManagerUserId())
        {
        }

        private static int GetManagerUserId()
        {
            var users = new UserService().GetAllUsers();
            var manager = users.FirstOrDefault(u =>
                string.Equals(u.Role, "Manager",
                    StringComparison.OrdinalIgnoreCase));
            return manager == null ? 0 : manager.Id;
        }

        public PermissionsManagementWindow(int userId)
        {
            InitializeComponent();

            currentUserId = userId;
            permissionService = new PermissionService();
            userService = new UserService();
            permissionCheckBoxes = new List<CheckBox>();

            ManagementModeComboBox.SelectionChanged +=
                ManagementModeComboBox_SelectionChanged;
            RoleComboBox.SelectionChanged += RoleComboBox_SelectionChanged;
            UserComboBox.SelectionChanged += UserComboBox_SelectionChanged;

            LoadUsers();
            UpdateMode();
            LoadRolePermissions();
        }

        private string GetSelectedRole()
        {
            ComboBoxItem item = RoleComboBox.SelectedItem as ComboBoxItem;
            return item == null ? null : item.Tag?.ToString();
        }

        private string GetSelectedMode()
        {
            ComboBoxItem item =
                ManagementModeComboBox.SelectedItem as ComboBoxItem;
            return item == null ? "Role" : item.Tag?.ToString();
        }

        private UserChoice GetSelectedUser()
        {
            return UserComboBox.SelectedItem as UserChoice;
        }

        private void LoadUsers()
        {
            var choices = userService.GetAllUsers()
                .Where(u => u.IsActive && !string.Equals(
                    u.Role, "Manager", StringComparison.OrdinalIgnoreCase))
                .Select(u => new UserChoice
                {
                    Id = u.Id,
                    DisplayName = u.FullName + " (" + u.Username + ")",
                    Role = u.Role
                })
                .ToList();

            UserComboBox.ItemsSource = choices;
            if (choices.Count > 0)
                UserComboBox.SelectedIndex = 0;
        }

        private void UpdateMode()
        {
            bool userMode = GetSelectedMode() == "User";
            RoleSelectorPanel.Visibility =
                userMode ? Visibility.Collapsed : Visibility.Visible;
            UserSelectorPanel.Visibility =
                userMode ? Visibility.Visible : Visibility.Collapsed;

            PermissionsHeaderText.Text = userMode
                ? "الصلاحيات الفعلية للمستخدم المحدد"
                : "صلاحيات الدور المحدد";

            PermissionsHintText.Text = userMode
                ? "كل صلاحية لها حالتان فقط: أخضر مسموح أو أحمر ممنوع. إذا لم تغيّر صلاحية المستخدم، تظل صلاحية دوره هي المعتمدة تلقائيًا."
                : "كل صلاحية لها حالتان فقط: أخضر مسموح أو أحمر ممنوع.";

            SavePermissionsButton.IsEnabled =
                !userMode || GetSelectedUser() != null;
        }

        private void LoadRolePermissions()
        {
            if (isLoading)
                return;

            string mode = GetSelectedMode();
            string role;

            if (mode == "User")
            {
                UserChoice selectedUser = GetSelectedUser();
                if (selectedUser == null)
                {
                    ClearPermissions();
                    SavePermissionsButton.IsEnabled = false;
                    return;
                }

                role = selectedUser.Role;
            }
            else
            {
                role = GetSelectedRole();
            }

            if (string.IsNullOrWhiteSpace(role))
            {
                ClearPermissions();
                return;
            }

            isLoading = true;
            try
            {
                ClearPermissions();

                var allPermissions = permissionService.GetAllPermissions();
                var roleAllowed = new HashSet<string>(
                    permissionService.GetPermissions(role),
                    StringComparer.OrdinalIgnoreCase);

                Dictionary<string, bool> overrides =
                    mode == "User"
                        ? permissionService.GetUserPermissionOverrides(
                            GetSelectedUser().Id)
                        : new Dictionary<string, bool>(
                            StringComparer.OrdinalIgnoreCase);

                var groups = new Dictionary<string, StackPanel>(
                    StringComparer.OrdinalIgnoreCase);

                foreach (PermissionItem permission in allPermissions)
                {
                    if (!groups.ContainsKey(permission.PermissionGroup))
                    {
                        var groupPanel = new StackPanel();
                        var groupBox = new GroupBox
                        {
                            Header = permission.PermissionGroup,
                            Content = groupPanel,
                            Margin = new Thickness(0, 0, 0, 12),
                            Padding = new Thickness(10),
                            FontSize = 15,
                            FontWeight = FontWeights.Bold
                        };

                        groups.Add(permission.PermissionGroup, groupPanel);
                        PermissionsPanel.Children.Add(groupBox);
                    }

                    bool isAllowed = roleAllowed.Contains(permission.PermissionCode);
                    if (mode == "User" &&
                        overrides.TryGetValue(permission.PermissionCode, out bool individualValue))
                        isAllowed = individualValue;

                    bool protectedManagerPermission =
                        mode == "Role" &&
                        string.Equals(role, "Manager",
                            StringComparison.OrdinalIgnoreCase) &&
                        IsProtectedManagerPermission(permission.PermissionCode);

                    var checkBox = new CheckBox
                    {
                        Content = permission.PermissionName,
                        Tag = permission.PermissionCode,
                        IsThreeState = false,
                        IsChecked = isAllowed,
                        IsEnabled = !protectedManagerPermission,
                        Style = (Style)FindResource("PermissionCheckBoxStyle"),
                        Margin = new Thickness(5, 5, 5, 5),
                        Padding = new Thickness(0),
                        Background = isAllowed
                            ? new SolidColorBrush(Color.FromRgb(22, 134, 83))
                            : new SolidColorBrush(Color.FromRgb(200, 75, 75)),
                        ToolTip = isAllowed
                            ? "مسموح - اضغط للتغيير إلى ممنوع"
                            : "ممنوع - اضغط للتغيير إلى مسموح"
                    };

                    checkBox.Checked += PermissionCheckBox_StateChanged;
                    checkBox.Unchecked += PermissionCheckBox_StateChanged;

                    groups[permission.PermissionGroup].Children.Add(checkBox);
                    permissionCheckBoxes.Add(checkBox);
                }

                SavePermissionsButton.IsEnabled = true;
            }
            finally
            {
                isLoading = false;
            }
        }

        private static bool IsProtectedManagerPermission(string permission)
        {
            return permission == "Users.View" ||
                   permission == "Users.Create" ||
                   permission == "Users.Edit" ||
                   permission == "Permissions.Manage" ||
                   permission == "Backup.Create" ||
                   permission == "Backup.Restore";
        }

        private void PermissionCheckBox_StateChanged(object sender, RoutedEventArgs e)
        {
            var checkBox = sender as CheckBox;
            if (checkBox == null)
                return;

            bool allowed = checkBox.IsChecked == true;
            checkBox.Background = allowed
                ? new SolidColorBrush(Color.FromRgb(22, 134, 83))
                : new SolidColorBrush(Color.FromRgb(200, 75, 75));

            checkBox.ToolTip = allowed
                ? "مسموح - اضغط للتغيير إلى ممنوع"
                : "ممنوع - اضغط للتغيير إلى مسموح";
        }

        private void ClearPermissions()
        {
            PermissionsPanel.Children.Clear();
            permissionCheckBoxes.Clear();
        }

        private void ManagementModeComboBox_SelectionChanged(
            object sender, SelectionChangedEventArgs e)
        {
            UpdateMode();
            LoadRolePermissions();
        }

        private void RoleComboBox_SelectionChanged(
            object sender, SelectionChangedEventArgs e)
        {
            if (GetSelectedMode() == "Role")
                LoadRolePermissions();
        }

        private void UserComboBox_SelectionChanged(
            object sender, SelectionChangedEventArgs e)
        {
            if (GetSelectedMode() == "User")
                LoadRolePermissions();
        }

        private void SavePermissions_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (GetSelectedMode() == "User")
                {
                    UserChoice selectedUser = GetSelectedUser();
                    if (selectedUser == null)
                    {
                        MessageBox.Show("اختر المستخدم أولاً.");
                        return;
                    }

                    var overrides = new Dictionary<string, bool>(
                        StringComparer.OrdinalIgnoreCase);

                    foreach (CheckBox checkBox in permissionCheckBoxes)
                    {
                        string code = checkBox.Tag?.ToString();
                        if (!string.IsNullOrWhiteSpace(code))
                            overrides[code] = checkBox.IsChecked == true;
                    }

                    permissionService.SaveUserPermissionOverrides(
                        currentUserId, selectedUser.Id, overrides);
                }
                else
                {
                    string role = GetSelectedRole();
                    if (string.IsNullOrWhiteSpace(role))
                    {
                        MessageBox.Show("اختر الدور أولاً.");
                        return;
                    }

                    var allowedPermissions = permissionCheckBoxes
                        .Where(c => c.IsChecked == true)
                        .Select(c => c.Tag.ToString())
                        .ToList();

                    permissionService.SaveRolePermissions(
                        role, allowedPermissions);
                }

                MessageBox.Show(
                    "تم حفظ الصلاحيات بنجاح.",
                    "O CORE",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                LoadRolePermissions();
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("حفظ الصلاحيات", ex);
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
