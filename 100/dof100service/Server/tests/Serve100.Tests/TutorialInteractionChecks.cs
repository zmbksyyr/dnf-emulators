using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class TutorialInteractionChecks
{
    internal static async Task Verify(GameSession owner,RouteContext context,List<WirePacket> frames,ILocalAssetsStore store)
    {
        var before=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.True(before is {Phase:LocalEntryPhase.TownReady,Selected.Gameplay.Tutorial.Completed:true});
        Check.True(LocalAssetsRules.CanMove(before,owner.Snapshot.Get<LocalDungeonState>(),owner.Snapshot.Get<LocalTownRecovery>()),
            "Tutorial return still blocks town commerce before the first C35");
        var assets=await store.ReadAssetsAsync(before,default);
        var entryStore=(ILocalEntryStore)store;
        using var entry=new LocalEntryModule(entryStore,[],()=>0);
        var routes=new RouteRegistry(entry.Routes());
        async Task<string> Dispatch(ushort opcode,ushort sequence,byte[] body)
        {
            var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,sequence,false,body,[]);
            Check.True(routes.TryGet(packet.Key,out var handler));
            return (await handler.HandleAsync(packet,context,default)).Outcome;
        }

        int start=frames.Count;
        var options=new byte[376];
        BinaryPrimitives.WriteUInt32LittleEndian(options,372);
        options[4+52*2]=1; // Rapid attack.
        Check.Equal("LocalEntryOptionsSaved",await Dispatch(197,20,options));
        Check.Equal(start,frames.Count);
        var current=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var saved=await entryStore.ReadLocalEntryAsync(owner.Id,before.Epoch,default);
        Check.Bytes(options[4..],current.GameOptions.ToArray());
        Check.Bytes(options[4..],saved.GameOptions.ToArray());
        Check.Equal(before.Selected!.Id,saved.Selected!.Id);
        Check.Equal(before.Selected.Revision,saved.Selected.Revision);

        Check.Equal("LocalEntryAccountInfo",await Dispatch(63,21,[]));
        var replies=frames.Skip(start).ToArray();
        Check.Equal(2,replies.Length);
        Check.Bytes(LocalEntryPackets.AccountWallet(current.Cera,0),replies.Single(p=>p is {Class:0,Opcode:53}).Body);
        var info=replies.Single(p=>p.Opcode==63);
        Check.Equal(NativeFinishedModule.FirstLoginMode?(byte)0:(byte)1,info.Class);
        Check.Bytes(NativeFinishedModule.FirstLoginMode?[]:LocalEntryPackets.Ack(),info.Body);
        frames.RemoveRange(start,replies.Length);

        // The tutorial fixture's session chain omits commerce. Use its live owner snapshot
        // and SQLite store directly, without publishing or committing a purchase.
        var commerce=new LocalCommerceExecutor(store,CommerceTests.FixtureCatalog(),new CommerceIntegrationTests.Items(),new FoundationExecutor());
        var scene=new CommandContext(owner.Id,owner.Snapshot);
        var merchant=await commerce.ExecuteAsync(new LocalFateExchangeQueryCommand(1),scene,default);
        Check.True(merchant is {Prepared:null,Outcome:LocalFateExchangeQueryOutcome {Result:LocalFateExchangeQueryStatus.Projected}},
            "The ordinary town NPC shop must be visible before C35");
        var cash=await commerce.ExecuteAsync(new LocalCashBuyCommand(22,99),scene,default);
        using(cash.Prepared)
        {
            // Commodity 99 costs seven CERA. A fresh empty wallet must reach the funds check.
            if(assets.Cera<7)
                Check.True(cash is {Prepared:null,Outcome:LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected,Error:11}},
                    "The cash shop rejected the town scene before checking the wallet");
            else
                Check.True(cash.Prepared?.Success.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.CashBought});
        }
        Check.True(LocalItemRules.SameAssets(assets,await store.ReadAssetsAsync(current,default)));
    }
}
