#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

public sealed record MainMissionCard(int Position, int Mission, string Category, string Title, string Description,
    int Points, int Progress, int Secondary, bool Completed, bool Claimed)
{
    public int Target { get; init; }
    public int? SecondaryTarget { get; init; }
}
public sealed record MainMissionTab(int Period, int Points, int Cap, int FreeChangesRemaining, bool AccumulatedClaimed,
    IReadOnlyList<MainMissionCard> Slots)
{
    public MainMissionLimitPreview? LimitPreview { get; init; }
    public int RestAvailable { get; init; }
}
public sealed record MainMissionLimitPreview(int Item,int Quantity);
public sealed record Cn115MainMissionPanel(MainMissionAccess Access, int Level, int MinimumLevel,
    int BindingCount, int BindingLimit, int? BindingSlot, MainMissionPeriod Period, MainMissionTab? Daily, MainMissionTab? Weekly)
{
    public IReadOnlyList<MainMissionSeat> Roster { get; init; } = Array.Empty<MainMissionSeat>();
}

public sealed record Cn115MissionEligibility(uint AccountMaximumFame, bool JoinedGuild)
{
    // [SERVER_POLICY] Fame belongs to the current account roster. Guild membership
    // is character-scoped. Called inside the binding write transaction, never on view.
    public static Cn115MissionEligibility FromRoster(long owner, long selected, SqliteCharacterStore characters,
        Cn115Inventory inventory, Cn115GuildStore? guilds)
    {
        var roster = characters.List(owner);
        if (!roster.Any(c => c.Id == selected && c.AccountId == owner))
            throw new InvalidDataException("Selected mission character is not in this roster");
        return new(roster.Max(c => inventory.Fame(c)), guilds?.GuildOf(selected) is > 0);
    }
}

public sealed partial class Cn115MainMissionService
{
    // Read only on first binding, after ownership and level have been checked. A stored assignment never rerolls.
    public Func<long,long,Cn115MissionEligibility>? Eligibility { get; set; }
    public Cn115SnowMagePanel? SnowMagePanel { get; set; }
    public Cn115Explorer807? Explorer807 { get; set; }
    public Cn115WindowActivities? LocalWindows { get; set; }
    public Cn115MainMissionWarp? LocalWarp { get; set; }
    public Cn115StampTour? StampTour { get; set; }
    public Cn115IndependentWeekly? IndependentWeekly { get; set; }
    public Cn115ExileGuide? ExileGuide { get; set; }
    public Cn115ExileGuide? EvildomGuide { get; set; }
    public Cn115AncientEvolution? AncientEvolution { get; set; }
    private readonly SqliteMainMissionStore store;
    private readonly Func<(Cn115MissionTable? Daily, Cn115MissionTable? Weekly)> catalog;
    private readonly TimeSpan offset;
    private readonly int resetHour;
    private readonly TimeProvider clock;

    public Cn115MainMissionService(SqliteConnectionFactory db, int utcOffsetMinutes, int resetHour,
        IProtocolLog? log=null, TimeProvider? clock=null,
        Func<(Cn115MissionTable? Daily, Cn115MissionTable? Weekly)>? catalog=null)
    {
        if (utcOffsetMinutes is < -840 or > 840 || resetHour is < 0 or > 23)
            throw new ArgumentOutOfRangeException(nameof(utcOffsetMinutes),"Invalid main mission game-day policy");
        this.store=new SqliteMainMissionStore(db);
        this.catalog=catalog ?? (()=>PvfMainMissionCatalog.Current(log));
        this.offset=TimeSpan.FromMinutes(utcOffsetMinutes);
        this.resetHour=resetHour;
        this.clock=clock ?? TimeProvider.System;
    }

    public Func<long,long,DateTimeOffset?>? IsolatedFixtureUtc { get; init; }
    private DateTimeOffset Now(long account,long character) => IsolatedFixtureUtc?.Invoke(account,character) ?? clock.GetUtcNow();
    internal MainMissionPeriod CurrentPeriod(long account,long character) => PeriodAt(Now(account,character));

