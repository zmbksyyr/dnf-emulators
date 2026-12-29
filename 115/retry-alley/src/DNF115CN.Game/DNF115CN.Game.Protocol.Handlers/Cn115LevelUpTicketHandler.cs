using System;
using System.Buffers.Binary;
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

namespace DNF115CN.Game.Protocol.Handlers;

/// <summary>
/// Native kLevelUpTicket sends C410 (u16 slot,u8 space), not C44.
/// S410's native consumer reads slot,space,u64 XP delta,u16 SP delta,u16 TP delta.
/// Absolute N37/skill projections follow that delta, including on receipt recovery.
/// </summary>
public sealed class Cn115LevelUpTicketHandler(ICharacterStore characters, SqliteInventoryStore store,
    Cn115Inventory inventory, PvfContentStore content, Cn115BootstrapOptions options, IProtocolLog log,
    Cn115Progression progression, TimeProvider? time = null) : IGameMessageHandler
{
    private readonly string instance = Guid.NewGuid().ToString("N");
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly PvfQuestRewards experience = new(content);
    public byte Category => 1;
    public ushort OpCode => 410;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // C410 selects AES (410%14=4), with three semantic bytes zero-padded to16.
        if (frame.Length != 29 || frame.Span[0] != Category
            || BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[1..]) != OpCode
            || BinaryPrimitives.ReadUInt32LittleEndian(frame.Span[3..]) != frame.Length
            || connection.Cn115KeyMaterial is not { Length: 334 } keys
            || connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long characterId) return;
        var selection = Cn115TitleSync.CaptureSelection(connection);
        string? token = connection.Session.Token;
        bool Current() => Cn115TitleSync.IsCurrentSelection(connection, account, characterId, selection)
            && ReferenceEquals(connection.Session.Token, token) && ReferenceEquals(connection.Cn115KeyMaterial, keys);
        byte[] body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], false);
        if (body.Length != 16 || body.AsSpan(3).IndexOfAnyExcept((byte)0) >= 0) return;
        short slot = BinaryPrimitives.ReadInt16LittleEndian(body);
        byte space = body[2];
        if (slot < 0 || space != 0) return;
        var character = characters.Find(account, characterId);
        if (character is null || !Current()) return;
        string operation = $"level-ticket:{instance}:{connection.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..])}";
        byte[] response;
        bool applied = false;
        try
        {
            var receipt = store.FindUse(account, characterId, operation, body);
            if (receipt is not null)
            {
                response = receipt.Response.ToArray();
                // The client adds the delta. Replaying the original delta would double its XP.
                response.AsSpan(4, 12).Clear();
                applied = response[0] == 1;
            }
            else
            {
                if (connection.QuestAdventure is not null || connection.QuestDungeonMenu
                    || (connection.SceneEntrySent && !connection.TutorialReturnSent))
                    throw new InvalidDataException("Level ticket requires town");
                var source = inventory.Items(character).SingleOrDefault(i => i.Address == new ItemAddress(space, slot))
                    ?? throw new InvalidDataException("Level ticket source missing");
                var script = content.FindStackable(source.Item) ?? throw new InvalidDataException("Level ticket PVF missing");
                var rules = Read(script);
                var common = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
                if (source.State.Length != 212 || BinaryPrimitives.ReadInt16LittleEndian(source.State) != slot
                    || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item
                    || !Cn115StackableSlots.CanPlace(PvfStackableInventoryRules.Read(script), slot, options)
                    || character.Level < common.MinimumLevel || character.Level > rules.Maximum
                    || (common.Jobs.Length != 0 && !common.Jobs.Contains("[all]") && !common.Jobs.Contains(inventory.JobToken(character)))
                    || character.IsOdyssey || options.SupportedTownMaximumLevel is < 2 or > 115)
                    throw new InvalidDataException("Level ticket source, level, job or game-mode restriction");
                DateTimeOffset now = clock.GetUtcNow();
                if (Cn115ItemExpiration.IsExpired(source.State, common.ExpirationLocal, now, inventory.ItemsNeverExpire))
                    throw new InvalidDataException("Level ticket expired");
                if (!inventory.ItemsNeverExpire
                    && new[] { "[usable period]", "[daily delete item]", "[weekly delete item]", "[fatiguetime monthly delete]" }.Any(t => script.Sections.TryGetProperty(t, out _))
                    && BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(56)) is 0 or uint.MaxValue)
                    throw new InvalidDataException("Timed level ticket has no instance deadline");
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
                if (count == 0 || (common.StackLimit is uint limit && count > limit))
                    throw new InvalidDataException("Invalid level ticket stack");
                byte targetLevel = checked((byte)Math.Min(options.SupportedTownMaximumLevel, character.Level + rules.Range));
                if (targetLevel <= character.Level || experience.Level(character.Experience) != character.Level)
                    throw new InvalidDataException("Level ticket cannot raise current authoritative progress");
                long targetExperience = experience.MinimumExperience(targetLevel);
                var updated = character with { Level = targetLevel, Experience = targetExperience };
                // Validate the configured absolute projection before consuming anything.
                progression.PrepareExperienceValidation(connection, character)(updated);
                ushort sp = progression.Skills is null ? (ushort)0
                    : checked((ushort)(progression.Skills.Catalog.TotalSp(targetLevel) - progression.Skills.Catalog.TotalSp(character.Level)));
                response = Success(slot, space, checked(targetExperience - character.Experience), sp);
                byte[]? remaining = count == 1 ? null : source.State.ToArray();
                if (remaining is not null) BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), count - 1);
                InventoryUseCooldown? cooldown = common.CooldownMilliseconds == 0 ? null
                    : new(common.CooldownGroup is int group ? $"group:{group}" : $"item:{source.Item}",
                        now.ToUnixTimeMilliseconds(), checked(now.ToUnixTimeMilliseconds() + common.CooldownMilliseconds));
                if (!Current()) return;
                var result = store.UseOnce(account, characterId, operation, body, source, remaining,
                    Array.Empty<InventoryGrant>(), response, cooldown: cooldown, nowSeconds: now.ToUnixTimeSeconds(),
                    characterProgress: new CharacterProgressUpdate(targetLevel, targetExperience)
                    { ExpectedLevel = character.Level, ExpectedExperience = character.Experience })
                    ?? throw new InvalidDataException("Level ticket cooldown or inventory changed");
                response = result.Response.ToArray();
                if (result.Replayed) response.AsSpan(4, 12).Clear();
                applied = true;
                log.Write(ProtocolLogLevel.Info, "CONSUMABLE", $"C410 item={source.Item} level={character.Level}->{targetLevel} committed={(!result.Replayed)}", connection.ConnectionId);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException or ArgumentException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "CONSUMABLE", "Level ticket retained: " + ex.Message, connection.ConnectionId);
            response = new byte[16];
            BinaryPrimitives.WriteUInt16LittleEndian(response.AsSpan(1), 3);
            // Native failure only consumes success+error; the rest is AES zero padding.
        }
        if (!Current()) return;
        using var sends = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation);
        try
        {
            await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode,
                Cn115PacketCipher.Transform(keys, OpCode, response, true)), "CN115 native level ticket result", sends.Token);
            if (!Current()) return;
            if (applied)
            {
                var updated = characters.Find(account, characterId) ?? throw new InvalidOperationException("Level ticket owner changed");
                if (!Current()) return;
                await progression.SendExperienceAsync(connection, updated, sends.Token, Current);
                if (!Current()) return;
                await inventory.SendBagsAsync(connection, updated, sends.Token, Current);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && !Current()) { }
    }

    private static byte[] Success(short slot, byte space, long delta, ushort sp)
    {
        var result = new byte[16]; result[0] = 1;
        BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(1), slot); result[3] = space;
        BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(4), delta);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(12), sp);
        return result; // Current skill model has no additional TP grant; native trailing TP delta stays zero.
    }

    private static (int Maximum, int Range) Read(PvfContentRecord script)
    {
        var sections = script.Sections;
        JsonElement[] Values(string name)
        {
            if (!sections.TryGetProperty(name, out var groups)) return Array.Empty<JsonElement>();
            if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0
                || groups[0].ValueKind != JsonValueKind.Array
                || groups.EnumerateArray().Any(g => !JsonElement.DeepEquals(g, groups[0])))
                throw new InvalidDataException("Ambiguous level ticket section " + name);
            return groups[0].EnumerateArray().ToArray();
        }
        int Number(string name)
        {
            var values = Values(name);
            if (values.Length != 1 || !values[0].TryGetInt32(out int number))
                throw new InvalidDataException("Invalid level ticket " + name);
            return number;
        }
        var action = Values("[action type]");
        if (action.Length != 1 || action[0].ValueKind != JsonValueKind.String || action[0].GetString() != "[level up ticket]"
            || PvfStackableInventoryRules.Read(script).Type != "[etc]")
            throw new InvalidDataException("Source is not an authored level ticket");
        int maximum = Number("[maximum level]"), range = Number("[levelup range]");
        if (maximum is < 1 or > 149 || range != 1)
            throw new InvalidDataException("Invalid level ticket range");
        var places = Values("[action usable place]");
        if (places.Any(v => v.ValueKind != JsonValueKind.String || v.GetString() is not ("[village]" or "[town]")))
            throw new InvalidDataException("Unsupported level ticket place");
        var servers = Values("[usable game server type]");
        if (servers.Any(v => v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int n) || n != -1))
            throw new InvalidDataException("Restricted level ticket server kind");
        // This runtime creates only ordinary/Odyssey characters, not legacy hardcore characters.
        // Redemption/gifting restrictions do not forbid this direct use; unknown modes do.
        if (Values("[impossible contents]").Any(v => v.ValueKind != JsonValueKind.String
            || v.GetString() is not ("ban redeemitem" or "gift" or "hardcore mode"))
            || Values("[item category]").Any(v => v.ValueKind != JsonValueKind.String
                || v.GetString() is not ("auction free" or "event")))
            throw new InvalidDataException("Unverified level ticket content restriction");
        // Extra grants/selection and mode-specific families need their own proven transaction contract.
        var allowed = new[] { "[name]", "[explain]", "[flavor text]", "[grade]", "[rarity]", "[usable job]", "[attach type]",
            "[minimum level]", "[price]", "[weight]", "[cool time]", "[cooltime group]", "[icon]", "[icon marks]", "[stackable type]", "[move wav]",
            "[maximum level]", "[action type]", "[stack limit]", "[usable game server type]", "[levelup range]", "[impossible contents]", "[item category]",
            "[action usable place]", "[expiration date]", "[usable period]", "[daily delete item]", "[weekly delete item]", "[fatiguetime monthly delete]" };
        if (sections.EnumerateObject().Any(p => !allowed.Contains(p.Name)))
            throw new InvalidDataException("Level ticket includes an unhandled additional effect");
        return (maximum, range);
    }
}
