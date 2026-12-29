using System.Collections.Immutable;

namespace Serve100.Game;

// The three native training slots are packed as 9-bit remaining counters.
// Combat/combo reports are admitted only under the explicitly enabled local
// client delegation policy and a room bound to this acceptance, never by ID alone.
public static class LocalQuestDuelTraining
{
    public const uint Manual=10158452;
    public static bool IsKnown(ushort id)=>id is 2672 or 2673 or 2674 or >=2676 and <=2679;
    public static bool HasSkills(ushort id)=>id is 2672 or 2674 or 2676 or 2678;
    public static bool Matches(ushort id,ImmutableArray<int> data)=>(id,data) switch
    {
        (2672 or 2676 or 2678,[1,1,1,0]) or (2674,[1,1,1,1]) or (2673 or 2677 or 2679,[1,0,0,2])=>true,
        _=>false
    };
    // 客户端 14236A8E0 要求 2670～2674（另一分支 2675～2678）全部完成，才启用风铃窗口的“开始游戏”。
    // 交上一环到接下一环之间 Active 为空，不能用自由 AI 的标志覆盖 N21 刚列出的后续任务。
    public static ImmutableDictionary<ushort,byte> LobbyFlags(LocalCharacter character,LocalChannelState? channel,
        ImmutableDictionary<ushort,byte> flags)
    {
        if(channel?.Kind!=LocalChannelKind.RankedDuel)return flags;
        var quests=character.Gameplay.Quests;
        bool InProgress(ushort first,ushort last)
        {
            for(ushort id=first;id<=last;id++)
                if(quests.Active.ContainsKey(id)||quests.Cleared.ContainsKey(id)&&!quests.Cleared.ContainsKey(last))return true;
            return false;
        }
        if(InProgress(2670,2674)||InProgress(2675,2678))return flags;
        var training=Enumerable.Range(2670,9).Select(id=>(ushort)id);
        return flags.AddRange(training.Where(id=>!flags.ContainsKey(id)).Select(id=>KeyValuePair.Create(id,(byte)1)));
    }
    public static bool Supported(LocalQuestDefinition? q)=>q is
        {Kind:LocalQuestKind.DuelTraining,Subtype:-1,UnsupportedReason:null,Data.Length:4}
        &&Matches(q.Id,q.Data);
    public static bool Ready(LocalAccountSnapshot account,LocalChannelState? channel,
        LocalDungeonState? dungeon,LocalTownRecovery? recovery)=>LobbyReady(account,channel,dungeon,recovery)
        &&channel!.Position!.Area==4;
    public static bool LobbyReady(LocalAccountSnapshot account,LocalChannelState? channel,
        LocalDungeonState? dungeon,LocalTownRecovery? recovery)=>
        account is {Phase:LocalEntryPhase.Selected,Selected:{Level:>=50,Gameplay.Initialized:true}}
        &&channel is {Kind:LocalChannelKind.RankedDuel,Ready:true,Position:{Town:10,Area:0 or 4}}
        &&dungeon is not {Phase:not LocalDungeonPhase.Idle}&&recovery?.Current(account)!=true;
    // Taking the quest from the handbook does not perform a training action.
    // Ordinary town acceptance still uses the same owner and resource checks.
    public static bool ReadyToAccept(LocalAccountSnapshot account,LocalChannelState? channel,
        LocalDungeonState? dungeon,LocalTownRecovery? recovery)=>LobbyReady(account,channel,dungeon,recovery)
        ||account is {Phase:LocalEntryPhase.TownReady,Selected:{Level:>=50,Gameplay.Initialized:true}}
            &&channel is {Kind:LocalChannelKind.Town}
            &&dungeon is not {Phase:not LocalDungeonPhase.Idle}&&recovery?.Current(account)!=true;
    public static string AcceptanceKey(LocalActiveQuest active)
    {
        var keys=active.Receipts.Where(s=>s.StartsWith("duel-accept:",StringComparison.Ordinal)).ToArray();
        if(keys.Length!=1||!Guid.TryParseExact(keys[0][12..],"N",out _))
            throw new InvalidDataException("Training objective has no unique acceptance identity");
        return keys[0];
    }
    private static string Fact(int stage)=>"duel-training:"+stage;
    public static void ValidateActive(LocalQuestDefinition q,LocalActiveQuest active)
    {
        if(!Supported(q)||active.ObjectiveHash!=q.Hash||active.Remaining.IsDefault||active.Remaining.Length!=3||active.Receipts is null)
            throw new InvalidDataException("Training objective differs from its frozen resource");
        _=AcceptanceKey(active);
        for(int stage=0;stage<3;stage++)
            if(active.Remaining[stage]>(uint)q.Data[stage]
                ||q.Data[stage]!=0&&(active.Remaining[stage]==0)!=active.Receipts.Contains(Fact(stage))
                ||q.Data[stage]==0&&active.Receipts.Contains(Fact(stage)))
                throw new InvalidDataException("Training progress has no matching completed stage fact");
    }
    public static LocalCharacter Advance(LocalCharacter character,LocalQuestDefinition q,int stage)
    {
        if(!character.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))throw new InvalidDataException("Training quest is not active");
        ValidateActive(q,active);
        if(stage is <0 or >2||q.Data[stage]==0||active.Remaining.Take(stage).Any(n=>n!=0))
            throw new InvalidDataException("Training stage is disabled or out of order");
        if(active.Remaining[stage]==0)return character;
        active=active with {Remaining=active.Remaining.SetItem(stage,0),Receipts=active.Receipts.Add(Fact(stage))};
        return character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with
            {Active=character.Gameplay.Quests.Active.SetItem(q.Id,active)}}};
    }
    public static LocalCharacter Trigger(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalQuestDefinition q,
        LocalQuestTriggerCommand command,LocalArcadeState? room,bool delegatedCombat)
    {
        var character=account.Selected??throw new InvalidDataException("Training requires a character");
        if(!character.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))throw new InvalidDataException("Training quest is not active");
        ValidateActive(q,active);
        if(!delegatedCombat||!command.HasExplicitTrigger||command.Increment!=0)
            throw new InvalidDataException("Training requires an admitted explicit local callback");
        int stage=command.Trigger switch {0x10=>0,0x20=>1,0x40=>2,_=>-1};
        if(stage<0||q.Data[stage]==0)throw new InvalidDataException("Unknown training callback stage");
        if(active.Remaining[stage]==0)return character;
        // Auto-allocation is committed with its own skill transaction. A bare
        // callback cannot claim that the requested training skills were applied.
        if(stage==0&&HasSkills(q.Id))throw new InvalidDataException("Training automatic skills are not committed");
        if(room?.QualifiesTraining(account,q.Id,q.Hash,(byte)stage,AcceptanceKey(active))!=true)
            throw new InvalidDataException("Training callback has no matching admitted room completion");
        if(q.Id==2674&&stage==2&&!LocalItemRules.All(assets).Any(i=>i.Location==0&&i.Template.TemplateId==Manual&&i.Count>0))
            throw new InvalidDataException("Training manual has not been received");
        return Advance(character,q,stage);
    }
}

