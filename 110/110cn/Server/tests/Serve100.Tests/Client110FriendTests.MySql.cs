using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class Client110FriendTests
{
    public static IEnumerable<(string Name, Func<Task> Run)> MySqlCases()
    {
        yield return ("110CN B39 social MySQL preserves the request across cold reads and distinguishes same-second reissues", RequestColdReadAsync);
        yield return ("110CN friends persist in MySQL across cold read and roll back an uncommitted removal", MySqlPersistenceAsync);
    }

    private static async Task RequestColdReadAsync()
    {
        const string sender = "cloud:906", target = "cloud:907";
        const long now = 1764800000;
        await using var database = await MySqlTestDatabase.CreateAsync();
        await using var lease = await MySqlLocalEntryTests.Activate(database);
        var store = new MySqlStateStore(lease);
        await store.InitializeLocalEntryAsync(default);
        foreach (string name in new[] { sender, target })
        {
            using var login = await store.PrepareLoginAsync(Guid.NewGuid(), name, default);
            login.Commit();
        }
        IClient110AccountFriendStore requests = store;
        (Client110AccountFriendState, Client110AccountFriendState) Add(Client110AccountFriendState a, Client110AccountFriendState b)
        {
            var added = Client110AccountFriendRules.AddRequest(a, b, sender, "Alpha", target, "Beta", "hi", 2, "kept", now);
            Check.Equal((ushort)0, added.ErrorCode);
            return (added.Sender, added.Target);
        }
        var first = await requests.MutatePairAsync(sender, target, Add, default);
        await database.Factory.ClearPoolAsync();
        requests = new MySqlStateStore(lease);
        var observed = (await requests.ReadAsync(target, default)).IncomingRequests.Single();
        Check.Equal(first.Second.IncomingRequests.Single(), observed);
        var second = await requests.MutatePairAsync(sender, target, (s, t) =>
        {
            var removed = Client110AccountFriendRules.RefuseOrCancel(s, t, sender, target, 5, now);
            Check.Equal((ushort)0, removed.ErrorCode);
            return Add(removed.Actor, removed.Peer);
        }, default);
        await database.Factory.ClearPoolAsync();
        requests = new MySqlStateStore(lease);
        var current = (await requests.ReadAsync(target, default)).IncomingRequests.Single();
        Check.Equal(second.Second.IncomingRequests.Single(), current);
        Check.True(observed != current, "same visible fields must not turn a new request into the old one");
        var saved = await requests.MutatePairAsync(target, sender, (t, s) =>
        {
            var accepted = Client110AccountFriendRules.Accept(t, s, target, "Beta", sender, "Alpha", 1, "mine", now);
            Check.Equal((ushort)0, accepted.ErrorCode);
            return (accepted.Accepter, accepted.Requester);
        }, default);
        Check.True(saved.First.IncomingRequests.IsEmpty && saved.Second.OutgoingRequests.IsEmpty);
        await database.Factory.ClearPoolAsync();
        requests = new MySqlStateStore(lease);
        Check.Equal("kept", (await requests.ReadAsync(sender, default)).Friends.Single().Memo);
        Check.Equal("mine", (await requests.ReadAsync(target, default)).Friends.Single().Memo);
    }

    private static async Task MySqlPersistenceAsync()
    {
        await using var database = await MySqlTestDatabase.CreateAsync();
        await using var lease = await MySqlLocalEntryTests.Activate(database);
        var store = new MySqlStateStore(lease);
        await store.InitializeLocalEntryAsync(default);
        await using var session = new GameSession(16, new LocalClient110FriendExecutor(store, store, store, new SeedExecutor()));
        var owner = await CreateAsync("cloud:200", "Sender", session.Id);
        var target = await CreateAsync("cloud:201", "Friend", Guid.NewGuid());
        var identity = LocalClient110FriendIdentity.From(1, target, target.Selected!);
        await session.SubmitAsync(new Seed(owner, await store.ReadAssetsAsync(owner, default)));
        var added = await session.SubmitAsync(new LocalClient110FriendCommand(LocalClient110FriendAction.Add, 1, "Friend"));
        var result = (LocalClient110FriendOutcome)added.Outcome!;
        Check.Equal(LocalClient110FriendStatus.Added, result.Status);

        await database.Factory.ClearPoolAsync();
        var cold = new MySqlStateStore(lease);
        var saved = await cold.ReadLocalEntryAsync(owner.OwnerGuid, owner.Epoch, default);
        Check.Equal(identity, saved.Selected!.Gameplay.Client110Friends!.Value.Single());
        var targets = await cold.ReadClient110FriendTargetsAsync([identity.Character], default);
        Check.True(identity.Matches(targets.Single().Account, targets.Single().Character, 1));

        var before = await cold.ReadAssetsAsync(saved, default);
        var selected = saved.Selected!;
        var removed = selected with { Gameplay = selected.Gameplay with { Client110Friends = [] } };
        using (var rollback = await cold.PrepareGameplayChangeAsync(saved, before, removed, before, default))
            Check.Equal(0, rollback.ProposedAccount.Selected!.Gameplay.Client110Friends!.Value.Length);

        await database.Factory.ClearPoolAsync();
        cold = new MySqlStateStore(lease);
        var after = await cold.ReadLocalEntryAsync(saved.OwnerGuid, saved.Epoch, default);
        Check.Equal(saved.Selected!.Revision, after.Selected!.Revision);
        Check.Equal(identity, after.Selected.Gameplay.Client110Friends!.Value.Single());

        async Task<LocalAccountSnapshot> CreateAsync(string accountName, string name, Guid sessionId)
        {
            LocalAccountSnapshot account;
            using (var login = await store.PrepareLoginAsync(sessionId, accountName, default))
            {
                login.Commit();
                account = login.Proposed;
            }
            using (var list = await store.PrepareSaveAsync(account, account with { Phase = LocalEntryPhase.CharacterList }, false, default))
            {
                list.Commit();
                account = list.Proposed;
            }
            var template = new LocalEntryTests.SyntheticTemplates().Get(0)! with { SourceHash = new string('A', 64) };
            using (var create = await store.PrepareCreateAsync(account, name, template, 1, default))
            {
                create.Commit();
                account = create.Proposed;
            }
            using var select = await store.PrepareSaveAsync(account,
                account with { Phase = LocalEntryPhase.TownReady, Selected = account.Characters.Single() }, false, default);
            select.Commit();
            return select.Proposed;
        }
    }
}
