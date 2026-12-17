using QuanLyKho.Data;

namespace QuanLyKho.IntegrationTests;

internal static class StockPostingErrorTests
{
    public static int Run()
    {
        int passed=0;
        void Check(string name,Action action){action();Console.WriteLine($"PASS LOT-POST-ERROR-{++passed:D2} {name}");}
        void Assert(bool ok){if(!ok)throw new Exception("Posting error contract failed.");}
        Check("Existing-business-conflicts-and-deadlock-still-handled",()=>
        {
            foreach(int number in new[]{51100,51102,51118,51121,51130,51200,51299,1205}) Assert(StockPostingService.IsUserConflict(number));
            Assert(StockPostingService.MessageFor(51118)=="Không đủ tồn ở vị trí nguồn.");
        });
        Check("All-new-lot-business-rejections-return-localized-messages",()=>
        {
            for(int number=51505;number<=51512;number++)
                Assert(StockPostingService.IsUserConflict(number)&&StockPostingService.MessageFor(number)!=StockPostingService.MessageFor(0));
        });
        Check("Sql-auth-schema-installation-and-internal-errors-not-swallowed",()=>
        {
            foreach(int number in new[]{18456,208,547,-2,51500,51501,51502,51503,51504,51513,51514,51515,51599})
                Assert(!StockPostingService.IsUserConflict(number));
        });
        Check("Reconciliation-errors-direct-operator-to-stop-and-reconcile",()=>
            Assert(StockPostingService.MessageFor(51509).Contains("Dừng ghi sổ")&&StockPostingService.MessageFor(51512).Contains("đối soát")));
        Check("Metadata-and-inspection-conflicts-have-distinct-recovery",()=>
        {
            Assert(StockPostingService.MessageFor(51507).Contains("biên bản kiểm hàng mới nhất"));
            Assert(StockPostingService.MessageFor(51510).Contains("nhãn"));
            Assert(StockPostingService.MessageFor(51505).Contains("Chưa được bật"));
        });
        Check("Export-business-errors-expose-specific-recovery",()=>
        {
            for(int number=51805;number<=51813;number++)Assert(StockPostingService.IsUserConflict(number)&&StockPostingService.MessageFor(number)!=StockPostingService.MessageFor(0));
            Assert(StockPostingService.MessageFor(51808).Contains("phân bổ lại"));
            Assert(StockPostingService.MessageFor(51810).Contains("đơn này hoặc đơn khác"));
            Assert(StockPostingService.MessageFor(51811).Contains("FEFO/FIFO"));
        });
        Check("Export-installation-and-internal-errors-not-swallowed",()=>
        {
            foreach(int number in new[]{51800,51801,51802,51803,51804,51814,51820,51821})Assert(!StockPostingService.IsUserConflict(number));
        });
        Check("Customer-return-errors-distinguish-origin-legacy-and-delta",()=>
        {
            for(int number=51905;number<=51911;number++)Assert(StockPostingService.IsUserConflict(number)&&StockPostingService.MessageFor(number)!=StockPostingService.MessageFor(0));
            Assert(StockPostingService.MessageFor(51907).Contains("tình trạng"));
            Assert(StockPostingService.MessageFor(51908).Contains("hàng trả cũ chưa rõ lô"));
            Assert(StockPostingService.MessageFor(51910).Contains("từng dòng"));
        });
        Check("Customer-return-internal-errors-are-not-business-conflicts",()=>
        {
            foreach(int number in new[]{51900,51901,51902,51903,51904,51912,51920,51921})Assert(!StockPostingService.IsUserConflict(number));
        });
        Check("Supplier-return-business-errors-have-specific-localized-recovery",()=>
        {
            for(int number=52005;number<=52014;number++)Assert(StockPostingService.IsUserConflict(number)&&StockPostingService.MessageFor(number)!=StockPostingService.MessageFor(0));
            Assert(StockPostingService.MessageFor(52007).Contains("nhóm đạt/lỗi"));
            Assert(StockPostingService.MessageFor(52010).Contains("phân bổ lại"));
            Assert(StockPostingService.MessageFor(52012).Contains("đang giữ"));
        });
        Check("Supplier-return-installation-and-internal-errors-not-hidden",()=>
        {
            foreach(int number in new[]{52000,52001,52002,52003,52004,52015,52020,52021,52022})Assert(!StockPostingService.IsUserConflict(number));
        });
        Check("Count-posting-conflicts-distinguish-approval-snapshot-holds-and-reconciliation",()=>
        {
            for(int number=52305;number<=52314;number++)Assert(StockPostingService.IsUserConflict(number)&&StockPostingService.MessageFor(number)!=StockPostingService.MessageFor(0));
            Assert(StockPostingService.MessageFor(52305).Contains("phê duyệt độc lập"));
            Assert(StockPostingService.MessageFor(52309).Contains("Ngày địa phương"));
            Assert(StockPostingService.MessageFor(52310).Contains("Tồn tổng"));
            Assert(StockPostingService.MessageFor(52311).Contains("thông tin lô"));
            Assert(StockPostingService.MessageFor(52312).Contains("đang giữ"));
            Assert(StockPostingService.MessageFor(52314).Contains("đối soát"));
        });
        Check("Count-posting-installation-auth-and-internal-errors-remain-visible",()=>
        {
            foreach(int number in new[]{52300,52301,52302,52303,52304,52315,52320,52321,18456,208,547,-2})Assert(!StockPostingService.IsUserConflict(number));
        });
        Check("Transfer-posting-conflicts-have-localized-current-state-recovery",()=>
        {
            for(int number=52505;number<=52514;number++)Assert(StockPostingService.IsUserConflict(number)&&StockPostingService.MessageFor(number)!=StockPostingService.MessageFor(0));
            Assert(StockPostingService.MessageFor(52506).Contains("mốc đầu kỳ"));
            Assert(StockPostingService.MessageFor(52507).Contains("Ngày địa phương"));
            Assert(StockPostingService.MessageFor(52510).Contains("tuổi kho"));
            Assert(StockPostingService.MessageFor(52512).Contains("từng dòng"));
        });
        Check("Transfer-hold-capacity-and-reconciliation-errors-remain-distinct",()=>
        {
            Assert(StockPostingService.MessageFor(52511).Contains("đang giữ"));
            Assert(StockPostingService.MessageFor(52513).Contains("tồn lô ban đầu"));
            Assert(StockPostingService.MessageFor(52509).Contains("Dừng chuyển kho")&&StockPostingService.MessageFor(52514).Contains("đối soát"));
        });
        Check("Transfer-audit-installation-auth-and-internal-errors-remain-visible",()=>
        {
            foreach(int number in new[]{52500,52501,52502,52503,52504,52515,52516,52520,18456,208,547,-2})Assert(!StockPostingService.IsUserConflict(number));
        });
        Check("Receipt-posting-conflicts-distinguish-policy-pending-source-and-destination",()=>
        {
            for(int number=52705;number<=52713;number++)Assert(StockPostingService.IsUserConflict(number)&&StockPostingService.MessageFor(number)!=StockPostingService.MessageFor(0));
            Assert(StockPostingService.MessageFor(52707).Contains("kho đích"));Assert(StockPostingService.MessageFor(52708).Contains("nhận cũ thiếu audit"));
            Assert(StockPostingService.MessageFor(52710).Contains("phiên bản số dư đích"));Assert(StockPostingService.MessageFor(52709).Contains("Hai lượng nhận/mất"));
        });
        Check("Receipt-age-reconciliation-and-capacity-require-distinct-recovery",()=>
        {
            Assert(StockPostingService.MessageFor(52711).Contains("nguồn tuổi cũ"));Assert(StockPostingService.MessageFor(52712).Contains("Dừng nhận"));
            Assert(StockPostingService.MessageFor(52713).Contains("miền số lượng cơ sở"));Assert(StockPostingService.MessageFor(51129).Contains("Nhập lý do"));
        });
        Check("Receipt-installation-auth-audit-and-internal-errors-remain-visible",()=>
        {
            foreach(int number in new[]{52700,52701,52702,52703,52704,52714,52715,52720,18456,208,547,-2})Assert(!StockPostingService.IsUserConflict(number));
        });
        Console.WriteLine($"Posting error contract tests: {passed}/{passed}. No SQL/HTTP execution claims.");
        return 0;
    }
}
