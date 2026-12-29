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

public sealed partial class Cn115QuestAdventure
{
    private readonly string alchemyTeleportInstance = Guid.NewGuid().ToString("N");
    public SqliteInventoryStore? AlchemyTeleportStore { get; init; }
    public Cn115TitleUseRuntime? AlchemyTeleportTitles { get; init; }

    private async Task<bool> HandleAlchemyTeleportAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        const ushort op = Cn115AlchemyTeleportRequest.OpCode;
        if (c.Session.State != SessionState.CharacterSelected || frame.Length != 37
            || frame.Span[0] != 1 || BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[1..]) != op
            || BinaryPrimitives.ReadUInt32LittleEndian(frame.Span[3..]) != frame.Length
            || c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long id
            || c.Cn115KeyMaterial is not { Length: 334 } keys || _inventory is null
            || AlchemyTeleportStore is not { } store) return true;
        var selection = Cn115TitleSync.CaptureSelection(c);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, c.Disconnected);
        ct = lifetime.Token;
        string? token = c.Session.Token;
        bool Current() => !ct.IsCancellationRequested && Cn115TitleSync.IsCurrentSelection(c, account, id, selection)
            && ReferenceEquals(c.Session.Token, token) && ReferenceEquals(c.Cn115KeyMaterial, keys);
        void BeforeCommit()
        {
            ct.ThrowIfCancellationRequested();
            if (!Current()) throw new OperationCanceledException("Teleport selection changed before commit");
        }
        bool committed = false;
        byte[] body = Cn115PacketCipher.Transform(keys, op, frame.Span[13..], encrypt: false);
        long sequence = GameDispatcher.ObserveRequestSequence(c, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]));
        string key = $"teleport:{alchemyTeleportInstance}:{c.ConnectionId}:{selection.Epoch}:{sequence}";
        try
        {
            var request = Cn115AlchemyTeleportRequest.Parse(body);
            var character = _characters.Find(account, id);
            if (character is null || !Current()) return true;
            var receipt = store.FindUse(account, id, key, body);
            if (receipt is null)
            {
                if (!character.TutorialCompleted || character.IsOdyssey || c.QuestAdventure is not null
                    || c.QuestTownId is not uint sourceTown || sourceTown != character.TownId
                    || c.QuestTownArea != character.AreaId || sourceTown == Training?.Catalog.Town)
                    throw new InvalidDataException("Teleport potion requires the current ordinary town");
                var script = _inventory.Stackable(PvfAlchemyTeleportPotion.Item)
                    ?? throw new InvalidDataException("Pinned teleport potion missing");
                var profile = PvfAlchemyTeleportPotion.Read(script)
                    ?? throw new InvalidDataException("Pinned teleport potion invalid");
                var completed = CompletedFor(c, character).Where(q => q <= ushort.MaxValue).Select(q => (ushort)q).ToHashSet();
                if (character.Level < profile.MinimumLevel || !profile.Towns.Contains(checked((int)request.Town))
                    || !ChannelAllowsTown(c, request.Town)
                    || !(_towns?.CanEnter(request.Town, request.Area, character, completed) ?? false)
                    || (Legions is not null && !Legions.CanEnterWaitingRoom(c, request.Town, request.Area)))
                    throw new InvalidDataException("Teleport potion destination or level rejected");
                // [SERVER_POLICY] Native mode5 carries no item or slot. Consume only this pinned
                // potion from the selected character, ordered by bag slot then instance.
                var source = _inventory.Items(character).Where(i => i.Address.Space == 0
                    && i.Item == PvfAlchemyTeleportPotion.Item && i.State.Length == 212)
                    .OrderBy(i => i.Address.Slot).ThenBy(i => i.Instance).FirstOrDefault()
                    ?? throw new InvalidDataException("No owned teleport potion");
                var rule = PvfStackableInventoryRules.Read(script);
                void ValidateUse()
                {
                    BeforeCommit();
                    if (Cn115ItemExpiration.IsExpired(source.State, rule.ExpirationLocal, DateTimeOffset.UtcNow, _inventory.ItemsNeverExpire))
                        throw new InvalidDataException("Teleport potion expired");
                }
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
                if (count == 0) throw new InvalidDataException("Empty teleport potion");
                byte[]? remaining = count == 1 ? null : source.State.ToArray();
                if (remaining is not null) BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), count - 1);
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var cooldown = new InventoryUseCooldown($"item:{PvfAlchemyTeleportPotion.Item}", now, checked(now + profile.CooldownMilliseconds))
                    { CurrentUnixMilliseconds = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
                var destination = new CharacterLocation(request.Town, request.Area, request.X, request.Y, 5);
                var travel = new InventoryTravelUpdate(character, destination, _characters.ActiveQuests(account,id),
                    _characters.CompletedQuests(account,id), Array.Empty<ushort>());
                _inventory.BuildBags(c, character);
                receipt = store.UseOnceValidated(ValidateUse, account,id,key,body,source,remaining,
                    Array.Empty<InventoryGrant>(),body,cooldown:cooldown,travel:travel,
                    successfulUse:AlchemyTeleportTitles?.Marker(Cn115TitleUseRuntime.ExtraTeleportAdapter,1,source.Item,script),
                    ensureCurrentSelection:BeforeCommit) ?? throw new InvalidDataException("Teleport inventory, cooldown or location conflict");
            }
            committed = true;
            if (!Current()) return true;
            // A replay refreshes the latest durable place. It cannot restore an older travel destination.
            character = _characters.Find(account,id) ?? throw new InvalidOperationException("Committed teleport character missing");
            c.QuestTownId = character.TownId; c.QuestTownArea = character.AreaId;
            c.QuestTownX = character.X; c.QuestTownY = character.Y;
            c.QuestObservedCinematics.Clear(); c.QuestDungeonMenu = false;
            if (!receipt.Replayed)
            {
                bool progressed = _runtime?.Town(character, new PvfQuestObjectives.Placement((int)character.TownId,
                    (int)character.AreaId,character.X,character.Y),c.Cn115ServerNo) ?? false;
                if (progressed && Current()) await _progression.SendProgressAsync(c,character,ct);
            }
            if (!Current()) return true;
            await Cn115TownQuestRefresh.SendAsync(c,id,5,_options,ct,Current);
            if (!Current()) return true;
            await _inventory.SendBagsAsync(c,character,ct,Current);
            if (AlchemyTeleportTitles is not null && Current())
                await AlchemyTeleportTitles.PublishCommittedAsync(c,account,id,key,body,ct,selection,Current,receipt.Replayed);
            _log.Write(ProtocolLogLevel.Info,"ALCHEMY-TELEPORT",$"character={id} item={PvfAlchemyTeleportPotion.Item} town={character.TownId} area={character.AreaId} replay={receipt.Replayed} policy=owned-pinned-lowest-slot",c.ConnectionId);
        }
        catch (Exception ex) when (!committed && ex is InvalidDataException or OverflowException or SqliteException)
        {
            _log.Write(ProtocolLogLevel.Warn,"ALCHEMY-TELEPORT","Rejected without consuming: " + ex.Message,c.ConnectionId);
        }
        return true;
    }
}
