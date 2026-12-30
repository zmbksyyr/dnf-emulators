#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// The converter tables are text scripts. Read the PVF, not a copied or manually enumerated option pool.
internal sealed class RaidOptionRules
{
    internal HashSet<uint> Outputs { get; }
    internal Dictionary<uint,uint> Price { get; }
    internal Dictionary<ushort,ushort> Upgrades { get; }
    internal HashSet<uint> Cubes { get; }
    internal uint[] Ozma { get; }
    private static string Block(string source, string name)
    {
        string start = "[" + name + "]", end = "[/" + name + "]";
        int a = source.IndexOf(start, StringComparison.OrdinalIgnoreCase);
        int b = source.IndexOf(end, StringComparison.OrdinalIgnoreCase);
        if (a < 0 || b <= a + start.Length || source.LastIndexOf(start, StringComparison.OrdinalIgnoreCase) != a)
            throw new InvalidDataException("Missing or ambiguous PVF field: " + name);
        return source[(a + start.Length)..b];
    }
    private static uint[] Numbers(string block)
    {
        var fields = block.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length == 0 || fields.Length > 1024) throw new InvalidDataException("Invalid raid table size");
        return fields.Select(s => uint.TryParse(s, out uint n) && n > 0 ? n : throw new InvalidDataException("Invalid raid field")).ToArray();
    }
    private static Dictionary<uint,uint> Pairs(string block)
    {
        var values = Numbers(block);
        if (values.Length % 2 != 0) throw new InvalidDataException("Incomplete raid table");
        return values.Chunk(2).ToDictionary(pair => pair[0], pair => pair[1]);
    }
    internal RaidOptionRules(PvfContentSource pvf)
    {
        string Text(string path) => Regex.Replace(pvf.ReadText(path).TrimStart('\ufeff').TrimEnd('\0'), "//[^\\r\\n]*", "");
        var group = Block(Text("etc/epicitemconverterozmaver.cos"), "group");
        Ozma = Numbers(Block(group, "item list"));
        if (!Regex.IsMatch(group, @"\[index\]\s+3\s") || !Regex.IsMatch(group, @"\[material count\]\s+3\s")
            || !group.Contains("`stackable`",StringComparison.OrdinalIgnoreCase) || Ozma.Distinct().Count() != 3 || Ozma.Length != 3)
            throw new InvalidDataException("Unsupported Ozma conversion table");
        string data = Text("etc/customability/bakalsraid/bakalsraidweapon.cos");
        Outputs = Pairs(Block(data,"output")).Values.ToHashSet();
        Price = Pairs(Block(Block(data,"change option ability"),"material"));
        Upgrades = Pairs(Block(data,"upgrade matching option")).ToDictionary(k => checked((ushort)k.Key), k => checked((ushort)k.Value));
        Cubes = Numbers(Regex.Match(data, @"\[upgrade option cube index\]([^\r\n]+)").Groups[1].Value).ToHashSet();
        if (Upgrades.Count != 80 || Upgrades.Values.Distinct().Count()!=Upgrades.Count || Upgrades.Keys.Intersect(Upgrades.Values).Any()
            || Price.Count != 3 || Cubes.Count == 0 || Outputs.Count == 0)
            throw new InvalidDataException("Inconsistent Bakal tables");
    }
}

