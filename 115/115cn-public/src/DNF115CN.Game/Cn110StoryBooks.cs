#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Inventory
{
    public Cn110StoryBooks? StoryBooks { get; set; }
}

public sealed class Cn110StoryBooks(SqliteInventoryStore items, Cn110StoryBookStore books,
    SqliteCharacterStore characters, Cn115Inventory inventory, PvfQuestChain chain,
    Func<uint, PvfContentRecord?> find, IProtocolLog log, TimeProvider? time = null)
{
    readonly TimeProvider clock = time ?? TimeProvider.System;
    readonly string instance = Guid.NewGuid().ToString("N");
    public bool IsUnlocked(long account, long character, ushort quest) =>
        books.Read(account, character).Any(b => b.Quest == quest && !b.Completed);

    public async Task<bool> TryUseAsync(GameConnectionState connection, CharacterRecord character,
        EtcItemCn115.Request request, byte[] identity, ushort sequence, CancellationToken ct)
    {
        if (request.Action != 137) return false;
        var stamp = connection.Session.ReadIdentity();
        if (!connection.Session.Owns(stamp) || stamp.Account != character.AccountId || stamp.Character != character.Id) return true;
        byte[] response;
        try
        {
            if (request.SourceSpace != 0 || request.SourceSlot < 3 || request.TargetSpace is 0 or >= 65535 || request.TargetSlot != 0 ||
                connection.QuestAdventure != null || connection.QuestDungeonMenu || connection.SceneEntrySent && !connection.TutorialReturnSent)
                throw new InvalidDataException("Story book requires town and one valid quest");
            ushort quest = checked((ushort)request.TargetSpace);
            if (!chain.IsStoryBook(quest)) throw new InvalidDataException("Not an account story book quest");
            string key = Cn110GeneralDurableWireReplayR400.StoryBook(character.AccountId, character.Id, sequence, identity);
            var receipt = items.FindUse(character.AccountId, character.Id, key, identity);
            if (receipt != null) response = receipt.Response;
            else if (books.Read(character.AccountId, character.Id).Any(b => b.Quest == quest) ||
                books.HasCompleted(character.AccountId, character.Id, quest))
                response = EtcItemCn115.Result(request, consumed: 0);
            else
            {
                var source = inventory.Items(character).SingleOrDefault(row => row.Address == new ItemAddress(0, request.SourceSlot))
                    ?? throw new InvalidDataException("Missing owned story book");
                var script = find(source.Item) ?? throw new InvalidDataException("Missing story book PVF");
                var action = Cn110ConsumableCompatibility.Values(script, "[action type]");
                var rule = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
                var places = Cn110AccountItemRules.Strings(script, "[action usable place]");
                if (action is not { Length: 2 } || action[0].ValueKind != System.Text.Json.JsonValueKind.String ||
                    action[0].GetString() != "[story book]" || !Cn110ConsumableCompatibility.Integer(action[1], out int target) || target != quest ||
                    rule.Type != "[waste]" || rule.StackLimit != 1 || !rule.Jobs.SequenceEqual(new[] { "[all]" }) ||
                    !places.Any(p => p is "[village]" or "[seria room]") || source.State.Length != 212 ||
                    BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item ||
                    BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6)) != 1 || character.Level < rule.MinimumLevel ||
                    Cn115ItemExpiration.IsExpired(source.State, rule.ExpirationLocal, clock.GetUtcNow(), inventory.ItemsNeverExpire) ||
                    !chain.CanReadStoryBook(character, quest, characters.CompletedQuests(character.AccountId, character.Id),
                        characters.ActiveQuests(character.AccountId, character.Id)))
                    throw new InvalidDataException("Story book source, eligibility or supported objective mismatch");
                if (!connection.Session.Owns(stamp)) return true;
                receipt = items.UseOnce(character.AccountId, character.Id, key, identity, source, null, [],
                    EtcItemCn115.Result(request), storyBook: new(quest, source.Item));
                if (receipt != null) response = receipt.Response;
                else if (books.Read(character.AccountId, character.Id).Any(b => b.Quest == quest) ||
                    books.HasCompleted(character.AccountId, character.Id, quest)) response = EtcItemCn115.Result(request, consumed: 0);
                else throw new InvalidDataException("Story book inventory or unlock conflict");
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            response = EtcItemCn115.Result(request, 1);
            log.Write(ProtocolLogLevel.Warn, "STORY-BOOK", ex.Message, connection.ConnectionId);
        }
        await Cn110ClientPreferences.SendAsync(connection, stamp, 1, 507, response, false, ct);
        if (connection.Session.Owns(stamp))
        {
            await RestoreAsync(connection, character, ct);
            await inventory.SendBagsAsync(connection, character, ct);
        }
        return true;
    }

    // Native 1773620: distinct sorted ushort IDs as uints, eight-byte aligned body.
    public static byte[] UnlockPacket(IEnumerable<ushort> quests)
    {
        ushort[] ids = quests.Distinct().Order().ToArray();
        if (ids.Any(q => q is 0 or ushort.MaxValue)) throw new InvalidDataException("Invalid story book quest ID");
        byte[] body = new byte[checked((4 + ids.Length * 4 + 7) / 8 * 8)];
        BinaryPrimitives.WriteUInt32LittleEndian(body, checked((uint)ids.Length));
        for (int i = 0; i < ids.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4 + 4 * i), ids[i]);
        return body;
    }

    public async Task RestoreAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (!connection.Session.Owns(stamp) || stamp.Account != character.AccountId || stamp.Character != character.Id) return;
        if (!Cn110CharacterBulk.InTown(connection)) return;
        var view = books.ReadView(character.AccountId, character.Id).Where(b => chain.IsStoryBook(b.Quest)).ToArray();
        books.ReleaseCompletedSlots(character.AccountId, character.Id, view.Where(b => b.Completed).Select(b => b.Quest).ToHashSet());
        await Cn110ClientPreferences.SendAsync(connection, stamp, 0, 690,
            Cn110StoryReading.ReadingPacket(view, connection.Cn115ServerNo, character.NameBytes), false, ct);
        await Cn110ClientPreferences.SendAsync(connection, stamp, 0, 810, UnlockPacket(view.Select(b => b.Quest)), false, ct);
    }
}
