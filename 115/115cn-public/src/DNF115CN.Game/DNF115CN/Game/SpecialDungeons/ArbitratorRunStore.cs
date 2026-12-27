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

public sealed class ArbitratorRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfArbitratorCatalog catalog, Func<int, byte, PvfLegacyRaidScene> scene, int disconnectSeconds)
{
	public sealed record Transition(byte[] Response, IReadOnlyList<SpecialDungeonEconomy> Economy)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; set; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public sealed record Envelope(string Process, ArbitratorRun.Checkpoint State);

	public const string Content = "arbitrator";

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; set; }

	public Cn115ArbitratorQualifications? Qualifications { get; set; }

	private static SpecialDungeonOwner[] Owners(ArbitratorRun run)
	{
		return (from m in run.Members
			select new SpecialDungeonOwner(m.Account, m.Character) into o
			orderby o.Character
			select o).ToArray();
	}

	private byte[] Serialize(ArbitratorRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture()));
	}

	private void Validate(ArbitratorRun run, DateTimeOffset now)
	{
		if (run.DisconnectSeconds != disconnectSeconds)
		{
			throw Bad("recovery policy changed");
		}
		ArbitratorRun.Restore(catalog, scene(run.Maze, run.Difficulty), run.Capture(), now, disconnect: false);
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner actor, ArbitratorRun run, string key, byte[] identity, byte[] response, DateTimeOffset now, IReadOnlyList<SpecialDungeonEconomy>? payment = null)
	{
		Validate(run, now);
		SpecialDungeonOwner[] array = Owners(run);
		if (run.State != ArbitratorRun.RunState.Ready || actor.Character != run.Leader || !array.Contains(actor))
		{
			throw Bad("creation owner/state");
		}
		if (payment != null)
        {
            ValidateAdmission(run, array, payment, now);
            if (!run.Start(actor.Character, now)) throw Bad("creation admission changed");
            Validate(run, now);
        }
        return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "arbitrator", run.RulesHash, -1L, Serialize(run)), array, key, identity, response, payment ?? Array.Empty<SpecialDungeonEconomy>());
	}

	public ArbitratorRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (!(savedSpecialDungeon?.Content == "arbitrator"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public ArbitratorRun[] RecoverOpen(DateTimeOffset now)
	{
		List<ArbitratorRun> list = new List<ArbitratorRun>();
		foreach (var item in store.OpenRuns("arbitrator"))
		{
			string text = "recovery:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (ArbitratorRun _) => new Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<ArbitratorRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "arbitrator")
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
		ArbitratorRun run = Decode(savedSpecialDungeon, now);
		ArbitratorRun.Checkpoint before = run.Capture();
		Transition transition2 = transition(run);
		SpecialDungeonOwner[] owners = Owners(run);
		bool flag = !before.StartedAt.HasValue && run.StartedAt.HasValue;
		bool flag2 = before.State == ArbitratorRun.RunState.Fighting && run.Encounter.Deaths.Count == before.Encounter.Deaths.Length + 1;
		bool flag3 = !before.Settled && run.Settled;
		IReadOnlyList<ArbitratorRun.GroundDrop> ground = run.GroundDrops;
		if (before.Ground.Any((ArbitratorRun.GroundDrop b) =>
		{
			ArbitratorRun.GroundDrop groundDrop = ground.SingleOrDefault((ArbitratorRun.GroundDrop d) => d.Key == b.Key);
			return (object)groundDrop == null || !((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(b).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(groundDrop));
		}) || (!flag2 && (ground.Count != before.Ground.Length || run.Capture().RolledDeaths.Length != before.RolledDeaths.Length)))
		{
			throw Bad("ground changes require kill or dedicated pickup transaction");
		}
		if (transition2.Economy.Select((SpecialDungeonEconomy specialDungeonEconomy) => specialDungeonEconomy.Owner).Distinct().Count() != transition2.Economy.Count || transition2.Economy.Any((SpecialDungeonEconomy specialDungeonEconomy) => !owners.Contains(specialDungeonEconomy.Owner)) || (flag && (before.State != ArbitratorRun.RunState.Ready || run.State != ArbitratorRun.RunState.Fighting || run.Attempt != 1 || run.Encounter.Deaths.Count != 0 || run.Encounter.Room != 0 || run.Members.Any((ArbitratorRun.Member m) => m.LifeGeneration != 0))) || (flag3 && (!flag2 || run.State != ArbitratorRun.RunState.Succeeded)) || (flag2 && run.State == ArbitratorRun.RunState.Succeeded && !flag3) || (transition2.Quests.Count > 0 && !flag2) || transition2.Quests.Any((SpecialDungeonQuestProgress q) => !owners.Contains(q.Owner)))
		{
			throw Bad("durable transition");
		}
		checked
		{
			if (flag)
			{
				ValidateAdmission(run, owners, transition2.Economy, now);
			}
			else if (flag3)
			{
				HashSet<SpecialDungeonOwner> hashSet = (from m in run.Members
					where run.Eligible(m.Character)
					select new SpecialDungeonOwner(m.Account, m.Character)).ToHashSet();
				if (!transition2.Economy.Select((SpecialDungeonEconomy specialDungeonEconomy) => specialDungeonEconomy.Owner).ToHashSet().SetEquals(hashSet))
				{
					throw Bad("clear progress roster");
				}
				foreach (SpecialDungeonEconomy e2 in transition2.Economy)
				{
					ArbitratorRun.Reward reward2 = run.PreparedRewards.Single((ArbitratorRun.Reward p) => p.Character == e2.Owner.Character);
					SavedArbitratorProgress expected = reward2.Before with
					{
						Revision = reward2.Before.Revision + 1
					};
					if (!Plain(e2) || e2.ArbitratorProgress != new ArbitratorProgressChange(expected, reward2.Gauge, reward2.Safety, catalog.MaximumGauge, catalog.SafetyMaximum))
					{
						throw Bad("prepared clear progress");
					}
				}
				ArbitratorRun.GroundDrop[] source = run.GroundDrops.Where((ArbitratorRun.GroundDrop d) => before.Ground.All((ArbitratorRun.GroundDrop b) => b.Key != d.Key)).ToArray();
				SemiraidEncounter.Death death = run.Encounter.Deaths.Single((SemiraidEncounter.Death d) => !before.Encounter.Deaths.Contains(d));
				foreach (ArbitratorRun.Member member in run.Members)
				{
					string[] array = (run.Eligible(member.Character) ? run.PreparedRewards.Single((ArbitratorRun.Reward p) => p.Character == member.Character).Items.Select((Cn115ContentRewards.Draw d) => Cn110GroundInstance.Fingerprint(d.Item)).Order().ToArray() : Array.Empty<string>());
					if (!(from d in source
						where d.Character == member.Character
						select Cn110GroundInstance.Fingerprint(d.Core, d.Instance)).Order().ToArray().SequenceEqual(array))
					{
						throw Bad("prepared clear instances");
					}
				}
				if (source.Any((ArbitratorRun.GroundDrop d) => d.Room != death.Room || d.Layer != death.Layer || d.MonsterSlot != death.Slot) || !run.LootRolled(death.Room, death.Layer, death.Slot))
				{
					throw Bad("prepared clear death");
				}
			}
			else if (transition2.Economy.Count != 0)
			{
				throw Bad("economics outside admission/clear/pickup");
			}
			Validate(run, now);
			return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "arbitrator", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run), run.Closed)
			{
				ReleasedOwners = (from m in run.Members
					where m.Expired || run.Exited.Contains(m.Character)
					select new SpecialDungeonOwner(m.Account, m.Character)).ToArray()
			}, owners, key, identity, transition2.Response, transition2.Economy, transition2.Quests);
		}
	}

	private void ValidateAdmission(ArbitratorRun run, SpecialDungeonOwner[] owners, IReadOnlyList<SpecialDungeonEconomy> payment, DateTimeOffset now)
	{
		checked
		{
			if (payment.Count != owners.Length || !payment.Select(e => e.Owner).ToHashSet().SetEquals(owners))
			{
				throw Bad("incomplete admission roster");
			}
			foreach (SpecialDungeonEconomy e in payment)
			{
				ArbitratorRun.Reward reward = run.PreparedRewards.Single((ArbitratorRun.Reward p) => p.Character == e.Owner.Character);
				ArbitratorProgressChange arbitratorProgressChange = new ArbitratorProgressChange(reward.Before, reward.Before.Gauge, reward.Before.Safety, catalog.MaximumGauge, catalog.SafetyMaximum);
				if (e.GoldCost != 0 || e.GoldReward != 0 || e.Deliveries.Count != 0 || e.StackUpdates.Count != 0 || (object)e.Mail != null || (object)e.Experience != null || (object)e.CharacterBinding != null || (object)e.RubyCurse != null || (object)e.WatcherGauge != null || e.Usage.Count != 0 || e.ArbitratorProgress != arbitratorProgressChange)
				{
					throw Bad("admission economics");
				}
				Dictionary<int, long> costs = (from m in e.Materials.Select((EquipmentMaterialConsumption m) => ((int Item, long Count))(Item: (int)m.Item.Item, Count: m.Count)).Concat(e.Shared.Select((EquipmentSharedConsumption m) => ((int Item, long Count))(Item: (int)m.Item, Count: m.Count)))
					group m by m.Item).ToDictionary((IGrouping<int, (int Item, long Count)> g) => g.Key, (IGrouping<int, (int Item, long Count)> g) => g.Sum(((int Item, long Count) m) => m.Count));
				PvfArbitratorCatalog.Pass pass = ((costs.Count == 1) ? catalog.Passes.SingleOrDefault((PvfArbitratorCatalog.Pass p) => costs.TryGetValue(p.Item, out var value) && value == p.Count) : null);
				bool num = GmDrops?.Access.FreeEntryMaterials ?? false;
				int num2 = Qualifications?.Cost(e.Owner.Account, now) ?? catalog.StoneCost;
				bool num3;
				if (!num)
				{
					if (!costs.Keys.Any(((IEnumerable<int>)catalog.UnavailableItems).Contains))
					{
						if ((object)pass != null)
						{
							goto IL_0675;
						}
						if (!costs.Keys.Any((int i) => !catalog.Stones.Contains(i)))
						{
							num3 = costs.Values.Sum() != num2;
							goto IL_0668;
						}
					}
					goto IL_066a;
				}
				num3 = costs.Count != 0;
				goto IL_0668;
				IL_0668:
				if (num3)
				{
					goto IL_066a;
				}
				goto IL_0675;
				IL_066a:
				throw Bad("ticket/stone quote");
				IL_0675:
				if ((object)pass != null && pass.FatigueFree)
				{
					if ((object)e.Fatigue != null)
					{
						throw Bad("free fatigue ticket");
					}
					continue;
				}
				CharacterFatigueConsumption fatigue = e.Fatigue;
				if ((object)fatigue == null || (object)SqliteFatigueStore.Project(fatigue) == null)
				{
					throw Bad("fatigue quote");
				}
				int available = fatigue.Available;
				if (available < catalog.MinimumFatigue || fatigue.Cost != Math.Min(catalog.Fatigue, available))
				{
					throw Bad("fatigue bounds");
				}
			}
		}
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<ArbitratorRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "arbitrator" || savedSpecialDungeon.Closed)
		{
			throw Bad("missing battle");
		}
		ArbitratorRun arbitratorRun = Decode(savedSpecialDungeon, now);
		ArbitratorRun.Checkpoint checkpoint = arbitratorRun.Capture();
		if (arbitratorRun.State != ArbitratorRun.RunState.Fighting || !update(arbitratorRun) || arbitratorRun.State != ArbitratorRun.RunState.Fighting || arbitratorRun.Attempt != checkpoint.Attempt || arbitratorRun.Encounter.Room != checkpoint.Encounter.Room || arbitratorRun.Encounter.Layer != checkpoint.Encounter.Layers.GetValueOrDefault(checkpoint.Encounter.Room, -1) || arbitratorRun.Encounter.Deaths.Count != checkpoint.Encounter.Deaths.Length)
		{
			throw Bad("battle use transition");
		}
		Validate(arbitratorRun, now);
		return new SpecialDungeonCheckpoint(id, "arbitrator", arbitratorRun.RulesHash, savedSpecialDungeon.Revision, Serialize(arbitratorRun));
	}

	private ArbitratorRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		if (saved.Content != Content)
		{
			throw new InvalidDataException("Another special run owns this character");
		}
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("missing checkpoint");
		HashSet<SpecialDungeonOwner> hashSet = envelope.State.Members.Select((ArbitratorRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character)).ToHashSet();
		if (saved.RunId != envelope.State.Id.ToString("N") || saved.RulesHash != envelope.State.RulesHash || envelope.State.DisconnectSeconds != disconnectSeconds || !(saved.Closed ? saved.Owners.ToHashSet().IsSubsetOf(hashSet) : saved.Owners.ToHashSet().SetEquals(hashSet)))
		{
			throw Bad("checkpoint identity");
		}
		ArbitratorRun arbitratorRun = ArbitratorRun.Restore(catalog, scene(envelope.State.Maze, envelope.State.Difficulty), envelope.State, now, envelope.Process != process);
		if (arbitratorRun.Closed != saved.Closed)
		{
			throw Bad("checkpoint closure");
		}
		return arbitratorRun;
	}

	private static bool Plain(SpecialDungeonEconomy e)
	{
		if (e.GoldCost == 0 && e.GoldReward == 0 && e.Materials.Count == 0 && e.Shared.Count == 0 && e.Deliveries.Count == 0 && e.StackUpdates.Count == 0 && (object)e.Mail == null && (object)e.Fatigue == null && (object)e.Experience == null && e.Usage.Count == 0 && (object)e.CharacterBinding == null && (object)e.RubyCurse == null)
		{
			return (object)e.WatcherGauge == null;
		}
		return false;
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Invalid Arbitrator storage " + detail);
	}

	public SpecialDungeonCommitResult? PickGround(SpecialDungeonOwner actor, string id, long connection, long attempt, uint key, short slot, Cn115Inventory.GroundPickup? grant, byte[] response, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "arbitrator" || savedSpecialDungeon.Closed)
		{
			return null;
		}
		ArbitratorRun run = Decode(savedSpecialDungeon, now);
		if (!run.Owns(actor.Account, actor.Character, connection) || run.Attempt != attempt)
		{
			return null;
		}
		ArbitratorRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((ArbitratorRun.GroundDrop d) => d.Character == actor.Character && d.Key == key && d.Room == run.Encounter.Room && d.Layer == run.Encounter.Layer);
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
		if (num == 0 != ((object)grant == null) || ((object)grant != null && !Cn110GroundInstance.Matches(groundDrop.Core, Cn110GroundInstance.Resolve(groundDrop.Core, groundDrop.Instance, run.PreparedRewards.Single(r => r.Character == actor.Character).Items.Select(d => d.Item)), grant, slot)) || !run.PickGround(actor.Character, connection, attempt, key, slot))
		{
			return null;
		}
		uint num3 = checked((uint)inventory.Gold(actor.Account, actor.Character));
		if ((ulong)((long)num3 + (long)num2) > 4294967295uL)
		{
			return null;
		}
		Validate(run, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "arbitrator", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run)), Owners(run), text, bytes, response, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(new SpecialDungeonEconomy(actor, num3, 0u, num2, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), grant?.Plan.NewItems ?? Array.Empty<CashShopDelivery>(), grant?.Plan.Updates ?? Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())));
	}
}
