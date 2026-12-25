using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EquipmentAssetsTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Ordinary native equipment all slots swap preserve UID and reject wrong wearer legacy mapping and full bag",Rules);
        yield return("Ordinary native count1 empty bag to worn unequip preserves complete weapon and equipment facts and rejects invalid fields",ReverseRules);
        yield return("Ordinary native equipment conditional actor vector is independent and complete119 clears every slot",ActorVector);
        yield return("Ordinary native equipment SQLite wear swap rollback restart and character switch retain complete rows",Storage);
        yield return("Ordinary native count1 reverse unequip SQLite disposal fault rollback and replacement owner preserve complete UID core and detail",ReverseStorage);
        yield return("Special shared transaction materializes complete identities serials and rolls allocator back",SpecialStorage);
        yield return("Shared town return clears only state with wallet profile receipt and rollback recovery",ReturnState);
        yield return("Ordinary native ring real TCP count1 wear reverse unequip replay rejection reload and character switch",Tcp);
    }
    private static LocalItemTemplate Template(ushort slot=14,uint id=500,byte minimum=1,ushort jobs=1)
        =>new(id,LocalItemKind.Equipment,9,64,slot,1,45,minimum,jobs,new string('A',64)){WornSlotIsNative=true};
    private static LocalAssetMove Move(LocalItemAsset row,byte list,ushort slot,LocalItemAsset? target=null,ushort sequence=30)
        =>new(sequence,row.Location,row.Slot,row.Template.TemplateId,0,list,slot,target?.Template.TemplateId??0,0,uint.MaxValue,0,0);
    private static LocalItemAsset Item(LocalItemTemplate t,ushort slot,byte list=0)=>new(Guid.NewGuid(),t,1,list,slot,new(123,45),ImmutableArray.CreateRange(new byte[119]),[]);
    private static LocalAssetMove Reverse(LocalItemAsset worn,ushort bagSlot=10,ushort sequence=31)
        =>new(sequence,0,bagSlot,0,1,3,worn.Slot,worn.Template.TemplateId,0,uint.MaxValue,0,0);
    private static LocalAccountSnapshot Account()
    {var c=new LocalCharacter(1,0,"ARMOR",0,3,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,450,234,5,0,new string('A',64));return new("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c);}
    private static Task Rules()
    {
        var account=Account();var before=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]);
        foreach(ushort slot in LocalItemRules.OrdinaryWearSlots.Where(slot=>slot!=12))
        {
            // A medal in worn slot 32 swaps with its own inventory (38, slots 0..55).
            byte bagList=slot==32?(byte)38:(byte)0;
            var a=Item(Template(slot),9,bagList);var b=Item(Template(slot,501),slot,3);
            var assets=before with {Items=[a,b]};
            var wearer=account;
            if(slot is 22 or 23 or 25)
            {
                // The level-three fixture must explicitly unlock the three special equipment slots.
                Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,assets,Move(a,3,slot,b)));
                var hero=account.Selected! with {NativeEquipmentSlotMask=0x13};
                wearer=account with {Selected=hero,Characters=[hero]};
            }
            var next=LocalAssetsRules.Plan(wearer,assets,Move(a,3,slot,b)).Next;
            Check.True(LocalItemRules.Same(a with {Location=3,Slot=slot},next.Items.Single(x=>x.InstanceId==a.InstanceId)));
            Check.True(LocalItemRules.Same(b with {Location=bagList,Slot=9},next.Items.Single(x=>x.InstanceId==b.InstanceId)));
            var actual=LocalAssetsRules.ProposedGameplayAccount(wearer,assets,wearer.Selected!,next);LocalAssetsRules.Validate(next,actual);
            Check.Equal(slot,actual.Selected!.Worn.Single().Slot);
        }
        var eligible=Item(Template(),9);var one=before with {Items=[eligible]};
        foreach(var t in new[]{Template(14,500,4),Template(14,500,1,2),Template(24),Template(12),Template() with {WornSlotIsNative=false}})
        {var row=eligible with {Template=t};Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,before with {Items=[row]},Move(row,3,t.WornSlot)));}
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,one,Move(eligible,3,15)));
        var worn=eligible with {Location=3,Slot=14};var full=before with {Items=[worn,..Enumerable.Range(9,56).Select(s=>Item(Template(14,(uint)(600+s)),(ushort)s))]};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,full,Move(worn,0,ushort.MaxValue)));
        return Task.CompletedTask;
    }
    private static Task ReverseRules()
    {
        // Opaque fields and typed attributes belong to an existing instance;
        // this rule fixture does not model a grant of unsupported new details.
        byte[] raw=new byte[119];raw[50]=0xA5;raw[118]=0x5A;
        var emptyAccount=Account();var empty=new LocalAssetsSnapshot(emptyAccount.OwnerGuid,1,1,0,[]);
        foreach(ushort slot in LocalItemRules.OrdinaryWearSlots)
        foreach(bool mixed in new[]{false,true})
        {
            var template=Template(slot,24002) with {Kind=slot==12?LocalItemKind.Weapon:LocalItemKind.Equipment,WornSlotIsNative=slot!=12};
            var worn=Item(template,slot,3) with {Attributes=new(123,44,4,5,0x83,12,42,1,4102444800),
                Raw119=ImmutableArray.CreateRange(raw),Detail=[0xAA,0xBB]};
            var before=LocalItemRules.WithItems(empty,mixed?[worn,Item(Template(14,501),11)]:[worn]);
            var character=emptyAccount.Selected! with {Weapon=before.Equipped,Worn=before.Worn};
            var account=emptyAccount with {Selected=character,Characters=[character]};
            byte bagList=slot==32?(byte)38:(byte)0;
            ushort firstSlot=slot==32?(ushort)0:(ushort)9;
            var move=Reverse(worn) with {SourceList=bagList};var plan=LocalAssetsRules.Plan(account,before,move);
            Check.Equal(new LocalAssetMoveResult(bagList,10,1,3,slot),plan.Result);
            Check.True(LocalItemRules.Same(worn with {Location=bagList,Slot=10},LocalItemRules.All(plan.Next).Single(row=>row.InstanceId==worn.InstanceId)));
            Check.Equal(before.Revision+1,plan.Next.Revision);Check.Equal(before.AccountRevision,plan.Next.AccountRevision);
            Check.Equal(0,plan.Next.Worn.Length);Check.True(LocalItemRules.Same(worn,LocalItemRules.All(before).Single(row=>row.InstanceId==worn.InstanceId)));
            Check.True(LocalItemRules.SameQuantities(before,plan.Next));Check.Equal(before.Gold,plan.Next.Gold);Check.Equal(before.Coin,plan.Next.Coin);
            Check.Equal(before.Cera,plan.Next.Cera);Check.True(ReferenceEquals(before.Receipts,plan.Next.Receipts));
            var nextAccount=LocalAssetsRules.ProposedGameplayAccount(account,before,character,plan.Next);LocalAssetsRules.Validate(plan.Next,nextAccount);
            Check.Equal(0,nextAccount.Selected!.Worn.Length);
            Check.Equal(0U,LocalAssetsRules.Plan(account,before,move with {Count=0}).Result.Count);
            var direct=LocalAssetsRules.Plan(account,before,Move(worn,bagList,ushort.MaxValue) with {Count=1});
            Check.True(LocalItemRules.Same(worn with {Location=bagList,Slot=firstSlot},LocalItemRules.All(direct.Next).Single(row=>row.InstanceId==worn.InstanceId)));
            if(slot==32)
            {
                Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,before,move with {SourceList=0}));
                Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,before,move with {SourceSlot=56}));
            }
            foreach(var invalid in new[]{move with {SourceTemplate=24002},move with {SourceTemplate=uint.MaxValue},
                move with {DestinationTemplate=24003},move with {DestinationTemplate=uint.MaxValue},move with {DestinationStack=2},
                move with {Count=2},move with {SourceSlot=65},move with {SourceSlot=ushort.MaxValue},move with {ActorIndex=0},
                move with {State0=1},move with {State1=1},move with {SourceList=2}})
                Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,before,invalid));
            var lockedWorn=worn with {Attributes=worn.Attributes with {Locked=true}};
            var blocked=LocalItemRules.WithItems(empty,[lockedWorn]);var blockedCharacter=character with {Weapon=blocked.Equipped,Worn=blocked.Worn};
            var blockedAccount=account with {Selected=blockedCharacter,Characters=[blockedCharacter]};
            // Item protection follows the instance through an unequip.
            var removed=LocalAssetsRules.Plan(blockedAccount,blocked,move).Next;
            Check.True(LocalItemRules.Same(lockedWorn with {Location=bagList,Slot=10},LocalItemRules.All(removed).Single()));
            // Expiry forbids wearing, not removing: the worn instance must unequip.
            var expiredWorn=worn with {Attributes=worn.Attributes with {ExpiresAt=0}};
            var expired=LocalItemRules.WithItems(empty,[expiredWorn]);var expiredCharacter=character with {Weapon=expired.Equipped,Worn=expired.Worn};
            var expiredAccount=account with {Selected=expiredCharacter,Characters=[expiredCharacter]};
            Check.Equal(0,LocalAssetsRules.Plan(expiredAccount,expired,move).Next.Worn.Length);
            var bag=worn with {Location=bagList,Slot=11};var unrelated=LocalItemRules.WithItems(empty,[bag]);
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(emptyAccount,unrelated,move with {DestinationList=bagList,DestinationSlot=11}));
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(emptyAccount,empty,move));
        }
        return Task.CompletedTask;
    }
    private static Task ActorVector()
    {
        byte[] raw=new byte[119];raw[18]=6;raw[0x27]=1;raw[0x3c]=2;raw[0x47]=1;
        Convert.FromHexString("01020304").CopyTo(raw,14);Convert.FromHexString("0A0B0C0D").CopyTo(raw,0x28);
        raw[0x30]=14;raw[0x32]=15;raw[0x34]=16;raw[0x36]=17;Convert.FromHexString("12131415").CopyTo(raw,0x38);
        Convert.FromHexString("161718191A1B1C1D").CopyTo(raw,0x3d);Convert.FromHexString("1E1F").CopyTo(raw,0x45);
        raw[0x48]=32;raw[0x4b]=33;raw[0x4e]=34;raw[0x51]=35;raw[0x52]=36;raw[0x53]=37;
        Convert.FromHexString("262728").CopyTo(raw,0x54);Convert.FromHexString("2A2B2C2D2E2F303132").CopyTo(raw,0x58);
        Convert.FromHexString("33343536").CopyTo(raw,0x61);Convert.FromHexString("3738393A3B3C3D3E").CopyTo(raw,0x65);
        raw[0x6d]=63;Convert.FromHexString("4041424344").CopyTo(raw,0x72);
        var row=new LocalEquipmentView(14,0x11223344,0x01234567,45,raw){Reinforcement=5,Forge=41,AmplificationType=0x83,AmplificationValue=0x0908};
        byte[] expected=Convert.FromHexString("0E4433221167452301052D00000000000102030406830809"
            +"010A0B0C0D0E0F10111213141502161718191A1B1C1D1E1F01202122232425262728"
            +"292A2B2C2D2E2F3031320400000033343536080000003738393A3B3C3D3E3F050000004041424344");
        Check.Equal(98,expected.Length);Check.Bytes(expected,LocalEquipmentPackets.ActorRow(row));
        Check.Equal(56,LocalEquipmentPackets.ActorRow(row with {Raw119=new byte[119]}).Length);
        // Slot9 linked appearance owns a bounded length block in summaries as well as actor rows.
        Check.Bytes(Convert.FromHexString("094433221100000000000403020102000000AABB0000000000"),
            LocalEquipmentPackets.Summary(row with {Slot=9,Raw119=new byte[119],LinkedTemplateId=0x01020304,LinkedRaw=[0xAA,0xBB]}));
        var malformed=(byte[])raw.Clone();malformed[0x27]=3;Check.Throws<ProtocolException>(()=>LocalEquipmentPackets.ActorRow(row with {Raw119=malformed}));
        malformed=(byte[])raw.Clone();malformed[0x47]=4;Check.Throws<ProtocolException>(()=>LocalEquipmentPackets.ActorRow(row with {Raw119=malformed}));
        var worn=LocalAssetsPackets.OrdinaryWornSet([new(14,500,123,45,new byte[119],true)]);
        Check.Equal(3+15*119,worn.Length);Check.Equal((ushort)15,BinaryPrimitives.ReadUInt16LittleEndian(worn.AsSpan(1)));
        ushort[] projectedSlots=[12,13,14,15,16,17,18,19,20,21,22,23,24,25,32];
        for(int i=0;i<projectedSlots.Length;i++){ushort slot=projectedSlots[i];Check.Equal(slot,BinaryPrimitives.ReadUInt16LittleEndian(worn.AsSpan(3+i*119)));
            Check.Equal(slot==14?500U:uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(worn.AsSpan(5+i*119)));}
        return Task.CompletedTask;
    }
    private static SqliteConnection Open(string path)
    {var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());db.Open();return db;}
    private static async Task<(SqliteStateStore Store,string Path,LocalAccountSnapshot Account)> New(string name)
    {
        string path=Path.Combine(Program.Work,"native-equipment-"+name+"-"+Guid.NewGuid().ToString("N")+".db");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
        for(int i=0;i<2;i++)using(var create=await store.PrepareCreateAsync(account,"Armor"+(char)('A'+i),new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default))
        {create.Commit();account=create.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default)){select.Commit();account=select.Proposed;}
        return(store,path,account);
    }
    private static async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> Write(SqliteStateStore store,LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalGameplayProfile? profile=null)
    {using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected! with {Gameplay=profile??account.Selected.Gameplay},next,default);write.Commit();return(write.ProposedAccount,write.ProposedAssets);}
    private static async Task Storage()
    {
        var (store,path,account)=await New("wear");var before=await store.ReadAssetsAsync(account,default);
        var result=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new(Template(),1,new(123,45)),new(Template(14,501),1,new(124,45))));
        account=result.Account;before=result.Assets;var first=before.Items[0];var second=before.Items[1];
        result=await Write(store,account,before,LocalAssetsRules.Plan(account,before,Move(first,3,14)).Next);account=result.Account;before=result.Assets;
        var plan=LocalAssetsRules.Plan(account,before,Move(second,3,14,first)).Next;
        using(var abandoned=await store.PrepareAssetsAsync(account,before,plan,default))Check.Equal(second.InstanceId,abandoned.ProposedAccount.Selected!.Worn.Single().InstanceId);
        Check.Equal(first.InstanceId,(await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.Worn.Single().InstanceId);
        using(var db=Open(path))using(var c=db.CreateCommand()){c.CommandText="CREATE TRIGGER fail_wear BEFORE UPDATE ON local_item_assets BEGIN SELECT RAISE(ABORT,'wear fault'); END";c.ExecuteNonQuery();}
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await store.PrepareAssetsAsync(account,before,plan,default);});
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        using(var db=Open(path))using(var c=db.CreateCommand()){c.CommandText="DROP TRIGGER fail_wear";c.ExecuteNonQuery();}
        result=await Write(store,account,before,plan);account=result.Account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        Check.Equal(second.InstanceId,account.Characters[0].Worn.Single().InstanceId);Check.Equal(0,account.Characters[1].Worn.Length);
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[1]},false,default)){select.Commit();account=select.Proposed;}
        Check.Equal(0,(await store.ReadAssetsAsync(account,default)).Items.Length);
        using(var list=await store.PrepareSaveAsync(account,account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Selected=account.Characters[0],Phase=LocalEntryPhase.TownReady},false,default)){select.Commit();account=select.Proposed;}
        Check.True(LocalItemRules.SameAssets(result.Assets,await store.ReadAssetsAsync(account,default)));
        Check.True((await store.ReadOwnedItemTemplateIdsAsync(default)).SequenceEqual(new uint[]{500,501}));
    }
    private static async Task ReverseStorage()
    {
        var (store,path,account)=await New("reverse");var before=await store.ReadAssetsAsync(account,default);
        var seeded=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Template(21,24002),1,new(123,45))));
        account=seeded.Account;Guid uid=seeded.Assets.Items.Single().InstanceId;
        byte[] raw=new byte[119];raw[50]=0xA5;raw[118]=0x5A;
        var attributes=new LocalItemAttributes(123,44,4,5,0x83,12,42,1,4102444800);
        // Prepare a preserved, fully populated existing row in this isolated
        // fixture. Production grants intentionally reject these special facts.
        using(var db=Open(path))using(var c=db.CreateCommand())
        {
            c.CommandText="UPDATE local_item_assets SET attributes_json=$attributes,raw119=$raw,detail=$detail WHERE instance_id=$uid";
            c.Parameters.AddWithValue("$attributes",System.Text.Json.JsonSerializer.Serialize(attributes));c.Parameters.AddWithValue("$raw",raw);
            c.Parameters.AddWithValue("$detail",new byte[]{0xAA,0xBB});c.Parameters.AddWithValue("$uid",uid.ToString("N"));Check.Equal(1,c.ExecuteNonQuery());
        }
        before=await store.ReadAssetsAsync(account,default);var row=before.Items.Single();
        var equipped=await Write(store,account,before,LocalAssetsRules.Plan(account,before,Move(row,3,21) with {Count=1}).Next);
        account=equipped.Account;before=equipped.Assets;row=before.Items.Single();var request=Reverse(row);
        var plan=LocalAssetsRules.Plan(account,before,request).Next;
        using(var abandoned=await store.PrepareAssetsAsync(account,before,plan,default))
            Check.True(LocalItemRules.Same(row with {Location=0,Slot=10},abandoned.ProposedAssets.Items.Single()));
        await Unchanged();
        using(var db=Open(path))using(var c=db.CreateCommand())
        {c.CommandText="CREATE TRIGGER fail_reverse BEFORE UPDATE ON local_item_assets BEGIN SELECT RAISE(ABORT,'reverse fault'); END";c.ExecuteNonQuery();}
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await store.PrepareAssetsAsync(account,before,plan,default);});
        await Unchanged();
        using(var db=Open(path))using(var c=db.CreateCommand()){c.CommandText="DROP TRIGGER fail_reverse";c.ExecuteNonQuery();}
        var zeroCountPlan=LocalAssetsRules.Plan(account,before,request with {Count=0}).Next;
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,before,request with {DestinationTemplate=24003}));
        await Unchanged();
        // A real zero-change prepare remains read-only and does not advance the lease revision.
        using(var unchanged=await store.PrepareAssetsAsync(account,before,before,default))
        {Check.Equal(before.Revision,unchanged.ProposedAssets.Revision);unchanged.Commit();}
        await Unchanged();
        using(var write=await store.PrepareAssetsAsync(account,before,plan,default))
        {write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        Check.Equal(row.InstanceId,before.Items.Single().InstanceId);Check.Equal(row.Attributes,before.Items.Single().Attributes);
        Check.True(LocalItemRules.Same(row with {Location=0,Slot=10},before.Items.Single()));
        Check.True(LocalItemRules.SameAssets(zeroCountPlan,before));Check.Equal(0,account.Selected!.Worn.Length);
        store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Selected=account.Characters[0],Phase=LocalEntryPhase.TownReady},false,default))
        {select.Commit();account=select.Proposed;}
        Check.Equal(0,account.Selected!.Worn.Length);Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        using(var db=Open(path))using(var c=db.CreateCommand())
        {
            c.CommandText="SELECT instance_id,location,slot,count,attributes_json,raw119,detail FROM local_item_assets";
            using var reader=c.ExecuteReader();Check.True(reader.Read());Check.Equal(uid.ToString("N"),reader.GetString(0));
            Check.Equal(0L,reader.GetInt64(1));Check.Equal(10L,reader.GetInt64(2));Check.Equal(1L,reader.GetInt64(3));
            Check.Equal(attributes,System.Text.Json.JsonSerializer.Deserialize<LocalItemAttributes>(reader.GetString(4)));
            Check.Bytes(raw,(byte[])reader.GetValue(5));Check.Bytes([0xAA,0xBB],(byte[])reader.GetValue(6));Check.True(!reader.Read());
        }
        async Task Unchanged()
        {
            var saved=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
            Check.Equal(before.Revision,saved.Selected!.Revision);Check.Equal(uid,saved.Selected.Worn.Single().InstanceId);
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        }
    }
    private static LocalSpecialAssetGrant Pet()=>new(new(900,LocalSpecialItemKind.Pet,26,0,1,1,new string('A',64)),new(0,0),ImmutableArray.CreateRange(new byte[153]),
        Pet:new(Guid.Empty,0,"Pet",1,0,100,0,0,0,0,0));
    private static async Task SpecialStorage()
    {
        var (store,path,account)=await New("special");var before=await store.ReadAssetsAsync(account,default);
        var profile=LocalAssetMutations.PlanSpecialGrant(account.Selected!.Gameplay,Pet());
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,account.Selected! with {Gameplay=profile},before,default))
        {var row=abandoned.ProposedAccount.Selected!.Gameplay.SpecialAssets.Items.Single();Check.True(row.InstanceId!=Guid.Empty&&row.Pet!.DetailId!=Guid.Empty);Check.Equal(1U,row.Pet!.NativeSerial);}
        using(var db=Open(path))using(var c=db.CreateCommand()){c.CommandText="SELECT next FROM local_asset_sequences WHERE name='pet_serial'";Check.Equal(1L,Convert.ToInt64(c.ExecuteScalar()));}
        var result=await Write(store,account,before,before,profile);account=result.Account;before=result.Assets;
        var pet=account.Selected!.Gameplay.SpecialAssets.Items.Single();Check.Equal(1U,pet.Pet!.NativeSerial);
        profile=LocalAssetMutations.PlanSpecialGrant(account.Selected.Gameplay,Pet());
        using(var db=Open(path))using(var c=db.CreateCommand()){c.CommandText="CREATE TRIGGER fail_special BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'special fault'); END";c.ExecuteNonQuery();}
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await store.PrepareGameplayChangeAsync(account,before,account.Selected! with {Gameplay=profile},before,default);});
        using(var db=Open(path))using(var c=db.CreateCommand()){c.CommandText="SELECT next FROM local_asset_sequences";Check.Equal(2L,Convert.ToInt64(c.ExecuteScalar()));c.CommandText="DROP TRIGGER fail_special";c.ExecuteNonQuery();}
        result=await Write(store,account,before,before,profile);account=result.Account;
        Check.Equal(2U,account.Selected!.Gameplay.SpecialAssets.Items.Single(row=>row.InstanceId!=pet.InstanceId).Pet!.NativeSerial);
        var saved=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);Check.True(LocalSpecialAssetsRules.Same(pet,saved.Selected!.Gameplay.SpecialAssets.Items.Single(row=>row.InstanceId==pet.InstanceId)));
        Check.True((await store.ReadOwnedItemTemplateIdsAsync(default)).SequenceEqual(new uint[]{900}));
        var stolen=saved.Selected.Gameplay with {SpecialAssets=saved.Selected.Gameplay.SpecialAssets with {Items=[pet with {InstanceId=Guid.NewGuid(),Pet=pet.Pet with {DetailId=Guid.NewGuid()}}]}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var failed=await store.PrepareGameplayChangeAsync(account,result.Assets,account.Selected! with {Gameplay=stolen},result.Assets,default);});
    }
    private static async Task ReturnState()
    {
        var (store,path,account)=await New("return");var before=await store.ReadAssetsAsync(account,default);
        var result=await Write(store,account,before,LocalAssetMutations.PlanChange(account,before,[],[],new(Coin:1-before.Coin)));account=result.Account;
        var entered=account.Selected! with {State=3,Revision=checked(account.Selected.Revision+1)};
        using(var position=await store.PrepareSaveAsync(account,account with {Selected=entered,Characters=account.Characters.Select(c=>c.Id==entered.Id?entered:c).ToImmutableArray()},false,default))
        {position.Commit();account=position.Proposed;}
        before=await store.ReadAssetsAsync(account,default);var receipt=new LocalRewardReceipt("return:run7:room1:death1","source:exact","result:exact");
        var next=LocalAssetMutations.PlanChange(account,before,[],[],new(Coin:-1),receipt);
        var character=account.Selected! with {State=0,Gameplay=account.Selected.Gameplay with {Progression=account.Selected.Gameplay.Progression with {Hp=100,Mp=80}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var invalid=await store.PrepareGameplayChangeAsync(account,before,character with {State=2},next,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var invalid=await store.PrepareGameplayChangeAsync(account,before,character with {X=451},next,default);});
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,character,next,default))Check.Equal((byte)0,abandoned.ProposedAccount.Selected!.State);
        Check.Equal((byte)3,(await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.State);Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        using(var db=Open(path))using(var c=db.CreateCommand()){c.CommandText="CREATE TRIGGER fail_return BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'return fault'); END";c.ExecuteNonQuery();}
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await store.PrepareGameplayChangeAsync(account,before,character,next,default);});
        Check.Equal((byte)3,(await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.State);Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        using(var db=Open(path))using(var c=db.CreateCommand()){c.CommandText="DROP TRIGGER fail_return";c.ExecuteNonQuery();}
        using(var write=await store.PrepareGameplayChangeAsync(account,before,character,next,default)){write.Commit();account=write.ProposedAccount;}
        var restored=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);var actual=await store.ReadAssetsAsync(restored,default);
        Check.Equal((byte)0,restored.Selected!.State);Check.Equal(100U,restored.Selected.Gameplay.Progression.Hp);Check.Equal(0L,actual.Coin);
        Check.True(actual.Receipts.ContainsKey(receipt.Key));Check.Equal(character.X,restored.Selected.X);Check.Equal(character.Y,restored.Selected.Y);
    }
    private static byte[] Body(LocalAssetMove m)=>new PacketWriter(28).U8(m.SourceList).U16(m.SourceSlot).U32(m.SourceTemplate).U32(m.Count)
        .U8(m.DestinationList).U16(m.DestinationSlot).U32(m.DestinationTemplate).U32(m.DestinationStack).U32(m.ActorIndex).U8(m.State0).U8(m.State1).Bytes();
    private static async Task Tcp()
    {
        var (store,path,account)=await New("tcp");var assets=await store.ReadAssetsAsync(account,default);
        var seeded=await Write(store,account,assets,LocalAssetsRules.PlanGrant(account,assets,new LocalAssetGrant(Template(21,24002),1,new(123,45))));
        Guid uid=seeded.Assets.Items.Single().InstanceId;var sink=new JsonLinesDiagnosticSink(path+".frames.jsonl");TcpServer? server=null;var sessions=new List<GameSession>();
        using var entry=new LocalEntryModule(store,Encoding.UTF8.GetBytes("[server]\n0\n19 `#ch.19` 22 `synthetic-only`\n[/server]\n"),()=>server!.GamePort);
        await using var diagnostic=sink;
        await using var listener=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalAssetsModule.Routes(entry.Routes()),false),sink,NullLogger.Instance,
            ()=>{var owner=new GameSession(8,new ChannelEntryExecutor(new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates()))));sessions.Add(owner);return owner;},entry);
        server=listener;await listener.StartAsync();
        using var socket=await Connect();await Enter(socket,0);var owner=sessions.Last();var before=await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);var row=before.Items.Single();
        var equip=Move(row,3,21) with {Count=1};await LocalEntryTests.Send(socket,19,Body(equip),30);
        await CheckMove(socket,30,24002,Convert.FromHexString("0100090001000000031500"));long revision=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision;
        Check.Equal(uid,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Worn.Single().InstanceId);
        await LocalEntryTests.Send(socket,19,Body(equip),30);await CheckMove(socket,30,24002,Convert.FromHexString("0100090001000000031500"));
        Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        using var replacement=await Connect();await Enter(replacement,1);Check.Equal(0,sessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Worn.Length);
        using var restored=await Connect();await Enter(restored,0);owner=sessions.Last();Check.Equal(uid,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Worn.Single().InstanceId);
        before=await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);row=before.Items.Single();
        var reverse=Reverse(row);var wrong=reverse with {DestinationTemplate=24003};
        await LocalEntryTests.Send(restored,19,Body(wrong),31);var rejected=await LocalEntryTests.ReadExpected(restored,1,19,31);
        Check.Bytes(Convert.FromHexString("000400000300000000"),rejected.Body);
        Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)));
        // Independent synthetic request: empty list0/slot10, count1, worn
        // list3/ring21. Keep request and success expectations independent of builders.
        byte[] reverseBody=Convert.FromHexString("000A000000000001000000031500C25D000000000000FFFFFFFF0000");
        await LocalEntryTests.Send(restored,19,reverseBody,32);await CheckMove(restored,32,uint.MaxValue,Convert.FromHexString("01000A0001000000031500"));
        var moved=await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.True(LocalItemRules.Same(row with {Location=0,Slot=10},moved.Items.Single()));Check.Equal(uid,moved.Items.Single().InstanceId);
        revision=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision;
        await LocalEntryTests.Send(restored,19,reverseBody,32);await CheckMove(restored,32,uint.MaxValue,Convert.FromHexString("01000A0001000000031500"));
        Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        Check.True(LocalItemRules.SameAssets(moved,await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)));
        using var reloaded=await Connect();await Enter(reloaded,0);owner=sessions.Last();
        Check.Equal(0,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Worn.Length);
        Check.True(LocalItemRules.Same(row with {Location=0,Slot=10},(await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)).Items.Single()));
        async Task<Socket> Connect(){var s=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await s.ConnectAsync(IPAddress.Loopback,server.GamePort);await LocalEntryTests.ReadLogin(s,server.GamePort);return s;}
        async Task Enter(Socket s,ushort index)
        {await LocalEntryTests.List(s);await LocalEntryTests.Send(s,4,[(byte)index,0],10);await Until(s,0,1378);await LocalEntryTests.Send(s,143,Convert.FromHexString("002400000001"),11);await Until(s,0,13);
            await LocalEntryTests.ReadExpected(s,0,14,11);await LocalEntryTests.ReadExpected(s,0,53,11);await LocalEntryTests.ReadExpected(s,0,13,11);
            await LocalEntryTests.Send(s,120,[],12);await LocalEntryTests.ReadExpected(s,1,120,12);await LocalEntryTests.ReadExpected(s,0,2,12);}
        async Task CheckMove(Socket s,ushort sequence,uint template,byte[]? expectedAck=null)
        {var ack=await LocalEntryTests.ReadExpected(s,1,19,sequence);if(expectedAck is not null)Check.Bytes(expectedAck,ack.Body);
            var bag=await LocalEntryTests.ReadExpected(s,0,13,sequence);Check.Equal((byte)0,bag.Body[0]);
            Check.Equal((ushort)(template==uint.MaxValue?3:2),BinaryPrimitives.ReadUInt16LittleEndian(bag.Body.AsSpan(3)));
            if(template==uint.MaxValue)
            {
                byte[] expected=new byte[119];Convert.FromHexString("0A00C25D00007B000000002D00").CopyTo(expected,0);
                Check.Bytes(expected,bag.Body.AsSpan(5+2*119,119).ToArray());
            }
            var worn=await LocalEntryTests.ReadExpected(s,0,14,sequence);
            Check.Equal(3+15*119,worn.Body.Length);Check.Equal(template,BinaryPrimitives.ReadUInt32LittleEndian(worn.Body.AsSpan(5+9*119)));await LocalEntryTests.ReadExpected(s,0,2,sequence);}
        async Task<WirePacket> Until(Socket s,byte cls,ushort op){for(int i=0;i<25;i++){var p=await LocalEntryTests.Read(s);if(p.Class==cls&&p.Opcode==op)return p;}throw new IOException("Expected equipment frame absent");}
    }
}
