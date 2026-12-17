using System;
namespace FreshRoot;
public sealed partial class GameServer
{
    // Whitelist numeric gameplay actions only. Exclude authentication, chat, names and player text.
    private void TracePlayerInteraction(GameSession session, ushort opcode, byte[] body)
    {
        if (session.Selected == null || opcode is not (2 or 10 or 11 or 12 or 13 or 14 or 15 or 16 or 113 or 116 or 1422 or 80 or 204 or 205 or 208 or 168 or 169 or 170 or 235 or 236 or 238 or 239 or 240 or 241 or 242 or 272 or 416 or 600 or 601 or 602 or 612)) return;
        session.InteractionTraceCounts.TryGetValue(opcode, out int count);
        if (count >= 16) return;
        session.InteractionTraceCounts[opcode] = count + 1;
        string payload = body.Length <= 64 ? Convert.ToHexString(body) : "oversize-omitted";
        _log.Write($"DIAG player-interaction op={opcode} char={session.Selected.Id} port={session.GamePort} phase={session.Phase} town={session.Town}/{session.Area} xy={session.X},{session.Y} length={body.Length} payload={payload}");
    }
}
