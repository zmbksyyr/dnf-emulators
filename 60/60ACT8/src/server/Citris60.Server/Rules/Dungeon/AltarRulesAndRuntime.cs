namespace Citris60.Server;

/// <summary>
/// 极限祭坛（血色副本）阶梯门票费用与奖池规则（对应 altar_rules.h: AltarAdmissionRules）。
/// </summary>
public sealed class AltarAdmissionRules
{
    public List<(uint UpperLevel, uint Price)> Prices { get; } = [];
    public List<(uint CountThreshold, uint IncreasePercent)> Increases { get; } = [];
    public uint Lotto { get; set; }
    public uint Jackpot { get; set; }

    /// <summary>s285：60 版本「无尽的祭坛」官方每日最多进入 13 次（每天补满 13 张邀请函）。</summary>
    public const uint DailyEntryLimit = 13;

    public bool Fee(byte level, uint count, out uint amount)
    {
        amount = 0;
        if (Prices.Count == 0 || Increases.Count == 0 || level == 0)
            return false;

        uint price = Prices[^1].Price;
        uint increase = Increases[^1].IncreasePercent;
        foreach (var row in Prices)
        {
            if (level <= row.UpperLevel)
            {
                price = row.Price;
                break;
            }
        }
        foreach (var row in Increases)
        {
            if (count < row.CountThreshold)
            {
                increase = row.IncreasePercent;
                break;
            }
        }

        ulong total = (ulong)price * increase / 100UL + price + Lotto;
        if (total > int.MaxValue)
            return false;

        amount = (uint)total;
        return true;
    }
}

/// <summary>
/// 极限祭坛回合结算奖励概率与经验系数（对应 altar_rules.h: AltarRewardRules）。
/// </summary>
public sealed class AltarRewardRules
{
    public float GoldWeight { get; set; }
    public float ExpWeight { get; set; }
    public float EntryWeight { get; set; }
    public ushort GoldProbability { get; set; }
    public ushort ItemProbability { get; set; }
    public byte Cards { get; set; }
}

/// <summary>
/// 极限祭坛准入与结算规则解析工具（对应 altar_rules.h）。
/// </summary>
public static class AltarRules
{
    public static bool ReadAltarAdmissionRules(string script, out AltarAdmissionRules result)
    {
        result = new AltarAdmissionRules();
        var fields = DropRules.ReadDropSections(script);
        var prices = DropRules.DropNumbers(fields, "[price average]");
        var increases = DropRules.DropNumbers(fields, "[admission increase]");
        var lotto = DropRules.DropNumbers(fields, "[lotto cost]");
        var jackpot = DropRules.DropNumbers(fields, "[jackpot]");

        if (prices.Count == 0 || (prices.Count % 3) != 0 ||
            increases.Count == 0 || (increases.Count % 2) != 0 ||
            lotto.Count != 1 || jackpot.Count != 1)
        {
            return false;
        }

        static bool ValidateAll(List<double> list)
        {
            foreach (double v in list)
            {
                if (!double.IsFinite(v) || v < 0 || v > int.MaxValue || Math.Floor(v) != v)
                    return false;
            }
            return true;
        }

        if (!ValidateAll(prices) || !ValidateAll(increases) || !ValidateAll(lotto) || !ValidateAll(jackpot))
            return false;

        var parsed = new AltarAdmissionRules
        {
            Lotto = (uint)lotto[0],
            Jackpot = (uint)jackpot[0],
        };

        for (int i = 0; i < prices.Count; i += 3)
        {
            if (prices[i] > prices[i + 1] ||
                (parsed.Prices.Count > 0 && prices[i] <= parsed.Prices[^1].UpperLevel))
            {
                return false;
            }
            parsed.Prices.Add(((uint)prices[i + 1], (uint)prices[i + 2]));
        }

        for (int i = 0; i < increases.Count; i += 2)
        {
            if (increases[i] < 1 ||
                (parsed.Increases.Count > 0 && increases[i] <= parsed.Increases[^1].CountThreshold))
            {
                return false;
            }
            parsed.Increases.Add(((uint)increases[i], (uint)increases[i + 1]));
        }

        result = parsed;
        return true;
    }

