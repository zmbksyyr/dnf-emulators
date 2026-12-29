using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class RubyCurseRunStore(SqliteSpecialDungeonStore runs, SqliteRubyCurseStore accounts, SqliteInventoryStore inventory, PvfRubyCurseCatalog catalog, int reservedAccountValue)
{
	public sealed record Envelope(string Process, RubyCurseRun.Checkpoint State);

	public sealed record AccountView(long Revision, RubyCurseAccount State);

	public sealed record BattleChange(byte[] Response, SpecialDungeonEconomy? Economy = null)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; init; } = Array.Empty<SpecialDungeonQuestProgress>();
        public int WeeklyCompletedFloor { get; init; }
	}

	public const string Content = "ruby-curse";

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; init; }

	private byte[] Serialize(RubyCurseRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture()));
	}

	public AccountView? Account(SpecialDungeonOwner owner, string period)
	{
		SavedRubyCurseAccount savedRubyCurseAccount = accounts.Read(owner, period);
		if ((object)savedRubyCurseAccount == null)
		{
			return null;
		}
		RubyCurseAccount rubyCurseAccount = ((savedRubyCurseAccount.Revision == -1) ? new RubyCurseAccount(catalog, owner.Account, period, reservedAccountValue) : RubyCurseAccount.Restore(catalog, JsonSerializer.Deserialize<RubyCurseAccount.Checkpoint>(savedRubyCurseAccount.Payload) ?? throw Bad("missing account")));
		if (rubyCurseAccount.Account != owner.Account || rubyCurseAccount.Period != period)
		{
			throw Bad("account identity");
		}
		return new AccountView(savedRubyCurseAccount.Revision, rubyCurseAccount);
	}

	public RubyCurseRun? Find(SpecialDungeonOwner owner, string? id = null)
	{
		SavedSpecialDungeon savedSpecialDungeon = runs.Find(owner.Account, owner.Character, id);
		if (!(savedSpecialDungeon?.Content == "ruby-curse"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon);
	}

	public SpecialDungeonCommitResult? Create(RubyCurseRun run, string key, byte[] identity)
	{
		RubyCurseRun.Restore(catalog, run.Capture());
		if (run.State != RubyCurseRun.RunState.Town || run.Attempt != 0L)
		{
			throw Bad("creation state");
		}
		return inventory.CommitSpecialDungeon(run.Owner, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "ruby-curse", catalog.Fingerprint, -1L, Serialize(run)), new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(run.Owner), key, identity, new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
	}

	public SpecialDungeonCommitResult? Enter(SpecialDungeonOwner owner, string id, string key, byte[] identity, long connection, QuestAdventureProfile profile, uint seed, SpecialDungeonEconomy payment, Func<RubyCurseRun, RubyCurseAccount, byte[]> response)
	{
		return Update(owner, id, key, identity, null, checked(delegate(RubyCurseRun run, RubyCurseAccount account)
		{
			if (catalog.HiddenDungeons.ContainsKey((int)profile.Id))
			{
				RubyCurseAccount.Route route = account.Character(owner.Character).Route;
				if ((object)route != null && !route.HiddenEntered && !account.EnterHidden(owner.Character, (int)profile.Id))
				{
					return (BattleChange?)null;
				}
			}
			if (!run.Enter(connection, account, profile, seed))
			{
				return (BattleChange?)null;
			}
			run.FreezeGm(GmDrops?.Snapshot.Profile(profile.Id, profile.Difficulty));
			if (!(payment.Owner != owner))
			{
				CharacterFatigueConsumption fatigue = payment.Fatigue;
				if ((object)fatigue != null && fatigue.Cost == run.EntryFatigue && (object)SqliteFatigueStore.Project(fatigue) != null && Plain(payment, fatigue: true))
				{
					return new BattleChange(response(run, account), payment);
				}
			}
			throw Bad("admission economics");
		}));
	}

	public SpecialDungeonCommitResult? Battle(SpecialDungeonOwner owner, string id, string key, byte[] identity, Func<RubyCurseRun, BattleChange?> transition)
	{
		return Update(owner, id, key, identity, null, delegate(RubyCurseRun run, RubyCurseAccount _)
		{
			RubyCurseRun.Checkpoint checkpoint = run.Capture();
			BattleChange battleChange = transition(run);
			if ((object)battleChange == null)
			{
				return (BattleChange?)null;
			}
			int num = run.Encounter?.Deaths.Count ?? 0;
			int num2;
			if (checkpoint.State == RubyCurseRun.RunState.Fighting)
			{
				SemiraidEncounter.Checkpoint? encounter = checkpoint.Encounter;
				num2 = ((num == (((object)encounter != null) ? encounter.Deaths.Length : 0) + 1) ? 1 : 0);
			}
			else
			{
				num2 = 0;
			}
			bool flag = (byte)num2 != 0;
			if (!(checkpoint.SceneHash != run.SceneHash) && checkpoint.Floor == run.Floor && checkpoint.Hidden == run.Hidden && checkpoint.Seed == run.Seed && checkpoint.RewardCommitted == run.RewardCommitted && (battleChange.Quests.Count <= 0 || flag) && !battleChange.Quests.Any((SpecialDungeonQuestProgress q) => q.Owner != owner))
			{
				SpecialDungeonEconomy economy = battleChange.Economy;
				if ((object)economy == null || (!(economy.Owner != owner) && flag && (object)economy.Experience != null && Plain(economy, fatigue: false, experience: true)))
				{
					return battleChange with { WeeklyCompletedFloor = checkpoint.State==RubyCurseRun.RunState.Fighting &&
                        run.State==RubyCurseRun.RunState.Cleared && !run.Hidden && run.Encounter?.Defeated==true ? run.Floor : 0 };
				}
			}
			throw Bad("battle economics");
		});
	}

	public SpecialDungeonCommitResult? Reward(SpecialDungeonOwner owner, string id, string key, byte[] identity, int nextFloor, int hiddenDungeon, Func<RubyCurseRun, RubyCurseAccount, byte[]> response, Func<RubyCurseRun, SpecialDungeonEconomy?>? customGrant = null)
	{
		return Update(owner, id, key, identity, null, delegate(RubyCurseRun run, RubyCurseAccount account)
		{
			if (run.State != RubyCurseRun.RunState.Cleared || run.RewardCommitted)
			{
				return (BattleChange?)null;
			}
			bool flag = (object)run.GmMaterials != null;
			SpecialDungeonEconomy specialDungeonEconomy = null;
			if (flag)
			{
				if (customGrant == null)
				{
					throw Bad("custom reward delivery not attached");
				}
				specialDungeonEconomy = customGrant(run);
				if ((object)specialDungeonEconomy == null)
				{
					return (BattleChange?)null;
				}
				Dictionary<uint, long> source = ((IEnumerable<PvfContentRewardRecipe.Selection>)run.CustomMaterials()).ToDictionary((Func<PvfContentRewardRecipe.Selection, uint>)((PvfContentRewardRecipe.Selection r) => r.Item), (Func<PvfContentRewardRecipe.Selection, long>)((PvfContentRewardRecipe.Selection r) => r.Count));
				if (specialDungeonEconomy.Owner != owner || !Plain(specialDungeonEconomy, fatigue: false, experience: false, grants: true) || !(from r in GrantCounts(specialDungeonEconomy)
					orderby r.Key
					select r).SequenceEqual(source.OrderBy((KeyValuePair<uint, long> r) => r.Key)))
				{
					throw Bad("custom reward delivery changed");
				}
			}
			Random random = new Random((int)run.Seed ^ (run.Hidden ? 1212761157 : 1112496213));
			return (!(run.Hidden ? account.ClearHidden(owner.Character, run.Encounter.Dungeon, () => random.Next(100), flag) : account.ClearFloor(owner.Character, run.Floor, nextFloor, hiddenDungeon, run.Seed, () => random.Next(100), flag)) || !run.MarkReward(account)) ? null : new BattleChange(response(run, account), specialDungeonEconomy);
		});
	}

	public SpecialDungeonCommitResult? Collect(SpecialDungeonOwner owner, string id, string key, byte[] identity, long connection, RubyCurseAccount.Chest chest, Func<RubyCurseRun, RubyCurseAccount, byte[]> response)
	{
		return Update(owner, id, key, identity, null, delegate(RubyCurseRun run, RubyCurseAccount account)
		{
			bool flag = !run.Owns(owner, connection);
			if (!flag)
			{
				RubyCurseRun.RunState state = run.State;
				bool flag2 = ((state == RubyCurseRun.RunState.Town || state == RubyCurseRun.RunState.Cleared) ? true : false);
				flag = !flag2;
			}
			return (flag || (run.State == RubyCurseRun.RunState.Cleared && !run.RewardCommitted) || !account.Collect(owner.Character, chest)) ? null : new BattleChange(response(run, account));
		});
	}

	public SpecialDungeonCommitResult? Claim(SpecialDungeonOwner owner, string id, string key, byte[] identity, long connection, long viewedRevision, IReadOnlyList<int> indices, Func<int[], SpecialDungeonEconomy?> grant, Func<RubyCurseRun, RubyCurseAccount, byte[]> response)
	{
		return Update(owner, id, key, identity, viewedRevision, delegate(RubyCurseRun run, RubyCurseAccount account)
		{
			if (run.Owns(owner, connection) && run.State == RubyCurseRun.RunState.Town)
			{
				int[] array = account.Claim(indices);
				if (array != null)
				{
					SpecialDungeonEconomy specialDungeonEconomy = grant(array);
					if ((object)specialDungeonEconomy == null)
					{
						return (BattleChange?)null;
					}
					if (specialDungeonEconomy.Owner != owner || !Plain(specialDungeonEconomy, fatigue: false, experience: false, grants: true) || !(from p in GrantCounts(specialDungeonEconomy)
						orderby p.Key
						select p).SequenceEqual(from p in (from i in array
							group i by (uint)i).ToDictionary((Func<IGrouping<uint, int>, uint>)((IGrouping<uint, int> g) => g.Key), (Func<IGrouping<uint, int>, long>)((IGrouping<uint, int> g) => g.Count()))
						orderby p.Key
						select p))
					{
						throw Bad("claim delivery");
					}
					return new BattleChange(response(run, account), specialDungeonEconomy);
				}
			}
			return (BattleChange?)null;
		});
	}

	public SpecialDungeonCommitResult? Compound(SpecialDungeonOwner owner, string id, string key, byte[] identity, long connection, long viewedRevision, IReadOnlyList<int> indices, Func<RubyCurseRun, RubyCurseAccount, byte[]> response)
	{
		return Update(owner, id, key, identity, viewedRevision, delegate(RubyCurseRun run, RubyCurseAccount account)
		{
			bool flag = run.State == RubyCurseRun.RunState.Cleared && run.Hidden && run.RewardCommitted;
			if (!run.Owns(owner, connection) || (run.State != RubyCurseRun.RunState.Town && !flag))
			{
				return (BattleChange?)null;
			}
			Random random = new Random(BinaryPrimitives.ReadInt32LittleEndian(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { owner.Account, run.Period, viewedRevision, indices }))));
			return (account.Compound(owner.Character, indices, random.Next(100), flag) == 0) ? null : new BattleChange(response(run, account));
		});
	}

	public SpecialDungeonCommitResult? PickGround(SpecialDungeonOwner owner, string id, long connection, long attempt, uint key, short slot, Cn115Inventory.GroundPickup? grant, byte[] response)
	{
		RubyCurseRun rubyCurseRun = Find(owner, id);
		if (rubyCurseRun == null || !rubyCurseRun.Owns(owner, connection) || rubyCurseRun.Attempt != attempt)
		{
			return null;
		}
		string text = "ground:" + key;
		return Update(owner, id, text, Encoding.UTF8.GetBytes(text), null, delegate(RubyCurseRun run, RubyCurseAccount _)
		{
			RubyCurseRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((RubyCurseRun.GroundDrop d) => d.Key == key && d.Room == run.Encounter.Room && d.Layer == run.Encounter.Layer);
			if ((object)groundDrop == null)
			{
				return (BattleChange?)null;
			}
			uint num = BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(2));
			uint num2 = ((num == 0) ? BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(6)) : 0u);
			if (num == 0 != ((object)grant == null) || ((object)grant != null && !Cn115GroundPickupValidation.Matches(groundDrop.Core, grant, slot)) || !run.PickGround(connection, attempt, key, slot))
			{
				return (BattleChange?)null;
			}
			uint num3 = checked((uint)inventory.Gold(owner.Account, owner.Character));
			return ((ulong)((long)num3 + (long)num2) > 4294967295uL) ? null : new BattleChange(response, new SpecialDungeonEconomy(owner, num3, 0u, num2, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), grant?.Plan.NewItems ?? Array.Empty<CashShopDelivery>(), grant?.Plan.Updates ?? Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>()));
		});
	}

	private SpecialDungeonCommitResult? Update(SpecialDungeonOwner owner, string id, string key, byte[] identity, long? viewedRevision, Func<RubyCurseRun, RubyCurseAccount, BattleChange?> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = runs.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != "ruby-curse")
		{
			return null;
		}
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.FindReceipt(owner.Account, owner.Character, id, key, identity);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		RubyCurseRun rubyCurseRun = Decode(savedSpecialDungeon);
		AccountView accountView = Account(owner, rubyCurseRun.Period) ?? throw Bad("missing owner");
		if (viewedRevision.HasValue && viewedRevision.Value != accountView.Revision)
		{
			return null;
		}
		byte[] array = JsonSerializer.SerializeToUtf8Bytes(accountView.State.Capture());
		BattleChange battleChange = transition(rubyCurseRun, accountView.State);
		if ((object)battleChange == null)
		{
			return null;
		}
		RubyCurseRun.Restore(catalog, rubyCurseRun.Capture());
		RubyCurseAccount.Restore(catalog, accountView.State.Capture());
		byte[] array2 = JsonSerializer.SerializeToUtf8Bytes(accountView.State.Capture());
		SpecialDungeonEconomy specialDungeonEconomy = battleChange.Economy;
		if ((object)specialDungeonEconomy?.RubyCurse != null)
		{
			throw Bad("external account write");
		}
		if (!((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array2))
		{
			if ((object)specialDungeonEconomy == null)
			{
				specialDungeonEconomy = new SpecialDungeonEconomy(owner, checked((uint)inventory.Gold(owner.Account, owner.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>());
			}
			specialDungeonEconomy = specialDungeonEconomy with
			{
				RubyCurse = new RubyCurseAccountChange(rubyCurseRun.Period, accountView.Revision, array2)
			};
		}
		SqliteInventoryStore sqliteInventoryStore = inventory;
		SpecialDungeonCheckpoint state = new SpecialDungeonCheckpoint(id, "ruby-curse", catalog.Fingerprint, savedSpecialDungeon.Revision, Serialize(rubyCurseRun), rubyCurseRun.Closed);
        if(battleChange.WeeklyCompletedFloor>0)
            state=state with {Weekly96Floor=new(owner,$"weekly96-ruby:{id}:{battleChange.WeeklyCompletedFloor}",battleChange.WeeklyCompletedFloor)};
		global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner> roster = new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonOwner>(owner);
		byte[] response = battleChange.Response;
		IReadOnlyList<SpecialDungeonEconomy> economy;
		if ((object)specialDungeonEconomy != null)
		{
			IReadOnlyList<SpecialDungeonEconomy> readOnlyList = new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(specialDungeonEconomy);
			economy = readOnlyList;
		}
		else
		{
			IReadOnlyList<SpecialDungeonEconomy> readOnlyList = Array.Empty<SpecialDungeonEconomy>();
			economy = readOnlyList;
		}
		return sqliteInventoryStore.CommitSpecialDungeon(owner, state, roster, key, identity, response, economy, battleChange.Quests);
	}

	private RubyCurseRun Decode(SavedSpecialDungeon saved)
	{
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("missing checkpoint");
		if (saved.RunId != envelope.State.Id.ToString("N") || saved.RulesHash != envelope.State.RulesHash || !saved.Owners.SequenceEqual(new ReadOnlySpan<SpecialDungeonOwner>(envelope.State.Owner)))
		{
			throw Bad("checkpoint identity");
		}
		RubyCurseRun rubyCurseRun = RubyCurseRun.Restore(catalog, envelope.State, envelope.Process != process);
		if (rubyCurseRun.Closed != saved.Closed)
		{
			throw Bad("closure");
		}
		return rubyCurseRun;
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner owner, string id, Func<RubyCurseRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = runs.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != "ruby-curse" || savedSpecialDungeon.Closed)
		{
			throw Bad("missing battle");
		}
		RubyCurseRun rubyCurseRun = Decode(savedSpecialDungeon);
		RubyCurseRun.Checkpoint checkpoint = rubyCurseRun.Capture();
		if (rubyCurseRun.State != RubyCurseRun.RunState.Fighting || !update(rubyCurseRun) || rubyCurseRun.State != RubyCurseRun.RunState.Fighting || rubyCurseRun.Attempt != checkpoint.Attempt || rubyCurseRun.SceneHash != checkpoint.SceneHash || rubyCurseRun.Encounter.Room != checkpoint.Encounter.Room || rubyCurseRun.Encounter.Layer != checkpoint.Encounter.Layers.GetValueOrDefault(checkpoint.Encounter.Room, -1) || rubyCurseRun.ActorAttempt != checkpoint.ActorAttempt || rubyCurseRun.Encounter.Deaths.Count != checkpoint.Encounter.Deaths.Length || rubyCurseRun.Connection != checkpoint.Connection)
		{
			throw Bad("battle-use transition");
		}
		RubyCurseRun.Restore(catalog, rubyCurseRun.Capture());
		return new SpecialDungeonCheckpoint(id, "ruby-curse", catalog.Fingerprint, savedSpecialDungeon.Revision, Serialize(rubyCurseRun));
	}

	private static bool Plain(SpecialDungeonEconomy e, bool fatigue = false, bool experience = false, bool grants = false)
	{
		if (e.GoldCost == 0 && e.GoldReward == 0 && e.Materials.Count == 0 && e.Shared.Count == 0 && e.Usage.Count == 0 && (object)e.CharacterBinding == null && (object)e.RubyCurse == null && (fatigue || (object)e.Fatigue == null) && (experience || (object)e.Experience == null))
		{
			if (!grants)
			{
				if (e.Deliveries.Count == 0 && e.StackUpdates.Count == 0)
				{
					return (object)e.Mail == null;
				}
				return false;
			}
			return true;
		}
		return false;
	}

	private static Dictionary<uint, long> GrantCounts(SpecialDungeonEconomy e)
	{
		Dictionary<uint, long> counts = new Dictionary<uint, long>();
		foreach (CashShopDelivery delivery in e.Deliveries)
		{
			Add(delivery.Item, Count(delivery.State));
		}
		foreach (InventoryStackUpdate stackUpdate in e.StackUpdates)
		{
			Add(stackUpdate.Before.Item, (long)Count(stackUpdate.After) - (long)Count(stackUpdate.Before.State));
		}
		SpecialDungeonMail mail = e.Mail;
		if ((object)mail != null)
		{
			foreach (MailAttachment attachment in mail.Attachments)
			{
				Add(attachment.Item, Count(attachment.State));
			}
		}
		return counts;
		void Add(uint item, long amount)
		{
			if (amount <= 0)
			{
				throw Bad("nonpositive box count");
			}
			counts[item] = checked(counts.GetValueOrDefault(item) + amount);
		}
		static uint Count(byte[] state)
		{
			if (state.Length != 212)
			{
				throw Bad("box instance");
			}
			return BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6));
		}
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Invalid Ruby storage " + detail);
	}
}
