using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>创号/上线赠送，以及通关、中途放弃的记录和全服播报。用时取服务端从进图起的计时，不看客户端上报。</summary>
public sealed partial class LocalGmOperatorService
{
    internal static readonly string[] DifficultyNames=["普通级","冒险级","勇士级","王者级","地狱级"];
    public GmOperationsStore? Operations {get;init;}
    public Func<uint,string> DungeonName {get;init;}=id=>id.ToString();
    public Func<ushort,LocalGuildClearReward,CancellationToken,Task>? GuildClear {get;init;}
    public Func<LocalGuildService>? Guilds {get;init;}
    private readonly Channel<(SessionSnapshot Snapshot,uint? AbandonedMilliseconds,bool Raid)> clears=
        Channel.CreateUnbounded<(SessionSnapshot,uint?,bool)>(new(){SingleReader=true});
    private readonly HashSet<(Guid Session,ushort Character,long Campaign)> giftsChecked=[];
    private GmGiftCampaign[]? giftsCheckedFor;

    private void WatchClears(GameSession session)
    {
        if(Operations is null)return;
        session.Published=(before,after)=>
        {
            if(LocalGuildContributionRules.RaidCleared(before,after))clears.Writer.TryWrite((after,null,true));
            if(after.Get<LocalDungeonState>() is {DungeonCleared:true} run
                &&!(before.Get<LocalDungeonState>() is {DungeonCleared:true} prior&&prior.RunId==run.RunId))
                clears.Writer.TryWrite((after,null,false));
            else if(Abandoned(before,after) is {} left)
                clears.Writer.TryWrite((before,left.StartedAtTimestamp<=0?0:(uint)Math.Min(uint.MaxValue,
                    Stopwatch.GetElapsedTime(left.StartedAtTimestamp).TotalMilliseconds),false));
        };
    }
    /// <summary>打死过怪、没有通关就离开的那一局。保留进度可续局的，以及本来就没有通关标记的玩法不算。</summary>
    internal static LocalDungeonState? Abandoned(SessionSnapshot before,SessionSnapshot after)
    {
        if(before.Get<LocalDungeonState>() is not {DungeonCleared:false,TutorialScene:null,Definition:{} definition,DeadActors.Count:>0} run
            ||run.RunId==Guid.Empty||definition.Id==LocalLostLandRun.Dungeon||before.Get<LocalFateState>()?.RunId==run.RunId)return null;
        if(after.Get<LocalDungeonState>()?.RunId==run.RunId||after.Get<LocalBlackCrowState>()?.Parked?.RunId==run.RunId
            ||after.Get<LocalOculusState>()?.Scenes?.Parked?.RunId==run.RunId)return null;
        return run;
    }

