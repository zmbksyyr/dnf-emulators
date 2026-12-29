#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;
using Recipe=DNF115CN.Game.Protocol.Cn115AncientEvolution.Recipe;
namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY] The twelve fully specified source items are level 65. Only
// structurally equivalent, otherwise unlevelled, 3290 -> level 70 links inherit 65.
// Do not infer an item ID by arithmetic, infer eligibility from a translated name,
// or give an implicit minimum level to other equipment.
public static class Cn115ChronicleSources
{
    public sealed record Edge(PvfEquipmentRules.Rule Source,uint Target,uint Cost);
    private static JsonElement[] Field(PvfContentRecord row,string name)=>PvfUpgradeTicket.Values(row,"["+name+"]");
    private static bool Value(PvfContentRecord row,string name,int expected)=>
        Field(row,name) is [var x] && x.ValueKind==JsonValueKind.Number && x.TryGetInt32(out var n)&&n==expected;
    public static Edge? Read(PvfContentStore items,PvfContentRecord row)
    {
        if(row.Id is <100000 or >830031 || row.Sections.TryGetProperty("[minimum level]",out _) ||
            !row.Sections.TryGetProperty("[emancipate]",out _) || row.Sections.TryGetProperty("[equipment grow]",out _) ||
            row.Sections.TryGetProperty("[maximum level]",out _) || row.Sections.TryGetProperty("[correction equipped level]",out _) ||
            items.Runtime?.Source is not {} pvf || pvf.Fingerprint!=Cn115LocalActivityCalendar.Baseline)return null;
        if(!Value(row,"rarity",5) || !(Value(row,"grade",53)||Value(row,"grade",58)||Value(row,"grade",59)))return null;
        var tokens=pvf.Read(row.Path).ToArray();int first=Array.FindIndex(tokens,q=>q.Label=="emancipate");
        if(first<0 || tokens.Count(q=>q.Label=="emancipate")!=1 || tokens.Count(q=>q.Label=="/emancipate")!=1)return null;
        int stop=Array.FindIndex(tokens,first+1,q=>q.Label=="/emancipate");if(stop<=first)return null;
        var body=tokens[(first+1)..stop];
        if(body.Length!=10 || body[0].Label!="input" || !body[1].IsInteger || body[1].Bits!=3290 || !body[2].IsInteger ||
            body[3].Label!="/input" || body[4].Label!="output" || !body[5].IsInteger || body[5].Bits<=0 || body[5].Bits==row.Id ||
            !body[6].IsInteger || body[6].Bits!=1 || body[7].Label!="/output" || body[8].Label!="emancipate explain" || body[9].Label!=null)return null;
        int cost=body[2].Bits;uint id=(uint)body[5].Bits;
        if(items.FindEquipment(id) is not {} to || !Value(to,"rarity",5) || !(Value(to,"grade",72)||Value(to,"grade",73)) ||
            PvfEquipmentRules.Read(to) is not {MinimumLevel:70,EquippedLevelCorrection:0} target)return null;
        var type=Field(row,"equipment type");var other=Field(to,"equipment type");
        if(type.Length!=2 || other.Length!=2 || type[0].GetString()!=target.Type || !type[1].TryGetInt32(out var subtype) ||
            !other[1].TryGetInt32(out var targetSubtype) || subtype!=targetSubtype ||
            !Field(row,"usable job").Select(x=>x.GetString()).SequenceEqual(target.Jobs) ||
            Field(row,"attach type") is not [var srcAttach] || Field(to,"attach type") is not [var dstAttach] ||
            srcAttach.GetString()!="[trade]" || dstAttach.GetString()!="[trade]")return null;
        bool accessory=target.Type is "[amulet]" or "[ring]" or "[wrist]";
        if(target.Type=="[weapon]" ? cost is not (30 or 40 or 55) :
           cost is not (25 or 35 or 50) || !accessory && target.Type is not ("[coat]" or "[pants]" or "[waist]" or "[shoes]" or "[shoulder]"))return null;
        if(accessory ? target.Durability!=null || row.Sections.TryGetProperty("[durability]",out _) :
            target.Durability is not >0 || !Value(row,"durability",target.Durability.Value))return null;
        return new(target with {MinimumLevel=65,Jobs=target.Jobs.ToArray()},id,(uint)cost);
    }
    public static Recipe? Resolve(PvfGameContent live,uint ticket,uint source)
    {
        if(ticket is not (1229 or 1230) || live.Source.Fingerprint!=Cn115LocalActivityCalendar.Baseline)return null;
        if(Cn115AncientEvolution.ChronicleRule(live,ticket,source) is {} authored)return authored;
        int mode=ticket==1229?0:1;
        if(live.Items.FindStackable(ticket) is not {} paper || !Value(paper,"emancipate ticket",mode) ||
            live.Items.FindEquipment(source) is not {} row || Read(live.Items,row) is not {} edge)return null;
        return new Recipe(mode,source,edge.Target,ticket,3290,edge.Cost);
    }
    public static byte[] Replace(PvfGameContent live,InventoryItemRecord gear,Recipe rule)
    {
        if(rule!=Resolve(live,rule.Book,gear.Item))throw new InvalidDataException("Invalid chronicle link");
        if(Cn115AncientEvolution.ChronicleRule(live,rule.Book,gear.Item)!=null)return Cn115AncientEvolution.ChronicleState(gear,rule);
        if(live.Items.FindEquipment(gear.Item) is not {} row || Read(live.Items,row) is not {} edge ||
            gear.Instance<=0 || gear.Address.Space!=0 || gear.Address.Slot<9 || gear.Sockets.Length!=0 || gear.Auxiliary.Length!=0 ||
            gear.Fusion is {Length:>0} || gear.AvatarSuffix!=0 || gear.State.Length!=212 || gear.State[13]!=0 || gear.State[186]!=0 ||
            gear.State[60]>2 || BinaryPrimitives.ReadUInt32LittleEndian(gear.State.AsSpan(2))!=gear.Item ||
            BinaryPrimitives.ReadUInt16LittleEndian(gear.State.AsSpan(11))>edge.Source.Durability.GetValueOrDefault() ||
            EquipmentAwakeningCn115.Level(gear.State)!=0 || EquipmentForgingCn115.Read(gear.State)>(edge.Source.Type=="[weapon]"?8:0))
            throw new InvalidDataException("Unsupported chronicle gear");
        var mod=EquipmentEnhancementCn115.Read(gear.State);
        if(mod.Card==uint.MaxValue)throw new InvalidDataException("Invalid attachment");
        // [SERVER_POLICY] Numeric weapon forging is not a weapon special effect.
        // Keep that value. Both scrolls remove emblems and their embedded sockets.
        var result=rule.Type==0?EquipmentEnhancementCn115.Apply(gear.State,new(0,0,0,0,0)):gear.State.ToArray();
        result.AsSpan(60,9).Clear();BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(2),edge.Target);return result;
    }
}
