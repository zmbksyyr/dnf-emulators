using System.Windows.Controls.Primitives;
namespace Arad;

public partial class Shell
{
    static string Money(J j, string k) => j.N(k).ToString("N0");
    void Overview()
    {
        var stats = new UniformGrid { Columns = 4 };
        void Stat(string label, string value, string color = "Ink")
        {
            stats.Children.Add(Pad(Box(Stack(T(label, 13, "Muted"), Pad(T(value, 22, color, true), 0, 6)), 17), 0, 0, 10, 16));
        }
        Stat("角色等级", "Lv. " + character.V("level"), "Gold");
        Stat("持有金币", Money(character, "gold"));
        Stat("账号点券", Money(acct, "cashBalance"));
        Stat("待领取邮件", character.V("pendingMail", "0"), "Cool");
        stats.Margin = new(0, 0, -10, 0);
        var level = Input(character["level"], 88);
        var gold = Input(character["gold"], 148);
        var cash = Input(null, 132);
        var limit = caps.N("maximumLevel", 150);
        Add(stats, Card("角色与账号", Flow(Field($"等级  1–{limit}", level), Go("调整等级", () => Write($"设为 {Num(level, 1, limit)} 级。经验重置到该级最低值，不发放奖励。", Ch + "/level", new { accountId = A, level = Num(level) })), Field("角色金币", gold), Go("覆写金币", () => Write($"将角色金币覆写为 {Num(gold):N0}。", Ch + "/gold", new { accountId = A, gold = Num(gold) })), Field("充值点券", cash), Go("充值", () => Write($"为账号增加 {Num(cash, 1, int.MaxValue):N0} 点券。", Ac + "/cash", new { amount = Num(cash) }, receipt: true), "Primary")), T("修改角色存档前请返回选角。点券按输入数量累加，金币按输入值覆盖。", 13, "Muted")),
            Card("冒险进度", Flow(Go("背包物品   " + character.V("items"), () => Page("背包与材料")), Go("进行中任务   " + character.V("activeQuests"), () => Page("任务管理")), Go("已完成   " + character.V("finishedQuests"), () => Page("任务管理")), Go("称号簿与成就", () => Page("称号与成就"))),
                Pad(T($"基础 SP   {prog.V("baseSp")}     /     额外 SP   {prog.V("spBonus")}     /     技能定制点   {prog.V("customizationBonus")}", 14, "Muted"), 0, 6, 0, 7)),
            Card("基础属性", Flow(prog.Rows("baseStats").Select(x => { var t = T(x.V("name") + "   " + x.V("value"), 14, "Ink"); t.Width = 132; return t; }).ToArray()), Pad(T("来自 PVF，不含装备及被动加成。", 13, "Muted"), 0, 12)));
    }
    void Growth()
    {
        var p = prog["profile"] ?? throw new InvalidOperationException("缺少角色信息。");
        var c = prog["character"]!;
        var rename = Input(c["name"], 162);
        var job = Combo(140, "0|未选择", "1|附魔师", "2|炼金术师", "3|分解师", "4|控偶师");
        job.SelectedValue = p.V("job");
        var expert = Input(p.N("expertLevel") > 0 ? p.N("expertLevel") : 1, 72);
        var setJob = Go("应用副职业", () => Progress("expertjob", $"改为 {job.SelectedItem}，等级 {expert.Text}，变更时经验设为该级起始值。", new { job = Num(job, 1, 4), value = Num(expert, 1, prog.N("expertMax")) }));
        setJob.IsEnabled = !p.Yes("shopOpen") && prog.N("expertMax") > 0;
        var oath = Combo(170);
        SetOptions(oath, prog.Rows("oathOptions").Select(x => new Opt(x.ToString(), "节点  " + x)), p.N("oathChoice") > 0 ? p.V("oathChoice") : prog.V("oathDefault"));
        var setOath = Go("切换誓约", () => Progress("oath", "切换至迷雾誓约节点 " + Key(oath), new { item = p.N("oathItem"), choice = Num(oath) }));
        setOath.IsEnabled = oath.Items.Count > 0;
        var adventure = Input(prog["explorerLevel"], 112);
        var honor = Input(p["honor"], 104);
        var guild = Input(p["points"], 112);
        var growth = Combo(192);
        SetOptions(growth, prog.Rows("growths").Select(g => new Opt(g.V("value"), g.V("name"), g)), c.V("growth"));
        var awake = Combo(100);
        void Awaken()
        {
            SetOptions(awake, (growth.SelectedItem as Opt)?.Data.Rows("awakenings").Select(a => new Opt(a.ToString(), a.ToString() == "0" ? "未觉醒" : a + " 觉")) ?? [], c.V("awakening"));
        }
        growth.SelectionChanged += (_, _) => Awaken();
        Awaken();
        var sp = Input(100, 92);
        var custom = Input(1, 98);
        Add(Card("身份与副职业", Flow(Field("角色名称", rename), Go("改名", () => Progress("name", "改名为「" + rename.Text.Trim() + "」", new { name = rename.Text.Trim() })), Field("副职业", job), Field("等级", expert), setJob), T(p.Yes("shopOpen") ? "请先关闭副职业店铺。" : "当前副职业等级上限：" + prog.V("expertMax"), 13, "Muted")),
            Card("冒险团与荣誉", Flow(Field("冒险团等级", adventure), Go("调整等级", () => Progress("progress", "调整冒险团等级至 " + adventure.Text, new { value = Num(adventure, prog.N("explorerFloor"), prog.N("explorerMax")) })), Field("账号荣誉等级", honor), Go("修改荣誉", () => Progress("honor", "修改账号荣誉等级至 " + honor.Text, new { value = Num(honor, 0, 255) })), Field("公会荣誉点数", guild), Go("修改点数", () => Progress("guild-honor", "修改公会荣誉点数至 " + guild.Text, new { value = Num(guild, 0, int.MaxValue) }))), T($"冒险团等级范围 {prog.V("explorerFloor")}–{prog.V("explorerMax")}，保留自然贡献，不补发货币。", 13, "Muted")),
            Card("转职与觉醒", Flow(Field("转职", growth), Field("觉醒阶段", awake), Go("保存转职", () => Progress("growtype", $"{growth.SelectedItem} / {awake.SelectedItem}。变更将重置两页技能。", new { value = Num(growth), awakening = Num(awake) })), Go("解锁特殊装备栏", () => Progress("unlock-special-slots", "解锁辅助装备、魔法石与耳环槽。"))), Flow(Field("SP 增量", sp), Go("增加 SP", () => Progress("add-sp", "增加 SP：" + sp.Text, new { value = Num(sp, 1, 65535) })), Field("定制点增量", custom), Go("增加定制点", () => Progress("add-customization", "增加技能定制点：" + custom.Text, new { value = Num(custom, 1, int.MaxValue) })), Btn("技能偏好与连招", () => Detail("技能偏好", prog["skillPreferences"])))),
            Card("迷雾誓约", Flow(Field("誓约节点", oath), setOath), T(setOath.IsEnabled ? "已装备誓约：" + p.V("oathItem") : "需达到 115 级并装备对应誓约。", 13, "Muted")));
    }
    static TextBox Filter(DataGrid grid, J[] data, params string[] keys)
    {
        var q = Input(null, 220);
        q.TextChanged += (_, _) => Fill(grid, data.Where(x => keys.Any(k => x.V(k).Contains(q.Text.Trim(), StringComparison.OrdinalIgnoreCase))));
        return q;
    }
    async Task Inventory()
    {
        var data = await Api(Ch + "/inventory?accountId=" + A);
        var rows = data.Rows("rows");
        var type = Combo(188);
        var q = Input(null, 196);
        SetOptions(type, new[] { new Opt("", "全部分类  ·  " + rows.Length) }.Concat(rows.GroupBy(r => r.V("category")).Select(g => new Opt(g.Key, Translate(g.Key) + "  ·  " + g.Count()))));
        var table = Table(rows, "name:物品 item:物品ID:116 slot:格:56 category:分类:125 quantity:数量:80 reinforce:强化:62 quality:品质:65 instance:实例:100", 310, (x, k) => k == "category" ? Translate(x.V(k)) : x.V(k));
        Icons(table, "item");
        J[] Visible() => rows.Where(x => (Key(type) == "" || x.V("category") == Key(type)) && (x.V("name") + x.V("item")).Contains(q.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        type.SelectionChanged += (_, _) => Fill(table, Visible());
        q.TextChanged += (_, _) => Fill(table, Visible());
        var shared = data.Rows("shared");
        var list = Table(shared, "name:共享材料 item:物品ID:140 amount:数量:140 slot:槽位:80", 194);
        var count = Input(null, 134);
        list.SelectionChanged += (_, _) => { if (list.SelectedItem is Line li) count.Text = li.Value.V("amount"); };
        Add(Card("角色物品", Flow(Field("分类", type), Field("名称或物品 ID", q), Go("预览", () => PreviewItem(Pick(table).N("item"))), Go("词条", async () => Detail("装备词条", await Api("tool/equipment/" + Pick(table).N("item") + "/custom-options")))), table,
            Pad(Flow(Btn("物品详情", () => Detail("物品实例", Pick(table))), Go("删除所选", () => Progress("inventory-delete", "永久删除「" + Pick(table).V("name") + "」实例 #" + Pick(table).V("instance"), new { instances = new[] { Pick(table).N("instance") } })), Go("清空当前分类", () => { if (Key(type) == "" || q.Text.Trim() != "" || Visible().Length == 0) throw new InvalidOperationException("请选择一个非空分类并清空筛选词。"); return Progress("inventory-delete", $"永久删除 {type.SelectedItem} 中的所有物品，不可撤销。", new { instances = Visible().Select(i => i.N("instance")).ToArray() }); })), 0, 12)),
            Card("账号共享材料", list, Pad(Flow(Field("新数量", count), Go("覆盖数量", () => Write($"将 {Pick(list).V("name")} 数量改为 {count.Text}。", Ac + "/material", new { item = Pick(list).N("item"), count = Num(count, 0, int.MaxValue) }))), 0, 12)));
    }
    async Task Quests()
    {
        var rows = (await Api(Ch + "/quests?accountId=" + A)).Rows();
        var quests = Table(rows, "name:任务名称 quest:任务ID:105 state:状态:112 remaining:剩余:90", 324, (x, k) => k == "state" ? Translate(x.V(k)) : x.V(k));
        var id = Input(null, 112);
        Add(Card("任务进度", Flow(Field("名称或 ID", Filter(quests, rows, "quest", "name")), Field("接受任务 ID", id), Go("接受任务", () => Write("接受任务 #" + id.Text, Ch + "/quests/" + Num(id, 1, 65534) + "/accept", new { accountId = A }))), quests,
            Pad(Flow(Go("标记可交付", () => Write("标记「" + Pick(quests).V("name") + "」为可交付，回城找 NPC 领取奖励。", Ch + "/quests/" + Pick(quests).N("quest") + "/ready", new { accountId = A })), Go("完成所选主线", () => Progress("complete-quest", "完成「" + Pick(quests).V("name") + "」，不发放奖励。", new { value = Pick(quests).N("quest") })), Go("批量完成主线", () => Progress("complete-main-quests", $"完成 {prog.Rows("mainQuests").Length} 条当前与低等级主线，不发放奖励。"))), 0, 14)));
    }
    async Task Mail()
    {
        var rows = (await Api($"mail?accountId={A}&characterId={C}")).Rows();
        var grid = Table(rows, "id:邮件ID:92 name:物品 item:物品ID:112 quantity:数量:76 sender:发件人:132 status:状态:90", 320, (j, k) => k == "status" ? j.N(k) switch { 0 => "待领取", 1 => "已领取", _ => "已撤销" } : j.V(k));
        Add(Card($"共 {rows.Length} 封   /   待领取 {rows.Count(j => j.N("status") == 0)} 封", Flow(Field("物品名称或邮件 ID", Filter(grid, rows, "name", "id", "item")), Go("发放物品", () => Page("物品发放"), "Primary")), grid, Pad(Flow(Go("撤销附件", () => Write("撤销邮件 #" + Pick(grid).V("id") + " 的未领附件。", "mail/cancel", new { accountId = A, characterId = C, mailId = Pick(grid).N("id") })), Go("撤销全部未领取", () => Write("撤销此角色全部未领取邮件附件。", "mail/cancel-batch", new { accountId = A, characterId = C, allPending = true })), Go("删除邮件", () => Progress("mail-delete", "删除邮件 #" + Pick(grid).V("id") + " 并撤销未领取的附件。", new { mailIds = new[] { Pick(grid).N("id") } }))), 0, 14)));
    }
    async Task Collections()
    {
        try
        {
            var titles = (await Api(Ch + "/titlebook?accountId=" + A)).Rows();
            var grid = Table(titles, "itemId:物品ID bookSlot:称号簿位置 registered:已登记", 215);
            Add(Card("称号簿   ·   " + titles.Length, Flow(Field("物品 ID", Filter(grid, titles, "itemId")), Go("查看称号", () => PreviewItem(Pick(grid).N("itemId")))), grid));
        }
        catch (InvalidOperationException ex) { Add(Card("称号簿", T(ex.Message, 14, "Gold"))); }
        try
        {
            var info = await Api(Ch + "/achievements?accountId=" + A);
            var rows = info.Rows("items");
            var achievements = Table(rows, "achievementId:成就ID progressValue:当前进度 claimedLevels:已领等级 claimedPoints:已领点数", 264);
            Add(Card("账号成就   ·   " + rows.Length, Flow(Field("成就 ID", Filter(achievements, rows, "achievementId"))), achievements));
        }
        catch (InvalidOperationException ex) { Add(Card("账号成就", T(ex.Message, 14, "Gold"))); }
    }
}