    private async Task PumpClearsAsync(CancellationToken token)
    {
        // 组队时每个队员各自通关或离开，整队只记一条。
        var parties=new LocalPartyRunLog();
        await foreach(var (snapshot,abandoned,raid) in clears.Reader.ReadAllAsync(token))
        {
            try
            {
                if(snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} character} account)continue;
                if(raid)
                {
                    if(GuildClear is not null)await GuildClear(character.Id,new(0,LocalGuildContributionRules.Raid,0),token);
                    continue;
                }
                if(snapshot.Get<LocalDungeonState>() is not {Definition:{} definition} run)continue;
                if(abandoned is null&&GuildClear is not null)
                    await GuildClear(character.Id,LocalGuildContributionRules.Clear(run,character.Level),token);
                var now=DateTimeOffset.UtcNow;
                var online=_sessions.Values.Select(row=>row.Snapshot).Where(row=>row.Active&&row.Get<LocalAccountSnapshot>() is {Selected:not null})
                    .Select(row=>(Account:row.Get<LocalAccountSnapshot>()!,Run:row.Get<LocalDungeonState>()))
                    .Select(row=>(new GmClearMember(row.Account.Account,row.Account.Selected!.Id,row.Account.Selected.Name),row.Run)).ToArray();
                if(parties.Take(run,new(account.Account,character.Id,character.Name),abandoned is not null,online,now) is not {} members)continue;
                var announced=Operations!.ClearSettings().Announced(definition.Id,members);
                string name=DungeonName(definition.Id);
                var record=new GmClearRecord(0,now,account.Account,character.Id,character.Name,definition.Id,name,definition.Difficulty,
                    abandoned??run.ClearElapsedMilliseconds,members,announced.Length!=0,abandoned is not null);
                if(announced.Length!=0)await BroadcastAsync(ClearText(record,announced),token);
                Operations.AddClear(record);
                log.LogInformation("DungeonClearRecorded {Account} {Character} {Dungeon} {Difficulty} {ElapsedMilliseconds} {Members} {Broadcast} {Abandoned}",
                    record.Account,record.Character,record.Dungeon,record.Difficulty,record.ElapsedMilliseconds,members.Length,record.Broadcast,record.Abandoned);
            }
            catch(Exception error) when(error is not OperationCanceledException){log.LogWarning(error,"DungeonClearRecordFailed");}
        }
    }
    internal static string ClearText(GmClearRecord record,IEnumerable<GmClearMember> members)
    {
        var time=TimeSpan.FromMilliseconds(record.ElapsedMilliseconds);
        string spent=time.TotalHours>=1?$"{(int)time.TotalHours}小时{time.Minutes}分{time.Seconds}秒"
            :time.TotalMinutes>=1?$"{time.Minutes}分{time.Seconds}秒":$"{time.TotalSeconds:0.0}秒";
        string difficulty=record.Difficulty<DifficultyNames.Length?DifficultyNames[record.Difficulty]:"难度"+record.Difficulty;
        return $"{string.Join("、",members.Select(row=>row.Name))} {(record.Abandoned?"中途放弃":"通关")} {record.DungeonName}（{difficulty}），用时 {spent}";
    }
    /// <summary>在所有已进入角色的在线玩家的喇叭栏显示一条世界喇叭。</summary>
    private Task BroadcastAsync(string text,CancellationToken token)
        =>BroadcastWorldAsync(LocalMegaphonePackets.PlainNotice,LocalMegaphonePackets.System(text,LocalPartyWorld.TownChannelId),token);

    /// <summary>向所有已进入角色的在线玩家下发一条服务器通告，返回成功送达的连接数。</summary>
    internal async Task<int> BroadcastWorldAsync(ushort opcode,byte[] body,CancellationToken token)
    {
        byte[] packet=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,0,body);
        int sent=0;
        await Task.WhenAll(_sessions.Values.Where(session=>session.Snapshot.Active
            &&session.Snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.TownReady,Selected:not null}).Select(async session=>
        {
            if(route?.Invoke(session) is not {} context)return;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try{await context.SendAsync(packet,timeout.Token);Interlocked.Increment(ref sent);}
            catch(Exception error) when(!token.IsCancellationRequested){log.LogDebug(error,"WorldBroadcastSkipped {Session}",session.Id);}
        }));
        return sent;
    }

    /// <summary>向在线目标角色提交拾取奖励命令；成功后下发点券余额刷新。</summary>
    internal async Task<(string Status,string? Reason)> GrantPickupRewardAsync(LocalPickupRewardCommand command,CancellationToken token)
    {
        var session=_sessions.Values.FirstOrDefault(row=>row.Snapshot.Active
            &&row.Snapshot.Get<LocalAccountSnapshot>() is {} current
            &&LocalEntryRules.Owns(current,row.Id,command.Account)
            &&current.Account==command.Account&&current.Selected?.Id==command.Character);
        if(session is null)return ("Offline","角色不在线");
        var effect=await session.SubmitAsync(command,token);
        if(effect.Outcome is not LocalGmOutcome outcome)return ("Rejected","奖励命令未返回结果");
        if(outcome.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))
            return (outcome.Result.ToString(),outcome.Reason);
        if(outcome.Result==LocalGmStatus.Granted&&outcome.Assets is {} assets)
        {
            try
            {
                await NotifyCommittedAsync(outcome.Account,async (context,ct)=>
                {
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,53,0,
                        LocalEntryPackets.AccountWallet(assets.Cera,assets.EventCera)),ct);
                },token);
            }
            catch(Exception error) when(error is not OperationCanceledException)
            {
                log.LogDebug(error,"PickupRewardWalletNotifySkipped {Account}",command.Account);
            }
        }
        return (outcome.Result.ToString(),null);
    }

    private async Task PumpGiftsAsync(CancellationToken token)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(2));
        while(await timer.WaitForNextTickAsync(token))
            try{await DeliverGiftsAsync(token);await DeliverPendingCdksAsync(token);await DeliverGuildCraftsAsync(token);}
            catch(Exception error) when(!token.IsCancellationRequested){log.LogWarning(error,"GiftDeliveryRetry");}
    }
    /// <summary>公会大厅做好的时空石和药水，角色在城镇时用邮件发出；回执保证只发一次。</summary>
    internal async Task DeliverGuildCraftsAsync(CancellationToken token)
    {
        if(Guilds?.Invoke() is not {} guilds)return;
        foreach(var (actor,owner,craft) in await guilds.DeliveriesAsync(token))
        {
            if(_sessions.Values.FirstOrDefault(row=>MailReady(row.Snapshot)&&row.Snapshot.Get<LocalAccountSnapshot>() is {} current
                &&current.Account==owner&&current.Selected!.Id==actor&&LocalEntryRules.Owns(current,row.Id,owner)) is not {} session)continue;
            items!.PrepareGm(craft.Item);
            var outcome=(LocalGmOutcome)(await session.SubmitAsync(new LocalGiftMailCommand(owner,actor,"guild-craft:"+craft.Key,
                "公会大厅","制作完成，请查收。",0,[new(craft.Item,craft.Count)]),token)).Outcome!;
            log.LogInformation("GuildCraftMail {Character} {Item} {Count} {Status} {Reason}",actor,craft.Item,craft.Count,outcome.Result,outcome.Reason);
            if(outcome.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))continue;
            await guilds.DeliveredAsync(actor,craft.Key,token);
            await NotifyCommittedAsync(outcome.Account,(context,ct)=>LocalCommerceModule.ProjectMailboxAsync(context,0,outcome.Account,ct),token);
        }
    }
    internal async Task DeliverGiftsAsync(CancellationToken token)
    {
        var now=DateTimeOffset.UtcNow;
        var campaigns=Operations!.Campaigns();
        if(!ReferenceEquals(giftsCheckedFor,campaigns)){giftsCheckedFor=campaigns;giftsChecked.Clear();}
        giftsChecked.RemoveWhere(row=>!_sessions.ContainsKey(row.Session));
        var active=campaigns.Where(row=>row.Active(now)).ToArray();
        if(active.Length==0)return;
        foreach(var session in _sessions.Values.Where(row=>MailReady(row.Snapshot)))
        {
            var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
            var character=account.Selected!;
            if(!LocalEntryRules.Owns(account,session.Id,account.Account))continue;
            foreach(var campaign in active)
            try
            {
                var check=(session.Id,character.Id,campaign.Id);
                if(giftsChecked.Contains(check))continue;
                bool isNew=IsNew(campaign,account,character);
                var mail=isNew?campaign.NewMail:campaign.OldMail;
                string scope=campaign.PerAccount?"account:"+account.Account:"character:"+character.Id;
                if(!mail.Enabled||!Operations.ReserveClaim(new(campaign.Id,scope,account.Account,character.Id,character.Name,isNew,"","",now)))
                {giftsChecked.Add(check);continue;}
                try{foreach(var item in mail.Items)items!.PrepareGm(item.Template);}
                catch(Exception error) when(error is InvalidDataException or IOException)
                {Operations.FinishClaim(campaign.Id,scope,false,error.Message);giftsChecked.Add(check);continue;}
                var outcome=(await session.SubmitAsync(new LocalGiftMailCommand(account.Account,character.Id,$"{campaign.Id}:{scope}",
                    mail.Title,mail.Body,mail.Gold,[..mail.Items]),token)).Outcome as LocalGmOutcome
                    ??throw new InvalidDataException("赠送邮件未收到处理结果。");
                // 角色刚离开城镇或存档暂时写不进去，名额保留，下一轮继续。
                if(outcome.Result is LocalGmStatus.LeaseLost or LocalGmStatus.PersistenceFailure)continue;
                bool delivered=outcome.Result is LocalGmStatus.Granted or LocalGmStatus.Replay;
                Operations.FinishClaim(campaign.Id,scope,delivered,delivered?"":outcome.Reason??outcome.Status);
                giftsChecked.Add(check);
                log.LogInformation("GiftMailResult {Campaign} {Scope} {Character} {New} {Status} {Reason}",
                    campaign.Id,scope,character.Id,isNew,outcome.Result,outcome.Reason);
                if(outcome.Result==LocalGmStatus.Granted)
                    await NotifyCommittedAsync(outcome.Account,(context,ct)=>LocalCommerceModule.ProjectMailboxAsync(context,0,outcome.Account,ct),token);
            }
            // 一个玩家断线或存档忙，不影响其他人。
            catch(Exception error) when(!token.IsCancellationRequested)
            {log.LogWarning(error,"GiftDeliveryRetry {Campaign} {Character}",campaign.Id,character.Id);}
        }
    }
    internal static bool IsNew(GmGiftCampaign campaign,LocalAccountSnapshot account,LocalCharacter character)
        =>(campaign.PerAccount?account.Characters.Select(row=>row.Created).Append(character.Created).Min():character.Created)
            >=campaign.Starts.ToUnixTimeSeconds();
}
