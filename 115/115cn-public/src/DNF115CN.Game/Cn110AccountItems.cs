#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110AccountItems(SqliteInventoryStore items, Cn110MoodStore moods, SqliteSkinStore skins,
    Cn115Inventory inventory, Func<uint, PvfContentRecord?> find, Cn115BootstrapOptions options, IProtocolLog log, TimeProvider? time = null)
{
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly string instance = Guid.NewGuid().ToString("N");
    private readonly byte[] trailer = Convert.FromHexString(options.DefaultSkinTrailerHex);
    private static readonly string[] Metadata = ["[action type]", "[action target]", "[action expiration info]", "[action usable place]",
        "[icon marks]", "[item category]", "[string data]", "[int data]", "[disguise appendage]", "[unlimited waste]",
        "[expiration info]", "[purchase limit]", "[hide booster info]", "[show special package open popup]", "[action usable dungeon]",
        "[reusable disguise]", "[skin cargo text]", "[need material]", "[booster selection is check same stackable item in inventory]",
        "[disable preview design]", "[overlap skin storage check]", "[check already own]", "[effect maintenance]",
        "[cooltime maintenance]", "[bidding start price]", "[mileage item version]"];

    private static bool InTown(GameConnectionState connection) => connection.QuestAdventure == null && !connection.QuestDungeonMenu &&
        (!connection.SceneEntrySent || connection.TutorialReturnSent);
    public byte[] ProjectMood(CharacterRecord character, byte[] tail) =>
        Cn110AccountItemRules.MoodTail(tail, moods.Selected(character.AccountId, character.Id));

    private PvfConsumableRules.Rule Eligible(GameConnectionState connection, CharacterRecord character,
        InventoryItemRecord source, PvfContentRecord script, bool town)
    {
        if (town && !InTown(connection)) throw new InvalidDataException("Cosmetic item requires town");
        var rules = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
        if (source.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item ||
            BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6)) == 0 || rules.Package.Length != 0 ||
            rules.Hp != null || rules.Mp != null || rules.Cure != null || rules.Sanity != null ||
            rules.UnhandledSections.Any(field => !Metadata.Contains(field)) || character.Level < rules.MinimumLevel ||
            (rules.Jobs.Length != 0 && !rules.Jobs.Contains("[all]") && !rules.Jobs.Contains(inventory.JobToken(character))) ||
            Cn115ItemExpiration.IsExpired(source.State, rules.ExpirationLocal, clock.GetUtcNow(), inventory.ItemsNeverExpire))
            throw new InvalidDataException("Cosmetic item eligibility failed");
        bool inTown = InTown(connection);
        var locations = Cn110AccountItemRules.AllStrings(script, "[action usable place]");
        if (locations.Length != 0)
        {
            bool allowed = inTown
                ? locations.Contains("[village]") || locations.Contains("[seria room]")
                : locations.Contains("[dungeon]");
            if (!allowed) throw new InvalidDataException("Cosmetic item cannot be used here");
        }
        var categories = Cn110AccountItemRules.Strings(script, "[item category]");
        if (categories.Any(v => v is not ("auction free" or "event"))) throw new InvalidDataException("Unsupported item category restriction");
        if (rules.Dungeons.Length != 0 && (connection.QuestAdventure == null || !rules.Dungeons.Contains(checked((int)connection.QuestAdventure.Profile.Id))))
            throw new InvalidDataException("Cosmetic item dungeon restriction");
        return rules;
    }

    private InventoryUseCooldown Cooldown(PvfConsumableRules.Rule rule, uint item)
    {
        long now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        return new(rule.CooldownGroup is int group ? $"group:{group}" : $"item:{item}", now, checked(now + rule.CooldownMilliseconds));
    }
    private static byte[]? Remaining(InventoryItemRecord source, bool keep)
    {
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
        if (keep) return source.State.ToArray();
        if (count == 1) return null;
        byte[] state = source.State.ToArray(); BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), count - 1); return state;
    }

    public async Task<bool> TryUseEtcAsync(GameConnectionState connection, CharacterRecord character, EtcItemCn115.Request request,
        byte[] identity, ushort sequence, CancellationToken ct)
    {
        if (request.Action is not (149 or 262 or 375)) return false;
        var stamp = connection.Session.ReadIdentity();
        if (!connection.Session.Owns(stamp) || stamp.Account != character.AccountId || stamp.Character != character.Id) return true;
        byte[] response;
        try
        {
            if (request.SourceSpace != 0 || request.TargetSpace != 0 || request.TargetSlot != 0)
                throw new InvalidDataException("Invalid cosmetic item source/target");
            string key = Cn110AccountUnlockWireReplayR145.AccountItem(character.AccountId, character.Id, sequence, identity);
            var receipt = items.FindUse(character.AccountId, character.Id, key, identity);
            if (receipt == null)
            {
                var source = inventory.Items(character).SingleOrDefault(row => row.Address == new ItemAddress(0, request.SourceSlot))
                    ?? throw new InvalidDataException("Missing owned cosmetic item");
                var script = find(source.Item) ?? throw new InvalidDataException("Missing cosmetic item PVF");
                var rule = Eligible(connection, character, source, script, true);
                ushort mood = 0; SkinUnlock? toy = null; bool keep = false;
                if (request.Action == 262)
                {
                    if (rule.Type != "[waste]") throw new InvalidDataException("Invalid mood consumable type");
                    mood = Cn110AccountItemRules.Mood(script, inventory.ItemsNeverExpire);
                    if (moods.Unlocked(character.AccountId, character.Id).Contains(mood))
                    {
                        await Cn110ClientPreferences.SendAsync(connection, stamp, 1, 507, EtcItemCn115.Result(request, 20), false, ct);
                        return true;
                    }
                }
                else if (request.Action == 375)
                {
                    Cn110AccountItemRules.Toys(script); toy = new(source.Item, false);
                }
                else
                {
                    if (rule.Type is not ("[waste]" or "[unlimited waste]")) throw new InvalidDataException("Invalid creature-scale consumable type");
                    Cn110AccountItemRules.CreatureScale(script); keep = rule.Type == "[unlimited waste]";
                }
                if (!connection.Session.Owns(stamp)) return true;
                receipt = items.UseOnce(character.AccountId, character.Id, key, identity, source, Remaining(source, keep), [],
                    EtcItemCn115.Result(request, consumed: keep ? 0u : 1u), cooldown: Cooldown(rule, source.Item), skinUnlock: toy, moodUnlock: mood)
                    ?? throw new InvalidDataException("Cosmetic item, unlock or cooldown conflict");
            }
            response = receipt.Response;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException or OverflowException or SqliteException)
        {
            response = EtcItemCn115.Result(request, 1);
            log.Write(ProtocolLogLevel.Warn, "ACCOUNT-ITEMS", $"C507 action={request.Action} rejected: {ex.Message}", connection.ConnectionId);
        }
        if (!connection.Session.Owns(stamp)) return true;
        await Cn110ClientPreferences.SendAsync(connection, stamp, 1, 507, response, false, ct);
        if (response[0] == 1 && request.Action is 262 or 375) await RestoreAsync(connection, character, ct);
        await inventory.SendBagsAsync(connection, character, ct); return true;
    }

    public async Task<bool> TryUseCharacterScaleAsync(GameConnectionState connection, CharacterRecord character,
        StackableUseCn115.Request request, byte[] identity, string key, CancellationToken ct)
    {
        var script = find(request.Item); if (script == null) return false;
        var scale = Cn110AccountItemRules.CharacterScale(script); if (scale == null) return false;
        var stamp = connection.Session.ReadIdentity();
        if (!connection.Session.Owns(stamp) || stamp.Account != character.AccountId || stamp.Character != character.Id) return true;
        var receipt = items.FindUse(character.AccountId, character.Id, key, identity);
        if (receipt == null)
        {
            var source = inventory.Items(character).SingleOrDefault(row => row.Address == new ItemAddress(request.Space, request.Slot) && row.Item == request.Item)
                ?? throw new InvalidDataException("Scale consumable source mismatch");
            var rule = Eligible(connection, character, source, script, false);
            if (!connection.Session.Owns(stamp)) return true;
            receipt = items.UseOnce(character.AccountId, character.Id, key, identity, source, Remaining(source, scale.Unlimited), [],
                StackableUseCn115.BuildSuccess(request), cooldown: Cooldown(rule, source.Item))
                ?? throw new InvalidDataException("Scale consumable or cooldown conflict");
        }
        await Cn110ClientPreferences.SendAsync(connection, stamp, 1, 44, receipt.Response, false, ct);
        if (connection.Session.Owns(stamp)) await inventory.SendBagsAsync(connection, character, ct);
        return true;
    }

    public bool ActivateToy(GameConnectionState connection, CharacterRecord character, DisguiseCn115.Request request, byte[] identity, ushort sequence)
    {
        var stamp = connection.Session.ReadIdentity();
        if (!connection.Session.Owns(stamp) || stamp.Account != character.AccountId || stamp.Character != character.Id ||
            !InTown(connection) || inventory.Disguises == null) return false;
        var script = find(request.Item); if (script == null) return false;
        var rule = Cn110AccountItemRules.Toys(script);
        var form = rule.FirstOrDefault(row => row.Kind == request.Kind && row.Form == request.Monster); if (form == null) return false;
        var requirements = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
        if (character.Level < requirements.MinimumLevel || (requirements.Jobs.Length != 0 && !requirements.Jobs.Contains("[all]") &&
            !requirements.Jobs.Contains(inventory.JobToken(character)))) return false;
        if (!connection.Session.Owns(stamp)) return false;
        if (!moods.UseCollectedToy(character.AccountId, character.Id, request.Item,
            Cn110AccountUnlockWireReplayR145.Toy(character.AccountId, character.Id, sequence, identity), identity, Cooldown(requirements, request.Item))) return false;
        inventory.Disguises.Arm(connection, character, request.Item, new(request.Monster, form.Seconds), request.Kind);
        return inventory.Disguises.Activate(connection, character, request);
    }

    public async Task RestoreAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp)) return;
        uint[] unlocked = moods.Unlocked(character.AccountId, character.Id).Select(m => (uint)m).ToArray();
        await Cn110ClientPreferences.SendAsync(connection, stamp, 0, 1545, Cn110AccountItemRules.Owned(5, [], unlocked, trailer), false, ct);
        var owned = skins.Read(character.AccountId, character.Id);
        bool IsToy(uint item)
        {
            var script = find(item); if (script == null) return false;
            return script.Sections.TryGetProperty("[action type]", out var action) &&
                action.ValueKind == JsonValueKind.Array && action.GetArrayLength() == 1 &&
                action[0].ValueKind == JsonValueKind.Array && action[0].GetArrayLength() == 1 &&
                action[0][0].ValueKind == JsonValueKind.String && action[0][0].GetString() == "[disguise skin]";
        }
        await Cn110ClientPreferences.SendAsync(connection, stamp, 0, 1545,
            Cn110AccountItemRules.Owned(9, owned.Character.Where(IsToy).ToArray(), owned.Account.Where(IsToy).ToArray(), trailer), false, ct);
    }
}
