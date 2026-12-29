using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalTitleRule(uint Quest,int Category,ushort Slot,uint Item,ushort Goal,int MinimumLevel,
    string Type,ImmutableArray<int> Data,bool Disabled)
{
    public int SubType {get;init;}=-1;
    public ImmutableArray<int> DungeonLimits {get;init;}=[];
    public ImmutableArray<string> Tags {get;init;}=[];
    public LocalTitleSection? SectionMail {get;init;}
    public ImmutableArray<uint> CounterBosses {get;init;}=[];
    public ImmutableArray<uint> EventActors {get;init;}=[];
    public bool RequiresDimensionCoins {get;init;}
}

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalCloneTitle? CloneTitle {get;init;}
    // 未出现的条目取本版 PVF 初值。0 是已取得的称号，不能在重登时回填初值。
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableDictionary<uint,ushort>? TitleQuestRemaining {get;init;}
    // 已经转成实物的任务称号离簿后仍算达成，不能靠刷新或重登再生成一件。
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableHashSet<uint>? IssuedTitleQuests {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableHashSet<ushort>? PendingTitleSections {get;init;}
}

public static class LocalTitleQuestRules
{
    // 一次命令内，业务计划与存储复核必须使用同一份 PVF。不同服实例不共享配置。
    private static readonly AsyncLocal<ImmutableArray<LocalTitleRule>> Current=new();
    public static ImmutableArray<LocalTitleRule> Catalog=>Current.Value.IsDefault?[]:Current.Value;
    public static IDisposable UseCatalog(ImmutableArray<LocalTitleRule> rules)
    {
        var previous=Current.Value;
        Current.Value=rules;
        return new Restore(previous);
    }
    private sealed class Restore(ImmutableArray<LocalTitleRule> previous):IDisposable
    {
        public void Dispose()=>Current.Value=previous;
    }

    public static LocalCharacter Credit(LocalCharacter character,LocalTitleRule rule,int amount=1)
    {
        if(amount<=0||rule.Disabled||character.Level<rule.MinimumLevel)return character;
        int left=Remaining(character,rule);
        if(left==0)return character;
        var next=Set(character,rule.Quest,(ushort)Math.Max(0,left-amount));
        return left<=amount&&rule.SectionMail is {} section?section.Queue(next,rule.Quest):next;
    }

    public static LocalCharacter Credit(LocalCharacter character,uint quest,int amount=1)
        =>Catalog.FirstOrDefault(r=>r.Quest==quest) is {} rule?Credit(character,rule,amount):character;

    public static LocalCharacter Pickup(LocalCharacter character,LocalDungeonDropReward reward,byte members,Func<uint,bool>? isWhite)
    {
        if(reward.IsGold&&reward.Gold is 7 or 77 or 777 or 1777)return Credit(character,6541);
        if(members>1&&reward.Template is {Kind:LocalItemKind.Equipment or LocalItemKind.Weapon} item
            &&reward.ItemCount==1&&isWhite?.Invoke(item.TemplateId)==true)return Credit(character,6542);
        return character;
    }

    public static LocalCharacter ReturnToTown(LocalCharacter character)
        =>character is {Level:>=70,Gameplay.Progression.Sp:0} ? Credit(character,6539) : character;

    // 普通组队没有共享额度账本。只接受单人局同一角色逐次实扣的收据。
    internal static LocalCharacter DimensionCoins(LocalCharacter hero,LocalDungeonState run,LocalAssetsSnapshot paid)
    {
        if(run.Definition is not {DimensionCoinLimit:>0 and var limit}||run.DeathCycle!=limit
            ||run.RunId==Guid.Empty||run.CharacterId!=hero.Id||paid.CharacterId!=hero.Id||run.TitleGmKill
            ||run.PartyMemberCount!=1||run.PartyActors.Any(id=>id!=hero.Id)||run.DungeonCleared)return hero;
        for(int cycle=1;cycle<=limit;cycle++)
            if(paid.Receipts.GetValueOrDefault($"revive:{run.RunId:N}:{cycle}") is not {Result:"coin:-1;hp/mp:maximum"})
                return hero;
        foreach(var rule in Catalog)
            if(rule is {RequiresDimensionCoins:true,Type:"custom quest",SubType:0,Data:[1,0,1]})
                hero=Credit(hero,rule);
        return hero;
    }

