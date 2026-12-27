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

public sealed class Cn110ManaExtractionHandler(ICharacterStore characters, SqliteInventoryStore store,
    Cn115Inventory inventory, Cn115ShopInventory delivery, PvfContentStore content,
    Cn110ExpertJobs jobs, Cn110ManaExtraction extraction, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
    private readonly string epoch = Guid.NewGuid().ToString("N");
    public byte Category => 1;
    public ushort OpCode => 408;
    public Cn115BoostUpTraining? Training { get; set; }
    public Func<int, int>? Draw { get; set; }

    public sealed record Request(byte Count, ushort Tool, byte Space, ushort Source);
    public static Request Parse(ReadOnlySpan<byte> body) => body.Length == 16
        ? new(body[0], BinaryPrimitives.ReadUInt16LittleEndian(body[1..]), body[3], BinaryPrimitives.ReadUInt16LittleEndian(body[4..]))
        : throw new InvalidDataException("Invalid extraction request size");

    public static byte[] Success(Request request, IReadOnlyList<DisjointCn115.Reward> rewards)
    {
        if (rewards.Count is < 1 or > 255 || rewards.Any(r => r.Item == 0 || r.Count == 0))
            throw new InvalidDataException("Invalid extraction reward list");
        byte[] result = new byte[((5 + rewards.Count * 10 + 15) / 16) * 16];
        result[0] = 1; result[1] = request.Space;
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2), request.Source);
        result[4] = checked((byte)rewards.Count);
        for (int i = 0; i < rewards.Count; i++)
        {
            var row = rewards[i]; int offset = 5 + i * 10;
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset), row.Slot);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 2), row.Item);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 6), row.Count);
        }
        return result;
    }

    public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = c.Session.ReadIdentity();
        if (c.Session.State != SessionState.CharacterSelected || c.Cn115KeyMaterial is not { Length: 334 } keys ||
            frame.Length < 13 || stamp.Account is not long account || stamp.Character is not long id ||
            characters.Find(account, id) is not { } character) return;
        byte[] response;
        bool committed = false;
        try
        {
            if (frame.Length != 29) throw new InvalidDataException("Invalid encrypted extraction request size");
            byte[] body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], false);
            var request = Parse(body);
            // Native receipt identity is the six meaningful bytes, excluding encryption padding.
            byte[] identity = body[..6];
            ushort sequenceR322 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
            string key = Cn110ArmoryWireReplayR322.ExpertExtract(account, id, sequenceR322, identity);
            var receipt = store.FindUse(account, id, key, identity);
            if (receipt == null)
            {
                if (request.Count != 1 || request.Space != 0 || request.Source is < 9 or > 32767 || request.Tool > 32767 ||
                    request.Source == request.Tool || c.QuestTownId == null || c.QuestAdventure != null || c.QuestDungeonMenu ||
                    c.SceneEntrySent && !c.TutorialReturnSent) throw new InvalidDataException("Extraction requires unequipped equipment in town");
                var before = jobs.Read(character) ?? throw new InvalidDataException("Character has no enchanter profession");
                var owned = inventory.MaterialItems(character);
                InventoryItemRecord Item(ushort slot) => owned.SingleOrDefault(i => i.Address == new ItemAddress(0, (short)slot))
                    ?? throw new InvalidDataException("Missing extraction source or tool");
                var source = Item(request.Source); var tool = Item(request.Tool);
                if (!Complete(source) || !Complete(tool) || !inventory.CanPlace(character, source, source.Address) ||
                    source.State[109] != 0 || source.State[13] != 0 || Cn110InventorySortLocks.Locked(source.State) || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(124)) != 0 ||
                    source.State[10] >> 5 != 0 || BinaryPrimitives.ReadUInt32LittleEndian(tool.State.AsSpan(6)) != 1)
                    throw new InvalidDataException("Invalid extraction item snapshot");
                var toolDefinition = delivery.Stackable(tool.Item) ?? throw new InvalidDataException("Missing extractor definition");
                var toolRule = PvfStackableInventoryRules.Read(toolDefinition);
                if (!Cn115StackableSlots.CanPlace(toolRule, tool.Address.Slot, options) || Cn115StackableSlots.Space(toolRule) != 0 ||
                    toolRule.AccountCommon || toolRule.AccountInventory ||
                    Cn115ItemExpiration.IsExpired(tool.State, toolRule.ExpirationLocal, DateTimeOffset.UtcNow, inventory.ItemsNeverExpire) ||
                    Cn115ItemExpiration.IsExpired(source.State, null, DateTimeOffset.UtcNow, inventory.ItemsNeverExpire))
                    throw new InvalidDataException("Expired or misplaced extraction source/tool");
                var restrictions = Training?.Restrictions;
                if (restrictions != null && (restrictions.JournalOnly(source) || restrictions.Read(source)?.Properties.Contains("restrict disjoint") == true))
                    throw new InvalidDataException("Training equipment requires equipment-journal disjoint");
                var equipment = content.FindEquipment(source.Item) ?? throw new InvalidDataException("Source is not equipment");
                var quote = extraction.Roll(equipment, source, toolDefinition, before, character.Level, options.NpcSellPermille, Draw);
                foreach (var reward in quote.Rewards)
                {
                    var definition = delivery.Stackable(reward.Item) ?? throw new InvalidDataException("Non-stackable extraction reward");
                    var rule = PvfStackableInventoryRules.Read(definition);
                    if (!delivery.UsesAccountCommonItems && (rule.AccountCommon || rule.AccountInventory)) throw new InvalidDataException("Extraction does not grant account-common rewards");
                }
                var plan = delivery.PlanDisjoint(owned.Where(i => SqliteAccountCommonItemStore.IsAccountSpace(i.Address.Space) || i.Instance != source.Instance).ToArray(), quote.Rewards)
                    ?? throw new InvalidDataException("Extraction rewards do not fit inventory");
                if (plan.Updates.Any(u => u.Before.Instance == tool.Instance) || plan.NewItems.Any(i => i.Address == tool.Address))
                    throw new InvalidDataException("Extraction rewards must not alter the retained tool");
                var rewards = plan.NewItems.Select(i => new DisjointCn115.Reward(checked((ushort)i.Address.Slot), i.Item,
                    BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(6)))).Concat(plan.Updates.Select(u =>
                    new DisjointCn115.Reward(checked((ushort)u.Before.Address.Slot), u.Before.Item,
                        checked(BinaryPrimitives.ReadUInt32LittleEndian(u.After.AsSpan(6)) - BinaryPrimitives.ReadUInt32LittleEndian(u.Before.State.AsSpan(6)))))).ToArray();
                if (!c.Session.Owns(stamp)) return;
                receipt = store.DisjointOnce(account, id, key, identity, [source], plan.NewItems, plan.Updates,
                    checked((uint)store.Gold(account, id)), Success(request, rewards),
                    collection: inventory.OptionCollection?.Collect(character, [source]), requireUnreferencedSources: true,
                    expertChange: quote.Change, retainedTool: tool)
                    ?? throw new InvalidDataException("Extraction items or profession changed before commit");
                log.Write(ProtocolLogLevel.Info, "EXPERT-EXTRACT", $"C408 source={request.Source} tool={request.Tool}; tool retained", c.ConnectionId);
            }
            response = receipt.Response;
            committed = true;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "EXPERT-EXTRACT", ex.Message, c.ConnectionId);
            response = DisjointCn115.Failure();
        }
        if (!c.Session.Owns(stamp)) return;
        await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, true)), "CN115 extraction result", ct);
        if (!committed || !c.Session.Owns(stamp)) return;
        await inventory.SendBagsAsync(c, character, ct);
        if (!c.Session.Owns(stamp)) return;
        await jobs.SendAsync(c, character, ct);
        if (c.Session.Owns(stamp) && inventory.OptionCollection != null) await inventory.OptionCollection.SendAsync(c, character, ct);
    }

    private static bool Complete(InventoryItemRecord item) => item.State.Length == 212 && item.Sockets.Length == 0 &&
        item.Auxiliary.Length == 0 && item.Fusion is not { Length: > 0 } && item.AvatarSuffix == 0 &&
        BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) == item.Item;
}
