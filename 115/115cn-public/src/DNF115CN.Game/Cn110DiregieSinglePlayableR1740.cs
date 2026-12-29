#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Pvf;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Clean-room progression routes derived from the CN110 Diregie PVF phase
/// program and object tables. Each dialect walks its authored logical phases
/// (intermediate nodes in lock/grade order, phase bosses, and terminal-clear
/// encounter) without truncating to the reward-eligibility minimum clear count.
/// </summary>
public static class Cn110DiregieSinglePlayableR1740
{
    public const string Content = "diregie-raid:14:single:local-v1";
    // SqliteSpecialDungeonStore requires a stable 64-hex rules identity.
    // Keeping a descriptive string here made every C2089 start fail before
    // the run was persisted ("Invalid party run start").
    public const string Rules = "de8ce87cc7d14f7d7dba1552af6b7f7441397bbac2fdd00066bf71371f204eca";

    public static bool HasCombatMonsters(QuestAdventureProfile profile) =>
        profile.Rooms.Any(room => room.Map.Records.Any(row =>
            !room.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6)))));

    public static PvfDiregieCatalog.Dialect ResolveDialect(ReadOnlySpan<byte> nativeOptions)
    {
        if (Cn110SoloRaidRecruitmentR1726.IsDedicatedSoloOptions(nativeOptions))
            return PvfDiregieCatalog.Dialect.Single;
        // PVF delezieraid.normal.ctp difficulty table: 0=normal, 1=hard, 2=single, 3=match, 4=heroes.
        if (nativeOptions.Length >= 5)
        {
            if (nativeOptions[4] == 3)
                return PvfDiregieCatalog.Dialect.Match;
            if (nativeOptions[4] == 4)
                return PvfDiregieCatalog.Dialect.Heroes;
        }
        if (nativeOptions.Length >= 1 && nativeOptions[0] != 0)
            return PvfDiregieCatalog.Dialect.Single;
        if (nativeOptions.Length >= 2)
        {
            return nativeOptions[1] switch
            {
                2 => PvfDiregieCatalog.Dialect.Heroes,
                1 => PvfDiregieCatalog.Dialect.Hard,
                0 when nativeOptions.Length >= 5 && nativeOptions[4] == 1 => PvfDiregieCatalog.Dialect.Hard,
                _ => PvfDiregieCatalog.Dialect.Normal
            };
        }
        return PvfDiregieCatalog.Dialect.Normal;
    }

    public static QuestAdventureProfile[] Read(PvfGameContent live, PvfAdventureTemplates templates) =>
        Read(live, templates, PvfDiregieCatalog.Dialect.Single);

    public static QuestAdventureProfile[] Read(
        PvfGameContent live,
        PvfAdventureTemplates templates,
        PvfDiregieCatalog.Dialect dialect)
    {
        PvfDiregieCatalog catalog = live.GetPvfDiregieRaid();
        PvfDiregieCatalog.Variant variant = catalog.Variants[dialect];
        var builder = new PvfAdventureBuilder(live, templates);
        var built = new Dictionary<int, QuestAdventureProfile?>();

        QuestAdventureProfile? BuildCombatStage(int id)
        {
            if (catalog.FieldDungeon.HasValue && id == catalog.FieldDungeon.Value)
                return null;
            if (!built.TryGetValue(id, out QuestAdventureProfile? profile))
            {
                try
                {
                    QuestAdventureProfile candidate = builder.BuildMichaelaLobby(id, templates.Ordinary, field: true) with
                    {
                        Graph = true, NoFatigue = true, DisableExperience = true, DisableDrop = true,
                        DisableCardReward = true, NoClearGold = true, FreeSkillMaterials = true, Experience = 0
                    };
                    profile = HasCombatMonsters(candidate) ? candidate : null;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or PvfFormatException or KeyNotFoundException)
                {
                    profile = null;
                }
                built[id] = profile;
            }
            return profile;
        }

        DiregieObjectTable? objectTable = TryReadObjectTable(live, dialect);
        var stages = new List<QuestAdventureProfile>();
        foreach (PvfDiregieCatalog.Phase phase in variant.Phases.OrderBy(p => p.NativePhase))
        {
            var finalIds = new List<int>();
            var finalSet = new HashSet<int>();
            foreach (int finalId in phase.FinalClears.Select(c => c.Dungeon).Distinct())
            {
                if (BuildCombatStage(finalId) != null && finalSet.Add(finalId))
                    finalIds.Add(finalId);
            }

            List<int> plannedIds = objectTable != null && objectTable.Objects.Count > 0
                ? PlanPhaseDungeonIdsFromProgram(phase, objectTable, finalSet)
                : PlanPhaseDungeonIdsFallback(phase, finalSet);

            var phaseAdded = new HashSet<int>();
            foreach (int dungeonId in plannedIds)
            {
                if (finalSet.Contains(dungeonId) || !phaseAdded.Add(dungeonId))
                    continue;
                if (BuildCombatStage(dungeonId) is { } combatProfile)
                    stages.Add(combatProfile);
            }
            foreach (int finalId in finalIds)
            {
                if (BuildCombatStage(finalId) is { } finalProfile)
                    stages.Add(finalProfile);
            }
        }
        if (stages.Count == 0)
            throw new InvalidDataException($"Diregie {dialect} PVF combat route is empty");
        return stages.ToArray();
    }

    private sealed record DiregieObjectDef(
        int Index,
        string Grade,
        int DungeonId,
        HashSet<string> Statuses,
        string? LockSymbol,
        int? ReferenceHpObject,
        bool IsSimpleMonster);

    private sealed record DiregieObjectTable(
        Dictionary<int, DiregieObjectDef> Objects,
        Dictionary<int, int[]> Presets,
        HashSet<int> ReferencedHpObjects);

    private static DiregieObjectTable? TryReadObjectTable(PvfGameContent live, PvfDiregieCatalog.Dialect dialect)
    {
        string path = PvfDiregieCatalog.ObjectPathFor(dialect);
        if (!live.Source.Contains(path))
            return null;
        PvfCompiledTable table;
        try { table = live.Source.ReadCompiledTable(path); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or PvfFormatException)
        {
            return null;
        }

        var objects = new Dictionary<int, DiregieObjectDef>();
        var presets = new Dictionary<int, int[]>();
        var referencedHp = new HashSet<int>();
        var byParent = table.Records.GroupBy(r => r.Parent).ToDictionary(g => g.Key, g => g.OrderBy(r => r.Index).ToArray());

        static int? TryInt(PvfCompiledCell cell)
        {
            if (!cell.Number.HasValue) return null;
            double v = cell.Number.Value;
            if (!double.IsFinite(v) || v < int.MinValue || v > int.MaxValue || v != Math.Truncate(v)) return null;
            return (int)v;
        }

        static int[] IntCells(PvfCompiledRecord rec)
        {
            var list = new List<int>(rec.Cells.Length);
            foreach (var c in rec.Cells)
                if (TryInt(c) is int n) list.Add(n);
            return list.ToArray();
        }

        if (byParent.TryGetValue(-1, out var roots))
        {
            foreach (var root in roots)
            {
                if (root.Name == "[OBJECTS]" && byParent.TryGetValue(root.Index, out var objNodes))
                {
                    foreach (var objNode in objNodes.Where(r => r.Name == "[OBJECT]"))
                    {
                        if (!byParent.TryGetValue(objNode.Index, out var props)) continue;
                        int? index = null;
                        int? dungeonId = null;
                        string grade = string.Empty;
                        string? lockSymbol = null;
                        int? refHp = null;
                        bool simple = false;
                        var statuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var prop in props)
                        {
                            switch (prop.Name)
                            {
                                case "[INDEX]" when prop.Cells.Length >= 1:
                                    index = TryInt(prop.Cells[0]);
                                    break;
                                case "[DUNGEON INDEX]" when prop.Cells.Length >= 1:
                                    dungeonId = TryInt(prop.Cells[0]);
                                    break;
                                case "[GRADE]" when prop.Cells.Length >= 1 && prop.Cells[0].Text != null:
                                    grade = prop.Cells[0].Text!;
                                    break;
                                case "[STATUS]":
                                    foreach (var c in prop.Cells)
                                        if (!string.IsNullOrWhiteSpace(c.Text)) statuses.Add(c.Text!);
                                    break;
                                case "[LOCK SYMBOL]" when prop.Cells.Length >= 1 && prop.Cells[0].Text != null:
                                    lockSymbol = prop.Cells[0].Text;
                                    break;
                                case "[REFERENCE HP OBJECT INDEX]" when prop.Cells.Length >= 1:
                                    refHp = TryInt(prop.Cells[0]);
                                    break;
                                case "[SIMPLE MONSTER]":
                                    simple = true;
                                    break;
                            }
                        }
                        if (index is int objIdx && dungeonId is int dgnId && dgnId > 0)
                        {
                            objects[objIdx] = new DiregieObjectDef(objIdx, grade, dgnId, statuses, lockSymbol, refHp, simple);
                            if (refHp is int hpObj)
                                referencedHp.Add(hpObj);
                        }
                    }
                }
                else if (root.Name == "[OBJECT PRESETS]" && byParent.TryGetValue(root.Index, out var presetNodes))
                {
                    foreach (var presetNode in presetNodes.Where(r => r.Name == "[OBJECT PRESET]"))
                    {
                        if (!byParent.TryGetValue(presetNode.Index, out var props)) continue;
                        int? presetIdx = null;
                        int[]? objIds = null;
                        foreach (var prop in props)
                        {
                            if (prop.Name == "[INDEX]" && prop.Cells.Length >= 1)
                                presetIdx = TryInt(prop.Cells[0]);
                            else if (prop.Name == "[OBJECT INDEX]")
                                objIds = IntCells(prop);
                        }
                        if (presetIdx is int pIdx && objIds is { Length: > 0 })
                            presets[pIdx] = objIds;
                    }
                }
            }
        }

        return new DiregieObjectTable(objects, presets, referencedHp);
    }

    private static List<int> PlanPhaseDungeonIdsFallback(PvfDiregieCatalog.Phase phase, HashSet<int> finalSet)
    {
        var result = new List<int>();
        foreach (int dungeonId in phase.Dungeons.Select(d => d.Index).Distinct())
        {
            if (!finalSet.Contains(dungeonId))
                result.Add(dungeonId);
        }
        return result;
    }

    private static List<int> PlanPhaseDungeonIdsFromProgram(
        PvfDiregieCatalog.Phase phase,
        DiregieObjectTable table,
        HashSet<int> finalSet)
    {
        static int? TryInt(PvfCompiledCell cell)
        {
            if (!cell.Number.HasValue) return null;
            double v = cell.Number.Value;
            if (!double.IsFinite(v) || v < int.MinValue || v > int.MaxValue || v != Math.Truncate(v)) return null;
            return (int)v;
        }

        static int? RuleLogicalPhase(PvfDiregieCatalog.Rule rule)
        {
            foreach (var cond in rule.Conditions)
            {
                if (cond.Name == "[IF]" && cond.Cells.Count == 3 &&
                    cond.Cells[0].Text == "[PHASE]" && cond.Cells[1].Text == "[==]" &&
                    TryInt(cond.Cells[2]) is int p)
                    return p;
            }
            if (rule.Conditions.Any(c => c.Name == "[IF]" && c.Cells.Count == 3 &&
                c.Cells[0].Text == "[RAID INIT]" && c.Cells[1].Text == "[==]" && TryInt(c.Cells[2]) == 0))
                return 1;
            return null;
        }

        static bool IsPrimarySummonRule(PvfDiregieCatalog.Rule rule) =>
            rule.Conditions.Any(c =>
                (c.Name == "[IF]" && c.Cells.Count == 3 && c.Cells[0].Text == "[RAID INIT]" && c.Cells[1].Text == "[==]" && TryInt(c.Cells[2]) == 0) ||
                (c.Name == "[CHECK TIMER END]" && c.Cells.Count >= 1 && c.Cells[0].Text == "[TIMER : SUMMON OBJECT]"));

        // 1. Discover lock-symbol unlocker dungeons: ON CLEAR DUNGEON(d) => SET(lockSym, 0)
        var lockUnlocker = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var rule in phase.Program)
        {
            int[] cleared = rule.Conditions
                .Where(c => c.Name == "[ON CLEAR DUNGEON]")
                .SelectMany(c => c.Cells.Select(TryInt).Where(v => v.HasValue).Select(v => v!.Value))
                .ToArray();
            if (cleared.Length != 1) continue;
            foreach (var eff in rule.Effects)
            {
                if (eff.Name == "[SET]" && eff.Cells.Count == 2 &&
                    eff.Cells[0].Text is { Length: > 0 } sym && TryInt(eff.Cells[1]) == 0)
                {
                    lockUnlocker.TryAdd(sym, cleared[0]);
                }
            }
        }

        // 2. Discover logical-phase transition terminals via fixed-point over timers & symbols
        var advancingTimers = new HashSet<(int Phase, string Main, string Sub)>();
        var advancingSymbols = new HashSet<(int Phase, string Sym, int Value)>();
        var phaseTerminals = new Dictionary<int, HashSet<int>>();

        bool RuleDirectlyAdvances(PvfDiregieCatalog.Rule rule, int p)
        {
            foreach (var eff in rule.Effects)
            {
                if (eff.Name == "[CLEAR PHASE]") return true;
                if (eff.Name == "[SET]" && eff.Cells.Count == 2 &&
                    eff.Cells[0].Text == "[PHASE]" && TryInt(eff.Cells[1]) is int nextP && nextP > p)
                    return true;
                if (eff.Name == "[SET TIMER]" && eff.Cells.Count >= 2 &&
                    eff.Cells[0].Text is { } tMain && eff.Cells[1].Text is { } tSub &&
                    advancingTimers.Contains((p, tMain, tSub)))
                    return true;
                if (eff.Name == "[SET]" && eff.Cells.Count == 2 &&
                    eff.Cells[0].Text is { } sym && TryInt(eff.Cells[1]) is int val &&
                    advancingSymbols.Contains((p, sym, val)))
                    return true;
            }
            return false;
        }

        bool changed = true;
        for (int iter = 0; iter < 8 && changed; iter++)
        {
            changed = false;
            foreach (var rule in phase.Program)
            {
                if (RuleLogicalPhase(rule) is not int p || !RuleDirectlyAdvances(rule, p)) continue;
                foreach (var cond in rule.Conditions)
                {
                    if (cond.Name == "[CHECK TIMER END]" && cond.Cells.Count >= 2 &&
                        cond.Cells[0].Text is { } tMain && cond.Cells[1].Text is { } tSub)
                    {
                        if (advancingTimers.Add((p, tMain, tSub))) changed = true;
                    }
                    else if (cond.Name == "[IF]" && cond.Cells.Count == 3 &&
                        cond.Cells[0].Text is { } sym && sym != "[PHASE]" &&
                        cond.Cells[1].Text == "[==]" && TryInt(cond.Cells[2]) is int val)
                    {
                        if (advancingSymbols.Add((p, sym, val))) changed = true;
                    }
                    else if (cond.Name == "[ON CLEAR DUNGEON]")
                    {
                        if (!phaseTerminals.TryGetValue(p, out var set))
                        {
                            set = new HashSet<int>();
                            phaseTerminals[p] = set;
                        }
                        foreach (var c in cond.Cells)
                            if (TryInt(c) is int d && set.Add(d)) changed = true;
                    }
                }
            }
        }

        // 3. Collect main-line summoned objects and dontenter unlocks per logical phase
        var summonedByPhase = new SortedDictionary<int, List<int>>();
        var dontEnterUnlockedAt = new Dictionary<int, int>();

        void AddSummon(int p, int objIdx)
        {
            if (!summonedByPhase.TryGetValue(p, out var list))
            {
                list = new List<int>();
                summonedByPhase[p] = list;
            }
            if (!list.Contains(objIdx))
                list.Add(objIdx);
        }

        foreach (var rule in phase.Program)
        {
            if (RuleLogicalPhase(rule) is not int p) continue;
            if (!IsPrimarySummonRule(rule)) continue;
            foreach (var eff in rule.Effects)
            {
                if (eff.Name == "[SUMMON OBJECTS]" && eff.Cells.Count >= 3 && TryInt(eff.Cells[0]) is int count && count > 0)
                {
                    for (int i = 0; i < count; i++)
                    {
                        int cellIdx = 1 + i * 2;
                        if (cellIdx >= eff.Cells.Count) break;
                        if (TryInt(eff.Cells[cellIdx]) is int objIdx)
                            AddSummon(p, objIdx);
                    }
                }
                else if (eff.Name == "[SUMMON OBJECTS BY ONE OBJECT PRESET INDEX]" && eff.Cells.Count >= 2)
                {
                    // Deterministically pick the first authored preset so route length and stage receipts remain stable across restarts.
                    for (int i = 1; i < eff.Cells.Count; i++)
                    {
                        if (TryInt(eff.Cells[i]) is int presetIdx && table.Presets.TryGetValue(presetIdx, out int[]? presetObjs))
                        {
                            foreach (int objIdx in presetObjs)
                                AddSummon(p, objIdx);
                            break;
                        }
                    }
                }
                else if (eff.Name == "[SET OBJECT STATUS]" && eff.Cells.Count >= 3 &&
                    TryInt(eff.Cells[0]) is int objIdx &&
                    string.Equals(eff.Cells[1].Text, "dontenter", StringComparison.OrdinalIgnoreCase) &&
                    TryInt(eff.Cells[2]) == 0)
                {
                    if (!dontEnterUnlockedAt.TryGetValue(objIdx, out int existing) || p < existing)
                        dontEnterUnlockedAt[objIdx] = p;
                    AddSummon(p, objIdx);
                }
            }
        }

        if (summonedByPhase.Count == 0)
            return PlanPhaseDungeonIdsFallback(phase, finalSet);

        static int GradeRank(string grade) => grade.ToUpperInvariant() switch
        {
            "A" => 0,
            "S" => 1,
            "SS" => 2,
            _ => 3
        };

        var orderedDungeons = new List<int>();
        var emitted = new HashSet<int>();

        foreach (var (logicalPhase, rawObjectIds) in summonedByPhase)
        {
            phaseTerminals.TryGetValue(logicalPhase, out var terminals);
            var candidates = new List<(DiregieObjectDef Obj, int Order, bool IsTerminal)>();
            var seenInPhase = new HashSet<int>();

            for (int order = 0; order < rawObjectIds.Count; order++)
            {
                int objIdx = rawObjectIds[order];
                if (!table.Objects.TryGetValue(objIdx, out var obj)) continue;
                if (table.ReferencedHpObjects.Contains(obj.Index)) continue;
                if (obj.IsSimpleMonster) continue;
                if (obj.Statuses.Contains("attackislandbyenterlocation")) continue;
                if (obj.Statuses.Contains("afterdealconsuming")) continue;
                if (obj.Statuses.Contains("dontenter") &&
                    (!dontEnterUnlockedAt.TryGetValue(obj.Index, out int unlockedPhase) || unlockedPhase > logicalPhase))
                    continue;
                if (finalSet.Contains(obj.DungeonId)) continue;

                bool isTerminal = terminals != null && terminals.Contains(obj.DungeonId);
                if (!isTerminal && string.Equals(obj.Grade, "B", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!seenInPhase.Add(obj.DungeonId)) continue;
                candidates.Add((obj, order, isTerminal));
            }

            var nonTerminals = candidates
                .Where(c => !c.IsTerminal)
                .OrderBy(c => GradeRank(c.Obj.Grade))
                .ThenBy(c => c.Order)
                .ToList();
            var phaseTermList = candidates
                .Where(c => c.IsTerminal)
                .OrderBy(c => GradeRank(c.Obj.Grade))
                .ThenBy(c => c.Order)
                .ToList();

            var byDungeon = nonTerminals.ToDictionary(c => c.Obj.DungeonId, c => c);
            var unlockedByDungeon = new Dictionary<int, List<(DiregieObjectDef Obj, int Order, bool IsTerminal)>>();
            foreach (var item in nonTerminals)
            {
                if (item.Obj.LockSymbol is { } sym && lockUnlocker.TryGetValue(sym, out int unlockerDgn) &&
                    byDungeon.ContainsKey(unlockerDgn) && unlockerDgn != item.Obj.DungeonId)
                {
                    if (!unlockedByDungeon.TryGetValue(unlockerDgn, out var children))
                    {
                        children = new List<(DiregieObjectDef, int, bool)>();
                        unlockedByDungeon[unlockerDgn] = children;
                    }
                    children.Add(item);
                }
            }

            var visited = new HashSet<int>();
            void EmitNonTerminal((DiregieObjectDef Obj, int Order, bool IsTerminal) item)
            {
                if (!visited.Add(item.Obj.DungeonId)) return;
                if (item.Obj.LockSymbol is { } sym && lockUnlocker.TryGetValue(sym, out int unlockerDgn) &&
                    byDungeon.TryGetValue(unlockerDgn, out var unlocker))
                {
                    EmitNonTerminal(unlocker);
                }
                if (emitted.Add(item.Obj.DungeonId))
                    orderedDungeons.Add(item.Obj.DungeonId);
                if (unlockedByDungeon.TryGetValue(item.Obj.DungeonId, out var dependents))
                {
                    foreach (var dep in dependents.OrderBy(d => GradeRank(d.Obj.Grade)).ThenBy(d => d.Order))
                        EmitNonTerminal(dep);
                }
            }

            foreach (var item in nonTerminals)
                EmitNonTerminal(item);

            foreach (var term in phaseTermList)
            {
                if (emitted.Add(term.Obj.DungeonId))
                    orderedDungeons.Add(term.Obj.DungeonId);
            }
        }

        return orderedDungeons.Count > 0 ? orderedDungeons : PlanPhaseDungeonIdsFallback(phase, finalSet);
    }

    public static bool Solo(Cn115RaidDirectory.Snapshot group,long actor) =>
        group.Options.Raid == PvfDiregieCatalog.RaidId &&
        Cn110SoloRaidRecruitmentR1726.IsDedicatedSoloOptions(group.Options.NativeOptions) &&
        group.Leader == actor &&
        group.Members is [var seat] && seat.Character == actor && seat.Current;

    public static bool CanStart(Cn115RaidDirectory.Snapshot group, long actor) =>
        group.Options.Raid == PvfDiregieCatalog.RaidId &&
        group.Leader == actor &&
        group.Members.Length >= 1 &&
        group.Members.Any(m => m.Character == actor && m.Current);
}