    public static bool ReadAltarRewardRules(
        string script,
        byte round,
        byte maximum,
        uint entries,
        out AltarRewardRules result)
    {
        result = new AltarRewardRules();
        var fields = DropRules.ReadDropSections(script);
        var prob = DropRules.DropNumbers(fields, "[reward item prob]");
        var gold = DropRules.DropNumbers(fields, "[reward gold weight]");
        var exp = DropRules.DropNumbers(fields, "[reward exp weight]");
        var weight = DropRules.DropNumbers(fields, "[reward exp inout count weight]");

        if (maximum == 0 || round > maximum || round >= exp.Count ||
            prob.Count != 3 || gold.Count != 1 || weight.Count == 0)
        {
            return false;
        }

        static bool ValidateBounded(List<double> list)
        {
            foreach (double v in list)
            {
                if (!double.IsFinite(v) || v < 0 || v > 1_000_000)
                    return false;
            }
            return true;
        }

        if (!ValidateBounded(prob) || !ValidateBounded(gold) || !ValidateBounded(exp) || !ValidateBounded(weight))
            return false;

        uint scale = Math.Min((uint)round, 10u);
        if ((prob[0] + prob[1]) * scale > 1000.0)
            return false;

        int weightIdx = (int)Math.Min((ulong)entries, (ulong)(weight.Count - 1));
        result = new AltarRewardRules
        {
            GoldProbability = (ushort)(prob[0] * scale),
            ItemProbability = (ushort)((prob[0] + prob[1]) * scale),
            GoldWeight = (float)gold[0],
            ExpWeight = (float)exp[round],
            EntryWeight = (float)weight[weightIdx],
            Cards = (byte)Math.Max(1, 10 * round / maximum),
        };
        return true;
    }

    public static bool AltarBaseExperience(uint mob, byte round, AltarRewardRules rule, out uint result)
    {
        result = 0;
        float weighted = (float)((ulong)mob * round) * rule.ExpWeight;
        double total = (double)weighted * rule.EntryWeight;
        if (!double.IsFinite(total) || total < 0.0 || total > uint.MaxValue)
            return false;
        result = (uint)total;
        return true;
    }
}

/// <summary>
/// 极限祭坛单阶段刷怪参数（对应 altar_waves.h: AltarWavePhase）。
/// </summary>
public sealed class AltarWavePhase
{
    public ushort Monster { get; set; }
    public ushort X { get; set; }
    public ushort Y { get; set; }
    public ushort Z { get; set; }
    public ushort Scale { get; set; } = 1000;
    public uint Delay { get; set; }
    public uint Interval { get; set; }
    public uint Duration { get; set; }
    public uint Base { get; set; }
    public uint Increase { get; set; }
    public uint Repeats { get; set; }
    public byte Round { get; set; }
    public byte Parallel { get; set; } = 1;
    public byte Attribute { get; set; } = 19;

    public AltarWavePhase Clone() => (AltarWavePhase)MemberwiseClone();
}

/// <summary>
/// 极限祭坛地图 5 回合波次配置计划（对应 altar_waves.h: AltarWavePlan）。
/// </summary>
public sealed class AltarWavePlan
{
    public List<AltarWavePhase> Phases { get; set; } = [];
    public bool Boss { get; set; }

    public AltarWavePlan Clone() => new()
    {
        Boss = Boss,
        Phases = Phases.Select(static p => p.Clone()).ToList(),
    };
}

