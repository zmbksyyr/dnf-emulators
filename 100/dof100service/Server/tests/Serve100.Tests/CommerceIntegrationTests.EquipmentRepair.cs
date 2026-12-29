using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    internal static async Task EquipmentRepairToolTcp()
    {
        string folder=Path.Combine(Program.Work,"repair-tool-tcp");Directory.CreateDirectory(folder);
        string database=Path.Combine(folder,"commerce.db");await Seed(database);
        Sql(database,"UPDATE local_entry_characters SET gameplay_json=json_set(gameplay_json,'$.Initialized',json('true'),'$.Progression.Hp',100,'$.Progression.Mp',80),revision=revision+1");
        var store=new Serve100.Infrastructure.Storage.SqliteStateStore(database);LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Selected=account.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        var weapon=new Items().Get(20)!;
        var tool=new LocalItemTemplate(10162253,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,Hash);
        var granted=LocalAssetMutations.PlanChange(account,before,[],
            [new(weapon,1,new(123,10)),new(weapon,1,new(124,20)),new(tool,2,new(0,0))],new(),preferQuickSlots:false);
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,granted,default))
        {write.Commit();account=write.ProposedAccount;}
        using(var exit=await store.PrepareSaveAsync(account,account with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();

        // Town 38 has no repair merchant in this catalog. The bag tool, not an NPC, pays for each repair.
        await using var fixture=await Fixture.Create(folder,commerce:new EquipmentRepairTests.Catalog());
        using var socket=await fixture.Open();await Enter(socket);
        var initial=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        byte[] first=Convert.FromHexString("0009004100000000");
        async Task RepairFirst()
        {
            await Send(socket,23,first,981);
            Check.Bytes(Convert.FromHexString("01F40100000009000000"),(await Expected(socket,1,23,981)).Body);
            var row=(await Expected(socket,0,14,981)).Body;
            AssertDelta(row,null,(9,20,123));Check.Equal((ushort)45,BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(14)));
            AssertDelta((await Expected(socket,0,14,981)).Body,null,(65,10162253,1));
        }
        await RepairFirst();
        var repaired=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.Equal(initial.Gold,repaired.Gold);
        Check.True(LocalItemRules.Same(initial.Items.Single() with {Count=1},repaired.Items.Single()));
        Check.Equal((ushort)20,repaired.Weapons.Single(w=>w.Slot==10).Weapon.Durability);
        await RepairFirst(); // Immediate replay returns the same absolute rows without another debit.
        await Send(socket,23,first,982);Check.Equal((byte)0,(await Expected(socket,1,23,982)).Body[0]);
        Check.True(LocalItemRules.SameAssets(repaired,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));

        await Send(socket,23,Convert.FromHexString("000A004100000000"),983);
        Check.Bytes(Convert.FromHexString("01F4010000000A000000"),(await Expected(socket,1,23,983)).Body);
        AssertDelta((await Expected(socket,0,14,983)).Body,null,(10,20,124));
        AssertDelta((await Expected(socket,0,14,983)).Body,null,(65,uint.MaxValue,0));
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.Equal(initial.Gold,saved.Gold);Check.True(saved.Items.IsEmpty);
        Check.True(saved.Weapons.Length==2&&saved.Weapons.All(w=>w.Weapon.Durability==45));
        await CashCartBarrier(socket,984);
    }

    internal static async Task EquipmentRepairTcp()
    {
        string folder=Path.Combine(Program.Work,"repair-tcp");Directory.CreateDirectory(folder);string database=Path.Combine(folder,"commerce.db");
        await Seed(database);
        Sql(database,"UPDATE local_entry_characters SET gameplay_json=json_set(gameplay_json,'$.Initialized',json('true'),'$.Progression.Hp',100,'$.Progression.Mp',80),revision=revision+1");
        var store=new Serve100.Infrastructure.Storage.SqliteStateStore(database);
        await using(var owner=Owner(store))
        {
            await Enter(owner);
            var draft=new LocalSystemMailDraft("Synthetic","Repair","Independent damaged equipment fixture",0,
                [new(new Items().Get(20)!,1,new(123,10),new byte[119].ToImmutableArray())]);
            await Run(owner,new LocalSystemMailCommand("synthetic-repair-fixture",draft,1));
            long claim=Account(owner).Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().ClaimId;
            await Run(owner,new LocalMailClaimCommand(970,[claim]));await owner.SubmitAsync(new LocalExitCommand(0));
        }
        await using var fixture=await Fixture.Create(folder,commerce:new EquipmentRepairTests.Catalog(38));
        using var socket=await fixture.Open();await Enter(socket);
        var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var source=LocalItemRules.All(before).Single();
        Check.Equal((ushort)9,source.Slot);Check.Equal((ushort)10,source.Attributes.Durability);
        byte[] request=Convert.FromHexString("000900FFFF000000");
        Sql(database,"CREATE TRIGGER reject_repair_tcp BEFORE UPDATE OF attributes_json ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'repair TCP rollback'); END");
        await Send(socket,23,request,971);Check.Equal((byte)0,(await Expected(socket,1,23,971)).Body[0]);
        Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        Sql(database,"DROP TRIGGER reject_repair_tcp");
        // 损坏状态先上报 S39 的解析错误，以失败的 C23 作为传输屏障。不得有 S217，也不能改耐久或金币。
        await Send(socket,217,Convert.FromHexString("012700"),971);
        await Send(socket,23,request[..7],971);Check.Equal((byte)0,(await Expected(socket,1,23,971)).Body[0]);
        Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        await Send(socket,23,Convert.FromHexString("00FFFFFFFF0000000000000000000000"),972);
        Check.Bytes(Convert.FromHexString("019C01000000FFFF0000"),(await Expected(socket,1,23,972)).Body);
        await Expected(socket,0,13,972);await Expected(socket,0,14,972);
        var repaired=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(412L,repaired.Gold);
        Check.Equal((ushort)45,LocalItemRules.All(repaired).Single().Attributes.Durability);
        Check.Equal(source.InstanceId,LocalItemRules.All(repaired).Single().InstanceId);
        await Send(socket,217,Convert.FromHexString("012700"),972);
        await Send(socket,23,request,972);await Expected(socket,1,23,972);await Expected(socket,0,13,972);await Expected(socket,0,14,972);
        Check.True(LocalItemRules.SameAssets(repaired,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        await Send(socket,23,Convert.FromHexString("00FFFFFFFF000000"),973);await Expected(socket,1,23,973);await Expected(socket,0,13,973);await Expected(socket,0,14,973);
        Check.True(LocalItemRules.SameAssets(repaired,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        await Send(socket,23,Convert.FromHexString("0009000200000000"),974);Check.Equal((byte)0,(await Expected(socket,1,23,974)).Body[0]);
        await Send(socket,23,request[..7],975);Check.Equal((byte)0,(await Expected(socket,1,23,975)).Body[0]);
        await Send(socket,217,Convert.FromHexString("0127"),975);
        Check.True(LocalItemRules.SameAssets(repaired,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        await CashCartBarrier(socket,976);
    }
}
