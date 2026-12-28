using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalConquestStage(int Area,int Dungeon,int Position,int Group,int GroupLimit,int AreaLimit,
    int Duration,int Seats,int Power,int Excess,int RewardGroup,int WeeklyLimit,ImmutableArray<int> Required,
    LocalItemTemplate Reward,uint Quantity,int Rubies,LocalItemTemplate Box);

public sealed record LocalConquestRun(int Dungeon,int Week,long Started,long Ends,long Last,long Online,
    Guid Owner,ImmutableArray<long> Members,byte[] Attributes,int InitialScore,bool Ready=false)
{
    // 在线每秒多推进一秒。断线时记下已推进的时长，下一次选角只累计离线自然流逝的时间。
    public LocalConquestRun Move(long now,Guid owner)
    {
        if(Ready||now<Last)return this;
        long remaining=Math.Max(0,Ends-Last);
        long elapsed=Owner!=Guid.Empty&&Owner==owner?Math.Min(now-Last,(remaining+1)/2):0;
        long end=Ends-Math.Min(elapsed,remaining/2);
        return this with {Online=Online+elapsed,Ends=end,Last=Math.Min(now,end),Owner=owner};
    }
}

public sealed record LocalConquestState
{
    public ImmutableHashSet<int> Settled {get;init;}=[];
    public int Week {get;init;}
    public int Area {get;init;}
    public ImmutableHashSet<int> Cleared {get;init;}=[];
    public ImmutableDictionary<int,int> Claims {get;init;}=ImmutableDictionary<int,int>.Empty;
    public ImmutableArray<LocalConquestRun> Runs {get;init;}=[];
}

public sealed record LocalConquestObjective(ushort Id,ImmutableArray<int> Dungeons,ImmutableArray<ushort> Requires,
    int Goal,bool Repeat);