/// <summary>
/// 极限祭坛地图脚本波次解析规则（对应 altar_waves.h: ReadAltarWavePlan）。
/// </summary>
public static class AltarWaveRules
{
    public static bool ReadAltarWavePlan(string script, bool boss, out AltarWavePlan result)
    {
        result = new AltarWavePlan();
        var fields = DropRules.ReadDropSections(script);
        var mobs = DropRules.DropNumbers(fields, "[blood monster]");
        var phases = DropRules.DropNumbers(fields, "[blood phase time]");

        if (mobs.Count == 0 || (mobs.Count % 10) != 0 || phases.Count == 0 || (phases.Count % 6) != 0)
            return false;

        static bool IsIntInRange(double v, double lo, double hi) =>
            double.IsFinite(v) && v >= lo && v <= hi && Math.Floor(v) == v;

        var plan = new AltarWavePlan { Boss = boss };
        ulong total = 0;
        int mobGroupCount = mobs.Count / 10;

        for (int i = 0; i < phases.Count; i += 6)
        {
            if (!IsIntInRange(phases[i], 0, 4) ||
                !IsIntInRange(phases[i + 1], 0, mobGroupCount - 1) ||
                !IsIntInRange(phases[i + 2], 1, int.MaxValue) ||
                !double.IsFinite(phases[i + 3]) || phases[i + 3] <= 0.0 || phases[i + 3] > 65.535 ||
                !IsIntInRange(phases[i + 4], 0, int.MaxValue) ||
                !IsIntInRange(phases[i + 5], 0, 10))
            {
                return false;
            }

            int m = (int)phases[i + 1] * 10;
            for (int k = 0; k < 10; k++)
            {
                if (!IsIntInRange(mobs[m + k], 0, int.MaxValue))
                    return false;
            }

            if (!IsIntInRange(mobs[m], 1, ushort.MaxValue) ||
                mobs[m + 2] > ushort.MaxValue ||
                mobs[m + 3] > ushort.MaxValue ||
                mobs[m + 4] > ushort.MaxValue ||
                mobs[m + 6] < 1 || mobs[m + 6] > ushort.MaxValue ||
                mobs[m + 7] < 1 || mobs[m + 9] < 1 ||
                mobs[m + 5] <= mobs[m + 6] * mobs[m + 9])
            {
                return false;
            }

            var p = new AltarWavePhase
            {
                Monster = (ushort)mobs[m],
                X = (ushort)mobs[m + 2],
                Y = (ushort)mobs[m + 3],
                Z = (ushort)mobs[m + 4],
                Duration = (uint)mobs[m + 5],
                Interval = (uint)mobs[m + 6],
                Base = (uint)mobs[m + 7],
                Increase = (uint)mobs[m + 8],
                Repeats = (uint)mobs[m + 9],
                Delay = (uint)phases[i + 2],
                Scale = (ushort)((float)phases[i + 3] * 1000.0f),
                Round = (byte)(phases[i] + 1),
                Parallel = (byte)Math.Max(1.0, phases[i + 5]),
            };

            total += (ulong)p.Base * p.Repeats + (ulong)p.Increase * p.Repeats * (p.Repeats - 1) / 2UL;
            if (total >= ushort.MaxValue)
                return false;

            plan.Phases.Add(p);
        }

        byte previous = 0;
        for (int i = 0; i < plan.Phases.Count;)
        {
            var p = plan.Phases[i];
            if (p.Round < previous || p.Round > previous + 1 || i + p.Parallel > plan.Phases.Count)
                return false;
            for (int j = i; j < i + p.Parallel; j++)
            {
                if (plan.Phases[j].Round != p.Round)
                    return false;
            }
            previous = p.Round;
            i += p.Parallel;
        }

        if (previous != 5)
            return false;

        result = plan;
        return true;
    }
}

/// <summary>
/// 极限祭坛房间波次刷怪与狂暴词缀状态机（对应 altar_waves.h: AltarWaveState）。
/// </summary>
public sealed class AltarWaveState
{
    public sealed class Spawn
    {
        public AltarWavePhase Phase { get; set; } = new();
        public ushort First { get; set; }
        public ushort Count { get; set; }
        public ushort Interval { get; set; }
        public bool Crazy { get; set; }
    }

    private AltarWavePlan _plan = new();
    private readonly List<ushort> _first = [];
    private readonly List<uint> _spawned = [];
    private readonly List<ulong> _due = [];
    private readonly SortedSet<ushort> _live = [];
    private int _group;
    private int _end;
    private byte _round;
    private ulong _roundStarted;
    private ulong _nextGroupAt;
    private bool _started;
    private bool _waiting;
    private bool _complete;

