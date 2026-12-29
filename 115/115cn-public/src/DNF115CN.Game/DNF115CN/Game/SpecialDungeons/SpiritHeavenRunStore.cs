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

public sealed class SpiritHeavenRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfSpiritHeavenCatalog rules, Func<uint, byte, SpiritHeavenScene> scene, int disconnectSeconds)
{
	public sealed record Envelope(string Process, SpiritHeavenRun.Checkpoint State);

	public sealed record Transition(byte[] Response)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; set; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public const string Content = "spirit-heaven";

	private readonly string process = Guid.NewGuid().ToString("N");

	private byte[] Serialize(SpiritHeavenRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture()));
	}

	private void Validate(SpiritHeavenRun run, DateTimeOffset now)
	{
		SpiritHeavenScene plan = run.Battle.Plan;
		if (run.DisconnectSeconds != disconnectSeconds || JsonSerializer.Serialize(scene(plan.Seed, plan.Difficulty)) != JsonSerializer.Serialize(plan))
		{
			throw Bad("plan/policy changed");
		}
		SpiritHeavenRun.Restore(rules, run.Capture(), now, disconnect: false);
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner actor, SpiritHeavenRun run, string key, byte[] identity, byte[] response, DateTimeOffset now)
	{
		Validate(run, now);
		if (actor != run.Owner || run.State != SpiritHeavenRun.RunState.Ready)
		{
			throw Bad("creation owner/state");
		}
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "spirit-heaven", rules.Fingerprint, -1L, Serialize(run)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), key, identity, response, Array.Empty<SpecialDungeonEconomy>());
	}

	public SpiritHeavenRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (!(savedSpecialDungeon?.Content == "spirit-heaven"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public SpiritHeavenRun[] RecoverOpen(DateTimeOffset now)
	{
		List<SpiritHeavenRun> list = new List<SpiritHeavenRun>();
		foreach (var item in store.OpenRuns("spirit-heaven"))
		{
			string text = "recover:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (SpiritHeavenRun _) => new Transition(new byte[1] { 1 })) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<SpiritHeavenRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "spirit-heaven")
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
		SpiritHeavenRun run = Decode(savedSpecialDungeon, now);
		SpiritHeavenRun.Checkpoint before = run.Capture();
		Transition transition2 = transition(run);
		SemiraidEncounter.Death[] array = run.Encounter.Deaths.Except(before.Battle.Battle.Deaths).ToArray();
		bool flag = !before.Battle.CompletedAt.HasValue && run.Battle.Completed;
		if (actor != run.Owner || before.Claimed != run.Claimed || before.Battle.Battle.Deaths.Any((SemiraidEncounter.Death d) => !run.Encounter.Deaths.Contains(d)) || array.Length > 1 || array.Any((SemiraidEncounter.Death d) => d.Room != before.Battle.Battle.Room || d.Layer != -1 || d.Slot != 0) || transition2.Quests.Any((SpecialDungeonQuestProgress q) => q.Owner != actor) || (transition2.Quests.Count > 0 && array.Length == 0 && !flag))
		{
			throw Bad("state/quest progression");
		}
		Validate(run, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "spirit-heaven", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(run), run.Closed), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), key, identity, transition2.Response, Array.Empty<SpecialDungeonEconomy>(), transition2.Quests);
	}

	public SpecialDungeonCommitResult? Claim(SpecialDungeonOwner actor, string id, Cn115ContentRewards rewards, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "spirit-heaven")
		{
			return null;
		}
		byte[] bytes = Encoding.UTF8.GetBytes("claim");
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, "claim", bytes);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		SpiritHeavenRun spiritHeavenRun = Decode(savedSpecialDungeon, now);
		if (spiritHeavenRun.Owner != actor || !spiritHeavenRun.Claim())
		{
			return null;
		}
		PvfSpiritHeavenCatalog.Reward reward = spiritHeavenRun.Battle.Reward;
		Cn115ContentRewards.Draw[] array = (((object)reward == null) ? Array.Empty<Cn115ContentRewards.Draw>() : rewards.ResolveSelections(new _003C_003Ez__ReadOnlySingleElementList<PvfContentRewardRecipe.Selection>(checked(new PvfContentRewardRecipe.Selection((uint)reward.Item, (uint)reward.Count, null))), "spirit-heaven", new Random((int)spiritHeavenRun.Battle.Plan.Seed)));
		if ((object)reward != null && (array.Length != 1 || array[0].Item.Item != reward.Item || array[0].Item.Quantity != reward.Count))
		{
			throw Bad("reward carrier expansion");
		}
		Cn115ContentRewards.Delivery delivery = rewards.AllocateWithMail(inventory.List(actor.Account, actor.Character), array);
		if ((object)delivery == null)
		{
			return null;
		}
		checked
		{
			uint expectedGold = (uint)inventory.Gold(actor.Account, actor.Character);
			long num = now.ToUnixTimeSeconds();
			Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"spirit-mail:{id}:{actor.Character}")).AsSpan(0, 16));
			SpecialDungeonEconomy item = new SpecialDungeonEconomy(actor, expectedGold, 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), delivery.Direct.Inventory.NewItems, delivery.Direct.Inventory.Updates, Array.Empty<SpecialDungeonUsage>())
			{
				Mail = ((delivery.Mail.Length == 0) ? null : new SpecialDungeonMail(request, "灵魂之冢奖励", num, num + 2592000, delivery.Mail))
			};
			if (delivery.Direct.Gold != 0)
			{
				throw Bad("unexpected gold");
			}
			Validate(spiritHeavenRun, now);
			return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "spirit-heaven", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(spiritHeavenRun)), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(actor), "claim", bytes, new byte[1] { 1 }, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item));
		}
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<SpiritHeavenRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if ((object)savedSpecialDungeon == null || savedSpecialDungeon.Content != "spirit-heaven" || savedSpecialDungeon.Closed)
		{
			throw Bad("battle use owner");
		}
		SpiritHeavenRun spiritHeavenRun = Decode(savedSpecialDungeon, now);
		SpiritHeavenRun.Checkpoint checkpoint = spiritHeavenRun.Capture();
		if (spiritHeavenRun.State != SpiritHeavenRun.RunState.Fighting || !update(spiritHeavenRun))
		{
			throw Bad("battle use state");
		}
		if (JsonSerializer.Serialize(spiritHeavenRun.Capture() with
		{
			Dead = checkpoint.Dead,
			LifeGeneration = checkpoint.LifeGeneration,
			Revives = checkpoint.Revives,
			LifeX = checkpoint.LifeX,
			LifeY = checkpoint.LifeY
		}) != JsonSerializer.Serialize(checkpoint))
		{
			throw Bad("battle use transition");
		}
		Validate(spiritHeavenRun, now);
		return new SpecialDungeonCheckpoint(id, "spirit-heaven", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(spiritHeavenRun));
	}

	private SpiritHeavenRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		if (saved.Content != Content)
		{
			throw new InvalidDataException("Another special run owns this character");
		}
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("checkpoint");
		SpiritHeavenRun run = SpiritHeavenRun.Restore(rules, envelope.State, now, envelope.Process != process);
		if (saved.RunId != run.Id.ToString("N") || saved.RulesHash != rules.Fingerprint || saved.Closed != run.Closed || saved.Owners.Any((SpecialDungeonOwner o) => o != run.Owner) || (!saved.Closed && saved.Owners.Length != 1))
		{
			throw Bad("checkpoint identity");
		}
		Validate(run, now);
		return run;
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid Spirit Heaven storage " + reason);
	}
}
