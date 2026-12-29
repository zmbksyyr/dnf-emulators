using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class WatcherRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfWatcherCatalog catalog, Func<int, int, PvfLegacyRaidScene> scene, int disconnectSeconds)
{
	public sealed record Envelope(string Process, WatcherRun.Checkpoint State);

	public sealed record Transition(byte[] Response, IReadOnlyList<SpecialDungeonEconomy> Economy)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; set; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public const string Content = "watcher";

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; set; }

	private byte[] Serialize(WatcherRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture()));
	}

	private static SpecialDungeonOwner Owner(WatcherRun run)
	{
		return new SpecialDungeonOwner(run.Owner.Account, run.Owner.Id);
	}

	private void Validate(WatcherRun run, DateTimeOffset now)
	{
		if (run.DisconnectSeconds != disconnectSeconds || !((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(scene(run.Encounter.Dungeon, run.Maze)).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(run.Battle.Capture().BaseScene)))
		{
			throw Bad("scene/policy changed");
		}
		WatcherRun.Restore(catalog, run.Capture(), now, disconnect: false);
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner actor, WatcherRun run, string key, byte[] identity, byte[] response, DateTimeOffset now)
	{
		Validate(run, now);
		if (actor != Owner(run) || run.State != WatcherRun.RunState.Ready)
		{
			throw Bad("creation owner/state");
		}
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "watcher", catalog.Fingerprint, -1L, Serialize(run)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), key, identity, response, Array.Empty<SpecialDungeonEconomy>());
	}

	public WatcherRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (!(savedSpecialDungeon?.Content == "watcher"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public WatcherRun[] RecoverOpen(DateTimeOffset now)
	{
		List<WatcherRun> list = new List<WatcherRun>();
		foreach (var item in store.OpenRuns("watcher"))
		{
			string text = "recover:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (WatcherRun _) => new Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<WatcherRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "watcher")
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
		WatcherRun run = Decode(savedSpecialDungeon, now);
		WatcherRun.Checkpoint before = run.Capture();
		Transition transition2 = transition(run);
		if (actor != Owner(run) || transition2.Economy.Count > 1 || transition2.Economy.Any((SpecialDungeonEconomy e) => e.Owner != actor || (object)e.RubyCurse != null || (object)e.CharacterBinding != null || e.Usage.Count > 0))
		{
			throw Bad("economy owner");
		}
		bool num = !before.StartedAt.HasValue && run.StartedAt.HasValue;
		SemiraidEncounter.Death[] array = run.Encounter.Deaths.Except(before.Battle.Encounter.Deaths).ToArray();
		bool flag = array.Length != 0;
		bool flag2 = !before.Claimed && run.Claimed && !flag;
		if (before.Battle.Encounter.Deaths.Any((SemiraidEncounter.Death d) => !run.Encounter.Deaths.Contains(d)) || transition2.Quests.Any((SpecialDungeonQuestProgress q) => q.Owner != actor) || (transition2.Quests.Count > 0 && !flag))
		{
			throw Bad("death/quest progression");
		}
		if (num)
		{
			if (((before.State != WatcherRun.RunState.Ready || run.State != WatcherRun.RunState.Fighting || run.Attempt != 1) | flag) || run.Encounter.Room != 0 || transition2.Economy.Count != 1 || run.LifeGeneration != 0)
			{
				throw Bad("admission transition");
			}
			ValidateEntry(run, transition2.Economy[0]);
		}
		else
		{
			if (flag)
			{
				if (before.State != WatcherRun.RunState.Fighting || array.Any((SemiraidEncounter.Death d) => d.Room != before.Battle.Encounter.Room || d.Layer != before.Battle.Encounter.Layers.GetValueOrDefault(d.Room, -1)) || transition2.Economy.Count != 1)
				{
					throw Bad("kill transition");
				}
				SpecialDungeonEconomy specialDungeonEconomy = transition2.Economy[0];
				long num2 = run.Battle.GaugeGain(array);
				if (Plain(specialDungeonEconomy, experience: true, gauge: true))
				{
					if (run.Variant.Paid)
					{
						WatcherGaugeChange watcherGauge = specialDungeonEconomy.WatcherGauge;
						if ((object)watcherGauge == null || watcherGauge.Maximum != catalog.MaximumGauge || watcherGauge.Gauge != Math.Min(watcherGauge.Maximum, watcherGauge.Expected.Gauge + num2))
						{
							goto IL_03af;
						}
					}
					if ((run.Variant.Paid || (object)specialDungeonEconomy.WatcherGauge == null) && (long)run.MonsterExperience + (long)run.BossExperience - before.MonsterExperience - before.BossExperience == (specialDungeonEconomy.Experience?.Amount ?? 0))
					{
						goto IL_045d;
					}
				}
				goto IL_03af;
			}
			if (flag2)
			{
				if (before.State != WatcherRun.RunState.Cleared || !before.ClearGold.HasValue || transition2.Economy.Count != 1 || !Plain(transition2.Economy[0], experience: false, gauge: false, gold: true) || transition2.Economy[0].GoldReward != before.ClearGold)
				{
					throw Bad("clear claim");
				}
			}
			else if (transition2.Economy.Count != 0)
			{
				throw Bad("economics outside entry/kill/claim");
			}
		}
		goto IL_045d;
		IL_03af:
		throw Bad("kill economics");
		IL_045d:
		Validate(run, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "watcher", catalog.Fingerprint, savedSpecialDungeon.Revision, Serialize(run), run.Closed), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), key, identity, transition2.Response, transition2.Economy, transition2.Quests);
	}

	private void ValidateEntry(WatcherRun run, SpecialDungeonEconomy e)
	{
		PvfWatcherCatalog.Variant rule = run.Variant;
		if (e.GoldCost != 0 || e.GoldReward != 0 || e.Deliveries.Count > 0 || e.StackUpdates.Count > 0 || (object)e.Mail != null || (object)e.Experience != null)
		{
			throw Bad("entry grant");
		}
		if (!rule.Paid)
		{
			if (e.Materials.Count != 0 || e.Shared.Count != 0 || (object)e.Fatigue != null || (object)e.WatcherGauge != null)
			{
				throw Bad("quest entry costs");
			}
			return;
		}
		CharacterFatigueConsumption fatigue = e.Fatigue;
		if ((object)fatigue == null || (object)SqliteFatigueStore.Project(fatigue) == null)
		{
			throw Bad("entry fatigue");
		}
		int available = fatigue.Available;
		if (available < rule.MinimumFatigue || fatigue.Cost != Math.Min(rule.Fatigue, available))
		{
			throw Bad("minimum fatigue cost");
		}
		int num = ((rule.Dungeon == catalog.RewardDungeon) ? catalog.RequiredGauge : 0);
		WatcherGaugeChange watcherGauge = e.WatcherGauge;
		if ((object)watcherGauge == null || watcherGauge.Maximum != catalog.MaximumGauge || watcherGauge.Expected.Gauge < num || watcherGauge.Gauge != watcherGauge.Expected.Gauge - num)
		{
			throw Bad("gauge entry cost");
		}
		(uint, long)[] array = e.Materials.Select((EquipmentMaterialConsumption m) => ((uint Item, long Count))(Item: m.Item.Item, Count: m.Count)).Concat(e.Shared.Select((EquipmentSharedConsumption m) => ((uint Item, long Count))(Item: m.Item, Count: m.Count))).ToArray();
		bool flag = array.Sum(((uint Item, long Count) c) => c.Count) == 1 && array.All(((uint Item, long Count) c) => catalog.Passes.Any((PvfWatcherCatalog.Pass p) => p.Dungeon == rule.Dungeon && p.Item == c.Item));
		bool flag2 = array.Sum(((uint Item, long Count) c) => c.Count) == rule.StoneCost && array.All(((uint Item, long Count) c) => catalog.Stones.Contains(checked((int)c.Item)));
		Cn115GmDropRules? gmDrops = GmDrops;
		bool num2;
		if (gmDrops == null || !gmDrops.Access.FreeEntryMaterials)
		{
			if (flag)
			{
				return;
			}
			num2 = !flag2;
		}
		else
		{
			num2 = array.Length != 0;
		}
		if (!num2)
		{
			return;
		}
		throw Bad("ticket/stone payment");
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<WatcherRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if ((object)savedSpecialDungeon == null || savedSpecialDungeon.Content != "watcher" || savedSpecialDungeon.Closed)
		{
			throw Bad("battle use owner");
		}
		WatcherRun watcherRun = Decode(savedSpecialDungeon, now);
		WatcherRun.Checkpoint checkpoint = watcherRun.Capture();
		if (watcherRun.State != WatcherRun.RunState.Fighting || !update(watcherRun))
		{
			throw Bad("battle use state");
		}
		if (!((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(watcherRun.Capture() with
		{
			Dead = checkpoint.Dead,
			LifeGeneration = checkpoint.LifeGeneration,
			Revives = checkpoint.Revives,
			LifeX = checkpoint.LifeX,
			LifeY = checkpoint.LifeY
		}).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(checkpoint)))
		{
			throw Bad("battle use transition");
		}
		Validate(watcherRun, now);
		return new SpecialDungeonCheckpoint(id, "watcher", catalog.Fingerprint, savedSpecialDungeon.Revision, Serialize(watcherRun));
	}

	private WatcherRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		if (saved.Content != Content)
		{
			throw new InvalidDataException("Another special run owns this character");
		}
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("checkpoint");
		WatcherRun run = WatcherRun.Restore(catalog, envelope.State, now, envelope.Process != process);
		if (saved.RunId != run.Id.ToString("N") || saved.RulesHash != catalog.Fingerprint || saved.Closed != run.Closed || saved.Owners.Any((SpecialDungeonOwner o) => o != Owner(run)) || (!saved.Closed && saved.Owners.Length != 1))
		{
			throw Bad("checkpoint identity");
		}
		Validate(run, now);
		return run;
	}

	private static bool Plain(SpecialDungeonEconomy e, bool experience = false, bool gauge = false, bool gold = false)
	{
		if (e.GoldCost == 0 && (gold || e.GoldReward == 0) && e.Materials.Count == 0 && e.Shared.Count == 0 && e.Deliveries.Count == 0 && e.StackUpdates.Count == 0 && (object)e.Mail == null && (object)e.Fatigue == null && (experience || (object)e.Experience == null))
		{
			if (!gauge)
			{
				return (object)e.WatcherGauge == null;
			}
			return true;
		}
		return false;
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid Watcher storage " + reason);
	}

	public SpecialDungeonCommitResult? PickGround(SpecialDungeonOwner actor, string id, long connection, long attempt, uint key, short slot, Cn115Inventory.GroundPickup? grant, byte[] response, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "watcher" || savedSpecialDungeon.Closed)
		{
			return null;
		}
		WatcherRun run = Decode(savedSpecialDungeon, now);
		if (!run.Owns(new WatcherRun.Character(actor.Account, actor.Character), connection) || run.Attempt != attempt)
		{
			return null;
		}
		WatcherRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((WatcherRun.GroundDrop d) => d.Key == key && d.Room == run.Encounter.Room && d.Layer == run.Encounter.Layer);
		if ((object)groundDrop == null)
		{
			return null;
		}
		string text = $"ground:{actor.Character}:{key}";
		byte[] bytes = Encoding.UTF8.GetBytes(text);
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, text, bytes);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(2));
		uint num2 = ((num == 0) ? BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(6)) : 0u);
		if (num == 0 != ((object)grant == null) || ((object)grant != null && !Cn115GroundPickupValidation.Matches(groundDrop.Core, grant, slot)) || !run.PickGround(connection, attempt, key, slot))
		{
			return null;
		}
		uint num3 = checked((uint)inventory.Gold(actor.Account, actor.Character));
		if ((ulong)((long)num3 + (long)num2) > 4294967295uL)
		{
			return null;
		}
		Validate(run, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "watcher", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), text, bytes, response, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(new SpecialDungeonEconomy(actor, num3, 0u, num2, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), grant?.Plan.NewItems ?? Array.Empty<CashShopDelivery>(), grant?.Plan.Updates ?? Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())));
	}
}
