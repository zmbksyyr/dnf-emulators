using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>Native C235 ordinary player-machine service. Visible selected provider,
/// exact inventory snapshots, fee, durability and receipt commit atomically.</summary>
public sealed class Cn115ExpertShopDisjointHandler(Cn115ExpertShopLifecycle lifecycle,
    ICharacterStore characters,IProtocolLog log,Cn115ExpertShopDisjointStore? store=null,
    Cn115Inventory? inventory=null,Cn115ShopInventory? delivery=null,Cn115ExpertDisjointRules? rules=null) : IGameMessageHandler
{
    private sealed record Cached(byte[] Hash,byte[] Body,Cn115ExpertShopLifecycle.ServiceBinding? Binding);
    private sealed class Requests
    {
        internal readonly SemaphoreSlim Gate=new(1,1);
        internal readonly string Id=Guid.NewGuid().ToString("N");
        internal readonly Dictionary<(long,long,long,long),Cached> Results=new();
    }
    private readonly ConditionalWeakTable<GameConnectionState,Requests> requests=new();
    public byte Category=>1;
    public ushort OpCode=>Cn115ExpertShopDisjointWire.OpCode;
    public async Task HandleAsync(GameConnectionState connection,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(connection.Cn115KeyMaterial is not {Length:334} keys || frame.Length<21
            || frame.Length>13+Cn115ExpertShopDisjointWire.MaximumEncryptedLength || (frame.Length-13)%8!=0
            || frame.Span[0]!=Category || BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[1..])!=OpCode
            || BinaryPrimitives.ReadUInt32LittleEndian(frame.Span[3..])!=frame.Length
            || connection.Session.State!=SessionState.CharacterSelected || connection.Disconnected.IsCancellationRequested
            || connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long character
            || characters.Find(account,character) is not { } owned || !Cn115ExpertShopLifecycle.InTown(connection))return;
        var owner=lifecycle.CurrentOwner(connection);if(owner==null)return;
        var selection=Cn115TitleSync.CaptureSelection(connection);string? sessionToken=connection.Session.Token;
        CancellationToken caller=ct;
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct,selection.Cancellation,connection.Disconnected);
        ct=lifetime.Token;
        var state=requests.GetValue(connection,static _=>new Requests());bool acquired=false;
        try
        {
            await state.Gate.WaitAsync(ct).ConfigureAwait(false);acquired=true;if(!Current())return;
            byte[] plain;
            try{plain=Cn115PacketCipher.Transform(keys,OpCode,frame.Span[13..],false);}
            catch(Exception ex)when(ex is ArgumentException or InvalidDataException or OverflowException){return;}
            if(!Cn115ExpertShopDisjointWire.TryParse(plain,out var request))return;
            byte[] hash=SHA256.HashData(plain);
            long sequence=GameDispatcher.ObserveRequestSequence(connection,Cn115AvatarFamilyWire.Sequence(frame.Span));
            var id=(account,character,selection.Epoch,sequence);
            byte[] response;bool replay=false;Cn115ExpertShopLifecycle.ServiceBinding? binding=null;
            if(state.Results.TryGetValue(id,out var cached))
            {
                bool same=cached.Hash.AsSpan().SequenceEqual(hash);
                response=same?cached.Body:Cn115ExpertShopDisjointWire.Failure();binding=same?cached.Binding:null;replay=same;
            }
            else
            {
                bool cache=true;
                try
                {
                    binding=lifecycle.QueryService(connection,request.Entity,characters);
                    if(store==null||inventory==null||delivery==null||rules==null||binding?.Shop.Job!=ExpertJobCn115.Extraction)
                        throw new InvalidDataException("Current visible extraction shop required");
                    var providerSelection=Cn115TitleSync.CaptureSelection(binding.Target);
                    byte server=connection.Cn115ServerNo,channel=connection.Cn115ChannelNo;
                    uint town=connection.QuestTownId??owned.TownId,area=connection.QuestTownId.HasValue?connection.QuestTownArea:owned.AreaId;
                    var provider=characters.Find(binding.Provider.Account,binding.Provider.Character)
                        ??throw new InvalidDataException("Provider character unavailable");
                    bool ProviderCurrent()=>Cn115TitleSync.IsCurrentSelection(binding.Target,binding.Provider.Account,binding.Provider.Character,providerSelection)
                        && !binding.Target.Disconnected.IsCancellationRequested && Cn115ExpertShopLifecycle.InTown(binding.Target)
                        && binding.Target.Session.State==SessionState.CharacterSelected
                        && binding.Target.Cn115ServerNo==server && binding.Target.Cn115ChannelNo==channel
                        && connection.Cn115ServerNo==server && connection.Cn115ChannelNo==channel
                        && (connection.QuestTownId??owned.TownId)==town
                        && (connection.QuestTownId.HasValue?connection.QuestTownArea:owned.AreaId)==area
                        && (binding.Target.QuestTownId??provider.TownId)==town
                        && (binding.Target.QuestTownId.HasValue?binding.Target.QuestTownArea:provider.AreaId)==area;
                    if(!ProviderCurrent()||request.Space!=0)throw new InvalidDataException("Ordinary equipment space required");
                    var items=inventory.Items(owned);
                    var sources=request.Slots.Select(slot=>slot>=9&&slot<=short.MaxValue
                        ?items.SingleOrDefault(i=>i.Address==new ItemAddress(0,(short)slot))
                            ??throw new InvalidDataException("Source missing")
                        :throw new InvalidDataException("Equipped source rejected")).ToArray();
                    var totals=new Dictionary<uint,uint>();
                    foreach(var source in sources)
                    {
                        if(source.State.Length!=212 || source.State[10]!=0 || source.Fusion is {Length:>0}
                            || source.Sockets.Length!=0 || source.Auxiliary.Length!=0)
                            throw new InvalidDataException("Source requires a separate variant contract");
                        var reward=rules.Quote(inventory.Equipment(source.Item)??throw new InvalidDataException("Equipment definition missing"),binding.Shop.Level);
                        totals[reward.Item]=checked(totals.GetValueOrDefault(reward.Item)+reward.Count);
                    }
                    var plan=delivery.Plan(items,totals.Select(p=>(p.Key,p.Value)).ToArray())
                        ??throw new InvalidDataException("Player machine rewards do not fit inventory");
                    var rewards=new List<Cn115ExpertShopDisjointWire.Reward>();
                    foreach(var row in plan.NewItems)
                    {
                        if(!Cn115ExpertShopDisjointStore.ValidRewardTarget(row.Address,row.Item))throw new InvalidDataException("Native result requires current supported reward projection");
                        rewards.Add(new((ushort)row.Address.Slot,row.Item,BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(6))));
                    }
                    foreach(var row in plan.Updates)
                    {
                        if(!Cn115ExpertShopDisjointStore.ValidRewardTarget(row.Before.Address,row.Before.Item))throw new InvalidDataException("Native result requires current supported reward projection");
                        uint before=BinaryPrimitives.ReadUInt32LittleEndian(row.Before.State.AsSpan(6)),after=BinaryPrimitives.ReadUInt32LittleEndian(row.After.AsSpan(6));
                        rewards.Add(new((ushort)row.Before.Address.Slot,row.Before.Item,checked(after-before)));
                    }
                    string key="expert-disjoint:"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{state.Id}:{account}:{character}:{selection.Epoch}:{sequence}")));
                    void BeforeCommit(){ct.ThrowIfCancellationRequested();if(!Current())throw new OperationCanceledException("Expert service buyer changed");if(!ProviderCurrent())throw new InvalidDataException("Expert service provider/location changed");}
                    BeforeCommit();
                    var result=store.Execute(account,character,owner.Owner,binding.Provider.Owner,binding.Shop,key,plain,request,sources,plan,rewards,BeforeCommit);
                    response=result?.Response??Cn115ExpertShopDisjointWire.Failure();replay=result?.Replayed??false;
                    log.Write(ProtocolLogLevel.Info,"EXPERT-SERVICE",$"C235 status={(response[0]==1?"committed":"rejected")} entity={request.Entity} provider={binding.Provider.Character} sourceCount={sources.Length} rewardRows={rewards.Count} replay={replay} policy=ordinary-base",connection.ConnectionId);
                }
                catch(Exception ex)when(ex is SqliteException or InvalidDataException or ArgumentException or OverflowException)
                {
                    cache=ex is not SqliteException;response=Cn115ExpertShopDisjointWire.Failure();
                    log.Write(ProtocolLogLevel.Warn,"EXPERT-SERVICE",$"C235 gate={ex.GetType().Name} entity={request.Entity} sourceSpace={request.Space} count={request.Slots.Length}",connection.ConnectionId);
                }
                if(!Current())return;
                if(cache)state.Results[id]=new(hash,response,binding);
            }
            if(!await Send(connection,GamePacketCn115.Seal(Category,OpCode,Cn115PacketCipher.Transform(keys,OpCode,response,true)),Current,"CN115 player machine result"))return;
            if(response[0]==1 && inventory!=null && Current())
            {
                foreach(byte[] packet in inventory.BuildBags(connection,owned))
                    if(!await Send(connection,packet,Current,"CN115 player machine current inventory"))return;
                if(replay && Current())
                {
                    var current=lifecycle.Query(connection,request.Entity,characters);
                    byte[] refresh=current==null?Cn115ExpertShopWire.Failure():Cn115ExpertShopWire.QuerySuccess(current,request.Entity);
                    await Send(connection,GamePacketCn115.Seal(1,Cn115ExpertShopWire.Query,Cn115PacketCipher.Transform(keys,Cn115ExpertShopWire.Query,refresh,true)),Current,"CN115 player machine current shop");
                }
                if(binding!=null && binding.Target.Cn115KeyMaterial is {Length:334} providerKeys
                    && characters.Find(binding.Provider.Account,binding.Provider.Character) is { } providerCharacter)
                {
                    var token=Cn115TitleSync.CaptureSelection(binding.Target);
                    bool ProviderCurrent()=>!ct.IsCancellationRequested&&!binding.Target.Disconnected.IsCancellationRequested
                        && Cn115TitleSync.IsCurrentSelection(binding.Target,binding.Provider.Account,binding.Provider.Character,token)
                        && binding.Target.Session.State==SessionState.CharacterSelected
                        && ReferenceEquals(binding.Target.Cn115KeyMaterial,providerKeys);
                    if(ProviderCurrent()&&lifecycle.Snapshot(binding.Target) is { } current)
                    {
                        var body=Cn115ExpertJobInfoWire.BuildDirect((byte)current.Job,current.Level,current.Durability);
                        await Send(binding.Target,GamePacketCn115.Seal(0,Cn115ExpertJobInfoWire.OpCode,Cn115PacketCipher.Transform(providerKeys,Cn115ExpertJobInfoWire.OpCode,body,true)),ProviderCurrent,"CN115 service provider current machine");
                        if(ProviderCurrent())await Send(binding.Target,inventory.BuildBags(binding.Target,providerCharacter).First(),ProviderCurrent,"CN115 service provider current wallet");
                    }
                }
            }
        }
        catch(OperationCanceledException)when(!caller.IsCancellationRequested&&!Current()){}
        finally{if(acquired)state.Gate.Release();}
        bool Current()=>!ct.IsCancellationRequested&&Cn115TitleSync.IsCurrentSelection(connection,account,character,selection)
            && connection.Session.State==SessionState.CharacterSelected&&Cn115ExpertShopLifecycle.InTown(connection)
            && ReferenceEquals(connection.Session.Token,sessionToken)&&ReferenceEquals(connection.Cn115KeyMaterial,keys);
        async Task<bool> Send(GameConnectionState target,byte[] packet,Func<bool> guard,string description)
        {
            if(!guard())return false;
            if(target.Sink is IGuardedPacketSink guarded)return await guarded.SendGuardedAsync(packet,description,guard,ct).ConfigureAwait(false);
            if(!guard())return false;await target.Sink.SendAsync(packet,description,ct).ConfigureAwait(false);return true;
        }
    }
}
