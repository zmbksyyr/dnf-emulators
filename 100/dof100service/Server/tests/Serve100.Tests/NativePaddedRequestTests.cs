using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

// Native C2S bodies are padded to the cipher slot block; TcpServer picks the real
// application length with BodyProbes. These cases pin the captured wire shapes
// and the accept/reject boundaries of the probes registered by each module.
internal static class NativePaddedRequestTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native roster queries reject unavailable character state and resume after selection",RosterQueries);
        yield return("Native roster C8 initializes UI scale and restores options only on the first list per connection",RosterPerConnection);
        yield return("Native awakening avatar switch sends N343 only when the saved flag changes",DisplaySwitch);
        yield return("Native job effect survives town reset and relog while deliberate changes still save",JobEffectRestore);
        yield return("Native avatar town rows keep appearance, socket and following equipment boundaries",AvatarTownRows);
        yield return("Native Mode1 ordinary worn rows carry enchant amplification and forge fields and expiration",TownActorEquipmentAttributes);
        yield return("Native avatar dyed and linked rows preserve both blocks and a full equipment set",AvatarVariableRows);
        yield return("Native avatar roster carries all twelve slots and keeps the next character aligned",AvatarRoster);
        yield return("Native avatar expanded bag fits 480 socketed dyed items and rejects oversized details",AvatarExpandedBag);
        yield return("Native weapon skin page 4 accepts C1591 and C1565 and preserves cancellation",WeaponSkinPackets);
        yield return("Native weapon skin login projects page 4 and Mode0 without changing worn rows",WeaponSkinLogin);
        yield return("Native 201 206 256 907 908 237 44 and 507 retain zero fields and reject short inputs",EmblemAndItemFields);
        yield return("Native padded op507 quest ticket picks 19 bytes and rejects truncated or nonzero tail",QuestTicket507);
        yield return("Native C1421 buff registration keeps zero high slot byte and empty avatar slot",BuffEquipment);
        yield return("Native C1787 rare avatar upgrade and C1113 compound retain zero fields",AvatarUpgrade);
        yield return("Native padded op707 purchase count accepts 4-byte native and 8-byte zero-tail bodies",FateExchange707);
        yield return("Native padded C27 gold pot and C268 equipment unlock keep zero fields",GoldPotAndUnlock);
        yield return("Native padded op1767 mission picks 29 bytes; 1768 and 1772 keep native shapes",BattlePassBodies);
        yield return("Native padded op1831 keeps all 13 opaque bytes including trailing zeros",LuckyBoxGaugeQuery);
        yield return("Native padded op80 upgrade keeps 28 bytes including zero trailing slots",EquipmentUpgrade80);
        yield return("Native padded crafting op430 272 205 1734 1722 1538 pick decoded bodies",EquipmentCraftOthers);
        yield return("Native crafting probes reject empty requests and retain zero fields with native decoding enabled",NativeCraftFields);
        yield return("Native probes keep op19 32-to-28 op23 16-to-8 and op160 8-to-6 selection",ExistingProbes);
        yield return("Native padded op29 483 31 32 34 pick the captured skill and quest application bodies",SkillAndQuestBodies);
        yield return("Native padded op777 class replacement picks the captured 15-byte body",ClassChange777);
        yield return("Native 0/36 push projects current fatigue and keeps the static template for full or absent account",FatigueProjection036);
        yield return("Native login 0/108 excludes return event 2531 and preserves the remaining rows and extras",LoginVisibility108);
        yield return("Native 0/108 projection respects field boundaries and rejects incomplete templates",VisibilityTemplate108);
        yield return("Native town bootstrap precedes ACK143 once per successful selection on the same connection",TownBootstrapPerSelection);
    }

    private static LocalEquipmentView Equipment(byte slot)=>new(slot,401500000u+slot,1234567,0,new byte[119]);

    private static Task WeaponSkinPackets()
    {
        Check.Equal((1u,(ushort)9),LocalWeaponSkinPackets.ReadMake(Hex("0401000000000900")));
        Check.Equal((2u,(ushort)25),LocalWeaponSkinPackets.ReadMake(Hex("0402000000001900")));
        foreach(var bad in new[]{"04010000000009","040100000000090000","0301000000000900","0403000000000900","0401000000010900"})
            Check.Throws<ProtocolException>(()=>LocalWeaponSkinPackets.ReadMake(Hex(bad)));
        Check.Bytes([1],LocalWeaponSkinPackets.MakeAck(true));
        Check.Bytes([0,0x17,0],LocalWeaponSkinPackets.MakeAck(false));
        byte[] select=[..Hex("0400000078563412"),..new byte[36]];
        Check.Equal(0x12345678u,LocalWeaponSkinPackets.ReadSelect(select));
        Check.Bytes([1,..select],LocalWeaponSkinPackets.SelectAck(true,0x12345678));
        Check.Bytes([0,0x17,0],LocalWeaponSkinPackets.SelectAck(false,0x12345678));
        byte[] cancel=[4,..new byte[43]];
        Check.Equal(0u,LocalWeaponSkinPackets.ReadSelect(cancel));
        Check.Bytes([1,..cancel],LocalWeaponSkinPackets.SelectAck(true,0));
        Check.Throws<ProtocolException>(()=>LocalWeaponSkinPackets.ReadSelect(select[..^1]));
        Check.Throws<ProtocolException>(()=>LocalWeaponSkinPackets.ReadSelect([..select,0]));
        foreach(int index in new[]{0,1,8,43})
        {
            var bad=select.ToArray();bad[index]=1;
            Check.Throws<ProtocolException>(()=>LocalWeaponSkinPackets.ReadSelect(bad));
        }
        Check.Bytes([4,0,0,0,0],LocalWeaponSkinPackets.Owned([]));
        Check.Bytes([4,0,0,0,0],LocalWeaponSkinPackets.Selected(0));
        Check.Throws<ProtocolException>(()=>LocalWeaponSkinPackets.Owned([0]));
        Check.Throws<ProtocolException>(()=>LocalWeaponSkinPackets.Owned([1,1]));
        Check.Throws<ProtocolException>(()=>LocalWeaponSkinPackets.Owned(Enumerable.Range(1,65536).Select(i=>(uint)i)));
        return Task.CompletedTask;
    }

    private static Task WeaponSkinLogin()
    {
        bool previous=NativeGameCodec.Enabled;
        NativeGameCodec.Enabled=true;
        try
        {
            var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
            var hero=new LocalCharacter(1,0,"SKIN",0,100,0,1,template.Stats,38,1,450,235,5,3,template.SourceHash,
                Weapon:new(Guid.NewGuid(),27098,123456,10,10,1,1,template.SourceHash));
            LocalCharacter WithSkin(uint id)=>hero with {Gameplay=hero.Gameplay with {WeaponSkins=new([12345,0x12345678],id)}};
            LocalAccountSnapshot Account(LocalCharacter c)=>new("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c);
            var active=WithSkin(0x12345678);
            var cancelled=WithSkin(0);
            var pages=NativeFinishedTemplates.AfterAccountInfo.Where(p=>p.Opcode is 1545 or 1546).ToArray();
            Check.Equal(2,pages.Count(p=>p.Body[0]==4));
            foreach(var push in pages)
            {
                Check.Bytes(push.Body,NativeFinishedModule.PushBody(push,null));
                Check.Bytes(push.Body,NativeFinishedModule.PushBody(push,Account(hero)));
                byte[] expected=push.Body[0]!=4?push.Body:push.Opcode==1545
                    ?Hex("04020039300000785634120000"):Hex("0478563412");
                Check.Bytes(expected,NativeFinishedModule.PushBody(push,Account(active)));
                Check.Bytes(push.Opcode==1546?push.Body:expected,NativeFinishedModule.PushBody(push,Account(cancelled)));
            }
            var baseline=LocalEntryModule.View(hero);
            var projected=LocalEntryModule.View(active);
            var appearance=LocalEntryPackets.Mode0(baseline);
            Check.Bytes(appearance,LocalEntryPackets.Mode0(LocalEntryModule.View(cancelled)));
            Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(appearance.AsSpan(125)));
            BinaryPrimitives.WriteUInt32LittleEndian(appearance.AsSpan(125),0x12345678);
            Check.Bytes(appearance,LocalEntryPackets.Mode0(projected));
            Check.Bytes(LocalEntryPackets.Mode1(baseline),LocalEntryPackets.Mode1(projected));
            // 首次选角和回选角均只显示当前幻化，取消即显示实装，不凭空产生武器。
            byte[] Roster(LocalCharacter c)=>LocalEntryModule.RosterBody(Account(c) with {Selected=null});
            var preview=Roster(active);
            Check.Equal((byte)1,preview[32]);Check.Equal((byte)12,preview[33]);
            Check.Equal(0x12345678u,BinaryPrimitives.ReadUInt32LittleEndian(preview.AsSpan(34)));
            Check.Equal(27098u,BinaryPrimitives.ReadUInt32LittleEndian(Roster(cancelled).AsSpan(34)));
            Check.Equal((byte)0,Roster(active with {Weapon=null})[32]);
            Check.Equal(27098u,active.Weapon!.TemplateId);
            byte[] hidden=new byte[512],visible=Enumerable.Repeat((byte)255,512).ToArray();
            Check.Equal((byte)0,Roster(active with {Gameplay=active.Gameplay with {CommandLocks=[..hidden]}})[^15]);
            Check.Equal((byte)1,Roster(active with {Gameplay=active.Gameplay with {CommandLocks=[..visible]}})[^15]);
            return Task.CompletedTask;
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static Task AvatarRoster()
    {
        bool previous=NativeGameCodec.Enabled;
        NativeGameCodec.Enabled=true;
        try
        {
            var rows=Enumerable.Range(0,16).Reverse().Select(i=>i<12?Equipment((byte)i) with
                {AvatarColors=[1,2,3,4],LinkedTemplateId=i is 0 or 9?777u:0,LinkedRaw=i==9?new byte[30]:[]}:Equipment((byte)i)).ToArray();
            var hero=new LocalCharacterView(1,"TEST",0,100,0,0,new byte[92],true){Worn=rows};
            var roster=LocalEntryPackets.Roster(Enumerable.Range(1,100).Select(i=>hero with {Id=(ushort)i}).ToArray(),100);
            Check.Bytes([2,0,0,100,0,100,0,100,0,0,0,0,0,100,0],roster[..15]);
            int pos=15;
            for(ushort i=0;i<100;i++)
            {
                Check.Equal(i,BinaryPrimitives.ReadUInt16LittleEndian(roster.AsSpan(pos)));
                pos+=17; // roster index, name block, rename flags, class, level and padding
                Check.Equal((byte)13,roster[pos++]);
                for(byte slot=0;slot<=12;slot++)
                {
                    Check.Equal(slot,roster[pos]);Check.Equal(slot==0?777u:401500000u+slot,BinaryPrimitives.ReadUInt32LittleEndian(roster.AsSpan(pos+1)));
                    int colors=slot<12?4:0;
                    Check.Equal(colors,BinaryPrimitives.ReadInt32LittleEndian(roster.AsSpan(pos+5)));
                    if(colors!=0)Check.Bytes([1,2,3,4],roster[(pos+9)..(pos+13)]);
                    Check.Equal(slot==9?777u:0,BinaryPrimitives.ReadUInt32LittleEndian(roster.AsSpan(pos+12+colors)));
                    if(slot==9)Check.Equal(30,BinaryPrimitives.ReadInt32LittleEndian(roster.AsSpan(pos+20+colors)));
                    pos+=25+colors+(slot==9?34:0);
                }
                pos+=68;
            }
            Check.Equal(pos+10,roster.Length);
            return Task.CompletedTask;
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static Task AvatarExpandedBag()
    {
        bool previous=NativeGameCodec.Enabled;
        NativeGameCodec.Enabled=true;
        try
        {
            var detail=new LocalAvatarWireDetail(new byte[30],[1,2,3,4],0);
            var items=Enumerable.Range(0,480).Select(i=>new LocalSpecialItemView((ushort)i,401500001,1234567,0,new byte[153],detail)).ToArray();
            var bag=LocalSpecialAssetsPackets.AvatarBag(items,360);
            Check.Equal(95525,bag.Length);Check.Equal((ushort)479,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(5+479*199)));
            Check.Bytes([4,0,0,0,1,2,3,4,0,0,0,0],bag[^12..]);
            Check.Throws<ProtocolException>(()=>LocalSpecialAssetsPackets.AvatarBag([items[0] with {Avatar=detail with {Colors=new byte[5]}}]));
            return Task.CompletedTask;
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static Task AvatarTownRows()
    {
        bool previous=NativeGameCodec.Enabled;
        NativeGameCodec.Enabled=true;
        try
        {
            // Two empty M sockets followed by the remaining unused slots.
            byte[] sockets=new byte[30];
            Convert.FromHexString("EFFFFFFFFFFFEFFFFFFFFFFF").CopyTo(sockets,0);
            var skin=Equipment(8) with {AvatarSockets=sockets};
            var hero=new LocalCharacterView(1,"TEST",0,100,0,0,new byte[92],true)
            {
                Worn=[Equipment(15),Equipment(10),skin,Equipment(0),Equipment(1),Equipment(2),Equipment(14)],
                Disguise=new(2,5002),Skills=[new(1,123,4)]
            };
            var appearance=LocalEntryPackets.Mode0(hero);
            // Name is four bytes, so the first row starts at 161.
            Check.Equal((byte)5,appearance[160]);
            int pos=161;
            foreach(byte slot in new byte[]{0,1,2,8,10})
            {
                Check.Equal(slot,appearance[pos]);
                Check.Equal(401500000u+slot,BinaryPrimitives.ReadUInt32LittleEndian(appearance.AsSpan(pos+1)));
                Check.True(appearance.AsSpan(pos+5,20).IndexOfAnyExcept((byte)0)<0);
                pos+=25;
            }
            Check.Bytes([2,0x8a,0x13,0,0],appearance[(pos+71)..(pos+76)]);
            Check.Bytes([8,1,255],[appearance[pos+94],appearance[pos+102],appearance[pos+108]]);
            var actor=LocalEntryPackets.Mode1(hero,true);
            Check.Equal((byte)7,actor[130]);
            pos=131;
            foreach(byte slot in new byte[]{0,1,2,8,10,14,15})
            {
                Check.Equal(slot,actor[pos]);
                Check.Equal(401500000u+slot,BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(pos+1)));
                int size=slot==8?30:0;
                if(slot<=11)
                {
                    Check.Equal((uint)size,BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(pos+30)));
                    if(size>0)Check.Bytes(sockets,actor[(pos+34)..(pos+64)]);
                    Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(pos+34+size)));
                }
                int extra=slot<=11?8+size:0;
                Check.Equal((byte)5,actor[pos+58+extra]);
                pos+=103+extra;
            }
            Check.Bytes([1,123,0,4,1,123,0,4],actor[(pos+26)..(pos+34)]);
            Check.Equal(pos+34+22,actor.Length);
            return Task.CompletedTask;
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static Task TownActorEquipmentAttributes()
    {
        bool previous=NativeGameCodec.Enabled;
        NativeGameCodec.Enabled=true;
        try
        {
            var raw=new byte[119];BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),3604);raw[18]=3;
            var weapon=Equipment(12) with {Raw119=raw,Reinforcement=31,Forge=8,AmplificationType=3,AmplificationValue=100};
            var hero=new LocalCharacterView(1,"TEST",0,100,0,0,new byte[92],true){Worn=[weapon]};
            var actor=LocalEntryPackets.Mode1(hero,true);
            Check.Equal((byte)1,actor[130]);
            int row=131;
            Check.Equal(3604u,BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(row+22)));
            Check.Equal((byte)3,actor[row+26]);Check.Equal((byte)3,actor[row+27]);
            Check.Equal((ushort)100,BinaryPrimitives.ReadUInt16LittleEndian(actor.AsSpan(row+28)));
            Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(row+31)));
            Check.Equal((byte)8,actor[row+39]);
            Check.Equal(131+103+50,actor.Length);
            var timedRaw=(byte[])raw.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(timedRaw.AsSpan(56),1797796583);
            new byte[]{9,10,11,2,0}.CopyTo(timedRaw,114);
            var shoulder=Equipment(15) with {TemplateId=100170406,Raw119=timedRaw};
            var timed=LocalEntryPackets.Mode1(hero with {Worn=[weapon with {Raw119=timedRaw},shoulder]},true);
            foreach(int start in new[]{row,row+LocalEquipmentPackets.NativeActorRowWidth})
            {
                Check.Equal(1797796583u,BinaryPrimitives.ReadUInt32LittleEndian(timed.AsSpan(start+31)));
                Check.Equal(5u,BinaryPrimitives.ReadUInt32LittleEndian(timed.AsSpan(start+94)));
                Check.Bytes(timedRaw[114..],timed[(start+62)..(start+67)]);
            }
            // The ring in the captured C907/C19 sequence has two emblems. Empty
            // sockets also occupy four bytes each, including before another item.
            foreach(string socketHex in new[]{"01FFFFFFFF","02FFFFFFFFFFFFFFFF","02BA252600B7252600"})
            {
                var socketRaw=(byte[])timedRaw.Clone();var socketBlock=Convert.FromHexString(socketHex);
                socketBlock.CopyTo(socketRaw,60);
                var ring=Equipment(21) with {TemplateId=400320140,Raw119=socketRaw,Forge=8};
                var following=Equipment(22) with {Raw119=timedRaw};
                var worn=LocalEntryPackets.Mode1(hero with {Worn=[ring,following]},true);
                int extra=socketBlock.Length-1,second=row+103+extra;
                Check.Equal(1797796583u,BinaryPrimitives.ReadUInt32LittleEndian(worn.AsSpan(row+31)));
                Check.Bytes(socketBlock,worn[(row+35)..(row+36+extra)]);
                Check.Equal((byte)8,worn[row+39+extra]);
                Check.Bytes(timedRaw[114..],worn[(second-41)..(second-36)]);
                Check.Bytes(LocalEquipmentPackets.NativeActorRow(following),worn[second..(second+103)]);
                Check.Equal(second+103+50,worn.Length);
            }
            // Appearance rows use different meaning for their core; only ordinary
            // equipment projects the enchant/amplify/forge fields into the compact row.
            var avatarRaw=new byte[119];BinaryPrimitives.WriteUInt32LittleEndian(avatarRaw.AsSpan(14),9999);
            var avatar=Equipment(0) with {Raw119=avatarRaw,Forge=8,AmplificationType=3,AmplificationValue=100};
            var withAvatar=LocalEntryPackets.Mode1(hero with {Worn=[avatar]},true);
            Check.True(withAvatar.AsSpan(131+22,5).IndexOfAnyExcept((byte)0)<0);
            Check.True(withAvatar.AsSpan(131+27,3).IndexOfAnyExcept((byte)0)<0);
            Check.Equal((byte)0,withAvatar[131+39]);
            return Task.CompletedTask;
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static Task AvatarVariableRows()
    {
        bool previous=NativeGameCodec.Enabled;
        NativeGameCodec.Enabled=true;
        try
        {
            var aura=Equipment(9) with {AvatarColors=[10,20,30,40],LinkedTemplateId=1234,LinkedRaw=[1,2,3],AvatarSockets=new byte[30]};
            var hero=new LocalCharacterView(1,"TEST",0,100,0,0,new byte[92],true,Weapon:new(123,1234567,45)){Worn=[aura]};
            var summary=LocalEntryPackets.Mode0(hero);
            Check.Equal((byte)2,summary[160]);
            Check.Bytes([4,0,0,0,10,20,30,40],summary[166..174]);
            Check.Bytes([0xd2,4,0,0,0,0,0,0,3,0,0,0,1,2,3],summary[177..192]);
            Check.Bytes([12,123,0,0,0],summary[197..202]);
            var actor=LocalEntryPackets.Mode1(hero);
            Check.Bytes([0xd2,4,0,0,0,0,0,0,3,0,0,0,1,2,3],actor[145..160]);
            Check.Equal(30u,BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(168)));
            Check.Bytes([4,0,0,0,10,20,30,40],actor[202..210]);
            Check.Bytes([12,123,0,0,0],actor[283..288]);
            var full=hero with {Worn=Enumerable.Range(0,26).Where(i=>i!=12)
                .Select(i=>i<12?Equipment((byte)i) with {AvatarSockets=new byte[30]}:Equipment((byte)i)).ToArray(),
                Skills=Enumerable.Range(1,255).Select(i=>new LocalActorSkillView((ushort)i,(ushort)i,1)).ToArray()};
            var complete=LocalEntryPackets.Mode1(full,true);
            Check.Equal((byte)26,complete[130]);
            Check.Equal(131+12*141+14*103+26+2*(1+3*255)+22,complete.Length);
            Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode1(hero with {Worn=[aura with {AvatarSockets=new byte[31]}]}));
            return Task.CompletedTask;
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private sealed record Scene(LocalDungeonPhase Phase):SessionCommand,IModuleOutcome
    {
        public string Status=>"Scene";
        public ImmutableArray<IModuleState> StateChanges=>[LocalDungeonState.Empty with {Phase=Phase}];
    }
    private sealed class SceneExecutor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Scene scene?ValueTask.FromResult(new CommandEffect("Scene",scene)):throw new NotSupportedException();
    }
    private sealed class EntryReply:IFrameHandler
    {
        public string Selection {get;set;}="LocalEntrySelected";
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode==4)return new(Selection);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,143,packet.Sequence,
                LocalEntryPackets.BootstrapAccepted()),token);
            return new("LocalEntryAlreadyTownReady");
        }
    }
    private static async Task TownBootstrapPerSelection()
    {
        bool previous=NativeGameCodec.Enabled;
        NativeGameCodec.Enabled=true;
        try
        {
            await using var session=new GameSession(8,new SceneExecutor());
            var inner=new EntryReply();
            var routes=NativeFinishedModule.Routes([
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,4),inner),
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,143),inner)])
                .ToDictionary(row=>row.Key.Opcode,row=>row.Value);
            // The support, mileage and other town notifications keep their original order.
            // This account has no return-event entitlement or claim state.
            // 1616、2047 由各自的执行器给出状态，本夹具没有接入，因此不发。
            ushort[] expected=[426,402,539,538,2035,1981,1807,1808,1809,1810,1977,1978,1980,2078,413,
                2091,1850,1851,1852,1863,476,36,344,344,344,344,344,1331,345,1763,1883,183,1896];
            var frames=new List<WirePacket>();
            var logs=new List<string?>();
            var context=new RouteContext(session,(bytes,_)=>
            {
                frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(name,detail)=>
            {
                if(name=="NativeFinishedPushes")logs.Add(detail);
                return ValueTask.CompletedTask;
            });
            async Task Sync(bool expectPushes)
            {
                frames.Clear();logs.Clear();
                await routes[143].HandleAsync(Packet(143,[0,31,0,0,0,1]),context,default);
                Check.True(frames.All(p=>p.Opcode is not (1811 or 1935)));
                Check.Equal((expectPushes?string.Join(",",expected)+",":"")+"143",string.Join(",",frames.Select(p=>p.Opcode)));
                if(expectPushes)
                {
                    Check.True(frames.SkipLast(1).Select(p=>(p.Class,p.Opcode))
                        .SequenceEqual(expected.Select(op=>((byte)0,op))));
                    Check.Bytes(Hex("0104000000000000"),frames.Single(p=>p.Opcode==2078).Body);
                    uint clock=BinaryPrimitives.ReadUInt32LittleEndian(frames.Single(p=>p.Opcode==2035).Body.AsSpan(105));
                    var eventState=frames.Single(p=>p.Opcode==1981).Body;
                    Check.Equal(clock,BinaryPrimitives.ReadUInt32LittleEndian(eventState.AsSpan(4)));
                    Check.Equal(clock+1080u,BinaryPrimitives.ReadUInt32LittleEndian(eventState.AsSpan(25)));
                    Check.True(Math.Abs((long)clock-DateTimeOffset.UtcNow.ToUnixTimeSeconds())<60);
                    Check.Equal($"before=1/143; count={expected.Length}",logs.Single()!);
                }
                else Check.Equal(0,logs.Count);
                Check.Equal(((byte)1,(ushort)143),(frames[^1].Class,frames[^1].Opcode));
            }
            await routes[4].HandleAsync(Packet(4,[0,0]),context,default);
            await Sync(true);
            await Sync(false);
            frames.Clear();
            inner.Selection="LocalEntryNotSelected";
            await routes[4].HandleAsync(Packet(4,[1,0]),context,default);
            Check.Equal(0,frames.Count);
            await Sync(false);
            inner.Selection="LocalEntrySelected";
            await routes[4].HandleAsync(Packet(4,[1,0]),context,default);
            await session.SubmitAsync(new Scene(LocalDungeonPhase.Ready));
            await Sync(false);
            await session.SubmitAsync(new Scene(LocalDungeonPhase.Idle));
            Check.Throws<ProtocolException>(()=>NativeEventClock.Project(2035,new byte[375],123));
            var completed=new byte[952];completed[24]=5;
            Check.Equal(0u,BitConverter.ToUInt32(NativeEventClock.Project(1981,completed,456),25));
            await Sync(true);
            await Sync(false);
        }
        finally {NativeGameCodec.Enabled=previous;}
    }

    private static async Task DisplaySwitch()
    {
        var f=await QuestCinematicTests.Fixture.Create("display-switch");
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            using var entry=new LocalEntryModule(f.Store,[],()=>0);
            var handler=entry.Routes().Single(p=>p.Key.Transport==TransportKind.Game&&p.Key.Class==1&&p.Key.Opcode==197).Value;
            await using var session=new GameSession(8,new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates()));
            await session.SubmitAsync(new LocalLoginCommand());await session.SubmitAsync(new LocalSelectCommand(0));
            ushort actor=session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(bytes,_)=>{
                frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            async Task Save(byte awakening,params byte[] flags)
            {
                var body=new byte[LocalGameOptionPackets.DataLength+4];body[0]=0x74;body[1]=1;body[4+74*2]=awakening;
                frames.Clear();await handler.HandleAsync(Packet(197,body),context,default);
                Check.True(frames.All(p=>p.Class==0&&p.Opcode==343));
                Check.True(frames.Select(p=>Convert.ToHexString(p.Body)).SequenceEqual(flags.Select(x=>Convert.ToHexString([(byte)actor,(byte)(actor>>8),x]))));
                var look=LocalActorProjection.Mode0(context,LocalEntryModule.View(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!));
                Check.Equal(awakening==0?(byte)0x18:(byte)0x08,look[^32]);
                var roster=LocalEntryModule.RosterBody(session.Snapshot.Get<LocalAccountSnapshot>()!,33);
                Check.Bytes([2,0,33],roster[..3]);
                Check.Equal((byte)(4|look[^32]),roster[^42]);
            }
            await Save(1);await Save(0,0x18);await Save(0);await Save(1,0x08);
            await f.Store.ReleaseOwnerAsync(session.Id,default);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static async Task JobEffectRestore()
    {
        var f=await QuestCinematicTests.Fixture.Create("job-effect-restore");
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var clock=new ActivityFixture.Clock();
            using var entry=new LocalEntryModule(f.Store,[],()=>0){OptionClock=clock};
            var routes=entry.Routes().Where(p=>p.Key.Transport==TransportKind.Game&&p.Key.Class==1&&p.Key.Opcode is 120 or 197)
                .ToDictionary(p=>p.Key.Opcode,p=>p.Value);
            byte[] active=new byte[376];active[0]=0x74;active[1]=1;active[4]=1;active[6]=1;active[152]=1;
            byte[] off=[..active];off[6]=0;
            var frames=new List<WirePacket>();
            await using var session=new GameSession(8,new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates()));
            var context=new RouteContext(session,(bytes,_)=>{
                frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            LocalAccountSnapshot Account()=>session.Snapshot.Get<LocalAccountSnapshot>()!;
            async Task Send(ushort op,byte[] body,byte flags)
            {
                frames.Clear();await routes[op].HandleAsync(Packet(op,body),context,default);
                Check.True(!frames.Any(p=>p.Opcode==173));
                Check.Bytes(LocalGameOptionPackets.Display(Account().Selected!.Id,flags),frames.Single(p=>p.Class==0&&p.Opcode==343).Body);
            }
            async Task Reselect()
            {
                await session.SubmitAsync(new LocalReturnCommand());
                await session.SubmitAsync(new LocalSelectCommand(0));
                await session.SubmitAsync(new LocalTownSyncCommand());
                await Send(120,[],0x0A);
            }
            await session.SubmitAsync(new LocalLoginCommand());
            await session.SubmitAsync(new LocalSelectCommand(0));
            await session.SubmitAsync(new LocalTownSyncCommand());
            await session.SubmitAsync(new LocalTownSyncCommand());
            await Send(197,active,0x0A);
            await Reselect();
            await Send(197,off,0x0A);
            Check.Bytes(active[4..],Account().GameOptions.ToArray());
            var saved=await f.Store.ReadLocalEntryAsync(session.Id,Account().Epoch,default);
            Check.Bytes(active,LocalGameOptionPackets.Restore(saved.GameOptions.AsSpan())[..376]);
            await Send(197,off,0x08);
            Check.Bytes(off[4..],Account().GameOptions.ToArray());
            await Send(197,active,0x0A);
            await Reselect();
            clock.Now=clock.Now.AddSeconds(5);
            await Send(197,off,0x08);
            Check.Bytes(off[4..],Account().GameOptions.ToArray());
            await Send(197,active,0x0A);
            await Reselect();
            off[4+90*2]=75;
            await Send(197,off,0x08);
            Check.Bytes(off[4..],Account().GameOptions.ToArray());
            await f.Store.ReleaseOwnerAsync(session.Id,default);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static async Task RosterPerConnection()
    {
        if(!NativeFinishedModule.FirstLoginMode)return;
        var f=await QuestCinematicTests.Fixture.Create("roster-per-connection");
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            using var entry=new LocalEntryModule(f.Store,[],()=>0);
            var handler=NativeFinishedModule.Routes(entry.Routes().Where(p=>p.Key.Transport==TransportKind.Game&&p.Key.Opcode==8))
                .Single(p=>p.Key.Opcode==8).Value;
            foreach(bool saved in new[]{false,true})
            {
                // C8 在发送角色列表前后都会查询冒险团名称。
                await using var session=new GameSession(8,new LocalAdventureExecutor(f.Store,null,
                    new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates())));
                await session.SubmitAsync(new LocalLoginCommand());
                var frames=new List<WirePacket>();
                var context=new RouteContext(session,(bytes,_)=>{
                    frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },(_,_)=>ValueTask.CompletedTask){NativeChannelInformation=true,ChannelId=saved?62:33};
                async Task List(params ushort[] expected)
                {
                    frames.Clear();
                    var result=await handler.HandleAsync(Packet(8,[255,255,2]),context,default);
                    Check.Equal("LocalEntryList",result.Outcome);
                    Check.True(frames.All(p=>p.Class==0)&&frames.Select(p=>p.Opcode).SequenceEqual(expected));
                    var roster=frames[0].Body;
                    Check.Bytes([2,0,(byte)context.ChannelId],roster[..3]);
                    Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(roster.AsSpan(7)));
                    Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(roster.AsSpan(13)));
                }
                await List(2,1767,173,108);
                if(saved)
                {
                    Check.Equal(384,frames[2].Body.Length);
                    Check.Equal((ushort)50,BinaryPrimitives.ReadUInt16LittleEndian(frames[2].Body.AsSpan(4+90*2)));
                }
                else Check.Bytes(new byte[12],frames[2].Body);
                await session.SubmitAsync(new LocalSelectCommand(0));
                await session.SubmitAsync(new LocalTownSyncCommand());
                await session.SubmitAsync(new LocalTownSyncCommand());
                Check.Equal(LocalEntryPhase.TownReady,session.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
                var options=entry.Routes().Single(p=>p.Key.Transport==TransportKind.Game&&p.Key.Class==1&&p.Key.Opcode==197).Value;
                var body=new byte[4+LocalGameOptionPackets.DataLength];
                BinaryPrimitives.WriteInt32LittleEndian(body,LocalGameOptionPackets.DataLength);
                body[4+74*2]=1;
                foreach(byte size in new byte[]{75,0,100,50,50})
                {
                    frames.Clear();
                    body[4+90*2]=size;
                    await options.HandleAsync(Packet(197,body),context,default);
                    Check.Equal(0,frames.Count);
                    Check.Bytes(body[4..],session.Snapshot.Get<LocalAccountSnapshot>()!.GameOptions.ToArray());
                }
                await session.SubmitAsync(new LocalReturnCommand());
                await List(2,1767);
                Check.Equal((byte)0x0C,frames[0].Body[^42]);
                await f.Store.ReleaseOwnerAsync(session.Id,default);
            }
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static async Task RosterQueries()
    {
        var f=await QuestCinematicTests.Fixture.Create("roster-queries");
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        await using var session=new GameSession(8,new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates()));
        await session.SubmitAsync(new LocalLoginCommand());
        using var entry=new LocalEntryModule(f.Store,[],()=>0);
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>
        {
            frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            (ushort Op,byte Error,int Size)[] empty=[(2,0,16),(16,4,16),(17,1,16),(41,22,8),(44,2,16),
                (45,4,16),(120,2,8),(140,1,16),(143,2,16),(201,4,8),(206,17,4),(256,2,16),(352,1,16),
                (737,1,16),(897,1,8),(907,4,8),(908,4,16),(1122,2,16),(1445,1,16),(1772,1,8),(1830,2,4)];
            var source=entry.Routes().Where(p=>p.Key.Transport==TransportKind.Game&&p.Key.Opcode is 4 or 120 or 143).ToList();
            var inner=new EntryReply();
            foreach(var (op,_,_) in empty.Where(row=>row.Op is not (120 or 143)))
                source.Add(new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),inner));
            var routes=NativeFinishedModule.Routes(source).ToDictionary(p=>p.Key.Opcode,p=>p.Value);
            async Task Send(ushort op,byte[] body)
            {
                frames.Clear();
                await routes[op].HandleAsync(Packet(op,body),context,default);
                Check.True(frames.All(p=>p.Sequence==1));
            }
            async Task Single(ushort op,byte[] body,byte error,int size)
            {
                await Send(op,body);
                var ack=frames.Single();
                Check.Equal(((byte)1,op),(ack.Class,ack.Opcode));
                var expected=new byte[size];
                if(error==0)expected[0]=1;else expected[1]=error;
                Check.Bytes(expected,ack.Body);
            }
            await Single(4,[9,0],2,2);
            foreach(var (op,error,size) in empty)await Single(op,op==143?new byte[6]:[],error,size);
            Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected is null);
            byte[] guild=[1,0,1,0,0,0,0,0],loading=Hex("AC00000000000000D5EC45400104000000000000000000000000000000000000");
            if(NativeFinishedModule.FirstLoginMode)
            {
                await Single(433,[],7,8);
                await Single(433,new byte[16],7,8);
                await Send(433,[6,1,2,3,4,5,6]);
                // 本夹具唯一角色为 22 级：不是满级远征候选，选角前保持已证的 112 字节短表。
                Check.Equal(112,frames.Single().Body.Length);
                await Single(637,[],0,8);
                await Single(637,new byte[16],2,8);
                await Single(1499,guild,2,8);
                await Single(1873,loading,1,8);
            }
            await session.SubmitAsync(new LocalSelectCommand(0));
            Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected is not null);
            if(NativeFinishedModule.FirstLoginMode)
            {
                // 选角后仍是同一个 22 级角色，C433 不得凭空多出候选行。
                await Send(433,[6,1,2,3,4,5,6]);
                Check.Equal(112,frames.Single().Body.Length);
            }
            await Send(201,[]);
            Check.Equal((ushort)143,frames.Single().Opcode); // forwarded to the original test handler
            if(NativeFinishedModule.FirstLoginMode)
            {
                await Send(1499,guild);
                Check.Bytes([1,1,0,0,0,0,0,0],frames.Single().Body);
                await Send(1873,loading);
                // 本夹具没有活动存档，只应答，不推与存档不符的 N2035；真实状态页由 WiseDnfLifeTests 核对。
                Check.Equal((ushort)1873,frames.Single().Opcode);
            }
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static Task LoginVisibility108()
    {
        var push=NativeFinishedTemplates.AfterSelect.Single(p=>p.Opcode==108);
        var projected=NativeEventListTemplate.WithoutEvent(push.Body,2531);
        Check.Equal((ushort)20,new PacketReader(push.Body).U16());
        Check.Equal((ushort)19,new PacketReader(projected).U16());
        // Independently checked projection of the built-in list: 19 events, both extras, one alignment byte.
        Check.Equal(1524,projected.Length);
        Check.Bytes(Hex("703D4700D5CBBF9B24031279441C49D165D77123BB387F899F4540A2371095DA"),
            System.Security.Cryptography.SHA256.HashData(projected));
        var off=NativeEventListTemplate.WithoutEvent(projected,2520);
        foreach(var schedule in new[]{LocalBattlePassSchedule.Disabled,new LocalBattlePassSchedule(1,2),
            new LocalBattlePassSchedule(int.MaxValue-1,int.MaxValue)})
            Check.Bytes(NativeEventListTemplate.WithEvent(off,2378),NativeFinishedModule.PushBody(push,null,schedule));
        var sent=NativeFinishedModule.PushBody(push,null,LocalBattlePassSchedule.Permanent);
        // 公会红包页签的活动 2378 加在最前，其余行原样保留。
        Check.Equal((ushort)20,new PacketReader(sent).U16());Check.Equal((ushort)2378,new PacketReader(sent.AsSpan(2)).U16());
        var live=NativeEventListTemplate.WithoutEvent(sent,2378);
        Check.Bytes(off,NativeEventListTemplate.WithoutEvent(live,2520));
        Check.Equal(projected.Length,live.Length);
        var original=new PacketWriter().U32(1796508000).U32(1800568800).Bytes();
        int at=projected.AsSpan().IndexOf(original);
        Check.True(at>=0);
        Check.Equal(1577808000u,BitConverter.ToUInt32(live,at));
        Check.Equal((uint)int.MaxValue,BitConverter.ToUInt32(live,at+4));
        Check.Equal((uint)int.MaxValue,BitConverter.ToUInt32(live,live.Length-49));
        Check.Throws<ProtocolException>(()=>NativeEventListTemplate.WithoutEvent(push.Body,2531,(2u,1u)));
        return Task.CompletedTask;
    }

    private static Task VisibilityTemplate108()
    {
        static byte[] Project(byte[] body)=>NativeEventListTemplate.WithoutEvent(body,2531);
        // The same two bytes as the excluded ID inside a DSTR or extra must not be touched.
        var id=new PacketWriter().U16(2531).Bytes();
        var other=new PacketWriter().U16(2520).U32(0).Block(id).Block([]).U8(0).Bytes();
        var removed=new PacketWriter().U16(2531).U32(0).Block([]).Block([]).U8(0).Bytes();
        var extra=new PacketWriter().U16(2520).U32(2531).Raw(new byte[44]).Bytes();
        var original=new PacketWriter().U16(2).Raw(removed).Raw(other).U8(2)
            .U16(2531).Raw(new byte[48]).Raw(extra).U8(0).Bytes();
        var expected=new PacketWriter().U16(1).Raw(other).U8(1).Raw(extra).Raw(new byte[2]).Bytes();
        Check.Bytes(expected,Project(original));
        Check.Bytes(expected,Project(expected));
        removed[^1]=2;
        Check.Throws<ProtocolException>(()=>Project(new PacketWriter().U16(1).Raw(removed).U8(0).U16(0).Bytes()));
        Check.Throws<ProtocolException>(()=>Project(original[..^4]));
        original[^1]=1;
        Check.Throws<ProtocolException>(()=>Project(original));
        return Task.CompletedTask;
    }

    private static byte[] Hex(string hex)=>Convert.FromHexString(hex);
    private static byte[] Frame(ushort opcode,byte[] body)=>PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,1,body);
    private static WirePacket Decode(byte[] frame)=>PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ClientToServer);
    private static WirePacket Packet(ushort opcode,byte[] body)=>Decode(Frame(opcode,body));
    private static IBodyProbe Probe(ushort opcode)
    {
        var probe=BodyProbes.For(opcode);
        Check.True(probe is not null,"Missing body probe for op"+opcode);
        return probe!;
    }
    private static void Accepts(ushort opcode,byte[] body)=>
        Check.True(Probe(opcode).Accepts(Packet(opcode,body)),"op"+opcode+" must accept its application body");
    private static void Rejects(ushort opcode,byte[] body)=>
        Check.True(!Probe(opcode).Accepts(Packet(opcode,body)),"op"+opcode+" must reject a truncated or nonzero-tail body");
    private static int FirstCandidateBodyLength(ushort opcode,byte[] wireBody)=>
        Decode(NativeGameCodec.LengthCandidates(Frame(opcode,wireBody)).First()).Body.Length;
    // Mirrors TcpServer.DispatchAsync: first candidate accepted by the probe wins;
    // without a probe the first candidate is taken, and no accepted cut keeps the padded frame.
    private static (WirePacket Packet,byte[] Raw) Select(byte[] wire)
    {
        var fallback=Decode(wire);
        foreach(var cut in NativeGameCodec.LengthCandidates(wire))
        {
            var trial=Decode(cut);
            var probe=BodyProbes.For(trial.Opcode);
            if(probe is null)return (trial,cut);
            if(probe.Accepts(trial))return (trial,cut);
        }
        return (fallback,wire);
    }
    internal static WirePacket Selected(ushort opcode,byte[] wireBody,byte[] expectedBody)
    {
        Accepts(opcode,expectedBody);
        var selected=Select(Frame(opcode,wireBody));
        Check.Bytes(expectedBody,selected.Packet.Body);
        return selected.Packet;
    }

    private static Task AvatarUpgrade()
    {
        _=LocalUniqueAvatarModule.Routes((_,_)=>{}).ToArray();
        _=LocalAbsoluteAvatarModule.Routes((_,_,_)=>{}).ToArray();
        foreach(uint mode in new uint[]{0,1,2})
        {
            var raw=new PacketWriter().Raw(new byte[13]).U32(mode).U32(mode==1?uint.MaxValue:65u)
                .U32(1).U32(2).U32(0).U32(300).U32(4).U32(1).Bytes();
            byte[] wire=[..raw,0,0,0];
            Check.Equal(42,FirstCandidateBodyLength(1787,wire));
            var request=LocalUniqueAvatarPackets.Read(Selected(1787,wire,raw).Body);
            Check.Equal((int)mode,request.Mode);Check.Equal(1,request.Season);
            Rejects(1787,raw[..42]);Rejects(1787,[..raw,1]);
        }
        var absolute=new PacketWriter().Raw(new byte[13]).U16(65).U8(0).U32(300).U16(4).U16(1)
            .U16(0).U32(100).Raw(new byte[114]).Bytes();
        Check.Equal(144,Selected(1113,absolute,absolute).Body.Length);
        Rejects(1113,absolute[..143]);
        // Real four-input compound. Retain the initialized fields and trailing
        // zero count only. The client leaves the other bytes uninitialized.
        var four=new PacketWriter().Raw(new byte[13])
            .Raw(Hex("4D0000B7DCEE17000004000200BB2BEF1703007E52EF1704006B79EF1709006B04EF17"))
            .Raw(new byte[92]).U32(1).Bytes();
        Check.Equal(141,FirstCandidateBodyLength(1113,four));
        var compound=LocalAbsoluteAvatarPackets.Read(Selected(1113,four,four).Body);
        Check.Equal((ushort)77,compound.Source);Check.Equal((ushort)0,compound.Ability);
        Check.True(compound.Inputs.Select(x=>(int)x.Slot).SequenceEqual(new[]{2,3,4,9}));
        return Task.CompletedTask;
    }
    private static Task BuffEquipment()
    {
        _=LocalBuffRegistrationModule.Routes([]).ToArray();
        var real=Hex("00000C000A000000");
        Check.Equal(5,FirstCandidateBodyLength(1421,real));
        Check.Equal(new LocalBuffRegistrationDto(0,12,0,10),LocalBuffRegistrationPackets.Read(Selected(1421,real,real[..6]).Body));
        var avatar=Hex("0000000100000000");
        Check.Equal(new LocalBuffRegistrationDto(0,0,1,0),LocalBuffRegistrationPackets.Read(Selected(1421,avatar,avatar[..6]).Body));
        var clear=Hex("00000C31FFFF0000");
        Check.Equal(new LocalBuffRegistrationDto(0,12,49,65535),LocalBuffRegistrationPackets.Read(Selected(1421,clear,clear[..6]).Body));
        Rejects(1421,real[..5]);
        Rejects(1421,[..real[..6],1]);
        return Task.CompletedTask;
    }
    private static Task GoldPotAndUnlock()
    {
        _=LocalLotteryModule.Routes().ToArray();
        _=LocalAssetsModule.Routes([]).ToArray();
        var pot=Hex("00006E0000000000");
        Check.Equal(3,FirstCandidateBodyLength(27,pot));
        Rejects(27,pot[..3]);
        Rejects(27,Hex("00006E0000000100"));
        var request=LocalLotteryPackets.Read(Selected(27,pot,pot).Body);
        Check.True(request.GoldPot);Check.Equal((ushort)110,request.SourceSlot);
        Check.Equal((ushort)65,LocalLotteryPackets.Read(Select(Frame(27,Hex("00004100"))).Packet.Body).SourceSlot);
        var unlock=Hex("00110000000000000000000000000000");
        Check.Equal(2,FirstCandidateBodyLength(268,unlock));
        Rejects(268,unlock[..2]);
        Check.Equal((ushort)17,LocalItemProtectionPackets.ReadUnlock(Selected(268,unlock,unlock).Body).Slot);
        return Task.CompletedTask;
    }

    private static Task EmblemAndItemFields()
    {
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            _=LocalEmblemModule.Routes().ToList();
            _=LocalTeleportModule.Routes().ToList();
            _=LocalAvatarDrillModule.Routes((_,_)=>{}).ToList();
            _=LocalEmblemCompoundModule.Routes(_=>{}).ToList();
            _=NativeFinishedModule.Routes([]).ToList();
            _=new LocalQuestTicketModule(null!).Routes([]).ToList();
            void Verify(ushort op,byte[] body)
            {
                int block=Cn115CipherDispatch.Slots[Cn115CipherDispatch.SelectAlgo(op)].BlockSize;
                var padded=new byte[(body.Length+block-1)/block*block];body.CopyTo(padded,0);
                Selected(op,padded,body);
                Rejects(op,[]);Rejects(op,body[..^1]);Rejects(op,[..body,1]);
            }
            Verify(201,new PacketWriter().U8(3).U16(9).U32(11).U8(1).U16(289).U32(12).U8(0).Bytes());
            Verify(907,new PacketWriter().U16(9).U32(11).U8(1).U16(289).U32(12).U8(0).Bytes());
            Verify(908,new PacketWriter().U16(9).U32(11).U16(65).Bytes());
            var teleport=new PacketWriter().U16(65).U32(11).U8(0).U32(30).U8(3).U16(10).U16(0).Bytes();
            Selected(237,teleport,teleport);Rejects(237,teleport[..^1]);
            int stride=Cn115CipherDispatch.Slots[Cn115CipherDispatch.SelectAlgo(237)].BlockSize;
            Selected(237,[..teleport,1,..new byte[stride-1]],[..teleport,1]);
            Rejects(237,[..teleport,1,1]);
            Verify(206,new PacketWriter().U16(0).U32(11).U16(65).Bytes());
            Verify(256,new PacketWriter().U8(2).U32(2500000).U16(289).U32(2500001).U16(290).Bytes());
            var potion=new PacketWriter().U16(65).U8(0).U32(11).U32(12).U32(0).Bytes();
            Verify(44,potion);Accepts(44,[..potion,0]);
            Verify(507,Hex("420000000000003A0000000000000000000000"));
        }
        finally{NativeGameCodec.Enabled=previous;}
        return Task.CompletedTask;
    }
    private static Task QuestTicket507()
    {
        // Every op507 wrapper shares the 19-byte reader, so the probe is registered once for the opcode.
        _=new LocalQuestTicketModule(null!).Routes([]).ToList();
        var fatigue=Hex("420000000000003A0000000000000000000000");
        var coupon=Hex("46000000000000820000000000000000000000");
        var fatigueWire=Hex("420000000000003A000000000000000000000000000000000000000000000000");
        Accepts(507,fatigue);
        Accepts(507,coupon);
        Rejects(507,fatigue[..17]);
        Rejects(507,fatigue[..18]);
        Rejects(507,fatigue.Concat(new byte[]{1}).ToArray());
        // Without the probe the first candidate is 17 bytes; the probe selects the 19-byte body.
        Check.Equal(17,FirstCandidateBodyLength(507,fatigueWire));
        var selected=Selected(507,fatigueWire,fatigue);
        Check.Equal((ushort)0x42,LocalQuestTicketPackets.Read(selected.Body).Slot);
        Check.Equal(58u,LocalQuestTicketPackets.Read(selected.Body).Action);
        var couponWire=coupon.Concat(new byte[13]).ToArray();
        Check.Equal(17,FirstCandidateBodyLength(507,couponWire));
        var selectedCoupon=Selected(507,couponWire,coupon);
        var dto=LocalQuestTicketPackets.Read(selectedCoupon.Body);
        Check.Equal((ushort)0x46,dto.Slot);Check.Equal(130u,dto.Action);
        return Task.CompletedTask;
    }

    private static Task FateExchange707()
    {
        _=LocalFateExchangeModule.Routes().ToList();
        var native4=Hex("02000000");
        var reference8=Hex("0200000000000000");
        Accepts(707,native4);
        Accepts(707,reference8);
        Rejects(707,Hex("02"));
        Rejects(707,Hex("020000"));
        Rejects(707,Hex("02000000FF000000"));
        // Native wire is the 4-byte U32 padded to an 8-byte block; the probe keeps the shortest native shape.
        Check.Equal(1,FirstCandidateBodyLength(707,reference8));
        var selected=Selected(707,reference8,native4);
        var request=LocalFateExchangePackets.ReadCounts707(selected.Body);
        Check.Equal(2u,request.Npc);Check.Equal(LocalFateExchangeCountsRequestShape.Native4,request.Shape);
        Check.Equal(LocalFateExchangeCountsRequestShape.Reference8,LocalFateExchangePackets.ReadCounts707(reference8).Shape);
        return Task.CompletedTask;
    }

    private static Task BattlePassBodies()
    {
        _=LocalBattlePassModule.Routes([],()=>null).ToList();
        var mission=Hex("0000000000000000210000000000020001000000000000000000000000");
        var missionWire=Hex("0000000000000000210000000000020001000000000000000000000000000000");
        Check.Equal(29,mission.Length);
        Rejects(1767,mission[..28]);
        Rejects(1767,mission.Concat(new byte[]{1}).ToArray());
        var invalid=mission.ToArray();invalid[24]=1;Rejects(1767,invalid);
        Check.Equal(17,FirstCandidateBodyLength(1767,missionWire));
        var selected=Selected(1767,missionWire,mission);
        Check.Equal(((byte)0,(ushort)2,1,0),LocalBattlePassPackets.ReadMission(selected.Body));

        // 1768 claim bodies are 19 bytes padded to a 32-byte wire body; the 19-byte reader needs the probe.
        foreach(string claimHex in new[]{"0000E69D00000000C8F4074501000001000000","4031C8960000000000822C3100010001000000"})
        {
            var claim=Hex(claimHex);
            var claimWire=claim.Concat(new byte[13]).ToArray();
            Check.Equal(17,FirstCandidateBodyLength(1768,claimWire));
            var picked=Selected(1768,claimWire,claim);
            _=LocalBattlePassPackets.ReadClaim(picked.Body);
            Rejects(1768,claim[..18]);
            Rejects(1768,claim.Concat(new byte[]{1}).ToArray());
        }

        // 1772 native bodies are 16 bytes; the native reader accepts 14..16 bytes and the mode stays at [13].
        bool wasEnabled=NativeGameCodec.Enabled;
        NativeGameCodec.Enabled=true;
        try
        {
            var mode2=Hex("07000000000000000000000000020000");
            Accepts(1772,mode2);
            var picked2=Select(Frame(1772,mode2));
            Check.Equal(14,picked2.Packet.Body.Length);
            Check.Equal(((byte)2,(byte)0),LocalBattlePassPackets.ReadSocial(picked2.Packet.Body));
            var mode0=Hex("07000000000000000000000000000000");
            Check.Equal(9,FirstCandidateBodyLength(1772,mode0));
            var picked0=Select(Frame(1772,mode0));
            Check.Equal(14,picked0.Packet.Body.Length);
            Check.Equal(((byte)0,(byte)0),LocalBattlePassPackets.ReadSocial(picked0.Packet.Body));
        }
        finally { NativeGameCodec.Enabled=wasEnabled; }
        return Task.CompletedTask;
    }

    private static Task LuckyBoxGaugeQuery()
    {
        _=LocalAncientHeroLuckyBoxModule.Routes([]).ToArray();
        byte[] request=[1,2,3,4,5,6,7,8,9,10,0,0,0];
        Selected(1831,[..request,0,0,0],request);
        request[12]=1;
        Selected(1831,[..request,0,0,0],request);
        Rejects(1831,request[..12]);
        Rejects(1831,[..request,1]);
        return Task.CompletedTask;
    }

    private static async Task NativeCraftFields()
    {
        bool previous=NativeGameCodec.Enabled;
        NativeGameCodec.Enabled=true;
        try
        {
            _=LocalEquipmentCraftModule.Routes().ToList();
            foreach(ushort op in new ushort[]{80,430,272,1734,205,1722,1538})Rejects(op,[]);
            byte[] randomBook=[2,1,0,1,0,0,0,2,0,2,0,0,0,0,0,0,0,0];
            Rejects(205,randomBook[..17]);
            Selected(205,[..randomBook,..new byte[14]],randomBook);
            await EquipmentUpgrade80();
            await EquipmentCraftOthers();
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static Task EquipmentUpgrade80()
    {
        _=LocalEquipmentCraftModule.Routes().ToList();
        var captured=Hex("000310006C59D9176F01FFFF08000000DDAAD1BFB0F3CDC8FFFFFFFF");
        Accepts(80,captured);
        Rejects(80,captured[..27]);
        Rejects(80,captured.Concat(new byte[]{1}).ToArray());
        var selected=Selected(80,captured,captured);
        var request=LocalEquipmentCraftPackets.ReadUpgrade(selected.Body);
        Check.Equal((byte)0,request.Method);Check.Equal((byte)3,request.List);Check.Equal((ushort)16,request.Slot);
        Check.Equal((short)-1,request.ProtectionSlot);Check.Equal((short)-1,request.Npc);Check.Equal((short)-1,request.NpcMaterialSlot);
        // Trailing zero slots are a legal tail: the first candidate is 25 bytes, the probe keeps 28.
        var zeroTail=(byte[])captured.Clone();
        Array.Clear(zeroTail,24,4);
        Check.Equal(25,FirstCandidateBodyLength(80,zeroTail));
        var picked=Select(Frame(80,zeroTail));
        Check.Bytes(zeroTail,picked.Packet.Body);
        var zero=LocalEquipmentCraftPackets.ReadUpgrade(picked.Packet.Body);
        Check.Equal((byte)3,zero.List);Check.Equal((short)0,zero.Npc);Check.Equal((short)0,zero.NpcMaterialSlot);
        return Task.CompletedTask;
    }

    private static Task EquipmentCraftOthers()
    {
        _=LocalEquipmentCraftModule.Routes().ToList();

        var forge=Hex("030C00785634120B00010000004100");
        var forgeWire=forge.Concat(new byte[1]).ToArray();
        Check.Equal(14,FirstCandidateBodyLength(430,forgeWire));
        var forged=Selected(430,forgeWire,forge);
        Check.Equal(new LocalEquipmentForgeRequest(3,12,0x12345678,11,"A",0),LocalEquipmentCraftPackets.ReadForge(forged.Body));
        Rejects(430,forge[..14]);
        Rejects(430,forge.Concat(new byte[]{1}).ToArray());

        var bead=Hex("004100030C0003010000");
        var beadWire=bead.Concat(new byte[6]).ToArray();
        Check.Equal(9,FirstCandidateBodyLength(272,beadWire));
        var enchanted=Selected(272,beadWire,bead);
        Check.Equal(new LocalEquipmentBeadRequest(0,65,3,12,259),LocalEquipmentCraftPackets.ReadBead(enchanted.Body));
        Rejects(272,bead[..9]);
        Rejects(272,bead.Concat(new byte[]{1}).ToArray());

        var book=Hex("001A00C0D5FB0549000605000003");
        var bookWire=book.Concat(new byte[2]).ToArray();
        Check.Equal(14,FirstCandidateBodyLength(205,bookWire));
        var booked=Selected(205,bookWire,book);
        Check.Equal(new LocalEquipmentAmplifyBookRequest(0,26,100390336,73,1286,3,""),LocalEquipmentCraftPackets.ReadAmplifyBook(booked.Body));
        Rejects(205,book[..13]);
        Rejects(205,book.Concat(new byte[]{1}).ToArray());
        var zeroOption=Hex("001A00C0D5FB0549000605000000");
        var zeroOptionWire=zeroOption.Concat(new byte[2]).ToArray();
        Check.Equal(11,FirstCandidateBodyLength(205,zeroOptionWire));
        var pickedOption=Selected(205,zeroOptionWire,zeroOption);
        Check.Equal((byte)0,LocalEquipmentCraftPackets.ReadAmplifyBook(pickedOption.Body).SelectedOption);

        var remodel=Hex("000C00785634120B00");
        var remodelWire=remodel.Concat(new byte[7]).ToArray();
        Check.Equal(8,FirstCandidateBodyLength(1734,remodelWire));
        var remodeled=Selected(1734,remodelWire,remodel);
        Check.Equal(new LocalEquipmentRemodelRequest(0,12,0x12345678,11),LocalEquipmentCraftPackets.ReadRemodel(remodeled.Body));
        Rejects(1734,remodel[..8]);
        Rejects(1734,remodel.Concat(new byte[]{1}).ToArray());
        var zeroMaterial=Hex("000C00785634120000");
        var zeroMaterialWire=zeroMaterial.Concat(new byte[7]).ToArray();
        Check.Equal(7,FirstCandidateBodyLength(1734,zeroMaterialWire));
        var pickedRemodel=Selected(1734,zeroMaterialWire,zeroMaterial);
        Check.Equal((short)0,LocalEquipmentCraftPackets.ReadRemodel(pickedRemodel.Body).MaterialSlot);
        var inherit=Hex("1900A842F7052500E9A7F6052BA23F1D");
        var parsed=LocalEquipmentCraftPackets.ReadInherit(Selected(1722,inherit,inherit).Body);
        Check.Equal(new LocalEquipmentInheritRequest(25,100090536,37,100050921,490709547),parsed);
        Check.Bytes(Hex("011900A842F7052500E9A7F605"),LocalEquipmentCraftPackets.Inherited(
            parsed.MaterialSlot,parsed.MaterialId,parsed.TargetSlot,parsed.TargetId));
        Rejects(1722,inherit[..15]);
        Rejects(1722,[..inherit,1]);
        var npcTexture=Hex("190000FFFFFFFF");
        Check.Equal(new LocalEquipmentTextureRequest(25,0,uint.MaxValue),
            LocalEquipmentCraftPackets.ReadTexture(Selected(1538,[..npcTexture,..new byte[9]],npcTexture).Body));
        var portableTexture=Hex("1900042AA23F1D");
        Check.Equal(new LocalEquipmentTextureRequest(25,4,490709546),
            LocalEquipmentCraftPackets.ReadTexture(Selected(1538,[..portableTexture,..new byte[9]],portableTexture).Body));
        // A zero device is a business rejection, not a truncated NPC request.
        var noDevice=Hex("19000000000000");
        Check.Equal(0u,LocalEquipmentCraftPackets.ReadTexture(Selected(1538,[..noDevice,..new byte[9]],noDevice).Body).DeviceId);
        Rejects(1538,npcTexture[..6]);
        Rejects(1538,[..npcTexture,1]);
        Check.Bytes([1],LocalEquipmentCraftPackets.TextureChanged());
        return Task.CompletedTask;
    }

    private static Task ExistingProbes()
    {
        bool wasEnabled=NativeGameCodec.Enabled;
        NativeGameCodec.Enabled=true;
        try
        {
            _=NativeFinishedModule.Routes([]).ToList();
            _=LocalCommerceModule.Routes().ToList();
            _=LocalFateExchangeModule.TradingRoutes().ToArray();
            _=LocalNativeGapModule.Routes([],null).ToArray();
            // 233256 #484：任务 6532、次数 2，不注册探针会先裁成 5 字节。
            var title=Hex("84190000020000000000000000000000");
            Check.Equal(5,FirstCandidateBodyLength(409,title));
            Selected(409,title,title[..8]);
            // 012611 #667：精锐编成 531 字节补到 532，最后一格技能全 0。
            var squad=new byte[532];squad[13]=2;squad[15]=1;squad[19]=1;
            Selected(1718,squad,squad[..531]);
            var burning=Hex("0100000000000000");
            Check.Equal(1,FirstCandidateBodyLength(LocalBurningFatigueModule.RequestOpcode,burning));
            Selected(LocalBurningFatigueModule.RequestOpcode,burning,burning);
            var menu=Hex("61020000000000000000000000000000");
            Check.Equal(609u,LocalCommercePackets.ReadTradingNpc(Selected(885,menu,menu[..4]).Body));
            Rejects(885,menu[..2]);Rejects(885,[..menu[..4],1]);
            Check.Equal(193,LocalCommercePackets.TradingMenu(609).Length);
            var trade=Hex("6C029B0001000000FFFFFFFF610200000100000000000000");
            Check.Equal(new LocalNpcBuyRequest(10158700,1,uint.MaxValue,609,1),
                LocalCommercePackets.ReadBuy(Selected(21,trade,trade[..17]).Body));
            Rejects(21,trade[..16]);
            Rejects(21,[..trade[..17],1]);

            // op19: 28-byte move body padded to 32; zero state bytes show why the probe is needed.
            var move=ProtocolTests.Sample("retry_pcap0692_C2S_op19.bin")[13..];
            Check.Equal(28,move.Length);
            var paddedMove=move.Concat(new byte[4]).ToArray();
            Check.Equal(28,FirstCandidateBodyLength(19,paddedMove));
            Check.Bytes(move,Select(Frame(19,paddedMove)).Packet.Body);
            var zeroState=(byte[])move.Clone();zeroState[^1]=0;zeroState[^2]=0;
            var zeroStateWire=zeroState.Concat(new byte[4]).ToArray();
            Check.Equal(26,FirstCandidateBodyLength(19,zeroStateWire));
            var pickedMove=Select(Frame(19,zeroStateWire));
            Check.Bytes(zeroState,pickedMove.Packet.Body);
            Rejects(19,move[..27]);
            Rejects(19,move.Concat(new byte[]{1}).ToArray());

            // op23: 8-byte repair body padded to 16 by the 16-byte block.
            var repair=Hex("030C00FFFF000000");
            var repairWire=repair.Concat(new byte[8]).ToArray();
            Check.Equal(5,FirstCandidateBodyLength(23,repairWire));
            var repaired=Selected(23,repairWire,repair);
            Check.Equal(new LocalEquipmentRepairRequest(3,12,(ushort)0xFFFF,0,0),LocalEquipmentRepairPackets.Read(repaired.Body));
            Rejects(23,repair[..7]);
            Rejects(23,repair.Concat(new byte[]{1}).ToArray());

            // op160: captured 8-byte zero-tail use and 6-byte application body are both accepted; selection takes 6.
            var gift=Hex("420001000000");
            var giftWire=Hex("4200010000000000");
            Accepts(160,gift);
            Accepts(160,giftWire);
            Check.Equal(3,FirstCandidateBodyLength(160,giftWire));
            var used=Selected(160,giftWire,gift);
            Check.Equal((ushort)66,LocalCommercePackets.ReadGiftBoxUse(used.Body).Slot);
            Rejects(160,gift[..5]);
            Rejects(160,Hex("4200010000000001"));
            return Task.CompletedTask;
        }
        finally { NativeGameCodec.Enabled=wasEnabled; }
    }

    private static Task SkillAndQuestBodies()
    {
        _=LocalSkillsModule.Routes([],null).ToList();
        _=new LocalQuestsModule(null!,null!).Routes([]).ToList();

        // op29 auto skill allocation captured from the real 37.9.13 client: 35 rows (143 bytes
        // including mode) + a 4-byte suffix + 5 zero pad bytes = 152-byte wire body.
        var trainingWire=Hex("0023BA00000A1300000A0A0000012800000A4C000013180000241700000AF90000010800002B1F000001160100016700001F5100001C4F000021190000090D00001D4000002B4100002D2200000A110000010B0000012E0000093A00002E10000030050000311400002B4D00002B01000005A6000005A8000005A70000058F000001A1000003180100059E00000301CD6310350000000000");
        var training=trainingWire[..147];
        Accepts(29,training);
        Rejects(29,training[..146]);
        Rejects(29,training.Concat(new byte[]{1}).ToArray());
        Check.Equal(147,FirstCandidateBodyLength(29,trainingWire));
        var trained=Selected(29,trainingWire,training);
        var trainingRequest=LocalSkillsPackets.ReadTraining(trained.Body);
        Check.Equal((byte)0,trainingRequest.Tree);
        Check.Equal((byte)1,trainingRequest.Mode);
        Check.Equal(35,trainingRequest.Entries.Length);
        Check.Bytes(Hex("CD631035"),trainingRequest.Suffix);

        // op483 reset/initialize: two captured 8-byte zero-padded bodies, both selected as 2 bytes.
        // The all-zero body trims to a 1-byte first candidate; the probe rejects it and keeps 2.
        var resetWire=Hex("0000000000000000");
        Check.Equal(1,FirstCandidateBodyLength(483,resetWire));
        Rejects(483,Hex("00"));
        var reset=LocalSkillsPackets.ReadReset(Selected(483,resetWire,Hex("0000")).Body);
        Check.Equal(((byte)0,(byte)0),(reset.Tree,reset.Action));
        var autoWire=Hex("0001000000000000");
        Check.Equal(2,FirstCandidateBodyLength(483,autoWire));
        var automatic=LocalSkillsPackets.ReadReset(Selected(483,autoWire,Hex("0001")).Body);
        Check.Equal(((byte)0,(byte)1),(automatic.Tree,automatic.Action));

        // op31 accept and op32 abandon echo the opcode then the quest id; both are 4-byte
        // application bodies padded to 16 bytes.
        var acceptWire=Hex("1F007830000000000000000000000000");
        Check.Equal(4,FirstCandidateBodyLength(31,acceptWire));
        var accepted=LocalQuestsPackets.ReadId(Selected(31,acceptWire,Hex("1F007830")).Body,31);
        Check.Equal((ushort)0x3078,accepted);
        // The low byte of quest 0x003E is nonzero, so the first candidate is 3 bytes and
        // the probe has to keep the 4-byte opcode+id body.
        var abandonWire=Hex("20003E00000000000000000000000000");
        Check.Equal(3,FirstCandidateBodyLength(32,abandonWire));
        Rejects(32,Hex("20003E"));
        var abandoned=LocalQuestsPackets.ReadId(Selected(32,abandonWire,Hex("20003E00")).Body,32);
        Check.Equal((ushort)0x003E,abandoned);

        // op34 completion: 10-byte application body padded to 16 bytes.
        var completeWire=Hex("2200550CFFFF0100FFFF000000000000");
        Check.Equal(10,FirstCandidateBodyLength(34,completeWire));
        var completed=Selected(34,completeWire,Hex("2200550CFFFF0100FFFF"));
        var completion=LocalQuestsPackets.ReadComplete(completed.Body);
        Check.Equal((ushort)0x0C55,completion.Id);
        return Task.CompletedTask;
    }

    private static Task ClassChange777()
    {
        _=new LocalClassChangeModule(null!).Routes().ToList();
        // Real 37.9.13 client after a skill reset: wire body 16 bytes, application body 15 bytes.
        // The final mode byte is zero, so the first candidate is only 14 bytes and the probe keeps 15.
        var wire=Hex("0048e20300000000c00aa7a100030000");
        var body=wire[..15];
        Accepts(777,body);
        Rejects(777,body[..14]);
        Rejects(777,body.Concat(new byte[]{1}).ToArray());
        Check.Equal(14,FirstCandidateBodyLength(777,wire));
        var selected=Selected(777,wire,body);
        var replacement=LocalClassChangePackets.ReadReplacement(selected.Body);
        Check.Equal((byte)3,replacement.Grow);
        Check.Equal((byte)0,replacement.Mode);
        Check.Bytes(body[..13],replacement.Opaque.ToArray());

        // The sibling class-change bodies end in zero fields as well.
        var change=Hex("0102030405060708090A0B0C0D00");
        var changeWire=change.Concat(new byte[]{0,0}).ToArray();
        Check.Equal(13,FirstCandidateBodyLength(1880,changeWire));
        Check.Equal(14,Selected(1880,changeWire,change).Body.Length);
        var ticket=Hex("01000200");
        var ticketWire=ticket.Concat(new byte[4]).ToArray();
        Check.Equal(3,FirstCandidateBodyLength(494,ticketWire));
        var pickedTicket=Selected(494,ticketWire,ticket);
        Check.Equal((ushort)1,LocalClassChangePackets.ReadTicket(pickedTicket.Body).Slot);
        return Task.CompletedTask;
    }

    private static Task FatigueProjection036()
    {
        static LocalAccountSnapshot Account(ushort fatigue)
        {
            var stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty
                .Add("vitality",267).Add("spirit",213).Add("jump_power",4300).Add("light_resistance",-200)
                .Add("mp_regen_speed",600).Add("dark_resistance",200).Add("fire_resistance",0)
                .Add("inventory_limit",492000).Add("attack_speed",8500).Add("weight",500000)
                .Add("intelligence",213).Add("hit_recovery",6060).Add("mp_max",12900).Add("strength",267)
                .Add("hp_regen_speed",0).Add("water_resistance",0).Add("hp_max",13400)
                .Add("cast_speed",7000).Add("move_speed",8500));
            var character=new LocalCharacter(1,0,"fatigue-check",0,100,0,1,stats,1,1,0,0,0,0,"")
            {
                Gameplay=LocalGameplayProfile.Empty with
                {
                    Initialized=true,
                    Progression=LocalProgressionState.Empty with {Fatigue=fatigue,FatigueLimit=156,FatigueDay=20261215}
                }
            };
            return new("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        }
        // Both login (AfterBootstrap) and town-loading (AfterTownLoading) pushes carry 0/36.
        foreach(var push in new[]{NativeFinishedTemplates.AfterBootstrap.Single(p=>p.Opcode==36),NativeFinishedTemplates.AfterTownLoading.Single(p=>p.Opcode==36)})
        {
            Check.Equal("00009C00000000000000",push.Hex);
            // Remaining fatigue 106 of limit 156 means used 50 (0x32); the client applies this instead of the captured full bar.
            Check.Bytes(Hex("32009C00000000000000"),NativeFinishedModule.PushBody(push,Account(106)));
            Check.Bytes(Hex("00009C00000000000000"),NativeFinishedModule.PushBody(push,Account(156)));
            Check.Bytes(push.Body,NativeFinishedModule.PushBody(push,null));
        }
        var other=NativeFinishedTemplates.AfterBootstrap.First(p=>p.Opcode!=36);
        Check.Bytes(other.Body,NativeFinishedModule.PushBody(other,Account(106)));
        return Task.CompletedTask;
    }
}
