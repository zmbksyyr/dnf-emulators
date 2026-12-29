using System.Collections.Immutable;

namespace Serve100.Game;

// 典藏 1.2 GameServer.SoloDuel。借用武斗大会的四轮对手，绝不累计普通大会、觉醒任务或真人段位。
public sealed record LocalSoloLesson(string Name,ushort Quest,bool Title,int Goal,uint Dungeon,bool Combined)
{
    public string? Acceptance {get;init;}
    public byte OpponentLevel {get;init;}
}

public static class LocalSoloLessons
{
    public static bool AtAisha(LocalCharacter c)=>c is {Town:39,Area:0,Level:>=35}
        &&Math.Abs((long)c.X-1934)<=160&&Math.Abs((long)c.Y-162)<=110;

    public static LocalSoloLesson? Resolve(string name,ILocalQuestCatalog quests,ImmutableArray<LocalTitleRule> titles=default)
    {
        int mode=name switch {"单挑"=>0,"擂台"=>1,"配合"=>2,"个人"=>3,_=>-1};
        if(mode>=0)
        {
            var q=quests.All.SingleOrDefault(q=>q is {Kind:LocalQuestKind.SoloDuel,UnsupportedReason:null}
                &&q.Data[1]==mode);
            return q is null?null:new(name,q.Id,false,q.Data[0],mode==3?124u:123u,mode==2);
        }
        // 两个 custom quest 条件相同，按本版称号簿所给的奖励物品区分双胜与助阵。
        if(titles.IsDefault)titles=LocalTitleQuestRules.Catalog;
        var rule=titles.SingleOrDefault(t=>!t.Disabled&&name switch
        {
            "独胜"=>t is {Type:"pvp quest",SubType:1,Data:[5,0],Goal:5,Item:26701},
            "双胜"=>t is {Type:"custom quest",SubType:0,Data:[1,0,1],Goal:30,Item:26702},
            "助阵"=>t is {Type:"custom quest",SubType:0,Data:[1,0,1],Goal:30,Item:26703},
            _=>false
        });
        return rule is null?null:new(name,checked((ushort)rule.Quest),true,rule.Goal,123,name=="助阵");
    }

    public static LocalSoloLesson? Bind(LocalCharacter hero,ILocalQuestCatalog quests,LocalSoloLesson requested)
    {
        if(!AtAisha(hero)||!hero.Gameplay.Initialized||Resolve(requested.Name,quests)!=requested)return null;
        var bound=requested with {OpponentLevel=(byte)Math.Min(100,hero.Level+(requested.Dungeon==124?5:0))};
        if(requested.Title)
        {
            var title=LocalTitleQuestRules.Catalog.Single(r=>r.Quest==requested.Quest);
            var first=quests.All.FirstOrDefault(q=>q is {Kind:LocalQuestKind.DuelRank,Data:[1],UnsupportedReason:null});
            if(first is null||!first.Targets.IsEmpty&&!first.Targets.Any(t=>t.Matches(hero))
                ||first.NonTargets.Any(t=>t.Matches(hero))||hero.Level<title.MinimumLevel
                ||LocalTitleQuestRules.Remaining(hero,title)==0)return null;
            return bound;
        }
        if(quests.Get(requested.Quest) is not {} q||!LocalQuestsRules.IsCurrentDungeonCandidate(hero,q,quests)
            ||hero.Gameplay.Quests.Active[q.Id] is not {Remaining:[>0],GmReady:false} active)return null;
        return bound with {Acceptance=LocalQuestDuelTraining.AcceptanceKey(active)};
    }

    public static LocalCharacter Win(LocalCharacter hero,ILocalQuestCatalog quests,LocalDungeonState run)
    {
        if(run.SoloLesson is not {} lesson||run.Definition?.Id!=lesson.Dungeon||run.PartyMemberCount!=1
            ||hero.Id!=run.CharacterId||run.TitleGmKill||run.SoloLessonInvalid||run.Death!=null||run.DeathCycle>0||hero.Gameplay.Progression.Hp==0)
            return hero;
        LocalTournamentRules.Validate(run);
        int wins=run.DeadActors.Count;
        bool earned=lesson.Name switch
        {
            "单挑" or "个人" or "独胜"=>wins>0,
            "双胜"=>wins is 2 or 4,
            "擂台"=>wins==4,
            "配合" or "助阵"=>wins==4&&run.SoloSkills?.Combined==true,
            _=>false
        };
        if(!earned)return hero;
        if(lesson.Title)return LocalTitleQuestRules.Credit(hero,lesson.Quest);
        if(quests.Get(lesson.Quest) is not {Kind:LocalQuestKind.SoloDuel} q
            ||!LocalQuestsRules.IsCurrentDungeonCandidate(hero,q,quests)
            ||hero.Gameplay.Quests.Active[q.Id] is not {Remaining:[>0],GmReady:false} active
            ||LocalQuestDuelTraining.AcceptanceKey(active)!=lesson.Acceptance)return hero;
        string key=$"solo-win:{run.RunId:N}:{wins}";
        return active.Receipts.Contains(key)?hero:LocalQuestsRules.Set(hero,q.Id,active with
            {Remaining=[active.Remaining[0]-1],Receipts=active.Receipts.Add(key)});
    }

    internal static void ValidateActive(LocalQuestDefinition q,LocalActiveQuest active)
    {
        string acceptance=LocalQuestDuelTraining.AcceptanceKey(active);
        if(active.Remaining[0]+active.Receipts.Count-1!=q.Data[0]||active.Receipts.Any(k=>k!=acceptance&&
            (k.Split(':') is not ["solo-win",var id,var round]||!Guid.TryParseExact(id,"N",out var run)||run==Guid.Empty
                ||round is not ("1" or "2" or "3" or "4")||q.Data[1] is 1 or 2&&round!="4")))
            throw new InvalidDataException("Duel lesson progress differs from committed rounds");
    }
}
