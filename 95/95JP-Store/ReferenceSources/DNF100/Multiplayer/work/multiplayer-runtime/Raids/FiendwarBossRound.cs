// 移植来源：https://gitgud.io/licocon/servers5a9，提交 b113652ba895480f4194be9ef1a4081452a88ca0。
using System.Collections.Immutable;

namespace Dnf100.Multiplayer.Raids;

// 参与者在遭遇创建时冻结；离线、换边与重连都不重新计算这一生命池的倍率。
internal sealed record FiendwarCombatScale
{
    public ImmutableArray<ushort> Participants { get; }
    public int HpPercent { get; }
    public int AttackPercent { get; }
    public int Grade { get; }
    public float GradeMultiplier => (Grade + 2) / 3f;
    public float HpMultiplier => HpPercent / 100f * GradeMultiplier;
    // 100 版保留原始倍率；上游按人数缩放仅在调用方明确请求时使用。
    public FiendwarCombatScale(IEnumerable<ushort> participants, bool sharedBoss = false, bool original = true, int grade = 1)
    {
        Participants = participants.Order().ToImmutableArray();
        if (Participants.Length < 1 || Participants.Length > (sharedBoss ? 8 : 4) ||
            Participants.Any(actor => actor is 0 or ushort.MaxValue) ||
            Participants.Distinct().Count() != Participants.Length || grade is < 1 or > 3 || (original || sharedBoss) && grade != 1)
            throw new ArgumentException("漩涡遭遇参与者无效", nameof(participants));
        int count = Math.Min(4, Participants.Length);
        HpPercent = original ? 100 : count * 25;
        AttackPercent = original ? 100 : 40 + count * 15;
        Grade = grade;
    }
    public ulong ScaleHp(ulong original) => Scale(original, (uint)(HpPercent * (Grade + 2)), 300);
    public ulong ScaleDefense(ulong original) => Scale(original, (uint)(Grade + 2), 3);
    public ulong ScaleAttack(ulong original) => original == 0 ? 0 : Math.Max(1UL, (ulong)((UInt128)original * (uint)AttackPercent / 100));
    static ulong Scale(ulong original, uint numerator, uint denominator)
    {
        if (original == 0) return 0;
        var scaled = (UInt128)original * numerator / denominator;
        return scaled > ulong.MaxValue ? ulong.MaxValue : Math.Max(1UL, (ulong)scaled);
    }
}

internal enum FiendwarWorld : byte { Black, White }
internal enum FiendwarElement : byte { Fire, Ice, Wind, Attribute }
internal enum FiendwarWorldStage { Mechanism, DamageWindow, Saved }
internal sealed record FiendwarWorldProgress(FiendwarWorld World, FiendwarElement? Element,
    FiendwarWorldStage Stage, DateTimeOffset? WindowEnd = null, ulong Damage = 0);

