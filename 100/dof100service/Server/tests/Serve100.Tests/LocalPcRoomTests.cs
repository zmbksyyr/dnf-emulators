using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalPcRoomTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("PC room daily login, rental box, EV228 time points, overnight and repeated claims",Flow);
    }
    private static async Task Flow()
    {
        LocalFestivalCalendar.Load("""{"PcRoomTier":1,"PcRoomFatigueBonus":10}""");
        try
        {
            await using var f=await ActivityFixture.New("pcroom",(store,inner,clock)=>
                new LocalPcRoomExecutor(store,new ActivityFixture.Templates(_=>false),inner,clock.GetUtcNow));
            var routes=LocalPcRoomModule.Routes([],f.Time).ToDictionary(row=>row.Key.Opcode,row=>row.Value);
            async Task Click(ushort op,byte[] body,string status)
            {
                f.Frames.Clear();
                var result=await routes[op].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,op,2,false,body,[]),f.Context,default);
                Check.True(result.Outcome=="LocalPcRoom"+status,result.Outcome+" "+result.Detail);
            }
            Check.Equal(10,LocalPcRoomRules.FatigueBonus);
            Check.Equal(20,LocalPcRoomRules.ExpPercent);
            Check.Equal(0,LocalPcRoomRules.ReachedQqStages(899));
            Check.Equal(6,LocalPcRoomRules.ReachedQqStages(7200));
            Check.Bytes([1,128,255,255,255,255,0,0,0,0],LocalPremiumPackets.Active([(128,uint.MaxValue)]));
            Check.Throws<ProtocolException>(()=>LocalPremiumPackets.Status(128,1));
            Check.Throws<ProtocolException>(()=>LocalPremiumPackets.Status(129,0));
            await Click(1542,[],"Saved");
            Check.True(f.Frames.All(x=>x.Opcode!=66));
            Check.Bytes([1],f.Frames.Single(x=>x.Opcode==1740).Body);
            Check.True(f.Assets.Items.Any(r=>r.Template.TemplateId==490007905));
            Check.Bytes([0,0,0,0,1],f.Frames.Single(x=>x.Opcode==1505).Body);
            await Click(1542,[],"Rejected");
            await Click(1629,[],"Saved");
            Check.True(f.Assets.Items.Any(r=>r.Template.TemplateId==490018656));
            await Click(1629,[],"Rejected");
            await Click(624,[1,255],"Invalid");
            f.Time.Now=f.Time.Now.AddSeconds(1799);
            await Click(624,[0,255],"Current");
            f.Time.Now=f.Time.Now.AddSeconds(1);
            // 实机选角顺序 C4 → C624 00 FF → C120。已达首档时也只能查询，不能预领。
            async Task Phase(LocalEntryPhase phase)
            {
                using var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=phase},false,default);
                write.Commit();
                await f.Reseed(write.Proposed);
            }
            foreach(var phase in new[]{LocalEntryPhase.Selected,LocalEntryPhase.TownLoading})
            {
                await Phase(phase);
                string? before=f.Document("pcroom_state");
                await Click(624,[0,255],"Current");
                Check.Equal(before!,f.Document("pcroom_state")!);
                Check.True(f.Account.Selected!.Gameplay.Mailbox.Mails.IsEmpty);
                Check.True(f.Frames.Any(x=>x.Opcode==948));
                await Click(1542,[],"Rejected");
            }
            await Phase(LocalEntryPhase.TownReady);
            await Click(624,[0,255],"Saved");
            Check.Equal(490014341u,f.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Template.TemplateId);
            Check.Bytes([44,1,0,0,2,0],f.Frames.Single(x=>x.Opcode==948).Body);
            await Click(624,[0,255],"Current");
            f.Time.Now=f.Time.Now.AddMinutes(90);
            await Click(624,[0,255],"Saved");
            Check.Equal(4,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
            f.Time.Now=new(2026,12,23,6,0,0,TimeSpan.FromHours(8));
            var next=await f.Store.ReadPcRoomAsync(f.Account,default);
            Check.True(next is {DailyMask:0,PeriodMask:0,Progress:4,Seconds:0,Login:false,Rental:false});
            f.Time.Now=f.Time.Now.AddMinutes(30);
            await Click(624,[0,255],"Saved");
            Check.Equal(6,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
            Check.Equal(2u,f.Account.Selected.Gameplay.Mailbox.Mails.SelectMany(m=>m.Attachments)
                .Single(a=>a.Asset.Template.TemplateId==490014347).Asset.Count);
            Check.True(await f.Store.ReadPcRoomAsync(f.Account,default) is {DailyMask:1,PeriodMask:1,Progress:5});
            LocalPcRoomRules.Load("""{"PcRoomTier":2}""");
            await Click(1629,[],"Rejected");
            await Click(1542,[],"Saved");
            Check.True(f.Assets.Items.Any(r=>r.Template.TemplateId==490007906));
            f.Time.Now=f.Time.Now.AddSeconds(30);
            LocalPcRoomRules.Load(null,f.Time.Now);
            await Click(624,[0,255],"Rejected");
            Check.Equal(0,LocalPcRoomRules.FatigueBonus);
            f.Time.Now=f.Time.Now.AddMinutes(10);
            LocalPcRoomRules.Load("""{"PcRoomTier":1}""",f.Time.Now);
            f.Time.Now=f.Time.Now.AddSeconds(40);
            Check.Equal(1870L,(await f.Store.ReadPcRoomAsync(f.Account,default)).Seconds);
            LocalPcRoomRules.Load(null,f.Time.Now);
            LocalPcRoomRules.Load("""{"PcRoomTier":1}""",f.Time.Now);
            Check.Equal(1870L,(await f.Store.ReadPcRoomAsync(f.Account,default)).Seconds);
        }
        finally{LocalFestivalCalendar.Load(null);}
    }
}
