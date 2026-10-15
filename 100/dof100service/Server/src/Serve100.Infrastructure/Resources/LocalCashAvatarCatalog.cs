using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Prepares PVF permanent prices and selectable abilities before any purchase owner runs.</summary>
public sealed partial class LocalCashAvatarCatalog : ILocalCashAvatarCatalog
{
    private readonly CommerceResourceTexts? _resources;
    private sealed record Product(LocalSpecialTemplate Template,uint Cera,ImmutableDictionary<byte,ushort> Abilities);
    private ImmutableDictionary<uint,Product> _products=ImmutableDictionary<uint,Product>.Empty;
    private bool _prepared;
    public ImmutableArray<uint> TemplateIds=>_products.Values.Select(p=>p.Template.TemplateId).Distinct().Order().ToImmutableArray();
    public LocalCashAvatarCatalog(PvfResourceProvider provider)=>_resources=new(provider);
    private LocalCashAvatarCatalog(){ }

    public int Prepare()
    {
        if(_prepared)return _products.Count;
        var resources=_resources!;
        PrepareCore(resources.Text("etc/(r)cerashop.etc"),resources.Text("skill/abilitydatas.dat"),id=>
        {
            string path=resources.Resolve("equipment",id);
            return(resources.Text(path),resources.Hash(path));
        },resources.Text("etc/chn_coupon.etc"),resources.Text("etc/chn_cerashop_multibonus.etc"));
        return _products.Count;
    }

    public static LocalCashAvatarCatalog Parse(string cerashop,
        IReadOnlyDictionary<uint,(string Definition,string Hash)> equipment,string abilityDatas,string coupons="",string bonuses="")
    {
        var result=new LocalCashAvatarCatalog();
        result.PrepareCore(cerashop,abilityDatas,id=>equipment.TryGetValue(id,out var row)?row:
            throw new InvalidDataException("Cash avatar template is absent"),coupons,bonuses);
        return result;
    }

