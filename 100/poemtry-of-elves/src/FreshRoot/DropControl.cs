using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// 副本掉落收益配置（GM 掉落管理）：整份快照存 PostgreSQL fresh_drops 单行。
// 当前已接入风暴航路、智慧的引导、裂缝注视者、终末的引导；后续新增副本在 Catalog 追加定义并在对应掉落逻辑读取即可，
// GM 页面按 Catalog 元数据自动渲染表单。
public sealed class DropControl
{
    public sealed record Field(string Key, string Label, string Group, int Min, int Max, int Default, string Hint = "");
    public sealed record Dungeon(string Key, string Name, string Description, Field[] Fields, (string Min, string Max)[] Ranges);

    public static readonly Dungeon Storm = new("storm", "风暴航路",
        "只影响风暴航路的刷图掉落与通关结算；保存后下一次击杀 / 下一次通关立即生效，无需重启服务端或重新登录。",
        new[]
        {
            new Field("killBossGoldMin", "Boss / 精英怪金币最小", "刷图金币", 0, 1_000_000, 900),
            new Field("killBossGoldMax", "Boss / 精英怪金币最大", "刷图金币", 0, 1_000_000, 1500),
            new Field("killNormalGoldChance", "普通怪金币概率（%）", "刷图金币", 0, 100, 20, "0~100，未触发时不掉金币"),
            new Field("killNormalGoldMin", "普通怪金币最小", "刷图金币", 0, 1_000_000, 180),
            new Field("killNormalGoldMax", "普通怪金币最大", "刷图金币", 0, 1_000_000, 360),
            new Field("eliteOreCount", "堇青石数量（精英怪）", "刷图材料", 0, 10_000, 1, "每只精英怪掉落数量；道具 10312876"),
            new Field("hiddenBossOreCount", "堇青石额外数量（隐藏路线 Boss）", "刷图材料", 0, 10_000, 1, "隐藏路线 Boss 额外掉落数量；道具 10312876"),
            new Field("stoneChance", "时间引导石掉率（%）", "刷图材料", 0, 100, 80, "Boss 击杀时掉落概率"),
            new Field("stoneCount", "时间引导石数量", "刷图材料", 0, 10_000, 1, "Boss 触发掉落时数量；道具 10312874"),
            new Field("clearRateMin", "通关结算金币系数最小", "通关结算金币", 0, 1_000_000, 170, "通关金币 = 角色等级 × 系数（100 级默认 17000~23000）"),
            new Field("clearRateMax", "通关结算金币系数最大", "通关结算金币", 0, 1_000_000, 230),
        },
        new[] { ("killBossGoldMin", "killBossGoldMax"), ("killNormalGoldMin", "killNormalGoldMax"), ("clearRateMin", "clearRateMax") });

    public static readonly Dungeon Wisdom = new("wisdom", "智慧的引导",
        "只影响智慧的引导的史诗/神话爆率；均为万分比（1300 = 13%，7 = 0.07%）。史诗概率指每局至少 1 件史诗（含金色柱子 10%）；保存后下一局进图生效，无需重启服务端或重新登录。",
        new[]
        {
            new Field("epicWeight", "史诗概率（万分比）", "装备概率", 1, 10_000, 1300, "万分比：1300 = 13%；每局至少 1 件史诗（含金色柱子 10%）"),
            new Field("mythicWeight", "神话概率（万分比）", "装备概率", 0, 8_999, 7, "万分比：7 = 0.07%（万分之七）；金色柱子固定 10%，最高 8999"),
        },
        Array.Empty<(string, string)>());

    public static readonly Dungeon Watcher = new("watcher", "裂缝注视者",
        "只影响裂缝注视者的史诗/神话爆率；均为万分比（1300 = 13%，7 = 0.07%）。史诗概率指每局至少 1 件史诗（含金色柱子 10%）；保存后下一次清 Boss 房生成掉落前生效，无需重启服务端或重新登录。",
        new[]
        {
            new Field("epicWeight", "史诗概率（万分比）", "装备概率", 1, 10_000, 1300, "万分比：1300 = 13%；每局至少 1 件史诗（含金色柱子 10%）"),
            new Field("mythicWeight", "神话概率（万分比）", "装备概率", 0, 8_999, 7, "万分比：7 = 0.07%（万分之七）；金色柱子固定 10%，最高 8999"),
        },
        Array.Empty<(string, string)>());