// 双世界共享一个生命池及倍率，各侧窗口独立计时；结果保存不要求另一侧同时有人。
internal sealed record FiendwarBossRound(Guid Id, int Ordinal, FiendwarCombatScale Scale, ulong MaxHp, ulong RemainingHp,
    FiendwarWorldProgress Black, FiendwarWorldProgress White, bool Joined = false)
{
    public ImmutableHashSet<FiendwarElement> RemainingElements { get; init; } = Enum.GetValues<FiendwarElement>().ToImmutableHashSet();
    internal static FiendwarBossRound Create(int ordinal, FiendwarCombatScale scale, ulong maxHp, ulong remainingHp,
        IReadOnlyList<FiendwarElement> order)
    {
        if (ordinal < 0 || maxHp == 0 || remainingHp > maxHp || order.Count != 4 || order.Distinct().Count() != 4 ||
            order.Any(element => !Enum.IsDefined(element))) throw new ArgumentException("罗什轮次定义无效", nameof(order));
        return new(Guid.NewGuid(), ordinal, scale, maxHp, remainingHp,
            new(FiendwarWorld.Black, order[0], FiendwarWorldStage.Mechanism),
            new(FiendwarWorld.White, order[1], FiendwarWorldStage.Mechanism));
    }
    internal FiendwarWorldProgress Side(FiendwarWorld side) => side switch
    {
        FiendwarWorld.Black => Black,
        FiendwarWorld.White => White,
        _ => throw new ArgumentOutOfRangeException(nameof(side))
    };
    internal FiendwarBossRound? CompleteMechanism(FiendwarWorld side, FiendwarElement element, DateTimeOffset now,
        TimeSpan originalWindow, int nextChoice)
    {
        var progress = Side(side);
        if (Joined || progress.Stage != FiendwarWorldStage.Mechanism || progress.Element != element ||
            !RemainingElements.Contains(element) || originalWindow <= TimeSpan.Zero) return null;
        var remaining = RemainingElements.Remove(element);
        var other = Side(side == FiendwarWorld.Black ? FiendwarWorld.White : FiendwarWorld.Black);
        var available = remaining.Where(e => other.Stage != FiendwarWorldStage.Mechanism || e != other.Element).Order().ToArray();
        if (nextChoice < 0 || available.Length > 0 && nextChoice >= available.Length) return null;
        progress = progress with { Element = available.Length == 0 ? null : available[nextChoice] };
        var result = side == FiendwarWorld.Black ? this with { Black = progress, RemainingElements = remaining } :
            this with { White = progress, RemainingElements = remaining };
        // 本侧没有可领取的分身时，即可开始自己的原长度输出窗口；另一侧继续完成共享池剩余分身。
        return available.Length == 0 ? result.OpenWindow(side, now, originalWindow) : result;
    }
    internal FiendwarBossRound OpenWindow(FiendwarWorld side, DateTimeOffset now, TimeSpan originalWindow)
    {
        if (Joined || originalWindow <= TimeSpan.Zero || Side(side) is not { Stage: FiendwarWorldStage.Mechanism, Element: null })
            throw new InvalidOperationException("罗什本侧输出窗口不可开启");
        var progress = Side(side) with { Stage = FiendwarWorldStage.DamageWindow, WindowEnd = now + originalWindow };
        return side == FiendwarWorld.Black ? this with { Black = progress } : this with { White = progress };
    }
    internal FiendwarBossRound? AddDamage(FiendwarWorld side, ulong damage, DateTimeOffset now)
    {
        var progress = Side(side);
        if (Joined || progress.Stage != FiendwarWorldStage.DamageWindow || progress.WindowEnd is not { } end || now >= end) return null;
        ulong available = RemainingHp - Math.Min(RemainingHp, progress.Damage);
        progress = progress with { Damage = progress.Damage + Math.Min(available, damage) };
        return side == FiendwarWorld.Black ? this with { Black = progress } : this with { White = progress };
    }
    internal FiendwarBossRound? Save(FiendwarWorld side, DateTimeOffset now)
    {
        var progress = Side(side);
        if (Joined || progress.Stage != FiendwarWorldStage.DamageWindow || progress.WindowEnd is not { } end || now < end) return null;
        progress = progress with { Stage = FiendwarWorldStage.Saved };
        return side == FiendwarWorld.Black ? this with { Black = progress } : this with { White = progress };
    }
    internal FiendwarBossRound? Join()
    {
        if (Joined) return this;
        if (Black.Stage != FiendwarWorldStage.Saved || White.Stage != FiendwarWorldStage.Saved) return null;
        if (!RemainingElements.IsEmpty) return null;
        // 原双侧剩余血量均摊并向下取整，不能把两边伤害直接相加而将难度减半。
        ulong black = RemainingHp - Math.Min(RemainingHp, Black.Damage), white = RemainingHp - Math.Min(RemainingHp, White.Damage);
        return this with { RemainingHp = (ulong)(((UInt128)black + white) / 2), Joined = true };
    }
}
