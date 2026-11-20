// Game server TCP listener. One listener per game port (channel ports).
// Each accepted connection gets its own GameSession (isolated state) and
// its own frame loop. Frames: C2S 13-byte header, S2C 16-byte header.
// On connect the server immediately sends op1 (392B channel info) +
// op1 (72B login channel), matching the 11-16 server and the HF capture.
// On disconnect the session leaves its town room.

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using DnfServer.Game;
using DnfServer.Game.Party;
using DnfServer.Game.Town;
using DnfServer.Infrastructure;
using DnfServer.Protocol;
using DnfServer.Protocol.S4;

namespace DnfServer.Host;

public sealed class GameServer
{
    private readonly IReadOnlyList<int> _ports;
    private readonly AccountStore _accounts;
    private readonly CharacterStore _characters;
    private readonly QuestStore _quests;
    private readonly SkillStore _skills;
    private readonly SubProfessionStore _subProfs;
    private readonly CombatService _combat;
    private readonly DropService _drops;
    private readonly EnhancementService _enhance;
    private readonly TownRoomRegistry _rooms;
    private readonly PartyManager _parties;
    private readonly CashShopStore _shop;
    private readonly GuildStore _guilds;
    private readonly string _gameIp;
    private readonly bool _s4Mode;
    private readonly bool _s4EncryptReplies;
    private readonly List<TcpListener> _listeners = new();

    // s4Mode selects the S4 (V34.1.6.0) protocol branch: S4 opcodes,
    // S4 cipher-chain decryption, S4 town-entry sequence. Default false
    // = the 37.8 branch, unchanged.
    // s4EncryptReplies (S4 only, default false) encrypts every S2C
    // reply body with S4Cipher.Encrypt before framing: all router
    // replies (noti 2, 23, 24, 27, 29, 124, op1554, room notices)
    // and room broadcasts via session.SendAsync. False = current
    // behaviour, plaintext S2C (all existing tests). True = encrypted
    // S2C; a reply whose algorithm is not implemented yet falls back
    // to plaintext with a log line instead of dropping the reply or
    // closing the session.
    // EXCLUDED: the on-connect op1 392B/72B frames. They carry the
    // session key material itself; encrypting them with that same key
    // would be circular -- the client cannot decrypt the key it has
    // not yet received. They always go out as built (plaintext).
    // Whether the real S4 client actually requires encrypted S2C is
    // UNVERIFIED -- if Codex finds the real client rejects plaintext
    // replies, restart with --s4-encrypt-replies and retest.
    public GameServer(IReadOnlyList<int> ports, AccountStore accounts, CharacterStore characters, QuestStore quests, SkillStore skills, SubProfessionStore subProfs, TownRoomRegistry rooms, CashShopStore shop, GuildStore guilds, string gameIp, bool s4Mode = false, bool s4EncryptReplies = false)
    {
        _ports = ports;
        _accounts = accounts;
        _characters = characters;
        _quests = quests;
        _skills = skills;
        _subProfs = subProfs;
        _combat = new CombatService(skills);
        _drops = new DropService(characters);
        _enhance = new EnhancementService(characters);
        _rooms = rooms;
        _shop = shop;
        _guilds = guilds;
        _parties = new PartyManager();
        _gameIp = gameIp;
        _s4Mode = s4Mode;
        _s4EncryptReplies = s4EncryptReplies;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        if (_s4Mode)
            Console.WriteLine($"[game] s4 mode, S4EncryptReplies={_s4EncryptReplies}");
        foreach (int port in _ports)
        {
            var listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            _listeners.Add(listener);
            Console.WriteLine($"[game] listening on 0.0.0.0:{port}");
            _ = AcceptLoopAsync(listener, port, ct);
        }
        await Task.Delay(Timeout.Infinite, ct);
    }

