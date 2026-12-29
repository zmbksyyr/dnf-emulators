using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog
{
    private LocalQuestDefinition PrepareHopeMission(LocalQuestDefinition quest)
    {
        const int budget=1024*1024;
        string info=resources.ReadText("etc/dungeonetc/operationhopedungeoninfo.etc",budget);
        var missions=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(info,"mission info list"));
        int area=missions.IndexOf(quest.Id);
        if(area<0)throw new InvalidDataException("Operation Hope mission has no area");
        uint target=checked((uint)quest.Data[2]);
        string path=resources.ReadIndex("monster",budget).Entries[target];
        if(!path.Contains("/QuestClearCheck/",StringComparison.OrdinalIgnoreCase))
            return quest with {HopeMission=new((byte)area,[],[])};

        string mob=resources.ReadText(path,budget);
        string proc=LocalGameplayResourceText.Section(mob,"proc action").Trim('`');
        string act=resources.ReadText(path[..(path.LastIndexOf('/')+1)]+proc,budget);
        var groups=LocalGameplayResourceText.Blocks(act,"IS INDEX");
        if(groups.Length!=2||LocalGameplayResourceText.Section(act,">=")!="1"
            ||LocalGameplayResourceText.Section(act,"<=")!="0"||!act.Contains("[GET OUT]",StringComparison.Ordinal))
            throw new InvalidDataException("Operation Hope counter has no supported wave condition");
        var arms=LocalGameplayResourceText.Integers(groups[0]);
        // Keepercliff 的第二组重复了一个杂兵并漏写触发者。台湾版 HoldsCounter 也要求触发者退场。
        var holds=LocalGameplayResourceText.Integers(groups[1]).Union(arms).ToImmutableArray();
        return quest with {HopeMission=new((byte)area,arms,holds),Hash=Hash(quest.Hash+"\n"+act)};
    }
}
