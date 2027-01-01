using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalDanjinTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Danjin EV615 free paid limited energy and storage replay",Shop);
        yield return("Danjin EV2636 C208 notebook and C1956 ten jars atomically",Classic);
        yield return("Danjin EV2636 C160 notebook bulk count, materials, ACK and replay",Bulk);
        yield return("Danjin EV389 EV312 progress login claim reset and mail",Journey);
    }
    private sealed class Unused:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>throw new InvalidOperationException("Danjin request fell through");
    }
    private static readonly ActivityFixture.Templates Items=new(_=>false);
    private static async Task<ActivityFixture> Create(params (uint Template,uint Count)[] grants)
    {
        var f=await ActivityFixture.New("danjin",(store,inner,clock)=>new LocalDanjinExecutor(store,Items,inner,clock,_=>0));
        if(grants.Length>0)
        {
            var after=LocalAssetsRules.PlanGrant(f.Account,f.Assets,grants.Select(x=>LocalGiftBoxRules.Grant(Items.Get(x.Template)!,x.Count,f.Time.Now)).ToArray());
            using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,after,default);
            write.Commit();await f.Reseed(write.ProposedAccount);
        }
        return f;
    }
    private static async Task Send(ActivityFixture f,ushort op,ushort sequence,byte[] body,string status="Changed")
    {
        var routes=LocalDanjinModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,680),new Unused()),
            new(new(TransportKind.Game,PacketDirection.ClientToServer,1,681),new Unused()),
            new(new(TransportKind.Game,PacketDirection.ClientToServer,1,160),new Unused()),..LocalSewingModule.Routes()]);
        var handler=routes.Single(r=>r.Key.Opcode==op).Value;
        var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,op,sequence,false,body,[]);
        f.Frames.Clear();
        var result=await handler.HandleAsync(packet,f.Context,default);
        Check.True(result.Outcome=="Danjin"+status,result.Outcome+" "+result.Detail);
        Check.Equal(status is "Changed" or "View"?1:0,(int)f.Frames[0].Body[0]);
    }
    private static Task Open(ActivityFixture f)=>Send(f,681,1,BitConverter.GetBytes(389),"View");
    private static LocalDanjinState Read(ActivityFixture f)=>LocalDanjinState.Read(f.Document("danjin"));
    private static async Task Shop()
    {
        await using var f=await Create((490026073,16));
        await Open(f);
        byte[] Jar(int i)=>new PacketWriter().I32(615).I32(1).I32(i).Bytes();
        await Send(f,680,2,Jar(0));
        var state=Read(f);
        Check.Equal(state.Day,state.FreeDay);
        Check.Equal(0,state.Paid);
        Check.Equal(28,f.Frames.Single(p=>p.Opcode==2134).Body.Length);
        await Send(f,680,2,Jar(0),"Replay");
        await Send(f,680,3,Jar(0),"Rejected");
        for(ushort n=4;n<9;n++)
        {
            f.Time.Now=f.Time.Now.AddSeconds(2);
            await Send(f,680,n,Jar(1));
        }
        Check.Equal(2,f.Frames.Count(p=>p.Opcode==680));
        Check.Equal(5,Read(f).Paid);
        Check.Equal(5,System.Numerics.BitOperations.PopCount(Read(f).Drawn[1]));
        Check.Equal(6u,f.Assets.Items.Single(x=>x.Template.TemplateId==490026073).Count);
        Check.Equal(7,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        await f.Reseed(f.Account);
        await Send(f,680,8,Jar(1),"Replay");
        Check.Equal(5,Read(f).Paid);
    }
    private static async Task Classic()
    {
        await using var f=await Create((490711013,1),(490711014,1),(490711015,9));
        ushort Slot(uint id)=>f.Assets.Items.Single(r=>r.Template.TemplateId==id).Slot;
        var body=new PacketWriter().U8(0).U16(Slot(490711014)).U16(Slot(490711013)).Bytes();
        await Send(f,208,2,body);
        Check.Equal(162,f.Frames[0].Body.Length);
        Check.Equal(490711015u,BitConverter.ToUInt32(f.Frames[0].Body,11));
        Check.True(!f.Assets.Items.Any(x=>x.Template.TemplateId is 490711013 or 490711014));
        var batch=new PacketWriter().Raw(new byte[13]).U8(1).U16(Slot(490711015)).U32(490711015).Bytes();
        await Send(f,1956,3,batch);
        Check.Equal(176,f.Frames[0].Body.Length);
        Check.Equal((byte)1,f.Frames[0].Body[6]);
        Check.Equal(20,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        Check.True(!f.Assets.Items.Any(x=>x.Template.TemplateId==490711015));
        await Send(f,1956,3,batch,"Replay");
        Check.Equal(20,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
    }
    private static async Task Bulk()
    {
        const uint notebook=LocalDanjinExecutor.Notebook,key=LocalDanjinExecutor.Key,jar=LocalDanjinExecutor.JarItem;
        await using var f=await Create((notebook,103),(key,103));
        ushort slot=f.Assets.Items.Single(x=>x.Template.TemplateId==notebook).Slot;
        byte[] Open(uint count)=>new PacketWriter().U16(slot).U32(count).Bytes();
        uint Total(uint id)=>(uint)f.Assets.Items.Where(x=>x.Template.TemplateId==id).Sum(x=>(long)x.Count);
        var before=f.Assets.Revision;
        await Send(f,160,1,Open(0),"Rejected");
        await Send(f,160,2,Open(101),"Rejected");
        await Send(f,160,3,[..Open(3),1,0],"Rejected");
        await Send(f,160,4,[..Open(3),0],"Rejected");
        Check.Bytes([0,2,0],f.Frames.Single().Body);
        Check.Equal(before,f.Assets.Revision);
        await Send(f,160,5,Open(3));
        Check.Equal(100u,Total(notebook));Check.Equal(100u,Total(key));Check.Equal(3u,Total(jar));
        Check.Bytes(new PacketWriter().U8(1).U8(0).U32(notebook).U16(slot).U32(3).U32(0).U16(1)
            .U32(jar).U32(3).U8(0).U8(1).Bytes(),f.Frames[0].Body);
        Check.Equal((ushort)13,f.Frames[1].Opcode);
        await Send(f,160,5,Open(3),"Replay");
        await Send(f,160,6,[..Open(100),0,0]);
        Check.Equal(0u,Total(notebook));Check.Equal(0u,Total(key));Check.Equal(103u,Total(jar));
        Check.Equal(100u,BitConverter.ToUInt32(f.Frames[0].Body,22));
        await f.Reseed(f.Account);
        await Send(f,160,6,[..Open(100),0,0],"Replay");
        Check.Equal(103u,Total(jar));Check.Equal(0,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        await using var shortKeys=await Create((notebook,8),(key,7));
        slot=shortKeys.Assets.Items.Single(x=>x.Template.TemplateId==notebook).Slot;
        before=shortKeys.Assets.Revision;
        await Send(shortKeys,160,7,Open(8),"Rejected");
        Check.Equal(before,shortKeys.Assets.Revision);
        Check.Equal(8u,shortKeys.Assets.Items.Single(x=>x.Template.TemplateId==notebook).Count);
        Check.Equal(7u,shortKeys.Assets.Items.Single(x=>x.Template.TemplateId==key).Count);
    }
    private static async Task Journey()
    {
        await using var f=await Create();
        await Open(f);
        Check.Equal(37,f.Frames.Single(p=>p.Opcode==1292).Body.Length);
        Check.Equal(78,f.Frames.Single(p=>p.Opcode==1785).Body.Length);
        byte[] Claim(int id,int slot)=>new PacketWriter().I32(id).I32(slot).Bytes();
        await Send(f,680,2,Claim(312,0));
        await Send(f,680,3,Claim(312,0),"Rejected");
        await Send(f,680,4,Claim(389,0));
        await Send(f,680,5,Claim(389,0),"Rejected");
        var state=Read(f);
        Check.Equal(50,state.Power);
        Check.Equal(1,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        state.Record([new(5,3),new(8,100),new(20,2),new(22,156),new(4,4),new(6)]);
        Check.Equal(3,state.Regular[3]);Check.Equal(2,state.Progress[9]);
        Check.Equal(156,state.Progress[5]);Check.Equal(4,state.Progress[11]);Check.Equal(1,state.Progress[10]);
        f.Time.Now=f.Time.Now.AddDays(1);
        await Open(f);
        await Send(f,680,6,Claim(312,0));
        Check.Equal(2,Read(f).Progress[0]);
        Check.Equal(80,Read(f).Power);
    }
}
