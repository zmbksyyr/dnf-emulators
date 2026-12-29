using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 同副本队伍场景同步。
///
/// 现状（2026-11-26 前）：<c>Cn115SceneEntryHandler</c> / <c>Cn115MoveMapHandler</c> 只回本连接，
/// 两名队员各自进同一副本后互相不可见——服务端没有任何跨端推送。
///
/// 这里按 (server, channel, dungeon, party) 登记已进本的连接，在进本/换房成功后互推：
///   op2 角色外观（<see cref="Cn115Inventory.BuildAppearance"/>，组队面板同一包型）
///   op3 user state（<see cref="UserStateCn115.Scene"/>，进本时本机 actor 用的同一包型）
/// 只使用客户端已解析的包型与现有构造器，不新造 opcode。
/// </summary>
public sealed class Cn115PartySceneSync
{
    public sealed record Entry(long ConnectionId, GameConnectionState Connection, long Account, long Character, ushort Party, uint Dungeon, byte Room);

    private readonly object _gate = new();

    private readonly Dictionary<long, Entry> _entries = new();

    public Entry Enter(GameConnectionState connection, long account, long character, ushort party, uint dungeon, byte room)
    {
        lock (_gate)
        {
            Prune();
            Entry entry = new(connection.ConnectionId, connection, account, character, party, dungeon, room);
            _entries[connection.ConnectionId] = entry;
            return entry;
        }
    }

    public void Move(GameConnectionState connection, byte room)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(connection.ConnectionId, out Entry? entry))
            {
                _entries[connection.ConnectionId] = entry with { Room = room };
            }
        }
    }

    public void Leave(GameConnectionState connection)
    {
        lock (_gate)
        {
            _entries.Remove(connection.ConnectionId);
        }
    }

    public Entry[] Peers(GameConnectionState connection, uint dungeon, byte room)
    {
        lock (_gate)
        {
            Prune();
            if (!_entries.TryGetValue(connection.ConnectionId, out Entry? self) || self.Party == 0)
            {
                return Array.Empty<Entry>();
            }
            return _entries.Values.Where((Entry e) =>
                e.ConnectionId != self.ConnectionId
                && e.Party == self.Party
                && e.Dungeon == dungeon
                && e.Room == room
                && Alive(e)).ToArray();
        }
    }

    /// <summary>把本连接与同队同房间队友的外观/状态互推（双向各一次）。stateTemplate 用抓包同形的 16B user state（[1]=actor id）。</summary>
    public async Task PublishAsync(GameConnectionState connection, ICharacterStore characters, Cn115Inventory inventory, IProtocolLog log, ReadOnlyMemory<byte> stateTemplate, CancellationToken ct)
    {
        Entry? self;
        lock (_gate)
        {
            Prune();
            if (!_entries.TryGetValue(connection.ConnectionId, out self) || self.Party == 0)
            {
                return;
            }
        }
        CharacterRecord? own = characters.Find(self.Account, self.Character);
        if (own == null)
        {
            return;
        }
        Entry[] peers = Peers(connection, self.Dungeon, self.Room);
        byte[] Body(ushort actor)
        {
            byte[] body = stateTemplate.Length == 16 ? stateTemplate.ToArray() : UserStateCn115.Scene(actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), actor);
            return body;
        }
        foreach (Entry peer in peers)
        {
            CharacterRecord? other = characters.Find(peer.Account, peer.Character);
            byte[]? keysSelf = connection.Cn115KeyMaterial;
            byte[]? keysPeer = peer.Connection.Cn115KeyMaterial;
            if (other == null || keysSelf == null || keysPeer == null)
            {
                continue;
            }
            try
            {
                await connection.Sink.SendAsync(inventory.BuildAppearance(connection, other), "CN115 party scene peer identity", ct).ConfigureAwait(continueOnCapturedContext: false);
                await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 3, Cn115PacketCipher.Transform(keysSelf, 3, Body(checked((ushort)peer.Character)), encrypt: true)), "CN115 party scene peer state", ct).ConfigureAwait(continueOnCapturedContext: false);
                await peer.Connection.Sink.SendAsync(inventory.BuildAppearance(peer.Connection, own), "CN115 party scene join identity", ct).ConfigureAwait(continueOnCapturedContext: false);
                await peer.Connection.Sink.SendAsync(GamePacketCn115.Seal(0, 3, Cn115PacketCipher.Transform(keysPeer, 3, Body(checked((ushort)self.Character)), encrypt: true)), "CN115 party scene join state", ct).ConfigureAwait(continueOnCapturedContext: false);
                log.Write(ProtocolLogLevel.Info, "PARTY-SCENE", $"cross-push dungeon={self.Dungeon} room={self.Room} self={self.Character} peer={peer.Character} peers={peers.Length}", connection.ConnectionId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.Write(ProtocolLogLevel.Warn, "PARTY-SCENE", $"cross-push failed self={self.Character} peer={peer.Character}: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
            }
        }
    }

    private static bool Alive(Entry e)
    {
        return e.Connection.SceneEntrySent
            && !e.Connection.TutorialReturnSent
            && !e.Connection.Disconnected.IsCancellationRequested
            && e.Connection.Session.State == SessionState.CharacterSelected;
    }

    private void Prune()
    {
        foreach (long id in _entries.Where((KeyValuePair<long, Entry> kv) => kv.Value.Connection.Disconnected.IsCancellationRequested || kv.Value.Connection.Session.State != SessionState.CharacterSelected).Select((KeyValuePair<long, Entry> kv) => kv.Key).ToArray())
        {
            _entries.Remove(id);
        }
    }
}
