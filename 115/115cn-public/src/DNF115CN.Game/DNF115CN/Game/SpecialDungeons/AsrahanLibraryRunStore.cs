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

public sealed class AsrahanLibraryRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfAsrahanLibraryCatalog catalog, Func<int, byte, PvfLegacyRaidScene> scene, int disconnectSeconds)
{
	public sealed record Transition(byte[] Response, IReadOnlyList<SpecialDungeonEconomy> Economy)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; set; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public sealed record Envelope(string Process, AsrahanLibraryRun.Checkpoint State);

	public const string Content = "asrahan-library";

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; set; }

	private static SpecialDungeonOwner[] Owners(AsrahanLibraryRun run)
	{
		return (from m in run.Members
			select new SpecialDungeonOwner(m.Account, m.Character) into o
			orderby o.Character
			select o).ToArray();
	}

	private byte[] Serialize(AsrahanLibraryRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture()));
	}

	private void Validate(AsrahanLibraryRun run, DateTimeOffset now)
	{
		if (run.DisconnectSeconds != disconnectSeconds)
		{
			throw Bad("recovery policy changed");
		}
		AsrahanLibraryRun.Restore(catalog, scene(run.Maze, run.Difficulty), run.Capture(), now, disconnect: false);
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner actor, AsrahanLibraryRun run, string key, byte[] identity, byte[] response, DateTimeOffset now)
	{
		Validate(run, now);
		SpecialDungeonOwner[] array = Owners(run);
		if (run.State != AsrahanLibraryRun.RunState.Ready || actor.Character != run.Leader || !array.Contains(actor))
		{
			throw Bad("creation owner/state");
		}
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "asrahan-library", run.RulesHash, -1L, Serialize(run)), array, key, identity, response, Array.Empty<SpecialDungeonEconomy>());
	}

	public AsrahanLibraryRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (!(savedSpecialDungeon?.Content == "asrahan-library"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public AsrahanLibraryRun[] RecoverOpen(DateTimeOffset now)
	{
		List<AsrahanLibraryRun> list = new List<AsrahanLibraryRun>();
		foreach (var item in store.OpenRuns("asrahan-library"))
		{
			string text = "recovery:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (AsrahanLibraryRun _) => new Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<AsrahanLibraryRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "asrahan-library")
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
		AsrahanLibraryRun run = Decode(savedSpecialDungeon, now);
		AsrahanLibraryRun.Checkpoint before = run.Capture();
		Transition transition2 = transition(run);
		SpecialDungeonOwner[] owners = Owners(run);
		bool flag = !before.StartedAt.HasValue && run.StartedAt.HasValue;
		bool flag2 = before.State == AsrahanLibraryRun.RunState.Fighting && run.Encounter.Deaths.Count == before.Encounter.Deaths.Length + 1;
		bool flag3 = !before.Settled && run.Settled;
		IReadOnlyList<AsrahanLibraryRun.GroundDrop> ground = run.GroundDrops;
		if (before.Ground.Any((AsrahanLibraryRun.GroundDrop b) =>
		{
			AsrahanLibraryRun.GroundDrop groundDrop = ground.SingleOrDefault((AsrahanLibraryRun.GroundDrop d) => d.Key == b.Key);
			return (object)groundDrop == null || !((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(b).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(groundDrop));
		}) || (!flag2 && (ground.Count != before.Ground.Length || run.Capture().RolledDeaths.Length != before.RolledDeaths.Length)))
		{
			throw Bad("ground changes require kill or dedicated pickup transaction");
		}
		if (transition2.Economy.Select((SpecialDungeonEconomy specialDungeonEconomy) => specialDungeonEconomy.Owner).Distinct().Count() != transition2.Economy.Count || transition2.Economy.Any((SpecialDungeonEconomy specialDungeonEconomy) => !owners.Contains(specialDungeonEconomy.Owner)) || (flag && (before.State != AsrahanLibraryRun.RunState.Ready || run.State != AsrahanLibraryRun.RunState.Fighting || run.Attempt != 1 || run.Encounter.Deaths.Count != 0 || run.Encounter.Room != 0 || run.Members.Any((AsrahanLibraryRun.Member m) => m.LifeGeneration != 0))) || (flag3 && (!flag2 || run.State != AsrahanLibraryRun.RunState.Succeeded)) || (flag2 && run.State == AsrahanLibraryRun.RunState.Succeeded && !flag3) || (transition2.Quests.Count > 0 && !flag2) || transition2.Quests.Any((SpecialDungeonQuestProgress q) => !owners.Contains(q.Owner)))
		{
			throw Bad("durable transition");
		}
		checked
		{
			if (flag)
			{
				if (transition2.Economy.Count != owners.Length)
				{
					throw Bad("incomplete admission roster");
				}
				foreach (SpecialDungeonEconomy e in transition2.Economy)
				{
					AsrahanLibraryRun.Reward reward = run.PreparedRewards.Single((AsrahanLibraryRun.Reward p) => p.Character == e.Owner.Character);
					AsrahanLibraryProgressChange asrahanLibraryProgressChange = new AsrahanLibraryProgressChange(reward.Before, reward.Before.Records, reward.Before.Primeval, catalog.MaximumStoredRecords, catalog.MaximumStoredPrimeval);
					if (e.GoldCost != 0 || e.GoldReward != 0 || e.Deliveries.Count != 0 || e.StackUpdates.Count != 0 || (object)e.Mail != null || (object)e.Experience != null || (object)e.CharacterBinding != null || (object)e.RubyCurse != null || (object)e.WatcherGauge != null || (object)e.ArbitratorProgress != null || e.Usage.Count != 0 || e.AsrahanLibraryProgress != asrahanLibraryProgressChange)
					{
						throw Bad("admission economics");
					}
					Dictionary<int, long> costs = (from m in e.Materials.Select((EquipmentMaterialConsumption m) => ((int Item, long Count))(Item: (int)m.Item.Item, Count: m.Count)).Concat(e.Shared.Select((EquipmentSharedConsumption m) => ((int Item, long Count))(Item: (int)m.Item, Count: m.Count)))
						group m by m.Item).ToDictionary((IGrouping<int, (int Item, long Count)> g) => g.Key, (IGrouping<int, (int Item, long Count)> g) => g.Sum(((int Item, long Count) m) => m.Count));
					PvfAsrahanLibraryCatalog.Pass pass = ((costs.Count == 1) ? catalog.Passes.SingleOrDefault((PvfAsrahanLibraryCatalog.Pass p) => costs.TryGetValue(p.Item, out var value) && value == p.Count) : null);
					Cn115GmDropRules? gmDrops = GmDrops;
					bool num;
					if (gmDrops == null || !gmDrops.Access.FreeEntryMaterials)
					{
						if (!costs.Keys.Any(((IEnumerable<int>)catalog.UnavailableItems).Contains))
						{
							if ((object)pass != null)
							{
								goto IL_065b;
							}
							if (!costs.Keys.Any((int i) => !catalog.Stones.Contains(i)))
							{
								num = costs.Values.Sum() != catalog.StoneCost;
								goto IL_064e;
							}
						}
						goto IL_0650;
					}
					num = costs.Count != 0;
					goto IL_064e;
					IL_064e:
					if (num)
					{
						goto IL_0650;
					}
					goto IL_065b;
					IL_0650:
					throw Bad("ticket/stone quote");
					IL_065b:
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
					AsrahanLibraryRun.Reward reward2 = run.PreparedRewards.Single((AsrahanLibraryRun.Reward p) => p.Character == e2.Owner.Character);
					SavedAsrahanLibraryProgress expected = reward2.Before with
					{
						Revision = reward2.Before.Revision + 1
					};
					if (!Plain(e2) || e2.AsrahanLibraryProgress != new AsrahanLibraryProgressChange(expected, reward2.Records, reward2.Primeval, catalog.MaximumStoredRecords, catalog.MaximumStoredPrimeval))
					{
						throw Bad("prepared clear progress");
					}
				}
				AsrahanLibraryRun.GroundDrop[] source = run.GroundDrops.Where((AsrahanLibraryRun.GroundDrop d) => before.Ground.All((AsrahanLibraryRun.GroundDrop b) => b.Key != d.Key)).ToArray();
				SemiraidEncounter.Death death = run.Encounter.Deaths.Single((SemiraidEncounter.Death d) => !before.Encounter.Deaths.Contains(d));
				foreach (AsrahanLibraryRun.Member member in run.Members)
				{
					string[] array = (run.Eligible(member.Character) ? run.PreparedRewards.Single((AsrahanLibraryRun.Reward p) => p.Character == member.Character).Items.Select((Cn115ContentRewards.Draw d) => Cn110GroundInstance.Fingerprint(d.Item)).Order().ToArray() : Array.Empty<string>());
					if (!(from d in source
						where d.Character == member.Character
						select Cn110GroundInstance.Fingerprint(d.Core, d.Instance)).Order().ToArray().SequenceEqual(array))
					{
						throw Bad("prepared clear instances");
					}
				}
				if (source.Any((AsrahanLibraryRun.GroundDrop d) => d.Room != death.Room || d.Layer != death.Layer || d.MonsterSlot != death.Slot) || !run.LootRolled(death.Room, death.Layer, death.Slot))
				{
					throw Bad("prepared clear death");
				}
			}
			else if (transition2.Economy.Count != 0)
			{
				throw Bad("economics outside admission/clear/pickup");
			}
			Validate(run, now);
			return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "asrahan-library", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run), run.Closed)
			{
				ReleasedOwners = (from m in run.Members
					where m.Expired || run.Exited.Contains(m.Character)
					select new SpecialDungeonOwner(m.Account, m.Character)).ToArray()
			}, owners, key, identity, transition2.Response, transition2.Economy, transition2.Quests);
		}
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<AsrahanLibraryRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "asrahan-library" || savedSpecialDungeon.Closed)
		{
			throw Bad("missing battle");
		}
		AsrahanLibraryRun asrahanLibraryRun = Decode(savedSpecialDungeon, now);
		AsrahanLibraryRun.Checkpoint checkpoint = asrahanLibraryRun.Capture();
		if (asrahanLibraryRun.State != AsrahanLibraryRun.RunState.Fighting || !update(asrahanLibraryRun) || asrahanLibraryRun.State != AsrahanLibraryRun.RunState.Fighting || asrahanLibraryRun.Attempt != checkpoint.Attempt || asrahanLibraryRun.Encounter.Room != checkpoint.Encounter.Room || asrahanLibraryRun.Encounter.Layer != checkpoint.Encounter.Layers.GetValueOrDefault(checkpoint.Encounter.Room, -1) || asrahanLibraryRun.Encounter.Deaths.Count != checkpoint.Encounter.Deaths.Length)
		{
			throw Bad("battle use transition");
		}
		Validate(asrahanLibraryRun, now);
		return new SpecialDungeonCheckpoint(id, "asrahan-library", asrahanLibraryRun.RulesHash, savedSpecialDungeon.Revision, Serialize(asrahanLibraryRun));
	}

	private AsrahanLibraryRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		if (saved.Content != Content)
		{
			throw new InvalidDataException("Another special run owns this character");
		}
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("missing checkpoint");
		HashSet<SpecialDungeonOwner> hashSet = envelope.State.Members.Select((AsrahanLibraryRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character)).ToHashSet();
		if (saved.RunId != envelope.State.Id.ToString("N") || saved.RulesHash != envelope.State.RulesHash || envelope.State.DisconnectSeconds != disconnectSeconds || !(saved.Closed ? saved.Owners.ToHashSet().IsSubsetOf(hashSet) : saved.Owners.ToHashSet().SetEquals(hashSet)))
		{
			throw Bad("checkpoint identity");
		}
		AsrahanLibraryRun asrahanLibraryRun = AsrahanLibraryRun.Restore(catalog, scene(envelope.State.Maze, envelope.State.Difficulty), envelope.State, now, envelope.Process != process);
		if (asrahanLibraryRun.Closed != saved.Closed)
		{
			throw Bad("checkpoint closure");
		}
		return asrahanLibraryRun;
	}

	private static bool Plain(SpecialDungeonEconomy e)
	{
		if (e.GoldCost == 0 && e.GoldReward == 0 && e.Materials.Count == 0 && e.Shared.Count == 0 && e.Deliveries.Count == 0 && e.StackUpdates.Count == 0 && (object)e.Mail == null && (object)e.Fatigue == null && (object)e.Experience == null && e.Usage.Count == 0 && (object)e.CharacterBinding == null && (object)e.RubyCurse == null && (object)e.WatcherGauge == null)
		{
			return (object)e.ArbitratorProgress == null;
		}
		return false;
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Invalid AsrahanLibrary storage " + detail);
	}

	public SpecialDungeonCommitResult? PickGround(SpecialDungeonOwner actor, string id, long connection, long attempt, uint key, short slot, Cn115Inventory.GroundPickup? grant, byte[] response, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "asrahan-library" || savedSpecialDungeon.Closed)
		{
			return null;
		}
		AsrahanLibraryRun run = Decode(savedSpecialDungeon, now);
		if (!run.Owns(actor.Account, actor.Character, connection) || run.Attempt != attempt)
		{
			return null;
		}
		AsrahanLibraryRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((AsrahanLibraryRun.GroundDrop d) => d.Character == actor.Character && d.Key == key && d.Room == run.Encounter.Room && d.Layer == run.Encounter.Layer);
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
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "asrahan-library", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run)), Owners(run), text, bytes, response, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(new SpecialDungeonEconomy(actor, num3, 0u, num2, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), grant?.Plan.NewItems ?? Array.Empty<CashShopDelivery>(), grant?.Plan.Updates ?? Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())));
	}
}
