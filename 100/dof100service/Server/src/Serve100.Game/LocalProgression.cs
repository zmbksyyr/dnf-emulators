namespace Serve100.Game;

public interface ILocalProgressionCatalog
{
    LocalClassReplacementPolicy? ClassReplacementPolicy=>null;
    long ThresholdForNext(byte level);
    ushort SkillPointsAtLevel(byte level);
    ushort TraitPointsAtLevel(byte level)=>0;
    LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats saved);
}
public sealed record LocalProgressionChange(byte Level,LocalCharacterStats Stats,LocalProgressionState Progression)
{
    public LocalExperienceBalance Balance=>LocalExperienceBalance.From(Level,Progression.Experience);
}
public static class LocalProgressionRules
{
    public const byte MaximumLevel=100;
    // Confirmed daily boundary: UTC+8 06:00.
    public static long DayKey(DateTimeOffset now)=>long.Parse(now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).ToString("yyyyMMdd",System.Globalization.CultureInfo.InvariantCulture),System.Globalization.CultureInfo.InvariantCulture);
    public static LocalProgressionState RefreshFatigue(LocalProgressionState before,DateTimeOffset now)
    {
        if(before.Fatigue>before.FatigueLimit || before.FatigueDay<0)throw new InvalidDataException("Invalid saved fatigue");
        long day=DayKey(now);ushort value=before.FatigueDay!=0 && day>before.FatigueDay ? before.FatigueLimit : before.Fatigue;
        return before with {FatigueDay=Math.Max(day,before.FatigueDay),Fatigue=value,
            FatigueUsedAboveLimit=day>before.FatigueDay?(ushort)0:before.FatigueUsedAboveLimit};
    }
    public static LocalProgressionState ChargeFatigue(LocalProgressionState before,DateTimeOffset now,bool entry,bool exempt=false,ushort cost=1,
        ILocalDungeonLuckPolicy? luck=null)
    {
        if(exempt)return before;
        cost=LocalPlayPolicy.Current.FatigueCost(cost);
        var next=RefreshFatigue(before,now);
        if(entry && cost!=0 && next.Fatigue==0)throw new InvalidDataException("No fatigue available for a new dungeon");
        ushort charged=checked((ushort)Math.Min(next.Fatigue,cost));
        LocalDungeonLuckRules.Validate(next);
        return next with {Fatigue=checked((ushort)(next.Fatigue-charged)),LuckPoints=luck is null||charged==0?next.LuckPoints
            :LocalDungeonLuckRules.Add(next.LuckPoints,(long)charged*luck.PointsPerFatigue)};
    }
    public static LocalProgressionChange AddExperience(byte job,byte level,LocalCharacterStats stats,
        LocalProgressionState before,uint amount,ILocalProgressionCatalog catalog)
    {
        if(job>15 || level is 0 or >MaximumLevel || before.GrowType>0x3f || (before.GrowType&15)>5)
            throw new InvalidDataException("Unsupported character progression inputs");
        // Keep the durable contribution and all reward receipts in lifetime units.
        // A capped character only gains proficiency, never levels, stats or skill points.
        ulong experience=before.Experience+Math.Min((ulong)amount,ulong.MaxValue-before.Experience);
        if(level==MaximumLevel)return new(level,stats,before with {Experience=experience});
        byte nextLevel=level;long sp=before.Sp,tp=before.Tp;
        while(nextLevel<MaximumLevel)
        {
            long threshold=catalog.ThresholdForNext(nextLevel);
            if(threshold<0)throw new InvalidDataException("Invalid experience threshold");
            if(experience<(ulong)threshold)break;
            nextLevel++;
            sp=checked(sp+catalog.SkillPointsAtLevel(nextLevel));
            tp=checked(tp+catalog.TraitPointsAtLevel(nextLevel));
        }
        if(sp>ushort.MaxValue || tp>ushort.MaxValue)throw new InvalidDataException("Level-up SP/TP exceeds native U16");
        var nextStats=nextLevel==level ? stats : catalog.Growth(job,nextLevel,before.GrowType,stats);
        return new(nextLevel,nextStats,before with {Experience=experience,Sp=(ushort)sp,Tp=(ushort)tp});
    }
}
