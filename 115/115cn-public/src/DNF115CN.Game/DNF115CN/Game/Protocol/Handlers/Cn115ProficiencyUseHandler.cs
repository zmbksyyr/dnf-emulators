// 改编自高木《插件管理器》1.4.0 随附修复，来源与使用范围见 1229-来源.md。
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;
namespace DNF115CN.Game.Protocol.Handlers;
/// <summary>
/// CN115 Category 1 OpCode 30: consume [honorExpUp] proficiency capsules.
/// Request body (16 bytes): slot (i16 @0), count (u8 @2), remaining bytes zero.
/// Response body (16 bytes): success flag @0, slot (i16 @1), constant 0x1A @3.
/// </summary>
public sealed class Cn115ProficiencyUseHandler(ICharacterStore characters, SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115Progression progression, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;
	public ushort OpCode => 30;
	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length != 29)
		{
			return;
		}
		byte[] material = connection.Cn115KeyMaterial;
		if (material == null || material.Length != 334)
		{
			return;
		}
		long? accountValue = connection.Session.AccountId;
		long? characterValue = connection.Session.SelectedCharacterId;
		if (!accountValue.HasValue || !characterValue.HasValue)
		{
			return;
		}
		long account = accountValue.GetValueOrDefault();
		long characterId = characterValue.GetValueOrDefault();
		CharacterRecord character = characters.Find(account, characterId);
		if (character == null)
		{
			return;
		}
		LogicalSession.IdentityStamp identity = connection.Session.ReadIdentity();
		if (!connection.Session.Owns(identity) || identity.Account != account || identity.Character != characterId)
		{
			return;
		}
		byte[] body = new byte[16];
		Cn115PacketCipher.Transform(material, OpCode, frame.Span.Slice(13), encrypt: false).CopyTo(body, 0);
		byte[] response = new byte[16];
		bool successful = false;
		try
		{
			short slot = BinaryPrimitives.ReadInt16LittleEndian(body);
			byte count = body[2];
			if (slot < 0 || count == 0 || body.AsSpan(3).IndexOfAnyExcept((byte)0) >= 0)
			{
				throw new InvalidDataException("Unverified C30 proficiency request layout");
			}
			string key = Cn110ConsumableWireReplayR134.Key(account, characterId, "proficiency-use", BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), body);
			InventoryUseResult? cached = store.FindUse(account, characterId, key, body);
			if (cached != null)
			{
				response = cached.Response;
			}
			else
			{
				InventoryItemRecord source = inventory.Items(character).SingleOrDefault(row => row.Address.Space == 0 && row.Address.Slot == slot)
					?? throw new InvalidDataException("Proficiency capsule source mismatch");
				PvfContentRecord definition = delivery.Stackable(source.Item)
					?? throw new InvalidDataException("Proficiency capsule configuration missing");
				JsonElement[] values = Cn110ConsumableCompatibility.Values(definition, "[increase status type]")
					?? throw new InvalidDataException("Item has no increase status effect");
				if (values.Length != 2 || values[0].ValueKind != JsonValueKind.String || values[0].GetString() != "[honorExpUp]" ||
					values[1].ValueKind != JsonValueKind.Number || !values[1].TryGetInt64(out long perUse) || perUse <= 0)
				{
					throw new InvalidDataException("Item is not a proficiency capsule");
				}
				var rule = PvfStackableInventoryRules.Read(definition);
				if (source.State.Length != 212 || Cn110InventorySortLocks.Locked(source.State)
					|| Cn115ItemExpiration.IsExpired(source.State, rule.ExpirationLocal, DateTimeOffset.UtcNow, inventory.ItemsNeverExpire))
				{
					throw new InvalidDataException("Invalid proficiency capsule state");
				}
				uint stack = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
				if (stack == 0 || count > stack)
				{
					throw new InvalidDataException("Invalid proficiency capsule stack");
				}
				byte[]? remaining = null;
				if (count < stack)
				{
					remaining = source.State.ToArray();
					BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), stack - count);
				}
				CharacterProficiencyRecord? proficiency = store.FindProficiency(account, characterId);
				int oldLevel = proficiency?.Level ?? 1;
				long oldExperience = proficiency?.Experience ?? 0L;
				(int newLevel, long newExperience) = Cn115ProficiencyLeveling.Apply(oldLevel, oldExperience, checked(perUse * count));
				if (oldLevel == newLevel && oldExperience == newExperience)
					throw new InvalidDataException("Proficiency already at maximum");
				// C30 acknowledges the whole batch, not a partial count. Reject it if
				// even one fewer capsule would already have reached the same cap.
				if (count > 1 && newLevel == Cn115ProficiencyLeveling.MaxLevel &&
					newExperience == Cn115ProficiencyLeveling.MaxLevelExperience &&
					Cn115ProficiencyLeveling.Apply(oldLevel, oldExperience, checked(perUse * (count - 1))) == (newLevel, newExperience))
					throw new InvalidDataException("Proficiency batch exceeds the remaining capacity");
				response = BuildSuccess(slot);
				InventoryUseResult result = store.UseOnce(account, characterId, key, body, source, remaining, Array.Empty<InventoryGrant>(), response,
					proficiency: new CharacterProficiencyChange(proficiency == null ? -1 : oldLevel, oldExperience, newLevel, newExperience))
					?? throw new InvalidDataException("Proficiency capsule inventory or proficiency conflict");
				response = result.Response;
				log.Write(ProtocolLogLevel.Info, "PROFICIENCY", $"C30 character={characterId} slot={slot} count={count} item={source.Item} level={oldLevel}->{newLevel} exp={oldExperience}->{newExperience}", connection.ConnectionId);
			}
			successful = response.Length >= 1 && response[0] == 1;
		}
		catch (Exception ex) when (ex is InvalidDataException || ex is OverflowException || ex is ArgumentException || ex is SqliteException)
		{
			log.Write(ProtocolLogLevel.Warn, "PROFICIENCY", "C30 not consumed: " + ex.Message, connection.ConnectionId);
			response = new byte[16];
		}
		if (!connection.Session.Owns(identity))
		{
			return;
		}
		byte[] encrypted = new byte[16];
		Cn115PacketCipher.Transform(material, OpCode, response, encrypt: true).CopyTo(encrypted, 0);
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 30, encrypted), "CN115 proficiency result", ct);
		if (!successful || !connection.Session.Owns(identity))
		{
			return;
		}
		await connection.Sink.SendAsync(progression.BuildExperienceFrame(connection, character), "CN115 persisted proficiency", ct);
		if (connection.Session.Owns(identity)) await inventory.SendBagsAsync(connection, character, ct);
	}
	private static byte[] BuildSuccess(short slot)
	{
		byte[] array = new byte[16];
		array[0] = 1;
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(1), slot);
		array[3] = 0x1A;
		return array;
	}
}
