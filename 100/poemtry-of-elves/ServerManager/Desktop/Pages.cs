using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.IO.Pipes;
using System.Security.Cryptography;
using P = System.IO.Path;
partial class Glass
{

    static TextBox Report(Panel p, int h) => Put(p, new TextBox { Height = h, IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = B("#89FFFFFF"), FontSize = 14, Padding = new Thickness(12), Margin = new Thickness(0, 12, 0, 0) });
    static string Pretty(JsonNode data) => data?.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? "操作完成";
    static string Lookup(string term, bool quest)
    {
        var type = quest ? "quests" : "items"; var f = FileAt($"GmWeb/bin/Release/net10.0/{type}.json");
        using var fs = File.OpenRead(f); using var doc = JsonDocument.Parse(fs);
        return string.Join("\n", doc.RootElement.GetProperty(type).EnumerateArray().Where(x => x.GetProperty("name").ToString().Contains(term, StringComparison.OrdinalIgnoreCase) || x.GetProperty("id").ToString() == term).Take(80).Select(x => x.GetProperty("id") + "     " + x.GetProperty("name")));
    }
    void Players()
    {
        var c = Card(body); Head(c, "角色操作", "从运行中的服务端读取角色。金币、点券、等级和任务修改需先退出角色。");
        var line = Stack(c, true); var select = Pick(line, "选择角色", 340); var op = Pick(line, "管理项目", 190, "查看余额与疲劳", "增加金币", "设置金币", "增加点券", "设置点券", "设置等级", "恢复疲劳", "回满疲劳", "发送物品邮件", "查看邮箱", "查询任务", "完成任务", "撤销任务");
        var fields = Stack(c, true); var value = Input(fields, "数值 / 物品 ID / 任务 ID", "", 220); var qty = Input(fields, "邮件数量", "1", 100); var gold = Input(fields, "附加金币", "0", 130);
        var buttons = Stack(c, true); TextBox result = null; JsonArray list = null;
        async Task Load()
        {
            try
            {
                var a = (await Task.Run(() => Call("characters"))).AsArray(); list = a; select.Items.Clear();
                foreach (var row in a) select.Items.Add($"{row["name"]}    Lv.{row["level"]}    ·    {row["accountId"]}    {(row["online"].GetValue<bool>() ? "在线" : "离线")}");
                if (a.Count > 0) select.SelectedIndex = 0; result.Text = a.Count == 0 ? "当前还没有角色。创建角色后点击刷新。" : $"共 {a.Count} 个角色";
            }
            catch (Exception ex) { result.Text = "连接失败，请确认服务已启动。" + ex.Message; }
        }
        Btn(buttons, "执行操作", async () =>
        {
            if (select.SelectedIndex < 0) throw new Exception("请先选择角色。");
            var who = list[select.SelectedIndex]; int id = (int)who["characterId"], k = op.SelectedIndex;
            string operation = new[] { "gold-status", "gold", "gold", "cera", "cera", "level", "fatigue", "fatigue", "mail", "inbox", "quests", "quest-complete", "quest-uncomplete" }[k];
            var payload = new JsonObject { ["characterId"] = id };
            if (k is 1 or 2 or 3 or 4 or 6) { payload["set"] = k is 2 or 4; payload["amount"] = Number(value, k is 2 or 4 ? 0 : 1); }
            if (k == 5) payload["level"] = Number(value, 1, 100);
            if (k == 7) payload["full"] = true;
            if (k == 8) { payload["itemId"] = Number(value); payload["count"] = Number(qty); payload["gold"] = Number(gold, 0); }
            if (k > 10) payload["questId"] = Number(value, 1, 65535);
            if (k is not (0 or 9 or 10) && !Yes($"{who["name"]}  ·  {op.Text}\n{Pretty(payload)}")) return;
            result.Text = await Task.Run(() => k == 0 ? string.Join("\n", new[] { "gold-status", "cera-status", "fatigue-status" }.Select(code => Pretty(Call(code, payload)))) : Pretty(Call(operation, payload)));
        }, true); Btn(buttons, "刷新角色", Load); result = Report(c, 111);
        var find = Card(body); var search = Stack(find, true); var keyword = Input(search, "名称或 ID", "", 250); var kind = Pick(search, "查询索引", 130, "物品", "任务"); TextBox hits = null;
        Btn(search, "查找", async () => { var word = keyword.Text.Trim(); bool q = kind.SelectedIndex == 1; if (word == "") return; var found = await Task.Run(() => Lookup(word, q)); hits.Text = found == "" ? "未找到匹配条目" : found; });
        hits = Report(find, 102); _ = Load();
    }
    void Events()
    {
        var c = Card(body); Head(c, "活动开关", "保存时核对版本号，保留原有开放日期和未修改的活动。");
        var top = Stack(c, true); var master = Put(top, new CheckBox { Content = "全服活动总开关", Margin = new Thickness(0, 0, 30, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 15 });
        var items = new StackPanel(); var toggles = new List<(JsonNode item, CheckBox box)>(); JsonObject doc = null;
        async Task Load()
        {
            try
            {
                doc = (await Task.Run(() => Call("events-status"))).AsObject(); master.IsChecked = (bool)doc["masterEnabled"]; items.Children.Clear(); toggles.Clear();
                foreach (var e in doc["events"].AsArray())
                {
                    var cb = Put(items, new CheckBox { IsChecked = (bool)e["enabled"], Content = $"{e["id"],6}       {e["name"]}      {e["startUtc"]}   {e["endUtc"]}", FontSize = 15, Padding = new Thickness(8, 0, 0, 0), Margin = new Thickness(6, 9, 0, 9) }); toggles.Add((e, cb));
                }
            }
            catch (Exception e) { items.Children.Clear(); T(items, "请先启动服务端，再刷新活动。" + e.Message); }
        }
        Btn(top, "保存开关", async () =>
        {
            if (doc == null) return; var changes = new JsonArray();
            foreach (var (e, cb) in toggles) { if ((bool)e["enabled"] == cb.IsChecked) continue; var clone = e.DeepClone(); clone["enabled"] = cb.IsChecked == true; changes.Add(clone); }
            if (!Yes($"保存 {changes.Count} 项活动变更，总开关{(master.IsChecked == true ? "开启" : "关闭")}？")) return;
            var request = new { revision = (long)doc["revision"], masterEnabled = master.IsChecked == true, changes }; await Task.Run(() => Call("events-update", request)); await Load(); Info("已更新活动。");
        }, true); Btn(top, "重新读取", Load); Put(c, new ScrollViewer { Content = items, Height = 435, Margin = new Thickness(0, 15, 0, 0) }); _ = Load();
    }
    bool editing;
    async Task EditState(string file, Func<JsonObject, string> edit)
    {
        if (editing || busy) throw new Exception("正在处理其他操作。"); editing = true; busy = true;
        try
        {
            var msg = await Task.Run(() =>
            {
                Offline(); var f = FileAt(file); var m = File.GetLastWriteTimeUtc(f); var doc = Read(file); var text = edit(doc);
                if (File.GetLastWriteTimeUtc(f) != m) throw new Exception("数据已发生变化，请重新读取。"); Save(file, doc, true); return text;
            });
            Info(msg + "，原文件已备份。");
        }
        finally { busy = false; editing = false; }
    }
    void Auction()
    {
        var c = Card(body); Head(c, "拍卖行管理", "停服后允许上架和撤回 GM 挂单。玩家挂单及已有出价的挂单受到保护。");
        var lookup = Stack(c, true);
        var keyword = Input(lookup, "物品名称或 ID", "", 218);
        var choices = Pick(lookup, "匹配物品 · 选择后自动填入 ID", 425);
        var hint = T(c, "输入部分名称即可搜索，也可以在下方直接填物品 ID。", 13, muted, false, 10);
        var row = Stack(c, true); var id = Input(row, "物品 ID", "", 150); var count = Input(row, "数量", "1", 84); var price = Input(row, "单价", "", 130); var hours = Input(row, "时长（小时）", "24", 112);
        var selected = WireSearch(keyword, choices, id, hint);
        var row2 = Stack(c, true); var lv = Input(row2, "等级", "100", 110); var rare = Input(row2, "稀有度", "2", 110);
        const string file = "state/auction.json";
        Btn(row2, "上架物品", async () =>
        {
            int item = Number(id), n = Number(count), unit = Number(price), duration = Number(hours, 1, 720), level = Number(lv, 1, 100), rarity = Number(rare, 0, 10);
            if (item is 400410174 or 400410181 or 400410194 or 400410198 && n != 1) throw new Exception("辟邪玉只能单个上架。");
            int total = checked(n * unit);
            if (!Yes($"上架 {selected()}（ID {item}） × {n}，总价 {total:N0} 金币，持续 {duration} 小时？")) return;
            await EditState(file, doc =>
            {
                long next = (long)doc["NextId"], now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var entries = doc["Listings"].AsArray(); if (entries.Any(x => (long)x["Id"] == next)) throw new Exception("挂单编号已存在。");
                entries.Add(JsonSerializer.SerializeToNode(new { Id = next, SellerCharId = 0, SellerAccount = "", SellerName = "GM手动上架", ItemId = item, Count = n, UnitPrice = unit, TotalPrice = total, Level = level, Rarity = rarity, IsBot = false, ListedAt = now, ExpiresAt = now + duration * 3600 })); doc["NextId"] = next + 1; return $"挂单 {next} 已上架";
            });
        }, true);
        var q = Card(body); var search = Stack(q, true); var refId = Input(search, "挂单编号（撤回时填写）", "", 195); TextBox output = null;
        Btn(search, "查询挂单", async () =>
        {
            var item = id.Text.Trim(); var number = refId.Text.Trim();
            output.Text = "正在读取拍卖行…";
            output.Text = await Task.Run(() =>
            {
                using var fs = File.OpenRead(FileAt(file)); using var doc = JsonDocument.Parse(fs);
                var rows = doc.RootElement.GetProperty("Listings"); var list = rows.EnumerateArray().Where(x => (number == "" || x.GetProperty("Id").ToString() == number) && (item == "" ? number != "" || x.GetProperty("SellerName").ToString() == "GM手动上架" : x.GetProperty("ItemId").ToString() == item)).Take(100);
                return $"共 {rows.GetArrayLength():N0} 条，无条件时只显示手动上架记录\n编号     物品 ID     数量     单价     卖家\n" + string.Join("\n", list.Select(x => string.Join("     ", new[] { "Id", "ItemId", "Count", "UnitPrice", "SellerName" }.Select(f => x.GetProperty(f).ToString()))));
            });
        });
        Btn(search, "撤回挂单", async () =>
        {
            long entry = long.Parse(refId.Text); if (!Yes($"撤回 GM 挂单 {entry}？")) return;
            await EditState(file, doc =>
            {
                var list = doc["Listings"].AsArray(); var e = list.FirstOrDefault(x => (long)x["Id"] == entry);
                if (e == null || e["SellerName"]?.ToString() != "GM手动上架" || (int)e["SellerCharId"] != 0 || (long?)e["TopBidPrice"] > 0 || (int?)e["TopBidderCharId"] > 0) throw new Exception("仅允许撤回未出价的 GM 挂单。"); list.Remove(e); return "挂单已撤回";
            });
        }); output = Report(q, 205);
    }
    void Counts()
    {
        var p = Card(body); Head(p, "全服副本次数", "仅修改勾选项目的已用次数，保留任务、奖励和门票。请先停服。");
        var keys = "oculus_daily oculus_weekly oculus_reward_weekly fiend_daily fiend_weekly exile_daily exile_weekly exile_boss_reward_weekly blackcrow_daily blackcrow_weekly blackcrow_reward_weekly blackcrow_final_daily blackcrow_daily_522 blackcrow_daily_523 blackcrow_daily_524 blackcrow_daily_525".Split();
        var labels = "洞察之眼·每日 洞察之眼·每周 洞察之眼·周奖励 魔界大战·每日 魔界大战·每周 流放者山脉·每日 流放者山脉·每周 流放者山脉·首领奖励 黑鸦之境·每日 黑鸦之境·每周 黑鸦之境·周奖励 黑鸦之境·最终奖励 黑鸦每日·522 黑鸦每日·523 黑鸦每日·524 黑鸦每日·525".Split();
        var area = Put(p, new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 });
        var boxes = labels.Select(l => Put(area, new CheckBox { Content = l, FontSize = 14, Margin = new Thickness(0, 8, 0, 10) })).ToArray();
        var row = Stack(p, true); row.Margin = new Thickness(0, 24, 0, 6); var action = Pick(row, "操作", 185, "重置已用次数", "增加可用次数"); var amount = Input(row, "增加次数", "1", 110);
        Btn(row, "应用到全服", async () =>
        {
            var sel = Enumerable.Range(0, keys.Length).Where(i => boxes[i].IsChecked == true).ToList(); if (sel.Count == 0) throw new Exception("请先勾选副本项目。");
            int delta = action.SelectedIndex == 0 ? int.MaxValue : Number(amount);
            if (!Yes($"将对所有角色执行「{action.Text}」\n{string.Join("、", sel.Select(i => labels[i]))}")) return;
            await EditState("state/store.json", doc =>
            {
                int n = 0; var now = DateTime.UtcNow.AddHours(2); string day = now.ToString("yyyyMMdd"), week = now.AddDays(-((int)now.DayOfWeek + 3) % 7).ToString("yyyyMMdd");
                foreach (var c in doc["Characters"].AsArray())
                {
                    var s = JsonNode.Parse((string)c["StateJson"]); bool changed = false;
                    foreach (var i in sel)
                    {
                        var key = keys[i]; bool weekly = key.Contains("weekly"); if (s[weekly ? "dungeon_counts_week" : "dungeon_counts_day"]?.ToString() != (weekly ? week : day)) continue;
                        if ((int?)s[key] > 0) { s[key] = Math.Max(0, (int)s[key] - delta); changed = true; }
                    }
                    if (changed) { n++; c["StateJson"] = s.ToJsonString(); }
                }
                if (n == 0) throw new Exception("没有符合条件的已用次数，数据保持不变。"); return $"已更新 {n} 个角色";
            });
        }, true);
        T(p, "日次数在北京时间 06:00 更新，周次数在周四 06:00 更新。", 13, muted);
    }
}
