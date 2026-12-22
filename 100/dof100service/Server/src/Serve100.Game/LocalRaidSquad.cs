using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>小队模式精锐编成的一个位置：剧情角色只有 EventApcId，本账号角色带角色号和 30 个技能。</summary>
public sealed record LocalRaidSquadMember(long CharacterId,ImmutableArray<int> Skills,bool IsEventApc,int EventApcId);

/// <summary>C1718 保存的一套编成：种类 1..3，四个位置，空位为 null。</summary>
public sealed record LocalRaidSquad(int Kind,ImmutableArray<LocalRaidSquadMember?> Members)
{
    public const int Slots=4,SkillCount=30;
}

public interface ILocalRaidSquadStore
{
    Task<ImmutableArray<LocalRaidSquad>> ReadRaidSquadsAsync(LocalAccountSnapshot account,CancellationToken token);
    /// <summary>保存一套编成并返回账号当前全部编成；角色不属于本账号时返回 null。</summary>
    Task<ImmutableArray<LocalRaidSquad>?> WriteRaidSquadAsync(LocalAccountSnapshot account,LocalRaidSquad squad,int frame,CancellationToken token);
}