    public static readonly Dungeon EndGuide = new("endguide", "终末的引导",
        "影响终末的引导神话概率与黄标房间“凝结的终末之气息”掉落的时间引导石数量；神话概率为万分比（7 = 0.07%），每局仍保底 1 件史诗，触发神话时额外掉落 1 件神话；保存后下一次通关 / 破坏石头立即生效，无需重启服务端或重新登录。",
        new[]
        {
            new Field("mythicWeight", "神话概率（万分比）", "装备概率", 0, 10_000, 7, "万分比：7 = 0.07%（万分之七）；保底 1 件史诗不变，触发时额外获得 1 件神话"),
            new Field("stoneMin", "单个石头时间引导石最小", "黄标房间掉落", 0, 10_000, 7, "每个黄标房间 1 只；两间合计 2 倍；0 表示不掉落"),
            new Field("stoneMax", "单个石头时间引导石最大", "黄标房间掉落", 0, 10_000, 11, "与最小值相同即固定数量；道具 10312874"),
        },
        new[] { ("stoneMin", "stoneMax") });

    public static readonly Dungeon[] Catalog = { Storm, Wisdom, Watcher, EndGuide };

    private static readonly Dictionary<string, Dictionary<string, int>> Defaults = Catalog.ToDictionary(
        d => d.Key, d => d.Fields.ToDictionary(f => f.Key, f => f.Default));

    private readonly object _gate = new();
    private readonly CharStore _store;
    private readonly FileLog _log;
    private Snapshot _state;

    public sealed record Snapshot(long Revision, Dictionary<string, Dictionary<string, int>> Values)
    {
        public int Value(string dungeon, string field)
        {
            if (Values != null && Values.TryGetValue(dungeon, out var map) && map != null && map.TryGetValue(field, out int value)) return value;
            return DropControl.DefaultValue(dungeon, field);
        }
    }

    public static int DefaultValue(string dungeon, string field)
    {
        if (Defaults.TryGetValue(dungeon, out var map) && map.TryGetValue(field, out int value)) return value;
        throw new InvalidDataException($"未知的掉落配置项：{dungeon}.{field}");
    }

    public DropControl(CharStore store, FileLog log)
    {
        _store = store;
        _log = log;
        _state = Normalize(_store.LoadDropsSnapshot() ?? new Snapshot(0, new Dictionary<string, Dictionary<string, int>>()));
    }

    public Snapshot Read()
    {
        lock (_gate) return _state with { Values = Copy(_state.Values) };
    }

    public Snapshot Reload()
    {
        lock (_gate)
        {
            _state = Normalize(_store.LoadDropsSnapshot() ?? new Snapshot(0, new Dictionary<string, Dictionary<string, int>>()));
            _log.Write($"drops reloaded revision={_state.Revision} dungeons={string.Join(",", _state.Values.Keys)}");
            return Read();
        }
    }

