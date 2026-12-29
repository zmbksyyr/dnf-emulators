using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115SkinSlotHandler(ICharacterStore characters, Cn115SkinSlots slots, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 857;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (ct.IsCancellationRequested || frame.Length != 29 || frame.Span[0] != Category
			|| BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1)) != OpCode
			|| BinaryPrimitives.ReadUInt32LittleEndian(frame.Span.Slice(3)) != frame.Length)
		{
			return;
		}
		if (c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		var selection = Cn115TitleSync.CaptureSelection(c);
		string? token = c.Session.Token;
		bool Current() => !ct.IsCancellationRequested
			&& ReferenceEquals(c.Cn115KeyMaterial, cn115KeyMaterial) && c.Session.Token == token
			&& Cn115TitleSync.IsCurrentSelection(c, valueOrDefault, valueOrDefault2, selection);
		if (!Current()) return;
		CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)characterRecord != null && Current())
		{
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
			try
			{
				SkinSlotCn115.Parse(array);
			}
			catch (InvalidDataException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "SKIN-SLOT", "Invalid C857: " + ex.Message, c.ConnectionId);
				return;
			}
			await slots.UseAsync(c, characterRecord, array, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), directWindow: true, ct, Current);
		}
	}
}