public sealed class Cn115RaidOptionWindows(SqliteInventoryStore store, SqliteCashShopStore cash, Cn115Inventory inventory,
    Cn115ShopInventory delivery, PvfContentSource pvf)
{
    private readonly Lazy<RaidOptionRules> catalog = new(() => new RaidOptionRules(pvf));
    private static ushort Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    private static uint Number(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    private static bool Plain(InventoryItemRecord item) => item.State.Length == 212 && Number(item.State, 2) == item.Item
        && item.Sockets.Length == 0 && item.Auxiliary.Length == 0 && item.Fusion is not { Length: > 0 };
    private bool Usable(InventoryItemRecord item)
    {
        if (!Plain(item) || Number(item.State,6) == 0 || delivery.Stackable(item.Item) is not { } script) return false;
        var rule = PvfStackableInventoryRules.Read(script);
        return Cn115MaterialInventory.CanConsume(item, rule)
            && !Cn115ItemExpiration.IsExpired(item.State, rule.ExpirationLocal, DateTimeOffset.UtcNow, inventory.ItemsNeverExpire);
    }
    private static InventoryItemRecord At(IEnumerable<InventoryItemRecord> rows, ushort slot) =>
        rows.SingleOrDefault(item => item.Address == new ItemAddress(0,checked((short)slot)))
            ?? throw new InvalidDataException("Missing owned inventory slot");
    private static void Confirm(CashShopResult result)
    {
        if (result.Status is not (CashShopStatus.Applied or CashShopStatus.Replayed))
            throw new InvalidDataException("Raid transaction was not committed");
    }
    private void Purchase(CharacterRecord role, string key, byte[] body, uint output, uint count,
        PurchaseMaterials materials, IReadOnlyList<InventoryItemRecord> remaining, Action current)
    {
        var plan = delivery.Plan(remaining, [(output,count)]) ?? throw new InvalidDataException("No destination slot");
        if (plan.NewItems.Length + plan.Updates.Length == 0) throw new InvalidDataException("Empty raid delivery");
        Confirm(cash.Purchase(role.AccountId,role.Id,key,output,0,plan.NewItems,stackUpdates:plan.Updates,
            requestIdentity:body,materials:materials,ensureCurrentSelection:current));
    }
    // [SERVER_POLICY] Three explicitly selected stacks, one unit per slot. Index is zero based. Do not
    // consume the selected output type as input or admit a non-converter stack from a neighboring slot.
    private byte[] Ozma(CharacterRecord role, string key, byte[] body, Action current)
    {
        if (!RawTransfer1903Cn115.TryRead(body,out var r) || r is null || r.Raw0 != 0 || r.Raw7 != 0 || r.Raw11 >= 3)
            throw new InvalidDataException("Invalid Ozma selection");
        ushort[] slots = [r.Raw1,r.Raw3,r.Raw5];
        if (slots.Distinct().Count() != 3) throw new InvalidDataException("Repeated conversion stack");
        var rules = catalog.Value;
        uint output = rules.Ozma[r.Raw11];
        byte[] reply = [1,0,0,0,0,0,0,3];
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(1),r.Raw11);
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(3),output);
        if (cash.FindPurchase(role.AccountId,role.Id,key,body) is { } saved) { Confirm(saved); return reply; }
        var rows = inventory.MaterialItems(role);
        var costs = new List<InventoryConsumption>();
        foreach (var slot in slots)
        {
            var item = At(rows,slot);
            if (item.Item == output || !rules.Ozma.Contains(item.Item) || !Usable(item))
                throw new InvalidDataException("Invalid Ozma ingredient");
            var remaining = item.State.ToArray();
            uint count = Number(remaining,6)-1;
            BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6),count);
            costs.Add(new InventoryConsumption(item,count == 0 ? null : remaining));
        }
        // Do not reuse a partially consumed source for a delivery.
        Purchase(role,key,body,output,1,new PurchaseMaterials(costs,[]),rows,current);
        return reply;
    }
    // [SERVER_POLICY] Only the pinned Delezie material offer, at its PVF price. No currency conversion,
    // weapon generation, or exchange of a different item with the same [need material] shape.
    private byte[] Exchange(CharacterRecord role, string key, byte[] body, Action current)
    {
        if (!DelezieWeaponMaterialExchangeCn115.TryRead(body,out var r) || r is null || r.RawWord0 != 10413525
            || r.RawWord1 != 10413524 || r.RawWord2 is 0 or > 100) throw new InvalidDataException("Unsupported Delezie exchange");
        if (cash.FindPurchase(role.AccountId,role.Id,key,body) is { } saved) { Confirm(saved); return [1]; }
        var source = delivery.Stackable(r.RawWord0);
        var target = delivery.Stackable(r.RawWord1);
        if (source == null || target == null || PvfStackableInventoryRules.Read(source).Type != "[material]"
            || PvfStackableInventoryRules.Read(target).Type != "[material]") throw new InvalidDataException("Invalid Delezie material");
        var price = Cn115NpcPurchase.MaterialCosts(target,r.RawWord2);
        if (price is not { Count:1 } || price.GetValueOrDefault(r.RawWord0) != r.RawWord2)
            throw new InvalidDataException("Mismatched Delezie price");
        var payment = Cn115NpcPurchase.Plan(target,r.RawWord2,inventory.MaterialItems(role),inventory.SharedMaterials(role),delivery,inventory.ItemsNeverExpire);
        if (payment.Gold != 0 || payment.Materials == null || payment.Limit != null) throw new InvalidDataException("Invalid payment");
        Purchase(role,key,body,r.RawWord1,r.RawWord2,payment.Materials,payment.Remaining,current);
        return [1];
    }
    private List<EquipmentMaterialConsumption> Costs(IReadOnlyList<InventoryItemRecord> items, IReadOnlyDictionary<uint,uint> price)
    {
        var result = new List<EquipmentMaterialConsumption>();
        foreach (var (id,count) in price)
        {
            uint left = count;
            foreach (var row in items.Where(i => i.Item == id).OrderBy(i => i.Address.Space).ThenBy(i => i.Address.Slot))
            {
                if (!Usable(row)) continue;
                uint used = Math.Min(left,Number(row.State,6));
                result.Add(new EquipmentMaterialConsumption(row,used));
                left -= used;
                if (left == 0) break;
            }
            if (left != 0) throw new InvalidDataException("Insufficient Bakal materials");
        }
        return result;
    }
    private byte[] Bakal(ushort op, CharacterRecord role, string key, byte[] body, Action current)
    {
        if (store.FindUse(role.AccountId,role.Id,key,body) is { } saved) return saved.Response;
        var rules = catalog.Value;
        var rows = inventory.MaterialItems(role);
        var target = At(rows,op == 1904 ? Word(body,2) : Word(body,1));
        if (!rules.Outputs.Contains(target.Item) || !Plain(target) || target.Address.Slot < 9 || target.State[10] != 0
            || target.State[13] != 0 || inventory.Equipment(target.Item) is not { } script
            || role.Level < PvfAvatarRecastCatalog.Number(script,"[minimum level]")
            || Cn115ItemExpiration.IsExpired(target.State,null,DateTimeOffset.UtcNow,inventory.ItemsNeverExpire))
            throw new InvalidDataException("Unsupported Bakal item or level");
        inventory.TrainingRestrictions?.RequireAllowed(target,"restrict change option");
        ushort first = Word(target.State,154), second = Word(target.State,156);
        var updated = target.State.ToArray();
        List<EquipmentMaterialConsumption> costs;
        byte[] reply;
        if (op == 1904)
        {
            // [SERVER_POLICY] Two distinct base options; reject unknown list, tail and upgraded item variants.
            if (!RawBuffer1904Cn115.TryRead(body,out var values) || values == null || Word(values,0) != 513
                || values.AsSpan(4,8).ContainsAnyExcept((byte)0) || values.AsSpan(20,312).ContainsAnyExcept((byte)0)
                || Word(values,332) != 0 || values[334] != 0) throw new InvalidDataException("Invalid Bakal list");
            ushort a = checked((ushort)Number(values,12)), b = checked((ushort)Number(values,16));
            if (a == b || !rules.Upgrades.ContainsKey(a) || !rules.Upgrades.ContainsKey(b)
                || (first != 0 && !rules.Upgrades.ContainsKey(first)) || (second != 0 && !rules.Upgrades.ContainsKey(second))
                || (first == a && second == b)) throw new InvalidDataException("Invalid, identical or upgraded options");
            costs = Costs(rows,rules.Price);
            BinaryPrimitives.WriteUInt16LittleEndian(updated.AsSpan(154),a);
            BinaryPrimitives.WriteUInt16LittleEndian(updated.AsSpan(156),b);
            reply = [1,1,2,0,0,0,0];
            BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(3),target.Item);
        }
        else
        {
            // [SERVER_POLICY] Upgrade the first eligible base option using one confirmed cube.
            if (!BakalWeaponOptionCubeRequestCn115.TryRead(body,out var cube) || cube is null || cube.Raw0 != 0
                || cube.Raw7 != 0 || !rules.Cubes.Contains(cube.Raw3) || first == 0 || second == 0 || first == second)
                throw new InvalidDataException("Invalid Bakal cube request");
            int offset = rules.Upgrades.ContainsKey(first) ? 154 : 156;
            if ((!rules.Upgrades.ContainsKey(first) && !rules.Upgrades.ContainsValue(first))
                || (!rules.Upgrades.ContainsKey(second) && !rules.Upgrades.ContainsValue(second))
                || !rules.Upgrades.TryGetValue(Word(updated,offset),out ushort upgraded) || upgraded == first || upgraded == second)
                throw new InvalidDataException("No eligible Bakal upgrade");
            costs = Costs(rows,new Dictionary<uint,uint> { [cube.Raw3] = 1 });
            BinaryPrimitives.WriteUInt16LittleEndian(updated.AsSpan(offset),upgraded);
            reply = [1];
        }
        current();
        return (store.EnhanceOnceValidated(current,role.AccountId,role.Id,key,body,target,updated,costs,
            checked((uint)store.Gold(role.AccountId,role.Id)),0,[],reply,ensureCurrentSelection:current)
            ?? throw new InvalidDataException("Bakal target or payment changed")).Response;
    }
    internal byte[] Apply(ushort op, CharacterRecord role, string key, byte[] body, Action current) => op switch
    {
        1903 => Ozma(role,key,body,current),
        2363 => Exchange(role,key,body,current),
        1904 or 2093 => Bakal(op,role,key,body,current),
        _ => throw new InvalidDataException("Unknown option operation")
    };
}

