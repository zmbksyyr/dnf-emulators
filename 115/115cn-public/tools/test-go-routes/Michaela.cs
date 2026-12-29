using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

public static class MichaelaTests
{
    private sealed class Timer : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 31, 5, 59, 56, TimeSpan.FromHours(8));
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Trace : IPacketSink, IProtocolLog
    {
        public void Dump(long id, string direction, string protocol, string description, ReadOnlySpan<byte> data) { }
        public int Notices;
        public Task SendAsync(ReadOnlyMemory<byte> frame, string description, CancellationToken ct)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[1..]) == 488) Notices++;
            return Task.CompletedTask;
        }
        public void Write(ProtocolLogLevel level, string tag, string message, long? id = null)
        {
            if (level >= ProtocolLogLevel.Warn) throw new InvalidDataException(tag + ": " + message);
        }
    }

    public static void Run(string client, string cache)
    {
        using var live = new PvfGameContent(PvfContentSource.OpenAsync(client, cache).GetAwaiter().GetResult());
        live.Install();
        var catalog = live.GetPvfRaidRewards();
        var temp = Directory.CreateTempSubdirectory("cn115-raid-retry-");
        var db = new SqliteConnectionFactory(Path.Combine(temp.FullName, "test.db"));
        try
        {
            new SqliteBootstrapStore(db).Migrate();
            long account = new SqliteAccountStore(db).CreateAccount("RaidFixture", Guid.NewGuid().ToString("N"),
                Guid.NewGuid().ToString("N"), 100000)!.AccountId;
            var characters = new SqliteCharacterStore(db);
            var items = new SqliteInventoryStore(db);
            var runs = new SqliteSpecialDungeonStore(db);
            var opts = new Cn115BootstrapOptions { EquipmentBagLastSlot = 9, SelectionStorageCapacity = 24 };
            var inventory = new Cn115Inventory(items, live.Items, opts, stackables: live.Items);
            var rewards = new Cn115ContentRewards(inventory, new Cn115ShopInventory(live.Items, inventory, opts),
                _ => throw new InvalidOperationException("A frozen draw must never reroll"), null!, null!, null!, 0);
            foreach (int raid in new[] { 15, 14 })
            {
                var clock = new Timer();
                var now = clock.Now;
                var name = raid == 15 ? "Mike" : "Dirk";
                var who = characters.Create(account, name, Encoding.ASCII.GetBytes(name), 0, 0, 24).Character!;
                var owner = new SpecialDungeonOwner(account, who.Id);
                var content = raid == 15 ? Cn110MichaelaSingleAwardsR1730.Content : Cn110DiregieSinglePlayableR1740.Content;
                void Check(bool ok, string why)
                {
                    if (!ok) throw new InvalidOperationException($"Raid {raid} reward: {why}");
                }
                string Seed()
                {
                    string id = Guid.NewGuid().ToString("N");
                    Check(runs.BeginPartyRunR1729(owner, id, content, new string('1', 64), [1], [1], [1], [owner]) &&
                        runs.AcknowledgePartyMemberR1725(owner, id, "loaded", [1], [1]) &&
                        runs.AcknowledgePartyMemberR1725(owner, id, "cleared", [1], [1]), "start and clear");
                    Check(!runs.AcknowledgePartyMemberR1725(owner, id, "reward-deferred", [1], [1]), "must freeze first");
                    // One bag slot, two equipment instances: exactly one has to be mailed.
                    var card = catalog.ModernPhase(raid, "normal", 0).First(c => c.Kind is "squad_item" or "party_card");
                    Cn115ContentRewards.Draw[] draws = new uint[] { 100051317, 100391202 }
                        .Select(item => new Cn115ContentRewards.Draw(card.Kind,
                            new MailAttachment(item, 1, inventory.NewItemState(item, 1), [], []))).ToArray();
                    var frozen = raid == 15
                        ? JsonSerializer.SerializeToUtf8Bytes(new Cn110MichaelaSingleAwardsR1730.FrozenDraw(id, catalog.Fingerprint, owner, [card], draws))
                        : JsonSerializer.SerializeToUtf8Bytes(new Cn110DiregieSingleAwardsR1740.FrozenDraw(id, catalog.Fingerprint, owner, [card], draws));
                    Check(runs.FreezePartyRewardDrawR1730(owner, id, [1], frozen), "freeze");
                    return id;
                }

                string run = Seed();
                int Uses(DateTimeOffset at, string counter) =>
                    runs.Usage(account, who.Id, content, DazzlementStash.Week(at), counter, -1);
                Cn110RaidRewardClaim.Result Settle(string id) => raid == 15
                    ? new Cn110MichaelaSingleAwardsR1730(catalog, runs, items, rewards).TrySettle(owner, id, now, new Random(1))
                    : new Cn110DiregieSingleAwardsR1740(catalog, runs, items, rewards).TrySettle(owner, id, now, new Random(1));
                long stamp = now.ToUnixTimeSeconds();
                Check(items.QueueMail(account, who.Id, Guid.NewGuid(), "fixture", Enumerable.Repeat(MailAttachment.Gold(1), 100).ToArray(),
                    stamp, stamp + 3), "fill mailbox");
                var draw = runs.PartyRewardDrawR1730(owner, run)!;
                Check(Settle(run).Deferred && !runs.DepartAfterRaidRewardRecovery(owner, run) &&
                    runs.PartySnapshotR1725(owner, run)!.Members.Single() is { Active: true, Cleared: true, RewardCommitted: false } &&
                    Uses(now, "clear") == 0 && Uses(now, "reward") == 0 && items.List(account, who.Id).Count == 0,
                    "failed mail leaves active draw, no inventory or weekly charge");
                Check(Cn110RaidRewardClaim.Find(runs, owner, run) == new Cn110RaidRewardClaim.Pending(DazzlementStash.Week(now), "normal") &&
                    Cn110RaidRewardClaim.Find(runs, new SpecialDungeonOwner(account, who.Id + 100), run) == null,
                    "marker binds actor, week and difficulty");

                var trace = new Trace();
                var session = new LogicalSession("raid");
                session.Authenticate(account, "fixture", Guid.NewGuid().ToString("N"));
                Check(session.TryAdvance(SessionState.RosterReady) && session.SelectCharacter(who.Id), "select hero");
                var c = new GameConnectionState(raid, 0, trace, session) { QuestTownId = 1, Cn115KeyMaterial = new byte[334] };
                var gate = new Cn115RaidPreparation(new Cn115RaidDirectory(), null!,
                    new ModernRaidRunStore(runs, items, null!), null!, new Cn115RaidProjection(characters, inventory, new()), trace)
                    { PartyRunStoreR1729 = runs, Clock = clock };
                try
                {
                    gate.AttachRewards(catalog, items, rewards);
                    void Tick() => gate.ReconcileAsync(c, default).GetAwaiter().GetResult();
                    Tick();
                    clock.Now = now.AddSeconds(4);
                    Tick();
                    Check(trace.Notices == 1 && Uses(now, "reward") == 0, "throttled while pending");
                    clock.Now = now.AddSeconds(6);
                    Tick();
                    Tick();
                    Check(runs.PartySnapshotR1725(owner, run) is { Closed: true, Members: [{ RewardCommitted: true, Departed: true }] } &&
                        draw.SequenceEqual(runs.PartyRewardDrawR1730(owner, run)!) && items.List(account, who.Id).Count == 1 &&
                        items.PendingMailIds(account, who.Id, clock.Now.ToUnixTimeSeconds()).Length == 1 &&
                        Uses(now, "reward") == 1 && Uses(now, "clear") == 1 && Uses(clock.Now, "reward") == 0,
                        "town recovery after roster loss: once only, original week, no reroll");
                }
                finally { gate.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
                var next = Seed();
                Check(Settle(next).WeeklyCap && Cn110RaidRewardClaim.Find(runs, owner, next) == null &&
                    runs.AcknowledgePartyMemberR1725(owner, next, "departed", [1], [1], rewardlessDeparture: true),
                    "true cap exits without deferred grant");
            }
            Console.WriteLine("PASS 14/15: full mailbox rollback, deferred town retry, replay, weekly boundary, cap");
        }
        finally
        {
            db.ClearPool();
            temp.Delete(true);
        }
    }
}
