using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Channels;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Channel;

namespace DNF115CN.Game.Protocol;

public static class Cn110RaidWave3
{
    // Both roster projection and town projection use the same PVF character entry word.
    public static void ProjectUnlocks(IEnumerable<PvfSpecialChannelCatalog.Entry> rules,
        IReadOnlyList<uint> completed, Span<byte> word)
    {
        uint mask = BinaryPrimitives.ReadUInt32LittleEndian(word);
        foreach (var group in rules.Where(r => r.UnlockQuest.HasValue && r.EnterQuestBitPosition.HasValue)
                     .GroupBy(r => r.EnterQuestBitPosition!.Value))
        {
            if (group.Key is < 0 or > 31) throw new InvalidDataException("Invalid special channel character-entry bit");
            uint bit = 1u << group.Key;
            mask = group.Any(r => completed.Contains(checked((uint)r.UnlockQuest!.Value))) ? mask | bit : mask & ~bit;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(word, mask);
    }

    public static ModernRaidRun.PartyState Retreat(ModernRaidRun.PartyState party, int[] schedule, DateTimeOffset now)
    {
        if (schedule.Length == 0) return party;
        int count = Math.Min(checked(party.RetreatCount + 1), schedule.Length);
        int seconds = schedule[count - 1];
        if (seconds < 0) throw new InvalidDataException("Invalid Artificial God retreat penalty");
        return party with { RetreatCount = count, RecoveryUntil = now.AddSeconds(seconds) };
    }

    public static byte[] RetreatNotice(int seconds) => Notice($"撤退后还需等待{seconds}秒才能再次入场。");

    public static byte[] Notice(string message)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        byte[] text = System.Text.Encoding.GetEncoding(936).GetBytes(message);
        byte[] body = new byte[5 + text.Length];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1), text.Length);
        text.CopyTo(body, 5);
        return body;
    }

    public static Func<byte, byte, byte, byte, bool> RecruitmentScope(ChannelCatalog directory)
    {
        var script = new ChannelScriptCatalog(ChannelScriptText.Decode(directory.ScriptPlaintext));
        var endpoints = directory.Servers.SelectMany(s => s.Channels.Select(c => (s.ServerId, Channel: c)))
            .Where(row => row.Channel.Port > 0 && row.Channel.MaxUsers > 0)
            .ToDictionary(row => (row.ServerId, row.Channel.ChannelNo), row => row.Channel);
        return (leftServer, leftChannel, rightServer, rightChannel) =>
        {
            if (leftServer == rightServer && leftChannel == rightChannel) return true;
            if (!script.SameServer(leftServer, rightServer))
            {
                if (leftChannel != rightChannel ||
                    !endpoints.TryGetValue((leftServer, leftChannel), out var first) ||
                    !endpoints.TryGetValue((rightServer, rightChannel), out var second) ||
                    first.Port != second.Port || !string.Equals(first.Host, second.Host, StringComparison.OrdinalIgnoreCase)) return false;
            }
            var left = script.Find(leftServer, leftChannel);
            var right = script.Find(rightServer, rightChannel);
            return left != null && right != null && left.Type == right.Type &&
                string.Equals(left.Dungeon, right.Dungeon, StringComparison.OrdinalIgnoreCase) &&
                (left.Dungeon.Contains("raid", StringComparison.OrdinalIgnoreCase) ||
                left.Dungeon.Contains("fiendwar", StringComparison.OrdinalIgnoreCase));
        };
    }
}
