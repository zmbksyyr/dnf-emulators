using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115OathSelection(SqliteOathSelectionStore selections, SqliteInventoryStore items, PvfOathSelectionCatalog catalog, Cn115BootstrapOptions options)
{
	private sealed record CachedSnapshot(long CharacterId, long ProjectionRevision, uint Item, byte[] Payload);

	public Func<uint, int>? EquipmentRarity { get; init; }

	private static readonly ConditionalWeakTable<GameConnectionState, CachedSnapshot> LastSnapshot = new();

	private readonly byte[] unresolved = Validate(options.OathSelectionUnresolvedHex);

	private static byte[] Validate(string hex)
	{
		byte[] array = Convert.FromHexString(hex);
		if (array.Length != 11)
		{
			throw new InvalidDataException("CN oath unresolved state must contain eleven bytes");
		}
		return array;
	}

	public static void ResetConnection(GameConnectionState connection)
	{
		LastSnapshot.Remove(connection);
	}

	public uint Current(CharacterRecord character)
	{
		return Current(character, null);
	}

	internal uint Current(CharacterRecord character, IReadOnlyList<InventoryItemRecord>? ownedItems)
	{
		InventoryItemRecord? worn = Worn(character, ownedItems);
		if (character.Level < 115 || worn == null || catalog.Default(worn.Item) == 0)
		{
			return 0u;
		}
		uint direct = selections.Read(character.AccountId, character.Id, worn.Item);
		if (catalog.Allows(worn.Item, direct))
		{
			return direct;
		}
		if (catalog.TryGetGroup(worn.Item, out _, out IReadOnlyList<uint> groupItems))
		{
			for (int i = groupItems.Count - 1; i >= 0; i--)
			{
				uint memberItem = groupItems[i];
				if (memberItem == worn.Item)
				{
					continue;
				}
				uint groupSaved = selections.Read(character.AccountId, character.Id, memberItem);
				if (catalog.Allows(worn.Item, groupSaved))
				{
					return groupSaved;
				}
			}
		}
		return catalog.Default(worn.Item);
	}

	public byte[] ReinforceState(CharacterRecord character)
	{
		return items.ReadOathReinforceState(character.AccountId, character.Id) ?? unresolved;
	}

	public void ApplyStatsState(CharacterRecord character, Span<byte> state)
	{
		ApplyStatsState(character, state, null);
	}

	internal void ApplyStatsState(CharacterRecord character, Span<byte> state, IReadOnlyList<InventoryItemRecord>? ownedItems)
	{
		uint choice = Current(character, ownedItems);
		if (choice == 0)
		{
			if (state.Length == TownSlayerStatsCn115.StateLength)
			{
				state.Slice(TownSlayerStatsCn115.OathStateOffset, TownSlayerStatsCn115.OathStateLength).Clear();
			}
			return;
		}
		byte[] reinforce = ReinforceState(character);
		TownSlayerStatsCn115.WriteOathState(state, choice, reinforce);
	}

	private InventoryItemRecord? Worn(CharacterRecord c, IReadOnlyList<InventoryItemRecord>? ownedItems = null)
	{
		IReadOnlyList<InventoryItemRecord> list = ownedItems ?? items.List(c.AccountId, c.Id);
		return list.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(3, 49));
	}

	public bool HasEquippedOath(CharacterRecord character)
	{
		InventoryItemRecord? equipped = Worn(character);
		return character.Level >= 115 && equipped is not null && catalog.Default(equipped.Item) != 0;
	}

	public bool OwnsOathRequest(CharacterRecord character, uint item)
	{
		if (item == 0 || character.Level < 115 || catalog.Default(item) == 0)
		{
			return false;
		}
		InventoryItemRecord? worn = Worn(character);
		if (worn is null || catalog.Default(worn.Item) == 0)
		{
			return false;
		}
		return worn.Item == item || catalog.SameGroup(worn.Item, item);
	}

	public InventoryUseResult Select(CharacterRecord character, string key, byte[] identity)
	{
		OathSelectionCn115.Request request = OathSelectionCn115.Parse(identity);
		InventoryUseResult? existing = items.FindUse(character.AccountId, character.Id, key, identity);
		if (existing != null)
		{
			return existing;
		}
		InventoryItemRecord? worn = Worn(character);
		if (character.Level < 115
			|| worn == null
			|| catalog.Default(worn.Item) == 0
			|| catalog.Default(request.Item) == 0
			|| !(worn.Item == request.Item || catalog.SameGroup(worn.Item, request.Item))
			|| !catalog.Allows(request.Item, request.Choice)
			|| !catalog.Allows(worn.Item, request.Choice))
		{
			throw new InvalidDataException("Selection requires the current owned oath group and its PVF big node");
		}
		IReadOnlyList<uint>? groupItems = catalog.TryGetGroup(worn.Item, out _, out IReadOnlyList<uint> members) ? members : null;
		return selections.Select(character.AccountId, character.Id, worn, request.Choice, key, identity, OathSelectionCn115.Result(success: true, 0), groupItems, request.Item)
			?? throw new InvalidDataException("Oath selection changed concurrently");
	}

	public async Task SendAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, bool force = false)
	{
		var identity = connection.Session.ReadIdentity();
		if (identity.Account != character.AccountId || identity.Character != character.Id ||
			!connection.Session.Owns(identity) || connection.StreamBroken || connection.Disconnected.IsCancellationRequested)
		{
			return;
		}
		// Without an equipped oath, the unresolved snapshot can provoke an
		// automatic client selection request (2382) on login and every gear move.
		// Do not advertise an oath selection state for an absent oath item.
		IReadOnlyList<InventoryItemRecord> owned = items.List(character.AccountId, character.Id);
		uint item = Worn(character, owned)?.Item ?? 0;
		bool sameCharacter = LastSnapshot.TryGetValue(connection, out CachedSnapshot? previous) &&
			previous.CharacterId == character.Id;
		if (character.Level < 115 || item == 0 || catalog.Default(item) == 0)
		{
			// Preserve an empty baseline so the next equip differs from a login snapshot.
			if (connection.Session.Owns(identity))
				LastSnapshot.AddOrUpdate(connection, new CachedSnapshot(character.Id, 0, 0, []));
			return;
		}
		connection.TrackCharacterProjection();
		byte[]? cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		byte[] array = OathSelectionCn115.Snapshot(Current(character, owned), ReinforceState(character));
		long revision = connection.CharacterProjectionRevision;
		bool changedItem = sameCharacter && previous!.Item != item;
		if (force || !sameCharacter || changedItem ||
			previous!.ProjectionRevision != revision ||
			!previous.Payload.AsSpan().SequenceEqual(array))
		{
			if (!connection.Session.Owns(identity) || connection.StreamBroken || connection.Disconnected.IsCancellationRequested)
			{
				return;
			}
			await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 2833, Cn115PacketCipher.Transform(cn115KeyMaterial, 2833, array, encrypt: true)), "CN115 saved oath big-node selection", ct);
			if (connection.Session.Owns(identity))
			{
				LastSnapshot.AddOrUpdate(connection, new CachedSnapshot(character.Id, revision, item, array));
				if (changedItem && character.Id is > 0 and <= ushort.MaxValue && EquipmentRarity?.Invoke(item) is 4 or 8 &&
					!connection.StreamBroken && !connection.Disconnected.IsCancellationRequested &&
					selections.MarkPerformance(character.AccountId, character.Id, item) && connection.Session.Owns(identity))
				{
					const ushort op = OathSelectionCn115.PerformanceOpCode;
					byte[] body = OathSelectionCn115.Performance((ushort)character.Id, item);
					await connection.Sink.SendAsync(GamePacketCn115.Seal(0, op,
						Cn115PacketCipher.Transform(cn115KeyMaterial, op, body, encrypt: true)), "CN115 first oath equip", ct);
				}
			}
		}
	}
}
