using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog
{
    private static void RequireDuelStory(ushort id,string text,string grade,LocalQuestKind kind,int subtype,ImmutableArray<int> data)
    {
        ImmutableArray<int> Data(string name)=>LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,name));
        int Scalar(string name)=>LocalGameplayResourceText.Scalar(text,name,int.MinValue);
        var prior=LocalGameplayResourceText.Blocks(text,"pre required quest").Select(b=>LocalGameplayResourceText.Integers(b)).ToArray();
        bool followsPrevious=prior is [[var previous]]&&previous==id-1;
        var npc=Scalar("npc index");var target=Scalar("complete npc index");
        if(LocalQuestDuelTraining.IsKnown(id))
        {
            // 两个独立前置块表示任一分支，不能将 2674 和 2678 合成同一组。
            if(kind!=LocalQuestKind.DuelTraining||grade!="side"||subtype!=-1||!LocalQuestDuelTraining.Matches(id,data)
                ||npc!=323||target!=-1||(id==2679?prior is not [[2674],[2678]]:!followsPrevious)
                ||Data("level") is not [var level,10000]||level!=(id is >=2676 and <=2678?85:50)
                ||id>=2676&&(Scalar("pvp private expose")!=(id==2679?2:1)
                    ||(id,Data("reward int data")) is not ((2676 or 2677,[0,0]) or (2678,[10092947,1000]) or (2679,[100331546,1]))))
                throw new InvalidDataException("Training quest differs from the supported native chain");
            return;
        }
        bool valid=(id,kind,subtype,npc,target,data) switch
        {
            (4740,LocalQuestKind.MeetNpc,-1,6,159,[159])=>prior.Length==0&&Scalar("exposed by npc")==0,
            (4742,LocalQuestKind.DuelRank,8,157,-1,[1]) or (4744,LocalQuestKind.DuelRank,8,158,-1,[2])=>followsPrevious,
            _=>false
        };
        if(!valid||grade!="epic"||Data("level") is not [35,10000]||Data("reward int data") is not [0,0])
            throw new InvalidDataException("Duel story objective differs from the arena lesson");
    }
}
