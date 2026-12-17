using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed class DemoAccountDirectory(WarehouseDbContext db, DepartmentRequestGate departments)
{
    public async Task<DemoAccount[]> ReadAsync(int? currentUserId, CancellationToken ct)
    {
        // Project only display metadata: password hashes never enter the response model.
        var accounts = await (from user in db.Users.AsNoTracking()
                              join staff in db.Employees on user.EmployeeId equals staff.EmployeeId into employees
                              from staff in employees.DefaultIfEmpty()
                              join department in db.Departments on staff.DepartmentId equals department.DepartmentId into assigned
                              from department in assigned.DefaultIfEmpty()
                              select new { user.UserId, user.UserName, user.IsActive, user.EmployeeId,
                                  FullName = (string?)staff.FullName, EmployeeActive = (bool?)staff.IsActive,
                                  Department = (string?)department.DepartmentName }).ToArrayAsync(ct);
        var grants = await (from link in db.UserRoles
                            join role in db.Roles on link.RoleId equals role.RoleId
                            join grant in db.RolePermissions on role.RoleId equals grant.RoleId into roleGrants
                            from grant in roleGrants.DefaultIfEmpty()
                            join permission in db.Permissions on grant.PermissionId equals permission.PermissionId into permissions
                            from permission in permissions.DefaultIfEmpty()
                            select new { link.UserId, role.RoleName, Code = (string?)permission.PermissionCode,
                                Name = (string?)permission.PermissionName }).ToArrayAsync(ct);
        var warehouses = await (from link in db.WarehouseEmployees
                                join warehouse in db.Warehouses on link.WarehouseId equals warehouse.WarehouseId
                                orderby warehouse.WarehouseCode
                                select new { link.EmployeeId, Name = warehouse.WarehouseCode + " · " + warehouse.WarehouseName }).ToArrayAsync(ct);
        var grantsByUser = grants.ToLookup(g => g.UserId);
        var warehousesByEmployee = warehouses.ToLookup(w => w.EmployeeId);
        return accounts.Select(account =>
        {
            var assigned = grantsByUser[account.UserId].ToArray();
            string[] roles = assigned.Select(g => g.RoleName).Distinct(StringComparer.Ordinal).ToArray();
            bool admin = roles.Contains(Access.Admin, StringComparer.Ordinal);
            var codes = assigned.Select(g => g.Code).OfType<string>().ToHashSet(StringComparer.Ordinal);
            bool Enabled(string code) => departments.IsEnabled || !code.StartsWith("DEPARTMENT_", StringComparison.Ordinal);
            var functions = admin
                ? PermissionLabels.All.Where(p => Enabled(p.Key)).Select(p => p.Value).ToList()
                : assigned.Where(g => g.Code is not null && Enabled(g.Code)).DistinctBy(g => g.Code)
                    .Select(g => PermissionLabels.All.GetValueOrDefault(g.Code!) ?? g.Name ?? g.Code!).ToList();
            List<string> notes = [];
            if (admin)
            {
                functions.Insert(0, "Quản lý tài khoản, vai trò và cấu hình hệ thống");
                notes.Add("Toàn bộ phòng ban và tất cả kho.");
            }
            else
            {
                if (departments.IsEnabled && codes.Contains(Access.DepartmentCreate))
                    notes.Add(account.Department is null ? "Chưa gắn phòng ban; cần được phân công trước khi lập yêu cầu."
                        : "Lập yêu cầu xuất dùng nội bộ cho phòng ban của mình; chọn kho cần cấp hàng.");
                if (departments.IsEnabled && codes.Contains(Access.DepartmentApprove))
                    notes.Add("Trưởng phòng duyệt yêu cầu của phòng ban mình; không tự duyệt yêu cầu do mình tạo.");
                if (departments.IsEnabled && codes.Contains(Access.DepartmentWarehouseApprove))
                    notes.Add("Duyệt vòng kho sau trưởng phòng, trong các kho được phân công.");
                if (departments.IsEnabled && codes.Contains(Access.DepartmentIssue))
                    notes.Add("Cấp hàng sau đủ hai vòng duyệt; được cấp một phần, phần thiếu tiếp tục chờ.");
                if (codes.Contains(Access.WarehouseRead)) notes.Add("Thao tác kho trong phạm vi các kho được phân công.");
                if (codes.Contains(Access.WarehouseRead) && codes.Contains(Access.Export))
                    functions.Add("Xác nhận xuất chuyển kho liên kho");
                if (codes.Contains(Access.WarehouseRead) && codes.Contains(Access.Receive))
                    functions.Add("Xác nhận nhận hàng chuyển kho liên kho");
            }
            string? unavailable = !account.IsActive ? "Tài khoản đã bị khóa."
                : account.EmployeeId.HasValue && account.EmployeeActive != true ? "Nhân viên không còn hoạt động." : null;
            return new DemoAccount(account.UserId, account.UserName, account.FullName ?? "Tài khoản hệ thống",
                roles.Select(RoleLabel).Order(StringComparer.CurrentCulture).ToArray(), account.Department,
                account.EmployeeId.HasValue ? warehousesByEmployee[account.EmployeeId.Value].Select(w => w.Name).Distinct().ToArray() : [],
                admin, functions.Distinct().ToArray(), notes.ToArray(), unavailable is null, unavailable, account.UserId == currentUserId);
        }).OrderBy(a => !a.CanLogin).ThenBy(a => a.UserName switch
        { "admin" => 0, "manager" => 1, "operator" => 2, "operator-b" => 3, "sales" => 4, _ => 5 })
          .ThenBy(a => a.UserName, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string RoleLabel(string role) => role switch
    {
        Access.Admin => "Quản trị viên", "Manager" => "Quản lý kho", "Warehouse Staff" => "Nhân viên kho", "Kế toán đối soát"=>"Kế toán kho", _ => role
    };
}
