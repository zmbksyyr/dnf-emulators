using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110ExpertMachineCatalog
{
    public sealed record RepairRule(uint FullCost, uint Endurance);
    public sealed record Quote(Cn110ExpertJobChange Change, uint Cost);
    private readonly Cn110ExpertJobCatalog jobs;
    private readonly RepairRule[] repairs;
    private readonly uint[] upgrades;

    public Cn110ExpertMachineCatalog(PvfDocuments documents, Cn110ExpertJobCatalog jobs)
    {
        this.jobs = jobs;
        var sections = PvfTokens.Sections(documents.Source.Read("character/expertjob/disjointer.exj"));
        int[] repair = sections.Where(s => s.Name == "endurance repair cost").SelectMany(s => s.Integers).ToArray();
        if (repair.Length == 0 || repair.Length % 2 != 0 || repair.Any(n => n <= 0))
            throw new InvalidDataException("Invalid disassembler repair table");
        repairs = repair.Chunk(2).Select(r => new RepairRule((uint)r[0], (uint)r[1])).ToArray();
        int[] upgrade = sections.Where(s => s.Name == "upgrade cost").SelectMany(s => s.Integers).ToArray();
        if (upgrade.Length != repair.Length || upgrade.Chunk(2).Where((r, i) =>
            r[0] != i + 1 || r[1] < 0 || (i > 0 && r[1] == 0)).Any())
            throw new InvalidDataException("Invalid disassembler upgrade table");
        upgrades = upgrade.Chunk(2).Select(r => (uint)r[1]).ToArray();
    }

    public Quote Repair(Cn110ExpertJobState before, byte characterLevel)
    {
        if (before.Job != 3 || before.MachineLevel == 0 || before.MachineLevel > repairs.Length)
            throw new InvalidDataException("No disassembler repair rule for the saved machine");
        var rule = repairs[checked((int)before.MachineLevel - 1)];
        if (before.Endurance >= rule.Endurance)
            throw new InvalidDataException("Machine needs no repair or has invalid endurance");
        // Native 1303590 subtracts the FLOOR of the remaining fraction from the full price.
        uint cost = checked(rule.FullCost - (uint)((ulong)before.Endurance * rule.FullCost / rule.Endurance));
        return new(new(before, before with { Endurance = rule.Endurance }, characterLevel), cost);
    }

    public Quote Upgrade(Cn110ExpertJobState before, byte characterLevel)
    {
        if (before.Job != 3 || before.MachineLevel == 0 || before.MachineLevel >= upgrades.Length)
            throw new InvalidDataException("No next disassembler grade");
        int index = checked((int)before.MachineLevel);
        if (before.Endurance != repairs[index - 1].Endurance || before.MachineLevel >= jobs.Level(before, characterLevel))
            throw new InvalidDataException("Machine must be repaired and below the available professional level");
        return new(new(before, before with { MachineLevel = before.MachineLevel + 1, Endurance = repairs[index].Endurance },
            characterLevel), upgrades[index]);
    }
}

// C236/C240 share persistence, ownership guards and N205 restoration.
public sealed class Cn110ExpertMachineHandler(ushort opcode, ICharacterStore characters,
    SqliteInventoryStore items, Cn115Inventory inventory, Cn110ExpertJobs jobs,
    Cn110ExpertMachineCatalog catalog, IProtocolLog log) : IGameMessageHandler
{
    private readonly string epoch = Guid.NewGuid().ToString("N");
    public byte Category => 1;
    public ushort OpCode => opcode;
    // Future live-stall implementation supplies this guard. No open-stall entry exists in this baseline.
    public Func<GameConnectionState, bool>? MachineOpen { get; set; }

    public static byte[] Success(ushort opcode, uint gold, Cn110ExpertJobState after)
    {
        if (opcode is not (236 or 240)) throw new ArgumentOutOfRangeException(nameof(opcode));
        byte[] result = new byte[opcode == 236 ? 9 : 13];
        result[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(1), gold);
        if (opcode == 236) BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(5), after.Endurance);
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(5), after.MachineLevel);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(9), after.Endurance);
        }
        return result;
    }

    public static byte[] Failure(ushort code)
    {
        byte[] result = new byte[3];
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(1), code);
        return result;
    }

    public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = c.Session.ReadIdentity();
        if (opcode is not (236 or 240) || c.Session.State != SessionState.CharacterSelected ||
            c.Cn115KeyMaterial is not { Length: 334 } keys || frame.Length < 13 ||
            stamp.Account is not long account || stamp.Character is not long id || characters.Find(account, id) is not { } character) return;
        byte[] response;
        bool committed = false;
        ushort failureCode = 19;
        try
        {
            if (frame.Length != 13 || c.QuestTownId == null || c.QuestAdventure != null || c.QuestDungeonMenu ||
                (c.SceneEntrySent && !c.TutorialReturnSent) || MachineOpen?.Invoke(c) == true)
                throw new InvalidDataException("Expert machine maintenance requires an empty request and a closed machine in town");
            byte[] identity = new byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(identity, opcode);
            ushort sequenceR400 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
            string key = Cn110GeneralDurableWireReplayR400.ExpertMachine(account, id, opcode, sequenceR400, identity);
            var receipt = items.FindUse(account, id, key, identity);
            if (receipt == null)
            {
                var before = jobs.Read(character) ?? throw new InvalidDataException("Character has no expert job");
                var quote = opcode == 236 ? catalog.Repair(before, character.Level) : catalog.Upgrade(before, character.Level);
                uint gold = checked((uint)items.Gold(account, id));
                if (gold < quote.Cost)
                {
                    failureCode = 22;
                    throw new InvalidDataException("Insufficient machine maintenance gold");
                }
                if (!c.Session.Owns(stamp)) return;
                receipt = items.EnhanceOnce(account, id, key, identity, null, null, [], gold, quote.Cost, [],
                    Success(opcode, gold - quote.Cost, quote.Change.After), expertJob: quote.Change)
                    ?? throw new InvalidDataException("Wallet or machine changed before maintenance commit");
                log.Write(ProtocolLogLevel.Info, "EXPERT-MACHINE", $"C{opcode} grade={before.MachineLevel}->{quote.Change.After.MachineLevel} cost={quote.Cost} endurance={quote.Change.After.Endurance}", c.ConnectionId);
            }
            response = receipt.Response;
            committed = true;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "EXPERT-MACHINE", ex.Message, c.ConnectionId);
            response = Failure(failureCode);
        }
        if (!c.Session.Owns(stamp)) return;
        await c.Sink.SendAsync(GamePacketCn115.Seal(1, opcode,
            Cn115PacketCipher.Transform(keys, opcode, SkillLearningCn115.Pad(response, 8), true)), "CN115 expert machine maintenance", ct);
        if (!committed || !c.Session.Owns(stamp)) return;
        await inventory.SendBagsAsync(c, character, ct);
        if (c.Session.Owns(stamp)) await jobs.SendAsync(c, character, ct);
    }
}