public sealed partial class Cn115RaidPreparation
{
    private sealed class DiregieSingleRunR1740(
        string id, SpecialDungeonOwner owner, QuestAdventureProfile[] route,
        PvfDiregieCatalog.Dialect dialect = PvfDiregieCatalog.Dialect.Normal)
    {
        public string Id { get; } = id;
        public SpecialDungeonOwner Owner { get; } = owner;
        public QuestAdventureProfile[] Route { get; } = route;
        public PvfDiregieCatalog.Dialect Dialect { get; } = dialect;
        public int Stage;
        public bool NativePartyPendingR1780;
        public bool NativeWorldProjectedR1780;
        public bool NativeWorldTransitioningR1786;
        public bool ObservedEarlyC166R1786;
        public bool DedicatedSoloR1789;
        public DateTimeOffset NativeCountdownStartedAtR1786;
        public DateTimeOffset? WorldStartedAtR2;
        public DateTimeOffset? StageClearedAtR1789;
        public bool StageAdvancingR1789;
        public readonly Cn110MichaelaFieldR32.Requests Requests = new();

        private readonly HashSet<QuestAdventureState> currentStageScenes = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<QuestAdventureState> finalStageScenes = new(ReferenceEqualityComparer.Instance);
        private int currentStageSceneIndex = -1;

        public void RegisterStageScene(int stage, QuestAdventureState scene)
        {
            if (currentStageSceneIndex != stage)
            {
                currentStageScenes.Clear();
                currentStageSceneIndex = stage;
            }
            currentStageScenes.Add(scene);
            if (stage == Route.Length - 1)
                finalStageScenes.Add(scene);
        }

        public bool OwnsCurrentStageScene(QuestAdventureState scene) =>
            Stage >= 0 && Stage < Route.Length &&
            currentStageSceneIndex == Stage &&
            currentStageScenes.Contains(scene) &&
            scene.Profile.Id == Route[Stage].Id;

        public bool OwnsFinalStageScene(QuestAdventureState scene) =>
            Stage >= Route.Length && Route.Length > 0 &&
            finalStageScenes.Contains(scene) &&
            scene.Profile.Id == Route[^1].Id;

        public void ClearCurrentStageScenes()
        {
            currentStageScenes.Clear();
            currentStageSceneIndex = -1;
        }
    }

