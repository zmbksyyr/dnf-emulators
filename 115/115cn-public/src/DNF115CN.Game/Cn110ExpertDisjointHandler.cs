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

// Native 14b3d80 explicitly selects C235 (0xeb) for expert-machine requests.
// Public stalls and other owners require a separate fee/ownership transaction.
public sealed class Cn110ExpertDisjointHandler(ICharacterStore characters, SqliteInventoryStore store,
    Cn115Inventory inventory, Cn115ShopInventory delivery, PvfContentStore equipment,
    Cn110ExpertJobs jobs, Cn110ExpertDisjoint rules, IProtocolLog log, uint sellPermille) : IGameMessageHandler
{
    private readonly string epoch = Guid.NewGuid().ToString("N");
    public byte Category => 1;
    public ushort OpCode => 235;
    public Cn115BoostUpTraining? Training { get; set; }
    public PvfWeiyangDisjointCatalog? Weiyang { get; set; }
    public Func<int, int>? Draw { get; set; }
    public sealed record Request(ushort Owner, byte Space, ushort[] Slots);

    public static Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length < 8 || body[3] == 0 || body.Length != ((body[3] * 2 + 11) / 8) * 8)
            throw new InvalidDataException("Invalid expert disjoint request length");
        ushort[] slots = new ushort[body[3]];
        for (int i = 0; i < slots.Length; i++) slots[i] = BinaryPrimitives.ReadUInt16LittleEndian(body[(4 + 2 * i)..]);
        if (slots.Distinct().Count() != slots.Length) throw new InvalidDataException("Repeated expert disjoint source");
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body), body[2], slots);
    }

    // Native 17133a0: success,count,slots,space,owner,rewards,gold,endurance; 8-byte padding.
    public static byte[] Success(Request request, IReadOnlyList<DisjointCn115.Reward> rewards, uint gold, uint endurance)
    {
        if (request.Slots.Length is < 1 or > 255 || rewards.Count > 255)
            throw new InvalidDataException("Expert disjoint response exceeds wire limits");
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
        writer.Write((byte)1); writer.Write(checked((byte)request.Slots.Length));
        foreach (ushort slot in request.Slots) writer.Write(slot);
        writer.Write(request.Space); writer.Write(request.Owner); writer.Write(checked((byte)rewards.Count));
        foreach (var row in rewards) { writer.Write(row.Slot); writer.Write(row.Item); writer.Write(row.Count); }
        writer.Write(gold); writer.Write(endurance);
        while (stream.Length % 8 != 0) writer.Write((byte)0);
        return stream.ToArray();
    }

    public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = c.Session.ReadIdentity();
        if (c.Session.State != SessionState.CharacterSelected || c.Cn115KeyMaterial is not { Length: 334 } keys ||
            frame.Length < 21 || stamp.Account is not long account || stamp.Character is not long id ||
            characters.Find(account, id) is not { } character) return;
        byte[] response; bool committed = false;
        try
        {
            if ((frame.Length - 13) % 8 != 0) throw new InvalidDataException("Invalid expert disjoint cipher length");
            byte[] body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], false);
            var request = Parse(body);
            byte[] identity = body[..(4 + request.Slots.Length * 2)];
            string key = Cn110ExpertWireReplayR132.Disjoint(account,id,BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]),identity);
            var receipt = store.FindUse(account, id, key, identity);
            if (receipt == null)
            {
                bool town = c.QuestTownId != null && c.QuestAdventure == null && !c.QuestDungeonMenu &&
                    (!c.SceneEntrySent || c.TutorialReturnSent);
                bool cleared = c.QuestAdventure is { Clear: true } or { Settled: true };
                if (request.Owner != (ushort)id || request.Space is not (0 or 47) || !town && !cleared ||
                    request.Slots.Any(s => s > short.MaxValue || request.Space == 0 && s < 9))
                    throw new InvalidDataException("Personal disjoint requires the owner's town or cleared dungeon and equipment bag");
                var before = jobs.Read(character) ?? throw new InvalidDataException("Character has no disassembler profession");
                if (before.Job != 3 || before.MachineLevel is 0 or > 127 || before.Endurance == 0)
                    throw new InvalidDataException("Personal disassembler is unavailable or needs repair");
                store.SharedMaterials(account);
                inventory.Armory.Initialize(character);
                var owned = inventory.MaterialItems(character);
                var sources = request.Slots.Select(slot => owned.SingleOrDefault(i => i.Address == new ItemAddress(request.Space, (short)slot))
                    ?? throw new InvalidDataException("Expert disjoint source missing")).ToArray();
                var rewards = new Dictionary<uint, uint>(); var additions = new Dictionary<uint, ArmoryAddition>();
                uint remaining = before.Endurance, experience = before.Experience;
                foreach (var source in sources)
                {
                    if (source.State.Length != 212 || source.State[10] != 0 || source.State[109] != 0 ||
                        Cn110InventorySortLocks.Locked(source.State) || (request.Space == 0 && source.State[13] != 0) ||
                        BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item ||
                        BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(124)) != 0 ||
                        source.Sockets.Length != 0 || source.Auxiliary.Length != 0 || source.Fusion is { Length: > 0 } ||
                        source.AvatarSuffix != 0 || !inventory.CanPlace(character, source, source.Address) ||
                        Cn115ItemExpiration.IsExpired(source.State, null, DateTimeOffset.UtcNow, inventory.ItemsNeverExpire))
                        throw new InvalidDataException("Expert source requires separate handling or is locked/expired");
                    var restrictions = Training?.Restrictions;
                    // Training journal-only equipment needs its explicit journal UI transaction.
                    if (restrictions?.JournalOnly(source) == true || restrictions?.Read(source)?.Properties.Contains("restrict disjoint") == true)
                        throw new InvalidDataException("Training equipment requires equipment-journal disjoint");
                    var definition = equipment.FindEquipment(source.Item) ?? throw new InvalidDataException("Source is not equipment");
                    Cn110ExpertDisjoint.RollResult roll;
                    if (request.Space == 47)
                    {
                        var odd = Cn110SpecialDungeonTransitions.OddDisjoint(inventory, Weiyang, source, definition);
                        var operation = rules.OperationCost(Draw);
                        roll = new([(odd.Item, odd.Count)], operation.Experience, operation.Endurance);
                    }
                    else
                    {
                        if (PvfEquipmentRules.Read(definition)?.Type == "[odd]")
                            throw new InvalidDataException("Odd sources require their dedicated bag route");
                        roll = rules.Roll(definition, source, before, sellPermille, registration: true, Draw);
                    }
                    if (remaining < roll.Endurance) throw new InvalidDataException("Disassembler endurance is insufficient");
                    remaining -= roll.Endurance; experience = checked(experience + roll.Experience);
                    foreach (var reward in roll.Rewards) rewards[reward.Item] = checked(rewards.GetValueOrDefault(reward.Item) + reward.Count);
                    uint maximum = request.Space == 0 ? inventory.Armory.Catalog.Maximum(definition) : 0;
                    if (maximum != 0) additions[source.Item] = new(source.Item,
                        checked((additions.GetValueOrDefault(source.Item)?.Quantity ?? 0) + 1), maximum);
                }
                foreach (var reward in rewards)
                {
                    var definition = delivery.Stackable(reward.Key) ?? throw new InvalidDataException("Non-stackable expert disjoint reward");
                    var rule = PvfStackableInventoryRules.Read(definition);
                    if (!delivery.UsesAccountCommonItems && (rule.AccountCommon || rule.AccountInventory)) throw new InvalidDataException("Expert reward needs account-common routing");
                }
                var removed = sources.Select(s => s.Instance).ToHashSet();
                var plan = delivery.PlanDisjoint(owned.Where(i => SqliteAccountCommonItemStore.IsAccountSpace(i.Address.Space) || !removed.Contains(i.Instance)).ToArray(),
                    rewards.Select(r => (r.Key, r.Value)).ToArray()) ?? throw new InvalidDataException("Expert disjoint rewards do not fit inventory");
                var projected = plan.NewItems.Select(i => new DisjointCn115.Reward(checked((ushort)i.Address.Slot), i.Item,
                    BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(6)))).Concat(plan.Updates.Select(u =>
                    new DisjointCn115.Reward(checked((ushort)u.Before.Address.Slot), u.Before.Item,
                        checked(BinaryPrimitives.ReadUInt32LittleEndian(u.After.AsSpan(6)) - BinaryPrimitives.ReadUInt32LittleEndian(u.Before.State.AsSpan(6)))))).ToArray();
                uint gold = checked((uint)store.Gold(account, id));
                var change = new Cn110ExpertJobChange(before, before with { Experience = experience, Endurance = remaining }, character.Level);
                if (!c.Session.Owns(stamp)) return;
                receipt = store.DisjointOnce(account, id, key, identity, sources, plan.NewItems, plan.Updates, gold,
                    Success(request, projected, gold, remaining), armory: additions.Values.ToArray(),
                    collection: inventory.OptionCollection?.Collect(character, sources), requireUnreferencedSources: true, expertChange: change)
                    ?? throw new InvalidDataException("Expert sources or machine changed before commit");
                log.Write(ProtocolLogLevel.Info, "EXPERT-DISJOINT", $"C235 self sources={sources.Length} endurance={remaining}", c.ConnectionId);
            }
            response = receipt.Response; committed = true;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "EXPERT-DISJOINT", ex.Message, c.ConnectionId);
            response = DisjointCn115.Failure();
        }
        if (!c.Session.Owns(stamp)) return;
        await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, true)), "CN115 personal disjoint result", ct);
        if (!committed || !c.Session.Owns(stamp)) return;
        await inventory.SendBagsAsync(c, character, ct);
        if (!c.Session.Owns(stamp)) return;
        await inventory.Armory.SendAsync(c, character, ct);
        if (!c.Session.Owns(stamp)) return;
        await jobs.SendAsync(c, character, ct);
        if (c.Session.Owns(stamp) && inventory.OptionCollection != null) await inventory.OptionCollection.SendAsync(c, character, ct);
    }
}
