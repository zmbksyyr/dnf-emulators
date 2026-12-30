using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115OathSelection(SqliteOathSelectionStore selections, SqliteInventoryStore items, PvfOathSelectionCatalog catalog, Cn115BootstrapOptions options)
{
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

	public uint Current(CharacterRecord character)
	{
		InventoryItemRecord inventoryItemRecord = Worn(character);
		if (character.Level < 115 || (object)inventoryItemRecord == null)
		{
			return 0u;
		}
		uint num = selections.Read(character.AccountId, character.Id, inventoryItemRecord.Item);
		if (!catalog.Allows(inventoryItemRecord.Item, num))
		{
			return catalog.Default(inventoryItemRecord.Item);
		}
		return num;
	}

	private InventoryItemRecord? Worn(CharacterRecord c)
	{
		return items.List(c.AccountId, c.Id).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(3, 49));
	}

	public InventoryUseResult Select(CharacterRecord character, string key, byte[] identity)
	{
		OathSelectionCn115.Request request = OathSelectionCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = items.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		InventoryItemRecord inventoryItemRecord = Worn(character);
		if (character.Level < 115 || (object)inventoryItemRecord == null || inventoryItemRecord.Item != request.Item || !catalog.Allows(inventoryItemRecord.Item, request.Choice))
		{
			throw new InvalidDataException("Selection requires the current owned oath and its PVF big node");
		}
		return selections.Select(character.AccountId, character.Id, inventoryItemRecord, request.Choice, key, identity, OathSelectionCn115.Result(success: true, 0)) ?? throw new InvalidDataException("Oath selection changed concurrently");
	}

	public async Task SendAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		if (connection.Session.AccountId == character.AccountId && connection.Session.SelectedCharacterId == character.Id)
		{
			byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				byte[] array = OathSelectionCn115.Snapshot(Current(character), unresolved);
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 2833, Cn115PacketCipher.Transform(cn115KeyMaterial, 2833, array, encrypt: true)), "CN115 saved oath big-node selection", ct);
			}
		}
	}
}