    public bool Load(AltarWavePlan plan, ref ushort next, Random random)
    {
        if (plan.Phases.Count == 0 || next == 0)
            return false;

        ulong total = 0;
        foreach (var p in plan.Phases)
            total += (ulong)p.Base * p.Repeats + (ulong)p.Increase * p.Repeats * (p.Repeats - 1) / 2UL;
        if ((ulong)next + total > ushort.MaxValue)
            return false;

        _plan = plan.Clone();
        _first.Clear();
        _spawned.Clear();
        _due.Clear();
        for (int i = 0; i < _plan.Phases.Count; i++)
        {
            _spawned.Add(0);
            _due.Add(0);
        }

        uint crazyRound = DungeonRandom.NextUInt32Inclusive(random, 1, _plan.Boss ? 4u : 5u);
        bool assigned = false;
        foreach (var p in _plan.Phases)
        {
            _first.Add(next);
            next = (ushort)(next + p.Base * p.Repeats + p.Increase * p.Repeats * (p.Repeats - 1) / 2u);
            if (p.Round == crazyRound && !assigned)
            {
                uint roll = DungeonRandom.NextUInt32Inclusive(random, 0, 99);
                p.Attribute = (byte)(roll < 40
                    ? DungeonRandom.NextUInt32Inclusive(random, 0, 4)
                    : roll < 70
                        ? DungeonRandom.NextUInt32Inclusive(random, 5, 10)
                        : roll < 85
                            ? DungeonRandom.NextUInt32Inclusive(random, 11, 14)
                            : roll < 95
                                ? DungeonRandom.NextUInt32Inclusive(random, 15, 17)
                                : 18u);
                assigned = true;
            }
        }

        _group = 0;
        _end = 0;
        _round = 0;
        _roundStarted = 0;
        _nextGroupAt = 0;
        _live.Clear();
        _started = false;
        _waiting = false;
        _complete = false;
        return true;
    }

    public bool Begin(ulong now)
    {
        if (_started || _plan.Phases.Count == 0)
            return false;
        _started = true;
        StartGroup(now);
        return true;
    }

    public byte CurrentRound() => _round;
    public ulong RoundStart() => _roundStarted;
    public uint Countdown() => _plan.Phases[_group].Delay;
    public bool RoundComplete() => _waiting && _live.Count == 0;
    public bool MapComplete() => _complete;
    public bool IsStarted() => _started;
    public IReadOnlySet<ushort> Living() => _live;
    public bool Kill(ushort uid) => _live.Remove(uid);

    /// <summary>
    /// s286：内辅一键秒杀——当前轮还有未到时间刷出的阶段时（尤其第 5/10 轮延后登场的精英/BOSS），
    /// 立即把这些阶段的剩余批次按原 uid/属性/间隔语义补发刷怪并记入存活表，保证秒杀能结算包括 BOSS 在内的整轮怪，
    /// 不再出现“秒完第 5/10 轮没出 BOSS、房间却直接完成”的假清房。
    /// 返回新补发的批次数（-1=发送失败）。
    /// </summary>
    public int SpawnRemainingOfRound(ulong now, Func<Spawn, bool> send)
    {
        if (!_started || _complete || _round == 0)
            return 0;

        int sent = 0;
        int last = -1;
        for (int i = 0; i < _plan.Phases.Count; i++)
        {
            var p = _plan.Phases[i];
            if (p.Round != _round)
                continue;
            last = i;
            while (_spawned[i] < p.Repeats)
            {
                uint n = _spawned[i];
                uint count = p.Base + n * p.Increase;
                uint first = _first[i] + n * p.Base + p.Increase * n * (n - 1) / 2u;
                var phaseCopy = p.Clone();
                if (n != 0)
                    phaseCopy.Attribute = 19;

                var batch = new Spawn
                {
                    Phase = phaseCopy,
                    First = (ushort)first,
                    Count = (ushort)count,
                    Crazy = n == 0 && p.Attribute != 19,
                    Interval = i + 1 == _plan.Phases.Count
                        ? (_plan.Boss ? ushort.MaxValue : (ushort)0)
                        : (ushort)p.Interval,
                };
                if (!send(batch))
                    return -1;

                for (uint uid = first; uid < first + count; uid++)
                    _live.Add((ushort)uid);

                _spawned[i]++;
                sent++;
            }
        }

        if (last >= 0)
            _end = last + 1;
        _nextGroupAt = 0;
        return sent;
    }

    /// <summary>s285：内辅一键秒杀——跳过当前轮尚未刷出的后续波次并清空存活列表。</summary>
    public int ClearCurrentRound()
    {
        if (!_started || _complete || _round == 0)
            return 0;

        int dropped = _live.Count;
        int end = 0;
        for (int i = 0; i < _plan.Phases.Count; i++)
        {
            if (_plan.Phases[i].Round != _round)
                continue;
            _spawned[i] = _plan.Phases[i].Repeats;
            end = i + 1;
        }
        if (end > 0)
            _end = end;
        _nextGroupAt = 0;
        _waiting = true;
        _live.Clear();
        return dropped;
    }

