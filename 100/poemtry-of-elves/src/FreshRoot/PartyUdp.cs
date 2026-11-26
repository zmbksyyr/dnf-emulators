using System.Buffers.Binary;

namespace FreshRoot;

// Party UDP endpoint signalling (NOT a UDP packet relay).
//
// Evidence (Serve100 decompile + S100 logs only; no guessing, no old-server
// theory):
// - The server holds NO UDP socket at all: full-tree grep for
//   UdpClient|SocketType.Dgram|SendTo|ReceiveFrom in ~/workspace/serve100-ref-pc/
//   finds no real UDP socket. The server is a TCP-only signalling server:
//   it receives each session's reported UDP endpoint (C2S op2) and
//   distributes teammates' endpoints over TCP (S2C noti 11 + noti 26).
//   Real UDP traffic, if any, flows client<->client (P2P hole punching)
//   and never passes through the server.
// - C2S op2 SET_UDP_IP_PORT (CmdPacketType.cs:7), 31B body, parsed by
//   UdpEndpointRequest.cs:11-16; record ReportedUdpEndpoint.cs:3.
//   Live sample: s100_index.json line 5592 (request=56, 31B hex
//   05645A542A645A542A0006000200000C000000653839633235646239393938).
//   Server ACK is 1 byte {1} (ClientReportHandler.cs:89-91).
// - S2C noti 11 USER_UDP_IP_PORT (NotiPacketType.cs:16), built by
//   PartyPeerPackets.cs:20-37 (Endpoints): U8 count + 22B per peer.
//   Only peers with PortWord > 0 are listed (PartyProtocolHandler.cs:596-601).
// - S2C noti 26 UDP_HOST (NotiPacketType.cs:31), built by
//   PartyPeerPackets.cs:11-17 (Host): 1 byte slot, must be <= 3.
// - RefreshEndpoints (PartyProtocolHandler.cs:609-642) + PublishHost
//   (:670-693): on each report, every party member gets the peer list
//   (battle-aware: same battle, or both out of any run) and the host slot
//   (leader slot; in battle the lowest slot among participants), each
//   only when it changed (ProjectedUdpHost dedup).
// - Stamina in the peer record is the character's StaminaPercent
//   (PartyProtocolHandler.cs:601), which the decompile reads from a
//   "stamina" field defaulting to 100 (Character.cs:105-115). FreshRoot
//   characters carry no stamina field, so the decompile default 100 is
//   used here.
// - POLICY (deliberate, not copied): the decompile refuses remote parties
//   (PartyNetworkPolicy.cs:27 Require throws PARTY_LOCAL_CONNECTIONS_ONLY
//   when any member's TCP address is not loopback; AllowRemoteParties is
//   never set, default false). FreshRoot does NOT enforce that: the user's
//   goal is LAN/cloud multiplayer, so remote party members are allowed.
//   No loopback check is performed anywhere in this file.
public static class PartyUdp
{
    // Decompile default for a character with no "stamina" field.
    public const byte DefaultStamina = 100;

    public sealed record UdpEndpoint(
        byte NetworkType,
        uint Address0,
        uint Address1,
        ushort PortWord,
        uint NativeSize);

    // Parse a C2S op2 SET_UDP_IP_PORT report body (31B in the live log).
    // Layout (UdpEndpointRequest.cs:11-16): [0] NetworkType u8,
    // [1..4] Address0 u32 LE, [5..8] Address1 u32 LE, [9..10] PortWord
    // u16 LE, [11..14] NativeSize u32 LE, [15..18] int32 LE == len-19,
    // [19..] token bytes (length-checked only, content not parsed).
    // Returns null when the body is not a well-formed report.
    public static UdpEndpoint? ParseReport(byte[] body)
    {
        if (body.Length < 19) return null;
        if (BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(15)) != body.Length - 19) return null;
        return new UdpEndpoint(
            body[0],
            BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1)),
            BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5)),
            BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(9)),
            BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(11)));
    }

    // S2C noti 11 USER_UDP_IP_PORT body (PartyPeerPackets.cs:20-37):
    // U8 count (1..4) + per peer 22B: U16 CharId, U32 Address0,
    // U32 Address1, U16 PortWord, U32 NetworkIdentity, U8 NetworkType,
    // U32 NativeSize, U8 Stamina. NetworkIdentity must be != 0.
    public static byte[] BuildPeers11(IReadOnlyList<(ushort CharId, UdpEndpoint Ep, uint NetworkIdentity, byte Stamina)> peers)
    {
        var b = new List<byte> { (byte)peers.Count };
        foreach (var (charId, ep, netId, stamina) in peers)
        {
            if (netId == 0) throw new InvalidDataException("PARTY_PEER_NETWORK_IDENTITY");
            Wire.PutU16(b, charId);
            Wire.PutU32(b, ep.Address0);
            Wire.PutU32(b, ep.Address1);
            Wire.PutU16(b, ep.PortWord);
            Wire.PutU32(b, netId);
            b.Add(ep.NetworkType);
            Wire.PutU32(b, ep.NativeSize);
            b.Add(stamina);
        }
        return b.ToArray();
    }

    // S2C noti 26 UDP_HOST body (PartyPeerPackets.cs:11-17): 1 byte slot.
    public static byte[] BuildHost26(byte slot)
    {
        if (slot > 3) throw new InvalidDataException("PARTY_HOST_SLOT");
        return new byte[] { slot };
    }
}
