using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// Npc is the legacy serialized name of the native repair-item inventory source.
// Ordinary ItemShop repair uses FFFF; positive values are not NPC identities.
public sealed record LocalEquipmentRepairCommand(ushort Seq,byte List,ushort Slot,ushort Npc,ushort Mode,byte Quick)
    : LocalCommerceCommand(Seq);
public sealed record LocalEquipmentRepairDefinition(uint TemplateId,string ResourceHash,int Grade,int RepairPrice,
    ushort MaximumDurability,float CostRate)
{
    public bool SupportsCrafted {get;init;}
    /// <summary>传承等成长装备：品级和修理价随角色等级从 Growth 线性涨到主字段的值。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalEquipmentRepairGrowth? Growth {get;init;}
    public LocalEquipmentRepairDefinition At(int level)
    {
        if(Growth is not {} g)return this;
        int Value(int low,int high)=>level>=g.MaximumLevel?high:level<=g.MinimumLevel?low
            :checked((int)(low+(long)(high-low)*(level-g.MinimumLevel)/(g.MaximumLevel-g.MinimumLevel)));
        return this with {Grade=Value(g.Grade,Grade),RepairPrice=Value(g.RepairPrice,RepairPrice),Growth=null};
    }
}
public sealed record LocalEquipmentRepairGrowth(int MinimumLevel,int MaximumLevel,int Grade,int RepairPrice);
public sealed record LocalEquipmentRepairLine(Guid InstanceId,ushort PreviousDurability,LocalEquipmentRepairDefinition Definition);
public sealed record LocalRepairToolSource(Guid InstanceId,uint TemplateId,Guid RunId,uint Dungeon);
public sealed record LocalDungeonRepairSource(Guid RunId,uint Dungeon,ushort Mode,string AdmissionHash,string SceneHash,
    uint Generation,byte X,byte Y,uint Merchant,string RescueDeathKey);
public sealed record LocalEquipmentRepairInput(LocalEquipmentRepairCommand Request,ImmutableArray<LocalEquipmentRepairLine> Items)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonRepairSource? DungeonSource {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalRepairToolSource? Tool {get;init;}
}
public sealed record LocalEquipmentRepairResult(long GoldCost);

