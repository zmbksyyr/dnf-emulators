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

public sealed class Cn110AvatarExpansion(Cn110AvatarCapacityStore capacity, SqliteInventoryStore items,
    Cn115Inventory inventory, Func<uint, PvfContentRecord?> find, Func<string, string> expand,
    Cn115BootstrapOptions options, IProtocolLog log)
{
    public const int MaximumCount = 640;
    public sealed record Ticket(int Step, int Stage, int MinimumLevel);
    readonly string instance = Guid.NewGuid().ToString("N");
    static readonly Regex StepPattern = new(@"装扮栏的空间增加\s*(\d+)\s*格", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    static readonly Regex StagePattern = new(@"扩展到\s*(\d+)\s*阶段", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    // Native RVA a20320: only an [etc] item with both localized explanation matches.
    public Ticket? Rule(uint item)
    {
        var script = find(item); if (script == null) return null;
        if (PvfStackableInventoryRules.Read(script).Type != "[etc]") return null;
        var explain = Cn110AccountItemRules.Strings(script, "[explain]");
        if (explain.Length != 1) return null;
        string text = expand(explain[0]);
        var step = StepPattern.Match(text); var stage = StagePattern.Match(text);
        if (!step.Success || !stage.Success ||
            !int.TryParse(step.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int amount) || amount <= 0 ||
            !int.TryParse(stage.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int tier) || tier <= 0) return null;
        var levels = Cn110AccountItemRules.Values(script, "[minimum level]");
        if (levels.Length != 1 || !levels[0].TryGetInt32(out int level) || level is < 0 or > 255)
            throw new InvalidDataException("Invalid avatar expansion minimum level");
        return new(amount, tier, level);
    }

    public int LastSlot(long account, long character) => Math.Min(639, checked(options.AvatarBagLastSlot + capacity.Read(account, character)));

    public AvatarExpansionGrant Plan(CharacterRecord character, uint item, uint quantity)
    {
        var rule = Rule(item) ?? throw new InvalidDataException("Missing avatar expansion ticket");
        int before = capacity.Read(character.AccountId, character.Id);
        int current = checked(options.AvatarBagLastSlot + 1 + before);
        if (quantity != 1 || character.Level < rule.MinimumLevel || current < 120 || current >= MaximumCount ||
            (current - 120) / rule.Step + 1 != rule.Stage)
            throw new InvalidDataException("Avatar expansion stage unavailable");
        int after = Math.Min(checked(before + rule.Step), checked(639 - options.AvatarBagLastSlot));
        if (after <= before || after > 32767) throw new InvalidDataException("Avatar expansion is already full");
        return new(checked((ushort)before), checked((ushort)after));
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
                connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
                throw new InvalidDataException("Avatar expansion requires an owned bag ticket in town");
            string key = Cn110GeneralDurableWireReplayR400.AvatarCapacity(character.AccountId, character.Id, sequence, identity);
            var receipt = items.FindUse(character.AccountId, character.Id, key, identity);
            if (receipt == null)
            {
                var source = inventory.Items(character).SingleOrDefault(row => row.Address == new ItemAddress(0, request.SourceSlot) && row.Item == request.Action)
                    ?? throw new InvalidDataException("Avatar expansion source mismatch");
                if (source.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item)
                    throw new InvalidDataException("Invalid avatar expansion ticket state");
                var script = find(source.Item)!;
                var expiration = PvfStackableInventoryRules.Read(script).ExpirationLocal;
                if (Cn115ItemExpiration.IsExpired(source.State, expiration, items.Clock.GetUtcNow(), inventory.ItemsNeverExpire))
                    throw new InvalidDataException("Expired avatar expansion ticket");
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
                if (count == 0) throw new InvalidDataException("Empty avatar expansion ticket");
                byte[]? remaining = count == 1 ? null : source.State.ToArray();
                if (remaining != null) BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), count - 1);
                var grant = Plan(character, source.Item, 1);
                if (!connection.Session.Owns(stamp)) return true;
                receipt = items.UseOnce(character.AccountId, character.Id, key, identity, source, remaining, [],
                    EtcItemCn115.Result(request), avatarExpansion: grant)
                    ?? throw new InvalidDataException("Avatar capacity or inventory changed");
            }
            response = receipt.Response;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or SqliteException or OverflowException)
        {
            log.Write(ProtocolLogLevel.Warn, "AVATAR-EXPAND", ex.Message, connection.ConnectionId);
            response = EtcItemCn115.Result(request, 1);
        }
        await Cn110ClientPreferences.SendAsync(connection, stamp, 1, 507, response, false, ct);
        if (response[0] == 1 && connection.Session.Owns(stamp)) await inventory.SendBagsAsync(connection, character, ct);
        return true;
    }
}
