namespace Serve100.Game;

public sealed record LocalEvildomWarTicketCommand(LocalPotionUseCommand Use):SessionCommand;
public readonly record struct LocalEvildomWarCounts(byte Daily,byte Weekly);

/// <summary>5428 跨模式共用入场账本。按国服 06:00/周四分期，补票单独记账，不删除原挑战凭证。</summary>
public static class LocalEvildomWarAdmission
{
    public const uint Ticket=10310974;
    public const ushort Cost=30;
    // evildomwar.etc [limit daily/weekly enter count]，由 LocalEvildomWarCatalog.Load 解析。
    public static byte DailyLimit {get;private set;}=1;
    public static byte WeeklyLimit {get;private set;}=1;
    public static void SetEntryLimits(long daily,long weekly)
    {
        if(daily is <=0 or >255||weekly is <=0 or >255)
            throw new InvalidDataException("Evildom War entry limits are outside 1..255");
        DailyLimit=(byte)daily;WeeklyLimit=(byte)weekly;
    }
    private static string Week(LocalOculusPeriods p)=>$"evildom-entry:{p.Week}:";
    private static string Day(LocalOculusPeriods p)=>$"{Week(p)}{p.Day}:";
    private static string Restore(string entry)=>"evildom-credit:"+entry;
    private static string Entry(LocalEvildomWarState state)=>Day(LocalOculusEntryRules.Periods(
        DateTimeOffset.FromUnixTimeMilliseconds(state.StartedAtUnixMilliseconds)))+state.Challenge.ToString("N");
    private static IEnumerable<string> Spent(LocalAssetsSnapshot assets,LocalOculusPeriods period)
    {
        string prefix=Week(period);
        return assets.Receipts.Keys.Where(k=>k.StartsWith(prefix,StringComparison.Ordinal)&&!assets.Receipts.ContainsKey(Restore(k)));
    }
    // GM 页面按已用次数显示，恢复时逐场补抵扣凭证。
    internal static (int Daily,int Weekly) Used(LocalAssetsSnapshot assets,LocalOculusPeriods period)
    {
        var spent=Spent(assets,period).ToArray();
        return (spent.Count(k=>k.StartsWith(Day(period),StringComparison.Ordinal)),spent.Length);
    }
    internal static string[] Restores(LocalAssetsSnapshot assets,LocalOculusPeriods period)=>Spent(assets,period).Select(Restore).ToArray();
    public static LocalEvildomWarCounts Read(LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        var period=LocalOculusEntryRules.Periods(now);
        string day=Day(period);
        var spent=Spent(assets,period).ToArray();
        int daily=spent.Count(k=>k.StartsWith(day,StringComparison.Ordinal));
        return new((byte)Math.Max(0,DailyLimit-daily),(byte)Math.Max(0,WeeklyLimit-spent.Length));
    }
    public static bool Paid(LocalAssetsSnapshot assets,LocalEvildomWarState state)
    {
        if(state.Challenge==Guid.Empty||state.StartedAtUnixMilliseconds<=0)return false;
        string key=Entry(state);
        return assets.Receipts.TryGetValue(key,out var row)&&row.Result=="admitted"&&row.Input==$"mode={state.Mode}"
            &&!assets.Receipts.ContainsKey(Restore(key));
    }
    internal static string? Refusal(LocalAssetsSnapshot assets,LocalCharacter character,DateTimeOffset now)
    {
        var counts=Read(assets,now);
        return counts.Daily==0?"DailyLimit":counts.Weekly==0?"WeeklyLimit":
            LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,now).Fatigue<LocalPlayPolicy.Current.FatigueCost(Cost)?"Fatigue":null;
    }
    internal static (LocalCharacter Character,LocalAssetsSnapshot Assets) Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEvildomWarState state,DateTimeOffset now)
    {
        var character=account.Selected!;
        string key=Entry(state);
        if(state.Challenge==Guid.Empty||before.Receipts.ContainsKey(key)||!key.StartsWith(Day(LocalOculusEntryRules.Periods(now)),StringComparison.Ordinal))
            throw new InvalidDataException("Challenge");
        if(Refusal(before,character,now) is {} refusal)throw new InvalidDataException(refusal);
        var progress=LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,now);
        var charged=character with {Revision=checked(character.Revision+1),Gameplay=character.Gameplay with
            {Progression=LocalProgressionRules.ChargeFatigue(progress,now,true,cost:Cost)}};
        return (charged,LocalAssetMutations.PlanChange(account,before,[],[],new(),new(key,$"mode={state.Mode}","admitted"),charged));
    }
    internal static LocalAssetsSnapshot Redeem(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPotionUseCommand use,DateTimeOffset now)
    {
        if(use is not {List:0,NativeReference:>0,Reserved:0,TemplateId:Ticket}
            ||before.Items.SingleOrDefault(i=>i.Location==0&&i.Slot==use.Slot) is not {} item
            ||item.Template.TemplateId!=Ticket||item.Template.Kind!=LocalItemKind.Stackable||item.Count!=1
            ||item.InstanceId==Guid.Empty||item.Attributes.Locked||!LocalItemQuickSlots.OpenInventory(item,before)
            ||!LocalItemRules.OrdinaryNew(item)||!item.Detail.IsEmpty||item.Template.MinimumLevel>account.Selected!.Level
            ||item.Attributes.ExpiresAt<=now.ToUnixTimeSeconds()||item.Template.ResourceExpiration<=now.ToUnixTimeSeconds())
            throw new InvalidDataException("Ticket");
        var entry=Spent(before,LocalOculusEntryRules.Periods(now)).SingleOrDefault()
            ??throw new InvalidDataException("NoSpentEntry");
        return LocalAssetMutations.PlanChange(account,before,[new(item.InstanceId,1,item)],[],new(),
            new(Restore(entry),$"item={Ticket};instance={item.InstanceId:N}","restored"));
    }
}
