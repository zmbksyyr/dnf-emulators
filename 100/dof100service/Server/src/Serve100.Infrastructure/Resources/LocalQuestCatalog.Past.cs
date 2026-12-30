using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog
{
    public ImmutableArray<LocalPastQuestDefinition> PastQuests {get;private set;}=[];
    public ImmutableArray<LocalPastQuestDefinition> SceneParents {get;private set;}=[];

    // N342 仅跟随主线的无奖场景标志，不把普通分支或可领取的任务作为跳过奖励。
    private static bool InvisibleScene(string text)
    {
        string Tag(string name)=>LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,name));
        ImmutableArray<int> Data(string name)=>LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,name));
        return Tag("grade")=="invisible"&&Tag("type")=="meet npc"&&Data("int data") is [-1]
            &&Data("npc index") is [-1]&&Data("complete npc index") is [-1]
            &&Tag("reward type")=="item"&&Data("reward int data") is [0,0];
    }
    public static LocalPastQuestDefinition? ParsePast(ushort id,string text)
    {
        string Tag(string name)=>LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,name));
        int Scalar(string name,int fallback)=>LocalGameplayResourceText.Scalar(text,name,fallback);
        ImmutableArray<int> Data(string name)=>LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,name));
        string grade=Tag("grade");if(grade is not ("epic" or "sub"))return null;
        // Progress skipping must not impersonate an account/event, class change,
        // skill award. Only verified invisible scene switches are bound later.
        if(new[]{"account quest","is account quest","account collision quest","event quest","check skill on clear"}
            .Any(tag=>LocalGameplayResourceText.Blocks(text,tag).Length>0)
            ||Scalar("event",0)!=0||Scalar("is event",0)!=0||Scalar("is account",0)!=0
            ||Scalar("creature kind",-1)>=0||Scalar("expert job type",-1)>=0||Scalar("exposed by npc",1)==0
            ||Scalar("job change quest",0)!=0||Tag("reward type") is not ("" or "item"))return null;
        ushort Id(int value)=>value is >0 and <30000?(ushort)value:throw new InvalidDataException("Past quest dependency is outside native bounds");
        var levels=Data("level");if(levels.IsEmpty||levels.Length>2||levels[0] is <1 or >255||levels.Length==2&&levels[1]<levels[0])
            throw new InvalidDataException("Past quest level is invalid");
        var jobs=LocalGameplayResourceText.Blocks(text,"job").Select(Job).Distinct().ToArray();
        if(jobs.Length>1)throw new InvalidDataException("Conflicting past quest job");
        var parents=LocalGameplayResourceText.Blocks(text,"main quest").Select(LocalGameplayResourceText.Integers).ToArray();
        if(parents.Any(row=>row.Length!=1)||parents.Select(row=>row[0]).Distinct().Count()>1)throw new InvalidDataException("Conflicting past quest parent");
        ushort parent=parents.Length==0? (ushort)0:Id(parents[0][0]);
        if(grade=="sub"&&parent==0)return null;
        int grow=Scalar("grow type",-1),awakening=Scalar("grow number",-1);
        if(grow is <-1 or >5||awakening is <-1 or >3)throw new InvalidDataException("Past quest character branch is invalid");
        var required=LocalGameplayResourceText.Blocks(text,"pre required quest")
            .Select(block=>LocalGameplayResourceText.Integers(block).Select(Id).ToImmutableArray()).ToImmutableArray();
        if(required.Any(group=>group.IsEmpty))throw new InvalidDataException("Empty past quest prerequisite group");
        var answers=ImmutableArray.CreateBuilder<(ushort,byte)>();
        foreach(string block in LocalGameplayResourceText.Blocks(text,"pre required quest answer"))
        {
            var row=LocalGameplayResourceText.Integers(block);
            if(row.IsEmpty||row.Length%2!=0)throw new InvalidDataException("Invalid past quest answer branch");
            for(int i=0;i<row.Length;i+=2)
            {if(row[i+1] is <0 or >=255)throw new InvalidDataException("Invalid past quest answer");answers.Add((Id(row[i]),(byte)row[i+1]));}
        }
        var children=ImmutableArray<ushort>.Empty;
        if(Tag("type")=="quest clear")
        {
            var data=Data("int data");
            if(Scalar("sub type",-1)!=2||data.IsEmpty||data.Length>511)throw new InvalidDataException("Unsupported past quest child tree");
            children=data.Select(Id).ToImmutableArray();
            if(children.Distinct().Count()!=children.Length)throw new InvalidDataException("Duplicate past quest child");
        }
        var collisions=LocalGameplayResourceText.Blocks(text,"collision quest").SelectMany(block=>LocalGameplayResourceText.Integers(block)).Select(Id).ToImmutableArray();
        byte choices=Tag("type")=="question"?LocalQuestQuestionResources.Parse(id,grade,Scalar("sub type",-1),Data("int data"),text):(byte)0;
        return new(Id(id),(byte)levels[0],jobs.Length==0?-1:jobs[0],grow,awakening,grade=="epic",parent,children,required,
            answers.ToImmutable(),collisions,StoryContinuationTargets(id,text),Targets(text,"non target character"),Hash(text)){QuestionChoices=choices};
    }
}
