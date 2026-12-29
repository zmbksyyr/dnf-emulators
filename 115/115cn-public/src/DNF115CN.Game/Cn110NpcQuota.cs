#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn110NpcQuota
{
    // Queries include a success byte. N1569 starts at the first group.
    public static byte[] Response(IReadOnlyList<NpcQuotaCount> rows, bool query)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        if (query) writer.Write((byte)1);
        for (int group = 0; group < 3; group++)
        {
            var section = rows.Where(r => r.Group == group).ToArray();
            writer.Write(section.Length);
            foreach (var row in section)
            {
                writer.Write(row.Item);
                writer.Write(row.Count);
                writer.Write(row.Carry);
            }
            writer.Write(0u);
        }
        return bytes.ToArray();
    }

    public static Task SendAsync(GameConnectionState c, LogicalSession.IdentityStamp stamp, SqliteCashShopStore cash,
        string? day, string? week, bool query, CancellationToken ct, IReadOnlyDictionary<uint,CashPurchaseLimit>? carry = null,
        IReadOnlyList<NpcQuotaCount>? extra = null)
    {
        if (stamp.Account is not long account || stamp.Character is not long character ||
            !c.Session.Owns(stamp) || c.Cn115KeyMaterial is not { Length: 334 } keys)
            return Task.CompletedTask;
        IReadOnlyList<NpcQuotaCount> rows = cash.NpcQuotaCounts(account, character, day, week, carry);
        if (extra is { Count: > 0 }) rows = rows.Concat(extra).ToArray();
        byte[] body = Response(rows, query);
        ushort op = query ? (ushort)707 : (ushort)1569;
        var frame = GamePacketCn115.Seal(query ? (byte)1 : (byte)0, op,
            Cn115PacketCipher.Transform(keys, op, SkillLearningCn115.Pad(body, 8), true));
        return c.Session.Owns(stamp) ? c.Sink.SendAsync(frame, "CN115 NPC purchase counts", ct) : Task.CompletedTask;
    }
}