    /// <summary>s285：内辅顺图——放弃本房间剩余轮次并直接标记房间波次全部完成。</summary>
    public int SkipRoom()
    {
        if (!_started || _complete)
            return 0;

        int dropped = _live.Count;
        for (int i = 0; i < _plan.Phases.Count; i++)
            _spawned[i] = _plan.Phases[i].Repeats;
        _group = 0;
        _end = _plan.Phases.Count;
        _nextGroupAt = 0;
        _waiting = true;
        _complete = true;
        _live.Clear();
        return dropped;
    }

    public bool NextRound(ulong now)
    {
        if (!RoundComplete())
            return false;
        if (_end == _plan.Phases.Count)
        {
            _complete = true;
            return true;
        }
        _group = _end;
        StartGroup(now);
        return true;
    }

    public bool Tick(ulong now, Func<Spawn, bool> send)
    {
        if (!_started || _complete || _waiting)
            return true;

        if (_nextGroupAt != 0)
        {
            if (now < _nextGroupAt)
                return true;
            _group = _end;
            StartGroup(_nextGroupAt);
            _nextGroupAt = 0;
        }

        bool finished = true;
        int last = _group;
        ulong lastAt = 0;

        for (int i = _group; i < _end; i++)
        {
            var p = _plan.Phases[i];
            while (_spawned[i] < p.Repeats && now >= _due[i])
            {
                uint n = _spawned[i];
                uint count = p.Base + n * p.Increase;
                uint first = _first[i] + n * p.Base + p.Increase * n * (n - 1) / 2u;

                var phaseCopy = p.Clone();
                if (n != 0)
                    phaseCopy.Attribute = 19;

                var batch = new Spawn
                {
                    Phase = phaseCopy,
                    First = (ushort)first,
                    Count = (ushort)count,
                    Crazy = n == 0 && p.Attribute != 19,
                    Interval = i + 1 == _plan.Phases.Count
                        ? (_plan.Boss ? ushort.MaxValue : (ushort)0)
                        : (ushort)p.Interval,
                };

                if (!send(batch))
                    return false;

                for (uint uid = first; uid < first + count; uid++)
                    _live.Add((ushort)uid);

                _spawned[i]++;
                _due[i] += p.Interval;
            }

            if (_spawned[i] < p.Repeats)
                finished = false;

            ulong doneAt = unchecked(_due[i] - p.Interval);
            if (doneAt >= lastAt)
            {
                lastAt = doneAt;
                last = i;
            }
        }

        if (finished)
        {
            if (_end == _plan.Phases.Count || _plan.Phases[_end].Round != _round)
            {
                _waiting = true;
            }
            else
            {
                var p = _plan.Phases[last];
                _nextGroupAt = lastAt + p.Duration - (ulong)p.Interval * p.Repeats;
            }
        }
        return true;
    }

    private void StartGroup(ulong now)
    {
        var p = _plan.Phases[_group];
        _end = _group + p.Parallel;
        if (_round != p.Round)
        {
            _round = p.Round;
            _roundStarted = now;
        }
        _waiting = false;
        for (int i = _group; i < _end; i++)
            _due[i] = now + _plan.Phases[i].Delay;
    }
}

/// <summary>
/// 极限祭坛胜负判定、全灭 10 秒复核与分段结算阶段状态机（对应 altar_settlement.h: AltarFinishState）。
/// </summary>
public sealed class AltarFinishState
{
    public enum Phase
    {
        Fighting,
        Result,
        Items,
        Finished,
    }

    public struct Member
    {
        public long Character;
        public bool Present;
        public bool Alive;
    }

    private readonly Member[] _members = new Member[4];
    private Member[] _recipients = new Member[4];
    private Phase _state = Phase.Fighting;
    private readonly long _run;
    private readonly byte _maximum;
    private byte _completed;
    private uint _completedTime;
    private ulong _deathAt;
    private ulong _phaseAt;
    private bool _deathPending;
    private bool _cleared;

    public AltarFinishState(long run, byte maximum = 15)
    {
        _run = run;
        _maximum = maximum;
    }

    public bool AddMember(byte seat, long character)
    {
        if (_state != Phase.Fighting || seat >= 4 || character <= 0 || _members[seat].Present)
            return false;
        foreach (var member in _members)
        {
            if (member.Present && member.Character == character)
                return false;
        }
        _members[seat] = new Member { Character = character, Present = true, Alive = true };
        return true;
    }

