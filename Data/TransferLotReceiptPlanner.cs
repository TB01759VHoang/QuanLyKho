using QuanLyKho.Models;

namespace QuanLyKho.Data;

public static partial class TransferLotPlanner
{
    public static TransferLotReceiptPlan PlanReceive(TransferLotDocument document,WarehouseLotPolicy destinationPolicy,DateTimeOffset now,
        IReadOnlyList<TransferLotLine> lines,IReadOnlyList<TransferLotLocation> locations,TransferLotShipment shipment,
        IReadOnlyList<TransferLotOrigin> origins,IReadOnlyList<TransferLotSettlement> settled,IReadOnlyList<TransferLotNativeProgress> nativeProgress,
        IReadOnlyList<TransferLotNativeReceiveInput> nativeInputs,IReadOnlyList<TransferLotReceiveInput> inputs,
        IReadOnlyList<LotReceiptIdentity> currentLots,IReadOnlyList<TransferLotBalance> destinationBalances,TransferLotReceiveAuthority authority,string? note)
    {
        ArgumentNullException.ThrowIfNull(shipment);ArgumentNullException.ThrowIfNull(origins);ArgumentNullException.ThrowIfNull(settled);
        ArgumentNullException.ThrowIfNull(nativeProgress);ArgumentNullException.ThrowIfNull(nativeInputs);ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(currentLots);ArgumentNullException.ThrowIfNull(destinationBalances);ArgumentNullException.ThrowIfNull(authority);
        var context=Context(document,lines,locations,"IN_TRANSIT");DateOnly day=Day(destinationPolicy,now,document.ToWarehouseId);
        if(authority.EmployeeId<=0||!authority.HasDestinationWarehouse||!authority.CanReceive)
            throw Invalid("PERMISSION","Cần nhân viên và quyền nhận hàng hiện tại trong kho đích.");
        if(shipment.PostingId<=0||shipment.TransferId!=document.TransferId||shipment.FromWarehouseId!=document.FromWarehouseId
            ||shipment.ToWarehouseId!=document.ToWarehouseId||shipment.EmployeeId<=0||shipment.ShippedAtUtc>now)
            throw Invalid("SHIPMENT","Cần đúng bút toán xuất nguồn đã chốt; không nhận từ phiếu cũ thiếu provenance lô.");
        var current=new Dictionary<int,LotReceiptIdentity>();
        foreach(var lot in currentLots)
            if(!Identity(lot)||!current.TryAdd(lot.LotId,lot))throw Invalid("LOT_METADATA","Nhận diện lô hiện tại không hợp lệ hoặc bị trùng.");
        var byItem=new Dictionary<long,TransferLotOrigin>();var seen=new HashSet<(int Detail,int Lot)>();
        foreach(var origin in origins)
        {
            if(origin is null||origin.ShipmentItemId<=0||origin.PostingId!=shipment.PostingId||origin.TransferId!=document.TransferId
                ||!context.Lines.TryGetValue(origin.TransferDetailId,out var line)||!line.IsTracked||!Identity(origin.Lot)||!origin.Lot.IsVerified
                ||origin.Lot.ProductId!=line.ProductId||origin.FromWarehouseId!=line.FromWarehouseId||origin.FromLocationId!=line.FromLocationId
                ||origin.ToWarehouseId!=line.ToWarehouseId||origin.ToLocationId!=line.ToLocationId||!Positive(origin.Quantity)
                ||origin.Quantity>line.Quantity||!byItem.TryAdd(origin.ShipmentItemId,origin)||!seen.Add((origin.TransferDetailId,origin.Lot.LotId)))
                throw Invalid("ORIGIN","Sổ xuất lô không khớp đầy đủ dòng native, kho/ô nguồn–đích hoặc định danh nguồn.");
            if(!current.TryGetValue(origin.Lot.LotId,out var lot)||lot!=origin.Lot)
                throw Invalid("LOT_METADATA","Mã lô, SKU, ngày sản xuất/hạn hoặc xác minh đã đổi sau khi xuất; cần quản lý đối soát.");
        }
        foreach(var line in lines.Where(x=>x.IsTracked))
            if(Bounded(origins.Where(x=>x.TransferDetailId==line.TransferDetailId).Select(x=>x.Quantity),RowMax,"ORIGIN")!=line.Quantity)
                throw Invalid("LEGACY_PROVENANCE","Sổ lô phải phủ đủ lượng đã xuất của từng dòng; không suy diễn lô cho hàng trên đường cũ.");
        var usage=byItem.Keys.ToDictionary(x=>x,_=>(Received:0m,Lost:0m));
        var postingContexts=new Dictionary<long,(int Receipt,int Employee,DateTimeOffset At,string? Note)>();
        var receiptPostings=new Dictionary<int,long>();var used=new HashSet<(long Posting,long Item)>();
        foreach(var row in settled)
        {
            if(row is null||row.PostingId<=0||row.PostingId==shipment.PostingId||row.TransferReceiptId<=0||row.TransferId!=document.TransferId
                ||!byItem.TryGetValue(row.ShipmentItemId,out var origin)||row.TransferDetailId!=origin.TransferDetailId
                ||row.ProductId!=origin.Lot.ProductId||row.LotId!=origin.Lot.LotId||!DocumentRules.IsAmount(row.Quantity)||!DocumentRules.IsAmount(row.LostQuantity)
                ||row.Quantity+row.LostQuantity<=0||row.EmployeeId<=0||row.RecordedAtUtc<shipment.ShippedAtUtc||row.RecordedAtUtc>now
                ||(row.LostQuantity>0?(row.LossConfirmedByEmployeeId!=row.EmployeeId||string.IsNullOrWhiteSpace(row.Note)):row.LossConfirmedByEmployeeId is not null)
                ||row.Note?.Length>250||!used.Add((row.PostingId,row.ShipmentItemId)))
                throw Invalid("SETTLEMENT_AUDIT","Sổ nhận/mất thiếu nguồn, người xác nhận, lý do hoặc bị trùng; dừng để đối soát.");
            var receiptContext=(row.TransferReceiptId,row.EmployeeId,row.RecordedAtUtc,row.Note);
            if((postingContexts.TryGetValue(row.PostingId,out var existing)&&existing!=receiptContext)
                ||(receiptPostings.TryGetValue(row.TransferReceiptId,out long posting)&&posting!=row.PostingId))
                throw Invalid("SETTLEMENT_AUDIT","Một đợt nhận phải có đúng một bút toán, người xác nhận, thời điểm và ghi chú.");
            postingContexts[row.PostingId]=receiptContext;receiptPostings[row.TransferReceiptId]=row.PostingId;
            var prior=usage[row.ShipmentItemId];decimal received=prior.Received+row.Quantity,lost=prior.Lost+row.LostQuantity;
            if(received+lost>origin.Quantity)throw Invalid("OVER_SETTLED","Lượng đã nhận cộng mất vượt lượng xuất của chính lô nguồn.");
            usage[row.ShipmentItemId]=(received,lost);
        }
        var native=new Dictionary<int,TransferLotNativeProgress>();
        foreach(var row in nativeProgress)
        {
            if(row is null||!context.Lines.TryGetValue(row.TransferDetailId,out var line)||!DocumentRules.IsAmount(row.Received)
                ||!DocumentRules.IsAmount(row.Lost)||!DocumentRules.IsAmount(row.Pending)||row.Received+row.Lost+row.Pending!=line.Quantity
                ||!native.TryAdd(row.TransferDetailId,row))throw Invalid("NATIVE_PROGRESS","Cần đầy đủ tiến độ native đúng phiếu và không âm.");
            if(line.IsTracked)
            {
                var items=origins.Where(x=>x.TransferDetailId==line.TransferDetailId).Select(x=>usage[x.ShipmentItemId]).ToArray();
                if(items.Sum(x=>x.Received)!=row.Received||items.Sum(x=>x.Lost)!=row.Lost)
                    throw Invalid("LEGACY_PROVENANCE","Tổng nhận/mất lô không khớp tiến độ native, kể cả dữ liệu nhận cũ thiếu lô.");
            }
        }
        if(native.Count!=lines.Count)throw Invalid("NATIVE_PROGRESS","Không được bỏ qua dòng native chưa xử lý, kể cả SKU không theo lô.");
        if(nativeInputs.Count is <1 or >50||inputs.Count>500)throw Invalid("QUANTITY","Cần 1–50 dòng nhận native và tối đa 500 phân bổ nhận/mất theo lô.");
        var nativeById=new Dictionary<int,TransferLotNativeReceiveInput>();
        foreach(var input in nativeInputs)
        {
            if(input is null||!native.TryGetValue(input.TransferDetailId,out var progress)||!DocumentRules.IsAmount(input.Quantity)
                ||!DocumentRules.IsAmount(input.LostQuantity)||input.Quantity+input.LostQuantity<=0||input.Quantity+input.LostQuantity>progress.Pending
                ||!nativeById.TryAdd(input.TransferDetailId,input))throw Invalid("NATIVE_INPUT","Lượng nhận/mất trùng dòng, sai phiếu hoặc vượt phần native đang vận chuyển.");
            var line=context.Lines[input.TransferDetailId];var target=context.Locations[line.ToLocationId];
            if(input.Quantity>0&&(!document.ToWarehouseActive||!line.ProductActive||!target.IsActive||target.IsQuarantine))
                throw Invalid("LOCATION","Lượng nhận vật lý cần SKU, kho và đúng ô đích hoạt động, ngoài cách ly.");
        }
        bool hasLoss=nativeInputs.Any(x=>x.LostQuantity>0);
        if(hasLoss&&(!authority.HasSourceWarehouse||!authority.CanConfirmLoss))
            throw Invalid("LOSS_PERMISSION","Chốt mất hàng cần quyền quản lý và phạm vi cả hai kho.");
        bool discrepancy=hasLoss||nativeProgress.Any(x=>x.Pending>(nativeById.TryGetValue(x.TransferDetailId,out var input)?input.Quantity:0));
        if(note?.Length>250||discrepancy&&string.IsNullOrWhiteSpace(note))
            throw Invalid("NOTE","Nhận thiếu hoặc mất hàng phải có giải thích; ghi chú tối đa 250 ký tự.");
        var selected=new Dictionary<long,TransferLotReceiveInput>();var lineTotals=new Dictionary<int,(decimal Received,decimal Lost)>();
        foreach(var input in inputs)
        {
            if(input is null||!byItem.TryGetValue(input.ShipmentItemId,out var origin)||!DocumentRules.IsAmount(input.Quantity)
                ||!DocumentRules.IsAmount(input.LostQuantity)||input.Quantity+input.LostQuantity<=0||!selected.TryAdd(input.ShipmentItemId,input))
                throw Invalid("LOT_INPUT","Phân bổ nhận/mất phải thuộc đúng item lô đã xuất, không trùng và không có số không/âm/lẻ quá hai chữ số.");
            var prior=usage[input.ShipmentItemId];
            if(input.Quantity+input.LostQuantity>origin.Quantity-prior.Received-prior.Lost)
                throw Invalid("OVER_PENDING","Lượng nhận cộng mất vượt phần đang vận chuyển của chính lô nguồn.");
            var total=lineTotals.GetValueOrDefault(origin.TransferDetailId);
            lineTotals[origin.TransferDetailId]=(total.Received+input.Quantity,total.Lost+input.LostQuantity);
        }
        foreach(var line in lines.Where(x=>x.IsTracked))
        {
            var total=lineTotals.GetValueOrDefault(line.TransferDetailId);nativeById.TryGetValue(line.TransferDetailId,out var input);
            if(total.Received!=(input?.Quantity??0)||total.Lost!=(input?.LostQuantity??0))
                throw Invalid("TOTAL","Nhận và mất theo lô phải khớp riêng hai lượng native của từng dòng; không bù giữa các lô/dòng.");
        }
        var products=lines.Where(x=>x.IsTracked).Select(x=>x.ProductId).ToHashSet();
        var destination=Balances(destinationBalances,document.ToWarehouseId,products,context.Locations);
        foreach(var balance in destination.Values)
            if(!current.TryGetValue(balance.Lot.LotId,out var currentLot)||currentLot!=balance.Lot)
                throw Invalid("BALANCE_SNAPSHOT","Metadata số dư đích không khớp danh mục lô hiện tại.");
        var additions=selected.Values.Where(x=>x.Quantity>0).GroupBy(x=>{
            var o=byItem[x.ShipmentItemId];return(Product:o.Lot.ProductId,Location:o.ToLocationId,Lot:o.Lot.LotId);
        }).OrderBy(x=>x.Key.Product).ThenBy(x=>x.Key.Location).ThenBy(x=>x.Key.Lot).Select(group=>{
            decimal quantity=Bounded(group.Select(x=>x.Quantity),RowMax,"DESTINATION_CAPACITY");destination.TryGetValue(group.Key,out var balance);
            if(quantity>RowMax-(balance?.Quantity??0))throw Invalid("DESTINATION_CAPACITY","Số dư lô đích sau nhận vượt miền decimal(18,2).");
            return new TransferLotDestinationDelta(document.ToWarehouseId,group.Key.Location,group.Key.Product,group.Key.Lot,quantity,balance?.BalanceVersion.ToUpperInvariant());
        }).ToArray();
        foreach(var cell in additions.GroupBy(x=>(x.ProductId,x.LocationId)))
        {
            decimal before=Bounded(destination.Values.Where(x=>x.Lot.ProductId==cell.Key.ProductId&&x.LocationId==cell.Key.LocationId).Select(x=>x.Quantity),RowMax,"DESTINATION_CAPACITY");
            if(Bounded(cell.Select(x=>x.Quantity),RowMax,"DESTINATION_CAPACITY")>RowMax-before)
                throw Invalid("DESTINATION_CAPACITY","Tổng ô đích sau nhận vượt miền số lượng native; không được chỉ kiểm từng lô.");
        }
        var allocations=selected.Values.OrderBy(x=>x.ShipmentItemId).Select(input=>{
            var origin=byItem[input.ShipmentItemId];destination.TryGetValue((origin.Lot.ProductId,origin.ToLocationId,origin.Lot.LotId),out var balance);
            return new TransferLotReceiveAllocation(origin,input.Quantity,input.LostQuantity,input.Quantity>0?now.ToUniversalTime():null,
                input.Quantity>0?balance?.BalanceVersion.ToUpperInvariant():null,authority.EmployeeId,input.LostQuantity>0?authority.EmployeeId:null);
        }).ToArray();
        var lotProgress=origins.OrderBy(x=>x.ShipmentItemId).Select(origin=>{
            var prior=usage[origin.ShipmentItemId];selected.TryGetValue(origin.ShipmentItemId,out var input);
            decimal received=prior.Received+(input?.Quantity??0),lost=prior.Lost+(input?.LostQuantity??0);
            return new TransferLotTransitProgress(origin.ShipmentItemId,origin.TransferDetailId,origin.Lot.ProductId,origin.Lot.LotId,
                origin.Quantity,received,lost,origin.Quantity-received-lost);
        }).ToArray();
        var after=nativeProgress.OrderBy(x=>x.TransferDetailId).Select(row=>{
            nativeById.TryGetValue(row.TransferDetailId,out var input);decimal received=input?.Quantity??0,lost=input?.LostQuantity??0;
            return new TransferLotNativeProgress(row.TransferDetailId,row.Received+received,row.Lost+lost,row.Pending-received-lost);
        }).ToArray();
        return new(day,authority.EmployeeId,string.IsNullOrWhiteSpace(note)?null:note.Trim(),after.All(x=>x.Pending==0),
            Array.AsReadOnly(allocations),Array.AsReadOnly(additions),Array.AsReadOnly(lotProgress),Array.AsReadOnly(after));
    }

    private static decimal Bounded(IEnumerable<decimal> values,decimal maximum,string code)
    {
        decimal total=0;foreach(decimal value in values){if(value<0||value>maximum-total)throw Invalid(code,"Tổng số lượng vượt miền cho phép; cần đối soát nguồn.");total+=value;}return total;
    }
}
