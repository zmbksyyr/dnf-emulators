using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public enum LocalQuestKind { MeetNpc,ClearMap,HuntEnemy,HuntMonster,Seeking,SeekAndMeetNpc,QuestClear,ReachRange,ClearCondition,Unsupported }
public enum LocalQuestDungeonEventKind { MonsterKilled,RoomCleared,DungeonCleared }
public sealed record LocalQuestDungeonEvent(string Key,int Dungeon,LocalQuestDungeonEventKind Kind,int MonsterCode=0,int MonsterKind=1,uint MapId=0);
public sealed record LocalQuestTarget(int Job,int Grow,int Awakening)
{public bool Matches(LocalCharacter c)=> (Job<0||Job==c.Job)&&(Grow<0||Grow==(c.Gameplay.Progression.GrowType&15))&&(Awakening<0||Awakening==(c.Gameplay.Progression.GrowType>>4));}
public sealed record LocalQuestItemRequirement(uint Template,uint Count);
public sealed record LocalQuestRewardRow(LocalQuestItemRequirement Item,int Job=-1,int Grow=-1);
public sealed record LocalQuestAwakening(byte Job,byte Grow);
public sealed record LocalQuestDefinition(ushort Id,LocalQuestKind Kind,int Subtype,ImmutableArray<int> Data,string Hash,
    byte MinimumLevel,byte MaximumLevel,int Job,int Grow,int Awakening,string Grade,ushort Parent,
    ImmutableArray<ImmutableArray<ushort>> Required,ImmutableArray<(ushort Quest,byte Answer)> Answers,
    ImmutableArray<ushort> Collisions,ImmutableArray<LocalQuestTarget> Targets,ImmutableArray<LocalQuestTarget> NonTargets,
    ImmutableArray<ushort> Children,ImmutableArray<LocalQuestItemRequirement> Materials,ImmutableArray<LocalQuestItemRequirement> Rewards,
    LocalQuestAwakening? AwakeningAward,string? UnsupportedReason=null)
{
    public bool CanAbandon {get;init;}=true;
    public ImmutableArray<LocalQuestRewardRow> RewardRows {get;init;}=[];
    public ImmutableArray<int> DestinationDungeons {get;init;}=[];
}
public interface ILocalQuestCatalog
{
    LocalQuestDefinition? Get(ushort id);
    ImmutableArray<LocalQuestDefinition> All {get;}
    uint ExperienceReward(LocalQuestDefinition quest,byte level);
}
public sealed record LocalQuestAcceptCommand(ushort Id) : SessionCommand;
public sealed record LocalQuestAbandonCommand(ushort Id) : SessionCommand;
public sealed record LocalQuestTriggerCommand(ushort Id,byte Trigger,byte Increment) : SessionCommand;
public sealed record LocalQuestCompleteCommand(ushort Id,ushort Selection=ushort.MaxValue,ushort Multiplier=1,ushort Tail=ushort.MaxValue) : SessionCommand;
public sealed record LocalQuestCompletionReceipt(ushort QuestId,string ObjectiveHash,uint ExperienceAward,byte Level,ushort Sp,byte GrowType,
    ImmutableArray<LocalAssetGrant> Rewards);

