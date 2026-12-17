namespace QuanLyKho.Models;

public sealed class WarehouseUser
{
    public int UserId { get; set; }
    public int? EmployeeId { get; set; }
    public string UserName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public bool IsActive { get; set; }
}

public sealed class Employee
{
    public int EmployeeId { get; set; }
    public int? DepartmentId { get; set; }
    public string EmployeeCode { get; set; } = "";
    public string FullName { get; set; } = "";
    public bool IsActive { get; set; }
}

public sealed class Role
{
    public int RoleId { get; set; }
    public string RoleName { get; set; } = "";
}

public sealed class UserRole
{
    public int UserId { get; set; }
    public int RoleId { get; set; }
}

public sealed class RolePermission
{
    public int RoleId { get; set; }
    public int PermissionId { get; set; }
}

public sealed class Permission
{
    public int PermissionId { get; set; }
    public string PermissionCode { get; set; } = "";
    public string PermissionName { get; set; } = "";
}

public sealed class WarehouseEmployee
{
    public int WarehouseId { get; set; }
    public int EmployeeId { get; set; }
}

public sealed class Warehouse
{
    public int WarehouseId { get; set; }
    public string WarehouseCode { get; set; } = "";
    public string WarehouseName { get; set; } = "";
    public string? Address { get; set; }
    public string? Phone { get; set; }
    public bool IsActive { get; set; }
}

public sealed class Product
{
    public string OriginType { get; set; } = "UNKNOWN";
    public string? CountryOfOrigin { get; set; }
    public int ProductId { get; set; }
    public int CategoryId { get; set; }
    public int? BrandId { get; set; }
    public int UnitId { get; set; }
    public string ProductCode { get; set; } = "";
    public string ProductName { get; set; } = "";
    public string? Description { get; set; }
    public decimal MinStock { get; set; }
    public decimal? ListPrice { get; set; }
    public bool IsActive { get; set; }
}

public sealed class Category
{
    public int CategoryId { get; set; }
    public string CategoryName { get; set; } = "";
}

public sealed class Unit
{
    public int UnitId { get; set; }
    public string UnitName { get; set; } = "";
}
