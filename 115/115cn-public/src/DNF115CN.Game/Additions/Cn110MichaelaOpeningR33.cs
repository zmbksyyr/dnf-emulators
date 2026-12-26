#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// Normal raid, phase one. No turn/kill signals exist yet for the special object rooms.
// Only the untouched opening can advance. Elapsed-time projection also covers missed ticks.
public sealed class Cn110MichaelaOpeningR33
{
    public sealed record Target(int Id, string Type, int Location, int Life, string? Preview);
    public sealed record Status(int Gauge, int Chains, int DoorSeconds, bool DoorPenalty, int Remaining, bool Failed);
    public sealed record Rules(int TimeLimit, Target[][] Presets, string[] AngryTypes)
    {
        public Cn110MichaelaOpeningR33 Start(DateTimeOffset raidReady, Random rng)
        {
            var targets = Presets[rng.Next(Presets.Length)];
            var angry = targets.Where(x => AngryTypes.Contains(x.Type, StringComparer.Ordinal)).ToArray();
            return new(this,raidReady,targets,angry[rng.Next(angry.Length)]);
        }
    }

    // Timer operations below are a port of this exact CTP pair. Other dialects retain the R32 lobby.
    public const string NormalSha = "aa0ba3478a8bdeabe4d52b2cec513f16ab94a7e85e140ce3490fdab005e038f1";
    public const string ObjectSha = "76f5d6da8048fad6ee7b88a954935e0e3d68dee950e9830e8afad915ceecc08d";
    public static Rules? Read(PvfCompiledTable normal, PvfCompiledTable objects)
    {
        if (normal.Path != PvfMichaelaCatalog.NormalPath || objects.Path != PvfMichaelaCatalog.ObjectsPath ||
            !StringComparer.OrdinalIgnoreCase.Equals(NormalSha,normal.Sha256) ||
            !StringComparer.OrdinalIgnoreCase.Equals(ObjectSha,objects.Sha256)) return null;

        PvfCompiledRecord Field(PvfCompiledTable table,long parent,string name) =>
            table.Records.Single(r => r.Parent == parent && r.Name == name);
        int Number(PvfCompiledCell c) => c.Tag is 4 or 5 && c.Number is double n && n == Math.Truncate(n)
            ? checked((int)n) : throw new InvalidDataException("Invalid Michaela opening number");
        int Scalar(PvfCompiledTable t,long parent,string name) => Number(Field(t,parent,name).Cells.Single());
        string Text(PvfCompiledCell c) => c.Text ?? throw new InvalidDataException("Invalid Michaela opening text");

        var opening = normal.Named("[SUMMON OBJECTS BY PRESET WITH LOCATION]").First();
        var angry = Field(normal,opening.Parent,"[PICK RANDOM ANGRY OBJECT]").Cells.Select(Text).ToArray();
        var definitions = objects.Named("[OBJECT]").ToDictionary(
            r => Text(Field(objects,r.Index,"[TYPE]").Cells.Single()), StringComparer.Ordinal);
        var presets = objects.Named("[OBJECT PRESET]").ToDictionary(r => Scalar(objects,r.Index,"[INDEX]"));
        var phase = objects.Named("[DYNAMIC AFTER EFFECT]").Single(r => Scalar(objects,r.Index,"[PHASE]") == 1);
        var bonuses = objects.Records.Where(r => r.Parent == phase.Index && r.Name == "[LOCATION]").ToDictionary(
            r => Scalar(objects,r.Index,"[INDEX]"), r =>
            {
                var cells = Field(objects,r.Index,"[AFTER EFFECT]").Cells;
                return $"{Text(cells[2])} ×{Number(cells[3])}";
            });
        Target[] Targets(PvfCompiledCell preset)
        {
            var positions = Field(objects,presets[Number(preset)].Index,"[OBJECT LOCATION]").Cells;
            var targets = new List<Target>();
            for (int i = 0; i < positions.Length; i += 2)
            {
                string type = Text(positions[i]);
                var row = definitions[type];
                if (objects.Records.Any(r => r.Parent == row.Index && r.Name == "[DUMMY]")) continue;
                int location = Number(positions[i+1]);
                targets.Add(new(Scalar(objects,row.Index,"[INDEX]"),type,location,Scalar(objects,row.Index,"[STATIC HP]"),
                    bonuses.GetValueOrDefault(location)));
            }
            return targets.OrderBy(t => t.Location).ToArray();
        }
        return new(Scalar(normal,-1,"[PHASE TIME OVER]"),opening.Cells.Select(Targets).ToArray(),angry);
    }

    private readonly Rules rules;
    private readonly DateTimeOffset raidReady;
    public Target[] Targets { get; }
    public Target Angry { get; }
    private Cn110MichaelaOpeningR33(Rules rules,DateTimeOffset raidReady,Target[] targets,Target angry)
    {
        this.rules = rules;
        this.raidReady = raidReady;
        Targets = targets;
        Angry = angry;
    }

    public bool Started(DateTimeOffset now) => now >= raidReady.AddSeconds(2);
    public Status At(DateTimeOffset now) => At(now, null);
    public Status At(DateTimeOffset now, RaidSquadFriendlyOptions? squadFriendly)
    {
        long raidSeconds = Math.Max(0L, (now - raidReady).Ticks / TimeSpan.TicksPerSecond);
        long seconds = Math.Max(0L, raidSeconds - 2);
        long doorHits = Math.Max(0L, seconds - 120) / 300;
        long angryHits = Math.Max(0L, seconds - 90) / 30;
        long rawDrain = (seconds / 3) * 10 + angryHits * 300 + doorHits * 3_000;
        long effectiveDrain = (squadFriendly != null && squadFriendly.Enabled)
            ? (long)Math.Round(rawDrain * squadFriendly.EffectiveGaugeScale)
            : rawDrain;
        int floor = (squadFriendly != null && squadFriendly.BlocksWipeFailure) ? 1 : 0;
        int gauge = (int)Math.Max(floor, 10_000 - effectiveDrain);
        int effectiveLimit = squadFriendly != null
            ? squadFriendly.EffectiveRaidDurationSeconds(rules.TimeLimit)
            : rules.TimeLimit;
        int remaining = (int)Math.Max(0L, effectiveLimit - raidSeconds);
        bool failed = remaining == 0 || (gauge == 0 && !(squadFriendly != null && squadFriendly.BlocksWipeFailure));
        return new(gauge,raidSeconds < 2 ? 0 : checked((int)(1 + seconds / 150)),
            seconds < 120 ? (int)(120-seconds) : (int)(300 - (seconds-120)%300),
            seconds >= 120, remaining, failed);
    }

    public string Summary(DateTimeOffset now)
    {
        var s = At(now);
        return $"米歇尔普通一阶段  量表 {s.Gauge}/10000，戒律之链 {s.Chains}，阶段剩余 {s.Remaining} 秒。" +
            $"门廊{(s.DoorPenalty ? "惩罚" : "切换")} {s.DoorSeconds} 秒，怒气目标 {Angry.Id} 在地点 {Angry.Location}。";
    }

    public IEnumerable<string> ObjectNotices()
    {
        foreach (var group in Targets.Chunk(3))
            yield return "开场对象  " + string.Join("；",group.Select(t =>
                $"地点 {t.Location}：{t.Id} 生命 {t.Life}" + (t.Preview is null ? "" : $"，增益 {t.Preview}")));
    }
}
