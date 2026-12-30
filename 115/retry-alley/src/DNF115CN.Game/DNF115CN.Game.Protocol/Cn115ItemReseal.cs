using System.Collections.Generic;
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

/// <summary>Owned equipment reseal or a current-PVF emblem change through C874/S874.</summary>
public sealed class Cn115ItemReseal(SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery)
{
    // The default item-change window and the equipment reseal window both use C874.
    // Resolve their source in the normal bag, never by a caller-supplied recipe or price.
    private const uint ChangeTicket = 490718840;
    private const uint ClearCube = 3037;
    private const string RecipeSha = "be52b67c10e13ec6789e30be4b22ff03d59fbc35a213a2e94949104bce43fc3d";

    private InventoryUseResult ChangeEmblem(CharacterRecord role, string key, byte[] body,
        InventoryItemRecord ticket, InventoryItemRecord target, IReadOnlyList<InventoryItemRecord> rows)
    {
        PvfContentRecord Require(InventoryItemRecord row, string expectedType)
        {
            var definition = delivery.Stackable(row.Item) ?? throw new InvalidDataException("Missing change item");
            var rule = PvfStackableInventoryRules.Read(definition);
            if (rule.Type != expectedType || row.State.Length != 212 || row.Sockets.Length != 0 ||
                row.Auxiliary.Length != 0 || row.Fusion is { Length: > 0 } ||
                BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(2)) != row.Item ||
                BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(6)) == 0 ||
                !inventory.CanUseBagStack(role, row, definition, rule.ExpirationLocal))
                throw new InvalidDataException("Ineligible change input");
            return definition;
        }
        var script = Require(ticket, "[upgrade limit cube]");
        _ = Require(target, "[avatar emblem]");
        if (ticket.Instance == target.Instance || !string.Equals(script.Sha256, RecipeSha, StringComparison.OrdinalIgnoreCase) ||
            PvfUpgradeTicket.Values(script, "[action type]") is not [var action] || action.GetString() != "[limited cube]")
            throw new InvalidDataException("Invalid change recipe");

        uint[] Numbers(string keyName) => PvfUpgradeTicket.Values(script, keyName).Select(x =>
            x.TryGetUInt32(out uint n) ? n : throw new InvalidDataException("Invalid change field")).ToArray();
        var allowed = Numbers("[A condition item]");
        var material = Numbers("[B condition item]");
        var results = Numbers("[result item]");
        if (allowed.Length != 80 || results.Length != 120 || material is not [ClearCube, 10] ||
            !SqliteAccountMaterialStore.Contains(ClearCube))
            throw new InvalidDataException("Unexpected change recipe");
        var pool = new HashSet<uint>();
        int total = 0;
        for (int i = 0; i < results.Length / 3; i++)
        {
            uint item = results[3*i];
            if (!pool.Add(item) || allowed[2*i] != item || allowed[2*i+1] != 1 ||
                results[3*i+1] != 1 || results[3*i+2] != 1000)
                throw new InvalidDataException("Ambiguous change pool");
            total = checked(total + (int)results[3*i+2]);
        }
        if (!pool.Contains(target.Item)) throw new InvalidDataException("Emblem outside change pool");
        uint available = store.PreviewSharedMaterials(role.AccountId).GetValueOrDefault(ClearCube);
        if (available < material[1]) throw new InvalidDataException("Missing clear cubes");

        // [SERVER_POLICY] Draw once from the complete authored pool. The original item may roll again.
        // The purchase-only [need material] is not charged on use. No upgrade progress is involved.
        int draw = Random.Shared.Next(total);
        uint result = 0;
        for (int i = 0; i < results.Length; i += 3)
        {
            draw -= checked((int)results[i+2]);
            if (draw < 0) { result = results[i]; break; }
        }
        if (result == 0 || delivery.Stackable(result) is not {} reward ||
            PvfStackableInventoryRules.Read(reward).Type != "[avatar emblem]")
            throw new InvalidDataException("Invalid change reward");

        // An identical draw is a net-zero change to this exact stack, not a free retry or a second grant.
        byte[] after = target.State.ToArray();
        var plan = new Cn115StackGrantPlanner.Plan([], []);
        if (result != target.Item)
        {
            uint quantity = BinaryPrimitives.ReadUInt32LittleEndian(after.AsSpan(6));
            if (quantity == 1) after = null;
            else BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(6), quantity - 1);
            var projected = rows.Where(r => r.Instance != target.Instance).ToList();
            if (after != null) projected.Add(target with { State = after });
            plan = delivery.Plan(projected, [(result, 1u)]) ?? throw new InvalidDataException("No room for emblem");
        }
        var updates = plan.Updates.Select(x => new EquipmentReplacement(x.Before, x.After)).ToArray();
        return store.EnhanceOnce(role.AccountId, role.Id, key, body, target, after,
            [new EquipmentMaterialConsumption(ticket, 1)], checked((uint)store.Gold(role.AccountId, role.Id)), 0,
            [new EquipmentSharedConsumption(ClearCube, available, material[1])], ItemResealCn115.StackResult(result, 1),
            deliveries: plan.NewItems, replacements: updates)
            ?? throw new InvalidDataException("Change inputs no longer current");
    }

    // [SERVER_POLICY] A valid reseal consumes one matching PVF soul. The pinned
    // equipment sealing flag is byte13, and the reseal-use counter is byte186.
    // Equipment, material and counter snapshots are committed together. No unsupported tail branch is accepted.
    public InventoryUseResult Execute(CharacterRecord role,string key,byte[] body)
    {
        var previous=store.FindUse(role.AccountId,role.Id,key,body);
        if(previous!=null)return previous;
        if(!role.TutorialCompleted || !ItemResealCn115.TryRead(body,out var request) || request is null
            || request.InventorySpace!=0 || !request.IsDefaultMaterialMode || request.InventorySlot==request.MaterialSlot)
            throw new InvalidDataException("Unsupported reseal request");
        var rows=store.List(role.AccountId,role.Id);
        var target=rows.SingleOrDefault(x=>x.Address==new ItemAddress(0,checked((short)request.InventorySlot)))
            ?? throw new InvalidDataException("Owned equipment is missing");
        var ticket = rows.SingleOrDefault(x => x.Address.Space == 0 && x.Address.Slot == request.MaterialSlot && x.Item == ChangeTicket);
        if (ticket != null)
        {
            if (target.Item != request.ItemId) throw new InvalidDataException("Change target mismatch");
            return ChangeEmblem(role, key, body, ticket, target, rows);
        }
        if(target.Item!=request.ItemId || target.State.Length!=212
            || BinaryPrimitives.ReadUInt32LittleEndian(target.State.AsSpan(2))!=target.Item
            || inventory.Equipment(target.Item)==null || inventory.Shape(target.Item)==TownEquipmentCn115.Shape.Avatar
            || target.Sockets.Length!=0 || target.Auxiliary.Length!=0 || target.Fusion is {Length:>0})
            throw new InvalidDataException("Ineligible reseal inventory state");
        var targetPvf=inventory.Equipment(target.Item)!;
        int rarity=PvfAvatarRecastCatalog.Number(targetPvf,"[rarity]");
        uint[] souls=[10100115,10100116,10099773,10099774,10158124,3311,10099775];
        if(rarity<0 || rarity>=souls.Length)throw new InvalidDataException("Unsupported equipment rarity");
        uint soul=souls[rarity];
        _=inventory.Stackable(soul) ?? throw new InvalidDataException("Missing reseal material PVF");
        EquipmentMaterialConsumption[] materials=Array.Empty<EquipmentMaterialConsumption>();
        EquipmentSharedConsumption[] shared=Array.Empty<EquipmentSharedConsumption>();
        if(SqliteAccountMaterialStore.Contains(soul))
        {
            int index=SqliteAccountMaterialStore.ItemIds.ToList().IndexOf(soul);
            if(request.MaterialSlot!=363+index)throw new InvalidDataException("Reseal requires the matching shared material slot");
            uint balance=store.SharedMaterials(role.AccountId).GetValueOrDefault(soul);
            if(balance<1)throw new InvalidDataException("Insufficient reseal soul balance");
            shared=[new(soul,balance,1)];
        }
        else
        {
            var material=rows.SingleOrDefault(x=>x.Address==new ItemAddress(0,checked((short)request.MaterialSlot)))
                ?? throw new InvalidDataException("Reseal material is missing");
            if(material.Item!=soul||material.State.Length!=212||BinaryPrimitives.ReadUInt32LittleEndian(material.State.AsSpan(2))!=soul
                ||BinaryPrimitives.ReadUInt32LittleEndian(material.State.AsSpan(6))<1||material.Sockets.Length!=0||material.Auxiliary.Length!=0)
                throw new InvalidDataException("Invalid reseal consumable");
            materials=[new(material,1)];
        }
        byte count=ItemResealCn115.ReadCounter(target.State);
        bool sealable = PvfUpgradeTicket.Values(targetPvf,"[attach type]").Any(v=>v.ValueKind==System.Text.Json.JsonValueKind.String && v.GetString()=="[sealing]");
        if(!sealable || target.State[13]!=0)throw new InvalidDataException("Equipment must be unsealed and resealable");
        int equipmentLevel=PvfAvatarRecastCatalog.Number(targetPvf,"[minimum level]");
        if(equipmentLevel<1 || equipmentLevel>115 || count >= (equipmentLevel <= 85 ? 7 : 4))throw new InvalidDataException("Single-player reseal limit reached");
        byte next=checked((byte)(count+1));
        byte[] updated=ItemResealCn115.ApplyCounter(target.State,next);
        updated[13]=1;
        return store.EnhanceOnce(role.AccountId,role.Id,key,body,target,updated,
            materials,checked((uint)store.Gold(role.AccountId,role.Id)),0,
            shared,ItemResealCn115.ItemResult(0,request.InventorySlot,next))
            ?? throw new InvalidDataException("Reseal inventory changed before commit");
    }

}

