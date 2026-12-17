using System.Data;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

internal static partial class BootstrapAdmin
{
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{2,49}$")]
    private static partial Regex UserNamePattern();

    public static async Task CreateAsync(IServiceProvider services)
    {
        string? name = Environment.GetEnvironmentVariable("WarehouseBootstrap__Username");
        string? password = Environment.GetEnvironmentVariable("WarehouseBootstrap__Password");
        if (name is null || !UserNamePattern().IsMatch(name) || password is null || password.Length is < 12 or > 256)
            throw new InvalidOperationException("Cần tên đăng nhập ASCII 3–50 ký tự và mật khẩu dài 12–256 ký tự.");

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WarehouseDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<WarehouseUser>>();

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var role = await db.Roles.SingleAsync(role => role.RoleName == Access.Admin);
        if (await db.UserRoles.AnyAsync(link => link.RoleId == role.RoleId))
            throw new InvalidOperationException("Đã có tài khoản quản trị. Lệnh khởi tạo chỉ chạy một lần.");
        if (await db.Users.AnyAsync(user => user.UserName == name))
            throw new InvalidOperationException("Tên đăng nhập đã tồn tại.");

        var employee = new Employee
        {
            EmployeeCode = await new CodeGenerator(db).NextAsync("EMP",default),
            FullName = "Quản trị kho",
            IsActive = true
        };
        db.Employees.Add(employee);
        await db.SaveChangesAsync();
        var account = new WarehouseUser { UserName = name, EmployeeId = employee.EmployeeId, IsActive = true };
        account.PasswordHash = hasher.HashPassword(account, password);
        db.Users.Add(account);
        await db.SaveChangesAsync();
        db.UserRoles.Add(new UserRole { UserId = account.UserId, RoleId = role.RoleId });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        Console.WriteLine("Đã khởi tạo tài khoản quản trị.");
    }
}