    public static bool OnShelf(LocalCharacter character,LocalTitleRule rule)
        =>character.Gameplay.IssuedTitleQuests?.Contains(rule.Quest)!=true&&Remaining(character,rule)==0;

    public static ushort Remaining(LocalCharacter character,LocalTitleRule rule)
    {
        var profile=character.Gameplay;
        if(profile.TitleQuestRemaining?.TryGetValue(rule.Quest,out ushort value)==true)return value;
        if(rule.Disabled||character.Level<rule.MinimumLevel)return rule.Goal;
        if(profile.Quests.Cleared.ContainsKey(checked((ushort)rule.Quest)))return 0;
        // 能从角色事实重建的条件不接受 C409 自报。
        if(rule.Data is [var target] && rule.Type switch
        {
            "clear quest"=>target is >0 and <=ushort.MaxValue&&profile.Quests.Cleared.ContainsKey((ushort)target),
            "awakening"=>(profile.Progression.GrowType>>4) is >=1 and <=3 && (profile.Progression.GrowType>>4)>=target,
            "level up"=>character.Level>=target,
            _=>false
        })return 0;
        return rule.Goal;
    }

    private static LocalCharacter Set(LocalCharacter character,uint quest,ushort remaining)
    {
        var entries=character.Gameplay.TitleQuestRemaining??ImmutableDictionary<uint,ushort>.Empty;
        return character with {Gameplay=character.Gameplay with {TitleQuestRemaining=entries.SetItem(quest,remaining)}};
    }

    // 本版 6532 在技能实际扣除无色时推进，后续同号称号上报返回 7。装备效果不算。
    public static LocalCharacter SkillCost(LocalCharacter character,LocalSkillMaterialConsumeCommand request)
    {
        var row=request.Rows[0];
        if(row.Action!=2||row.Template!=3037||character.Level<10||character.Gameplay.Quests.Cleared.ContainsKey(6532))return character;
        ushort left=character.Gameplay.TitleQuestRemaining?.GetValueOrDefault(6532u,(ushort)10000)??10000;
        return left==0?character:Set(character,6532,(ushort)(left-Math.Min((uint)left,row.Count)));
    }

    internal static bool CanReport(LocalTitleRule rule,LocalCharacter character,LocalDungeonState run)
    {
        if(rule.Disabled||character.Level<rule.MinimumLevel||run.DungeonCleared||run.InCinematicLayer
            ||run.Phase!=LocalDungeonPhase.Ready||run.RunId==Guid.Empty||run.Definition is null
            ||run.Scene is not {MapId:>0} room||run.CreateCurrentRoom||run.Death is not null
            ||character.Gameplay.Progression.Hp==0||run.ClearedRooms.Contains((room.X,room.Y)))return false;
        return true;
    }

    internal static bool ActionEvent(LocalTitleRule rule,LocalCharacter hero,LocalDungeonState run,LocalRaidState? raid)
    {
        if(rule.EventActors.IsDefaultOrEmpty)return LocalTitleDungeon.FiendCounter(rule,hero,raid,run);
        if(!Catalog.Contains(rule)||run.TitleGmKill||run.CharacterId!=hero.Id||run.Scene is not {} room
            ||run.Definition is not {} dungeon||!run.InitializedRooms.Contains((room.X,room.Y))
            ||!dungeon.Rooms.Any(r=>r.X==room.X&&r.Y==room.Y&&r.MapId==room.MapId)
            ||!rule.DungeonLimits.IsDefaultOrEmpty&&!rule.DungeonLimits.Contains((int)dungeon.Id))return false;
        int first=LocalDungeonNavigation.ActorBase(run);
        for(int i=0;i<room.Monsters.Length;i++)
            if(room.Monsters[i] is {Dummy:false,StoryFriend:false,AiScriptIndex:null} actor
                &&rule.EventActors.Contains(actor.Code)&&!run.DeadActors.Contains((ushort)(first+i)))return true;
        return false;
    }

