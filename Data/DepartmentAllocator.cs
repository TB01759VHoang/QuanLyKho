using QuanLyKho.Models;

namespace QuanLyKho.Data;

/// <summary>Allocate outstanding quantities independently by SKU. Reproducible ordering also makes stale previews detectable.</summary>
public static class DepartmentAllocator
{
    private sealed record Demand(BatchLine Line,long Sent,decimal Need);
    public static DepartmentPlan Build(int warehouseId,string policy,BatchLine[] lines,PickBin[] bins,
        QueuePart[] queue,int[] tracked,HashSet<int>? fullOnly=null)
    {
        // Reallocate stock freed by indivisible requests. Keep the earliest serviceable
        // order when several full-only requests compete for proportional shares.
        var deferred=new HashSet<int>();
        if(policy=="ratio" && fullOnly is { Count: > 0 })
        {
            var available=AvailableByProduct(bins);
            foreach(var request in lines.GroupBy(l=>l.RequestId))
            {
                if(!fullOnly.Contains(request.Key) || request.Any(l=>l.Inactive || tracked.Contains(l.ProductId)
                    || l.Need<0 || decimal.Truncate(l.Need)!=l.Need)) continue;
                if(request.GroupBy(l=>l.ProductId).Any(sku=>sku.Sum(l=>l.Need)>available.GetValueOrDefault(sku.Key)))
                    deferred.Add(request.Key);
            }
        }
        while(true)
        {
            var result=Allocate(warehouseId,policy,lines,bins,queue,tracked,deferred);
            if(policy=="whole"||fullOnly==null||fullOnly.Count==0)return result;
            var split=result.Allocations.Where(a=>fullOnly.Contains(a.Line.RequestId)&&a.Exception==null)
                .GroupBy(a=>a.Line.RequestId).Where(g=>g.Any(a=>a.Waiting>0)&&g.Any(a=>a.Quantity>0)).ToList();
            if(split.Count==0)return result;
            if(policy=="ratio")deferred.Add(split.Last().Key);
            else deferred.Add(split.First().Key);
        }
    }

    private static Dictionary<int,decimal> AvailableByProduct(PickBin[] bins) =>
        bins.GroupBy(b=>b.ProductId).ToDictionary(g=>g.Key,
            g=>Math.Max(0,Math.Min(decimal.Floor(g.Min(x=>x.Available)),g.Sum(x=>decimal.Floor(x.Stock)))));

    private static DepartmentPlan Allocate(int warehouseId,string policy,BatchLine[] lines,PickBin[] bins,
        QueuePart[] queue,int[] tracked,HashSet<int> deferred)
    {
        if(policy is not ("fifo" or "urgent" or "whole" or "ratio"))throw new DepartmentRequestException("Chọn cách phân bổ hợp lệ.");
        var invalid=lines.GroupBy(l=>l.RequestId).ToDictionary(g=>g.Key,g=>
            deferred.Contains(g.Key)?"Người nhận chờ đủ cả phiếu":
            g.Any(l=>tracked.Contains(l.ProductId))?"Cần quy trình theo lô":
            g.Any(l=>l.Inactive)?"Sản phẩm ngừng hoạt động":
            g.Any(l=>l.Need<0||decimal.Truncate(l.Need)!=l.Need)?"Cần kiểm tra đơn vị tính":null);
        var valid=lines.Where(l=>invalid[l.RequestId] is null && l.Need>0).ToArray();
        var available=AvailableByProduct(bins);
        var wanted=valid.ToDictionary(l=>l.LineId,_=>0m);
        var parts=queue.ToLookup(x=>(x.RequestId,x.ProductId));
        IEnumerable<Demand> Split(BatchLine l)
        {
            var previous=parts[(l.RequestId,l.ProductId)].OrderBy(p=>p.SentEventId).ToArray();
            if(previous.Sum(p=>p.Quantity)!=l.Requested){yield return new(l,l.SentEvent,l.Need);yield break;}
            decimal issued=l.Issued;
            foreach(var part in previous)
            {
                decimal taken=Math.Min(issued,part.Quantity);
                issued-=taken;
                if(taken<part.Quantity)yield return new(l,part.SentEventId,part.Quantity-taken);
            }
        }
        if(policy=="whole")
        {
            foreach(var request in valid.GroupBy(l=>l.RequestId).OrderBy(g=>g.SelectMany(Split).Max(p=>p.Sent)).ThenBy(g=>g.Key))
            {
                if(request.Any(l=>l.Need>available.GetValueOrDefault(l.ProductId)))continue;
                foreach(var l in request){wanted[l.LineId]=l.Need;available[l.ProductId]-=l.Need;}
            }
        }
        else foreach(var product in valid.GroupBy(l=>l.ProductId))
        {
            decimal left=available.GetValueOrDefault(product.Key);
            var order=product.SelectMany(Split).OrderByDescending(d=>policy=="urgent"&&d.Line.UrgentReason!=null)
                .ThenBy(d=>d.Sent).ThenBy(d=>d.Line.RequestId).ToArray();
            if(policy=="ratio")
            {
                var total=product.Sum(l=>l.Need);decimal cap=Math.Min(left,total);
                // Decimal arithmetic with integral remainders. No fractional packaging or rounding up the last unit.
                var shares=product.Select(l=>new {Line=l,Exact=l.Need*cap}).ToArray();
                foreach(var s in shares){var n=decimal.Floor(s.Exact/total);wanted[s.Line.LineId]=n;left-=n;}
                foreach(var s in shares.OrderByDescending(s=>s.Exact%total).ThenBy(s=>s.Line.SentEvent).ThenBy(s=>s.Line.RequestId))
                    if(left>0 && wanted[s.Line.LineId]<s.Line.Need){wanted[s.Line.LineId]++;left--;}
            }
            else foreach(var d in order)
            {
                var give=Math.Min(d.Need,left);wanted[d.Line.LineId]+=give;left-=give;
            }
        }
        var remaining=bins.ToDictionary(b=>(b.ProductId,b.LocationId),b=>decimal.Floor(b.Stock));
        var sources=bins.OrderBy(b=>b.Code,StringComparer.Ordinal).ThenBy(b=>b.LocationId).ToLookup(b=>b.ProductId);
        List<BatchPick> picks=[];
        var ordered=lines.Where(l=>l.Need>0).OrderByDescending(l=>policy=="urgent"&&l.UrgentReason!=null)
            .ThenBy(l=>l.SentEvent).ThenBy(l=>l.RequestId).ThenBy(l=>l.LineId).ToArray();
        foreach(var l in ordered)
        {
            decimal need=wanted.GetValueOrDefault(l.LineId);
            foreach(var bin in sources[l.ProductId])
            {
                if(need<=0)break;
                var k=(l.ProductId,bin.LocationId);
                decimal give=Math.Min(need,remaining[k]);
                if(give<=0) continue;
                picks.Add(new(l.RequestId,l.LineId,l.ProductId,bin.LocationId,bin.Code,give));
                remaining[k]-=give;need-=give;
            }
        }
        if(picks.GroupBy(p=>p.RequestId).Any(g=>g.Count()>50))
            throw new DepartmentRequestException("Một phiếu cần hơn 50 phân bổ ô. Hãy tách cấp phiếu đó trước khi soạn lại.");
        return new(warehouseId,policy,ordered.Select(l=>new BatchAllocation(l,wanted.GetValueOrDefault(l.LineId),
            invalid[l.RequestId]??(policy=="whole"&&wanted.GetValueOrDefault(l.LineId)==0?"Chờ đủ cả phiếu":null))).ToArray(),picks.ToArray());
    }
}
