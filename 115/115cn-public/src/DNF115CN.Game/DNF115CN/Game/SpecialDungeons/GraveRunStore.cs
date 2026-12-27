using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class GraveRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, SqliteSpecialDungeonBindings bindings, PvfGraveCatalog rules, Cn115GraveOptions options, Func<int, bool, PvfLegacyRaidScene> scenes)
{
	public sealed record Envelope(string Process, GraveRun.Checkpoint State);

	public sealed record Transition(byte[] Response)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; set; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public const string Content = "grave";

	public const int CharacterLimit = 6;

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; set; }

	public DungeonAccessSettings Access => GmDrops?.Access ?? new DungeonAccessSettings();

	private byte[] Serialize(GraveRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture()));
	}

	public int Best(SpecialDungeonOwner owner, string period)
	{
		return store.Usage(owner.Account, owner.Character, "grave", period, "best", -1);
	}

	public int Coins(long account, string period)
	{
		return store.AccountUsage(account, "grave", period, "coins", -1);
	}

	public long[] Roster(long account, string period)
	{
		return bindings.Read(account, rules.Dungeon, period);
	}

	public bool CanEnter(SpecialDungeonOwner owner, string period)
	{
		long[] array = Roster(owner.Account, period);
		if (!array.Contains(owner.Character))
		{
			return array.Length < 6;
		}
		return true;
	}

	private void Validate(GraveRun run, DateTimeOffset now)
	{
		GraveRun.Restore(rules, options, scenes, run.Capture(), now, disconnect: false);
	}

	private SpecialDungeonEconomy Empty(SpecialDungeonOwner owner)
	{
		return new SpecialDungeonEconomy(owner, checked((uint)inventory.Gold(owner.Account, owner.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>());
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner actor, GraveRun run, string key, byte[] identity, byte[] response, DateTimeOffset now)
	{
		run.FreezeGmMaterials(GmDrops?.Snapshot.Profile((uint)rules.Dungeon, rules.Difficulty));
		Validate(run, now);
		if (actor != run.Owner || run.State != GraveRun.RunState.Ready)
		{
			throw Bad("creation owner/state");
		}
		if (run.Period != GraveRun.Week(now) || !CanEnter(actor, run.Period))
		{
			return null;
		}
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "grave", rules.Fingerprint, -1L, Serialize(run)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), key, identity, response, Array.Empty<SpecialDungeonEconomy>());
	}

	public GraveRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (!(savedSpecialDungeon?.Content == "grave"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public SpecialDungeonCommitResult? Admit(SpecialDungeonOwner actor, string id, long connection, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "grave")
		{
			return null;
		}
		byte[] bytes = Encoding.UTF8.GetBytes("entry");
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, "entry", bytes);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		GraveRun graveRun = Decode(savedSpecialDungeon, now);
		if (!graveRun.Start(connection, now))
		{
			return null;
		}
		SpecialDungeonEconomy item = Empty(actor) with
		{
			CharacterBinding = new SpecialDungeonCharacterBinding(rules.Dungeon, graveRun.Period, 6)
		};
		Validate(graveRun, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "grave", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(graveRun)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), "entry", bytes, new byte[1] { 1 }, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item));
	}

	public GraveRun[] RecoverOpen(DateTimeOffset now)
	{
		List<GraveRun> list = new List<GraveRun>();
		foreach (var item in store.OpenRuns("grave"))
		{
			string text = "recover:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (GraveRun _) => new Transition(new byte[1] { 1 })) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<GraveRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "grave")
		{
			return null;
		}
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, key, identity);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		GraveRun graveRun = Decode(savedSpecialDungeon, now);
		GraveRun.Checkpoint checkpoint = graveRun.Capture();
		Transition transition2 = transition(graveRun);
		GraveRun.Checkpoint checkpoint2 = graveRun.Capture();
		bool flag = checkpoint2.Floors.Length == checkpoint.Floors.Length + 1;
		if (actor != graveRun.Owner || checkpoint.ResultCommitted != checkpoint2.ResultCommitted || !Same(checkpoint.RankGrants, checkpoint2.RankGrants) || !Same(checkpoint.Floors, checkpoint2.Floors.Take(checkpoint.Floors.Length).ToArray()) || checkpoint2.Floors.Length < checkpoint.Floors.Length || checkpoint2.Floors.Length > checkpoint.Floors.Length + 1 || (flag && (checkpoint2.Floors[^1].Committed || checkpoint2.Stage != checkpoint.Stage)) || checkpoint2.Stage < checkpoint.Stage || checkpoint2.Stage > checkpoint.Stage + 1 || transition2.Quests.Any((SpecialDungeonQuestProgress q) => q.Owner != actor) || (transition2.Quests.Count > 0 && !flag) || (!checkpoint.StartedAt.HasValue && checkpoint2.StartedAt.HasValue))
		{
			throw Bad("state/quest progression");
		}
		Validate(graveRun, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "grave", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(graveRun), graveRun.Closed), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), key, identity, transition2.Response, Array.Empty<SpecialDungeonEconomy>(), transition2.Quests);
	}

	public SpecialDungeonCommitResult? ClaimFloor(SpecialDungeonOwner actor, string id, int floor, Cn115ContentRewards delivery, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "grave")
		{
			return null;
		}
		string text = "floor:" + floor;
		byte[] bytes = Encoding.UTF8.GetBytes(text);
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, text, bytes);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		GraveRun graveRun = Decode(savedSpecialDungeon, now);
		if (graveRun.Owner != actor || !graveRun.PendingFloor || graveRun.Cleared != floor)
		{
			return null;
		}
		int num = Best(actor, graveRun.Period);
		int coins = Coins(actor.Account, graveRun.Period);
		int before = coins;
		GraveRun.Award[] array = Limit((floor > num || Access.IgnoreRewardLimits) ? graveRun.DrawFloor(floor) : Array.Empty<GraveRun.Award>(), ref coins);
		if (!graveRun.CommitFloor(array))
		{
			throw Bad("floor grant");
		}
		List<SpecialDungeonUsage> usage = new List<SpecialDungeonUsage> { Counter(graveRun.Period, "best", -1, Math.Max(0, floor - num), rules.MaxStage, num) };
		return CommitReward(savedSpecialDungeon, graveRun, text, bytes, array, usage, before, coins, delivery, now);
	}

	public SpecialDungeonCommitResult? ClaimResult(SpecialDungeonOwner actor, string id, Cn115ContentRewards delivery, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "grave")
		{
			return null;
		}
		byte[] bytes = Encoding.UTF8.GetBytes("result");
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, "result", bytes);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		GraveRun run = Decode(savedSpecialDungeon, now);
		if (run.Owner != actor || run.State != GraveRun.RunState.Finished || run.PendingFloor)
		{
			return null;
		}
		int coins = Coins(actor.Account, run.Period);
		int before = coins;
		List<SpecialDungeonUsage> usage = new List<SpecialDungeonUsage>();
		GraveRun.Award[] array = rules.RankCoins.Keys.Order().Select((int stage) =>
		{
			if (stage > run.Cleared)
			{
				return (GraveRun.Award)null;
			}
			int num = store.Usage(actor.Account, actor.Character, "grave", run.Period, "rank", stage);
			bool flag = num < Access.RewardLimit(1);
			usage.Add(Counter(run.Period, "rank", stage, flag ? 1 : 0, Access.RewardLimit(1), num));
			return Limit((!flag) ? Array.Empty<GraveRun.Award>() : new GraveRun.Award[1] { run.DrawRank(stage) }, ref coins).SingleOrDefault();
		}).ToArray();
		if (!run.CommitResult(array))
		{
			throw Bad("rank grant");
		}
		return CommitReward(savedSpecialDungeon, run, "result", bytes, array.OfType<GraveRun.Award>().ToArray(), usage, before, coins, delivery, now);
	}

	private GraveRun.Award[] Limit(GraveRun.Award[] awards, ref int coins)
	{
		if (coins < 0 || coins > rules.CoinLimit)
		{
			throw Bad("account coin cap");
		}
		List<GraveRun.Award> list = new List<GraveRun.Award>();
		foreach (GraveRun.Award award in awards)
		{
			int num = ((award.Item == rules.Coin) ? Math.Min(award.Count, rules.CoinLimit - coins) : award.Count);
			if (num != 0)
			{
				list.Add(award with
				{
					Count = num
				});
				if (award.Item == rules.Coin)
				{
					coins += num;
				}
			}
		}
		return list.ToArray();
	}

	private static SpecialDungeonUsage Counter(string period, string counter, int stage, int amount, int max, int before)
	{
		return new SpecialDungeonUsage(period, counter, stage, amount, max, before)
		{
			CheckOnly = (amount == 0)
		};
	}

	private SpecialDungeonCommitResult? CommitReward(SavedSpecialDungeon saved, GraveRun run, string key, byte[] identity, GraveRun.Award[] awards, List<SpecialDungeonUsage> usage, int before, int coinsAfter, Cn115ContentRewards delivery, DateTimeOffset now)
	{
		SpecialDungeonOwner owner = run.Owner;
		usage.Add(Counter(run.Period, "coins", -1, coinsAfter - before, rules.CoinLimit, before) with
		{
			AccountScope = true
		});
		checked
		{
			PvfContentRewardRecipe.Selection[] array = (from r in awards
				group r by r.Item into g
				select new PvfContentRewardRecipe.Selection((uint)g.Key, (uint)g.Sum((GraveRun.Award r) => r.Count), null)).ToArray();
			Cn115ContentRewards.Draw[] array2 = delivery.ResolveSelections(array, "grave", Cn115GraveOptions.Random(run.Seed, key));
			if (array2.Length != array.Length || !array2.Zip(array).All(((Cn115ContentRewards.Draw First, PvfContentRewardRecipe.Selection Second) p) => p.First.Item.Item == p.Second.Item && p.First.Item.Quantity == p.Second.Count))
			{
				throw Bad("reward carrier expansion");
			}
			Cn115ContentRewards.Delivery delivery2 = delivery.AllocateWithMail(inventory.List(owner.Account, owner.Character), array2);
			if ((object)delivery2 == null)
			{
				return null;
			}
			if (delivery2.Direct.Gold != 0)
			{
				throw Bad("unexpected gold");
			}
			long num = now.ToUnixTimeSeconds();
			Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("grave-mail:" + saved.RunId + ":" + key)).AsSpan(0, 16));
			SpecialDungeonEconomy item = Empty(owner) with
			{
				Deliveries = delivery2.Direct.Inventory.NewItems,
				StackUpdates = delivery2.Direct.Inventory.Updates,
				Usage = usage,
				Mail = ((delivery2.Mail.Length == 0) ? null : new SpecialDungeonMail(request, "冥灵之塔奖励", num, num + 2592000, delivery2.Mail))
			};
			Validate(run, now);
			return inventory.CommitSpecialDungeon(owner, new SpecialDungeonCheckpoint(saved.RunId, "grave", rules.Fingerprint, saved.Revision, Serialize(run)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(owner), key, identity, new byte[1] { 1 }, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item));
		}
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<GraveRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "grave" || savedSpecialDungeon.Closed)
		{
			throw Bad("battle use owner");
		}
		GraveRun graveRun = Decode(savedSpecialDungeon, now);
		GraveRun.Checkpoint checkpoint = graveRun.Capture();
		if (graveRun.State != GraveRun.RunState.Fighting || !update(graveRun))
		{
			throw Bad("battle use state");
		}
		if (!Same(graveRun.Capture() with
		{
			Dead = checkpoint.Dead,
			LifeGeneration = checkpoint.LifeGeneration,
			LifeX = checkpoint.LifeX,
			LifeY = checkpoint.LifeY
		}, checkpoint))
		{
			throw Bad("battle use transition");
		}
		Validate(graveRun, now);
		return new SpecialDungeonCheckpoint(id, "grave", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(graveRun));
	}

	private GraveRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		if (saved.Content != Content)
		{
			throw new InvalidDataException("Another special run owns this character");
		}
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("checkpoint");
		GraveRun run = GraveRun.Restore(rules, options, scenes, envelope.State, now, envelope.Process != process);
		if (saved.RunId != run.Id.ToString("N") || saved.RulesHash != rules.Fingerprint || saved.Closed != run.Closed || saved.Owners.Any((SpecialDungeonOwner o) => o != run.Owner) || (!saved.Closed && saved.Owners.Length != 1))
		{
			throw Bad("checkpoint identity");
		}
		Validate(run, now);
		return run;
	}

	private static bool Same<T>(T a, T b)
	{
		return JsonSerializer.Serialize(a) == JsonSerializer.Serialize(b);
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid Grave storage " + reason);
	}
}
