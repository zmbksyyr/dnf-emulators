using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 在线连接注册表：聊天/组队等需要「推给其他在线角色」的功能共用。
/// 连接在首次发送任何聊天帧或显式注册时进入表内，断线由 TTL 清理。
/// </summary>
public static class Cn115OnlineRegistry
{
    private sealed record Entry(GameConnectionState Connection, DateTime Seen);

    private static readonly ConcurrentDictionary<long, Entry> Map = new();

    public static void Register(GameConnectionState connection)
    {
        Map[connection.ConnectionId] = new Entry(connection, DateTime.UtcNow);
        Prune();
    }

    public static void Unregister(long connectionId) => Map.TryRemove(connectionId, out _);

    public static IReadOnlyList<GameConnectionState> Snapshot()
    {
        Prune();
        var list = new List<GameConnectionState>();
        foreach (var pair in Map) list.Add(pair.Value.Connection);
        return list;
    }

    private static void Prune()
    {
        DateTime cutoff = DateTime.UtcNow.AddMinutes(-30);
        foreach (var pair in Map)
        {
            if (pair.Value.Seen < cutoff) Map.TryRemove(pair.Key, out _);
        }
    }
}
