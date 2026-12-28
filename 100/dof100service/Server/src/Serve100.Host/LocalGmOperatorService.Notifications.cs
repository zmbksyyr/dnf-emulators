using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    private async ValueTask NotifyValueChangeAsync(LocalAccountSnapshot account,SessionCommand? intent)
    {
        if(account.Selected is not {Gameplay.Initialized:true} character)return;
        await NotifyCommittedAsync(account,async (context,ct)=>
        {
            ValueTask Send(ushort op,byte[] body)
                =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,0,body),ct);
            if(intent is LocalGmResetFatigueCommand or LocalGmWisdomSupplyCommand)
            {
                await Send(36,LocalEntryPackets.Fatigue(LocalEntryModule.View(character)));
                if(intent is LocalGmWisdomSupplyCommand&&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} bag)
                {
                    await Send(13,LocalAssetsModule.BagPacket(bag));
                    await LocalItemProtectionModule.ReplayLocksAsync(context,0,bag,ct);
                }
                return;
            }
            if(intent is LocalGmLevelGrantCommand or LocalGmExperienceGrantCommand)
            {
                await Send(37,LocalActorProjection.Experience(context,character));
                if(!InDungeon(context))
                {
                    var actor=LocalEntryModule.View(character);
                    await Send(2,LocalActorProjection.Mode0(context,actor));
                    await Send(2,LocalActorProjection.Mode1(context,actor,true));
                }
            }
            await LocalSkillsModule.ProjectAsync(context,0,character,ct);
        },CancellationToken.None,LocalGmLiveAccess.Ready);
    }

    private async ValueTask NotifyWalletChangeAsync(string account,ushort character,bool cera,bool gold)
    {
        // 点券全账号共享。即便修改的是另一个角色，也只向正在游戏中的角色推送它自己的余额。
        foreach(var (session,live) in WebOwners())
        {
            if(live.Account!=account||live.Selected is not {} playing)continue;
            if(!cera&&playing.Id!=character)continue;
            if(session.Snapshot.Get<LocalAssetsSnapshot>() is not {} assets||!assets.Current(live))continue;
            await NotifyCommittedAsync(live,async (context,ct)=>
            {
                if(gold&&playing.Id==character)
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,0,
                        LocalAssetsPackets.OrdinaryBagUpdate(checked((uint)assets.Gold),[])),ct);
                if(cera)
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,53,0,
                        LocalEntryPackets.AccountWallet(assets.Cera,assets.EventCera)),ct);
            },CancellationToken.None,LocalGmLiveAccess.Ready);
        }
    }

    // A failed projection never turns a durable grant into a failed operation.
    internal async ValueTask<bool> NotifyCommittedAsync(LocalAccountSnapshot expected,
        Func<RouteContext,CancellationToken,ValueTask> project,CancellationToken token,
        Func<SessionSnapshot,LocalAccountSnapshot,bool>? eligible=null)
    {
        if(route is null||expected.Selected is not {} selected||!_sessions.TryGetValue(expected.OwnerGuid,out var session))
            return false;
        bool Current()
        {
            var snapshot=session.Snapshot;
            return snapshot.Active&&snapshot.Get<LocalAccountSnapshot>() is {} account
                &&LocalEntryRules.Owns(account,session.Id,expected.Account)&&account.Epoch==expected.Epoch
                &&account.Phase==expected.Phase&&account.AssetRevision==expected.AssetRevision
                &&account.Selected?.Id==selected.Id&&account.Selected.Revision==selected.Revision
                &&(eligible is null||eligible(snapshot,account));
        }
        try
        {
            if(!Current()||route(session) is not {} context||!ReferenceEquals(context.Session,session))return false;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            ValueTask Send(byte[] raw,CancellationToken ct)
            {
                if(!Current())throw new LocalEntryLeaseException();
                return context.SendAsync(raw,ct);
            }
            await project(context with {SendAsync=Send},timeout.Token);
            return true;
        }
        catch(Exception error)
        {
            log.LogWarning(error,"GmCommittedNotificationFailed {Owner} {Epoch} {Character} {Revision}",
                session.Id,expected.Epoch,selected.Id,selected.Revision);
            return false;
        }
    }
}
