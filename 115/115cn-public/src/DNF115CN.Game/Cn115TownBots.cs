#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// A visitor belongs to a single street view. Only an explicit invitation makes it a companion.
// Party members retain the loadout across area changes; neither the account nor its inventory owns it.
public sealed partial class Cn115TownPresence
{
    // Only the delivery gate mutates a walk. X is its origin until the stop is sent.
    private sealed class Guest(TownBotLoadout bot, ushort x, ushort y)
    {
        public TownBotLoadout Bot { get; } = bot;
        public ushort X = x;
        public ushort Y = y;
        public ScriptSeat? Script;
        public ushort Goal;
        public long Started, Ready;
    }
    private sealed record Street(LogicalSession.IdentityStamp Owner,
        (uint Town, uint Area, byte Server, byte Channel, long Reload) Scope, int Count, Guest[] Guests, long[] Followers,
        ushort AnchorX, ushort AnchorY)
    {
        public int Cursor;
        public long NextStart = Environment.TickCount64 + Random.Shared.Next(1300, 2600);
    }

    private long nextPopulationRead;
    private int population;
    private int nextActor = 65500;
    private readonly TownBotPlacement botPlacement = new();

    // ReconcileAsync serializes generation and config reads for all viewers.
    private int TownPopulation()
    {
        if (Environment.TickCount64 < nextPopulationRead) return population;
        nextPopulationRead = Environment.TickCount64 + 1000;
        try
        {
            var file = new FileInfo(Path.Combine(AppContext.BaseDirectory, "config", "town-bots.txt"));
            population = file.Exists && file.Length <= 32 &&
                int.TryParse(File.ReadAllText(file.FullName).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n)
                && n is >= 0 and <= 100 ? n : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { population = 0; }
        return population;
    }

    internal TownBotLoadout? VisibleTownBot(GameConnectionState viewer, ushort target)
    {
        Projection? projection;
        lock (registryGate) projections.TryGetValue(viewer.ConnectionId, out projection);
        if (projection == null || projection.Connection != viewer
            || viewer.QuestDungeonMenu || viewer.QuestAdventure != null
            || viewer.PendingReturnTownCharacterId.HasValue || viewer.Disconnected.IsCancellationRequested
            || viewer.StreamBroken || (viewer.SceneEntrySent && !viewer.TutorialReturnSent)) return null;
        lock (projection.Gate)
        {
            if (!projection.Placed || !viewer.Session.Owns(projection.Identity)
                || viewer.QuestTownId != projection.Town || viewer.QuestTownArea != projection.Area
                || viewer.Cn115ServerNo != projection.Server || viewer.Cn115ChannelNo != projection.Channel) return null;
            if (projection.StreetView is { } street && street.Owner == projection.Identity &&
                street.Scope == (projection.Town, projection.Area, projection.Server, projection.Channel, projection.ReloadEpoch)
                && street.Guests.FirstOrDefault(g => g.Bot.Character.Id == target) is { } guest)
                return guest.Bot;
        }
        // Reducing the population or entering a private room does not invalidate an existing teammate.
        return Parties?.Find(viewer)?.Members.FirstOrDefault(m => m.Character == target)?.TownBot;
    }

    // Written in the style players use. At most 12 GBK bytes, like a character created in game.
    private static readonly string[] WholeNames = (
        "晚风不晚 今天不加班 奶茶去冰 一刀一个 半糖主义 小鱼干呀 深海有光 别打我脸 早睡失败 风吹裤裆凉 隔壁老张 刷完就睡 今晚吃火锅 北城旧梦 " +
        "南街小霸王 不想上班 听雨眠 山有木兮 小笨熊 煎饼加俩蛋 红烧排骨 一只小菜狗 躺平青年 夜猫子 旧巷口 半夏微凉 白衣渡江 青梅煮酒 " +
        "三分糖 摸鱼达人 深巷猫 长安故里 糖醋里脊 老衲爱吃肉 大力出奇迹 全村的希望 这刀不亏 下次一定 又菜又爱玩 手残党 江湖路远 一碗牛肉面 " +
        "柠檬不酸 西瓜太郎 月下独酌 醒醒该搬砖了 打完去吃饭 沉默的羔羊 蓝天白云 小卖部老板 别催在路上 孤舟钓雪 疲劳刷不完 爆率靠脸 史诗在哪里 强化必碎 " +
        "深渊常客 图图的耳朵 冰镇酸梅汤 豆浆油条 人间不值得 阿伟别闹 是小七呀 甜甜圈 老六在此 十年老玩家 回归老兵 周末上线 网瘾大叔 桥头卖鱼的 " +
        "快乐小狗 仙人球 雨天不打伞 芝士年糕 烤冷面 浪里小白龙 往事随风 一叶知秋 暖阳 浮生若梦 清风徐来 墨染流年 倾城一笑 冷月无声 " +
        "逆风飞翔 追风少年 天涯过客 断剑重铸 一剑西来 独孤求胜 星河入梦 落花有意 夜雨声烦恼 南风知意").Split(' ');
    private static readonly string[] NameHeads = "爱吃 暴躁 佛系 迷路的 咸鱼 快乐 隔壁 失眠的 路过的 可爱 倔强的 无敌 肝帝 摆烂 害羞的 半夜".Split(' ');
    private static readonly string[] NameTails = "小猫 橘子 土豆 阿强 老王 胖虎 小熊 团子 二狗 汤圆 小白 企鹅 西瓜 豆包 小鹿 番茄".Split(' ');

    private static string PlayerName(Random random)
    {
        string name = random.Next(3) > 0
            ? WholeNames[random.Next(WholeNames.Length)]
            : NameHeads[random.Next(NameHeads.Length)] + NameTails[random.Next(NameTails.Length)];
        // Some players decorate a taken name.
        return name.Length <= 5 && random.Next(6) == 0 ? name + "丶丨灬"[random.Next(3)] : name;
    }

    private TownBotLevels? botLevels;

    private Street? BuildStreet(Projection receiver, LogicalSession.IdentityStamp owner,
        (uint Town, uint Area, byte Server, byte Channel, long Reload) scope, ushort x, ushort y,
        TownBotLoadout[] invited)
    {
        bool publicArea = IsStreetArea(scope.Town, scope.Area);
        int count = publicArea ? TownPopulation() : 0;
        bool scripted = ScriptBridge != null && receiver.Connection.LocalPeer && (publicArea || scope is { Town: 38, Area: 1 });
        if ((!scripted && count == 0) || PvfGameContent.Current is not { } game || AiCompanions!.IsRaidChannel?.Invoke(receiver.Connection) == true)
            return null;
        if (receiver.StreetView is { } cached && cached.Owner == owner && cached.Scope == scope && cached.Count == count)
            return scripted ? RefreshScriptStreet(receiver, cached, invited, false) : cached;
        if (owner.Account is not long account || owner.Character is not long actor ||
            Characters?.Find(account, actor) is not { } leader) return null;

        var levels = count == 0 ? null : botLevels is { } last && ReferenceEquals(last.Game, game) ? last : botLevels = new TownBotLevels(game);
        var random = Random.Shared;
        var points = count == 0 ? [] : botPlacement.Points(game, scope.Town, scope.Area, x, y, count);
        var guests = new List<Guest>(count);
        var names = invited.Select(b => b.Character.Name).ToHashSet();
        names.Add(leader.Name);
        // Use only unused high wire ids. Keep them distinct across views, teams and real characters.
        var occupied = invited.Select(b => b.Character.Id).ToHashSet();
        lock (registryGate)
            foreach (var p in projections.Values)
                if (p.StreetView is { } view)
                    foreach (var visitor in view.Guests) occupied.Add(visitor.Bot.Character.Id);
        Parties?.ReserveCompanionIds(occupied);
        const int floor = 32768;
        AiCompanions.ReserveCharacterIds(occupied, floor);
        int AllocateVisitor()
        {
            for (int tries = 0; tries < 65500 - floor; tries++)
            {
                if (nextActor <= floor) nextActor = 65500;
                int candidate = nextActor--;
                if (occupied.Add(candidate)) return candidate;
            }
            return 0;
        }
        var allInvited = invited;
        if (scripted)
        {
            PrepareScripts(receiver, owner, invited, names, occupied, AllocateVisitor, leader.Name);
            invited = invited.Where(b => b.ScriptKey == null).ToArray();
        }
        // Randomly deal ~one rare outfit per ten residents, not per clothing slot.
        // Keep the same outfit for a visitor moving between streets with the party.
        int rareRemaining = Math.Max(0, (count + random.Next(10)) / 10 - invited.Count(b => b.RareFashion));
        int failures = 0;
        for (int i = 0; i < count; ++i)
        {
            var (tx, ty) = points[i];
            if (i < invited.Length)
            {
                guests.Add(new(invited[i], tx, ty));
                continue;
            }

            int id = AllocateVisitor();
            if (id == 0) break;
            string name;
            do
            {
                name = PlayerName(random);
            } while (!names.Add(name));
            // Level, awakening and gear follow the dungeons this street leads to.
            // Unlock support, magic stone and earring on the transient record only.
            byte level = levels!.Pick(scope.Town, scope.Area, leader.Level, random);
            var ch = new CharacterRecord(id, account, -1, name, Encoding.GetEncoding(936).GetBytes(name),
                (byte)random.Next(5), (byte)random.Next(1, 5), level, TutorialCompleted: true, Awakening: Inventory!.TownBotAwakening(level),
                TownId: scope.Town, AreaId: scope.Area, X: tx, Y: ty, EquipmentSlots: 19);
            bool rare = random.Next(count - i) < rareRemaining;
            try
            {
                guests.Add(new(Inventory!.CreateTownBotLoadout(ch, random, rare), tx, ty));
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
            {
                log.Write(ProtocolLogLevel.Warn, "AI-TOWN", $"Visitor job={ch.Job}: {ex.GetType().Name}", receiver.Connection.ConnectionId);
                if (guests.Count == 0)
                {
                    // Try another class if an optional entry in a customized PVF is missing.
                    if (++failures >= 5) break;
                    i--;
                    continue;
                }
                var copy = guests.FirstOrDefault(v => v.Bot.RareFashion == rare)?.Bot ?? guests[random.Next(guests.Count)].Bot;
                var alt = copy.Character with { Id = id, Name = name, NameBytes = ch.NameBytes, X = tx, Y = ty };
                guests.Add(new(copy with { Character = alt }, tx, ty));
            }
            if (guests[^1].Bot.RareFashion) --rareRemaining;
        }
        Street street = new(owner, scope, count, guests.ToArray(), [], x, y);
        return scripted ? RefreshScriptStreet(receiver, street, allInvited, entered: true) : street;
    }
}

public sealed partial class QuestAdventureState
{
    // Frozen alongside the ordinary squad for N1382/C1811. Never used for SQL rewards or quest sync.
    internal TownBotLoadout[] TownBots { get; set; } = [];
    internal bool TownVisitorSelectionSent { get; set; }
}
