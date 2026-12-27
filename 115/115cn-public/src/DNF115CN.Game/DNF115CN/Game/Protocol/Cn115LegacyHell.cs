using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115LegacyHell(PvfGameContent content, PvfAdventureTemplates templates, SqliteInventoryStore store, SqliteCharacterStore characters, PvfContentStore stackables, Cn115BootstrapOptions options)
{
	public sealed record Prepared(QuestAdventureProfile Profile, LegacyHellRun Run, Cn115EquipmentPayment.Plan Payment);

	private readonly PvfAdventureBuilder builder = new PvfAdventureBuilder(content, templates);

	private readonly ConcurrentDictionary<(uint, int), QuestAdventureProfile> scenes = new ConcurrentDictionary<(uint, int), QuestAdventureProfile>();

	public PvfLegacyHellCatalog Catalog { get; } = new PvfLegacyHellCatalog(content.Source);

	public PvfLegacyHellRewards Rewards { get; } = new PvfLegacyHellRewards(content.Source, new PvfOrdinaryRewards(content.OrdinaryRewards, 1L).Tables.Items);

	public PvfDungeonTownGates Gates { get; } = new PvfDungeonTownGates(content.Documents.Index("town").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => content.Documents.Resolve("town", p.Value)), content.Source.Read);

	public Dictionary<(uint, int), string> Unavailable { get; } = new Dictionary<(uint, int), string>();

	public QuestAdventureProfile[] Available(IEnumerable<QuestAdventureProfile> profiles)
	{
		List<QuestAdventureProfile> list = new List<QuestAdventureProfile>();
		foreach (QuestAdventureProfile profile in profiles)
		{
			int num = Convert.FromHexString(profile.InfoHex)[7];
			(uint, int) key = (profile.Id, num);
			if (Unavailable.ContainsKey(key))
			{
				continue;
			}
			try
			{
				PvfLegacyHellCatalog.Route route = Catalog.FindRoute((int)profile.Id, num);
				if ((object)route == null)
				{
					continue;
				}
				if (!scenes.TryGetValue(key, out QuestAdventureProfile value))
				{
					value = (scenes[key] = builder.HellRoom(profile, route));
				}
				foreach (PvfLegacyHellCatalog.Actor item in Catalog.ReadPillar(route.Map).Choices.Select((PvfLegacyHellCatalog.Choice c) => Catalog.Groups[c.Group]).Where((PvfLegacyHellCatalog.Group g) =>
				{
					string difficulty = g.Difficulty;
					return (difficulty == "A" || difficulty == "B") ? true : false;
				}).SelectMany((PvfLegacyHellCatalog.Group g) => g.Actors)
					.Distinct())
				{
					Catalog.ReadActor(item);
				}
				list.Add(value.SelectDifficulty(profile.Difficulty));
			}
			catch (Exception ex) when ((ex is InvalidDataException || ex is FileNotFoundException || ex is OverflowException) ? true : false)
			{
				Unavailable[key] = ex.Message;
			}
		}
		return list.ToArray();
	}

	public Prepared Prepare(GameConnectionState connection, CharacterRecord player, QuestAdventureProfile profile, Random random, DateTimeOffset now)
	{
		if (!profile.Ordinary || (object)profile.Tournament != null || profile.IsWeiyang)
		{
			throw new InvalidDataException("Unsupported Hell entry context");
		}
		int maze = Convert.FromHexString(profile.InfoHex)[7];
		PvfLegacyHellCatalog.Route route = Catalog.FindRoute((int)profile.Id, maze) ?? throw new InvalidDataException("No current Hell route");
		PvfLegacyHellCatalog.World world = Cn110LegacyHellWorldAdmission.Resolve(
			Catalog, Gates, characters, connection, player, profile.Id, maze);
		IReadOnlyList<InventoryItemRecord> items = store.List(player.AccountId, player.Id);
		Cn115EquipmentPayment.Plan plan = null;
		if (Cn110LegacyHellRules.FreeEntryMaterials(GmDrops) || route.Cost == 0)
		{
			plan = new Cn115EquipmentPayment.Plan(checked((uint)store.Gold(player.AccountId, player.Id)), 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>());
		}
		int[][] passes = world.Passes;
		foreach (int[] array2 in passes)
		{
			if ((object)plan != null)
			{
				break;
			}
			try
			{
				plan = Cn115EquipmentPayment.Quote(store, player, stackables, items, new Dictionary<uint, uint> { [(uint)array2[0]] = (uint)array2[1] }, options.LocalPermanentItems, now);
			}
			catch (InvalidDataException)
			{
			}
		}
		if ((object)plan == null)
		{
			plan = Cn115EquipmentPayment.Quote(store, player, stackables, items, new Dictionary<uint, uint> { [(uint)world.Ticket] = (uint)route.Cost }, options.LocalPermanentItems, now);
		}
		if (plan.Materials.Length == 0 && plan.Shared.Length != 0)
		{
			throw new InvalidDataException("Hell requires a carried ticket receipt");
		}
		PvfLegacyHellCatalog.Selection selection = Catalog.Prepare(Catalog.ReadPillar(route.Map), random.NextInt64);
		Rewards.Roll(profile, selection.Mode, 0, random);
		LegacyHellRun legacyHellRun = new LegacyHellRun(route, selection, Catalog.Difficulties[selection.Difficulty].Columns[0]);
		return new Prepared(legacyHellRun.Populate(profile), legacyHellRun, plan);
	}

	public bool CommitPartyR184(
		string runId,
		IReadOnlyList<(CharacterRecord Player, Prepared Entry)> entries,
		byte[] identity)
	{
		if (!Guid.TryParseExact(runId, "N", out _) || entries.Count is < 2 or > 4)
		{
			throw new InvalidDataException("Invalid LegacyHell party admission receipt");
		}
		var economy = entries.Select(row =>
		{
			Cn115EquipmentPayment.Plan payment = row.Entry.Payment;
			return new SpecialDungeonEconomy(
				new SpecialDungeonOwner(row.Player.AccountId, row.Player.Id),
				payment.GoldBefore,
				payment.GoldCost,
				0u,
				payment.Materials,
				payment.Shared,
				Array.Empty<CashShopDelivery>(),
				Array.Empty<InventoryStackUpdate>(),
				Array.Empty<SpecialDungeonUsage>());
		}).ToArray();
		SpecialDungeonOwner[] roster = economy.Select(row => row.Owner).ToArray();
		var checkpoint = new SpecialDungeonCheckpoint(
			runId,
			"legacy-hell-party-r184",
			content.Source.Fingerprint,
			-1,
			identity,
			Closed: true);
		return store.CommitSpecialDungeon(roster[0], checkpoint, roster, "entry", identity, new byte[] { 1 }, economy) != null;
	}

	public bool Pay(CharacterRecord player, Prepared prepared, string runId)
	{
		if (prepared.Payment.Materials.Length == 0)
		{
			return prepared.Payment.Shared.Length == 0;
		}
		EquipmentMaterialConsumption equipmentMaterialConsumption = prepared.Payment.Materials[0];
		InventoryConsumption[] materials = (from m in prepared.Payment.Materials.Skip(1)
			select new InventoryConsumption(m.Item, Remaining(m))).ToArray();
		return (object)store.UseOnce(player.AccountId, player.Id, "hell:" + runId + ":entry", Convert.FromHexString(prepared.Profile.RequestHex), equipmentMaterialConsumption.Item, Remaining(equipmentMaterialConsumption), Array.Empty<InventoryGrant>(), new byte[1] { 1 }, null, null, null, 0L, materials, null, null, prepared.Payment.Shared, null, null, null, null, null, null, null, null, null, null, null, null, 0) != null;
		static byte[]? Remaining(EquipmentMaterialConsumption debit)
		{
			uint num = BinaryPrimitives.ReadUInt32LittleEndian(debit.Item.State.AsSpan(6));
			if (num != debit.Count)
			{
				byte[] array = debit.Item.State.ToArray();
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num - debit.Count);
				return array;
			}
			return null;
		}
	}
}