    public MainMissionPeriod PeriodAt(DateTimeOffset instant)
    {
        // [SERVER_POLICY] use the same day boundary as quests; Thursday starts the local game week.
        DateOnly day=DateOnly.FromDateTime(instant.ToOffset(offset).AddHours(-resetHour).DateTime);
        DateOnly week=day.AddDays(-(((int)day.DayOfWeek-(int)DayOfWeek.Thursday+7)%7));
        static int Key(DateOnly d)=>d.Year*10000+d.Month*100+d.Day;
        return new(Key(day),Key(week));
    }

    public Cn115MainMissionPanel Open(long account, long character, MainMissionAction action, Action ensureCurrent)
    {
        ArgumentNullException.ThrowIfNull(ensureCurrent);
        var (daily,weekly)=catalog();
        if (daily?.Path!=PvfMainMissionCatalog.DailyPath || weekly?.Path!=PvfMainMissionCatalog.WeeklyPath ||
            daily.JoinableLevel<=0 || weekly.JoinableLevel<=0 || daily.MaxPoint<=0 || weekly.MaxPoint<=0)
            throw new InvalidDataException("Pinned main mission catalog is unavailable");
        int required=Math.Max(daily.JoinableLevel,weekly.JoinableLevel);
        var now=Now(account,character);
        MainMissionPeriod period=PeriodAt(now);
        void Check()
        {
            ensureCurrent();
            if(PeriodAt(Now(account,character))!=period) throw new InvalidDataException("Main mission period changed during operation");
        }
        return store.Open(account,character,action,period,now.ToUnixTimeMilliseconds(),required,
            level=>Assign(daily,weekly,character,period,level,Eligibility?.Invoke(account,character) ?? new(0,false)),Check,
            state=>
            {
                if(state.Roster.Any(s=>s.DailyPoints<0 || s.DailyPoints>daily.MaxPoint ||
                    (s.AccumulatedClaimed && s.DailyPoints!=daily.MaxPoint) || s.Claimed>s.Completed || s.Completed>4))
                    throw new InvalidDataException("Inconsistent daily roster progress");
                var day=Project(daily,state.Daily);
                return new Cn115MainMissionPanel(state.Access,state.Level,required,state.BindingCount,
                    SqliteMainMissionStore.RosterLimit,state.BindingSlot,period,day==null?null:day with{RestAvailable=state.RestAvailable},Project(weekly,state.Weekly))
                    { Roster=state.Roster };
            },RestRules(daily));
    }

    private static string[] DailyCategories(Cn115MissionTable daily)
    {
        var pos=daily.RawNode?.All("category position index").SingleOrDefault();
        if(pos==null || pos.Values.Count!=8) throw new InvalidDataException("Invalid daily category positions");
        var categories=new string[4];
        for(int i=0;i<8;i+=2)
        {
            int p=pos.Tokens[i+1].Bits;
            if(!pos.Tokens[i+1].IsInteger || (uint)p>=4 || categories[p]!=null || string.IsNullOrWhiteSpace(pos.Values[i]))
                throw new InvalidDataException("Invalid daily category slot");
            categories[p]=pos.Values[i];
        }
        return categories;
    }

