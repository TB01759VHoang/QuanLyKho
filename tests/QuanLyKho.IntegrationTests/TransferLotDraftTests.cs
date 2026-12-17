using System.Data;
using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class TransferLotDraftTests
{
    public static int Run()
    {
        int passed=0;string source=new('a',64),policy=new('b',16);var day=new DateOnly(2026,11,30);
        TransferLotDraftInput[] inputs=[new(100,1,1,"000000000000000a"),new(101,2,2,"000000000000000b")];
        string Hash(TransferLotDraftMode mode=TransferLotDraftMode.Move,int id=7,int revision=0,string? src=null,string? rule=null,DateOnly? date=null,TransferLotDraftInput[]? rows=null)
            =>TransferLotDraftRequest.Hash(mode,id,revision,src??source,rule??policy,date??day,rows??inputs);
        var header=new TransferLotDraftSeal(7,"M",1,1,1,0,7,source,new('c',64),policy,day,new(2026,11,29,18,0,0,DateTimeKind.Utc),2,2,1,2);
        TransferLotDraftNativeSnapshot[] native=[new(100,5,10,11,1,true,true,false,false),new(101,5,10,12,2,true,true,false,true)];
        TransferLotDraftProductSnapshot[] products=[new(5,true)];
        TransferLotDraftAllocationSnapshot[] allocations=[new(100,5,1,10,11,1,inputs[0].ExpectedBalanceVersion,"A",day.AddDays(-20),day.AddDays(1),true,header.SnapshotAtUtc.AddDays(-1),false),
            new(101,5,2,10,12,2,inputs[1].ExpectedBalanceVersion,"B",day.AddDays(-20),day.AddDays(2),true,header.SnapshotAtUtc.AddDays(-1),false)];
        string Seal(TransferLotDraftSeal? h=null,TransferLotDraftNativeSnapshot[]? n=null,TransferLotDraftProductSnapshot[]? p=null,TransferLotDraftAllocationSnapshot[]? a=null)
            =>TransferLotDraftRequest.SealHash(h??header,n??native,p??products,a??allocations);
        void Assert(bool ok){if(!ok)throw new Exception("Transfer draft protocol/guard assertion failed.");}
        void Check(string name,Action action){action();Console.WriteLine($"PASS LOT-TRANSFER-DRAFT-{++passed:D2} {name}");}
        void Reject<T>(Action action) where T:Exception{try{action();}catch(T){return;}throw new Exception("Expected "+typeof(T).Name);}
        ClaimsPrincipal User(string? employee="7",string[]? permissions=null,bool authenticated=true,bool admin=false)
        {
            var claims=new List<Claim>{new(Access.WarehouseClaim,"1")};if(employee is not null)claims.Add(new(Access.EmployeeClaim,employee));
            claims.AddRange((permissions??[Access.WarehouseRead,Access.Transfer]).Select(x=>new Claim(Access.PermissionClaim,x)));
            if(admin)claims.Add(new(ClaimTypes.Role,Access.Admin));return new(new ClaimsIdentity(claims,authenticated?"unit-test":null));
        }
        void Context(string catalog,Action<WarehouseDbContext,TransferLotDraftService> action)
        {
            using var db=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer("Server=invalid-transfer-unit;Database="+catalog+";Integrated Security=True;TrustServerCertificate=True").Options);
            action(db,new(db));Assert(db.Database.GetDbConnection().State==ConnectionState.Closed);
        }
        void Save(TransferLotDraftService service,ClaimsPrincipal? user=null,Guid? request=null,TransferLotDraftMode mode=TransferLotDraftMode.Move,int revision=0,TransferLotDraftInput[]? rows=null)
            =>service.SaveAsync(user??User(),request??Guid.NewGuid(),mode,7,revision,source,policy,day,rows??inputs,default).GetAwaiter().GetResult();
        Check("intent-hash-is-canonical-for-order-hex-case-and-decimal-scale",()=>{
            Assert(Hash()==Hash(rows:[inputs[1] with{Quantity=2.00m,ExpectedBalanceVersion=inputs[1].ExpectedBalanceVersion.ToUpperInvariant()},inputs[0] with{Quantity=1.00m}],
                src:source.ToUpperInvariant(),rule:policy.ToUpperInvariant()));
        });
        Check("intent-hash-binds-mode-document-revision-source-policy-and-local-day",()=>{
            string h=Hash();Assert(h!=Hash(TransferLotDraftMode.Ship)&&h!=Hash(id:8)&&h!=Hash(revision:1)&&h!=Hash(src:new('d',64))&&h!=Hash(rule:new('e',16))&&h!=Hash(date:day.AddDays(1)));
        });
        Check("intent-hash-binds-each-native-line-lot-quantity-and-rowversion",()=>{
            foreach(var row in new[]{inputs[0] with{TransferDetailId=102},inputs[0] with{LotId=3},inputs[0] with{Quantity=1.01m},inputs[0] with{ExpectedBalanceVersion="000000000000000C"}})
                Assert(Hash()!=Hash(rows:[row,inputs[1]]));
        });
        Check("invalid-mode-id-revision-or-token-is-rejected-without-SQL",()=>{
            Reject<TransferLotValidationException>(()=>Hash((TransferLotDraftMode)99));Reject<TransferLotValidationException>(()=>Hash(id:0));
            Reject<TransferLotValidationException>(()=>Hash(revision:-1));Reject<TransferLotValidationException>(()=>Hash(revision:int.MaxValue));
            Reject<TransferLotValidationException>(()=>Hash(src:"bad"));Reject<TransferLotValidationException>(()=>Hash(rule:new('x',16)));
            Reject<TransferLotValidationException>(()=>Hash(date:DateOnly.MinValue));
        });
        Check("request-lines-are-positive-bounded-unique-and-base-precision",()=>{
            Reject<TransferLotValidationException>(()=>Hash(rows:[]));Reject<TransferLotValidationException>(()=>Hash(rows:[inputs[0],inputs[0]]));
            Reject<TransferLotValidationException>(()=>Hash(rows:Enumerable.Range(1,501).Select(x=>new TransferLotDraftInput(x,1,1,policy)).ToArray()));
            foreach(var row in new[]{inputs[0] with{TransferDetailId=0},inputs[0] with{LotId=0},inputs[0] with{Quantity=0},inputs[0] with{Quantity=-1},
                inputs[0] with{Quantity=.001m},inputs[0] with{ExpectedBalanceVersion="bad"}})Reject<TransferLotValidationException>(()=>Hash(rows:[row]));
        });
        Check("culture-does-not-change-intent-or-immutable-seal",()=>{
            string h=Hash(),s=Seal();var before=CultureInfo.CurrentCulture;
            try{CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("ar-SA");Assert(Hash()==h&&Seal()==s);CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("vi-VN");Assert(Hash()==h&&Seal()==s);}
            finally{CultureInfo.CurrentCulture=before;}
        });
        Check("seal-survives-SQL-decimal-scale-and-UTC-kind-roundtrip",()=>{
            Assert(Seal()==Seal(header with{SnapshotAtUtc=DateTime.SpecifyKind(header.SnapshotAtUtc,DateTimeKind.Unspecified)},
                n:[native[1] with{Quantity=2.00m},native[0] with{Quantity=1.00m}],a:[allocations[1] with{Quantity=2.00m,BalanceVersion=allocations[1].BalanceVersion.ToUpperInvariant()},
                    allocations[0] with{Quantity=1.00m,SourceReceivedAt=DateTime.SpecifyKind(allocations[0].SourceReceivedAt!.Value,DateTimeKind.Unspecified)}]));
        });
        Check("seal-binds-employee-warehouses-mode-and-snapshot-time",()=>{
            foreach(var h in new[]{header with{EmployeeId=8},header with{FromWarehouseId=2},header with{ToWarehouseId=2},header with{Mode="S"},
                header with{SnapshotAtUtc=header.SnapshotAtUtc.AddTicks(1)}})Assert(Seal()!=Seal(h));
        });
        Check("seal-binds-counts-and-every-frozen-native-property",()=>{
            Assert(Seal()!=Seal(header with{AllocationCount=1}));
            foreach(var n in new[]{native[0] with{ProductId=6},native[0] with{FromLocationId=11},native[0] with{ToLocationId=12},native[0] with{Quantity=1.01m},
                native[0] with{IsTracked=false},native[0] with{ProductActive=false},native[0] with{FromQuarantine=true},native[0] with{ToQuarantine=true}})
                Assert(Seal()!=Seal(n:[n,native[1]]));
        });
        Check("seal-binds-SKU-expiry-and-selected-lot-metadata-age-cohort",()=>{
            Assert(Seal()!=Seal(p:[products[0] with{ExpiryRequired=false}]));
            foreach(var a in new[]{allocations[0] with{LotCode="RENAMED"},allocations[0] with{ManufactureDate=day.AddDays(-19)},allocations[0] with{ExpiryDate=day.AddDays(2)},
                allocations[0] with{IsVerified=false},allocations[0] with{SourceReceivedAt=null},allocations[0] with{SourceReceivedAt=header.SnapshotAtUtc},
                allocations[0] with{IsOpeningCohort=true},allocations[0] with{BalanceVersion="000000000000000C"},allocations[0] with{Quantity=1.01m}})
                Assert(Seal()!=Seal(a:[a,allocations[1]]));
        });
        Check("partial-or-swapped-payload-cannot-retain-the-old-receipt-seal",()=>{
            Assert(Seal()!=Seal(n:[native[0]])&&Seal()!=Seal(p:[])&&Seal()!=Seal(a:[allocations[0]]));
            Assert(Seal()!=Seal(a:[allocations[0] with{Quantity=2},allocations[1] with{Quantity=1}]));
        });
        Check("unauthenticated-or-unsupported-permission-is-denied-before-opening",()=>Context("QuanLyKho_Integration_Lots_UnitGuard",(db,service)=>{
            Reject<UnauthorizedAccessException>(()=>service.PreviewAsync(User(authenticated:false),7,default).GetAwaiter().GetResult());
            Reject<UnauthorizedAccessException>(()=>Save(service,User(permissions:[Access.Transfer])));
            Reject<UnauthorizedAccessException>(()=>Save(service,User(permissions:[Access.WarehouseRead,Access.Receive])));
        }));
        Check("missing-or-invalid-employee-including-admin-is-denied-before-opening",()=>Context("QuanLyKho_Integration_Lots_UnitGuard",(db,service)=>{
            foreach(string? employee in new string?[]{null,"0","-7"," 7","bad"})Reject<UnauthorizedAccessException>(()=>Save(service,User(employee:employee)));
            Reject<UnauthorizedAccessException>(()=>Save(service,User(employee:null,admin:true)));
        }));
        Check("demo-main-and-near-match-catalogs-are-denied-before-opening",()=>{
            foreach(string catalog in new[]{"QuanLyKho","QuanLyKho_Integration_Demo","QuanLyKho_Integration_Lots","quanlykho_Integration_Lots_Test"})
                Context(catalog,(db,service)=>{Reject<InvalidOperationException>(()=>service.PreviewAsync(User(),7,default).GetAwaiter().GetResult());Reject<InvalidOperationException>(()=>Save(service));});
        });
        Check("admin-and-source-export-permission-do-not-bypass-isolated-catalog",()=>Context("QuanLyKho_Integration_Demo",(db,service)=>{
            Reject<InvalidOperationException>(()=>Save(service,User(permissions:[],admin:true)));
            Reject<InvalidOperationException>(()=>Save(service,User(permissions:[Access.WarehouseRead,Access.Export]),mode:TransferLotDraftMode.Ship));
        }));
        Check("bad-preview-id-empty-request-and-invalid-save-intent-stop-before-opening",()=>Context("QuanLyKho_Integration_Lots_UnitGuard",(db,service)=>{
            Reject<TransferLotValidationException>(()=>service.PreviewAsync(User(),0,default).GetAwaiter().GetResult());
            Reject<TransferLotValidationException>(()=>Save(service,request:Guid.Empty));Reject<TransferLotValidationException>(()=>Save(service,mode:(TransferLotDraftMode)99));
            Reject<TransferLotValidationException>(()=>Save(service,revision:-1));Reject<TransferLotValidationException>(()=>Save(service,rows:[]));
        }));
        Console.WriteLine($"Transfer draft intent/seal/guard logic: {passed}/{passed}. No SQL transaction, role, scope assignment or replay execution claim.");return 0;
    }
}
