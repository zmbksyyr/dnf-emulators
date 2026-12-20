using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

public sealed record RecoveredShopTemplate(uint Item,string Path,string OriginalExpiration,string SourceHash,bool ClientIndexed);

public sealed partial class LocalCommerceCatalog
{
    public ImmutableArray<RecoveredShopTemplate> RecoveredShopTemplates
    {
        get
        {
            var recovered=_resources.RecoveredShopTemplates;
            if(recovered.IsEmpty)return [];
            var used=new HashSet<uint>();
            foreach(var offer in _npc.Values.Concat(_dungeonNpc.Values))
            {
                used.Add(offer.TemplateId);
                foreach(var material in offer.Materials)used.Add(material.TemplateId);
                if(offer.Purchase is {} purchase)
                    foreach(var payment in purchase.Payments)used.Add(payment.Template.TemplateId);
            }
            if(SeriaExchange is {} exchange)
            {
                used.Add(exchange.Product.TemplateId);
                used.Add(exchange.Material.TemplateId);
            }
            return recovered.Where(entry=>used.Contains(entry.Item)).ToImmutableArray();
        }
    }
}

public sealed partial class PvfResourceProvider
{
    // Scan directory names once per open archive. No item contents are read here.
    internal Dictionary<uint,string> UnindexedShopPaths(IReadOnlyDictionary<long,string> stackables,
        IReadOnlyDictionary<long,string> equipment)
    {
        using var read=Acquire();
        var archive=read.Archive;
        var indexed=stackables.Values.Concat(equipment.Values).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var choices=new Dictionary<uint,(string Path,bool Bucket,bool Equipment,bool Conflict)>();
        for(int i=0;i<archive.FileCount;i++)
        {
            string name=archive.ResolveString(archive.Items[i].NameOffset);
            if(!ShopTemplateSuffix(name,out uint id)||stackables.ContainsKey(id)||equipment.ContainsKey(id))continue;
            string path=archive.GetPath(i);
            bool equ=path.EndsWith(".equ",StringComparison.OrdinalIgnoreCase);
            if(!path.StartsWith(equ?"equipment/":"stackable/",StringComparison.OrdinalIgnoreCase)||indexed.Contains(path))continue;
            bool bucket=path.StartsWith($"stackable/{(id-1)/1000*1000+1}/",StringComparison.OrdinalIgnoreCase);
            if(choices.TryGetValue(id,out var old))
            {
                if(old.Equipment!=equ)
                {
                    choices[id]=(old.Path,true,old.Equipment,true);
                    continue;
                }
                if(old.Bucket&&!bucket)continue;
                if(old.Bucket==bucket)
                {
                    if(!path.Equals(old.Path,StringComparison.OrdinalIgnoreCase))choices[id]=(old.Path,bucket,equ,true);
                    continue;
                }
            }
            choices[id]=(path,bucket,equ,false);
        }
        SourceCurrent(archive);
        return choices.Where(p=>!p.Value.Conflict).ToDictionary(p=>p.Key,p=>p.Value.Path);
    }

    internal static bool ShopTemplateSuffix(string name,out uint id)
    {
        id=0;
        if(!name.EndsWith(".stk",StringComparison.OrdinalIgnoreCase)&&!name.EndsWith(".equ",StringComparison.OrdinalIgnoreCase))return false;
        int end=name.Length-4,at=end;
        while(at>0&&char.IsAsciiDigit(name[at-1]))at--;
        return at<end&&(at==0||name[at-1] is '_' or '-' or '/' or '\\')
            &&uint.TryParse(name.AsSpan(at,end-at),NumberStyles.None,CultureInfo.InvariantCulture,out id)&&id>0;
    }
}

internal sealed partial class CommerceResourceTexts
{
    private sealed record ShopIndex(IReadOnlyDictionary<long,string> Stackables,IReadOnlyDictionary<long,string> Equipment,
        ImmutableArray<RecoveredShopTemplate> Restored);
    private static readonly ConditionalWeakTable<PvfResourceProvider,Lazy<ShopIndex?>> ShopIndexes=new();
    internal ImmutableArray<RecoveredShopTemplate> RecoveredShopTemplates {get;private set;}=[];

