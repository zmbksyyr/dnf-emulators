using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalPetGrowthCatalog : ILocalPetGrowthCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly LocalPetCareCatalog _care;
    private ImmutableDictionary<uint,LocalPetGrowthDefinition> _definitions=ImmutableDictionary<uint,LocalPetGrowthDefinition>.Empty;
    public LocalPetGrowthCatalog(PvfResourceProvider provider,LocalPetCareCatalog care){_resources=new(provider);_care=care;}
    internal LocalPetGrowthCatalog(CommerceResourceTexts resources,LocalPetCareCatalog care){_resources=resources;_care=care;}
    public LocalPetGrowthDefinition? Get(uint template)=>_definitions.GetValueOrDefault(template);
    public void Prepare()
    {
        if(!_care.Pets.Any())return;
        const string path="creature/exptable.tbl";
        string text=_resources.Text(path),hash=_resources.Hash(path);
        _definitions=_care.Pets.ToImmutableDictionary(p=>p.TemplateId,p=>Parse(p,text,hash));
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
