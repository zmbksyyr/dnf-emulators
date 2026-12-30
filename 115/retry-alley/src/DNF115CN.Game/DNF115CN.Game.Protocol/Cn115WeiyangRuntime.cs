using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115WeiyangRuntime(PvfWeiyangCatalog catalog, Func<int, int, int, byte[], Random, QuestAdventureProfile> build, Cn115Inventory inventory, SqliteInventoryStore items, SqliteAdventureStore states, Cn115WeiyangWireOptions wire)
{
	public Cn115WeiyangWireOptions Wire { get; } = wire;

	public Cn115WeiyangLoot? Loot { get; set; }

	public static ushort[] TownEvents(PvfGameContent content)
	{
		HashSet<ushort> hashSet = new HashSet<ushort>();
		string[] array = new string[2] { "npc/200618_miangdevilpalace_channel_hoeeun.npc", "npc/200618_miangdevilpalace_channel_unga.npc" };
		foreach (string path in array)
		{
			PvfToken[] array2 = content.Source.Read(path).ToArray();
			for (int j = 0; j < array2.Length; j++)
			{
				if (array2[j].Kind == 3 && array2[j].Text == "[open visible event]")
				{
					bool flag = j + 1 >= array2.Length || array2[j + 1].Kind != 0;
					if (!flag)
					{
						int bits = array2[j + 1].Bits;
						bool flag2 = ((bits <= 0 || bits > 10999) ? true : false);
						flag = flag2;
					}
					if (flag)
					{
						throw new InvalidDataException("Invalid Weiyang NPC visibility event");
					}
					hashSet.Add(checked((ushort)array2[++j].Bits));
				}
			}
		}
		return hashSet.Order().ToArray();
	}

	public static Cn115WeiyangRuntime Create(PvfGameContent content, Cn115Inventory inventory, SqliteInventoryStore items, SqliteAdventureStore states, string wirePath)
	{
		JsonSerializerOptions options = new JsonSerializerOptions
		{
			PropertyNameCaseInsensitive = true,
			ReadCommentHandling = JsonCommentHandling.Skip,
			AllowTrailingCommas = true
		};
		string json = File.ReadAllText(wirePath);
		PvfAdventureEnvelope envelope = JsonSerializer.Deserialize<PvfAdventureEnvelope>(json, options) ?? throw new InvalidDataException("Missing current-client Weiyang envelope");
		Cn115WeiyangWireOptions cn115WeiyangWireOptions = JsonSerializer.Deserialize<Cn115WeiyangWireOptions>(json, options) ?? throw new InvalidDataException("Missing current-client Weiyang wire options");
		ValidateEnvelope(envelope, cn115WeiyangWireOptions);
		PvfWeiyangCatalog pvfWeiyangCatalog = new PvfWeiyangCatalog(content.Weiyang);
		PvfWeiyangAdventure pvfWeiyangAdventure = new PvfWeiyangAdventure(content, pvfWeiyangCatalog, envelope);
		Cn115WeiyangRuntime cn115WeiyangRuntime = new Cn115WeiyangRuntime(pvfWeiyangCatalog, pvfWeiyangAdventure.Build, inventory, items, states, cn115WeiyangWireOptions);
		Cn115WeiyangLootOptions cn115WeiyangLootOptions = Cn115WeiyangLootOptions.Load(Path.Combine(Path.GetDirectoryName(wirePath), "weiyang-loot.json"));
		if (cn115WeiyangLootOptions.Enabled)
		{
			cn115WeiyangRuntime.Loot = new Cn115WeiyangApproximateLoot(pvfWeiyangCatalog, new PvfWeiyangRewardCatalog(pvfWeiyangCatalog), new PvfWeiyangCompoundOutcomeCatalog(pvfWeiyangCatalog), cn115WeiyangLootOptions).Create(inventory, new PvfWeiyangTreasureDrops(content, pvfWeiyangCatalog).Roll);
		}
		return cn115WeiyangRuntime;
	}

	internal static void ValidateEnvelope(PvfAdventureEnvelope envelope, Cn115WeiyangWireOptions wire)
	{
		(string, int)[] array = new(string, int)[12]
		{
			(envelope.SelectionHex, 56),
			(envelope.InfoHex, 64),
			(envelope.LoadingAckHex, 16),
			(envelope.LoadingResultHex, 16),
			(envelope.ClearHex, 16),
			(envelope.ResultHex, 40),
			(envelope.RewardsHex, 373),
			(envelope.RoomPrefixHex, 32),
			(envelope.RoomTailHex, 9),
			(envelope.RoomStatusHex, 16),
			(wire.GateNoticeHex, 16),
			(wire.RemovedCompassTrailerHex, 5)
		};
		for (int i = 0; i < array.Length; i++)
		{
			var (text, num) = array[i];
			if (text == null || Convert.FromHexString(text).Length != num)
			{
				throw new InvalidDataException("Incomplete current-client Weiyang envelope");
			}
		}
	}

	public InventoryItemRecord Select(CharacterRecord character, int slot)
	{
		if ((slot < 0 || slot >= 100) ? true : false)
		{
			throw new InvalidDataException("Compass slot is outside its bag");
		}
		InventoryItemRecord inventoryItemRecord = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(48, (short)slot)) ?? throw new InvalidDataException("Compass slot is empty");
		if (!catalog.Routes.ContainsKey(checked((int)inventoryItemRecord.Item)) || inventoryItemRecord.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item)
		{
			throw new InvalidDataException("Compass has no resolved current-client route or valid instance");
		}
		return inventoryItemRecord;
	}

	public QuestAdventureState Prepare(CharacterRecord character, InventoryItemRecord selected, Random random)
	{
		InventoryItemRecord inventoryItemRecord = Select(character, selected.Address.Slot);
		if (!Same(inventoryItemRecord, selected))
		{
			throw new InvalidDataException("Selected compass changed; select its current instance again");
		}
		checked
		{
			(PvfWeiyangCatalog.Floor Floor, PvfWeiyangCatalog.Route Route) tuple = catalog.Routes[(int)inventoryItemRecord.Item];
			PvfWeiyangCatalog.Floor item = tuple.Floor;
			PvfWeiyangCatalog.Route item2 = tuple.Route;
			PvfWeiyangCatalog.Dungeon dungeon = catalog.Dungeons[item2.Dungeon];
			if (character.Level < dungeon.MinimumLevel || inventory.OddPower(character) < item.RequiredOddPower)
			{
				throw new InvalidDataException("Character does not meet current PVF level or equipped odd-power requirement");
			}
			PvfWeiyangCatalog.Maze maze = catalog.PickMaze(item2.Dungeon, random);
			QuestAdventureProfile profile = build(item2.Dungeon, maze.Index, character.Level, inventoryItemRecord.State, random);
			PvfWeiyangPopulation pvfWeiyangPopulation = PvfWeiyangPopulation.Read(catalog.Scripts.GetProperty(dungeon.Path).GetProperty("tokens"));
			return new QuestAdventureState(profile)
			{
				Weiyang = new WeiyangRunInfo(inventoryItemRecord, item.Number, (byte)pvfWeiyangPopulation.CommonCountFor(inventoryItemRecord.State), (byte)pvfWeiyangPopulation.FollowerCount, wire.UnverifiedRunTail)
			};
		}
	}

	public PvfWeiyangCatalog.Dungeon Rule(QuestAdventureState run)
	{
		return catalog.Dungeons[checked((int)run.Profile.Id)];
	}

	public QuestAdventureState? Restore(CharacterRecord character)
	{
		SavedAdventure savedAdventure = states.Find(character.AccountId, character.Id);
		if ((object)savedAdventure == null || savedAdventure.Closed)
		{
			return null;
		}
		QuestAdventureState questAdventureState = QuestAdventureState.Restore(savedAdventure);
		if (!questAdventureState.Profile.IsWeiyang || (object)questAdventureState.Weiyang == null)
		{
			return null;
		}
		return questAdventureState;
	}

	public QuestAdventureState Begin(CharacterRecord character, QuestAdventureState prepared)
	{
		InventoryItemRecord inventoryItemRecord = prepared.Weiyang?.Compass ?? throw new InvalidDataException("Missing prepared compass");
		QuestAdventureState questAdventureState = Restore(character);
		if (questAdventureState != null)
		{
			if (questAdventureState.Weiyang.Compass.Instance != inventoryItemRecord.Instance)
			{
				throw new InvalidDataException("Another adventure is still active");
			}
			return questAdventureState;
		}
		byte[] array = new byte[12 + inventoryItemRecord.State.Length];
		BinaryPrimitives.WriteInt64LittleEndian(array, inventoryItemRecord.Instance);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), inventoryItemRecord.Item);
		inventoryItemRecord.State.CopyTo(array, 12);
		AdventureCheckpoint adventureCheckpoint = prepared.Checkpoint();
		if (adventureCheckpoint.ExpectedRevision != -1)
		{
			throw new InvalidDataException("New entry must have no committed revision");
		}
		QuestAdventureState result = QuestAdventureState.Restore(new SavedAdventure(adventureCheckpoint.RunId, 0L, adventureCheckpoint.Payload, Closed: false));
		if (!(items.UseOnce(character.AccountId, character.Id, $"weiyang-entry:{inventoryItemRecord.Instance}", array, inventoryItemRecord, null, Array.Empty<InventoryGrant>(), WeiyangCn115.BuildResult(new WeiyangCn115.CompassResult(0, 2, inventoryItemRecord.Address.Slot)), null, null, null, 0L, null, adventureCheckpoint, null, null, null, null, null, null, null, null, null, null, null, null, null, null, 0) ?? throw new InvalidDataException("Compass consumption or adventure state conflicted")).Replayed)
		{
			return result;
		}
		QuestAdventureState? questAdventureState2 = Restore(character);
		if (questAdventureState2?.Weiyang?.Compass.Instance != inventoryItemRecord.Instance)
		{
			throw new InvalidDataException("Entry receipt belongs to a closed or different run");
		}
		return questAdventureState2;
	}

	public bool Save(CharacterRecord character, AdventureCheckpoint checkpoint)
	{
		return states.Save(character.AccountId, character.Id, checkpoint);
	}

	private static bool Same(InventoryItemRecord a, InventoryItemRecord b)
	{
		if (a.Instance == b.Instance && a.Item == b.Item && a.Address == b.Address && ((ReadOnlySpan<byte>)a.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)b.State) && ((ReadOnlySpan<byte>)a.Sockets.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)b.Sockets) && ((ReadOnlySpan<byte>)a.Auxiliary.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)b.Auxiliary))
		{
			return ((ReadOnlySpan<byte>)(a.Fusion ?? Array.Empty<byte>()).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(b.Fusion ?? Array.Empty<byte>()));
		}
		return false;
	}
}
