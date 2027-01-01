using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public enum LocalQuestKind { MeetNpc,ClearMap,HuntEnemy,HuntMonster,Seeking,SeekAndMeetNpc,QuestClear,ReachRange,ClearCondition,Unsupported,Cinematic,Question,UseItemAndMeetNpc,DuelTraining,FateDungeon,ExpertPractice,StormLaneNavigation,Dazzlement,RaidClear,StoryBook,DuelRank,SirocoTrial,EpicProduction,DirectQuestClear,SoloDuel }
public enum LocalQuestDungeonEventKind { MonsterKilled,RoomCleared,DungeonCleared }
public sealed record LocalQuestDungeonEvent(string Key,int Dungeon,LocalQuestDungeonEventKind Kind,int MonsterCode=0,int MonsterKind=1,uint MapId=0,int Difficulty=0)
{
    public bool Boss {get;init;}
    public bool Named {get;init;}
}
public sealed record LocalQuestTarget(int Job,int Grow,int Awakening)
{
    public bool Matches(LocalCharacter c)=>Matches(c.Job,c.Gameplay.Progression.GrowType);
    internal bool Matches(byte job,byte growType)=>(Job<0||Job==job)&&(Grow<0||Grow==(growType&15))&&(Awakening<0||Awakening==(growType>>4));
}
public sealed record LocalQuestItemRequirement(uint Template,uint Count);
public readonly record struct LocalQuestWindowGain(ushort Slot,uint Template,uint Count,bool Replaces);
public sealed record LocalQuestDungeonRequirement(int Dungeon,int MinimumDifficulty);
public sealed record LocalQuestRewardRow(LocalQuestItemRequirement Item,int Job=-1,int Grow=-1);
public sealed record LocalQuestAwakening(int Job,int Grow,byte Stage=1);
public sealed record LocalQuestNpcRangeTarget(uint NpcId,ushort Town,ushort Area,ushort X,ushort Y,string ResourceHash)
{
    public LocalQuestNpcVisibilityPolicy? Visibility {get;init;}
}
public sealed record LocalQuestTownCinematicTarget(uint Movie,ushort Town,ushort Area);
public sealed record LocalQuestDungeonCinematicTarget(uint Movie,uint Map,string ResourceHash);
public sealed record LocalQuestDefinition(ushort Id,LocalQuestKind Kind,int Subtype,ImmutableArray<int> Data,string Hash,
    byte MinimumLevel,byte MaximumLevel,int Job,int Grow,int GrowNumber,string Grade,ushort Parent,
    ImmutableArray<ImmutableArray<ushort>> Required,ImmutableArray<(ushort Quest,byte Answer)> Answers,
    ImmutableArray<ushort> Collisions,ImmutableArray<LocalQuestTarget> Targets,ImmutableArray<LocalQuestTarget> NonTargets,
    ImmutableArray<ushort> Children,ImmutableArray<LocalQuestItemRequirement> Materials,ImmutableArray<LocalQuestItemRequirement> Rewards,
    LocalQuestAwakening? AwakeningAward,string? UnsupportedReason=null)
{
    public string Name {get;init;}="";
    // 仅 [relation quest] 唯一且无交付 NPC 的剧情清图任务可从结算窗口衔接。
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort StorySuccessor {get;init;}
    // [multi condition direct check] reads completed objectives without owning their lifecycle.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort MinimumDirectClears {get;init;}
    public LocalPetQuestDefinition? PetQuest {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int VideoCallNpc {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public byte LevelExperiencePercent {get;init;}
    public LocalCommunicatorTarget? CommunicatorTarget {get;init;}
    public byte QuestionChoices {get;init;}
    public LocalQuestChildRangeBinding? ChildRangeBinding {get;init;}
    public bool CanAbandon {get;init;}=true;
    public ImmutableArray<LocalQuestDropRule> DropRules {get;init;}=[];
    public ImmutableArray<LocalQuestItemRequirement> AcceptItems {get;init;}=[];
    public int AdvancementChain {get;init;}
    public ImmutableArray<LocalSkillQuestEffect> SkillEffects {get;init;}=[];
    public ImmutableArray<ushort> CascadeClear {get;init;}=[];
    // [condition quest hide]：列出的任务完成后不再新接，已接的照常做完。
    public ImmutableArray<ushort> HiddenAfter {get;init;}=[];
    public ImmutableArray<LocalQuestRewardRow> RewardRows {get;init;}=[];
    public ImmutableArray<LocalQuestRewardRow> SelectionRewardRows {get;init;}=[];
    public ImmutableArray<int> DestinationDungeons {get;init;}=[];
    public ImmutableArray<LocalQuestDungeonRequirement> DestinationRequirements {get;init;}=[];
    public LocalQuestNpcRangeTarget? NpcRangeTarget {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalQuestConversationScene? ConversationScene {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool IllustratedMeeting {get;init;}
    public LocalQuestTownCinematicTarget? TownCinematicTarget {get;init;}
    public LocalQuestDungeonCinematicTarget? DungeonCinematicTarget {get;init;}
    public bool FateIntroduction {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int RoadMeeting {get;init;}
    // 活动4171的通关目标由同一局第五阶段首领提交，回营地后再交付。
    public bool FateDungeon {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalHopeMission? HopeMission {get;init;}
    public bool LegacyUpperAwakening {get;init;}
    public uint GoldAward {get;init;}
    // Native slot-expansion collection quests (649/650/2636) also charge gold as part
    // of the hand-in; the cleared quest itself is the durable unlock fact.
    public uint GoldRequirement {get;init;}
    public ushort TpAward {get;init;}
}
public interface ILocalQuestCatalog
{
    ImmutableArray<ushort> StoryBookIds=>[];
    LocalQuestDefinition? Get(ushort id);
    ImmutableArray<LocalQuestDefinition> All {get;}
    uint ExperienceReward(LocalQuestDefinition quest,byte level);
}
public sealed record LocalQuestAcceptCommand(ushort Id) : SessionCommand;
public sealed record LocalQuestAbandonCommand(ushort Id) : SessionCommand;
public sealed record LocalQuestTriggerCommand(ushort Id,byte Trigger,byte Increment) : SessionCommand
{ public bool HasExplicitTrigger {get;init;} public ushort? Sequence {get;init;} }
public sealed record LocalQuestCompleteCommand(ushort Id,ushort Selection=ushort.MaxValue,ushort Multiplier=1,ushort Tail=ushort.MaxValue) : SessionCommand;
public sealed record LocalQuestCompletionReceipt(ushort QuestId,string ObjectiveHash,uint ExperienceAward,byte Level,ushort Sp,byte GrowType,
    ImmutableArray<LocalAssetGrant> Rewards)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool GmReady {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public Guid DungeonRunId { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public byte? QuestionAnswer { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort ParentQuestId { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort TerminalQuestId { get; init; }
    public uint GoldAward { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint DiscardedGoldAward { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public long DailyDay {get;init;}
}

public static class LocalQuestsRules
{
    // FreshRoot GameServer.QuestRewards: ACK34 的数量会累加到客户端背包。
    // 只投影这笔提交的主背包净增量，重放不再加数。账号材料、宠物、装扮等走各自投影。
    public static ImmutableArray<LocalQuestWindowGain> WindowGains(LocalAssetsSnapshot before,LocalAssetsSnapshot after)
    {
        static bool MainBag(LocalItemAsset row)=>row is {Location:0,Slot:>=3 and <=288}&&!row.Template.CharmEnergy;
        var old=LocalItemRules.All(before).Where(MainBag).ToDictionary(x=>x.Slot);
        var rows=ImmutableArray.CreateBuilder<LocalQuestWindowGain>();
        foreach(var item in LocalItemRules.All(after).Where(MainBag).OrderBy(x=>x.Slot))
        {
            var previous=old.GetValueOrDefault(item.Slot);
            bool replaces=previous!=null&&previous.Template.TemplateId!=item.Template.TemplateId;
            uint start=previous==null||replaces?0:previous.Count;
            if(item.Count>start)rows.Add(new(item.Slot,item.Template.TemplateId,item.Count-start,replaces));
            if(rows.Count==byte.MaxValue)break;
        }
        return rows.ToImmutable();
    }
    public const string UnsupportedRewardReason="Quest reward item is unsupported or not prepared";
    // Local launcher extension; native ACK34 still uses its 0 + U16 failure body.
    public const ushort UnsupportedRewardError=0x7F01;
    public static uint GoldReward(LocalCharacter character,LocalAssetsSnapshot assets,uint requested)
    {
        long limit=assets.CarryLimits is {} carry?LocalGoldExpansionRules.CarryLimit(character,carry.Policy):uint.MaxValue;
        if(limit<0)throw new InvalidDataException("Prepared quest gold carrying limit is negative");
        long capacity=Math.Max(0,Math.Min(limit,uint.MaxValue)-assets.Gold);
        return (uint)Math.Min(requested,capacity);
    }

    public static string? AcceptanceIssue(LocalCharacter c,LocalQuestDefinition q,ILocalQuestCatalog catalog)
        =>AcceptanceIssue(c,q,catalog,false);
    internal static string? AcceptanceIssue(LocalCharacter c,LocalQuestDefinition q,ILocalQuestCatalog catalog,bool dungeonEntry)
    {
        var state=c.Gameplay.Quests;
        if(!c.Gameplay.Initialized)return "Gameplay is not initialized";
        if(q.UnsupportedReason is {} unsupported)return unsupported;
        if(q.Id is 0 or >=30000 || q.Kind==LocalQuestKind.Unsupported)return "Quest has no supported objective owner";
        if((q.Kind==LocalQuestKind.StoryBook||catalog.StoryBookIds.Contains(q.Id))
            &&!c.Gameplay.StoryVolumes.Contains(q.Id)&&!state.Active.ContainsKey(q.Id))return "Story volume has not been read";
        if(q.FateIntroduction && (c.Town!=38 || c.Area!=1))return "Activity introduction is accepted at its Seria source NPC";
        if(q.RoadMeeting!=0&&(!LocalFestivalCalendar.Active(LocalRoad.Event)||c is not {Town:38,Area:1}
            &&!state.Active.ContainsKey(q.Id)))return "Road introduction requires Allen at Seria's inn";
        if(q.FateDungeon && (c.Town!=135 || c.Area!=0))return "Activity dungeon quest is accepted at its camp NPC";
        if(q.Grade==LocalOperationHope.MissionGrade&&(q.HopeMission is null||state.Cleared.GetValueOrDefault(LocalOperationHope.Quest)==0))
            return "Operation Hope missions require the completed introduction and a prepared area";
        if(q.Kind==LocalQuestKind.ReachRange&&q.Subtype==0&&!LocalQuestTownRange.SupportedNpcObjective(q))
            return "Quest NPC range target has no frozen resource owner";
        if(q.Kind==LocalQuestKind.UseItemAndMeetNpc&&!LocalCommunicatorRules.Supported(q))return "Communicator resources are not frozen";
        if(q.Kind==LocalQuestKind.Question&&!LocalQuestQuestions.Supported(q))return "Question has no frozen NPC choice owner";
        if(state.Cleared.GetValueOrDefault(q.Id)!=0)return "Quest is already cleared";
        if(q.PetQuest!=null&&!LocalPetQuestRules.Eligible(c,q))return "Quest requires the matching equipped pet and level";
        // The upper level limits acceptance. An already accepted side quest
        // can still finish after a level-up during the last required run.
        bool active=state.Active.ContainsKey(q.Id);
        if(!active&&!dungeonEntry&&LocalDungeonEntryQuests.EntryOnly(q))return "Quest is assigned on dungeon entry";
        bool finishingSide=active&&(q.Grade=="side"||LocalDungeonEntryQuests.EntryOnly(q));
        if(c.Level<q.MinimumLevel || c.Level>q.MaximumLevel&&!finishingSide&&!LocalDungeonEntryQuests.LateOffer(state,q,dungeonEntry) || q.Job>=0&&q.Job!=c.Job
            || q.Grow>=0&&q.Grow!=(c.Gameplay.Progression.GrowType&15))return "Quest level or character branch does not match";
        if(!active&&q.HiddenAfter.Any(id=>state.Cleared.GetValueOrDefault(id)!=0))return "Quest offer has ended";
        if(LocalBladeStory.AcceptanceIssue(c,q.Id) is {} bladeIssue)return bladeIssue;
        if(LocalQuestAdvancement.AcceptanceIssue(c,q) is {} advancement)return advancement;
        if(LocalExpertJobRules.AcceptanceIssue(c,q.Id) is {} expert)return expert;
        if(!q.Targets.IsEmpty&&!q.Targets.Any(t=>t.Matches(c)) || q.NonTargets.Any(t=>t.Matches(c)))return "Quest target character does not match";
        // The exact archived upper-stage resource survives after6410..6412
        // were removed. Reopen only that ordinary objective; never fabricate
        // predecessor completion, reward, or a completed map.
        bool retiredUpper=q.LegacyUpperAwakening&&q.Id==6413
            &&catalog.Get(6410) is null&&catalog.Get(6411) is null&&catalog.Get(6412) is null;
        bool independent=LocalQuestAdvancement.IndependentEntry(q,catalog);
        if(independent&&!active&&LocalQuestAdvancement.HasDedicatedEntry(c,q,catalog))return "Character has a dedicated self-awakening route";
        if(!retiredUpper&&!independent&&!q.Required.IsEmpty&&!q.Required.Any(group=>group.All(id=>catalog.Get(id) is not null&&state.Cleared.GetValueOrDefault(id)!=0)))return "Quest prerequisite is not cleared";
        if(q.Answers.Any(a=>state.Cleared.GetValueOrDefault(a.Quest)!=a.Answer+1))return "Quest answer branch does not match";
        if(q.Collisions.Any(id=>state.Cleared.GetValueOrDefault(id)!=0 || state.Active.ContainsKey(id)))return "Quest collision is active or cleared";
        if(q.Parent!=0)
        {
            var parent=catalog.Get(q.Parent);int at=parent?.Children.IndexOf(q.Id)??-1;
            if(!state.Active.ContainsKey(q.Parent)||at<0||q.Parent!=LocalSirocoTrials.Parent&&parent!.Children.Take(at).Any(id=>state.Cleared.GetValueOrDefault(id)==0))return "Quest parent or preceding child is not cleared";
        }
        return null;
    }
    public static LocalCharacter Accept(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,ILocalQuestCatalog catalog,ILocalTownRoutes? towns=null,bool advanceTownRange=true)
    {
        if(c.Gameplay.Quests.Active.TryGetValue(q.Id,out var existing))
        {
            ValidateActive(q,existing);
            return q.Id==LocalSirocoTrials.Parent?LocalSirocoTrials.Attach(c,assets,q,catalog):c;
        }
        if(AcceptanceIssue(c,q,catalog) is {} issue)throw new InvalidDataException(issue);
        if(c.Gameplay.Quests.Active.Count>=20||c.Gameplay.Quests.Active.Count==19
            &&LocalGuildFestival.ActiveMission(c,DateTimeOffset.UtcNow)!=null)throw new InvalidDataException("Active quest capacity is full");
        var active=InitialActive(q);
        if(q.PetQuest!=null)active=LocalPetQuestRules.Bind(c,q,active);
        var accepted=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.Add(q.Id,active)}}};
        if(q.Id==LocalSirocoTrials.Parent)return LocalSirocoTrials.Attach(accepted,assets,q,catalog);
        return advanceTownRange?LocalQuestTownRange.Advance(c,accepted,[q],towns):accepted;
    }
    public static bool IsCurrentDungeonCandidate(LocalCharacter c,LocalQuestDefinition q,ILocalQuestCatalog catalog)
    {
        if(!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active)||AcceptanceIssue(c,q,catalog) is not null)return false;
        try{ValidateActive(q,active);return true;}catch(InvalidDataException){return false;}
    }
    private static bool OrderedStory(LocalQuestDefinition parent)=>parent is
        {Grade:"epic",Parent:0,Kind:LocalQuestKind.QuestClear,Subtype:2,UnsupportedReason:null}
        &&!parent.Children.IsEmpty&&parent.Data.SequenceEqual(parent.Children.Select(id=>(int)id));

    // [quest clear] 2 的 [int data] 是有序子步，不是“任选一个后继”。
    // 只挂当前一步；不替代 NPC、材料、房间等目标凭据，也不代交父任务。
    internal static LocalCharacter AttachNextStoryChild(LocalCharacter c,LocalAssetsSnapshot assets,
        LocalQuestDefinition parent,ILocalQuestCatalog catalog,ILocalTownRoutes? towns,bool advanceTownRange,Guid completedRun=default)
    {
        var state=c.Gameplay.Quests;
        if(!OrderedStory(parent)||state.Active.GetValueOrDefault(parent.Id)?.GmReady==true||parent.Children.Any(state.Active.ContainsKey)
            ||!IsCurrentDungeonCandidate(c,parent,catalog))return c;
        ushort id=parent.Children.FirstOrDefault(id=>state.Cleared.GetValueOrDefault(id)==0);
        // 发放接取物品的任务仍需走独立接取事务，不能略过物品计划。
        if(id==0||catalog.Get(id) is not {Grade:"sub",AcceptItems.IsEmpty:true} child
            ||child.Parent!=parent.Id||AcceptanceIssue(c,child,catalog) is not null)return c;
        var accepted=Accept(c,assets,child,catalog,towns,advanceTownRange);
        // 物件子任务可能回城后才交。只转交同一局、同一目标的清房事件，
        // 父任务领取仍由 RequireCompletedTownTerminal 核对永久回执。
        if(child is {Kind:LocalQuestKind.ClearMap,Data:[>0,..]}&&parent.Children[^1]==id
            &&IsOrderedDungeonParent(parent,catalog)&&completedRun!=Guid.Empty
            &&state.Active[parent.Id].Receipts.FirstOrDefault(key=>
                key.StartsWith($"dungeon-room-clear:{completedRun:N}:",StringComparison.Ordinal)
                &&key.EndsWith(":"+child.Data[0],StringComparison.Ordinal)) is {} cleared)
            return Set(accepted,id,accepted.Gameplay.Quests.Active[id] with {Remaining=[0],Receipts=[cleared]});
        return accepted;
    }
    public static LocalActiveQuest ImportActive(LocalQuestDefinition quest,uint packed)
    {
        var state=InitialActive(quest);
        if(quest.Kind is LocalQuestKind.DuelTraining or LocalQuestKind.DuelRank or LocalQuestKind.SoloDuel or LocalQuestKind.Question or LocalQuestKind.UseItemAndMeetNpc or LocalQuestKind.EpicProduction
            or LocalQuestKind.SeekAndMeetNpc or LocalQuestKind.Cinematic or LocalQuestKind.StormLaneNavigation)
            throw new InvalidDataException("The quest requires additional progress evidence");
        int count=state.Remaining.Length;
        if(count is <1 or >3 || packed>>(9*count)!=0)
            throw new InvalidDataException("Quest counters exceed the stored objective shape");
        var remaining=Enumerable.Range(0,count).Select(i=>(packed>>(9*i))&511u).ToImmutableArray();
        if(remaining.Where((n,i)=>n>state.Remaining[i]).Any())
            throw new InvalidDataException("Quest counters exceed their initial values");
        state=state with {Remaining=remaining};
        ValidateActive(quest,state);
        return state;
    }

    internal static LocalActiveQuest InitialActive(LocalQuestDefinition q)
    {
        ImmutableArray<uint> remaining=q.Kind==LocalQuestKind.DuelTraining?q.Data.Take(3).Select(n=>checked((uint)n)).ToImmutableArray():q.Kind is LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster
            ?Enumerable.Range(0,LocalQuestHuntTarget.Rows(q)).Select(i=>LocalQuestHuntTarget.Read(q,i).Count).ToImmutableArray()
            :[checked((uint)(q.Kind is LocalQuestKind.SirocoTrial or LocalQuestKind.SoloDuel?q.Data[0]:q.Kind==LocalQuestKind.RaidClear||q.Kind==LocalQuestKind.ClearCondition&&q.Data.Length==3&&q.Data[2]>1?q.Data[2]:1))];
        var active=new LocalActiveQuest(q.Hash,remaining,q.Kind is LocalQuestKind.DuelTraining or LocalQuestKind.DuelRank or LocalQuestKind.SoloDuel?ImmutableHashSet.Create("duel-accept:"+Guid.NewGuid().ToString("N")):ImmutableHashSet<string>.Empty);
        ValidateActive(q,active);return active;
    }
    public static LocalCharacter Abandon(LocalCharacter c,ushort id,ILocalQuestCatalog catalog)
    {
        if(!c.Gameplay.Quests.Active.ContainsKey(id))throw new InvalidDataException("Quest is not active");
        if(catalog.Get(id) is not {} q||q.Parent==LocalSirocoTrials.Parent||!q.CanAbandon&&!(q.Grade=="side"&&q.Parent==0&&q.AdvancementChain==0
            &&q.AwakeningAward is null&&q.AcceptItems.IsEmpty))
            throw new InvalidDataException("PVF quest cannot be abandoned");
        var active=c.Gameplay.Quests.Active;
        if(q.Grade=="sub"&&q.Parent!=0&&active.ContainsKey(q.Parent)&&catalog.Get(q.Parent) is {} parent
            &&OrderedStory(parent)&&parent.Children.Contains(id)&&q.AcceptItems.IsEmpty)
            throw new InvalidDataException("Abandon the ordered story parent instead");
        foreach(ushort key in active.Keys)
        {
            if(catalog.Get(key) is not {} child||child.Parent!=id)continue;
            if(!OrderedStory(q)||!q.Children.Contains(key)||child.Grade!="sub"||!child.AcceptItems.IsEmpty)
                throw new InvalidDataException("Abandon active child quests first");
            active=active.Remove(key);
        }
        return c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=active.Remove(id)}}};
    }
    public static uint Remaining(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,ILocalQuestCatalog catalog,bool inDungeon=false)
    {
        if(!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))throw new InvalidDataException("Quest is not active");ValidateActive(q,active);
        if(q.PetQuest!=null&&!LocalPetQuestRules.Eligible(c,q))return 1;
        if(active.GmReady||q.Kind==LocalQuestKind.StoryBook)return 0;
        if(q.Kind is LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster or LocalQuestKind.DuelTraining)
        {uint packed=0;for(int i=0;i<active.Remaining.Length;i++)packed|=active.Remaining[i]<<(9*i);return packed;}
        if(q.Kind==LocalQuestKind.UseItemAndMeetNpc)return active.Remaining[0]|(active.NpcMet?0u:1u<<9);
        if(q.Kind is LocalQuestKind.Seeking or LocalQuestKind.SeekAndMeetNpc)
        {
            var held=Held(assets);uint mask=0;var requirements=Requirements(q.Materials);
            if(q.Kind==LocalQuestKind.SeekAndMeetNpc)
            {ulong missing=0;foreach(var r in requirements)missing+=r.Value-Math.Min(r.Value,held.GetValueOrDefault(r.Key));return (uint)Math.Min(511UL,missing)|(active.NpcMet?0u:1u<<9);}
            for(int i=0;i<q.Materials.Length;i++)if(held.GetValueOrDefault(q.Materials[i].Template)<requirements[q.Materials[i].Template])mask|=1u<<i;
            return mask;
        }
        if(q.Kind==LocalQuestKind.DirectQuestClear)
        {
            int done=q.Data.Count(id=>c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)id)!=0);
            return (uint)Math.Max(0,q.MinimumDirectClears-done);
        }
        if(q.Kind==LocalQuestKind.QuestClear)
        {
            if(!inDungeon&&LocalQuestTownHandInParent.Supported(q,catalog)&&LocalQuestTownHandInParent.Ready(c,assets,q,catalog))
                return 0;
            uint remaining=(uint)q.Children.Count(id=>c.Gameplay.Quests.Cleared.GetValueOrDefault(id)==0);
            // The native subtype-2 wrapper claims the parent for its ready last
            // child. This projection reads committed progress; claim eligibility
            // separately verifies the complete current-run room receipts.
            if(remaining==1&&IsOrderedDungeonParent(q,catalog)&&q.Children.Length>1
                &&c.Gameplay.Quests.Cleared.GetValueOrDefault(q.Children[^1])==0
                &&c.Gameplay.Quests.Active.TryGetValue(q.Children[^1],out var terminal))
            {
                var child=catalog.Get(q.Children[^1])!;ValidateActive(child,terminal);
                bool preceding=true;
                foreach(ushort id in q.Children.Take(q.Children.Length-1))
                {
                    var receipt=ReadChildCompletion(c,assets,catalog.Get(id)!);
                    if(receipt is null||receipt.DungeonRunId==Guid.Empty&&!LocalQuestMixedDungeonParents.AllowsOutsideDungeonClaim(catalog.Get(id)!)){preceding=false;break;}
                }
                if(preceding&&terminal.Remaining.All(n=>n==0)&&terminal.Receipts.Any(key=>
                    key.StartsWith("dungeon-room-clear:",StringComparison.Ordinal)&&key.Length>"dungeon-room-clear:".Length+33))remaining=0;
            }
            return remaining;
        }
        if(q.Kind==LocalQuestKind.ReachRange && q.Subtype==1)
            return LocalQuestTownRange.HasArrival(active,q)||!inDungeon&&LocalQuestTownRange.InRange(c,q)?0u:1u;
        if(q.Kind==LocalQuestKind.ReachRange && q.Subtype==0)
            return LocalQuestTownRange.HasArrival(active,q)?0u:1u;
        return active.Remaining[0];
    }
    public static bool IsSideConversation(LocalQuestDefinition q)=>q is {Id:4740,Grade:"epic",Kind:LocalQuestKind.MeetNpc,Data:[159]}
        or {Id:12451,Grade:"epic",Kind:LocalQuestKind.MeetNpc,Data:[100000775]}
        or {Id:12446,Grade:"episode",Kind:LocalQuestKind.MeetNpc,Data:[100000824]}
        ||q is {Grade:"side",Kind:LocalQuestKind.MeetNpc}
        &&q.Id is 6880 or 4391 or 4539 or 2002 or 2900 or 6080 or 5783 or 10104 or 10106 or 10108 or 10110
            or 6081 or 10112 or 2888 or 6050 or 6924;
    // 首次会面限定 NPC 所在区域。已记下的谈话在回城或重连后仍可交付。
    private static bool AtSideConversation(LocalCharacter character,LocalQuestDefinition q)=>
        (q.Data[0],character.Town,character.Area) is (159,39,0) or (45,89,0) or (469,31,1) or (614 or 609,54,0 or 1)
            or (562,6,0) or (486,35,0) or (100000775,130,0) or (100000824,132,0);
    // NPC dialogue and the narrowly supported native movie-end callback are
    // explicit local policies; neither authorizes combat or arbitrary increments.
    // 城镇 [seek n meet npc] 的 int data 是若干材料对及末尾的目标 NPC。
    // 子任务可没有交付 NPC，仍按自己的会面目标检查。副本内会面由本局地图证明。
    public static uint? TownMaterialNpc(LocalQuestDefinition q)=>
        q is {Kind:LocalQuestKind.SeekAndMeetNpc,Subtype:-1,UnsupportedReason:null,
            DestinationDungeons.IsEmpty:true,Data:[..,>0]} &&
        q is ({Grade:"epic",Parent:0} or {Grade:"sub",Parent:>0})
            ?checked((uint)q.Data[^1]):null;

    public static LocalCharacter Trigger(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,byte trigger,byte increment,ILocalQuestCatalog catalog,LocalDungeonState? run=null,LocalAccountSnapshot? account=null,bool hasExplicitTrigger=false,ILocalTownRoutes? towns=null)
    {
        if(increment!=0)throw new InvalidDataException("Client increments cannot create quest progress");
        if(q.PetQuest!=null&&!LocalPetQuestRules.Eligible(c,q))throw new InvalidDataException("Pet quest owner changed");
        if(q.Kind==LocalQuestKind.EpicProduction&&trigger is 0 or 0x10&&run is null)
        { _=Remaining(c,assets,q,catalog);return c; }
        if(q.Kind==LocalQuestKind.DuelRank)
        {
            if(run is not null||trigger!=0||!IsCurrentDungeonCandidate(c,q,catalog))
                throw new InvalidDataException("Duel lesson progress is recorded by the admitted Arcade room");
            return c;
        }
        if(q.Kind==LocalQuestKind.RaidClear&&trigger==0&&Remaining(c,assets,q,catalog)==0)return c;
        if(q.Kind==LocalQuestKind.Dazzlement&&trigger==0)
        {
            // 查询次数或初始化下发贮藏箱不会完成任务。使用交互回调，并要求本角色已有实际爬塔记录。
            if(q.Id==6401&&run is null&&LocalDazzlementRules.Clears(new(c.Id,c.Name,assets.Receipts)).Any())
                return DazzlementObjective(c,catalog,q.Id,"dazzle-box:view");
            if(Remaining(c,assets,q,catalog)==0)return c;
            throw new InvalidDataException("Dazzlement objective is incomplete");
        }
        // 比拉谢尔上的航线选择只推进当前角色已接的导航目标；交付、经验与后续任务仍走通用流程。
        if(q.Kind==LocalQuestKind.StormLaneNavigation)
        {
            if(q.Id!=12196||run is not null||c is not {Town:76,Area:0}||trigger!=0
                ||!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var navigation)||AcceptanceIssue(c,q,catalog) is not null)
                throw new InvalidDataException("Storm Lane navigation requires the active quest aboard the ship");
            ValidateActive(q,navigation);
            if(navigation.Remaining[0]==0)return c;
            return Set(c,q.Id,navigation with {Remaining=[0],Receipts=navigation.Receipts.Add("storm-lane:navigation")});
        }
        if(q.Kind==LocalQuestKind.UseItemAndMeetNpc)
        {
            if(!hasExplicitTrigger)throw new InvalidDataException("Communicator callback requires its explicit native trigger");
            return LocalCommunicatorRules.Trigger(c,assets,q,trigger,increment,towns);
        }
        if(q.Kind==LocalQuestKind.Cinematic&&q.DungeonCinematicTarget is not null)
            return LocalQuestCinematic.Trigger(c,assets,q,trigger,run,account,hasExplicitTrigger);
        // 0x10 回调目前用于被动目标确认；SeekAndMeetNpc/MeetNpc 的 0x10 是 NPC 交付/见面确认，
        // 交给后面的任务分支处理，不能落到“城镇被动确认”规则。
        if(trigger==0x10&&q.Kind is not (LocalQuestKind.SeekAndMeetNpc or LocalQuestKind.MeetNpc))
        {
            if(run is null)
            {
                if(account is null)throw new InvalidDataException("Town passive confirmation has no current account");
                RequireCompletedTownPassive(c,assets,q,catalog,account);
            }
            else RequireCompletedPassiveTarget(c,assets,q,run,account);
            return c;
        }
        if(run is null&&LocalQuestTownHandInParent.Supported(q,catalog))
        {
            if(trigger!=0)throw new InvalidDataException("Unsupported town hand-in parent callback");
            LocalQuestTownHandInParent.RequireCompleted(c,assets,q,catalog);return c;
        }
        if(run is null&&IsOrderedDungeonParent(q,catalog))
        {
            if(trigger!=0||account is null)throw new InvalidDataException("Unsupported completed parent callback");
            RequireCompletedTownTerminal(c,assets,q,catalog,account);return c;
        }
        // 副本内独立被动目标(如3577小美人鱼)与有序被动首子的每次摧毁，客户端会再发
        // 一条 trigger=0x40 的确认回调。进度只由被动事件 owner 按目标码写入，这里
        // 只确认、不写任何进度，否则会当成不支持的回调抛异常刷屏。
        if(trigger==0x40&&run is not null&&q.Kind==LocalQuestKind.HuntEnemy
            &&(IsDungeonStandaloneHuntPassive(q)||IsOrderedPassiveFirstChild(q,catalog)))
            return c;
        if(IsDungeonObjective(q)||run is not null&&q.Kind==LocalQuestKind.QuestClear)
        {
            if(trigger!=0)throw new InvalidDataException("Unsupported completed dungeon quest callback");
            RequireCompletedDungeonObjective(c,assets,q,catalog,run,account);
            // The callback acknowledges progress already committed by the
            // dungeon event owner. It never writes another progress fact.
            return c;
        }
        if(!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))throw new InvalidDataException("Quest is not active");ValidateActive(q,active);
        if(q.Kind==LocalQuestKind.Cinematic)
        {
            if(!SupportedCinematic(q)||run is not null||trigger!=0||hasExplicitTrigger
                ||c.Town!=q.TownCinematicTarget!.Town
                ||(q.Id==8775?!LocalAeternaEncounter.Open(c)||c.Area>54||AcceptanceIssue(c,q,catalog) is not null
                    :c.Area!=q.TownCinematicTarget.Area))
                throw new InvalidDataException("Cinematic callback does not match the supported movie and town");
            if(active.Remaining[0]==0)return c;
            active=active with {Remaining=[0],Receipts=active.Receipts.Add($"cinematic:{q.Data[0]}")};
        }
        else if(IsSideConversation(q)&&trigger is 0 or 0x10 or 0x20)
        {
            if(run is not null||AcceptanceIssue(c,q,catalog) is not null)
                throw new InvalidDataException("Side conversation requires its active eligible town quest");
            if(active.NpcMet||!AtSideConversation(c,q))return c;
            active=active with {Remaining=[0],NpcMet=true};
        }
        else if(q.Kind==LocalQuestKind.MeetNpc&&(trigger==0||trigger==0x10&&q.Id==LocalOperationHope.Quest
            &&run is null&&c is {Town:54,Area:0 or 1}&&increment==0))
        {
            if(q.FateIntroduction && (q.Id==8884?(c.Town!=38 || c.Area!=1):(c.Town!=135 || c.Area!=0)))
                throw new InvalidDataException("Activity introduction callback is outside its source NPC town");
            if(q.RoadMeeting!=0&&(run!=null||!LocalRoad.Meeting(c,q)))throw new InvalidDataException("Road conversation is outside Allen's area");
            if(active.NpcMet&&active.Remaining[0]==0)return c;
            if(q.ConversationScene is {} scene&&c.Gameplay.Quests.Cleared.ContainsKey(scene.HiddenBy)
                &&(run is not null||!scene.Here(c)))return c;
            active=active with {Remaining=[0],NpcMet=true};
        }
        else if(q.Kind==LocalQuestKind.SeekAndMeetNpc&&trigger is 0 or 0x10 or 0x20)
        {
            if(q.Id==6420&&(run is not null||c is not {Town:82,Area:0}
                ||!q.Data.SequenceEqual(new[]{10313702,1,100000338})
                ||!q.Materials.SequenceEqual(new[]{new LocalQuestItemRequirement(10313702,1)})))
                throw new InvalidDataException("Roy's scroll hand-in requires the memory episode and the original scroll target");
            // 客户端在赛丽亚房间也会发相同 C33，异地只回显材料进度。
            if(run is null&&towns is not null&&TownMaterialNpc(q) is {} npc&&!towns.HasQuestNpc(c,npc))return c;
            if(Requirements(q.Materials).Any(r=>Held(assets).GetValueOrDefault(r.Key)<r.Value))throw new InvalidDataException("NPC hand-in materials are missing");
            if(active.NpcMet)return c;
            active=active with {NpcMet=true};
        }
        else if(q.Kind==LocalQuestKind.ReachRange&&trigger==0)
            return LocalQuestTownRange.Advance(c,c,[q],towns);
        else if(q.Kind==LocalQuestKind.ExpertPractice)
            // 客户端在制作、附魔或自助分解成功后上报；进度已随该次操作提交。
            return c;
        else if(q.Kind==LocalQuestKind.Seeking&&trigger is 0 or 1 || q.Kind is LocalQuestKind.QuestClear or LocalQuestKind.DirectQuestClear&&trigger==0)
            // These callbacks confirm authoritative inventory, child flags or
            // saved position; rebuilding an equal profile is not a progress write.
            return c;
        else throw new InvalidDataException("Quest callback does not have a supported local owner");
        return Set(c,q.Id,active);
    }
    public static bool IsDungeonObjective(LocalQuestDefinition q)=>q.Kind is LocalQuestKind.ClearMap
        or LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster or LocalQuestKind.ClearCondition;
    // 被动物件可能是最后一份清场证据。ClearMap 和 ClearCondition 由清场本身推进，
    // 在写入事件前拿这两个计数器阻挡清场，会使同一房间的任务互相等待。
    public static bool HasPendingRoomObjective(LocalCharacter character,ILocalQuestCatalog quests,LocalDungeonState run,LocalDungeonRoom room)
    {
        if(run.Definition is not {} definition)return false;
        if(HasPendingPassiveHuntInRoom(character,quests,run,room)||HasPendingMonsterKillInRoom(character,quests,run,room))return true;
        foreach(var (id,active) in character.Gameplay.Quests.Active)
        {
            if(quests.Get(id) is not {UnsupportedReason:null} quest||active.Remaining.IsDefaultOrEmpty
                ||!quest.DestinationDungeons.IsEmpty&&!quest.DestinationDungeons.Contains(checked((int)definition.Id)))continue;
            if(quest.Kind==LocalQuestKind.HuntEnemy)
            {
                for(int i=0;i<LocalQuestHuntTarget.Rows(quest)&&i<active.Remaining.Length;i++)
                {
                    var row=LocalQuestHuntTarget.Read(quest,i);
                    if(active.Remaining[i]>0&&row is {Kind:1 or 2,Code:>0}&&row.AppliesTo(definition.Id,definition.Difficulty)
                        &&LivingTargets(run,room,(uint)row.Code,row.Kind==2)>0)return true;
                }
            }
            if(active.Remaining[0]==0||!LocalQuestRoute.Connected(definition,quest))continue;
            // 物件销毁只会写当前房。另一个房间或仍未加载的独立电影层不能借此通关。
            if(quest.Kind==LocalQuestKind.ClearMap&&quest.Data is [>0,..]
                &&!LocalDungeonCombatRules.RoomMaps(room).Contains((uint)quest.Data[0]))return true;
            if(quest is {Kind:LocalQuestKind.ClearCondition,Subtype:11,Data:[_,_,>1]}
                &&MatchesClear(quest,definition.Id,definition.Difficulty)
                &&(active.Remaining[0]>1||active.Receipts.Any(key=>key.StartsWith(
                    LocalDungeonCombatRules.RoomKey(run,room)+":",StringComparison.Ordinal))))return true;
        }
        return false;
    }
    public static void RequireDungeonObjective(LocalQuestDefinition q,LocalDungeonState run,ILocalQuestCatalog? catalog=null)
    {
        if(q.Kind==LocalQuestKind.Cinematic&&q.DungeonCinematicTarget is not null)
        {LocalQuestCinematic.RequireDefinition(q,run);return;}
        // Mainline collection progress is the authoritative inventory, not a
        // synthetic kill counter. Every hand-in material must have a frozen
        // drop source in this dungeon; NPC hand-ins retain their town contract.
        if(q.Kind==LocalQuestKind.Seeking&&(q.Grade is "epic" or "side" or "mission" or "achievement" or "daily mission")&&q.AwakeningAward is null
            &&!q.Materials.IsEmpty&&!q.DropRules.IsDefaultOrEmpty&&run.Definition is {} collection
            &&LocalQuestDrops.BelongsToDungeon(q,collection.Id,collection.Difficulty)
            &&q.Materials.All(material=>q.AcceptItems.Any(item=>item.Template==material.Template&&item.Count>=material.Count)
                ||q.DropRules.Any(row=>row.Template==material.Template
                    &&(row.Dungeon==-1||row.Dungeon==collection.Id)&&LocalQuestDrops.MeetsDifficulty(row.Difficulty,collection.Difficulty))))return;
        if(run.Definition is not {} definition)throw new InvalidDataException("Only server-owned dungeon objectives without hand-in materials can be claimed in a dungeon");
        // 副本内NPC交材料任务(如3634「民兵队长贺加斯」，副本71 maze2 的剧情NPC；
        // 以及 3688「吉赛尔博士」这类 QuestClear(2) 父任务的子任务)：NPC 由地图脚本
        // 放置、不在 spawn 列表，客户端用 op33 trigger=0x20 交付材料。只接受本迷宫
        // QuestConnections 声明的任务，材料仍由完成事务扣除。
        if(q.Kind==LocalQuestKind.SeekAndMeetNpc&&!q.Materials.IsEmpty
            &&definition.QuestConnections.Contains(q.Id)
            &&(q.DestinationDungeons.IsEmpty||q.DestinationDungeons.Contains(checked((int)definition.Id)))
            &&(q.Parent==0?q.Grade=="epic"
                :catalog is {} dungeonQuests&&dungeonQuests.Get(q.Parent) is {Kind:LocalQuestKind.QuestClear,Subtype:2} dungeonParent
                 &&dungeonParent.Children.Contains(q.Id)))return;
        if(!(IsDungeonObjective(q)||q.Kind==LocalQuestKind.QuestClear)||!q.Materials.IsEmpty)
            throw new InvalidDataException("Only server-owned dungeon objectives without hand-in materials can be claimed in a dungeon");
        if(q.AwakeningAward is {} awakening&&(q.Kind!=LocalQuestKind.ClearMap||awakening.Stage is not (1 or 2)
            ||q.AdvancementChain!=awakening.Stage+1||!definition.QuestConnections.Contains(q.Id)))
            throw new InvalidDataException("Dungeon awakening requires its exact connected first or second awakening map quest");
        bool matches=q.Kind switch
        {
            LocalQuestKind.ClearMap=>(q.Data.Length==1||q.Data.Length==2&&q.Data[1]==-1
                ||q is {Id:6376,Subtype:0,Data:[292101143,12008]}&&definition.Id==5107
                    &&definition.QuestConnections.Contains(q.Id)&&definition.Start.Companions.Any(apc=>apc.Code==q.Data[1]))&&q.Data[0]>0
                &&LocalWisdomStory.CombatRooms(definition).Any(room=>LocalDungeonCombatRules.QuestRoomMaps(definition,room)
                    .Any(map=>LocalQuestRoute.MatchesClearMap(q,definition.Id,map))),
            LocalQuestKind.HuntMonster when q.Id is >=12443 and <=12445=>q.DestinationDungeons.Contains(checked((int)definition.Id)),
            LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster=>LocalQuestHuntTarget.All(q)
                .Any(row=>row.AppliesTo(definition.Id,definition.Difficulty)),
            LocalQuestKind.ClearCondition=>MatchesClear(q,definition.Id,definition.Difficulty),
            LocalQuestKind.QuestClear=>catalog is not null&&q.DestinationDungeons.Contains(checked((int)definition.Id))
                &&(LocalQuestMixedDungeonParents.Connected(q,definition,catalog)&&IsOrderedDungeonParent(q,catalog)
                    ||IsDungeonNpcHandInParent(q,catalog)
                      &&(definition.QuestConnections.Contains(q.Id)||definition.QuestConnections.Contains(q.Children[^1]))),
            _=>false
        };
        if(!matches)throw new InvalidDataException("Quest objective does not belong to the current dungeon definition");
    }
    public static void RequireCompletedDungeonObjective(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,ILocalQuestCatalog catalog,LocalDungeonState? run=null,LocalAccountSnapshot? account=null)
    {
        if(q.Id==3275)
        {
            if(account is null)throw new InvalidDataException("Noire completion requires its current owner");
            var completed=RequireCompletedNoire(c,assets,q,catalog,account);
            if(run is not null&&(run.RunId!=completed||!run.Current(account)))
                throw new InvalidDataException("Noire completion belongs to another run");
            return;
        }
        if(q.Kind==LocalQuestKind.Cinematic&&q.DungeonCinematicTarget is not null)
        {LocalQuestCinematic.RequireCompleted(c,assets,q,run,account);return;}
        if(q.Kind==LocalQuestKind.Seeking&&run is not null)
        {
            RequireDungeonObjective(q,run,catalog);
            if(Remaining(c,assets,q,catalog)!=0)throw new InvalidDataException("Dungeon collection materials are not complete");
            return;
        }
        // 副本内NPC交材料：材料已持有且NPC已确认(NpcMet)才允许完成；材料由
        // 完成事务(LocalQuestsRules.Materials)扣除并写入 quest: 回执。
        if(q.Kind==LocalQuestKind.SeekAndMeetNpc&&run is not null)
        {
            RequireDungeonObjective(q,run,catalog);
            if(Remaining(c,assets,q,catalog)!=0)throw new InvalidDataException("Dungeon NPC hand-in objective is not complete");
            return;
        }
        if(q.Kind==LocalQuestKind.QuestClear&&run is not null)
        {
            RequireCompletedDungeonTerminal(c,assets,q,catalog,run,account);
            return;
        }
        if(!IsDungeonObjective(q)||Remaining(c,assets,q,catalog)!=0)
            throw new InvalidDataException("Dungeon quest objective is not complete");
        // AdvanceDungeon validates event identity before these keys are saved
        // together with progress; a client callback cannot create either fact.
        if(run is not null)RequireDungeonObjective(q,run);
        string deathPrefix=$"dungeon-death:{run?.RunId:N}:",roomPrefix=$"dungeon-room-clear:{run?.RunId:N}:",passivePrefix=$"dungeon-passive-death:{run?.RunId:N}:";
        bool HasEvent(string key)=>!string.IsNullOrWhiteSpace(key)&&key.Length<=256&&(run is null
            ||key==$"dungeon-clear:{run.RunId:N}"
            ||key.Length>deathPrefix.Length&&key.StartsWith(deathPrefix,StringComparison.Ordinal)
            ||key.Length>roomPrefix.Length&&key.StartsWith(roomPrefix,StringComparison.Ordinal)
            ||key.Length>passivePrefix.Length&&key.StartsWith(passivePrefix,StringComparison.Ordinal));
        if(!c.Gameplay.Quests.Active[q.Id].Receipts.Any(HasEvent))
            throw new InvalidDataException("Dungeon quest completion has no saved server event");
        if(run is not null&&q.Kind==LocalQuestKind.HuntEnemy)
            for(int i=0;i<q.Data.Length/5;i++)if(q.Data[i*5+3]==3)RequireCompletedPassiveTarget(c,assets,q,run,account,i);
        if(run is not null&&q.Kind==LocalQuestKind.ClearMap&&account is not null)
        {
            var active=c.Gameplay.Quests.Active[q.Id];
            if(!ObjectiveRooms(run).Any(room=>run.ClearedRooms.Contains((room.X,room.Y))
                &&LocalDungeonCombatRules.QuestRoomMaps(run.Definition!,room).Contains((uint)q.Data[0])
                &&active.Receipts.Contains(LocalDungeonCombatRules.RoomKey(run,room)+":"+q.Data[0])
                &&RequireCommittedRoomClear(account,c,assets,run,room)))
                throw new InvalidDataException("Map objective lacks its committed current-run room clear");
        }
    }
    // 副本内剧情链：QuestClear(2) 父任务的末子若是在副本里向 NPC 交材料
    // （seek n meet npc，如 3640→3688 机械吉赛尔的零件），父任务也属于该迷宫。
    public static bool IsDungeonNpcHandInParent(LocalQuestDefinition q,ILocalQuestCatalog catalog)
    {
        if(q is not {Kind:LocalQuestKind.QuestClear,Subtype:2,Grade:"epic"}||q.AwakeningAward is not null
            ||q.UnsupportedReason is not null||!q.Materials.IsEmpty||q.Children.IsEmpty
            ||!q.Data.SequenceEqual(q.Children.Select(id=>(int)id)))return false;
        if(catalog.Get(q.Children[^1]) is not {} last||last.Parent!=q.Id||last.Kind!=LocalQuestKind.SeekAndMeetNpc
            ||last.Materials.IsEmpty||last.AwakeningAward is not null||last.UnsupportedReason is not null
            ||!last.DestinationDungeons.All(id=>q.DestinationDungeons.Contains(id)))return false;
        foreach(ushort id in q.Children.Take(q.Children.Length-1))
        {
            if(catalog.Get(id) is not {} child||child.Parent!=q.Id||!IsDungeonObjective(child)
                ||!child.Materials.IsEmpty||child.UnsupportedReason is not null)return false;
        }
        return true;
    }
    // A joint [quest clear] parent can own hidden delivery/clear-map children whose
    // server objective is already satisfied but whose completion request never
    // arrives (e.g. 3521/3557 root of 根特的守护神). Complete only reward-free,
    // material-free Seeking/ClearMap children with a satisfied objective so the
    // parent can finish when the client finally clicks 完成.
    public static LocalCharacter AutoCompleteSatisfiedTownChildren(LocalCharacter c,LocalAssetsSnapshot assets,
        LocalQuestDefinition parent,ILocalQuestCatalog catalog)
    {
        if(parent.Kind!=LocalQuestKind.QuestClear||parent.Subtype!=2)return c;
        foreach(ushort childId in parent.Children)
        {
            if(c.Gameplay.Quests.Cleared.GetValueOrDefault(childId)!=0)continue;
            if(!c.Gameplay.Quests.Active.ContainsKey(childId)||catalog.Get(childId) is not {} child)continue;
            if(child.Kind is not (LocalQuestKind.Seeking or LocalQuestKind.ClearMap)||!child.Materials.IsEmpty
                ||!child.Rewards.IsEmpty||child.GoldAward!=0||child.TpAward!=0||child.AwakeningAward is not null)continue;
            uint remaining;
            try{remaining=Remaining(c,assets,child,catalog);}
            catch(InvalidDataException){continue;}
            if(remaining!=0)continue;
            c=MarkCompleted(c,child);
        }
        return c;
    }
    // 3458→3472、3640→3687、3748→3767 三个隐藏猎杀子任务没有单独交付 NPC。
    // 击杀数已经落库、Remaining 归零后客户端不发 C34，由回城自动补交子任务。
    public static bool IsResumableHuntChild(LocalQuestDefinition q)=>q.Parent switch
    {
        3458=>q.Id==3472&&q.Kind==LocalQuestKind.HuntMonster,
        3640=>q.Id==3687&&q.Kind==LocalQuestKind.HuntMonster,
        3748=>q.Id==3767&&q.Kind==LocalQuestKind.HuntEnemy,
        _=>false
    };
    public static bool IsOrderedDungeonParent(LocalQuestDefinition q,ILocalQuestCatalog catalog)=>q.Kind==LocalQuestKind.QuestClear
        &&q.Subtype==2&&q.Materials.IsEmpty&&q.AwakeningAward is null&&!q.Children.IsEmpty&&q.Data.SequenceEqual(q.Children.Select(id=>(int)id))
        &&q.Children.Distinct().Count()==q.Children.Length
        &&(LocalQuestMixedDungeonParents.Supported(q,catalog)||q.Children.All(id=>catalog.Get(id) is {} child
            &&child.Parent==q.Id&&IsDungeonObjective(child)&&child.Materials.IsEmpty&&child.AwakeningAward is null&&child.UnsupportedReason is null))
        &&catalog.Get(q.Children[^1])!.Kind==LocalQuestKind.ClearMap;
    public static bool IsOrderedPassiveFirstChild(LocalQuestDefinition q,ILocalQuestCatalog catalog)=>q.Kind==LocalQuestKind.HuntEnemy
        &&q.Data.Length>=5&&q.Data.Length%5==0&&q.Data[3]==3&&q.Parent!=0&&catalog.Get(q.Parent) is {} parent
        &&IsOrderedDungeonParent(parent,catalog)&&parent.Children[0]==q.Id;
    public static bool IsStandalonePassiveObjective(LocalQuestDefinition q)=>IsDungeonStandaloneHuntPassive(q)
        &&q.Data is [>0,>=-1 and <=byte.MaxValue,>0 and not ushort.MaxValue,3,>0]
        &&q.DestinationDungeons.Contains(q.Data[0]);
    // 副本内也可包含多行被动目标。迷宫要关联任务，进度只由被动事件写入。
    public static bool IsDungeonStandaloneHuntPassive(LocalQuestDefinition q)
        =>q is {Parent:0,Grade:"epic",Kind:LocalQuestKind.HuntEnemy,Subtype:-1,AwakeningAward:null,UnsupportedReason:null}
            &&q.Materials.IsEmpty&&q.Data.Length>=5&&q.Data.Length%5==0
            &&LocalQuestHuntTarget.All(q).All(row=>row.Kind==3);
    // 同一行的目标数量可以分散在多间房。只有本房仍在场的指定目标会阻止清场，
    // 通配击杀计数和其他迷宫的目标不能锁门。难度与 AdvanceDungeon 一样按最低难度解释。
    private static IEnumerable<(uint Code,uint Remaining)> PendingMonsterRows(LocalCharacter c,ILocalQuestCatalog quests,LocalDungeonDefinition definition)
    {
        foreach(var (id,active) in c.Gameplay.Quests.Active)
        {
            if(quests.Get(id) is not {Kind:LocalQuestKind.HuntMonster,UnsupportedReason:null} quest||active.Remaining.IsDefault
                ||!quest.DestinationDungeons.Contains(checked((int)definition.Id)))continue;
            for(int i=0;i<LocalQuestHuntTarget.Rows(quest)&&i<active.Remaining.Length;i++)
            {
                var row=LocalQuestHuntTarget.Read(quest,i);
                if(active.Remaining[i]>0&&row.Code>0&&row.Dungeon==definition.Id&&row.AppliesTo(definition.Id,definition.Difficulty))
                    yield return ((uint)row.Code,active.Remaining[i]);
            }
        }
    }
    private static int LivingTargets(LocalDungeonState run,LocalDungeonRoom room,uint code,bool apc=false)
    {
        if(!room.Monsters.Any(m=>m.Code==code&&m.AiScriptIndex.HasValue==apc))return 0;
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        int count=0;
        for(int i=0;i<room.Monsters.Length;i++)
            if(room.Monsters[i].Code==code&&room.Monsters[i].AiScriptIndex.HasValue==apc
                &&!run.DeadActors.Contains(checked((ushort)(first+i))))count++;
        return count;
    }
    public static bool HasPendingMonsterKillInRoom(LocalCharacter c,ILocalQuestCatalog quests,LocalDungeonState run,LocalDungeonRoom room)
        =>run.Definition is {} definition&&!room.Monsters.IsDefaultOrEmpty
            &&PendingMonsterRows(c,quests,definition).Any(row=>LivingTargets(run,room,row.Code)>0);

    internal static IEnumerable<(uint Code,LocalActiveQuest Active,LocalQuestDefinition Quest)> PendingPassiveRows(
        LocalCharacter c,ILocalQuestCatalog quests,LocalDungeonDefinition definition)
    {
        foreach(var (id,active) in c.Gameplay.Quests.Active)
        {
            if(quests.Get(id) is not {Kind:LocalQuestKind.HuntEnemy,UnsupportedReason:null} quest||active.Remaining.IsDefault
                ||!quest.DestinationDungeons.Contains(checked((int)definition.Id)))continue;
            // 与被动物件 C39 的接收范围一致，迷宫可以连接父任务，也可以只连接当前子任务。
            if(quest.Parent==0)
            {
                if(!IsDungeonStandaloneHuntPassive(quest)||!definition.QuestConnections.Contains(id))continue;
            }
            else if(!c.Gameplay.Quests.Active.ContainsKey(quest.Parent)
                ||quests.Get(quest.Parent) is not {Kind:LocalQuestKind.QuestClear,Subtype:2} parent||!parent.Children.Contains(id)
                ||!LocalQuestRoute.Connected(definition,quest))continue;
            for(int i=0;i<LocalQuestHuntTarget.Rows(quest)&&i<active.Remaining.Length;i++)
            {
                var row=LocalQuestHuntTarget.Read(quest,i);
                if(active.Remaining[i]>0&&row is {Kind:3,Code:>0}&&row.AppliesTo(definition.Id,definition.Difficulty))
                    yield return ((uint)row.Code,active,quest);
            }
        }
    }
    // C39 已经提交的实例无需再等待。同码多实例通过正文摘要后缀区分。
    public static bool HasPendingPassiveHuntInRoom(LocalCharacter c,ILocalQuestCatalog quests,LocalDungeonState run,LocalDungeonRoom room)
    {
        if(run.Definition is not {} definition||room.PassiveObjectCodes.IsDefaultOrEmpty)return false;
        foreach(var (code,active,_) in PendingPassiveRows(c,quests,definition))
        {
            int placements=room.PassiveObjectCodes.Count(target=>target==code);
            if(placements==0||LocalDungeonCombatRules.IsSettlementAltar(run,room,code))continue;
            if(!run.DeadPassiveObjects.Contains((room.X,room.Y,code)))return true;
            if(placements==1)continue;
            string prefix=LocalDungeonCombatRules.PassiveKey(run,room,code)+":";
            if(active.Receipts.Count(key=>key.StartsWith(prefix,StringComparison.Ordinal))<placements)return true;
        }
        return false;
    }
    public static bool IsPendingMonsterKillTarget(LocalCharacter c,ILocalQuestCatalog quests,LocalDungeonState run,uint code)
        =>run.Definition is {} definition&&PendingMonsterRows(c,quests,definition).Any(row=>row.Code==code);

    // 单次 C39 只能消耗当前演员。必须逐行核对，不能因其中一行命中就跳过其它目标。
    public static bool CompletesPendingMonsterKillInRoom(LocalCharacter c,ILocalQuestCatalog quests,LocalDungeonState run,LocalDungeonRoom room,uint code)
    {
        if(run.Definition is not {} definition)return false;
        bool matched=false;
        foreach(var row in PendingMonsterRows(c,quests,definition))
        {
            int living=LivingTargets(run,room,row.Code);
            if(living==0)continue;
            if(row.Code!=code||row.Remaining>1&&living>1)return false;
            matched=true;
        }
        return matched;
    }

    public static bool IsActiveHuntPassiveTarget(LocalAccountSnapshot account,ILocalQuestCatalog quests,LocalDungeonState run,uint code)
        =>account.Selected is {} character&&run.Definition is {} definition
            &&PendingPassiveRows(character,quests,definition).Any(row=>row.Code==code);

    public static Guid RequireCompletedTownPassive(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,
        ILocalQuestCatalog catalog,LocalAccountSnapshot account)
    {
        bool standalone=IsStandalonePassiveObjective(q);
        if(!assets.Current(account)||assets.CharacterId!=c.Id||!standalone&&!IsOrderedPassiveFirstChild(q,catalog)
            ||!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))
            throw new InvalidDataException("Town passive confirmation requires a supported active objective");
        ValidateActive(q,active);
        if(!standalone)
        {
            if(!c.Gameplay.Quests.Active.TryGetValue(q.Parent,out var parent))throw new InvalidDataException("Town passive parent is absent");
            ValidateActive(catalog.Get(q.Parent)!,parent);
        }
        Guid run=Guid.Empty;
        for(int target=0;target<LocalQuestHuntTarget.Rows(q);target++)
        {
            var row=LocalQuestHuntTarget.Read(q,target);if(row.Kind!=3)continue;
            if(active.Remaining[target]!=0)throw new InvalidDataException("Town passive hunt target is not complete");
            int facts=0;
            foreach(string key in active.Receipts.Where(key=>key.StartsWith("dungeon-passive-death:",StringComparison.Ordinal)))
            {
                if(!assets.Receipts.TryGetValue(key,out var receipt))continue;
                try
                {
                    var input=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptInput>(receipt.Input);
                    if(input is null)throw new InvalidDataException("Town passive source is missing");
                    if(input.Code!=row.Code)continue;
                    var result=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptResult>(receipt.Result);
                    // 13099 同时经过原生被动掉落通道。即便这次没掉物品也会写 v2 和掉落表摘要，
                    // 不能在早退回城后只认无掉落通道的 v1。
                    bool nativeObject=input.Version==LocalDungeonCombatRules.PassiveDropVersion;
                    if(!PermanentSource(receipt,key,assets)||JsonSerializer.Serialize(input)!=receipt.Input||result is null
                        ||JsonSerializer.Serialize(result)!=receipt.Result||input.Source!=LocalDungeonCombatRules.Source
                        ||input.Version!=LocalDungeonCombatRules.PassiveSourceVersion(input.Code,nativeObject)||input.Account!=account.Account
                        ||nativeObject&&(input.Code>=ushort.MaxValue||result.DropRuleHash is not {Length:64}||!result.DropRuleHash.All(Uri.IsHexDigit))
                        ||input.OwnerGuid==Guid.Empty||input.Epoch<=0||input.Character!=c.Id||input.RunId==Guid.Empty
                        ||input.Dungeon is 0 or >int.MaxValue||!row.MatchesReceipt(input.Dungeon,input.Difficulty)
                        ||!q.DestinationDungeons.Contains(checked((int)input.Dungeon))
                        ||input.MapId==0||input.PassiveOrdinal<0||input.Class!=1||input.Opcode!=39
                        ||input.ResourceHash is not {Length:64}||!input.ResourceHash.All(Uri.IsHexDigit)
                        ||result.Actor!=input.Code||result.ExperienceAward!=0||!result.QuestChanged)
                        throw new InvalidDataException("Town passive confirmation differs from its complete permanent source");
                    var body=Convert.FromBase64String(input.Body).ToImmutableArray();
                    var report=new LocalDungeonDeathCommand(input.Code,ushort.MaxValue,body);
                    if(!LocalDungeonCombatRules.PassiveBodyMatches(report))throw new InvalidDataException("Town passive death report is incomplete or inconsistent");
                    string baseKey=$"dungeon-passive-death:{input.RunId:N}:{input.MazeIndex}:{input.RoomX}:{input.RoomY}:{input.Code}";
                    if(key!=baseKey&&key!=baseKey+":"+Convert.ToHexString(SHA256.HashData(body.AsSpan())))
                        throw new InvalidDataException("Town passive death key differs from its room or report");
                    if(run!=Guid.Empty&&run!=input.RunId)throw new InvalidDataException("Town passive targets belong to different dungeon runs");
                    run=input.RunId;facts++;
                }
                catch(Exception error) when(error is JsonException or FormatException or ArgumentException)
                {throw new InvalidDataException("Town passive death receipt is malformed",error);}
            }
            if(facts<row.Count)throw new InvalidDataException("Town passive target has insufficient permanent death facts");
        }
        if(run==Guid.Empty)throw new InvalidDataException("Town passive confirmation has no saved permanent death source");
        return run;
    }
    public static LocalQuestDefinition? RequireCompletedDungeonTerminal(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,
        ILocalQuestCatalog catalog,LocalDungeonState run,LocalAccountSnapshot? account)
    {
        RequireDungeonObjective(q,run,catalog);
        if(!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var parent))throw new InvalidDataException("Quest is not active");
        ValidateActive(q,parent);
        foreach(ushort id in q.Children.Take(q.Children.Length-1))RequireChildCompletion(c,assets,catalog.Get(id)!,account:account);
        var terminal=catalog.Get(q.Children[^1])!;RequireDungeonObjective(terminal,run);
        if(c.Gameplay.Quests.Cleared.GetValueOrDefault(terminal.Id)!=0){RequireChildCompletion(c,assets,terminal,run);return null;}
        if(account is null)throw new InvalidDataException("Dungeon parent confirmation requires the current account's committed room facts");
        RequireCompletedDungeonObjective(c,assets,terminal,catalog,run,account);
        return terminal;
    }
    public static (LocalQuestDefinition? Terminal,Guid RunId) RequireCompletedTownTerminal(LocalCharacter c,LocalAssetsSnapshot assets,
        LocalQuestDefinition q,ILocalQuestCatalog catalog,LocalAccountSnapshot account)
    {
        if(!assets.Current(account)||assets.CharacterId!=c.Id||!IsOrderedDungeonParent(q,catalog)
            ||!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))throw new InvalidDataException("Town parent claim has no supported active ordered chain");
        ValidateActive(q,active);
        foreach(ushort id in q.Children.Take(q.Children.Length-1))RequireChildCompletion(c,assets,catalog.Get(id)!,account:account);
        var terminal=catalog.Get(q.Children[^1])!;
        if(c.Gameplay.Quests.Cleared.GetValueOrDefault(terminal.Id)!=0)
        {RequireChildCompletion(c,assets,terminal);return(null,ReadChildCompletion(c,assets,terminal)!.DungeonRunId);}
        if(!c.Gameplay.Quests.Active.TryGetValue(terminal.Id,out var objective))throw new InvalidDataException("Terminal child is not active");
        ValidateActive(terminal,objective);
        if(objective.Remaining.Any(n=>n!=0))throw new InvalidDataException("Terminal child is not ready");
        foreach(string key in objective.Receipts)
        {
            string[] fields=key.Split(':');
            if(fields.Length!=6||fields[0]!="dungeon-room-clear"||!Guid.TryParseExact(fields[1],"N",out var run)||run==Guid.Empty
                ||!byte.TryParse(fields[2],out var maze)||!byte.TryParse(fields[3],out var x)||!byte.TryParse(fields[4],out var y)
                ||!uint.TryParse(fields[5],out var map)||map!=terminal.Data[0]
                ||key!=$"dungeon-room-clear:{run:N}:{maze}:{x}:{y}:{map}")continue;
            string roomKey=$"dungeon-room-clear:{run:N}:{maze}:{x}:{y}";
            if(assets.Receipts.TryGetValue(roomKey,out var empty))
            {
                if(!PermanentSource(empty,roomKey,assets)||empty.Result!="room-cleared:no-blocking-spawns")
                    throw new InvalidDataException("Town parent claim has an invalid permanent empty-room receipt");
                try
                {
                    var input=JsonSerializer.Deserialize<EmptyRoomInput>(empty.Input);
                    if(input is null||JsonSerializer.Serialize(input)!=empty.Input||input.Source!="ServerGeneratedEmptyRoom"
                        ||input.Version!=LocalDungeonCombatRules.Version||!HistoricalSource(input.Account,input.OwnerGuid,input.Epoch,input.Character,
                            input.RunId,input.Id,input.MazeIndex,input.X,input.Y,input.MapId,input.Maps,input.ResourceHash,account,c,terminal,run,maze,x,y,input.MapId)
                        ||input.Spawns.IsDefault||input.Spawns.Any(spawn=>spawn is null||spawn.BlocksRoom))
                        throw new InvalidDataException("Town parent claim differs from its complete empty-room source");
                    // 基础房的空房记录与同坐标舞台的死亡可同时存在，必须命中任务指向的地图。
                    if(input.Maps.Contains(map))return(terminal,run);
                }
                catch(JsonException error){throw new InvalidDataException("Town empty-room completion receipt is malformed",error);}
            }
            string prefix=$"dungeon-death:{run:N}:{maze}:{x}:{y}:";
            foreach(var pair in assets.Receipts.Where(pair=>pair.Key.StartsWith(prefix,StringComparison.Ordinal)))
            {
                try
                {
                    if(JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(pair.Value.Result) is not {RoomCleared:true} result
                        ||result.Maps.IsDefault||!result.Maps.Contains(map))continue;
                }
                catch(JsonException){continue;}
                var death=HistoricalDeath(pair.Key,pair.Value,assets,account,c,terminal,run,maze,x,y,map);
                if(death.Result.RoomCleared)return(terminal,run);
            }
        }
        throw new InvalidDataException("Town parent claim has no permanent terminal room completion source");
    }
    public static Guid RequireCompletedNoire(LocalCharacter character,LocalAssetsSnapshot assets,LocalQuestDefinition quest,
        ILocalQuestCatalog catalog,LocalAccountSnapshot account)
    {
        if(!LocalNoireCinematic.Quest(quest)||!assets.Current(account)||Remaining(character,assets,quest,catalog)!=0)
            throw new InvalidDataException("Noire claim has no completed current objective");
        foreach(string key in character.Gameplay.Quests.Active[quest.Id].Receipts)
        {
            if(!assets.Receipts.TryGetValue(key,out var receipt))continue;
            LocalDungeonDeathReceiptInput? input;
            try{input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input);}
            catch(JsonException error){throw new InvalidDataException("Noire source is malformed",error);}
            if(input?.ScriptTerminal?.QuestId!=3275)continue;
            LocalNoireCinematic.ValidateSource(input);
            var proof=HistoricalDeath(key,receipt,assets,account,character,quest,input.RunId,2,5,0,70168);
            if(proof.Result.RoomCleared&&proof.Result.DungeonCleared)return input.RunId;
        }
        throw new InvalidDataException("Noire claim lacks its permanent final movie destruction");
    }
    public static Guid RequireCompletedScriptTerminal(LocalCharacter character,LocalAssetsSnapshot assets,LocalQuestDefinition quest,
        ILocalQuestCatalog catalog,LocalAccountSnapshot account)
    {
        if(quest.Id is not (12301 or 6413 or 6422 or 3213)||quest.Kind!=LocalQuestKind.ClearMap||quest.Data.Length!=1
            ||!assets.Current(account)||Remaining(character,assets,quest,catalog)!=0)
            throw new InvalidDataException("Script terminal town claim has no current completed objective");
        foreach(string key in character.Gameplay.Quests.Active[quest.Id].Receipts)
        {
            string[] fields=key.Split(':');
            if(fields.Length!=6||fields[0]!="dungeon-room-clear"||!Guid.TryParseExact(fields[1],"N",out var run)||run==Guid.Empty
                ||!byte.TryParse(fields[2],out var maze)||!byte.TryParse(fields[3],out var x)||!byte.TryParse(fields[4],out var y)
                ||!uint.TryParse(fields[5],out var map)||map!=quest.Data[0]
                ||key!=$"dungeon-room-clear:{run:N}:{maze}:{x}:{y}:{map}")continue;
            string prefix=$"dungeon-death:{run:N}:{maze}:{x}:{y}:";
            foreach(var receipt in assets.Receipts.Values.Where(row=>row.Key.StartsWith(prefix,StringComparison.Ordinal)))
            {
                LocalDungeonDeathReceiptInput? input;
                try{input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input);}
                catch(JsonException error){throw new InvalidDataException("Script terminal source is malformed",error);}
                if(input?.ScriptTerminal is null)continue;
                var proof=HistoricalDeath(receipt.Key,receipt,assets,account,character,quest,run,maze,x,y,map);
                if(proof.Result.RoomCleared&&proof.Result.DungeonCleared)return run;
            }
        }
        throw new InvalidDataException("Script terminal town claim lacks its permanent completion source");
    }
    private sealed record EmptyRoomInput(string Source,string Version,string Account,Guid OwnerGuid,long Epoch,ushort Character,
        Guid RunId,uint Id,byte MazeIndex,byte X,byte Y,uint MapId,ImmutableArray<uint> Maps,string ResourceHash,ImmutableArray<LocalDungeonMonster> Spawns);
    private static bool PermanentSource(LocalRewardReceipt receipt,string key,LocalAssetsSnapshot assets)=>receipt.Key==key
        &&receipt.Revision>0&&receipt.Revision<=assets.Revision&&!receipt.Grants.IsDefault&&receipt.Grants.IsEmpty;
    private static bool HistoricalSource(string account,Guid owner,long epoch,ushort character,Guid run,uint dungeon,byte maze,byte x,byte y,
        uint map,ImmutableArray<uint> maps,string hash,LocalAccountSnapshot current,LocalCharacter c,LocalQuestDefinition terminal,
        Guid expectedRun,byte expectedMaze,byte expectedX,byte expectedY,uint target)=>account==current.Account&&owner!=Guid.Empty&&epoch>0
        &&character==c.Id&&run==expectedRun&&maze==expectedMaze&&x==expectedX&&y==expectedY&&dungeon is >0 and <=int.MaxValue
        &&(terminal.DestinationDungeons.IsEmpty||terminal.DestinationDungeons.Contains(checked((int)dungeon)))
        &&!maps.IsDefault&&!maps.IsEmpty&&maps.Contains(map)&&maps.Contains(target)&&maps.SequenceEqual(maps.Distinct().Order())
        &&hash is {Length:64}&&hash.All(Uri.IsHexDigit);
    private static (LocalDungeonDeathReceiptInput Input,LocalDungeonDeathReceiptResult Result) HistoricalDeath(string key,LocalRewardReceipt receipt,
        LocalAssetsSnapshot assets,LocalAccountSnapshot account,LocalCharacter c,LocalQuestDefinition terminal,Guid run,byte maze,byte x,byte y,uint map,bool allowCleanup=true)
    {
        if(!PermanentSource(receipt,key,assets))throw new InvalidDataException("Town terminal death has an invalid permanent receipt");
        try
        {
            var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input);
            var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result);
            if(input is null||result is null||JsonSerializer.Serialize(input)!=receipt.Input||!LocalDungeonCombatRules.SupportedDeathSource(input)
                ||!HistoricalSource(input.Account,input.OwnerGuid,input.Epoch,input.Character,input.RunId,input.Dungeon,input.MazeIndex,
                    input.RoomX,input.RoomY,input.MapId,input.Maps,input.ResourceHash,account,c,terminal,run,maze,x,y,map)
                ||key!=$"dungeon-death:{run:N}:{maze}:{x}:{y}:{input.Actor}"||input.Actor is <402 or >=ushort.MaxValue
                ||input.Code==0||input.Level==0||input.Type>3||input.RewardLevel==0||input.ExperienceMultiplier<=0
                ||input.ExperienceHash is not {Length:64}||!input.ExperienceHash.All(Uri.IsHexDigit)||result.Actor!=input.Actor
                ||result.ExperienceAward>input.ExperienceAward||result.Maps.IsDefault||!result.Maps.SequenceEqual(input.Maps)
                ||result.Totals.IsDefault||result.Totals.Length!=4||result.DungeonCleared&&!result.RoomCleared||result.Drops.IsDefault
                ||result.DropRuleHash is null||result.DropRuleHash.Length!=0&&(result.DropRuleHash.Length!=64||!result.DropRuleHash.All(Uri.IsHexDigit))
                ||!result.Drops.IsEmpty&&result.DropRuleHash.Length!=64)
                throw new InvalidDataException("Town terminal death differs from its complete frozen source");
            LocalDungeonCombatRules.RequireActorRewardShape(input,result);
            var body=Convert.FromBase64String(input.Body).ToImmutableArray();
            if(body.Length<74)throw new InvalidDataException("Town terminal death report is incomplete");
            if(input.Source==LocalDungeonCombatRules.GmSource&&(body.Length!=74||body[30]!=0))throw new InvalidDataException("Town terminal GM death source is invalid");
            var report=new LocalDungeonDeathCommand(input.Actor,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[4..]),body);
            if(!LocalDungeonCombatRules.BodyMatches(report))throw new InvalidDataException("Town terminal death report differs from its actor");
            if(input.ScriptTerminal is not null)
            {
                if(!allowCleanup)throw new InvalidDataException("Script terminal cannot be another terminal's prerequisite");
                LocalDungeonScriptTerminal.ValidateHistorical(input,result,receipt,terminal,dependency=>
                {
                    string dependencyKey=$"dungeon-death:{run:N}:{maze}:{x}:{y}:{dependency}";
                    if(!assets.Receipts.TryGetValue(dependencyKey,out var dependencyReceipt))
                        throw new InvalidDataException("Town terminal lacks an earlier APC receipt");
                    var proof=HistoricalDeath(dependencyKey,dependencyReceipt,assets,account,c,terminal,run,maze,x,y,map,false);
                    return(proof.Input,proof.Result,dependencyReceipt);
                });
            }
            else if(input.SummonedActor is not null)
                LocalDungeonSummonRules.ValidateCommitted(input,assets,receipt.Revision);
            else if(input.CompanionActor!=0)
            {if(!LocalDungeonCombatRules.HasCompanionParticipation(report,input.CompanionActor))throw new InvalidDataException("Town terminal death has invalid companion attribution");}
            else if(input.Version==LocalDungeonCombatRules.UnattributedVersion)
            {
                // The complete zero-reward Ghent source was validated above.
                // This records room removal, without granting a player kill.
                // RequireActorRewardShape has already checked the native report
                // and zero-reward contract; this is a room-clear fact, not a kill.
            }
            else if(input.CleanupBossActor==0)
            {if(report.ReportedOwnerKey!=c.Id)throw new InvalidDataException("Town terminal death has invalid player attribution");}
            else
            {
                if(!allowCleanup||!LocalDungeonCombatRules.IsBossCleanupReport(report,new(input.Code,input.Level,input.Type,input.BlocksRoom)
                    {Dummy=input.Dummy,AiScriptIndex=input.AiScriptIndex})
                    ||input.ExperienceAward!=0||result.ExperienceAward!=0
                    ||(!result.Drops.IsEmpty||result.DropRuleHash.Length!=0)&&input is not {Dungeon:LocalWisdomRules.Dungeon,Code:LocalWisdomRules.PillarMarker}
                    ||input.CleanupBossActor==input.Actor||!assets.Receipts.TryGetValue($"dungeon-death:{run:N}:{maze}:{x}:{y}:{input.CleanupBossActor}",out var boss)
                    ||boss.Revision>=receipt.Revision)throw new InvalidDataException("Town terminal cleanup lacks its earlier boss death");
                var proof=HistoricalDeath(boss.Key,boss,assets,account,c,terminal,run,maze,x,y,map,false);
                if(proof.Input.CleanupBossActor!=0||proof.Input.Type!=3&&!LocalWisdomRules.IsWatcherBoss(proof.Input.Dungeon,proof.Input.Code)||proof.Input.Dummy||proof.Input.ResourceHash!=input.ResourceHash
                    ||proof.Input.OwnerGuid!=input.OwnerGuid||proof.Input.Epoch!=input.Epoch)
                    throw new InvalidDataException("Town terminal cleanup differs from its boss dependency");
            }
            return(input,result);
        }
        catch(Exception error) when(error is JsonException or FormatException or ArgumentException)
        {throw new InvalidDataException("Town terminal death receipt is malformed",error);}
    }
    private static void RequireCompletedPassiveTarget(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,
        LocalDungeonState? run,LocalAccountSnapshot? account,int target=0)
    {
        int at=target*5;
        // kind3=被动对象；kind1=普通/战斗怪（例如93阿登高地Boss 75043由结尾电影销毁，
        // 客户端用同一个 trigger=0x10 回调确认该hunt目标）。
        if(q.Kind!=LocalQuestKind.HuntEnemy||target<0||q.Data.Length<at+5||q.Data[at+3] is not (1 or 3)||run?.Definition is not {} definition||account is null
            ||q.Data[at]!=-1&&q.Data[at]!=definition.Id||!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))
            throw new InvalidDataException("Dungeon hunt callback does not name the first current task target");
        ValidateActive(q,active);
        if(active.Remaining[target]!=0)throw new InvalidDataException("Passive hunt target is not complete");
        uint code=checked((uint)q.Data[at+2]);
        if(q.Data[at+3]==1)
        {
            // 普通目标：进度必须已由击杀owner提交；这里只核对当前run确有该spawn的
            // 永久死亡收据（正常击杀或冻结电影销毁均可），不写新的进度事实。
            foreach(var room in ObjectiveRooms(run))
            {
                ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
                for(int i=0;i<room.Monsters.Length;i++)
                {
                    if(room.Monsters[i].Code!=code)continue;
                    ushort actor=checked((ushort)(first+i));
                    if(!run.DeadActors.Contains(actor))continue;
                    LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
                    return;
                }
            }
            throw new InvalidDataException("Dungeon hunt confirmation has no committed current-run spawn death");
        }
        foreach(var room in ObjectiveRooms(run).Where(room=>room.PassiveObjectCodes.Contains(code)))
        {
            string key=LocalDungeonCombatRules.PassiveKey(run,room,code);
            // 同码多实例（5947 奴隶/3519 铁笼）的收据 key 带正文摘要后缀；任一实例
            // 存在即可满足完成确认，实际数量已由 Remaining==0 约束。
            bool repeated=LocalDungeonCombatRules.RepeatedQuestPassive(run,room,code);
            bool present=repeated?active.Receipts.Any(saved=>saved.StartsWith(key+":",StringComparison.Ordinal))
                :active.Receipts.Contains(key);
            if(!present)continue;
            if(LocalDungeonCombatRules.ReadCommittedPassiveDeath(account,assets,run,room,code) is not null)return;
        }
        throw new InvalidDataException("Passive hunt confirmation has no committed current-run object death");
    }
    // A standalone dungeon task has no parent to validate. Match the PVF dungeon
    // and difficulty as a pair. RequireDungeonObjective still checks the concrete
    // room, enemy or collection source before acceptance.
    public static bool IsStandaloneDungeonOffer(LocalQuestDefinition q,LocalDungeonDefinition definition)
    {
        if(q.Parent!=0||q.Grade is not ("side" or "mission" or "episode" or "achievement" or "daily mission")
            ||!IsDungeonObjective(q)&&q.Kind!=LocalQuestKind.Seeking
            ||q.AdvancementChain!=0||q.AwakeningAward is not null||!q.Children.IsEmpty
            ||q.Grade=="daily mission"&&!LocalDailyQuestRules.Supported(q))return false;
        bool listed=q.DestinationRequirements.Any(d=>d.Dungeon==definition.Id
            &&LocalQuestDrops.MeetsDifficulty(d.MinimumDifficulty,definition.Difficulty));
        if(q.Kind is not (LocalQuestKind.HuntMonster or LocalQuestKind.HuntEnemy))return listed;
        // Earring quest 2635 declares both dungeons in the hunt rows, without [dungeon info].
        return (listed||q.DestinationRequirements.IsEmpty&&q.DestinationDungeons.IsEmpty)
            &&LocalQuestHuntTarget.All(q).Any(row=>(row.Dungeon!=-1||listed)&&row.AppliesTo(definition.Id,definition.Difficulty));
    }
    // The next Soldoros floor has a different room map. After handing in the
    // cleared floor, C31 can accept its successor but cannot credit the old room.
    public static bool IsSoldorosFollowup(LocalCharacter character,LocalQuestDefinition quest,LocalDungeonState run)
    {
        if(run is not {Gate:156,DungeonCleared:true,Phase:LocalDungeonPhase.Ready,
                Definition:{Id:100000004,Difficulty:0,MazeIndex:<=3} tower,Room:{} room}
            ||room.MapId!=100000151+tower.MazeIndex||!run.ClearedRooms.Contains((room.X,room.Y))
            ||quest is not {Grade:"episode",Kind:LocalQuestKind.ClearMap,Parent:0,Subtype:-1,MinimumLevel:95,
                UnsupportedReason:null,AdvancementChain:0,AwakeningAward:null}
            ||quest.Id is <6063 or >6065||quest.Id!=6063+tower.MazeIndex
            ||!quest.Data.SequenceEqual([100000152+tower.MazeIndex])||!IsStandaloneDungeonOffer(quest,tower)
            ||!quest.Materials.IsEmpty||!quest.AcceptItems.IsEmpty)return false;
        ushort previous=(ushort)(quest.Id-1);
        return tower.QuestConnections.SetEquals([previous])&&quest.Required.Length==1
            &&quest.Required[0].SequenceEqual([previous])&&character.Gameplay.Quests.Cleared.GetValueOrDefault(previous)!=0;
    }
    public static void RequireDungeonChildAcceptance(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,
        ILocalQuestCatalog catalog,LocalDungeonState run,LocalAccountSnapshot? account=null)
    {
        RequireDungeonObjective(q,run,catalog);
        if(q.Parent==0||catalog.Get(q.Parent) is not {Kind:LocalQuestKind.QuestClear} parent
            ||!LocalQuestMixedDungeonParents.Connected(parent,run.Definition!,catalog)
            ||!c.Gameplay.Quests.Active.TryGetValue(parent.Id,out var active))
            throw new InvalidDataException("Dungeon acceptance requires an active parent connected to the current task maze");
        ValidateActive(parent,active);RequireDungeonObjective(parent,run,catalog);
        int at=parent.Children.IndexOf(q.Id);
        if(at<0)throw new InvalidDataException("Dungeon child is absent from its parent's ordered objectives");
        foreach(ushort id in parent.Children.Take(at))RequireChildCompletion(c,assets,catalog.Get(id)!,account:account);
    }
    private static void RequireChildCompletion(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition child,LocalDungeonState? run=null,LocalAccountSnapshot? account=null)
    {
        var result=ReadChildCompletion(c,assets,child);
        if(result is not null&&(LocalQuestMixedDungeonParents.TownPredecessor(child)||LocalQuestMixedDungeonParents.MedicinePredecessor(child)))
        {
            if(result.DungeonRunId!=Guid.Empty)throw new InvalidDataException("Town predecessor has an unexpected dungeon claim source");
            return;
        }
        if(result is not null&&LocalQuestMixedDungeonParents.CinematicPredecessor(child))
        {
            LocalQuestCinematic.RequireCompleted(c,assets,child,null,account,claimed:true);
            return;
        }
        if(result is null||result.DungeonRunId==Guid.Empty||run is not null&&result.DungeonRunId!=run.RunId)
            throw new InvalidDataException("Dungeon child claim does not belong to the current run and objective");
    }
    private static LocalQuestCompletionReceipt? ReadChildCompletion(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition child)
    {
        string key="quest:"+child.Id;
        if(assets.CharacterId!=c.Id||c.Gameplay.Quests.Cleared.GetValueOrDefault(child.Id)==0||!assets.Receipts.TryGetValue(key,out var receipt)
            ||receipt.Key!=key||receipt.Revision<=0||receipt.Revision>assets.Revision
            ||receipt.Input!=JsonSerializer.Serialize(new LocalQuestCompleteCommand(child.Id)))
            return null;
        try
        {
            var result=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(receipt.Result);
            var expected=Rewards(c,child);
            return result is not null&&result.QuestId==child.Id&&result.ObjectiveHash==child.Hash&&result.Level>0
                &&result.GrowType<=0x3f&&(result.GrowType&15)<=5&&!result.Rewards.IsDefault&&!receipt.Grants.IsDefault
                &&result.Rewards.All(grant=>grant is not null&&grant.Template is not null&&grant.Count>0&&LocalItemRules.ValidTemplate(grant.Template))
                &&result.Rewards.Select(grant=>new LocalQuestItemRequirement(grant.Template.TemplateId,grant.Count)).SequenceEqual(expected)?result:null;
        }
        catch(JsonException){return null;}
    }
    public static LocalQuestCompletionReceipt? ChildCompletion(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition child)
        =>ReadChildCompletion(c,assets,child);
    // 地图回执按坐标存放，核验时必须使用实际提交清图的舞台，不能拿同坐标基础房的击杀代替。
    private static IEnumerable<LocalDungeonRoom> ObjectiveRooms(LocalDungeonState run)
    {
        var definition=run.Definition!;
        foreach(var room in LocalDungeonNavigation.OrderedRooms(definition))
        {
            if(room.CinematicLayer is not {} layer){yield return room;continue;}
            bool loaded=run.InitializedLayers.Contains((room.X,room.Y));
            if(LocalWisdomStory.CombatLayer(definition,room))
            {
                // 两层各有战斗事实。切换后仍然可以核实前一张图独立的清场证据。
                yield return room;
                foreach(var stage in LocalDungeonNavigation.Stages(layer))
                    if(loaded||run.Room==stage)yield return stage;
            }
            else if(loaded&&run.Room==layer)yield return layer;
            else yield return room;
        }
    }
    public static LocalCharacter ApplyClearedRoomToNewChild(LocalAccountSnapshot account,LocalCharacter c,LocalAssetsSnapshot assets,
        LocalQuestDefinition q,ILocalQuestCatalog catalog,LocalDungeonState run)
    {
        if(q.Kind!=LocalQuestKind.ClearMap)return c;
        foreach(var room in ObjectiveRooms(run).Where(room=>LocalDungeonCombatRules.QuestRoomMaps(run.Definition!,room).Contains((uint)q.Data[0])
            &&run.ClearedRooms.Contains((room.X,room.Y))))
        {
            RequireCommittedRoomClear(account,c,assets,run,room);
            c=LocalDungeonCombatRules.AdvanceRoom(c,assets,run,room,catalog);
        }
        return c;
    }
    private static bool RequireCommittedRoomClear(LocalAccountSnapshot account,LocalCharacter c,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalDungeonRoom room)
    {
        string key=LocalDungeonCombatRules.RoomKey(run,room);
        if(room.Monsters.All(monster=>!monster.BlocksRoom)&&assets.Receipts.TryGetValue(key,out var receipt))
        {
            if(!PermanentSource(receipt,key,assets)||receipt.Input!=LocalDungeonStoryScene.ClearInput(account,c,run,room)
                ||receipt.Result!="room-cleared:no-blocking-spawns")
                throw new InvalidDataException("Map objective has no committed empty-room clear");
            return true;
        }
        // [monster team] 0 的任务目标也可能是最后一次死亡。所有阻塞行仍须逐一校验，
        // 最后一份 RoomCleared 可以由已死亡的非阻塞任务演员提交。
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});bool clear=false;
        for(int i=0;i<room.Monsters.Length;i++)
        {
            ushort actor=checked((ushort)(first+i));
            if(room.Monsters[i].BlocksRoom||run.DeadActors.Contains(actor)&&assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(run,room,actor)))
                clear|=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor).RoomCleared;
        }
        if(!clear)throw new InvalidDataException("Map objective has no committed room clear");
        return true;
    }
    // 同一终局可由击杀者或攻坚队结算推进。阶段图、重复投递和不匹配的模式都不算。
    public static LocalCharacter AdvanceRaid(LocalCharacter c,LocalRaidState raid,uint dungeon)
    {
        if(!raid.Finished||raid.LastRun==Guid.Empty||raid.TitleGmClear)return c;
        if(raid.ValidSiroco&&raid.Siroco is {} siroco&&siroco.Cleared.Contains(dungeon)
            &&(siroco.Single?dungeon==100000411:LocalSirocoRun.IsCoffin(dungeon)))
        {
            Count(siroco.Single?(ushort)8744:(ushort)16001);
            if(siroco.Single)c=LocalSirocoTrials.FinishRaid(c,raid.LastRun);
            Count(8746);
        }
        else if(LocalRaidAuction.Chaos(raid)>=1&&LocalOzmaRun.IsThrone(dungeon)&&raid.Guide.Cleared.Contains(dungeon))
            Count(12435);
        return c;
        void Count(ushort id)
        {
            string key=$"quest-raid:{raid.LastRun:N}";
            if(!c.Gameplay.Quests.Active.TryGetValue(id,out var active)||active.Remaining is not [>0]
                ||active.Receipts.Contains(key))return;
            c=Set(c,id,active with {Remaining=[active.Remaining[0]-1],Receipts=active.Receipts.Add(key)});
        }
    }
    // Multiple eligible dungeon/difficulty pairs share one counter. A three-value row ends in a count.
    private static bool MatchesClear(LocalQuestDefinition quest,uint dungeon,int difficulty)
    {
        for(int i=0;i+1<quest.Data.Length;i+=2)
            if(quest.Data[i]==dungeon&&LocalQuestDrops.MeetsDifficulty(quest.Data[i+1],difficulty))return true;
        return false;
    }
    internal static LocalCharacter DazzlementObjective(LocalCharacter c,ILocalQuestCatalog catalog,ushort id,string key)
    {
        if(!c.Gameplay.Quests.Active.TryGetValue(id,out var active)||catalog.Get(id) is not {Kind:LocalQuestKind.Dazzlement} q)return c;
        ValidateActive(q,active);
        return active.Remaining[0]==0?c:Set(c,id,active with {Remaining=[0],Receipts=active.Receipts.Add(key)});
    }
    internal static LocalCharacter AdvanceFateFinal(LocalCharacter c,LocalFateRun run,string nodeReceipt,ILocalQuestCatalog catalog)
    {
        foreach(var (id,active) in c.Gameplay.Quests.Active)
        {
            if(catalog.Get(id) is not {Kind:LocalQuestKind.FateDungeon} quest||quest.Data[0]!=run.DungeonId
                ||!IsCurrentDungeonCandidate(c,quest,catalog)||active.Remaining[0]==0)continue;
            c=Set(c,id,active with {Remaining=[0],Receipts=[nodeReceipt]});
        }
        return c;
    }
    internal static Guid RequireFateFinal(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,ILocalQuestCatalog catalog)
    {
        if(!IsCurrentDungeonCandidate(c,q,catalog)||c.Gameplay.Quests.Active[q.Id] is not {Remaining:[0],Receipts.Count:1} active)
            throw new InvalidDataException("Activity quest requires its final boss and camp NPC");
        string key=active.Receipts.Single();
        if(key.Split(':') is not ["fate-node",var run,"4",_]||!Guid.TryParseExact(run,"N",out var runId)
            ||!assets.Receipts.TryGetValue(key,out var node))
            throw new InvalidDataException("Activity quest lost the final node receipt");
        using var result=JsonDocument.Parse(node.Result);
        if(!result.RootElement.GetProperty("Completed").EnumerateArray().Select(n=>n.GetInt32()).SequenceEqual([0,1,2,3,4]))
            throw new InvalidDataException("Activity quest requires all five phases in the same run");
        return runId;
    }
    public static LocalCharacter AdvanceDungeon(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDungeonEvent evidence,ILocalQuestCatalog catalog)
    {
        if(string.IsNullOrWhiteSpace(evidence.Key)||evidence.Key.Length>256 || evidence.Dungeon<=0 || evidence.Difficulty is <0 or >4 || !Enum.IsDefined(evidence.Kind))throw new InvalidDataException("Dungeon quest evidence has no stable identity");
        // 有序的「摧毁物件 → 清图」链可能在首子 C34 之前就清了末房。
        // 把同局已满足首子的后续清图事实随死亡提交，不代交子任务或父任务。
        if(evidence.Kind==LocalQuestDungeonEventKind.RoomCleared&&evidence.Key.StartsWith("dungeon-room-clear:",StringComparison.Ordinal))
        {
            var fields=evidence.Key.Split(':');
            if(fields.Length==6&&Guid.TryParseExact(fields[1],"N",out var runId)&&runId!=Guid.Empty)
            foreach(var (id,chapter) in c.Gameplay.Quests.Active)
            {
                if(catalog.Get(id) is not {Children:[var firstId,var nextId]} parent||!OrderedStory(parent)
                    ||!parent.DestinationDungeons.Contains(evidence.Dungeon)||c.Gameplay.Quests.Active.ContainsKey(nextId)
                    ||catalog.Get(firstId) is not {} first||!IsOrderedPassiveFirstChild(first,catalog)
                    ||catalog.Get(nextId) is not {Kind:LocalQuestKind.ClearMap,Data:[>0,..]} child||child.Data[0]!=evidence.MapId
                    ||!child.DestinationDungeons.IsEmpty&&!child.DestinationDungeons.Contains(evidence.Dungeon))continue;
                if(c.Gameplay.Quests.Active.TryGetValue(firstId,out var passive)&&passive.Remaining.All(n=>n==0)
                    &&passive.Receipts.Any(key=>key.StartsWith($"dungeon-passive-death:{runId:N}:",StringComparison.Ordinal)))
                    c=Set(c,id,chapter with {Receipts=chapter.Receipts.Add(evidence.Key)});
                else if(c.Gameplay.Quests.Active.Count<20&&c.Gameplay.Quests.Cleared.GetValueOrDefault(firstId)!=0)
                    c=AttachNextStoryChild(c,assets,parent,catalog,null,advanceTownRange:false);
            }
        }
        foreach(var pair in c.Gameplay.Quests.Active)
        {
            var q=catalog.Get(pair.Key)??throw new InvalidDataException("Active quest definition disappeared");var active=pair.Value;ValidateActive(q,active);
            if(active.Receipts.Contains(evidence.Key)||q.PetQuest!=null&&!LocalPetQuestRules.Eligible(c,q))continue;
            var next=active.Remaining.ToArray();bool changed=false;
            if(q.Kind is LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster && evidence.Kind==LocalQuestDungeonEventKind.MonsterKilled)
            {
                if(q.Grade==LocalOperationHope.MissionGrade)continue; // 专用房间及 ACT 波次随同一次死亡提交。
                if((q.Grade=="auto daily mission"||q.Id is >=12443 and <=12445)&&!q.DestinationDungeons.Contains(evidence.Dungeon))continue;
                for(int i=0;i<next.Length;i++)
                    if(next[i]>0&&LocalQuestHuntTarget.Read(q,i).Matches(evidence)){next[i]--;changed=true;}
            }
            // [clear map] names a room map, whereas hunt/clear-condition rows
            // name a dungeon. Only a server-confirmed cleared room owns it.
            else if(evidence.Kind==LocalQuestDungeonEventKind.RoomCleared
                &&LocalQuestRoute.MatchesClearMap(q,(uint)evidence.Dungeon,evidence.MapId)&&next[0]>0){next[0]=0;changed=true;}
            else if(q.Kind==LocalQuestKind.ClearCondition&&MatchesClear(q,(uint)evidence.Dungeon,evidence.Difficulty)&&next[0]>0
                &&(q.Subtype==11&&q.Data[2]>1?evidence.Kind==LocalQuestDungeonEventKind.RoomCleared:evidence.Kind==LocalQuestDungeonEventKind.DungeonCleared))
            {
                // 地图别名和同格舞台可分别命中 clear map，但房间数只能按这局的坐标记一次。
                if(evidence.Kind==LocalQuestDungeonEventKind.RoomCleared&&evidence.Key.StartsWith("dungeon-room-clear:",StringComparison.Ordinal))
                {
                    string room=evidence.Key[..(evidence.Key.LastIndexOf(':')+1)];
                    if(active.Receipts.Any(key=>key.StartsWith(room,StringComparison.Ordinal)))continue;
                }
                next[0]--;changed=true;
            }
            if(changed)c=Set(c,q.Id,active with {Remaining=next.ToImmutableArray(),Receipts=active.Receipts.Add(evidence.Key)});
        }
        return c;
    }
    public static ImmutableArray<LocalQuestItemRequirement> Rewards(LocalCharacter c,LocalQuestDefinition q,ushort selection=ushort.MaxValue)
    {
        byte packed=c.Gameplay.Progression.GrowType;int grow=packed&15;
        if(c.Job>15||packed>0x3f||grow>5)throw new InvalidDataException("Quest reward character branch is invalid");
        bool Matches(LocalQuestRewardRow r)=>r.Job==-1||r.Job==c.Job&&(r.Grow==-1||r.Grow==grow);
        var rewards=q.RewardRows.IsEmpty?q.Rewards:q.RewardRows.Where(Matches).Select(r=>r.Item).ToImmutableArray();
        if(q.SelectionRewardRows.IsEmpty)
        {
            if(selection!=ushort.MaxValue)throw new InvalidDataException("Quest has no selectable reward");
            return rewards;
        }
        if(q.Parent!=0||!q.Children.IsEmpty
            ||q.AdvancementChain!=0||q.AwakeningAward is not null||!q.CascadeClear.IsEmpty)
            throw new InvalidDataException("Selectable quest reward has no supported owner");
        if(selection==ushort.MaxValue)
        {
            if(q.SelectionRewardRows.Any(Matches))throw new InvalidDataException("Quest requires a reward selection");
            return rewards;
        }
        // Native C34 carries the original resource-row index. Do not compact
        // the list by job/grow before interpreting the index sent by the UI.
        if(selection>=q.SelectionRewardRows.Length||!Matches(q.SelectionRewardRows[selection]))
            throw new InvalidDataException("Selected quest reward does not match this character");
        return rewards.Add(q.SelectionRewardRows[selection].Item);
    }
    // 与 C34 的扣除范围一致。锁定堆叠只用于解释差额，不算入可交付数量。
    public static IEnumerable<(uint Template,ulong Missing,ulong Locked)> DailyShortages(LocalAssetsSnapshot assets,LocalQuestDefinition q)
    {
        if(q.Kind!=LocalQuestKind.Seeking||!LocalDailyQuestRules.Supported(q))yield break;
        var held=Held(assets);
        foreach(var requirement in Requirements(q.Materials))
        {
            ulong usable=held.GetValueOrDefault(requirement.Key);
            if(usable>=requirement.Value)continue;
            ulong locked=LocalItemRules.All(assets).Where(r=>r.Location==0&&r.Attributes.Locked&&r.Template.TemplateId==requirement.Key)
                .Aggregate(0UL,(total,row)=>total+row.Count);
            yield return(requirement.Key,requirement.Value-usable,locked);
        }
    }
    public static ImmutableArray<LocalAssetDebit> Materials(LocalAssetsSnapshot assets,LocalQuestDefinition q)
    {
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        foreach(var requirement in Requirements(q.Materials))
        {
            ulong left=requirement.Value;
            foreach(var row in LocalItemRules.All(assets).Where(r=>r.Location==0&&!r.Attributes.Locked&&r.Template.TemplateId==requirement.Key).OrderBy(r=>r.Slot))
            {uint take=(uint)Math.Min(left,row.Count);if(take>0)debits.Add(new(row.InstanceId,take,row));left-=take;if(left==0)break;}
            if(left!=0)throw new InvalidDataException("Quest materials are missing");
        }
        return debits.ToImmutable();
    }
    public static LocalCharacter MarkCompleted(LocalCharacter c,LocalQuestDefinition q)
    {
        byte grow=LocalQuestAdvancement.RewardGrowType(c,q);
        byte clearFlag=q.Kind==LocalQuestKind.Question?checked((byte)(LocalQuestQuestions.RequireAnswered(c,q)+1)):(byte)1;
        var cleared=q.PetQuest?.Output is null?c.Gameplay.Quests.Cleared.SetItem(q.Id,clearFlag):c.Gameplay.Quests.Cleared;
        var active=c.Gameplay.Quests.Active.Remove(q.Id);
        // 直接交付标记的父任务时，收起挂在其下的子步骤，不代领子任务奖励。
        if(c.Gameplay.Quests.Active.GetValueOrDefault(q.Id)?.GmReady==true&&q.Kind==LocalQuestKind.QuestClear)
            active=active.RemoveRange(q.Children);
        foreach(ushort linked in q.CascadeClear)
        {
            if(linked is 0 or >=30000||linked==q.Id)throw new InvalidDataException("Invalid cascade-clear quest identity");
            cleared=cleared.SetItem(linked,1);active=active.Remove(linked);
        }
        return c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {GrowType=grow},
            Quests=c.Gameplay.Quests with {Active=active,Cleared=cleared}}};
    }
    internal static LocalCharacter Set(LocalCharacter c,ushort id,LocalActiveQuest active)=>c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.SetItem(id,active)}}};
    private static ImmutableDictionary<uint,ulong> Held(LocalAssetsSnapshot assets)=>LocalItemRules.All(assets).Where(r=>r.Location==0&&!r.Attributes.Locked).GroupBy(r=>r.Template.TemplateId).ToImmutableDictionary(g=>g.Key,g=>g.Aggregate(0UL,(n,r)=>checked(n+r.Count)));
    private static ImmutableDictionary<uint,ulong> Requirements(ImmutableArray<LocalQuestItemRequirement> rows)=>rows.GroupBy(r=>r.Template).ToImmutableDictionary(g=>g.Key,g=>g.Aggregate(0UL,(n,r)=>checked(n+r.Count)));
    private static bool SupportedCinematic(LocalQuestDefinition q)=>q.Subtype==-1&&q.Data.Length==1
        &&q.TownCinematicTarget is {} target&&q.Data[0]>0&&target.Movie==q.Data[0]&&q.DestinationDungeons.IsEmpty;
    internal static void ValidateActive(LocalQuestDefinition q,LocalActiveQuest active)
    {
        int count=q.Kind==LocalQuestKind.DuelTraining?3:q.Kind is LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster?LocalQuestHuntTarget.Rows(q):1;
        if(q.UnsupportedReason is not null || active.ObjectiveHash!=q.Hash || active.Remaining.IsDefault || active.Remaining.Length!=count
            || active.Remaining.Any(n=>n>511) || active.Receipts is null)throw new InvalidDataException("Saved quest objective shape differs from its frozen PVF definition");
        if(q.Kind==LocalQuestKind.DuelTraining){LocalQuestDuelTraining.ValidateActive(q,active);return;}
        if(q.Kind==LocalQuestKind.DuelRank){LocalDuelStory.ValidateActive(q,active);return;}
        if(q.Kind==LocalQuestKind.SoloDuel){LocalSoloLessons.ValidateActive(q,active);return;}
        if(q.Kind==LocalQuestKind.UseItemAndMeetNpc){LocalCommunicatorRules.ValidateActive(q,active);return;}
        if(q.Kind==LocalQuestKind.Question){LocalQuestQuestions.ValidateActive(q,active);return;}
        if(q is {Grade:"wedding",Kind:LocalQuestKind.ClearCondition}&&
            (active.Remaining[0]+active.Receipts.Count!=q.Data[2]||active.Receipts.Any(key=>
                !key.StartsWith("dungeon-clear:",StringComparison.Ordinal)||!Guid.TryParseExact(key[14..],"N",out var run)||run==Guid.Empty)))
            throw new InvalidDataException("Wedding trial progress requires distinct settled dungeon runs");
        if(q.Kind==LocalQuestKind.EpicProduction&&(active.Remaining[0]>1
            ||(active.Remaining[0]==0)!=active.Receipts.Contains("epic-production:processed")))
            throw new InvalidDataException("Epic production objective has no processing record");
        if(q.Kind==LocalQuestKind.StormLaneNavigation&&(active.Remaining[0]>1
            ||(active.Remaining[0]==0)!=active.Receipts.Contains("storm-lane:navigation")))
            throw new InvalidDataException("Storm Lane navigation progress lacks its ship callback");
        if(q.Kind==LocalQuestKind.Cinematic&&q.DungeonCinematicTarget is not null)
        {LocalQuestCinematic.ValidateActive(q,active);return;}
        if(q.Kind==LocalQuestKind.Cinematic&&(!SupportedCinematic(q)
            ||active.Remaining[0]>1||(active.Remaining[0]==0)!=active.Receipts.Contains($"cinematic:{q.Data[0]}")))
            throw new InvalidDataException("Saved cinematic progress has no matching movie callback fact");
    }
}

