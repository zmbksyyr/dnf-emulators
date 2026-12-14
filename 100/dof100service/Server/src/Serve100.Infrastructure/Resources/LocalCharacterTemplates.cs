using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Only level-one base inputs from fae508c CharacterStatCatalog; no skills/items/growth gameplay.</summary>
public sealed class LocalCharacterTemplates(PvfResourceProvider resources) : ILocalCharacterTemplates
{
    private readonly object _gate=new();
    private ImmutableDictionary<byte,LocalCharacterTemplate>? _templates;
    private ImmutableDictionary<(byte Job,byte Grow),ImmutableArray<LocalItemTemplate>> _starterEquipment=
        ImmutableDictionary<(byte,byte),ImmutableArray<LocalItemTemplate>>.Empty;
    private static readonly (string Tag,string Key)[] Fields =
    [
        ("HP MAX","hp_max"),("MP MAX","mp_max"),("physical attack","strength"),("physical defense","vitality"),
        ("magical attack","intelligence"),("magical defense","spirit"),("fire resistance","fire_resistance"),
        ("water resistance","water_resistance"),("dark resistance","dark_resistance"),("light resistance","light_resistance"),
        ("inventory limit","inventory_limit"),("HP regen speed","hp_regen_speed"),("MP regen speed","mp_regen_speed"),
        ("move speed","move_speed"),("attack speed","attack_speed"),("cast speed","cast_speed"),
        ("hit recovery","hit_recovery"),("jump power","jump_power"),("weight","weight")
    ];
    public LocalCharacterTemplate? Get(byte job)
    {
        lock (_gate)
        {
            _templates ??= Load();
            return _templates.GetValueOrDefault(job);
        }
    }
    public int Prepare() { lock(_gate) {_templates ??=Load();return _templates.Count;} }
    public int PrepareStarterEquipment(LocalPvfItemTemplates items)
    {
        var declarations=resources.ReadIndex("character",1024*1024).Entries
            .Where(row=>row.Key is >=0 and <=15)
            .Select(row=>(Job:(byte)row.Key,Rows:ParseStarterEquipment(resources.ReadText(row.Value,1024*1024))))
            .ToArray();
        items.Prepare(declarations.SelectMany(job=>job.Rows).SelectMany(row=>row.Ids).Where(id=>id!=0));
        var prepared=ImmutableDictionary.CreateBuilder<(byte,byte),ImmutableArray<LocalItemTemplate>>();
        foreach(var (job,rows) in declarations)
        for(byte grow=0;grow<6;grow++)
        {
            var gear=ImmutableArray.CreateBuilder<LocalItemTemplate>();
            foreach(var (slot,ids) in rows)
            {
                uint id=ids[grow];
                if(id==0)continue;
                if(items.Get(id) is not {} item || !LocalStarterEquipment.Accepts(job,slot,item))
                    throw new InvalidDataException($"Starter equipment {id} is invalid for job {job}, grow {grow}, slot {slot}");
                gear.Add(item);
            }
            if(gear.Count!=0)prepared.Add((job,grow),gear.ToImmutable());
        }
        lock(_gate)_starterEquipment=prepared.ToImmutable();
        return prepared.Count;
    }
    public ImmutableArray<LocalItemTemplate> GetStarterEquipment(byte job,byte growType)
    {
        lock(_gate)return _starterEquipment.GetValueOrDefault((job,growType),[]);
    }
    internal static ImmutableArray<(ushort Slot,ImmutableArray<uint> Ids)> ParseStarterEquipment(string text)
    {
        var blocks=Regex.Matches(text,@"(?im)^\[create equipment list\][ \t]*\r?\n([\s\S]*?)^\[/create equipment list\][ \t]*\r?$");
        if(blocks.Count==0&&!Regex.IsMatch(text,@"(?im)^\[/?create equipment list\]"))return [];
        if(blocks.Count!=1)throw new InvalidDataException("Invalid create equipment list section");
        var rows=ImmutableArray.CreateBuilder<(ushort,ImmutableArray<uint>)>();
        var tokens=blocks[0].Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length is not (0 or 42))throw new InvalidDataException("Starter equipment requires six slots with six branch values each");
        var seen=new HashSet<ushort>();
        for(int i=0;i<tokens.Length;i+=7)
        {
            ushort slot=tokens[i] switch {"`[weapon]`"=>12,"`[coat]`"=>14,"`[shoulder]`"=>15,
                "`[pants]`"=>16,"`[shoes]`"=>17,"`[waist]`"=>18,_=>throw new InvalidDataException("Unknown starter equipment slot")};
            if(!seen.Add(slot))throw new InvalidDataException("Duplicate starter equipment slot");
            var ids=ImmutableArray.CreateBuilder<uint>(6);
            for(int branch=0;branch<6;branch++)
            {
                if(!uint.TryParse(tokens[i+1+branch],NumberStyles.None,CultureInfo.InvariantCulture,out uint id))
                    throw new InvalidDataException("Invalid starter equipment template ID");
                ids.Add(id);
            }
            rows.Add((slot,ids.MoveToImmutable()));
        }
        return rows.ToImmutable();
    }
    private ImmutableDictionary<byte,LocalCharacterTemplate> Load()
    {
        var index=resources.ReadIndex("character",1024*1024);
        var templates=ImmutableDictionary.CreateBuilder<byte,LocalCharacterTemplate>();
        foreach(var row in index.Entries)
        {
            if(row.Key is <0 or >15)continue;
            byte job=(byte)row.Key;
            string path=row.Value;
            if(!path.StartsWith("character/",StringComparison.OrdinalIgnoreCase) || path.Contains(':')
                || path.Any(char.IsControl) || path.Split('/').Any(x=>x is "" or ".." or "."))
                throw new InvalidDataException("Character list path leaves its resource namespace");
            string text=resources.ReadText(path,1024*1024);
            templates.Add(job,Parse(job,text));
        }
        if(templates.Count==0)throw new InvalidDataException("Matching PVF has no supported character templates");
        return templates.ToImmutable();
    }
    public static LocalCharacterTemplate Parse(byte job,string text)
    {
        var initial=Regex.Match(text,@"\[initial value\]([\s\S]*?)(?=\[growtype \d+\]|\[awakening \d+\]|$)",RegexOptions.IgnoreCase);
        if(!initial.Success)throw new InvalidDataException("Character template lacks initial value block");
        var values=ImmutableDictionary.CreateBuilder<string,long>(StringComparer.Ordinal);
        foreach(var (tag,key) in Fields)
        {
            var match=Regex.Match(initial.Groups[1].Value,@"\["+Regex.Escape(tag)+@"\]\s*(-?\d+(?:\.\d+)?)",RegexOptions.IgnoreCase);
            if(!match.Success && key is "hp_max" or "mp_max" or "strength" or "vitality" or "intelligence" or "spirit")
                throw new InvalidDataException("Character template lacks required field: "+tag);
            values.Add(key,match.Success ? checked((long)decimal.Truncate(decimal.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture)*10)) : 0);
        }
        // Explicit inherited local baseline policy, not a client-derived premium entitlement.
        values["hp_max"]=checked(values["hp_max"]+9800);
        values["mp_max"]=checked(values["mp_max"]+10500);
        foreach(var (key,value) in values)
        {
            bool signed=key.EndsWith("_resistance",StringComparison.Ordinal);
            long max=key is "hp_max" or "mp_max" or "inventory_limit" or "move_speed" or "weight" ? uint.MaxValue : signed ? short.MaxValue : ushort.MaxValue;
            if(value<(signed ? short.MinValue : 0) || value>max)throw new InvalidDataException("Character stat exceeds wire boundary: "+key);
        }
        return new(job,new LocalCharacterStats(values.ToImmutable()),Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    }
}
