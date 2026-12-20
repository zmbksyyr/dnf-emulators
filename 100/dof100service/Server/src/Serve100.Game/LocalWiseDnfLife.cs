using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

// "机智的畅玩探索" (event 2585). The client sends C1/1873 variants for the
// activity page: opening, daily-login claim, level-gift claim and the final
// follow-up. The page snapshot is S0/2035 (376 bytes); the daily reward is an
// account-common item (list45) delivered as an ordinary N13 replacement.
public enum LocalWiseDnfLifeAction { Standard,Open,DailyLogin,LevelGift,Finish }
public enum LocalWiseDnfLifeStatus { Unchanged,Changed,Replay,Invalid }
public sealed record LocalWiseDnfLifeCommand(byte[] Payload) : SessionCommand;
public sealed record LocalWiseDnfLifeOutcome(LocalWiseDnfLifeStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,byte Flags,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is {} assets?[Account,assets]:[];
}

public static class LocalWiseDnfLifeRules
{
    public const int RequestLength=32;
    public const uint DailyLoginTemplate=490023476,DailyLoginCount=5;
    public const byte OpenFlag=1,DailyFlag=2,LevelFlag=4,FinishFlag=8;
    public const string Prefix="wise-dnf-life:";
    public static string OpenKey=>Prefix+"open";
    public static string DailyKey=>Prefix+"daily";
    public static string LevelKey=>Prefix+"level";
    public static string FinishKey=>Prefix+"finish";
    public static LocalWiseDnfLifeAction Read(ReadOnlySpan<byte> payload)
    {
        if(payload.Length!=RequestLength)return LocalWiseDnfLifeAction.Standard;
        uint id=BinaryPrimitives.ReadUInt32LittleEndian(payload),arg=BinaryPrimitives.ReadUInt32LittleEndian(payload[12..]);
        return (id,arg) switch
        {
            (0x00000007u,0x0000032Au)=>LocalWiseDnfLifeAction.Open,
            (0x0FF81F80u,0x00000201u)=>LocalWiseDnfLifeAction.DailyLogin,
            (0x20D50000u,0x00000101u)=>LocalWiseDnfLifeAction.LevelGift,
            (0x0493D8A0u,0x00000301u)=>LocalWiseDnfLifeAction.Finish,
            _=>LocalWiseDnfLifeAction.Standard
        };
    }
    public static byte Flags(LocalAssetsSnapshot? assets)
    {
        if(assets is null)return 0;
        byte flags=0;
        if(assets.Receipts.ContainsKey(OpenKey))flags|=OpenFlag;
        if(assets.Receipts.ContainsKey(DailyKey))flags|=DailyFlag;
        if(assets.Receipts.ContainsKey(LevelKey))flags|=LevelFlag;
        if(assets.Receipts.ContainsKey(FinishKey))flags|=FinishFlag;
        return flags;
    }
}

public sealed class LocalWiseDnfLifeExecutor(ILocalAssetsStore store,ILocalItemTemplates templates,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalWiseDnfLifeCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        LocalAssetsSnapshot? assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        if(account.Selected is not {} character||!LocalEntryRules.Owns(account,context.SessionId))
            return new("LocalWiseDnfLife",new LocalWiseDnfLifeOutcome(LocalWiseDnfLifeStatus.Invalid,account,assets,
                LocalWiseDnfLifeRules.Flags(assets),Reason:"No current selected character"));
        if(assets is null||!assets.Current(account))assets=await store.ReadAssetsAsync(account,token);
        LocalAssetsRules.Validate(assets,account);
        byte flags=LocalWiseDnfLifeRules.Flags(assets);
        var action=LocalWiseDnfLifeRules.Read(request.Payload);
        if(action==LocalWiseDnfLifeAction.Standard)
            return new("LocalWiseDnfLife",new LocalWiseDnfLifeOutcome(LocalWiseDnfLifeStatus.Unchanged,account,assets,flags));
        (byte Flag,string Key,string Input)? step=action switch
        {
            LocalWiseDnfLifeAction.Open=>(LocalWiseDnfLifeRules.OpenFlag,LocalWiseDnfLifeRules.OpenKey,"open"),
            LocalWiseDnfLifeAction.DailyLogin=>(LocalWiseDnfLifeRules.DailyFlag,LocalWiseDnfLifeRules.DailyKey,"daily-login"),
            LocalWiseDnfLifeAction.LevelGift=>(LocalWiseDnfLifeRules.LevelFlag,LocalWiseDnfLifeRules.LevelKey,"level-gift"),
            LocalWiseDnfLifeAction.Finish=>(LocalWiseDnfLifeRules.FinishFlag,LocalWiseDnfLifeRules.FinishKey,"finish"),
            _=>null
        };
        if(step is not {} claim)
            return new("LocalWiseDnfLife",new LocalWiseDnfLifeOutcome(LocalWiseDnfLifeStatus.Unchanged,account,assets,flags));
        if((flags&claim.Flag)!=0)
            return new("LocalWiseDnfLife",new LocalWiseDnfLifeOutcome(LocalWiseDnfLifeStatus.Replay,account,assets,flags));
        try
        {
            ImmutableArray<LocalAssetGrant> grants=[];
            if(action==LocalWiseDnfLifeAction.DailyLogin)
            {
                if(templates.Get(LocalWiseDnfLifeRules.DailyLoginTemplate) is not
                    {TemplateId:LocalWiseDnfLifeRules.DailyLoginTemplate,Kind:LocalItemKind.Stackable,AccountCommonInventory:true} template)
                    return new("LocalWiseDnfLife",new LocalWiseDnfLifeOutcome(LocalWiseDnfLifeStatus.Invalid,account,assets,flags,
                        Reason:"Daily explore reward template is unavailable"));
                // 真实 PVF 奖励带期限，属性和 Raw119 必须使用同一份发放时间。
                grants=[LocalGiftBoxRules.Grant(template,LocalWiseDnfLifeRules.DailyLoginCount,DateTimeOffset.UtcNow)];
            }
            var receipt=new LocalRewardReceipt(claim.Key,$"event:2585:{claim.Input}",$"flags:{(byte)(flags|claim.Flag)}");
            var nextAssets=LocalAssetMutations.PlanChange(account,assets,[],grants,new(),receipt);
            var nextCharacter=character with {Revision=checked(character.Revision+1)};
            IPreparedLocalAssetsWrite write;
            try{write=await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,nextAssets,token);}
            catch(LocalEntryPersistenceException)
            {
                return new("LocalWiseDnfLife",new LocalWiseDnfLifeOutcome(LocalWiseDnfLifeStatus.Invalid,account,assets,flags,
                    Reason:"Reward write could not be prepared"));
            }
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,nextAssets);
                var outcome=new LocalWiseDnfLifeOutcome(LocalWiseDnfLifeStatus.Changed,write.ProposedAccount,write.ProposedAssets,
                    checked((byte)(flags|claim.Flag)),true);
                var rollback=new LocalWiseDnfLifeOutcome(LocalWiseDnfLifeStatus.Invalid,account,assets,flags,
                    Reason:"Commit rolled back");
                return new("LocalWiseDnfLife",Prepared:new Prepared(write,outcome,rollback));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException ex)
        {
            return new("LocalWiseDnfLife",new LocalWiseDnfLifeOutcome(LocalWiseDnfLifeStatus.Invalid,account,assets,flags,Reason:ex.Message));
        }
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalWiseDnfLifeOutcome success,
        LocalWiseDnfLifeOutcome rollback):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalWiseDnfLife",success);
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){return new("LocalWiseDnfLife",rollback);}
        }
        public void Dispose()=>write.Dispose();
    }
}
