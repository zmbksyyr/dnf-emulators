using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalTradeTests
{
    private static async Task UpgradeRoomGift(bool craft)
    {
        string root=Path.Combine(Program.Work,"live-gift-"+Guid.NewGuid().ToString("N")),path=Path.Combine(root,"players.sqlite3");
        var policy=new Policy();var store=SqliteStateStore.OpenPlayers(path,root,policy);
        await store.InitializeLocalEntryAsync(default);
        var templates=new EquipmentCraftTests.Templates();
        var prices=new EquipmentCraftTests.Catalog(38);
        prices.Cost=prices.Cost with {MaterialId=3037,MaterialCount=4,Gold=100,FailureWeight=0};
        await Seed(store,"gifthost",craft,3037,craft?templates.Get(EquipmentCraftTests.Weapon):null);
        await Seed(store,"giftdonor",true,3037);
        await using var master=new GameSession(8,new LocalEquipmentCraftExecutor(store,prices,templates,
            new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates())),()=>99999)){Account="gifthost"};
        await using var donor=Session(store,"giftdonor");
        var host=await Login(master);var viewer=await Login(donor);
        var cube=Assets(donor).Items.Single();
        Check.True(cube.Slot==367&&LocalSharedMaterialRules.IsShared(cube));
        var hostAssets=Assets(master);
        var catalog=LocalChannelCatalog.Read(Path.Combine(Program.Root,"Data","channel_info.etc"),publishAll:true);
        await using var world=new LocalPartyWorld(new LocalPartyOptions{EnableUdp=false},new ServerOptions(),NullLogger.Instance,catalog)
            {TradePolicy=policy,TradeStore=store};
        var routes=LocalPartyWorldModule.Routes(LocalEquipmentCraftModule.Routes(world:world),world)
            .ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        var frames=new List<(GameSession Target,WirePacket Packet)>();
        RouteContext Context(GameSession target)=>new(target,(raw,_)=>
        {
            frames.Add((target,PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){ChannelId=34};
        foreach(var (session,c) in new[]{(master,host),(donor,viewer)})
        {
            await world.RegisterAsync(session,Context(session).SendAsync,null,34,session.Account,c.Id,default);
            var view=new LocalCharacterView(c.Id,c.Name,c.Job,c.Level,0,1,new byte[92],true,38,0,450,234,5,3){Channel=34};
            await world.EnterTownAsync(session,view,LocalEntryPackets.Mode0(view),default);
        }
        ushort sequence=0;
        async Task<byte[]> Send(GameSession who,ushort op,byte[] body,bool replay=false)
        {
            frames.Clear();
            if(!replay)sequence++;
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,sequence,body);
            var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
            await routes[op].HandleAsync(packet,Context(who),default);
            return frames.Single(f=>f.Target==who&&f.Packet.Class==1&&f.Packet.Opcode==op&&f.Packet.Sequence==sequence).Packet.Body;
        }
        IEnumerable<byte[]> Notices(GameSession who,ushort op)=>frames
            .Where(f=>f.Target==who&&f.Packet.Class==0&&f.Packet.Opcode==op).Select(f=>f.Packet.Body);
        static byte[] Entries(params (uint Item,uint Count)[] rows)
        {
            var writer=new PacketWriter().U8((byte)rows.Length);
            foreach(var (item,count) in rows)writer.U32(item).U32(count);
            return writer.Bytes();
        }
        byte[] Totals(uint gold,uint cubes)=>new PacketWriter().U16(host.Id).Raw(Entries((0,gold),(3037,cubes))).Bytes();
        async Task Reject(GameSession who,byte[] request,bool outside=false)
        {
            var a=Assets(master);var b=Assets(donor);
            var ack=await Send(who,572,request);
            if(outside)Check.Bytes([0,3,0],ack);else Check.Equal((byte)0,ack[0]);
            Check.True(frames.All(f=>f.Packet.Class!=0||f.Packet.Opcode is not (14 or 501 or 502)));
            Check.True(LocalItemRules.SameAssets(a,Assets(master))&&LocalItemRules.SameAssets(b,Assets(donor)));
        }
        async Task Donate(uint gold,uint cubes,uint totalGold,uint totalCubes)
        {
            var entries=new List<(uint Item,uint Count)>();
            if(gold!=0)entries.Add((0,gold));
            if(cubes!=0)entries.Add((3037,cubes));
            var request=Entries([..entries]);
            var before=Assets(donor);
            Check.Bytes([1],await Send(donor,572,request));
            // 赠礼可在房内用于强化，主播不直接获得金币或物品。
            Check.True(LocalItemRules.SameAssets(hostAssets,Assets(master))&&!Notices(master,14).Any());
            var after=Assets(donor);
            Check.True(after.Current(donor.Snapshot.Get<LocalAccountSnapshot>()!));
            Check.Equal(before.Revision+1,after.Revision);
            Check.Equal(before.AccountRevision+(cubes==0?0:1),after.AccountRevision);
            Check.Equal(1000L-totalGold,after.Gold);
            var stack=after.Items.SingleOrDefault();
            Check.Equal(10u-totalCubes,stack?.Count??0u);
            if(stack!=null)Check.True(stack.Slot==367&&stack.Template.TemplateId==3037&&stack.InstanceId==cube.InstanceId);
            Check.Bytes(LocalAssetsPackets.OrdinaryBagDelta(gold==0?null:(uint)after.Gold,
                cubes!=0&&stack!=null?[LocalAssetsModule.ItemView(stack)]:[],cubes!=0&&stack==null?[367]:[]),Notices(donor,14).Single());
            foreach(var side in new[]{master,donor})
            {
                var gifts=Notices(side,501).ToArray();
                Check.Equal(entries.Count,gifts.Length);
                for(int i=0;i<gifts.Length;i++)
                    Check.Bytes(new PacketWriter().U16(host.Id).Block("giftdonor"u8).U32(entries[i].Item).U32(entries[i].Count).Bytes(),gifts[i]);
                Check.Bytes(Totals(totalGold,totalCubes),Notices(side,502).Single());
            }
            await Send(donor,572,request,replay:true);
            Check.True(LocalItemRules.SameAssets(hostAssets,Assets(master))&&LocalItemRules.SameAssets(after,Assets(donor)));
            Check.True(!Notices(master,501).Any()&&!Notices(donor,501).Any());
        }
        var join=new PacketWriter().U16(host.Id).U16(host.Id).Bytes();
        var create=new PacketWriter().U16(450).U16(234).U8(0).Bytes();
        Check.Bytes([1],await Send(master,568,create));
        await Reject(donor,Entries((0,1)),outside:true);
        await Reject(master,Entries((0,1)),outside:true);
        Check.Bytes([1],await Send(donor,570,join));
        Check.Bytes(Totals(0,0),Notices(donor,502).Single());
        Check.True(new LocalUpgradeFunds(5_000_000,1000).ValidGift);
        Check.True(!new LocalUpgradeFunds(5_000_001,1).ValidGift&&!new LocalUpgradeFunds(1,1001).ValidGift);
        if(craft)
        {
            await Donate(150,6,150,6);
            var donated=Assets(donor);
            var weapon=LocalItemRules.All(hostAssets).Single(row=>row.Template.TemplateId==EquipmentCraftTests.Weapon);
            var display=new PacketWriter().U32(weapon.Template.TemplateId).U16(weapon.Slot).Bytes();
            void CheckPreview(byte level)
            {
                var row=LocalItemRules.All(Assets(master)).Single(item=>item.InstanceId==weapon.InstanceId);
                var body=Notices(donor,14).Single();
                Check.Bytes([30,1,0,..ItemCore.Widen(LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(row) with {Slot=0}))],body);
                Check.Equal(level,body[13]);
                Check.True(!Notices(master,14).Any()&&LocalItemRules.SameAssets(donated,Assets(donor)));
            }
            byte[] Upgrade(ushort npc)=>new PacketWriter().U8(0).U8(0).U16(weapon.Slot).U32(weapon.Template.TemplateId)
                .U16(367).U16(65535).U32(0).U16(npc).U16(65535).Bytes();
            Check.Bytes([1],await Send(master,580,display));
            Check.True(Notices(donor,504).Any());
            CheckPreview(0);
            Check.Bytes([1],await Send(master,581,[]));
            Check.Equal((byte)0,(await Send(master,80,Upgrade(2)))[0]);
            Check.True(LocalItemRules.SameAssets(hostAssets,Assets(master))&&!Notices(donor,498).Any());
            Check.Bytes([1],await Send(donor,571,[]));
            Check.Bytes([1],await Send(donor,570,join));
            Check.Bytes(Totals(150,6),Notices(donor,502).Single());
            CheckPreview(0);

            async Task UpgradeOnce(byte level,long gold,uint cubes,uint roomGold,uint roomCubes)
            {
                Check.Bytes([1],await Send(master,581,[]));
                Check.True(Notices(donor,505).Any());
                var ack=await Send(master,80,Upgrade(1));
                Check.Equal((byte)1,ack[0]);
                var after=Assets(master);
                Check.Equal(gold,after.Gold);
                Check.Equal(cubes,after.Items.Single(row=>row.Slot==367).Count);
                Check.Equal(level,LocalItemRules.All(after).Single(row=>row.InstanceId==weapon.InstanceId).Attributes.Reinforcement);
                Check.True(LocalItemRules.SameAssets(donated,Assets(donor)));
                foreach(var side in new[]{master,donor})
                {
                    Check.Bytes(Totals(roomGold,roomCubes),Notices(side,502).Single());
                    Check.True(Notices(side,498).Any());
                }
                Check.Bytes(ack,await Send(master,80,Upgrade(1),replay:true));
                Check.True(LocalItemRules.SameAssets(after,Assets(master)));
                Check.True(frames.All(f=>f.Packet.Class!=0||f.Packet.Opcode is not (498 or 502)));
            }
            // 每次耗费 100 金币和 4 个无色。第一次由捐赠全部覆盖，第二次只扣主播差额。
            await UpgradeOnce(1,1000,10,50,2);
            await UpgradeOnce(2,950,8,0,0);
            Check.Bytes([1],await Send(donor,571,[]));
            Check.Bytes([1],await Send(donor,570,join));
            Check.Bytes(Totals(0,0),Notices(donor,502).Single());
            CheckPreview(2);
            return;
        }
        await Reject(donor,Entries());
        await Reject(donor,Entries((110,1)));
        await Reject(donor,Entries((0,0)));
        await Reject(donor,Entries((0,1),(0,2)));
        await Reject(donor,Entries((0,1),(3037,11)));
        await Reject(donor,Entries((0,1001),(3037,1)));
        await Donate(100,0,100,0);
        await Donate(0,3,100,3);
        await Donate(50,7,150,10);
        Check.Bytes([1],await Send(donor,571,[]));
        Check.Bytes(Totals(0,0),Notices(donor,502).Single());
        Check.True(!Notices(master,502).Any());
        Check.Bytes([1],await Send(donor,570,join));
        Check.Bytes(Totals(150,10),Notices(donor,502).Single());
        Check.Bytes([1],await Send(master,569,[]));
        Check.Bytes(Totals(0,0),Notices(master,502).Single());
        Check.Bytes(Totals(0,0),Notices(donor,502).Single());
        await Reject(donor,Entries((0,1)),outside:true);
        Check.Bytes([1],await Send(master,568,create));
        Check.Bytes(Totals(0,0),Notices(master,502).Single());
        Check.Bytes([1],await Send(donor,570,join));
        Check.Bytes(Totals(0,0),Notices(donor,502).Single());
        Check.True(LocalItemRules.SameAssets(hostAssets,Assets(master)));
        foreach(var session in new[]{master,donor})
        {
            await world.DisconnectAsync(session,default);
            using var scope=LocalAccountContext.Use(session.Account);
            await store.ReleaseOwnerAsync(session.Id,default);
        }
        var cold=SqliteStateStore.OpenPlayers(path,root,policy);await cold.InitializeLocalEntryAsync(default);
        await using var left=Session(cold,master.Account);await using var right=Session(cold,donor.Account);
        await Login(left);await Login(right);
        Check.Equal(1000L,Assets(left).Gold);Check.Equal(850L,Assets(right).Gold);
        Check.True(Assets(left).Items.IsEmpty&&Assets(right).Items.IsEmpty);
    }
}
