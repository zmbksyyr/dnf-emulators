using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog
{
    private Dictionary<int,ImmutableArray<uint>>? _petQuestForms;

    // QST 的进化奖励是种族号。只反查本版装备表已孵化的 [creature]，蛋与成宠可以同种。
    private Dictionary<int,ImmutableArray<uint>> ReadPetQuestForms()
    {
        var forms=new List<(int Species,uint Template)>();
        foreach(var (id,path) in resources.ReadCommerceIndex("equipment").Entries)
        {
            if(!path.StartsWith("equipment/creature/",StringComparison.OrdinalIgnoreCase))continue;
            string text=resources.ReadCommerceText(path);
            if(CommerceResourceTexts.Section(text,"equipment type").Trim()!="`[creature]` 0"
                ||CommerceResourceTexts.Section(text,"sub type").Trim()!="0")continue;
            if(int.TryParse(CommerceResourceTexts.Section(text,"creature species"),out int species)&&species>0)
                forms.Add((species,checked((uint)id)));
        }
        return forms.GroupBy(f=>f.Species).ToDictionary(g=>g.Key,g=>g.Select(f=>f.Template).Order().ToImmutableArray());
    }

    private LocalPetQuestDefinition PreparePetQuest(string text)
    {
        const int budget=1024*1024;
        int Field(string source,string name)=>LocalGameplayResourceText.Scalar(source,name,-1);
        string Tag(string name)=>LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,name));
        int kind=Field(text,"creature kind"),level=Field(text,"creature level");
        var species=resources.ReadIndex("creature",budget).Entries;
        var forms=_petQuestForms??=ReadPetQuestForms();
        if(!species.TryGetValue(kind,out var sourcePath)||!forms.TryGetValue(kind,out var sources))
            throw new InvalidDataException("Pet quest has no equipped source species");
        string source=resources.ReadText(sourcePath,budget);
        if(Field(source,"evolution quest")!=1||Field(source,"evolution level")!=level
            ||level<Field(source,"start level")||level>Field(source,"max level"))
            throw new InvalidDataException("Creature evolution does not match the quest level");
        var award=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"reward int data"));
        if(Tag("type")=="meet npc"&&Tag("reward type")=="item"&&award is [0,0])
            return new(kind,(byte)level,0,sources,null,0);
        if(Tag("reward type")!="creature evolution"||award is not [var next]||next<=0)
            throw new InvalidDataException("Pet evolution requires one target species");
        var choices=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(source,"evolution creature multy id"));
        bool allowed=choices.IsEmpty?Field(source,"evolution creature id")==next:
            choices[0]==choices.Length-1&&choices.AsSpan()[1..].Contains(next);
        if(!allowed||!species.TryGetValue(next,out var targetPath)||!forms.TryGetValue(next,out var outputs)||outputs.Length!=1)
            throw new InvalidDataException("Pet evolution has no unique permitted output form");
        string target=resources.ReadText(targetPath,budget);
        int start=Field(target,"start level"),minimum=Math.Max(level,start);
        var thresholds=LocalGameplayResourceText.Integers(resources.ReadText("creature/exptable.tbl",budget));
        if(start<1||minimum>Field(target,"max level")||minimum>thresholds.Length+1)
            throw new InvalidDataException("Pet evolution level is outside the target experience table");
        string equipment=resources.ReadCommerceIndex("equipment").Entries[outputs[0]];
        var output=LocalPvfSpecialTemplates.Parse(outputs[0],resources.ReadCommerceText(equipment),resources.Probe(equipment).Sha256);
        return new(kind,(byte)level,next,sources,output,minimum==1?0u:checked((uint)thresholds[minimum-2]))
            {MinimumOutputLevel=(byte)start};
    }
}