public sealed class LocalQuestsExecutor(ILocalAssetsStore store,ILocalQuestCatalog quests,ILocalProgressionCatalog progression,
    Func<uint,LocalItemTemplate?> items,ICommandExecutor inner,ILocalTownRoutes? towns=null,ILocalSkillCatalog? skills=null,bool delegatedCombat=false,Func<DateTimeOffset>? clock=null,
    Func<LocalItemTemplate,bool>? catalystWeapon=null,Func<uint,LocalGiftSpecialProduct?>? specials=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalEpicProductionCommand production)
            return await LocalEpicProduction.ExecuteAsync(production,context,store,quests,items,catalystWeapon,clock?.Invoke()??DateTimeOffset.UtcNow,token);
        if(command is LocalPastQuestsCommand past)return await LocalPastQuestsExecutor.ExecuteAsync(past,context,store,quests,items,token);
        if(command is not (LocalQuestAcceptCommand or LocalQuestAbandonCommand or LocalQuestTriggerCommand or LocalQuestCompleteCommand))return await inner.ExecuteAsync(command,context,token);
        ushort id=command switch {LocalQuestAcceptCommand c=>c.Id,LocalQuestAbandonCommand c=>c.Id,LocalQuestTriggerCommand c=>c.Id,LocalQuestCompleteCommand c=>c.Id,_=>0};
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var old=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGameplayStatus status,string? reason=null,ushort error=7)=>new("LocalQuests",new LocalGameplayOutcome(status,account,old,QuestId:id,Reason:reason,Error:error));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGameplayStatus.LeaseLost);
        var run=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
        if(run is {Phase:not LocalDungeonPhase.Idle}&&!run.Current(account))
            return Result(LocalGameplayStatus.Rejected,"Quest interaction belongs to an expired dungeon owner");
        bool inDungeon=run is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready};
        bool gmTownHandIn=!inDungeon&&command is LocalQuestTriggerCommand or LocalQuestCompleteCommand
            &&account.Selected?.Gameplay.Quests.Active.GetValueOrDefault(id)?.GmReady==true;
        var channel=context.Snapshot.Get<LocalChannelState>();var definition=quests.Get(id);
        if(definition?.Kind==LocalQuestKind.SoloDuel&&command is LocalQuestAcceptCommand or LocalQuestCompleteCommand
            &&(!delegatedCombat||inDungeon||gmTownHandIn||channel is {Kind:not LocalChannelKind.Town}
                ||account is not {Phase:LocalEntryPhase.TownReady,Selected:{} student}||!LocalSoloLessons.AtAisha(student)))
            return Result(LocalGameplayStatus.Rejected,"Solo lessons require the town instructor");
        if(definition?.Grade=="wedding"&&command is LocalQuestAcceptCommand or LocalQuestCompleteCommand
            &&(inDungeon||account is not {Phase:LocalEntryPhase.TownReady,Selected:{} priestVisitor}
                ||!LocalWeddingTrial.AtPriest(priestVisitor)))
            return Result(LocalGameplayStatus.Rejected,"Wedding trials require the outdoor priest");
        var arcade=context.Snapshot.Get<LocalArcadeState>();
        bool duelRank=delegatedCombat&&definition?.Kind==LocalQuestKind.DuelRank
            &&account is {Phase:LocalEntryPhase.Selected,Selected:{Level:>=LocalDuelStory.MinimumLevel,Gameplay.Initialized:true}}
            &&channel is {Kind:LocalChannelKind.RankedDuel,Ready:true,Position:{Town:10,Area:0 or 4}}
            &&run is not {Phase:not LocalDungeonPhase.Idle}&&recovery?.Current(account)!=true
            &&(arcade is not {Closed:false}||arcade.BelongsTo(account)&&arcade.Finished);
        bool duelTraining=delegatedCombat&&LocalQuestDuelTraining.Supported(definition)
            &&(command is LocalQuestAcceptCommand
                ?LocalQuestDuelTraining.ReadyToAccept(account,channel,run,recovery)
                :LocalQuestDuelTraining.Ready(account,channel,run,recovery))
            &&(command is LocalQuestTriggerCommand||arcade is not {Closed:false}||arcade.BelongsTo(account)&&arcade.Finished);
        if(LocalQuestDuelTraining.IsKnown(id)&&!duelTraining&&!gmTownHandIn)
            return Result(LocalGameplayStatus.Rejected,"Training quest requires a ready acceptance scene or its ranked training scene");
        bool duelDialogue=LocalQuestDuelDialogue.Supported(definition)
            &&LocalQuestDuelDialogue.Ready(account,channel,run,recovery,context.Snapshot.Get<LocalArcadeState>());
        // Acceptance can precede travel to the target NPC. Confirmation and
        // claim must occur in its actual duel area, including receipt replays.
        if(!gmTownHandIn&&LocalQuestDuelDialogue.IsKnown(id)&&command is LocalQuestTriggerCommand or LocalQuestCompleteCommand
            &&(!duelDialogue||!LocalQuestDuelDialogue.AtNpc(definition!,channel!)))
            return Result(LocalGameplayStatus.Rejected,"Duel dialogue requires its NPC area in the ready ranked lobby");
        if(inDungeon)
        {
            if(command is not (LocalQuestAcceptCommand or LocalQuestTriggerCommand or LocalQuestCompleteCommand)
                ||run!.Phase!=LocalDungeonPhase.Ready||run.RunId==Guid.Empty||run.Definition is null
                ||run.Room is not {} room||!run.InitializedRooms.Contains((room.X,room.Y))||run.Death is not null
                ||account.Selected is not {Gameplay.Initialized:true} selected||selected.Gameplay.Progression.Hp==0
                ||recovery?.Current(account)==true)
                return Result(LocalGameplayStatus.Rejected,"Dungeon quest completion requires a living player in a current loaded room");
        }
        else if(!LocalAssetsRules.CanMove(account,run,recovery)&&!duelTraining&&!duelRank&&!(duelDialogue&&command is not LocalQuestAbandonCommand))
            return Result(LocalGameplayStatus.Rejected,"Quest interactions require a ready town or a supported duel dialogue");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            var q=quests.Get(id)??throw new InvalidDataException("Unknown quest");if(q.UnsupportedReason is {} issue)throw new InvalidDataException(issue);
            if(q.RoadMeeting!=0&&command is LocalQuestTriggerCommand or LocalQuestCompleteCommand&&
                (inDungeon||!LocalRoad.Meeting(account.Selected!,q)))throw new InvalidDataException("Meet Allen at the event NPC before claiming");
            // A top-level mainline may target the next maze or a town. Accepting
            // it does not confirm that objective in the current dungeon.
            bool mainlineAcceptance=command is LocalQuestAcceptCommand&&q.Parent==0&&q.Grade=="epic";
            bool nextTowerFloor=inDungeon&&command is LocalQuestAcceptCommand&&LocalQuestsRules.IsSoldorosFollowup(account.Selected!,q,run!);
            bool trialEvent=q.Kind==LocalQuestKind.SirocoTrial&&command is LocalQuestTriggerCommand;
            if(inDungeon&&!mainlineAcceptance&&!nextTowerFloor&&!trialEvent)LocalQuestsRules.RequireDungeonObjective(q,run!,quests);
            bool standaloneAcceptance=inDungeon&&command is LocalQuestAcceptCommand
                &&LocalQuestsRules.IsStandaloneDungeonOffer(q,run!.Definition!);
            var originalSelected=account.Selected!;
            var refreshed=LocalDailyQuestRules.Refresh(originalSelected.Gameplay,quests,(clock??(()=>DateTimeOffset.UtcNow))(),LocalDailyQuestRules.Supported(q));
            var selected=ReferenceEquals(refreshed,originalSelected.Gameplay)?originalSelected:originalSelected with {Gameplay=refreshed};
            var character=selected;var next=before;uint experience=0;LocalGameplayStatus status;
            bool storyBook=quests.StoryBookIds.Contains(id);
            var chapter=storyBook?LocalStoryBooks.Find(account,selected,id):null;
            if(chapter is {Completed:true}&&selected.Gameplay.Quests.Cleared.GetValueOrDefault(id)==0
                &&command is not LocalQuestAbandonCommand)
                throw new InvalidDataException("Story chapter was completed by another character");
            var replay=LocalQuestAcceptReplay.For(account,context.Snapshot.Get<LocalQuestAcceptReplay>());
            if(gmTownHandIn&&command is LocalQuestTriggerCommand {Increment:0})
            {
                // 部分任务在交付前还会发 C33 确认；只回显已标记的状态。
                status=LocalGameplayStatus.Progressed;
            }
            else if(command is LocalQuestAcceptCommand)
            {
                bool childAcceptance=inDungeon&&!mainlineAcceptance&&!standaloneAcceptance;
                if(childAcceptance&&(q.DungeonCinematicTarget is null||q.Parent!=0)&&!(q.Kind==LocalQuestKind.QuestClear&&selected.Gameplay.Quests.Active.ContainsKey(id)))
                    LocalQuestsRules.RequireDungeonChildAcceptance(selected,before,q,quests,run!,account);
                var offer=selected;
                if(storyBook&&!selected.Gameplay.Quests.Active.ContainsKey(id))
                {
                    if(chapter is not {Completed:false,ActiveElsewhere:false} available)
                        throw new InvalidDataException("Story chapter is unavailable or already in progress");
                    offer=LocalStoryBooks.ForOffers(selected,[available]);
                }
                character=LocalQuestsRules.Accept(offer,before,q,quests,towns,advanceTownRange:!inDungeon);
                if(!ReferenceEquals(offer,selected))
                    character=character with {Gameplay=character.Gameplay with {StoryVolumes=selected.Gameplay.StoryVolumes}};
                if(!ReferenceEquals(character,selected))next=LocalQuestAcceptanceItems.Plan(account,before,character,q,items);
                // A late explicit accept may now find the child already attached by the previous claim.
                if(childAcceptance&&q.Kind==LocalQuestKind.ClearMap&&(!ReferenceEquals(character,selected)
                    ||q.Grade=="sub"&&character.Gameplay.Quests.Active[id].Remaining[0]!=0))
                    character=LocalQuestsRules.ApplyClearedRoomToNewChild(account,character,before,q,quests,run!);
                if(q.Kind==LocalQuestKind.QuestClear)
                    character=LocalQuestsRules.AttachNextStoryChild(character,next,q,quests,towns,advanceTownRange:!inDungeon);
                next=LocalQuestAcceptanceItems.StoryMaterials(account,next,character,q,quests,items);
                status=LocalGameplayStatus.Accepted;
            }
            else if(command is LocalQuestAbandonCommand){character=LocalQuestsRules.Abandon(selected,id,quests);status=LocalGameplayStatus.Abandoned;}
            else if(command is LocalQuestTriggerCommand trigger)
            {
                if(!inDungeon)next=LocalQuestAcceptanceItems.StoryMaterials(account,before,selected,q,quests,items);
                character=trialEvent?LocalSirocoTrials.Report(selected,q,trigger,quests,run,context.Snapshot.Get<LocalRaidState>())
                    :q.Kind==LocalQuestKind.DuelTraining
                    ?LocalQuestDuelTraining.Trigger(account,before,q,trigger,arcade,delegatedCombat)
                    :LocalQuestsRules.Trigger(selected,next,q,trigger.Trigger,trigger.Increment,quests,inDungeon?run:null,account,trigger.HasExplicitTrigger,towns);
                if(q.DungeonCinematicTarget is not null&&!ReferenceEquals(character,selected))
                    next=LocalQuestCinematic.Record(account,before,character,q,run!);
                status=LocalGameplayStatus.Progressed;
            }
            else
            {
                var complete=(LocalQuestCompleteCommand)command;
                void RequireEvidence(bool claimed)
                {
                    if(q.DungeonCinematicTarget is not null)
                        LocalQuestCinematic.RequireCompleted(selected,before,q,inDungeon?run:null,account,claimed);
                    if(q.Kind==LocalQuestKind.UseItemAndMeetNpc)
                        LocalCommunicatorRules.RequireUsed(selected,before,q,claimed);
                }
                if(complete.Multiplier!=1||complete.Tail!=ushort.MaxValue
                    ||complete.Selection!=ushort.MaxValue&&q.SelectionRewardRows.IsEmpty)
                    throw new InvalidDataException("Selection or multiplied quest rewards are unsupported");
                string key=LocalDailyQuestRules.CompletionKey(selected.Gameplay,q);string input=JsonSerializer.Serialize(complete);
                if(before.Receipts.TryGetValue(key,out var prior))
                {
                    if(prior.Key!=key||prior.Revision<=0||prior.Revision>before.Revision||prior.Input!=input
                        ||(q.PetQuest?.Output is null?selected.Gameplay.Quests.Cleared.GetValueOrDefault(id)==0:
                            !LocalPetQuestRules.AlreadyEvolved(selected,q)))throw new InvalidDataException("Quest completion receipt does not match this request and durable state");
                    LocalQuestCompletionReceipt frozen;
                    try{frozen=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(prior.Result)??throw new InvalidDataException("Quest receipt result is missing");}
                    catch(JsonException ex){throw new InvalidDataException("Quest receipt result is invalid",ex);}
                    if(frozen.QuestId!=id||frozen.ObjectiveHash!=q.Hash||frozen.Rewards.IsDefault
                        ||frozen.DailyDay!=(LocalDailyQuestRules.Supported(q)?selected.Gameplay.Quests.DailyDay:0)
                        ||inDungeon&&frozen.DungeonRunId!=Guid.Empty&&frozen.DungeonRunId!=run!.RunId)
                        throw new InvalidDataException("Quest receipt result differs from its frozen objective or dungeon run");
                    if(!frozen.GmReady)RequireEvidence(true);
                    LocalQuestQuestions.ValidateCompletion(selected,q,frozen);
                    if(frozen.TerminalQuestId!=0)
                    {
                        if(q.Kind!=LocalQuestKind.QuestClear||q.Subtype!=2||q.Children.IsEmpty||q.Children[^1]!=frozen.TerminalQuestId
                            ||quests.Get(frozen.TerminalQuestId) is not {} terminalDefinition||terminalDefinition.Parent!=q.Id
                            ||!before.Receipts.TryGetValue("quest:"+frozen.TerminalQuestId,out var terminalReceipt)
                            ||terminalReceipt.Revision!=prior.Revision)
                            throw new InvalidDataException("Joint parent completion has no matching terminal receipt");
                        var terminalResult=LocalQuestsRules.ChildCompletion(selected,before,terminalDefinition);
                        if(terminalResult is null||terminalResult.ParentQuestId!=id||terminalResult.DungeonRunId!=frozen.DungeonRunId)
                            throw new InvalidDataException("Joint parent completion differs from its terminal claim");
                    }
                    return new("LocalQuests",new LocalGameplayOutcome(LocalGameplayStatus.Completed,account,before,QuestId:id,ExperienceAward:frozen.ExperienceAward,Apply:true)
                        {QuestReplay=replay.Forget(id)});
                }
                LocalQuestDefinition? terminal=null;Guid completionRun=inDungeon?run!.RunId:Guid.Empty;
                if(q.PetQuest!=null&&(gmTownHandIn||inDungeon||!LocalQuestsRules.IsCurrentDungeonCandidate(selected,q,quests)))
                    throw new InvalidDataException("Pet quest requires the same equipped pet and a regular town hand-in");
                if(!gmTownHandIn)RequireEvidence(selected.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0);
                if(gmTownHandIn)
                {
                    LocalGmQuestRules.RequireBranch(selected,q);
                    LocalQuestsRules.ValidateActive(q,selected.Gameplay.Quests.Active[id]);
                }
                else if(inDungeon&&q.Kind==LocalQuestKind.QuestClear)terminal=LocalQuestsRules.RequireCompletedDungeonTerminal(selected,before,q,quests,run!,account);
                else if(inDungeon)LocalQuestsRules.RequireCompletedDungeonObjective(selected,before,q,quests,run,account);
                else if(q.Kind==LocalQuestKind.FateDungeon)completionRun=LocalQuestsRules.RequireFateFinal(selected,before,q,quests);
                else if(q.Kind==LocalQuestKind.UseItemAndMeetNpc)LocalCommunicatorRules.RequireCompleted(selected,before,q,towns);
                else if(q.Kind==LocalQuestKind.Question)
                {
                    if(LocalQuestsRules.AcceptanceIssue(selected,q,quests) is {} questionIssue)throw new InvalidDataException(questionIssue);
                    LocalQuestQuestions.RequireScene(selected,q,towns);
                    LocalQuestQuestions.RequireAnswered(selected,q);
                }
                else if(LocalQuestTownHandInParent.Supported(q,quests))
                {
                    next=LocalQuestAcceptanceItems.StoryMaterials(account,before,selected,q,quests,items);
                    terminal=LocalQuestTownHandInParent.RequireCompleted(selected,next,q,quests);
                }
                else if(LocalQuestsRules.IsOrderedDungeonParent(q,quests))
                    (terminal,completionRun)=LocalQuestsRules.RequireCompletedTownTerminal(selected,before,q,quests,account);
                else if(q.Parent!=0&&quests.Get(q.Parent) is {} mixedParent&&LocalQuestMixedDungeonParents.Supported(mixedParent,quests)
                    &&mixedParent.Children[^1]==q.Id)
                    (_,completionRun)=LocalQuestsRules.RequireCompletedTownTerminal(selected,before,mixedParent,quests,account);
                else if(LocalQuestsRules.IsOrderedPassiveFirstChild(q,quests)||LocalQuestsRules.IsStandalonePassiveObjective(q))
                {
                    if(LocalQuestsRules.Remaining(selected,before,q,quests)!=0)throw new InvalidDataException("Quest objective is not complete");
                    completionRun=LocalQuestsRules.RequireCompletedTownPassive(selected,before,q,quests,account);
                }
                else if(q.Id==3275)
                    completionRun=LocalQuestsRules.RequireCompletedNoire(selected,before,q,quests,account);
                else if(q.Id is 12301 or 6413 or 6422 or 3213)
                    completionRun=LocalQuestsRules.RequireCompletedScriptTerminal(selected,before,q,quests,account);
                else
                {
                    if(q.Kind is LocalQuestKind.DuelRank or LocalQuestKind.SoloDuel&&!LocalQuestsRules.IsCurrentDungeonCandidate(character,q,quests))
                        throw new InvalidDataException("Duel lesson no longer belongs to the eligible quest branch");
                    if(q.Kind==LocalQuestKind.DirectQuestClear&&LocalQuestsRules.AcceptanceIssue(character,q,quests) is {} branchIssue)
                        throw new InvalidDataException(branchIssue);
                    if(q.Id==LocalSirocoTrials.Parent&&(!character.Gameplay.Quests.Active.ContainsKey(q.Id)
                        ||LocalQuestsRules.AcceptanceIssue(character,q,quests) is not null))
                        throw new InvalidDataException("Siroco trial reward requires its active mission");
                    if(q.Parent==LocalSirocoTrials.Parent)
                        throw new InvalidDataException("Siroco trial steps finish with their raid events");
                    if(LocalQuestsRules.IsSideConversation(q)
                        &&(!character.Gameplay.Quests.Active.TryGetValue(id,out var conversation)||!conversation.NpcMet
                            ||LocalQuestsRules.AcceptanceIssue(character,q,quests) is not null))
                        throw new InvalidDataException("Side conversation has not been recorded for this quest");
                    if(q.Id==8775&&(!LocalAeternaEncounter.Open(selected)||selected.Area!=1
                        ||LocalQuestsRules.AcceptanceIssue(selected,q,quests) is not null))
                        throw new InvalidDataException("Aeterna descent must be handed in at the harbor");
                    if(q.Kind==LocalQuestKind.QuestClear)
                        character=LocalQuestsRules.AutoCompleteSatisfiedTownChildren(character,before,q,quests);
                    // Slot-expansion collection quests (649/650/2636) charge gold as part of
                    // the hand-in; the item rows are validated by Remaining below.
                    if(q.GoldRequirement>0&&before.Gold<q.GoldRequirement)
                        throw new InvalidDataException("Quest gold requirement is not met");
                    next=LocalQuestAcceptanceItems.StoryMaterials(account,before,character,q,quests,items);
                    uint pending=LocalQuestsRules.Remaining(character,next,q,quests);
                    if(q.Kind==LocalQuestKind.QuestClear)pending=(uint)q.Children.Count(child=>character.Gameplay.Quests.Cleared.GetValueOrDefault(child)==0);
                    if(pending!=0)throw new InvalidDataException("Quest objective is not complete");
                }
                var claims=new List<(LocalQuestDefinition Quest,ImmutableArray<LocalAssetGrant> Grants,uint Award)>();
                ImmutableArray<LocalQuestDefinition> objectives=terminal is null?[q]:[terminal,q];
                var rewardTime=clock?.Invoke()??DateTimeOffset.UtcNow;
                foreach(var claimed in objectives)
                {
                    if((claimed.AdvancementChain!=0||claimed.AwakeningAward is not null||LocalExpertJobRules.Route(claimed.Id) is not null)
                        &&LocalQuestsRules.AcceptanceIssue(character,claimed,quests) is {} advancementIssue)
                        throw new InvalidDataException(advancementIssue);
                    var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();var special=ImmutableArray.CreateBuilder<LocalSpecialAssetGrant>();
                    foreach(var reward in LocalQuestsRules.Rewards(character,claimed,claimed.Id==complete.Id?complete.Selection:ushort.MaxValue))
                    {
                        // 宠物、宠物装备和装扮不进普通背包，按礼盒同样的方式建完整实例。
                        if(items(reward.Template) is not {} template)
                        {
                            var product=specials?.Invoke(reward.Template)??throw new InvalidDataException(LocalQuestsRules.UnsupportedRewardReason);
                            for(uint n=0;n<reward.Count;n++)special.Add(LocalGiftSpecialRewards.Create(product,LocalGiftSpecialRewards.DefaultAbility(product),rewardTime));
                            continue;
                        }
                        byte[] hash=SHA256.HashData(Encoding.UTF8.GetBytes("quest:"+claimed.Id+":"+claimed.Hash+":"+reward.Template));
                        uint quality=template.Kind==LocalItemKind.Stackable?0:1+(BitConverter.ToUInt32(hash)%999_999_997);
                        grants.Add(LocalGiftBoxRules.Grant(template,reward.Count,rewardTime,quality) with {Detail=[]});
                    }
                    var beforeQuest=character.Gameplay;
                    if(claimed.PetQuest?.Output!=null)character=LocalPetQuestRules.Evolve(character,claimed);
                    ulong previous=character.Gameplay.Progression.Experience;byte level=character.Level;
                    character=LocalQuestsRules.MarkCompleted(character,claimed);
                    character=LocalExpertJobRules.Learn(character,claimed.Id);
                    if(claimed.TpAward!=0)character=character with {Gameplay=LocalSkillBuilds.ApplyProgression(character.Gameplay,
                        character.Gameplay.Progression with {Tp=checked((ushort)(character.Gameplay.Progression.Tp+claimed.TpAward))})};
                    var growth=LocalProgressionRules.AddExperience(character.Job,level,character.Stats,character.Gameplay.Progression,
                        LocalExperienceItemRules.QuestExperience(account.Premium,character,quests.ExperienceReward(claimed,level),rewardTime),progression);
                    character=character with {Level=growth.Level,Stats=growth.Stats,Gameplay=LocalSkillBuilds.ApplyProgression(character.Gameplay,growth.Progression)};
                    if(claimed.AwakeningAward is not null||!claimed.SkillEffects.IsEmpty||!claimed.CascadeClear.IsEmpty
                        ||character.Level!=level&&(character.Gameplay.Progression.GrowType&15)!=0&&skills is not null)
                    {
                        if(skills is null)throw new InvalidDataException("Advancement skill catalog is not prepared");
                        character=character with
                        {
                            Stats=progression.Growth(character.Job,character.Level,character.Gameplay.Progression.GrowType,character.Stats),
                            Gameplay=LocalSkillsRules.Advance(character.Job,character.Level,character.Gameplay,character.Gameplay.Progression.GrowType,skills)
                        };
                        character=character with {Gameplay=LocalSkillsRules.ApplyQuestEffects(character.Job,character.Level,
                            beforeQuest,character.Gameplay,claimed.SkillEffects,skills,
                            !LocalSkillBuilds.IsDuel(channel)&&LocalPremiumRules.Remaining(account.Premium,LocalPremiumRules.SkillMaster,DateTimeOffset.UtcNow)>0)};
                    }
                    if(special.Count!=0)character=character with {Gameplay=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,special.ToImmutable())};
                    claims.Add((claimed,grants.ToImmutable(),checked((uint)(character.Gameplay.Progression.Experience-previous))));
                }
                // A joint claim can grant two full UInt32 awards. Preserve both
                // durable additions; only the parent ACK's combined display is U32.
                experience=(uint)Math.Min(uint.MaxValue,character.Gameplay.Progression.Experience-selected.Gameplay.Progression.Experience);
                foreach(var claim in claims)
                {
                    // Use the final reward level and the preceding joint claim's balance.
                    // Overflow is discarded only for quest gold; other asset limits still reject atomically.
                    uint gold=LocalQuestsRules.GoldReward(character,next,claim.Quest.GoldAward);
                    string result=JsonSerializer.Serialize(new LocalQuestCompletionReceipt(claim.Quest.Id,claim.Quest.Hash,
                        claim.Quest.Id==id?experience:claim.Award,character.Level,character.Gameplay.Progression.Sp,character.Gameplay.Progression.GrowType,claim.Grants)
                        {GmReady=gmTownHandIn,QuestionAnswer=claim.Quest.Kind==LocalQuestKind.Question?LocalQuestQuestions.RequireAnswered(selected,claim.Quest):null,
                            DungeonRunId=completionRun,ParentQuestId=claim.Quest.Id!=id?id:(ushort)0,
                            TerminalQuestId=claim.Quest.Id==id?terminal?.Id??0:(ushort)0,GoldAward=gold,DiscardedGoldAward=claim.Quest.GoldAward-gold,
                            DailyDay=LocalDailyQuestRules.Supported(claim.Quest)?character.Gameplay.Quests.DailyDay:0});
                    next=LocalAssetsRules.PlanChange(account,next,gmTownHandIn?[]:LocalQuestsRules.Materials(next,claim.Quest),claim.Grants,
                        new(Gold:(long)gold-(gmTownHandIn?0L:claim.Quest.GoldRequirement)),
                        new(LocalDailyQuestRules.CompletionKey(character.Gameplay,claim.Quest),claim.Quest.Id==id?input:JsonSerializer.Serialize(new LocalQuestCompleteCommand(claim.Quest.Id)),result),character);
                }
                if(q.Parent!=0&&quests.Get(q.Parent) is {} storyParent)
                {
                    character=LocalQuestsRules.AttachNextStoryChild(character,next,storyParent,quests,towns,advanceTownRange:!inDungeon,completedRun:completionRun);
                    next=LocalQuestAcceptanceItems.StoryMaterials(account,next,character,storyParent,quests,items);
                }
                status=LocalGameplayStatus.Completed;
                if(terminal is not null)replay=replay.Forget(terminal.Id);
            }
            uint remaining=status is LocalGameplayStatus.Completed or LocalGameplayStatus.Abandoned
                ||trialEvent&&character.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0?0:LocalQuestsRules.Remaining(character,next,q,quests,inDungeon);
            if(ReferenceEquals(character,originalSelected)&&ReferenceEquals(next,before))
            {
                // This client's already-active op31 replay consumes one ACK,
                // then no further replies. Full projections re-trigger its
                // accept callback and sound indefinitely. Validate first.
                LocalQuestReply reply;
                if(command is LocalQuestTriggerCommand confirmation)
                {
                    // Rules and the durable owner fence ran above on every
                    // callback. Equal confirmations require no task projection;
                    // replying again can itself re-trigger the native callback.
                    (replay,reply)=replay.Confirm(account,before,q,confirmation.Trigger,remaining,inDungeon?run:null);
                }
                else
                {
                    reply=status==LocalGameplayStatus.Accepted
                        ? replay.SuppressedIds.Contains(id)?LocalQuestReply.Suppressed:LocalQuestReply.AckOnly
                        : LocalQuestReply.FullProjection;
                    if(status==LocalGameplayStatus.Accepted)replay=replay with {SuppressedIds=replay.SuppressedIds.Add(id)};
                }
                return new("LocalQuests",new LocalGameplayOutcome(status,account,before,QuestId:id,Remaining:remaining,Apply:true)
                    {QuestReplay=replay,QuestReply=reply});
            }
            if(status is LocalGameplayStatus.Accepted or LocalGameplayStatus.Abandoned or LocalGameplayStatus.Completed)
                replay=replay.Forget(id);
            var write=command is LocalQuestCompleteCommand&&q.PetQuest?.Output!=null
                ?await store.PreparePetQuestAsync(account,before,new(q.Id,quests,character,next),token)
                :await store.PrepareGameplayChangeAsync(account,before,character,next,token);
            try{return new("LocalQuests",Prepared:new LocalGameplayPrepared(write,account,before,character,next,
                (a,b)=>new LocalGameplayOutcome(status,a,b,QuestId:id,Remaining:remaining,ExperienceAward:experience,Apply:true)
                {QuestWindowGains=status==LocalGameplayStatus.Completed?LocalQuestsRules.WindowGains(before,b):[],
                    ExperienceCommitted=experience>0,SpecialRewards=command is LocalQuestCompleteCommand&&character.Gameplay.SpecialAssets.Items!=selected.Gameplay.SpecialAssets.Items,QuestItemsChanged=(command is LocalQuestAcceptCommand or LocalQuestTriggerCommand)
                    &&next.Items!=before.Items,QuestReplay=command is LocalQuestTriggerCommand changed
                    ?replay.Confirm(a,b,q,changed.Trigger,remaining,inDungeon?run:null).Replay:replay,
                    // The native ACK advances a [clear] illustrated conversation in place. A list rebuild interrupts the letter.
                    QuestReply=command is LocalQuestTriggerCommand&&(q.Kind==LocalQuestKind.ReachRange
                        ||q.IllustratedMeeting&&remaining==0&&!inDungeon&&ReferenceEquals(next,before))
                        ?LocalQuestReply.AckOnly:LocalQuestReply.FullProjection}));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalGameplayStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        // Native ACK34 error4 selects dstr791: insufficient inventory space for rewards.
        // Keep other validation failures distinct; error codes are opcode-specific.
        catch(InvalidDataException ex) when(command is LocalQuestCompleteCommand && ex.Message==LocalAssetMutations.DestinationFullReason)
        {return Result(LocalGameplayStatus.Rejected,ex.Message,4);}
        catch(InvalidDataException ex) when(command is LocalQuestCompleteCommand && ex.Message==LocalQuestsRules.UnsupportedRewardReason)
        {return Result(LocalGameplayStatus.Rejected,ex.Message,LocalQuestsRules.UnsupportedRewardError);}
        catch(InvalidDataException ex){return Result(LocalGameplayStatus.Rejected,ex.Message);}
        catch(OverflowException){return Result(LocalGameplayStatus.Rejected,"Quest value exceeds native limits");}
    }
}
