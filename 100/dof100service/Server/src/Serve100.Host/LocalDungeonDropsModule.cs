using Serve100.Game;
using Serve100.Protocol;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Serve100.Host;

/// <summary>Included inside LocalRevivalModule's existing shared projection gate.</summary>
public static class LocalDungeonDropsModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,Action<GmPickupNotice>? picked=null)
    {
        foreach(var route in inner)
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:43})yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,43),new Handler(picked));
    }
    public static LocalDungeonWireDrop Wire(LocalDungeonGroundDrop drop)=>new(drop.ObjectKey,drop.SceneSlot,
        drop.Reward.Template?.TemplateId??drop.Reward.Artifact?.TemplateId??drop.Reward.Weiyang?.Template??0,drop.Reward.IsGold?drop.Reward.Gold:drop.Reward.ItemCount,
        drop.Reward.IsGold,drop.Reward.QualitySeed,drop.Reward.Durability)
        {IsStackable=drop.Reward.Template?.Kind==LocalItemKind.Stackable||drop.Reward.Weiyang is not null,Reinforcement=drop.Reward.Reinforcement,
            AmplificationType=LocalItemAmplificationRules.VisibleType(drop.Reward.AmplificationType),
            AmplificationValue=LocalItemAmplificationRules.VisibleValue(drop.Reward.AmplificationType,drop.Reward.AmplificationValue),
            ExpiresAt=drop.Reward.ExpiresAt is {} expiry?checked((int)expiry):null,
            Binding=drop.Reward.Template?.InitialSealed==true||drop.Reward.Artifact?.InitialSealed==true?(byte)1:(byte)0};
    private sealed class Handler(Action<GmPickupNotice>? picked) : IFrameHandler
    {
        // Once, at route construction. Prepare the two async entry points and
        // serialization contracts without executing a command or touching a save.
        static Handler()
        {
            var json=System.Text.Json.JsonSerializerOptions.Default;
            _=json.GetTypeInfo(typeof(LocalDungeonPickupReceiptInput));
            _=json.GetTypeInfo(typeof(LocalDungeonPickupReceiptResult));
            _=json.GetTypeInfo(typeof(LocalDungeonPickupSource));
            _=json.GetTypeInfo(typeof(LocalItemTemplate));
            _=json.GetTypeInfo(typeof(LocalItemAttributes));
            _=json.GetTypeInfo(typeof(LocalAssetGrantResult));
            Prepare(typeof(Handler).GetMethod(nameof(HandleAsync))!);
            Prepare(typeof(LocalDungeonPickupExecutor).GetMethod(nameof(LocalDungeonPickupExecutor.ExecuteAsync))!);
            static void Prepare(MethodInfo method)
            {
                RuntimeHelpers.PrepareMethod(method.MethodHandle);
                if(method.GetCustomAttribute<AsyncStateMachineAttribute>() is {} state)
                {
                    var map=state.StateMachineType.GetInterfaceMap(typeof(IAsyncStateMachine));
                    int move=Array.FindIndex(map.InterfaceMethods,m=>m.Name==nameof(IAsyncStateMachine.MoveNext));
                    RuntimeHelpers.PrepareMethod(map.TargetMethods[move].MethodHandle);
                }
            }
        }
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalDungeonDropPackets.ReadPickup(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalDungeonPickupCommand(dto.ObjectKey,dto.CompleteBody),token);
            var outcome=result.Outcome as LocalDungeonPickupOutcome??throw new ProtocolException("Unexpected ground pickup owner result");
            await context.RecordResultAsync("LocalDungeonPickup"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {
                outcome.Run.RunId,dto.ObjectKey,outcome.Reason,Revision=outcome.Account.Selected?.Revision,
                Template=outcome.Drop?.Reward.Template?.TemplateId??outcome.Drop?.Reward.Artifact?.TemplateId??outcome.Drop?.Reward.Weiyang?.Template,Gold=outcome.Drop?.Reward.Gold,Count=outcome.Drop?.Reward.ItemCount,
                Instance=outcome.Granted?.InstanceId??outcome.SpecialGranted?.InstanceId,Slot=outcome.Granted?.Slot??outcome.SpecialGranted?.Slot??outcome.WeiyangGranted?.Slot,UI="NOT_OBSERVED"
            }));
            if(outcome.Result==LocalDungeonPickupStatus.Rejected)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,43,packet.Sequence,
                    LocalDungeonDropPackets.PickupRejected()),token);
                return new("LocalDungeonPickupRejected",outcome.Reason);
            }
            if(outcome.Assets is not {} assets||outcome.Drop is not {} drop)
                throw new ProtocolException("Pickup omitted its committed asset projection");
            // Replays restore current inventory, never a historical row. A new
            // gold pickup changes only the absolute wallet row already in N14.
            var identities=outcome.GrantedRows.Select(row=>row.InstanceId).ToHashSet();
            LocalBagItemView[] updates=identities.Count==0?[]:LocalItemRules.All(assets).Where(row=>row.Location==0&&identities.Contains(row.InstanceId))
                .OrderBy(row=>row.Slot).Select(LocalAssetsModule.ItemView).ToArray();
            var packets=new List<(byte Class,ushort Opcode,byte[] Body)>{(1,43,LocalDungeonDropPackets.PickupAccepted())};
            // NOTI39 is an increment/ground feedback, not an absolute snapshot.
            // Once the native object is gone, its gold reader falls back to a
            // 19-byte absent-object branch. Do not replay a55-byte gold update.
            if(outcome.Result==LocalDungeonPickupStatus.Accepted)
            {
                // The native pickup acknowledgement reports the ordinary
                // category's first slot if a legacy committed stack remains
                // in a client quick position (3..8). The inventory delta
                // below still carries the committed real slot.
                ushort destination=outcome.Granted?.Slot??outcome.SpecialGranted?.Slot??outcome.WeiyangGranted?.Slot??outcome.RuneSlot??0;
                if(outcome.Granted is {} granted&&drop.Reward.Template is {Kind:LocalItemKind.Stackable,AccountCommonInventory:false} stackTemplate
                    &&granted.Slot<LocalItemRules.BagFirstSlot(stackTemplate))
                    destination=LocalItemRules.BagFirstSlot(stackTemplate);
                packets.Add((0,39,LocalDungeonDropPackets.PickupResult(Wire(drop),outcome.Account.Selected!.Id,destination)));
            }
            if(drop.Reward.Weiyang is null&&outcome.Talismans is null)
                packets.Add((0,14,LocalAssetsPackets.OrdinaryBagUpdate(drop.Reward.IsGold?checked((uint)assets.Gold):null,updates)));
            if(drop.Reward.Artifact is not null)
                packets.Add((0,13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,assets)));
            if(drop.Reward.Template is {} template&&LocalMedalInventory.Dedicated(template))
            {
                packets.Add((0,14,LocalMedalPackets.Inventory(assets.Items.Where(row=>row.Location==LocalMedalInventory.Location
                    &&identities.Contains(row.InstanceId)).Select(LocalAssetsModule.ItemView).ToArray())));
                packets.Add((0,13,LocalAssetsModule.MedalPacket(assets)));
            }
            if(!drop.Reward.IsGold||outcome.Result==LocalDungeonPickupStatus.Replay)
                packets.Add((0,13,LocalAssetsModule.BagPacket(assets)));
            if(outcome.Talismans is {} stones)
                packets.Add((0,13,LocalTalismanPackets.Inventory(stones.Rows.Where(x=>!x.Worn).OrderBy(x=>x.Slot)
                    .Select(x=>LocalTalismanPackets.Row(x.Slot,x.Template,x.Sockets.AsSpan())).ToArray())));
            if(outcome.WeiyangGranted is {} row)
                packets.Add((0,14,LocalWeiyangCraftPackets.Delta(row.List,[row.Core.ToArray()])));
            if(outcome.Result==LocalDungeonPickupStatus.Accepted&&picked is not null
                &&outcome.Account.Selected is {} pickedBy&&outcome.Run.Definition is {} pickedIn)
            {
                var reward=drop.Reward;
                uint itemId=reward.Template?.TemplateId??reward.Artifact?.TemplateId??reward.Weiyang?.Template??0;
                if(itemId!=0)
                {
                    uint quality=0;byte reinforcement=0;ushort durability=0;bool linkable=false;
                    if(reward.Template is not null&&outcome.GrantedRows.Length>0)
                    {
                        // 武器实例落在 assets.Weapons，防具/首饰/特殊装备落在 assets.Items；
                        // All() 两者都包含，避免武器拾取被判为不可链接而退回纯文本喇叭。
                        var granted=LocalItemRules.All(assets).FirstOrDefault(value=>value.InstanceId==outcome.GrantedRows[0].InstanceId);
                        if(granted is not null)
                        {
                            quality=granted.Attributes.QualitySeed;reinforcement=granted.Attributes.Reinforcement;
                            durability=granted.Attributes.Durability;linkable=true;
                        }
                    }
                    picked(new(outcome.Account.Account,pickedBy.Id,pickedBy.Name,itemId,pickedIn.Id,pickedIn.Difficulty,
                        quality,reinforcement,durability,linkable,$"{outcome.Run.RunId:N}:{drop.ObjectKey}"));
                }
            }
            var frames=packets.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            return new("LocalDungeonPickup"+outcome.Result,outcome.Reason);
        }
    }
}
