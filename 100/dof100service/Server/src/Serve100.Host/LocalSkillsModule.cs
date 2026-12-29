using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalSkillsModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> entryRoutes,
        ILocalQuestCatalog? quests=null,Func<DateTimeOffset>? clock=null)
    {
        foreach(var route in entryRoutes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143}
                ?new(route.Key,new InitializationHandler(route.Value))
                :quests is not null&&route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:1715}
                ?new(route.Key,new DayHandler(route.Value,quests,clock)):route;
        BodyProbes.Register(28,new ParseBodyProbe(body=>LocalSkillsPackets.ReadSlot(body)));
        BodyProbes.Register(29,new ParseBodyProbe(body=>LocalSkillsPackets.ReadTraining(body)));
        BodyProbes.Register(483,new ParseBodyProbe(body=>LocalSkillsPackets.ReadReset(body)));
        BodyProbes.Register(260,new ParseBodyProbe(body=>LocalSkillStylePackets.ReadSwitch(body)));
        BodyProbes.Register(439,new ParseBodyProbe(body=>LocalSkillsPackets.ReadCommandLocks(body)));
        BodyProbes.Register(331,new ParseBodyProbe(body=>LocalSkillsPackets.ReadCommands(body)));
        BodyProbes.Register(332,new ParseBodyProbe(body=>{if(!body.IsEmpty)throw new ProtocolException("C332 expects no data");}));
        BodyProbes.Register(778,new ParseBodyProbe(body=>LocalSkillsPackets.ReadQuickSlotSort(body)));
        BodyProbes.Register(1904,new ParseBodyProbe(body=>LocalSkillsPackets.ReadSwitches(body)));
        BodyProbes.Register(500,new ParseBodyProbe(body=>LocalComboPackets.ReadUpload(body)));
        BodyProbes.Register(502,new ParseBodyProbe(body=>LocalComboPackets.ReadAuto(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,500),new ComboHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,502),new ComboHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,29),new SkillHandler(quests));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,28),new SkillHandler(quests));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,483),new SkillHandler(quests));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,260),new SkillHandler(quests));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,439),new CommandLocksHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,331),new CommandSaveHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,332),new CommandSaveHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,778),new QuickSlotSortHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1904),new SwitchesHandler());
    }

    // C1904 没有应答注册。保存失败时下次完整同步仍使用旧状态。
    private sealed class SwitchesHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ImmutableDictionary<ushort,bool> switches;
            try{switches=LocalSkillsPackets.ReadSwitches(packet.Body);}
            catch(ProtocolException){return new("LocalSkillSwitchesRejected","Malformed");}
            var effect=await context.Session.SubmitAsync(new LocalSkillSwitchSaveCommand(switches),token);
            if(effect.Outcome is not LocalGameplayOutcome outcome||outcome.Result==LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Skill switches lost their owner");
            return new("LocalSkillSwitches"+outcome.Result,outcome.Reason);
        }
    }

    // C778 可独立由技能窗口触发，也会随 C29 自动加点发出。快捷键变化已经由 C28/C439 提交。
    private sealed class QuickSlotSortHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool accepted;
            try
            {
                var (job,branch)=LocalSkillsPackets.ReadQuickSlotSort(packet.Body);
                var session=context.Session;
                accepted=session.Snapshot.Get<LocalAccountSnapshot>() is
                    {Phase:LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady,
                     Selected:{Gameplay.Initialized:true} current} account
                    &&LocalEntryRules.Owns(account,session.Id,session.Account)
                    &&job==current.Job&&branch==(current.Gameplay.Progression.GrowType&15);
            }
            catch(ProtocolException){accepted=false;}
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,778,packet.Sequence,
                accepted?[1,0,0,0,0]:LocalSkillsPackets.Rejected(19)),token);
            return new(accepted?"LocalSkillQuickSlotSortAccepted":"LocalSkillQuickSlotSortRejected");
        }
    }
    private sealed class ComboHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var snapshot=context.Session.Snapshot;
            var account=snapshot.Get<LocalAccountSnapshot>();
            if(packet.Opcode==502)
            {
                // ACK502 invokes the native auto-combine button. The subsequent C500 owns the result.
                var (index,mode)=LocalComboPackets.ReadAuto(packet.Body);
                bool accepted=account is {Phase:LocalEntryPhase.TownReady,Selected:{Job:9,Gameplay.Initialized:true} actor}
                    &&mode==0&&index==(LocalSkillBuilds.Display(actor,LocalSkillBuilds.IsDuel(snapshot.Get<LocalChannelState>())).Gameplay.SkillStyles?.Active??0);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,502,packet.Sequence,
                    accepted?[1]:LocalSkillsPackets.Rejected(19)),token);
                return new(accepted?"LocalComboAutoAccepted":"LocalComboAutoRejected");
            }
            var (page,kind)=LocalComboPackets.ReadUpload(packet.Body);
            // The rebuild path in 0x143F97380 itself uploads the client's .skl defaults.
            // A loading screen cannot edit the player's saved arrangement.
            if(account?.Phase==LocalEntryPhase.TownLoading)return new("LocalComboChainsInitializing");
            var groups=page.Groups.Select(g=>new LocalComboGroup(g.Root,g.Children.ToImmutableArray())).ToImmutableArray();
            var result=await context.Session.SubmitAsync(new LocalComboChainSaveCommand(page.Index,kind,groups),token);
            var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Missing combination save outcome");
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Skill account lease lost");
            await context.RecordResultAsync("LocalComboChains"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {page.Index,Mode=kind,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,outcome.Reason}));
            return new("LocalComboChains"+outcome.Result,outcome.Reason);
        }
    }
    private sealed class CommandLocksHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var configuration=LocalSkillsPackets.ReadCommandLocks(packet.Body).ToImmutableArray();
            var result=await context.Session.SubmitAsync(new LocalSkillCommandLockCommand(configuration),token);
            var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Skill command lock executor returned an unexpected result");
            await context.RecordResultAsync("LocalSkillCommandLocks"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Reason,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Skill account lease lost");
            return new("LocalSkillCommandLocks"+outcome.Result,outcome.Reason);
        }
    }
    // Reuse the authenticated heartbeat and the existing scene projection gate.
    // A normal ping never opens an extra asset transaction.
    private sealed class DayHandler(IFrameHandler entry,ILocalQuestCatalog quests,Func<DateTimeOffset>? clock):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await entry.HandleAsync(packet,context,token);
            var snapshot=context.Session.Snapshot;
            if(result.Outcome!="LocalPing"||snapshot.Get<LocalAccountSnapshot>() is not
                {Phase:LocalEntryPhase.TownReady,Selected:{Gameplay.Initialized:true} actor} owner
                ||!LocalGameplayInitialization.DayDue(actor.Gameplay,clock?.Invoke()??DateTimeOffset.UtcNow,owner.Premium))return result;
            long selection=snapshot.Get<LocalChannelState>()?.SelectionGeneration??0;
            var effect=await context.Session.SubmitAsync(new LocalGameplayDayCommand(owner.Epoch,actor.Id,selection),token);
            if(effect.Outcome is not LocalGameplayOutcome outcome||outcome.Result==LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Daily refresh lost its session owner");
            if(outcome.Result!=LocalGameplayStatus.Initialized||outcome.Assets is not {} assets)
            {
                if(outcome.Result!=LocalGameplayStatus.Unchanged)
                    await context.RecordResultAsync("LocalGameplayDay"+outcome.Result,outcome.Reason??"Refresh deferred");
                return result;
            }
            var current=context.Session.Snapshot;
            if(current.Get<LocalAccountSnapshot>() is not {} account||account.OwnerGuid!=owner.OwnerGuid||account.Epoch!=owner.Epoch
                ||account.Selected?.Id!=actor.Id||(current.Get<LocalChannelState>()?.SelectionGeneration??0)!=selection)return result;
            var character=outcome.Account.Selected!;
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,36,packet.Sequence,
                LocalEntryPackets.Fatigue(LocalEntryModule.View(character))),token);
            if(character.Gameplay.Quests.DailyDay!=actor.Gameplay.Quests.DailyDay)
            {
                bool inDungeon=current.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready};
                foreach(var projected in LocalQuestsModule.ProjectionPackets(character,assets,quests,inDungeon))
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projected.Opcode,packet.Sequence,
                        projected.Body,compressed:projected.Opcode==356),token);
            }
            await context.RecordResultAsync("LocalGameplayDayRefreshed",$"day={character.Gameplay.Progression.FatigueDay}");
            return result;
        }
    }
    private sealed class InitializationHandler(IFrameHandler entry) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(before is {Phase:LocalEntryPhase.Selected,Selected:{}})
            {
                // Validate the native sync body before creating the durable migration marker.
                if(packet.Opcode==143)_=LocalEntryPackets.ReadBootstrapRequest(packet.Body);else LocalEntryPackets.ReadEmptyRequest(packet.Body);
                var initialized=await context.Session.SubmitAsync(new LocalGameplayInitializeCommand(),token);
                if(initialized.Outcome is not LocalGameplayOutcome {Result:LocalGameplayStatus.Initialized or LocalGameplayStatus.Unchanged})
                    throw new ProtocolException("Selected character gameplay initialization failed");
            }
            // 3060 123607 @93/96/98/99/100 and 131043 @88/91/93/94/95:
            // the local skill pages precede the first full equipment binding.
            // Otherwise the native wearer can evaluate a skill requirement
            // before N19. Do not suppress C19 or relax weapon eligibility.
            bool projected=false;
            var channel=context.Session.Snapshot.Get<LocalChannelState>();
            bool nativeDuel=Serve100.Protocol.Native.NativeGameCodec.Enabled&&LocalSkillBuilds.IsDuel(channel);
            var route=Serve100.Protocol.Native.NativeGameCodec.Enabled
                &&before is {Phase:LocalEntryPhase.Selected,Selected:{} selected}
                &&(selected.Weapon is not null||selected.Worn.Any(r=>r.Slot is 12 or LocalOffhandWeaponRules.Slot))
                &&!nativeDuel
                ?context with {SendAsync=BindWeapon}:context;
            var result=await entry.HandleAsync(packet,route,token);
            if(nativeDuel&&result.Outcome=="LocalEntryDuelReady"&&channel is {DuelActorBound:false}
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} duelActor)
            {
                await Locks(duelActor,token);
                return result;
            }
            if(!nativeDuel&&!projected&&result.Outcome is ("LocalEntryTownLoading" or "LocalEntryDuelLoading" or "LocalEntryOculusLoading")
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:{} character})
            {
                await Locks(character,token);
                await ProjectAsync(context,packet.Sequence,character,token,rebuild:true);
            }
            // Apply committed conversion preferences after the final ready
            // actor synchronization. Current main uses full Mode1 here, so
            // retain that path instead of restoring the old inspect Mode3.
            if(result.Outcome is "LocalEntryTownReady" or "LocalEntryDuelReady" or "LocalEntryOculusReady"
                && context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:{} ready})
            {
                var displayed=LocalSkillBuilds.Display(ready,LocalSkillBuilds.IsDuel(context.Session.Snapshot.Get<LocalChannelState>()));
                if(displayed.Gameplay.CommandLocks is {} configuration
                    && LocalSkillsPackets.HasAttackTypeOverride(configuration.AsSpan()))
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,376,packet.Sequence,
                        LocalSkillsPackets.CommandLocks(configuration.AsSpan())),token);
            }
            return result;

            ValueTask Locks(LocalCharacter actor,CancellationToken ct)
            {
                var displayed=LocalSkillBuilds.Display(actor,LocalSkillBuilds.IsDuel(context.Session.Snapshot.Get<LocalChannelState>()));
                return context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,376,packet.Sequence,CommandLocksBody(displayed)),ct);
            }
            async ValueTask BindWeapon(byte[] frame,CancellationToken ct)
            {
                if(!projected&&before is {Selected:{} prior}
                    &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.TownLoading,Selected:{} actor} loading
                    &&loading.OwnerGuid==before.OwnerGuid&&loading.Epoch==before.Epoch&&actor.Id==prior.Id
                    &&PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient) is
                        {Class:0,Opcode:2,Body:[1,..]} binding&&binding.Sequence==packet.Sequence
                    &&binding.Body.Length>=28&&System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(binding.Body.AsSpan(26))==actor.Id)
                {
                    projected=true;
                    await ProjectAsync(context,packet.Sequence,actor,ct,rebuild:true);
                    await context.SendAsync(frame,ct);
                    await Locks(actor,ct);
                    return;
                }
                await context.SendAsync(frame,ct);
            }
        }
    }
    internal static byte[] CommandLocksBody(LocalCharacter character)=>
        LocalSkillsPackets.CommandLocks(character.Gameplay.CommandLocks?.ToArray()??EmptyCommandLocks());
    private static byte[] EmptyCommandLocks()
    {
        var configuration=Enumerable.Repeat((byte)255,512).ToArray();configuration[186]=configuration[187]=0;return configuration;
    }
    private sealed class CommandSaveHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool reset=packet.Opcode==332;
            if(reset&&packet.Body.Length!=0)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,332,packet.Sequence,[0]),token);
                return new("LocalSkillCommandResetRejected","Malformed");
            }
            LocalSkillCommandEntry[] entries=reset?[]:LocalSkillsPackets.ReadCommands(packet.Body);
            var updates=entries.Select(e=>new LocalSkillCommandUpdate(e.Id,e.Keys.ToImmutableArray())).ToImmutableArray();
            var result=await context.Session.SubmitAsync(new LocalSkillCommandSaveCommand(updates),token);
            var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Skill command executor returned an unexpected result");
            await context.RecordResultAsync("LocalSkillCommands"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Reason,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Skill account lease lost");
            // Native ACK shape: class1/331 with body 0x01 followed by the
            // normalized committed list (the client applies exactly this list);
            // an empty committed list replies 0x01 0x00 (clear all). A refused
            // save replies with the native failure byte only.
            bool accepted=outcome.Result is LocalGameplayStatus.SkillCommandsSaved or LocalGameplayStatus.Unchanged;
            byte[] reply;
            if(reset)reply=accepted?[1]:[0];
            else if(accepted)
            {
                var committed=outcome.Account.Selected?.Gameplay.SkillCommands;
                byte[] body=committed is {Count:>0}
                    ?LocalSkillsPackets.Commands(CommandEntries(committed))
                    :new byte[]{0};
                reply=new byte[body.Length+1];reply[0]=1;body.CopyTo(reply.AsSpan(1));
            }
            else reply=[0];
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,reply),token);
            return new("LocalSkillCommands"+outcome.Result,outcome.Reason);
        }
    }
    private static LocalSkillCommandEntry[] CommandEntries(IReadOnlyDictionary<ushort,ImmutableArray<byte>> commands)=>
        commands.OrderBy(pair=>pair.Key).Select(pair=>new LocalSkillCommandEntry(pair.Key,pair.Value.ToArray())).ToArray();
    private sealed class SkillHandler(ILocalQuestCatalog? quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            SessionCommand command;byte tree=0,source=0,destination=0,resetAction=0;
            if(packet.Opcode==260)
            {var dto=LocalSkillStylePackets.ReadSwitch(packet.Body);command=new LocalSkillStyleSwitchCommand(dto.Current);}
            else if(packet.Opcode==29)
            {var dto=LocalSkillsPackets.ReadTraining(packet.Body);command=new LocalSkillTrainCommand(new(dto.Tree,dto.Mode,dto.Entries.Select(r=>new LocalSkillTrainingEntry(r.Id,r.Levels,r.Refund)).ToImmutableArray()));}
            else if(packet.Opcode==483)
            {var dto=LocalSkillsPackets.ReadReset(packet.Body);tree=dto.Tree;resetAction=dto.Action;command=new LocalSkillResetCommand(tree,resetAction);}
            else{var dto=LocalSkillsPackets.ReadSlot(packet.Body);(tree,source,destination)=dto;
                command=new LocalSkillSlotCommand(tree,source,destination,dto.ContextIndex,dto.Mode);}
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Skill executor returned an unexpected result");
            await context.RecordResultAsync("LocalSkills"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new {outcome.Reason,outcome.Error,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Skill account lease lost");
            if(packet.Opcode==260)
            {
                bool switched=outcome.Result==LocalGameplayStatus.SkillStyleSwitched;
                // Publish complete committed pages before ACK activates the target pointers.
                if(switched)await ProjectAsync(context,packet.Sequence,outcome.Account.Selected!,token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,260,packet.Sequence,
                    switched?LocalSkillStylePackets.Accepted(LocalSkillStyles.NativeIndex(outcome.Account.Selected!.Gameplay))
                        :LocalSkillsPackets.Rejected(outcome.Error)),token);
                return new("LocalSkills"+outcome.Result,outcome.Reason);
            }
            if(packet.Opcode==483 && outcome.Account.Selected is {Gameplay.Initialized:true} resetCharacter)
            {
                // The native ACK arms the UI's PVF auto-allocation and subsequent
                // C2S29 mode1. Publish the committed reset/SP snapshot before it.
                // NOTI19 also releases the window's pending state after refusal.
                await ProjectAsync(context,packet.Sequence,resetCharacter,token);
                byte[] resetReply=outcome.Result is LocalGameplayStatus.SkillsReset or LocalGameplayStatus.Unchanged
                    ?LocalSkillsPackets.ResetAccepted(tree,resetAction is 1 or 3):LocalSkillsPackets.Rejected(outcome.Error);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,483,packet.Sequence,
                    resetReply),token);
                return new("LocalSkills"+outcome.Result,outcome.Reason);
            }
            byte[] body=outcome.Result is LocalGameplayStatus.Rejected or LocalGameplayStatus.PersistenceFailure ?LocalSkillsPackets.Rejected(outcome.Error)
                :packet.Opcode==28?LocalSkillsPackets.SlotAccepted(tree,source,destination)
                :outcome.Training is {} training?LocalSkillsPackets.TrainingAccepted(training.Tree,training.Sp,training.Tp,Rows(training.Changed),training.Mode)
                :throw new ProtocolException("Skill outcome omitted the committed training projection");
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,body),token);
            // ACK28 swaps the native slot pointers. A full NOTI19 clears and
            // rebuilds the skill objects, so do not append it to a slot move.
            if(outcome.Result==LocalGameplayStatus.Learned)
            {
                // N19 destroys the in-progress native combo editor before its C500 save.
                if(outcome.Account.Selected!.Job!=9)await ProjectAsync(context,packet.Sequence,outcome.Account.Selected!,token);
                if(quests is not null&&LocalQuestDuelTraining.IsKnown(outcome.QuestId)&&outcome.Assets is {} assets)
                {
                    foreach(var projection in LocalQuestsModule.ProjectionPackets(outcome.Account.Selected!,assets,quests))
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projection.Opcode,
                            packet.Sequence,projection.Body,compressed:projection.Opcode==356),token);
                    // N561 rebuilds the handbook, but ACK33 also reevaluates the
                    // native training Start button. Publish the committed count,
                    // not LocalGameplayOutcome.Remaining's default zero.
                    var definition=quests.Get(outcome.QuestId)??throw new ProtocolException("Training quest definition is unavailable");
                    uint remaining=LocalQuestsRules.Remaining(outcome.Account.Selected!,assets,definition,quests);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,33,packet.Sequence,
                        LocalQuestsPackets.Triggered(outcome.QuestId,remaining)),token);
                }
            }
            return new("LocalSkills"+outcome.Result,outcome.Reason);
        }
    }
    public static async ValueTask ProjectAsync(RouteContext context,ushort sequence,LocalCharacter character,CancellationToken token,bool rebuild=false)
    {
        character=LocalSkillBuilds.Display(character,LocalSkillBuilds.IsDuel(context.Session.Snapshot.Get<LocalChannelState>()));
        var training=context.Session.Snapshot.Get<LocalDuelTrainingSkills>();
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        // Both ordinary and native training player objects consume the same
        // two-style wire. Only the admitted training scene projects the overlay.
        if(account is not null&&training is not null&&training.Current(account)
            &&LocalQuestDuelTraining.Ready(account,context.Session.Snapshot.Get<LocalChannelState>(),
                context.Session.Snapshot.Get<LocalDungeonState>(),context.Session.Snapshot.Get<LocalTownRecovery>()))
            character=character with {Gameplay=training.Profile};
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,19,sequence,SkillsBody(character)),token);
        if(character.Gameplay.SkillSwitches is {Count:>0} switches
            &&!LocalSkillBuilds.IsDuel(context.Session.Snapshot.Get<LocalChannelState>()))
        {
            var available=switches.Where(s=>context.Skills?.Get(character.Job,s.Key)!=null
                ||context.Skills==null&&character.Gameplay.Skills.Any(row=>row.Id==s.Key)).ToDictionary(s=>s.Key,s=>s.Value);
            if(available.Count!=0)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2079,sequence,
                    LocalSkillsPackets.Switches(available)),token);
        }
        foreach(var (opcode,body) in ComboProjection(character,context.Skills,rebuild))
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    }
    public static (ushort Opcode,byte[] Body)[] ComboProjection(LocalCharacter character,ILocalSkillCatalog? catalog,bool rebuild=false)
    {
        if(character.Job!=9||catalog is null)return [];
        var preset=catalog.ComboPreset(character.Job);
        if(preset.IsDefaultOrEmpty)return [];
        var profile=character.Gameplay;
        LocalComboPage[] Pages(bool initial)
        {
            var pages=new LocalComboPage[profile.SkillStyles is null?1:2];
            for(byte index=0;index<pages.Length;index++)
            {
                var page=LocalSkillStyles.Page(profile,index);
                var groups=initial?preset:LocalComboSkills.Learned(profile.ComboChains?.GetValueOrDefault(index,preset)??preset,
                    page.Skills,catalog);
                pages[index]=new(index,groups.Select(g=>new LocalComboWireGroup(g.Root,g.Children.ToArray())).ToArray());
            }
            return pages;
        }
        // Rebuild once on entry, then replace the client's generated chains with learned steps.
        byte[] learned=LocalComboPackets.Restore(false,Pages(false));
        return rebuild?[(433,LocalComboPackets.Restore(true,Pages(true))),(433,learned)]:[(433,learned)];
    }
    public static byte[] SkillsBody(LocalCharacter character)
    {
        var a=LocalSkillStyles.Page(character.Gameplay,0);var b=LocalSkillStyles.Page(character.Gameplay,1);
        var commands=character.Gameplay.SkillCommands;
        return LocalSkillsPackets.Skills(a.Sp,a.Tp,Expert(character,Rows(a.Skills,commands)),b.Sp,b.Tp,Expert(character,Rows(b.Skills,commands)));
    }
    /// <summary>两套技能页，附带副职业技能，供 ACK34 学习副职业使用。</summary>
    internal static (LocalSkillWireRow[] First,LocalSkillWireRow[] Second) ExpertPages(LocalCharacter character)
        =>(Expert(character,Rows(LocalSkillStyles.Page(character.Gameplay,0).Skills)),Expert(character,Rows(LocalSkillStyles.Page(character.Gameplay,1).Skills)));
    // 副职业技能由副职业决定，不存进技能页；洗点、转职都不会丢，也不占技能点。
    private static LocalSkillWireRow[] Expert(LocalCharacter character,LocalSkillWireRow[] rows)
    {
        byte job=LocalExpertJobRules.State(character.Gameplay).Job;
        var kept=rows.Where(x=>!LocalExpertJobRules.IsSkill(x.Id)).ToArray();
        if(job==0||LocalExpertJobRules.Routes.SingleOrDefault(x=>x.Job==job) is not {} route)return kept;
        int slot=Enumerable.Range(102,153).Reverse().FirstOrDefault(x=>kept.All(row=>row.Slot!=x));
        return slot==0?kept:[..kept,new((ushort)slot,route.Skill,1)];
    }
    private static LocalSkillWireRow[] Rows(ImmutableArray<LocalLearnedSkill> rows,
        IReadOnlyDictionary<ushort,ImmutableArray<byte>>? commands=null)=>
        rows.Select(r=>new LocalSkillWireRow(r.Slot,r.Id,r.Level,
            commands is not null&&commands.TryGetValue(r.Id,out var keys)?keys:default)).ToArray();
}