public sealed class Cn115ItemResealHandler(ICharacterStore characters,Cn115Inventory inventory,Cn115ItemReseal service,IProtocolLog log):IGameMessageHandler
{
    public byte Category=>1;
    public ushort OpCode=>874;
    private readonly string instance=Guid.NewGuid().ToString("N");
    public async Task HandleAsync(GameConnectionState connection,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        if(connection.Session.State!=SessionState.CharacterSelected || connection.Cn115KeyMaterial is not {Length:334} keys
            || connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long id
            || characters.Find(account,id) is not {} role)return;
        byte[] reply;
        try
        {
            if(!ItemResealCn115.IsValidRequestFrame(frame.Span) || !connection.QuestTownId.HasValue || connection.QuestAdventure!=null
                || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
                throw new InvalidDataException("Reseal requires town and the pinned frame size");
            var body=Cn115PacketCipher.Transform(keys,OpCode,frame.Span[13..],encrypt:false);
            ushort seq=BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
            var result=service.Execute(role,$"reseal:{instance}:{connection.ConnectionId}:{seq}",body);
            reply=result.Response;
            log.Write(ProtocolLogLevel.Info,"RESEAL",$"[SERVER_POLICY] character={id} result={(reply.Length == 10 ? "emblem" : "reseal")} replay={result.Replayed}",connection.ConnectionId);
        }
        catch(Exception ex)when(ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {reply=ItemResealCn115.GenericFailure();log.Write(ProtocolLogLevel.Warn,"RESEAL","Not applied: "+ex.Message,connection.ConnectionId);}
        await connection.Sink.SendAsync(GamePacketCn115.Seal(1,OpCode,Cn115PacketCipher.Transform(keys,OpCode,reply,encrypt:true)),"CN115 reseal result",ct);
        await inventory.SendBagsAsync(connection,role,ct);
    }
}