public static class LocalQuestsRules
{
    public static string? AcceptanceIssue(LocalCharacter c,LocalQuestDefinition q,ILocalQuestCatalog catalog)
    {
        var state=c.Gameplay.Quests;
        if(!c.Gameplay.Initialized)return "Gameplay is not initialized";
        if(q.UnsupportedReason is {} unsupported)return unsupported;
        if(q.Id is 0 or >=30000 || q.Kind==LocalQuestKind.Unsupported)return "Quest has no supported objective owner";
        if(state.Cleared.GetValueOrDefault(q.Id)!=0)return "Quest is already cleared";
        if(c.Level<q.MinimumLevel || c.Level>q.MaximumLevel || q.Job>=0&&q.Job!=c.Job
            || q.Grow>=0&&q.Grow!=(c.Gameplay.Progression.GrowType&15) || q.Awakening>=0&&q.Awakening!=(c.Gameplay.Progression.GrowType>>4))return "Quest level or character branch does not match";
        if(!q.Targets.IsEmpty&&!q.Targets.Any(t=>t.Matches(c)) || q.NonTargets.Any(t=>t.Matches(c)))return "Quest target character does not match";
        if(!q.Required.IsEmpty&&!q.Required.Any(group=>group.All(id=>catalog.Get(id) is not null&&state.Cleared.GetValueOrDefault(id)!=0)))return "Quest prerequisite is not cleared";
        if(q.Answers.Any(a=>state.Cleared.GetValueOrDefault(a.Quest)!=a.Answer+1))return "Quest answer branch does not match";
        if(q.Collisions.Any(id=>state.Cleared.GetValueOrDefault(id)!=0 || state.Active.ContainsKey(id)))return "Quest collision is active or cleared";
        if(q.Parent!=0)
        {
            var parent=catalog.Get(q.Parent);int at=parent?.Children.IndexOf(q.Id)??-1;
            if(!state.Active.ContainsKey(q.Parent)||at<0||parent!.Children.Take(at).Any(id=>state.Cleared.GetValueOrDefault(id)==0))return "Quest parent or preceding child is not cleared";
        }
        return null;
    }
    public static LocalCharacter Accept(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,ILocalQuestCatalog catalog)
    {
        if(c.Gameplay.Quests.Active.TryGetValue(q.Id,out var existing)){ValidateActive(q,existing);return c;}
        if(AcceptanceIssue(c,q,catalog) is {} issue)throw new InvalidDataException(issue);
        if(c.Gameplay.Quests.Active.Count>=20)throw new InvalidDataException("Active quest capacity is full");
        ImmutableArray<uint> remaining=q.Kind is LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster
            ?q.Data.Chunk(q.Kind==LocalQuestKind.HuntEnemy?5:4).Select(r=>(uint)r[^1]).ToImmutableArray()
            :[(uint)(q.Kind==LocalQuestKind.ClearCondition&&q.Subtype==11&&q.Data[2]>1?q.Data[2]:1)];
        var active=new LocalActiveQuest(q.Hash,remaining,ImmutableHashSet<string>.Empty);
        return c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.Add(q.Id,active)}}};
    }
    public static LocalCharacter Abandon(LocalCharacter c,ushort id,ILocalQuestCatalog catalog)
    {
        if(!c.Gameplay.Quests.Active.ContainsKey(id))throw new InvalidDataException("Quest is not active");
        if(catalog.Get(id) is not {CanAbandon:true})throw new InvalidDataException("PVF quest cannot be abandoned");
        if(c.Gameplay.Quests.Active.Keys.Any(k=>catalog.Get(k)?.Parent==id))throw new InvalidDataException("Abandon active child quests first");
        return c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.Remove(id)}}};
    }
    public static uint Remaining(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,ILocalQuestCatalog catalog)
    {
        if(!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))throw new InvalidDataException("Quest is not active");ValidateActive(q,active);
        if(q.Kind is LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster)
        {uint packed=0;for(int i=0;i<active.Remaining.Length;i++)packed|=active.Remaining[i]<<(9*i);return packed;}
        if(q.Kind is LocalQuestKind.Seeking or LocalQuestKind.SeekAndMeetNpc)
        {
            var held=Held(assets);uint mask=0;var requirements=Requirements(q.Materials);
            if(q.Kind==LocalQuestKind.SeekAndMeetNpc)
            {ulong missing=0;foreach(var r in requirements)missing+=r.Value-Math.Min(r.Value,held.GetValueOrDefault(r.Key));return (uint)Math.Min(511UL,missing)|(active.NpcMet?0u:1u<<9);}
            for(int i=0;i<q.Materials.Length;i++)if(held.GetValueOrDefault(q.Materials[i].Template)<requirements[q.Materials[i].Template])mask|=1u<<i;
            return mask;
        }
        if(q.Kind==LocalQuestKind.QuestClear)return (uint)q.Children.Count(id=>c.Gameplay.Quests.Cleared.GetValueOrDefault(id)==0);
        if(q.Kind==LocalQuestKind.ReachRange && q.Subtype==1)
            return c.Town==q.Data[0]&&c.Area==q.Data[1]&&c.X>=q.Data[2]&&c.Y>=q.Data[3]
                &&c.X<(long)q.Data[2]+q.Data[4]&&c.Y<(long)q.Data[3]+q.Data[5]?0u:1u;
        return active.Remaining[0];
    }
    // Town NPC callbacks are an explicit inherited local dialogue policy, not
    // proof of combat, PVP, item use, cinematic completion or arbitrary increments.
    public static LocalCharacter Trigger(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,byte trigger,byte increment,ILocalQuestCatalog catalog,LocalDungeonState? run=null)
    {
        if(increment!=0)throw new InvalidDataException("Client increments cannot create quest progress");
        if(IsDungeonObjective(q))
        {
            if(trigger!=0)throw new InvalidDataException("Unsupported completed dungeon quest callback");
            RequireCompletedDungeonObjective(c,assets,q,catalog,run);
            // The callback acknowledges progress already committed by the
            // dungeon event owner. It never writes another progress fact.
            return c;
        }
        if(!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))throw new InvalidDataException("Quest is not active");ValidateActive(q,active);
        if(q.Kind==LocalQuestKind.MeetNpc&&trigger==0)active=active with {Remaining=[0],NpcMet=true};
        else if(q.Kind==LocalQuestKind.SeekAndMeetNpc&&trigger is 0 or 0x20)
        {if(Requirements(q.Materials).Any(r=>Held(assets).GetValueOrDefault(r.Key)<r.Value))throw new InvalidDataException("NPC hand-in materials are missing");active=active with {NpcMet=true};}
        else if(!(q.Kind==LocalQuestKind.Seeking&&trigger is 0 or 1 || q.Kind is LocalQuestKind.QuestClear or LocalQuestKind.ReachRange&&trigger==0))
            throw new InvalidDataException("Quest callback does not have a supported local owner");
        return Set(c,q.Id,active);
    }
    public static bool IsDungeonObjective(LocalQuestDefinition q)=>q.Kind is LocalQuestKind.ClearMap
        or LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster or LocalQuestKind.ClearCondition;
    public static void RequireDungeonObjective(LocalQuestDefinition q,LocalDungeonState run)
    {
        if(!IsDungeonObjective(q)||!q.Materials.IsEmpty||q.AwakeningAward is not null||run.Definition is not {} definition)
            throw new InvalidDataException("Only ordinary server-owned dungeon objectives without hand-in materials can be claimed in a dungeon");
        bool matches=q.Kind switch
        {
            LocalQuestKind.ClearMap=>(q.Data.Length==1||q.Data.Length==2&&q.Data[1]==-1)&&q.Data[0]>0
                &&(q.DestinationDungeons.IsEmpty||q.DestinationDungeons.Any(id=>id==definition.Id))
                &&LocalDungeonNavigation.OrderedRooms(definition).Any(room=>LocalDungeonCombatRules.RoomMaps(room).Contains((uint)q.Data[0])),
            LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster=>q.Data.Chunk(q.Kind==LocalQuestKind.HuntEnemy?5:4)
                .Any(row=>row.Length==(q.Kind==LocalQuestKind.HuntEnemy?5:4)&&(row[0]==-1||row[0]==definition.Id)),
            LocalQuestKind.ClearCondition=>!q.Data.IsEmpty&&q.Data[0]==definition.Id,
            _=>false
        };
        if(!matches)throw new InvalidDataException("Quest objective does not belong to the current dungeon definition");
    }
    public static void RequireCompletedDungeonObjective(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,ILocalQuestCatalog catalog,LocalDungeonState? run=null)
    {
        if(!IsDungeonObjective(q)||Remaining(c,assets,q,catalog)!=0)
            throw new InvalidDataException("Dungeon quest objective is not complete");
        // AdvanceDungeon validates event identity before these keys are saved
        // together with progress; a client callback cannot create either fact.
        if(run is not null)RequireDungeonObjective(q,run);
        string deathPrefix=$"dungeon-death:{run?.RunId:N}:",roomPrefix=$"dungeon-room-clear:{run?.RunId:N}:";
        bool HasEvent(string key)=>!string.IsNullOrWhiteSpace(key)&&key.Length<=256&&(run is null
            ||key==$"dungeon-clear:{run.RunId:N}"
            ||key.Length>deathPrefix.Length&&key.StartsWith(deathPrefix,StringComparison.Ordinal)
            ||key.Length>roomPrefix.Length&&key.StartsWith(roomPrefix,StringComparison.Ordinal));
        if(!c.Gameplay.Quests.Active[q.Id].Receipts.Any(HasEvent))
            throw new InvalidDataException("Dungeon quest completion has no saved server event");
    }
    public static LocalCharacter AdvanceDungeon(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDungeonEvent evidence,ILocalQuestCatalog catalog)
    {
        if(string.IsNullOrWhiteSpace(evidence.Key)||evidence.Key.Length>256 || evidence.Dungeon<=0 || !Enum.IsDefined(evidence.Kind))throw new InvalidDataException("Dungeon quest evidence has no stable identity");
        foreach(var pair in c.Gameplay.Quests.Active)
        {
            var q=catalog.Get(pair.Key)??throw new InvalidDataException("Active quest definition disappeared");var active=pair.Value;ValidateActive(q,active);
            if(active.Receipts.Contains(evidence.Key))continue;
            var next=active.Remaining.ToArray();bool changed=false;
            if(q.Kind is LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster && evidence.Kind==LocalQuestDungeonEventKind.MonsterKilled)
            {
                int stride=q.Kind==LocalQuestKind.HuntEnemy?5:4;
                for(int i=0;i<next.Length;i++)
                {
                    var row=q.Data.AsSpan(i*stride,stride);int code=row[2],kind=q.Kind==LocalQuestKind.HuntEnemy?row[3]:1;
                    if((row[0]==-1||row[0]==evidence.Dungeon)&&code==evidence.MonsterCode&&kind==evidence.MonsterKind&&next[i]>0){next[i]--;changed=true;}
                }
            }
            // [clear map] names a room map, whereas hunt/clear-condition rows
            // name a dungeon. Only a server-confirmed cleared room owns it.
            else if(q.Kind==LocalQuestKind.ClearMap&&evidence.Kind==LocalQuestDungeonEventKind.RoomCleared&&q.Data[0]==evidence.MapId
                &&(q.DestinationDungeons.IsEmpty||q.DestinationDungeons.Contains(evidence.Dungeon))&&next[0]>0){next[0]=0;changed=true;}
            else if(q.Kind==LocalQuestKind.ClearCondition&&q.Data[0]==evidence.Dungeon&&next[0]>0
                &&(q.Subtype==11&&q.Data[2]>1?evidence.Kind==LocalQuestDungeonEventKind.RoomCleared:evidence.Kind==LocalQuestDungeonEventKind.DungeonCleared))
            {next[0]--;changed=true;}
            if(changed)c=Set(c,q.Id,active with {Remaining=next.ToImmutableArray(),Receipts=active.Receipts.Add(evidence.Key)});
        }
        return c;
    }
    public static ImmutableArray<LocalQuestItemRequirement> Rewards(LocalCharacter c,LocalQuestDefinition q)
    {
        byte packed=c.Gameplay.Progression.GrowType;int grow=packed&15;
        if(c.Job>15||packed>0x3f||grow>5)throw new InvalidDataException("Quest reward character branch is invalid");
        return q.RewardRows.IsEmpty?q.Rewards:q.RewardRows.Where(r=>r.Job==-1||r.Job==c.Job&&(r.Grow==-1||r.Grow==grow)).Select(r=>r.Item).ToImmutableArray();
    }
    public static ImmutableArray<LocalAssetDebit> Materials(LocalAssetsSnapshot assets,LocalQuestDefinition q)
    {
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        foreach(var requirement in Requirements(q.Materials))
        {
            ulong left=requirement.Value;
            foreach(var row in LocalItemRules.All(assets).Where(r=>r.Location==0&&r.Template.TemplateId==requirement.Key).OrderBy(r=>r.Slot))
            {uint take=(uint)Math.Min(left,row.Count);if(take>0)debits.Add(new(row.InstanceId,take,row));left-=take;if(left==0)break;}
            if(left!=0)throw new InvalidDataException("Quest materials are missing");
        }
        return debits.ToImmutable();
    }
    public static LocalCharacter MarkCompleted(LocalCharacter c,LocalQuestDefinition q)
    {
        byte grow=c.Gameplay.Progression.GrowType;
        if(q.AwakeningAward is {} award)
        {
            if(c.Job!=award.Job || (grow&15)!=award.Grow)throw new InvalidDataException("First-awakening character does not match its exact PVF branch");
            grow=(byte)(award.Grow|(Math.Max(grow>>4,1)<<4));
        }
        return c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {GrowType=grow},
            Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.Remove(q.Id),Cleared=c.Gameplay.Quests.Cleared.SetItem(q.Id,1)}}};
    }
    private static LocalCharacter Set(LocalCharacter c,ushort id,LocalActiveQuest active)=>c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.SetItem(id,active)}}};
    private static ImmutableDictionary<uint,ulong> Held(LocalAssetsSnapshot assets)=>LocalItemRules.All(assets).Where(r=>r.Location==0).GroupBy(r=>r.Template.TemplateId).ToImmutableDictionary(g=>g.Key,g=>g.Aggregate(0UL,(n,r)=>checked(n+r.Count)));
    private static ImmutableDictionary<uint,ulong> Requirements(ImmutableArray<LocalQuestItemRequirement> rows)=>rows.GroupBy(r=>r.Template).ToImmutableDictionary(g=>g.Key,g=>g.Aggregate(0UL,(n,r)=>checked(n+r.Count)));
    private static void ValidateActive(LocalQuestDefinition q,LocalActiveQuest active)
    {
        int count=q.Kind is LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster?q.Data.Length/(q.Kind==LocalQuestKind.HuntEnemy?5:4):1;
        if(q.UnsupportedReason is not null || active.ObjectiveHash!=q.Hash || active.Remaining.IsDefault || active.Remaining.Length!=count
            || active.Remaining.Any(n=>n>511) || active.Receipts is null)throw new InvalidDataException("Saved quest objective shape differs from its frozen PVF definition");
    }
}

