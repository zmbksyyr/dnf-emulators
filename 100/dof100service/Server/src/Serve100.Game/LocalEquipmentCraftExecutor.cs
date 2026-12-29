using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalBlackCrowOpenVoucher(ushort Slot,uint Template):SessionCommand;
public sealed record LocalBlackCrowVoucherWindow(LocalItemAsset? Voucher,long Epoch=0,ushort Hero=0,long Revision=0,
    long AccountRevision=0,long Selection=0,ushort Town=0,ushort Area=0):IModuleOutcome,IModuleState
{
    public string Status=>Voucher==null?"Rejected":"Opened";
    public ImmutableArray<IModuleState> StateChanges=>[this];
}

public sealed record LocalEquipmentCraftReplay(string Request,long Revision,long AccountRevision,string Scene,
    LocalEquipmentCraftOutcome Outcome) : IModuleState;
public sealed record LocalEquipmentCraftOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalEquipmentCraftResult? Result=null,string? Reason=null,bool Apply=false,bool LeaseLost=false,
    LocalEquipmentCraftReplay? Replay=null) : IModuleOutcome
{
    // Exact immutable transaction input for post-commit deltas and their immediate replay.
    public LocalAssetsSnapshot? BeforeAssets {get;init;}
    public bool Replayed {get;init;}
    public LocalEquipmentBookLevel? BookLevelError {get;init;}
    public string Status=>LeaseLost?"LeaseLost":Result is null?"Rejected":"Crafted";
    public ImmutableArray<IModuleState> StateChanges=>!Apply || Assets is null?[]:Replay is null?[Account,Assets]:[Account,Assets,Replay];
}
public sealed class LocalEquipmentCraftExecutor(ILocalAssetsStore store,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,
    ICommandExecutor inner,Func<int>? draw=null,Func<ushort,CancellationToken,ValueTask<LocalGuildCraftBuffs>>? buffs=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalBlackCrowOpenVoucher open)return await OpenVoucher(open,context,token);
        if(command is not LocalEquipmentCraftCommand craft)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var published=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(string reason,bool lease=false,LocalEquipmentBookLevel? level=null)
            =>new("LocalEquipmentCraft",new LocalEquipmentCraftOutcome(account,published,Reason:reason,LeaseLost:lease){BookLevelError=level});
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject("Equipment craft owner is retired",true);
        try
        {
            LocalEquipmentCraftRules.RequireTown(account);
            bool prey=LocalEquipmentCraftRules.IsPreyCraft(craft.Method);
            if(prey)
            {
                if(context.Snapshot.Get<LocalRaidState>() is {Key:not 0})return Reject("The raid has started");
                craft=craft with {ForgeLobby=context.Snapshot.Get<LocalChannelState>() switch
                {
                    null or {Kind:LocalChannelKind.Town,WulingChannel:false}=>null,
                    {Ready:true,Kind:LocalChannelKind.Fiendwar,Position:{Town:57,Area:1} fiend}=>fiend,
                    {Ready:true,Kind:LocalChannelKind.Prey,Position:{Town:59,Area:1} forge}=>forge,
                    _=>throw new InvalidDataException("Equipment forge is not available on this channel")
                }};
            }
            bool blackCrowTool=craft.Method is LocalEquipmentCraftMethod.BlackCrowSelect or LocalEquipmentCraftMethod.BlackCrowTransfer;
            if(blackCrowTool&&(context.Snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town}
                ||context.Snapshot.Get<LocalRaidState>() is {Key:not 0}))
                return Reject("Black Crow selection requires a regular town");
            if(craft.Method is LocalEquipmentCraftMethod.Fuse or LocalEquipmentCraftMethod.Separate or LocalEquipmentCraftMethod.Residue)
            {
                var lobby=context.Snapshot.Get<LocalChannelState>();
                if(context.Snapshot.Get<LocalRaidState>() is {Key:not 0})return Reject("Fusion is unavailable during raids");
                var altar=lobby switch
                {
                    null or {Kind:LocalChannelKind.Town}=>LocalChannelKind.Town,
                    {Ready:true,Kind:LocalChannelKind.Siroco,Position:{Town:83,Area:1 or 2}}=>LocalChannelKind.Siroco,
                    {Ready:true,Kind:LocalChannelKind.Ozma,Position:{Town:98,Area:2}}=>LocalChannelKind.Ozma,
                    _=>throw new InvalidDataException("Fusion altar is unavailable")
                };
                craft=craft with {FusionChannel=altar};
            }
            var run=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
            if(run is not null && run.Current(account) && run.Phase!=LocalDungeonPhase.Idle || recovery is not null && recovery.Current(account))
                return Reject("Equipment crafting is unavailable during dungeon selection or town recovery");
            bool nativeTransfer=craft.Method is LocalEquipmentCraftMethod.Carve or LocalEquipmentCraftMethod.Convert or LocalEquipmentCraftMethod.ChronicleBreath
                ||craft.Method==LocalEquipmentCraftMethod.Inherit&&craft.InheritDeviceId==uint.MaxValue;
            if(nativeTransfer&&(context.Snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town}
                ||context.Snapshot.Get<LocalRaidState>() is {Key:not 0}))
                return Reject("Equipment transfer requires a regular town");
            if(craft.Method is LocalEquipmentCraftMethod.Inherit or LocalEquipmentCraftMethod.TextureChange
                && context.Snapshot.Get<LocalChannelState>() is {} channel
                && LocalRaid.IsLobby(channel.Kind))
                return Reject("Equipment conversion is unavailable in raid channels");
            string scene=$"{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}";
            // 重发同一 C80 时，房间可用余额已改变，仍应命中原始请求的回执。
            string request=JsonSerializer.Serialize(craft with {RoomFunds=default,RoomInstance=default});
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            if(craft.Method==LocalEquipmentCraftMethod.BlackCrowSelect&&craft.TemplateId!=0)
            {
                var window=context.Snapshot.Get<LocalBlackCrowVoucherWindow>();
                var actor=account.Selected!;
                if(window?.Voucher is not {} voucher||window.Epoch!=account.Epoch||window.Hero!=actor.Id
                    ||window.Revision!=before.Revision||window.AccountRevision!=before.AccountRevision
                    ||window.Selection!=(context.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??0)
                    ||window.Town!=actor.Town||window.Area!=actor.Area||voucher.Slot!=craft.MaterialSlot
                    ||!before.Items.Any(i=>LocalItemRules.Same(i,voucher)))return Reject("Black Crow voucher window expired");
            }
            if(context.Snapshot.Get<LocalEquipmentCraftReplay>() is {} replay && replay.Request==request && replay.Scene==scene
                && replay.Revision==before.Revision && replay.AccountRevision==before.AccountRevision)
                return new("LocalEquipmentCraft",replay.Outcome with {Account=account,Assets=before,Replay=replay,Replayed=true});
            // Mail and operator grants can add previously unseen templates after startup.
            // Resolve only actual inventory IDs, before planning and outside the SQLite writer.
            var rows=LocalItemRules.All(before);
            var target=rows.SingleOrDefault(row=>row.Location==craft.List && row.Slot==craft.Slot);
            if((craft.List is 0 or 3 || craft.Method==LocalEquipmentCraftMethod.MedalUpgrade)
                && target is not null && target.Template.Kind!=LocalItemKind.Stackable)
            {
                var material=rows.SingleOrDefault(row=>row.Location==0 && row.Slot==craft.MaterialSlot && row.Template.Kind==LocalItemKind.Stackable);
                try
                {
                    if(prey)
                    {
                        if(target.Template.TemplateId!=craft.TemplateId||catalog is not ILocalPreyCraftCatalog forge)
                            return Reject("Prey forge source changed");
                        forge.PreparePrey(craft,target);
                    }
                    else if(blackCrowTool)LocalEquipmentCraftRules.PrepareBlackCrowTools(before,craft,catalog);
                    else if(nativeTransfer)
                    {
                        if(catalog is not ILocalEquipmentTransferCatalog transfer || target.Template.TemplateId!=craft.TemplateId
                            || (craft.Method is LocalEquipmentCraftMethod.Convert or LocalEquipmentCraftMethod.ChronicleBreath
                                ? material is null || material.Template.TemplateId!=craft.BookItemId
                                : craft.Mode!=1 && !rows.Any(x=>x.Location==0 && x.Slot==craft.SourceSlot
                                    && x.Template.TemplateId==craft.InheritTargetId && x.Template.Kind!=LocalItemKind.Stackable)))
                            return Reject("Equipment transfer source or destination changed");
                        transfer.PrepareTransfer(craft);
                        if(craft.Method==LocalEquipmentCraftMethod.ChronicleBreath&&target.Raw119[39]==1)
                            transfer.PrepareTransfer(craft with {BookItemId=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(target.Raw119.AsSpan(40,4))});
                    }
                    else if(craft.Method==LocalEquipmentCraftMethod.Purify)
                    {
                        if(catalog is not ILocalPurifyCatalog purify || target.Template.TemplateId!=craft.TemplateId
                            || material is null || material.Template.TemplateId!=craft.BookItemId)
                            return Reject("Purification target or material differs from the requested slot");
                        purify.PreparePurify(target.Template.TemplateId,material.Template.TemplateId);
                    }
                    else if(craft.Method==LocalEquipmentCraftMethod.TextureChange)
                    {
                        if(craft.TextureDeviceId!=uint.MaxValue && !rows.Any(row=>row.Location==0
                            && row.Template.Kind==LocalItemKind.Stackable && row.Template.TemplateId==craft.TextureDeviceId))
                            return Reject("Texture conversion device is absent");
                        catalog.PrepareTexture(target.Template.TemplateId,craft.TextureType,craft.TextureDeviceId);
                    }
                    else if(craft.Method==LocalEquipmentCraftMethod.Inherit)
                    {
                        var receiver=rows.SingleOrDefault(row=>row.Location==0 && row.Slot==craft.SourceSlot);
                        if(receiver is null || receiver.Template.Kind==LocalItemKind.Stackable
                            || !rows.Any(row=>row.Location==0 && row.Template.Kind==LocalItemKind.Stackable
                                && row.Template.TemplateId==craft.InheritDeviceId))
                            return Reject("Inheritance target or device is absent");
                        catalog.PrepareUse(receiver.Template.TemplateId,craft.InheritDeviceId);
                        catalog.PrepareUse(target.Template.TemplateId,0);
                    }
                    else
                    {
                        catalog.PrepareUse(target.Template.TemplateId,material?.Template.TemplateId??0);
                        var ticket=material is null?null:catalog.FindEquipmentTicket(material.Template.TemplateId);
                        // C80 的 method 0 也能携带锻造炉或锻造券。回放键保留原请求，交易按实际材料结算。
                        if(craft.Method==LocalEquipmentCraftMethod.Reinforce
                            && ticket?.Kind is LocalEquipmentTicketKind.Forge or LocalEquipmentTicketKind.PortableForge)
                            craft=craft with {Method=LocalEquipmentCraftMethod.Forge};
                        if(craft.ProtectionSlot>=0 && rows.SingleOrDefault(row=>row.Location==0 && row.Slot==craft.ProtectionSlot
                            && row.Template.Kind==LocalItemKind.Stackable) is {} protection)
                            catalog.PrepareUse(target.Template.TemplateId,protection.Template.TemplateId);
                        else if(craft.ProtectionSlot==-1 && craft.Method is LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify
                            && ticket is not {Portable:false})
                            foreach(var candidate in LocalEquipmentCraftRules.ProtectionCandidates(before,craft,rows))
                                catalog.PrepareUse(target.Template.TemplateId,candidate.Template.TemplateId);
                    }
                }
                catch(IOException){return Reject("Crafting item resource could not be prepared");}
            }
            var guild=buffs is not null&&craft.Method is LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify or LocalEquipmentCraftMethod.Forge
                ?await buffs(account.Selected!.Id,token):default;
            var plan=LocalEquipmentCraftRules.Plan(account,before,craft,catalog,templates,draw?.Invoke()??RandomNumberGenerator.GetInt32(100000),RandomNumberGenerator.GetInt32(int.MaxValue),guild);
            var write=await store.PrepareEquipmentCraftAsync(account,before,plan.Assets,catalog,templates,token);
            try{return new("LocalEquipmentCraft",Prepared:new Prepared(write,account,before,plan,request,scene,catalog));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("Equipment craft owner is retired",true);}
        catch(LocalEntryPersistenceException ex){return Reject("Equipment craft transaction rolled back: "+ex.Phase);}
        catch(InvalidDataException ex){return Reject(ex.Message,level:ex.Data[nameof(LocalEquipmentBookLevel)] as LocalEquipmentBookLevel);}
        catch(OverflowException){return Reject("Equipment craft resource, quantity or wallet overflow");}
    }
    private async ValueTask<CommandEffect> OpenVoucher(LocalBlackCrowOpenVoucher open,CommandContext context,CancellationToken token)
    {
        var state=context.Snapshot;
        var account=state.Get<LocalAccountSnapshot>();
        var channel=state.Get<LocalChannelState>();
        CommandEffect Closed()=>new("BlackCrowVoucher",new LocalBlackCrowVoucherWindow(null));
        if(account==null||!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is not {} actor
            ||!LocalEquipmentCraftRules.BlackCrowVoucher(open.Template)||channel is {Kind:not LocalChannelKind.Town}
            ||state.Get<LocalRaidState>() is {Key:not 0}||state.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||state.Get<LocalTownRecovery>()?.Current(account)==true)return Closed();
        try
        {
            LocalEquipmentCraftRules.RequireTown(account);
            var current=await store.ReadAssetsAsync(account,token);
            var item=current.Items.SingleOrDefault(i=>i.Slot==open.Slot&&i.Template.TemplateId==open.Template
                &&LocalItemQuickSlots.OpenInventory(i,current));
            if(item==null||item.Attributes.Locked||item.Attributes.ExpiresAt<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())return Closed();
            return new("BlackCrowVoucher",new LocalBlackCrowVoucherWindow(item,account.Epoch,actor.Id,current.Revision,
                current.AccountRevision,channel?.SelectionGeneration??0,actor.Town,actor.Area));
        }
        catch(LocalEntryLeaseException){return Closed();}
        catch(InvalidDataException){return Closed();}
    }
    private sealed class Prepared : IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;private readonly CommandEffect _failure;private int _disposed;
        public CommandEffect Success {get;}
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalEquipmentCraftPlan plan,string request,string scene,ILocalEquipmentCraftCatalog catalog)
        {
            _write=write;
            var character=LocalTitleItemEvents.Crafted(account.Selected!,before,plan.Assets,catalog);
            var planned=LocalBattlePassGameplayProgress.Normalize(write,account,before,character,plan.Assets);
            LocalCommerceExecutor.ValidatePrepared(account,before,character,planned,write.ProposedAccount,write.ProposedAssets);
            var outcome=new LocalEquipmentCraftOutcome(write.ProposedAccount,write.ProposedAssets,plan.Result,Apply:true){BeforeAssets=before};
            var replay=new LocalEquipmentCraftReplay(request,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision,scene,outcome);
            Success=new("LocalEquipmentCraft",outcome with {Replay=replay});
            _failure=new("LocalEquipmentCraft",new LocalEquipmentCraftOutcome(account,before,Reason:"Equipment craft commit rolled back"));
        }
        public CommandEffect? Commit(){try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}
