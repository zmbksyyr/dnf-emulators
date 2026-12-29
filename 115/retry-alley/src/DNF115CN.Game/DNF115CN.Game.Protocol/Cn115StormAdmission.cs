using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115StormAdmission(PvfStormCatalog catalog, PvfDungeonTownGates gates, SqliteCharacterStore characters, SqliteInventoryStore storage, SqliteSpecialDungeonBindings bindings, PvfContentStore content, Cn115Inventory inventory, Cn115Fatigue fatigue, StormRunStore runs, Func<DateTimeOffset, string> week, bool neverExpire)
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
					return gates.Gates.Any((PvfDungeonTownGates.Gate g) => catalog.Worlds.Contains(g.World) && g.Town == (c.QuestTownId ?? player.TownId) && g.Area == (c.QuestTownId.HasValue ? c.QuestTownArea : player.AreaId));
				}
			}
		}
		return false;
	}

	public byte[] Roster(long account, byte server, DateTimeOffset now)
	{
		string period = week(now);
		HashSet<long> roster = bindings.Read(account, catalog.WeeklyRoot, period).ToHashSet();
		return StormCn115.Roster((from c in characters.List(account)
			where roster.Contains(c.Id)
			select c).Select(delegate(CharacterRecord c)
		{
			SpecialDungeonOwner owner = new SpecialDungeonOwner(account, c.Id);
			return checked(new StormCn115.Member(server, (uint)c.Id, c.Name, runs.Usage(owner, period, "fatigue") > 0, (byte)runs.DisplayedRewards(owner, period)));
		}).ToArray());
	}

	public SpecialDungeonEconomy[] Quote(GameConnectionState leader, StormRun run, IReadOnlyList<Cn115PartyDirectory.Member> roster, DateTimeOffset now)
	{
		PvfStormCatalog.Variant variant = run.Variant;
		if (run.State != StormRun.RunState.Ready || run.EntryWeek != week(now) || leader.Session.SelectedCharacterId != run.Leader || !leader.QuestDungeonMenu || roster.Count < 1 || roster.Count > variant.PartyLimit || !roster.Select((Cn115PartyDirectory.Member m) => (Account: m.Account, Character: m.Character, Seat: m.Seat)).ToHashSet().SetEquals(run.Members.Select((StormRun.Member m) => (Account: m.Account, Character: m.Character, Seat: m.Seat))))
		{
			throw Bad("leader/roster/week");
		}
		List<SpecialDungeonEconomy> list = new List<SpecialDungeonEconomy>();
		checked
		{
			foreach (Cn115PartyDirectory.Member item in roster)
			{
				GameConnectionState c = item.Connection;
				CharacterRecord player = characters.Find(item.Account, item.Character);
				if (c != null && (object)player != null && player.TutorialCompleted && player.Level >= variant.Level && inventory.Fame(player) >= variant.Fame && !c.Disconnected.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected && c.Session.AccountId == item.Account && c.Session.SelectedCharacterId == item.Character)
				{
					byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && c.Cn115ServerNo == leader.Cn115ServerNo && c.Cn115ChannelNo == leader.Cn115ChannelNo && c.QuestAdventure == null && (!c.SceneEntrySent || c.TutorialReturnSent) && run.Owns(item.Account, item.Character, c.ConnectionId))
					{
						IReadOnlyList<uint> completed = characters.CompletedQuests(item.Account, item.Character);
						if (!catalog.Worlds.Any((int world) => gates.Allows(world, c.QuestTownId ?? player.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : player.AreaId, player.Level, completed)))
						{
							throw Bad("town gate");
						}
						SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(item.Account, item.Character);
						SpecialDungeonUsage[] array = runs.Allowances(specialDungeonOwner, run);
						bool flag = run.Weekly && array.Single((SpecialDungeonUsage u) => u.Counter == "fatigue").CheckOnly;
						object obj;
						if (!flag)
						{
							int? minimumFatigue = variant.MinimumFatigue;
							if (minimumFatigue.HasValue)
							{
								int valueOrDefault = minimumFatigue.GetValueOrDefault();
								obj = fatigue.QuoteMinimum(specialDungeonOwner.Account, specialDungeonOwner.Character, (ushort)variant.Fatigue, (ushort)valueOrDefault, now);
							}
							else
							{
								obj = fatigue.Quote(specialDungeonOwner.Account, specialDungeonOwner.Character, (ushort)variant.Fatigue, now);
							}
						}
						else
						{
							obj = null;
						}
						CharacterFatigueConsumption characterFatigueConsumption = (CharacterFatigueConsumption)obj;
						if (!flag && (object)characterFatigueConsumption == null)
						{
							throw Bad("fatigue");
						}
						SpecialDungeonCharacterBinding specialDungeonCharacterBinding = null;
						if (run.Weekly && !flag)
						{
							specialDungeonCharacterBinding = new SpecialDungeonCharacterBinding(catalog.WeeklyRoot, run.EntryWeek, runs.CharacterLimit);
							long[] array2 = bindings.Read(specialDungeonOwner.Account, specialDungeonCharacterBinding.Group, specialDungeonCharacterBinding.Period);
							if (!array2.Contains(specialDungeonOwner.Character) && array2.Length >= specialDungeonCharacterBinding.Maximum)
							{
								throw Bad("weekly character roster");
							}
						}
						IReadOnlyList<InventoryItemRecord> readOnlyList = storage.ListWithAccountCommonItems(specialDungeonOwner.Account, specialDungeonOwner.Character);
						Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
						int num = ((!runs.Access.FreeEntryMaterials) ? variant.StoneCost : 0);
						foreach (InventoryItemRecord item2 in from r in readOnlyList
							where ((r.Address.Space == 0 && r.Address.Slot >= 2) || SqliteAccountCommonItemStore.IsAccountSpace(r.Address.Space)) && catalog.Stones.Contains((int)r.Item)
							orderby r.Address.Slot
							select r)
						{
							if (num == 0)
							{
								break;
							}
							if (item2.State.Length != 212 || item2.Sockets.Length != 0 || item2.Auxiliary.Length != 0 || BinaryPrimitives.ReadUInt32LittleEndian(item2.State.AsSpan(2)) != item2.Item)
							{
								continue;
							}
							PvfContentRecord pvfContentRecord = content.FindStackable(item2.Item);
							if ((object)pvfContentRecord != null && Cn115MaterialInventory.CanConsume(item2, PvfStackableInventoryRules.Read(pvfContentRecord)) && !Cn115ItemExpiration.IsExpired(item2.State, PvfStackableInventoryRules.Read(pvfContentRecord).ExpirationLocal, now, neverExpire))
							{
								uint num2 = Math.Min((uint)num, BinaryPrimitives.ReadUInt32LittleEndian(item2.State.AsSpan(6)));
								if (num2 != 0)
								{
									dictionary[item2.Item] = dictionary.GetValueOrDefault(item2.Item) + num2;
									unchecked
									{
										num -= checked((int)num2);
									}
								}
							}
						}
						if (num != 0)
						{
							throw Bad("stones");
						}
						Cn115EquipmentPayment.Plan plan = Cn115EquipmentPayment.Quote(storage, player, content, readOnlyList, dictionary, neverExpire, now);
						list.Add(new SpecialDungeonEconomy(specialDungeonOwner, plan.GoldBefore, 0u, 0u, plan.Materials, plan.Shared, Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), array)
						{
							Fatigue = characterFatigueConsumption,
							CharacterBinding = specialDungeonCharacterBinding
						});
						continue;
					}
				}
				throw Bad("member session/level/fame");
			}
			return list.ToArray();
		}
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Storm admission rejected: " + detail);
	}
}
