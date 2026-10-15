using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCashAvatarCatalog
{
    private LocalAvatarBoxDefinition? _autumnBox;
    public LocalAvatarBoxDefinition? FindBox(uint template)=>template==LocalAvatarBoxRules.AutumnBox?_autumnBox:null;
    private void PrepareBoxes(IReadOnlyDictionary<uint,ImmutableDictionary<byte,ushort>> cases)
    {
        var resources=_resources!;string path=resources.Resolve("stackable",LocalAvatarBoxRules.AutumnBox);
        _autumnBox=ParseAvatarBox(resources.Text(path),resources.Hash(path),id=>
        {
            string equipment=resources.Resolve("equipment",id);
            return(resources.Text(equipment),resources.Hash(equipment));
        },cases);
    }
    public static LocalAvatarBoxDefinition ParseAvatarBox(string definition,string hash,
        Func<uint,(string Definition,string Hash)> read,
        IReadOnlyDictionary<uint,ImmutableDictionary<byte,ushort>> cases)
    {
        var source=LocalPvfItemTemplates.Parse(LocalAvatarBoxRules.AutumnBox,false,definition,hash);
        if(!source.CashPackageReward || CommerceResourceTexts.Section(definition,"booster selection num").Trim()!="0"
            || !CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(definition,"booster category num")).SequenceEqual(new double[]{2,16,2}))
            throw new InvalidDataException("Autumn avatar box category grammar differs from the supported resource");
        var categories=ImmutableArray.CreateBuilder<LocalAvatarBoxCategory>();
        var templates=new Dictionary<(uint,uint),LocalAvatarBoxProduct>();
        foreach(Match block in Regex.Matches(definition,@"(?ims)^\[booster select category\]\s*(.*?)^\[/booster select category\]",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
        {
            string content=block.Groups[1].Value;
            var header=Regex.Match(content,@"^\s*(\d+)\s+(\d+)\s+");
            if(!header.Success || !byte.TryParse(header.Groups[1].Value,out byte index) || index>=16
                || !byte.TryParse(header.Groups[2].Value,out byte color) || color>1
                || categories.Any(c=>c.Index==index && c.Color==color))
                throw new InvalidDataException("Avatar box category identity is invalid");
            string remainder=content[header.Length..];
            var avatar=Regex.Match(remainder,@"\A\s*\[avatar\]\s*(.*?)\[/avatar\]\s*\z",RegexOptions.Singleline);
            if(!avatar.Success)throw new InvalidDataException("Avatar box contains unsupported reward kinds");
            var values=avatar.Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
                .Select(value=>uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out uint n)?n:throw new InvalidDataException("Avatar box reward row is invalid")).ToArray();
            if(values.Length!=36)throw new InvalidDataException("Avatar box category requires exactly nine entries");
            var products=ImmutableArray.CreateBuilder<LocalAvatarBoxProduct>();
            for(int i=0;i<values.Length;i+=4)
            {
                uint id=values[i],model=values[i+2];
                if(values[i+1]!=1 || values[i+3]!=0 || model is not (3 or 4))
                    throw new InvalidDataException("Avatar box count, period or model is unsupported");
                if(!templates.TryGetValue((id,model),out var product))
                {
                    var resource=read(id);var template=LocalPvfSpecialTemplates.Parse(id,resource.Definition,resource.Hash);
                    if(template.Kind!=LocalSpecialItemKind.Avatar || template.WornSlot>8)
                        throw new InvalidDataException("Avatar box reward is not an ordinary costume part");
                    string models=CommerceResourceTexts.Block(resource.Definition,"avatar type select");
                    var rows=Regex.Matches(models,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)((?:\s+`\[[^\]]+\]`)*)",
                        RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
                    RequireConsumed(models,rows,"box avatar models");
                    if(rows.Count<model)throw new InvalidDataException("Avatar box reward model is absent");
                    var selected=rows[checked((int)model)-1];
                    foreach(int field in new[]{1,2,3,5,6})
                        if(selected.Groups[field].Value!="0")throw new InvalidDataException("Avatar box reward period or model flags are unsupported");
                    byte sockets=byte.Parse(selected.Groups[7].Value,CultureInfo.InvariantCulture);
                    string labels=selected.Groups[8].Value.Trim();
                    if(model==3 && (sockets!=0 || labels.Length!=0)
                        || model==4 && (template.WornSlot!=8 || sockets!=2
                            || !Regex.IsMatch(labels,@"\A`\[M socket\]`\s+`\[M socket\]`\z")))
                        throw new InvalidDataException("Avatar box socket model is unsupported");
                    template=template with {InitialAvatarSocketCount=sockets,InitialAvatarSocketType=sockets==0?(ushort)0:(ushort)0xFFEF};
                    product=new(template,ParseSelectedAbilities(resource.Definition,cases));templates.Add((id,model),product);
                }
                products.Add(product);
            }
            if(products.Select(p=>p.Template.WornSlot).Distinct().Count()!=9 || products.Select(p=>p.Template.TemplateId).Distinct().Count()!=9)
                throw new InvalidDataException("Avatar box category repeats costume parts");
            categories.Add(new(index,color,products.ToImmutable()));
        }
        if(categories.Count!=32)throw new InvalidDataException("Avatar box resource categories are incomplete");
        return new(source,categories.ToImmutable());
    }
}
