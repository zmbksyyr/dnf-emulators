using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalCharacterOrderTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Character order295 padded native body swap move and reply bytes",Wire);
        yield return("Character order rules swap move before after and reject favorite slots",Rules);
        yield return("Character order durable storage slot reorder survives relogin and rolls back",Storage);
    }
    private static Task Wire()
    {
        // 本机抓到的移动样本，长度探针去掉了尾部 0。
        var move=LocalCharacterOrderPackets.Read(Convert.FromHexString("000100010000000003"));
        Check.True(!move.Swap);Check.True(move.Before);Check.True(!move.SourceFixed);Check.Equal(1u,move.Source);
        Check.True(!move.TargetFixed);Check.Equal(3u,move.Target);
        Check.Equal(move,LocalCharacterOrderPackets.Read(Convert.FromHexString("00010001000000000300000000000000")));
        var swap=LocalCharacterOrderPackets.Read(Convert.FromHexString("01000200000000050000000000000000"));
        Check.True(swap.Swap);Check.True(!swap.Before);Check.Equal(2u,swap.Source);Check.Equal(5u,swap.Target);
        foreach(string bad in new[]{"","02","00020001","0001000100000000030000000000000001","0001000100000000030000000000000100","0001020100000000"})
            Check.Throws<ProtocolException>(()=>LocalCharacterOrderPackets.Read(Convert.FromHexString(bad)));
        Check.Bytes([1,0,0,0,0,0,0,0],LocalCharacterOrderPackets.Reply(true));
        Check.Bytes([0,19,0,0,0,0,0,0],LocalCharacterOrderPackets.Reply(false));
        return Task.CompletedTask;
    }
    private static LocalAccountSnapshot Roster(LocalCharacter template,params ushort[] ids)
        =>LocalAccountSnapshot.Empty(Guid.NewGuid()) with
            {Characters=ids.Select((id,i)=>template with {Id=id,StorageSlot=(byte)i,Name="c"+id}).ToImmutableArray()};
    private static ImmutableArray<ushort>? Plan(LocalAccountSnapshot account,bool swap,bool before,uint source,uint target,bool fixedSlot=false)
        =>LocalCharacterOrderRules.Plan(account,new(1,swap,before,fixedSlot,source,false,target));
    private static async Task Rules()
    {
        var f=await QuestCinematicTests.Fixture.Create("character-order-rules");
        var account=Roster(f.Account.Selected!,10,11,12,13,14);
        Check.Equal("10,13,12,11,14",string.Join(",",Plan(account,true,false,1,3)!.Value));
        Check.Equal("10,12,11,13,14",string.Join(",",Plan(account,false,true,1,3)!.Value));
        Check.Equal("10,12,13,11,14",string.Join(",",Plan(account,false,false,1,3)!.Value));
        Check.Equal("10,13,11,12,14",string.Join(",",Plan(account,false,true,3,1)!.Value));
        Check.Equal("10,11,13,12,14",string.Join(",",Plan(account,false,false,3,1)!.Value));
        Check.Equal("10,11,12,13,14",string.Join(",",Plan(account,false,true,2,2)!.Value));
        Check.True(Plan(account,false,true,5,0) is null);Check.True(Plan(account,true,false,0,5) is null);
        Check.True(Plan(account,false,true,0,1,true) is null);
    }
    private static async Task Storage()
    {
        var f=await QuestCinematicTests.Fixture.Create("character-order");
        using(var list=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {list.Commit();f.Account=list.Proposed;}
        foreach(string name in new[]{"Second","Third"})
            using(var create=await f.Store.PrepareCreateAsync(f.Account,name,new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default))
            {create.Commit();f.Account=create.Proposed;}
        var ids=f.Account.Characters.Select(c=>c.Id).ToArray();Check.Equal(3,ids.Length);
        var rotated=ImmutableArray.Create(ids[2],ids[0],ids[1]);
        using(var rollback=await f.Store.PrepareCharacterOrderAsync(f.Account,rotated,default)){}
        Check.True((await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Characters.Select(c=>c.Id).SequenceEqual(ids));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var bad=await f.Store.PrepareCharacterOrderAsync(f.Account,[ids[0],ids[0],ids[1]],default);});
        using(var writer=await f.Store.PrepareCharacterOrderAsync(f.Account,rotated,default)){writer.Commit();f.Account=writer.Proposed;}
        Check.True(f.Account.Characters.Select(c=>c.Id).SequenceEqual(rotated));
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        Check.True(f.Account.Characters.Select(c=>c.Id).SequenceEqual(rotated));
        Check.True(f.Account.Characters.Select(c=>c.StorageSlot).SequenceEqual(f.Account.Characters.Select(c=>c.StorageSlot).Order()));
    }
}
