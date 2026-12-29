using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalSideEventsTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("EV601 pixel town build, production, trip, customer and claims",Town);
        yield return("EV2557 dock, cargo, fleet, expedition and claims across reset",Flight);
        yield return("EV2557 C507 supplies, replay and C21 port gates",Exchange);
        if(Program.ExternalFixtures.Length!=0)yield return("EV601 EV2557 PVF missions, chart and reward templates",Resources);
    }
    private static Task<ActivityFixture> Open(string name)=>ActivityFixture.New(name,(store,inner,time)=>
        new LocalSideEventsExecutor(store,store,new ActivityFixture.Templates(id=>id is 490020712 or 490022037),inner,time.GetUtcNow));
    private static async Task<LocalSideEventsOutcome> Refresh(ActivityFixture f,ushort op=120)
    {
        var response=(LocalSideEventsOutcome)(await f.Session.SubmitAsync(new LocalSideEventsCommand(op,0,[]))).Outcome!;
        Check.True(response.Ok,response.Reason??"");
        return response;
    }
    private static byte[] State(LocalSideEventsOutcome result,ushort op)=>result.Updates.Single(p=>p.Opcode==op).Body;
    private static async Task Send(ActivityFixture f,ushort seq,ushort op,bool ok,params int[] values)
    {
        f.Frames.Clear();
        byte[] body=values.SelectMany(BitConverter.GetBytes).ToArray();
        var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,op,seq,false,body,[]);
        Check.True(LocalSideEventsModule.Accepts(packet));
        Check.True(!LocalSideEventsModule.Accepts(packet with {Body=body[..^1]}));
        var reply=await LocalSideEventsModule.HandleAsync(packet,f.Context,default);
        Check.True(ok==(reply.Outcome=="LocalSideEventsApplied"),reply.Outcome+" "+reply.Detail);
        var ack=f.Frames.Single(p=>p.Opcode==op).Body;
        Check.Equal(ok?1:0,ack[0]);
        Check.Equal(ok?45:op==680?7:47,ack.Length);
        Check.Equal(values[0],BitConverter.ToInt32(ack,ok?1:3));
    }

    private static async Task Town()
    {
        await using var f=await Open("pixel-town");
        var town=State(await Refresh(f),1940);
        Check.Equal(0x34ec,town.Length);
        Check.Equal(500,BitConverter.ToInt32(town,8));
        Check.Equal(7,BitConverter.ToInt32(town,12));
        Check.Equal(0,BitConverter.ToInt32(town,0x343c));
        await Send(f,1,680,false,601,2,0);
        await Send(f,2,681,true,601,14,1);
        await Send(f,3,680,true,601,2,0);
        await Send(f,4,680,false,601,2,0);
        Check.Equal(490020712u,f.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments[0].Asset.Template.TemplateId);
        Check.Equal(45,f.Account.Selected.Gameplay.Mailbox.Mails.Single().Attachments[0].Asset.Location);
        await Send(f,5,681,false,601,1,20004,16,9);
        await Send(f,6,681,true,601,1,20004,7,9);
        await Send(f,7,681,true,601,11,500,1);
        await Send(f,7,681,false,601,11,500,1);
        await Send(f,8,681,false,601,11,500,10);
        await Send(f,9,681,false,601,7,30001,10000);
        await Send(f,10,681,true,601,13,10000,100);
        await Send(f,11,681,true,601,7,30001,10000);
        await Send(f,12,680,true,601,2,1);
        f.Time.Now=f.Time.Now.AddSeconds(10);
        var visitor=State(await Refresh(f,1715),1941);
        Check.Equal(24,visitor.Length);
        Check.Equal(1,BitConverter.ToInt32(visitor));
        town=State(await Refresh(f),1940);
        Check.Equal(8,BitConverter.ToInt32(town,12));
        Check.Equal(100,BitConverter.ToInt32(town,0xe24+8));
        Check.Equal(153,BitConverter.ToInt32(town,0xe24+12));
        Check.Equal(1,BitConverter.ToInt32(town,0x343c+16));
        Check.Equal(2,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        var raw=await f.Store.ReadSideEventsAsync(f.Account,default);
        Check.Equal(raw!,f.Document("pixel_airship")!);
    }

    private static async Task Flight()
    {
        await using var f=await Open("airship");
        var sky=State(await Refresh(f),2072);
        Check.Equal(0x2139,sky.Length);
        Check.Equal(301,BitConverter.ToInt32(sky,8));
        Check.Equal(1000,BitConverter.ToInt32(sky,0x2c));
        Check.Equal(205,BitConverter.ToInt32(sky,0x58));
        Check.Equal(1,BitConverter.ToInt32(sky,0x4d4));
        await Send(f,1,680,true,2557,1);
        await Send(f,2,680,false,2557,1);
        await Send(f,3,680,false,2557,38);
        Check.Equal(20u,f.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments[0].Asset.Count);
        Check.Equal(45,f.Account.Selected.Gameplay.Mailbox.Mails.Single().Attachments[0].Asset.Location);
        await Send(f,4,681,false,2557,13);
        await Send(f,5,681,false,2557,4,0,0,-1,-1,-1);
        await Send(f,6,681,true,2557,4,0,-1,-1,-1,-1);
        Check.Equal(208,f.Frames.Single(p=>p.Opcode==2073).Body.Length);
        await Send(f,7,681,false,2557,7,17);
        await Send(f,8,681,true,2557,7,1);
        var cargo=f.Frames.Single(p=>p.Opcode==2075).Body;
        Check.Equal(1092,cargo.Length);
        Check.Equal(800,BitConverter.ToInt32(cargo,0x2c));
        Check.Equal(1,BitConverter.ToInt32(cargo,68));
        await Send(f,8,681,false,2557,7,1);
        await Send(f,9,681,true,2557,5,0);
        await Send(f,10,681,false,2557,5,0);
        await Send(f,11,681,true,2557,13);
        await Send(f,12,681,false,2557,7,1);
        await Send(f,13,681,false,2557,14,30,30,1,2);
        await Send(f,14,681,true,2557,21,10,13);
        sky=State(await Refresh(f),2072);
        Check.Equal(10,BitConverter.ToInt32(sky,0x18));
        Check.Equal(13,BitConverter.ToInt32(sky,0x1c));
        var raw=await f.Store.ReadSideEventsAsync(f.Account,default);
        var updated=LocalSideEvents.RecommendedClear(raw,5,f.Time.Now);
        await f.Store.SaveSideEventsAsync(f.Account,raw,updated,default);
        await Send(f,15,680,true,2557,5);
        await Send(f,16,680,false,2557,6);
        f.Time.Now=f.Time.Now.AddDays(1);
        await Send(f,17,680,false,2557,1);
        await Send(f,18,680,true,2557,1);
        Check.Equal(3,f.Account.Selected.Gameplay.Mailbox.Mails.Length);
        using var saved=JsonDocument.Parse(f.Document("pixel_airship")!);
        Check.Equal(1,saved.RootElement.GetProperty("Air2557").GetProperty("Formations").GetInt32());
    }

    private static async Task Exchange()
    {
        await using var f=await Open("airship-supply");
        await Refresh(f);
        var templates=new ActivityFixture.Templates(_=>false);
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [LocalGiftBoxRules.Grant(templates.Get(490022061)!,2,f.Time.Now),LocalGiftBoxRules.Grant(templates.Get(490022039)!,1,f.Time.Now)],new());
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {
            write.Commit();
            await f.Reseed(write.ProposedAccount);
        }
        async Task Use(uint id,ushort sequence,bool ok)
        {
            var row=f.Assets.Items.Single(i=>i.Template.TemplateId==id);
            var body=new PacketWriter(19).U16(row.Slot).U8(0).U32(0).U32(1).U32(0).U32(0).Bytes();
            var effect=await f.Session.SubmitAsync(new LocalSideEventsCommand(507,sequence,body,Supply:id,Instance:row.InstanceId));
            var reply=(LocalSideEventsOutcome)effect.Outcome!;
            Check.True(reply.Ok==ok,reply.Reason??"");
        }
        await Use(490022061,1,true);
        await Use(490022061,1,false);
        await Use(490022039,2,false);
        Check.Equal(1u,f.Assets.Items.Single(i=>i.Template.TemplateId==490022061).Count);
        Check.Equal(1u,f.Assets.Items.Single(i=>i.Template.TemplateId==490022039).Count);
        Check.Equal(1100,BitConverter.ToInt32(State(await Refresh(f),2072),0x2c));
        var actor=f.Account.Selected! with {Town=38,Area=1};
        var shop=new LocalNpcBuyCommand(3,490022049,1,400001263,400000189);
        var raw=await f.Store.ReadSideEventsAsync(f.Account,default);
        LocalSideEvents.RequireShop(actor,shop,raw);
        Check.Throws<InvalidDataException>(()=>LocalSideEvents.RequireShop(actor,shop with {Npc=400001249},raw));
        Check.Throws<InvalidDataException>(()=>LocalSideEvents.RequireShop(actor,shop with {Npc=400001249,Shop=400000187},raw));
        Check.Throws<InvalidDataException>(()=>LocalSideEvents.RequireShop(actor with {Area=0},shop,raw));
        LocalSideEvents.RequireShop(actor,new(4,490020766,1,400001218,400000158),raw);
    }

    private static Task Resources()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"),stableSource:true);
        string flight=pvf.ReadText("live/event/chn/2021/0617_flyingshipstory/mission.evt",130000);
        string pixel=pvf.ReadText("event/chn_event/210311_bitandfigther/bitandfightereventinfo.evt",130000);
        Check.True(flight.Contains("490022037")&&pixel.Contains("490020712"));
        var templates=new LocalPvfItemTemplates(pvf);
        foreach(uint id in LocalSideEvents.RewardTemplates)
        {
            templates.PrepareGm(id);
            var template=templates.Get(id);
            Check.True(template!=null,id.ToString());
            var grant=LocalGiftBoxRules.Grant(template!,id==490020712?100u:id==490022037?300u:1u,DateTimeOffset.UtcNow);
            Check.True(grant.Attributes.ExpiresAt is null||grant.Attributes.ExpiresAt>DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            Check.True(grant.Count<=template!.StackLimit,id.ToString());
        }
        return Task.CompletedTask;
    }
}
