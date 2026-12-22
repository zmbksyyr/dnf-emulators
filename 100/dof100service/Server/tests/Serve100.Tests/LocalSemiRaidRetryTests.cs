using System.Collections.Immutable;
using Serve100.Game;
using Fixture=Serve100.Tests.QuestCinematicTests.Fixture;

namespace Serve100.Tests;

internal static class LocalSemiRaidRetryTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("SemiRaid retry three admissions: delayed, rollback, one ticket, no counts credited",Delivery);
        yield return("SemiRaid retry rejects superseded, paid-out, expired and cross-week admissions",Qualification);
        yield return("SemiRaid retry full bag and mailbox wait, mail once with the original weekly expiry",Mail);
        yield return("SemiRaid retry same-day solo fatigue only after entry redemption and before the next charge",Fatigue);
    }
    private static readonly DateTimeOffset Start=new(2026,12,25,12,0,0,TimeSpan.FromHours(8));
    private static readonly DateTimeOffset Thursday=new(2026,12,31,6,0,0,TimeSpan.FromHours(8));
    private static readonly (int Gate,ushort Mode,uint Ticket,string Prefix)[] Jobs=
        [(LocalExileRules.Gate,6,10318001,"exile-entry"),(LocalEvildomWarRules.Gate,2,10310974,"evildom-entry"),
         (LocalBlackCrowRules.Gate,5,10319668,"crow-entry")];

    private sealed class Templates:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template)=>PotionTests.Template(template) with
            {FirstBagSlot=121,LastBagSlot=121,StackLimit=1,WeeklyDeletionDay=4,PvfGiftItem=true};
    }
    private static Task Save(Fixture f,LocalRewardReceipt receipt,ImmutableArray<LocalAssetGrant> items=default)
        =>Write(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],items.IsDefault?[]:items,new(),receipt));
    private static async Task Write(Fixture f,LocalAssetsSnapshot next,LocalCharacter? character=null)
    {
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character??f.Account.Selected!,next,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
    }
    private static async Task<LocalSemiRaidRetryCommand> Paid(Fixture f,int i,DateTimeOffset? time=null)
    {
        var job=Jobs[i];
        var start=time??Start;
        var period=LocalOculusEntryRules.Periods(start);
        var id=Guid.NewGuid();
        await Save(f,new($"{job.Prefix}:{period.Week}:{period.Day}:{id:N}",$"mode={job.Mode}","admitted"));
        var hold=new LocalSemiRaidCheckpoint(job.Gate,job.Mode,id,start.ToUnixTimeMilliseconds(),start.AddMinutes(1).ToUnixTimeMilliseconds(),
            f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,[],[],null);
        await hold.SaveAsync(f.Store,f.Account);
        await f.Reconnect(Guid.NewGuid());
        return hold.Retry(f.Account.Account);
    }
    private static async Task<LocalSemiRaidRetryOutcome> Send(Fixture f,LocalSemiRaidRetryCommand command,
        DateTimeOffset? at=null,bool rollback=false)
    {
        var context=f.Context();
        var modules=context.Snapshot.Modules!.SetItem(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town));
        var exec=new LocalSemiRaidRetryExecutor(f.Store,new Templates(),new FoundationExecutor(),()=>at??command.Disconnected.AddSeconds(300));
        var effect=await exec.ExecuteAsync(command,new(context.SessionId,new(true,0,null,modules)),default);
        using var pending=effect.Prepared;
        if(rollback)Check.True(pending is not null,((LocalSemiRaidRetryOutcome?)effect.Outcome)?.Reason??"No retry preparation");
        var outcome=(LocalSemiRaidRetryOutcome)((rollback?null:pending?.Commit())??pending?.Success??effect).Outcome!;
        if(!rollback&&outcome.Assets is {} assets){f.Account=outcome.Account;f.Assets=assets;}
        return outcome;
    }

    private static async Task Delivery()
    {
        for(int i=0;i<Jobs.Length;i++)
        {
            var f=await Fixture.Create("semi-retry-bag");
            var cmd=await Paid(f,i);
            var key=LocalSemiRaidRetryCommand.Key(cmd.Gate,cmd.Challenge);
            var fatigue=f.Account.Selected!.Gameplay.Progression.Fatigue;
            var counts=(LocalExileCounts.Read(f.Assets,Start),LocalEvildomWarAdmission.Read(f.Assets,Start),LocalBlackCrowCounts.Read(f.Assets,Start));
            await f.Reconnect(Guid.NewGuid());
            Check.Equal("Waiting",(await Send(f,cmd,cmd.Disconnected.AddMilliseconds(299999))).Reason);
            Check.Equal("Selection",(await Send(f,cmd with {Account="other"})).Reason);
            Check.Equal("Selection",(await Send(f,cmd with {CharacterId=999})).Reason);
            Check.Equal("Admission",(await Send(f,cmd with {Disconnected=cmd.Disconnected.AddMilliseconds(1)})).Reason);
            await Send(f,cmd,rollback:true);
            var saved=await f.Store.ReadAssetsAsync(f.Account,default);
            Check.True(!saved.Receipts.ContainsKey(key)&&saved.Items.All(x=>x.Template.TemplateId!=Jobs[i].Ticket));
            var first=await Send(f,cmd);
            Check.Equal("Delivered",first.Status);Check.Equal(0L,first.MailId);Check.Equal(Jobs[i].Ticket,first.Item);
            await f.Reconnect(Guid.NewGuid());
            Check.Equal("Already",(await Send(f,cmd)).Status);
            Check.Equal(fatigue,f.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal(counts,(LocalExileCounts.Read(f.Assets,Start),LocalEvildomWarAdmission.Read(f.Assets,Start),LocalBlackCrowCounts.Read(f.Assets,Start)));
            var ticket=f.Assets.Items.Single(x=>x.Template.TemplateId==first.Item);
            Check.Equal(1U,ticket.Count);Check.Equal(Thursday.ToUnixTimeSeconds(),ticket.Attributes.ExpiresAt);
            Check.Equal(ticket.InstanceId,f.Assets.Receipts[key].Grants.Single().InstanceId);
        }
    }

    private static async Task Qualification()
    {
        var f=await Fixture.Create("semi-retry-proof");
        for(int i=0;i<Jobs.Length;i++)
        {
            var cmd=await Paid(f,i);
            Check.True(cmd.Unsettled(f.Assets));
            Check.Equal("Rejected",(await Send(f,cmd with {Challenge=Guid.NewGuid()})).Status);
            Check.Equal("Period",(await Send(f,cmd with {Disconnected=Start.AddHours(2)})).Reason);
            Check.Equal("Period",(await Send(f,cmd,Thursday)).Reason);
            var id=cmd.Challenge.ToString("N");
            string reward=i switch{0=>$"exile-card:20261224:{id}",1=>$"evildom-war:{id}",_=>$"crow-card:20261224:20261225:{id}"};
            await Save(f,new(reward,"clear","paid"));
            Check.Equal("Admission",(await Send(f,cmd)).Reason);
            var fresh=await Paid(f,i);
            var next=await Paid(f,i);
            Check.Equal("Admission",(await Send(f,fresh)).Reason);
            string voucher=i switch
            {
                0=>$"exile-entry-ticket:20261224:20261225:{id}",
                1=>"evildom-credit:evildom-entry:20261224:20261225:"+next.Challenge.ToString("N"),
                _=>$"crow-restore:10319669:20261224:20261225:{id}:1"
            };
            await Save(f,new(voucher,"ticket","restored"));
            Check.Equal("Admission",(await Send(f,next)).Reason);
            var resumed=await Paid(f,i);
            var hold=LocalSemiRaidCheckpoint.Pending(f.Account,f.Assets,resumed.Disconnected).Single(h=>h.Challenge==resumed.Challenge);
            await Save(f,new("resumed:"+hold.Key,"resume","resumed"));
            Check.Equal("Admission",(await Send(f,resumed)).Reason);
        }
        var boundary=await Paid(f,0,Thursday.AddMinutes(-5));
        Check.Equal("Period",(await Send(f,boundary)).Reason);
        Check.True(f.Assets.Items.All(x=>Jobs.All(j=>j.Ticket!=x.Template.TemplateId)));
    }

    private static async Task Mail()
    {
        var f=await Fixture.Create("semi-retry-mail");
        var cmd=await Paid(f,0);
        var key=LocalSemiRaidRetryCommand.Key(cmd.Gate,cmd.Challenge);
        await Save(f,new("semi-test-fill","test","ok"),[LocalGiftBoxRules.Grant(new Templates().Get(9001)!,1,Start)]);
        var c=f.Account.Selected!;
        var box=c.Gameplay.Mailbox;
        for(int i=0;i<100;i++)
            box=LocalMailboxRules.Deliver(c.Id,box,$"semi-test:{i}",new("test","mail","body",0,[]),(uint)Start.ToUnixTimeSeconds()).Next;
        await f.Save(c with {Gameplay=c.Gameplay with {Mailbox=box}});
        Check.Equal("MailboxFull",(await Send(f,cmd)).Reason);
        Check.True(!f.Assets.Receipts.ContainsKey(key));
        c=f.Account.Selected!;
        var freed=LocalMailboxRules.Change(c.Gameplay.Mailbox,[LocalMailboxRules.Project(box).AllowedMessages.First()],0);
        await f.Save(c with {Gameplay=c.Gameplay with {Mailbox=freed}});
        await Send(f,cmd,rollback:true);
        await f.Reconnect(Guid.NewGuid());
        Check.True(!f.Assets.Receipts.ContainsKey(key)&&!f.Account.Selected!.Gameplay.Mailbox.DeliveryReceipts.ContainsKey(key));
        var delivered=await Send(f,cmd);
        Check.Equal("Delivered",delivered.Status);Check.True(delivered.MailId>0);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal("Already",(await Send(f,cmd)).Status);
        var mail=f.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.MailId==delivered.MailId);
        var ticket=mail.Attachments.Single().Asset;
        Check.Equal(10318001u,ticket.Template.TemplateId);Check.Equal(Thursday.ToUnixTimeSeconds(),ticket.Attributes.ExpiresAt);
        Check.True(ticket.InstanceId!=Guid.Empty&&f.Assets.Items.All(x=>x.Template.TemplateId!=10318001));
        Check.True(f.Assets.Receipts[key].Grants.IsEmpty&&mail.DeliveryKey==key);
        var filler=f.Assets.Items.Single(x=>x.Template.TemplateId==9001);
        await Write(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[new(filler.InstanceId,1,filler)],[],new()));
        var claim=LocalMailboxRules.ClaimIntoInventory(f.Account,f.Assets,[mail.Attachments.Single().ClaimId]);
        c=f.Account.Selected!;
        await Write(f,claim.Assets,c with {Revision=c.Revision+1,Gameplay=c.Gameplay with {Mailbox=claim.Claim.Mailbox}});
        await f.Reconnect(Guid.NewGuid());
        var claimed=f.Assets.Items.Single(x=>x.Template.TemplateId==10318001);
        Check.Equal(ticket.InstanceId,claimed.InstanceId);Check.Equal(ticket.Attributes.ExpiresAt,claimed.Attributes.ExpiresAt);
        Check.Equal("Already",(await Send(f,cmd)).Status);
    }

    private static async Task Fatigue()
    {
        for(int i=0;i<Jobs.Length;i++)
        {
            var f=await Fixture.Create("semi-retry-credit");
            var cmd=await Paid(f,i);
            Check.Equal("Delivered",(await Send(f,cmd)).Status);
            bool Credit(DateTimeOffset day,ushort mode)=>LocalSemiRaidRetryCommand.Prepaid(f.Assets,cmd.Gate,mode,day);
            Check.True(!Credit(Start,cmd.Mode));
            var item=f.Assets.Items.Single(x=>x.Template.TemplateId==Jobs[i].Ticket);
            if(cmd.Gate==LocalBlackCrowRules.Gate)
            {
                await Write(f,LocalBlackCrowCounts.PlanTicket(f.Account,f.Assets,new(1,item.Slot,282),Start.AddMinutes(7)));
                var remaining=LocalBlackCrowCounts.Read(f.Assets,Start);
                Check.Equal(LocalBlackCrowCounts.DailyLimit,remaining.DailyRemaining);
                Check.Equal(LocalBlackCrowCounts.WeeklyLimit,remaining.WeeklyRemaining);
            }
            else
            {
                // No local exile consumer. Reproduce only the receipt contract from feature/exile-tickets.
                string key=i==0?$"exile-entry-ticket:20261224:20261225:{Guid.NewGuid():N}"
                    :$"evildom-credit:evildom-entry:20261224:20261225:{cmd.Challenge:N}";
                await Write(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[new(item.InstanceId,1,item)],[],new(),
                    new(key,$"item={item.Template.TemplateId}","restored")));
            }
            await f.Reconnect(Guid.NewGuid());
            Check.True(f.Assets.Items.All(x=>x.Template.TemplateId!=Jobs[i].Ticket));
            Check.Equal("Already",(await Send(f,cmd)).Status);
            Check.Equal(i!=1,Credit(Start,cmd.Mode));
            Check.True(!Credit(Start.AddDays(1),cmd.Mode)&&!Credit(Start,0));
            await Paid(f,i);
            Check.True(!Credit(Start,cmd.Mode));
        }
    }
}
