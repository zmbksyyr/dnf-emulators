#nullable enable
using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>CN 1.1.0 character-slot ticket service recovered from native RVAs b21200-b21c9e.</summary>
public sealed class Cn110CharacterSlotExpansionR1792(Cn110CharacterCapacityR1791 capacity,
    SqliteInventoryStore items, Cn115Inventory inventory, Func<uint, PvfContentRecord?> find,
    Func<string, string> expand, int baseline, IProtocolLog log)
{
    public sealed record Ticket(int Amount, int MinimumLevel);
    private readonly string instance = Guid.NewGuid().ToString("N");
    private static readonly Regex AmountPattern = new(@"增加\s*(\d+)\s*个角色栏", RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100));

    public Ticket? Rule(uint item)
    {
        PvfContentRecord? script = find(item);
        if (script == null || !script.Path.Replace('\\', '/').EndsWith("/character_slotkit.stk", StringComparison.OrdinalIgnoreCase))
            return null;
        if (PvfStackableInventoryRules.Read(script).Type != "[etc]") return null;
        string[] explanations = Cn110AccountItemRules.Strings(script, "[explain]");
        if (explanations.Length != 1) throw new InvalidDataException("Unknown character-slot ticket rule");
        Match match = AmountPattern.Match(expand(explanations[0]));
        if (!match.Success || !int.TryParse(match.Groups[1].ValueSpan, NumberStyles.None,
                CultureInfo.InvariantCulture, out int amount) || amount <= 0)
            throw new InvalidDataException("Missing current-PVF character-slot amount");
        var levels = Cn110AccountItemRules.Values(script, "[minimum level]");
        if (levels.Length != 1 || !levels[0].TryGetInt32(out int level) || level is < 0 or > 255)
            throw new InvalidDataException("Invalid character-slot ticket minimum level");
        return new Ticket(amount, level);
    }

    public CharacterCapacityGrant Plan(CharacterRecord character, uint item, uint quantity)
    {
        if (quantity is 0 or > 1024) throw new InvalidDataException("Invalid character-slot quantity");
        Ticket rule = Rule(item) ?? throw new InvalidDataException("Missing character-slot ticket");
        if (character.Level < rule.MinimumLevel)
            throw new InvalidDataException("Character-slot ticket level requirement");
        int before = capacity.Additional(character.AccountId);
        int after = checked(before + checked((int)quantity * rule.Amount));
        if (checked(baseline + after) > Cn110CharacterCapacityR1791.MaximumEffectiveCapacity)
            throw new InvalidDataException("Local character-slot capacity reached");
        return new CharacterCapacityGrant(checked((ushort)before), checked((ushort)after), checked((ushort)baseline));
    }

    public async Task<bool> TryUseAsync(GameConnectionState connection, CharacterRecord character,
        EtcItemCn115.Request request, byte[] identity, ushort sequence, CancellationToken ct)
    {
        if (Rule(request.Action) == null) return false;
        var stamp = connection.Session.ReadIdentity();
        if (!connection.Session.Owns(stamp) || stamp.Account != character.AccountId || stamp.Character != character.Id) return true;
        byte[] response;
        try
        {
            if (request.SourceSpace != 0 || request.TargetSpace != 0 || request.TargetSlot != 0 ||
                connection.QuestAdventure != null || connection.QuestDungeonMenu ||
                (connection.SceneEntrySent && !connection.TutorialReturnSent))
                throw new InvalidDataException("Character-slot ticket requires an owned bag item in town");
            string key = $"character-slot-expand:{instance}:{connection.ConnectionId}:{sequence}";
            InventoryUseResult? receipt = items.FindUse(character.AccountId, character.Id, key, identity);
            if (receipt == null)
            {
                InventoryItemRecord source = inventory.Items(character).SingleOrDefault(row =>
                    row.Address == new ItemAddress(0, request.SourceSlot) && row.Item == request.Action)
                    ?? throw new InvalidDataException("Character-slot source mismatch");
                if (source.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item)
                    throw new InvalidDataException("Invalid character-slot ticket state");
                PvfContentRecord script = find(source.Item)!;
                if (Cn115ItemExpiration.IsExpired(source.State, PvfStackableInventoryRules.Read(script).ExpirationLocal,
                        items.Clock.GetUtcNow(), inventory.ItemsNeverExpire))
                    throw new InvalidDataException("Expired character-slot ticket");
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
                if (count == 0) throw new InvalidDataException("Empty character-slot ticket");
                byte[]? remaining = count == 1 ? null : source.State.ToArray();
                if (remaining != null) BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), count - 1);
                CharacterCapacityGrant grant = Plan(character, source.Item, 1);
                if (!connection.Session.Owns(stamp)) return true;
                receipt = items.UseOnce(character.AccountId, character.Id, key, identity, source, remaining, [],
                    EtcItemCn115.Result(request), characterCapacity: grant)
                    ?? throw new InvalidDataException("Character-slot capacity or inventory changed");
            }
            response = receipt.Response;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or SqliteException or OverflowException)
        {
            log.Write(ProtocolLogLevel.Warn, "CHARACTER-SLOT", ex.Message, connection.ConnectionId);
            response = EtcItemCn115.Result(request, 1);
        }
        await Cn110ClientPreferences.SendAsync(connection, stamp, 1, 507, response, false, ct);
        if (connection.Session.Owns(stamp)) await inventory.SendBagsAsync(connection, character, ct);
        return true;
    }
}

public sealed partial class Cn115Inventory
{
    public Cn110CharacterSlotExpansionR1792? CharacterSlotCapacity { get; set; }
}
