using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Startup-only reads for the exact observed permanent swordman coat and ability selection.</summary>
public sealed class LocalCashAvatarCatalog : ILocalCashAvatarCatalog
{
    private readonly CommerceResourceTexts? _resources;
    private LocalCashAvatarOffer? _offer;
    private bool _prepared;
    public ImmutableArray<uint> TemplateIds=>[LocalCashAvatarRules.TemplateId];
    public LocalCashAvatarCatalog(PvfResourceProvider provider)=>_resources=new(provider);
    private LocalCashAvatarCatalog(LocalCashAvatarOffer offer){_offer=offer;_prepared=true;}

    public int Prepare()
    {
        if(_prepared)return _offer is null?0:1;
        string path=_resources!.Resolve("equipment",LocalCashAvatarRules.TemplateId);
        _offer=ParseOffer(_resources.Text("etc/(r)cerashop.etc"),_resources.Text(path),_resources.Hash(path));
        _prepared=true;return 1;
    }

    public static LocalCashAvatarCatalog Parse(string cerashop,string equipment,string equipmentResourceHash)
        =>new(ParseOffer(cerashop,equipment,equipmentResourceHash));

    private static LocalCashAvatarOffer ParseOffer(string cerashop,string equipment,string hash)
    {
        string avatarRows=CommerceResourceTexts.Block(cerashop,"avatar");
        var rows=Regex.Matches(avatarRows,@"\G\s*(\d+)\s+(\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(!string.IsNullOrWhiteSpace(avatarRows[consumed..]))throw new InvalidDataException("Cash avatar catalog row grammar is invalid");
        var matching=rows.Cast<Match>().Where(m=>m.Groups[1].Value==LocalCashAvatarRules.Commodity.ToString(CultureInfo.InvariantCulture)).ToArray();
        if(matching.Length!=1 || matching[0].Groups[2].Value!=LocalCashAvatarRules.TemplateId.ToString(CultureInfo.InvariantCulture)
            || matching[0].Groups[3].Value!="3" || matching[0].Groups[4].Value!="1"
            || matching[0].Groups[5].Value!="0" || matching[0].Groups[6].Value!="-1")
            throw new InvalidDataException("Observed cash avatar commodity and permanent model are absent");
        if(CommerceResourceTexts.Section(equipment,"attach type").Trim()!="`[trade]`"
            || CommerceResourceTexts.Section(equipment,"ability case index").Trim()!="50")
            throw new InvalidDataException("Cash avatar attachment or ability case proof is different");
        string typeRows=CommerceResourceTexts.Block(equipment,"avatar type select");
        var pricing=Regex.Matches(typeRows,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)(?:\s+`\[[^\]]+\]`)*",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        consumed=pricing.Count==0?0:pricing[^1].Index+pricing[^1].Length;
        if(pricing.Count!=4 || !string.IsNullOrWhiteSpace(typeRows[consumed..]))
            throw new InvalidDataException("Cash avatar price model grammar is different");
        var permanent=pricing[2];
        if(permanent.Groups[1].Value!="0" || permanent.Groups[2].Value!="0" || permanent.Groups[3].Value!="0"
            || permanent.Groups[4].Value!=LocalCashAvatarRules.Cera.ToString(CultureInfo.InvariantCulture)
            || permanent.Groups[5].Value!="0" || permanent.Groups[6].Value!="0" || permanent.Groups[7].Value!="0")
            throw new InvalidDataException("Cash avatar permanent currency, price or sockets are different");
        var template=LocalPvfSpecialTemplates.Parse(LocalCashAvatarRules.TemplateId,equipment,hash);
        var offer=new LocalCashAvatarOffer(LocalCashAvatarRules.Commodity,template,0,LocalCashAvatarRules.AbilityId,
            LocalCashAvatarRules.PermanentModel,LocalCashAvatarRules.Cera);
        LocalCashAvatarRules.RequireOffer(offer);return offer;
    }

    public LocalCashAvatarOffer Resolve(LocalCharacter character,uint commodity,byte avatarFlag,byte abilityId,byte purchaseModel)
    {
        if(!_prepared)throw new InvalidOperationException("Cash avatar catalog must be prepared before requests");
        var offer=_offer??throw new InvalidDataException("Cash avatar purchase is unavailable");
        if(commodity!=offer.Commodity || avatarFlag!=offer.AvatarFlag || abilityId!=offer.AbilityId || purchaseModel!=offer.PurchaseModel
            || character.Job!=0 || character.Level<offer.Template.MinimumLevel || (offer.Template.UsableJobs&(1<<character.Job))==0)
            throw new InvalidDataException("Cash avatar commodity, purchase model, selected ability or buyer is unavailable");
        return offer;
    }
}
