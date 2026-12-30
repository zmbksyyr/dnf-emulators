namespace Ink90.Assist;

internal static class AssistPolicy
{
    public static readonly string[] GradeNames = ["普通", "高级", "稀有", "神器", "史诗", "勇者"];
    public static readonly string[] Actions = ["tp", "sss", "pick", "sell", "disjoint"];
    public static readonly int[] Intervals = [800, 1000, 1200, 1500];

    public static int DelayAfterPick(AssistReply reply, int intervalMs)
    {
        if (reply.Expired || reply.Full || reply.Err is "full" or "disabled") return -1;
        if (!reply.Succeeded || reply.Remain == 0) return 5000;
        if (reply.Picked <= 0) return 3000;
        return Math.Clamp(intervalMs, 800, 1500);
    }
}

// Selection changes discard pending confirmations. Only the same operation
// and same grades can consume a preview, once, during its eight-second window.
internal sealed class ItemConfirmation
{
    private string? action;
    private string? snapshot;
    private int[] grades = [];
    private long deadline;

    public void Clear() { action = snapshot = null; grades = []; deadline = 0; }
    public bool Pending(string kind, long now) => action == kind && now < deadline;
    public int SecondsLeft(long now) => (int)Math.Max(0, (deadline - now + 999) / 1000);
    public bool Save(AssistRequest request, AssistReply reply, long now)
    {
        Clear();
        if (request.Phase != "preview" || request.Grades == null || !reply.Succeeded || reply.T != request.Action ||
            reply.Ph != "preview" || reply.Count <= 0 || !AssistRequest.ValidSnapshot(reply.Snap)) return false;
        action = request.Action;
        grades = request.Grades.ToArray();
        snapshot = reply.Snap;
        deadline = now + 8000;
        return true;
    }
    public AssistRequest Next(string kind, int[] selected, long now)
    {
        var request = Pending(kind, now) && snapshot != null && grades.SequenceEqual(selected.Order())
            ? AssistRequest.Confirm(kind, snapshot) : AssistRequest.Items(kind, selected);
        Clear();
        return request;
    }
}
