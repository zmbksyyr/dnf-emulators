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

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115TutorialFlagHandler(ITutorialFlagStore characters, ICharacterStore records, Cn115Inventory inventory, Cn115TutorialRewards rewardTable, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 143;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || !connection.Session.AccountId.HasValue || !connection.Session.SelectedCharacterId.HasValue)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length != 29)
		{
			return;
		}
		byte[] body;
		try
		{
			body = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "TUTORIAL", "C143 decode rejected: " + ex.Message, connection.ConnectionId);
			return;
		}
		if (body.Length != 16 || body[0] > 1 || BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1)) > 101 || body[5] > 1 || ((ReadOnlySpan<byte>)body.AsSpan(6)).IndexOfAnyExcept((byte)0) >= 0)
		{
			log.Write(ProtocolLogLevel.Warn, "TUTORIAL", "C143 invalid body=" + Convert.ToHexString(body), connection.ConnectionId);
			return;
		}
		long value = connection.Session.AccountId.Value;
		long value2 = connection.Session.SelectedCharacterId.Value;
		byte b = (byte)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1));
		if (!characters.AddTutorialFlag(value, value2, b) && !characters.TutorialFlags(value, value2).Contains(b))
		{
			log.Write(ProtocolLogLevel.Warn, "TUTORIAL", "Guide was not saved for the selected owner; no acknowledgement", connection.ConnectionId);
			return;
		}
		IReadOnlyList<(short Slot, uint Item, uint Count)> granted = Array.Empty<(short, uint, uint)>();
		if (body[5] != 0 && inventory is not null && rewardTable is not null && records.Find(value, value2) is CharacterRecord record)
		{
			IReadOnlyList<(uint Item, uint Count)> rewards = rewardTable.For(b);
			if (rewards.Count > 0)
			{
				granted = await inventory.GrantTutorialRewardsAsync(connection, record, b, rewards, ct);
			}
		}
		byte[] array = new byte[16]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		await connection.Sink.SendAsync(GamePacketCn115.Seal(Category, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array, encrypt: true)), "CN115 tutorial guide acknowledged", ct);
		string text = $"C143 guide={BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1))} prefix={body[0]} reward={body[5]}";
		if (granted.Count > 0)
		{
			List<string> list = new List<string>();
			foreach ((short Slot, uint Item, uint Count) g in granted)
			{
				list.Add($"slot{g.Slot}:{g.Item}x{g.Count}");
			}
			text = text + " granted=" + string.Join(",", list);
		}
		log.Write(ProtocolLogLevel.Info, "TUTORIAL", text, connection.ConnectionId);
	}
}
