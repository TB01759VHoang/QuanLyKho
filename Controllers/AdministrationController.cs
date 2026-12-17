using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Roles = Access.Admin)]
public sealed class AdministrationController(WarehouseDbContext db, IPasswordHasher<WarehouseUser> hasher) : Controller
{
    private static IReadOnlyDictionary<string, string> Permissions => PermissionLabels.All;

    [HttpGet]
    public async Task<IActionResult> Index(ListFilter filter, CancellationToken ct)
    {
        var users = from user in db.Users
                    join employee in db.Employees on user.EmployeeId equals employee.EmployeeId into linked
                    from employee in linked.DefaultIfEmpty()
                    where filter.Search == null || filter.Search == "" || user.UserName.Contains(filter.Search) || employee.FullName.Contains(filter.Search)
                    orderby user.UserName
                    select new AccountSummary(user.UserId, user.UserName, employee.FullName, user.IsActive);
        return View(await ListQuery.PageAsync(users, filter, ct));
    }

    [HttpGet]
    public async Task<IActionResult> Account(int id, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(row => row.UserId == id, ct);
        if (id != 0 && user is null) return NotFound();
        var employee = user?.EmployeeId is int employeeId
            ? await db.Employees.AsNoTracking().SingleAsync(row => row.EmployeeId == employeeId, ct) : null;
        var form = new AccountForm
        {
            Id = id, UserName = user?.UserName ?? "", EmployeeCode = employee?.EmployeeCode ?? "",
            FullName = employee?.FullName ?? "", DepartmentId=employee?.DepartmentId, IsActive = user?.IsActive ?? true, EmployeeIsActive = employee?.IsActive ?? true,
            RoleIds = await db.UserRoles.Where(row => row.UserId == id).Select(row => row.RoleId).ToListAsync(ct),
            WarehouseIds = employee is null ? [] : await db.WarehouseEmployees.Where(row => row.EmployeeId == employee.EmployeeId)
                .Select(row => row.WarehouseId).ToListAsync(ct)
        };
        return View(await PopulateAsync(form, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Account(int id, AccountForm form, CancellationToken ct)
    {
        form.Id = id;
        if(form.DepartmentId.HasValue && !await db.Departments.AnyAsync(d=>d.DepartmentId==form.DepartmentId,ct))
            ModelState.AddModelError(nameof(form.DepartmentId),"Phòng ban không hợp lệ.");
        if (id == 0 && string.IsNullOrWhiteSpace(form.Password))
            ModelState.AddModelError(nameof(form.Password), "Nhập mật khẩu cho tài khoản mới.");
        if (form.RoleIds.Distinct().Count() != form.RoleIds.Count ||
            await db.Roles.CountAsync(row => form.RoleIds.Contains(row.RoleId), ct) != form.RoleIds.Count)
            ModelState.AddModelError(nameof(form.RoleIds), "Vai trò không hợp lệ.");
        if (form.WarehouseIds.Distinct().Count() != form.WarehouseIds.Count ||
            await db.Warehouses.CountAsync(row => form.WarehouseIds.Contains(row.WarehouseId), ct) != form.WarehouseIds.Count)
            ModelState.AddModelError(nameof(form.WarehouseIds), "Kho không hợp lệ.");
        if (!ModelState.IsValid) return View(await PopulateAsync(form, ct));

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await db.Database.ExecuteSqlRawAsync("SELECT RoleId FROM dbo.Roles WITH(UPDLOCK,HOLDLOCK) WHERE RoleName='Admin'",ct);
        var user = id == 0 ? new WarehouseUser() : await db.Users.SingleOrDefaultAsync(row => row.UserId == id, ct);
        if (user is null) return NotFound();
        int adminRoleId = await db.Roles.Where(role => role.RoleName == Access.Admin).Select(role => role.RoleId).SingleAsync(ct);
        bool wasAdmin = await db.UserRoles.AnyAsync(link => link.UserId == id && link.RoleId == adminRoleId, ct);
        if (wasAdmin && (!form.IsActive || !form.EmployeeIsActive || !form.RoleIds.Contains(adminRoleId)) &&
            !await (from link in db.UserRoles join other in db.Users on link.UserId equals other.UserId
                    join staff in db.Employees on other.EmployeeId equals staff.EmployeeId into staffRows
                    from staff in staffRows.DefaultIfEmpty()
                    where link.RoleId == adminRoleId && other.UserId != id && other.IsActive && (staff == null || staff.IsActive)
                    select other.UserId).AnyAsync(ct))
        {
            ModelState.AddModelError("", "Cần giữ ít nhất một tài khoản quản trị hoạt động.");
            return View(await PopulateAsync(form, ct));
        }
        var employee = user.EmployeeId.HasValue
            ? await db.Employees.SingleAsync(row => row.EmployeeId == user.EmployeeId, ct) : new Employee { IsActive = true };
        if(!int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,out var actor))return Forbid();
        bool expanded=await Responsibility.ReadyAsync(db,ct);
        var beforeRoles=await db.UserRoles.Where(l=>l.UserId==id).Select(l=>l.RoleId).ToArrayAsync(ct);
        var beforeWarehouses=await db.WarehouseEmployees.Where(l=>l.EmployeeId==employee.EmployeeId).Select(l=>l.WarehouseId).ToArrayAsync(ct);
        var beforeDepartment=employee.DepartmentId;
        int[] reviewing=id>0&&await ReviewerTable(ct)
            ?await db.Database.SqlQuery<int>($"SELECT RequestId AS Value FROM dbo.ReviewerWork WHERE UserId={id}").ToArrayAsync(ct):[];
        if(expanded&&id>0)
        {
            bool requester=await (from rp in db.RolePermissions join p in db.Permissions on rp.PermissionId equals p.PermissionId
                where form.RoleIds.Contains(rp.RoleId)&&p.PermissionCode==Access.DepartmentCreate select p.PermissionId).AnyAsync(ct);
            if(beforeDepartment!=form.DepartmentId||!form.IsActive||!form.EmployeeIsActive||(!requester&&!form.RoleIds.Contains(adminRoleId)))
            {
                try
                {
                    if(!await Responsibility.TransferAsync(db,actor,id,beforeDepartment,form.SuccessorId,ct))
                        ModelState.AddModelError(nameof(form.SuccessorId),"Cần chọn người cùng phòng nhận công việc đang dở trước khi lưu.");
                }
                catch(Microsoft.Data.SqlClient.SqlException e)when(e.Number==53511)
                {TempData["Error"]="Đang soạn phiếu của tài khoản. Hoàn tất hoặc bỏ đợt trước khi bàn giao.";return RedirectToAction(nameof(Account),new{id});}
                if(!ModelState.IsValid)return View(await PopulateAsync(form,ct));
            }
        }
        employee.EmployeeCode = form.EmployeeCode.Trim();
        employee.FullName = form.FullName.Trim();
        employee.DepartmentId = form.DepartmentId;
        employee.IsActive = form.EmployeeIsActive;
        try
        {
            if (employee.EmployeeId == 0) db.Employees.Add(employee);
            await db.SaveChangesAsync(ct);
            user.EmployeeId = employee.EmployeeId;
            user.UserName = form.UserName.Trim();
            user.IsActive = form.IsActive;
            if (!string.IsNullOrEmpty(form.Password)) user.PasswordHash = hasher.HashPassword(user, form.Password);
            if (id == 0) db.Users.Add(user);
            await db.SaveChangesAsync(ct);
            await db.UserRoles.Where(link => link.UserId == user.UserId).ExecuteDeleteAsync(ct);
            db.UserRoles.AddRange(form.RoleIds.Select(roleId => new UserRole { UserId = user.UserId, RoleId = roleId }));
            await db.WarehouseEmployees.Where(link => link.EmployeeId == employee.EmployeeId).ExecuteDeleteAsync(ct);
            db.WarehouseEmployees.AddRange(form.WarehouseIds.Select(warehouseId =>
                new WarehouseEmployee { EmployeeId = employee.EmployeeId, WarehouseId = warehouseId }));
            await db.SaveChangesAsync(ct);
            if(reviewing.Length>0)
            {
                var covered=await db.Database.SqlQueryRaw<int>("SELECT DISTINCT RequestId AS Value FROM dbo.ReviewerWork")
                    .Where(r=>reviewing.Contains(r)).CountAsync(ct);
                if(covered<reviewing.Length)
                {
                    await transaction.RollbackAsync(ct);
                    ModelState.AddModelError("","Còn phiếu chờ duyệt chưa có người thay. Phân công người duyệt trước khi lưu.");
                    return View(await PopulateAsync(form,ct));
                }
            }
            string audit=System.Text.Json.JsonSerializer.Serialize(new{beforeDepartment,form.DepartmentId,beforeRoles,form.RoleIds,beforeWarehouses,form.WarehouseIds,form.IsActive,form.EmployeeIsActive});
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.ActivityLogs(UserId,ActionName,TableName,RecordId,Details,CreatedAt)
                VALUES({actor},'ACCOUNT_SCOPE','Users',{user.UserId.ToString()},{audit},SYSUTCDATETIME())
                """,ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error))
        {
            await transaction.RollbackAsync(ct);
            ModelState.AddModelError("", "Tên đăng nhập hoặc mã nhân viên đã tồn tại.");
            return View(await PopulateAsync(form, ct));
        }
        TempData["Success"] = "Đã lưu tài khoản và phạm vi kho.";
        return RedirectToAction(nameof(Index), new { search = form.UserName.Trim() });
    }

    [HttpGet]
    public async Task<IActionResult> Roles(ListFilter filter, CancellationToken ct)
    {
        var roles = db.Roles.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(filter.Search)) roles = roles.Where(row => row.RoleName.Contains(filter.Search));
        return View(await ListQuery.PageAsync(roles.OrderBy(row => row.RoleName), filter, ct));
    }

    [HttpGet]
    public async Task<IActionResult> Role(int id, CancellationToken ct)
    {
        var role = await db.Roles.AsNoTracking().SingleOrDefaultAsync(row => row.RoleId == id, ct);
        if (id != 0 && role is null) return NotFound();
        var codes = await (from link in db.RolePermissions join permission in db.Permissions on link.PermissionId equals permission.PermissionId
                           where link.RoleId == id select permission.PermissionCode).ToListAsync(ct);
        return View(new RoleForm { Id = id, Name = role?.RoleName ?? "", PermissionCodes = codes, Permissions = Permissions.ToList() });
    }

    [HttpPost]
    public async Task<IActionResult> Role(int id, RoleForm form, CancellationToken ct)
    {
        form.Id = id;
        form.Permissions = Permissions.ToList();
        if (form.PermissionCodes.Distinct().Count() != form.PermissionCodes.Count || form.PermissionCodes.Any(code => !Permissions.ContainsKey(code)))
            ModelState.AddModelError("", "Chọn quyền trong danh sách.");
        if (!ModelState.IsValid) return View(form);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var role = id == 0 ? new Role() : await db.Roles.SingleOrDefaultAsync(row => row.RoleId == id, ct);
        if (role is null) return NotFound();
        if (role.RoleName == Access.Admin && form.Name.Trim() != Access.Admin)
        {
            ModelState.AddModelError(nameof(form.Name), "Tên vai trò quản trị được cố định là Admin.");
            return View(form);
        }
        var originalName=role.RoleName;
        var previous=await (from link in db.RolePermissions join p in db.Permissions on link.PermissionId equals p.PermissionId
                            where link.RoleId==id orderby p.PermissionCode select p.PermissionCode).ToArrayAsync(ct);
        var assigned=await WorkDesk.Reviewing(db,ct);
        role.RoleName = form.Name.Trim();
        if (id == 0) db.Roles.Add(role);
        try
        {
            await db.SaveChangesAsync(ct);
            var definitions = await db.Permissions.ToDictionaryAsync(row => row.PermissionCode, ct);
            foreach (string code in form.PermissionCodes.Where(code => !definitions.ContainsKey(code)))
                db.Permissions.Add(new Permission { PermissionCode = code, PermissionName = Permissions[code] });
            await db.SaveChangesAsync(ct);
            await db.RolePermissions.Where(link => link.RoleId == role.RoleId).ExecuteDeleteAsync(ct);
            var selectedIds = await db.Permissions.Where(row => form.PermissionCodes.Contains(row.PermissionCode)).Select(row => row.PermissionId).ToListAsync(ct);
            db.RolePermissions.AddRange(selectedIds.Select(permissionId => new RolePermission { RoleId = role.RoleId, PermissionId = permissionId }));
            await db.SaveChangesAsync(ct);
            if(await WorkDesk.Ready(db,ct)){
                if(assigned.Except(await WorkDesk.Reviewing(db,ct)).Any()){
                    await transaction.RollbackAsync(ct);
                    ModelState.AddModelError("","Còn phiếu chờ duyệt chưa có người thay. Vui lòng phân công trước khi sửa quyền.");
                    return View(form);
                }
                var actor=int.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
                var before=originalName+" · "+string.Join(",",previous);
                var after=string.Join(",",form.PermissionCodes.Order());
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.RoleChanges(Actor,RoleName,Previous,CurrentCodes) VALUES({actor},{role.RoleName},{before},{after})
                    """,ct);
            }
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error))
        {
            await transaction.RollbackAsync(ct);
            ModelState.AddModelError(nameof(form.Name), "Tên vai trò đã tồn tại.");
            return View(form);
        }
        return RedirectToAction(nameof(Roles), new { search = form.Name.Trim() });
    }

    [HttpPost]
    public async Task<IActionResult> Assist(int id,int warehouseId,DateTime? starts,DateTime? ends,string? reason,int? revoke,CancellationToken ct)
    {
        if(!int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,out var actor)||actor==id)return Forbid();
        if(revoke.HasValue)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.IssueAssistance SET RevokedAt=SYSUTCDATETIME(),RevokedBy={actor} WHERE GrantId={revoke} AND Helper={id} AND RevokedAt IS NULL",ct);
        }
        else
        {
            if(!ModelState.IsValid||!starts.HasValue||!ends.HasValue||starts>=ends||starts.Value.Year<2000||ends<=WarehouseTime.Local(DateTime.UtcNow)||
                string.IsNullOrWhiteSpace(reason)||reason.Length>250||!await db.Warehouses.AnyAsync(w=>w.WarehouseId==warehouseId&&w.IsActive,ct))return BadRequest();
            var helper=await db.Users.AsNoTracking().SingleOrDefaultAsync(u=>u.UserId==id,ct);
            var principal=helper==null?null:await new AccountAccess(db).PrincipalAsync(helper,ct);
            if(principal==null||!Access.Can(principal,Access.DepartmentIssue)||!Access.Can(principal,Access.DepartmentRead)||Access.CanAccess(principal,warehouseId))return BadRequest("Chọn thủ kho có quyền cấp nội bộ và kho ngoài phạm vi thường trực.");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.IssueAssistance(WarehouseId,Helper,AssignedBy,StartsAt,EndsAt,Reason)
                VALUES({warehouseId},{id},{actor},{starts.Value.AddHours(-7)},{ends.Value.AddHours(-7)},{reason.Trim()})
                """,ct);
        }
        return RedirectToAction(nameof(Account),new{id});
    }

    [HttpPost]
    public async Task<IActionResult> Shift(int id,int warehouseId,int hours,string? reason,int? revoke,CancellationToken ct)
    {
        if(!await Responsibility.ReadyAsync(db,ct)||!int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,out var actor))return Forbid();
        if(revoke.HasValue)
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.WarehouseReviewShifts SET RevokedAt=SYSUTCDATETIME(),RevokedBy={actor} WHERE ShiftId={revoke} AND ReviewerId={id} AND RevokedAt IS NULL",ct);
        else
        {
            if(hours is <1 or >168||string.IsNullOrWhiteSpace(reason)||reason.Length>300||actor==id||
                !await db.Warehouses.AnyAsync(w=>w.WarehouseId==warehouseId&&w.IsActive,ct)||!await CanReviewAsync(id,ct))
                return BadRequest("Chọn người có quyền duyệt kho và thời gian trực từ 1 đến 168 giờ.");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.WarehouseReviewShifts(WarehouseId,ReviewerId,AssignedBy,StartsAt,EndsAt,Reason)
                VALUES({warehouseId},{id},{actor},SYSUTCDATETIME(),DATEADD(hour,{hours},SYSUTCDATETIME()),{reason.Trim()})
                """,ct);
        }
        TempData["Success"]="Đã cập nhật ca trực duyệt kho.";
        return RedirectToAction(nameof(Account),new{id});
    }
    private Task<bool> CanReviewAsync(int id,CancellationToken ct)=>
        (from ur in db.UserRoles join rp in db.RolePermissions on ur.RoleId equals rp.RoleId
         join p in db.Permissions on rp.PermissionId equals p.PermissionId join u in db.Users on ur.UserId equals u.UserId
         join e in db.Employees on u.EmployeeId equals e.EmployeeId
         where u.UserId==id&&u.IsActive&&e.IsActive&&p.PermissionCode==Access.DepartmentWarehouseApprove select u.UserId).AnyAsync(ct);

    private Task<bool> ReviewerTable(CancellationToken ct)=>db.Database.SqlQueryRaw<int>(
        "SELECT 1 AS Value WHERE OBJECT_ID('dbo.ReviewerWork') IS NOT NULL").AnyAsync(ct);
    private async Task<AccountForm> PopulateAsync(AccountForm form, CancellationToken ct)
    {
        if(form.Id>0&&await Responsibility.ReadyAsync(db,ct))
        {
            var department=await (from u in db.Users join e in db.Employees on u.EmployeeId equals e.EmployeeId
                where u.UserId==form.Id select e.DepartmentId).SingleOrDefaultAsync(ct);
            if(await ReviewerTable(ct))form.Reviews=await db.Database.SqlQuery<string>($"SELECT RequestCode AS Value FROM dbo.ReviewerWork WHERE UserId={form.Id}").ToArrayAsync(ct);
            var pending=Responsibility.Pending(db,form.Id);
            form.Outstanding=await db.DepartmentRequests.Where(r=>pending.Contains(r.RequestId)).Select(r=>r.RequestCode).ToArrayAsync(ct);
            form.Successors=await Responsibility.Candidates(db,form.Id,department).ToArrayAsync(ct);
            form.LastAdmin=await db.Database.SqlQuery<int>($"""
                SELECT MAX(u.UserId) AS Value FROM dbo.Users u JOIN dbo.UserRoles l ON l.UserId=u.UserId JOIN dbo.Roles r ON r.RoleId=l.RoleId
                LEFT JOIN dbo.Employees e ON e.EmployeeId=u.EmployeeId WHERE u.IsActive=1 AND (e.IsActive=1 OR u.EmployeeId IS NULL)
                AND r.RoleName='Admin' HAVING COUNT(*)=1 AND MAX(u.UserId)={form.Id}
                """).AnyAsync(ct);
            if(await db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.IssueAssistance') IS NOT NULL").AnyAsync(ct))
                form.Helpers=await db.Database.SqlQuery<ReviewShift>($"""
                    SELECT a.GrantId ShiftId,w.WarehouseName,a.EndsAt,a.Reason FROM dbo.IssueAssistance a JOIN dbo.Warehouses w ON w.WarehouseId=a.WarehouseId
                    WHERE a.Helper={form.Id} AND a.RevokedAt IS NULL AND a.EndsAt>SYSUTCDATETIME()
                    """).ToArrayAsync(ct);
            form.ShiftEligible=await CanReviewAsync(form.Id,ct);
            form.Shifts=await db.Database.SqlQuery<ReviewShift>($"""
                SELECT s.ShiftId,w.WarehouseName,s.EndsAt,s.Reason FROM dbo.WarehouseReviewShifts s
                JOIN dbo.Warehouses w ON w.WarehouseId=s.WarehouseId
                WHERE s.ReviewerId={form.Id} AND s.EndsAt>SYSUTCDATETIME() AND s.RevokedAt IS NULL
                """).ToArrayAsync(ct);
        }
        form.EffectiveRoles=await (from rp in db.RolePermissions join p in db.Permissions on rp.PermissionId equals p.PermissionId
            where form.RoleIds.Contains(rp.RoleId) select p.PermissionCode).Distinct().ToArrayAsync(ct);
        form.Departments=await db.Departments.OrderBy(d=>d.DepartmentName).Select(d=>new SelectListItem(d.DepartmentName,d.DepartmentId.ToString())).ToArrayAsync(ct);
        form.Roles = await db.Roles.OrderBy(row => row.RoleName).Select(row => new SelectListItem(row.RoleName, row.RoleId.ToString())).ToListAsync(ct);
        form.Warehouses = await db.Warehouses.OrderBy(row => row.WarehouseCode)
            .Select(row => new SelectListItem(row.WarehouseCode + " · " + row.WarehouseName, row.WarehouseId.ToString())).ToListAsync(ct);
        return form;
    }
}





