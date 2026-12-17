using System.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

if (args is not ["--set-demo-password"] and not ["--create-commercial-users"] and not ["--create-sales-user"])
{
    Console.Error.WriteLine("Use --set-demo-password, --create-commercial-users or --create-sales-user.");
    return 2;
}
string? connection = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
string? password = Environment.GetEnvironmentVariable("QLK_TEST_PASSWORD");
if (Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") != "Development" ||
    string.IsNullOrWhiteSpace(connection) || password is null || password.Length is < 6 or > 256)
{
    Console.Error.WriteLine("Development, an isolated connection and QLK_TEST_PASSWORD (6-256 characters) are required.");
    return 2;
}
var builder = new SqlConnectionStringBuilder(connection);
if (!builder.InitialCatalog.StartsWith("QuanLyKho_Integration_", StringComparison.Ordinal))
{
    Console.Error.WriteLine("Refusing to change passwords outside a QuanLyKho_Integration_ database.");
    return 2;
}
string[] names = ["admin", "manager", "operator", "operator-b"];
await using var db = new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>()
    .UseSqlServer(connection).Options);
await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
if(args[0]=="--create-commercial-users"){
 if(await db.Users.AnyAsync())throw new InvalidOperationException("Users already exist; refusing to overwrite.");
 string[] fullNames=["Nguyễn Minh Anh","Trần Hoàng Nam","Lê Thu Hà","Phạm Đức Huy"];
 var generator=new CodeGenerator(db);var passwordHasher=new PasswordHasher<WarehouseUser>();
 for(int index=0;index<names.Length;index++){
  var employee=new Employee{EmployeeCode=await generator.NextAsync("EMP",default),FullName=fullNames[index],IsActive=true};
  db.Employees.Add(employee);await db.SaveChangesAsync();
  var user=new WarehouseUser{UserName=names[index],EmployeeId=employee.EmployeeId,IsActive=true};
  user.PasswordHash=passwordHasher.HashPassword(user,password);db.Users.Add(user);await db.SaveChangesAsync();
  string roleName=index==0?"Admin":index==1?"Manager":"Warehouse Staff";
  int roleId=await db.Roles.Where(r=>r.RoleName==roleName).Select(r=>r.RoleId).SingleAsync();
  db.UserRoles.Add(new UserRole{UserId=user.UserId,RoleId=roleId});await db.SaveChangesAsync();
 }
 await transaction.CommitAsync();Console.WriteLine("Commercial demo users created.");return 0;
}
if (args[0] == "--create-sales-user")
{
    const string userName = "sales";
    if (await db.Users.AnyAsync(row => row.UserName == userName)) return 0;
    int warehouse = await (from user in db.Users
                           join assignment in db.WarehouseEmployees on user.EmployeeId equals assignment.EmployeeId
                           join site in db.Warehouses on assignment.WarehouseId equals site.WarehouseId
                           where user.UserName == "operator" && site.IsActive
                           orderby site.WarehouseId
                           select site.WarehouseId).FirstAsync();
    int roleId = await db.Roles.Where(row => row.RoleName == Access.SalesRepresentative).Select(row => row.RoleId).SingleAsync();
    var employee = new Employee
    {
        EmployeeCode = await new CodeGenerator(db).NextAsync("EMP", default),
        FullName = "Nguyễn Khánh Linh",
        IsActive = true
    };
    db.Employees.Add(employee);
    await db.SaveChangesAsync();
    var account = new WarehouseUser { EmployeeId = employee.EmployeeId, UserName = userName, IsActive = true };
    account.PasswordHash = new PasswordHasher<WarehouseUser>().HashPassword(account, password);
    db.Users.Add(account);
    db.WarehouseEmployees.Add(new WarehouseEmployee { EmployeeId = employee.EmployeeId, WarehouseId = warehouse });
    await db.SaveChangesAsync();
    db.UserRoles.Add(new UserRole { UserId = account.UserId, RoleId = roleId });
    await db.SaveChangesAsync();
    await transaction.CommitAsync();
    Console.WriteLine("Sales demo user created.");
    return 0;
}
var accounts = await db.Users.Where(row => names.Contains(row.UserName) || row.UserName == "sales" && row.IsActive).ToListAsync();
if (accounts.Count(account => names.Contains(account.UserName)) != names.Length || accounts.Any(row => !row.IsActive))
    throw new InvalidOperationException("All four active demo accounts must exist before resetting passwords.");
var hasher = new PasswordHasher<WarehouseUser>();
foreach (var account in accounts)
    account.PasswordHash = hasher.HashPassword(account, password);
await db.SaveChangesAsync();
foreach (var account in accounts)
{
    if (hasher.VerifyHashedPassword(account, account.PasswordHash, password) == PasswordVerificationResult.Failed)
        throw new InvalidOperationException("Password verification failed.");
}
await transaction.CommitAsync();
Console.WriteLine($"Updated and verified {accounts.Count} hashed demo passwords in {builder.InitialCatalog}.");
return 0;