    private readonly Dictionary<uint,DiregieSingleRunR1740> diregieSingleRunsR1740 = new();
    private Lazy<QuestAdventureProfile[]>? diregieSingleRouteR1740;
    private Lazy<QuestAdventureProfile[]>? diregieNormalRouteR1740;
    private Func<PvfDiregieCatalog.Dialect, QuestAdventureProfile[]>? diregieDialectReaderR1740;
    private readonly Dictionary<PvfDiregieCatalog.Dialect, Lazy<QuestAdventureProfile[]>> diregieDialectRoutesR1740 = new();

    internal bool HasDiregieRuntimeR1740 => diregieSingleRouteR1740 != null;

    public void AttachDiregieSingleR1740(
        Cn115QuestAdventure scenes,
        Func<QuestAdventureProfile[]> readRoute,
        Func<QuestAdventureProfile[]>? readNormalRoute = null,
        Func<PvfDiregieCatalog.Dialect, QuestAdventureProfile[]>? readDialectRoute = null)
    {
        diregieSingleRouteR1740 = new(readRoute);
        diregieNormalRouteR1740 = readNormalRoute != null ? new(readNormalRoute) : null;
        diregieDialectReaderR1740 = readDialectRoute;
        diregieDialectRoutesR1740.Clear();
        scenes.DiregieSingleFieldRequestR1740 = HandleDiregieSingleFieldR1740;
    }

