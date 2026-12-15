using System.Buffers.Binary;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalGmWalletDecreaseTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM wallet decrease persists balances enforces identity and replays exactly",DecreaseAndReplay);
    }

    private static Guid CharacterOperation(ushort character)
    {
        var bytes=Guid.NewGuid().ToByteArray();
        BinaryPrimitives.WriteUInt16LittleEndian(bytes,character);bytes[2]=0x57;bytes[3]=0x31;
        return new Guid(bytes);
    }

    private static async Task DecreaseAndReplay()
    {
        var fixture=await LocalGmGameTests.New("gm-wallet-decrease");
        var executor=fixture.Executor();
        async Task<LocalGmOutcome> Run(SessionCommand command)
            =>(LocalGmOutcome)fixture.Apply(await executor.ExecuteAsync(command,fixture.Context,default)).Outcome!;

        var grant=new LocalGmWalletGrantCommand("local",1,500,1000,CharacterOperation(1),"test wallet seed");
        Check.Equal(LocalGmStatus.Granted,(await Run(grant)).Result);
        long beforeCera=fixture.Assets.Cera,beforeGold=fixture.Assets.Gold;
        var decrease=new LocalGmWalletDecreaseCommand("local",1,200,400,CharacterOperation(1),"test wallet decrease");
        Check.Equal(LocalGmStatus.Granted,(await Run(decrease)).Result);
        Check.Equal(beforeCera-200,fixture.Assets.Cera);
        Check.Equal(beforeGold-400,fixture.Assets.Gold);
        Check.Equal(fixture.Assets.Cera,fixture.Account.Cera);
        Check.True(fixture.Assets.Receipts.ContainsKey($"gm-wallet-decrease:{decrease.OperationId:N}"));
        var committed=fixture.Assets;
        Check.Equal(LocalGmStatus.Replay,(await Run(decrease)).Result);
        await fixture.ColdUnchanged(committed);
        Check.Equal(LocalGmStatus.Rejected,(await Run(new LocalGmWalletDecreaseCommand("local",1,0,beforeGold+1,CharacterOperation(1),"overdraw"))).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Run(new LocalGmWalletDecreaseCommand("local",1,0,1,Guid.NewGuid(),"bad operation"))).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Run(new LocalGmWalletDecreaseCommand("local",2,0,1,CharacterOperation(1),"wrong character"))).Result);
        await fixture.ColdUnchanged(committed);
    }
}
