namespace Arad;

public partial class Shell
{
    async Task Storage()
    {
        var data = await Api(Ac + "/cargo?characterId=" + C);
        if (data.N("account") != A || data.N("character") != C)
            throw new InvalidOperationException("仓库归属不一致，请刷新。");
        var rows = data.Rows("rows");
        string[] places = ["2|个人金库一", "49|个人金库二", "12|账号金库", "0|角色背包", "7|宠物背包"];
        var space = Combo(154, places);
        var size = Combo(126);
        var grid = Table([], "name:物品名称 item:物品ID:116 slot:位置:78 count:数量:88 instance:实例:115", 222);
        int Capacity() => (int)data.N(Key(space) switch
        {
            "2" => "firstCapacity",
            "49" => "secondCapacity",
            "12" => "accountCapacity",
            _ => ""
        });
        var sort = Go("按物品整理", () => { var used = rows.Where(i => i.N("space") == Num(space)).OrderBy(i => i.N("item")).ThenBy(i => i.N("slot")).Select(i => (int)i.N("slot")).ToArray(); return Save("sort", "重新排列" + space.SelectedItem + "的物品？", new { space = Num(space), permutation = used.Concat(Enumerable.Range(0, Capacity()).Except(used)).ToArray() }); });
        var resize = Go("修改容量", () => Save("capacity", $"将{space.SelectedItem}容量改为 {Key(size)} 格。", new { space = Num(space), capacity = Num(size) }));
        void Update()
        {
            Fill(grid, rows.Where(i => i.N("space") == Num(space)));
            var tiers = Key(space) == "12" ? data.Rows("accountTiers").Select(i => i.V("capacity")).Prepend("0") : data.Rows("personalTiers").Select(i => i.ToString());
            SetOptions(size, tiers.Distinct().Select(x => new Opt(x, x + " 格")), Capacity().ToString());
            resize.IsEnabled = size.IsEnabled = sort.IsEnabled = Key(space) is "2" or "49" or "12";
        }
        space.SelectionChanged += (_, _) => Update();
        Update();
        Task Save(string action, string label, object args)
        {
            var body = JsonSerializer.SerializeToNode(args)!.AsObject();
            body["characterId"] = C;
            body["revision"] = data["revision"]!.DeepClone();
            return Write(label, Ac + "/cargo/" + action, body, receipt: true);
        }
        var target = Combo(146, places);
        target.SelectedValue = "0";
        var slot = Input(null, 88);
        var count = Input(1, 88);
        var gold = Input(null, 156);
        Task Move()
        {
            var from = Pick(grid);
            var bag = Num(target);
            var to = Num(slot);
            var dst = rows.FirstOrDefault(x => x.N("space") == bag && x.N("slot") == to);
            return Save("move", $"移动 {from.V("name")} × {count.Text} 至 {target.SelectedItem} 第 {to} 格。", new
            {
                move = new
                {
                    bag = from.N("space"),
                    slot = from.N("slot"),
                    item = from.N("item"),
                    count = Num(count, 1),
                    otherBag = bag,
                    otherSlot = to,
                    otherItem = dst.N("item"),
                    appearanceFlag = 0
                }
            });
        }
        Task Gold(bool deposit) => Save("gold", (deposit ? "存入" : "取出") + gold.Text + " 金币。", new
        {
            amount = Num(gold, 1),
            deposit
        });
        Add(Card($"个人金库   {data.V("firstCapacity")} / {data.V("secondCapacity")} 格     ·     账号金库   {data.V("accountCapacity")} 格", Flow(Field("选择来源", space), Field("金库容量", size), resize, sort), grid, Pad(Flow(Field("移动至", target), Field("目标格", slot), Field("数量", count), Go("移动所选", Move, "Primary")), 0, 15)), Card("金币存取", T($"金库  {Money(data, "accountGold")}      /      角色  {Money(data, "characterGold")}", 15, "Gold"), Pad(Flow(Field("操作金额", gold), Go("存入", () => Gold(true)), Go("取出", () => Gold(false))), 0, 13)));
    }
    async Task Social()
    {
        var cat = await Api("social/catalog");
        var data = await Api(Ch + "/social?accountId=" + A);
        var mood = Combo(227);
        SetOptions(mood, cat.Rows("moods").Select(m => new Opt(m.V("id"), m.V("id") + "  " + m.V("key"))), data["mood"].V("mood"));
        var list = Input(string.Join(Environment.NewLine, data.Rows("shortcuts").Select(r => r.V("text"))), double.NaN);
        list.AcceptsReturn = true;
        list.Height = 142;
        list.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        list.VerticalContentAlignment = VerticalAlignment.Top;
        var peer = Input(null, 160);
        Task Block(bool on) => Write((on ? "屏蔽" : "取消屏蔽") + "账号 #" + peer.Text, Ch + "/blacklist", new
        {
            accountId = A,
            peerAccountId = Num(peer, 1, long.MaxValue),
            blocked = on
        }, true);
        Add(Card("心情状态", Flow(Field("心情", mood), Go("保存心情", () => Write("更新心情为 " + mood.SelectedItem, Ch + "/mood", new { accountId = A, mood = Num(mood) }, true))), T(cat.V("policy"), 13, "Muted")),
            Card("快捷聊天", Field($"每行一条，最多 {cat.V("maxShortcuts")} 条", list), Pad(Flow(Go("保存快捷语", () => Write("替换当前角色的快捷聊天。", Ch + "/chat-shortcuts", new { accountId = A, entries = list.Text.Replace("\r", "").Split('\n').Where(x => !string.IsNullOrWhiteSpace(x)).Select((text, slot) => new { slot, text }).ToArray() }, true), "Primary")), 0, 12)),
            Card("黑名单", Flow(Field("对方账号 ID", peer), Go("加入", () => Block(true)), Go("移除", () => Block(false)), Btn("社交记录", () => Detail("社交记录", data["social"])))));
    }
    async Task Avatar()
    {
        var path = Ch + "/avatar-policy";
        var data = await Api(path + "?accountId=" + A);
        var source = Combo(348);
        SetOptions(source, data.Rows("avatars").Select(i => new Opt(i.V("instance"), $"实例 {i.V("instance")}   ·   {i.V("item")}   /   槽 {i["address"].V("slot")}")));
        var kind = Combo(260, "unique|独特升级   ·   12 个材料", "class|当前职业同品质转换   ·   1 个材料");
        var target = Combo(360);
        void Clear() => SetOptions(target, []);
        source.SelectionChanged += (_, _) => Clear();
        kind.SelectionChanged += (_, _) => Clear();
        async Task Query()
        {
            Clear();
            var rows = (await Api(path + $"/candidates?accountId={A}&instance={Num(source, 1, long.MaxValue)}&mode={Key(kind)}")).Rows();
            SetOptions(target, rows.Select(x => new Opt(x.V("item"), x.V("item") + "   " + Translate(x.V("type")) + "   ·   品质 " + x.V("grade"))));
            Status($"找到 {rows.Length} 个可用产物。");
        }
        Add(Card("装扮转换", Pad(T(data.V("policy"), 14, "Muted"), 0, 0, 0, 18), Flow(Field("源装扮", source), Field("转换规则", kind), Go("查询产物", Query)), Flow(Field("目标产物", target), Go("查看产物", () => PreviewItem(Num(target, 1))), Go("确认转换", () => Write($"消耗 {source.SelectedItem} 及对应材料，生成 {target.SelectedItem}。", path, new { accountId = A, instance = Num(source, 1, long.MaxValue), targetItem = Num(target, 1), mode = Key(kind) }, receipt: true), "Primary")), T(source.Items.Count == 0 ? "角色当前没有可转换装扮。" : "切换源装扮或规则后，请重新查询产物。", 13, "Muted")));
    }
    async Task Advanced()
    {
        var cat = await Api("tool/weiyang/catalog");
        var key = Input();
        var qty = Input(1, 97);
        var kind = Combo(154, "compass|司南", "real|辟邪玉", "virtual|虚拟辟邪玉");
        var item = Combo(345);
        var count = Input(1, 80);
        var options = Stack();
        var fields = new List<(ComboBox choice, TextBox? value)>();
        var extra = new List<(CheckBox control, long id)>();
        bool IsCompass() => Key(kind) == "compass";
        void Fields()
        {
            options.Children.Clear();
            fields.Clear();
            extra.Clear();
            if (item.SelectedIndex < 0)
                return;
            var def = Pick(item);
            var compass = IsCompass();
            var legal = def.Rows("groups").SelectMany(a => a.Rows()).Select(i => i.ToString()).ToHashSet();
            var colors = def.Rows("colors");
            var n = def.N(compass ? "optionCount" : "options");
            for (int i = 0; i < n; i++)
            {
                var choice = Combo(400);
                var pool = compass ? cat.Rows("compassOptions").Where(v => legal.Contains(v.V("id"))) : cat.Rows("oddOptions").Where(v => v.V("color") == colors.ElementAtOrDefault(i)?.ToString());
                SetOptions(choice, pool.Select(x => new Opt(x.V("id"), x.V("label", x.V("id")), x)));
                var value = Input(null, 96);
                var range = T("", 12, "Muted");
                void Update()
                {
                    if (choice.SelectedIndex < 0)
                        return;
                    var v = Pick(choice);
                    value.Text = v.V("maximum");
                    range.Text = v.V("minimum") + " – " + v.V("maximum");
                }
                if (compass && i < choice.Items.Count)
                    choice.SelectedIndex = i;
                if (!compass)
                {
                    choice.SelectionChanged += (_, _) => Update();
                    Update();
                }
                fields.Add((choice, compass ? null : value));
                var label = Field("词条 " + (i + 1), choice);
                options.Children.Add(compass ? Flow(label) : Flow(label, Field("数值", value), range));
            }
            if (compass)
            {
                var valid = def.Rows("additional").Select(x => x.ToString()).ToHashSet();
                foreach (var v in cat.Rows("compassOptions").Where(v => valid.Contains(v.V("id"))))
                    extra.Add((Check(v.V("label")), v.N("id")));
                if (extra.Count > 0)
                    options.Children.Add(Field("附加效果", Flow(extra.Select(p => p.control).ToArray())));
            }
        }
        void Reload()
        {
            var pool = IsCompass() ? cat.Rows("compasses") : cat.Rows("odds").Where(i => i.V("kind") == Key(kind));
            SetOptions(item, pool.Select(i => new Opt(i.V("item") + ":" + i.V("trade"), i.V("name") + "  ·  " + i.V("item") + "   " + i.V("trade"), i)));
            Fields();
        }
        kind.SelectionChanged += (_, _) => Reload();
        item.SelectionChanged += (_, _) => Fields();
        Reload();
        Task Send()
        {
            var def = Pick(item);
            var compass = IsCompass();
            var entry = new
            {
                kind = Key(kind),
                item = def.N("item"),
                trade = compass ? "" : def.V("trade"),
                count = Num(count, 1, cat.N("maximumCount", 999)),
                oddOptions = compass ? null : fields.Select(f => new { id = Num(f.choice), value = Num(f.value, Pick(f.choice).N("minimum"), Pick(f.choice).N("maximum")) }).ToArray(),
                compassOptions = compass ? fields.Select(f => Num(f.choice)).ToArray() : null,
                additionalOptions = compass ? extra.Where(p => p.control.IsChecked == true).Select(p => p.id).ToArray() : null
            };
            return Write($"发放 {item.SelectedItem} × {entry.count}", "tool/weiyang-mail", new
            {
                accountId = A,
                characterId = C,
                item = entry
            }, receipt: true, refresh: false);
        }
        Add(Card("堆叠物品邮件", Flow(Field("物品 ID", key), Field("数量", qty), Go("预览", () => PreviewItem(Num(key, 1))), Go("发送邮件", () => Write($"发放 #{key.Text} × {qty.Text}", "tool/stackable-mail", new { accountId = A, characterId = C, itemId = Num(key, 1), count = Num(qty, 1) }, receipt: true, refresh: false), "Primary"))), Card("未央道具", Flow(Field("类型", kind), Field("道具与交易状态", item), Field("数量", count)), options, Pad(Flow(Go("发送未央邮件", Send, "Primary")), 0, 12)));
    }
    void Tools()
    {
        var dir = Combo(128, "right|向右", "left|向左", "up|向上", "down|向下");
        var data = caps.Rows("items");
        var grid = Table(data, "group:分组:120 label:操作:152 implemented:已接入:78 method:方式:82 route:路由 note:说明", 310);
        Add(Card("服务状态", T($"进程 {health.V("processId")}     /     认证 {health.V("authentication")}     /     在线邮件 {(health.Yes("onlineMail") ? "可用" : "不可用")}     /     索引 {caps.V("indexItems")} 项", 14, "Cool"), Pad(Flow(Btn("设置与服务", Settings), Go("重新连接", RefreshGm)), 0, 13)), Card("副本房间测试", Flow(Field("移动方向", dir), Go("测试移动", () => Write("测试当前账号角色房间移动：" + dir.SelectedItem, "tool/test/room", new { account = acct.V("accountName"), direction = Key(dir) }, refresh: false))), T("角色需在线且处于支持的副本房间。", 13, "Muted")), Card($"已接入 {data.Count(i => i.Yes("implemented"))} / {data.Length} 项", Flow(Field("查找功能", Filter(grid, data, "label", "group", "route", "note")), Btn("说明", () => Detail("接口能力", Pick(grid)))), grid));
    }
}