    private QuestAdventureProfile[] ResolveDiregieRouteR1740(PvfDiregieCatalog.Dialect dialect)
    {
        if (dialect == PvfDiregieCatalog.Dialect.Single)
            return diregieSingleRouteR1740!.Value;
        if (dialect == PvfDiregieCatalog.Dialect.Normal)
            return diregieNormalRouteR1740 != null ? diregieNormalRouteR1740.Value : diregieSingleRouteR1740!.Value;
        if (diregieDialectReaderR1740 != null)
        {
            if (!diregieDialectRoutesR1740.TryGetValue(dialect, out var lazy))
            {
                PvfDiregieCatalog.Dialect captured = dialect;
                lazy = new(() => diregieDialectReaderR1740(captured));
                diregieDialectRoutesR1740[dialect] = lazy;
            }
            return lazy.Value;
        }
        return dialect == PvfDiregieCatalog.Dialect.Match
            ? diregieSingleRouteR1740!.Value
            : (diregieNormalRouteR1740 != null ? diregieNormalRouteR1740.Value : diregieSingleRouteR1740!.Value);
    }

    public void WarmupDiregieRoutes()
    {
        _ = diregieSingleRouteR1740?.Value;
        _ = diregieNormalRouteR1740?.Value;
        if (diregieDialectReaderR1740 != null)
        {
            foreach (PvfDiregieCatalog.Dialect dialect in new[]
            {
                PvfDiregieCatalog.Dialect.Hard,
                PvfDiregieCatalog.Dialect.Heroes,
                PvfDiregieCatalog.Dialect.Match
            })
            {
                _ = ResolveDiregieRouteR1740(dialect);
            }
        }
    }

