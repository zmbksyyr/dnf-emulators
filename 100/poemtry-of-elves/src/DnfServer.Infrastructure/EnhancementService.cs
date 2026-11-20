// Enhancement (reinforcement) + amplification service: one
// UPGRADE_ITEM / INVEST_ITEM_AMPLIFY_OPTION attempt. S4 only.
//
// Flow for a C2S op80 request naming an item id:
//   1. no character selected -> log only, no reply (same as the
//      other handlers: a stray packet must not disconnect the client)
//   2. character does not own the item (neither in the backpack nor
//      worn) -> op80 result rejected / reason NotOwned, no gold taken
//   3. item already amplified -> rejected / reason AlreadyAmplified
//      (an item is either reinforced or amplified, never both)
//   4. already at +15 -> rejected / reason MaxLevel
//   5. gold < fee for the target level -> rejected / reason NoGold
//   6. otherwise the fee is charged (every attempt, success or
//      failure -- the real machine takes the fee per try), the
//      deterministic roll decides, and the outcome is stored:
//      success -> +1; failure at target +11..+15 -> the item
//      SHATTERS (removed from backpack + worn gear + enhancement
//      record, result Broken); failure below +11 -> -1 when the
//      current level is >= +7, unchanged below +7.
//   7. reply: op80 result + noti 14 UPDATE_ITEM_LIST (bag refresh
//      with the deducted gold, and without a shattered item).
//
// Flow for a C2S op205 amplify request: same shape, parallel track
// (character_amplifications, +1..+10, lower rates, double gold
// fee, no breaking in this range; the Contradiction Crystal
// material cost is not charged yet). An already-reinforced item is
// rejected / reason AlreadyReinforced.
//
// The enhancement level lives in character_enhancements, the
// amplify level in character_amplifications, each keyed by
// (character, item) -- one level per distinct equipment item,
// which matches the count-based inventory model (one row per item
// id). The level is NOT carried in noti 14 (its layout is fixed:
// item id + count); the client learns it from the op80/op205
// result body. A real S4 client test must confirm whether the
// client needs the level echoed anywhere else (e.g. in the item
// info).

using DnfServer.Game;
using DnfServer.Game.Items;
using DnfServer.Protocol;
using DnfServer.Protocol.S4;

namespace DnfServer.Infrastructure;

public sealed class EnhancementService
{
    private readonly CharacterStore _characters;

    public EnhancementService(CharacterStore characters)
    {
        _characters = characters;
    }

    // Run one enhancement attempt for the selected character's item.
    // Returns the replies to send (empty when there is no selected
    // character, or the request body was unusable).
    public IReadOnlyList<GameReply> Enhance(GameSession session, uint itemId)
    {
        Character? character = session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={session.Id} op80 upgrade-item {itemId}: no character selected; ignored");
            return Array.Empty<GameReply>();
        }

        uint gold = _characters.GetGold(character.Id);
        int level = _characters.GetEnhanceLevel(character.Id, itemId);

        if (!_characters.IsItemOwned(character.Id, itemId))
        {
            Console.WriteLine($"[s4] session={session.Id} op80 upgrade-item {itemId}: char '{character.Name}' does not own it; rejected");
            return Rejected(S4Opcodes.UpgradeItem, itemId, level, EnhancementPackets.ReasonNotOwned, gold, character.Id);
        }
        if (_characters.GetAmplifyLevel(character.Id, itemId) > 0)
        {
            Console.WriteLine($"[s4] session={session.Id} op80 upgrade-item {itemId}: char '{character.Name}' item is amplified; rejected");
            return Rejected(S4Opcodes.UpgradeItem, itemId, level, EnhancementPackets.ReasonAlreadyAmplified, gold, character.Id);
        }
        if (level >= Enhancement.MaxLevel)
        {
            Console.WriteLine($"[s4] session={session.Id} op80 upgrade-item {itemId}: char '{character.Name}' already +{level} (max); rejected");
            return Rejected(S4Opcodes.UpgradeItem, itemId, level, EnhancementPackets.ReasonMaxLevel, gold, character.Id);
        }

        int target = level + 1;
        uint cost = Enhancement.GoldCost(target);
        if (gold < cost)
        {
            Console.WriteLine($"[s4] session={session.Id} op80 upgrade-item {itemId}: char '{character.Name}' gold {gold} < fee {cost} for +{target}; rejected");
            return Rejected(S4Opcodes.UpgradeItem, itemId, level, EnhancementPackets.ReasonNoGold, gold, character.Id);
        }

        int attempt = _characters.GetEnhanceAttempts(character.Id, itemId) + 1;
        bool success = Enhancement.RollSuccess(character.Id, itemId, target, attempt);

        // The fee is charged on every attempt, success, failure or break.
        _characters.AddInventoryItem(character.Id, 0, -(int)cost);

        if (!success && Enhancement.FailBreaksItem(target))
        {
            // The item shatters: remove it (backpack + worn gear +
            // enhancement record) and tell the client with the
            // Broken result code. The bag refresh no longer lists it.
            _characters.RemoveItem(character.Id, itemId);
            uint goldAfter = _characters.GetGold(character.Id);
            IReadOnlyList<(uint ItemId, uint Count)> items = _characters.GetInventory(character.Id);
            Console.WriteLine($"[s4] session={session.Id} op80 upgrade-item {itemId}: char '{character.Name}' +{level} -> BROKEN (target +{target}, attempt {attempt}, fee {cost}, gold {gold} -> {goldAfter})");
            return new[]
            {
                new GameReply(S4Opcodes.UpgradeItem, 0,
                    EnhancementPackets.Result(
                        EnhancementPackets.ResultBroken, 0, EnhancementPackets.ReasonNone, itemId, goldAfter)),
                new GameReply(S4Opcodes.UpdateItemList, 0,
                    DropPackets.UpdateItemList(goldAfter, items)),
            };
        }

