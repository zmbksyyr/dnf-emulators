using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Reads the native worn-slot socket declaration shared with the client ETC set.
public sealed class LocalEmblemSocketCatalog(PvfResourceProvider provider):ILocalEmblemCatalog
{
    private const string SocketTypesPath="etc/chn_equipmentsockettypelist.etc";
    private static readonly ImmutableDictionary<string,ushort> WornSlots=new Dictionary<string,ushort>(StringComparer.OrdinalIgnoreCase)
    {
        ["coat"]=14,["shoulder"]=15,["pants"]=16,["shoes"]=17,["waist"]=18,
        ["amulet"]=19,["wrist"]=20,["ring"]=21,["support"]=22,["magic stone"]=23
    }.ToImmutableDictionary(StringComparer.OrdinalIgnoreCase);
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly object _gate=new();
    private ImmutableDictionary<ushort,ImmutableArray<ushort>>? _socketTypes;
    private ResourceIndex? _stackableIndex;
    private readonly Dictionary<uint,ushort> _emblemColors=[];
    // Cache indexed templates only. Rechecking a prepared plan uses the same PVF facts without reading files.
    private readonly Dictionary<uint,string?> _socketMaterials=[];
    private readonly Dictionary<uint,(ushort WornSlot,byte Rarity,string Hash)?> _socketEquipment=[];
    public string? SocketMaterialHash(uint templateId)
    {
        lock(_gate)
        {
            if(_socketMaterials.TryGetValue(templateId,out var known))return known;
            _stackableIndex??=provider.ReadCommerceIndex("stackable");
            if(!_stackableIndex.Entries.TryGetValue(templateId,out string? path))return null;
            return _socketMaterials[templateId]=IsSocketMaterial(new GiftResourceScript(_resources.Text(path)))?_resources.Hash(path):null;
        }
    }
    internal static bool IsSocketMaterial(GiftResourceScript script)
    {
        // Job, level and lifetime come from the stored template and are checked on the actual instance.
        if(script.Section("stackable type")!="`[etc]` 0"||script.Section("action type")!="`[add equipment socket]`"
            ||script.Section("usable job").Length==0||script.Section("minimum level")!="1")return false;
        var action=script.Fields.Where(f=>f.Name is "action type" or "/action type").ToArray();
        if(action.Length!=2||action[0].Name!="action type"||action[1].Value.Length!=0||action[0].End!=action[1].Start)return false;
        if(script.Fields.Any(f=>f.Name is not ("name" or "explain" or "flavor text" or "grade" or "rarity"
            or "usable job" or "/usable job" or "minimum level" or "attach type" or "weight" or "price" or "value"
            or "icon" or "icon mark" or "stackable type" or "move wav" or "expiration date" or "stack limit"
            or "action type" or "/action type" or "action usable place" or "/action usable place" or "item category"
            or "/item category" or "purchase limit" or "/purchase limit" or "need material" or "/need material"
            or "hide booster info")))return false;
        var places=script.Fields.Where(f=>f.Name is "action usable place" or "/action usable place").ToArray();
        return places.Length==0||places.Length==2&&places[0].Name=="action usable place"&&places[1].Name=="/action usable place"
            &&places[0].End==places[1].Start&&places[1].Value.Length==0
            &&places[0].Value is "`[seria room]` `[village]` `[dont use assult]`" or "`[village]` `[seria room]`";
    }
    public (ushort WornSlot,byte Rarity,string Hash)? SocketEquipment(uint templateId)
    {
        lock(_gate)
        {
            if(_socketEquipment.TryGetValue(templateId,out var known))return known;
            if(_resources.TryResolve("equipment",templateId) is not {} path)return null;
            string text=_resources.Text(path);
            var type=Regex.Match(CommerceResourceTexts.Section(text,"equipment type").Trim(),@"^`\[(?<type>[^\]]+)\]`(?:\s+\d+)?$");
            if(!type.Success||!WornSlots.TryGetValue(type.Groups["type"].Value,out var slot)
                ||!byte.TryParse(CommerceResourceTexts.Section(text,"rarity").Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out var rarity)
                ||rarity>7)return _socketEquipment[templateId]=null;
            return _socketEquipment[templateId]=(slot,rarity,_resources.Hash(path));
        }
    }
    public ImmutableArray<ushort> EquipmentSocketTypes(ushort wornSlot)
    {
        lock(_gate)
        {
            _socketTypes??=Load();
            return _socketTypes.TryGetValue(wornSlot,out var types)?types:ImmutableArray<ushort>.Empty;
        }
    }
    public int EmblemColor(uint templateId)
    {
        if(templateId==0)return 0;
        lock(_gate)
        {
            if(_emblemColors.TryGetValue(templateId,out ushort known))return known;
            _stackableIndex??=provider.ReadCommerceIndex("stackable");
            int bit=0;
            if(_stackableIndex.Entries.TryGetValue(templateId,out string? path))
            {
                string text=_resources.Text(path);
                if(CommerceResourceTexts.Block(text,"stackable type").Contains("[avatar emblem]",StringComparison.OrdinalIgnoreCase))
                {
                    bit=TargetMask(new GiftResourceScript(text));
                }
            }
            _emblemColors[templateId]=checked((ushort)bit);
            return bit;
        }
    }
    // One item can list several socket colours in a single field or repeat the field.
    internal static ushort TargetMask(GiftResourceScript script)
    {
        ushort mask=0;
        foreach(var field in script.Fields.Where(f=>f.Name=="avatar emblem target type"))
        {
            var tokens=Regex.Match(field.Value,@"^`\[(?<color>[ABCDSM]) socket\]`(?:\s+`\[(?<color>[ABCDSM]) socket\]`)*$",
                RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
            if(!tokens.Success)return 0;
            foreach(Capture color in tokens.Groups["color"].Captures)mask|=ColorBit(color.Value);
        }
        return mask;
    }
    private ImmutableDictionary<ushort,ImmutableArray<ushort>> Load()
    {
        string text=_resources.Text(SocketTypesPath);
        var builder=ImmutableDictionary.CreateBuilder<ushort,ImmutableArray<ushort>>();
        foreach(Match block in Regex.Matches(text,@"\[equipment type\](?<body>[\s\S]*?)\[/socket(?:\s+info)?\]",RegexOptions.IgnoreCase))
        {
            var label=Regex.Match(block.Groups["body"].Value,@"`\[(?<label>[^\]]+)\]`");
            if(!label.Success)throw new InvalidDataException("Emblem socket type list declares an unlabeled equipment");
            if(!WornSlots.TryGetValue(label.Groups["label"].Value.Trim(),out ushort slot))
                throw new InvalidDataException("Emblem socket type list declares an unknown worn slot");
            var sockets=ImmutableArray.CreateBuilder<ushort>();
            foreach(Match entry in Regex.Matches(block.Groups["body"].Value,@"`\[(?<color>[A-DS]) socket\]`",RegexOptions.IgnoreCase))
                sockets.Add(ColorBit(entry.Groups["color"].Value));
            if(sockets.Count is <1 or >2||!builder.TryAdd(slot,sockets.ToImmutable()))
                throw new InvalidDataException("Emblem socket type list declares an unsupported or duplicate slot layout");
        }
        if(builder.Count==0)throw new InvalidDataException("Emblem socket type list is empty");
        return builder.ToImmutable();
    }
    private static ushort ColorBit(string color)=>color.ToUpperInvariant() switch
    {
        "A"=>1,"B"=>2,"C"=>4,"D"=>8,"S"=>16,"M"=>0xFFEF,
        _=>throw new InvalidDataException("Emblem socket type list declares an unknown color")
    };
}