// One pending ordinary-lobby automatic allocation. It grants no progress until
// the matching C29 batch commits, and never survives character revision changes.
public sealed record LocalDuelAutoAllocation(Guid Owner,long Epoch,ushort CharacterId,long Revision,
    ushort QuestId,string ObjectiveHash,string AcceptanceKey,byte Tree) : IModuleState
{
    public static LocalDuelAutoAllocation Empty {get;}=new(Guid.Empty,0,0,0,0,string.Empty,string.Empty,0);
    public static LocalDuelAutoAllocation Arm(LocalAccountSnapshot account,ILocalQuestCatalog quests,byte tree)
    {
        if(account.Selected is not {} character)return Empty;
        var active=character.Gameplay.Quests.Active.Where(row=>LocalQuestDuelTraining.IsKnown(row.Key)).ToArray();
        if(active.Length!=1||!LocalQuestDuelTraining.HasSkills(active[0].Key))return Empty;
        var q=quests.Get(active[0].Key);if(!LocalQuestDuelTraining.Supported(q))return Empty;
        try
        {
            LocalQuestDuelTraining.ValidateActive(q!,active[0].Value);
            if(active[0].Value.Remaining[0]==0)return Empty;
            return new(account.OwnerGuid,account.Epoch,character.Id,character.Revision,q!.Id,q.Hash,
                LocalQuestDuelTraining.AcceptanceKey(active[0].Value),tree);
        }
        catch(InvalidDataException){return Empty;}
    }
    public bool Matches(LocalAccountSnapshot account,ILocalQuestCatalog quests,byte tree)=>
        this!=Empty && this==Arm(account,quests,tree);
}