    // Both page display and completion use the same authored game-day schedule.
    // Viewing a tab cannot advance a weekly mission or deliver a bonus.
    private static MainMissionLimitPreview? LimitPreview(Cn115MissionTable daily,int day)
    {
        var limit=daily.RawNode?.Child("limit bonus");
        var days=limit?.Child("appear week day")?.Values;
        var reward=limit?.Child("clear reward")?.Tokens;
        if(days==null || days.Count!=14 || reward==null || reward.Count!=2 || reward.Any(t=>!t.IsInteger || t.Bits<=0))
            throw new InvalidDataException("Invalid daily limit schedule");
        var flags=new Dictionary<DayOfWeek,bool>();
        for(int i=0;i<days.Count;i+=2)
        {
            DayOfWeek weekday=days[i] switch
            {
                "SUN"=>DayOfWeek.Sunday, "MON"=>DayOfWeek.Monday, "TUE"=>DayOfWeek.Tuesday,
                "WED"=>DayOfWeek.Wednesday, "THU"=>DayOfWeek.Thursday, "FRI"=>DayOfWeek.Friday,
                "SAT"=>DayOfWeek.Saturday, _=>throw new InvalidDataException("Unknown daily limit weekday")
            };
            if(days[i+1] is not ("TRUE" or "FALSE") || !flags.TryAdd(weekday,days[i+1]=="TRUE"))
                throw new InvalidDataException("Invalid daily limit flag");
        }
        var date=DateOnly.ParseExact(day.ToString(CultureInfo.InvariantCulture),"yyyyMMdd",CultureInfo.InvariantCulture);
        return flags[date.DayOfWeek]?new(reward[0].Bits,reward[1].Bits):null;
    }

    private static MainMissionTab? Project(Cn115MissionTable table, MainMissionPage? page)
    {
        if(page==null)return null;
        if(page.Points>table.MaxPoint || (page.AccumulatedClaimed && page.Points!=table.MaxPoint))
            throw new InvalidDataException("Invalid main mission cumulative value");
        var categories=table.Path==PvfMainMissionCatalog.DailyPath ? DailyCategories(table) : null;
        var entries=table.Missions.ToDictionary(m=>m.Index);
        var slots=page.Slots.Select(s=>
        {
            if(!entries.TryGetValue(s.Mission,out var m)) throw new InvalidDataException("Main mission no longer in pinned catalog");
            // [SERVER_POLICY V5-MM-2] Explicit paid/free changes may select authored System missions in ordinary daily slots.
            if(categories!=null && categories[s.Position]!=m.Category && !(s.Position<3 && m.Category=="System"))
                throw new InvalidDataException("Daily mission category does not match the saved slot");
            // Do not flatten a Limit mission: its two authored progress bars have separate targets.
            var conditions=m.RawNode?.All("clear condition").ToArray();
            if(conditions==null || conditions.Length is <1 or >2) throw new InvalidDataException("Invalid mission condition count");
            int Goal(int index)
            {
                var tokens=conditions[index].Tokens;
                if(tokens.Count<2 || !tokens[^1].IsInteger || tokens[^1].Bits<=0)
                    throw new InvalidDataException("Invalid mission condition target");
                return tokens[^1].Bits;
            }
            int target=Goal(0);int? second=conditions.Length==2?Goal(1):null;
            // A valid completion must at least meet one authored target. This is
            // only a consistency check, not an AND/OR completion or payout rule.
            if(s.Progress>target || s.Secondary>(second??0) ||
                (s.Completed && s.Progress<target && (!second.HasValue || s.Secondary<second.Value)))
                throw new InvalidDataException("Inconsistent saved main mission progress");
            return new MainMissionCard(s.Position,m.Index,m.Category,m.Title,m.Content,Points(m),s.Progress,s.Secondary,s.Completed,s.Claimed)
                { Target=target, SecondaryTarget=second };
        }).ToArray();
        return new(page.Period,page.Points,table.MaxPoint,Math.Max(0,table.FreeChangeCount-page.Changes),page.AccumulatedClaimed,slots)
            { LimitPreview=categories==null?null:LimitPreview(table,page.Period) };
    }

    private static int Points(Cn115MissionEntry m)
    {
        if(m.PointRewardTokens.Count!=1 || !m.PointRewardTokens[0].IsInteger || m.PointRewardTokens[0].Bits<=0)
            throw new InvalidDataException("Invalid main mission point reward");
        return m.PointRewardTokens[0].Bits;
    }

