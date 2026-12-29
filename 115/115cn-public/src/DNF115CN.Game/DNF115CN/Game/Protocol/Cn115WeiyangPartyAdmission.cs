using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115WeiyangPartyAdmission(PvfWeiyangCatalog catalog, Cn115Inventory inventory, SqliteInventoryStore items, SqliteCharacterStore characters, Cn115PartyDirectory parties, string rulesHash)
{
	public sealed record Reservation(int Version, string RunId, ushort Party, byte Server, byte Channel, long Leader, Cn115PartyDirectory.SavedMember TicketOwner, Cn115PartyDirectory.SavedMember[] Members, InventoryItemRecord Ticket, int Floor, int Dungeon);

	public sealed class Plan
	{
		public string RunId => Data.RunId;

		internal Cn115PartyDirectory.Snapshot Party { get; }

		internal Reservation Data { get; }

		internal uint Gold { get; }

		internal SpecialDungeonCheckpoint Checkpoint { get; }

		internal byte[] Identity { get; }

		internal Plan(Cn115PartyDirectory.Snapshot party, Reservation reservation, uint gold, string hash)
		{
			Party = party;
			Data = reservation;
			Gold = gold;
			byte[] array = JsonSerializer.SerializeToUtf8Bytes(reservation);
			if (array.Length > 65536)
			{
				throw new InvalidDataException("Admission identity exceeds its durable receipt limit");
			}
			Checkpoint = new SpecialDungeonCheckpoint(reservation.RunId, "weiyang-party-admission", hash, -1L, array);
			Identity = array;
		}
	}

	public const string Content = "weiyang-party-admission";

	public Plan Prepare(GameConnectionState leader, long ticketOwnerCharacter, int slot)
	{
		if (rulesHash.Length != 64 || rulesHash.Any((char c) => !Uri.IsHexDigit(c)))
		{
			throw new InvalidDataException("Missing current rules fingerprint");
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(leader) ?? throw new InvalidDataException("Owned recruitment required");
		if (snapshot.Leader != leader.Session.SelectedCharacterId || snapshot.Closing || snapshot.RunId != null || snapshot.Members.Length < 2)
		{
			throw new InvalidDataException("Fresh party leader required");
		}
		Cn115PartyDirectory.Member payer = snapshot.Members.SingleOrDefault((Cn115PartyDirectory.Member m) => m.Character == ticketOwnerCharacter) ?? throw new InvalidDataException("Ticket owner must belong to the authenticated roster");
		CharacterRecord character = characters.Find(payer.Account, payer.Character) ?? throw new InvalidDataException("Ticket owner is absent");
		if ((slot < 0 || slot >= 100) ? true : false)
		{
			throw new InvalidDataException("Invalid compass slot");
		}
		InventoryItemRecord inventoryItemRecord = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(48, (short)slot));
		checked
		{
			if ((object)inventoryItemRecord != null && inventoryItemRecord.State.Length == 212)
			{
				byte[] fusion = inventoryItemRecord.Fusion;
				if ((fusion == null || fusion.Length <= 0) && BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) == inventoryItemRecord.Item && BinaryPrimitives.ReadInt16LittleEndian(inventoryItemRecord.State) == inventoryItemRecord.Address.Slot && catalog.Routes.TryGetValue((int)inventoryItemRecord.Item, out (PvfWeiyangCatalog.Floor, PvfWeiyangCatalog.Route) value))
				{
					PvfWeiyangCatalog.Dungeon dungeon = catalog.Dungeons[value.Item2.Dungeon];
					ValidateMembers(snapshot, value.Item1, dungeon);
					InventoryItemRecord ticket = inventoryItemRecord with
					{
						State = inventoryItemRecord.State.ToArray(),
						Sockets = inventoryItemRecord.Sockets.ToArray(),
						Auxiliary = inventoryItemRecord.Auxiliary.ToArray()
					};
					Cn115PartyDirectory.SavedMember[] array = snapshot.Members.Select((Cn115PartyDirectory.Member m) => new Cn115PartyDirectory.SavedMember(m.Account, m.Character, m.Seat)).ToArray();
					Reservation reservation = new Reservation(1, Guid.NewGuid().ToString("N"), snapshot.Id, snapshot.Server, snapshot.Channel, snapshot.Leader, array.Single((Cn115PartyDirectory.SavedMember m) => m.Character == payer.Character), array, ticket, value.Item1.Number, dungeon.Id);
					return new Plan(snapshot, reservation, (uint)items.Gold(payer.Account, payer.Character), rulesHash.ToLowerInvariant());
				}
			}
			throw new InvalidDataException("Unresolved owned compass instance");
		}
	}

	public SpecialDungeonCommitResult? Commit(GameConnectionState leader, Plan plan)
	{
		if (plan.Checkpoint.RulesHash != rulesHash.ToLowerInvariant())
		{
			throw new InvalidDataException("Prepared rules fingerprint differs");
		}
		(PvfWeiyangCatalog.Floor Floor, PvfWeiyangCatalog.Route Route) route = catalog.Routes[checked((int)plan.Data.Ticket.Item)];
		SpecialDungeonOwner[] roster = plan.Data.Members.Select((Cn115PartyDirectory.SavedMember m) => new SpecialDungeonOwner(m.Account, m.Character)).ToArray();
		SpecialDungeonCommitResult result = null;
		parties.TryCommitRun(leader, plan.Party, plan.RunId, plan.Data.TicketOwner, () =>
		{
			ValidateMembers(plan.Party, route.Floor, catalog.Dungeons[route.Route.Dungeon]);
			SpecialDungeonEconomy item = new SpecialDungeonEconomy(new SpecialDungeonOwner(plan.Data.TicketOwner.Account, plan.Data.TicketOwner.Character), plan.Gold, 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())
			{
				InstanceConsumptions = new _003C_003Ez__ReadOnlySingleElementList<InventoryItemRecord>(plan.Data.Ticket)
			};
			result = items.CommitSpecialDungeon(new SpecialDungeonOwner(leader.Session.AccountId.Value, leader.Session.SelectedCharacterId.Value), plan.Checkpoint, roster, "entry", plan.Identity, plan.Identity, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item), null, requireActiveReplay: true);
			return (object)result != null;
		});
		return result;
	}

	private void ValidateMembers(Cn115PartyDirectory.Snapshot party, PvfWeiyangCatalog.Floor floor, PvfWeiyangCatalog.Dungeon dungeon)
	{
		int? partyLimit = dungeon.PartyLimit ?? (dungeon.Type == "miang devil palace" ? 4 : null);
		if (partyLimit.HasValue)
		{
			int valueOrDefault = partyLimit.GetValueOrDefault();
			if (valueOrDefault >= 2 && party.Members.Length <= valueOrDefault)
			{
				Cn115PartyDirectory.Member[] members = party.Members;
				foreach (Cn115PartyDirectory.Member member in members)
				{
					GameConnectionState connection = member.Connection;
					CharacterRecord characterRecord = characters.Find(member.Account, member.Character);
					if (connection == null || connection.Disconnected.IsCancellationRequested || connection.Session.State != SessionState.CharacterSelected || connection.Session.AccountId != member.Account || connection.Session.SelectedCharacterId != member.Character || connection.Cn115ServerNo != party.Server || connection.Cn115ChannelNo != party.Channel || connection.QuestAdventure != null || (object)characterRecord == null || characterRecord.Level < dungeon.MinimumLevel || inventory.OddPower(characterRecord) < floor.RequiredOddPower)
					{
						throw new InvalidDataException("Party member is stale, occupied or ineligible");
					}
				}
				return;
			}
		}
		throw new InvalidDataException("Current PVF party capacity is unresolved or exceeded");
	}
}
