using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115AssaultAdmission(PvfAssaultCatalog catalog, PvfDungeonTownGates gates, SqliteCharacterStore characters, SqliteInventoryStore inventory, PvfContentStore content, Cn115Fatigue fatigue, AssaultRunStore runs, Func<DateTimeOffset, AssaultRunStore.Period> period, bool neverExpire)
{
	public byte Reserved0 { get; set; }

	public byte Reserved1 { get; set; }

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

	public byte[] Entrance(SpecialDungeonOwner owner, DateTimeOffset now)
	{
		AssaultRunStore.Period period2 = period(now);
		return AssaultCn115.Status((byte)Math.Min(3, runs.Usage(owner, period2.Day, hidden: false)), (byte)Math.Min(1, runs.Usage(owner, period2.Day, hidden: true)), checked((byte)period2.Weekday), Reserved0, Reserved1);
	}

	public SpecialDungeonEconomy[] Quote(GameConnectionState leader, AssaultRun run, IReadOnlyList<Cn115PartyDirectory.Member> roster, DateTimeOffset now)
	{
		Cn110PartyDungeonSettlement.CheckAdmission(leader, roster);
		PvfAssaultCatalog.Mission mission = run.Mission;
		bool flag = run.State != AssaultRun.RunState.Ready || leader.Session.SelectedCharacterId != run.Leader || !leader.QuestDungeonMenu;
		if (!flag)
		{
			int count = roster.Count;
			bool flag2 = ((count < 1 || count > 4) ? true : false);
			flag = flag2;
		}
		if (flag || !roster.Select((Cn115PartyDirectory.Member m) => (Account: m.Account, Character: m.Character, Seat: m.Seat)).ToHashSet().SetEquals(run.Members.Select((AssaultRun.Member m) => (Account: m.Account, Character: m.Character, Seat: m.Seat))))
		{
			throw Bad("leader/roster");
		}
		checked
		{
			Dictionary<uint, uint> costs = (runs.Access.FreeEntryMaterials ? new Dictionary<uint, uint>() : new Dictionary<uint, uint> { [(uint)mission.Ticket] = (uint)mission.Cost });
			List<SpecialDungeonEconomy> list = new List<SpecialDungeonEconomy>();
			foreach (Cn115PartyDirectory.Member item in roster)
			{
				GameConnectionState connection = item.Connection;
				CharacterRecord characterRecord = characters.Find(item.Account, item.Character);
				if (connection != null && (object)characterRecord != null && characterRecord.TutorialCompleted && characterRecord.Level >= mission.MinimumLevel && !connection.Disconnected.IsCancellationRequested && connection.Session.State == SessionState.CharacterSelected && connection.Session.AccountId == item.Account && connection.Session.SelectedCharacterId == item.Character)
				{
					byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && connection.Cn115ServerNo == leader.Cn115ServerNo && connection.Cn115ChannelNo == leader.Cn115ChannelNo && connection.QuestAdventure == null && (!connection.SceneEntrySent || connection.TutorialReturnSent) && run.Owns(item.Account, item.Character, connection.ConnectionId))
					{
						IReadOnlyList<uint> readOnlyList = characters.CompletedQuests(item.Account, item.Character);
						if (!readOnlyList.Contains(6119u) || !gates.Allows(catalog.World, connection.QuestTownId ?? characterRecord.TownId, connection.QuestTownId.HasValue ? connection.QuestTownArea : characterRecord.AreaId, characterRecord.Level, readOnlyList))
						{
							throw Bad("unlock/town gate");
						}
						SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(item.Account, item.Character);
						SpecialDungeonUsage[] usage = runs.Allowances(specialDungeonOwner, mission.Dungeon, now);
						CharacterFatigueConsumption characterFatigueConsumption = fatigue.Quote(specialDungeonOwner.Account, specialDungeonOwner.Character, (ushort)mission.Fatigue, now) ?? throw Bad("fatigue");
						Cn115EquipmentPayment.Plan plan = Cn115EquipmentPayment.Quote(inventory, characterRecord, content, inventory.List(specialDungeonOwner.Account, specialDungeonOwner.Character), costs, neverExpire, now);
						list.Add(new SpecialDungeonEconomy(specialDungeonOwner, plan.GoldBefore, plan.GoldCost, 0u, plan.Materials, plan.Shared, Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), usage)
						{
							Fatigue = characterFatigueConsumption
						});
						continue;
					}
				}
				throw Bad("member session/level");
			}
			return list.ToArray();
		}
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Assault admission rejected: " + detail);
	}
}
