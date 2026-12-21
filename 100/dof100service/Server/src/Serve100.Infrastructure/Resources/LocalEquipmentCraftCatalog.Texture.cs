using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    private readonly LocalPvfItemTemplates? _textureItems;
    private readonly LocalOculusBossEquipmentCatalog? _textureMythology;
    private sealed record TextureTable(Dictionary<uint,uint[]> Outputs,Dictionary<byte,LocalTextureCost> Costs,string Hash);
    private TextureTable? _textureTable;
    private ImmutableDictionary<(uint,byte),LocalTextureChangeDefinition> _textures=
        ImmutableDictionary<(uint,byte),LocalTextureChangeDefinition>.Empty;

    public LocalTextureChangeDefinition? FindTexture(uint source,byte texture)=>_textures.GetValueOrDefault((source,texture));

    public void PrepareTexture(uint source,byte texture,uint device)
    {
        if(texture>4 || device==0 || _textureItems is null)
            throw new InvalidDataException("Unsupported armor texture or device");
        lock(_preparationGate)
        {
            if(device!=uint.MaxValue && !_tickets.ContainsKey(device))PrepareTickets([device]);
            if(_textures.ContainsKey((source,texture)))return;
            var table=_textureTable??=ReadTextureTable();
            if(!table.Outputs.TryGetValue(source,out var outputs) || outputs[texture]==source)
                throw new InvalidDataException("Equipment has no conversion to this texture");
            uint output=outputs[texture];
            PrepareCore([source,output]);
            if(FindEquipment(source) is not {} from || FindEquipment(output) is not {} to
                || from.TargetEquipmentSlot is <14 or >18 || from.TargetEquipmentSlot!=to.TargetEquipmentSlot
                || from.Rarity!=to.Rarity || from.MinimumLevel!=to.MinimumLevel)
                throw new InvalidDataException("Texture conversion group has incompatible equipment");
            _textureItems.Prepare([source,output]);
            LocalItemTemplate Resolve(uint id)
            {
                var item=_textureItems.Get(id)??throw new InvalidDataException("Texture conversion equipment unavailable");
                if(from.Rarity!=7)return item;
                return _textureMythology?.WithMythology(item)??throw new InvalidDataException("Missing mythology profile catalog");
            }
            var a=Resolve(source);var b=Resolve(output);
            if(a.ResourceHash!=from.ResourceHash || b.ResourceHash!=to.ResourceHash || a.MythologyOptions!=b.MythologyOptions)
                throw new InvalidDataException("Texture conversion profile changed");
            if(from.Rarity==7)
            {
                // The profile digest includes the EQU hash, even for identical option sets.
                // Keep the five saved variants only across the same ordered option IDs.
                string Options(uint id)=>CommerceResourceTexts.Section(
                    _resources.Text(_resources.Resolve("equipment",id)),"custom ability info list").Trim();
                if(a.MythologyHash is null || b.MythologyHash is null || Options(source)!=Options(output))
                    throw new InvalidDataException("Texture conversion would change mythology options");
            }
            _textures=_textures.Add((source,texture),new(a,b,table.Costs[texture],table.Hash));
        }
    }

    private TextureTable ReadTextureTable()
    {
        const string path="etc/equipmenttexturechange.etc";
        string text=_resources.Text(path);
        var groups=new Dictionary<uint,uint[]>();var costs=new Dictionary<byte,LocalTextureCost>();
        static uint Number(string value)=>uint.Parse(value,CultureInfo.InvariantCulture);
        foreach(Match match in Regex.Matches(text,@"\[group\]\s*\[input\]\s*(\d+)\s*\[output\]\s*((?:\d+\s+){5})\[/output\]\s*\[/group\]",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
        {
            uint id=Number(match.Groups[1].Value);
            uint[] outputs=match.Groups[2].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(Number).ToArray();
            if(!outputs.Contains(id) || outputs.Contains(0u) || !groups.TryAdd(id,outputs))
                throw new InvalidDataException("Invalid texture conversion group");
        }
        foreach(Match match in Regex.Matches(text,@"\[cost\]\s*\[texture\]\s*([0-4])\s*\[material\]\s*0\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s*\[/material\]\s*\[/cost\]",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
        {
            uint Read(int index)=>Number(match.Groups[index].Value);
            if(!costs.TryAdd((byte)Read(1),new(Read(2),Read(3),Read(4),Read(5),Read(6))))
                throw new InvalidDataException("Duplicate texture conversion cost");
        }
        if(costs.Count!=5 || groups.Count==0 || groups.Count!=Regex.Count(text,@"\[group\]") || Regex.Count(text,@"\[cost\]")!=5)
            throw new InvalidDataException("Incomplete texture conversion catalog");
        return new(groups,costs,_resources.Hash(path));
    }
}
