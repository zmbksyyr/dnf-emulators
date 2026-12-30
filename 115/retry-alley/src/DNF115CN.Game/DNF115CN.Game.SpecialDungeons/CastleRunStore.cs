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

public sealed class CastleRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfCastleCatalog rules)
{
	public sealed record Transition(byte[] Response, IReadOnlyList<SpecialDungeonEconomy> Economy)
    {
        public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; init; } = Array.Empty<SpecialDungeonQuestProgress>();
    }

	public sealed record Envelope(string Process, CastleRun.Checkpoint State);

	public const string Content = "special:DestroyedCastle";

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; init; }

	public DungeonAccessSettings Access => GmDrops?.Access ?? new DungeonAccessSettings();

	private static SpecialDungeonOwner[] Owners(CastleRun run)
	{
		return (from m in run.Members
			select new SpecialDungeonOwner(m.Account, m.Character) into o
			orderby o.Character
			select o).ToArray();
	}

	private byte[] Serialize(CastleRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture()));
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner actor, CastleRun run, string key, byte[] identity, byte[] response)
	{
		SpecialDungeonOwner[] array = Owners(run);
		CastleRun.Restore(rules, run.Capture(), run.ReadyAt, disconnect: false);
		if (run.State != CastleRun.RunState.Countdown || run.Leader != actor.Character || !array.Contains(actor))
		{
			throw new InvalidDataException("Invalid castle recruitment");
		}
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "special:DestroyedCastle", run.RulesHash, -1L, Serialize(run)), array, key, identity, response, Array.Empty<SpecialDungeonEconomy>());
	}

	public CastleRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (!(savedSpecialDungeon?.Content == "special:DestroyedCastle"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public CastleRun[] RecoverOpen(DateTimeOffset now)
	{
		List<CastleRun> list = new List<CastleRun>();
		foreach (var item in store.OpenRuns("special:DestroyedCastle"))
		{
			string text = "process-recovery:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (CastleRun _) => new Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())) == null)
			{
				throw new InvalidDataException("Castle recovery conflicted");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<CastleRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "special:DestroyedCastle")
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
		CastleRun run = Decode(savedSpecialDungeon, now);
		CastleRun.RunState state = run.State;
        var previousDeaths = run.Deaths;
        long previousAttempt = run.Attempt;
		byte[] rewardDraw = run.RewardDraw;
		Transition transition2 = transition(run);
		SpecialDungeonOwner[] array = Owners(run);
		if (state == CastleRun.RunState.Countdown && run.StartedAt.HasValue)
		{
			if (run.State != CastleRun.RunState.Fighting || run.Attempt != 1)
			{
				throw new InvalidDataException("Castle admission must commit before battle progression");
			}
			FullRoster(transition2.Economy, array);
			IReadOnlyList<PvfHigherDungeonAdmission.Ticket> source = rules.Admission.Tickets("DESTROYED CASTLE OF DEAD", run.Difficulty);
			foreach (SpecialDungeonEconomy item in transition2.Economy)
			{
				(uint Item, long Count)[] paid = (from m in item.Materials
					group m by m.Item.Item into g
					select (Item: g.Key, Count: g.Sum((EquipmentMaterialConsumption m) => m.Count))).ToArray();
				bool num;
				if (!Access.FreeEntryMaterials)
				{
					if (paid.Length != 1)
					{
						goto IL_0259;
					}
					num = source.Any((PvfHigherDungeonAdmission.Ticket t) => t.Item == paid[0].Item && t.Count == paid[0].Count);
				}
				else
				{
					num = paid.Length == 0;
				}
				if (num && item.GoldCost == 0 && item.GoldReward == 0 && item.Shared.Count == 0 && item.Deliveries.Count == 0 && item.StackUpdates.Count == 0 && item.Usage.Count == 0 && (object)item.Mail == null)
				{
					CharacterFatigueConsumption fatigue = item.Fatigue;
					if ((object)fatigue != null && fatigue.Cost == rules.Fatigue && (object)SqliteFatigueStore.Project(fatigue) != null)
					{
						continue;
					}
				}
				goto IL_0259;
				IL_0259:
				throw new InvalidDataException("Castle admission must pay one current ticket alternative and authored fatigue");
			}
		}
		else if (state == CastleRun.RunState.Succeeded && run.State == CastleRun.RunState.Result)
		{
			FullRoster(transition2.Economy, array);
			if (rewardDraw.Length == 0 || !((ReadOnlySpan<byte>)rewardDraw.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)run.RewardDraw) || !((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(transition2.Economy).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)run.FrozenReward))
			{
				throw new InvalidDataException("Castle settlement must use its saved draw and exact frozen economy");
			}
			if (transition2.Economy.Any((SpecialDungeonEconomy e) => e.GoldCost != 0 || e.Materials.Count != 0 || e.Shared.Count != 0 || (object)e.Fatigue != null || e.Usage.Count != 0 || (!run.Participants.Contains(e.Owner.Character) && (e.GoldReward != 0 || e.Deliveries.Count != 0 || e.StackUpdates.Count != 0 || (object)e.Mail != null))))
			{
				throw new InvalidDataException("Castle reward differs from its earned participants");
			}
		}
		else if (transition2.Economy.Count != 0)
		{
			throw new InvalidDataException("Castle economy outside admission/settlement");
		}
		if (transition2.Quests.Count != 0 && (state != CastleRun.RunState.Fighting || previousAttempt != run.Attempt || run.Deaths.Count != previousDeaths.Count + 1 || !previousDeaths.IsSubsetOf(run.Deaths) || transition2.Quests.Any(q => !array.Contains(q.Owner))))
            throw new InvalidDataException("Castle quest progress requires one owned committed actor death");
        CastleRun.Restore(rules, run.Capture(), now, disconnect: false);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "special:DestroyedCastle", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run), run.Closed)
        {
            MissionClear = state == CastleRun.RunState.Succeeded && run.State == CastleRun.RunState.Result
                ? new SpecialDungeonMissionClear(MissionDungeonKind.Higher, array.Where(o=>run.Participants.Contains(o.Character)).ToArray()) : null
        }, array, key, identity, transition2.Response, transition2.Economy, transition2.Quests);
	}

	public SpecialDungeonCommitResult? PickGround(SpecialDungeonOwner actor, string id, long connection, long attempt, uint key, short slot, Cn115Inventory.GroundPickup? grant, byte[] response, DateTimeOffset now)
	{
		string text = $"ground:{actor.Character}:{key}";
		byte[] bytes = Encoding.UTF8.GetBytes(text);
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "special:DestroyedCastle")
		{
			return null;
		}
		CastleRun run = Decode(savedSpecialDungeon, now);
		if (!run.Owns(actor.Account, actor.Character, connection) || run.Attempt != attempt)
		{
			return null;
		}
		CastleRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((CastleRun.GroundDrop d) => d.Key == key && d.Character == actor.Character && d.Cell == run.Position);
		if ((object)groundDrop == null)
		{
			return null;
		}
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, text, bytes);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(2));
		uint num2 = ((num == 0) ? BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(6)) : 0u);
		if (num == 0 != ((object)grant == null) || !run.PickGround(actor.Character, attempt, key, slot, now))
		{
			return null;
		}
		uint num3 = checked((uint)inventory.Gold(actor.Account, actor.Character));
		if ((ulong)((long)num3 + (long)num2) > 4294967295uL)
		{
			return null;
		}
		CastleRun.Restore(rules, run.Capture(), now, disconnect: false);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "special:DestroyedCastle", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run)), Owners(run), text, bytes, response, new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(new SpecialDungeonEconomy(actor, num3, 0u, num2, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), grant?.Plan.NewItems ?? Array.Empty<CashShopDelivery>(), grant?.Plan.Updates ?? Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())));
	}

	private static void FullRoster(IReadOnlyList<SpecialDungeonEconomy> economy, SpecialDungeonOwner[] owners)
	{
		if (economy.Count != owners.Length || !economy.Select((SpecialDungeonEconomy e) => e.Owner).ToHashSet().SetEquals(owners))
		{
			throw new InvalidDataException("Castle economy requires every paid owner");
		}
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner owner, string id, DateTimeOffset now, Func<CastleRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(owner.Account, owner.Character, id);
		if (savedSpecialDungeon?.Content != "special:DestroyedCastle" || savedSpecialDungeon.Closed)
		{
			throw new InvalidDataException("Missing owned castle battle");
		}
		CastleRun castleRun = Decode(savedSpecialDungeon, now);
		if (castleRun.State != CastleRun.RunState.Fighting || !update(castleRun) || castleRun.State != CastleRun.RunState.Fighting)
		{
			throw new InvalidDataException("Castle battle item use changed");
		}
		CastleRun.Restore(rules, castleRun.Capture(), now, disconnect: false);
		return new SpecialDungeonCheckpoint(id, "special:DestroyedCastle", castleRun.RulesHash, savedSpecialDungeon.Revision, Serialize(castleRun));
	}

	private CastleRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw new InvalidDataException("Missing castle checkpoint");
		if (saved.RunId != envelope.State.Id.ToString("N") || saved.RulesHash != envelope.State.RulesHash || !saved.Owners.ToHashSet().SetEquals(envelope.State.Members.Select((CastleRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character))))
		{
			throw new InvalidDataException("Castle checkpoint identity mismatch");
		}
		CastleRun castleRun = CastleRun.Restore(rules, envelope.State, now, envelope.Process != process);
		if (castleRun.Closed != saved.Closed)
		{
			throw new InvalidDataException("Castle closure mismatch");
		}
		return castleRun;
	}
}