    private async Task AcceptLoopAsync(TcpListener listener, int port, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(ct);
                _ = HandleConnectionAsync(client, port, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // shutdown
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, int port, CancellationToken ct)
    {
        var remote = (IPEndPoint)client.Client.RemoteEndPoint!;
        var session = new GameSession(Guid.NewGuid(), remote.Address);
        session.Seed = BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
        session.KeyMaterial = ChannelInfoPacket.NewKeyMaterial();
        session.ChannelId = ChannelCatalog.ByPort(port).Id;
        session.AdvertisedGameIp = _gameIp;
        var capture = new SessionCapture(session);
        string tag = _s4Mode ? "s4" : "game";
        Console.WriteLine($"[{tag}:{port}] connect {remote} session={session.Id}");
        // One router per protocol branch; the other branch is not built.
        GamePacketRouter? router = _s4Mode ? null : new GamePacketRouter(session, _accounts, _characters, _rooms);
        S4GamePacketRouter? s4Router = _s4Mode ? new S4GamePacketRouter(session, _accounts, _characters, _quests, _skills, _subProfs, _combat, _drops, _enhance, _rooms, _parties, _shop, _guilds) : null;
        S4Cipher? s4Cipher = _s4Mode ? new S4Cipher(session.KeyMaterial) : null;
        try
        {
            using NetworkStream stream = client.GetStream();
            // S2C encryption (S4 only): when S4EncryptReplies is on,
            // encrypt the reply body with S4Cipher.Encrypt before
            // framing; a missing algorithm (NotSupportedException) logs
            // and falls back to plaintext instead of dropping the reply
            // or closing the session. Whether the real S4 client
            // requires encrypted S2C is UNVERIFIED (see the
            // S4EncryptReplies comment on the constructor); default is
            // plaintext. In 37.8 mode this is a no-op passthrough.
            byte[] EncryptS4ReplyBody(ushort opcode, byte[] body)
            {
                if (!_s4Mode || !_s4EncryptReplies)
                    return body;
                try
                {
                    return s4Cipher!.Encrypt(opcode, body);
                }
                catch (NotSupportedException ex)
                {
                    Console.WriteLine($"[{tag}:{port}] {session.Id} S2C encrypt fallback (plaintext) opcode={opcode}: {ex.Message}");
                    return body;
                }
            }
            // Serialize all writes to this connection (own replies plus
            // room broadcasts from other sessions' handlers).
            var writeGate = new SemaphoreSlim(1, 1);
            session.SendAsync = async reply =>
            {
                byte[] body = EncryptS4ReplyBody(reply.Opcode, reply.Body);
                byte[] frame = WireFrame.EncodeServer(reply.Opcode, body, reply.Type);
                await writeGate.WaitAsync(ct);
                try { await stream.WriteAsync(frame, ct); }
                finally { writeGate.Release(); }
            };
            // On-connect hello: op1 (392B channel info) + op1 (72B login channel).
            // The channel-info frame carries
            // the session key material, so encrypting it with that same
            // session-cipher encryption would be circular; S4 instead uses its fixed bootstrap transform.
            ChannelEntry channel = ChannelCatalog.ByPort(port);
            ulong serverUnixTime = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            byte[] op1Info = ChannelInfoPacket.BuildOp1(channel.Name, session.Seed, session.KeyMaterial, groupId: 1, channelId: (byte)channel.Id, serverUnixTime);
            byte[] op1Login = ChannelInfoPacket.BuildOp1LoginChannel(accountId: 0, gameIp: _gameIp);
            if (_s4Mode)
            {
                // Bootstrap key material uses a fixed byte transform, not the session cipher.
                // Transform the length-prefixed protobuf region after the 16-byte frame header.
                // PROVEN by the real S4 client (capture 6aa15c4a): Codex's validation server
                // applied this transform and the client installed the session key (op8/op1256
                // decrypted with it). WITHOUT the transform the client does NOT install the
                // key -- op8/op1256 decrypt to garbage ("unsupported roster request") even
                // though the key material itself is correct. So this runs for every S4
                // session, NOT only when S4EncryptReplies is on.
                for (int offset = 16; offset < op1Info.Length; offset++)
                {
                    byte mixed = (byte)(op1Info[offset] ^ 0xB5);
                    op1Info[offset] = (byte)((mixed << 2) | (mixed >> 6));
                }
            }
            if (_s4Mode && _s4EncryptReplies)
            {
                byte[] loginBody = s4Cipher!.Encrypt(Opcodes.LoginHello, op1Login.AsSpan(WireFrame.ServerHeaderSize).ToArray());
                op1Login = WireFrame.EncodeServer(Opcodes.LoginHello, loginBody, type: 1);
            }
            capture.Hello(op1Info, op1Login);
            await stream.WriteAsync(op1Info, ct);
            await stream.WriteAsync(op1Login, ct);
            Console.WriteLine($"[{tag}:{port}] {session.Id} TX op1 channel-info {op1Info.Length}B + op1 login-channel {op1Login.Length}B");

            var headerBuf = new byte[WireFrame.ClientHeaderSize];
            while (!ct.IsCancellationRequested)
            {
                await ReadExactAsync(stream, headerBuf, ct);
                if (!WireFrame.TryDecodeClientHeader(headerBuf, out ushort opcode, out uint totalLength))
                    break;
                if (totalLength < WireFrame.ClientHeaderSize || totalLength > 1 << 20)
                {
                    Console.WriteLine($"[{tag}:{port}] {session.Id} bad total {totalLength}; closing");
                    break;
                }
                int bodyLen = (int)totalLength - WireFrame.ClientHeaderSize;
                byte[] cipherBody = bodyLen > 0 ? new byte[bodyLen] : Array.Empty<byte>();
                if (bodyLen > 0)
                    await ReadExactAsync(stream, cipherBody, ct);
                byte[] body;
                IReadOnlyList<GameReply> replies;
                if (_s4Mode)
                {
                    // S4: decrypt by opcode (cipher chain). A missing
                    // algorithm on a block-aligned body ends the session
                    // with a clear log naming the gap; non-aligned bodies
                    // pass through as plaintext.
                    try
                    {
                        body = s4Cipher!.Decrypt(opcode, cipherBody);
                    }
                    catch (NotSupportedException ex)
                    {
                        Console.WriteLine($"[{tag}:{port}] {session.Id} S4 cipher gap on opcode {opcode}: {ex.Message}; closing");
                        break;
                    }
                    Console.WriteLine($"[{tag}:{port}] {session.Id} RX opcode={opcode} total={totalLength} body={body.Length} (cipher index {S4Cipher.AlgorithmIndex(opcode)})");
                    capture.Request(headerBuf, cipherBody, body);
                    if (opcode is 1430 or 1436)
                    {
                        ushort sequence = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(headerBuf.AsSpan(11));
                        uint checksum = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(headerBuf.AsSpan(7));
                        if (SessionCapture.Checksum(sequence, body) != checksum)
                            throw new InvalidDataException("Adventure naming request failed plaintext CRC verification.");
                    }
                    replies = s4Router!.Handle(opcode, body);
                }
                else
                {
                    body = router!.Cipher.Decrypt(cipherBody);
                    Console.WriteLine($"[{tag}:{port}] {session.Id} RX opcode={opcode} total={totalLength} body={body.Length}");
                    replies = router.Handle(opcode, body);
                }
                foreach (GameReply reply in replies)
                {
                    // S2C replies go through EncryptS4ReplyBody: plaintext
                    // by default, encrypted when S4EncryptReplies is on
                    // (with plaintext fallback on a missing algorithm).
                    byte[] replyBody = EncryptS4ReplyBody(reply.Opcode, reply.Body);
                    byte[] frame = WireFrame.EncodeServer(reply.Opcode, replyBody, reply.Type);
                    await writeGate.WaitAsync(ct);
                    try { await stream.WriteAsync(frame, ct); }
                    finally { writeGate.Release(); }
                    Console.WriteLine($"[{tag}:{port}] {session.Id} TX opcode={reply.Opcode} type={reply.Type} total={frame.Length}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException)
        {
            Console.WriteLine($"[{tag}:{port}] {session.Id} disconnect ({ex.GetType().Name}: {ex.Message})");
        }
        finally
        {
            // Leave the room and push the updated roster to whoever remains,
            // so a disconnect also clears the character from their screen.
            TownRoom? room = session.CurrentRoom;
            if (room != null)
            {
                room.Leave(session);
                var remaining = room.Members.Select(m => (m.X, m.Y)).ToList();
                byte[] roster = TownEntryPackets.TownRoster(room.TownId, remaining);
                foreach (GameSession other in room.Members)
                {
                    if (other.SendAsync != null)
                        _ = other.SendAsync(new GameReply(Opcodes.Roster, 0, roster));
                }
            }
            // S4 only: a disconnect also drops the session from its
            // party (leader promotion included); the remaining members
            // get noti 9 with the updated list.
            if (_s4Mode)
            {
                GameSession[]? partyRemaining = _parties.Leave(session);
                if (partyRemaining != null && partyRemaining.Length > 0)
                {
                    byte[] info = PartyPackets.PartyInfo(partyRemaining);
                    foreach (GameSession other in partyRemaining)
                    {
                        if (other.SendAsync != null)
                            _ = other.SendAsync(new GameReply(S4Opcodes.PartyInfo, 0, info));
                    }
                }
            }
            client.Close();
        }
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read, buffer.Length - read), ct);
            if (n == 0)
                throw new IOException("connection closed");
            read += n;
        }
    }
}




