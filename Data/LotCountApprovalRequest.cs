namespace QuanLyKho.Data;

public sealed record LotCountApprovalResult(Guid RequestId,int RoundRevision,int? AdjustmentId,bool ClosedWithoutPosting,bool AlreadyApproved);

public static class LotCountApprovalRequest
{
    public static string Hash(int countId,int expectedRoundRevision,string expectedSourceVersion,string expectedReviewVersion,
        string expectedPolicyVersion,DateOnly expectedWarehouseDate,string reason)
    {
        if(countId<=0||expectedRoundRevision<2||expectedRoundRevision==int.MaxValue||!Hex(expectedSourceVersion,64)||!Hex(expectedReviewVersion,64)
            ||!Hex(expectedPolicyVersion,16)||expectedWarehouseDate==DateOnly.MinValue||string.IsNullOrWhiteSpace(reason)||reason.Length>250)
            throw new LotCountValidationException("REQUEST","Yêu cầu duyệt kiểm kê không hợp lệ.");
        return DraftVersion.For("COUNT_APPROVE_V1",countId,expectedRoundRevision,expectedSourceVersion.ToUpperInvariant(),expectedReviewVersion.ToUpperInvariant(),
            expectedPolicyVersion.ToUpperInvariant(),expectedWarehouseDate,reason.Trim());
    }
    private static bool Hex(string? text,int size)=>text is not null&&text.Length==size&&text.All(Uri.IsHexDigit);
}
