using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

// C17 (category 1, opcode 17) normal / party / raid / channel chat handler.
// 1.1.0 flow:
//   1. decrypt C17 body with opcode 17, parse CP936 chat body (type/charId/unknown/server?/len/text)
//   2. build chat broadcast payload (16 + textBytes): type(1), charId(2), server(1), len(4), cp936 text, 0(4), channel/config(4)
//   3. send S12 category 0 (broadcast/display) to sender, then S17 category 1 ack body { 1 } to sender
//   4. broadcast S12 independently encrypted per recipient to live peers (party/town/raid/channel) with per-peer fault isolation
public sealed class Cn115ChatHandler : IGameMessageHandler
{
    private const ushort ChatRequestOpCode = 17;
    private const ushort ChatBroadcastOpCode = 12;
    private const int PeerSendTimeoutMs = 1500;

    private static readonly Encoding Cp936 = CodePagesEncodingProvider.Instance.GetEncoding(936)!;

    private readonly ICharacterStore _characters;
    private readonly IProtocolLog _log;

    public Cn115NativeFriends? NativeFriends { get; set; }
    public Cn115TownPresence? TownPresence { get; set; }
    public Cn115PartyDirectory? Parties { get; set; }
    public Cn115RaidDirectory? Raids { get; set; }
    public Cn115SoleEquipment? SoleEquipment { get; set; }
    public Cn115QuestAdventure? AbyssAdventure { get; set; }
    public Cn115AiCompanionService? AiCompanions { get; set; }
    public Cn115Skills? NativeCombos { get; set; }
    public Cn110GuildR28? Guild { get; set; }
    public Func<GameConnectionState, long, long, string, CancellationToken, Task<string?>>? LocalCommand { get; set; }

    public Cn115Marriage? Marriage { get; set; }
    public byte Category => 1;

    public ushort OpCode => ChatRequestOpCode;

    public Cn115ChatHandler(
        ICharacterStore characters,
        IProtocolLog log,
        Cn115TownPresence? townPresence = null,
        Cn115PartyDirectory? parties = null,
        Cn115RaidDirectory? raids = null)
    {
        _characters = characters;
        _log = log;
        TownPresence = townPresence;
        Parties = parties;
        Raids = raids;
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected || frame.Length < 13)
        {
            return;
        }
        byte[]? keys = connection.Cn115KeyMaterial;
        if (keys == null || keys.Length != 334)
        {
            return;
        }
        long? accountId = connection.Session.AccountId;
        long? characterId = connection.Session.SelectedCharacterId;
        if (!accountId.HasValue || !characterId.HasValue || characterId.Value <= 0 || characterId.Value > ushort.MaxValue)
        {
            return;
        }
        CharacterRecord? character = _characters.Find(accountId.Value, characterId.Value);
        if ((object?)character == null)
        {
            return;
        }
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
        {
            return;
        }

        byte[] plain;
        try
        {
            plain = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is System.Security.Cryptography.CryptographicException)
        {
            _log.Write(ProtocolLogLevel.Warn, "CHAT", "C17 rejected: body decrypt failed: " + ex.Message, connection.ConnectionId);
            return;
        }

        if (plain.Length > 0 && plain[0] == 38)
        {
            // Never pass a private request through the channel or local command handlers.
            await WhisperAsync(connection, character, stamp, plain, ct);
            return;
        }

