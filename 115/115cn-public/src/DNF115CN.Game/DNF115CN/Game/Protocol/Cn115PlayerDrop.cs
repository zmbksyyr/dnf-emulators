#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

// Player drops never enter the monster loot table or automatic pickup/recovery snapshots.
public sealed partial class QuestAdventureState
{
    internal sealed record SceneDrop(LogicalSession.IdentityStamp Owner, int Room, int Layer, PlayerDrop Held)
    {
        public byte[]? Reply { get; set; }
    }
    internal Dictionary<uint, SceneDrop> PlayerDrops { get; } = [];
}

public sealed class Cn115PlayerDrop(SqliteInventoryStore store, Cn115Inventory bags, Cn115ShopInventory shop,
    ICharacterStore characters) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => 47;

    public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var owner = c.Session.ReadIdentity();
        if (c.Session.State != SessionState.CharacterSelected || owner.Account is not long account ||
            owner.Character is not long id || id is <= 0 or >= 65535 || c.Cn115KeyMaterial is not { Length: 334 } keys ||
            frame.Length != 29 || characters.Find(account, id) is not { } character) return;
        byte[] body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], false);
        var run = c.QuestAdventure;
        if (body.Length != 16 || body.AsSpan(11).IndexOfAnyExcept((byte)0) >= 0 ||
            run is not { Loaded: true, Clear: false, Settled: false } || run.Life?.Dead == true ||
            c.AdventureOwner != owner || run.Profile.DisableDrop || run.Profile.IsWeiyang || !Cn115QuestAdventure.IsOrdinarySoloRevive(run))
        {
            await Reject();
            return;
        }
        ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
        var receipt = $"ordinary:player:{run.RunId}:{seq}";
        uint key = Cn115QuestAdventure.AllocateOrdinaryDropKey(c, run);
        PlayerDrop? held;
        try
        {
            held = Reserve(character, receipt, body, () => Current() && c.QuestAdventure == run);
        }
        catch (Exception e) when (e is System.IO.InvalidDataException or ArgumentException or OverflowException)
        {
            await Reject();
            return;
        }
        if (held == null)
        {
            await Reject();
            return;
        }
        run.PlayerDrops.Add(key, new(owner, run.Room, run.Layer, held));
        byte[] scene = new byte[225];
        BinaryPrimitives.WriteUInt16LittleEndian(scene, (ushort)id);
        body.AsSpan(0, 4).CopyTo(scene.AsSpan(2));
        BinaryPrimitives.WriteUInt32LittleEndian(scene.AsSpan(6), key);
        held.Attachment.State.CopyTo(scene, 10);
        BinaryPrimitives.WriteUInt16LittleEndian(scene.AsSpan(10), (ushort)(key % 65534 + 1));
        BinaryPrimitives.WriteUInt16LittleEndian(scene.AsSpan(223), (ushort)id);
        if (!Current() || c.QuestAdventure != run) return;
        await Cn115ExplorerClub.SendAsync(c, 0, 40, scene, ct);
        if (!Current() || c.QuestAdventure != run) return;
        await Cn115ExplorerClub.SendAsync(c, 1, 47, [1, .. body.AsSpan(4, 7)], ct);
        if (Current()) await bags.SendBagsAsync(c, character, ct);

        bool Current() => c.Session.Owns(owner) && !c.Disconnected.IsCancellationRequested;
        Task Reject() => Current() ? Cn115ExplorerClub.SendAsync(c, 1, 47, [0, 17, 0], ct) : Task.CompletedTask;
    }

    private PlayerDrop? Reserve(CharacterRecord ch, string receipt, byte[] body, Func<bool> current)
    {
        byte space = body[4];
        ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(5));
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(7));
        if (count is 0 or > int.MaxValue || slot > short.MaxValue ||
            space is not (0 or 1 or 7 or 47 or 48) || (space == 47 && slot >= 200)) return null;
        var address = new ItemAddress(space, (short)slot);
        var source = bags.Items(ch).FirstOrDefault(x => x.Address == address);
        bool shared = space == 0 && slot >= 363 && slot - 363 < SqliteAccountMaterialStore.ItemIds.Count;
        if (shared != (source == null)) return null;
        uint item = source?.Item ?? SqliteAccountMaterialStore.ItemIds[slot - 363];
        var equipment = bags.Equipment(item);
        var record = equipment ?? shop.Stackable(item);
        if (item <= 2 || shared != SqliteAccountMaterialStore.Contains(item) || record == null ||
            record.Sections.TryGetProperty("[do not delete]", out _) ||
            !PvfUpgradeTicket.Values(record, "[attach type]").Any(t => t.ValueKind == JsonValueKind.String && t.GetString() == "[free]"))
            return null;
        if (shared && equipment != null) return null;
        if (source != null)
        {
            if (source.State.Length != 212 || source.State[109] != 0 || Cn110InventorySortLocks.Locked(source.State) ||
                bags.TrainingRestrictions?.Restricts(source, "restrict delete") == true ||
                Cn115ItemExpiration.IsExpired(source.State, equipment == null ? PvfStackableInventoryRules.Read(record).ExpirationLocal : null,
                    DateTimeOffset.UtcNow, bags.ItemsNeverExpire)) return null;
            if (equipment != null)
            {
                if (count != 1 || bags.Rule(item) == null || !bags.CanPlace(ch, source, address)) return null;
            }
            else
            {
                var rule = PvfStackableInventoryRules.Read(record);
                var range = shop.Destination(item, avatarLastSlot: bags.AvatarLastSlot(ch));
                if (source.Sockets.Length != 0 || source.Auxiliary.Length != 0 || rule.Type == "[compass]" ||
                    SqliteAccountCommonItemStore.IsAccountSpace(space) ||
                    !((space == 0 && slot is >= 3 and <= 8 && Cn115StackableSlots.AllowsQuickSlot(rule)) ||
                      (range.Space == space && slot >= range.First && slot <= range.Last))) return null;
            }
        }
        byte[] state = source?.State.ToArray() ?? new byte[212];
        if (shared) BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), item);
        if (equipment == null) BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), count);
        var drop = new PlayerDrop(receipt, new(item, count, state, source?.Sockets.ToArray() ?? [], source?.Auxiliary.ToArray() ?? []));
        return current() && store.ReserveDrop(ch, drop, source, equipment != null) ? drop : null;
    }
}

