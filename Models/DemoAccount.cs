namespace QuanLyKho.Models;

public sealed record DemoAccount(int Id, string UserName, string FullName, string[] Roles,
    string? Department, string[] Warehouses, bool AllWarehouses, string[] Functions,
    string[] ScopeNotes, bool CanLogin, string? UnavailableReason, bool IsCurrent);