public sealed class Cn115RaidOptionHandler(ushort op, ICharacterStore characters, Cn115Inventory inventory,
    Cn115RaidOptionWindows service, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode { get; } = op is 1903 or 1904 or 2093 or 2363 ? op : throw new ArgumentOutOfRangeException(nameof(op));
    private readonly string instance = Guid.NewGuid().ToString("N");
    private bool Valid(ReadOnlySpan<byte> f) => OpCode switch
    {
        1903 => RawTransfer1903Cn115.IsValidRequestFrame(f),
        1904 => RawBuffer1904Cn115.IsValidRequestFrame(f),
        2093 => BakalWeaponOptionCubeRequestCn115.IsValidRequestFrame(f),
        2363 => DelezieWeaponMaterialExchangeCn115.IsValidRequestFrame(f),
        _ => false
    };
    public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (c.Session.State != SessionState.CharacterSelected || c.Cn115KeyMaterial is not { Length:334 } keys
            || c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long id
            || characters.Find(account,id) is not { } role) return;
        bool Current() => !ct.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected
            && c.Session.SelectedCharacterId == id && c.Session.AccountId == account && ReferenceEquals(c.Cn115KeyMaterial,keys);
        void Check() { if (!Current()) throw new InvalidDataException("Stale selection"); }
        byte[] reply;
        try
        {
            if (!Valid(frame.Span) || !role.TutorialCompleted || role.IsOdyssey || !c.QuestTownId.HasValue || c.QuestAdventure != null
                || c.QuestDungeonMenu || (c.SceneEntrySent && !c.TutorialReturnSent)) throw new InvalidDataException("Town required");
            var body = Cn115PacketCipher.Transform(keys,OpCode,frame.Span[13..],encrypt:false);
            Check();
            ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
            reply = service.Apply(OpCode,role,$"raid-window:{OpCode}:{instance}:{c.ConnectionId}:{seq}",body,Check);
            log.Write(ProtocolLogLevel.Info,"RAIDWINDOW",$"[SERVER_POLICY] op={OpCode} role={id} applied or replayed",c.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            log.Write(ProtocolLogLevel.Warn,"RAIDWINDOW",$"op={OpCode} not applied: {ex.Message}",c.ConnectionId);
            reply = OpCode == 1904 ? [0,17,0,0,0,0,0,0,0] : [0,1,0];
        }
        if (!Current()) return;
        await c.Sink.SendAsync(GamePacketCn115.Seal(1,OpCode,Cn115PacketCipher.Transform(keys,OpCode,reply,encrypt:true)),"CN115 raid option result",ct);
        if (reply[0] == 1 && Current()) await inventory.SendBagsAsync(c,role,ct,Current);
    }
}