public static class LocalEquipmentRepairRules
{
    private const string Prefix="equipment-repair:";
    public const uint RepairTool=10162253,LostLandTool=10093456,LostLandDungeon=4000;
    /// <summary>紧急修理：没有 NPC，城镇和副本房间都能用，按 [quick repair cost rate] 加价。</summary>
    public static bool IsEmergency(LocalCommerceCommand command)=>command is LocalEquipmentRepairCommand {Quick:1,Npc:ushort.MaxValue};
    // 客户端的紧急修理窗口只统计身上装备和快捷栏 3～8 格，费用也只算这些。
    private static bool InScope(LocalEquipmentRepairCommand request,LocalItemAsset row)=>row.Template.Kind!=LocalItemKind.Stackable
        && row.Location is 0 or 3 && (request.Slot!=ushort.MaxValue?row.Location==request.List && row.Slot==request.Slot
            :request.Quick==0 || row.Location==3 || row.Slot<9);
    private static int QuickPercent(LocalEquipmentRepairCommand request,ILocalCommerceCatalog catalog)=>request.Quick==0?0
        :catalog.QuickRepairPercent is >0 and var percent?percent:throw new InvalidDataException("Emergency repair rate is unavailable");
    public static uint Cost(LocalEquipmentRepairDefinition definition,ushort current,int quickPercent=0)
    {
        if(definition.TemplateId is 0 or uint.MaxValue || definition.ResourceHash is not {Length:64} || !definition.ResourceHash.All(Uri.IsHexDigit)
            || definition.Grade is <0 or >255 || definition.RepairPrice<0 || definition.MaximumDurability==0
            || current>definition.MaximumDurability || !float.IsFinite(definition.CostRate) || definition.CostRate is <=0 or >1)
            throw new InvalidDataException("Equipment repair resource fields are invalid");
        if(current==definition.MaximumDurability)return 0;
        // Native 0532AE90: integer division first; preserve each scalar-float
        // operation and the final +0.5/truncation, rather than decimal/ceiling.
        int value=checked(definition.RepairPrice*(definition.Grade+5))/10;
        float cost=value*definition.CostRate;
        cost/=definition.MaximumDurability;
        cost*=definition.MaximumDurability-current;
        if(quickPercent>0)cost=cost*quickPercent*0.01f;
        cost+=0.5f;
        if(!float.IsFinite(cost) || cost>=int.MaxValue)throw new InvalidDataException("Equipment repair cost exceeds native range");
        return checked((uint)cost);
    }
    public static void RequireRequest(LocalEquipmentRepairCommand request)
    {
        if(request.List is not (0 or 3) || request.Mode!=0 || request.Quick>1 || request.Quick==1 && request.Npc!=ushort.MaxValue
            || request.Slot==ushort.MaxValue && (request.List!=0 || request.Npc!=ushort.MaxValue)
            || request.Npc!=ushort.MaxValue && (request.Npc<3 || request.List==0 && request.Slot==request.Npc))
            throw new InvalidDataException("Invalid equipment repair target or source slot");
    }
    private static LocalAssetsSnapshot Payment(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentRepairCommand request,ILocalCommerceCatalog catalog,out LocalRepairToolSource? tool)
    {
        RequireRequest(request);
        if(catalog is LocalRepairToolCatalog scope)
            return scope.Consume(account,before,request,out tool);
        if(request.Npc!=ushort.MaxValue)throw new InvalidDataException("Repair tool requires its own scene and inventory proof");
        // 紧急修理的场景由执行器核对，不需要商店 NPC。
        if(request.Quick==0)catalog.RequireRepair(account.Selected!,request.Npc);
        tool=null;
        return before;
    }
    private static bool Ordinary(LocalItemAsset row)
    {
        var withoutSeal=row with {Attributes=row.Attributes with {MagicSeal=null}};
        return LocalItemRules.OrdinaryNew(withoutSeal) || LocalEquipmentCraftRules.Ordinary(withoutSeal);
    }
    private static void RequireSource(LocalItemAsset row,LocalAssetsSnapshot assets)
    {
        // 修理只改耐久，其余字段由事务逐项核对不变，所以不再检查附魔、增幅、加锁等“形状”。
        // A21 迁移来的装备附魔只写在属性里、原始字节为 0，按形状检查会全部修不了。
        if(row.Template.Kind==LocalItemKind.Stackable || row.Location is not (0 or 3)
            || row.Location==0 && row.Slot>LocalItemRules.BagLastSlot(row,assets))
            throw new InvalidDataException("Equipment repair requires worn or bag equipment");
    }
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEquipmentRepairCommand request,
        ILocalCommerceCatalog catalog)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        RequireCharacter(account);
        var paid=Payment(account,before,request,catalog,out var tool);
        int quickPercent=QuickPercent(request,catalog);
        var candidates=LocalItemRules.All(before).Where(row=>InScope(request,row)).ToArray();
        if(request.Slot!=ushort.MaxValue && candidates.Length!=1)throw new InvalidDataException("Equipment repair slot is empty");
        var lines=ImmutableArray.CreateBuilder<LocalEquipmentRepairLine>();long total=0;
        foreach(var row in candidates.Where(row=>row.Attributes.Durability<row.Template.MaximumDurability))
        {
            // 全部修理时，资源没有修理价的装备跳过，不连累其他装备。
            if(request.Slot==ushort.MaxValue && catalog.FindRepair(row.Template.TemplateId) is null)continue;
            RequireSource(row,before);
            var definition=catalog.FindRepair(row.Template.TemplateId)??throw new InvalidDataException("Equipment repair definition is unavailable");
            if(!Ordinary(row) && !definition.SupportsCrafted)
                throw new InvalidDataException("Modified equipment repair requires verified resource multipliers");
            if(definition.TemplateId!=row.Template.TemplateId || definition.ResourceHash!=row.Template.ResourceHash
                || definition.MaximumDurability!=row.Template.MaximumDurability)
                throw new InvalidDataException("Equipment repair resource differs from the saved instance");
            if(tool is null)total=checked(total+Cost(definition.At(account.Selected!.Level),row.Attributes.Durability,quickPercent));
            lines.Add(new(row.InstanceId,row.Attributes.Durability,definition));
        }
        if(total>before.Gold)throw new InvalidDataException("Insufficient gold for equipment repair");
        if(lines.Count==0)
        {
            if(tool is not null)throw new InvalidDataException("A repair tool requires damaged equipment");
            return before;
        }
        var ids=lines.Select(line=>line.InstanceId).ToHashSet();
        var next=LocalItemRules.WithItems(paid,LocalItemRules.All(paid).Select(row=>ids.Contains(row.InstanceId)
            ?row with {Attributes=row.Attributes with {Durability=row.Template.MaximumDurability}}:row)) with {Gold=before.Gold-total};
        string key=Key(before);
        next=next with {Receipts=next.Receipts.Add(key,new(key,JsonSerializer.Serialize(new LocalEquipmentRepairInput(request,lines.ToImmutable())
            {DungeonSource=catalog.DungeonRepairSource,Tool=tool}),
            JsonSerializer.Serialize(new LocalEquipmentRepairResult(total))))};
        _=ValidateTransition(account,before,account.Selected!,next,catalog);return next;
    }
    private static string Key(LocalAssetsSnapshot before)=>$"{Prefix}{before.CharacterId}:{checked(before.Revision+1)}";
    private static void RequireCharacter(LocalAccountSnapshot account)
    {
        if(account.Phase!=LocalEntryPhase.TownReady || account.Selected is not {} character
            || !character.Gameplay.Initialized || character.Gameplay.Progression.Hp==0)
            throw new InvalidDataException("Equipment repair requires a living initialized ready character");
    }
    // A narrow exception to frozen attributes: every repaired UID and exact
    // debit is proved by a permanent receipt in the same asset transaction.
    public static ImmutableHashSet<Guid> ValidateTransition(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,ILocalCommerceCatalog? catalog=null)
    {
        var additions=next.Receipts.Where(pair=>pair.Key.StartsWith(Prefix,StringComparison.Ordinal) && !before.Receipts.ContainsKey(pair.Key)).ToArray();
        if(additions.Length==0)return [];
        RequireCharacter(account);
        if(catalog is null)throw new InvalidDataException("Equipment repair requires the dedicated catalog-revalidated write entry");
        if(additions.Length!=1 || additions[0].Key!=Key(before) || additions[0].Value.Key!=additions[0].Key
            || additions[0].Value.Input.Length>65536 || additions[0].Value.Result.Length>65536)
            throw new InvalidDataException("Equipment repair receipt identity is invalid");
        LocalEquipmentRepairInput input;LocalEquipmentRepairResult result;
        try
        {
            input=JsonSerializer.Deserialize<LocalEquipmentRepairInput>(additions[0].Value.Input)
                ??throw new JsonException();
            result=JsonSerializer.Deserialize<LocalEquipmentRepairResult>(additions[0].Value.Result)
                ??throw new JsonException();
        }
        catch(JsonException error){throw new InvalidDataException("Equipment repair receipt payload is invalid",error);}
        if(input.Request is null)throw new InvalidDataException("Equipment repair receipt request is missing");
        var paid=Payment(account,before,input.Request,catalog,out var tool);
        if(input.DungeonSource!=catalog.DungeonRepairSource || input.Tool!=tool)
            throw new InvalidDataException("Equipment repair receipt differs from its qualified source");
        if(input.Items.IsDefaultOrEmpty || input.Items.Length>128 || input.Items.Any(line=>line is null || line.Definition is null)
            || input.Items.Select(line=>line.InstanceId).Distinct().Count()!=input.Items.Length)
            throw new InvalidDataException("Equipment repair receipt targets are invalid");
        var previous=LocalItemRules.All(before).ToDictionary(row=>row.InstanceId);var actual=LocalItemRules.All(next).ToDictionary(row=>row.InstanceId);
        int quickPercent=QuickPercent(input.Request,catalog);
        if(input.Request.Slot==ushort.MaxValue && !previous.Values.Where(row=>InScope(input.Request,row) && row.Attributes.Durability<row.Template.MaximumDurability
                && catalog.FindRepair(row.Template.TemplateId) is not null)
                .Select(row=>row.InstanceId).ToHashSet().SetEquals(input.Items.Select(line=>line.InstanceId)))
            throw new InvalidDataException("Full equipment repair must cover the entire damaged inventory and worn set");
        long total=0;
        foreach(var line in input.Items)
        {
            if(!previous.TryGetValue(line.InstanceId,out var old) || !actual.TryGetValue(line.InstanceId,out var row))
                throw new InvalidDataException("Equipment repair cannot create or remove an instance");
            RequireSource(old,before);
            if(catalog.FindRepair(old.Template.TemplateId)!=line.Definition)
                throw new InvalidDataException("Equipment repair quote differs from the prepared resource catalog");
            if(!Ordinary(old) && !line.Definition.SupportsCrafted)
                throw new InvalidDataException("Modified equipment repair multipliers are unavailable");
            if(old.Attributes.Durability!=line.PreviousDurability || old.Attributes.Durability>=old.Template.MaximumDurability
                || line.Definition.TemplateId!=old.Template.TemplateId || line.Definition.ResourceHash!=old.Template.ResourceHash
                || line.Definition.MaximumDurability!=old.Template.MaximumDurability
                || input.Request.Slot!=ushort.MaxValue && (input.Items.Length!=1 || old.Location!=input.Request.List || old.Slot!=input.Request.Slot)
                || !LocalItemRules.Same(old,row with {Attributes=row.Attributes with {Durability=old.Attributes.Durability}})
                || row.Attributes.Durability!=old.Template.MaximumDurability)
                throw new InvalidDataException("Equipment repair changed an unrelated instance field");
            if(tool is null)total=checked(total+Cost(line.Definition.At(account.Selected!.Level),line.PreviousDurability,quickPercent));
        }
        var restored=LocalItemRules.WithItems(next,actual.Values.Select(row=>previous.TryGetValue(row.InstanceId,out var old)
            ?row with {Attributes=row.Attributes with {Durability=old.Attributes.Durability}}:row)) with
            {Gold=before.Gold,Receipts=next.Receipts.Remove(additions[0].Key)};
        if(total!=result.GoldCost || total>before.Gold || next.Gold!=before.Gold-total || character!=account.Selected
            || !LocalItemRules.SameAssets(paid,restored))
            throw new InvalidDataException("Equipment repair must preserve all other assets and charge the exact frozen cost");
        return input.Items.Select(line=>line.InstanceId).ToImmutableHashSet();
    }
}
