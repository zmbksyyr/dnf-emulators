using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalBlackCrowRemodelCommand(ushort Sequence,ushort Slot,uint Item,byte Mode,byte List=3,int Level=-1,uint Output=0):SessionCommand;
internal sealed record LocalBlackCrowWindow(LocalBlackCrowRemodelCommand Request,long Selection,long Epoch,
    ushort Hero,long Revision,ushort Town,ushort Area,int Draw,LocalItemAsset? Target):IModuleState;
public sealed record LocalBlackCrowRemodelOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot? Before=null,
    LocalAssetsSnapshot? Assets=null,uint Option=0,string? Error=null):IModuleOutcome
{
    internal LocalBlackCrowWindow? Window {get;init;}
    public string Status=>Error==null?"Applied":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>Assets!=null&&Window!=null?[Account,Assets,Window]:[];
}

public sealed class LocalBlackCrowRemodelExecutor(ILocalAssetsStore store,ILocalEquipmentCraftCatalog catalog,
    ILocalItemTemplates templates,ICommandExecutor inner,Func<int>? random=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalBlackCrowRemodelCommand request)return await inner.ExecuteAsync(command,context,token);
        var state=context.Snapshot;
        var account=state.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string error)=>new("BlackCrowRemodel",new LocalBlackCrowRemodelOutcome(account,Error:error));
        var channel=state.Get<LocalChannelState>();
        if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is not {} hero
            ||channel is {Kind:not LocalChannelKind.Town}||state.Get<LocalTownRecovery>()?.Current(account)==true
            ||state.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||catalog is not ILocalBlackCrowRemodelCatalog options)return Reject("Scene");
        try
        {
            LocalEquipmentCraftRules.RequireTown(account);
            var before=await store.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(before,account);
            long selection=channel?.SelectionGeneration??0;
            var last=state.Get<LocalBlackCrowWindow>();
            bool same=last!=null&&last.Hero==hero.Id&&last.Epoch==account.Epoch&&last.Selection==selection;
            if(same&&last!.Request==request)return Reject("Repeated");
            bool upgrade=request.Mode==LocalEquipmentCraftRules.BlackCrowLightUpgrade;
            bool light=upgrade||request.Mode==2;
            int Draw()=>random?.Invoke()??RandomNumberGenerator.GetInt32(1_000_000);
            int draw=0;
            var target=LocalItemRules.All(before).SingleOrDefault(i=>i.Location==request.List&&i.Slot==request.Slot);
            if(target==null||target.Template.TemplateId!=request.Item)return Reject("Equipment mismatch");
            if(request.Mode==LocalEquipmentCraftRules.BlackCrowAccept)
            {
                // 同区移动也会推进存档版本。确认绑定原装备和原费用回执，写入仍用最新租约及资产。
                if(!same||last!.Target is not {} paidTarget||!LocalItemRules.Same(paidTarget,target)
                    ||last.Town!=hero.Town||last.Area!=hero.Area)
                    return Reject("No matching paid preview");
                draw=last.Draw;
            }
            else if(request.Mode==0||light)draw=Draw();
            if(upgrade)options.PrepareLight(request.Item,request.Output);
            else options.PrepareBlackCrow(light?[request.Item]:before.Worn.Select(i=>i.Template.TemplateId),request.Item);
            var craft=new LocalEquipmentCraftCommand(request.Sequence,LocalEquipmentCraftMethod.BlackCrowRemodel,request.List,
                request.Slot,request.Item,Mode:request.Mode,Selection:request.Level)
            {
                BlackCrowOutput=request.Output,BlackCrowSecondDraw=light?Draw():0,BlackCrowThirdDraw=light?Draw():0,
                BlackCrowPreviewRevision=request.Mode==LocalEquipmentCraftRules.BlackCrowAccept?last!.Revision:0
            };
            var plan=LocalEquipmentCraftRules.Plan(account,before,craft,catalog,templates,draw);
            var write=await store.PrepareEquipmentCraftAsync(account,before,plan.Assets,catalog,templates,token);
            try
            {
                var planned=LocalBattlePassGameplayProgress.Normalize(write,account,before,hero,plan.Assets);
                LocalCommerceExecutor.ValidatePrepared(account,before,hero,planned,write.ProposedAccount,write.ProposedAssets);
                var saved=write.ProposedAssets;
                var ready=new LocalBlackCrowRemodelOutcome(write.ProposedAccount,before,saved,plan.Result.BlackCrowOption)
                {
                    Window=new(request,selection,account.Epoch,hero.Id,saved.Revision,hero.Town,hero.Area,draw,
                        request.Mode==0?target:null)
                };
                return new("BlackCrowRemodel",Prepared:new Prepared(write,ready,Reject("Commit")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("Lease");}
        catch(LocalEntryPersistenceException){return Reject("Persistence");}
        catch(InvalidDataException ex){return Reject(ex.Message);}
        catch(IOException){return Reject("PVF");}
        catch(OverflowException){return Reject("Overflow");}
    }

    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalBlackCrowRemodelOutcome ready,
        CommandEffect rejected):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("BlackCrowRemodel",ready);
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){return rejected;}}
        public void Dispose()=>write.Dispose();
    }
}
