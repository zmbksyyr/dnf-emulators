#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Skills
{
    // [SERVER_POLICY] Select a branch once. Never implement a paid respec or change the base job here.
    internal CharacterRecord ChooseFirstBranch(long account, long id, byte branch)
    {
        return store.ChangeProgression(account, id, Initialize, (current, pages) =>
        {
            var job = catalog.For(current.Job);
            if (!current.TutorialCompleted || current.IsOdyssey || current.Level < 15 || current.Awakening != 0
                || current.Growth != 0 || branch is < 1 or > 5 || branch > job.MaxGrowth || !job.Growths.Contains((int)branch))
                throw new InvalidDataException("First profession requirements not met");
            var promoted = current with { Growth = branch };
            return (branch, current.Awakening, Reconcile(promoted, pages));
        }).Character;
    }

    // [SERVER_POLICY] Spend only unallocated SP. The selector is a priority, not a skill ID or an SP budget.
    // Keep levels, existing shortcuts and customizations. Iteration is bounded by the total of the level caps.
    internal CharacterRecord AutoAllocate(long account, long id, byte page, uint priority)
    {
        if (page > 1 || priority > 1) throw new InvalidDataException("Unknown auto allocation preset");
        return store.ChangeCharacter(account, id, Initialize, (role, saved) =>
        {
            if (!role.TutorialCompleted || role.IsOdyssey) throw new InvalidDataException("Town progression required");
            var pages = Reconcile(role, saved);
            var source = pages[page];
            var rows = source.Skills.ToList();
            var positions = rows.Select((s, i) => (s.Id, i)).ToDictionary(x => x.Id, x => x.i);
            int budget = RemainingSp(role, source), bonus = Bonus(role);
            var candidates = catalog.For(role.Job).Skills
                .Where(s => !s.Expert && s.FixedLevel == null && s.Cost.Length != 0 && s.Prerequisites.Length % 2 == 0)
                .Select(s => (Rule: s, Cap: Math.Min(255, s.Limit(role.Growth, role.Awakening, role.Level, bonus))))
                .Where(x => x.Cap > 0).OrderByDescending(x => x.Rule.Passive == (priority == 1))
                .ThenByDescending(x => x.Rule.RequiredLevel).ThenBy(x => x.Rule.Id).ToArray();
            bool Eligible(int[] required)
            {
                for (int i = 0; i < required.Length; i += 2)
                    if (required[i] is <= 0 or > ushort.MaxValue || !positions.TryGetValue((ushort)required[i], out int at)
                        || rows[at].Level < required[i + 1]) return false;
                return true;
            }
            bool changed;
            do
            {
                changed = false;
                foreach (var (skill, cap) in candidates)
                {
                    bool known = positions.TryGetValue(skill.Id, out int index);
                    int level = known ? rows[index].Level : 0;
                    if (level >= cap || !Eligible(skill.Prerequisites)) continue;
                    int cost = skill.CostAt(level + 1);
                    if (cost < 0 || cost > budget) continue;
                    if (known) rows[index] = rows[index] with { Level = checked((byte)(level + 1)) };
                    else
                    {
                        if (rows.Count(s => s.Slot is >= 14 and < 198) >= 184) continue;
                        positions.Add(skill.Id, rows.Count);
                        rows.Add(new LearnedSkillRecord(Allocate(rows, quick: false), skill.Id, 1));
                    }
                    budget -= cost;
                    changed = true;
                }
            } while (changed);
            var result = source with { Skills = rows.OrderBy(s => s.Slot).ToArray() };
            if (RemainingSp(role, result) != budget) throw new InvalidDataException("Inconsistent SP allocation");
            pages[page] = result with { Combos = ReconcileCombos(result) };
            return (role.Awakening, pages);
        }).Character;
    }
}

/// <summary>Town-only class information, first profession, awakening and skill recommendations.</summary>
public sealed class Cn115ClassProgressionHandler(ushort op, ICharacterStore characters, Cn115Skills skills,
    Cn115Inventory inventory, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode { get; } = op is 332 or 777 or 1881 or 778 ? op : throw new ArgumentOutOfRangeException(nameof(op));

    private bool ValidFrame(ReadOnlySpan<byte> frame) => OpCode switch
    {
        332 => ClassChangeInfo332Cn115.IsValidRequestFrame(frame),
        777 => ClassChange777Cn115.IsValidRequestFrame(frame),
        1881 => RawTransfer1881Cn115.IsValidRequestFrame(frame),
        778 => AutoSkill778Cn115.IsValidRequestFrame(frame),
        _ => false
    };

    private (CharacterRecord Role, byte[] Reply) Apply(CharacterRecord role, ReadOnlySpan<byte> body)
    {
        // [SERVER_POLICY] Opaque hints never select an account, job or skill budget. Both entry variants
        // have the same eligibility rules. Stage selection reuses the existing sequential awakening service.
        switch (OpCode)
        {
            case 332 when ClassChangeInfo332Cn115.IsValidRequest(body):
                _ = skills.Catalog.For(role.Job);
                return (role, [1]);
            case 777 when ClassChange777Cn115.TryRead(body, out var branch) && branch != null:
                var next = skills.ChooseFirstBranch(role.AccountId, role.Id, branch.RawByte1);
                return (next, [1, 0, 0, 0, 0, next.Growth]);
            case 1881 when RawTransfer1881Cn115.TryRead(body, out var transfer) && transfer != null:
                var advanced = skills.Awaken(role.AccountId, role.Id, transfer.Raw1, requireGraduation: true);
                return (advanced, [1]);
            case 778 when AutoSkill778Cn115.TryRead(body, out var preset) && preset != null:
                var learned = skills.AutoAllocate(role.AccountId, role.Id, preset.Flag9, preset.Dword10);
                byte[] response = [1, 0, 0, 0, 0];
                BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(1), preset.Dword10);
                return (learned, response);
            default: throw new InvalidDataException("Unsupported progression selection");
        }
    }

    public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (c.Session.State != SessionState.CharacterSelected || c.Cn115KeyMaterial is not { Length: 334 } keys
            || c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long id
            || characters.Find(account, id) is not { } role) return;
        bool refresh = false;
        byte[] reply;
        try
        {
            if (!ValidFrame(frame.Span) || !role.TutorialCompleted || role.IsOdyssey || !c.QuestTownId.HasValue
                || c.QuestAdventure != null || c.QuestDungeonMenu || (c.SceneEntrySent && !c.TutorialReturnSent))
                throw new InvalidDataException("Invalid request or town state");
            byte[] body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], encrypt: false);
            ct.ThrowIfCancellationRequested();
            (role, reply) = Apply(role, body);
            refresh = OpCode != 332;
            log.Write(ProtocolLogLevel.Info, "CLASS", $"[SERVER_POLICY] op={OpCode} role={id} growth={role.Growth} awakening={role.Awakening}", c.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "CLASS", $"op={OpCode} rejected: {ex.GetType().Name}", c.ConnectionId);
            reply = [0, 0, 0];
        }
        await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, reply, encrypt: true)), "CN115 class progression", ct);
        if (!refresh || c.Session.SelectedCharacterId != id) return;
        byte[][] stats = inventory.BuildRefresh(c, role);
        await c.Sink.SendAsync(stats[0], "CN115 progression identity", ct);
        await skills.SendAsync(c, role, "CN115 progression skill pages", ct);
        for (int i = 1; i < stats.Length; i++)
            await c.Sink.SendAsync(stats[i], "CN115 progression stats", ct);
    }
}
