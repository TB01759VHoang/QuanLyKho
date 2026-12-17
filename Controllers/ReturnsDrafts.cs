using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed partial class ReturnsController
{
    [HttpPost,Authorize(Policy=Access.ReturnWrite),ServiceFilter(typeof(ReturnLotHttpGate))]
    [RequestSizeLimit(131072)]
    public async Task<IActionResult> SaveCustomerLotDraft(int id,CustomerReturnLotDraftForm form,CancellationToken ct)
    {
        if(id<=0)return NotFound();
        int? warehouseId=await ReturnWarehouseAsync("customer",id,ct);
        if(!warehouseId.HasValue)return NotFound();
        if(!Access.CanAccess(User,warehouseId.Value))return Forbid();
        if(form.RequestId==Guid.Empty)ModelState.AddModelError(nameof(form.RequestId),"Thiếu mã yêu cầu lưu phân bổ.");
        if(form.Lines is null||form.Lines.Any(line=>line is null))ModelState.AddModelError(nameof(form.Lines),"Danh sách phân bổ có dòng không hợp lệ.");
        if(!ModelState.IsValid)
        {
            TempData["LotDraftError"]="Phân bổ chưa hợp lệ. Mở lại phiếu, kiểm tra lượng từng lô rồi lưu lại.";
            return RedirectToAction(nameof(Details),new{kind="customer",id});
        }
        CustomerReturnLotInput[] inputs=form.Lines!.Where(line=>line.Quantity>0)
            .Select(line=>new CustomerReturnLotInput(line.ReturnDetailId,line.SourcePostingId,line.LotId,line.Quantity)).ToArray();
        try
        {
            var result=await customerLotDraft.SaveAsync(User,form.RequestId,id,form.ExpectedRevision,form.ExpectedSourceVersion,inputs,ct);
            TempData["LotDraftSuccess"]=result.AlreadySaved?"Phân bổ lô đã được lưu trước đó.":"Đã lưu phân bổ lô. Phiếu chưa được ghi sổ.";
        }
        catch(UnauthorizedAccessException){return Forbid();}
        catch(CustomerReturnLotValidationException error)
        {TempData["LotDraftError"]=error.Message;}
        catch(Exception error) when(error is not OperationCanceledException)
        {
            TempData["LotDraftError"]="Chưa xác nhận được kết quả lưu phân bổ. Tải lại phiếu để đối soát trước khi thử lại.";
            logger.LogError(error,"Customer lot-return save failed for return {ReturnId}",id);
        }
        return RedirectToAction(nameof(Details),new{kind="customer",id});
    }

    [HttpPost,Authorize(Policy=Access.ReturnWrite),ServiceFilter(typeof(ReturnLotHttpGate))]
    [RequestSizeLimit(131072)]
    public async Task<IActionResult> SaveSupplierLotDraft(int id,SupplierReturnLotDraftForm form,CancellationToken ct)
    {
        if(id<=0)return NotFound();
        int? warehouseId=await ReturnWarehouseAsync("supplier",id,ct);
        if(!warehouseId.HasValue)return NotFound();
        if(!Access.CanAccess(User,warehouseId.Value))return Forbid();
        if(form.RequestId==Guid.Empty)ModelState.AddModelError(nameof(form.RequestId),"Thiếu mã yêu cầu lưu phân bổ.");
        if(form.Lines is null||form.Lines.Any(line=>line is null))ModelState.AddModelError(nameof(form.Lines),"Danh sách phân bổ có dòng không hợp lệ.");
        if(form.Lines?.Any(line=>line?.Quantity>0)!=true)ModelState.AddModelError(nameof(form.Lines),"Nhập lượng dương cho ít nhất một lô.");
        if(form.Lines?.Any(line=>line?.Quantity>0&&(line.ExpectedBalanceVersion.Length!=16||!line.ExpectedBalanceVersion.All(Uri.IsHexDigit)))==true)
            ModelState.AddModelError(nameof(form.Lines),"Phiên bản số dư của lô được chọn không hợp lệ.");
        if(!ModelState.IsValid)
        {
            TempData["LotDraftError"]="Phân bổ chưa hợp lệ. Mở lại phiếu, kiểm tra lượng từng lô rồi lưu lại.";
            return RedirectToAction(nameof(Details),new{kind="supplier",id});
        }
        SupplierReturnLotInput[] inputs=form.Lines!.Where(line=>line.Quantity>0)
            .Select(line=>new SupplierReturnLotInput(line.PurchaseReturnDetailId,line.SourcePostingId,line.LotId,line.Quantity,
                line.ExpectedBalanceVersion)).ToArray();
        try
        {
            var result=await supplierLotDraft.SaveAsync(User,form.RequestId,id,form.ExpectedRevision,form.ExpectedSourceVersion,
                form.ExpectedPolicyVersion,form.ExpectedWarehouseDate,inputs,ct);
            TempData["LotDraftSuccess"]=result.AlreadySaved?"Phân bổ trả NCC đã được lưu trước đó.":"Đã lưu phân bổ trả NCC. Phiếu chưa được ghi sổ.";
        }
        catch(UnauthorizedAccessException){return Forbid();}
        catch(SupplierReturnLotValidationException error)
        {TempData["LotDraftError"]=error.Message;}
        catch(Exception error) when(error is not OperationCanceledException)
        {
            TempData["LotDraftError"]="Chưa xác nhận được kết quả lưu phân bổ. Tải lại phiếu để đối soát trước khi thử lại.";
            logger.LogError(error,"Supplier lot-return save failed for return {ReturnId}",id);
        }
        return RedirectToAction(nameof(Details),new{kind="supplier",id});
    }

    [HttpGet, Authorize(Policy = Access.ReturnWrite)]
    public async Task<IActionResult> Edit(string kind, int id, CancellationToken ct)
    {
        if (!ValidKind(kind)) return NotFound();
        int? warehouseId = await ReturnWarehouseAsync(kind, id, ct);
        if (!warehouseId.HasValue) return NotFound();
        if (!Access.CanAccess(User, warehouseId.Value)) return Forbid();
        var details = await ReadAsync(kind, id, Guid.Empty, ct);
        if (details.Status != "APPROVED") return Conflict();
        var form = await PopulateAsync(new ReturnForm
        {
            EditId = id, Kind = kind, SourceId = details.SourceId, WarehouseId = warehouseId.Value,
            Code = details.Code, Reason = details.Reason
        }, ct);
        if (kind == "customer")
        {
            var header = await db.SalesReturns.AsNoTracking().SingleAsync(row => row.SalesReturnId == id, ct);
            var lines = await db.ReturnDetails.AsNoTracking().Where(row => row.SalesReturnId == id).OrderBy(row => row.ReturnDetailId).ToListAsync(ct);
            form.Version = DraftVersion.For(header, lines);
            form.Lines = lines.Select(line => new ReturnLineInput { SourceLineId = line.ExportDetailId,
                LocationId = line.LocationId, Quantity = line.Quantity, Condition = line.Condition }).ToList();
        }
        else
        {
            var header = await db.PurchaseReturns.AsNoTracking().SingleAsync(row => row.PurchaseReturnId == id, ct);
            var lines = await db.PurchaseReturnDetails.AsNoTracking().Where(row => row.PurchaseReturnId == id).OrderBy(row => row.PurchaseReturnDetailId).ToListAsync(ct);
            form.Version = DraftVersion.For(header, lines);
            form.Lines = lines.Select(line => new ReturnLineInput { SourceLineId = line.ImportDetailId,
                LocationId = line.LocationId, Quantity = line.Quantity }).ToList();
        }
        Normalize(form);
        return View("Create", form);
    }

    [HttpPost, Authorize(Policy = Access.ReturnWrite)]
    public async Task<IActionResult> Edit(string kind, int id, ReturnForm form, CancellationToken ct)
    {
        if (!ValidKind(kind)) return NotFound();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        SalesReturn? customerReturn = null;
        PurchaseReturn? supplierReturn = null;
        string version;
        int warehouseId, sourceId;
        if (kind == "customer")
        {
            customerReturn = await db.SalesReturns.FromSqlInterpolated($"SELECT * FROM dbo.SalesReturns WITH (UPDLOCK,HOLDLOCK) WHERE SalesReturnId={id}").SingleOrDefaultAsync(ct);
            if (customerReturn is null) return NotFound();
            if (!Access.CanAccess(User, customerReturn.WarehouseId)) return Forbid();
            if (customerReturn.Status != "APPROVED") return Conflict();
            warehouseId = customerReturn.WarehouseId;
            sourceId = customerReturn.ExportId;
            var lines = await db.ReturnDetails.AsNoTracking().Where(row => row.SalesReturnId == id).OrderBy(row => row.ReturnDetailId).ToListAsync(ct);
            version = DraftVersion.For(customerReturn, lines);
        }
        else
        {
            supplierReturn = await db.PurchaseReturns.FromSqlInterpolated($"SELECT * FROM dbo.PurchaseReturns WITH (UPDLOCK,HOLDLOCK) WHERE PurchaseReturnId={id}").SingleOrDefaultAsync(ct);
            if (supplierReturn is null) return NotFound();
            if (!Access.CanAccess(User, supplierReturn.WarehouseId)) return Forbid();
            if (supplierReturn.Status != "APPROVED") return Conflict();
            warehouseId = supplierReturn.WarehouseId;
            sourceId = supplierReturn.ImportId;
            var lines = await db.PurchaseReturnDetails.AsNoTracking().Where(row => row.PurchaseReturnId == id).OrderBy(row => row.PurchaseReturnDetailId).ToListAsync(ct);
            version = DraftVersion.For(supplierReturn, lines);
        }
        form.EditId = id;
        form.Kind = kind;
        form.SourceId = sourceId;
        form.WarehouseId = warehouseId;
        await PopulateAsync(form, ct);
        var selected = ValidateLines(form);
        if (version != form.Version) ModelState.AddModelError("", "Phiếu đã thay đổi ở phiên khác. Mở lại để chỉnh sửa.");
        if (!ModelState.IsValid)
        {
            await transaction.RollbackAsync(ct);
            Normalize(form);
            return View("Create", form);
        }
        var originals = form.SourceLines.ToDictionary(line => line.Id);
        try
        {
            if (customerReturn is not null)
            {
                await db.ReturnDetails.Where(row => row.SalesReturnId == id).ExecuteDeleteAsync(ct);
                customerReturn.ReturnCode = form.Code.Trim();
                customerReturn.Reason = form.Reason;
                db.ReturnDetails.AddRange(selected.Select(line => new ReturnDetail
                {
                    SalesReturnId = id, ExportId = sourceId, ExportDetailId = line.SourceLineId,
                    ProductId = originals[line.SourceLineId].ProductId, WarehouseId = warehouseId,
                    LocationId = line.LocationId, Quantity = line.Quantity, Condition = line.Condition
                }));
            }
            else
            {
                await db.PurchaseReturnDetails.Where(row => row.PurchaseReturnId == id).ExecuteDeleteAsync(ct);
                supplierReturn!.ReturnCode = form.Code.Trim();
                supplierReturn.Reason = form.Reason;
                db.PurchaseReturnDetails.AddRange(selected.Select(line => new PurchaseReturnDetail
                {
                    PurchaseReturnId = id, ImportId = sourceId, ImportDetailId = line.SourceLineId,
                    ProductId = originals[line.SourceLineId].ProductId, WarehouseId = warehouseId,
                    LocationId = line.LocationId, Quantity = line.Quantity
                }));
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (Exception error) when (DocumentRules.IsConflict(error))
        {
            await transaction.RollbackAsync(ct);
            ModelState.AddModelError("", "Mã trả đã tồn tại hoặc dữ liệu nguồn đã thay đổi.");
            Normalize(form);
            return View("Create", form);
        }
        return RedirectToAction(nameof(Details), new { kind, id });
    }

    [HttpPost, Authorize(Policy = Access.ReturnWrite)]
    public async Task<IActionResult> Cancel(string kind, int id, CancellationToken ct)
    {
        if (!ValidKind(kind)) return NotFound();
        int? warehouseId = await ReturnWarehouseAsync(kind, id, ct);
        if (!warehouseId.HasValue) return NotFound();
        if (!Access.CanAccess(User, warehouseId.Value)) return Forbid();
        int changed = kind == "customer"
            ? await db.SalesReturns.Where(row => row.SalesReturnId == id && (row.Status == "NEW" || row.Status == "APPROVED"))
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, "CANCELLED"), ct)
            : await db.PurchaseReturns.Where(row => row.PurchaseReturnId == id && (row.Status == "NEW" || row.Status == "APPROVED"))
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, "CANCELLED"), ct);
        if (changed == 0) return Conflict();
        return RedirectToAction(nameof(Details), new { kind, id });
    }
}