    private async Task StartDiregieSingleR1740(
        GameConnectionState c, Cn115RaidDirectory.Snapshot group, byte[] body,
        ushort sequence, CancellationToken ct)
    {
        long actor = c.Session.SelectedCharacterId!.Value;
        var replay = (c.ConnectionId,actor,sequence);
        if (receipts.TryGetValue(replay,out var existing))
        {
            if (existing.Raid == group.Key && body.AsSpan().SequenceEqual(existing.Identity))
                await PublishDiregieSoloStartR1778(c,group,body,ct);
            return;
        }
        if (Cn110DiregieSinglePlayableR1740.CanStart(group,actor) &&
            diregieSingleRunsR1740.TryGetValue(group.Key,out var activeR1760) &&
            group.RunId == activeR1760.Id)
        {
            receipts.Add(replay,new Receipt(body,group.Key));
            if (!await PublishDiregieSoloStartR1778(c,group,body,ct)) return;
            await ReconcileDiregieSingleR1760(c,ct);
            return;
        }
        if (adventure == null || PartyRunStoreR1729 == null || diregieSingleRouteR1740 == null ||
            !Cn110DiregieSinglePlayableR1740.CanStart(group,actor) || group.RunId != null ||
            !Cn110CharacterBulk.InTown(c) || c.PendingTownTeleport.HasValue) return;

        bool dedicatedSolo = Cn110SoloRaidRecruitmentR1726.IsDedicatedSoloOptions(group.Options.NativeOptions);
        PvfDiregieCatalog.Dialect dialect = Cn110DiregieSinglePlayableR1740.ResolveDialect(group.Options.NativeOptions);
        QuestAdventureProfile[] route;
        try
        {
            route = ResolveDiregieRouteR1740(dialect);
            if (route.Length == 0) throw new InvalidDataException("Diregie route is empty");
            foreach (var member in group.Members.Where(Current))
                foreach (QuestAdventureProfile profile in route) adventure.ValidateLegacyRaidMember(member.Connection!,profile);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
            or PvfFormatException or InvalidOperationException or KeyNotFoundException or OverflowException)
        {
            log.Write(ProtocolLogLevel.Warn,"RAID","Diregie route rejected: " + ex.Message,c.ConnectionId);
            await TrySend(c,0,488,Cn110RaidWave3.Notice("狄瑞吉攻坚路线资源或角色条件不满足。"),ct);
            return;
        }

        var leaderSeat = group.Members.First(m => m.Character == actor);
        var owner = new SpecialDungeonOwner(leaderSeat.Account,actor);
        var owners = group.Members.Select(m => new SpecialDungeonOwner(m.Account, m.Character)).ToArray();
        bool blockedR1750 = false;
        bool clearedR1750 = false;
        string? blockedNoticeR1796 = null;
        DiregieSingleRunR1740? restoredR1750 = RestoreDiregieSingleR1750(
            c, group, owner, owners, route, dialect, dedicatedSolo,
            out blockedR1750, out clearedR1750, out blockedNoticeR1796);
        if (blockedR1750)
        {
            await TrySend(c,0,488,Cn110RaidWave3.Notice(
                blockedNoticeR1796 ?? "检测到无法安全恢复的狄瑞吉进度；原进度已保留，请查看服务端 RAID 日志。"),ct);
            return;
        }
        if (restoredR1750 != null)
        {
            receipts.Add(replay,new Receipt(body,group.Key));
            if (!await PublishDiregieSoloStartR1778(c,group,body,ct)) return;
            if (clearedR1750)
                await CompleteDiregieSingleR1740(c,group,restoredR1750,ct);
            return;
        }
        if (!ReleaseDetachedCrossRaidRunsR1789(c, owners, Cn110DiregieSinglePlayableR1740.Content, out string? blockedCrossNoticeR1796))
        {
            await TrySend(c, 0, 488, Cn110RaidWave3.Notice(
                blockedCrossNoticeR1796 ?? "检测到其他攻坚战未完成的阶段进度，原进度已保留。请先完成原进度或输入 #raid abandon 明确放弃。"), ct);
            return;
        }
        string runId = Guid.NewGuid().ToString("N");
        byte[] ack = RaidVoteCn115.StartResponse();
        byte[] payload = BuildDiregiePayloadR1796(group, route, dialect, dedicatedSolo, owners);
        if (!PartyRunStoreR1729.BeginPartyRunR1729(owner,runId,
            Cn110DiregieSinglePlayableR1740.Content,Cn110DiregieSinglePlayableR1740.Rules,
            payload,body,ack,owners))
        {
            await TrySend(c,0,488,Cn110RaidWave3.Notice(
                "狄瑞吉运行存档冲突，本次未创建。"),ct);
            return;
        }
        var run = new DiregieSingleRunR1740(runId,owner,route,dialect) { DedicatedSoloR1789 = dedicatedSolo };
        try
        {
            raids.BindRun(c,runId);
            diregieSingleRunsR1740.Add(group.Key,run);
        }
        catch
        {
            foreach (var memberOwner in owners)
                PartyRunStoreR1729.AcknowledgePartyMemberR1725(memberOwner,runId,"cancelled",
                    Encoding.UTF8.GetBytes($"diregie-bind-failed:{runId}:{memberOwner.Character}"),[1]);
            throw;
        }
        log.Write(ProtocolLogLevel.Info,"RAID",
            $"Diregie run started id={runId} group={group.Key} dialect={dialect} stages={route.Length} dungeons=[{string.Join(",", route.Select(r => r.Id))}]",
            c.ConnectionId);
        receipts.Add(replay,new Receipt(body,group.Key));
        if (!await PublishDiregieSoloStartR1778(c,group,body,ct))
        {
            await RetainDiregieSingleR1762(c,group,run,"solo-start-projection-failed",ct);
            return;
        }
    }

    private async Task<bool> PublishDiregieSoloStartR1778(
        GameConnectionState c, Cn115RaidDirectory.Snapshot group,
        byte[] request, CancellationToken ct)
    {
        if (c.Session.SelectedCharacterId is not long actor || actor <= 0 || actor > ushort.MaxValue)
            return false;
        RaidCommandCn115.StartRequest start = RaidCommandCn115.ParseStart(request);
        var voteMembers = group.Members
            .Where(m => m.Character > 0 && m.Character <= ushort.MaxValue)
            .Select(m => new RaidVoteCn115.Member((ushort)m.Character, RaidVoteCn115.Ballot.Agree))
            .ToArray();
        if (voteMembers.Length == 0)
            voteMembers = [new RaidVoteCn115.Member((ushort)actor, RaidVoteCn115.Ballot.Agree)];
        byte[] vote = RaidVoteCn115.EncodeStart(voteMembers, complete: true, mode: start.NativeMode);

        byte[]? roster = projection != null ? RaidRosterCn115.EncodeFull(projection.Record(group,1,-1)) : null;
        // Publish raid roster, completed ballot, countdown and Diregie buffs to all active teammates.
        async Task<bool> SendStartToMember(GameConnectionState peer, bool isLeader)
        {
            if (roster != null && !await TrySend(peer,0,RaidCommandCn115.Roster,roster,ct)) return false;
            if (!await TrySend(peer,0,RaidVoteCn115.Open,vote,ct) ||
                !await TrySend(peer,0,RaidVoteCn115.Update,vote,ct)) return false;
            if (roster != null && !await TrySend(peer,0,RaidCommandCn115.Roster,roster,ct)) return false;
            if (!await TrySend(peer,0,RaidCommandCn115.State,RaidCommandCn115.EncodeState8(1,-1),ct) ||
                !await TrySend(peer,0,766,new byte[4],ct) ||
                !await TrySend(peer,0,RaidCommandCn115.Countdown,Array.Empty<byte>(),ct) ||
                !await TrySend(peer,0,DiregieRaidCn115.Buffs,DiregieNativeBootstrapR1780.Buffs(),ct))
                return false;
            if (isLeader && !await TrySend(peer,1,RaidCommandCn115.Start,RaidVoteCn115.StartResponse(),ct))
                return false;
            return true;
        }
        if (!await SendStartToMember(c, isLeader: true))
            return false;
        foreach (var member in group.Members)
        {
            if (member.Connection != null && member.Connection != c && member.Current &&
                !member.Connection.StreamBroken && !member.Connection.Disconnected.IsCancellationRequested)
            {
                await SendStartToMember(member.Connection, isLeader: false);
            }
        }
        if (!diregieSingleRunsR1740.TryGetValue(group.Key,out var run)) return false;
        // Arm both the legacy C12 fallback and the observed CN110 C166
        // countdown completion before publishing S11/S578.
        if (!run.NativeWorldProjectedR1780)
        {
            run.NativePartyPendingR1780 = true;
            run.NativeCountdownStartedAtR1786 = Clock.GetUtcNow();
            Schedule();
        }
        if (!await PublishDiregieNativePartyR1780(c,group,(ushort)actor,ct))
        {
            if (!run.NativeWorldProjectedR1780)
                run.NativePartyPendingR1780 = false;
            return false;
        }
        log.Write(ProtocolLogLevel.Info,"RAID",
            $"Diregie solo native bootstrap projected actor={actor} vote=complete mode={start.NativeMode}; awaiting C166 countdown completion",
            c.ConnectionId);
        // Keep a server-owned fallback running. The native client normally
        // sends C166 twice, but the second packet is not guaranteed after a
        // reconnect or a delayed channel transition.
        Schedule();
        return true;
    }

