using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog
{
    // 此版 quest.lst 仅登记 12443–46。Blade_Act_01..12 的编号由 PVF 前置、
    // worldmap 199/200 的进行中行以及副本的 quest connection 交叉确认。
    private void PrepareBladeStory(ResourceIndex index,HashSet<ushort>? selected,
        ImmutableDictionary<ushort,LocalQuestDefinition>.Builder rows,
        ImmutableDictionary<ushort,LocalQuestExperiencePolicy>.Builder policies)
    {
        if(!index.Entries.ContainsKey(12443))return;
        for(ushort id=12450;id<=12461;id++)
        {
            if(rows.ContainsKey(id)||selected is not null&&!selected.Contains(id))continue;
            string path=$"Contents/2021/Blade_Scenario/Quest/Act/Blade_Act_{id-12449:00}.qst";
            string text=resources.ReadText(path,1048576);
            var story=Parse(id,text);
            if(story is not {Job:11,Grow:5,Grade:"epic",Parent:0,AwakeningAward:null,AdvancementChain:0}
                ||(id==12450?!story.Required.IsEmpty:story.Required is not [[var prior]]||prior!=id-1)
                ||(id==12451?story is not {Kind:LocalQuestKind.MeetNpc,Data:[100000775]}
                    :story.Kind!=LocalQuestKind.ClearMap||story.DestinationDungeons is not [var dungeon]
                    ||dungeon!=(id==12450?100002458:100002459+id-12452)))
                throw new InvalidDataException($"Blade story {id} does not match the scenario chain");
            rows.Add(id,story);
            policies.Add(id,ExperiencePolicy(text));
        }
    }
}
