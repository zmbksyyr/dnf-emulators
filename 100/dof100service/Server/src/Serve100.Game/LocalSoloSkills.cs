using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalSoloSkillCommand(Guid Run,int Round,ushort Skill,ILocalSkillCatalog Catalog):SessionCommand;

// 台湾 EventSkillUseCN → RecordDrillSkill。仅留本局连招凭据，四胜由 C39 另行核定。
public sealed record LocalSoloSkills(ushort First,long Milliseconds,int Round,bool Combined=false)
{
    private sealed record Outcome(LocalDungeonState Run):IModuleOutcome
    {
        public string Status=>Run.SoloSkills!.Combined?"Combined":"Started";
        public ImmutableArray<IModuleState> StateChanges=>[Run];
    }

    public static CommandEffect Record(LocalSoloSkillCommand action,CommandContext context,long now)
    {
        var ignored=new CommandEffect("SoloSkillIgnored");
        // C39 已将非本人击杀的课次置为无效，后续 C38 不能再补凭据。
        if(action.Skill==0||context.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} hero} account
            ||!LocalEntryRules.Owns(account,context.SessionId)||!hero.Gameplay.Initialized||hero.Gameplay.Progression.Hp==0
            ||context.Snapshot.Get<LocalDungeonState>() is not
                {SoloLesson:{Combined:true} lesson,Phase:LocalDungeonPhase.Ready,Death:null,DeathCycle:0,
                 DungeonCleared:false,PartyMemberCount:1,TitleGmKill:false,SoloLessonInvalid:false} run
            ||run.RunId!=action.Run||!run.Current(account)||lesson.Dungeon!=run.Definition?.Id
            ||run.SoloSkills?.Combined==true||action.Round!=run.DeadActors.Count||action.Round>=4
            ||!run.InitializedRooms.Contains((0,0))
            ||!hero.Gameplay.Skills.Any(s=>s.Id==action.Skill&&s.Level>0)
            ||action.Catalog.Get(hero.Job,action.Skill) is not {Active:true})return ignored;
        try{LocalTournamentRules.Validate(run);}
        catch(InvalidDataException){return ignored;}
        LocalSoloSkills next=new(action.Skill,now,action.Round);
        if(run.SoloSkills is {} first&&now>=first.Milliseconds&&now-first.Milliseconds<=12000
            &&action.Round-first.Round is 0 or 1)
        {
            // 重复动作不能延长时间窗，也不把第一招挪到后一轮。
            if(action.Skill==first.First)return ignored;
            next=first with {Combined=true};
        }
        return new("SoloSkill",new Outcome(run with {SoloSkills=next}));
    }
}