    private async Task<bool> EnterDiregieStageR1740(
        GameConnectionState c, DiregieSingleRunR1740 run, CancellationToken ct,
        bool includeTeammates = true)
    {
        if (run.Stage < 0 || run.Stage >= run.Route.Length) return false;
        QuestAdventureProfile profile = run.Route[run.Stage];
        bool anyEntered = false;
        if (c.Session.AccountId is long cAccount && c.Session.SelectedCharacterId is long cChar &&
            await adventure!.EnterMichaelaLobbyStageR1756(
                c, cAccount, cChar, run.Id, profile, ct))
        {
            if (c.QuestAdventure is { } enteredScene && enteredScene.MichaelaLobbyId == run.Id)
                run.RegisterStageScene(run.Stage, enteredScene);
            anyEntered = true;
            log.Write(ProtocolLogLevel.Info, "RAID",
                $"Diregie stage entered id={run.Id} dialect={run.Dialect} stage={run.Stage + 1}/{run.Route.Length} dungeon={profile.Id} actor={cChar}",
                c.ConnectionId);
        }
        if (!includeTeammates)
            return anyEntered;
        if (raids.FindRun(run.Id) is { } group)
        {
            foreach (var member in group.Members)
            {
                if (member.Connection == null || member.Connection == c || !member.Current ||
                    member.Connection.StreamBroken || member.Connection.Disconnected.IsCancellationRequested)
                    continue;
                if (await adventure!.EnterMichaelaLobbyStageR1756(
                    member.Connection, member.Account, member.Character, run.Id, profile, ct))
                {
                    if (member.Connection.QuestAdventure is { } mateScene && mateScene.MichaelaLobbyId == run.Id)
                        run.RegisterStageScene(run.Stage, mateScene);
                    anyEntered = true;
                }
            }
        }
        return anyEntered;
    }

    private async Task AbortDiregieSingleR1742(
        GameConnectionState c, Cn115RaidDirectory.Snapshot group,
        DiregieSingleRunR1740 run, string reason, CancellationToken ct)
    {
        if (PartyRunStoreR1729 != null)
        {
            foreach (var member in group.Members)
            {
                PartyRunStoreR1729.AcknowledgePartyMemberR1725(
                    new SpecialDungeonOwner(member.Account, member.Character), run.Id, "abandoned",
                    Encoding.UTF8.GetBytes($"diregie-abort:{run.Id}:{reason}:{member.Character}"), [1]);
            }
        }
        if (adventure != null)
        {
            foreach (var member in group.Members)
            {
                if (member.Connection != null && member.Connection.QuestAdventure?.MichaelaLobbyId == run.Id)
                    await adventure.ExitMichaelaLobby(member.Connection, member.Account, member.Character, run.Id, ct);
            }
        }
        raids.ReleaseRun(run.Id);
        diregieSingleRunsR1740.Remove(group.Key);
        log.Write(ProtocolLogLevel.Warn,"RAID",
            $"Diregie run aborted id={run.Id} reason={reason}",c.ConnectionId);
        byte[] notice = Cn110RaidWave3.Notice("狄瑞吉战区进入失败，本场已安全结束，可重新创建。");
        foreach (var member in group.Members)
        {
            if (member.Connection != null && member.Current && !member.Connection.StreamBroken)
                await TrySend(member.Connection, 0, 488, notice, ct);
        }
    }

    private async Task RetainDiregieSingleR1762(
        GameConnectionState c, Cn115RaidDirectory.Snapshot group,
        DiregieSingleRunR1740 run, string reason, CancellationToken ct)
    {
        // Stage-N clear was already committed.  A transient failure while
        // projecting stage N+1 must not convert that durable progress into an
        // abandoned run.  Drop only volatile ownership; R1750 restores the
        // first unfinished stage from its continuous clear receipts.
        if (adventure != null)
        {
            foreach (var member in group.Members)
            {
                if (member.Connection?.QuestAdventure?.MichaelaLobbyId != run.Id) continue;
                try
                {
                    await adventure.ExitMichaelaLobby(
                        member.Connection, member.Account, member.Character, run.Id, ct);
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException)
                {
                    log.Write(ProtocolLogLevel.Warn,"RAID",
                        $"Diregie retained run could not leave stale stage id={run.Id}: {ex.Message}",member.Connection.ConnectionId);
                }
            }
        }
        raids.ReleaseRun(run.Id);
        diregieSingleRunsR1740.Remove(group.Key);
        log.Write(ProtocolLogLevel.Warn,"RAID",
            $"Diregie single run retained id={run.Id} stage={run.Stage} reason={reason}",c.ConnectionId);
        byte[] notice = Cn110RaidWave3.Notice(
            "狄瑞吉下一阶段暂未装载，已保留通关进度；重新创建同一攻坚可继续。");
        foreach (var member in group.Members)
        {
            if (member.Connection != null && member.Current &&
                !member.Connection.Disconnected.IsCancellationRequested && !member.Connection.StreamBroken)
                await TrySend(member.Connection, 0, 488, notice, ct);
        }
    }

    private DiregieSingleRunR1740? OwnedDiregieSingleR1740(GameConnectionState c)
    {
        if (c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long actor || c.Disconnected.IsCancellationRequested) return null;
        Cn115RaidDirectory.Snapshot? group = raids.Find(c);
        if (group == null || !diregieSingleRunsR1740.TryGetValue(group.Key,out var run) ||
            group.RunId != run.Id || group.Options.Raid != PvfDiregieCatalog.RaidId ||
            !group.Members.Any(m => m.Connection == c && m.Account == account && m.Character == actor && m.Current) ||
            c.QuestAdventure?.MichaelaLobbyId != run.Id) return null;
        return run;
    }

