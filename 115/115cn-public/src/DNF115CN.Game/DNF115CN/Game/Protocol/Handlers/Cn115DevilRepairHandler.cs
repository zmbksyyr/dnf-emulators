using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115DevilRepairHandler(ICharacterStore characters, SqliteInventoryStore store, Cn115Inventory inventory, Cn115DevilContracts contracts, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 23;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long account = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		CharacterRecord character = characters.Find(account, valueOrDefault);
		if ((object)character == null)
		{
			return;
		}
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length != 29)
		{
			return;
		}
		LogicalSession.IdentityStamp stamp = c.Session.ReadIdentity();
		if (stamp.Account != character.AccountId || stamp.Character != character.Id || !c.Session.Owns(stamp))
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 23, frame.Span.Slice(13), encrypt: false);
		array.AsSpan(11).Clear();
		ushort sequenceR360 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
		string key = Cn110EquipmentUtilityWireReplayR360.DevilRepair(account, valueOrDefault, sequenceR360, array);
		checked
		{
			byte[] array2;
			try
			{
				InventoryUseResult inventoryUseResult = store.FindUse(account, valueOrDefault, key, array);
				if ((object)inventoryUseResult != null)
				{
					array2 = inventoryUseResult.Response;
				}
				else
				{
					if (!DevilRepairCn115.IsAutomatic(array))
					{
						throw new InvalidDataException("Not an automatic contract repair");
					}
					EquipmentReplacement[] array3 = (from i in inventory.Items(character).Where((InventoryItemRecord i) =>
						{
							if (i.Address.Space == 3)
							{
								short slot = i.Address.Slot;
								if (slot >= 12)
								{
									return slot <= 25;
								}
								return false;
							}
							return false;
						})
						select (Item: i, Rule: inventory.Rule(i.Item))).Where(((InventoryItemRecord Item, PvfEquipmentRules.Rule Rule) p) =>
					{
						PvfEquipmentRules.Rule item = p.Rule;
						return (object)item != null && item.Durability > 0 && p.Item.State.Length == 212 && BinaryPrimitives.ReadUInt16LittleEndian(p.Item.State.AsSpan(11)) < (ushort)item.Durability.Value;
					}).Select(((InventoryItemRecord Item, PvfEquipmentRules.Rule Rule) p) =>
					{
						byte[] array4 = p.Item.State.ToArray();
						BinaryPrimitives.WriteUInt16LittleEndian(array4.AsSpan(11), (ushort)p.Rule.Durability.Value);
						return new EquipmentReplacement(p.Item, array4);
					}).ToArray();
					if (array3.Length == 0)
					{
						throw new InvalidDataException("No damaged equipment requires repair");
					}
					DevilContractUse devilContractUse = contracts.PlanUse(account, valueOrDefault, 6) ?? throw new InvalidDataException("Auto repair inactive or daily limit reached");
					uint num = (uint)store.Gold(account, valueOrDefault);
					array2 = DevilRepairCn115.Success(num);
					if (!c.Session.Owns(stamp))
					{
						return;
					}
					SqliteInventoryStore sqliteInventoryStore = store;
					EquipmentMaterialConsumption[] materials = Array.Empty<EquipmentMaterialConsumption>();
					EquipmentSharedConsumption[] shared = Array.Empty<EquipmentSharedConsumption>();
					byte[] response = array2;
					IReadOnlyList<EquipmentReplacement> replacements = array3;
					DevilContractUse devilUse = devilContractUse;
					array2 = (sqliteInventoryStore.EnhanceOnce(account, valueOrDefault, key, array, null, null, materials, num, 0u, shared, response, null, null, null, replacements, null, null, null, null, null, null, null, returnDestroyedFusion: false, devilUse, null, null, null, null, null, null, null, 24) ?? throw new InvalidDataException("Repair inventory or service changed")).Response;
				}
			}
			catch (Exception ex) when ((ex is ArgumentException || ex is InvalidDataException || ex is OverflowException || ex is SqliteException) ? true : false)
			{
				log.Write(ProtocolLogLevel.Warn, "DEVIL", $"Repair rejected character={valueOrDefault}: {ex.Message}", c.ConnectionId);
				array2 = DevilRepairCn115.Failure();
			}
			if (!c.Session.Owns(stamp))
			{
				return;
			}
			await c.Sink.SendAsync(GamePacketCn115.Seal(1, 23, Cn115PacketCipher.Transform(cn115KeyMaterial, 23, array2, encrypt: true)), "CN115 contract repair", ct);
			if (!c.Session.Owns(stamp))
			{
				return;
			}
			await inventory.SendBagsAsync(c, character, ct);
			if (c.Session.Owns(stamp))
			{
				await inventory.RefreshAsync(c, character, ct);
				if (c.Session.Owns(stamp))
				{
					await contracts.SendAsync(c, account, ct);
				}
			}
		}
	}
}
