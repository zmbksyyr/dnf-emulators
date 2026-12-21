using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class GmWebItemTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM web items use the town owner, persist upgrade and forge, and reject stale or conflicting edits",Online);
        yield return("GM web items fence a live login, delete offline and preserve exact receipts after reconnect",Offline);
    }

    private sealed record Seed(LocalGmGameTests.Fixture Fixture):SessionCommand;
    private sealed class Bootstrap:ICommandExecutor
    {
        private ICommandExecutor? inner;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not Seed seed)return inner!.ExecuteAsync(command,context,token);
            var f=seed.Fixture;
            inner=f.Executor();
            return ValueTask.FromResult(new CommandEffect("Seed",new LocalGmOutcome(LocalGmStatus.Granted,f.Account,f.Assets,Apply:true)));
        }
    }

    private static async Task<LocalGmGameTests.Fixture> New(string name,Guid? owner=null)
    {
        var f=await LocalGmGameTests.New(name,owner);
        foreach(string text in new[]{"//item 120","//item 110 7"})
            Check.Equal(LocalGmStatus.Granted,(await f.Gm(new(text,Guid.NewGuid().ToString("N")))).Result);
        Check.Equal(2,f.Assets.Items.Length);
        return f;
    }

    private static LocalGmItemTarget Target(LocalItemAsset item)=>new(item.Location,item.Slot,item.Template.TemplateId,item.InstanceId);
    private static LocalGmItemCommand Upgrade(LocalAssetsSnapshot assets)=>new("local",assets.CharacterId,Guid.NewGuid(),
        assets.Revision,LocalGmItemAction.Upgrade,[Target(LocalItemRules.FromWeapon(assets.Weapons.Single()))],12,8);

    private static void Same(LocalAssetsSnapshot expected,LocalAssetsSnapshot actual)
    {
        Check.Equal(expected.Revision,actual.Revision);
        Check.True(LocalItemRules.SameAssets(expected,actual));
    }

    private static async Task<LocalAssetsSnapshot> Confirm(LocalGmOperatorService service,LocalGmItemCommand command,
        CancellationToken token,LocalGmStatus status=LocalGmStatus.Granted)
    {
        var (first,read)=await service.RunWebItemsAsync(command,token);
        Check.True(first.Result==status,$"Expected {status}, received {first.Status} {first.Reason}");
        Check.True(read is {Result:LocalGmStatus.Replay,Assets:not null});
        var actual=read!.Assets!;
        Same(first.Assets!,actual);
        Check.Equal(command.Revision+1,actual.Receipts[command.Key].Revision);
        if(status==LocalGmStatus.Granted)Check.Equal(command.Revision+1,actual.Revision);
        return actual;
    }

    private static async Task Online()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=timeout.Token;
        await using var owner=new GameSession(8,new Bootstrap());
        var f=await New("web-items-online",owner.Id);
        await owner.SubmitAsync(new Seed(f),token);
        // No offline executor here. Successful writes must use the registered owner.
        using var service=new LocalGmOperatorService(Program.Work,new(["local"]),NullLogger<LocalGmOperatorService>.Instance);
        service.Register(owner);
        Check.True(service.IsCharacterOnline("local",f.Assets.CharacterId));
        async Task Verify(LocalAssetsSnapshot expected)
        {
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Equal(owner.Id,account.OwnerGuid);
            Check.Equal(LocalEntryPhase.TownReady,account.Phase);
            Check.Equal(expected.CharacterId,account.Selected!.Id);
            var live=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.True(live.Current(account));
            Same(expected,live);
            Same(expected,await new SqliteStateStore(f.Path).ReadAssetsAsync(account,token));
        }
        async Task Reject(LocalGmItemCommand command,LocalGmStatus status=LocalGmStatus.Rejected)
        {
            var (first,read)=await service.RunWebItemsAsync(command,token);
            Check.True(first.Result==status,$"Expected {status}, received {first.Status} {first.Reason}");
            Check.True(read is null);
        }

        var weapon=LocalItemRules.FromWeapon(f.Assets.Weapons.Single());
        Check.True(weapon.Attributes is {AmplificationType:0,AmplificationValue:0,InitialAmplification:false});
        var edit=Upgrade(f.Assets);
        await Reject(edit with {Forge=9});
        await Reject(edit with {Upgrade=32});
        await Reject(edit with {Items=[Target(f.Assets.Items[0])],Forge=0});
        await Verify(f.Assets);
        var upgraded=await Confirm(service,edit,token);
        var expected=weapon with {Attributes=weapon.Attributes with {Reinforcement=12,Forge=8},
            Raw119=weapon.Raw119.SetItem(10,12).SetItem(0x57,8)};
        Check.True(LocalItemRules.Same(expected,LocalItemRules.FromWeapon(upgraded.Weapons.Single())));
        Check.Equal(f.Assets.Receipts.Count+1,upgraded.Receipts.Count);
        Same(upgraded,await Confirm(service,edit,token,LocalGmStatus.Replay));
        await Reject(edit with {Upgrade=11}); // same operation ID, changed input
        await Reject(edit with {OperationId=Guid.NewGuid(),Upgrade=11}); // stale revision
        await Reject(Upgrade(upgraded),LocalGmStatus.Unchanged);
        await Verify(upgraded);

        var first=Target(upgraded.Items[0]);
        var second=Target(upgraded.Items[1]);
        var clear=new LocalGmItemCommand("local",upgraded.CharacterId,Guid.NewGuid(),upgraded.Revision,
            LocalGmItemAction.Clear,[first,second]);
        await Reject(clear with {Action=LocalGmItemAction.Delete});
        await Reject(clear with {Items=[first,first]});
        await Reject(clear with {Items=[first,second with {Slot=first.Slot}]});
        await Reject(clear with {Items=[first,second with {InstanceId=Guid.NewGuid()}]});
        await Reject(clear with {Items=[first,second with {Template=120}]});
        await Verify(upgraded); // A bad second target must never remove the first stack.
        var cleared=await Confirm(service,clear,token);
        Check.True(cleared.Items.IsEmpty);
        Check.True(LocalItemRules.Same(expected,LocalItemRules.FromWeapon(cleared.Weapons.Single())));
        Check.Equal(upgraded.Receipts.Count+1,cleared.Receipts.Count);
        Same(cleared,await Confirm(service,clear,token,LocalGmStatus.Replay));
        Same(cleared,await Confirm(service,edit,token,LocalGmStatus.Replay));
        await Verify(cleared);
    }

    private static async Task Offline()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=timeout.Token;
        var f=await New("web-items-offline");
        using var service=new LocalGmOperatorService(Program.Work,new(["local"]),
            NullLogger<LocalGmOperatorService>.Instance,webExecutor:()=>f.Executor());
        var edit=Upgrade(f.Assets);
        var blocked=await service.RunWebItemsAsync(edit,token);
        Check.True(blocked.First.Result is LocalGmStatus.LeaseLost or LocalGmStatus.Rejected);
        Check.True(blocked.Read is null);
        await f.ColdUnchanged(f.Assets);
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,token);
        var upgraded=await Confirm(service,edit,token);
        Check.True(LocalItemRules.FromWeapon(upgraded.Weapons.Single()).Attributes is {Reinforcement:12,Forge:8});
        var delete=new LocalGmItemCommand("local",upgraded.CharacterId,Guid.NewGuid(),upgraded.Revision,
            LocalGmItemAction.Delete,[Target(upgraded.Items[0])]);
        var deleted=await Confirm(service,delete,token);
        Check.True(LocalItemRules.Same(upgraded.Items[1],deleted.Items.Single()));
        Same(deleted,await Confirm(service,delete,token,LocalGmStatus.Replay));
        var store=new SqliteStateStore(f.Path);
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),token)){login.Commit();f.Account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(f.Account,f.Account with
            {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,token))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await store.ReadAssetsAsync(f.Account,token);
        Same(deleted,f.Assets);
        var replay=await f.Executor().ExecuteAsync(delete,f.Context,token);
        Check.True(replay.Prepared is null&&replay.Outcome is LocalGmOutcome {Result:LocalGmStatus.Replay});
        await f.ColdUnchanged(deleted);
    }
}
