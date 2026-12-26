using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

// Native Handle 0x973700 and replay 0x9ae7c0: retain early wave deaths,
// then dispatch the original C39 after predecessor waves have completed.
internal static class Cn110LegacyHellDeaths
{
    private sealed class Pending
    {
        public readonly Dictionary<ushort, byte[]> Frames = new();
        public bool Replaying;
    }

    private static readonly ConditionalWeakTable<QuestAdventureState, Pending> States = new();

    public static void Defer(QuestAdventureState run, byte[] actor, ReadOnlyMemory<byte> frame)
    {
        var hell = run.LegacyHell;
        if (hell == null || run.Settled || run.CurrentRoom.Map.MapId != hell.Route.Map ||
            actor.Length < 16 || actor[15] != 1) return;
        ushort entity = BinaryPrimitives.ReadUInt16LittleEndian(actor.AsSpan(6));
        if (run.Dead.Contains(entity)) return;
        // Called only after the current-room actor and C39 envelope were checked.
        // First packet wins; duplicates cannot replace an already queued report.
        var pending = States.GetOrCreateValue(run);
        if (!pending.Frames.ContainsKey(entity)) pending.Frames.Add(entity, frame.ToArray());
    }

    public static async Task ReplayAsync(GameConnectionState c, QuestAdventureState run,
        Func<ReadOnlyMemory<byte>, Task<bool>> dispatch, CancellationToken ct)
    {
        var hell = run.LegacyHell;
        if (hell == null || !Current() || !States.TryGetValue(run, out var pending) ||
            pending.Replaying || pending.Frames.Count == 0) return;

        // Nested C39 handling reaches this method again. Keep one ordered drain,
        // so a later wave never runs before the earlier death has committed.
        pending.Replaying = true;
        try
        {
            var actors = run.CurrentRoom.Map.Records
                .Where(row => row.Length >= 16 && row[15] == 1)
                .OrderBy(row => BinaryPrimitives.ReadUInt16LittleEndian(row)).ToArray();
            foreach (var actor in actors)
            {
                ct.ThrowIfCancellationRequested();
                if (!Current()) break;
                ushort entity = BinaryPrimitives.ReadUInt16LittleEndian(actor.AsSpan(6));
                if (!pending.Frames.TryGetValue(entity, out var frame)) continue;
                if (run.Dead.Contains(entity))
                {
                    pending.Frames.Remove(entity);
                    continue;
                }
                if (!hell.AllowsDeath(run, actor)) continue;
                // Retain the packet if dispatch refuses it or throws before death
                // commits. Existing death/drop accounting remains authoritative.
                await dispatch(frame);
                if (run.Dead.Contains(entity)) pending.Frames.Remove(entity);
            }
        }
        finally
        {
            pending.Replaying = false;
        }

        bool Current() => ReferenceEquals(c.QuestAdventure, run) &&
            ReferenceEquals(run.LegacyHell, hell) && run.Loaded && !run.Settled &&
            run.CurrentRoom.Map.MapId == hell.Route.Map;
    }
}
