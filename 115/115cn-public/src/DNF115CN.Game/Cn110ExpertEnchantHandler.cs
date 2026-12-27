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
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110ExpertEnchantHandler(ICharacterStore characters, SqliteInventoryStore store,
    Cn115Inventory inventory, Cn115ShopInventory delivery, PvfContentStore content, Cn110ExpertJobs jobs,
    Cn110ExpertEnchant catalog, Cn115BootstrapOptions options, IProtocolLog log, Cn115Storage? storage = null,
    Cn115Progression? progression = null) : IGameMessageHandler
{
    private readonly string epoch = Guid.NewGuid().ToString("N");
    public byte Category => 1;
    public ushort OpCode => 593;
    public Func<int, int>? Draw { get; set; }

    public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = c.Session.ReadIdentity();
        if (c.Session.State != SessionState.CharacterSelected || c.Cn115KeyMaterial is not { Length: 334 } keys || frame.Length < 13 ||
            stamp.Account is not long account || stamp.Character is not long id || characters.Find(account, id) is not { } character) return;
        byte[] response;
        ushort failure = 19;
        bool committed = false;
        try
        {
            if (frame.Length != 29) throw new InvalidDataException("Invalid encrypted enchant request size");
            byte[] body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], false);
            var request = Cn110ExpertEnchant.Parse(body);
            if (request.Owner != (ushort)id) throw new InvalidDataException("Personal enchanting cannot use another character's stall");
            string key = Cn110ExpertWireReplayR132.Enchant(account,id,BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]),body);
            var receipt = store.FindUse(account, id, key, body);
            if (receipt == null)
            {
                if (c.QuestTownId == null || c.QuestDungeonMenu || c.QuestAdventure != null || c.SceneEntrySent && !c.TutorialReturnSent)
                    throw new InvalidDataException("Enchanting requires town");
                failure = 23;
                if (request.Mode != 2 || request.CardSpace != 0 || request.CardSlot <= 0 || request.TargetSpace is not (0 or 3 or 7) || request.TargetSlot < 0)
                    throw new InvalidDataException("Unsupported enchant positions");
                var owned = inventory.Items(character);
                InventoryItemRecord Item(ItemAddress address) => owned.SingleOrDefault(i => i.Address == address)
                    ?? throw new InvalidDataException("Missing owned enchant item");
                var target = Item(new(request.TargetSpace, request.TargetSlot));
                var card = Item(new(0, request.CardSlot));
                if (target.Instance == card.Instance || !Valid(target) || !Valid(card) ||
                    target.State[13] != 0 || target.State[109] != 0 || target.State[19] > 4 ||
                    Cn110InventorySortLocks.Locked(target.State) ||
                    Cn115ItemExpiration.IsExpired(target.State, null, DateTimeOffset.UtcNow, options.LocalPermanentItems) ||
                    !inventory.CanPlace(character, target, target.Address) || BinaryPrimitives.ReadUInt32LittleEndian(card.State.AsSpan(6)) == 0)
                    throw new InvalidDataException("Invalid enchant item snapshot");
                var definition = delivery.Stackable(card.Item) ?? throw new InvalidDataException("Card has no definition");
                var cardRule = PvfStackableInventoryRules.Read(definition);
                if (cardRule.Type != "[material expert job]" || !Cn115StackableSlots.CanPlace(cardRule, card.Address.Slot, options) ||
                    Cn115ItemExpiration.IsExpired(card.State, cardRule.ExpirationLocal, DateTimeOffset.UtcNow, options.LocalPermanentItems))
                    throw new InvalidDataException("Card slot holds no usable monster card");
                var enchantCard = PvfEnchantmentRules.ReadCard(definition);
                byte tier = card.State[18];
                if (!enchantCard.Tiers.Any(t => t.Index == tier)) throw new InvalidDataException("Unknown card tier");
                failure = 17;
                var equipment = content.FindEquipment(target.Item) ?? throw new InvalidDataException("Target is not equipment");
                if (PvfEquipmentRules.Read(equipment)?.Type == "[creature]" && inventory.Creatures != null && !inventory.Creatures.Hatched(target.Item))
                    throw new InvalidDataException("Unhatched creature egg cannot be enchanted");
                inventory.TrainingRestrictions?.RequireAllowed(target, "restrict enchant");
                if (!PvfEnchantmentRules.Allows(definition, enchantCard, equipment, definition, character, inventory.JobToken(character))) throw new InvalidDataException("The card cannot enchant this equipment");
                failure = 23;
                var recipe = delivery.Stackable(request.Recipe) ?? throw new InvalidDataException("Missing enchanter recipe");
                var costs = Cn110ExpertEnchant.Costs(recipe);
                failure = 22;
                var payment = new Cn110ArmoryCosts(store, delivery, options, options.ArmoryUseVaultMaterials ? storage : null).Quote(character, owned, costs);
                if (payment.Bag.Materials.Concat(payment.Vault).Any(m => m.Item.Instance == card.Instance || m.Item.Instance == target.Instance))
                    throw new InvalidDataException("Recipe materials overlap card or equipment");
                failure = 19;
                var before = jobs.Read(character) ?? throw new InvalidDataException("Personal enchanting requires a profession");
                var outcome = catalog.Roll(before, character.Level, request.Recipe, card.Item,
                    checked((int)PvfNpcShopCatalog.Scalar(definition, "[rarity]")), Draw);
                byte[] replacement = target.State.ToArray();
                if (outcome.Success)
                {
                    if (progression?.Chain is { } questChain)
                        outcome = outcome with { Change = outcome.Change with { Practice = Cn110ExpertPractice.Prepare(progression.Store, character, questChain) } };
                    replacement = EquipmentEnhancementCn115.Apply(replacement, EquipmentEnhancementCn115.Read(replacement) with { Card = card.Item, CardLevel = tier });
                    if (PvfEquipmentRules.Read(equipment)?.Type == "[title name]") replacement.AsSpan(97, 4).Clear();
                }
                if (!c.Session.Owns(stamp)) return;
                receipt = store.EnhanceOnce(account, id, key, body, target, replacement,
                    payment.Bag.Materials.Append(new EquipmentMaterialConsumption(card, 1)).ToArray(), payment.Bag.Gold, payment.Bag.GoldCost,
                    payment.Bag.Shared, Cn110ExpertEnchant.Response(outcome), accountGold: payment.Bag.AccountGold,
                    vaultMaterials: payment.Vault, vaultInitialCapacity: options.SelectionStorageCapacity, expertJob: outcome.Change)
                    ?? throw new InvalidDataException("Equipment, card, materials or profession changed before enchant commit");
                log.Write(ProtocolLogLevel.Info, "EXPERT-ENCHANT", $"C593 success={outcome.Success} card={card.Item} tier={tier} experience={outcome.Change.After.Experience}", c.ConnectionId);
            }
            response = receipt.Response;
            committed = true;
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "EXPERT-ENCHANT", ex.Message, c.ConnectionId);
            response = SkillLearningCn115.Pad(Cn110ExpertMachineHandler.Failure(failure), 8);
        }
        if (!c.Session.Owns(stamp)) return;
        await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, true)), "CN115 personal enchant result", ct);
        if (!committed || !c.Session.Owns(stamp)) return;
        if (progression != null) await progression.SendProgressAsync(c, character, ct);
        if (!c.Session.Owns(stamp)) return;
        await inventory.SendBagsAsync(c, character, ct);
        if (!c.Session.Owns(stamp)) return;
        await jobs.SendAsync(c, character, ct);
        if (!c.Session.Owns(stamp)) return;
        await inventory.RefreshAsync(c, character, ct);
        if (c.Session.Owns(stamp) && storage != null) await storage.SendAsync(c, character, ct);
    }

    private static bool Valid(InventoryItemRecord item) => item.State.Length == 212 &&
        BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) == item.Item;
}
