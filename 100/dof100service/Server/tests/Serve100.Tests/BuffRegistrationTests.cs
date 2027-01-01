using System.Buffers.Binary;
using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class BuffRegistrationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("BUFF registration independent native1421 1360 1361 bytes and UID source rules",Rules);
        yield return("BUFF registration rechecks wear eligibility and clears expired projections without an inventory move",Eligibility);
        yield return("BUFF registration Mode1 full and lightweight preserve learned selection in native field",ActorSelection);
        yield return("BUFF registration native Mode1 variable rows and skill pages preserve Mode3",NativeDetail);
        yield return("BUFF registration native self detail, room loading, replay and return to town",NativeRestore);
        yield return("BUFF registration SQLite repeat no writes rollback released preparation and retired owner",Transaction);
        yield return("BUFF registration unknown COMMIT retires owner and reads actual saved preference",Unknown);
    }
    internal sealed class NativeView
    {
        public ushort Skill;
        public readonly Dictionary<byte,(byte List,ushort Slot)> Items=[];
        public void Apply(ushort opcode,byte[] body)
        {
            int at=0;
            if(opcode==1361){ushort value=BinaryPrimitives.ReadUInt16LittleEndian(body);Skill=Skill==value?(ushort)0:value;at=2;}
            else Check.Equal((ushort)1360,opcode);
            int count=body[at++];
            for(int i=0;i<count;i++)
            {
                byte enabled=body[at++],part=body[at++],list=body[at++];ushort slot=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at));at+=2;
                if(enabled==0)Items.Remove(part);else Items[part]=(list,slot);
            }
            Check.Equal(body.Length,at);
        }
    }
    private static async Task ActorSelection()
    {
        var f=await LocalGmGameTests.New("buff-actor-selection");var original=f.Account.Selected!;
        var selected=original with {Gameplay=original.Gameplay with {BuffRegistration=new(12,ImmutableDictionary<byte,Guid>.Empty)}};
        var view=LocalEntryModule.View(selected);Check.Equal((ushort)12,view.BuffSkill);Check.Equal(0,view.Worn.Count);
        foreach(bool full in new[]{false,true})
        {
            byte[] body=LocalEntryPackets.Mode1(view,full),empty=LocalEntryPackets.Mode1(view with {BuffSkill=0},full);
            // Native Mode1:21-byte header, actorId2, EXP8, stats block4+92,
            // mask1, empty worn count1 and its U32 tail. Skill is U16@133.
            Check.Bytes([12,0,0],body[133..136]);Check.Equal(body.Length,empty.Length);
            Check.Equal((ushort)12,LocalEntryTests.WalkActor(body,1).BuffSkill);
            body[133]=body[134]=0;Check.Bytes(empty,body);
        }
        Check.Equal((ushort)0,LocalEntryModule.View(original).BuffSkill);
        Check.Equal((ushort)0,LocalEntryModule.View(selected with {Gameplay=selected.Gameplay with {Skills=[]}}).BuffSkill);
        Check.True(original.Gameplay.BuffRegistration is null);Check.Equal(12,selected.Gameplay.BuffRegistration!.Skill);
    }
    private static Task NativeDetail()
    {
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            for(int mask=0;mask<16;mask++)
            {
                bool pet=(mask&1)!=0,tag=(mask&2)!=0,runes=(mask&4)!=0;
                byte page=(byte)(mask>>3);
                var actor=new LocalCharacterView(7,"Tester",0,80,1,0,new byte[LocalEntryPackets.StatsBytes],true)
                {
                    BuffSkill=261,SkillStyle=page,Skills=[new(0,261,1)],SecondSkills=[new(0,262,2)],
                    Pet=pet?new(100330838,1,"",1,0,100,0,0,0,0,true):null,
                    NameTag=tag?new(2681313,0x6B2DF00E):null,SocketedRunes=runes?[11,0,22,0]:[]
                };
                var cleared=actor with {BuffSkill=0};
                Check.Bytes(LocalEntryPackets.Mode3(cleared),LocalEntryPackets.Mode3(actor));
                foreach(bool full in new[]{false,true})
                {
                    var body=LocalEntryPackets.Mode1(actor,full);
                    int rowsEnd=131+(pet?107:0)+(tag?103:0);
                    Check.Equal((byte)((pet?1:0)+(tag?1:0)),body[130]);
                    Check.Equal((byte)(runes?3:0),body[rowsEnd+4]);
                    int skill=rowsEnd+6+(runes?12:0);
                    Check.Bytes([0,5,1,0],body[(skill-1)..(skill+3)]);
                    Check.Bytes(actor.NameTag is {} name?LocalEquipmentPackets.NameTagStatus(name):new byte[8],body[(skill+3)..(skill+11)]);
                    Check.Bytes([page,1,5,1,1,1,6,1,2],body[(skill+19)..(skill+28)]);
                    body[skill]=body[skill+1]=0;
                    Check.Bytes(LocalEntryPackets.Mode1(cleared,full),body);
                }
            }
            return Task.CompletedTask;
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    private sealed class NativeRoute(Bootstrap boot):IFrameHandler
    {
        public LocalDungeonStatus Status=LocalDungeonStatus.Loaded;
        public LocalCharacterView? Detail;
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode==37)
                return await LocalDungeonFlow.SendAsync(packet,new(Status,boot.F.Account,boot.Run!),context,token);
            if(Detail is {} actor)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                    LocalActorProjection.Mode1(context,actor)),token);
                // C35 回城恢复在背包前后各发一次本人详情。
                if(packet.Opcode==35)
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                        LocalActorProjection.Mode1(context,actor,full:true)),token);
            }
            return new("Unchanged");
        }
    }
    private static async Task NativeRestore()
    {
        var boot=new Bootstrap();await using var owner=new GameSession(4,boot);
        var f=boot.F=await New("native-restore",owner.Id);
        var item=LocalItemRules.All(f.Assets).First();
        var registered=LocalBuffRegistrationRules.Plan(f.Account,f.Assets,new(12,12,0,item.Slot),new LocalGameplayRulesTests.SkillsCatalog(),1);
        f.Account=f.Account with {Selected=registered};
        var view=new NativeView();var frames=new List<ushort>();
        var context=new RouteContext(owner,(bytes,ct)=>
        {
            var frame=PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient);
            if(frame.Class==0&&frame.Opcode==2&&BinaryPrimitives.ReadUInt16LittleEndian(frame.Body.AsSpan(26))==registered.Id)
            {
                view.Items.Clear();view.Skill=BinaryPrimitives.ReadUInt16LittleEndian(frame.Body.AsSpan(137));
            }
            if(frame.Opcode is 1360 or 1361){frames.Add(frame.Opcode);view.Apply(frame.Opcode,frame.Body);}
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var inner=new NativeRoute(boot);
            var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,143);
            var handler=LocalBuffRegistrationModule.Routes([new(key,inner)],()=>DateTimeOffset.FromUnixTimeSeconds(1)).First().Value;
            async Task Expect(ushort opcode,params ushort[] expected)
            {
                frames.Clear();
                await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,1,false,[],[]),context,default);
                Check.True(frames.SequenceEqual(expected));
                Check.Equal((ushort)12,view.Skill);Check.Equal(((byte)0,item.Slot),view.Items[12]);
            }
            await owner.SubmitAsync(new ObserveFrameCommand("BuffBoot"));
            await Expect(143,1361,1361);
            var self=LocalEntryModule.CombatView(registered);
            inner.Detail=self with {Id=(ushort)(self.Id+1)};await Expect(143);
            inner.Detail=self;await Expect(143,1360);await Expect(143,1360);
            boot.Run=new(f.Account.OwnerGuid,f.Account.Epoch,registered.Id,LocalDungeonPhase.Ready,2,[]);
            await owner.SubmitAsync(new ObserveFrameCommand("BuffBoot"));
            await Expect(37,1361,1361);
            inner.Status=LocalDungeonStatus.LoadReplay;await Expect(37);
            view.Items.Clear();view.Skill=0;
            inner.Status=LocalDungeonStatus.Loaded;await Expect(37,1361,1361);
            await Expect(143,1360);
            boot.Run=LocalDungeonState.Empty;await owner.SubmitAsync(new ObserveFrameCommand("BuffBoot"));
            await Expect(42,1360);await Expect(35,1360);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    private static async Task Rules()
    {
        var dto=LocalBuffRegistrationPackets.Read(Convert.FromHexString("05010C000900"));
        Check.Equal((ushort)261,dto.Skill);Check.Equal((byte)12,dto.Part);Check.Equal((byte)0,dto.List);Check.Equal((ushort)9,dto.Slot);
        Check.Bytes([1],LocalBuffRegistrationPackets.Accepted());Check.Bytes([0,0,0],LocalBuffRegistrationPackets.Rejected());
        foreach(int size in new[]{0,5,7,12})Check.Throws<ProtocolException>(()=>LocalBuffRegistrationPackets.Read(new byte[size]));
        byte[] wire=LocalBuffRegistrationPackets.Equipment([new(12,0,11),new(26,7,2)]);
        Check.Equal(191,wire.Length);Check.Equal((byte)38,wire[0]);Check.Bytes([1,12,0,11,0],wire[(1+12*5)..(1+13*5)]);
        Check.Bytes([0,13,49,255,255],wire[(1+13*5)..(1+14*5)]);
        foreach(ushort current in new ushort[]{0,12,261})
        {
            var view=new NativeView{Skill=current};view.Items[13]=(0,50);
            view.Apply(1361,LocalBuffRegistrationPackets.Selection(0,wire));
            view.Apply(1361,LocalBuffRegistrationPackets.Selection(261,wire));
            Check.Equal((ushort)261,view.Skill);Check.Equal(((byte)0,(ushort)11),view.Items[12]);Check.True(!view.Items.ContainsKey(13));
        }
        var f=await New("rules");var original=f.Account.Selected!;var source=LocalItemRules.All(f.Assets).First();
        var next=LocalBuffRegistrationRules.Plan(f.Account,f.Assets,new(12,12,0,source.Slot),new LocalGameplayRulesTests.SkillsCatalog(),1);
        Check.Equal(source.InstanceId,next.Gameplay.BuffRegistration!.Items[12]);Check.True(original.Gameplay.BuffRegistration is null);
        var rows=LocalItemRules.All(f.Assets).Select(r=>r.InstanceId==source.InstanceId?r with {Slot=11}:r);
        var moved=LocalItemRules.WithItems(f.Assets,rows);var slots=LocalBuffRegistrationRules.Slots(f.Account with {Selected=next},moved,1,out _);
        Check.Equal((ushort)11,slots.Single().Slot);Check.Equal(2,LocalItemRules.All(moved).Length);
        var missing=LocalItemRules.WithItems(moved,LocalItemRules.All(moved).Where(r=>r.InstanceId!=source.InstanceId));
        Check.True(LocalBuffRegistrationRules.Slots(f.Account with {Selected=next},missing,1,out _).IsEmpty);
        // 成品服对拍：登记装备移入个人仓库（list2）仍投影原部位与仓库格；账号金库（list12）同规则。
        var cargo=LocalItemRules.All(moved).Select(r=>r.InstanceId==source.InstanceId?r with {Location=2,Slot=0}:r);
        var cargoAssets=LocalItemRules.WithItems(moved with {PersonalCargoCapacity=8},cargo);
        var cargoSlots=LocalBuffRegistrationRules.Slots(f.Account with {Selected=next},cargoAssets,1,out _);
        Check.Equal((byte)2,cargoSlots.Single().List);Check.Equal((ushort)0,cargoSlots.Single().Slot);
        var fromCargo=LocalBuffRegistrationRules.Plan(f.Account,cargoAssets,new(12,12,2,0),new LocalGameplayRulesTests.SkillsCatalog(),1);
        Check.Equal(source.InstanceId,fromCargo.Gameplay.BuffRegistration!.Items[12]);
        var vault=LocalItemRules.All(cargoAssets).Select(r=>r.InstanceId==source.InstanceId?r with {Location=12,Slot=0}:r);
        var vaultAssets=LocalItemRules.WithItems(cargoAssets with {AccountCargoCapacity=8},vault);
        var vaultSlots=LocalBuffRegistrationRules.Slots(f.Account with {Selected=next},vaultAssets,1,out _);
        Check.Equal((byte)12,vaultSlots.Single().List);Check.Equal((ushort)0,vaultSlots.Single().Slot);
        byte[] cargoWire=LocalBuffRegistrationPackets.Equipment([new(12,2,0),new(13,12,0)]);
        Check.Equal(191,cargoWire.Length);
        Check.Bytes([1,12,2,0,0],cargoWire[(1+12*5)..(1+13*5)]);
        Check.Bytes([1,13,12,0,0],cargoWire[(1+13*5)..(1+14*5)]);
        Check.Throws<InvalidDataException>(()=>LocalBuffRegistrationRules.Plan(f.Account,f.Assets,new(12,13,0,source.Slot),new LocalGameplayRulesTests.SkillsCatalog(),1));
        Check.Throws<InvalidDataException>(()=>LocalBuffRegistrationRules.Plan(f.Account,f.Assets,new(999,38,49,ushort.MaxValue),new LocalGameplayRulesTests.SkillsCatalog(),1));
        Check.Throws<InvalidDataException>(()=>LocalBuffRegistrationRules.Validate(new(0,ImmutableDictionary<byte,Guid>.Empty.Add(12,Guid.Empty))));
        var avatar=SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar);var pet=SpecialAssetsTests.Asset(LocalSpecialItemKind.Pet,2,200) with {Slot=2};
        var special=original with {Gameplay=original.Gameplay with {SpecialAssets=new([avatar,pet])}};
        var a=LocalBuffRegistrationRules.Plan(f.Account with {Selected=special},f.Assets,new(12,0,1,0),new LocalGameplayRulesTests.SkillsCatalog(),1);
        var both=LocalBuffRegistrationRules.Plan(f.Account with {Selected=a},f.Assets,new(12,26,7,2),new LocalGameplayRulesTests.SkillsCatalog(),1);
        Check.Equal(avatar.InstanceId,both.Gameplay.BuffRegistration!.Items[0]);Check.Equal(pet.InstanceId,both.Gameplay.BuffRegistration.Items[26]);
        Check.True(ReferenceEquals(special.Gameplay.SpecialAssets,both.Gameplay.SpecialAssets));
        var relocated=both with {Gameplay=both.Gameplay with {SpecialAssets=new([avatar with {Slot=15},pet with {Slot=3}])}};
        var specialSlots=LocalBuffRegistrationRules.Slots(f.Account with {Selected=relocated},f.Assets,1,out _);
        Check.Equal((ushort)15,specialSlots.Single(x=>x.Part==0).Slot);Check.Equal((ushort)3,specialSlots.Single(x=>x.Part==26).Slot);

    }
    internal static async Task<LocalGmGameTests.Fixture> New(string name,Guid? owner=null)
    {
        var f=await LocalGmGameTests.New("buff-"+name,owner);
        // The generic GM fixture issues legacy weapons with an unknown proof.
        // This positive fixture needs two wearable instances of the same type.
        var template=new LocalItemTemplate(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new('A',64))
            {WeaponQualification=LocalWeaponQualification.None};
        await f.Save(f.Account.Selected!,LocalAssetMutations.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(template,2,new(77,45))));
        Check.Equal(2,LocalItemRules.All(f.Assets).Select(row=>row.InstanceId).Distinct().Count());
        Check.True(LocalItemRules.All(f.Assets).All(row=>row.Template.WeaponQualification.Verified));
        return f;
    }
    private static async Task Transaction()
    {
        var f=await New("transaction");var executor=new LocalBuffRegistrationExecutor(f.Store,new LocalGameplayRulesTests.SkillsCatalog(),new FoundationExecutor());
        var request=new LocalBuffRegistrationCommand(12,12,0,9);string initial=Facts(f.Path);
        var abandoned=await executor.ExecuteAsync(request,f.Context,default);Check.True(abandoned.Prepared is not null);abandoned.Prepared!.Dispose();Check.Equal(initial,Facts(f.Path));
        Sql(f.Path,"CREATE TRIGGER buff_fail BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'buff save rollback'); END");
        var failed=await executor.ExecuteAsync(request,f.Context,default);Check.Equal(LocalGameplayStatus.PersistenceFailure,((LocalGameplayOutcome)failed.Outcome!).Result);Check.Equal(initial,Facts(f.Path));
        Sql(f.Path,"DROP TRIGGER buff_fail");
        var outcome=(LocalGameplayOutcome)f.Apply(await executor.ExecuteAsync(request,f.Context,default)).Outcome!;Check.Equal(LocalGameplayStatus.Accepted,outcome.Result);
        var saved=f.Account.Selected!.Gameplay.BuffRegistration!;string facts=Facts(f.Path);
        Check.Equal(LocalGameplayStatus.Unchanged,((LocalGameplayOutcome)(await executor.ExecuteAsync(request,f.Context,default)).Outcome!).Result);Check.Equal(facts,Facts(f.Path));
        var stale=f.Context;await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default))
        {login.Commit();Check.True(LocalBuffRegistrationRules.Same(saved,login.Proposed.Characters.Single().Gameplay.BuffRegistration));}
        var rejected=await executor.ExecuteAsync(request,stale,default);Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)rejected.Outcome!).Result);
        Check.Equal(facts,Facts(f.Path));
    }
    private sealed record Boot(LocalGmGameTests.Fixture F,LocalDungeonState? Run):IModuleOutcome
    {public string Status=>"BuffBoot";public ImmutableArray<IModuleState> StateChanges=>Run is null?[F.Account,F.Assets]:[F.Account,F.Assets,Run];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public LocalGmGameTests.Fixture F=null!;public ICommandExecutor Inner=null!;
        public LocalDungeonState? Run;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"BuffBoot"}?ValueTask.FromResult(new CommandEffect("BuffBoot",new Boot(F,Run))):Inner.ExecuteAsync(command,context,token);
    }
    private sealed class NoChange:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("Unchanged"));
    }
    private static async Task Eligibility()
    {
        var boot=new Bootstrap();await using var owner=new GameSession(4,boot);
        var f=boot.F=await New("eligibility",owner.Id);
        var character=f.Account.Selected!;
        var item=LocalItemRules.All(f.Assets).First();
        var skills=new LocalGameplayRulesTests.SkillsCatalog();
        var register=new LocalBuffRegistrationCommand(12,12,0,item.Slot);
        var registered=LocalBuffRegistrationRules.Plan(f.Account,f.Assets,register,skills,1);
        foreach(var bad in new[]{item.Template with {MinimumLevel=100},item.Template with {UsableJobs=2},
            item.Template with {WeaponQualification=LocalWeaponQualification.Unknown},
            item.Template with {WeaponQualification=new(true,[new(0,95)])}})
        {
            var changed=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(r=>r.InstanceId==item.InstanceId?r with {Template=bad}:r));
            Check.Throws<InvalidDataException>(()=>LocalBuffRegistrationRules.Plan(f.Account,changed,register,skills,1));
            Check.True(LocalBuffRegistrationRules.Slots(f.Account with {Selected=registered},changed,1,out _).IsEmpty);
        }
        var avatar=SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar);
        avatar=avatar with {Attributes=avatar.Attributes with {ExpiresAt=100}};
        f.Account=f.Account with {Selected=character with {Gameplay=character.Gameplay with {SpecialAssets=new([avatar])}}};
        var command=new LocalBuffRegistrationCommand(12,0,1,avatar.Slot);
        Check.Throws<InvalidDataException>(()=>LocalBuffRegistrationRules.Plan(f.Account,f.Assets,command,skills,100));
        f.Account=f.Account with {Selected=LocalBuffRegistrationRules.Plan(f.Account,f.Assets,command,skills,99)};
        await owner.SubmitAsync(new ObserveFrameCommand("BuffBoot"));
        long now=99;
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,143);
        var handler=LocalBuffRegistrationModule.Routes([new(key,new NoChange())],()=>DateTimeOffset.FromUnixTimeSeconds(now)).First().Value;
        var view=new NativeView();var frames=new List<ushort>();
        var context=new RouteContext(owner,(bytes,ct)=>
        {
            var frame=PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient);
            frames.Add(frame.Opcode);view.Apply(frame.Opcode,frame.Body);return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var sync=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,143,1,false,[],[]);
        await handler.HandleAsync(sync,context,default);
        Check.True(view.Items.ContainsKey(0));frames.Clear();
        await handler.HandleAsync(sync,context,default);Check.Equal(0,frames.Count);
        now=100;await handler.HandleAsync(sync,context,default);await handler.HandleAsync(sync,context,default);
        Check.True(frames.SequenceEqual(new ushort[]{1360})&&!view.Items.ContainsKey(0));
        Check.Equal((ushort)12,view.Skill);
    }
    private static async Task Unknown()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var bootstrap=new Bootstrap();await using var owner=new GameSession(4,bootstrap);var f=bootstrap.F=await New("unknown",owner.Id);
            var store=new PotionTests.FaultStore(f.Store){Next=fault};bootstrap.Inner=new LocalBuffRegistrationExecutor(store,new LocalGameplayRulesTests.SkillsCatalog(),new FoundationExecutor());
            await owner.SubmitAsync(new ObserveFrameCommand("BuffBoot"));Exception? error=null;
            try{await owner.SubmitAsync(new LocalBuffRegistrationCommand(12,12,0,9));}catch(Exception e){error=e;}
            Check.True(ReferenceEquals(error,store.Cause));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!owner.Snapshot.Active);
            var cold=await new SqliteStateStore(f.Path).ReadLocalEntryAsync(owner.Id,f.Account.Epoch,default);
            Check.Equal(fault==PotionTests.Fault.After,cold.Characters.Single().Gameplay.BuffRegistration is not null);
            Check.Equal(2,LocalItemRules.All(await f.Store.ReadAssetsAsync(cold,default)).Length);
        }
    }
    internal static void Sql(string path,string text)
    {using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();using var cmd=db.CreateCommand();cmd.CommandText=text;cmd.ExecuteNonQuery();}
    private static string Facts(string path)
    {using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());db.Open();using var cmd=db.CreateCommand();cmd.CommandText="SELECT revision||':'||gameplay_json FROM local_entry_characters";return (string)cmd.ExecuteScalar()!;}
}