    private void PrepareCore(string cerashop,string abilityDatas,Func<uint,(string Definition,string Hash)> read,string coupons,string bonuses)
    {
        var restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(cerashop,"buy restrict item"));
        var discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(cerashop,"discount list"));
        var couponRows=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(coupons,"coupon"));
        if(restrictions.Length%5!=0 || discounts.Length%2!=0 || couponRows.Length%3!=0)
            throw new InvalidDataException("Cash avatar supplemental policy grammar is invalid");
        var unsupported=Enumerable.Range(0,restrictions.Length/5).Select(i=>restrictions[i*5+1])
            .Concat(Enumerable.Range(0,discounts.Length/2).Select(i=>discounts[i*2]))
            .Concat(Enumerable.Range(0,couponRows.Length/3).Select(i=>couponRows[i*3+2]))
            .Concat(CommerceResourceTexts.Numbers(bonuses)).ToHashSet();
        var pointItems=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(cerashop,"buy only cera point")).ToHashSet();
        var cases=ParseAbilityCases(abilityDatas);
        string avatarRows=CommerceResourceTexts.Block(cerashop,"avatar");
        var rows=Regex.Matches(avatarRows,@"\G\s*(\d+)\s+(\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        RequireConsumed(avatarRows,rows,"catalog");
        var products=ImmutableDictionary.CreateBuilder<uint,Product>();
        var templates=new Dictionary<uint,Product?>();var seen=new HashSet<uint>();
        foreach(Match row in rows)
        {
            uint commodity=uint.Parse(row.Groups[1].Value,CultureInfo.InvariantCulture);
            if(commodity is 0 or uint.MaxValue || !seen.Add(commodity))throw new InvalidDataException("Cash avatar commodity is invalid or duplicated");
            // Other periods and currencies remain unsupported; column4 is the catalog display flag, not request AvatarFlag.
            if(row.Groups[3].Value!="3" || row.Groups[4].Value is not ("0" or "1")
                || row.Groups[5].Value!="0" || row.Groups[6].Value!="-1")continue;
            uint template=uint.Parse(row.Groups[2].Value,CultureInfo.InvariantCulture);
            if(unsupported.Contains(commodity) || pointItems.Contains(template))continue;
            if(!templates.TryGetValue(template,out var product))
            {
                try {var source=read(template);product=ParseProduct(template,source.Definition,source.Hash,cases);}
                catch(InvalidDataException){product=null;}
                templates.Add(template,product);
            }
            if(product is not null)products.Add(commodity,product);
        }
        if(_resources is not null)PrepareBoxes(cases);
        _products=products.ToImmutable();_prepared=true;
    }

    private static Product ParseProduct(uint id,string equipment,string hash,
        IReadOnlyDictionary<uint,ImmutableDictionary<byte,ushort>> cases)
    {
        if(CommerceResourceTexts.Section(equipment,"attach type").Trim()!="`[trade]`")
            throw new InvalidDataException("Cash avatar attachment is unsupported");
        string typeRows=CommerceResourceTexts.Block(equipment,"avatar type select");
        var prices=Regex.Matches(typeRows,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)(?:\s+`\[[^\]]+\]`)*",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        RequireConsumed(typeRows,prices,"price models");
        if(prices.Count<3)throw new InvalidDataException("Cash avatar permanent model is absent");
        var permanent=prices[2];
        foreach(int field in new[]{1,2,3,5,6,7})
            if(permanent.Groups[field].Value!="0")throw new InvalidDataException("Cash avatar permanent currency, period or sockets are unsupported");
        uint cera=uint.Parse(permanent.Groups[4].Value,CultureInfo.InvariantCulture);
        if(cera is 0 or >int.MaxValue)throw new InvalidDataException("Cash avatar permanent price is outside the wallet contract");
        var template=LocalPvfSpecialTemplates.Parse(id,equipment,hash);
        if(template.Kind!=LocalSpecialItemKind.Avatar)throw new InvalidDataException("Cash avatar template is not an avatar");
        return new(template,cera,ParseSelectedAbilities(equipment,cases));
    }

    internal static ImmutableDictionary<byte,ushort> ParseSelectedAbilities(string equipment,
        IReadOnlyDictionary<uint,ImmutableDictionary<byte,ushort>> cases)
    {
        string inline=CommerceResourceTexts.Block(equipment,"avatar select ability");
        string caseId=CommerceResourceTexts.Section(equipment,"ability case index").Trim();
        ImmutableDictionary<byte,ushort> abilities;
        if(caseId.Length>0)
        {
            if(inline.Trim().Length>0 || !uint.TryParse(caseId,NumberStyles.None,CultureInfo.InvariantCulture,out uint key)
                || !cases.TryGetValue(key,out abilities!))throw new InvalidDataException("Cash avatar shared ability case is absent or ambiguous");
        }
        else if(string.IsNullOrWhiteSpace(inline)
            && !Regex.IsMatch(equipment,@"(?im)^\[(?:avatar select ability|ability case index)\][ \t]*\r?$",
                RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
        {
            // Native C2S64 for weapon avatar619004 has ability0 and no selectable ability section.
            // No-option templates use the neutral core value; an empty/malformed declared table is still rejected.
            abilities=ImmutableDictionary<byte,ushort>.Empty.Add(0,ushort.MaxValue);
        }
        else abilities=ParseAbilities(inline);
        return abilities;
    }
    internal static ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>> ParseAbilityCases(string abilityDatas)
    {
        var cases=ImmutableDictionary.CreateBuilder<uint,ImmutableDictionary<byte,ushort>>();
        foreach(Match block in Regex.Matches(abilityDatas,@"(?ims)^\[ability case\]\s*(.*?)^\[/ability case\]",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
        {
            var header=Regex.Match(block.Groups[1].Value,@"^\s*(\d+)\s+");
            if(!header.Success || !uint.TryParse(header.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint id))
                throw new InvalidDataException("Cash avatar ability case header is invalid");
            if(!cases.TryAdd(id,ParseAbilities(block.Groups[1].Value[header.Length..])))
                throw new InvalidDataException("Cash avatar ability case is duplicated");
        }
        return cases.ToImmutable();
    }

    private static ImmutableDictionary<byte,ushort> ParseAbilities(string text)
    {
        var rows=Regex.Matches(text,@"\G\s*(\d+)\s+`(\[[^\]]+\])`\s+`([^`]+)`\s+(-?\d+(?:\.\d+)?)(?:\s+(\d+)(?=\s+(?:\d+\s+`|$)))?",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        RequireConsumed(text,rows,"selectable abilities");
        var abilities=ImmutableDictionary.CreateBuilder<byte,ushort>();
        foreach(Match row in rows)
        {
            if(!byte.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out byte id) || id==255)
                throw new InvalidDataException("Cash avatar ability ID is outside the request field");
            string kind=row.Groups[2].Value,argument=row.Groups[3].Value;ushort jobs=ushort.MaxValue;
            if(kind=="[SKILL_LEVEL]")
            {
                if(!row.Groups[5].Success)throw new InvalidDataException("Cash avatar skill ability is incomplete");
                if(argument!="[common]")jobs=LocalPvfItemTemplates.Parse(1,false,
                    "[stackable type]\n`[material]` 0\n[usable job]\n`"+argument+"`\n",new string('0',64)).UsableJobs;
            }
            else if(row.Groups[5].Success || argument is not ("+" or "%" or "="))
                throw new InvalidDataException("Cash avatar ability operator is unsupported");
            if(!abilities.TryAdd(id,jobs))throw new InvalidDataException("Cash avatar ability ID is duplicated");
        }
        if(abilities.Count==0)throw new InvalidDataException("Cash avatar selectable abilities are absent");
        return abilities.ToImmutable();
    }

    private static void RequireConsumed(string text,MatchCollection rows,string field)
    {
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(!string.IsNullOrWhiteSpace(text[consumed..]))throw new InvalidDataException("Cash avatar "+field+" grammar is invalid");
    }

    public LocalCashAvatarOffer Resolve(LocalCharacter character,uint commodity,byte avatarFlag,byte abilityId,byte purchaseModel)
    {
        if(!_prepared)throw new InvalidOperationException("Cash avatar catalog must be prepared before requests");
        if(!_products.TryGetValue(commodity,out var product) || avatarFlag!=0 || purchaseModel!=LocalCashAvatarRules.PermanentModel
            || character.Job>=16 || character.Level<product.Template.MinimumLevel || (product.Template.UsableJobs&(1<<character.Job))==0
            || !product.Abilities.TryGetValue(abilityId,out ushort jobs) || (jobs&(1<<character.Job))==0)
            throw new InvalidDataException("Cash avatar commodity, purchase model, selected ability or buyer is unavailable");
        return new(commodity,product.Template,avatarFlag,abilityId,purchaseModel,product.Cera);
    }
}