public sealed class LocalQuestsExecutor(ILocalAssetsStore store,ILocalQuestCatalog quests,ILocalProgressionCatalog progression,
    Func<uint,LocalItemTemplate?> items,ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalQuestAcceptCommand or LocalQuestAbandonCommand or LocalQuestTriggerCommand or LocalQuestCompleteCommand))return await inner.ExecuteAsync(command,context,token);
        ushort id=command switch {LocalQuestAcceptCommand c=>c.Id,LocalQuestAbandonCommand c=>c.Id,LocalQuestTriggerCommand c=>c.Id,LocalQuestCompleteCommand c=>c.Id,_=>0};
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var old=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGameplayStatus status,string? reason=null)=>new("LocalQuests",new LocalGameplayOutcome(status,account,old,QuestId:id,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGameplayStatus.LeaseLost);
        var run=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
        if(run is {Phase:not LocalDungeonPhase.Idle}&&!run.Current(account))
            return Result(LocalGameplayStatus.Rejected,"Quest interaction belongs to an expired dungeon owner");
        bool inDungeon=run is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready};
        if(inDungeon)
        {
            if(command is not (LocalQuestTriggerCommand or LocalQuestCompleteCommand)
                ||run!.Phase!=LocalDungeonPhase.Ready||run.RunId==Guid.Empty||run.Definition is null
                ||run.Room is not {} room||!run.InitializedRooms.Contains((room.X,room.Y))||run.Death is not null
                ||account.Selected is not {Gameplay.Initialized:true} selected||selected.Gameplay.Progression.Hp==0
                ||recovery?.Current(account)==true)
                return Result(LocalGameplayStatus.Rejected,"Dungeon quest completion requires a living player in a current loaded room");
        }
        else if(!LocalAssetsRules.CanMove(account,run,recovery))return Result(LocalGameplayStatus.Rejected,"Quest interactions require a ready town");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            var q=quests.Get(id)??throw new InvalidDataException("Unknown quest");if(q.UnsupportedReason is {} issue)throw new InvalidDataException(issue);
            if(inDungeon)LocalQuestsRules.RequireDungeonObjective(q,run!);
            var selected=account.Selected!;var character=selected;var next=before;uint experience=0;LocalGameplayStatus status;
            var replay=LocalQuestAcceptReplay.For(account,context.Snapshot.Get<LocalQuestAcceptReplay>());
            if(command is LocalQuestAcceptCommand){character=LocalQuestsRules.Accept(selected,before,q,quests);status=LocalGameplayStatus.Accepted;}
            else if(command is LocalQuestAbandonCommand){character=LocalQuestsRules.Abandon(selected,id,quests);status=LocalGameplayStatus.Abandoned;}
            else if(command is LocalQuestTriggerCommand trigger){character=LocalQuestsRules.Trigger(selected,before,q,trigger.Trigger,trigger.Increment,quests,inDungeon?run:null);status=LocalGameplayStatus.Progressed;}
            else
            {
                var complete=(LocalQuestCompleteCommand)command;
                if(complete.Selection!=ushort.MaxValue || complete.Multiplier!=1 || complete.Tail!=ushort.MaxValue)throw new InvalidDataException("Selection or multiplied quest rewards are unsupported");
                string key="quest:"+id;string input=JsonSerializer.Serialize(complete);
                if(before.Receipts.TryGetValue(key,out var prior))
                {
                    if(prior.Input!=input || selected.Gameplay.Quests.Cleared.GetValueOrDefault(id)==0)throw new InvalidDataException("Quest completion receipt does not match this request and durable state");
                    LocalQuestCompletionReceipt frozen;
                    try{frozen=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(prior.Result)??throw new InvalidDataException("Quest receipt result is missing");}
                    catch(JsonException ex){throw new InvalidDataException("Quest receipt result is invalid",ex);}
                    if(frozen.QuestId!=id||frozen.ObjectiveHash!=q.Hash||frozen.Rewards.IsDefault)throw new InvalidDataException("Quest receipt result differs from its frozen objective");
                    return new("LocalQuests",new LocalGameplayOutcome(LocalGameplayStatus.Completed,account,before,QuestId:id,ExperienceAward:frozen.ExperienceAward,Apply:true)
                        {QuestReplay=replay with {SuppressedIds=replay.SuppressedIds.Remove(id)}});
                }
                if(inDungeon)LocalQuestsRules.RequireCompletedDungeonObjective(selected,before,q,quests,run);
                else if(LocalQuestsRules.Remaining(selected,before,q,quests)!=0)throw new InvalidDataException("Quest objective is not complete");
                var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
                foreach(var reward in LocalQuestsRules.Rewards(selected,q))
                {
                    var template=items(reward.Template)??throw new InvalidDataException("Quest reward item is unsupported or not prepared");
                    byte[] hash=SHA256.HashData(Encoding.UTF8.GetBytes(key+":"+q.Hash+":"+reward.Template));
                    uint quality=template.Kind==LocalItemKind.Stackable?0:1+(BitConverter.ToUInt32(hash)%999_999_997);
                    grants.Add(new(template,reward.Count,new(quality,template.MaximumDurability),ImmutableArray.CreateRange(new byte[119]),[]));
                }
                character=LocalQuestsRules.MarkCompleted(selected,q);experience=quests.ExperienceReward(q,selected.Level);
                var growth=LocalProgressionRules.AddExperience(character.Job,character.Level,character.Stats,character.Gameplay.Progression,experience,progression);
                character=character with {Level=growth.Level,Stats=growth.Stats,Gameplay=character.Gameplay with {Progression=growth.Progression}};
                experience=checked(character.Gameplay.Progression.Experience-selected.Gameplay.Progression.Experience);
                string result=JsonSerializer.Serialize(new LocalQuestCompletionReceipt(id,q.Hash,experience,character.Level,
                    character.Gameplay.Progression.Sp,character.Gameplay.Progression.GrowType,grants.ToImmutable()));
                next=LocalAssetsRules.PlanChange(account,before,LocalQuestsRules.Materials(before,q),grants.ToImmutable(),new(),new(key,input,result));status=LocalGameplayStatus.Completed;
            }
            uint remaining=status is LocalGameplayStatus.Completed or LocalGameplayStatus.Abandoned?0:LocalQuestsRules.Remaining(character,next,q,quests);
            if(ReferenceEquals(character,selected))
            {
                // This client's already-active op31 replay consumes one ACK,
                // then no further replies. Full projections re-trigger its
                // accept callback and sound indefinitely. Validate first.
                var reply=status==LocalGameplayStatus.Accepted
                    ? replay.SuppressedIds.Contains(id)?LocalQuestReply.Suppressed:LocalQuestReply.AckOnly
                    : LocalQuestReply.FullProjection;
                if(status==LocalGameplayStatus.Accepted)replay=replay with {SuppressedIds=replay.SuppressedIds.Add(id)};
                return new("LocalQuests",new LocalGameplayOutcome(status,account,before,QuestId:id,Remaining:remaining,Apply:true)
                    {QuestReplay=replay,QuestReply=reply});
            }
            if(status is LocalGameplayStatus.Accepted or LocalGameplayStatus.Abandoned or LocalGameplayStatus.Completed)
                replay=replay with {SuppressedIds=replay.SuppressedIds.Remove(id)};
            var write=await store.PrepareGameplayChangeAsync(account,before,character,next,token);
            try{return new("LocalQuests",Prepared:new LocalGameplayPrepared(write,account,before,character,next,
                (a,b)=>new LocalGameplayOutcome(status,a,b,QuestId:id,Remaining:remaining,ExperienceAward:experience,Apply:true){QuestReplay=replay}));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalGameplayStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Result(LocalGameplayStatus.Rejected,ex.Message);}
        catch(OverflowException){return Result(LocalGameplayStatus.Rejected,"Quest value exceeds native limits");}
    }
}