    private async Task<bool> HandleDiregieSingleFieldR1740(
        GameConnectionState c, ushort op, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (frame.Length < 13 || c.Cn115KeyMaterial is not {Length:334} keys ||
            OwnedDiregieSingleR1740(c) is not { } run || c.QuestAdventure is not { } scene) return false;
        ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
        if (op is 2366 or 2368 or 2369 or 2370 or 2371 or 2468 or 2469 or 2470)
        {
            await TrySend(c, 1, op, [1], ct);
            return true;
        }
        if (op == 2367)
        {
            if (frame.Length is not (21 or 29) || PartyRunStoreR1729 == null) return true;
            if (!run.OwnsCurrentStageScene(scene)) return true;
            if (frame.Length == 29 && scene.Loaded) return true;
            byte[] request = Cn115PacketCipher.Transform(keys,2367,frame.Span[13..],false);
            if (request.Length == 16 && request.AsSpan(13).IndexOfAnyExcept((byte)0) >= 0) return true;
            var actorOwner = new SpecialDungeonOwner(c.Session.AccountId!.Value, c.Session.SelectedCharacterId!.Value);
            byte[] receiptPayload = request.Length >= 13 ? request.AsSpan(0, 13).ToArray() : request;
            if (scene.Loaded)
            {
                await TrySend(c, 1, 2367, [1], ct);
                return true;
            }
            if (PartyRunStoreR1729.AcknowledgePartyMemberR1725(actorOwner,run.Id,
                $"stage-{run.Stage}-c2367",receiptPayload,[1]))
                await TrySend(c,1,2367,[1],ct);
            return true;
        }
        if (op == 45)
        {
            if (frame.Length == 141 && run.OwnsCurrentStageScene(scene) && run.Requests.Accept(c.ConnectionId,sequence))
            {
                byte[] moveBody = Cn115PacketCipher.Transform(keys,45,frame.Span[13..],false);
                int prevRoom = scene.Room;
                await adventure!.MoveMichaelaField(c,scene,moveBody,ct);
                if (scene.Room != prevRoom && raids.Find(c) is { } group45)
                {
                    foreach (var teammate in group45.Members.Where(m => Current(m) && m.Connection != c &&
                        m.Connection!.QuestAdventure is { } ts && ts.MichaelaLobbyId == run.Id &&
                        run.OwnsCurrentStageScene(ts) &&
                        ts.Profile.Id == scene.Profile.Id && ts.Room == prevRoom))
                    {
                        var ts = teammate.Connection!.QuestAdventure!;
                        foreach (var record in ts.CurrentRoom.Map.Records)
                        {
                            ushort entityId = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6));
                            if (!ts.CurrentRoom.NonBlockingEntities.Contains(entityId))
                                ts.Dead.Add(entityId);
                        }
                        await adventure.MoveMichaelaField(teammate.Connection!, ts, moveBody, ct);
                    }
                }
            }
            return true;
        }
        if (op == 39)
        {
            if (!scene.Loaded || frame.Length < 101 || frame.Length > 525 || (frame.Length-13)%8 != 0) return true;
            if (!run.OwnsCurrentStageScene(scene) || scene.Clear) return true;
            ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(
                Cn115PacketCipher.Transform(keys,39,frame.Span[13..],false));
            QuestAdventureRoom room = scene.CurrentRoom;
            int recordIndex = Array.FindIndex(room.Map.Records, row => BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6)) == actor);
            if (!room.NonBlockingEntities.Contains(actor) && recordIndex >= 0 && scene.Dead.Add(actor))
            {
                await adventure!.LegionDeathAsync(c,actor,ct);
                if (raids.Find(c) is { } group39)
                {
                    foreach (var teammate in group39.Members.Where(m => Current(m) && m.Connection != c &&
                        m.Connection!.QuestAdventure is { } ts && ts.MichaelaLobbyId == run.Id &&
                        run.OwnsCurrentStageScene(ts) &&
                        ts.Profile.Id == scene.Profile.Id && ts.Room == scene.Room && !ts.Clear))
                    {
                        var ts = teammate.Connection!.QuestAdventure!;
                        ushort tsActor = recordIndex < ts.CurrentRoom.Map.Records.Length
                            ? BinaryPrimitives.ReadUInt16LittleEndian(ts.CurrentRoom.Map.Records[recordIndex].AsSpan(6))
                            : actor;
                        bool added = ts.Dead.Add(tsActor);
                        if (tsActor != actor) added |= ts.Dead.Add(actor);
                        if (!added) continue;
                        await adventure.LegionDeathAsync(teammate.Connection!, tsActor, ct);
                        await adventure.TryClearMichaelaFieldR1739(teammate.Connection!, ts, ct);
                    }
                }
            }
            bool wasClear = scene.Clear;
            await adventure!.TryClearMichaelaFieldR1739(c,scene,ct);
            if (!wasClear && scene.Clear && run.StageClearedAtR1789 == null)
            {
                run.StageClearedAtR1789 = Clock.GetUtcNow();
                Schedule();
            }
            return true;
        }
        if (op is 46 or 72)
        {
            if (scene.Clear && (run.OwnsCurrentStageScene(scene) || run.OwnsFinalStageScene(scene)) &&
                raids.Find(c) is { } clearGroup)
                await AdvanceDiregieClearedStageR1789Async(
                    c, clearGroup, run, Encoding.UTF8.GetBytes($"diregie-op-{op}:{run.Stage}"), ct);
            return true;
        }
        if (op == 42)
        {
            if (frame.Length != 13 || !run.Requests.Accept(c.ConnectionId,sequence)) return true;
            long leaveAccount = c.Session.AccountId!.Value;
            long leaveChar = c.Session.SelectedCharacterId!.Value;
            await adventure!.ExitMichaelaLobby(c,leaveAccount,leaveChar,run.Id,ct);
            Cn115RaidDirectory.Snapshot? leaveGroup = raids.Find(c);
            if (leaveGroup != null && !leaveGroup.Members.Any(m => m.Character != leaveChar && Current(m) && m.Connection?.QuestAdventure?.MichaelaLobbyId == run.Id))
            {
                // Prevent zombie Diregie run after retreat: cleanly release volatile run (retaining cleared stages if any).
                await RetainDiregieSingleR1762(c, leaveGroup, run, "member-retreat", ct);
            }
            return true;
        }
        return false;
    }

    private async Task<bool> HandleDiregieSingleMovieR1740(
        GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        Cn115RaidDirectory.Snapshot? group = raids.Find(c);
        if (group?.Options.Raid != PvfDiregieCatalog.RaidId ||
            !diregieSingleRunsR1740.TryGetValue(group.Key,out var run) || group.RunId != run.Id) return false;
        if (frame.Length != 21 || c.Cn115KeyMaterial is not {Length:334} keys ||
            c.QuestAdventure is not {Clear:true} scene || scene.MichaelaLobbyId != run.Id) return true;
        byte[] body = Cn115PacketCipher.Transform(keys,651,frame.Span[13..],false);
        if (body.Length != 8 || PartyRunStoreR1729 == null) return true;
        if (RaidResultCn115.ParseMovie(body) == 0)
        {
            await TrySend(c, 0, 586, Array.Empty<byte>(), ct);
            return true;
        }
        if (run.OwnsCurrentStageScene(scene) || run.OwnsFinalStageScene(scene))
            await AdvanceDiregieClearedStageR1789Async(c, group, run, body, ct);
        return true;
    }

    private async Task AdvanceDiregieClearedStageR1789Async(
        GameConnectionState c, Cn115RaidDirectory.Snapshot group,
        DiregieSingleRunR1740 run, byte[] receiptBody, CancellationToken ct)
    {
        if (PartyRunStoreR1729 == null || run.StageAdvancingR1789 ||
            c.Session.AccountId is not long actorAccount ||
            c.Session.SelectedCharacterId is not long actorChar ||
            c.QuestAdventure is not { Clear: true } scene || scene.MichaelaLobbyId != run.Id)
            return;
        if (run.Stage < run.Route.Length && !run.OwnsCurrentStageScene(scene))
            return;
        if (run.Stage >= run.Route.Length && !run.OwnsFinalStageScene(scene))
            return;

        bool EnsureStageClear(SpecialDungeonOwner memberOwner, int stage, byte[] receipt)
        {
            string stagePhase = $"stage-{stage}-clear";
            if (PartyRunStoreR1729.AcknowledgePartyMemberR1725(memberOwner, run.Id, stagePhase, receipt, [1]))
                return true;
            for (int s = 0; s <= stage; s++)
            {
                PartyRunStoreR1729.AcknowledgePartyMemberR1725(
                    memberOwner, run.Id, $"stage-{s}-c2367",
                    Encoding.UTF8.GetBytes($"diregie-stage-sync:{run.Id}:{s}:c2367:{memberOwner.Character}"), [1]);
                byte[] stageClearReceipt = s == stage
                    ? receipt
                    : Encoding.UTF8.GetBytes($"diregie-stage-sync:{run.Id}:{s}:clear:{memberOwner.Character}");
                PartyRunStoreR1729.AcknowledgePartyMemberR1725(
                    memberOwner, run.Id, $"stage-{s}-clear", stageClearReceipt, [1]);
            }
            try { return PartyRunStoreR1729.PartyCompletedStagesR1750(memberOwner, run.Id) > stage; }
            catch (InvalidDataException) { return false; }
        }

        bool EnsureFinalCleared(SpecialDungeonOwner memberOwner, byte[] receipt)
        {
            if (PartyRunStoreR1729.AcknowledgePartyMemberR1725(memberOwner, run.Id, "cleared", receipt, [1]))
                return true;
            PartyRunStoreR1729.AcknowledgePartyMemberR1725(
                memberOwner, run.Id, "loaded",
                Encoding.UTF8.GetBytes($"diregie-loaded-sync:{run.Id}:{memberOwner.Character}"), [1]);
            if (PartyRunStoreR1729.AcknowledgePartyMemberR1725(memberOwner, run.Id, "cleared", receipt, [1]))
                return true;
            return PartyRunStoreR1729.PartySnapshotR1725(memberOwner, run.Id)?
                .Members.SingleOrDefault(m => m.Owner == memberOwner)?.Cleared == true;
        }

        run.StageAdvancingR1789 = true;
        try
        {
            var actorOwner = new SpecialDungeonOwner(actorAccount, actorChar);
            if (run.Stage >= run.Route.Length)
            {
                if (EnsureFinalCleared(actorOwner, receiptBody))
                    await CompleteDiregieSingleR1740(c, group, run, ct);
                return;
            }
            int currentStage = run.Stage;
            if (!EnsureStageClear(actorOwner, currentStage, receiptBody))
                return;
            foreach (var member in group.Members)
            {
                if (member.Character == actorOwner.Character) continue;
                EnsureStageClear(new SpecialDungeonOwner(member.Account, member.Character), currentStage, receiptBody);
            }
            run.ClearCurrentStageScenes();
            run.StageClearedAtR1789 = null;
            run.Stage = currentStage + 1;
            if (run.Stage < run.Route.Length)
            {
                if (!await EnterDiregieStageR1740(c, run, ct))
                    await RetainDiregieSingleR1762(c, group, run, $"stage-{run.Stage}-entry-failed", ct);
                return;
            }
            if (!EnsureFinalCleared(actorOwner, receiptBody))
                return;
            foreach (var member in group.Members)
            {
                if (member.Character == actorOwner.Character) continue;
                EnsureFinalCleared(new SpecialDungeonOwner(member.Account, member.Character), receiptBody);
            }
            var toSettle = group.Members
                .Where(member => member.Connection != null && Current(member))
                .OrderBy(member => member.Connection == c ? 0 : 1)
                .ToArray();
            foreach (var member in toSettle)
                await CompleteDiregieSingleR1740(member.Connection!, group, run, ct);
        }
        finally
        {
            run.StageAdvancingR1789 = false;
        }
    }

    private async Task<bool> LeaveDiregieSingleR1740(
        GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var roster = raids.Find(c);
        if (roster?.Options.Raid != PvfDiregieCatalog.RaidId ||
            !diregieSingleRunsR1740.TryGetValue(roster.Key, out var run) || roster.RunId != run.Id)
            return false;
        if (frame.Length != 21 || c.Cn115KeyMaterial is not { Length: 334 } keys ||
            c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long actor)
            return true;
        ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
        var key = (c.ConnectionId, actor, seq);
        if (modernLeaves.ContainsKey(key)) return true;
        byte[] body = Cn115PacketCipher.Transform(keys, 657, frame.Span.Slice(13), false);
        if (BinaryPrimitives.ReadUInt16LittleEndian(body) != actor ||
            body.AsSpan(2).IndexOfAnyExcept((byte)0) >= 0 ||
            (c.QuestAdventure is { } scene && scene.MichaelaLobbyId != run.Id))
            return true;
        if (adventure == null) return true;
        await adventure.ExitMichaelaLobby(c, account, actor, run.Id, ct);
        var ack = new Cn110ModernRaidLeaveDeliveryR80(c, account, actor, body, roster.Key, roster.Options.Raid, run.Id);
        modernLeaves.Add(key, ack);
        PartyRunSnapshotR1725? snapAfter = null;
        if (PartyRunStoreR1729 != null)
        {
            var leavingOwner = new SpecialDungeonOwner(account, actor);
            PartyRunSnapshotR1725? snap = PartyRunStoreR1729.PartySnapshotR1725(leavingOwner, run.Id);
            PartyRunMemberR1725? memberSnap = snap?.Members.SingleOrDefault(m => m.Owner == leavingOwner);
            if (memberSnap is { Active: true, Cleared: false })
            {
                string phase = memberSnap.Loaded ? "abandoned" : "cancelled";
                PartyRunStoreR1729.AcknowledgePartyMemberR1725(leavingOwner, run.Id, phase,
                    Encoding.UTF8.GetBytes($"diregie-leave:{run.Id}:{actor}:{phase}"), [1]);
            }
            snapAfter = PartyRunStoreR1729.PartySnapshotR1725(leavingOwner, run.Id);
        }
        bool remainingActive = snapAfter != null
            ? !snapAfter.Closed && roster.Members.Any(m => m.Character != actor && Current(m) &&
                snapAfter.Members.Any(row => row.Owner.Character == m.Character && row.Active))
            : roster.Members.Any(m => m.Character != actor && Current(m));
        if (!remainingActive)
        {
            raids.ReleaseRun(run.Id);
            diregieSingleRunsR1740.Remove(roster.Key);
        }
        await RetryModernDepartures(ct);
        return true;
    }

    private async Task CompleteDiregieSingleR1740(
        GameConnectionState c, Cn115RaidDirectory.Snapshot group,
        DiregieSingleRunR1740 run, CancellationToken ct)
    {
        try { await CompleteDiregieSingleCoreR1751(c,group,run,ct); }
        catch (IOException ex)
        {
            log.Write(ProtocolLogLevel.Warn,"RAID",
                "Diregie settlement interrupted; durable presentation cursor retained: " + ex.Message,c.ConnectionId);
        }
        catch (OperationCanceledException ex) when (
            c.Disconnected.IsCancellationRequested || c.StreamBroken || ct.IsCancellationRequested)
        {
            log.Write(ProtocolLogLevel.Warn,"RAID",
                "Diregie settlement cancelled; durable presentation cursor retained: " + ex.Message,c.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
        {
            log.Write(ProtocolLogLevel.Warn,"RAID","Diregie settlement rejected: " + ex.Message,c.ConnectionId);
        }
    }
}

public sealed partial class Cn115QuestAdventure
{
    internal Func<GameConnectionState,ushort,ReadOnlyMemory<byte>,CancellationToken,Task<bool>>?
        DiregieSingleFieldRequestR1740 { get; set; }
}