    private IReadOnlyDictionary<long,string> WithArchivedShopTemplates(PvfResourceProvider provider,string category,
        IReadOnlyDictionary<long,string> native)
    {
        var index=ShopIndexes.GetValue(provider,p=>new(()=>BuildShopIndex(p))).Value;
        if(index is null)return native;
        RecoveredShopTemplates=index.Restored;
        return category.Equals("equipment",StringComparison.OrdinalIgnoreCase)?index.Equipment:index.Stackables;
    }

    private static ShopIndex? BuildShopIndex(PvfResourceProvider provider)
    {
        IReadOnlyDictionary<long,string> stackables,equipment,shops;
        try
        {
            shops=provider.ReadCommerceIndex("itemshop").Entries;
            stackables=provider.ReadCommerceIndex("stackable").Entries;
            equipment=provider.ReadCommerceIndex("equipment").Entries;
        }
        catch(FileNotFoundException){return null;}
        var offered=new HashSet<uint>();
        foreach(var path in shops.Values.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if(!path.EndsWith(".shp",StringComparison.OrdinalIgnoreCase)||Read(path) is not {} shop)continue;
            foreach(Match list in Regex.Matches(shop,@"(?ims)^\[item list\]\s*(.*?)^\[/item list\]"))
            {
                var values=new List<long>();
                foreach(string token in list.Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries))
                    if(uint.TryParse(token,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)&&id>0)values.Add(id);
                int stride=LocalPvfNpcShopCatalog.MaterialCountPairs(values,stackables,equipment,Read)?2:1;
                for(int i=0;i<values.Count;i+=stride)offered.Add((uint)values[i]);
            }
        }
        if(offered.Count==0)return null;
        var candidates=provider.UnindexedShopPaths(stackables,equipment);
        var payments=new HashSet<uint>();
        var restored=ImmutableArray.CreateBuilder<RecoveredShopTemplate>();
        var stacks=new Dictionary<long,string>(stackables);
        var gear=new Dictionary<long,string>(equipment);
        foreach(uint id in offered.Order())
        {
            string? path=stacks.GetValueOrDefault(id)??gear.GetValueOrDefault(id);
            if((path is null?Recover(id):Read(path)) is not {} product)continue;
            try
            {
                var cost=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(product,"need material"));
                if(cost.Length is 2 or 4&&cost.All(n=>n>0))
                    for(int at=0;at<cost.Length;at+=2)payments.Add((uint)cost[at]);
            }
            catch(InvalidDataException){ } // The purchase parser reports unsupported payment syntax.
        }
        foreach(uint id in payments.Except(offered).Order())Recover(id);
        if(restored.Count==0)return null;
        return new(stacks.Count==stackables.Count?stackables:stacks.ToFrozenDictionary(),
            gear.Count==equipment.Count?equipment:gear.ToFrozenDictionary(),restored.ToImmutable());

        string? Read(string path)
        {
            try{return provider.ReadCommerceText(path);}
            catch(FileNotFoundException){return null;}
            catch(InvalidDataException){return null;}
        }

        string? Recover(uint id)
        {
            if(!candidates.TryGetValue(id,out string? path)||Read(path) is not {} text)return null;
            bool equ=path.EndsWith(".equ",StringComparison.OrdinalIgnoreCase);
            try
            {
                string expiration=Section(text,"expiration date").Trim().Trim('`');
                if(expiration.Length!=0&&!DateTime.TryParseExact(expiration,"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,
                    DateTimeStyles.None,out _))return null;
                if(string.IsNullOrWhiteSpace(Section(text,equ?"equipment type":"stackable type"))
                    ||string.IsNullOrWhiteSpace(Section(text,"name")))return null;
                var source=new RecoveredShopTemplate(id,path,expiration,provider.Probe(path).Sha256,false);
                (equ?gear:stacks).Add(id,path);
                restored.Add(source);
                return text;
            }
            catch(InvalidDataException){return null;}
        }
    }
}
