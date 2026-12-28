using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;

// 100 客户端公会协议（对照 110cn LocalGuild*/LocalGuildLifecycle* 的 100 客户端分支）：
// 建会 C158/C156/C731/C733/C734/C735/C68；目录 C1445/C1446/C737；
// 成员 C67/C140/C1447(+1448)/C126/C151/C152/C153/C155/C303；
// 申请 C348/C349/C350/C351/C352/C365/C736；公告/备注/招募 C154/C224/C732；
// 仓库 C261/C247/C248/C249；成长/捐献/大厅 C73/C265/C346/C753/C1762 (+N1819)。
public static class GuildClientPackets
{
    private static readonly Encoding Gbk = CreateEncoding();
    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }
    public static byte[] Accepted() => new byte[] { 1 };
    public static byte[] UserChannelFound(byte serverGroup, string charName, byte channelGroup, byte channelNo)
    {
        var w = new List<byte> { 1, serverGroup };
        PutText(w, charName, 50);
        w.Add(channelGroup);
        w.Add(channelNo);
        return w.ToArray();
    }
    public static byte[] UserChannelNotFound(ushort error = 1)
        => new byte[] { 0, (byte)(error & 0xFF), (byte)(error >> 8) };
    public static byte[] Rejected(ushort error = 0)
    {
        var w = new List<byte> { 0 };
        Wire.PutU16(w, error);
        return w.ToArray();
    }
    private static void PutText(List<byte> w, string? text, int capacity, bool multiline = false)
    {
        text ??= "";
        if (text.Contains('\uFFFD') || text.Any(c => char.IsControl(c) && !(multiline && c is '\r' or '\n')))
            throw new GuildOpException("公会文本包含无效字符");
        byte[] b;
        try { b = Gbk.GetBytes(text); }
        catch (EncoderFallbackException) { throw new GuildOpException("公会文本无法编码"); }
        if (b.Length >= capacity) throw new GuildOpException("公会文本超出长度限制");
        Wire.PutU32(w, (uint)b.Length);
        w.AddRange(b);
    }
    public static bool TryReadText(byte[] body, ref int off, int capacity, out string text, bool multiline = false)
    {
        text = "";
        if (off + 4 > body.Length) return false;
        uint len = BitConverter.ToUInt32(body, off); off += 4;
        // 公会名上限为14字节时，实际客户端允许恰好14字节的申请包。
        if (len > (uint)capacity || off + (int)len > body.Length) return false;
        if (len == 0) { text = ""; return true; }
        try { text = Gbk.GetString(body, off, (int)len); }
        catch (DecoderFallbackException) { return false; }
        off += (int)len;
        if (text.Contains('\uFFFD') || text.Any(c => char.IsControl(c) && !(multiline && c is '\r' or '\n'))) return false;
        return true;
    }
    private static void PutBlockText(List<byte> w, string? text, int capacity, bool multiline = false)
        => PutText(w, text ?? "", capacity, multiline);

    private static byte GradeByte(Guild g, int id) => g.GradeOf(id);
    private static string MasterName(Guild g) => CharStore.MasterNameOf(g);
    private static uint Permissions(byte grade) => grade switch
    {
        1 => (1U << 1) | (1U << 5) | (1U << 17) | (1U << 7) | (1U << 8) | (1U << 10) | (1U << 11) | (1U << 12) | (1U << 15) | (1U << 18),
        2 => (1U << 1) | (1U << 7) | (1U << 8) | (1U << 10) | (1U << 15),
        3 or 4 => 1U << 15,
        _ => 0,
    };

    public static byte[] Created71(Guild g)
    {
        var w = new List<byte>();
        Wire.PutU32(w, (uint)g.Id);
        PutText(w, g.Name, 50);
        return w.ToArray();
    }

    // N70：100 客户端完整结构（含 6 条 28B 职级行、已购买内容与 29B 成长段）。
    public static byte[] Info(Guild g, byte grade)
    {
        var w = new List<byte>();
        PutText(w, g.Name, 50);
        w.Add(grade == 1 ? (byte)1 : (byte)0);
        w.Add(0);
        Wire.PutU16(w, (ushort)Math.Min(ushort.MaxValue, g.Members.Count));
        w.Add(0);
        PutBlockText(w, g.Notice ?? "", 256, true);
        w.Add(0); w.Add(0); w.Add(0);
        uint mark = g.Mark is > 0 and <= 15 ? g.Mark : 1u;
        Wire.PutU32(w, mark);
        Wire.PutU32(w, (uint)Math.Clamp(g.Funds, 0, uint.MaxValue));
        PutText(w, "", 1024);
        PutText(w, "", 17);
        Wire.PutU16(w, 0);
        PutBlockText(w, g.Promotion ?? "", 256, true);
        string[] gradeNames = { "", "会长", "副会长", "高级会员", "普通会员", "新进会员" };
        for (int i = 0; i < 6; i++)
        {
            Wire.PutU32(w, Permissions((byte)i) | (1u<<14));
            byte[] nb = Gbk.GetBytes(gradeNames[i]);
            w.AddRange(nb);
            w.AddRange(new byte[24 - nb.Length]);
        }
        var contents = g.PurchasedContents.OrderBy(x => x).ToArray();
        w.Add((byte)Math.Min(contents.Length, 255));
        foreach (uint id in contents.Take(255))
        {
            w.Add((byte)id); Wire.PutU32(w, 0); w.Add(0); Wire.PutU32(w, 0);
        }
        // 100 客户端固定 28B 段：Mileage U32+U8、U32+U8、推荐频道区服 U32、推荐频道号 U32、光环 U32*2、U16
        Wire.PutU32(w, 0); w.Add(0);
        Wire.PutU32(w, 0); w.Add(0);
        // 旧存档只持久化了频道号，普通频道目录固定区服 99，补全区服便于立即显示
        uint guildRegion = g.RecommendedRegion != 0 ? g.RecommendedRegion : (g.RecommendedChannel != 0 ? 99u : 0u);
        Wire.PutU32(w, guildRegion); Wire.PutU32(w, g.RecommendedChannel);
        Wire.PutU32(w, 0); Wire.PutU32(w, 0); Wire.PutU16(w, 0);
        w.Add(0); w.Add(0);
        Wire.PutU32(w, g.Tags);
        w.Add(g.RecruitmentMode);
        Wire.PutU32(w, 0);
        // 29B 成长/资金段：Class/Level/Experience/TodayExp/PublicFunds/GuildCrystal/Mode
        Wire.PutU32(w, CharStore.GuildClassOf(g));
        Wire.PutU32(w, CharStore.GuildLevelOf(g));
        w.AddRange(BitConverter.GetBytes(g.Experience));
        Wire.PutU32(w, 0);
        Wire.PutU32(w, g.WeeklyContribution);
        Wire.PutU32(w, g.PublicFunds);
        Wire.PutU32(w, g.GuildCrystal);
        w.Add(0);
        return w.ToArray();
    }

    // N1820：单条大厅福利/公共制作进度（12B = U32 福利ID + U16 数量 + U16 0 + U32 截止Unix秒）。
    public static byte[] BenefitInfo(uint benefitId, short countOrValue, long expireAt)
    {
        var w = new List<byte>(12);
        WriteBenefitSlot(w, benefitId, countOrValue, expireAt);
        return w.ToArray();
    }

    // N1821：全量福利快照（1080B = 40 公共槽 + 50 个人槽，每槽 12B）；当前仅接入守护石公共制作。
    public static byte[] BenefitInfoAll(Guild g, DateTimeOffset now)
    {
        var w = new List<byte>(1080);
        long unix = now.ToUnixTimeSeconds();
        if (g.CrystalCraftBenefitId != 0 && g.CrystalCraftEndsAt > unix
            && GuildRewardRules.TryGetCrystalCraft(g.CrystalCraftBenefitId, out _, out _, out ushort craftYield))
            WriteBenefitSlot(w, g.CrystalCraftBenefitId, (short)craftYield, g.CrystalCraftEndsAt);
        else
            WriteBenefitSlot(w, 0, 0, 0);
        for (int i = 1; i < 40 + 50; i++) WriteBenefitSlot(w, 0, 0, 0);
        return w.ToArray();
    }

    private static void WriteBenefitSlot(List<byte> w, uint benefitId, short countOrValue, long expireAt)
    {
        Wire.PutU32(w, benefitId);
        Wire.PutU16(w, unchecked((ushort)countOrValue));
        Wire.PutU16(w, 0);
        Wire.PutU32(w, (uint)Math.Clamp(expireAt, 0, uint.MaxValue));
    }

    // N1819：固定 128B，8 个设施行（ID/等级/升级截止/契约截止）。
    public static byte[] Hall(Guild g)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        byte level = g.GuardianLevel is >= 1 and <= 5 ? g.GuardianLevel : (byte)1;
        long until = g.GuardianUpgradeEndsAt;
        if (until > 0 && until <= now)
        {
            if (level < 5) level++;
            until = 0;
        }
        var w = new List<byte>(128);
        for (uint i = 0; i < 8; i++)
        {
            uint id = 400001060u + i;
            Wire.PutU32(w, id);
            Wire.PutU32(w, i == 0 ? (uint)level : 1u);
            Wire.PutU32(w, i == 0 ? (uint)Math.Clamp(until, 0, uint.MaxValue) : 0u);
            Wire.PutU32(w, 0);
        }
        return w.ToArray();
    }

    public static byte[] EmptyMembers()
    {
        var w = new List<byte> { 1 };
        Wire.PutU32(w, 0);
        Wire.PutU32(w, 0);
        Wire.PutU16(w, 0); Wire.PutU16(w, 0); Wire.PutU32(w, 0);
        return w.ToArray();
    }

    public static byte[] Members(Guild g, Func<int, CharRow?> lookup, Func<int, byte>? channel, bool all)
    {
        var w = new List<byte> { 1 };
        Wire.PutU32(w, (uint)g.Id);
        PutText(w, g.Name, 31);
        int count = g.Members.Count;
        Wire.PutU16(w, (ushort)Math.Min(ushort.MaxValue, count));
        Wire.PutU16(w, (ushort)Math.Min(ushort.MaxValue, count));
        foreach (var kv in g.Members.OrderBy(k => k.Key))
        {
            var ch = lookup(kv.Key);
            byte grade = GradeByte(g, kv.Key);
            Wire.PutU32(w, (uint)kv.Key);
            PutText(w, kv.Value.Name ?? "", 31);
            PutText(w, kv.Value.Memo ?? "", 21);
            Wire.PutU16(w, (ushort)Math.Clamp(ch?.Level ?? 1, 0, 65535));
            w.Add((byte)Math.Clamp(ch?.Job ?? 0, 0, 255));
            w.Add(ch == null ? (byte)0 : CharStore.GetGrowType(ch));
            w.Add(1); w.Add(0);
            w.Add(channel?.Invoke(kv.Key) ?? (byte)255);
            w.Add(1); w.Add(0);
            w.Add(grade);
            Wire.PutU32(w, 0);
            Wire.PutU32(w, (uint)kv.Key);
            w.Add(1);
            PutText(w, "", 31);
            w.Add(1); w.Add(1); w.Add(0); w.Add(0);
            Wire.PutU32(w, 0); Wire.PutU32(w, 0); Wire.PutU32(w, 0);
            w.Add(0); w.Add(0);
        }
        if (all) Wire.PutU32(w, 0);
        return w.ToArray();
    }

    public static List<(ushort Opcode, byte[] Body)> MemberGradePages(Guild g)
    {
        var pages = new List<(ushort, byte[])>();
        var members = g.Members.OrderBy(k => k.Key).ToArray();
        const int rowsPerPage = 128;
        for (int offset = 0; offset < Math.Max(1, members.Length); offset += rowsPerPage)
        {
            int count = Math.Min(rowsPerPage, Math.Max(0, members.Length - offset));
            var w = new List<byte> { 1 };
            Wire.PutU32(w, (uint)g.Id);
            if (offset == 0) Wire.PutU16(w, (ushort)Math.Min(ushort.MaxValue, members.Length));
            Wire.PutU16(w, (ushort)count);
            for (int i = offset; i < offset + count; i++)
            {
                w.Add(1);
                PutText(w, members[i].Value.Name ?? "", 50);
                w.Add(GradeByte(g, members[i].Key));
                w.Add(0); w.Add(0);
            }
            pages.Add((offset == 0 ? (ushort)1447 : (ushort)1448, w.ToArray()));
            if (members.Length == 0) break;
        }
        return pages;
    }

    public static byte[] Directory(uint total, byte page, IReadOnlyList<Guild> guilds, IReadOnlyList<(uint Guild, string Character)>? accountMembers = null)
    {
        var w = new List<byte> { 1 };
        if (accountMembers == null) { Wire.PutU32(w, total); w.Add(page); }
        w.Add((byte)Math.Min(255, guilds.Count));
        foreach (var g in guilds.Take(255))
        {
            Wire.PutU32(w, (uint)g.Id);
            w.Add(g.RecruitmentMode);
            Wire.PutU32(w, g.Tags);
            Wire.PutU16(w, (ushort)Math.Min(ushort.MaxValue, g.Members.Count));
            Wire.PutU32(w, g.Mark is > 0 and <= 15 ? g.Mark : 1u);
            PutText(w, g.Name, 256);
            PutText(w, MasterName(g), 256);
            PutBlockText(w, g.Promotion ?? "", 256, true);
            if (accountMembers == null) Wire.PutU32(w, 0);
            w.Add(0); w.Add(1);
        }
        if (accountMembers != null)
        {
            w.Add((byte)Math.Min(255, accountMembers.Count));
            foreach (var m in accountMembers.Take(255))
            {
                Wire.PutU32(w, m.Guild);
                w.Add(1);
                PutText(w, m.Character, 256);
            }
        }
        return w.ToArray();
    }

    public static byte[] DirectoryDetail(Guild g)
    {
        var w = new List<byte> { 1 };
        Wire.PutU32(w, (uint)g.Id);
        PutText(w, g.Name, 256);
        Wire.PutU16(w, (ushort)Math.Min(ushort.MaxValue, g.Members.Count));
        PutText(w, MasterName(g), 256);
        Wire.PutU32(w, 0);
        var tags = Enumerable.Range(0, 7).Where(bit => (g.Tags & (1u << bit)) != 0).Select(bit => (byte)bit).ToArray();
        w.Add((byte)tags.Length);
        w.AddRange(tags);
        PutBlockText(w, g.Promotion ?? "", 256, true);
        w.Add(g.RecruitmentMode);
        Wire.PutU32(w, g.Tags);
        Wire.PutU32(w, 0);
        Wire.PutU32(w, (uint)Math.Clamp(g.CreatedAt, 0, uint.MaxValue));
        Wire.PutU32(w, (uint)Math.Clamp(g.EffectiveMemberCapacity, 0, uint.MaxValue));
        Wire.PutU32(w, 0);
        w.Add(0); w.Add(1);
        return w.ToArray();
    }

    public static byte[] Applied(Guild g)
    {
        var w = new List<byte> { 1 };
        Wire.PutU32(w, (uint)g.Id);
        PutText(w, g.Name, 512);
        PutText(w, MasterName(g), 512);
        Wire.PutU32(w, (uint)g.Members.Count);
        w.Add(g.RecruitmentMode);
        return w.ToArray();
    }

    public static byte[] PendingApplication(Guild? g)
    {
        if (g == null) return new byte[] { 0 };
        var w = new List<byte> { 1 };
        Wire.PutU32(w, (uint)g.Id);
        PutText(w, g.Name, 512);
        PutText(w, MasterName(g), 512);
        Wire.PutU32(w, 0);
        Wire.PutU32(w, (uint)g.Members.Count);
        w.Add(0);
        PutBlockText(w, g.Promotion ?? "", 256, true);
        return w.ToArray();
    }

    public static byte[] AccountApplications(IReadOnlyList<(string Character, string Guild)> rows)
    {
        var w = new List<byte> { 1, (byte)Math.Min(255, rows.Count) };
        foreach (var row in rows.Take(255))
        {
            PutText(w, row.Character, 256);
            PutText(w, row.Guild, 256);
            w.Add(1);
        }
        return w.ToArray();
    }

    public static byte[] ApplicationList(IReadOnlyList<GuildApplicantInfo> rows)
    {
        var w = new List<byte> { 1 };
        Wire.PutU32(w, (uint)rows.Count);
        foreach (var r in rows)
        {
            Wire.PutU32(w, (uint)r.Id);
            PutText(w, r.Name, 512);
            w.Add(r.Job); w.Add(r.Grow); w.Add(r.Level); w.Add(0);
            PutBlockText(w, r.Message, 512);
            Wire.PutU32(w, (uint)Math.Clamp(r.Created, 0, uint.MaxValue));
            w.Add(0); w.Add(1);
        }
        return w.ToArray();
    }

    public static byte[] Invitation(Guild g, string inviter)
    {
        var w = new List<byte>();
        PutText(w, g.Name, 50);
        PutText(w, inviter, 128);
        PutText(w, "", 256);
        Wire.PutU32(w, 0);
        Wire.PutU16(w, (ushort)Math.Min(ushort.MaxValue, g.Members.Count));
        w.Add((byte)Math.Min(255, g.PurchasedContents.Count));
        foreach (uint c in g.PurchasedContents.OrderBy(x => x).Take(255)) w.Add((byte)c);
        Wire.PutU32(w, (uint)g.Id);
        PutText(w, MasterName(g), 48);
        Wire.PutU32(w, 0); Wire.PutU32(w, 0); Wire.PutU32(w, 0); Wire.PutU32(w, 0);
        w.Add(0); w.Add(0);
        return w.ToArray();
    }

    public static byte[] InvitationReply(bool accepted, string name)
    {
        var w = new List<byte> { (byte)(accepted ? 1 : 0) };
        PutText(w, name, 50);
        return w.ToArray();
    }

    public static byte[] Seceded(byte kind, string guild, string target)
    {
        var w = new List<byte> { 1, kind };
        PutText(w, guild, 50);
        w.Add(1);
        PutText(w, target, 50);
        return w.ToArray();
    }

    public static byte[] GradeChanged(string target, byte grade)
    {
        var w = new List<byte> { 1, 0, 1 };
        PutText(w, target, 512);
        w.Add(grade);
        return w.ToArray();
    }

    public static byte[] Delegated(string name)
    {
        var w = new List<byte>();
        PutText(w, name, 50);
        return w.ToArray();
    }

    public static byte[] MemberJoined(Guild g, int character, string name)
    {
        var w = new List<byte>();
        Wire.PutU32(w, (uint)g.Id);
        Wire.PutU32(w, (uint)character);
        PutText(w, g.Name, 31);
        PutText(w, name, 31);
        return w.ToArray();
    }

    public static byte[] MemberLeft(Guild g, int character, string name, byte kind)
    {
        var w = new List<byte>();
        Wire.PutU32(w, (uint)g.Id);
        Wire.PutU32(w, (uint)character);
        w.Add(kind);
        PutText(w, g.Name, 31);
        PutText(w, name, 31);
        w.Add(1);
        return w.ToArray();
    }

    public static byte[] Notice(string text)
    {
        var w = new List<byte>();
        PutBlockText(w, text ?? "", 256, true);
        return w.ToArray();
    }

    public static byte[] Memo(string name, string memo)
    {
        var w = new List<byte>();
        PutText(w, name, 31);
        PutText(w, memo ?? "", 21);
        return w.ToArray();
    }

    // ACK262 follows the native fixed-width cargo history record.
    public static byte[] CargoHistory(Guild g)
    {
        var rows = (g.CargoHistory ?? new()).Where(row => row != null).Take(50).ToArray();
        var w = new List<byte>(5 + 57 * rows.Length) { 1 };
        Wire.PutU32(w, (uint)rows.Length);
        foreach(var row in rows)
        {
            Wire.PutU32(w, (uint)Math.Clamp(row.Timestamp, 0, uint.MaxValue));
            w.Add(row.Kind);
            var name = new byte[30];
            Gbk.GetEncoder().Convert(row.Name.AsSpan(), name.AsSpan(0, 29), true, out _, out _, out _);
            w.AddRange(name);
            Wire.PutU32(w, row.Item);
            Wire.PutU32(w, row.Count);
            w.AddRange(row.Options is { Length: 14 } options ? options : new byte[14]);
        }
        return w.ToArray();
    }

    // ACK261 带前导成功字节；N237 不带。
    public static byte[] CargoSnapshot(Guild g, bool accepted)
    {
        var w = new List<byte>();
        if (accepted) w.Add(1);
        Wire.PutU32(w, (uint)Math.Max(0, g.CargoCapacity));
        Wire.PutU16(w, (ushort)Math.Min(ushort.MaxValue, g.CargoItems.Count));
        foreach (var kv in g.CargoItems.OrderBy(k => k.Key))
        {
            var item = kv.Value;
            var dur = item.Durability >= 0 ? new Dictionary<int, int> { [kv.Key] = item.Durability } : null;
            Dictionary<int, CharStore.CraftState>? craft = null;
            if (!string.IsNullOrEmpty(item.Craft))
            {
                try
                {
                    var st = System.Text.Json.JsonSerializer.Deserialize<CharStore.CraftState>(item.Craft!);
                    if (st != null && st.Item == item.ItemId) craft = new Dictionary<int, CharStore.CraftState> { [kv.Key] = st };
                }
                catch { }
            }
            Dictionary<int, (byte Count, byte[] Ids, byte[] W1, byte[] W2)>? seals = null;
            if (item.Seal is { Count: > 0 } seal)
                seals = new() { [kv.Key] = (seal.Count, seal.Ids, seal.W1, seal.W2) };
            var row156 = Packets.UpdateItem14(kv.Key, item.ItemId, item.Count, seals, dur, craft);
            w.AddRange(row156.AsSpan(3));
        }
        return w.ToArray();
    }

    public static byte[] CargoPushAccepted(byte list, ushort sourceSlot, uint count, ushort destinationSlot)
    {
        var w = new List<byte> { 1, list };
        Wire.PutU16(w, sourceSlot); Wire.PutU32(w, count); Wire.PutU16(w, destinationSlot);
        return w.ToArray();
    }

    public static byte[] CargoPopAccepted(ushort cargoSlot, byte list, ushort destinationSlot, uint count)
    {
        var w = new List<byte> { 1 };
        Wire.PutU16(w, cargoSlot); w.Add(list); Wire.PutU16(w, destinationSlot); Wire.PutU32(w, count);
        return w.ToArray();
    }

    public static byte[] CargoMoveAccepted(ushort sourceSlot, ushort destinationSlot)
    {
        var w = new List<byte> { 1 };
        Wire.PutU16(w, sourceSlot); Wire.PutU16(w, destinationSlot);
        return w.ToArray();
    }

    public static byte[] ContentPurchased(uint contentId)
    {
        var w = new List<byte> { 1, 0 };
        Wire.PutU32(w, contentId);
        return w.ToArray();
    }

    public static byte[] DungeonInfo(Guild g)
    {
        (uint Id, uint GaugePerClear)[] rules =
        {
            (8500, 150), (8503, 75), (8504, 75), (8505, 50), (8507, 50), (8508, 30),
        };
        var w = new List<byte> { 1 };
        Wire.PutU32(w, 0); Wire.PutU32(w, 0); Wire.PutU32(w, 0);
        Wire.PutU32(w, (uint)rules.Length);
        foreach (var rule in rules)
        {
            uint gauge = g.DungeonGauges.GetValueOrDefault(rule.Id, 0u);
            if (gauge > 10000) gauge = 10000;
            uint count = gauge / rule.GaugePerClear;
            if (gauge == 10000 && gauge % rule.GaugePerClear != 0) count++;
            Wire.PutU32(w, rule.Id);
            Wire.PutU32(w, count);
        }
        return w.ToArray();
    }

    public static byte[] HallActionResult(uint action, uint error = 0)
    {
        var w = new List<byte> { 1 };
        Wire.PutU32(w, action); Wire.PutU32(w, error);
        return w.ToArray();
    }

    // N65 公会聊天（LocalChatPackets.Guild 格式：kind6 + 3 个保留 U8 + DSTR 发言人 + U8(1) + DSTR 内容 + DSTR(空)）
    public static byte[] GuildChat65(string speaker, string message)
    {
        var w = new List<byte> { 6, 0, 0, 0 };
        PutText(w, speaker, 31);
        w.Add(1);
        PutText(w, message, 256);
        PutText(w, "", 17);
        return w.ToArray();
    }
}