    public bool SetAlive(byte seat, bool alive, ulong now)
    {
        if (_state != Phase.Fighting || seat >= 4 || !_members[seat].Present)
            return false;
        _members[seat].Alive = alive;
        if (AllDead())
        {
            if (!_deathPending)
            {
                _deathPending = true;
                _deathAt = now;
            }
        }
        else
        {
            _deathPending = false;
        }
        return true;
    }

    public bool RemoveMember(byte seat, ulong now)
    {
        if (_state != Phase.Fighting || seat >= 4 || !_members[seat].Present)
            return false;
        _members[seat] = default;
        if (AllDead())
        {
            if (!_deathPending)
            {
                _deathPending = true;
                _deathAt = now;
            }
        }
        else
        {
            _deathPending = false;
        }
        return true;
    }

    public bool CompleteRound(byte round, uint elapsed)
    {
        if (_state != Phase.Fighting || round != _completed + 1 || round > _maximum ||
            (ulong)_completedTime + elapsed > uint.MaxValue)
        {
            return false;
        }
        _completed = round;
        _completedTime += elapsed;
        return true;
    }

    public bool Begin(ulong now, bool cleared)
    {
        if (_state != Phase.Fighting || _run <= 0 || _maximum == 0 || !AnyPresent())
            return false;
        if (_completed == _maximum)
            cleared = true;
        if (cleared)
        {
            if (_completed != _maximum)
                return false;
        }
        else if (!_deathPending || !AllDead() || now < _deathAt || now - _deathAt < 10_000UL)
        {
            return false;
        }

        _cleared = cleared;
        _state = Phase.Result;
        _phaseAt = now;
        _deathPending = false;
        _recipients = (Member[])_members.Clone();
        return true;
    }

    public bool ShowItems(ulong now)
    {
        if (_state != Phase.Result || now < _phaseAt || now - _phaseAt < 8000UL)
            return false;
        _state = Phase.Items;
        _phaseAt = now;
        return true;
    }

    public bool CanAward(ulong now) =>
        _state == Phase.Items && now >= _phaseAt && now - _phaseAt >= 8000UL;

    public bool Finish(ulong now)
    {
        if (!CanAward(now))
            return false;
        _state = Phase.Finished;
        return true;
    }

    public Phase CurrentPhase() => _state;
    public long RunId() => _run;
    public byte CompletedRounds() => _completed;
    public byte MaxRounds() => _maximum;
    public uint Milliseconds() => _completed != 0 ? _completedTime : 0u;
    public bool Success() => _cleared;
    public IReadOnlyList<Member> RewardRecipients() => _recipients;

    private bool AnyPresent()
    {
        foreach (var m in _members)
            if (m.Present) return true;
        return false;
    }

    private bool AllDead()
    {
        if (!AnyPresent())
            return false;
        foreach (var m in _members)
            if (m.Present && m.Alive) return false;
        return true;
    }
}

/// <summary>
/// 极限祭坛单槽奖励显示条目（对应 altar_settlement.h: AltarItemReward）。
/// </summary>
public struct AltarItemReward
{
    public uint Item;
    public uint Count;

    public AltarItemReward(uint item = 0, uint count = 0)
    {
        Item = item;
        Count = count;
    }
}

/// <summary>
/// 极限祭坛单名队员的经验、最佳纪录与掉落奖励（对应 altar_settlement.h: AltarMemberReward）。
/// </summary>
public sealed class AltarMemberReward
{
    public long Character { get; set; }
    public uint Experience { get; set; }
    public uint BestTime { get; set; }
    public uint BestRound { get; set; }
    public List<AltarItemReward> Items { get; set; } = [];

    public AltarMemberReward Clone() => new()
    {
        Character = Character,
        Experience = Experience,
        BestTime = BestTime,
        BestRound = BestRound,
        Items = [.. Items],
    };
}

/// <summary>
/// 极限祭坛 4 席位奖励批次封包（Notification 222 / 223）与幂等发奖协调器（对应 altar_settlement.h: AltarRewardBatch）。
/// </summary>
public sealed class AltarRewardBatch
{
    private readonly AltarMemberReward[] _rewards = [new(), new(), new(), new()];
    private readonly bool[] _committed = new bool[4];
    private bool _ready;
    private byte _rounds;
    private byte _maximum;
    private uint _time;
    private long _run;

