namespace Citris60.Server;

/// <summary>频道幸运光环运行态条目（s158，对应 7451/7452/7453 [global effect]）。</summary>
public sealed class ChannelAuraEntry
{
    public uint Type { get; init; }          // 1=物品掉落率 2=经验值 3=强化成功率（与客户端 NOTI 195 的 type 同值）
    public uint Value { get; init; }         // 10000=基准（20000=×2.0，10500=×1.05）
    public uint DurationSec { get; init; }   // 光环持续秒数（PVF 为 3600）
    public long ExpiresAt { get; init; }     // unix 秒
    public string SourceName { get; init; } = string.Empty;
}

/// <summary>
/// 频道幸运光环（s158）：官方语义「获得此物品后，使当前频道立即获得光环，进入该频道的所有玩家共享，持续 60 分钟」。
/// 客户端广播协议 NOTI 195（DNF_rebuilt.exe VA 0x43dbf4 分发表索引 0xC3，对应 dnf.str 21393 施放 / 21394 结束）：
///   U8 flag(1=施放 0=结束) + U32 count + count×{ U32 type, U32 value, WireString playerName, U32 durationSec }
/// </summary>
public sealed partial class GameServices
{
    private readonly object _auraMutex = new();
    private readonly Dictionary<byte, Dictionary<uint, ChannelAuraEntry>> _channelAuras = [];

    /// <summary>[global effect] 物品规则缓存（itemId → null=不是光环物品）。</summary>
    private readonly Dictionary<uint, GlobalEffectInfo?> _globalEffectCache = [];

    public bool TryGetGlobalEffectInfo(uint itemId, out GlobalEffectInfo info)
    {
        info = default;
        if (itemId == 0)
            return false;

        lock (_auraMutex)
        {
            if (!_globalEffectCache.TryGetValue(itemId, out GlobalEffectInfo? cached))
            {
                GlobalEffectInfo? found = null;
                if (Pvf is not null && _stackableList.TryGetValue(itemId, out string? path))
                {
                    try
                    {
                        if (GlobalEffectRules.TryRead(Pvf.ReadText("stackable/" + path), out GlobalEffectInfo parsed))
                            found = parsed;
                    }
                    catch (Exception ex)
                    {
                        DnfLog.Warn("aura", $"global effect parse failed item={itemId} err={ex.Message}");
                    }
                }
                _globalEffectCache[itemId] = found;
                cached = found;
            }

            if (cached is null)
                return false;

            info = cached.Value;
            return true;
        }
    }

    /// <summary>触发/续期频道光环并广播 NOTI 195（flag=1）；同类型在剩余时长上叠加，不同类型独立并存。</summary>
    public ChannelAuraEntry ActivateChannelAura(byte channel, uint type, uint value, uint durationSec, string sourceName)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        ChannelAuraEntry entry;
        lock (_auraMutex)
        {
            if (!_channelAuras.TryGetValue(channel, out Dictionary<uint, ChannelAuraEntry>? map))
                _channelAuras[channel] = map = [];
            long baseTime = map.TryGetValue(type, out ChannelAuraEntry? old) && old.ExpiresAt > now ? old.ExpiresAt : now;
            entry = new ChannelAuraEntry
            {
                Type = type,
                Value = value,
                DurationSec = durationSec,
                ExpiresAt = baseTime + durationSec,
                SourceName = sourceName ?? string.Empty,
            };
            map[type] = entry;
        }

        BroadcastChannelAura(channel, true, [entry]);
        DnfLog.Info(
            "aura",
            $"channel aura activated channel={channel} type={type} value={value} duration={durationSec}s expires={entry.ExpiresAt} source={entry.SourceName}");
        return entry;
    }

    /// <summary>结束所有到期的频道光环并广播 NOTI 195（flag=0）；由任意在线会话 tick 驱动。</summary>
    public void ExpireChannelAuras(byte channel, long now)
    {
        List<ChannelAuraEntry>? ended = null;
        lock (_auraMutex)
        {
            if (!_channelAuras.TryGetValue(channel, out Dictionary<uint, ChannelAuraEntry>? map) || map.Count == 0)
                return;
            foreach (var kv in map)
            {
                if (kv.Value.ExpiresAt <= now)
                    (ended ??= []).Add(kv.Value);
            }
            if (ended is null)
                return;
            foreach (ChannelAuraEntry e in ended)
                map.Remove(e.Type);
            if (map.Count == 0)
                _channelAuras.Remove(channel);
        }

        BroadcastChannelAura(channel, false, ended);
        foreach (ChannelAuraEntry e in ended)
            DnfLog.Info("aura", $"channel aura expired channel={channel} type={e.Type} source={e.SourceName}");
    }

    public bool TryGetChannelAura(byte channel, uint type, out ChannelAuraEntry entry)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        lock (_auraMutex)
        {
            if (_channelAuras.TryGetValue(channel, out Dictionary<uint, ChannelAuraEntry>? map) &&
                map.TryGetValue(type, out ChannelAuraEntry? found) && found.ExpiresAt > now)
            {
                entry = found;
                return true;
            }
        }
        entry = null!;
        return false;
    }

    /// <summary>掉落率光环倍率（跨频道取最大，未生效=1.0）。由 ActiveEventEffects 乘入 ItemDropRatio。</summary>
    private double ChannelAuraDropRatioLocked(long now)
    {
        double ratio = 1.0;
        lock (_auraMutex)
        {
            foreach (var map in _channelAuras.Values)
            {
                if (map.TryGetValue(1, out ChannelAuraEntry? drop) && drop.ExpiresAt > now && drop.Value > 0)
                    ratio = Math.Max(ratio, drop.Value / 10000.0);
            }
        }
        return ratio;
    }

    private void BroadcastChannelAura(byte channel, bool start, IReadOnlyList<ChannelAuraEntry> entries)
    {
        if (entries.Count == 0)
            return;

        var body = new ByteBuffer(32);
        body.U8(start ? (byte)1 : (byte)0);
        body.U32((uint)entries.Count);
        foreach (ChannelAuraEntry e in entries)
        {
            body.U32(e.Type);
            body.U32(e.Value);
            // 客户端 WireString 缓冲 0x20（长度须 < 32）
            body.WireString(SocialSessionHelpers.EncodeWireBytes(e.SourceName, 31));
            body.U32(e.DurationSec);
        }

        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = 195, // 幸运光环施放/结束（ServerNotification 枚举未收录，Citris2009 透传 ≤244 原样转发）
            Body = body.Raw(),
        };
        Town.BroadcastOnline(notice, channel);
    }
}