    // 已登记的称号只刷新。只有未完成的任务才需要验证这次动作能否推进。
    internal static bool CanAdvance(LocalTitleRule rule,LocalCharacter character,LocalDungeonState run)
    {
        // 本版希洛克攻坚样本中，单独的伤害、同时未命中及觉醒上报均未推进。
        // 挑战和普通地下城有各自的入口，不按频道或队伍人数推断。
        if(run.Gate==LocalSirocoRun.Gate&&rule.Quest is 6534 or 6536 or 6597)return false;
        if(rule.Quest==6597)return rule.Type=="custom quest"&&(character.Gameplay.Progression.GrowType>>4) is >=1 and <=3;
        var room=run.Scene!;
        if(!(rule.Quest is >=6533 and <=6535&&rule.Type=="get score"||rule.Quest==6536&&rule.Type=="custom quest"))return false;
        int first=LocalDungeonNavigation.ActorBase(run),required=rule.Quest==6536?5:1;
        for(int i=0;i<room.Monsters.Length;i++)
            if(room.Monsters[i] is {Code:not (0 or 56718),Dummy:false}&&!run.DeadActors.Contains((ushort)(first+i))
                &&--required==0)return true;
        return false;
    }
}

public sealed record LocalTitleQuestCommand(LocalTitleRule Rule,uint Count,ushort Sequence):SessionCommand
{
    // 由服务端对照迁移簿中的分类、槽位、物品后提供，线上请求没有这个字段。
    public ushort? ImportedFor {get;init;}
    public bool CounterEvent {get;init;}
}
internal sealed record LocalTitleReports(Guid Run,ImmutableHashSet<(uint Quest,ushort Sequence)> Accepted):IModuleState;
public sealed record LocalTitleQuestOutcome(LocalGameplayStatus Result,LocalAccountSnapshot Account):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges {get;init;}=[];
}

// 本局已受理的上报随事务提交才发布。同一事件重传不再扣次，不同序号的相同背击均有效。
public sealed record LocalTitleReviewCommand(ushort CharacterId,long Revision,bool Inventory,bool TownTime):SessionCommand;

