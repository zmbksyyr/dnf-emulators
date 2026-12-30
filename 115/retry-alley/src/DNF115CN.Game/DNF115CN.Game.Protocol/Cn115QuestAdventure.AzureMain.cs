#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115AzureMainHandler(ushort opcode, Cn115QuestAdventure adventure,
    IGameMessageHandler? fallback) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => opcode;
    public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (!await adventure.AzureCommand(c, opcode, frame, ct) && fallback != null)
            await fallback.HandleAsync(c, frame, ct);
    }
}

public sealed partial class Cn115QuestAdventure
{
    // Only a projection. Ownership, consumed entries, deaths, grants and exit are read from AzureMainRunStore.
    private sealed record AzureView(SpecialDungeonOwner Owner, string Id, GameConnectionState Connection,
        QuestAdventureState State, long Generation, Cn115AzureMainAdmission Admission);
    private readonly Dictionary<long, AzureView> azureViews = new();
    private Cn115AzureMainAdmission? azureAdmission;
    private readonly Dictionary<string,Cn115AzureMainAdmission> timedStores = new(StringComparer.Ordinal);
    private readonly Dictionary<uint,Cn115AzureMainAdmission[]> timedEntries = new();
    public void AttachLibrary(Cn115AzureMainAdmission admission)
    {
        if (admission.Rules is not PvfLibraryExpedition || azureAdmission == null) throw new InvalidOperationException("Invalid library attachment");
        RegisterTimed(admission);
    }
    public void AttachContagion(Cn115AzureMainAdmission[] encounters)
    {
        if (azureAdmission==null || encounters.Length!=12 || encounters.Any(a=>a.Rules is not PvfContagionRotation) ||
            encounters.Select(a=>(PvfContagionRotation)a.Rules).Select(z=>(z.Index,z.Selector)).Distinct().Count()!=12)
            throw new InvalidOperationException("Invalid Contagion schedule");
        RegisterTimed(encounters);
    }
    public void AttachFinalTrial(Cn115AzureMainAdmission admission)
    {
        if (admission.Rules is not PvfFinalTrialExpedition || azureAdmission==null) throw new InvalidOperationException("Invalid Final Trial attachment");
        RegisterTimed(admission);
    }
    public void AttachCastle(Cn115AzureMainAdmission admission)
    {
        if (admission.Rules is not PvfCastleExpedition || azureAdmission==null) throw new InvalidOperationException("Invalid Castle attachment");
        RegisterTimed(admission);
    }
    public void AttachAfterglow(Cn115AzureMainAdmission admission)
    {
        if (admission.Rules is not PvfAfterglowExpedition || azureAdmission==null) throw new InvalidOperationException("Invalid Afterglow attachment");
        RegisterTimed(admission);
    }
    public void AttachFeat(Cn115AzureMainAdmission admission)
    {
        if (admission.Rules is not PvfFeatExpedition || azureAdmission==null) throw new InvalidOperationException("Invalid Memory of Feat attachment");
        RegisterTimed(admission);
    }
    public void AttachMoonLake(Cn115AzureMainAdmission admission)
    {
        if (admission.Rules is not PvfMoonLakeExpedition || azureAdmission==null)throw new InvalidOperationException("Invalid Moon Lake attachment");
        RegisterTimed(admission);
    }
    public void AttachTemple(Cn115AzureMainAdmission admission)
    {
        if (admission.Rules is not PvfTempleExpedition || azureAdmission==null) throw new InvalidOperationException("Invalid temple attachment");
        RegisterTimed(admission);
    }
    public void AttachNightmare(Cn115AzureMainAdmission[] rotations)
    {
        if (azureAdmission == null || rotations.Length != 2 || rotations[0].Rules is not PvfNightmareRotation { Slot:0 } first ||
            rotations[1].Rules is not PvfNightmareRotation { Slot:1 } second || first.Challenge != second.Challenge)
            throw new InvalidOperationException("Invalid rotation pair");
        RegisterTimed(rotations);
    }
    private void RegisterTimed(params Cn115AzureMainAdmission[] group)
    {
        timedEntries.Add(group[0].Rules.StartContent,group.ToArray());
        foreach (var entry in group) timedStores.Add(entry.Rules.StorageKey,entry);
    }
    private SemaphoreSlim? azureGate;
    private static readonly byte[] AzureAck = [1];
    public void AttachAzure(Cn115AzureMainAdmission admission, SemaphoreSlim operationGate)
    {
        if (azureAdmission != null) throw new InvalidOperationException("Azure attached twice");
        RegisterTimed(admission);
        azureAdmission = admission;
        azureGate = operationGate;
    }

