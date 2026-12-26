using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>一次已提交的地面拾取，由掉落模块交给 GM 后台异步判断是否播报。</summary>
public sealed record GmPickupNotice(string Account, ushort Character, string CharacterName, uint ItemId, uint DungeonId, byte Difficulty,
    uint QualitySeed, byte Reinforcement, ushort Durability, bool Linkable, string RewardKey);

public sealed record GmPickupLogEntry(DateTimeOffset Time, string Account, ushort Character, string CharacterName, uint ItemId,
    string ItemName, int Rarity, uint DungeonId, string DungeonName, string Difficulty, bool Linked, int Recipients, string Text, bool Test = false);

/// <summary>GM 网页接口：拾取播报（仿 90 版：副本拾取高品级物品时发全服喇叭，可带物品链接）。</summary>
public sealed partial class GmWebService
{
    private const int MaximumPickupLogs = 80;
    private readonly Channel<GmPickupNotice> pickupQueue = Channel.CreateUnbounded<GmPickupNotice>(new() { SingleReader = true });
    private readonly Queue<GmPickupLogEntry> pickupLogs = new();
    private readonly object pickupLogGate = new();
    private readonly object pickupPumpGate = new();
    private CancellationTokenSource? pickupCancel;
    private Task? pickupPump;
    private static readonly Encoding PickupGbk = CreatePickupGbk();

    private static Encoding CreatePickupGbk()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    private void MapPickupAnnounce(WebApplication web)
    {
        web.MapGet("/api/pickup-announce", () => Guard(() => JsonResult(new
        {
            settings = Operations.PickupSettings(),
            logs = PickupLogSnapshot(),
            difficultyNames = LocalGmOperatorService.DifficultyNames
        })));
        web.MapGet("/api/pickup-announce/events", (HttpContext context) => Guard(() => EventRecordsFromQuery(context)));
        web.MapPost("/api/pickup-announce/config", (HttpContext context, CancellationToken token) => GuardAsync(() => SavePickupConfigAsync(context, token)));
        web.MapPost("/api/pickup-announce/test", (HttpContext context, CancellationToken token) => GuardAsync(() => TestPickupAnnounceAsync(token)));
    }

    public void NotifyPickup(GmPickupNotice notice) => pickupQueue.Writer.TryWrite(notice);

    private void StartPickupPump()
    {
        lock (pickupPumpGate)
        {
            if (pickupPump is not null) return;
            pickupCancel = new CancellationTokenSource();
            pickupPump = Task.Run(() => RunPickupPumpAsync(pickupCancel.Token));
        }
    }

    private async Task StopPickupPumpAsync()
    {
        Task? pump;
        CancellationTokenSource? cancel;
        lock (pickupPumpGate)
        {
            pump = pickupPump;
            cancel = pickupCancel;
            pickupPump = null;
            pickupCancel = null;
        }
        if (cancel is null) return;
        cancel.Cancel();
        if (pump is not null)
        {
            try { await pump; }
            catch (OperationCanceledException) { }
        }
        cancel.Dispose();
    }

