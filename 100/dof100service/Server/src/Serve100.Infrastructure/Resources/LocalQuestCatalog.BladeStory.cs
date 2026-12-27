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
            rows.Add(id,Parse(id,text));
            policies.Add(id,ExperiencePolicy(text));
        }
    }
}