    private static bool AzureLive(AzureView v) => !v.Connection.Disconnected.IsCancellationRequested &&
        v.Connection.Session.State == SessionState.CharacterSelected && v.Connection.Session.AccountId == v.Owner.Account &&
        v.Connection.Session.SelectedCharacterId == v.Owner.Character && v.Connection.QuestAdventure == v.State;
    private static bool AzureBusinessException(Exception e) => e is InvalidDataException or ArgumentException or OverflowException;
    private void AzureWarn(GameConnectionState c, Exception e) => _log.Write(ProtocolLogLevel.Warn, "AZURE-MAIN", e.Message, c.ConnectionId);
    private static string AzureId(AzureMainRun run) => run.Id.ToString("N");
    private static ushort AzureActor(byte[] record) => BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6));
    private static byte[] AzureBody(GameConnectionState c, ushort op, ReadOnlyMemory<byte> frame) =>
        Cn115PacketCipher.Transform(c.Cn115KeyMaterial!, op, frame.Span.Slice(13), encrypt: false);

    internal async Task<bool> AzureCommand(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (azureAdmission is not { } a || c.Cn115KeyMaterial is not { Length: 334 } ||
            c.Session.State != SessionState.CharacterSelected || c.Disconnected.IsCancellationRequested) return false;
        if (opcode == AzureMainCn115.Kraken)
        {
            if (frame.Length != 37 || !azureViews.TryGetValue(c.ConnectionId, out var view) || !AzureLive(view) || view.Admission != a) return true;
            try
            {
                var data = AzureBody(c, opcode, frame);
                if (data.Length != 24 || data.AsSpan(20).IndexOfAnyExcept((byte)0) >= 0) return true;
                var req = AzureMainCn115.ParseKraken(data);
                var seq = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
                var run = AzureTransition(view,$"kraken:{view.Generation}:{seq}",data,
                    (next, now) => next.ReportKraken(view.Owner,c.ConnectionId,view.Generation,req,now));
                if (run != null) await AzureInfo(c,run,ct);
            }
            catch (Exception e) when (AzureBusinessException(e)) { AzureWarn(c,e); }
            return true;
        }
        if (opcode != AzureMainCn115.Start || !SpecialContentStartRequestCn115.IsValidRequestFrame(frame.Span)) return false;
        var body = AzureBody(c, opcode, frame);
        if (!SpecialContentStartRequestCn115.TryRead(body, out var parsed) || parsed is null ||
            (parsed.Raw0==33 ? parsed.Raw4>1 : parsed.Raw4!=0)) return false;
        if (!timedEntries.TryGetValue(parsed.Raw0,out var choices)) return false;
        var admissionTime = Clock.GetUtcNow();
        a = choices.Single(entry => entry.Rules switch {
            PvfNightmareRotation rotation => rotation.Active(admissionTime),
            PvfContagionRotation boss => boss.Matches(admissionTime,parsed.Raw4),
            _ => true
        });
        AzureMainRun admitted;
        try
        {
            var owner = Cn115AzureMainAdmission.Owner(c);
            var first = Math.Max(c.NextOrdinaryMonster, checked((int)owner.Character + 1));
            admitted = a.Start(c,admissionTime,parsed.RawLogicalBody,first);
        }
        catch (Exception e) when (AzureBusinessException(e))
        {
            AzureWarn(c,e);
            await Send(c,1,opcode,AzureMainCn115.StartReply(false,1),ct);
            return true;
        }
        // No failure response after Create: recovery must resume the paid run, not debit a second one.
        _log.Write(ProtocolLogLevel.Info,a.LogTag,$"Accepted {admitted.Owner.Character} id={AzureId(admitted)} maze={admitted.Maze}",c.ConnectionId);
        var projection = AzureBind(c,admitted,a);
        await Send(c,1,opcode,AzureMainCn115.StartReply(true),ct);
        await AzurePrepare(projection,admitted,ct);
        return true;
    }

    private AzureView AzureBind(GameConnectionState c, AzureMainRun run, Cn115AzureMainAdmission a, AzureView? previous=null)
    {
        if (!run.Owns(Cn115AzureMainAdmission.Owner(c),c.ConnectionId) || !ReferenceEquals(c.QuestAdventure,previous?.State) ||
            previous!=null && (a.Rules is not IRoutedSoloCatalog || previous.Id!=AzureId(run) || !ReferenceEquals(previous.Admission,a) ||
                !ReferenceEquals(azureViews.GetValueOrDefault(c.ConnectionId),previous) || previous.Generation+1!=run.Generation))
            throw new InvalidDataException("Azure scene owner changed");
        var projected = a.Rules is IRoutedSoloCatalog staged ? staged.Project(run.Maze,run.Room) : run.Profile;
        var display = RemapActors(c,projected,run.Owner.Character) ?? throw new InvalidDataException("Azure actor limit");
        string id = AzureId(run);
        var state = new QuestAdventureState(display) { RunId=id, AzureMain=true, PartySeat=0, Room=run.Room };
        foreach (var death in run.Deaths)
            state.OriginMarkDead(death.Room,-1,AzureActor(display.Rooms[death.Room].Map.Records[death.Slot]));
        if(a.Rules is PvfCastleExpedition castle && PvfCastleExpedition.Vanished(run.Deaths))
        {
            // Filter the vanished actor from the presentation only, never give a kill receipt.
            int hidden=castle.HiddenRoom(run.Maze);
            state.OriginMarkDead(hidden,-1,AzureActor(display.Rooms[hidden].Map.Records.Single()));
        }
        var view = new AzureView(run.Owner,id,c,state,run.Generation,a);
        c.QuestDungeonMenu=false;
        c.PendingQuestContinuation=null;
        c.PreviousQuestSettlement=null;
        c.QuestContinuationRetryRequested=false;
        c.ReturnedQuestCinematic=null;
        c.QuestAdventure=state;
        azureViews[c.ConnectionId]=view;
        return view;
    }

    // [SERVER_POLICY] Project the existing local phase and outcome codes; leave opaque native fields at constructor defaults.
    private Task AzureInfo(GameConnectionState c, AzureMainRun run, CancellationToken ct)
    {
        // N2621 is Azure-only. Do not synthesize a layout for a different manager's status panel.
        if (run.StartContent != AzureMainCn115.StartContent) return Task.CompletedTask;
        var time = run.State == AzureMainRun.Phase.Preparing ? run.ReadyAt : run.Deadline;
        uint seconds = (uint)Math.Max(0,Math.Ceiling((time-Clock.GetUtcNow()).TotalSeconds));
        var rooms = run.ClearedRooms.Select(i => run.Profile.Rooms[i].Map.Prefix)
            .Select(x => new AzureMainCn115.Room(x[0],x[1])).ToArray();
        var data = new AzureMainCn115.Snapshot((uint)run.State,run.State==AzureMainRun.Phase.Succeeded ? 1u : 0u,
            seconds, run.KrakenValue, 0, checked((uint)run.CoinsRemaining), rooms, AzureMainCn115.NativeFields.ConstructorDefaults);
        return Send(c,0,AzureMainCn115.Info,AzureMainCn115.EncodeInfo(data),ct);
    }

    private async Task AzurePrepare(AzureView view, AzureMainRun run, CancellationToken ct)
    {
        await AzureInfo(view.Connection,run,ct);
        if (run.State==AzureMainRun.Phase.Preparing)
        {
            _ = AzureReadyAsync(view,run.ReadyAt,azureGate!);
            return;
        }
        await AzureEnterScene(view,run,ct);
    }

    // Never hold the server's operation gate during the authored preparation interval.
    private async Task AzureReadyAsync(AzureView view, DateTimeOffset at, SemaphoreSlim gate)
    {
        var c=view.Connection;
        try
        {
            var ct=c.Disconnected;
            while (at>Clock.GetUtcNow()) await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1,(at-Clock.GetUtcNow()).TotalMilliseconds)),Clock,ct);
            await gate.WaitAsync(ct);
            try
            {
                if (!AzureLive(view) || azureViews.GetValueOrDefault(c.ConnectionId)!=view) return;
                var run=view.Admission.Runs.Find(view.Owner,view.Id,Clock.GetUtcNow());
                if (run==null || !run.Owns(view.Owner,c.ConnectionId) || run.Generation!=view.Generation || run.State!=AzureMainRun.Phase.Fighting) return;
                await AzureInfo(c,run,ct);
                await AzureEnterScene(view,run,ct);
            }
            finally { gate.Release(); }
        }
        catch (OperationCanceledException) when (c.Disconnected.IsCancellationRequested) { }
        catch (Exception e) { AzureWarn(c,e); }
    }

    private async Task AzureEnterScene(AzureView view,AzureMainRun run,CancellationToken ct)
    {
        var c=view.Connection; var state=view.State;
        var character=_characters.Find(view.Owner.Account,view.Owner.Character) ?? throw new InvalidDataException("Missing Azure owner");
        await EnterDungeonGateAsync(c,character,ct);
        var selection=Convert.FromHexString(state.Profile.SelectionHex);
        selection[0]=1;selection[1]=0;
        await Send(c,0,27,selection,ct);
        await Send(c,0,28,Convert.FromHexString(state.Profile.InfoHex),ct);
        if (!await InstallRoom(c,state,ct,forceFull:true)) throw new InvalidDataException("Azure scene projection");
        var user=Convert.FromHexString(_options.SceneUserStateHex);
        BinaryPrimitives.WriteUInt16LittleEndian(user.AsSpan(1),checked((ushort)view.Owner.Character));
        await Send(c,0,3,user,ct);
        if (run.State==AzureMainRun.Phase.Succeeded) await AzureSettle(view,run,ct);
    }
    private AzureMainRun? AzureTransition(AzureView view,string key,byte[] request,
        Func<AzureMainRun,DateTimeOffset,bool> change,SpecialDungeonQuestProgress[]? quests=null)
    {
        if (!AzureLive(view)) return null;
        var a=view.Admission;
        var now=Clock.GetUtcNow();
        long connection=view.Connection.ConnectionId;
        var receipt=a.Runs.Battle(view.Owner,view.Id,key,request,AzureAck,now,
            r=>r.Owns(view.Owner,connection) && r.Generation==view.Generation && r.Room==view.State.Room && change(r,now),quests);
        return receipt is null ? null : a.Runs.Find(view.Owner,view.Id,now);
    }

    private async Task<bool> AzureBattle(GameConnectionState c,ushort op,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        if (c.QuestAdventure?.AzureMain!=true) return false;
        // A paid run must never fall through to ordinary dungeon loading, rewards or settlement.
        if (!azureViews.TryGetValue(c.ConnectionId,out var v) || !AzureLive(v) || frame.Length<13) return true;
        try
        {
            var run=v.Admission.Runs.Find(v.Owner,v.Id,Clock.GetUtcNow());
            if (run==null || !run.Owns(v.Owner,c.ConnectionId) || run.Generation!=v.Generation || v.State.Room!=run.Room) return true;
            if (op==42 && frame.Length==13)
            {
                await AzureLeave(v,run,ct);
                return true;
            }
            if (run.State is not (AzureMainRun.Phase.Fighting or AzureMainRun.Phase.Succeeded)) return true;
            if (op is not (37 or 39 or 45)) return true;
            var data=AzureBody(c,op,frame);
            if (op==37 && data.Length==16 && data.AsSpan().IndexOfAnyExcept((byte)0)<0)
            {
                if(v.Admission.Rules is PvfFinalTrialExpedition && run.Room==0)
                {
                    var advanced=AzureTransition(v,$"load:{v.Generation}",data,(next,t)=>next.Load(v.Owner,c.ConnectionId,v.Generation,t));
                    if(advanced is not {Room:1,Loaded:false} || advanced.Generation!=v.Generation+1)return true;
                    await Send(c,1,37,Convert.FromHexString(v.State.Profile.LoadingAckHex),ct);
                    await Send(c,0,30,Convert.FromHexString(v.State.Profile.LoadingResultHex),ct);
                    var nextView=AzureBind(c,advanced,v.Admission,v);
                    _log.Write(ProtocolLogLevel.Info,v.Admission.LogTag,$"Phase 2 character={v.Owner.Character} id={v.Id}",c.ConnectionId);
                    await AzureEnterScene(nextView,advanced,ct);return true;
                }
                if (!run.Loaded && AzureTransition(v,$"load:{v.Generation}",data,
                    (next,t)=>next.Load(v.Owner,c.ConnectionId,v.Generation,t)) is not { Loaded:true }) return true;
                await Send(c,1,37,Convert.FromHexString(v.State.Profile.LoadingAckHex),ct);
                await Send(c,0,30,Convert.FromHexString(v.State.Profile.LoadingResultHex),ct);
                v.State.Loaded=true;
                return true;
            }
            if (!run.Loaded || !v.State.Loaded || run.Dead || run.State!=AzureMainRun.Phase.Fighting) return true;
            if (op==39 && data.Length is >=88 and <=512 && data.Length%8==0)
                await AzureKill(v,run,BinaryPrimitives.ReadUInt16LittleEndian(data),ct);
            if (op==45 && data.Length==128)
            {
                int x=data[0],y=data[1];
                var placement=MoveMapCn115.Placement(data);
                byte[] from=run.CurrentRoom.Map.Prefix;
                var moved=AzureTransition(v,$"move:{v.Generation}",data,
                    (next,t)=>next.Move(v.Owner,c.ConnectionId,v.Generation,x,y,t));
                if (moved==null || moved.Generation!=v.Generation+1) return true;
                v.State.EntryDirection=(x-from[0],y-from[1]) switch
                { (-1,0)=>(byte)0,(1,0)=>(byte)1,(0,-1)=>(byte)2,(0,1)=>(byte)3,_=>(byte?)null };
                v.State.Room=moved.Room;
                v.State.Loaded=false;
                azureViews[c.ConnectionId]=v with { Generation=moved.Generation };
                await InstallRoom(c,v.State,ct,nativePlacement:placement);
                await AzureInfo(c,moved,ct);
            }
        }
        catch (Exception e) when (AzureBusinessException(e)) { AzureWarn(c,e); }
        return true;
    }

    private async Task AzureKill(AzureView v,AzureMainRun run,ushort actor,CancellationToken ct)
    {
        var c=v.Connection;
        var records=v.State.CurrentRoom.Map.Records;
        int slot=Array.FindIndex(records,r=>AzureActor(r)==actor);
        if (slot<0 || !run.ActorAlive(run.Room,slot) || v.State.CurrentRoom.NonBlockingEntities.Contains(actor)) return;
        byte[] authored=run.CurrentRoom.Map.Records[slot];
        uint monster=BinaryPrimitives.ReadUInt32LittleEndian(authored.AsSpan(8));
        string key=$"kill:{run.Room}:{slot}";
        SpecialDungeonQuestProgress[]? progress=null;
        bool trialClear=v.Admission.Rules is PvfFinalTrialExpedition && run.Room==4 && run.Deaths.Count==3;
        if ((trialClear || v.Admission.Rules is (PvfAzureMainCatalog or PvfCastleExpedition) && authored[13]==3) &&
            monster==v.Admission.Rules.Boss && run.CurrentRoom.Map.MapId==run.Profile.ClearMap)
        {
            var player=_characters.Find(v.Owner.Account,v.Owner.Character) ?? throw new InvalidDataException("Azure role missing");
            var objective=new PvfQuestObjectives.Run(trialClear ? v.Admission.Rules.CounterDungeon : checked((int)run.Profile.Id),run.Profile.Difficulty,checked((int)run.CurrentRoom.Map.MapId));
            progress=_runtime?.SpecialEventPlan(player,objective,checked((int)monster),v.Id+":"+key,true,true,c.Cn115ServerNo)
                .Where(p=>p.Progress.Quest==(trialClear ? PvfFinalTrialExpedition.Guide : v.Admission.Rules is PvfCastleExpedition ? PvfCastleExpedition.Guide : 22899)).ToArray();
        }
        var result=AzureTransition(v,key,Encoding.UTF8.GetBytes($"{key}:{monster}"),
            (next,t)=>next.Kill(v.Owner,c.ConnectionId,v.Generation,run.Room,slot,monster,t),progress);
        if (result==null || result.ActorAlive(run.Room,slot)) return;
        v.State.Dead.Add(actor);
        await Send(c,0,38,MonsterDeathCn115.Build(actor,Convert.FromHexString(_options.MonsterDeathTrailerHex)),ct);
        if (v.Admission.Rules is IRoutedSoloCatalog staged && result.Room!=run.Room)
        {
            int before=staged.PhaseOf(run.Maze,run.Room),after=staged.PhaseOf(result.Maze,result.Room);
            if (after!=before+1 || result.Loaded || result.Room!=staged.FirstRoom(result.Maze,after)) throw new InvalidDataException("Staged transition");
            var successor=AzureBind(c,result,v.Admission,v);
            _log.Write(ProtocolLogLevel.Info,v.Admission.LogTag,$"Phase {after+1} character={v.Owner.Character} id={v.Id}",c.ConnectionId);
            await AzureEnterScene(successor,result,ct);return;
        }
        if (result.State==AzureMainRun.Phase.Succeeded) await AzureSettle(v,result,ct);
        else if (result.RoomCleared(result.Room)) await AzureInfo(c,result,ct);
    }

    private async Task AzureSettle(AzureView v,AzureMainRun run,CancellationToken ct)
    {
        var c=v.Connection;
        var settled=v.Admission.Settle(run,Clock.GetUtcNow());
        var player=_characters.Find(v.Owner.Account,v.Owner.Character) ?? throw new InvalidDataException("Azure owner missing after grant");
        await AzureInfo(c,settled,ct);
        await Send(c,0,31,Convert.FromHexString(v.State.Profile.ClearHex),ct);
        _runtime?.RefreshCollections(player,c.Cn115ServerNo);
        await _progression.SendProgressAsync(c,player,ct);
        if (_inventory!=null) await _inventory.SendBagsAsync(c,player,ct);
        _log.Write(ProtocolLogLevel.Info,v.Admission.LogTag,$"Settled {v.Owner.Character} id={v.Id} grants={settled.Rewards.Length}",c.ConnectionId);
    }

    private async Task AzureLeave(AzureView v,AzureMainRun run,CancellationToken ct)
    {
        var c=v.Connection;
        if (run.State==AzureMainRun.Phase.Succeeded && !run.Claimed) await AzureSettle(v,run,ct);
        var closed=AzureTransition(v,"exit","exit"u8.ToArray(),(next,_)=>
            (next.State is not (AzureMainRun.Phase.Fighting or AzureMainRun.Phase.Preparing) || next.Abandon(v.Owner)) && next.Exit(v.Owner));
        if (closed is not { Exited:true }) return;
        v.Admission.Parties.ReleaseRun(v.Id,true);
        azureViews.Remove(c.ConnectionId);
        var town=closed.Entry.Return;
        c.QuestTownId=town.Town;c.QuestTownArea=town.Area;c.QuestTownX=town.X;c.QuestTownY=town.Y;
        c.QuestAdventure=null;c.QuestDungeonMenu=false;c.QuestObservedCinematics.Clear();
        var player=_characters.Find(v.Owner.Account,v.Owner.Character) ?? throw new InvalidDataException("Missing Azure exit owner");
        await Send(c,1,42,AzureAck,ct);
        await Cn115TownQuestRefresh.SendAsync(c,v.Owner.Character,player.TownState,_options,ct);
        await Send(c,0,36,AdventureStatus(v.State,v.State.CurrentRoom),ct);
        await Cn115TownQuestRefresh.RestoreUserStateAsync(c,v.Owner.Character,ct);
    }
    // Called under the existing serialized dispatch gate. Re-selection on one transport is a departure too.
    public async Task ReconcileAzure(GameConnectionState c,bool selected,bool disconnected,CancellationToken ct)
    {
        if (azureAdmission is not { } a) return;
        var now=Clock.GetUtcNow();
        if (azureViews.TryGetValue(c.ConnectionId,out var old))
        {
            if (AzureLive(old) && !disconnected) return;
            var prior=old.Admission.Runs.Find(old.Owner,old.Id,now);
            if (prior!=null && prior.Owns(old.Owner,c.ConnectionId))
            {
                string key=$"disconnect:{prior.Generation}:{c.ConnectionId}";
                if (old.Admission.Runs.Battle(old.Owner,old.Id,key,Encoding.UTF8.GetBytes(key),AzureAck,now,
                    next=>next.Disconnect(old.Owner,c.ConnectionId,now))==null)
                    throw new InvalidDataException("Azure disconnect conflict");
            }
            azureViews.Remove(c.ConnectionId);
            if (c.QuestAdventure==old.State) c.QuestAdventure=null;
        }
        if (!selected || disconnected || c.Disconnected.IsCancellationRequested || c.Session.State!=SessionState.CharacterSelected ||
            c.Cn115KeyMaterial is not { Length:334 } || c.QuestAdventure!=null) return;
        var owner=Cn115AzureMainAdmission.Owner(c);
        // On reconnect use the frozen content key. Do not silently re-roll a weekly or monthly slot.
        var stored = a.Runs.OpenContent(owner);
        if (stored == null || !timedStores.TryGetValue(stored,out var existing)) return;
        a = existing;
        var run=a.Runs.Find(owner,null,now);
        if (run is null || run.Exited) return;
        string id=AzureId(run);
        if (run.State is AzureMainRun.Phase.Failed or AzureMainRun.Phase.Abandoned)
        {
            if (a.Runs.Battle(owner,id,"expired","expired"u8.ToArray(),AzureAck,now,next=>next.Exit(owner))!=null)
                a.Parties.ReleaseRun(id,true);
            return;
        }
        var entry=run.Entry;
        if (entry.Server!=c.Cn115ServerNo || entry.Channel!=c.Cn115ChannelNo) return;
        if (!run.Owns(owner,c.ConnectionId) && !run.DisconnectedAt.HasValue) return;
        a.Parties.RestoreRun(c,id,entry.Server,entry.Channel,owner.Character,entry.Party,
            [new Cn115PartyDirectory.SavedMember(owner.Account,owner.Character,0)]);
        if (run.DisconnectedAt.HasValue)
        {
            string key=$"reconnect:{run.Generation}:{c.ConnectionId}";
            if (a.Runs.Battle(owner,id,key,Encoding.UTF8.GetBytes(key),AzureAck,now,
                r=>r.Reconnect(owner,c.ConnectionId,now))==null) return;
            run=a.Runs.Find(owner,id,now) ?? throw new InvalidDataException("Azure resume missing");
        }
        var view=AzureBind(c,run,a);
        await AzurePrepare(view,run,ct);
    }
}
