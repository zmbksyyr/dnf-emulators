using System.Text.Json;

namespace Serve100.Game;

// These commands are issued only by the server's raid directory. A packet never supplies a snapshot.
public sealed record LocalRaidBind(uint Previous,LocalRaidState Team,ushort Character,bool Rejoin=false) : SessionCommand
{
    public bool FiendFieldOnly {get;init;}
    public bool ThroneOnly {get;init;}
}
public sealed record LocalRaidAdmission(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets);
public sealed record LocalRaidPark(uint Key,ushort Character) : SessionCommand
{
    public TaskCompletionSource<LocalRaidAdmission?> Ready {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<(LocalRaidAdmission Paid,LocalRaidState Team)?> Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
}
public sealed record LocalRaidCredit(LocalRaidState Team,uint Dungeon,ushort Winner,ushort Recipient,
    LocalRaidRewards? Rewards,DateTimeOffset At,int Elapsed,LocalClassicPrize? ClassicReward=null) : SessionCommand;
public static class LocalRaidTeam
{
    // 目录只共享战况。开团时确定个人刻印，阶段变化才按各自上限回满。
    internal static LocalRaidState ForMember(LocalRaidState team,LocalRaidState prior,LocalCharacter member)
    {
        if(!team.ValidOzma||!team.Guide.Normal)return team;
        bool joining=prior.Instance!=team.Instance||prior.Timer==null;
        var next=team with {SanityBonus=joining?member.Gameplay.OzmaPatterns?.SanityBonus??0:prior.SanityBonus};
        bool garden=team.Guide.GardenAt>=0&&team.Guide.GardenAt!=prior.Guide.GardenAt;
        return next with {Sanity=joining||garden||prior.Guide.Phase!=team.Guide.Phase?next.SanityLimit:prior.Sanity};
    }

