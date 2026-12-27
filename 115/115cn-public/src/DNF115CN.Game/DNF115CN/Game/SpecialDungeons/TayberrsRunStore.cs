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

public sealed class TayberrsRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfTayberrsCatalog catalog, Func<int, PvfLegacyRaidScene> scene, int disconnectSeconds)
{
	public sealed record Period(string Day, string Week);

	public sealed record Transition(byte[] Response, IReadOnlyList<SpecialDungeonEconomy> Economy)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; set; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public sealed record Envelope(string Process, TayberrsRun.Checkpoint State, string? BindingRules);

	public const string Content = "tayberrs";

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; set; }

	public DungeonAccessSettings Access => GmDrops?.Access ?? new DungeonAccessSettings();

	public Cn115SingleDungeonBindings? Bindings { get; set; }

	public int Usage(SpecialDungeonOwner owner, string period, string counter)
	{
		return store.Usage(owner.Account, owner.Character, "tayberrs", period, counter, catalog.CanonicalDungeon);
	}

	private static SpecialDungeonOwner[] Owners(TayberrsRun run)
	{
		return (from m in run.Members
			select new SpecialDungeonOwner(m.Account, m.Character) into o
			orderby o.Character
			select o).ToArray();
	}

	private byte[] Serialize(TayberrsRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture(), Bindings?.Fingerprint));
	}

	private void Validate(TayberrsRun run, DateTimeOffset now)
	{
		if (run.DisconnectSeconds != disconnectSeconds)
		{
			throw Bad("recovery policy changed");
		}
		TayberrsRun.Restore(catalog, scene(run.Mode.Dungeon), run.Capture(), now, disconnect: false);
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner actor, TayberrsRun run, string key, byte[] identity, byte[] response, DateTimeOffset now)
	{
		Validate(run, now);
		SpecialDungeonOwner[] array = Owners(run);
		if (run.State != TayberrsRun.RunState.Ready || actor.Character != run.Leader || !array.Contains(actor))
		{
			throw Bad("creation owner/state");
		}
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "tayberrs", run.RulesHash, -1L, Serialize(run)), array, key, identity, response, Array.Empty<SpecialDungeonEconomy>());
	}

	public TayberrsRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (!(savedSpecialDungeon?.Content == "tayberrs"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public TayberrsRun[] RecoverOpen(DateTimeOffset now)
	{
		List<TayberrsRun> list = new List<TayberrsRun>();
		foreach (var item in store.OpenRuns("tayberrs"))
		{
			string text = "recovery:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (TayberrsRun _) => new Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonUsage[] Allowances(SpecialDungeonOwner owner, Period period)
	{
		if (string.IsNullOrWhiteSpace(period.Day) || string.IsNullOrWhiteSpace(period.Week))
		{
			throw Bad("quota period");
		}
		return new (string, string, int)[2]
		{
			("daily", period.Day, Access.DailyLimit(catalog.Daily)),
			("weekly", period.Week, Access.WeeklyLimit(catalog.Weekly))
		}.Select(((string, string, int) p) =>
		{
			int num = store.Usage(owner.Account, owner.Character, "tayberrs", p.Item2, p.Item1, catalog.CanonicalDungeon);
			if (num >= p.Item3)
			{
				throw Bad("exhausted " + p.Item1);
			}
			return new SpecialDungeonUsage(p.Item2, p.Item1, catalog.CanonicalDungeon, 1, p.Item3, num);
		}).ToArray();
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<TayberrsRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "tayberrs")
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
		TayberrsRun run = Decode(savedSpecialDungeon, now);
		TayberrsRun.Checkpoint checkpoint = run.Capture();
		Transition transition2 = transition(run);
		SpecialDungeonOwner[] owners = Owners(run);
		bool flag = !checkpoint.StartedAt.HasValue && run.StartedAt.HasValue;
		bool flag2 = checkpoint.State == TayberrsRun.RunState.Fighting && run.Encounter.Deaths.Count > checkpoint.Encounter.Deaths.Length;
		long[] array = run.FreeClaims.Except(checkpoint.FreeClaims).ToArray();
		long[] array2 = run.PaidClaims.Except(checkpoint.PaidClaims).ToArray();
		if (transition2.Economy.Select((SpecialDungeonEconomy e) => e.Owner).Distinct().Count() != transition2.Economy.Count || transition2.Economy.Any((SpecialDungeonEconomy e) => !owners.Contains(e.Owner)) || (flag && (checkpoint.State != TayberrsRun.RunState.Ready || run.State != TayberrsRun.RunState.Fighting || run.Attempt != 1 || run.Encounter.Deaths.Count != 0 || run.Encounter.Room != 0 || run.Members.Any((TayberrsRun.Member m) => m.LifeGeneration != 0))) || array.Length + array2.Length > 1 || (array.Length + array2.Length > 0 && (!checkpoint.CardsFrozen | flag | flag2)) || (transition2.Quests.Count > 0 && !flag2))
		{
			throw Bad("durable transition");
		}
		if (flag)
		{
			if (transition2.Economy.Count != owners.Length)
			{
				throw Bad("incomplete admission roster");
			}
			SpecialDungeonCharacterBinding specialDungeonCharacterBinding = Bindings?.Quote(run.Mode.Dungeon, now);
			if (catalog.Guide.Dungeons.Contains(run.Mode.Dungeon) && (object)specialDungeonCharacterBinding == null)
			{
				throw Bad("missing guide roster");
			}
			foreach (SpecialDungeonEconomy item in transition2.Economy)
			{
				(uint, long)[] array3 = (from m in item.Materials
					group m by m.Item.Item into g
					select (Item: g.Key, Count: g.Sum((EquipmentMaterialConsumption m) => m.Count)) into m
					orderby m.Item
					select m).ToArray();
				(uint, long)[] array4 = (Access.FreeEntryMaterials ? Array.Empty<(uint, long)>() : (from m in run.Mode.EntryMaterials
					group m by (uint)m.Item into g
					select (Item: g.Key, Count: ((IEnumerable<PvfTayberrsCatalog.EntryMaterial>)g).Sum((Func<PvfTayberrsCatalog.EntryMaterial, long>)((PvfTayberrsCatalog.EntryMaterial m) => m.Count))) into m
					orderby m.Item
					select m).ToArray());
				if (item.GoldCost == 0 && !HasGrant(item) && array3.SequenceEqual(array4) && item.Shared.Count == 0 && (object)item.Experience == null)
				{
					CharacterFatigueConsumption fatigue = item.Fatigue;
					if ((object)fatigue != null && fatigue.Cost == run.Mode.Fatigue && (object)SqliteFatigueStore.Project(fatigue) != null && !(item.CharacterBinding != specialDungeonCharacterBinding) && item.Usage.Count == 2 && item.Usage.Select((SpecialDungeonUsage u) => u.Counter).ToHashSet().SetEquals(new _003C_003Ez__ReadOnlyArray<string>(new string[2] { "daily", "weekly" })))
					{
						foreach (SpecialDungeonUsage item2 in item.Usage)
						{
							if (!string.IsNullOrWhiteSpace(item2.Period) && item2.Stage == catalog.CanonicalDungeon && item2.Maximum == ((item2.Counter == "daily") ? Access.DailyLimit(catalog.Daily) : Access.WeeklyLimit(catalog.Weekly)) && item2.Amount == 1 && !item2.CheckOnly && !item2.AccountScope)
							{
								int? expectedCount = item2.ExpectedCount;
								if (expectedCount.HasValue)
								{
									int valueOrDefault = expectedCount.GetValueOrDefault();
									if (valueOrDefault >= 0 && valueOrDefault < item2.Maximum)
									{
										continue;
									}
								}
							}
							throw Bad("admission quota");
						}
						continue;
					}
				}
				throw Bad("admission economics");
			}
		}
		else if (array.Length + array2.Length != 0)
		{
			long claimant = array.Concat(array2).Single();
			bool flag3 = array2.Length != 0;
			TayberrsRun.Cards cards = checkpoint.Cards.Single((TayberrsRun.Cards c) => c.Character == claimant);
			if (claimant != actor.Character || transition2.Economy.Count != 1 || transition2.Economy[0].Owner != actor)
			{
				throw Bad("claim owner");
			}
			SpecialDungeonEconomy specialDungeonEconomy = transition2.Economy[0];
			if (specialDungeonEconomy.GoldCost != (flag3 ? cards.Price : 0) || specialDungeonEconomy.Materials.Count != 0 || specialDungeonEconomy.Shared.Count != 0 || specialDungeonEconomy.Usage.Count != 0 || (object)specialDungeonEconomy.Fatigue != null || (object)specialDungeonEconomy.CharacterBinding != null || (object)specialDungeonEconomy.Experience != null || (!cards.Eligible && HasGrant(specialDungeonEconomy)))
			{
				throw Bad("claim economics");
			}
		}
		else
		{
			foreach (SpecialDungeonEconomy item3 in transition2.Economy)
			{
				if (!flag2 || item3.GoldCost != 0 || HasGrant(item3) || item3.Materials.Count != 0 || item3.Shared.Count != 0 || item3.Usage.Count != 0 || (object)item3.Fatigue != null || (object)item3.CharacterBinding != null || (object)item3.Experience == null)
				{
					throw Bad("economy outside earned kill");
				}
			}
		}
		Validate(run, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "tayberrs", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run), run.Closed)
		{
			ReleasedOwners = (from m in run.Members
				where m.Expired || run.Exited.Contains(m.Character)
				select new SpecialDungeonOwner(m.Account, m.Character)).ToArray()
		}, owners, key, identity, transition2.Response, transition2.Economy, transition2.Quests);
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<TayberrsRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "tayberrs" || savedSpecialDungeon.Closed)
		{
			throw Bad("missing battle");
		}
		TayberrsRun tayberrsRun = Decode(savedSpecialDungeon, now);
		TayberrsRun.Checkpoint checkpoint = tayberrsRun.Capture();
		if (tayberrsRun.State != TayberrsRun.RunState.Fighting || !update(tayberrsRun) || tayberrsRun.State != TayberrsRun.RunState.Fighting || tayberrsRun.Attempt != checkpoint.Attempt || tayberrsRun.Encounter.Room != checkpoint.Encounter.Room || tayberrsRun.Encounter.Layer != checkpoint.Encounter.Layers.GetValueOrDefault(checkpoint.Encounter.Room, -1) || tayberrsRun.Encounter.Deaths.Count != checkpoint.Encounter.Deaths.Length)
		{
			throw Bad("battle use transition");
		}
		Validate(tayberrsRun, now);
		return new SpecialDungeonCheckpoint(id, "tayberrs", tayberrsRun.RulesHash, savedSpecialDungeon.Revision, Serialize(tayberrsRun));
	}

	private TayberrsRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		if (saved.Content != Content)
		{
			throw new InvalidDataException("Another special run owns this character");
		}
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("missing checkpoint");
		HashSet<SpecialDungeonOwner> hashSet = envelope.State.Members.Select((TayberrsRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character)).ToHashSet();
		if (saved.RunId != envelope.State.Id.ToString("N") || saved.RulesHash != envelope.State.RulesHash || envelope.State.DisconnectSeconds != disconnectSeconds || envelope.BindingRules != Bindings?.Fingerprint || !(saved.Closed ? saved.Owners.ToHashSet().IsSubsetOf(hashSet) : saved.Owners.ToHashSet().SetEquals(hashSet)))
		{
			throw Bad("checkpoint identity");
		}
		TayberrsRun tayberrsRun = TayberrsRun.Restore(catalog, scene(envelope.State.Dungeon), envelope.State, now, envelope.Process != process);
		if (tayberrsRun.Closed != saved.Closed)
		{
			throw Bad("checkpoint closure");
		}
		return tayberrsRun;
	}

	private static bool HasGrant(SpecialDungeonEconomy e)
	{
		if (e.GoldReward == 0 && e.Deliveries.Count == 0 && e.StackUpdates.Count == 0)
		{
			return (object)e.Mail != null;
		}
		return true;
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Invalid Tayberrs storage " + detail);
	}

	public SpecialDungeonCommitResult? PickGround(SpecialDungeonOwner actor, string id, long connection, long attempt, uint key, short slot, Cn115Inventory.GroundPickup? grant, byte[] response, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "tayberrs" || savedSpecialDungeon.Closed)
		{
			return null;
		}
		TayberrsRun run = Decode(savedSpecialDungeon, now);
		if (!run.Owns(actor.Account, actor.Character, connection) || run.Attempt != attempt)
		{
			return null;
		}
		TayberrsRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((TayberrsRun.GroundDrop d) => d.Character == actor.Character && d.Key == key && d.Room == run.Encounter.Room && d.Layer == run.Encounter.Layer);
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
		if (num == 0 != ((object)grant == null) || ((object)grant != null && !Cn115GroundPickupValidation.Matches(groundDrop.Core, grant, slot)) || !run.PickGround(actor.Character, connection, attempt, key, slot))
		{
			return null;
		}
		uint num3 = checked((uint)inventory.Gold(actor.Account, actor.Character));
		if ((ulong)((long)num3 + (long)num2) > 4294967295uL)
		{
			return null;
		}
		Validate(run, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "tayberrs", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run)), Owners(run), text, bytes, response, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(new SpecialDungeonEconomy(actor, num3, 0u, num2, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), grant?.Plan.NewItems ?? Array.Empty<CashShopDelivery>(), grant?.Plan.Updates ?? Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())));
	}
}
