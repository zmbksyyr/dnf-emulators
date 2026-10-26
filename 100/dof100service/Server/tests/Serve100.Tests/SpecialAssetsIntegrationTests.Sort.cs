using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SpecialAssetsIntegrationTests
{
    private static Task SortRules()
    {
        var avatar=SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar,125);
        var locked=SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar,1,101) with {Attributes=avatar.Attributes with {Locked=true}};
        var pet=SpecialAssetsTests.Asset(LocalSpecialItemKind.Pet);
        var artifact=SpecialAssetsTests.Asset(LocalSpecialItemKind.PetArtifact);
        var worn=SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar,0,102) with {Location=3};
        var character=new LocalCharacter(1,0,"SORT",0,3,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,450,234,5,0,new string('A',64));
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        character=character with {Gameplay=character.Gameplay with {SpecialAssets=new([avatar,locked,pet,artifact,worn]){AvatarExpansion=8}}};
        account=account with {Selected=character,Characters=[character]};
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]);
        var sorted=LocalInventorySortRules.PlanSpecial(account,assets,new(8,0){List=1});
        Check.Equal((ushort)0,sorted.Gameplay.SpecialAssets.Items.Single(r=>r.InstanceId==avatar.InstanceId).Slot);
        foreach(var row in character.Gameplay.SpecialAssets.Items)
            Check.True(LocalSpecialAssetsRules.Same(row.InstanceId==avatar.InstanceId?row with {Slot=0}:row,
                sorted.Gameplay.SpecialAssets.Items.Single(r=>r.InstanceId==row.InstanceId)));
        var next=account with {Selected=sorted,Characters=[sorted]};
        Check.True(ReferenceEquals(sorted,LocalInventorySortRules.PlanSpecial(next,assets,new(8,0){List=1})));
        var petSorted=LocalInventorySortRules.PlanSpecial(account,assets,new(6,0){List=7});
        Check.True(LocalSpecialAssetsRules.Same(pet with {Slot=0},petSorted.Gameplay.SpecialAssets.Items.Single(r=>r.Pet is not null)));
        Check.True(LocalSpecialAssetsRules.Same(artifact,petSorted.Gameplay.SpecialAssets.Items.Single(r=>r.Artifact is not null)));
        foreach(var request in new[]{new LocalInventorySortCommand(6,0){List=1},new(8,255){List=1},new(7,0){List=7},new(19,0){List=46}})
            Check.Throws<InvalidDataException>(()=>LocalInventorySortRules.PlanSpecial(account,assets,request));
        var empty=character with {Gameplay=character.Gameplay with {SpecialAssets=LocalSpecialAssetsState.Empty}};
        Check.True(ReferenceEquals(empty,LocalInventorySortRules.PlanSpecial(account with {Selected=empty,Characters=[empty]},assets,new(8,0){List=1})));
        foreach(var (hex,list,category,ack) in new (string,uint,uint,string)[]{
            ("06000000100118082000",1,8,"010400000008011000"),
            ("06000000100718062000",7,6,"010400000008071000"),
            ("06000000102E18132000",46,19,"0104000000082E1000")})
        {
            Check.Equal(new LocalInventorySortRequest(list,category,0),LocalInventorySortPackets.Read(Convert.FromHexString(hex)));
            Check.Bytes(Convert.FromHexString(ack),LocalInventorySortPackets.Accepted(list));
            Check.Bytes(Convert.FromHexString("000000"+ack[2..]),LocalInventorySortPackets.Rejected(list));
        }
        Check.Throws<ProtocolException>(()=>LocalInventorySortPackets.Read(Convert.FromHexString("06000000102F18132000")));
        return Task.CompletedTask;
    }
    private static async Task SeedSort(string path)
    {
        // Existing complete-instance fixture, isolated and offline like Seed().
        var original=await Seed(path);var store=new SqliteStateStore(path);LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        var rows=new List<LocalSpecialAsset>();
        foreach(var row in original.Items)
        {
            if(row.Artifact is not null){rows.Add(row);continue;}
            for(uint i=0;i<3;i++)rows.Add(row with
            {
                InstanceId=i==0?row.InstanceId:Guid.NewGuid(),Template=row.Template with {TemplateId=row.Template.TemplateId+i},
                Slot=(ushort)(i==0?10:i==1?1:30),Attributes=row.Attributes with {Locked=i==1},
                Avatar=row.Avatar is {} a?a with {DetailId=i==0?a.DetailId:Guid.NewGuid()}:null,
                Pet=row.Pet is {} pet?pet with {DetailId=i==0?pet.DetailId:Guid.NewGuid(),NativeSerial=pet.NativeSerial+i,Name="SORTPET"+i}:null
            });
        }
        var state=original with {Items=rows.ToImmutableArray()};LocalSpecialAssetsRules.Validate(state);
        await store.ReleaseOwnerAsync(account.OwnerGuid,default);
        using var db=Open(path);using var command=db.CreateCommand();
        command.CommandText="UPDATE local_entry_characters SET gameplay_json=$profile,revision=revision+1";
        command.Parameters.AddWithValue("$profile",System.Text.Json.JsonSerializer.Serialize(account.Characters.Single().Gameplay with {SpecialAssets=state}));command.ExecuteNonQuery();
    }

    private static async Task SortTcp()
    {
        string folder=Path.Combine(Program.Work,"special-sort-tcp");Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"special.db");await SeedSort(path);
        await using var fixture=await Fixture.Create(folder);using var socket=await fixture.Open();await Enter(socket);
        var ordinary=await fixture.Store.ReadAssetsAsync(fixture.Account,default);ushort sequence=500;
        foreach(byte list in new byte[]{1,7})
        {
            var before=fixture.Account;var initial=before.Selected!.Gameplay.SpecialAssets;
            Sql(path,"CREATE TRIGGER reject_special_sort BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'special sort rollback'); END");
            await Send(socket,20,Request(list),sequence);Check.Bytes(LocalInventorySortPackets.Rejected(list),(await Expected(socket,1,20,sequence++)).Body);
            Check.Equal(before.Selected.Revision,fixture.Account.Selected!.Revision);
            Check.True(LocalSpecialAssetsRules.SameState(initial,fixture.Account.Selected.Gameplay.SpecialAssets));
            Sql(path,"DROP TRIGGER reject_special_sort");
            await Success(list,sequence++);var after=fixture.Account;Check.Equal(before.Selected.Revision+1,after.Selected!.Revision);
            foreach(var row in initial.Items)
            {
                ushort slot=row.Location==list&&row.Template.Kind==(list==1?LocalSpecialItemKind.Avatar:LocalSpecialItemKind.Pet)?
                    row.Attributes.Locked?row.Slot:row.Slot==10?(ushort)0:(ushort)2:row.Slot;
                Check.True(LocalSpecialAssetsRules.Same(row with {Slot=slot},after.Selected.Gameplay.SpecialAssets.Items.Single(r=>r.InstanceId==row.InstanceId)));
            }
            await Success(list,sequence);await Success(list,sequence++);await Success(list,sequence++);
            Check.Equal(after.Selected.Revision,fixture.Account.Selected!.Revision);
            byte[] wrong=Request(list);wrong[^1]=127;await Send(socket,20,wrong,sequence);
            Check.Bytes(LocalInventorySortPackets.Rejected(list),(await Expected(socket,1,20,sequence++)).Body);
            await Success(list,sequence++);
        }
        await Send(socket,20,Convert.FromHexString("06000000102E18132000"),sequence);
        Check.Bytes(Convert.FromHexString("00000004000000082E1000"),(await Expected(socket,1,20,sequence)).Body);
        await Expected(socket,0,488,sequence++);await Success(1,sequence++);
        var saved=fixture.Account.Selected!.Gameplay.SpecialAssets;
        var final=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.Equal(ordinary.AccountRevision,final.AccountRevision);Check.Equal(ordinary.Gold,final.Gold);Check.Equal(ordinary.Cera,final.Cera);
        foreach(var row in LocalItemRules.All(ordinary))Check.True(LocalItemRules.Same(row,LocalItemRules.All(final).Single(r=>r.InstanceId==row.InstanceId)));
        using var reconnect=await fixture.Open();await Enter(reconnect);
        Check.True(LocalSpecialAssetsRules.SameState(saved,fixture.Account.Selected!.Gameplay.SpecialAssets));
        static byte[] Request(byte list)=>Convert.FromHexString(list==1?"06000000100118082000":"06000000100718062000");
        async Task Success(byte list,ushort seq)
        {
            await Send(socket,20,Request(list),seq);var bag=await Expected(socket,0,13,seq);Check.Equal(list,bag.Body[0]);
            var character=fixture.Account.Selected!;var assets=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Bytes(list==1?LocalSpecialAssetsPackets.AvatarBag(character.Gameplay.SpecialAssets.Items.Where(r=>r.Location==1).Select(LocalSpecialAssetsModule.ItemView).ToArray(),character.Gameplay.SpecialAssets.AvatarExpansion)
                :LocalSpecialAssetsModule.PetBagPacket(character,assets),bag.Body);
            if(list==7)Check.Bytes(LocalSpecialAssetsPackets.Creatures(character.Gameplay.SpecialAssets.Items.Where(r=>r.Pet is not null).Select(r=>LocalSpecialAssetsModule.CreatureView(r)).ToArray()),(await Expected(socket,0,105,seq)).Body);
            Check.Bytes(Convert.FromHexString(list==1?"010400000008011000":"010400000008071000"),(await Expected(socket,1,20,seq)).Body);
        }
    }
    private static async Task SortUnknown()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            string path=Path.Combine(Program.Work,"special-sort-unknown-"+fault+".db");await SeedSort(path);var actual=new SqliteStateStore(path);
            var store=new PotionTests.FaultStore(actual);
            await using var owner=new GameSession(8,new LocalAssetsExecutor(store,new LocalEntryExecutor(actual,new CommerceIntegrationTests.Characters())));
            await Enter(owner);var account=Account(owner);store.Next=fault;Exception? error=null;
            try{await owner.SubmitAsync(new LocalInventorySortCommand(8,0){List=1});}catch(Exception e){error=e;}
            Check.True(ReferenceEquals(error,store.Cause));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!owner.Snapshot.Active);
            var cold=await new SqliteStateStore(path).ReadLocalEntryAsync(owner.Id,account.Epoch,default);
            Check.Equal(fault==PotionTests.Fault.After?(ushort)0:(ushort)10,cold.Characters.Single().Gameplay.SpecialAssets.Items.Single(r=>r.Template.TemplateId==100).Slot);
            Check.Equal(account.Selected!.Revision+(fault==PotionTests.Fault.After?1:0),cold.Characters.Single().Revision);
        }
    }
}
