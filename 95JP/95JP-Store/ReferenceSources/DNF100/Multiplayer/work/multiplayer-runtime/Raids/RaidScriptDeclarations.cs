// Adapted from https://gitgud.io/licocon/servers5a9, b113652ba895480f4194be9ef1a4081452a88ca0
using System.Collections.Immutable;

namespace Dnf100.Multiplayer.Raids;

internal enum RaidScriptKind { Anton, Luke }

// 只保存资源声明；状态值来自 042A77B0，不是 NOTI587 的团状态。
internal enum RaidDungeonState : byte { Open = 0, Close = 1, Hide = 2, Clear = 3 }
internal sealed record RaidValue(byte Type, int Number, string? Text);
internal sealed record RaidField(string Tag, int TokenIndex, ImmutableArray<RaidValue> Values);
internal sealed record RaidIssue(string Code, string Path, int TokenIndex, string Detail);
internal sealed record RaidCost(int ItemId, int Count);
internal sealed record RaidWaitingRoom(int Town, int Area);
internal sealed record RaidDungeon(int Id, RaidDungeonState InitialState, string HpSymbol, int HpRaw, int PartyMax)
{
    public ImmutableArray<RaidField> Declarations { get; init; } = [];
    public int? LukeLockoutType => Declarations.Where(row => row.Tag == "[lockout type]").ToArray() is
        [{ Values: [{ Type: 0, Number: 0 or 4 or 5 } kind, { Type: 0, Number: 0 }] }] ? kind.Number : null;
}
internal sealed record RaidTimer(int Kind, int DungeonId);
internal sealed record RaidClause(string Tag, int TokenIndex, int? DungeonId, string? Symbol,
    RaidDungeonState? State, RaidTimer? Timer, ImmutableArray<int> RawIntegers)
{
    public string? Operator { get; init; }
    public int? MapId { get; init; }
}
internal sealed record RaidRule(ImmutableArray<RaidClause> Trigger, ImmutableArray<RaidClause> Behavior);
// 未闭合的列保持原始顺序，不能解释成数量或概率。
internal sealed record RaidReward(string Kind, int RawA, int RawB, int ItemId, int RawD)
{
    internal int? RawE { get; init; }
}
internal sealed record RaidPhase(string Name, ImmutableArray<RaidDungeon> Dungeons,
    ImmutableArray<RaidRule> Rules, ImmutableArray<RaidReward> Rewards)
{
    public ImmutableArray<RaidField> Declarations { get; init; } = [];
}
internal sealed record RaidScript(string Path, RaidWaitingRoom? WaitingRoom, RaidCost? EntryCost,
    RaidCost? RetryItem, ImmutableDictionary<string, int> Symbols, ImmutableArray<RaidPhase> Phases,
    ImmutableArray<RaidField> Headers, ImmutableArray<RaidIssue> Issues)
{
}


internal static class RaidScriptParser
{
    internal static string Tag(string value) => value.Trim().ToLowerInvariant();
    internal static ImmutableArray<RaidField> Fields(IReadOnlyList<RaidResourceToken> tokens, Func<int, string> resolve,
        Action<string, int, string> issue)
    {
        var fields = ImmutableArray.CreateBuilder<RaidField>();
        for (int i = 0; i < tokens.Count;)
        {
            int start = i;
            if (tokens[i].Type != 3) { issue("orphan-token", i++, "expected tag"); continue; }
            string tag = Tag(resolve(tokens[i++].Value));
            if (!tag.StartsWith('[') || !tag.EndsWith(']')) issue("invalid-tag", start, tag);
            var values = ImmutableArray.CreateBuilder<RaidValue>();
            while (i < tokens.Count && tokens[i].Type != 3)
            {
                var token = tokens[i++];
                // CN100 stores the display-only phase name as a localized
                // type-8 reference. Keep its type; do not admit references as
                // timer, state, reward or executable rule operands.
                if (token.Type is not (0 or 6) && !(token.Type == 8 && tag == "[phase name]")) issue("unsupported-token", i - 1, tag);
                values.Add(new(token.Type, token.Value, token.Type is 6 or 8 ? resolve(token.Value) : null));
            }
            fields.Add(new(tag, start, values.ToImmutable()));
        }
        return fields.ToImmutable();
    }
}
