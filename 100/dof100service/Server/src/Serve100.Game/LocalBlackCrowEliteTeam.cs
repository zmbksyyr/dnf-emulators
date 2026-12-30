using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalBlackCrowEliteMember(byte Slot,ushort LocalId,ushort NativeId,uint Created,int Job);

/// <summary>只固定本局精锐身份和技能开关。角色详情每次进图都由当前账号投影，不复制装备或构造玩家席位。</summary>
public sealed record LocalBlackCrowEliteTeam(ushort Owner,ImmutableArray<LocalRaidSquad> Squads,
    ImmutableArray<LocalBlackCrowEliteMember> Members)
{
    public const int Group=2;
    public const int DarkGroup=1;
    public int Kind {get;init;}=Group;

    public static async ValueTask<LocalBlackCrowEliteTeam?> PrepareAsync(object? source,LocalAccountSnapshot account,CancellationToken token,int group=Group)
    {
        if(group is not (Group or DarkGroup)||source is not ILocalRaidSquadStore store||source is not ILocalAdventureStore adventure
            ||account.Selected is not {} owner)return null;
        var squads=await store.ReadRaidSquadsAsync(account,token);
        var squad=squads.SingleOrDefault(s=>s.Kind==group);
        if(squad is not {Members.Length:LocalRaidSquad.Slots})return null;
        var (profile,_)=await adventure.ReadAdventureAsync(account,false,token);
        var members=ImmutableArray.CreateBuilder<LocalBlackCrowEliteMember>();
        var slots=squad.Members.ToBuilder();
        var jobs=new HashSet<int>{Job(owner)};
        // 典藏 AdventureElite.VisibleEliteParties：历史编成若跨组重复，先显示第 1 组；失效位置留空，不挪动后面的成员。
        var used=squads.Where(s=>s.Kind<group).SelectMany(s=>s.Members.Skip(1))
            .OfType<LocalRaidSquadMember>().Where(m=>!m.IsEventApc).Select(m=>m.CharacterId).ToHashSet();
        for(int index=1;index<LocalRaidSquad.Slots;index++)
        {
            if(slots[index] is not {} member)continue;
            slots[index]=null;
            if(member.IsEventApc||member.CharacterId is <=0 or >ushort.MaxValue||used.Contains(member.CharacterId)
                ||member.Skills.IsDefault||member.Skills.Length!=LocalRaidSquad.SkillCount
                ||member.Skills.Any(id=>id is <0 or >=512))continue;
            // 编成存 native_id，不能用碰巧同号的 local_id。
            var candidates=account.Characters.Where(c=>profile.Characters.TryGetValue(c.Id,out uint id)&&id==member.CharacterId).Take(2).ToArray();
            if(candidates is not [var c]||c.Id==owner.Id||!Eligible(c)||!jobs.Add(Job(c)))continue;
            used.Add(member.CharacterId);
            var learned=c.Gameplay.Skills.Where(s=>s.Level>0&&s.Id is >0 and <512).Select(s=>(int)s.Id).ToHashSet();
            // N1762 仅开关；N1382 仍发送本人所学的完整技能和等级，不从编成补技能。
            slots[index]=member with {Skills=[..member.Skills.Select(id=>learned.Remove(id)?id:0)]};
            members.Add(new((byte)(index-1),c.Id,(ushort)member.CharacterId,c.Created,Job(c)));
        }
        return members.Count==0?null:new(owner.Id,squads.Replace(squad,squad with {Members=slots.ToImmutable()}),members.ToImmutable()){Kind=group};
    }

    public bool SameTraceTeam(LocalBlackCrowEliteTeam? current)=>Kind==DarkGroup&&Members.Length==3
        &&current is {Kind:DarkGroup}&&current.Owner==Owner&&Members.SequenceEqual(current.Members);

    public LocalCharacter? Resolve(LocalAccountSnapshot account,LocalBlackCrowEliteMember member)
    {
        if(account.Selected is not {} owner||owner.Id!=Owner||member.LocalId==Owner||member.Job==Job(owner))return null;
        var c=account.Characters.SingleOrDefault(c=>c.Id==member.LocalId);
        return c is not null&&c.Created==member.Created&&Eligible(c)&&Job(c)==member.Job?c:null;
    }

    // 典藏 AdventureRules.Pvf 的可收录转职掩码。缔造者/黑暗武士按唯一分支处理。
    private static int Branch(LocalCharacter c)=>c.Job is 9 or 10?1:c.Gameplay.Progression.GrowType&15;
    private static int Job(LocalCharacter c)=>c.Job*16+Branch(c);
    private static bool Eligible(LocalCharacter c)
    {
        ReadOnlySpan<int> masks=[62,30,62,62,30,30,30,30,62,2,2,62,30,30,30,30];
        return c.Level==100&&c.Gameplay.Initialized&&c.Job<masks.Length&&((c.Gameplay.Progression.GrowType>>4)&7) is 2 or 3
            &&(masks[c.Job]&(1<<Branch(c)))!=0;
    }
}

public interface ILocalBlackCrowEliteStore
{
    Task<bool> RecordBlackCrowDeploymentAsync(LocalAccountSnapshot account,LocalBlackCrowEliteTeam team,
        Guid challenge,DateTimeOffset now,CancellationToken token);
}
