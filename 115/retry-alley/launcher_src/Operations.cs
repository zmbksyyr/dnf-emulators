using System.Globalization;
namespace Arad;

public partial class Shell
{
    async Task Activities()
    {
        var data = await Api("activities");
        var all = data.Rows("activities");
        var q = Input(null, 238);
        var state = Combo(146, "all|全部活动", "on|生效中", "off|未生效");
        var table = Table(all, "name:活动名称 id:编号:96 active:生效:70 region:地区:90 mode:模式:100 calendar:日历:70 revision:版本:74", 246);
        var title = Input(null, 226);
        var calendar = Check("在日历显示");
        var start = Input(null, 181);
        var end = Input(null, 181);
        var hint = T("选择一项活动，读取配置。", 13, "Muted");
        void FilterRows()
        {
            Fill(table, all.Where(i => (i.V("name") + i.V("code") + i.V("id")).Contains(q.Text.Trim(), StringComparison.OrdinalIgnoreCase) && (Key(state) == "all" || i.Yes("active") == (Key(state) == "on"))));
        }
        q.TextChanged += (_, _) => FilterRows();
        state.SelectionChanged += (_, _) => FilterRows();
        static string Stamp(long v) => v > 0 && v <= 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(v).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "";
        static long? Time(TextBox input)
        {
            if (string.IsNullOrWhiteSpace(input.Text))
                return null;
            if (!DateTimeOffset.TryParse(input.Text, out var date))
                throw new InvalidOperationException("时间格式示例：2026-10-01 06:00:00");
            return date.ToUnixTimeSeconds();
        }
        void Select()
        {
            if (table.SelectedItem is not Line row)
            {
                hint.Text = "请选择活动。";
                title.Clear();
                start.Clear();
                end.Clear();
                calendar.IsChecked = false;
                return;
            }
            var i = row.Value;
            title.Text = i.V("title");
            calendar.IsChecked = i.Yes("calendar");
            start.Text = Stamp(i.N("startsAt"));
            end.Text = Stamp(i.N("endsAt"));
            var window = i["localSeason"] ?? i["localWindow"];
            hint.Text = i.V("name") + "   /   " + i.V("hint", i.V("path")) + (window == null ? "" : "\n本地时间   " + Stamp(window.N("start")) + "  —  " + Stamp(window.N("end")));
        }
        table.SelectionChanged += (_, _) => Select();
        if (all.Length > 0)
        {
            table.SelectedIndex = Math.Max(0, Array.FindIndex(all, x => x.Yes("active")));
            table.ScrollIntoView(table.SelectedItem);
        }
        Task Set(string action, string label)
        {
            var item = Pick(table);
            var from = Time(start);
            var until = Time(end);
            if (action == "schedule" && (!from.HasValue || !until.HasValue || from >= until))
                throw new InvalidOperationException("请设置有效的开始与结束时间。");
            var change = new
            {
                id = item.N("id"),
                action,
                expectedRevision = item.N("revision"),
                title = string.IsNullOrEmpty(title.Text) ? null : title.Text,
                calendar = calendar.IsChecked == true,
                startsAt = from,
                endsAt = until
            };
            return Write(label + "：" + item.V("name"), "activities", new
            {
                changes = new[] { change },
                reason = "本地 GM 控制台操作"
            }, true, global: true);
        }
        Add(Card($"活动列表   ·   已生效 {all.Count(i => i.Yes("active"))} / {all.Length}", Flow(Field("名称、代号或 ID", q), Field("状态", state), Go("开启", () => Set("on", "开启"), "Primary"), Go("关闭", () => Set("off", "关闭")), Go("恢复默认", () => Set("reset", "恢复默认"))), table, Pad(hint, 0, 14)),
            Card("显示与时间", Flow(Field("显示标题", title), calendar, Go("保存显示", () => Set("display", "更新标题与日历")), Btn("查看完整信息", () => Detail("活动信息", Pick(table)))), Flow(Field("开始时间（本机时区）", start), Field("结束时间", end), Go("设置时间", () => Set("schedule", "保存活动时间"))), T("格式：年-月-日 时:分:秒。仅修改所选活动，未保存不会生效。", 13, "Muted")));
    }
    static Dictionary<string, string> Pairs(string pairs) => pairs.Split(' ').Select(s => s.Split(':')).ToDictionary(s => s[0], s => s[1]);
    async Task Drops()
    {
        var rates = await Api("drop-rates");
        var catalog = await Api("drop-catalog");
        var scopes = catalog is JsonArray ? catalog.Rows() : catalog.Rows("scopes");
        var group = Combo(188, "defaults|全局掉率", "traditionalHell|传统深渊", "normal105|105 普通副本");
        var ratesPanel = Stack();
        var fields = new Dictionary<string, TextBox>();
        var access = Pairs("ignoreDailyEntryLimits:忽略每日入场限制 ignoreWeeklyEntryLimits:忽略每周入场限制 ignoreRewardLimits:忽略奖励次数限制 freeEntryMaterials:免除入场材料 infiniteFatigue:无限疲劳").ToDictionary(k => k.Key, k => Check(k.Value, rates["access"].Yes(k.Key)));
        void Group()
        {
            ratesPanel.Children.Clear();
            fields.Clear();
            var controls = new List<FrameworkElement>();
            foreach (var (k, label) in Pairs("equipment:装备 material:材料 card:卡片 common:普通 uncommon:高级 rare:稀有 unique:神器 epic:史诗 chronicle:异界 legendary:传说 mythic:神话 primeval:太初"))
            {
                var t = Input(rates[Key(group)]?[k], 117);
                fields[k] = t;
                controls.Add(Field(label + " %", t));
            }
            ratesPanel.Children.Add(Flow(controls.ToArray()));
        }
        Group();
        group.SelectionChanged += (_, _) => Group();
        Task Save()
        {
            var copy = rates.DeepClone();
            copy[Key(group)] ??= new JsonObject();
            foreach (var (key, field) in fields)
            {
                if (string.IsNullOrWhiteSpace(field.Text))
                {
                    copy[Key(group)]![key] = null;
                    continue;
                }
                if (!decimal.TryParse(field.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || number < 0 || number > 100)
                    throw new InvalidOperationException("掉率必须介于 0 和 100 之间。");
                copy[Key(group)]![key] = number;
            }
            copy["access"] ??= new JsonObject();
            foreach (var (key, c) in access)
                copy["access"]![key] = c.IsChecked == true;
            return Write("更新" + group.SelectedItem + "与单机准入设置。", "drop-rates", copy, true, global: true);
        }
        var q = Input(null, 168);
        var scope = Combo(318);
        var diff = Input(0, 68);
        var monster = Input(0, 118);
        var items = Check("列出物品", true);
        var index = scopes.Select(i => (i, key: i.V("name") + i.V("key") + string.Join(' ', i.Rows("regions").Select(r => r.V("name"))))).ToArray();
        void Filter()
        {
            SetOptions(scope, index.Where(t => t.key.Contains(q.Text.Trim(), StringComparison.OrdinalIgnoreCase)).Select(t => new Opt(t.i.V("key"), t.i.V("name") + "  ·  " + t.i.V("key"), t.i)));
        }
        Filter();
        q.TextChanged += (_, _) => Filter();
        async Task PreviewDrop()
        {
            var s = Pick(scope);
            var result = await Api("drop-preview", new
            {
                scope = Key(scope),
                dungeonId = s.Rows("members").FirstOrDefault().N("dungeonId"),
                difficulty = Num(diff, 0, 255),
                monster = Num(monster),
                mode = 1,
                includeItems = items.IsChecked == true
            });
            Detail("掉落预览", result);
        }
        Add(Card("掉率设置", Flow(Field("配置类别", group), T("数值为百分比，留空沿用 PVF。切换类别前请先保存。", 13, "Muted")), ratesPanel), Card("单机准入", Flow(access.Values.ToArray()), Flow(Go("保存掉率与准入", Save, "Primary"))), Card("掉落预览", Flow(Field("搜索副本或区域", q), Field("目录范围", scope)), Flow(Field("难度", diff), Field("怪物 ID", monster), items, Go("预览", PreviewDrop), Go("查看区域", async () => Detail("区域目录", await Api("drop-regions"))))));
    }
    async Task Rules()
    {
        const string path = "dungeon-difficulty/rules/";
        var data = await Api(path + "state");
        var state = data["state"]!;
        var rules = state.Rows("rules").Select(i => i.DeepClone()).ToList();
        var grid = Table(rules, "name:规则 enabled:启用:76 mode:范围:110 dungeonIds:副本ID percent:生命值%:102", 242, (i, k) => k == "mode" ? i.V(k) == "levels" ? "等级区间" : "指定副本" : i.Label(k));
        var pending = T("先列规则优先。编辑完成后请保存整组规则。", 13, "Muted");
        void Refill()
        {
            Fill(grid, rules);
            pending.Text = "有未保存的更改，离开页面将丢弃。";
            pending.Foreground = B("Gold");
        }
        void Edit(bool create)
        {
            var rule = create ? JsonSerializer.SerializeToNode(new
            {
                id = Guid.NewGuid(),
                name = "单机规则",
                enabled = true,
                mode = "levels",
                minLevel = 1,
                maxLevel = 90,
                percent = 100,
                maxRows = 100,
                hpMode = "pvf",
                rowsMode = "pvf",
                reviveMode = "pvf",
                reviveLimit = 3,
                potionMode = "pvf",
                potionLimit = 5
            })! : Pick(grid);
            var changes = rule.DeepClone();
            var apply = new List<Action>();
            var form = Stack();
            FrameworkElement Number(string k, string label, long min, long max, long def = 0)
            {
                var field = Input(rule.N(k, def), 107);
                apply.Add(() => changes[k] = Num(field, min, max));
                return Field(label, field);
            }
            FrameworkElement Mode(string k, string label, bool disable = false)
            {
                var pick = Combo(129, disable ? ["pvf|PVF 默认", "custom|自定义", "disabled|禁用"] : ["pvf|PVF 默认", "custom|自定义"]);
                pick.SelectedValue = rule.V(k, "pvf");
                apply.Add(() => changes[k] = Key(pick));
                return Field(label, pick);
            }
            FrameworkElement Ids(string k, string label)
            {
                var f = Input(string.Join(',', rule.Rows(k)), 306);
                apply.Add(() => changes[k] = JsonSerializer.SerializeToNode(f.Text.Split([',', '，', ' ', ';'], StringSplitOptions.RemoveEmptyEntries).Select(x => Num(x)).Distinct().ToArray()));
                return Field(label, f);
            }
            var name = Input(rule["name"], 202);
            var enabled = Check("启用", rule.Yes("enabled"));
            var mode = Combo(130, "levels|等级区间", "selected|指定副本");
            mode.SelectedValue = rule.V("mode");
            form.Children.Add(Flow(Field("名称", name), enabled, Field("适用范围", mode), Number("minLevel", "最低等级", 1, 150), Number("maxLevel", "最高等级", 1, 150)));
            form.Children.Add(Flow(Ids("dungeonIds", "副本 ID（逗号分隔）"), Ids("excludedIds", "排除 ID")));
            form.Children.Add(Flow(Mode("rowsMode", "血条数"), Number("maxRows", "最大血条数", 1, 100000), Number("bossHpBar", "领主血条", 0, 255), Number("smallHpBar", "普通怪血条", 0, 255)));
            form.Children.Add(Flow(Mode("reviveMode", "复活额度", true), Number("reviveLimit", "复活次数", 0, 999), Mode("potionMode", "恢复药额度", true), Number("potionLimit", "恢复药次数", 0, 999)));
            var controls = new List<FrameworkElement>();
            foreach (var (k, label) in Pairs("percent:生命值 attackPercent:攻击力 attackSpeedPercent:攻击速度 moveSpeedPercent:移动速度 defensePercent:防御力 attackWaitPercent:攻击等待 sightPercent:视野 warlikePercent:好战性 skillCooldownPercent:技能冷却 bossAttackWaitPercent:领主攻击等待 bossSightPercent:领主视野 bossWarlikePercent:领主好战性 bossSkillCooldownPercent:领主技能冷却 hitRecoveryPercent:硬直恢复 hitResistancePercent:硬直抗性 hitResistanceIncreaseTimePercent:硬直抗性增加时间 hitResistanceDecreaseTimePercent:硬直抗性减少时间 bossHitRecoveryPercent:领主硬直恢复 bossHitResistancePercent:领主硬直抗性 bossHitResistanceIncreaseTimePercent:领主硬直抗性增加时间 bossHitResistanceDecreaseTimePercent:领主硬直抗性减少时间"))
            {
                var key = k == "percent" ? "hpMode" : k.Replace("Percent", "Mode");
                controls.Add(Pad(Row(Mode(key, label), Pad(Number(k, "百分比", 1, 100000, 100), 7)), 0, 0, 15));
            }
            form.Children.Add(Flow(controls.ToArray()));
            form.Children.Add(Go("应用到待保存规则", () => { foreach (var op in apply) op(); if (name.Text.Trim() == "" || changes.N("minLevel") > changes.N("maxLevel")) throw new InvalidOperationException("检查名称和等级范围。"); changes["name"] = name.Text.Trim(); changes["enabled"] = enabled.IsChecked == true; changes["mode"] = Key(mode); if (create) rules.Add(changes); else rules[rules.IndexOf(rule)] = changes; Refill(); Dismiss(); return Task.CompletedTask; }, "Primary"));
            Modal(create ? "新增规则" : "编辑规则", form, 800);
        }
        async Task Export()
        {
            var f = new Microsoft.Win32.SaveFileDialog { FileName = "cn115-dungeon-policies.bin", Filter = "策略包|*.bin" };
            if (f.ShowDialog(this) != true)
                return;
            var bytes = await http.GetByteArrayAsync(path + "policies", lifetime.Token);
            await File.WriteAllBytesAsync(f.FileName, bytes);
            Status("策略包已保存。");
        }
        void Move(int delta)
        {
            var i = rules.IndexOf(Pick(grid));
            if (i + delta < 0 || i + delta >= rules.Count)
                return;
            (rules[i], rules[i + delta]) = (rules[i + delta], rules[i]);
            Refill();
            grid.SelectedIndex = i + delta;
        }
        Add(Card("规则优先级", Flow(Btn("新增规则", () => Edit(true)), Btn("编辑所选", () => Edit(false)), Btn("上移", () => Move(-1)), Btn("下移", () => Move(1)), Btn("移除所选", () => { rules.Remove(Pick(grid)); Refill(); })), grid, Pad(pending, 0, 12, 0, 12), Flow(Go("保存规则组", () => Write($"以当前 {rules.Count} 条规则更新全组副本配置。", path + "state", new { revision = state["revision"], catalogVersion = state["catalogVersion"], rules }, true, global: true), "Primary"), Go("下载策略包", Export), Go("副本目录", async () => Detail("副本目录", await Api(path + "catalog"))), Go("详细目录", async () => Detail("详细目录", await Api(path + "details")))), T(data.V("runtimeNote"), 13, "Muted")));
    }
}
