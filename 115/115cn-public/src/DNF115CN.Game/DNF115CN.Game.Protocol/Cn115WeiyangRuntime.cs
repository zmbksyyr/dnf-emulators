using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115WeiyangRuntime(PvfWeiyangCatalog catalog, Func<int, int, int, byte[], Random, QuestAdventureProfile> build, Cn115Inventory inventory, SqliteInventoryStore items, SqliteAdventureStore states, Cn115WeiyangWireOptions wire)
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

	internal static Cn115WeiyangWireOptions ReadWire(string json, JsonSerializerOptions options)
	{
		var wire = JsonSerializer.Deserialize<Cn115WeiyangWireOptions>(json, options)
			?? throw new InvalidDataException("Missing current-client Weiyang wire options");
		// A program-only 1.0.5 overlay leaves operator files untouched. Only the
		// exact stock envelope still needs the gameplay edition's C1783 error code.
		const string stock105 = "43CD642B94B79438499BD64D11BC6287CC681168489828B2EF5CBD8FC138726F";
		return wire.RejectionCode == 105 && Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))) == stock105
			? wire with { RejectionCode = 1 } : wire;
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
		Cn115WeiyangWireOptions cn115WeiyangWireOptions = ReadWire(json, options);
		ValidateEnvelope(envelope, cn115WeiyangWireOptions);
		PvfWeiyangCatalog pvfWeiyangCatalog = new PvfWeiyangCatalog(content.Weiyang);
		PvfWeiyangAdventure pvfWeiyangAdventure = new PvfWeiyangAdventure(content, pvfWeiyangCatalog, envelope);
		Cn115WeiyangRuntime cn115WeiyangRuntime = new Cn115WeiyangRuntime(pvfWeiyangCatalog, pvfWeiyangAdventure.Build, inventory, items, states, cn115WeiyangWireOptions);
		Cn115WeiyangLootOptions cn115WeiyangLootOptions = Cn115WeiyangLootOptions.Load(Path.Combine(Path.GetDirectoryName(wirePath), "weiyang-loot.json"));
        var compassFactory = new Cn115WeiyangApproximateLoot(pvfWeiyangCatalog, new PvfWeiyangRewardCatalog(pvfWeiyangCatalog), new PvfWeiyangCompoundOutcomeCatalog(pvfWeiyangCatalog), cn115WeiyangLootOptions);
        inventory.CompassInitializer = compassFactory.InitializeCompassCore;
        inventory.CompassNormalizer = compassFactory.NormalizeCompassCore;
        if (cn115WeiyangLootOptions.Enabled)
            cn115WeiyangRuntime.Loot = compassFactory.Create(inventory, new PvfWeiyangTreasureDrops(content, pvfWeiyangCatalog).Roll);
		return cn115WeiyangRuntime;
	}

	internal static void ValidateEnvelope(PvfAdventureEnvelope envelope, Cn115WeiyangWireOptions wire)
	{
		(string, int)[] array = new (string, int)[12]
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
				Weiyang = PopulationInfo(inventoryItemRecord, item, pvfWeiyangPopulation)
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
		if (IsDedicatedAdventureSnapshotR1776(savedAdventure.Payload))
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

	internal void ValidatePartyMember(CharacterRecord member, QuestAdventureState run, int size)
	{
		var rule = Rule(run);
		var floor = catalog.Routes[checked((int)run.Weiyang!.Compass.Item)].Floor;
		if (rule.Type != "miang devil palace" || size > (rule.PartyLimit ?? 4) ||
			member.Level < rule.MinimumLevel || inventory.OddPower(member) < floor.RequiredOddPower)
			throw new InvalidDataException("Weiyang ticket, party size, level or odd power mismatch");
	}

	public QuestAdventureState Begin(CharacterRecord character, QuestAdventureState prepared, SpecialDungeonOwner[]? guests = null)
	{
		InventoryItemRecord inventoryItemRecord = prepared.Weiyang?.Compass ?? throw new InvalidDataException("Missing prepared compass");
		QuestAdventureState? questAdventureState = null;
		try
		{
			questAdventureState = Restore(character);
		}
		catch (Exception ex) when (ex is InvalidDataException or JsonException or FormatException or InvalidOperationException)
		{
			// Unreadable or corrupted snapshot: handle via stale reclamation below.
		}
		if (questAdventureState != null)
		{
			if (guests == null && questAdventureState.Weiyang!.Compass.Instance == inventoryItemRecord.Instance)
			{
				return questAdventureState;
			}
			if (questAdventureState.Clear && questAdventureState.Settled)
			{
				states.RejectPaidDungeonR159(character.AccountId, character.Id, questAdventureState.RunId);
			}
			else
			{
				throw new InvalidDataException("Another adventure is still active");
			}
		}
		DateTimeOffset now = DateTimeOffset.UtcNow;
		TryReclaimStaleAdventure(character.AccountId, character.Id, now, allowSettledWeiyang: false);
		if (guests != null)
		{
			foreach (SpecialDungeonOwner guest in guests)
			{
				TryReclaimStaleAdventure(guest.Account, guest.Character, now, allowSettledWeiyang: true);
			}
		}
		byte[] array = new byte[12 + inventoryItemRecord.State.Length];
		BinaryPrimitives.WriteInt64LittleEndian(array, inventoryItemRecord.Instance);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), inventoryItemRecord.Item);
		inventoryItemRecord.State.CopyTo(array, 12);
		AdventureCheckpoint adventureCheckpoint = prepared.Checkpoint() with { EntryGuests = guests };
		if (adventureCheckpoint.ExpectedRevision != -1)
		{
			throw new InvalidDataException("New entry must have no committed revision");
		}
		QuestAdventureState result = QuestAdventureState.Restore(new SavedAdventure(adventureCheckpoint.RunId, 0L, adventureCheckpoint.Payload, Closed: false));
		if (!(items.UseOnce(character.AccountId, character.Id, $"weiyang-entry:{inventoryItemRecord.Instance}", array, inventoryItemRecord, null, Array.Empty<InventoryGrant>(), WeiyangCn115.BuildResult(new WeiyangCn115.CompassResult(0, 2, inventoryItemRecord.Address.Slot)), null, null, null, 0L, null, adventureCheckpoint, null, null, null, null, null, null, null, null, null, null, null, null, null, null, 0) ?? throw new InvalidDataException("Compass consumption or adventure state conflicted")).Replayed)
		{
			return result;
		}
		if (guests != null) throw new InvalidDataException("Party entry receipt already used");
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

	private void TryReclaimStaleAdventure(long account, long characterId, DateTimeOffset now, bool allowSettledWeiyang)
	{
		SavedAdventure? staleSaved = states.Find(account, characterId);
		if (staleSaved == null || staleSaved.Closed)
		{
			return;
		}
		if (IsReclaimableStaleAdventure(account, characterId, staleSaved, now, allowSettledWeiyang))
		{
			states.RejectPaidDungeonR159(account, characterId, staleSaved.RunId);
			return;
		}
		throw new InvalidDataException($"Active unsettled adventure blocks Weiyang entry (run={staleSaved.RunId}, char={characterId}; finish/abandon it or use #unlock)");
	}

	private bool IsReclaimableStaleAdventure(long account, long characterId, SavedAdventure saved, DateTimeOffset now, bool allowSettledWeiyang)
	{
		if (IsSettledStalePaidParadoxSnapshot(saved.Payload))
		{
			return true;
		}
		if (QuestAdventureState.IsTunerR167(saved.Payload))
		{
			QuestAdventureState.Cn110TunerIdentityR167 identity;
			try
			{
				identity = QuestAdventureState.InspectTunerR167(saved.Payload);
			}
			catch (InvalidDataException)
			{
				return false;
			}
			if (identity.Account != account || identity.Character != characterId)
			{
				return false;
			}
			IReadOnlyList<SqliteAdventureStore.TunerSavedR167> rows = states.FindTunerR167(saved.RunId);
			if (rows.Count == 0)
			{
				return false;
			}
			bool allOpenSettled = true;
			bool allOpenExpired = true;
			foreach (SqliteAdventureStore.TunerSavedR167 row in rows)
			{
				if (row.Saved.Closed)
				{
					continue;
				}
				if (!QuestAdventureState.IsTunerR167(row.Saved.Payload))
				{
					return false;
				}
				QuestAdventureState.Cn110TunerIdentityR167 rowIdentity;
				try
				{
					rowIdentity = QuestAdventureState.InspectTunerR167(row.Saved.Payload);
				}
				catch (InvalidDataException)
				{
					return false;
				}
				if (!Cn115QuestAdventure.IsSettledTunerPayload(row.Saved.Payload, row.Account, row.Character))
				{
					allOpenSettled = false;
				}
				if (rowIdentity.TouchedAt is not DateTimeOffset touched ||
					now - touched <= Cn115QuestAdventure.TunerRecoveryWindowR129)
				{
					allOpenExpired = false;
				}
			}
			return allOpenSettled || allOpenExpired;
		}
		try
		{
			using JsonDocument outer = JsonDocument.Parse(saved.Payload);
			JsonElement root = outer.RootElement;
			if (root.ValueKind != JsonValueKind.Object ||
				!root.TryGetProperty("Version", out JsonElement versionEl) || versionEl.GetInt32() != 1)
			{
				return false;
			}
			if (!root.TryGetProperty("Kind", out JsonElement kindEl))
			{
				if (!root.TryGetProperty("RunId", out JsonElement runIdEl) || runIdEl.ValueKind != JsonValueKind.String ||
					!string.Equals(runIdEl.GetString(), saved.RunId, StringComparison.Ordinal) ||
					!root.TryGetProperty("Weiyang", out JsonElement weiyangEl) || weiyangEl.ValueKind != JsonValueKind.Object ||
					!root.TryGetProperty("Profile", out JsonElement profileEl) || profileEl.ValueKind != JsonValueKind.Object)
				{
					return false;
				}
				if (allowSettledWeiyang &&
					root.TryGetProperty("Clear", out JsonElement wClearEl) && wClearEl.ValueKind == JsonValueKind.True &&
					root.TryGetProperty("Settled", out JsonElement wSettledEl) && wSettledEl.ValueKind == JsonValueKind.True)
				{
					return true;
				}
				if (root.TryGetProperty("TouchedUnixMilliseconds", out JsonElement wTouchedEl) &&
					wTouchedEl.ValueKind == JsonValueKind.Number &&
					wTouchedEl.TryGetInt64(out long wTouchedMs) &&
					now - DateTimeOffset.FromUnixTimeMilliseconds(wTouchedMs) > Cn115QuestAdventure.TunerRecoveryWindowR129)
				{
					return true;
				}
				try
				{
					_ = QuestAdventureState.Restore(saved);
				}
				catch (Exception ex) when (ex is InvalidDataException or JsonException or FormatException or InvalidOperationException)
				{
					return true;
				}
				return false;
			}
			if (!root.TryGetProperty("Account", out JsonElement accountEl) || accountEl.GetInt64() != account ||
				!root.TryGetProperty("Character", out JsonElement charEl) || charEl.GetInt64() != characterId)
			{
				return false;
			}
			string? kind = kindEl.GetString();
			if (kind == "cn110-paid-r159")
			{
				if (root.TryGetProperty("Clear", out JsonElement clearEl) && clearEl.ValueKind == JsonValueKind.True &&
					root.TryGetProperty("Settled", out JsonElement settledEl) && settledEl.ValueKind == JsonValueKind.True)
				{
					return true;
				}
				if (root.TryGetProperty("TouchedUnixMilliseconds", out JsonElement pTouchedEl) &&
					pTouchedEl.ValueKind == JsonValueKind.Number &&
					pTouchedEl.TryGetInt64(out long pTouchedMs) &&
					now - DateTimeOffset.FromUnixTimeMilliseconds(pTouchedMs) > Cn115QuestAdventure.TunerRecoveryWindowR129)
				{
					return true;
				}
				return false;
			}
			if (kind is not ("cn110-story-solo-r319" or "cn110-ordinary-solo-r302" or
				"cn110-boost-up-r246" or "cn110-tournament-r254" or "cn110-ordinary-party-r175"))
			{
				return false;
			}
			if (!root.TryGetProperty("State", out JsonElement stateEl) || stateEl.ValueKind != JsonValueKind.String)
			{
				return false;
			}
			byte[] innerBytes = stateEl.GetBytesFromBase64();
			using JsonDocument inner = JsonDocument.Parse(innerBytes);
			JsonElement s = inner.RootElement;
			return s.TryGetProperty("Account", out JsonElement sAcc) && sAcc.GetInt64() == account &&
				s.TryGetProperty("Character", out JsonElement sChar) && sChar.GetInt64() == characterId;
		}
		catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
		{
			return false;
		}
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
