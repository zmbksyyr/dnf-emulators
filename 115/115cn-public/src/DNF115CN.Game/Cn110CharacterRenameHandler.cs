#nullable enable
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

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn110CharacterRenameHandler(ICharacterStore characters, SqliteInventoryStore items,
    Cn110CharacterNameStore names, Cn115BootstrapFlow bootstrap, IProtocolLog log,
    Cn115Inventory? inventory = null, Cn115ShopInventory? delivery = null, TimeProvider? time = null) : IGameMessageHandler
{
    private readonly string instance = Guid.NewGuid().ToString("N");
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    public Func<long, long, bool>? IsOtherGroup { get; set; }
    public byte Category => 1;
    public ushort OpCode => 135;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account is not long account || connection.Cn115KeyMaterial is not { Length: 334 } keys ||
            stamp.State is not (SessionState.RosterReady or SessionState.CharacterSelected)) return;
        byte[] result;
        CharacterRecord? updated = null;
        bool roster = false;
        try
        {
            if (frame.Length < 29) throw new InvalidDataException("Invalid C135 frame");
            byte[] body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), false);
            var request = Cn110CharacterRename.Parse(body);
            // C135 indexes the visible character list, whose persisted slots may have gaps.
            var character = characters.List(account).Where(c => c.Slot >= 0 && c.Slot < bootstrap.Capacity)
                .OrderBy(c => c.Slot).ElementAtOrDefault(request.RosterIndex)
                ?? throw new InvalidDataException("Rename roster index is not owned");
            if (connection.PublishedRoster is { } published)
            {
                var shown = published.OrderBy(entry => entry.Key).ElementAtOrDefault(request.RosterIndex);
                if (shown.Key != character.Slot || shown.Value != character.Id)
                    throw new InvalidDataException("Rename roster changed since publication");
            }
            string key = Cn110CharacterLifecycleReplayR143.Resolve(account, character.Id, "character-rename", BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), body);
            var receipt = items.FindUse(account, character.Id, key, body);
            roster = request.Branch == 1;
            if (receipt == null)
            {
                if (!character.NameBytes.AsSpan().SequenceEqual(request.OldName))
                    throw new InvalidDataException("Stale previous character name");
                string replacement = Cn115NameCheckHandler.DecodeName(request.NewName);
                if (!Cn110CharacterRename.IsUsableName(replacement, request.NewName))
                    throw new InvalidDataException("Invalid replacement name");
                if (IsOtherGroup?.Invoke(account, character.Id) == true || connection.QuestAdventure != null || connection.QuestDungeonMenu)
                    throw new InvalidDataException("Rename unavailable in a dungeon or raid group");
                DateTimeOffset now = clock.GetUtcNow();
                var change = new CharacterNameChange(character, replacement, request.NewName, now.ToUnixTimeSeconds(), roster);
                if (roster)
                {
                    if (stamp.State != SessionState.RosterReady || stamp.Character != null ||
                        Cn110CharacterRename.IsUsableName(character.Name, character.NameBytes))
                        throw new InvalidDataException("Selection repair requires an owned invalid name");
                    receipt = names.RepairOnce(account, character.Id, key, body, change, Cn110CharacterRename.Result());
                }
                else
                {
                    if (request.Branch != 5 || stamp.State != SessionState.CharacterSelected || stamp.Character != character.Id ||
                        (connection.SceneEntrySent && !connection.TutorialReturnSent) ||
                        !connection.QuestTownId.HasValue || connection.PendingReturnTownCharacterId.HasValue)
                        throw new InvalidDataException("Rename card requires the selected character in town");
                    if (names.CooldownUntil(account, character.Id, now.ToUnixTimeSeconds()) is long until)
                    {
                        if (!connection.Session.Owns(stamp)) return;
                        await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 488,
                            Cn115PacketCipher.Transform(keys, 488, Cn110CharacterRename.CooldownNotice(until), true)),
                            "CN115 character rename cooldown", ct).ConfigureAwait(false);
                        if (!connection.Session.Owns(stamp)) return;
                        await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode,
                            Cn115PacketCipher.Transform(keys, OpCode, Cn110CharacterRename.Result(3), true)),
                            "CN115 character rename result", ct).ConfigureAwait(false);
                        return;
                    }
                    if (inventory == null || delivery == null)
                        throw new InvalidDataException("Rename ticket services are unavailable");
                    var ticket = inventory.Items(character).SingleOrDefault(i => i.Address.Space == 0 && i.Address.Slot == request.Slot)
                        ?? throw new InvalidDataException("Missing owned rename ticket");
                    var script = delivery.Stackable(ticket.Item);
                    if (!Cn110CharacterRename.IsTicket(script)) throw new InvalidDataException("Not a rename ticket");
                    var rule = PvfConsumableRules.Read(script!, inventory.ItemsNeverExpire);
                    string requiredType = script!.Path.Replace('\\', '/').Equals("stackable/cash/chn_character_rename.stk", StringComparison.OrdinalIgnoreCase)
                        ? "[etc]" : "[waste]";
                    if (rule.Type != requiredType || character.Level < rule.MinimumLevel || ticket.State.Length != 212 ||
                        BinaryPrimitives.ReadUInt32LittleEndian(ticket.State.AsSpan(2)) != ticket.Item ||
                        Cn115ItemExpiration.IsExpired(ticket.State, rule.ExpirationLocal, now, inventory.ItemsNeverExpire) ||
                        (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains(inventory.JobToken(character))))
                        throw new InvalidDataException("Unavailable rename ticket");
                    uint count = BinaryPrimitives.ReadUInt32LittleEndian(ticket.State.AsSpan(6));
                    if (count == 0) throw new InvalidDataException("Empty rename ticket stack");
                    byte[]? remaining = count == 1 ? null : ticket.State.ToArray();
                    if (remaining != null) BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), count - 1);
                    var costs = Cn110CharacterRename.Materials(script, ticket, character, inventory, delivery, now);
                    if (!connection.Session.Owns(stamp)) throw new InvalidDataException("Session changed before rename");
                    receipt = items.UseOnce(account, character.Id, key, body, ticket, remaining, [], Cn110CharacterRename.Result(),
                        materials: costs.Materials, sharedMaterials: costs.Shared, characterName: change);
                }
                if (receipt == null) throw new InvalidDataException("Rename character, cooldown or inventory changed");
            }
            result = receipt.Response;
            updated = characters.Find(account, character.Id);
            connection.CheckedCharacterName = null;
            log.Write(ProtocolLogLevel.Info, "CHARACTER-RENAME", $"character={character.Id} repair={roster} replay={receipt.Replayed}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or SqliteException or OverflowException or InvalidOperationException)
        {
            result = Cn110CharacterRename.Result(2);
            log.Write(ProtocolLogLevel.Warn, "CHARACTER-RENAME", "No rename: " + ex.Message, connection.ConnectionId);
        }
        if (connection.Session.ReadIdentity() != stamp) return;
        if (updated != null)
        {
            if (roster) await bootstrap.SendRosterAsync(connection, ct).ConfigureAwait(false);
            else if (inventory != null)
            {
                await inventory.SendBagsAsync(connection, updated, ct).ConfigureAwait(false);
                await inventory.RefreshAsync(connection, updated, ct).ConfigureAwait(false);
            }
        }
        await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode,
            Cn115PacketCipher.Transform(keys, OpCode, result, true)), "CN115 character rename result", ct).ConfigureAwait(false);
    }
}
