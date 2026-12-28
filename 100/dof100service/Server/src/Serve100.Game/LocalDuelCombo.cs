using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    // Native exercise list key = job * 6 + first growth. Each ordinary list has twelve positions.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableDictionary<byte,ushort>? DuelComboMasks {get;init;}
}

public sealed record LocalDuelComboCommand(byte Index):SessionCommand;
public sealed record LocalDuelComboOutcome(string Status,LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Account is not null&&Assets is not null?[Account,Assets]:[];
}
public sealed record LocalDuelComboRules(ImmutableHashSet<byte> Classes)
{
    public static byte Growth(LocalCharacter character)=>(byte)(character.Gameplay.Progression.GrowType&15);
    private static int Key(LocalCharacter character)=>6*character.Job+Growth(character);
    public static ushort Completed(LocalCharacter character)
        =>character.Job<=15&&Growth(character)<=5
            ?(ushort)((character.Gameplay.DuelComboMasks?.GetValueOrDefault((byte)Key(character))??0)&0xfff):(ushort)0;
    public LocalCharacter Register(LocalCharacter character,byte index)
    {
        if(index>=12||character.Job>15||Growth(character)>5||!Classes.Contains((byte)Key(character)))
            throw new InvalidDataException("Unknown practice combination for the selected job and growth");
        ushort old=Completed(character);
        if((old&(1<<index))!=0)return character;
        var masks=character.Gameplay.DuelComboMasks??ImmutableDictionary<byte,ushort>.Empty;
        return character with {Gameplay=character.Gameplay with
            {DuelComboMasks=masks.SetItem((byte)Key(character),(ushort)(old|(1<<index)))}};
    }
}

public sealed class LocalDuelComboExecutor(ILocalAssetsStore store,Lazy<LocalDuelComboRules> rules,ICommandExecutor inner,
    bool delegatedCombat):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalDuelComboCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var channel=context.Snapshot.Get<LocalChannelState>();
        var room=context.Snapshot.Get<LocalArcadeState>();
        static CommandEffect Result(string status)=>new("LocalDuelCombo",new LocalDuelComboOutcome(status));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result("Lease");
        if(!delegatedCombat||account.Phase!=LocalEntryPhase.Selected||account.Selected is not {} character
            ||character.Level<LocalDuelEntryRules.MinimumLevel
            ||channel is not {Kind:LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel,Ready:true,Position:{Town:10,Area:0}}
            ||room is not {Mode:LocalArcadeState.PracticeMode,Closed:false,TrainingQuestId:0,TrainingQualified:false}
            ||!room.BelongsTo(account)||context.Snapshot.Get<LocalDungeonState>()?.Phase is not (null or LocalDungeonPhase.Idle))
            return Result("Rejected");
        try
        {
            var next=rules.Value.Register(character,request.Index);
            var before=await store.ReadAssetsAsync(account,token);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(before,account);
            if(ReferenceEquals(next,character))return Result("Replay");
            var write=await store.PrepareGameplayChangeAsync(account,before,next,before,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,next,before);
                var effect=new CommandEffect("LocalDuelCombo",new LocalDuelComboOutcome("Saved",write.ProposedAccount,write.ProposedAssets));
                return new("LocalDuelCombo",Prepared:new LocalDungeonPreparedEffect(write,effect,Result("PersistenceFailure")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result("Lease");}
        catch(LocalEntryPersistenceException){return Result("PersistenceFailure");}
        catch(InvalidDataException){return Result("Rejected");}
    }
}