public sealed partial class LocalTitleQuestExecutor(ILocalAssetsStore store,ICommandExecutor inner,
    Func<ImmutableArray<LocalTitleRule>>? catalog=null,
    Func<LocalCharacter,LocalAssetsSnapshot,ImmutableArray<LocalTitleRule>,long,LocalCharacter>? inventory=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        using var scope=catalog==null?null:LocalTitleQuestRules.UseCatalog(catalog());
        if(command is LocalCloneTitleCommand clone)return await CloneAsync(clone,context,token);
        if(command is LocalTitleReviewCommand review)return await ReviewAsync(review,context,token);
        if(command is not LocalTitleQuestCommand report)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Result(LocalGameplayStatus status)=>new("LocalTitleQuest",new LocalTitleQuestOutcome(status,account));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGameplayStatus.LeaseLost);
        var rule=report.Rule;
        if(report.Count!=1||account.Selected is not {Gameplay.Initialized:true} character
            ||context.Snapshot.Get<LocalDungeonState>() is not {} run||!run.Current(account)
            ||context.Snapshot.Get<LocalDungeonSettlementState>()?.Current(account,run)==true
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||!LocalTitleQuestRules.CanReport(rule,character,run))return Result(LocalGameplayStatus.Rejected);
        if(report.ImportedFor is {} owner&&owner!=character.Id)return Result(LocalGameplayStatus.Rejected);
        if(report.CounterEvent&&!LocalTitleQuestRules.ActionEvent(rule,character,run,context.Snapshot.Get<LocalRaidState>()))
            return Result(LocalGameplayStatus.Rejected);
        ushort left=report.ImportedFor!=null?(ushort)0:LocalTitleQuestRules.Remaining(character,rule);
        if(left==0)return Result(rule.Category==1?LocalGameplayStatus.Unchanged:LocalGameplayStatus.Rejected);
        if(!report.CounterEvent&&!LocalTitleQuestRules.CanAdvance(rule,character,run))return Result(LocalGameplayStatus.Rejected);
        var prior=context.Snapshot.Get<LocalTitleReports>();
        var accepted=prior?.Run==run.RunId?prior.Accepted:ImmutableHashSet<(uint,ushort)>.Empty;
        var key=(rule.Quest,report.Sequence);
        if(accepted.Contains(key))return Result(LocalGameplayStatus.Unchanged);
        var next=LocalTitleQuestRules.Credit(character,rule);
        return await SaveAsync(account,next,left==1?LocalGameplayStatus.Completed:LocalGameplayStatus.Progressed,
            new LocalTitleReports(run.RunId,accepted.Add(key)),token);
    }

    private async ValueTask<CommandEffect> ReviewAsync(LocalTitleReviewCommand request,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Result(LocalGameplayStatus status)=>new("LocalTitleReview",new LocalTitleQuestOutcome(status,account));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGameplayStatus.LeaseLost);
        if(account.Selected is not {Gameplay.Initialized:true} hero||hero.Id!=request.CharacterId||hero.Revision!=request.Revision)
            return Result(LocalGameplayStatus.Rejected);
        var next=hero;
        if(account.Phase==LocalEntryPhase.TownReady&&hero.Gameplay.PendingTitleSections is {Count:>0})
            next=LocalTitleSection.Deliver(next,DateTimeOffset.UtcNow);
        if(request.TownTime&&account.Phase==LocalEntryPhase.TownReady&&context.Snapshot.Get<LocalDungeonState>()?.Current(account)!=true)
            next=LocalTitleQuestRules.Credit(next,6595);
        LocalAssetsSnapshot? assets=null;
        if(request.Inventory&&inventory!=null)
        {
            assets=context.Snapshot.Get<LocalAssetsSnapshot>();
            if(assets?.Current(account)!=true)
            {
                try{assets=await store.ReadAssetsAsync(account,token);}
                catch(LocalEntryLeaseException){return Result(LocalGameplayStatus.LeaseLost);}
                catch(LocalEntryPersistenceException){return Result(LocalGameplayStatus.PersistenceFailure);}
            }
            next=inventory(next,assets,LocalTitleQuestRules.Catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }
        return next==hero?Result(LocalGameplayStatus.Unchanged)
            :await SaveAsync(account,next,LocalGameplayStatus.Completed,null,token,assets);
    }

    private async ValueTask<CommandEffect> SaveAsync(LocalAccountSnapshot account,LocalCharacter next,LocalGameplayStatus status,
        LocalTitleReports? reports,CancellationToken token,LocalAssetsSnapshot? assets=null)
    {
        CommandEffect Result(LocalGameplayStatus failure)=>new("LocalTitleQuest",new LocalTitleQuestOutcome(failure,account));
        try
        {
            var before=assets??await store.ReadAssetsAsync(account,token);
            var write=await store.PrepareGameplayChangeAsync(account,before,next,before,token);
            try
            {
                if(next.Gameplay.Mailbox==account.Selected!.Gameplay.Mailbox)
                    LocalPreparedGameplayProof.Validate(write,account,before,next,before);
                else LocalCommerceExecutor.ValidatePrepared(account,before,next,
                    LocalBattlePassGameplayProgress.Normalize(write,account,before,next,before),write.ProposedAccount,write.ProposedAssets);
                var success=new LocalTitleQuestOutcome(status,write.ProposedAccount)
                {StateChanges=reports==null?[write.ProposedAccount,write.ProposedAssets]:[write.ProposedAccount,write.ProposedAssets,reports]};
                return new("LocalTitleQuest",Prepared:new LocalDungeonPreparedEffect(write,
                    new("LocalTitleQuest",success),Result(LocalGameplayStatus.PersistenceFailure)));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalGameplayStatus.LeaseLost);}
        catch(LocalEntryPersistenceException){return Result(LocalGameplayStatus.PersistenceFailure);}
    }
}