    public Snapshot Update(long revision, Dictionary<string, Dictionary<string, int>> changes)
    {
        lock (_gate)
        {
            if (revision != _state.Revision) throw new InvalidDataException("掉落设置已被其他操作修改，请刷新后重试");
            if (changes == null) throw new InvalidDataException("缺少掉落设置内容");
            var values = Copy(_state.Values);
            foreach (var dungeon in changes)
            {
                var def = Catalog.FirstOrDefault(d => d.Key == dungeon.Key) ?? throw new InvalidDataException("未知的掉落配置副本：" + dungeon.Key);
                if (dungeon.Value == null) throw new InvalidDataException("掉落设置内容无效：" + dungeon.Key);
                var map = values.TryGetValue(def.Key, out var existing) ? existing : values[def.Key] = new Dictionary<string, int>();
                foreach (var pair in dungeon.Value)
                {
                    var field = def.Fields.FirstOrDefault(f => f.Key == pair.Key) ?? throw new InvalidDataException($"未知的掉落配置项：{def.Key}.{pair.Key}");
                    if (pair.Value < field.Min || pair.Value > field.Max)
                        throw new InvalidDataException($"{def.Name} · {field.Label} 需在 {field.Min}~{field.Max} 之间");
                    map[field.Key] = pair.Value;
                }
            }
            ValidateRanges(values);
            var next = new Snapshot(checked(_state.Revision + 1), values);
            if (!_store.TrySaveDropsSnapshot(next, revision)) throw new InvalidDataException("掉落设置已被其他操作修改，请刷新后重试");
            _state = next;
            _log.Write($"drops updated revision={next.Revision}");
            return Read();
        }
    }

    public static object Status(Snapshot snapshot) => new
    {
        snapshot.Revision,
        Dungeons = Catalog.Select(d => new
        {
            d.Key,
            d.Name,
            d.Description,
            Fields = d.Fields.Select(f => new { f.Key, f.Label, f.Group, f.Min, f.Max, f.Default, f.Hint }),
            d.Ranges
        }).ToArray(),
        snapshot.Values
    };

    private static Dictionary<string, Dictionary<string, int>> Copy(Dictionary<string, Dictionary<string, int>> values) =>
        values.ToDictionary(kv => kv.Key, kv => new Dictionary<string, int>(kv.Value));

    private static Snapshot Normalize(Snapshot state)
    {
        var values = new Dictionary<string, Dictionary<string, int>>();
        foreach (var def in Catalog)
        {
            var stored = state.Values != null && state.Values.TryGetValue(def.Key, out var s) && s != null ? s : new Dictionary<string, int>();
            var dst = new Dictionary<string, int>();
            foreach (var field in def.Fields)
                dst[field.Key] = stored.TryGetValue(field.Key, out int v) && v >= field.Min && v <= field.Max ? v : field.Default;
            values[def.Key] = dst;
        }
        // 历史/手改数据里若最小值大于最大值，这一对回退默认值，保证服务能正常启动。
        foreach (var def in Catalog)
            foreach (var (minKey, maxKey) in def.Ranges)
                if (values[def.Key][minKey] > values[def.Key][maxKey])
                {
                    values[def.Key][minKey] = DefaultValue(def.Key, minKey);
                    values[def.Key][maxKey] = DefaultValue(def.Key, maxKey);
                }
        // 史诗/神话概率组合不满足现有抽取公式（如低于金色柱子概率）时回退默认，避免运行时进图抛错。
        foreach (var def in new[] { Wisdom, Watcher })
        {
            var map = values[def.Key];
            try { DungeonRewards.ValidateWisdomRates(map["epicWeight"], map["mythicWeight"]); }
            catch (InvalidDataException)
            {
                map["epicWeight"] = DefaultValue(def.Key, "epicWeight");
                map["mythicWeight"] = DefaultValue(def.Key, "mythicWeight");
            }
        }
        return state with { Values = values };
    }

    private static void ValidateRanges(Dictionary<string, Dictionary<string, int>> values)
    {
        foreach (var def in Catalog)
        {
            var map = values[def.Key];
            foreach (var (minKey, maxKey) in def.Ranges)
                if (map[minKey] > map[maxKey])
                {
                    string minLabel = def.Fields.First(f => f.Key == minKey).Label, maxLabel = def.Fields.First(f => f.Key == maxKey).Label;
                    throw new InvalidDataException($"{def.Name} · {minLabel} 不能大于 {maxLabel}");
                }
        }
        foreach (var def in new[] { Wisdom, Watcher })
        {
            var map = values[def.Key];
            try { DungeonRewards.ValidateWisdomRates(map["epicWeight"], map["mythicWeight"]); }
            catch (InvalidDataException ex) { throw new InvalidDataException($"{def.Name}：{ex.Message}"); }
        }
    }
}