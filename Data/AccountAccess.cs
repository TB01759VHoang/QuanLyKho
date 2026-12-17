using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed class AccountAccess(WarehouseDbContext db) : CookieAuthenticationEvents
{
    public async Task<ClaimsPrincipal?> PrincipalAsync(WarehouseUser account, CancellationToken cancellationToken)
    {
        if (!account.IsActive) return null;

        int?[] warehouses = [];
        if (account.EmployeeId is int employeeId)
        {
            // The left join keeps an active employee with no warehouse assignment valid,
            // while no result means the linked employee is missing or inactive.
            warehouses = await (from employee in db.Employees
                                where employee.EmployeeId == employeeId && employee.IsActive
                                join assignment in db.WarehouseEmployees on employee.EmployeeId equals assignment.EmployeeId into assignments
                                from assignment in assignments.DefaultIfEmpty()
                                select (int?)assignment.WarehouseId).ToArrayAsync(cancellationToken);
            if (warehouses.Length == 0) return null;
        }

        // Roles without explicit permissions (including Admin) must survive this query.
        var grants = await (from link in db.UserRoles
                            where link.UserId == account.UserId
                            join role in db.Roles on link.RoleId equals role.RoleId
                            join grant in db.RolePermissions on role.RoleId equals grant.RoleId into roleGrants
                            from grant in roleGrants.DefaultIfEmpty()
                            join permission in db.Permissions on grant.PermissionId equals permission.PermissionId into permissions
                            from permission in permissions.DefaultIfEmpty()
                            select new { role.RoleName, Permission = (string?)permission.PermissionCode })
            .ToArrayAsync(cancellationToken);

        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, Access.InvariantId(account.UserId)),
            new(ClaimTypes.Name, account.UserName),
            new("password_version", PasswordVersion(account))
        ];
        claims.AddRange(grants.Select(grant => grant.RoleName).Distinct(StringComparer.Ordinal)
            .Select(role => new Claim(ClaimTypes.Role, role)));
        claims.AddRange(grants.Select(grant => grant.Permission).OfType<string>().Distinct(StringComparer.Ordinal)
            .Select(permission => new Claim(Access.PermissionClaim, permission)));
        if (account.EmployeeId is int assignedEmployee)
        {
            claims.Add(new Claim(Access.EmployeeClaim, Access.InvariantId(assignedEmployee)));
            claims.AddRange(warehouses.OfType<int>().Select(id => new Claim(Access.WarehouseClaim, Access.InvariantId(id))));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    }

    private static string PasswordVersion(WarehouseUser account) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account.PasswordHash)));

    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        if (!int.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            context.RejectPrincipal();
            return;
        }

        var cancellationToken = context.HttpContext.RequestAborted;
        var account = await db.Users.AsNoTracking().SingleOrDefaultAsync(user => user.UserId == userId, cancellationToken);
        if (account is not null && context.Principal?.FindFirst("password_version")?.Value != PasswordVersion(account))
        {
            context.RejectPrincipal();
            return;
        }
        var principal = account is null ? null : await PrincipalAsync(account, cancellationToken);
        if (principal is null)
            context.RejectPrincipal();
        else
            context.ReplacePrincipal(principal);
    }
}
