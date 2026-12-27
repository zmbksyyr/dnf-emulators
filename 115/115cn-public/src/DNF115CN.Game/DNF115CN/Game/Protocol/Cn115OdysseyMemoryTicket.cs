#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Handles C507 action 401 (<c>[arad odyssey memory]</c>, e.g. item <c>10420563</c> <c>[阿拉德奥德赛]旅程记录</c>).
/// Validates town state, owned item slot/state, PVF rules, and cooldown; preserves <c>[unlimited waste]</c> items
/// while consuming regular <c>[waste]</c>/<c>[etc]</c> variants via <see cref="SqliteInventoryStore.UseOnce"/>.
/// </summary>
public sealed class Cn115OdysseyMemoryTicket(
    SqliteInventoryStore items,
    Func<uint, PvfContentRecord?> stackables,
    Cn115Inventory inventory,
    Cn115BootstrapOptions options,
    IProtocolLog log,
    TimeProvider? clock = null)
{
    public const uint Action = 401;

    public const string ActionToken = "[arad odyssey memory]";

    public sealed record Rule(PvfConsumableRules.Rule Use, bool Reusable, int MaximumLevel);

    private static readonly HashSet<string> Metadata = new(StringComparer.Ordinal)
    {
        "[action type]",
        "[action usable place]",
        "[cooltime maintenance]",
        "[use action packet]",
        "[icon marks]",
        "[item category]",
        "[impossible contents]",
        "[maximum level]",
        "[usable period]",
        "[daily delete item]",
        "[weekly delete item]",
        "[hide booster info]",
        "[able expire by em]",
        "[purchase limit]",
        "[need material]",
        "[mileage item version]"
    };

    private static readonly string[] TimedTags =
    [
        "[usable period]",
        "[daily delete item]",
        "[weekly delete item]",
        "[fatiguetime monthly delete]"
    ];

    private readonly SqliteInventoryStore _items = items ?? throw new ArgumentNullException(nameof(items));
    private readonly Func<uint, PvfContentRecord?> _stackables = stackables ?? throw new ArgumentNullException(nameof(stackables));
    private readonly Cn115Inventory _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
    private readonly Cn115BootstrapOptions _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly IProtocolLog _log = log ?? throw new ArgumentNullException(nameof(log));

    public TimeProvider Clock { get; set; } = clock ?? TimeProvider.System;

    public Cn115OdysseyMemoryTicket(
        SqliteInventoryStore items,
        PvfContentStore stackables,
        Cn115Inventory inventory,
        Cn115BootstrapOptions options,
        IProtocolLog log,
        TimeProvider? clock = null)
        : this(items, Lookup(stackables), inventory, options, log, clock)
    {
    }

    public static bool Matches(PvfContentRecord? item)
    {
        if (item == null || !item.Sections.TryGetProperty("[action type]", out JsonElement action))
        {
            return false;
        }
        return action.ValueKind == JsonValueKind.Array
            && action.GetArrayLength() == 1
            && action[0].ValueKind == JsonValueKind.Array
            && action[0].GetArrayLength() == 1
            && action[0][0].ValueKind == JsonValueKind.String
            && action[0][0].GetString() == ActionToken;
    }

    public static Rule ReadRule(PvfContentRecord script, bool permanent = false)
    {
        ArgumentNullException.ThrowIfNull(script);
        JsonElement[] action = Values(script, "[action type]");
        if (action.Length != 1 || action[0].ValueKind != JsonValueKind.String || action[0].GetString() != ActionToken)
        {
            throw new InvalidDataException($"Item {script.Id} is not an Odyssey memory item");
        }
        PvfConsumableRules.Rule use = PvfConsumableRules.Read(script, permanent);
        if (use.Type is not ("[unlimited waste]" or "[waste]" or "[etc]")
            || use.Package.Length != 0
            || use.Hp != null
            || use.Mp != null
            || use.Cure != null
            || use.Cures.Length != 0
            || use.Sanity != null
            || use.Dungeons.Length != 0
            || use.ExcludedDungeons.Length != 0
            || use.ExclusiveDungeons.Length != 0
            || use.UnhandledSections.Any(section => !Metadata.Contains(section)))
        {
            throw new InvalidDataException($"Unsupported Odyssey memory item rule for {script.Id}");
        }
        string[] places = AllStrings(script, "[action usable place]");
        if (places.Length != 0 && !places.Contains("[village]") && !places.Contains("[seria room]"))
        {
            throw new InvalidDataException($"Odyssey memory item {script.Id} cannot be used in town");
        }
        JsonElement[] cooldownMaintenance = Values(script, "[cooltime maintenance]");
        if (cooldownMaintenance.Length != 0
            && (cooldownMaintenance.Length != 3
                || cooldownMaintenance.Any(v => v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int flag) || flag is < 0 or > 1)))
        {
            throw new InvalidDataException($"Invalid [cooltime maintenance] rule for {script.Id}");
        }
        int maximumLevel = int.MaxValue;
        JsonElement[] maxValues = Values(script, "[maximum level]");
        if (maxValues.Length != 0)
        {
            if (maxValues.Length != 1
                || maxValues[0].ValueKind != JsonValueKind.Number
                || !maxValues[0].TryGetInt32(out int parsedMax)
                || parsedMax <= 0
                || parsedMax < use.MinimumLevel)
            {
                throw new InvalidDataException($"Invalid [maximum level] rule for {script.Id}");
            }
            maximumLevel = parsedMax;
        }
        return new Rule(use, use.Type == "[unlimited waste]", maximumLevel);
    }

    public InventoryUseResult Use(GameConnectionState connection, CharacterRecord character, string key, byte[] identity)
    {
        EtcItemCn115.Request request = EtcItemCn115.Parse(identity);
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId != character.AccountId
            || connection.Session.SelectedCharacterId != character.Id
            || request.Action != Action
            || request.SourceSpace != 0
            || request.SourceSlot < 0
            || request.TargetSpace != 0
            || request.TargetSlot != 0)
        {
            throw new InvalidDataException("Invalid Odyssey memory item owner or request");
        }
        InventoryUseResult? existing = _items.FindUse(character.AccountId, character.Id, key, identity);
        if (existing != null)
        {
            return existing;
        }
        if (connection.QuestAdventure != null
            || connection.QuestDungeonMenu
            || (connection.SceneEntrySent && !connection.TutorialReturnSent))
        {
            throw new InvalidDataException("Odyssey memory item requires town");
        }
        InventoryItemRecord source = _inventory.Items(character)
            .SingleOrDefault(i => i.Address == new ItemAddress(request.SourceSpace, request.SourceSlot))
            ?? throw new InvalidDataException("Missing Odyssey memory item");
        PvfContentRecord script = _stackables(source.Item)
            ?? throw new InvalidDataException("Missing Odyssey memory item PVF");
        Rule rule = ReadRule(script, _inventory.ItemsNeverExpire);
        PvfConsumableRules.Rule use = rule.Use;
        DateTimeOffset utcNow = Clock.GetUtcNow();
        if (!Cn115StackableSlots.CanPlace(PvfStackableInventoryRules.Read(script), request.SourceSlot, _options)
            || source.State.Length != 212
            || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item
            || source.Sockets.Length != 0
            || source.Auxiliary.Length != 0
            || source.Fusion is { Length: > 0 }
            || character.Level < use.MinimumLevel
            || character.Level > rule.MaximumLevel
            || Cn115ItemExpiration.IsExpired(source.State, use.ExpirationLocal, utcNow, _inventory.ItemsNeverExpire))
        {
            throw new InvalidDataException("Odyssey memory item slot, level, state, or expiration check failed");
        }
        if (use.Jobs.Length != 0 && !use.Jobs.Contains("[all]"))
        {
            string? jobToken = _inventory.JobToken(character);
            if (jobToken == null || !use.Jobs.Contains(jobToken))
            {
                throw new InvalidDataException("Odyssey memory item job restriction");
            }
        }
        if (!_inventory.ItemsNeverExpire && TimedTags.Any(tag => script.Sections.TryGetProperty(tag, out _)))
        {
            uint deadline = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(Cn115ItemExpiration.Offset));
            if (deadline is 0u or uint.MaxValue)
            {
                throw new InvalidDataException("Timed Odyssey memory item has no instance deadline");
            }
        }
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
        if (count == 0)
        {
            throw new InvalidDataException("Empty Odyssey memory item");
        }
        byte[]? remaining;
        if (rule.Reusable)
        {
            remaining = source.State.ToArray();
        }
        else if (count == 1)
        {
            remaining = null;
        }
        else
        {
            remaining = source.State.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), count - 1);
        }
        InventoryUseCooldown? cooldown = null;
        if (use.CooldownMilliseconds > 0)
        {
            long nowMs = utcNow.ToUnixTimeMilliseconds();
            string cooldownKey = use.CooldownGroup is int group
                ? $"group:{group}"
                : $"item:{source.Item}";
            cooldown = new InventoryUseCooldown(cooldownKey, nowMs, checked(nowMs + use.CooldownMilliseconds));
        }
        byte[] response = EtcItemCn115.Result(request, 0, 1u);
        return _items.UseOnce(
                character.AccountId,
                character.Id,
                key,
                identity,
                source,
                remaining,
                Array.Empty<InventoryGrant>(),
                response,
                cooldown: cooldown)
            ?? throw new InvalidDataException("Odyssey memory item is on cooldown or inventory changed; no consumption");
    }

    public async Task UseAsync(
        GameConnectionState connection,
        CharacterRecord character,
        EtcItemCn115.Request request,
        byte[] identity,
        ushort seq,
        CancellationToken ct)
    {
        LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
        if (connection.Session.State != SessionState.CharacterSelected
            || stamp.Account != character.AccountId
            || stamp.Character != character.Id
            || !connection.Session.Owns(stamp))
        {
            return;
        }
        InventoryUseResult? result = null;
        byte[] response;
        try
        {
            if (request.Action != Action
                || request.SourceSpace != 0
                || request.SourceSlot < 0
                || request.TargetSpace != 0
                || request.TargetSlot != 0)
            {
                throw new InvalidDataException("Invalid Odyssey memory item request");
            }
            if (!connection.Session.Owns(stamp))
            {
                return;
            }
            string operationKey = Cn110ConsumableWireReplayR134.Key(
                character.AccountId,
                character.Id,
                "odyssey-memory",
                seq,
                identity);
            result = Use(connection, character, operationKey, identity);
            response = result.Response;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException or OverflowException or SqliteException)
        {
            _log.Write(ProtocolLogLevel.Warn, "ODYSSEY", $"Odyssey memory item rejected (slot={request.SourceSlot}): {ex.Message}", connection.ConnectionId);
            response = EtcItemCn115.Result(request, _options.AvatarChangeFailureCode);
        }
        if (!connection.Session.Owns(stamp) || connection.Cn115KeyMaterial is not { Length: 334 } keys)
        {
            return;
        }
        await connection.Sink.SendAsync(
            GamePacketCn115.Seal(1, 507, Cn115PacketCipher.Transform(keys, 507, SkillLearningCn115.Pad(response, 16), encrypt: true)),
            result != null ? "CN115 Odyssey memory item acknowledged" : "CN115 Odyssey memory item rejected",
            ct);
        if (result != null && response.Length > 0 && response[0] == 1)
        {
            if (connection.Session.Owns(stamp))
            {
                await _inventory.SendBagsAsync(connection, character, ct);
            }
            _log.Write(ProtocolLogLevel.Info, "ODYSSEY", $"Used Odyssey memory item slot={request.SourceSlot} action={Action} replay={result.Replayed}", connection.ConnectionId);
        }
    }

    private static Func<uint, PvfContentRecord?> Lookup(PvfContentStore stackables)
    {
        ArgumentNullException.ThrowIfNull(stackables);
        return id => stackables.FindStackable(id);
    }

    private static JsonElement[] Values(PvfContentRecord script, string tag)
    {
        if (!script.Sections.TryGetProperty(tag, out JsonElement groups))
        {
            return Array.Empty<JsonElement>();
        }
        if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() != 1 || groups[0].ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Ambiguous Odyssey memory item field " + tag);
        }
        return groups[0].EnumerateArray().ToArray();
    }

    private static string[] AllStrings(PvfContentRecord script, string tag)
    {
        if (!script.Sections.TryGetProperty(tag, out JsonElement groups))
        {
            return Array.Empty<string>();
        }
        if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0)
        {
            throw new InvalidDataException("Ambiguous Odyssey memory item field " + tag);
        }
        List<string> list = new List<string>();
        foreach (JsonElement group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("Ambiguous Odyssey memory item field " + tag);
            }
            foreach (JsonElement entry in group.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.String)
                {
                    throw new InvalidDataException("Non-text Odyssey memory item restriction " + tag);
                }
                string? value = entry.GetString();
                if (string.IsNullOrEmpty(value))
                {
                    throw new InvalidDataException("Empty Odyssey memory item restriction " + tag);
                }
                list.Add(value);
            }
        }
        return list.ToArray();
    }
}