        int newLevel = success ? target : Enhancement.FailDropsLevel(level) ? level - 1 : level;
        _characters.SetEnhanceLevel(character.Id, itemId, newLevel, attempt);
        uint goldAfterSuccess = _characters.GetGold(character.Id);
        IReadOnlyList<(uint ItemId, uint Count)> itemsAfter = _characters.GetInventory(character.Id);

        Console.WriteLine($"[s4] session={session.Id} op80 upgrade-item {itemId}: char '{character.Name}' +{level} -> +{newLevel} (target +{target}, {(success ? "SUCCESS" : "FAIL")}, attempt {attempt}, fee {cost}, gold {gold} -> {goldAfterSuccess})");
        return new[]
        {
            new GameReply(S4Opcodes.UpgradeItem, 0,
                EnhancementPackets.Result(
                    success ? EnhancementPackets.ResultSuccess : EnhancementPackets.ResultFail,
                    (byte)newLevel, EnhancementPackets.ReasonNone, itemId, goldAfterSuccess)),
            new GameReply(S4Opcodes.UpdateItemList, 0,
                DropPackets.UpdateItemList(goldAfterSuccess, itemsAfter)),
        };
    }

    // Run one amplification attempt for the selected character's
    // item (C2S op205). Same shape as Enhance, on the parallel
    // amplify track: +1..+10, lower rates, double gold fee, no
    // breaking in this range (failure drops a level at +7 or above,
    // keeps it below). The Contradiction Crystal material cost is
    // not charged yet; the red-letter attribute is not applied yet.
    public IReadOnlyList<GameReply> Amplify(GameSession session, uint itemId)
    {
        Character? character = session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={session.Id} op205 amplify {itemId}: no character selected; ignored");
            return Array.Empty<GameReply>();
        }

        uint gold = _characters.GetGold(character.Id);
        int level = _characters.GetAmplifyLevel(character.Id, itemId);

        if (!_characters.IsItemOwned(character.Id, itemId))
        {
            Console.WriteLine($"[s4] session={session.Id} op205 amplify {itemId}: char '{character.Name}' does not own it; rejected");
            return Rejected(S4Opcodes.InvestItemAmplifyOption, itemId, level, EnhancementPackets.ReasonNotOwned, gold, character.Id);
        }
        if (_characters.GetEnhanceLevel(character.Id, itemId) > 0)
        {
            Console.WriteLine($"[s4] session={session.Id} op205 amplify {itemId}: char '{character.Name}' item is reinforced; rejected");
            return Rejected(S4Opcodes.InvestItemAmplifyOption, itemId, level, EnhancementPackets.ReasonAlreadyReinforced, gold, character.Id);
        }
        if (level >= Enhancement.AmplifyMaxLevel)
        {
            Console.WriteLine($"[s4] session={session.Id} op205 amplify {itemId}: char '{character.Name}' already +{level} (max); rejected");
            return Rejected(S4Opcodes.InvestItemAmplifyOption, itemId, level, EnhancementPackets.ReasonMaxLevel, gold, character.Id);
        }

        int target = level + 1;
        uint cost = Enhancement.AmplifyGoldCost(target);
        if (gold < cost)
        {
            Console.WriteLine($"[s4] session={session.Id} op205 amplify {itemId}: char '{character.Name}' gold {gold} < fee {cost} for +{target}; rejected");
            return Rejected(S4Opcodes.InvestItemAmplifyOption, itemId, level, EnhancementPackets.ReasonNoGold, gold, character.Id);
        }

        int attempt = _characters.GetAmplifyAttempts(character.Id, itemId) + 1;
        bool success = Enhancement.RollAmplifySuccess(character.Id, itemId, target, attempt);
        int newLevel = success ? target : Enhancement.FailDropsLevel(level) ? level - 1 : level;

        // The fee is charged on every attempt, success or failure.
        _characters.AddInventoryItem(character.Id, 0, -(int)cost);
        _characters.SetAmplifyLevel(character.Id, itemId, newLevel, attempt);
        uint goldAfter = _characters.GetGold(character.Id);
        IReadOnlyList<(uint ItemId, uint Count)> items = _characters.GetInventory(character.Id);

        Console.WriteLine($"[s4] session={session.Id} op205 amplify {itemId}: char '{character.Name}' +{level} -> +{newLevel} (target +{target}, {(success ? "SUCCESS" : "FAIL")}, attempt {attempt}, fee {cost}, gold {gold} -> {goldAfter})");
        return new[]
        {
            new GameReply(S4Opcodes.InvestItemAmplifyOption, 0,
                EnhancementPackets.Result(
                    success ? EnhancementPackets.ResultSuccess : EnhancementPackets.ResultFail,
                    (byte)newLevel, EnhancementPackets.ReasonNone, itemId, goldAfter)),
            new GameReply(S4Opcodes.UpdateItemList, 0,
                DropPackets.UpdateItemList(goldAfter, items)),
        };
    }

    private IReadOnlyList<GameReply> Rejected(ushort opcode, uint itemId, int level, byte reason, uint gold, int characterId)
    {
        IReadOnlyList<(uint ItemId, uint Count)> items = _characters.GetInventory(characterId);
        return new[]
        {
            new GameReply(opcode, 0,
                EnhancementPackets.Result(
                    EnhancementPackets.ResultRejected, (byte)level, reason, itemId, gold)),
            new GameReply(S4Opcodes.UpdateItemList, 0,
                DropPackets.UpdateItemList(gold, items)),
        };
    }
}