public sealed partial class Cn115QuestAdventure
{
    private async Task<bool> PickupPlayerDrop(GameConnectionState c, QuestAdventureState run, CharacterRecord character,
        uint key, QuestAdventureState.SceneDrop scene, CancellationToken ct)
    {
        if (_inventory == null || !c.Session.Owns(scene.Owner) || scene.Owner.Character != character.Id || c.QuestAdventure != run) return false;
        if (!run.Loaded || scene.Room != run.Room || scene.Layer != run.Layer || run.Life?.Dead == true)
        {
            await Send(c, 1, 43, DungeonDropCn115.PickupFailure(21), ct);
            return false;
        }
        if (scene.Reply == null)
        {
            if (!_inventory.ReturnPlayerDrop(character, scene.Held, out ushort slot))
            {
                await Send(c, 1, 43, DungeonDropCn115.PickupFailure(4), ct);
                return false;
            }
            scene.Reply = DungeonDropCn115.ItemPickedUp(key, SaturateUInt16(character.Id), slot,
                Convert.FromHexString(_options.OrdinaryItemPickupTrailerHex));
        }
        await Send(c, 0, 39, scene.Reply, ct);
        if (!c.Session.Owns(scene.Owner)) return false;
        await Send(c, 1, 43, Convert.FromHexString("01b2ce8d59400000"), ct);
        if (c.Session.Owns(scene.Owner)) await _inventory.SendBagsAsync(c, character, ct);
        return true;
    }
}