    public bool Prepare(AltarFinishState finish, IReadOnlyList<AltarMemberReward> rewards)
    {
        if (_ready || finish.CurrentPhase() != AltarFinishState.Phase.Result || rewards.Count != 4)
            return false;

        var recipients = finish.RewardRecipients();
        for (int i = 0; i < 4; i++)
        {
            var member = recipients[i];
            var reward = rewards[i];
            if (member.Present)
            {
                if (reward.Character != member.Character ||
                    reward.Experience > 1_000_000 ||
                    reward.Items.Count > 255 ||
                    reward.BestRound > finish.MaxRounds())
                {
                    return false;
                }
                foreach (var item in reward.Items)
                {
                    if (item.Item != uint.MaxValue && item.Count == 0)
                        return false;
                }
            }
            else if (reward.Character != 0 || reward.Experience != 0 || reward.Items.Count > 0)
            {
                return false;
            }
        }

        for (int i = 0; i < 4; i++)
            _rewards[i] = rewards[i].Clone();

        _rounds = finish.CompletedRounds();
        _maximum = finish.MaxRounds();
        _time = finish.Milliseconds();
        _run = finish.RunId();
        _ready = true;
        return true;
    }

    /// <summary>
    /// Citris Notification 222：构建指定席位玩家的专属经验与个人最高纪录包（24 字节）。
    /// </summary>
    public byte[] ResultPacket(byte seat)
    {
        if (!_ready || seat >= 4 || _rewards[seat].Character == 0)
            return [];

        var reward = _rewards[seat];
        var body = new ByteBuffer(24);
        body.U32(_time);
        body.U32(_rounds);
        body.U32(reward.BestTime);
        body.U32(reward.BestRound);
        body.U32(_maximum);
        body.U32(reward.Experience);
        return body.Raw();
    }

    /// <summary>
    /// Citris Notification 223：按原生 4 席位顺序输出全队翻牌物品展示包。
    /// </summary>
    public byte[] ItemsPacket()
    {
        if (!_ready)
            return [];

        var body = new ByteBuffer(64);
        body.U8(_rounds);
        body.U8(_maximum);
        for (int i = 0; i < 4; i++)
        {
            var reward = _rewards[i];
            body.U8((byte)reward.Items.Count);
            foreach (var item in reward.Items)
            {
                body.U32(item.Item);
                body.U32(item.Count);
            }
        }
        return body.Raw();
    }

    public bool Award(AltarFinishState finish, ulong now, Func<long, byte, AltarMemberReward, bool> commit)
    {
        if (!_ready || _run != finish.RunId() || !finish.CanAward(now))
            return false;

        for (byte seat = 0; seat < 4; seat++)
        {
            if (_rewards[seat].Character == 0 || _committed[seat])
                continue;
            if (!commit(_run, seat, _rewards[seat]))
                return false;
            _committed[seat] = true;
        }
        return finish.Finish(now);
    }
}

/// <summary>
/// 极限祭坛共享房间对局运行时聚合状态（对应 altar_runtime.h: AltarRunState）。
/// </summary>
public sealed class AltarRunState
{
    public AltarFinishState Finish { get; }
    public AltarRewardBatch Batch { get; } = new();
    public AltarWaveState Waves { get; } = new();
    public uint Room { get; set; } = uint.MaxValue;
    public byte SoloSeat { get; set; }
    public bool BatchReady { get; set; }
    public long[] Accounts { get; } = new long[4];
    public uint[] Entries { get; } = new uint[4];
    public uint[] Gold { get; } = new uint[4];
    public AltarMemberReward[] Rewards { get; } = [new(), new(), new(), new()];
    public List<QuestItemGrant>[] Grants { get; } = [[], [], [], []];
    public List<CharacterItem>[] Delivered { get; } = [[], [], [], []];
    public bool[] Prepared { get; } = new bool[4];
    public bool[] ResultSent { get; } = new bool[4];
    public bool[] Synced { get; } = new bool[4];
    public ulong RetryAt { get; set; }
    public ulong ReturnAt { get; set; }
    public ulong ResultsAt { get; set; }

    public AltarRunState(long run, byte maximum = 15)
    {
        Finish = new AltarFinishState(run, maximum);
    }
}
