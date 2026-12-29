using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115DevilStaminaHandler(SqliteInventoryStore store, Cn115DevilContracts contracts) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 9;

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
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length != 29)
		{
			return;
		}
		byte[] subArray = Cn115PacketCipher.Transform(cn115KeyMaterial, 9, frame.Span.Slice(13), encrypt: false)[..2];
		ushort sequenceR360 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
		string key = Cn110EquipmentUtilityWireReplayR360.DevilStamina(account, valueOrDefault, sequenceR360, subArray);
		byte[] array = new byte[16]
		{
			0, 10, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		if (BinaryPrimitives.ReadUInt16LittleEndian(subArray) <= 1 && c.QuestAdventure == null)
		{
			InventoryUseResult inventoryUseResult = store.FindUse(account, valueOrDefault, key, subArray);
			if ((object)inventoryUseResult != null)
			{
				array = inventoryUseResult.Response;
			}
			else
			{
				DevilContractUse devilContractUse = contracts.PlanUse(account, valueOrDefault, 5);
				if ((object)devilContractUse != null)
				{
					uint num = checked((uint)store.Gold(account, valueOrDefault));
					byte[] array2 = new byte[16]
					{
						1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
						0, 0, 0, 0, 0, 0
					};
					BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(1), num);
					SqliteInventoryStore sqliteInventoryStore = store;
					EquipmentMaterialConsumption[] materials = Array.Empty<EquipmentMaterialConsumption>();
					EquipmentSharedConsumption[] shared = Array.Empty<EquipmentSharedConsumption>();
					DevilContractUse devilUse = devilContractUse;
					InventoryUseResult inventoryUseResult2 = sqliteInventoryStore.EnhanceOnce(account, valueOrDefault, key, subArray, null, null, materials, num, 0u, shared, array2, null, null, null, null, null, null, null, null, null, null, null, returnDestroyedFusion: false, devilUse);
					if ((object)inventoryUseResult2 != null)
					{
						array = inventoryUseResult2.Response;
					}
				}
			}
		}
		await c.Sink.SendAsync(GamePacketCn115.Seal(1, 9, Cn115PacketCipher.Transform(cn115KeyMaterial, 9, array, encrypt: true)), "CN115 free stamina service", ct);
		await contracts.SendAsync(c, account, ct);
	}
}
