using System.Buffers.Binary;
using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class TalismanTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Talisman requests keep native lengths and list 46 rows match the captured layout",Packets);
        yield return ("Talisman catalog loads every rune book item, box and workshop rule from the matched PVF",Catalog);
        yield return ("Talisman boxes, wear, sockets, workshop and C22 sales commit and roll back native instances",Flow);
    }

    private static Task Packets()
    {
        // 成品服 20261222-002751 列表 46 首行：槽 0、100400650、数量 1、孔位 03 01 02。
        var row=LocalTalismanPackets.Row(0,100400650,[0,0,3,1,2,0,0,0]);
        Check.True(row.Length==153&&row[6]==1&&row.AsSpan(108,14).SequenceEqual(Convert.FromHexString("0000000000000301020000000000")));
        var list=LocalTalismanPackets.Inventory([row]);
        Check.True(list.Length==156&&list[0]==46&&list[1]==1&&list[2]==0);
        Check.True(LocalTalismanPackets.Read(1652,[0x41,1]).Slots[0]==321);
        Check.True(LocalTalismanPackets.Read(1652,[0x41,1,0,0,0,0]).Slots[0]==321);
        Check.Throws<ProtocolException>(()=>LocalTalismanPackets.Read(1652,[0x41,1,0,9]));
        var retune=LocalTalismanPackets.Read(1818,Convert.FromHexString("2E718E40010000000055DE98001E009CFBFB050400"));
        Check.True(retune is {Op:LocalTalismanOp.Retune,Slots:[30],Template:100400028,ToolSlot:4});
        var body=new byte[48];body[15]=3;body[19]=2;body[23]=80;body[25]=81;body[27]=82;
        var compound=LocalTalismanPackets.Read(1650,body);
        Check.True(compound is {Rarity:2,Family:0,Mode:0,Tool:0,ToolSlot:null}&&compound.Slots.SequenceEqual(new ushort[]{80,81,82}));
        body[25]=80;
        Check.Throws<ProtocolException>(()=>LocalTalismanPackets.Read(1650,body));
        static byte[] Sale(byte container,ushort slot,uint count=1)=>new PacketWriter().U32(2).U32(15).U8(1)
            .U8(container).U16(slot).U32(count).U32((container+(uint)slot+count)*2).Bytes();
        foreach(ushort slot in new ushort[]{0,79,80,319})
            Check.Equal(slot,LocalCommercePackets.ReadSale(Sale(46,slot)).Rows.Single().Slot);
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadSale(Sale(46,320)));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadSale(Sale(3,34)));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadSale(Sale(46,80,2)));
        return Task.CompletedTask;
    }

    private static PvfResourceProvider Pvf()=>new(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));

    private static Task Catalog()
    {
        using var resources=Pvf();
        var catalog=new LocalTalismanCatalog(resources);
        var rules=catalog.Rules;
        Check.Equal(17688,rules.Count);
        Check.True(rules.Compound(0,0,2) is {Price:18000,UpgradeRate:3300,OwnRate:3000,Count:3});
        Check.True(rules.Compound(1,1,3) is {Price:64000,UpgradeRate:0,OwnRate:10000});
        Check.True(catalog.Box(490014161) is {} box&&rules.Draw(box) is not null);
        Check.True(catalog.Box(490015887) is null&&catalog.Box(100400650) is null);
        Check.True(rules.Find(100400650) is {Family:2,Rarity:2,Level:100}&&catalog.EquipmentRarity(100390336)==7);
        return Task.CompletedTask;
    }

    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand,IModuleOutcome
    {
        public string Status=>"Seed";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,LocalDungeonState.Empty];
    }
    private sealed class Bootstrap(ICommandExecutor executor):ICommandExecutor,IFrameHandler
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",seed)):executor.ExecuteAsync(command,context,token);
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult(packet.Opcode==143?"LocalEntryTownReady":"Ordinary"));
    }

    private static async Task Flow()
    {
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            await NativeFlow();
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static async Task NativeFlow()
    {
        const uint box=490014161,selectBox=490019755;
        using var resources=Pvf();
        var gifts=new LocalPvfGiftBoxCatalog(resources);
        gifts.Prepare([selectBox]);
        var items=new LocalPvfItemTemplates(resources);
        var catalog=items.Talismans;
        uint[] materials=[LocalTalismanRules.RefineShard,LocalTalismanRules.Retuner,LocalTalismanRules.NightDust,LocalTalismanRules.Cordierite,
            LocalTalismanRules.RuneCompounder,box,selectBox];
        foreach(uint id in materials)items.PrepareGm(id);
        LocalItemTemplate Template(uint id)=>items.GetGm(id)??throw new InvalidOperationException("Missing template "+id);
        var old=await LocalGmGameTests.New("talisman",weight:1000000);
        var path=Path.Combine(Program.Work,"talisman-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,old.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        int? draw=null;
        var shop=new LocalCommerceCatalog(resources);
        var commerce=new LocalCommerceExecutor(store,shop,items,new FoundationExecutor()){TalismanCatalog=catalog};
        var bootstrap=new Bootstrap(new LocalTalismanExecutor(store,catalog,commerce,random:n=>draw??Random.Shared.Next(n)));
        await using var session=new GameSession(4,bootstrap);
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        var next=LocalAssetMutations.PlanChange(account,before,[],
            materials.Select(id=>new LocalAssetGrant(Template(id),id switch
            {
                selectBox=>1u,LocalTalismanRules.RuneCompounder=>2u,LocalTalismanRules.Retuner=>3u,box=>4u,_=>400u
            },new(0,0))).ToImmutableArray(),new(Gold:1_000_000));
        var selected=account.Selected!;
        using(var save=await store.PrepareGameplayChangeAsync(account,before,selected with {Level=100,
            Gameplay=selected.Gameplay with {Progression=selected.Gameplay.Progression with {GrowType=1}}},next,default))
        {save.Commit();account=save.ProposedAccount;}
        var town=account.Selected! with {Town=92,Area=0,X=356,Y=335,Revision=account.Selected!.Revision+1};
        using(var move=await store.PrepareSaveAsync(account,account with {Selected=town,Characters=[town]},false,default))
        {move.Commit();account=move.Proposed;}
        await session.SubmitAsync(new Seed(account,await store.ReadAssetsAsync(account,default)));

        byte job=account.Selected!.Job;
        // 取本职业实际存在的模板：两枚不同技能的神器护石、同一技能的符文，以及三枚稀有符文。
        var book=resources.ReadText("etc/runebook.etc",1048576);
        var own=System.Text.RegularExpressions.Regex.Matches(book,@"\d{8,9}").Select(m=>catalog.Rules.Find(uint.Parse(m.Value)))
            .OfType<LocalRuneEntry>().Where(x=>x.Own(account.Selected!)&&x.Level<=100).ToArray();
        var stones=own.Where(x=>x is {Family:1,Rarity:3}).GroupBy(x=>x.Skill).Select(g=>g.First()).Take(2).ToArray();
        var runes=own.Where(x=>x is {Family:0,Rarity:2}).GroupBy(x=>(x.Skill,x.Camp)).Select(g=>g.First()).Take(5).ToArray();
        Check.True(stones.Length==2&&runes.Length==5,$"Job {job} has {stones.Length} stones and {runes.Length} runes");

        void Sql(string sql)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadWrite,
                Pooling=false,ForeignKeys=true}.ToString());db.Open();
            using var cmd=db.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();
        }
        void Add(int slot,uint template,string sockets)=>Sql($"""
            INSERT INTO native_item(character_id,list,slot,template,data,durability) SELECT native_id,46,{slot},{template},1,0 FROM s9a1_roster;
            INSERT INTO native_talisman_instance(character_id,list,slot,template,instance,sockets)
            SELECT native_id,46,{slot},{template},'46-{slot}',X'{sockets}' FROM s9a1_roster;
            DELETE FROM s9a1_pending;
            """);
        Add(0,stones[0].Template,"0000030102000000");
        Add(4,stones[1].Template,"0000010203000000");
        for(int i=0;i<5;i++)Add(80+i*2,runes[i].Template,"0000000000000000");

        var routes=LocalTalismanModule.Routes(new ushort[]{19,20,27,44,143,160,777}.Select(op=>new KeyValuePair<RouteKey,IFrameHandler>(
            new(TransportKind.Game,PacketDirection.ClientToServer,1,op),bootstrap)),id=>catalog.Box(id) is not null,gifts.Get).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){ChannelId=LocalChannelCatalog.WeiyangId};
        ushort seq=0;
        async Task<RouteResult> Send(ushort op,byte[] body)
        {
            frames.Clear();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,++seq,body);
            return await routes[op].HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),context,default);
        }
        LocalAccountSnapshot Owner()=>session.Snapshot.Get<LocalAccountSnapshot>()!;
        LocalAssetsSnapshot Assets()=>session.Snapshot.Get<LocalAssetsSnapshot>()!;
        long Count(uint id)=>Assets().Items.Where(x=>x.Location==0&&x.Template.TemplateId==id).Sum(x=>(long)x.Count);
        ushort Slot(uint id)=>Assets().Items.First(x=>x.Location==0&&x.Template.TemplateId==id).Slot;
        async Task<ImmutableArray<LocalTalismanRow>> Rows()=>(await store.ReadTalismanRowsAsync(Owner(),false,default)).Rows;
        async Task<ImmutableArray<LocalTalismanRow>> Run(ushort op,byte[] body)
        {
            var initial=await store.ReadTalismanRowsAsync(Owner(),true,default);
            Sql("CREATE TRIGGER abort_stone AFTER UPDATE ON native_inventory BEGIN SELECT RAISE(ABORT,'rollback'); END;"
                +"CREATE TRIGGER abort_stone2 AFTER INSERT ON native_talisman_instance BEGIN SELECT RAISE(ABORT,'rollback'); END;"
                +"CREATE TRIGGER abort_stone3 AFTER UPDATE ON native_talisman_instance BEGIN SELECT RAISE(ABORT,'rollback'); END");
            var failed=await Send(op,body);
            Sql("DROP TRIGGER abort_stone;DROP TRIGGER abort_stone2;DROP TRIGGER abort_stone3");
            Check.True(failed.Outcome=="LocalTalismanPersistence"&&frames.Single(f=>f.Class==1).Body[0]==0,$"Rollback C{op}: {failed.Outcome} {failed.Detail}");
            if(op==1818)Check.True(frames.All(f=>f.Opcode is not (13 or 14)));
            var rolled=await store.ReadTalismanRowsAsync(Owner(),true,default);
            Check.True(initial.Rows.Length==rolled.Rows.Length&&initial.Rows.All(x=>rolled.Rows.Any(x.Same))
                &&LocalItemRules.SameAssets(initial.Assets!,rolled.Assets!));
            var result=await Send(op,body);
            Check.True(result.Outcome=="LocalTalismanApplied"&&frames.Single(f=>f.Class==1) is {Body:[1,..]} ack&&ack.Opcode==op,$"C{op}: {result.Outcome} {result.Detail}");
            var saved=await store.ReadTalismanRowsAsync(Owner(),true,default);
            Check.True(LocalItemRules.SameAssets(Assets(),saved.Assets!),$"C{op} left a stale session inventory");
            var state=session.Snapshot.Get<LocalTalismanState>()!;
            Check.True(state.Current(Owner())&&state.Rows.Length==saved.Rows.Length&&state.Rows.All(x=>saved.Rows.Any(x.Same)),$"C{op} left stale talisman rows");
            return saved.Rows;
        }
        byte[] Move(byte from,ushort slot,uint template,byte to,ushort target,uint targetTemplate=0)
            =>new PacketWriter().U8(from).U16(slot).U32(template).U32(1).U8(to).U16(target).U32(targetTemplate).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
        PacketWriter Header()=>new PacketWriter().Raw(new byte[13]);

        Check.Equal("LocalEntryTownReady",(await Send(143,[0])).Outcome);
        Check.True(frames.Single() is {Class:0,Opcode:13} first&&first.Body[0]==46&&BinaryPrimitives.ReadUInt16LittleEndian(first.Body.AsSpan(1))==7);
        Check.Equal("Ordinary",(await Send(19,Move(0,9,1,0,10))).Outcome);

        // 穿戴、重复技能、镶嵌与取下。
        var rows=await Run(19,Move(46,0,stones[0].Template,3,ushort.MaxValue));
        Check.True(rows.Any(x=>x is {List:3,Slot:34,Instance:"46-0"})&&frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{19,13,14}));
        Check.True(frames[2].Body[3]==34&&frames[2].Body.AsSpan(3+114,3).SequenceEqual(new byte[]{3,1,2}));
        rows=await Run(1651,new PacketWriter().U16(321).U16(80).U32(runes[0].Template).Bytes());
        Check.True(rows.Any(x=>x is {Slot:321,Instance:"46-80"}));
        Check.Equal("LocalTalismanRejected",(await Send(1651,new PacketWriter().U16(323).U16(82).U32(runes[1].Template).Bytes())).Outcome);
        Check.True(frames.Any(f=>f.Opcode==LocalServerNoticePackets.Opcode)&&frames.Any(f=>f.Opcode==1651&&f.Body.SequenceEqual(new byte[]{0,23,0})));
        var view=LocalTalismanModule.Decorate(context,LocalEntryModule.View(Owner().Selected!));
        Check.True(view.Talismans.Single().Slot==34&&view.SocketedRunes[1]==runes[0].Template&&view.SocketedRunes.Count(x=>x!=0)==1);
        Check.Equal("LocalEntryTownReady",(await Send(143,[0])).Outcome);
        Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{13,14,2}));
        Check.Equal("LocalTalismanRejected",(await Send(777,new byte[15])).Outcome);
        rows=await Run(1652,new PacketWriter().U16(321).Bytes());
        Check.True(rows.Any(x=>x is {Slot:80,Instance:"46-80"}));
        await Run(1651,new PacketWriter().U16(320).U16(80).U32(runes[0].Template).Bytes());
        // 反向卸下：声明为空的格子不能交换另一枚护石，穿戴模板也必须一致。
        Check.Equal("LocalTalismanRejected",(await Send(19,Move(46,4,0,3,34,stones[0].Template))).Outcome);
        Check.Equal("LocalTalismanRejected",(await Send(19,Move(46,3,0,3,34,stones[1].Template))).Outcome);
        rows=await Run(19,Move(46,3,0,3,34,stones[0].Template));
        Check.True(rows.Length==7&&rows.All(x=>!x.Worn&&!x.Socketed)&&rows.Any(x=>x is {List:46,Slot:3,Instance:"46-0"})
            &&rows.Any(x=>x is {Slot:80,Instance:"46-80"})&&rows.Any(x=>x is {Slot:4,Instance:"46-4"}));
        Check.True(frames[0].Body.SequenceEqual(LocalAssetsPackets.MoveAccepted(46,3,1,3,34))
            &&frames[2].Body.SequenceEqual(LocalTalismanPackets.Worn(34,null)));
        await Run(19,Move(46,3,stones[0].Template,3,34));
        rows=await Run(19,Move(46,ushort.MaxValue,0,3,34,stones[0].Template));
        Check.True(rows.Any(x=>x is {List:46,Slot:0,Instance:"46-0"})
            &&frames[0].Body.SequenceEqual(LocalAssetsPackets.MoveAccepted(46,0,1,3,34)));
        await Run(19,Move(46,0,stones[0].Template,3,34));
        await Run(1651,new PacketWriter().U16(320).U16(80).U32(runes[0].Template).Bytes());
        // 栏内拖动时客户端把空格放在前端，物品放在后端。
        var dragged=(await Rows()).First(x=>x is {List:46,Slot:>=80 and <320});
        rows=await Run(19,Move(46,200,0,46,dragged.Slot,dragged.Template));
        Check.True(rows.Any(x=>x is {List:46,Slot:200}&&x.Instance==dragged.Instance)&&rows.All(x=>x.List!=46||x.Slot!=dragged.Slot)
            &&frames[0].Body.SequenceEqual(LocalAssetsPackets.MoveAccepted(46,200,1,46,dragged.Slot)));
        await Run(19,Move(46,dragged.Slot,0,46,200,dragged.Template));
        rows=await Run(19,Move(3,34,stones[0].Template,46,ushort.MaxValue));
        Check.True(rows.All(x=>!x.Worn&&!x.Socketed)&&rows.Length==7&&frames[2].Body.AsSpan(5,4).SequenceEqual(new byte[]{255,255,255,255}));

        // 整理后连续排列；锁定的不参与任何操作。
        rows=await Run(20,LocalSort());
        Check.True(rows.Select(x=>(int)x.Slot).SequenceEqual(new[]{0,1,80,81,82,83,84}));
        var gold=Assets().Gold;
        rows=await Run(1650,Header().U8(0).U8(0).U32(3).U32(2).U16(80).U16(81).U16(82).Raw(new byte[4]).U32(0).U16(0).Bytes());
        Check.True(rows.Length==5&&Assets().Gold==gold-18000&&rows.Any(x=>x.Slot==80&&catalog.Rules.Find(x.Template) is {Family:0,Rarity:2 or 3}));
        rows=await Run(27,new PacketWriter().U16(0).U16(Slot(box)).U32(0).Bytes());
        Check.True(rows.Length==6&&Count(box)==3&&frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{27,13,13})&&frames[0].Body.Length==160);
        ushort boxSlot=Slot(box);
        rows=await Run(44,new PacketWriter().U16(boxSlot).U8(0).U32(1).U32(box).U32(0).Bytes());
        Check.True(rows.Length==7&&Count(box)==2);

        // 重锻、调律只换孔位；兑换和升阶保留原实例与孔位。
        ushort stone=rows.First(x=>x.Slot<80&&x.Instance is "46-0").Slot;
        uint first0=stones[0].Template;
        rows=await Run(1766,Header().U32(Slot(LocalTalismanRules.RefineShard)).U32(stone).Bytes());
        Check.Equal(398L,Count(LocalTalismanRules.RefineShard));
        ushort tool=Slot(LocalTalismanRules.Retuner);
        var retune=Header().U16(stone).U32(first0).U16(tool).Bytes();
        // 连续重调、抽到相同孔位、最后一件清槽。结果窗读的必须是已提交的那一格。
        for(int left=2;left>=0;left--)
        {
            draw=left==2?1:0;
            rows=await Run(1818,retune);
            var saved=rows.Single(x=>x.Slot==stone&&x.List==46);
            Check.True(saved.Instance=="46-0"&&saved.Template==first0&&Count(LocalTalismanRules.Retuner)==left);
            Check.True(saved.Sockets.AsSpan(2,3).SequenceEqual(left==2?new byte[]{2,3,4}:new byte[]{1,2,3}));
            Check.True(frames is [{Class:0,Opcode:14},{Class:0,Opcode:14},{Class:1,Opcode:1818,Body:[1]}]);
            var debit=frames[0].Body;
            Check.True(debit is [0,1,0,..]&&debit.Length==156&&BinaryPrimitives.ReadUInt16LittleEndian(debit.AsSpan(3))==tool
                &&BinaryPrimitives.ReadUInt32LittleEndian(debit.AsSpan(5))==(left==0?uint.MaxValue:LocalTalismanRules.Retuner)
                &&BinaryPrimitives.ReadUInt32LittleEndian(debit.AsSpan(9))==left,$"C1818 tool slot {tool}, remaining {left}, bytes {debit.Length}");
            var delta=frames[1].Body;
            Check.True(delta is [46,1,0,..]&&delta.Length==156&&BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(3))==stone
                &&BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(5))==first0&&delta.AsSpan(3+112,8).SequenceEqual(saved.Sockets.AsSpan()));
            draw=null;
            if(left==2)
            {
                // 工具有余量时，在同一会话立即打开其他道具。
                await Run(27,new PacketWriter().U16(0).U16(Slot(box)).U32(0).Bytes());
                Check.Equal(1L,Count(box));
            }
        }
        Check.Equal("LocalTalismanRejected",(await Send(1818,retune)).Outcome);
        Check.True(frames.Single(f=>f.Class==1).Body is [0,20,0]&&frames.All(f=>f.Opcode is not (13 or 14)));
        draw=0;
        rows=await Run(1766,Header().U32(Slot(LocalTalismanRules.RefineShard)).U32(stone).Bytes());
        draw=null;
        var tuned=rows.Single(x=>x.Slot==stone&&x.List==46);
        Check.True(tuned.Sockets.AsSpan(2,3).SequenceEqual(new byte[]{1,2,3}));
        rows=await Run(1819,Header().U16(stone).U32(first0).Bytes());
        var stigma=rows.Single(x=>x.Slot==stone&&x.List==46);
        Check.True(catalog.Rules.Find(stigma.Template) is {Family:2,Rarity:3} exile&&exile.Skill==stones[0].Skill&&stigma.Instance==tuned.Instance
            &&stigma.Sockets.SequenceEqual(tuned.Sockets)&&Count(LocalTalismanRules.NightDust)==200&&Count(LocalTalismanRules.Cordierite)==350);
        var rare=rows.First(x=>x.Slot>=80&&runes.Any(r=>r.Template==x.Template));
        var better=catalog.Rules.UpgradeOf(catalog.Rules.Find(rare.Template)!)!;
        rows=await Run(1820,Header().U8(0).U16(rare.Slot).U32(rare.Template).U32(better.Template).Bytes());
        Check.True(rows.Any(x=>x.Slot==rare.Slot&&x.Template==better.Template)&&Count(LocalTalismanRules.NightDust)==100);

        // 自动合成：锁定的符文留在原位。
        for(int i=0;i<7;i++)Add(200+i,runes[1].Template,"0000000000000000");
        Sql("INSERT INTO native_item_protection(character_id,list,slot,template,instance,state,unlock_at,sort_lock) SELECT native_id,46,200,"+runes[1].Template+",'x',1,0,0 FROM s9a1_roster;DELETE FROM s9a1_pending");
        int expected=(await Rows()).Count(x=>x.Slot>=80&&!x.Locked&&catalog.Rules.Find(x.Template) is {Rarity:2})/3;
        rows=await Run(1817,Header().U8(0).U8(0).U8(1).U32(2).Bytes());
        Check.True(rows.Any(x=>x is {Slot:200,Locked:true})&&frames.Single(f=>f.Class==1).Body[1]==expected&&expected>=2);
        // 光芒圣痕护石自选礼盒：男鬼剑士 / 剑魂 / 无形剑舞。拒绝跨分类选择，回滚不吞盒。
        ushort source=Slot(selectBox);
        byte[] Select(ushort slot,byte branch)=>new PacketWriter().U16(slot).U32(1).U8(0).U8(branch).U32(100401046).U16(0).Bytes();
        Check.Equal("Ordinary",(await Send(160,Select(Slot(box),0))).Outcome);
        Check.Equal("LocalTalismanRejected",(await Send(160,Select(source,1))).Outcome);
        Check.Equal(1L,Count(selectBox));
        var prior=rows;
        rows=await Run(160,Select(source,0));
        var chosen=rows.Single(x=>!prior.Any(x.Same));
        Check.True(chosen is {List:46,Slot:<80,Template:100401046}&&chosen.Sockets.AsSpan(2,3).ToArray().Distinct().Count(x=>x is >=1 and <=5)==3);
        Check.True(Count(selectBox)==0&&Count(100401046)==0&&Count(LocalTalismanRules.NightDust)==100);
        Check.True(frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{160,13,13})&&frames[2].Body[0]==46);
        Check.Bytes(LocalCommercePackets.SelectionBoxOpened(selectBox,source,[new(100401046,1,0)]),frames[0].Body);
        // 真实商店路径。零价卖出也必须移除列表 46 实例，普通栏与专栏同一批要么全成，要么全退。
        using var config=EffectiveConfiguration.Load(Program.Root);
        bool strict=ResourcePins.Strict;
        try
        {
            ResourcePins.Strict=!string.Equals(config.Settings["Resources:StrictContentPins"],"false",StringComparison.OrdinalIgnoreCase);
            shop.Prepare();
        }
        finally{ResourcePins.Strict=strict;}
        routes.Add(22,LocalCommerceModule.Routes().Single(r=>r.Key.Opcode==22).Value);
        const uint reported=10605711; // 黯淡的塔拉库沓符文 [爆炎 · 波动剑]
        Check.True(catalog.Rules.Find(reported) is {Rune:true,Skill:22,Rarity:0});
        Check.Equal(0u,shop.SalePrice(reported));
        Check.Equal(0u,shop.SalePrice(chosen.Template));
        Add(319,reported,"0000000000000000");
        static byte[] Sell(params (byte List,ushort Slot)[] lines)
        {
            var w=new PacketWriter().U32(2).U32(15).U8((byte)lines.Length);
            foreach(var (list,slot) in lines)w.U8(list).U16(slot).U32(1).U32((uint)(list+slot+1)*2);
            return w.Bytes();
        }
        var bagSlot=Slot(LocalTalismanRules.NightDust);
        var mixed=Sell((0,bagSlot),(46,chosen.Slot));
        gold=Assets().Gold;
        Check.Equal("LocalCommerceRejected",(await Send(22,Sell((0,bagSlot),(46,200)))).Outcome);
        Check.Equal(100L,Count(LocalTalismanRules.NightDust));
        var sellRune=Sell((46,319));
        Check.Equal("LocalCommerceSold",(await Send(22,sellRune)).Outcome);
        Check.Equal(gold,Assets().Gold);
        Check.Bytes(LocalCommercePackets.Sold((uint)gold,[new(46,319,1,0)]),frames.Single(f=>f.Opcode==22).Body);
        var committed=session.Snapshot.Get<LocalTalismanState>()!;
        Check.Bytes(LocalTalismanModule.Inventory(committed),frames.Single(f=>f.Opcode==13&&f.Body[0]==46).Body);
        Check.True(!committed.Rows.Any(r=>r.Slot==319)&&!(await Rows()).Any(r=>r.Slot==319));
        seq--;
        Check.Equal("LocalCommerceReplayed",(await Send(22,sellRune)).Outcome);
        Check.Equal("LocalCommerceRejected",(await Send(22,sellRune)).Outcome);
        Sql("CREATE TRIGGER abort_sale AFTER DELETE ON native_talisman_instance BEGIN SELECT RAISE(ABORT,'rollback'); END;");
        Check.Equal("LocalCommercePersistenceFailure",(await Send(22,mixed)).Outcome);
        Sql("DROP TRIGGER abort_sale");
        Check.True((await Rows()).Any(chosen.Same)&&LocalItemRules.SameAssets(Assets(),await store.ReadAssetsAsync(Owner(),default)));
        Check.Equal("LocalCommerceSold",(await Send(22,mixed)).Outcome);
        Check.Equal(99L,Count(LocalTalismanRules.NightDust));
        Check.Equal(gold+shop.SalePrice(LocalTalismanRules.NightDust),Assets().Gold);
        Check.True(!(await Rows()).Any(chosen.Same)&&(await Rows()).Any(r=>r is {Slot:200,Locked:true}));
        // 护石行存在时普通背包仍能冷读。
        Check.True(LocalItemRules.SameAssets(Assets(),await store.ReadAssetsAsync(Owner(),default)));
        static byte[] LocalSort()=>Convert.FromHexString("06000000102E18132000");
    }
}