        ushort sequence = frame.Length >= 13 ? BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)) : (ushort)0;
        // 1.1.0 parser (0x1763960):
        //   0x00 type(1), 0x01 charId(2), 0x03 unknown/server(4), 0x07 byteLen(4), 0x0b CP936 text(L), pad to 16
        if (!TryParseRequest(plain, connection.QuestAdventure != null, out byte chatType, out string text))
        {
            _log.Write(ProtocolLogLevel.Warn, "CHAT", $"C17 rejected: invalid body len={plain.Length} hex={Convert.ToHexString(plain.AsSpan(0, Math.Min(plain.Length, 48)))}", connection.ConnectionId);
            return;
        }

        // 1.1.0 S17/S12 broadcast payload builder (0x1763740).
        string error = string.Empty;
        if (chatType >= 0x54 || !TryValidateText(text, out byte[] broadcastBytes, out error))
        {
            _log.Write(ProtocolLogLevel.Warn, "CHAT", "C17 rejected: " + error, connection.ConnectionId);
            return;
        }
        string trimmed = text.Trim();
        if (chatType is 0 or 2 or 3 && NativeCombos != null &&
            await NativeCombos.HandleNativeComboAsync(connection, character, trimmed, ct) is { } comboNotice)
        {
            if (!connection.Session.Owns(stamp)) return;
            var ack = Cn115PacketCipher.Transform(keys, OpCode, new byte[] { 1 }, encrypt: true);
            await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, ack), "CN115 native combo command S17", ct);
            if (connection.Session.Owns(stamp))
                await SendLocalChatNoticeAsync(connection, (ushort)characterId.Value, comboNotice, ct);
            return;
        }
        if (AbyssAdventure != null && trimmed.Equals("#retry", StringComparison.OrdinalIgnoreCase))
        {
            var ack = Cn115PacketCipher.Transform(keys, OpCode, new byte[] { 1 }, encrypt: true);
            await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, ack), "CN115 abyss command S17", ct);
            if (!connection.Session.Owns(stamp)) return;
            var notice = await AbyssAdventure.RetrySettledAbyssAsync(connection, sequence, ct);
            if (notice != null && connection.Session.Owns(stamp))
                await Cn115RaidRecruitment.Send(connection, 0, 488, Cn110RaidWave3.Notice(notice), ct);
            return;
        }
        if (AbyssAdventure != null && trimmed.Equals("#unlock", StringComparison.OrdinalIgnoreCase))
        {
            var ack = Cn115PacketCipher.Transform(keys, OpCode, new byte[] { 1 }, encrypt: true);
            await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, ack), "CN115 unlock command S17", ct);
            if (!connection.Session.Owns(stamp)) return;
            string notice = AbyssAdventure.UnlockStaleAdventure(connection);
            if (connection.Session.Owns(stamp))
                await Cn115RaidRecruitment.Send(connection, 0, 488, Cn110RaidWave3.Notice(notice), ct);
            _log.Write(ProtocolLogLevel.Info, "CHAT", $"C17 #unlock executed char={characterId.Value}: {notice}", connection.ConnectionId);
            return;
        }
        if (AiCompanions != null &&
            (trimmed.Equals("#ai", StringComparison.OrdinalIgnoreCase) ||
             trimmed.StartsWith("#ai ", StringComparison.OrdinalIgnoreCase)))
        {
            string? aiNotice = await AiCompanions.TryHandleChatCommandAsync(connection, accountId.Value, characterId.Value, trimmed, ct).ConfigureAwait(continueOnCapturedContext: false);
            if (aiNotice != null)
            {
                if (!connection.Session.Owns(stamp))
                {
                    return;
                }
                byte[] aiAck = Cn115PacketCipher.Transform(keys, OpCode, new byte[] { 1 }, encrypt: true);
                await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, aiAck), "CN115 ai companion command S17", ct).ConfigureAwait(continueOnCapturedContext: false);
                if (!connection.Session.Owns(stamp))
                {
                    return;
                }
                await SendLocalChatNoticeAsync(connection, checked((ushort)characterId.Value), aiNotice, ct).ConfigureAwait(continueOnCapturedContext: false);
                _log.Write(ProtocolLogLevel.Info, "CHAT", $"C17 #ai command executed char={characterId.Value} cmd={trimmed}", connection.ConnectionId);
                return;
            }
        }
        if (Marriage != null &&
            (trimmed.StartsWith("#结婚", StringComparison.Ordinal) ||
             trimmed.StartsWith("#离婚", StringComparison.Ordinal) ||
             trimmed.StartsWith("#marry", StringComparison.OrdinalIgnoreCase)))
        {
            string? marriageNotice = await Marriage.HandleChatCommandAsync(connection, accountId.Value, characterId.Value, trimmed, ct).ConfigureAwait(false);
            if (marriageNotice != null)
            {
                if (!connection.Session.Owns(stamp)) return;
                byte[] marriageAck = Cn115PacketCipher.Transform(keys, OpCode, new byte[] { 1 }, encrypt: true);
                await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, marriageAck), "CN115 marriage command S17", ct).ConfigureAwait(false);
                if (!connection.Session.Owns(stamp)) return;
                await SendLocalChatNoticeAsync(connection, checked((ushort)characterId.Value), marriageNotice, ct).ConfigureAwait(false);
                _log.Write(ProtocolLogLevel.Info, "CHAT", $"C17 marriage command executed char={characterId.Value}", connection.ConnectionId);
                return;
            }
        }
        if (LocalCommand != null &&
            trimmed.StartsWith("#raid", StringComparison.OrdinalIgnoreCase) &&
            (trimmed.Length == 5 || trimmed[5] == ' '))
        {
            string? commandNotice = await LocalCommand(connection, accountId.Value, characterId.Value, trimmed, ct).ConfigureAwait(continueOnCapturedContext: false);
            if (commandNotice != null)
            {
                if (!connection.Session.Owns(stamp))
                {
                    return;
                }
                byte[] cmdAck = Cn115PacketCipher.Transform(keys, OpCode, new byte[] { 1 }, encrypt: true);
                await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, cmdAck), "CN115 player chat command S17", ct).ConfigureAwait(continueOnCapturedContext: false);
                if (!connection.Session.Owns(stamp))
                {
                    return;
                }
                byte[] noticeEnc = Cn115PacketCipher.Transform(keys, 488, Cn110RaidWave3.Notice(commandNotice), encrypt: true);
                await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 488, noticeEnc), "CN115 player chat command S488", ct).ConfigureAwait(continueOnCapturedContext: false);
                _log.Write(ProtocolLogLevel.Info, "CHAT", $"C17 local command executed char={characterId.Value} cmd={trimmed}", connection.ConnectionId);
                return;
            }
        }
        ushort characterWireId = (ushort)characterId.Value;
        byte serverNo = connection.Cn115ServerNo;
        if (serverNo >= 0xfa)
        {
            serverNo = 0;
        }
        int channelNo = connection.Cn115ChannelNo;
        byte[] broadcast = BuildBroadcastPayload(chatType, characterWireId, serverNo, broadcastBytes, channelNo);

        if (!connection.Session.Owns(stamp))
        {
            return;
        }

        // 1.1.0 sends the category-0 display packet before the category-1 C17 acknowledgement.
        byte[] broadcastEncrypted = Cn115PacketCipher.Transform(keys, ChatBroadcastOpCode, broadcast, encrypt: true);
        await connection.Sink.SendAsync(GamePacketCn115.Seal(0, ChatBroadcastOpCode, broadcastEncrypted), "CN115 player chat S12", ct).ConfigureAwait(continueOnCapturedContext: false);
        if (!connection.Session.Owns(stamp))
        {
            return;
        }

        if (chatType is 0 or 2 or 3 && connection.QuestAdventure == null && !connection.QuestDungeonMenu &&
            SoleEquipment?.TryTriggerTownChatEffect(character, text) is { } effect)
        {
            byte[] payload = new byte[effect.OpCode == 2653 ? 10 : 6];
            if (effect.OpCode == 2653)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(payload, characterWireId);
                BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(2), effect.ItemId);
                BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(6), effect.Parameter);
            }
            else
            {
                BinaryPrimitives.WriteInt32LittleEndian(payload, effect.Parameter);
                BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4), characterWireId);
            }
            var wire = Cn115PacketCipher.Transform(keys, effect.OpCode, payload, encrypt: true);
            await connection.Sink.SendAsync(GamePacketCn115.Seal(0, effect.OpCode, wire), "CN115 sole town effect", ct);
            foreach (var peer in CollectRecipients(connection, 0))
                if (peer.QuestAdventure == null)
                    await SendPeerBroadcastAsync(peer, payload, ct, effect.OpCode);
            if (!connection.Session.Owns(stamp)) return;
        }

        byte[] ackEncrypted = Cn115PacketCipher.Transform(keys, OpCode, new byte[] { 1 }, encrypt: true);
        await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, ackEncrypted), "CN115 player chat S17", ct).ConfigureAwait(continueOnCapturedContext: false);

        if (chatType == 6 && Guild != null)
        {
            long? senderGuildId = Guild.GetGuildIdForCharacter(character.Id);
            if (senderGuildId.HasValue)
            {
                Guild.AppendGuildChatLog(senderGuildId.Value, character.Name, text);
            }
        }

        List<GameConnectionState> recipients = CollectRecipients(connection, chatType);
        foreach (GameConnectionState peer in recipients)
        {
            await SendPeerBroadcastAsync(peer, broadcast, ct).ConfigureAwait(continueOnCapturedContext: false);
        }

        if (TownPresence != null && chatType is 0 or 2 or 3 or 4 && connection.Session.Owns(stamp))
            TownPresence.ScriptPlayerChat(connection, text, character.Name, chatType);
        _log.Write(ProtocolLogLevel.Info, "CHAT", $"C17 chat sent type={chatType} char={characterWireId} seq={sequence} peers={recipients.Count} text={text}", connection.ConnectionId);
    }

    private async Task WhisperAsync(GameConnectionState sender, CharacterRecord player, LogicalSession.IdentityStamp stamp,
        byte[] plain, CancellationToken ct)
    {
        if (!sender.Session.Owns(stamp)) return;
        int offset = 7;
        byte[]? ReadField(int limit)
        {
            if (offset > plain.Length - 4) return null;
            int length = BinaryPrimitives.ReadInt32LittleEndian(plain.AsSpan(offset));
            offset += 4;
            if (length < 1 || length > limit + 1 || length > plain.Length - offset) return null;
            var field = plain.AsSpan(offset, length);
            offset += length;
            if (field[^1] == 0) field = field[..^1];
            return field.Length > 0 && field.Length <= limit && !field.Contains((byte)0) ? field.ToArray() : null;
        }
        var text = ReadField(508);
        var target = ReadField(16);
        bool delivered = false;
        if (text != null && target != null && TownPresence != null && plain.Length - offset <= 16 &&
            TryValidateText(Cp936.GetString(text), out var encoded, out _) && encoded.AsSpan().SequenceEqual(text) &&
            NativeFriends?.WhisperTarget(player, target) is { } friend)
        {
            var peers = TownPresence.GetAllSelectedCharacterConnections().Where(c =>
                c.Session.AccountId == friend.AccountId && c.Session.SelectedCharacterId == friend.Id).Take(2).ToArray();
            if (peers.Length == 1)
            {
                var peer = peers[0];
                var recipient = peer.Session.ReadIdentity();
                if (recipient.Account == friend.AccountId && recipient.Character == friend.Id &&
                    peer.Session.Owns(recipient) && sender.Session.Owns(stamp))
                {
                    delivered = await SendPeerBroadcastAsync(peer, WhisperBody(player.NameBytes, text, player.NameBytes),
                        ct, 65, recipient);
                    if (delivered && sender.Session.Owns(stamp))
                        await SendPeerBroadcastAsync(sender, WhisperBody(player.NameBytes, text, target), ct, 65, stamp);
                }
            }
        }
        if (!sender.Session.Owns(stamp)) return;
        await Cn115ExplorerClub.SendAsync(sender, 1, 17, [1], ct);
        if (!delivered && sender.Session.Owns(stamp))
            await SendLocalChatNoticeAsync(sender, (ushort)player.Id, "私聊未送达，请确认对方是在线好友。", ct);
    }

    private static byte[] WhisperBody(byte[] speaker, byte[] text, byte[] target)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        void Field(byte[] value) { w.Write(value.Length); w.Write(value); }
        w.Write((byte)38);
        w.Write((byte)0);
        Field(speaker);
        w.Write((byte)0xfa);
        Field(text);
        Field(speaker);
        Field(target);
        w.Write((byte)0);
        stream.SetLength((stream.Length + 15) & ~15L);
        return stream.ToArray();
    }

    private List<GameConnectionState> CollectRecipients(GameConnectionState sender, byte chatType)
    {
        var recipients = new List<GameConnectionState>();
        var seen = new HashSet<long> { sender.ConnectionId };

        void AddPeer(GameConnectionState? peer)
        {
            if (peer == null || !seen.Add(peer.ConnectionId))
            {
                return;
            }
            recipients.Add(peer);
        }

        if (chatType == 6 && Guild != null && TownPresence != null &&
            sender.Session.SelectedCharacterId is long senderCharId)
        {
            long? senderGuildId = Guild.GetGuildIdForCharacter(senderCharId);
            if (senderGuildId.HasValue)
            {
                foreach (GameConnectionState peer in TownPresence.GetAllSelectedCharacterConnections())
                {
                    if (peer.Session.SelectedCharacterId is long peerCharId &&
                        Guild.GetGuildIdForCharacter(peerCharId) == senderGuildId.Value)
                    {
                        AddPeer(peer);
                    }
                }
            }
            return recipients;
        }

        if (chatType == 3)
        {
            Cn115PartyDirectory.Snapshot? party = Parties?.Find(sender);
            if (party != null)
            {
                foreach (Cn115PartyDirectory.Member member in party.Members)
                {
                    if (member.Current)
                    {
                        AddPeer(member.Connection);
                    }
                }
            }
            Cn115RaidDirectory.Snapshot? raid = Raids?.Find(sender);
            if (raid != null)
            {
                byte? senderParty = null;
                foreach (Cn115RaidDirectory.Member m in raid.Members)
                {
                    if (m.Connection == sender && m.Current)
                    {
                        senderParty = m.Party;
                        break;
                    }
                }
                if (senderParty.HasValue)
                {
                    foreach (Cn115RaidDirectory.Member m in raid.Members)
                    {
                        if (m.Current && m.Party == senderParty.Value)
                        {
                            AddPeer(m.Connection);
                        }
                    }
                }
            }
            return recipients;
        }

        if (chatType == 0 || chatType == 2)
        {
            if (sender.QuestAdventure == null && TownPresence != null)
            {
                foreach (GameConnectionState peer in TownPresence.GetInteractablePeers(sender))
                {
                    AddPeer(peer);
                }
            }
            return recipients;
        }

        Cn115RaidDirectory.Snapshot? activeRaid = Raids?.Find(sender);
        if (activeRaid != null)
        {
            foreach (Cn115RaidDirectory.Member m in activeRaid.Members)
            {
                if (m.Current)
                {
                    AddPeer(m.Connection);
                }
            }
        }
        else if (sender.QuestAdventure == null && TownPresence != null)
        {
            foreach (GameConnectionState peer in TownPresence.GetChannelPeers(sender))
            {
                AddPeer(peer);
            }
        }

        return recipients;
    }

    private async Task<bool> SendPeerBroadcastAsync(GameConnectionState peer, byte[] broadcastPlain, CancellationToken ct, ushort op = ChatBroadcastOpCode,
        LogicalSession.IdentityStamp? expected = null)
    {
        if (peer.StreamBroken || peer.Disconnected.IsCancellationRequested || peer.Session.State != SessionState.CharacterSelected)
        {
            return false;
        }
        byte[]? peerKeys = peer.Cn115KeyMaterial;
        if (peerKeys == null || peerKeys.Length != 334)
        {
            return false;
        }
        var peerStamp = peer.Session.ReadIdentity();
        if (expected.HasValue && !peer.Session.Owns(expected.Value)) return false;
        if (!peerStamp.Account.HasValue || !peerStamp.Character.HasValue || !peer.Session.Owns(peerStamp))
        {
            return false;
        }
        byte[] peerEncrypted = Cn115PacketCipher.Transform(peerKeys, op, broadcastPlain, encrypt: true);
        byte[] frame = GamePacketCn115.Seal(0, op, peerEncrypted);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, peer.Disconnected);
        timeout.CancelAfter(PeerSendTimeoutMs);
        try
        {
            await peer.Sink.SendAsync(frame, $"CN115 peer chat S{op}", timeout.Token).ConfigureAwait(continueOnCapturedContext: false);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested || ex is not OperationCanceledException)
        {
            _log.Write(ProtocolLogLevel.Warn, "CHAT", $"Peer chat S{op} send skipped: {ex.Message}", peer.ConnectionId);
            return false;
        }
    }

    private static bool TryParseRequest(byte[] plain, bool inDungeon, out byte chatType, out string text)
    {
        chatType = 0;
        text = string.Empty;
        if (plain.Length < 16 || (plain.Length & 15) != 0)
        {
            return false;
        }
        byte type = plain[0];
        if (!((type >= 3 && type <= 4) || !inDungeon || type != 2))
        {
            return false;
        }
        uint byteLength = BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(7));
        if (byteLength == 0 || byteLength > 0x1fc || 11u + byteLength > (uint)plain.Length)
        {
            return false;
        }
        int aligned = (int)((byteLength + 0x1a) & ~0xfu);
        if (aligned > plain.Length)
        {
            return false;
        }
        ReadOnlySpan<byte> raw = plain.AsSpan(11, (int)byteLength);
        while (raw.Length > 0 && raw[^1] == 0)
        {
            raw = raw[..^1];
        }
        if (raw.Length == 0 || raw.IndexOf((byte)0) >= 0)
        {
            return false;
        }
        string decoded = Cp936.GetString(raw);
        if (decoded.Length >= 255)
        {
            return false;
        }
        chatType = type;
        text = decoded;
        return true;
    }

    private static bool TryValidateText(string text, out byte[] encoded, out string error)
    {
        encoded = Array.Empty<byte>();
        error = string.Empty;
        byte[] bytes = Cp936.GetBytes(text);
        if (bytes.Length == 0 || bytes.Length > 255)
        {
            error = "Chat must fit 255 CP936 bytes";
            return false;
        }
        if (Array.IndexOf(bytes, (byte)0) >= 0)
        {
            error = "Invalid C17 chat text";
            return false;
        }
        encoded = bytes;
        return true;
    }

    /// <summary>
    /// Sends a lightweight local chat-box line (N12) directly to one connection without popping up
    /// an intrusive blocking N488 announcement modal.
    /// </summary>
    public static Task SendLocalChatNoticeAsync(
        GameConnectionState connection,
        ushort speakerWireId,
        string text,
        CancellationToken ct) =>
        SendProjectedChatAsync(connection, speakerWireId, text, connection.QuestAdventure != null ? (byte)2 : (byte)3, ct);

    internal static async Task<bool> SendProjectedChatAsync(GameConnectionState connection, ushort speakerWireId,
        string text, byte chatType, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text)
            || connection.StreamBroken
            || connection.Disconnected.IsCancellationRequested
            || connection.Cn115KeyMaterial is not { Length: 334 } keys)
        {
            return false;
        }
        byte[] rawBytes = Cp936.GetBytes(text);
        if (rawBytes.Length == 0)
        {
            return false;
        }
        if (rawBytes.Length > 250)
        {
            int cut = 250;
            while (cut > 0 && (rawBytes[cut - 1] >= 0x80))
            {
                // Avoid splitting a 2-byte GBK character boundary
                int run = 0;
                for (int i = cut - 1; i >= 0 && rawBytes[i] >= 0x80; i--) run++;
                if ((run & 1) == 1) cut--;
                break;
            }
            rawBytes = rawBytes.AsSpan(0, Math.Max(1, cut)).ToArray();
        }
        byte[] plain = BuildBroadcastPayload(chatType, speakerWireId, connection.Cn115ServerNo, rawBytes, connection.Cn115ChannelNo);
        int paddedLen = (plain.Length + 15) / 16 * 16;
        if (paddedLen != plain.Length)
        {
            byte[] padded = new byte[paddedLen];
            plain.CopyTo(padded, 0);
            plain = padded;
        }
        byte[] encrypted = Cn115PacketCipher.Transform(keys, ChatBroadcastOpCode, plain, encrypt: true);
        await connection.Sink.SendAsync(GamePacketCn115.Seal(0, ChatBroadcastOpCode, encrypted), "CN115 local chat notice N12", ct).ConfigureAwait(false);
        return true;
    }

    // Mirrors 0x1763740: MemoryStream writes
    //   byte type, ushort charId, byte serverNo, int textByteLength, text, int 0, int channelNo.
    private static byte[] BuildBroadcastPayload(byte chatType, ushort characterWireId, byte serverNo, byte[] textBytes, int channelNo)
    {
        byte[] payload = new byte[16 + textBytes.Length];
        payload[0] = chatType;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(1), characterWireId);
        payload[3] = serverNo;
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4), textBytes.Length);
        textBytes.CopyTo(payload.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(8 + textBytes.Length), 0);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(12 + textBytes.Length), channelNo);
        return payload;
    }
}
