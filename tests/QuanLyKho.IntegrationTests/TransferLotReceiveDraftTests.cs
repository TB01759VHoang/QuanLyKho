using System.Data;
using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class TransferLotReceiveDraftTests
{
    public static int Run()
    {
        int passed=0;var day=new DateOnly(2026,11,30);string source=new('a',64),policy=new('b',16);
        TransferLotNativeReceiveInput[] nativeInput=[new(100,9,0)];TransferLotReceiveInput[] lotInput=[new(1000,5,0),new(1001,4,0)];
        TransferLotReceiveNativeSnapshot[] native=[new(100,5,10,20,10,true,0,0,10,true,9,0),new(101,6,10,20,7,false,0,0,7,false,0,0)];
        TransferLotDraftProductSnapshot[] products=[new(5,true)];
        TransferLotReceiveOriginSnapshot[] origins=[new(1000,100,5,1,6,0,0,5,0,"000000000000000a"),new(1001,100,5,2,4,0,0,4,0,null)];
        var header=new TransferLotReceiveDraftSeal(Guid.Parse("11111111-2222-3333-4444-555555555555"),7,50,1,2,1,0,8,source,new('c',64),policy,day,new(2026,11,29,18,0,0,DateTimeKind.Utc),"partial",null,2,1,2,1,2);
        string Hash(int id=7,int revision=0,string? src=null,string? pol=null,DateOnly? date=null,TransferLotNativeReceiveInput[]? n=null,TransferLotReceiveInput[]? l=null,string? note="partial")
            =>TransferLotReceiveDraftRequest.Hash(id,revision,src??source,pol??policy,date??day,n??nativeInput,l??lotInput,note);
        string Seal(TransferLotReceiveDraftSeal? h=null,TransferLotReceiveNativeSnapshot[]? n=null,TransferLotDraftProductSnapshot[]? p=null,TransferLotReceiveOriginSnapshot[]? o=null)
            =>TransferLotReceiveDraftRequest.SealHash(h??header,n??native,p??products,o??origins);
        void Verify(TransferLotReceiveDraftSeal? h=null,TransferLotReceiveNativeSnapshot[]? n=null,TransferLotDraftProductSnapshot[]? p=null,TransferLotReceiveOriginSnapshot[]? o=null)
        {
            var hh=h??header;var nn=n??native;var oo=o??origins;var pp=p??products;
            hh=hh with{RequestHash=TransferLotReceiveDraftRequest.Hash(hh.TransferId,hh.ExpectedRevision,hh.SourceVersion,hh.PolicyVersion,hh.WarehouseDate,
                nn.Where(x=>x.IsSelected).Select(x=>new TransferLotNativeReceiveInput(x.TransferDetailId,x.Quantity,x.LostQuantity)).ToArray(),
                oo.Where(x=>x.Quantity+x.LostQuantity>0).Select(x=>new TransferLotReceiveInput(x.ShipmentItemId,x.Quantity,x.LostQuantity)).ToArray(),hh.Note)};
            TransferLotReceiveDraftRequest.Verify(hh,nn,pp,oo,TransferLotReceiveDraftRequest.SealHash(hh,nn,pp,oo));
        }
        void Assert(bool value){if(!value)throw new Exception("Transfer receipt draft protocol assertion failed.");}
        void Check(string name,Action action){action();Console.WriteLine($"PASS LOT-RECEIVE-DRAFT-{++passed:D2} {name}");}
        void Reject(Action action,string? code=null){try{action();}catch(TransferLotValidationException e)when(code is null||e.Code==code){return;}throw new Exception("Expected receipt draft validation rejection "+code);}
        Check("intent-canonicalizes-order-hex-case-decimal-scale-and-note-whitespace",()=>{
            Assert(Hash()==Hash(src:source.ToUpperInvariant(),pol:policy.ToUpperInvariant(),n:[new(100,9.00m,0.00m)],l:[new(1001,4.00m,0),new(1000,5.00m,0)],note:" partial "));
            Assert(Hash(note:" ")==Hash(note:null));
        });
        Check("intent-binds-transfer-revision-source-policy-local-day-and-note",()=>{
            string h=Hash();Assert(h!=Hash(id:8)&&h!=Hash(revision:1)&&h!=Hash(src:new('c',64))&&h!=Hash(pol:new('d',16))&&h!=Hash(date:day.AddDays(1))&&h!=Hash(note:"other"));
        });
        Check("intent-binds-native-line-and-separate-received-lost-quantities",()=>{
            foreach(var row in new[]{new TransferLotNativeReceiveInput(101,9,0),new(100,8,1),new(100,8.99m,.01m)})Assert(Hash()!=Hash(n:[row]));
        });
        Check("intent-binds-each-stable-shipment-item-and-its-two-quantities",()=>{
            foreach(var row in new[]{new TransferLotReceiveInput(1002,5,0),new(1000,4,1),new(1000,4.99m,.01m)})Assert(Hash()!=Hash(l:[row,lotInput[1]]));
        });
        Check("malformed-identifiers-revisions-tokens-days-and-notes-stop-before-SQL",()=>{
            Reject(()=>Hash(id:0));Reject(()=>Hash(revision:-1));Reject(()=>Hash(revision:int.MaxValue));Reject(()=>Hash(src:"bad"));Reject(()=>Hash(pol:new('x',16)));
            Reject(()=>Hash(date:DateOnly.MinValue));Reject(()=>Hash(note:new('x',251)));
        });
        Check("native-input-requires-one-to-fifty-unique-positive-base-precision-pairs",()=>{
            Reject(()=>Hash(n:[]));Reject(()=>Hash(n:[nativeInput[0],nativeInput[0]]));Reject(()=>Hash(n:Enumerable.Range(1,51).Select(x=>new TransferLotNativeReceiveInput(x,1,0)).ToArray()));
            foreach(var row in new[]{new TransferLotNativeReceiveInput(0,1,0),new(100,0,0),new(100,-1,1),new(100,.001m,0),new(100,1,-.01m),new(100,9999999999999999.99m,.01m)})Reject(()=>Hash(n:[row]));
        });
        Check("lot-input-allows-zero-selected-tracked-items-but-rejects-duplicates-overflow-and-more-than-five-hundred",()=>{
            Assert(Hash(l:[]).Length==64);Reject(()=>Hash(l:[lotInput[0],lotInput[0]]));Reject(()=>Hash(l:Enumerable.Range(1,501).Select(x=>new TransferLotReceiveInput(x,1,0)).ToArray()));
            foreach(var row in new[]{new TransferLotReceiveInput(0,1,0),new(1000,0,0),new(1000,-1,2),new(1000,.001m,0),new(1000,1,-1)})Reject(()=>Hash(l:[row]));
        });
        Check("complete-nine-of-ten-mixed-native-snapshot-verifies",()=>Verify());
        Check("seal-survives-SQL-decimal-scale-UTC-kind-and-hex-roundtrip",()=>{
            Assert(Seal()==Seal(header with{SnapshotAtUtc=DateTime.SpecifyKind(header.SnapshotAtUtc,DateTimeKind.Unspecified),SourceVersion=source.ToUpperInvariant(),PolicyVersion=policy.ToUpperInvariant()},
                n:[native[1],native[0] with{Quantity=9.00m,PriorLost=0.00m}],o:[origins[1],origins[0] with{Quantity=5.00m,DestinationBalanceVersion="000000000000000A"}]));
        });
        Check("hashes-are-invariant-under-Vietnamese-and-Arabic-cultures",()=>{
            string h=Hash(),s=Seal();var previous=CultureInfo.CurrentCulture;try{foreach(string culture in new[]{"vi-VN","ar-SA"}){CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo(culture);Assert(Hash()==h&&Seal()==s);Verify();}}finally{CultureInfo.CurrentCulture=previous;}
        });
        Check("seal-binds-request-shipment-actor-warehouse-time-note-and-loss-attestation",()=>{
            foreach(var h in new[]{header with{RequestId=Guid.NewGuid()},header with{ShipmentPostingId=51},header with{EmployeeId=9},header with{FromWarehouseId=3},header with{ToWarehouseId=3},
                header with{SnapshotAtUtc=header.SnapshotAtUtc.AddTicks(1)},header with{Note="other"},header with{LossAuthorizedByEmployeeId=8},header with{OriginCount=3}})Assert(Seal()!=Seal(h));
        });
        Check("seal-binds-every-native-context-progress-selection-and-quantity-field",()=>{
            foreach(var row in new[]{native[0] with{TransferDetailId=102},native[0] with{ProductId=7},native[0] with{FromLocationId=11},native[0] with{ToLocationId=21},native[0] with{ShippedQuantity=11},
                native[0] with{IsTracked=false},native[0] with{PriorReceived=1},native[0] with{PriorLost=1},native[0] with{PriorPending=9},native[0] with{IsSelected=false},native[0] with{Quantity=8},native[0] with{LostQuantity=1}})
                Assert(Seal()!=Seal(n:[row,native[1]]));
        });
        Check("seal-binds-SKU-expiry-and-every-origin-progress-identity-and-destination-version",()=>{
            Assert(Seal()!=Seal(p:[new(5,false)]));foreach(var row in new[]{origins[0] with{ShipmentItemId=1002},origins[0] with{TransferDetailId=102},origins[0] with{ProductId=7},origins[0] with{LotId=3},
                origins[0] with{ShippedQuantity=7},origins[0] with{PriorReceived=1},origins[0] with{PriorLost=1},origins[0] with{Quantity=4},origins[0] with{LostQuantity=1},origins[0] with{DestinationBalanceVersion=null}})
                Assert(Seal()!=Seal(o:[row,origins[1]]));
        });
        Check("missing-count-swapped-membership-or-incomplete-origin-cannot-form-a-valid-receipt",()=>{
            Reject(()=>Verify(header with{NativeCount=3}),"AUDIT");Reject(()=>Verify(p:[new(7,true)]),"AUDIT");Reject(()=>Verify(o:[origins[0]]),"AUDIT");
            Reject(()=>Verify(o:[origins[0] with{ProductId=6},origins[1]]),"AUDIT");Reject(()=>Verify(n:[native[0],native[1] with{IsTracked=true}]),"AUDIT");
        });
        Check("valid-new-hash-and-seal-do-not-permit-borrowing-another-origin-pending-unit",()=>{
            Reject(()=>Verify(o:[origins[0] with{Quantity=7},origins[1] with{Quantity=2}]),"AUDIT");
            Reject(()=>Verify(o:[origins[0] with{PriorReceived=2},origins[1]]),"AUDIT");
        });
        Check("native-lot-received-and-lost-totals-must-each-match-without-netting",()=>{
            Reject(()=>Verify(o:[origins[0] with{Quantity=4,LostQuantity=1},origins[1]]),"AUDIT");
            Reject(()=>Verify(n:[native[0] with{PriorPending=9},native[1]]),"AUDIT");
        });
        Check("untracked-only-receipt-keeps-all-tracked-origins-with-zero-lot-input",()=>{
            Verify(header with{NativeInputCount=1,LotInputCount=0},n:[native[0] with{IsSelected=false,Quantity=0},native[1] with{IsSelected=true,Quantity=7}],
                o:origins.Select(x=>x with{Quantity=0,DestinationBalanceVersion=null}).ToArray());
        });
        Check("loss-even-on-untracked-native-line-needs-same-actor-attestation-and-note",()=>{
            var n=new[]{native[0] with{IsSelected=false,Quantity=0},native[1] with{IsSelected=true,LostQuantity=1}};var o=origins.Select(x=>x with{Quantity=0,DestinationBalanceVersion=null}).ToArray();
            var h=header with{LotInputCount=0,LossAuthorizedByEmployeeId=8};Verify(h,n:n,o:o);Reject(()=>Verify(h with{LossAuthorizedByEmployeeId=null},n:n,o:o),"AUDIT");
            Reject(()=>Verify(h with{LossAuthorizedByEmployeeId=9},n:n,o:o),"AUDIT");Reject(()=>Verify(h with{Note=null},n:n,o:o),"AUDIT");
        });
        Check("loss-only-origin-does-not-freeze-an-incoming-balance-version",()=>{
            var n=new[]{native[0] with{Quantity=0,LostQuantity=1},native[1]};var o=new[]{origins[0] with{Quantity=0,LostQuantity=1,DestinationBalanceVersion=null},origins[1] with{Quantity=0}};
            var h=header with{LotInputCount=1,LossAuthorizedByEmployeeId=8};Verify(h,n:n,o:o);
            Reject(()=>Verify(h,n:n,o:[o[0] with{DestinationBalanceVersion="000000000000000A"},o[1]]),"AUDIT");
        });
        Check("header-shape-and-committed-receipt-hash-drift-are-rejected",()=>{
            Reject(()=>Verify(header with{FromWarehouseId=2}),"AUDIT");Reject(()=>Verify(header with{Revision=2}),"AUDIT");
            var h=header with{RequestHash=Hash()};string frozen=TransferLotReceiveDraftRequest.SealHash(h,native,products,origins);
            Reject(()=>TransferLotReceiveDraftRequest.Verify(h,native,products,[origins[0] with{LotId=3},origins[1]],frozen),"AUDIT");
        });
        ClaimsPrincipal User(string? employee="8",string[]? permissions=null,bool authenticated=true,bool admin=false)
        {
            var claims=new List<Claim>{new(Access.WarehouseClaim,"2")};if(employee is not null)claims.Add(new(Access.EmployeeClaim,employee));
            claims.AddRange((permissions??[Access.WarehouseRead,Access.Receive]).Select(x=>new Claim(Access.PermissionClaim,x)));if(admin)claims.Add(new(ClaimTypes.Role,Access.Admin));
            return new(new ClaimsIdentity(claims,authenticated?"unit-test":null));
        }
        void Context(string catalog,Action<WarehouseDbContext,TransferLotReceiveDraftService> action)
        {
            using var db=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer("Server=invalid-receive-draft-unit;Database="+catalog+";Integrated Security=True;TrustServerCertificate=True").Options);
            action(db,new(db));Assert(db.Database.GetDbConnection().State==ConnectionState.Closed);
        }
        void Deny<T>(Action action)where T:Exception{try{action();}catch(T){return;}throw new Exception("Expected "+typeof(T).Name);}
        Check("authentication-and-receiving-permission-stop-before-opening-SQL",()=>{
            foreach(var user in new[]{User(authenticated:false),User(permissions:[]),User(permissions:[Access.WarehouseRead,Access.Transfer]),User(permissions:[Access.WarehouseRead,Access.Export]),User(permissions:[Access.Receive])})
                Context("QuanLyKho_Integration_Lots_ReceiveDraft_Unit",(_,s)=>Deny<UnauthorizedAccessException>(()=>s.PreviewAsync(user,7,default).GetAwaiter().GetResult()));
        });
        Check("missing-invalid-or-admin-without-employee-cannot-start-receipt",()=>{
            foreach(string? employee in new[]{null,"0","-1","8.0",""})foreach(bool admin in new[]{false,true})
                Context("QuanLyKho_Integration_Lots_ReceiveDraft_Unit",(_,s)=>Deny<UnauthorizedAccessException>(()=>s.PreviewAsync(User(employee,admin:admin),7,default).GetAwaiter().GetResult()));
        });
        Check("demo-main-near-prefix-and-admin-catalog-bypass-stop-before-opening",()=>{
            foreach(string catalog in new[]{"QuanLyKho_Integration_Demo","QuanLyKho","QuanLyKho_Integration_LotsX_Test"})foreach(bool admin in new[]{false,true})
                Context(catalog,(_,s)=>Deny<InvalidOperationException>(()=>s.PreviewAsync(User(admin:admin),7,default).GetAwaiter().GetResult()));
        });
        Check("bad-preview-request-guid-and-input-shape-stop-before-opening",()=>{
            Context("QuanLyKho_Integration_Lots_ReceiveDraft_Unit",(_,s)=>{
                Reject(()=>s.PreviewAsync(User(),0,default).GetAwaiter().GetResult(),"REQUEST");
                Reject(()=>s.SaveAsync(User(),Guid.Empty,7,0,source,policy,day,nativeInput,lotInput,"partial",default).GetAwaiter().GetResult(),"REQUEST");
                Reject(()=>s.SaveAsync(User(),Guid.NewGuid(),7,0,source,policy,day,[],lotInput,"partial",default).GetAwaiter().GetResult(),"REQUEST");
            });
        });
        Console.WriteLine($"Receipt draft protocol/guard checks: {passed}/{passed}. No SQL storage/posting or T06 acceptance claim.");return passed;
    }
}