    private static bool Appears(Cn115MissionEntry m,int level,Cn115MissionEligibility facts)
    {
        var rule=m.RawNode?.All("appear condition").SingleOrDefault()
            ?? throw new InvalidDataException("Main mission appearance is not defined");
        foreach(var clause in rule.Children)
        {
            if(clause.Name=="join guild")
            {
                if(clause.Tokens.Count!=1 || !clause.Tokens[0].IsInteger || clause.Tokens[0].Bits!=1)
                    throw new InvalidDataException("Unexpected mission guild qualification");
                if(!facts.JoinedGuild)return false;
                continue;
            }
            // The spelling 'maximun' is authored in the pinned weekly table.
            if(clause.Name is not ("level" or "account maximun fame"))return false;
            if(clause.Values.Count!=2 || clause.Values[0]!=">=" || !clause.Tokens[1].IsInteger || clause.Tokens[1].Bits<0)
                throw new InvalidDataException("Unexpected mission qualification");
            long actual=clause.Name=="level"?(long)level:facts.AccountMaximumFame;
            if(actual<clause.Tokens[1].Bits)return false;
        }
        return true;
    }

    public static IReadOnlyList<Cn115MissionEntry> EligiblePool(Cn115MissionTable table,int level,Cn115MissionEligibility facts)
    {
        if(level<table.JoinableLevel)return Array.Empty<Cn115MissionEntry>();
        bool daily=table.Path==PvfMainMissionCatalog.DailyPath;
        if(!daily && table.Path!=PvfMainMissionCatalog.WeeklyPath)throw new InvalidDataException("Unexpected mission table");
        var indexed=table.Missions.ToDictionary(m=>m.Index);
        var pool=new List<Cn115MissionEntry>();
        foreach(var entry in table.Missions.Where(m=>m.Type=="Base"))
        {
            var resolved=entry;
            if(!Appears(entry,level,facts))
            {
                if(entry.TypeTokens.Count!=2 || !entry.TypeTokens[1].IsInteger || entry.TypeTokens[1].Bits<0)continue;
                // Daily slots have fixed categories. Weekly 20 references 21 across categories.
                if(!indexed.TryGetValue(entry.TypeTokens[1].Bits,out resolved) || resolved.Type!="Replacement" ||
                    (daily && entry.Category!=resolved.Category) || !Appears(resolved,level,facts))continue;
            }
            _=Points(resolved);
            if(!pool.Any(x=>x.Index==resolved.Index))pool.Add(resolved);
        }
        return pool;
    }

    private static MainMissionAssignment Assign(Cn115MissionTable daily,Cn115MissionTable weekly,long character,
        MainMissionPeriod period,int level,Cn115MissionEligibility facts)
    {
        var categories=DailyCategories(daily);
        var dailyPool=EligiblePool(daily,level,facts);
        int Choose(string category,int position)
        {
            var pool=dailyPool.Where(m=>m.Category==category).Select(m=>m.Index).ToList();
            if(pool.Count==0)throw new InvalidDataException("No eligible main mission for category "+category);
            // [SERVER_POLICY] Stable per character and game day. Never redraw a saved slot on reconnect.
            return pool[(int)((character%pool.Count+period.Day+position)%pool.Count)];
        }
        int[] day=categories.Select((v,i)=>Choose(v,i)).ToArray();
        // [SERVER_POLICY] Four distinct eligible weekly entries including authored replacements. Index zero is valid.
        // Keep this separate from both the daily category positions and the independent 96-level weekly system.
        var candidates=EligiblePool(weekly,level,facts).OrderBy(m=>m.Index).ToArray();
        if(candidates.Length<4)throw new InvalidDataException("Insufficient eligible weekly main missions");
        int start=(int)((character%candidates.Length+period.Week)%candidates.Length);
        int[] week=Enumerable.Range(0,4).Select(i=>candidates[(start+i)%candidates.Length]).Select(m=>{_=Points(m);return m.Index;}).ToArray();
        return new(day,week);
    }
}
