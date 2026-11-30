using System;
using System.Collections.Generic;
using System.Data.SQLite;
using Ocore.desktop.Data;
using Ocore.desktop.Models;

namespace Ocore.desktop.Services
{
    public class PermissionService
    {
        private readonly DatabaseManager databaseManager;
        private readonly AuditService auditService;

        private static readonly HashSet<string> ProtectedManagerPermissions =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Users.View",
                "Users.Create",
                "Users.Edit",
                "Permissions.Manage",
                "Backup.Create",
                "Backup.Restore"
            };

        private string ConnectionString
        {
            get
            {
                return "Data Source=" + databaseManager.GetDatabasePath() + ";Version=3;";
            }
        }

        public PermissionService()
        {
            databaseManager = new DatabaseManager();
            databaseManager.InitializeDatabase();
            auditService = new AuditService();
        }

        // فحص صلاحية الدور الافتراضية.
        // الصلاحيات المحمية لمدير النظام تظل مفعلة دائمًا.
        public bool HasPermission(string role, string permission)
        {
            if (string.IsNullOrWhiteSpace(role) ||
                string.IsNullOrWhiteSpace(permission))
                return false;

            if (IsManager(role) && IsProtectedManagerPermission(permission))
                return true;

            const string sql = @"
SELECT COUNT(*)
FROM RolePermissions rp
INNER JOIN Roles r ON r.Id = rp.RoleId
INNER JOIN Permissions p ON p.Id = rp.PermissionId
WHERE r.RoleCode = @Role
  AND p.PermissionCode = @Permission
  AND rp.IsAllowed = 1;";

            using (var connection = new SQLiteConnection(ConnectionString))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();
                command.Parameters.AddWithValue("@Role", role);
                command.Parameters.AddWithValue("@Permission", permission);
                return Convert.ToInt32(command.ExecuteScalar()) > 0;
            }
        }

        // فحص الصلاحية النهائية للمستخدم:
        // التخصيص الفردي له الأولوية، وعدم وجوده يعني الرجوع للدور.
        public bool HasPermission(int userId, string permission)
        {
            if (userId <= 0 || string.IsNullOrWhiteSpace(permission))
                return false;

            string role;

            using (var connection = new SQLiteConnection(ConnectionString))
            {
                connection.Open();

                using (var command = new SQLiteCommand(@"
SELECT Role
FROM Users
WHERE Id = @UserId AND IsActive = 1
LIMIT 1;", connection))
                {
                    command.Parameters.AddWithValue("@UserId", userId);
                    object value = command.ExecuteScalar();

                    if (value == null || value == DBNull.Value)
                        return false;

                    role = value.ToString();
                }

                if (IsManager(role) && IsProtectedManagerPermission(permission))
                    return true;

                const string overrideSql = @"
SELECT up.IsAllowed
FROM UserPermissions up
INNER JOIN Permissions p ON p.Id = up.PermissionId
WHERE up.UserId = @UserId
  AND p.PermissionCode = @Permission
LIMIT 1;";

                using (var command = new SQLiteCommand(overrideSql, connection))
                {
                    command.Parameters.AddWithValue("@UserId", userId);
                    command.Parameters.AddWithValue("@Permission", permission);
                    object value = command.ExecuteScalar();

                    if (value != null && value != DBNull.Value)
                        return Convert.ToInt32(value) == 1;
                }
            }

            return HasPermission(role, permission);
        }

        private static bool IsManager(string role)
        {
            return string.Equals(
                role, "Manager", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsProtectedManagerPermission(string permission)
        {
            return ProtectedManagerPermissions.Contains(permission);
        }

        // جلب الصلاحيات المفعلة لدور معين.
        public IEnumerable<string> GetPermissions(string role)
        {
            var result = new List<string>();

            if (string.IsNullOrWhiteSpace(role))
                return result;

            const string sql = @"
SELECT p.PermissionCode
FROM RolePermissions rp
INNER JOIN Roles r ON r.Id = rp.RoleId
INNER JOIN Permissions p ON p.Id = rp.PermissionId
WHERE r.RoleCode = @Role
  AND rp.IsAllowed = 1
ORDER BY p.PermissionCode;";

            using (var connection = new SQLiteConnection(ConnectionString))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();
                command.Parameters.AddWithValue("@Role", role);

                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                        result.Add(reader["PermissionCode"].ToString());
                }
            }

            // حتى لو كانت قاعدة قديمة أو ناقصة، لا نخفي صلاحيات المدير المحمية.
            if (IsManager(role))
            {
                foreach (string permission in ProtectedManagerPermissions)
                {
                    if (!result.Contains(permission))
                        result.Add(permission);
                }
            }

            return result;
        }

        public bool CanManageUsers(string role)
        {
            return HasPermission(role, "Users.View") &&
                   HasPermission(role, "Users.Create");
        }

        public bool CanManageUsers(int userId)
        {
            return HasPermission(userId, "Users.View") &&
                   HasPermission(userId, "Users.Create");
        }

        public List<PermissionItem> GetAllPermissions()
        {
            var result = new List<PermissionItem>();

            const string sql = @"
SELECT PermissionCode, PermissionName, PermissionGroup
FROM Permissions
ORDER BY PermissionGroup, PermissionName;";

            using (var connection = new SQLiteConnection(ConnectionString))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();

                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        result.Add(new PermissionItem
                        {
                            PermissionCode = reader["PermissionCode"].ToString(),
                            PermissionName = reader["PermissionName"].ToString(),
                            PermissionGroup = reader["PermissionGroup"].ToString()
                        });
                    }
                }
            }

            return result;
        }

        // حفظ صلاحيات الدور بعد التحقق من صلاحية المستخدم الذي ينفذ العملية.
        // يمكن تعديل دور المدير باستثناء الصلاحيات المحمية.
        public void SaveRolePermissions(
            int actorUserId,
            string role,
            List<string> allowedPermissions)
        {
            if (actorUserId <= 0)
                throw new ArgumentException("هوية المستخدم غير صحيحة.", nameof(actorUserId));

            if (!HasPermission(actorUserId, "Permissions.Manage"))
                throw new UnauthorizedAccessException(
                    "ليس لديك صلاحية إدارة الصلاحيات.");

            if (string.IsNullOrWhiteSpace(role))
                throw new ArgumentException("الدور غير صحيح.");

            if (allowedPermissions == null)
                throw new ArgumentNullException("allowedPermissions");

            var allowed = new HashSet<string>(
                allowedPermissions, StringComparer.OrdinalIgnoreCase);

            if (IsManager(role))
            {
                foreach (string permission in ProtectedManagerPermissions)
                    allowed.Add(permission);
            }

            using (var connection = new SQLiteConnection(ConnectionString))
            {
                connection.Open();

                using (var transaction = connection.BeginTransaction())
                {
                    try
                    {
                        const string initializeSql = @"
INSERT OR IGNORE INTO RolePermissions (RoleId, PermissionId, IsAllowed)
SELECT r.Id, p.Id, 0
FROM Roles r CROSS JOIN Permissions p
WHERE r.RoleCode = @Role;";

                        using (var command = new SQLiteCommand(
                            initializeSql, connection, transaction))
                        {
                            command.Parameters.AddWithValue("@Role", role);
                            command.ExecuteNonQuery();
                        }

                        using (var check = new SQLiteCommand(
                            "SELECT COUNT(*) FROM Roles WHERE RoleCode = @Role;",
                            connection, transaction))
                        {
                            check.Parameters.AddWithValue("@Role", role);
                            if (Convert.ToInt32(check.ExecuteScalar()) == 0)
                                throw new ArgumentException("الدور المحدد غير موجود.");
                        }

                        const string resetSql = @"
UPDATE RolePermissions
SET IsAllowed = 0
WHERE RoleId = (SELECT Id FROM Roles WHERE RoleCode = @Role);";

                        using (var command = new SQLiteCommand(
                            resetSql, connection, transaction))
                        {
                            command.Parameters.AddWithValue("@Role", role);
                            command.ExecuteNonQuery();
                        }

                        const string updateSql = @"
UPDATE RolePermissions
SET IsAllowed = 1
WHERE RoleId = (SELECT Id FROM Roles WHERE RoleCode = @Role)
  AND PermissionId = (
      SELECT Id FROM Permissions WHERE PermissionCode = @Permission
  );";

                        foreach (string permission in allowed)
                        {
                            using (var command = new SQLiteCommand(
                                updateSql, connection, transaction))
                            {
                                command.Parameters.AddWithValue("@Role", role);
                                command.Parameters.AddWithValue("@Permission", permission);
                                command.ExecuteNonQuery();
                            }
                        }

                        transaction.Commit();
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }
        }

        // يعيد فقط التخصيصات الفردية المسجلة فعليًا؛ غياب المفتاح يعني الاعتماد على الدور.
        public Dictionary<string, bool> GetUserPermissionOverrides(int userId)
        {
            if (userId <= 0)
                throw new ArgumentException("رقم المستخدم غير صحيح.");

            var result = new Dictionary<string, bool>(
                StringComparer.OrdinalIgnoreCase);

            const string sql = @"
SELECT p.PermissionCode, up.IsAllowed
FROM UserPermissions up
INNER JOIN Permissions p ON p.Id = up.PermissionId
WHERE up.UserId = @UserId
ORDER BY p.PermissionCode;";

            using (var connection = new SQLiteConnection(ConnectionString))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();
                command.Parameters.AddWithValue("@UserId", userId);

                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                        result[reader["PermissionCode"].ToString()] =
                            Convert.ToInt32(reader["IsAllowed"]) == 1;
                }
            }

            return result;
        }

        // حفظ تخصيصات المستخدم. إذا طابقت قيمة الدور نحذف التخصيص ليعود التوريث تلقائيًا.
        public void SaveUserPermissionOverrides(
            int actorUserId,
            int targetUserId,
            Dictionary<string, bool> overrides)
        {
            if (actorUserId <= 0 || targetUserId <= 0)
                throw new ArgumentException("هوية المستخدم غير صحيحة.");

            if (overrides == null)
                throw new ArgumentNullException("overrides");

            if (!HasPermission(actorUserId, "Permissions.Manage"))
                throw new UnauthorizedAccessException(
                    "ليس لديك صلاحية إدارة صلاحيات المستخدمين.");

            string targetRole;
            string targetUsername;

            using (var connection = new SQLiteConnection(ConnectionString))
            {
                connection.Open();

                using (var command = new SQLiteCommand(@"
SELECT Role, Username
FROM Users
WHERE Id = @UserId AND IsActive = 1
LIMIT 1;", connection))
                {
                    command.Parameters.AddWithValue("@UserId", targetUserId);

                    using (var reader = command.ExecuteReader())
                    {
                        if (!reader.Read())
                            throw new InvalidOperationException(
                                "المستخدم غير موجود أو حسابه موقوف.");

                        targetRole = reader["Role"].ToString();
                        targetUsername = reader["Username"].ToString();
                    }
                }
            }

            if (IsManager(targetRole))
                throw new InvalidOperationException(
                    "لا يمكن إنشاء تخصيصات فردية لحساب مدير النظام.");

            using (var connection = new SQLiteConnection(ConnectionString))
            {
                connection.Open();

                using (var transaction = connection.BeginTransaction())
                {
                    try
                    {
                        foreach (var item in overrides)
                        {
                            if (string.IsNullOrWhiteSpace(item.Key))
                                throw new ArgumentException("رمز الصلاحية غير صحيح.");

                            int permissionId;
                            using (var permissionCommand = new SQLiteCommand(@"
SELECT Id FROM Permissions WHERE PermissionCode = @Code LIMIT 1;",
                                connection, transaction))
                            {
                                permissionCommand.Parameters.AddWithValue("@Code", item.Key);
                                object id = permissionCommand.ExecuteScalar();

                                if (id == null || id == DBNull.Value)
                                    throw new ArgumentException(
                                        "الصلاحية غير مسجلة: " + item.Key);

                                permissionId = Convert.ToInt32(id);
                            }

                            bool roleAllowed;
                            using (var roleCommand = new SQLiteCommand(@"
SELECT COUNT(*)
FROM RolePermissions
WHERE RoleId = (SELECT Id FROM Roles WHERE RoleCode = @Role)
  AND PermissionId = @PermissionId
  AND IsAllowed = 1;",
                                connection, transaction))
                            {
                                roleCommand.Parameters.AddWithValue("@Role", targetRole);
                                roleCommand.Parameters.AddWithValue("@PermissionId", permissionId);
                                roleAllowed = Convert.ToInt32(
                                    roleCommand.ExecuteScalar()) > 0;
                            }

                            if (roleAllowed == item.Value)
                            {
                                using (var deleteCommand = new SQLiteCommand(@"
DELETE FROM UserPermissions
WHERE UserId = @UserId AND PermissionId = @PermissionId;",
                                    connection, transaction))
                                {
                                    deleteCommand.Parameters.AddWithValue("@UserId", targetUserId);
                                    deleteCommand.Parameters.AddWithValue("@PermissionId", permissionId);
                                    deleteCommand.ExecuteNonQuery();
                                }
                            }
                            else
                            {
                                using (var saveCommand = new SQLiteCommand(@"
INSERT OR REPLACE INTO UserPermissions
(UserId, PermissionId, IsAllowed)
VALUES (@UserId, @PermissionId, @IsAllowed);",
                                    connection, transaction))
                                {
                                    saveCommand.Parameters.AddWithValue("@UserId", targetUserId);
                                    saveCommand.Parameters.AddWithValue("@PermissionId", permissionId);
                                    saveCommand.Parameters.AddWithValue("@IsAllowed", item.Value ? 1 : 0);
                                    saveCommand.ExecuteNonQuery();
                                }
                            }
                        }

                        transaction.Commit();
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }

            string actorUsername = GetUsername(actorUserId);
            auditService.Log(
                actorUserId,
                actorUsername,
                "UpdatePermissions",
                "User",
                targetUserId,
                "تم تحديث تخصيصات صلاحيات المستخدم: " + targetUsername +
                " (" + overrides.Count + " صلاحية تمت مراجعتها).");
        }

        private string GetUsername(int userId)
        {
            using (var connection = new SQLiteConnection(ConnectionString))
            using (var command = new SQLiteCommand(
                "SELECT Username FROM Users WHERE Id = @Id LIMIT 1;", connection))
            {
                connection.Open();
                command.Parameters.AddWithValue("@Id", userId);
                object value = command.ExecuteScalar();
                return value == null || value == DBNull.Value
                    ? "Unknown"
                    : value.ToString();
            }
        }
    }
}