public sealed record LocalConquestCatalog(ImmutableDictionary<int,LocalConquestStage> Stages,
    ImmutableArray<int> Cooldowns,int Minutes,int PerMinute,int MatchScore,int PowerScore,int AvatarPower,
    ImmutableDictionary<(byte Job,byte Branch),ImmutableArray<byte>> Traits,Func<uint,int> EquipmentPower)
{
    public ImmutableArray<LocalConquestObjective> Objectives {get;init;}=[];

    // 同层可逆序通关。只按已领奖的记录重算一次性挑战，累计首领挑战仅计本次领取。
    public ImmutableArray<LocalAdventureChallengeProgress> Progress(LocalAdventureProfile before,LocalConquestState book,int dungeon)
    {
        var current=before.Challenges.ToDictionary(row=>row.Id);
        long order=before.Challenges.Select(row=>row.Order).DefaultIfEmpty().Max();
        var changes=ImmutableArray.CreateBuilder<LocalAdventureChallengeProgress>();
        foreach(var rule in Objectives)
        {
            var old=current.GetValueOrDefault(rule.Id);
            if(old?.Completed==true||!rule.Requires.All(id=>current.GetValueOrDefault(id)?.Completed==true))continue;
            int previous=old?.Progress??0;
            int progress=rule.Repeat?previous+(rule.Dungeons.Contains(dungeon)?1:0):rule.Dungeons.Count(book.Settled.Contains);
            if(progress<=previous)continue;
            bool done=progress>=rule.Goal;
            var changed=new LocalAdventureChallengeProgress(rule.Id,Math.Min(rule.Goal,progress),done,done?++order:0);
            changes.Add(changed);
            current[rule.Id]=changed;
        }
        return changes.ToImmutable();
    }

    public int HeroPower(LocalCharacter actor,int level,int levelPower,long now)
    {
        int equipment=actor.Worn.Where(x=>x.Location==3&&x.Slot is >=11 and <=23)
            .DistinctBy(x=>x.Slot).Sum(x=>EquipmentPower(x.Template.TemplateId));
        int avatars=actor.Gameplay.SpecialAssets.Items.Where(x=>x.Location==3&&x.Template.Kind==LocalSpecialItemKind.Avatar
            &&(x.Attributes.ExpiresAt is null||x.Attributes.ExpiresAt>now)).DistinctBy(x=>x.Slot).Count();
        return equipment+avatars*AvatarPower+(level-1)*levelPower;
    }

    public int Score(LocalConquestRun run)=>run.InitialScore+(int)Math.Min(run.Online/60,Minutes)*PerMinute;
    public static long Key(LocalMercenaryRole role)=>role.Character==0?role.Id:LocalSquadParty.CharacterBase+role.Character;
    private static int Week(long seconds)
    {
        var day=LocalAdventureRotation.Day(DateTimeOffset.FromUnixTimeSeconds(seconds));
        return day.DayNumber-((7+(int)day.DayOfWeek-(int)DayOfWeek.Thursday)%7);
    }

    private LocalMercenaryState Rest(LocalMercenaryState state,LocalConquestRun run,long at)
    {
        var roles=state.Roles.ToBuilder();
        for(int i=0;i<roles.Count;i++)
        {
            var role=roles[i];
            if(!run.Members.Contains(Key(role)))continue;
            int count=Math.Clamp(role.Regroups,0,Cooldowns.Length-1);
            roles[i]=role with {ReadyAt=Math.Max(role.ReadyAt,at+Cooldowns[count]),
                Regroups=Week(at)==state.Week?Math.Min(count+1,Cooldowns.Length-1):0};
        }
        return state with {Roles=roles.ToImmutable()};
    }

    // 上周未领的队伍仍可领取，但不能替这周开图，也不占这周次数。
    public LocalMercenaryState Advance(LocalMercenaryState state,Guid owner,long at)
    {
        if(state.Conquest is not {} book)return state;
        var runs=book.Runs.ToBuilder();
        if(book.Week!=state.Week)
        {
            book=new(){Week=state.Week,Settled=book.Settled};
            state=state with {Roles=[..state.Roles.Select(r=>r with {Regroups=0})]};
        }
        for(int i=0;i<runs.Count;i++)
        {
            if(runs[i].Ready)continue;
            var run=runs[i].Move(at,owner);
            if(at>=run.Ends)
            {
                state=Rest(state,run,run.Ends);
                run=run with {Ready=true};
            }
            runs[i]=run;
        }
        return state with {Conquest=book with {Runs=runs.ToImmutable()}};
    }

    // C1833 与预设用相同的座位顺序。中间字段是区号，不能拿它区分同一个队员。
    public static ImmutableArray<long> Seats(ReadOnlySpan<byte> body,int count)
    {
        if(body.Length!=104)return [];
        var members=ImmutableArray.CreateBuilder<long>(count);
        for(int i=0;i<8;i++)
        {
            var row=body[(8+12*i)..];
            uint hire=BinaryPrimitives.ReadUInt32LittleEndian(row),region=BinaryPrimitives.ReadUInt32LittleEndian(row[4..]),
                hero=BinaryPrimitives.ReadUInt32LittleEndian(row[8..]);
            if(hire==uint.MaxValue)hire=0;
            if(hero==uint.MaxValue)hero=0;
            if(i>=count)
            {
                if(hire!=0||hero!=0||region!=0)return [];
                continue;
            }
            if(hire>=LocalSquadParty.CharacterBase||region>1||(hire==0)==(hero==0))return [];
            long member=hero==0?hire:LocalSquadParty.CharacterBase+hero;
            if(members.Contains(member))return [];
            members.Add(member);
        }
        return members.MoveToImmutable();
    }

    public LocalMercenaryState? Start(LocalMercenaryState state,LocalMercenaryRules rules,LocalConquestStage stage,
        ImmutableArray<long> members,LocalAccountSnapshot account,LocalAdventureProfile profile,DateTimeOffset now)
    {
        long at=now.ToUnixTimeSeconds();
        var book=state.Conquest??new LocalConquestState{Week=state.Week};
        if(members.Length!=stage.Seats||book.Area!=0&&book.Area!=stage.Area||!stage.Required.All(book.Cleared.Contains)
            ||book.Runs.Any(r=>r.Dungeon==stage.Dungeon))return null;
        int taken=book.Claims.GetValueOrDefault(stage.RewardGroup),active=0;
        foreach(var run in book.Runs)
        {
            var other=Stages[run.Dungeon];
            if(run.Week==book.Week&&other.RewardGroup==stage.RewardGroup)taken++;
            if(run.Ready)continue;
            if(other.Area!=stage.Area||other.Group!=stage.Group||run.Members.Any(members.Contains))return null;
            active++;
        }
        if(taken>=stage.WeeklyLimit||active>=Math.Min(stage.AreaLimit,stage.GroupLimit))return null;
        if(state.Normal.Run is {} battle&&battle.Lease==account.OwnerGuid.ToString("N")&&battle.Members.Any(members.Contains))return null;
        int power=0;
        var attributes=LocalAdventureRotation.Conquest(LocalAdventureRotation.Day(now))[7*(stage.Area-1)+stage.Position];
        var matched=new HashSet<byte>();
        foreach(long member in members)
        {
            var role=state.Roles.FirstOrDefault(r=>Key(r)==member);
            if(role==null||role.ReadyAt>at)return null;
            if(role.Character!=0)
            {
                var actor=account.Characters.FirstOrDefault(c=>profile.Characters.GetValueOrDefault(c.Id)==role.Character);
                if(actor==null)return null;
                power+=HeroPower(actor,rules.LevelOf(role),rules.LevelPower,at);
            }
            else power+=rules.Project(role).Power;
            if(Traits.TryGetValue((role.Job,role.Branch),out var traits))matched.UnionWith(traits);
        }
        if(power<stage.Power)return null;
        int span=stage.Excess-stage.Power;
        int score=attributes.Count(matched.Contains)*MatchScore+PowerScore*Math.Min(power-stage.Power,span)/span;
        var started=new LocalConquestRun(stage.Dungeon,state.Week,at,at+stage.Duration,at,0,account.OwnerGuid,
            members,attributes,score);
        return state with {Conquest=book with {Area=stage.Area,Runs=book.Runs.Add(started)}};
    }

    public LocalMercenaryState? Stop(LocalMercenaryState state,LocalConquestStage stage,long at,bool claim)
    {
        if(state.Conquest is not {} book||book.Runs.FirstOrDefault(r=>r.Dungeon==stage.Dungeon) is not {} run
            ||run.Ready!=claim||at<run.Started)return null;
        if(!claim)state=Rest(state,run,at);
        else
        {
            if(at<run.Ends||state.Rubies>int.MaxValue-stage.Rubies)return null;
            state=state with {Rubies=state.Rubies+stage.Rubies};
            book=book with {Settled=book.Settled.Add(stage.Dungeon)};
            if(run.Week==book.Week)
            {
                int count=book.Claims.GetValueOrDefault(stage.RewardGroup);
                if(count>=stage.WeeklyLimit)return null;
                book=book with {Cleared=book.Cleared.Add(stage.Dungeon),Claims=book.Claims.SetItem(stage.RewardGroup,count+1)};
            }
        }
        return state with {Conquest=book with {Runs=book.Runs.Remove(run)}};
    }
}