    private static CommandEffect Reject()=>new("LocalRaid",new LocalRaidOutcome("Rejected"));
    public static async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,
        ILocalEntryStore store,LocalOzmaGuide? guide,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        var channel=context.Snapshot.Get<LocalChannelState>();
        var prior=context.Snapshot.Get<LocalRaidState>()??LocalRaidState.Empty;
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{} character}||!LocalEntryRules.Owns(account,context.SessionId)
            ||channel is not {Ready:true,Position:{} position,Kind:LocalChannelKind.Siroco or LocalChannelKind.Ozma or LocalChannelKind.Fiendwar or LocalChannelKind.Prey}
            ||!LocalRaid.Eligible(channel.Kind,character)||guide is null||store is not ILocalAssetsStore inventory)
        {
            if(command is LocalRaidPark refused)refused.Ready.TrySetResult(null);
            return Reject();
        }
        bool idle=context.Snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle}
            &&context.Snapshot.Get<LocalTownRecovery>()?.Current(account)!=true;
        if(command is LocalRaidBind bind)
        {
            var team=bind.Team;
            bool resumeGuide=bind is {Rejoin:true,Previous:0}&&team is {ValidOzma:true,ResumedGuide:true,Guide.Normal:false,
                Finished:false,Timer:{Running:true} timer}&&timer.Elapsed(guide.Time)<team.Limit;
            if(bind.Character!=character.Id||prior.Key!=bind.Previous||team.Key==0||team.Channel is not (45 or 50 or 67 or 76)&&!resumeGuide
                ||bind.Previous!=0&&team.Key!=prior.Key||bind.Previous==0&&!idle
                ||team.Timer!=null&&prior.Timer==null&&!bind.Rejoin
                ||prior.Instance!=Guid.Empty&&team.Instance!=prior.Instance)return Reject();
            if(bind.ThroneOnly)
            {
                if(prior is not {ValidOzma:true,Guide:{Normal:true,Phase:1,Finished:false},Timer.Running:true}
                    ||team.LastRun!=prior.LastRun||team.Instance!=prior.Instance)return Reject();
                var updated=prior with {Guide=prior.Guide with {ThroneDamage=team.Guide.ThroneDamage,
                    Battle=team.Guide.Battle,GardenBuff=team.Guide.GardenBuff}};
                return new("LocalRaid",new LocalRaidOutcome("Bound",character,prior.Key,updated,channel));
            }
            if(bind.FiendFieldOnly)
            {
                if(prior is not {ValidClassic:true,Classic:{Prey:false,Single:false},Timer.Running:true}
                    ||team.Classic is not {Prey:false,Single:false}||team.LastRun!=prior.LastRun
                    ||team.Instance!=prior.Instance)return Reject();
                return new("LocalRaid",new LocalRaidOutcome("Bound",character,prior.Key,prior with {Classic=team.Classic},channel));
            }
            var waiting=channel with {Position=LocalRaid.Waiting(channel.Kind),LastTransition=null};
            if(resumeGuide?!guide.SingleReady(account,waiting,team)
                :!guide.ClassicReady(account,waiting,team)&&!guide.NormalReady(account,waiting,team)&&!guide.SirocoReady(account,waiting,team))return Reject();
            if(bind.Previous==0&&!bind.Rejoin&&!LocalRaid.CanClear(team,await inventory.ReadAssetsAsync(account,token),guide.Time.GetUtcNow()))
                return Reject();
            // 漩涡结算按本人死亡次数评级，不能复制团长或其他通关者的计数。
            if(team.Channel==45)team=team with {GuideDeaths=prior.GuideDeaths};
            if(team.Timer!=null)team=ForMember(team,prior,character);
            return new("LocalRaid",new LocalRaidOutcome("Bound",character,team.Key,team,bind.Previous==0?waiting:channel));
        }
        if(command is LocalRaidPark park)
        {
            try
            {
                if(!idle||prior.Key!=park.Key||prior.Timer!=null||park.Character!=character.Id
                    ||!guide.ClassicReady(account,channel,prior)&&!guide.NormalReady(account,channel,prior)&&!guide.SirocoReady(account,channel,prior))return Reject();
                var bag=await inventory.ReadAssetsAsync(account,token);
                if(!bag.Current(account)||LocalRaid.Tickets(prior,bag,guide.Time.GetUtcNow()).Length==0)return Reject();
                park.Ready.TrySetResult(new(account,bag));
                if(await park.Release.Task.WaitAsync(token) is not {} result)return Reject();
                return new("LocalRaid",new LocalRaidOutcome("Starting",result.Paid.Account.Selected,prior.Key,ForMember(result.Team,prior,character),channel)
                    {Account=result.Paid.Account,Assets=result.Paid.Assets});
            }
            finally{park.Ready.TrySetResult(null);}
        }
        if(command is not LocalRaidCredit credit||prior.Key!=credit.Team.Key||prior.Instance!=credit.Team.Instance
            ||prior.Instance==Guid.Empty||credit.Team.LastRun==Guid.Empty||credit.Recipient!=character.Id||credit.Winner==character.Id
            ||prior.Timer==null||credit.Rewards!=null&&credit.Rewards.Dungeon!=credit.Dungeon
            ||!(credit.Team.Classic?.Cleared.Contains(credit.Dungeon)??(credit.Team.Siroco?.Cleared??credit.Team.Guide.Cleared).Contains(credit.Dungeon)))return Reject();
        var run=credit.Team.LastRun;
        var key=prior.ValidClassic?LocalClassicRewards.Key(run):prior.ValidSiroco?LocalSirocoRun.Key(run):LocalOzmaRun.Key(run);
        var before=await inventory.ReadAssetsAsync(account,token);
        string Weekly(int ordinal)=>prior.ValidSiroco?LocalSirocoRun.WeeklyKey(credit.At,ordinal):LocalOzmaRun.WeeklyKey(credit.At,ordinal);
        int ordinal=prior.ValidSiroco?LocalSirocoRun.NextWeeklyOrdinal(before,credit.At):LocalOzmaRun.NextWeeklyOrdinal(before,credit.At);
        string slot=Weekly(ordinal)+(credit.Team.Finished?"":":first");
        if(before.Receipts.ContainsKey(key))
            return new("LocalRaid",new LocalRaidOutcome("Credited",character,prior.Key));
        if(!LocalRaid.CanClear(prior,before,credit.At))return Reject();
        if(credit.Team.Classic is {} classic)
        {
            var (recipient,bag,award)=LocalClassicRewards.Credit(classic,credit.Dungeon,credit.ClassicReward,
                character,before,credit.At,credit.Elapsed,prior.Key,credit.Winner,
                classic.Finished?await inventory.ReadAbaddonHistoryAsync(account,token):[],credit.Team.PaidEntry);
            recipient=LocalTitleDungeon.RaidCleared(recipient,credit.Team,credit.Dungeon);
            var prepared=await inventory.PrepareGameplayChangeAsync(account,before,recipient,bag,token);
            try
            {
                LocalCommerceExecutor.ValidatePrepared(account,before,recipient,
                    LocalBattlePassGameplayProgress.Normalize(prepared,account,before,recipient,bag),prepared.ProposedAccount,prepared.ProposedAssets);
                if(idle&&classic is {Prey:false,Finished:true})
                    channel=channel with {Position=LocalRaid.Waiting(channel.Kind,classic.Single),LastTransition=null};
                var credited=classic.Prey?credit.Team:credit.Team with {GuideDeaths=prior.GuideDeaths};
                return new("LocalRaid",Prepared:new CreditWrite(prepared,credited,channel,award));
            }
            catch{prepared.Dispose();throw;}
        }
        var actor=character;long mail=0;
        if(credit.Rewards is {} rewards&&!before.Receipts.ContainsKey(slot))
        {
            var delivery=prior.ValidSiroco
                ?LocalMailboxRules.DeliverSiroco(character.Id,character.Gameplay.Mailbox,key,rewards,run,credit.At)
                :LocalMailboxRules.Deliver(character.Id,character.Gameplay.Mailbox,key,rewards.Plan(run),
                    checked((uint)credit.At.ToUnixTimeSeconds()));
            if(!delivery.Created)return Reject();
            actor=character with {Gameplay=character.Gameplay with {Mailbox=delivery.Next}};
            mail=delivery.MailId;
        }
        string input=JsonSerializer.Serialize(new{RunId=run,prior.Instance,Raid=prior.Key,CharacterId=character.Id,
            credit.Dungeon,credit.Winner,RewardHash=credit.Rewards?.ResourceHash});
        string output=JsonSerializer.Serialize(new{credit.Elapsed,MailId=mail,credit.Team.Finished});
        var receipts=before.Receipts.Add(key,new(key,input,output));
        if(mail!=0||credit.Team.Finished)receipts=receipts.Add(slot,new(slot,input,output));
        if(credit.Team.Finished)
        {
            string day=prior.ValidSiroco?LocalSirocoRun.DailyKey(credit.At):LocalOzmaRun.DailyKey(credit.At);
            receipts=receipts.Add(day,new(day,input,output));
        }
        var next=before with {Receipts=receipts};
        if(mail!=0&&credit.Team.Finished&&credit.Rewards?.TrophyPool is {} pool)
            next=pool.Credit(next,credit.Team.PaidEntry,credit.Dungeon,run,key,credit.At);
        actor=LocalTitleDungeon.RaidCleared(actor,credit.Team,credit.Dungeon);
        actor=LocalQuestsRules.AdvanceRaid(actor,credit.Team,credit.Dungeon);
        var write=await inventory.PrepareGameplayChangeAsync(account,before,actor,next,token);
        try
        {
            LocalCommerceExecutor.ValidatePrepared(account,before,actor,
                LocalBattlePassGameplayProgress.Normalize(write,account,before,actor,next),write.ProposedAccount,write.ProposedAssets);
            return new("LocalRaid",Prepared:new CreditWrite(write,ForMember(credit.Team,prior,character),channel,mail));
        }
        catch{write.Dispose();throw;}
    }
    private sealed class CreditWrite(IPreparedLocalAssetsWrite write,LocalRaidState team,LocalChannelState channel,long mail):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalRaid",new LocalRaidOutcome("Credited",write.ProposedAccount.Selected,team.Key,team,channel)
            {Account=write.ProposedAccount,Assets=write.ProposedAssets,SharedMail=mail});
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){return Reject();}
        }
        public void Dispose()=>write.Dispose();
    }
}
