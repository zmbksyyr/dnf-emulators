// One server reply: opcode + frame type + body. A single client packet
// can produce several replies (town entry sends subtype-0, subtype-1,
// op1367, op23, op24 in one go), so the router returns a list of these.

namespace DnfServer.Protocol;

public sealed record GameReply(ushort Opcode, byte Type, byte[] Body);
