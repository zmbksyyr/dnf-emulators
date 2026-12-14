using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalPetCareCatalog : ILocalPetCareCatalog
{
    private readonly CommerceResourceTexts _resources;
    private LocalPetCareDefinition? _pet;
    private LocalPetFeedDefinition? _feed;
    public LocalPetCareCatalog(PvfResourceProvider provider)=>_resources=new(provider);
    internal LocalPetCareCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public LocalPetCareDefinition? GetPet(uint id)=>id==_pet?.TemplateId?_pet:null;
    public LocalPetFeedDefinition? GetFeed(uint id)=>id==_feed?.Source.TemplateId?_feed:null;
    public void Prepare()
    {
        // This change is scoped to the user's golden Bobi. A species tag alone
        // does not qualify every other pet's evolution or conditional behavior.
        if(_resources.TryResolve("equipment",100330838) is not {} equipment)return;
        string text=_resources.Text(equipment);var script=new GiftResourceScript(text);
        uint species=Number(script,"creature species");
        if(species!=258||script.Section("equipment type")!="`[creature]` 0"||script.Section("sub type")!="0")
            throw new InvalidDataException("Golden Bobi no longer matches the verified species contract");
        string speciesPath=_resources.Resolve("creature",species),commonPath="creature/common/creaturecommon.cre";
        _pet=ParsePet(100330838,_resources.Hash(equipment),species,_resources.Text(speciesPath),_resources.Hash(speciesPath),
            _resources.Text(commonPath),_resources.Hash(commonPath));
        if(_resources.TryResolve("stackable",24) is {} source)_feed=ParseFeed(24,_resources.Text(source),_resources.Hash(source));
    }
    public static LocalPetCareDefinition ParsePet(uint id,string equipmentHash,uint species,string speciesText,string speciesHash,string commonText,string commonHash)
    {
        var pet=new GiftResourceScript(speciesText);var common=new GiftResourceScript(commonText);
        byte start=Byte(pet,"start level"),maximum=Byte(pet,"max level"),permission=Byte(pet,"permission level"),over=Byte(pet,"learn overskill level");
        if(id!=100330838||species!=258||start!=1||maximum!=20||permission!=1||over!=20
            ||Number(pet,"evolution quest")!=0||Number(pet,"evolution creature id")!=0||Number(pet,"evolution level")!=0)
            throw new InvalidDataException("Pet growth/evolution differs from the verified Bobi resource");
        uint spend=Number(common,"second per fill point spend"),recover=Number(common,"second per fill point charge");
        byte limit=Byte(common,"MAX fill point"),automatic=Byte(common,"fill point to eat feed");
        if(spend is 0 or >2147483||recover is 0 or >2147483||limit is 0 or >100||automatic>limit)
            throw new InvalidDataException("Native creature clock resource is out of bounds");
        return new(id,equipmentHash,species,speciesHash,start,maximum,permission,over,spend,recover,limit,automatic,commonHash);
    }
    public static LocalPetFeedDefinition ParseFeed(uint id,string text,string hash)
    {
        var script=new GiftResourceScript(text);
        string[] fields=["name","explain","grade","rarity","usable job","/usable job","attach type","weight","creation rate","cool time",
            "icon","field image","stackable type","move wav","creature minimum level","int data","/int data"];
        foreach(var field in script.Fields)
            if(!fields.Contains(field.Name))throw new InvalidDataException("Unverified feed field: "+field.Name);
        foreach(string field in script.Fields.Select(f=>f.Name).Distinct())_=script.Section(field);
        if(id!=24||script.Section("stackable type")!="`[feed]` 1"||script.Section("usable job")!="`[all]`"
            ||script.Section("attach type")!="`[trade]`")throw new InvalidDataException("Feed native callback is not qualified");
        var data=script.Section("int data").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
            .Select(x=>int.Parse(x,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture)).ToArray();
        if(data.Length!=3||data[0] is <=0 or >2147483||data[1] is < -100 or >0||data[2] is <=0 or >100)
            throw new InvalidDataException("Feed effect vector is invalid");
        uint cooldown=Number(script,"cool time");byte minimum=Byte(script,"creature minimum level");
        var source=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
        if(minimum==0||cooldown>int.MaxValue||!source.PetConsumable||!LocalItemRules.ValidTemplate(source))
            throw new InvalidDataException("Feed creation metadata is invalid");
        return new(source,minimum,cooldown,(byte)data[2],(uint)data[0],data[1]);
    }
    private static byte Byte(GiftResourceScript script,string key)=>checked((byte)Number(script,key));
    private static uint Number(GiftResourceScript script,string key)=>uint.TryParse(script.Section(key),NumberStyles.None,CultureInfo.InvariantCulture,out uint number)
        ?number:throw new InvalidDataException("Missing or malformed pet field: "+key);
}