    private async Task RunPickupPumpAsync(CancellationToken token)
    {
        try
        {
            await foreach (var notice in pickupQueue.Reader.ReadAllAsync(token))
            {
                try { await HandlePickupAsync(notice, token); }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    log.LogWarning(error, "PickupAnnounceFailed {Item}", notice.ItemId);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task HandlePickupAsync(GmPickupNotice notice, CancellationToken token)
    {
        var settings = Operations.PickupSettings();
        var item = await CatalogItemAsync(notice.ItemId);
        if (item is null) return;
        string itemName = DisplayName(item).Trim();
        if (itemName.Length == 0) return;
        string dungeonName = operators.DungeonName(notice.DungeonId);
        string difficulty = notice.Difficulty < LocalGmOperatorService.DifficultyNames.Length
            ? LocalGmOperatorService.DifficultyNames[notice.Difficulty] : $"难度{notice.Difficulty}";
        bool allowed = settings.Enabled && settings.Allows(item.Rarity);
        bool linked = false;
        int recipients = 0;
        string text = "";
        if (allowed)
        {
            // 先发拾取奖励：成功（或已发过）才把奖励内容追加到播报末尾，避免播报写了却没到账。
            string rewardText = "";
            try
            {
                if (TryBuildPickupReward(settings, item.Rarity, out long rewardCera, out var rewardItems))
                {
                    var reward = new LocalPickupRewardCommand(notice.Account, notice.Character, notice.RewardKey, rewardCera, rewardItems,
                        "拾取奖励", $"恭喜你在副本 [{dungeonName}·{difficulty}] 中获得 [{itemName}]，这是拾取奖励，请查收。");
                    var (rewardStatus, rewardReason) = await operators.GrantPickupRewardAsync(reward, token);
                    log.LogInformation("PickupReward {Account} {Character} {Item} {Cera} {Items} {Status} {Reason}",
                        notice.Account, notice.CharacterName, notice.ItemId, rewardCera,
                        string.Join(";", rewardItems.Select(row => $"{row.Template}x{row.Count}")), rewardStatus, rewardReason ?? "");
                    if (rewardStatus is "Granted" or "Replay")
                        rewardText = await DescribePickupRewardAsync(rewardCera, rewardItems);
                    else
                        log.LogWarning("PickupRewardFailed {Account} {Character} {Item} {Status} {Reason}",
                            notice.Account, notice.CharacterName, notice.ItemId, rewardStatus, rewardReason ?? "");
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                log.LogWarning(error, "PickupRewardError {Account} {Character} {Item}", notice.Account, notice.CharacterName, notice.ItemId);
            }
            string template = string.IsNullOrWhiteSpace(settings.Template) ? GmPickupSettings.DefaultTemplate : settings.Template;
            text = AppendPickupRewardText(RenderPickupTemplate(template, notice.CharacterName, dungeonName, difficulty, itemName), rewardText);
            if (settings.ItemLink && notice.Linkable && TryBuildPickupLink(notice, itemName, item.Rarity, text, out var linkedBody))
            {
                linked = true;
                recipients = await operators.BroadcastWorldAsync(LocalMegaphonePackets.LinkedNotice, linkedBody, token);
            }
            else
            {
                if (settings.ItemLink) log.LogInformation("PickupAnnouncePlainFallback {Item} {Linkable}", itemName, notice.Linkable);
                byte[] plainBody = LocalMegaphonePackets.System(text, LocalPartyWorld.TownChannelId);
                recipients = await operators.BroadcastWorldAsync(LocalMegaphonePackets.PlainNotice, plainBody, token);
            }
            AddPickupLog(new(DateTimeOffset.UtcNow, notice.Account, notice.Character, notice.CharacterName, notice.ItemId, itemName,
                item.Rarity, notice.DungeonId, dungeonName, difficulty, linked, recipients, text));
            log.LogInformation("PickupAnnounce {Account} {Character} {Item} {ItemName} {Rarity} {Dungeon} {Linked} {Recipients}",
                notice.Account, notice.CharacterName, notice.ItemId, itemName, item.Rarity, dungeonName, linked, recipients);
        }
        if (item.Kind == "equipment")
            Operations.AddPickupEvent(new(DateTimeOffset.UtcNow, notice.Account, notice.Character, notice.CharacterName, notice.DungeonId,
                dungeonName, notice.Difficulty, notice.ItemId, itemName, item.Rarity, true, allowed && recipients > 0, linked, text));
    }

    private static string RenderPickupTemplate(string template, string player, string dungeon, string difficulty, string item)
    {
        string text = template.Replace("{player}", player).Replace("{dungeon}", dungeon)
            .Replace("{difficulty}", difficulty).Replace("{item}", item).Trim();
        var builder = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (builder.Length >= 120) { builder.Append('…'); break; }
            builder.Append(rune.ToString());
        }
        return builder.ToString();
    }

    private async Task<string> DescribePickupRewardAsync(long cera, ImmutableArray<LocalGiftMailItem> items)
    {
        var parts = new List<string>(1 + items.Length);
        if (cera > 0) parts.Add("点券x" + cera.ToString(CultureInfo.InvariantCulture));
        foreach (var row in items)
        {
            var catalog = await CatalogItemAsync(row.Template);
            string name = catalog is null ? "物品#" + row.Template : DisplayName(catalog).Trim();
            parts.Add($"{name}x{row.Count}");
        }
        return parts.Count == 0 ? "" : "奖励：" + string.Join("，", parts);
    }

    /// <summary>把“奖励：点券x10000，无色小晶块x10000”接到播报末尾；总长按世界喇叭 GBK 256 字节上限压缩前缀。</summary>
    private static string AppendPickupRewardText(string text, string rewardText)
    {
        if (rewardText.Length == 0) return text;
        string suffix = " " + rewardText;
        int suffixBytes;
        try { suffixBytes = PickupGbk.GetByteCount(suffix); }
        catch (EncoderFallbackException) { return text; }
        if (suffixBytes >= 250) return text;
        int budget = 256 - suffixBytes;
        var builder = new StringBuilder();
        int used = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            string part = rune.ToString();
            int bytes;
            try { bytes = PickupGbk.GetByteCount(part); }
            catch (EncoderFallbackException) { continue; }
            if (used + bytes > budget) break;
            builder.Append(part);
            used += bytes;
        }
        string head = builder.ToString().TrimEnd();
        return head.Length == 0 ? text : head + suffix;
    }

    private bool TryBuildPickupReward(GmPickupSettings settings, int rarity, out long cera, out ImmutableArray<LocalGiftMailItem> mailItems)
    {
        cera = 0;
        mailItems = [];
        if (settings.Rewards is not { Length: > 0 } rules) return false;
        long totalCera = 0;
        var merged = new Dictionary<uint, uint>();
        foreach (var rule in rules)
        {
            if (rule.Rarity != rarity) continue;
            if (rule.Cera > 0) totalCera = checked(totalCera + rule.Cera);
            if (rule.ItemId > 0 && rule.ItemCount > 0)
            {
                uint existing = merged.TryGetValue(rule.ItemId, out uint value) ? value : 0;
                if (existing > uint.MaxValue - rule.ItemCount) throw new InvalidDataException("奖励道具数量超过上限");
                merged[rule.ItemId] = existing + rule.ItemCount;
            }
        }
        if (totalCera > int.MaxValue) throw new InvalidDataException("奖励点券合计超过上限");
        if (totalCera == 0 && merged.Count == 0) return false;
        var rows = new List<LocalGiftMailItem>();
        foreach (var pair in merged)
        {
            var template = PrepareTemplate(pair.Key);
            if (template is null) { log.LogWarning("PickupRewardItemMissing {Item}", pair.Key); continue; }
            uint max = LocalMailboxRules.GmMailMaximumCount(template);
            if (max == 0) { log.LogWarning("PickupRewardItemUnmailable {Item}", pair.Key); continue; }
            rows.Add(new(pair.Key, Math.Min(pair.Value, max)));
        }
        cera = totalCera;
        mailItems = [.. rows];
        return cera > 0 || mailItems.Length > 0;
    }

    private static long JsonLong(JsonElement row, string name, long fallback)
    {
        if (!row.TryGetProperty(name, out var node)) return fallback;
        if (node.ValueKind == JsonValueKind.Number && node.TryGetInt64(out long number)) return number;
        if (node.ValueKind == JsonValueKind.String && long.TryParse(node.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)) return parsed;
        return fallback;
    }

    private static GmPickupRewardRule[] ParsePickupRewards(JsonElement body)
    {
        if (!body.TryGetProperty("rewards", out var node) || node.ValueKind != JsonValueKind.Array) return [];
        var rules = new List<GmPickupRewardRule>();
        foreach (var row in node.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            if (rules.Count >= 50) throw new InvalidDataException("奖励规则最多 50 条。");
            int rarity = (int)JsonLong(row, "rarity", -1);
            if (rarity is < 3 or > 7) throw new InvalidDataException("奖励规则的品级无效（只能选 3–7 品级）。");
            long cera = JsonLong(row, "cera", 0);
            long itemId = JsonLong(row, "itemId", 0);
            long itemCount = JsonLong(row, "itemCount", 0);
            if (cera is < 0 or > int.MaxValue) throw new InvalidDataException("点券奖励必须在 0–2147483647 之间。");
            if (itemId is < 0 or > uint.MaxValue || itemCount is < 0 or > uint.MaxValue)
                throw new InvalidDataException("奖励道具 ID 或数量无效。");
            if (cera == 0 && itemId == 0 && itemCount == 0) continue;
            if ((itemId == 0) != (itemCount == 0)) throw new InvalidDataException("奖励道具 ID 和数量必须同时填写。");
            if (itemCount > 1_000_000) throw new InvalidDataException("单条奖励道具数量不能超过 1000000。");
            if (cera == 0 && itemId == 0) continue;
            rules.Add(new GmPickupRewardRule(rarity, cera, (uint)itemId, (uint)itemCount));
        }
        return rules.ToArray();
    }

    private static bool TryBuildPickupLink(GmPickupNotice notice, string itemName, int rarity, string text, out byte[] body)
    {
        body = [];
        string anchor = "[" + itemName + "]";
        int at = text.IndexOf(anchor, StringComparison.Ordinal);
        if (at < 0) return false;
        string marked = "\u007f" + text[..at] + "\u007f" + anchor + "\u007f" + text[(at + anchor.Length)..];
        byte[] message;
        try { message = PickupGbk.GetBytes(marked); }
        catch (EncoderFallbackException) { return false; }
        if (message.Length > 256) return false;
        var row = new byte[206];
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(0), PickupLinkColor(rarity));
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(4), notice.ItemId);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(8), notice.QualitySeed);
        row[12] = notice.Reinforcement;
        row[13] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(14), notice.Durability);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(197), uint.MaxValue);
        var links = new byte[207];
        links[0] = 1;
        Buffer.BlockCopy(row, 0, links, 1, row.Length);
        try
        {
            body = LocalMegaphonePackets.SystemLinked(message, LocalPartyWorld.TownChannelId, links);
            return true;
        }
        catch (ProtocolException) { return false; }
    }

    private static uint PickupLinkColor(int rarity) => rarity switch
    {
        1 => 0xFF66AAFFu,
        2 => 0xFFCC99FFu,
        3 => 0xFFFF99FFu,
        4 => 0xFFFFCC00u,
        5 => 0xFFFF6666u,
        6 => 0xFFFF9900u,
        7 => 0xFFFFD700u,
        _ => 0xFFFFFFFFu
    };

    private void AddPickupLog(GmPickupLogEntry entry)
    {
        lock (pickupLogGate)
        {
            pickupLogs.Enqueue(entry);
            while (pickupLogs.Count > MaximumPickupLogs) pickupLogs.Dequeue();
        }
    }

    private GmPickupLogEntry[] PickupLogSnapshot()
    {
        lock (pickupLogGate) return pickupLogs.Reverse().ToArray();
    }

    private async Task<IResult> SavePickupConfigAsync(HttpContext context, CancellationToken token)
    {
        if (!NativeEditing) return Error(FullOnly, 501, true);
        if (!operators.LocalGmEnabled) return Error(AuthorizationMessage, 403);
        if (await ReadJsonAsync(context, token) is not { ValueKind: JsonValueKind.Object } body) return Error("请求格式不正确。");
        string template = (body.TryGetProperty("template", out var node) && node.ValueKind == JsonValueKind.String
            ? node.GetString() : "")?.Trim() ?? "";
        if (template.Length == 0) throw new InvalidDataException("播报文案模板不能为空。");
        if (template.Length > 200) throw new InvalidDataException("播报文案模板过长（最多 200 个字符）。");
        var rewards = ParsePickupRewards(body);
        var value = new GmPickupSettings(Flag(body, "enabled"), Flag(body, "itemLink"), Flag(body, "unique"), Flag(body, "epic"),
            Flag(body, "legend"), Flag(body, "myth"), template) { Rewards = rewards };
        Operations.SavePickupSettings(value);
        log.LogInformation("PickupAnnounceSettingsSaved {Enabled} {ItemLink} {Unique} {Epic} {Legend} {Myth}",
            value.Enabled, value.ItemLink, value.Unique, value.Epic, value.Legend, value.Myth);
        return JsonResult(new
        {
            success = true,
            message = value.Enabled ? "拾取播报设置已保存，立即生效。" : "拾取播报设置已保存（总开关未开启，不会播报）。",
            settings = value,
            logs = PickupLogSnapshot()
        });
    }

    private async Task<IResult> TestPickupAnnounceAsync(CancellationToken token)
    {
        if (!NativeEditing) return Error(FullOnly, 501, true);
        if (!operators.LocalGmEnabled) return Error(AuthorizationMessage, 403);
        var settings = Operations.PickupSettings();
        string template = string.IsNullOrWhiteSpace(settings.Template) ? GmPickupSettings.DefaultTemplate : settings.Template;
        string text = RenderPickupTemplate(template, "测试玩家", "测试副本", "普通级", "测试物品");
        byte[] body;
        try { body = LocalMegaphonePackets.System(text, LocalPartyWorld.TownChannelId); }
        catch (ProtocolException error) { return Error("测试播报发送失败：" + error.Message, 409); }
        int recipients = await operators.BroadcastWorldAsync(LocalMegaphonePackets.PlainNotice, body, token);
        AddPickupLog(new(DateTimeOffset.UtcNow, "", 0, "测试玩家", 0, "测试物品", 0, 0, "测试副本", "普通级", false, recipients, text, true));
        string message = recipients > 0 ? $"已向 {recipients} 名在线角色发送测试播报。" : "当前没有在线角色（或都未进入游戏），测试播报未送达。";
        return JsonResult(new { success = true, message, recipients, logs = PickupLogSnapshot() });
    }

    private IResult EventRecordsFromQuery(HttpContext context)
    {
        string Text(string name) => context.Request.Query[name].FirstOrDefault()?.Trim() ?? "";
        string type = Text("type").ToLowerInvariant();
        if (type is not ("clear" or "incomplete" or "pickup")) type = "all";
        var rarities = new List<int>();
        foreach (var part in Text("rarities").Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (int.TryParse(part, out int rarity) && rarity is >= 3 and <= 7 && !rarities.Contains(rarity)) rarities.Add(rarity);
        var filter = new GmEventQuery(type, Text("dungeon"), Text("account"), Text("character"), Text("item"),
            rarities.ToArray(), Text("broadcastOnly") is "1" or "true", Offset(context), Limit(context));
        var (total, items) = Operations.EventRecords(filter);
        return JsonResult(new { total, items, difficultyNames = LocalGmOperatorService.DifficultyNames });
    }
}