public sealed partial class GameServer
{
    private static readonly System.Text.RegularExpressions.Regex GuildNamePattern = new(@"^[\p{L}\p{Nd}]{1,12}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    private void ApplyGuildTicket(GameSession s, CharRow row)
    {
        if (!ReferenceEquals(row, s.Selected)) ApplyTicketRow(s, row);
    }

    private IEnumerable<GameSession> OnlineGuildSessions(Guild g)
    {
        foreach (var kv in _online.ToArray())
        {
            var v = kv.Value;
            if (v == null || !CurrentPlayer(v) || v.Selected == null || v.Stream == null) continue;
            if (v.Account != v.Selected.AccountId) continue;
            if (g.Members.ContainsKey(v.Selected.Id)) yield return v;
        }
    }

    private GameSession? FindOnlineCharacter(int characterId)
    {
        if (!_online.TryGetValue(characterId, out var peer)) return null;
        if (peer == null || !CurrentPlayer(peer) || peer.Selected?.Id != characterId || peer.Stream == null) return null;
        return peer;
    }

    private async Task SendGuildInfoAsync(Stream stream, GameSession s, Guild g, byte grade, string what = "guild-info", bool hall = true)
    {
        await SendAsync(stream, s, 0, 70, GuildClientPackets.Info(g, grade), what + "-70");
        await SendAsync(stream, s, 0, 127, new byte[] { grade }, what + "-127");
        if (hall)
        {
            await SendAsync(stream, s, 0, 1819, GuildClientPackets.Hall(g), what + "-1819");
            await SendAsync(stream, s, 0, 1821, GuildClientPackets.BenefitInfoAll(g, DateTimeOffset.UtcNow), what + "-1821");
        }
    }

    private async Task SendGuildInfoToSessionAsync(GameSession target, Guild g, byte grade, string what)
    {
        if (target.Stream == null) return;
        await SendToSessionAsync(target, 0, 70, GuildClientPackets.Info(g, grade), what + "-70");
        await SendToSessionAsync(target, 0, 127, new byte[] { grade }, what + "-127");
        await SendToSessionAsync(target, 0, 1819, GuildClientPackets.Hall(g), what + "-1819");
        await SendToSessionAsync(target, 0, 1821, GuildClientPackets.BenefitInfoAll(g, DateTimeOffset.UtcNow), what + "-1821");
    }

    private async Task SendGuildActor2Async(GameSession target, string what)
    {
        if (target.Stream == null) return;
        await SendToSessionAsync(target, 0, 2, UserInfo637For(target, 2), what);
    }

    private async Task SendGuildBagAsync(Stream stream, GameSession s, string what)
    {
        var cur = s.Selected;
        if (cur == null) return;
        uint gold = (uint)Math.Max(0, CharStore.GetGold(cur));
        var inv = CharStore.GetInventory(cur);
        var bag = s.Phase == "Town"
            ? Packets.ItemMain13Town(gold, inv, (ushort)CharStore.GetExpansionExtraSlots(cur), CharStore.GetUnsealed(cur), CharStore.GetDurability(cur), CharStore.GetItemEnchant(cur), CharStore.GetBagSortLocks(cur))
            : Packets.ItemMain13(gold, inv, (ushort)CharStore.GetExpansionExtraSlots(cur), CharStore.GetUnsealed(cur), CharStore.GetDurability(cur), CharStore.GetItemEnchant(cur), CharStore.GetBagSortLocks(cur));
        await SendAsync(stream, s, 0, 13, bag, what + "-13");
    }

    private async Task RestoreGuildInTownAsync(Stream stream, GameSession s)
    {
        if (s.Selected == null || s.Account == null) return;
        var res = _store.AwardGuildAttendance(s.Selected);
        if (res == null) return;
        var g = res.Guild;
        byte grade = g.GradeOf(s.Selected.Id);
        _log.Write($"DIAG guild-restore id={s.Selected.Id} guild={g.Id} master={g.Master} storedGrade={(g.Members.TryGetValue(s.Selected.Id, out var mem) ? mem.Grade : (byte)255)} grade={grade} attendance={res.Granted} funds={g.PublicFunds} exp={g.Experience}");
        await SendGuildInfoAsync(stream, s, g, grade, "town-guild-restore");
        if(g.Circles.Count>0)await CircleListsAsync(s,g);
        if(g.Envelopes.Count>0)await EnvelopeCountAsync(s,g,_store.ReadGuildBook(),DateTimeOffset.UtcNow);
    }

    private async Task AwardGuildDungeonClearAsync(Stream stream, GameSession s)
    {
        if (s.Selected == null || s.Account == null || s.DungeonEnteredAt == default) return;
        try
        {
            var r = _store.AwardGuildDungeonClear(s.Selected, s.DungeonId, s.DungeonEnteredAt.UtcTicks);
            if (r == null || !r.Granted) return;
            await SendAsync(stream, s, 0, 70, GuildClientPackets.Info(r.Guild, r.Guild.GradeOf(s.Selected.Id)), "guild-clear70");
            _log.Write($"DIAG guild-clear-award id={s.Selected.Id} guild={r.Guild.Id} dungeon={s.DungeonId} funds=+{r.AddedFunds} totalFunds={r.Guild.PublicFunds} coin=+{r.AddedCoin} exp={r.Guild.Experience} week={r.Guild.WeeklyContribution}");
        }
        catch (Exception ex)
        {
            _log.Write($"DIAG guild-clear-award-failed id={s.Selected.Id} dungeon={s.DungeonId} error={ex.GetType().Name}:{ex.Message}");
        }
    }

    private async Task HandleRequestUserChannelAsync(Stream stream, GameSession s, byte[] body)
    {
        int off = 1;
        if (body.Length < 5 || !GuildClientPackets.TryReadText(body, ref off, 49, out var name) || off != body.Length || name.Length == 0)
        {
            _log.Write($"DIAG user-channel-bad len={body.Length}");
            await SendAsync(stream, s, 1, 798, GuildClientPackets.UserChannelNotFound(1), "user-channel-notfound798");
            return;
        }
        byte serverGroup = body[0];
        var target = _online.Values.FirstOrDefault(v => v != null && CurrentPlayer(v) && v.Stream != null && v.Selected != null
            && v.Account == v.Selected.AccountId && string.Equals(v.Selected.Name, name, StringComparison.Ordinal));
        if (target?.Selected is not { } selected)
        {
            _log.Write($"DIAG user-channel-missing from={s.Selected?.Id} name={name}");
            await SendAsync(stream, s, 1, 798, GuildClientPackets.UserChannelNotFound(1), "user-channel-notfound798");
            return;
        }
        var channel = ChannelOp1For(target);
        byte channelGroup = channel[7];
        byte channelNo = channel[9];
        byte replyServerGroup = serverGroup != 0 ? serverGroup : channelGroup;
        await SendAsync(stream, s, 1, 798, GuildClientPackets.UserChannelFound(replyServerGroup, selected.Name, channelGroup, channelNo), "user-channel798");
        _log.Write($"DIAG user-channel from={s.Selected?.Id} target={selected.Id} name={selected.Name} sg={replyServerGroup} cg={channelGroup} ch={channelNo}");
    }

    private async Task HandleClientGuildAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        if (s.Selected == null || s.Account == null || s.Account != s.Selected.AccountId)
        {
            await SendAsync(stream, s, 1, op, GuildClientPackets.Rejected(0), "guild-unauth");
            return;
        }
        try
        {
            switch (op)
            {
                case 158:
                    break;
                case 156:
                {
                    int off = 0;
                    bool parsed = GuildClientPackets.TryReadText(body, ref off, 64, out var name) && off == body.Length;
                    var own = _store.GuildMembership(s.Selected.Id);
                    if (own != null)
                    {
                        s.ClientGuildName = null;
                        await SendAsync(stream, s, 1, 156, GuildClientPackets.Rejected(0), "guild-name-owned156");
                        break;
                    }
                    if (!parsed || !GuildNamePattern.IsMatch(name) || !CharStore.IsValidGuildName(name))
                    {
                        s.ClientGuildName = null;
                        await SendAsync(stream, s, 1, 156, GuildClientPackets.Rejected(0), "guild-name-invalid156");
                        break;
                    }
                    s.ClientGuildName = name;
                    bool available = !_store.ReadGuildBook().Guilds.Any(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (!available) s.ClientGuildName = null;
                    await SendAsync(stream, s, 1, 156, available ? GuildClientPackets.Accepted() : GuildClientPackets.Rejected(107), "guild-name-check156");
                    _log.Write($"DIAG guild-name-check id={s.Selected.Id} name={name} owned=False available={available}");
                    break;
                }
                case 731:
                {
                    int off = 0;
                    if (s.ClientGuildName == null || !GuildClientPackets.TryReadText(body, ref off, 255, out var intro, true) || off != body.Length
                        || intro.Length > 80 || intro.Any(c => char.IsControl(c) && c is not ('\r' or '\n')))
                    { await SendAsync(stream, s, 1, 731, GuildClientPackets.Rejected(0), "guild-intro-reject731"); break; }
                    s.ClientGuildIntro = intro;
                    await SendAsync(stream, s, 1, 731, GuildClientPackets.Accepted(), "guild-intro731");
                    break;
                }
                case 733:
                {
                    int off = 1;
                    if (body.Length < 1 || s.ClientGuildName == null || body[0] is < 1 or > 249
                        || !GuildClientPackets.TryReadText(body, ref off, 255, out var witness) || off != body.Length || witness.Length == 0)
                    { await SendAsync(stream, s, 1, 733, GuildClientPackets.Rejected(0), "guild-invite-reject733"); break; }
                    s.ClientGuildWitness = witness;
                    s.ClientGuildCertified = true;
                    await SendAsync(stream, s, 1, 733, GuildClientPackets.Accepted(), "guild-invite733");
                    await SendAsync(stream, s, 0, 673, new byte[] { 1 }, "guild-certified673");
                    _log.Write($"DIAG guild-invite id={s.Selected.Id} witness={witness} autoAccepted=true");
                    break;
                }
                case 734:
                {
                    if (body.Length != 1 || body[0] > 1) { await SendAsync(stream, s, 1, 734, GuildClientPackets.Rejected(0), "guild-cert-answer-reject734"); break; }
                    s.ClientGuildCertified = body[0] == 1;
                    await SendAsync(stream, s, 1, 734, GuildClientPackets.Accepted(), "guild-cert-answer734");
                    await SendAsync(stream, s, 0, 673, new byte[] { (byte)(s.ClientGuildCertified ? 1 : 0) }, "guild-cert-answer673");
                    break;
                }
                case 735:
                    s.ClientGuildName = null; s.ClientGuildIntro = null; s.ClientGuildWitness = null; s.ClientGuildCertified = false;
                    break;
                case 68:
                {
                    uint arg = body.Length == 4 ? BitConverter.ToUInt32(body, 0) : 0;
                    if (body.Length != 4 || arg != 1 || s.ClientGuildName == null)
                    {
                        await SendAsync(stream, s, 1, 68, GuildClientPackets.Rejected(0), "guild-create-reject68");
                        _log.Write($"DIAG guild-create-rejected id={s.Selected.Id} len={body.Length} arg={arg} name={s.ClientGuildName ?? "-"}");
                        break;
                    }
                    string guildName = s.ClientGuildName;
                    string intro = s.ClientGuildIntro ?? "";
                    GuildCreateResult created;
                    try { created = _store.CreateGuildClient(s.Selected, guildName, intro); }
                    catch (GuildOpException ex)
                    {
                        _log.Write($"DIAG guild-create-failed id={s.Selected.Id} name={guildName} error={ex.Message}");
                        await SendAsync(stream, s, 1, 68, GuildClientPackets.Rejected(0), "guild-create-reject68");
                        break;
                    }
                    ApplyGuildTicket(s, created.Row);
                    s.ClientGuildName = null; s.ClientGuildIntro = null; s.ClientGuildWitness = null; s.ClientGuildCertified = false;
                    var g = created.Guild;
                    await SendAsync(stream, s, 1, 68, GuildClientPackets.Accepted(), "guild-created68");
                    await SendAsync(stream, s, 0, 71, GuildClientPackets.Created71(g), "guild-created71");
                    await SendGuildInfoAsync(stream, s, g, 1, "guild-created", hall: false);
                    await SendGuildActor2Async(s, "guild-created-actor2");
                    await SendGuildBagAsync(stream, s, "guild-created-bag");
                    await SendAsync(stream, s, 0, 1819, GuildClientPackets.Hall(g), "guild-created-1819");
                    _log.Write($"DIAG guild-created id={s.Selected.Id} guild={g.Id} name={g.Name} master={g.Master} isMaster={GuildClientPackets.Info(g, 1)[8]} gold={CharStore.GetGold(s.Selected)}");
                    break;
                }
                case 339:
                case 1761:
                {
                    var res = _store.AwardGuildAttendance(s.Selected);
                    if (res != null) await SendGuildInfoAsync(stream, s, res.Guild, res.Guild.GradeOf(s.Selected.Id), "guild-refresh");
                    break;
                }
                case 67:
                {
                    var g = _store.GuildMembership(s.Selected.Id);
                    if (g == null) { await SendAsync(stream, s, 1, 67, GuildClientPackets.Rejected(0), "guild-members67-reject"); break; }
                    await SendAsync(stream, s, 1, 67, GuildClientPackets.Members(g, id => _store.FindCharacter(id), id => OnlineGuildSessions(g).FirstOrDefault(x => x.Selected?.Id == id) != null ? (byte)1 : (byte)255, false), "guild-members67");
                    break;
                }
                case 140:
                {
                    uint arg = body.Length == 4 ? BitConverter.ToUInt32(body, 0) : 0;
                    if (body.Length != 4) { await SendAsync(stream, s, 1, 140, GuildClientPackets.Rejected(0), "guild-members140-bad"); break; }
                    var g = _store.GuildMembership(s.Selected.Id);
                    if (g == null)
                    {
                        if (arg == 0) await SendAsync(stream, s, 1, 140, GuildClientPackets.EmptyMembers(), "guild-members-empty140");
                        else await SendAsync(stream, s, 1, 140, GuildClientPackets.Rejected(0), "guild-members140-reject");
                        break;
                    }
                    if (arg != 0 && arg != (uint)g.Id) { await SendAsync(stream, s, 1, 140, GuildClientPackets.Rejected(0), "guild-members140-reject"); break; }
                    await SendAsync(stream, s, 1, 140, GuildClientPackets.Members(g, id => _store.FindCharacter(id), id => OnlineGuildSessions(g).FirstOrDefault(x => x.Selected?.Id == id) != null ? (byte)1 : (byte)255, true), "guild-members140");
                    break;
                }
                case 1447:
                {
                    var g = _store.GuildMembership(s.Selected.Id);
                    if (g == null) { await SendAsync(stream, s, 1, 1447, GuildClientPackets.Rejected(0), "guild-grade-rows-reject1447"); break; }
                    foreach (var page in GuildClientPackets.MemberGradePages(g))
                        await SendAsync(stream, s, 1, page.Opcode, page.Body, "guild-grade-page" + page.Opcode);
                    break;
                }
                case 1445:
                {
                    byte mode = body.Length > 0 ? body[0] : (byte)0;
                    int off = 1;
                    string query = ""; uint tags = 0; byte page = 0;
                    bool ok = false;
                    if (mode == 2)
                    {
                        if (body.Length == 6) { tags = BitConverter.ToUInt32(body, 1); page = body[5]; ok = (tags & ~0x7Fu) == 0 && BitOperations.PopCount(tags) <= 3; }
                    }
                    else if (mode is 0 or 1)
                    {
                        ok = GuildClientPackets.TryReadText(body, ref off, 60, out query) && off == body.Length && query.Length <= 30;
                    }
                    if (!ok)
                    { await SendAsync(stream, s, 1, 1445, GuildClientPackets.Rejected(0), "guild-dir-reject1445"); break; }
                    var (guilds, total) = _store.SearchGuilds(mode, query, tags, page);
                    await SendAsync(stream, s, 1, 1445, GuildClientPackets.Directory((uint)total, page, guilds, null), "guild-dir1445");
                    break;
                }
                case 1446:
                {
                    var book = _store.ReadGuildBook();
                    var guilds = new Dictionary<int, Guild>();
                    var members = new List<(uint Guild, string Character)>();
                    foreach (var ch in _store.ListCharacters(s.Account))
                    {
                        foreach (var g in book.Guilds.Where(x => x.Applications.Contains(ch.Id) || x.Members.ContainsKey(ch.Id)))
                            guilds[g.Id] = g;
                        var own = book.Guilds.FirstOrDefault(x => x.Members.ContainsKey(ch.Id));
                        if (own != null) members.Add(((uint)own.Id, ch.Name));
                    }
                    await SendAsync(stream, s, 1, 1446, GuildClientPackets.Directory(0, 0, guilds.Values.OrderBy(g => g.Id).ToList(), members), "guild-account-dir1446");
                    break;
                }
                case 737:
                {
                    int off = 0;
                    if (!GuildClientPackets.TryReadText(body, ref off, 64, out var name) || off + 4 != body.Length)
                    { await SendAsync(stream, s, 1, 737, GuildClientPackets.Rejected(0), "guild-detail-reject737"); break; }
                    uint arg = BitConverter.ToUInt32(body, off);
                    if (arg > 1 || !CharStore.IsValidGuildName(name)) { await SendAsync(stream, s, 1, 737, GuildClientPackets.Rejected(0), "guild-detail-reject737"); break; }
                    var guild = _store.GuildDetail(name);
                    if (guild == null) { await SendAsync(stream, s, 1, 737, GuildClientPackets.Rejected(0), "guild-detail-reject737"); break; }
                    await SendAsync(stream, s, 1, 737, GuildClientPackets.DirectoryDetail(guild), "guild-detail737");
                    break;
                }
                case 365:
                {
                    var pending = _store.FindPendingApplication(s.Selected.Id);
                    await SendAsync(stream, s, 0, 308, GuildClientPackets.PendingApplication(pending), "guild-pending308");
                    break;
                }
                case 348:
                {
                    int off = 0;
                    if (!GuildClientPackets.TryReadText(body, ref off, 14, out var guildName)
                        || !GuildClientPackets.TryReadText(body, ref off, 160, out var message) || off != body.Length)
                    { await SendAsync(stream, s, 1, 348, GuildClientPackets.Rejected(0), "guild-apply-reject348"); break; }
                    GuildApplyResult res;
                    try { res = _store.ApplyGuild(s.Selected, guildName, message); }
                    catch (GuildOpException ex)
                    {
                        _log.Write($"DIAG guild-apply-failed id={s.Selected.Id} guild={guildName} error={ex.Message}");
                        await SendAsync(stream, s, 1, 348, GuildClientPackets.Rejected(0), "guild-apply-reject348");
                        break;
                    }
                    var g = res.Guild;
                    await SendAsync(stream, s, 1, 348, GuildClientPackets.Applied(g), "guild-apply348");
                    if (res.Joined)
                    {
                        byte grade = 4;
                        await SendAsync(stream, s, 0, 58, GuildClientPackets.MemberJoined(g, s.Selected.Id, s.Selected.Name), "guild-apply-join58");
                        await SendGuildActor2Async(s, "guild-apply-join2");
                        await SendGuildInfoAsync(stream, s, g, grade, "guild-apply-join");
                        await SendAsync(stream, s, 0, 308, new byte[] { 0 }, "guild-apply-join308");
                        foreach (var peer in OnlineGuildSessions(g))
                        {
                            if (peer == s) continue;
                            await SendToSessionAsync(peer, 0, 58, GuildClientPackets.MemberJoined(g, s.Selected.Id, s.Selected.Name), "guild-apply-join-peer58");
                            await SendGuildInfoToSessionAsync(peer, g, g.GradeOf(peer.Selected!.Id), "guild-apply-join-peer");
                        }
                    }
                    _log.Write($"DIAG guild-applied id={s.Selected.Id} guild={g.Id} name={g.Name} joined={res.Joined}");
                    break;
                }
                case 349:
                {
                    if (body.Length != 4) { _log.Write($"DIAG guild-cancel-badlen id={s.Selected.Id} len={body.Length}"); break; }
                    int gid = (int)BitConverter.ToUInt32(body, 0);
                    try { s.Selected = _store.CancelGuildApplication(s.Selected, gid); ApplyGuildTicket(s, s.Selected); }
                    catch (GuildOpException ex)
                    {
                        _log.Write($"DIAG guild-cancel-failed id={s.Selected.Id} guild={gid} error={ex.Message}");
                        await SendAsync(stream, s, 0, 488, CrystalNotice488("公会申请撤回失败，请刷新申请状态。"), "guild-cancel-notice488");
                    }
                    break;
                }
                case 352:
                {
                    try
                    {
                        var rows = _store.ApplicantsOf(s.Selected);
                        await SendAsync(stream, s, 1, 352, GuildClientPackets.ApplicationList(rows), "guild-applicants352");
                    }
                    catch (GuildOpException)
                    {
                        await SendAsync(stream, s, 1, 352, GuildClientPackets.Rejected(36), "guild-applicants-reject352");
                    }
                    break;
                }
                case 350:
                {
                    if (body.Length != 5 || body[4] != 1)
                    {
                        var fail = new List<byte> { 0, 0, 0 }; fail.AddRange(body);
                        await SendAsync(stream, s, 1, 350, fail.ToArray(), "guild-approve-reject350");
                        await SendApplicantListAsync(stream, s);
                        break;
                    }
                    int applicant = (int)BitConverter.ToUInt32(body, 0);
                    GuildApproveResult ok;
                    try { ok = _store.ApproveGuildApplication(s.Selected, applicant); }
                    catch (GuildOpException ex)
                    {
                        _log.Write($"DIAG guild-approve-failed id={s.Selected.Id} applicant={applicant} error={ex.Message}");
                        var fail = new List<byte> { 0, 0, 0 }; fail.AddRange(body);
                        await SendAsync(stream, s, 1, 350, fail.ToArray(), "guild-approve-reject350");
                        await SendApplicantListAsync(stream, s);
                        break;
                    }
                    var g = ok.Guild;
                    var ack = new List<byte> { 1 }; ack.AddRange(body);
                    await SendAsync(stream, s, 1, 350, ack.ToArray(), "guild-approve350");
                    await SendAsync(stream, s, 0, 58, GuildClientPackets.MemberJoined(g, applicant, ok.ApplicantName), "guild-approve58-self");
                    await SendGuildInfoAsync(stream, s, g, g.GradeOf(s.Selected.Id), "guild-approve-self");
                    await SendApplicantListAsync(stream, s);
                    var peer = FindOnlineCharacter(applicant);
                    if (peer != null && peer != s)
                    {
                        await SendToSessionAsync(peer, 0, 58, GuildClientPackets.MemberJoined(g, applicant, ok.ApplicantName), "guild-approve58-peer");
                        await SendGuildActor2Async(peer, "guild-approve-actor2-peer");
                        await SendGuildInfoToSessionAsync(peer, g, 4, "guild-approve-peer");
                        await SendToSessionAsync(peer, 0, 308, new byte[] { 0 }, "guild-approve308-peer");
                    }
                    foreach (var online in OnlineGuildSessions(g))
                    {
                        if (online == s || online == peer) continue;
                        await SendToSessionAsync(online, 0, 58, GuildClientPackets.MemberJoined(g, applicant, ok.ApplicantName), "guild-approve58-broadcast");
                        await SendGuildInfoToSessionAsync(online, g, g.GradeOf(online.Selected!.Id), "guild-approve-broadcast");
                    }
                    _log.Write($"DIAG guild-approved id={s.Selected.Id} guild={g.Id} applicant={applicant}");
                    break;
                }
                case 351:
                {
                    if (body.Length != 8) { await SendApplicantListAsync(stream, s); break; }
                    int applicant = (int)BitConverter.ToUInt32(body, 0);
                    try { _store.DenyGuildApplication(s.Selected, applicant); }
                    catch (GuildOpException ex) { _log.Write($"DIAG guild-deny-failed id={s.Selected.Id} applicant={applicant} error={ex.Message}"); }
                    await SendApplicantListAsync(stream, s);
                    break;
                }
                case 736:
                {
                    var appRows = new List<(string Character, string Guild)>();
                    var book = _store.ReadGuildBook();
                    foreach (var ch in _store.ListCharacters(s.Account))
                        foreach (var g in book.Guilds.Where(x => x.Applications.Contains(ch.Id)))
                            appRows.Add((ch.Name, g.Name));
                    await SendAsync(stream, s, 1, 736, GuildClientPackets.AccountApplications(appRows), "guild-account-applications736");
                    break;
                }
                case 151:
                {
                    int off = 1;
                    if (body.Length < 1 || body[0] != 1 || !GuildClientPackets.TryReadText(body, ref off, 19, out var targetName) || off != body.Length)
                    { await SendAsync(stream, s, 1, 151, GuildClientPackets.Rejected(0), "guild-invite-reject151"); break; }
                    var peer = _online.Values.FirstOrDefault(x => x != null && CurrentPlayer(x) && x.Selected != null && x.Selected.Name == targetName && x.Stream != null);
                    if (peer == null || peer.Phase != "Town")
                    {
                        await SendAsync(stream, s, 1, 151, GuildClientPackets.Rejected(0), "guild-invite-notonline151");
                        await SendAsync(stream, s, 0, 488, CrystalNotice488("对方不在线或不在城镇，无法邀请。"), "guild-invite-notonline488");
                        break;
                    }
                    (CharRow Row, Guild Guild, string TargetName) inv;
                    try { inv = _store.InviteGuildMember(s.Selected, peer.Selected!.Id, peer.Selected.Name); }
                    catch (GuildOpException ex)
                    {
                        _log.Write($"DIAG guild-invite-failed id={s.Selected.Id} target={peer.Selected?.Id} error={ex.Message}");
                        await SendAsync(stream, s, 1, 151, GuildClientPackets.Rejected(0), "guild-invite-reject151");
                        await SendAsync(stream, s, 0, 488, CrystalNotice488(ex.Message), "guild-invite-reject488");
                        break;
                    }
                    long expire = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 120;
                    peer.GuildInviteGuild = inv.Guild.Id;
                    peer.GuildInviteFrom = s.Selected.Id;
                    peer.GuildInviteExpires = expire;
                    await SendAsync(stream, s, 1, 151, GuildClientPackets.Accepted(), "guild-invite151");
                    await SendToSessionAsync(peer, 0, 147, GuildClientPackets.Invitation(inv.Guild, s.Selected.Name), "guild-invite147");
                    _log.Write($"DIAG guild-invited id={s.Selected.Id} guild={inv.Guild.Id} target={peer.Selected.Id}");
                    break;
                }
                case 152:
                {
                    if (body.Length != 1 || body[0] > 1) { await SendAsync(stream, s, 1, 152, GuildClientPackets.Rejected(0), "guild-invite-reply-bad152"); break; }
                    long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    if (s.GuildInviteGuild == 0 || s.GuildInviteExpires <= now)
                    {
                        s.GuildInviteGuild = 0;
                        await SendAsync(stream, s, 1, 152, GuildClientPackets.Rejected(0), "guild-invite-expired152");
                        break;
                    }
                    bool accept = body[0] == 1;
                    int guildId = s.GuildInviteGuild;
                    int inviterId = s.GuildInviteFrom;
                    GuildInviteResponse res;
                    try { res = _store.RespondGuildInvite(s.Selected, guildId, accept); }
                    catch (GuildOpException ex)
                    {
                        s.GuildInviteGuild = 0;
                        await SendAsync(stream, s, 1, 152, GuildClientPackets.Rejected(0), "guild-invite-reject152");
                        await SendAsync(stream, s, 0, 488, CrystalNotice488(ex.Message), "guild-invite-reject488");
                        break;
                    }
                    s.GuildInviteGuild = 0;
                    await SendAsync(stream, s, 1, 152, GuildClientPackets.Accepted(), "guild-invite-reply152");
                    var inviter = FindOnlineCharacter(inviterId);
                    if (inviter != null)
                        await SendToSessionAsync(inviter, 0, 148, GuildClientPackets.InvitationReply(accept, s.Selected.Name), "guild-invite-reply148");
                    if (res.Joined)
                    {
                        var g = res.Guild;
                        await SendAsync(stream, s, 0, 58, GuildClientPackets.MemberJoined(g, s.Selected.Id, s.Selected.Name), "guild-invite-join58");
                        await SendGuildActor2Async(s, "guild-invite-join2");
                        await SendGuildInfoAsync(stream, s, g, 4, "guild-invite-join");
                        foreach (var online in OnlineGuildSessions(g))
                        {
                            if (online == s || online == inviter) continue;
                            await SendToSessionAsync(online, 0, 58, GuildClientPackets.MemberJoined(g, s.Selected.Id, s.Selected.Name), "guild-invite-join58-broadcast");
                            await SendGuildInfoToSessionAsync(online, g, g.GradeOf(online.Selected!.Id), "guild-invite-join-broadcast");
                        }
                        _log.Write($"DIAG guild-invite-joined id={s.Selected.Id} guild={g.Id}");
                    }
                    break;
                }
                case 153:
                {
                    int off = 1;
                    if (body.Length < 1 || !GuildClientPackets.TryReadText(body, ref off, 19, out var name) || off != body.Length)
                    { await SendAsync(stream, s, 1, 153, GuildClientPackets.Rejected(0), "guild-leave-bad153"); break; }
                    bool leave = body[0] == 0 && name.Length == 0;
                    if (!leave && (body[0] != 1 || name.Length == 0)) { await SendAsync(stream, s, 1, 153, GuildClientPackets.Rejected(0), "guild-leave-bad153"); break; }
                    var before = _store.GuildMembership(s.Selected.Id);
                    if (before == null) { await SendAsync(stream, s, 1, 153, GuildClientPackets.Rejected(0), "guild-leave-noguild153"); break; }
                    int targetId = s.Selected.Id;
                    string targetName = s.Selected.Name;
                    if (!leave)
                    {
                        var kv = before.Members.FirstOrDefault(k => k.Value.Name == name);
                        if (kv.Key == 0) { await SendAsync(stream, s, 1, 153, GuildClientPackets.Rejected(0), "guild-leave-target153"); break; }
                        targetId = kv.Key; targetName = kv.Value.Name;
                    }
                    (CharRow Row, Guild Guild, int TargetId, string TargetName, byte Kind) r;
                    try { r = _store.LeaveOrKickGuild(s.Selected, !leave, targetId, targetName); }
                    catch (GuildOpException ex)
                    {
                        _log.Write($"DIAG guild-leave-failed id={s.Selected.Id} target={targetId} kick={!leave} error={ex.Message}");
                        await SendAsync(stream, s, 1, 153, GuildClientPackets.Rejected(0), "guild-leave-reject153");
                        await SendAsync(stream, s, 0, 488, CrystalNotice488(ex.Message), "guild-leave-reject488");
                        break;
                    }
                    var g = r.Guild;
                    await SendAsync(stream, s, 1, 153, GuildClientPackets.Seceded(r.Kind, g.Name, r.TargetName), "guild-leave153");
                    var targetSess = FindOnlineCharacter(r.TargetId);
                    if (r.Kind == 1)
                    {
                        await SendAsync(stream, s, 0, 151, Array.Empty<byte>(), "guild-leave-cleared151");
                        await SendGuildActor2Async(s, "guild-leave-actor2-self");
                    }
                    if (targetSess != null && r.Kind == 2)
                    {
                        await SendToSessionAsync(targetSess, 0, 151, Array.Empty<byte>(), "guild-kick-cleared151");
                        await SendGuildActor2Async(targetSess, "guild-kick-actor2");
                    }
                    foreach (var online in OnlineGuildSessions(g))
                    {
                        await SendToSessionAsync(online, 0, 59, GuildClientPackets.MemberLeft(g, r.TargetId, r.TargetName, r.Kind), "guild-leave59");
                        if (online.Selected?.Id == r.TargetId) await SendGuildActor2Async(online, "guild-leave-actor2");
                        await SendGuildInfoToSessionAsync(online, g, g.GradeOf(online.Selected!.Id), "guild-leave-info");
                    }
                    _log.Write($"DIAG guild-leaved id={s.Selected.Id} guild={g.Id} target={r.TargetId} kind={r.Kind}");
                    break;
                }
                case 126:
                {
                    int off = 1;
                    if (body.Length < 2 || body[0] != 1 || !GuildClientPackets.TryReadText(body, ref off, 19, out var name) || off + 1 != body.Length)
                    { await SendAsync(stream, s, 1, 126, GuildClientPackets.Rejected(0), "guild-grade-bad126"); break; }
                    byte grade = body[off];
                    var before = _store.GuildMembership(s.Selected.Id);
                    if (before == null) { await SendAsync(stream, s, 1, 126, GuildClientPackets.Rejected(0), "guild-grade-noguild126"); break; }
                    var kv = before.Members.FirstOrDefault(k => k.Value.Name == name);
                    if (kv.Key == 0) { await SendAsync(stream, s, 1, 126, GuildClientPackets.Rejected(0), "guild-grade-target126"); break; }
                    (CharRow Row, Guild Guild, string TargetName, byte Grade) r;
                    try { r = _store.SetGuildGrade(s.Selected, kv.Key, grade, kv.Value.Name); }
                    catch (GuildOpException ex)
                    {
                        _log.Write($"DIAG guild-grade-failed id={s.Selected.Id} target={kv.Key} grade={grade} error={ex.Message}");
                        await SendAsync(stream, s, 1, 126, GuildClientPackets.Rejected(0), "guild-grade-reject126");
                        break;
                    }
                    var g = r.Guild;
                    await SendAsync(stream, s, 1, 126, GuildClientPackets.GradeChanged(r.TargetName, r.Grade), "guild-grade126");
                    foreach (var online in OnlineGuildSessions(g))
                    {
                        if (online.Selected?.Id == kv.Key)
                        {
                            await SendToSessionAsync(online, 0, 140, new byte[] { r.Grade }, "guild-grade140");
                            await SendGuildActor2Async(online, "guild-grade-actor2");
                        }
                        await SendGuildInfoToSessionAsync(online, g, g.GradeOf(online.Selected!.Id), "guild-grade-info");
                    }
                    _log.Write($"DIAG guild-graded id={s.Selected.Id} target={kv.Key} grade={grade}");
                    break;
                }
                case 155:
                {
                    int off = 1;
                    if (body.Length < 1 || body[0] != 1 || !GuildClientPackets.TryReadText(body, ref off, 19, out var name) || off != body.Length)
                    { await SendAsync(stream, s, 1, 155, GuildClientPackets.Rejected(0), "guild-delegate-bad155"); break; }
                    var before = _store.GuildMembership(s.Selected.Id);
                    if (before == null) { await SendAsync(stream, s, 1, 155, GuildClientPackets.Rejected(0), "guild-delegate-noguild155"); break; }
                    var kv = before.Members.FirstOrDefault(k => k.Value.Name == name);
                    if (kv.Key == 0) { await SendAsync(stream, s, 1, 155, GuildClientPackets.Rejected(0), "guild-delegate-target155"); break; }
                    (CharRow Row, Guild Guild, string TargetName) r;
                    try { r = _store.DelegateGuildMaster(s.Selected, kv.Key, kv.Value.Name); }
                    catch (GuildOpException ex)
                    {
                        _log.Write($"DIAG guild-delegate-failed id={s.Selected.Id} target={kv.Key} error={ex.Message}");
                        await SendAsync(stream, s, 1, 155, GuildClientPackets.Rejected(0), "guild-delegate-reject155");
                        await SendAsync(stream, s, 0, 488, CrystalNotice488(ex.Message), "guild-delegate-reject488");
                        break;
                    }
                    var g = r.Guild;
                    await SendAsync(stream, s, 1, 155, GuildClientPackets.Accepted(), "guild-delegate155");
                    foreach (var online in OnlineGuildSessions(g))
                    {
                        bool isNewMaster = online.Selected?.Id == kv.Key;
                        bool isOldMaster = online.Selected?.Id == s.Selected.Id;
                        if (isNewMaster)
                            await SendToSessionAsync(online, 0, 150, Array.Empty<byte>(), "guild-delegate150");
                        await SendToSessionAsync(online, 0, 149, GuildClientPackets.Delegated(r.TargetName), "guild-delegate149");
                        if (isNewMaster)
                            await SendToSessionAsync(online, 0, 140, new byte[] { 1 }, "guild-delegate-grade140-new");
                        else if (isOldMaster)
                            await SendToSessionAsync(online, 0, 140, new byte[] { 2 }, "guild-delegate-grade140-old");
                        if (isNewMaster || isOldMaster)
                            await SendGuildActor2Async(online, "guild-delegate-actor2");
                        var own = g.GradeOf(online.Selected!.Id);
                        _log.Write($"DIAG guild-delegate-push id={online.Selected!.Id} grade={own} newMaster={isNewMaster} oldMaster={isOldMaster}");
                        await SendGuildInfoToSessionAsync(online, g, own, "guild-delegate-info");
                    }
                    _log.Write($"DIAG guild-delegated id={s.Selected.Id} guild={g.Id} target={kv.Key}");
                    break;
                }
                case 303:
                {
                    if (body.Length != 0) { await SendAsync(stream, s, 1, 303, GuildClientPackets.Rejected(0), "guild-dissolve-bad303"); break; }
                    (CharRow Row, Guild Guild) r;
                    try { r = _store.DissolveGuild(s.Selected); }
                    catch (GuildOpException ex)
                    {
                        _log.Write($"DIAG guild-dissolve-failed id={s.Selected.Id} error={ex.Message}");
                        await SendAsync(stream, s, 1, 303, GuildClientPackets.Rejected(0), "guild-dissolve-reject303");
                        await SendAsync(stream, s, 0, 488, CrystalNotice488(ex.Message), "guild-dissolve-reject488");
                        break;
                    }
                    await SendAsync(stream, s, 1, 303, GuildClientPackets.Accepted(), "guild-dissolve303");
                    foreach (var online in _online.Values.Distinct().Where(v => v != null && CurrentPlayer(v) && v.Selected != null && r.Guild.Members.ContainsKey(v.Selected.Id) && v.Account == v.Selected.AccountId).ToArray())
                    {
                        await SendToSessionAsync(online, 0, 151, Array.Empty<byte>(), "guild-dissolve-cleared151");
                        await SendGuildActor2Async(online, "guild-dissolve-actor2");
                    }
                    _log.Write($"DIAG guild-dissolved id={s.Selected.Id} guild={r.Guild.Id}");
                    break;
                }
                case 154:
                {
                    int off = 0;
                    if (!GuildClientPackets.TryReadText(body, ref off, 255, out var text, true) || off != body.Length)
                    { await SendAsync(stream, s, 1, 154, GuildClientPackets.Rejected(0), "guild-notice-bad154"); break; }
                    (CharRow Row, Guild Guild) r;
                    try { r = _store.SetGuildNotice(s.Selected, text); }
                    catch (GuildOpException ex)
                    {
                        _log.Write($"DIAG guild-notice-failed id={s.Selected.Id} error={ex.Message}");
                        await SendAsync(stream, s, 1, 154, GuildClientPackets.Rejected(0), "guild-notice-reject154");
                        break;
                    }
                    await SendAsync(stream, s, 1, 154, GuildClientPackets.Accepted(), "guild-notice154");
                    var notice = GuildClientPackets.Notice(text);
                    foreach (var online in OnlineGuildSessions(r.Guild))
                        await SendToSessionAsync(online, 0, 141, notice, "guild-notice141");
                    _log.Write($"DIAG guild-notice id={s.Selected.Id} guild={r.Guild.Id}");
                    break;
                }
                case 224:
                {
                    int off = 0;
                    if (!GuildClientPackets.TryReadText(body, ref off, 20, out var memo) || off != body.Length)
                    { await SendAsync(stream, s, 1, 224, GuildClientPackets.Rejected(0), "guild-memo-bad224"); break; }
                    (CharRow Row, Guild Guild, string Name) r;
                    try { r = _store.SetGuildMemo(s.Selected, memo); }
                    catch (GuildOpException ex)
                    {
                        _log.Write($"DIAG guild-memo-failed id={s.Selected.Id} error={ex.Message}");
                        await SendAsync(stream, s, 1, 224, GuildClientPackets.Rejected(0), "guild-memo-reject224");
                        break;
                    }
                    await SendAsync(stream, s, 1, 224, GuildClientPackets.Accepted(), "guild-memo224");
                    var block = GuildClientPackets.Memo(r.Name, memo);
                    foreach (var online in OnlineGuildSessions(r.Guild))
                        await SendToSessionAsync(online, 0, 197, block, "guild-memo197");
                    _log.Write($"DIAG guild-memo id={s.Selected.Id} guild={r.Guild.Id}");
                    break;
                }
                case 824:
                {
                    if (body.Length != 0) { await SendAsync(stream, s, 1, 824, GuildClientPackets.Rejected(0), "guild-channel-bad824"); break; }
                    uint channelId = 14;
                    uint region = 99;
                    if (_table != null && _table.TryGetChannelByPort(s.GamePort, out uint cidGroup, out uint cid) && cid <= 255)
                    {
                        channelId = cid;
                        region = cidGroup;
                    }
                    (CharRow Row, Guild Guild) r;
                    try { r = _store.SetGuildRecommendedChannel(s.Selected, region, channelId); }
                    catch (GuildOpException ex)
                    {
                        _log.Write($"DIAG guild-channel-failed id={s.Selected.Id} error={ex.Message}");
                        await SendAsync(stream, s, 1, 824, GuildClientPackets.Rejected(ex.Code), "guild-channel-reject824");
                        if (ex.Announce) await SendAsync(stream, s, 0, 488, CrystalNotice488(ex.Message), "guild-channel-reject488");
                        break;
                    }
                    await SendAsync(stream, s, 1, 824, GuildClientPackets.Accepted(), "guild-channel824");
                    foreach (var online in OnlineGuildSessions(r.Guild))
                        await SendToSessionAsync(online, 0, 70, GuildClientPackets.Info(r.Guild, r.Guild.GradeOf(online.Selected!.Id)), "guild-channel70");
                    _log.Write($"DIAG guild-channel id={s.Selected.Id} guild={r.Guild.Id} channel={channelId}");
                    break;
                }
                case 732:
                {
                    int off = 0;
                    if (body.Length < 14) { await SendAsync(stream, s, 1, 732, GuildClientPackets.Rejected(0), "guild-recruit-bad732"); break; }
                    uint mask = BitConverter.ToUInt32(body, 0);
                    off = 4;
                    if (!GuildClientPackets.TryReadText(body, ref off, 255, out var promotion, true) || off + 6 != body.Length)
                    { await SendAsync(stream, s, 1, 732, GuildClientPackets.Rejected(0), "guild-recruit-bad732"); break; }
                    byte webpage = body[off];
                    uint tags = BitConverter.ToUInt32(body, off + 1);
                    byte mode = body[off + 5];
                    (CharRow Row, Guild Guild) r;
                    try { r = _store.SetGuildRecruitment(s.Selected, mask, promotion, webpage == 1, tags, mode); }
                    catch (GuildOpException ex)
                    {
                        _log.Write($"DIAG guild-recruit-failed id={s.Selected.Id} error={ex.Message}");
                        await SendAsync(stream, s, 1, 732, GuildClientPackets.Rejected(ex.Code), "guild-recruit-reject732");
                        if (ex.Announce) await SendAsync(stream, s, 0, 488, CrystalNotice488(ex.Message), "guild-recruit-reject488");
                        break;
                    }
                    await SendAsync(stream, s, 1, 732, GuildClientPackets.Accepted(), "guild-recruit732");
                    await SendAsync(stream, s, 0, 70, GuildClientPackets.Info(r.Guild, r.Guild.GradeOf(s.Selected.Id)), "guild-recruit70");
                    _log.Write($"DIAG guild-recruitment id={s.Selected.Id} guild={r.Guild.Id} mode={r.Guild.RecruitmentMode} tags={r.Guild.Tags}");
                    break;
                }
                case 262:
                {
                    byte[] result;
                    try
                    {
                        result = body.Length == 0 ? GuildClientPackets.CargoHistory(_store.ReadGuildCargo(s.Selected).Guild)
                            : GuildClientPackets.Rejected(0);
                    }
                    catch (GuildOpException) { result = GuildClientPackets.Rejected(0); }
                    await SendAsync(stream, s, 1, 262, result, "guild-cargo-history262");
                    break;
                }
                case 261:
                {
                    if (body.Length != 0) { await SendAsync(stream, s, 1, 261, GuildClientPackets.Rejected(0), "guild-cargo-bad261"); break; }
                    try
                    {
                        var r = _store.ReadGuildCargo(s.Selected);
                        await SendAsync(stream, s, 1, 261, GuildClientPackets.CargoSnapshot(r.Guild, true), "guild-cargo261");
                    }
                    catch (GuildOpException)
                    {
                        await SendAsync(stream, s, 1, 261, GuildClientPackets.Rejected(0), "guild-cargo-reject261");
                    }
                    break;
                }
                case 247:
                case 248:
                case 249:
                {
                    await HandleGuildCargoAsync(stream, s, op, body);
                    break;
                }
                case 265:
                {
                    if (body.Length != 0) { await SendAsync(stream, s, 1, 265, GuildClientPackets.Rejected(0), "guild-cargo-upgrade-bad265"); break; }
                    GuildGrowthResult r;
                    try { r = _store.UpgradeGuildCargo(s.Selected); }
                    catch (GuildOpException ex)
                    {
                        _log.Write($"DIAG guild-cargo-upgrade-failed id={s.Selected.Id} error={ex.Message}");
                        await SendAsync(stream, s, 1, 265, GuildClientPackets.Rejected(0), "guild-cargo-upgrade-reject265");
                        await SendAsync(stream, s, 0, 488, CrystalNotice488(ex.Message), "guild-cargo-upgrade-reject488");
                        break;
                    }
                    ApplyGuildTicket(s, r.Row);
                    await SendAsync(stream, s, 1, 265, GuildClientPackets.Accepted(), "guild-cargo-upgrade265");
                    await SendGuildInfoAsync(stream, s, r.Guild, r.Guild.GradeOf(s.Selected.Id), "guild-cargo-upgrade");
                    await SendAsync(stream, s, 0, 237, GuildClientPackets.CargoSnapshot(r.Guild, false), "guild-cargo-upgrade237");
                    await SendGuildBagAsync(stream, s, "guild-cargo-upgrade-bag");
                    await SendGuildActor2Async(s, "guild-cargo-upgrade-actor2");
                    _log.Write($"DIAG guild-cargo-upgraded id={s.Selected.Id} guild={r.Guild.Id} capacity={r.Guild.CargoCapacity}");
                    break;
                }
                case 753:
                {
                    if (body.Length != 4) { await SendAsync(stream, s, 1, 753, GuildClientPackets.Rejected(0), "guild-content-bad753"); break; }
                    uint contentId = BitConverter.ToUInt32(body, 0);
                    GuildGrowthResult r;
                    try { r = _store.BuyGuildContent(s.Selected, contentId); }
                    catch (GuildOpException ex)
                    {
                        _log.Write($"DIAG guild-content-failed id={s.Selected.Id} content={contentId} error={ex.Message}");
                        await SendAsync(stream, s, 1, 753, GuildClientPackets.Rejected(0), "guild-content-reject753");
                        await SendAsync(stream, s, 0, 488, CrystalNotice488(ex.Message), "guild-content-reject488");
                        break;
                    }
                    await SendAsync(stream, s, 1, 753, GuildClientPackets.ContentPurchased(contentId), "guild-content753");
                    await SendAsync(stream, s, 0, 70, GuildClientPackets.Info(r.Guild, r.Guild.GradeOf(s.Selected.Id)), "guild-content70");
                    if (r.CargoChanged)
                        await SendAsync(stream, s, 0, 237, GuildClientPackets.CargoSnapshot(r.Guild, false), "guild-content237");
                    _log.Write($"DIAG guild-content-bought id={s.Selected.Id} guild={r.Guild.Id} content={contentId} points={r.Guild.GuildPoints}");
                    break;
                }
                case 346:
                {
                    if (body.Length != 4) { await SendAsync(stream, s, 1, 346, GuildClientPackets.Rejected(0), "guild-donate-bad346"); break; }
                    int amount = BitConverter.ToInt32(body, 0);
                    GuildDonationResult r;
                    try { r = _store.DonateGuild(s.Selected, amount); }
                    catch (GuildOpException ex)
                    {
                        _log.Write($"DIAG guild-donate-failed id={s.Selected.Id} amount={amount} error={ex.Message}");
                        await SendAsync(stream, s, 1, 346, GuildClientPackets.Rejected(0), "guild-donate-reject346");
                        await SendAsync(stream, s, 0, 488, CrystalNotice488(ex.Message), "guild-donate-reject488");
                        break;
                    }
                    ApplyGuildTicket(s, r.Row);
                    await SendAsync(stream, s, 1, 346, GuildClientPackets.Accepted(), "guild-donate346");
                    await SendAsync(stream, s, 0, 70, GuildClientPackets.Info(r.Guild, r.Guild.GradeOf(s.Selected.Id)), "guild-donate70");
                    await SendGuildBagAsync(stream, s, "guild-donate-bag");
                    await SendAsync(stream, s, 0, 488, CrystalNotice488($"公会金币捐献成功：公会资金 +{r.AddedFunds}、公会经验 +{r.AddedExperience}、个人公会硬币 +{r.AddedCoin}。金币基金余额：{r.Guild.Funds}金币。"), "guild-donate488");
                    _log.Write($"DIAG guild-donated id={s.Selected.Id} guild={r.Guild.Id} amount={amount} fund={r.Guild.Funds}");
                    break;
                }
                case 73:
                {
                    var g = _store.GuildMembership(s.Selected.Id);
                    if (g == null) { await SendAsync(stream, s, 1, 73, GuildClientPackets.Rejected(0), "guild-dungeon-reject73"); break; }
                    await SendAsync(stream, s, 0, 731, GuildClientPackets.DungeonInfo(g), "guild-dungeon-info731");
                    break;
                }
                case 1762:
                {
                    if (body.Length != 69) { await SendAsync(stream, s, 1, 1762, GuildClientPackets.HallActionResult(0, 14), "guild-hall-bad1762"); break; }
                    uint action = BitConverter.ToUInt32(body, 13);
                    uint npc = BitConverter.ToUInt32(body, 17);
                    if (action is 4 or 5)
                    {
                        uint benefitId = BitConverter.ToUInt32(body, 21);
                        try
                        {
                            GuildCraftResult r = action == 4
                                ? _store.StartGuildCrystalCraft(s.Selected, npc, benefitId)
                                : _store.CancelGuildCrystalCraft(s.Selected, benefitId);
                            await SendAsync(stream, s, 1, 1762, GuildClientPackets.HallActionResult(action, 0), "guild-hall1762");
                            await SendAsync(stream, s, 0, 70, GuildClientPackets.Info(r.Guild, r.Guild.GradeOf(s.Selected.Id)), "guild-craft70");
                            await SendAsync(stream, s, 0, 1819, GuildClientPackets.Hall(r.Guild), "guild-craft1819");
                            await SendAsync(stream, s, 0, 1820,
                                action == 4 ? GuildClientPackets.BenefitInfo(r.BenefitId, (short)r.Yield, r.EndsAt) : GuildClientPackets.BenefitInfo(benefitId, 0, 0),
                                action == 4 ? "guild-craft-start1820" : "guild-craft-cancel1820");
                            await SendAsync(stream, s, 0, 1821, GuildClientPackets.BenefitInfoAll(r.Guild, DateTimeOffset.UtcNow), "guild-craft1821");
                            if (action == 4)
                                _log.Write($"DIAG guild-craft-start id={s.Selected.Id} guild={r.Guild.Id} benefit={benefitId} yield={r.Yield} funds={r.Guild.PublicFunds} ends={r.EndsAt}");
                            else
                                _log.Write($"DIAG guild-craft-cancel id={s.Selected.Id} guild={r.Guild.Id} benefit={benefitId}");
                        }
                        catch (GuildOpException ex)
                        {
                            _log.Write($"DIAG guild-hall-failed id={s.Selected.Id} action={action} benefit={benefitId} error={ex.Message}");
                            await SendAsync(stream, s, 1, 1762, GuildClientPackets.HallActionResult(action, 14), "guild-hall-reject1762");
                            await SendAsync(stream, s, 0, 488, CrystalNotice488(ex.Message), "guild-hall-reject488");
                        }
                        break;
                    }
                    if (action == 1 && npc == 400001060 && body.AsSpan(21).IndexOfAnyExcept((byte)0) < 0)
                    {
                        GuildGrowthResult r;
                        try { r = _store.UpgradeGuildGuardian(s.Selected, npc); }
                        catch (GuildOpException ex)
                        {
                            _log.Write($"DIAG guild-hall-failed id={s.Selected.Id} error={ex.Message}");
                            await SendAsync(stream, s, 1, 1762, GuildClientPackets.HallActionResult(action, 14), "guild-hall-reject1762");
                            await SendAsync(stream, s, 0, 488, CrystalNotice488(ex.Message), "guild-hall-reject488");
                            break;
                        }
                        await SendAsync(stream, s, 1, 1762, GuildClientPackets.HallActionResult(action, 0), "guild-hall1762");
                        await SendAsync(stream, s, 0, 70, GuildClientPackets.Info(r.Guild, r.Guild.GradeOf(s.Selected.Id)), "guild-hall70");
                        await SendAsync(stream, s, 0, 1819, GuildClientPackets.Hall(r.Guild), "guild-hall1819");
                        _log.Write($"DIAG guild-hall-upgraded id={s.Selected.Id} guild={r.Guild.Id} level={r.Guild.GuardianLevel}");
                        break;
                    }
                    await SendAsync(stream, s, 1, 1762, GuildClientPackets.HallActionResult(action, 14), "guild-hall-reject1762");
                    await SendAsync(stream, s, 0, 488, CrystalNotice488("此项公会大厅操作尚未开放。"), "guild-hall-reject488");
                    break;
                }
                default:
                    _log.Write($"DIAG guild-op-unhandled op={op} len={body.Length}");
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.Write($"DIAG guild-op-error op={op} id={s.Selected?.Id} error={ex.GetType().Name}:{ex.Message}");
            try { await SendAsync(stream, s, 1, op, GuildClientPackets.Rejected(0), "guild-op-error" + op); } catch { }
        }
    }

    private static bool TryGuildCommandAmount(string text, string prefix, out int amount)
    {
        amount = 0;
        if (!text.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var value = text.AsSpan(prefix.Length);
        if (value.IsEmpty || value.Length > 12) return false;
        var sb = new StringBuilder();
        foreach (char c in value)
        {
            if (c is >= '０' and <= '９') sb.Append((char)('0' + c - '０'));
            else if (c is >= '0' and <= '9') sb.Append(c);
            else return false;
        }
        return int.TryParse(sb.ToString(), out amount) && amount > 0;
    }

    // C17 聊天：kind 3/6 的 /公会捐献、/公会扩容命令，以及 kind 6 公会聊天（ACK17 + N65 广播）。
    private async Task HandleGuildChatAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || body.Length<11)
        {
            await RejectChatAsync(stream,s,1);
            return;
        }
        byte kind=body[0];
        uint textLen=BitConverter.ToUInt32(body,7);
        if(textLen is 0 or >1020 || 11+textLen>body.Length ||
           (kind is not (1 or 38 or 43) && 11+textLen!=body.Length))
        {
            await RejectChatAsync(stream,s,1);
            return;
        }
        string text;
        try { text=GuildChatEncoding.GetString(body,11,(int)textLen); }
        catch(DecoderFallbackException){await RejectChatAsync(stream,s,1);return;}
        var command=text.Trim();
        if(command.Length==0 || text.Length>255 || text.Any(char.IsControl))
        {
            await RejectChatAsync(stream,s,1);
            return;
        }
        if(kind==73){await CircleChatAsync(stream,s,text);return;}
        if (command.StartsWith("/cdk",StringComparison.OrdinalIgnoreCase))
        {
            await HandleCodeChatAsync(stream,s,command.Length>4 && char.IsWhiteSpace(command[4])?command[5..].Trim():"",kind==3);
            return;
        }
        if (kind is not (3 or 6))
        {
            await RouteTextChatAsync(stream,s,body,kind,text,11+(int)textLen);
            return;
        }
        if (kind == 3 && text.Trim() is "/刃影房间" or "/普通房间")
        {
            await BladeRoomCommandAsync(stream,s,text.Trim()=="/刃影房间");
            return;
        }
        if (kind == 3 || text.StartsWith("/公会捐献", StringComparison.Ordinal) || text.StartsWith("/公会扩容", StringComparison.Ordinal))
        {
            bool donate = text.StartsWith("/公会捐献", StringComparison.Ordinal);
            bool expand = text.StartsWith("/公会扩容", StringComparison.Ordinal);
            if (donate || expand)
            {
                bool valid;
                int amount = 0;
                if (donate)
                {
                    valid = TryGuildCommandAmount(text, "/公会捐献 ", out amount);
                    if (!valid)
                    {
                        await SendAsync(stream, s, 1, 17, GuildClientPackets.Rejected(0), "guild-chat-donate-bad17");
                        await SendAsync(stream, s, 0, 488, CrystalNotice488("用法：/公会捐献 金额。金额须为正整数，单次最多1000万金币，且为1000的整数倍。"), "guild-chat-donate-bad488");
                        return;
                    }
                    if (s.Phase != "Town") { await SendAsync(stream, s, 1, 17, GuildClientPackets.Rejected(0), "guild-chat-not-town17"); await SendAsync(stream, s, 0, 488, CrystalNotice488("当前角色尚未就绪，请进入城镇后再进行公会操作。"), "guild-chat-not-town488"); return; }
                    GuildDonationResult r;
                    try { r = _store.DonateGuild(s.Selected, amount); }
                    catch (GuildOpException ex)
                    {
                        await SendAsync(stream, s, 1, 17, GuildClientPackets.Rejected(0), "guild-chat-donate-reject17");
                        await SendAsync(stream, s, 0, 488, CrystalNotice488(ex.Message), "guild-chat-donate-reject488");
                        return;
                    }
                    ApplyGuildTicket(s, r.Row);
                    await SendAsync(stream, s, 1, 17, GuildClientPackets.Accepted(), "guild-chat-donate17");
                    await SendAsync(stream, s, 0, 70, GuildClientPackets.Info(r.Guild, r.Guild.GradeOf(s.Selected.Id)), "guild-chat-donate70");
                    await SendGuildBagAsync(stream, s, "guild-chat-donate-bag");
                    await SendAsync(stream, s, 0, 488, CrystalNotice488($"公会金币捐献成功：公会资金 +{r.AddedFunds}、公会经验 +{r.AddedExperience}、个人公会硬币 +{r.AddedCoin}。金币基金余额：{r.Guild.Funds}金币。"), "guild-chat-donate488");
                    return;
                }
                valid = TryGuildCommandAmount(text, "/公会扩容 ", out amount) && amount is 500 or 700 or 1000;
                if (!valid)
                {
                    await SendAsync(stream, s, 1, 17, GuildClientPackets.Rejected(0), "guild-chat-expand-bad17");
                    await SendAsync(stream, s, 0, 488, CrystalNotice488("用法：/公会扩容 500、/公会扩容 700 或 /公会扩容 1000。须逐级购买并具备足够公会点。"), "guild-chat-expand-bad488");
                    return;
                }
                if (s.Phase != "Town") { await SendAsync(stream, s, 1, 17, GuildClientPackets.Rejected(0), "guild-chat-not-town17"); await SendAsync(stream, s, 0, 488, CrystalNotice488("当前角色尚未就绪，请进入城镇后再进行公会操作。"), "guild-chat-not-town488"); return; }
                uint contentId = amount == 500 ? 16u : amount == 700 ? 17u : 18u;
                GuildGrowthResult er;
                try { er = _store.BuyGuildContent(s.Selected, contentId); }
                catch (GuildOpException ex)
                {
                    await SendAsync(stream, s, 1, 17, GuildClientPackets.Rejected(0), "guild-chat-expand-reject17");
                    await SendAsync(stream, s, 0, 488, CrystalNotice488(ex.Message), "guild-chat-expand-reject488");
                    return;
                }
                await SendAsync(stream, s, 1, 17, GuildClientPackets.Accepted(), "guild-chat-expand17");
                await SendAsync(stream, s, 0, 70, GuildClientPackets.Info(er.Guild, er.Guild.GradeOf(s.Selected.Id)), "guild-chat-expand70");
                await SendAsync(stream, s, 0, 488, CrystalNotice488($"公会会员容量扩容成功。当前会员容量：{er.Guild.MemberCapacity}人，公会点余额：{er.Guild.GuildPoints}。"), "guild-chat-expand488");
                return;
            }
            if (!donate && !expand) await RouteTextChatAsync(stream,s,body,kind,text,11+(int)textLen);
            return;
        }
        var guild = _store.GuildMembership(s.Selected.Id);
        if (guild == null)
        {
            await SendAsync(stream, s, 1, 17, GuildClientPackets.Rejected(0), "guild-chat-noguild17");
            await SendAsync(stream, s, 0, 488, CrystalNotice488("当前角色尚未加入公会，无法发送公会聊天。"), "guild-chat-noguild488");
            return;
        }
        byte[] packet;
        try { packet=GuildClientPackets.GuildChat65(s.Selected.Name,text); }
        catch(GuildOpException){ await RejectChatAsync(stream,s,1);return; }
        await SendAsync(stream, s, 1, 17, GuildClientPackets.Accepted(), "guild-chat17");
        foreach (var online in OnlineGuildSessions(guild))
            if(CurrentPlayer(online) && !BlockedPair(s,online))
                await SendToSessionAsync(online, 0, 65, packet, "guild-chat65");
    }

    private static readonly Encoding GuildChatEncoding = CreateGuildChatEncoding();
    private static Encoding CreateGuildChatEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    private async Task SendApplicantListAsync(Stream stream, GameSession s)
    {
        try
        {
            var rows = _store.ApplicantsOf(s.Selected);
            await SendAsync(stream, s, 1, 352, GuildClientPackets.ApplicationList(rows), "guild-applicant-list352");
        }
        catch (GuildOpException)
        {
            await SendAsync(stream, s, 1, 352, GuildClientPackets.Rejected(36), "guild-applicant-list-reject352");
        }
    }

    private async Task HandleGuildCargoAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        byte list = 0;
        ushort sourceSlot = 0, destinationSlot = 0;
        uint templateId = 0, count = 0, destTemplate = 0;
        try
        {
            if (op == 247)
            {
                if (body.Length != 13) throw new GuildOpException("仓库存入请求长度无效");
                list = body[0];
                sourceSlot = BitConverter.ToUInt16(body, 1);
                templateId = BitConverter.ToUInt32(body, 3);
                count = BitConverter.ToUInt32(body, 7);
                destinationSlot = BitConverter.ToUInt16(body, 11);
                var r = _store.GuildCargoDeposit(s.Selected, list, sourceSlot, templateId, count, destinationSlot);
                ApplyGuildTicket(s, r.Row);
                await SendAsync(stream, s, 1, 247, GuildClientPackets.CargoPushAccepted(list, sourceSlot, count, r.DestinationSlot), "guild-cargo-push247");
                await SendAsync(stream, s, 0, 237, GuildClientPackets.CargoSnapshot(r.Guild, false), "guild-cargo237");
                await SendGuildBagAsync(stream, s, "guild-cargo-push-bag");
                _log.Write($"DIAG guild-cargo-deposit id={s.Selected.Id} item={templateId} count={count} slot={r.DestinationSlot}");
                return;
            }
            if (op == 248)
            {
                if (body.Length != 11) throw new GuildOpException("仓库取出请求长度无效");
                sourceSlot = BitConverter.ToUInt16(body, 0);
                templateId = BitConverter.ToUInt32(body, 2);
                count = BitConverter.ToUInt32(body, 6);
                list = body[10];
                var r = _store.GuildCargoWithdraw(s.Selected, sourceSlot, templateId, count, list);
                ApplyGuildTicket(s, r.Row);
                await SendAsync(stream, s, 1, 248, GuildClientPackets.CargoPopAccepted(sourceSlot, list, r.DestinationSlot, count), "guild-cargo-pop248");
                await SendAsync(stream, s, 0, 237, GuildClientPackets.CargoSnapshot(r.Guild, false), "guild-cargo237");
                await SendGuildBagAsync(stream, s, "guild-cargo-pop-bag");
                _log.Write($"DIAG guild-cargo-withdraw id={s.Selected.Id} item={templateId} count={count} slot={r.DestinationSlot}");
                return;
            }
            if (op == 249)
            {
                if (body.Length != 12) throw new GuildOpException("仓库交换请求长度无效");
                sourceSlot = BitConverter.ToUInt16(body, 0);
                templateId = BitConverter.ToUInt32(body, 2);
                destinationSlot = BitConverter.ToUInt16(body, 6);
                destTemplate = BitConverter.ToUInt32(body, 8);
                var r = _store.GuildCargoSwap(s.Selected, sourceSlot, templateId, destinationSlot, destTemplate);
                await SendAsync(stream, s, 1, 249, GuildClientPackets.CargoMoveAccepted(sourceSlot, destinationSlot), "guild-cargo-move249");
                await SendAsync(stream, s, 0, 237, GuildClientPackets.CargoSnapshot(r.Guild, false), "guild-cargo237");
                _log.Write($"DIAG guild-cargo-swap id={s.Selected.Id} from={sourceSlot} to={destinationSlot}");
                return;
            }
            throw new GuildOpException("不支持的仓库操作");
        }
        catch (GuildOpException ex)
        {
            _log.Write($"DIAG guild-cargo-rejected id={s.Selected.Id} op={op} error={ex.Message}");
            await SendAsync(stream, s, 1, op, GuildClientPackets.Rejected(0), "guild-cargo-reject" + op);
            try
            {
                var r = _store.ReadGuildCargo(s.Selected);
                await SendAsync(stream, s, 0, 237, GuildClientPackets.CargoSnapshot(r.Guild, false), "guild-cargo-refresh237");
            }
            catch { }
        }
    }
}
