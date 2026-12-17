using System.Globalization;
using System.Security.Claims;

namespace QuanLyKho.Data;

public static class Access
{
    public const string RefundCreate="REFUND_CREATE";
    public const string RefundConfirm="REFUND_CONFIRM";
    public const string RefundHigh="REFUND_HIGH_CONFIRM";
    public const string SupplySuggest="SUPPLY_SUGGEST";
    public const string Audit="STOCK_AUDIT_READ";
    public const string Drive="ASSIGNED_DRIVE";
    public const string Admin = "Admin";
    public const string DepartmentRead = "DEPARTMENT_REQUEST_READ";
    public const string DepartmentCreate = "DEPARTMENT_REQUEST_CREATE";
    public const string DepartmentApprove = "DEPARTMENT_REQUEST_APPROVE";
    public const string DepartmentWarehouseApprove = "DEPARTMENT_WAREHOUSE_APPROVE";
    public const string DepartmentIssue = "DEPARTMENT_ISSUE_POST";
    public const string SalesRepresentative = "Nhân viên kinh doanh";
    public const string EditListPrice = "CATALOG_SELL_PRICE_EDIT";
    public const string CreateSalesCustomer = "SALES_CUSTOMER_CREATE";
    public const string SalesPrices = "SALES_PRICE_VIEW";
    public const string SalesStock = "SALES_STOCK_READ";
    public const string ViewPrices = "PRICES_VIEW";
    public const string CatalogRead = "CATALOG_READ";
    public const string WarehouseRead = "WAREHOUSE_READ";
    public const string ManageCatalog = "CATALOG_MANAGE";
    public const string PurchaseRead = "PURCHASE_READ";
    public const string PurchaseWrite = "PURCHASE_WRITE";
    public const string ApprovePurchase = "PURCHASE_APPROVE";
    public const string Receive = "IMPORT_RECEIVE";
    public const string Inspect = "IMPORT_INSPECT";
    public const string PostImport = "IMPORT_POST";
    public const string SalesRead = "SALES_READ";
    public const string SalesWrite = "SALES_WRITE";
    public const string ApproveSales = "SALES_APPROVE";
    public const string Export = "EXPORT_WRITE";
    public const string PostExport = "EXPORT_POST";
    public const string Deliver = "DELIVERY_WRITE";
    public const string Transfer = "TRANSFER_WRITE";
    public const string PostTransfer = "TRANSFER_POST";
    public const string ReturnWrite = "RETURN_WRITE";
    public const string PostReturn = "RETURN_POST";
    public const string Count = "COUNT_WRITE";
    public const string ApproveCount = "COUNT_APPROVE";
    public const string PostCount = "COUNT_POST";
    public const string EmployeeClaim = "employee_id";
    public const string WarehouseClaim = "warehouse_id";
    public const string PermissionClaim = "permission";

    public static bool Can(ClaimsPrincipal user, string permission) =>
        user.IsInRole(Admin) || user.HasClaim(PermissionClaim, permission);

    public static bool CanAccess(ClaimsPrincipal user, int warehouseId) =>
        user.IsInRole(Admin) || user.HasClaim(WarehouseClaim, InvariantId(warehouseId));

    public static int[] AssignedWarehouses(ClaimsPrincipal user) =>
        user.FindAll(WarehouseClaim).Select(claim => int.Parse(claim.Value, CultureInfo.InvariantCulture)).ToArray();

    public static string InvariantId(int id) => id.ToString(CultureInfo.InvariantCulture);
}
