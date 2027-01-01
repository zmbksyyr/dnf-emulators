using Serve100.Game;
using static Serve100.Infrastructure.Resources.LocalGameplayResourceText;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog:ILocalGuildFestivalCatalog
{
    // The normal quest catalog intentionally rejects [event] quests. Only the merchant's
    // mission ticket can authorize this daily objective and only a real guild clear can finish it.
    private readonly Lazy<LocalGuildFestivalMission?> _festivalMission=new(()=>ReadFestivalMission(resources));
    public LocalGuildFestivalMission? FestivalMission=>_festivalMission.Value;

    private static LocalGuildFestivalMission? ReadFestivalMission(PvfResourceProvider provider)
    {
        if(!provider.ReadIndex("stackable",1048576).Entries.TryGetValue(LocalGuildFestival.Ticket,out string? path))return null;
        var action=Section(provider.ReadText(path,32768),"action type");
        const string tag="`[accept mission]`";
        if(!action.StartsWith(tag,StringComparison.Ordinal)||!int.TryParse(action[tag.Length..],out int id)||id is <=0 or >=30000)return null;
        if(!provider.ReadIndex("quest",1048576).Entries.TryGetValue(id,out string? questPath))return null;
        string text=provider.ReadText(questPath,32768);
        var data=Integers(Section(text,"int data"));
        var level=Integers(Section(text,"level"));
        var reward=Integers(Section(text,"reward int data"));
        if(Scalar(text,"event",0)!=1||Tag(Section(text,"grade"))!="daily mission"
            ||Tag(Section(text,"type"))!="clear a dungeon"||Scalar(text,"sub type",-1)!=6
            ||Scalar(text,"complete npc index",0)!=-1||level is not [>0,>=100]||data is not [>0,-1]
            ||!LocalCountedDungeon.Guild((uint)data[0])||Tag(Section(text,"reward type"))!="item"
            ||reward is not [>0,>0]||reward[0]!=LocalGuildFestival.QuestBox)return null;
        return new((ushort)id,level[0],(uint)data[0],(uint)reward[0],(uint)reward[1]);
    }
}
