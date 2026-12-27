using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115TayberrsAdmission(PvfTayberrsCatalog catalog, PvfDungeonTownGates gates, SqliteCharacterStore characters, SqliteInventoryStore inventory, PvfContentStore content, Func<CharacterRecord, uint> fame, Cn115Fatigue fatigue, TayberrsRunStore runs, Func<DateTimeOffset, TayberrsRunStore.Period> period, bool neverExpire)
{
	public bool AtGate(GameConnectionState c)
	{
		long? accountId = c.Session.AccountId;
		if (accountId.HasValue)
		{
			long valueOrDefault = accountId.GetValueOrDefault();
			accountId = c.Session.SelectedCharacterId;
			if (accountId.HasValue)
			{
				long valueOrDefault2 = accountId.GetValueOrDefault();
				CharacterRecord player = characters.Find(valueOrDefault, valueOrDefault2);
				if ((object)player != null)
				{
					return gates.Gates.Any((PvfDungeonTownGates.Gate g) => g.World == catalog.World && g.Town == (c.QuestTownId ?? player.TownId) && g.Area == (c.QuestTownId.HasValue ? c.QuestTownArea : player.AreaId));
				}
			}
		}
		return false;
	}

	public byte[][] Entrance(SpecialDungeonOwner owner, DateTimeOffset now)
	{
		TayberrsRunStore.Period period2 = period(now);
		byte day;
		byte week;
		checked
		{
			day = (byte)(runs.Access.IgnoreDailyEntryLimits ? catalog.Daily : Math.Max(0, catalog.Daily - runs.Usage(owner, period2.Day, "daily")));
			week = (byte)(runs.Access.IgnoreWeeklyEntryLimits ? catalog.Weekly : Math.Max(0, catalog.Weekly - runs.Usage(owner, period2.Week, "weekly")));
		}
		return (from id in catalog.Variants.Keys.Order()
			select BlackPurgatoryCn115.EntranceRemaining((uint)id, day, week)).ToArray();
	}

	public SpecialDungeonEconomy[] Quote(GameConnectionState leader, TayberrsRun run, IReadOnlyList<Cn115PartyDirectory.Member> roster, DateTimeOffset now)
	{
		Cn110PartyDungeonSettlement.CheckAdmission(leader, roster);
		PvfTayberrsCatalog.Variant mode = run.Mode;
		if (run.State != TayberrsRun.RunState.Ready || leader.Session.SelectedCharacterId != run.Leader || !leader.QuestDungeonMenu || roster.Count < 1 || roster.Count > mode.PartyLimit || !roster.Select((Cn115PartyDirectory.Member m) => (Account: m.Account, Character: m.Character, Seat: m.Seat)).ToHashSet().SetEquals(run.Members.Select((TayberrsRun.Member m) => (Account: m.Account, Character: m.Character, Seat: m.Seat))))
		{
			throw Bad("leader, mode or roster");
		}
		Dictionary<uint, uint> costs = (runs.Access.FreeEntryMaterials ? new Dictionary<uint, uint>() : (from m in mode.EntryMaterials
			group m by (uint)m.Item).ToDictionary((IGrouping<uint, PvfTayberrsCatalog.EntryMaterial> g) => g.Key, (IGrouping<uint, PvfTayberrsCatalog.EntryMaterial> g) => checked((uint)((IEnumerable<PvfTayberrsCatalog.EntryMaterial>)g).Sum((Func<PvfTayberrsCatalog.EntryMaterial, long>)((PvfTayberrsCatalog.EntryMaterial m) => m.Count)))));
		List<SpecialDungeonEconomy> list = new List<SpecialDungeonEconomy>();
		checked
		{
			foreach (Cn115PartyDirectory.Member item in roster)
			{
				GameConnectionState connection = item.Connection;
				CharacterRecord characterRecord = characters.Find(item.Account, item.Character);
				if (connection != null && (object)characterRecord != null && characterRecord.TutorialCompleted && characterRecord.Level >= mode.Level && !connection.Disconnected.IsCancellationRequested && connection.Session.State == SessionState.CharacterSelected && connection.Session.AccountId == item.Account && connection.Session.SelectedCharacterId == item.Character)
				{
					byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && connection.Cn115ServerNo == leader.Cn115ServerNo && connection.Cn115ChannelNo == leader.Cn115ChannelNo && connection.QuestAdventure == null && (!connection.SceneEntrySent || connection.TutorialReturnSent) && run.Owns(item.Account, item.Character, connection.ConnectionId))
					{
						IReadOnlyList<uint> readOnlyList = characters.CompletedQuests(item.Account, item.Character);
						if (!readOnlyList.Contains((ushort)mode.UnlockQuest) || fame(characterRecord) < mode.Fame || !gates.Allows(catalog.World, connection.QuestTownId ?? characterRecord.TownId, connection.QuestTownId.HasValue ? connection.QuestTownArea : characterRecord.AreaId, characterRecord.Level, readOnlyList))
						{
							throw Bad("quest, fame or current town gate");
						}
						SpecialDungeonOwner owner = new SpecialDungeonOwner(item.Account, item.Character);
						SpecialDungeonUsage[] usage = runs.Allowances(owner, period(now));
						SpecialDungeonCharacterBinding specialDungeonCharacterBinding = runs.Bindings?.Quote(mode.Dungeon, now);
						runs.Bindings?.Check(owner, specialDungeonCharacterBinding);
						CharacterFatigueConsumption characterFatigueConsumption = fatigue.Quote(item.Account, item.Character, (ushort)mode.Fatigue, now) ?? throw Bad("fatigue");
						Cn115EquipmentPayment.Plan plan = Cn115EquipmentPayment.Quote(inventory, characterRecord, content, inventory.List(item.Account, item.Character), costs, neverExpire, now);
						list.Add(new SpecialDungeonEconomy(owner, plan.GoldBefore, plan.GoldCost, 0u, plan.Materials, plan.Shared, Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), usage)
						{
							Fatigue = characterFatigueConsumption,
							CharacterBinding = specialDungeonCharacterBinding
						});
						continue;
					}
				}
				throw Bad("member session or level");
			}
			return list.ToArray();
		}
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Tayberrs admission rejected: " + detail);
	}
}
