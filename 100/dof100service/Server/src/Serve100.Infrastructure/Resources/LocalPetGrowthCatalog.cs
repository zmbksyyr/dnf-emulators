using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>宠物成长定义目录，以及商务目录中的宠物成长入口。</summary>
public sealed class LocalPetGrowthCatalog : ILocalPetGrowthCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly LocalPetCareCatalog _care;
    private LocalPetGrowthDefinition? _definition;
    public LocalPetGrowthCatalog(PvfResourceProvider provider,LocalPetCareCatalog care){_resources=new(provider);_care=care;}
    internal LocalPetGrowthCatalog(CommerceResourceTexts resources,LocalPetCareCatalog care){_resources=resources;_care=care;}
    public LocalPetGrowthDefinition? Get(uint template)=>template==_definition?.Pet.TemplateId?_definition:null;
    public void Prepare()
    {
        if(_care.GetPet(100330838) is not {} pet)return;
        const string path="creature/exptable.tbl";
        _definition=Parse(pet,_resources.Text(path),_resources.Hash(path));
    }
    public static LocalPetGrowthDefinition Parse(LocalPetCareDefinition pet,string text,string hash)
    {
        var values=ImmutableArray.CreateBuilder<uint>();
        foreach(string word in text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries))
        {
            if(!uint.TryParse(word,NumberStyles.None,CultureInfo.InvariantCulture,out uint value))
                throw new InvalidDataException("Creature experience table contains a non-integer token");
            values.Add(value);
        }
        var definition=new LocalPetGrowthDefinition(pet,values.ToImmutable(),hash);
        LocalPetGrowthRules.ValidateDefinition(definition);return definition;
    }
}

public sealed partial class LocalCommerceCatalog
{
    private LocalPetGrowthCatalog? _petGrowth;
    public LocalPetGrowthCatalog PetGrowth=>_petGrowth??=new(_resources,PetCare);
}
