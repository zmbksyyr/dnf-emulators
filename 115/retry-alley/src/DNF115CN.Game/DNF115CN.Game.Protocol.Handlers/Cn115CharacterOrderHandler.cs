using System;
using System.Buffers.Binary;
using System.Data.Common;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115CharacterOrderHandler(ICharacterOrderStore store, Func<long, int> capacityFor, IProtocolLog log) : IGameMessageHandler
{
	public Cn115CharacterOrderHandler(ICharacterOrderStore store, int capacity, IProtocolLog log)
		: this(store, _ => capacity, log) { }

	public byte Category => 1;

	public ushort OpCode => 295;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || connection.Session.State != SessionState.RosterReady || connection.Session.SelectedCharacterId.HasValue || connection.ReturnRosterPending)
		{
			return;
		}
		bool flag = false;
		try
		{
			if (frame.Length != 29)
			{
				throw new InvalidDataException("Invalid character order frame length");
			}
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
			CharacterOrderCn115.Request request = CharacterOrderCn115.Parse(array);
			ushort num = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			if (connection.CharacterOrderRequests.TryGetValue(num, out (byte[], bool) value))
			{
				flag = ((ReadOnlySpan<byte>)value.Item1.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array) && value.Item2;
			}
			else
			{
				flag = store.ChangeOrder(valueOrDefault, new CharacterOrderChange(request.Swap, request.Before, new CharacterPosition(request.SourceFixed, request.Source), new CharacterPosition(request.TargetFixed, request.Target)), capacityFor(valueOrDefault));
				connection.CharacterOrderRequests[num] = (array, flag);
				log.Write(flag ? ProtocolLogLevel.Info : ProtocolLogLevel.Warn, "ROSTER", $"C295 seq={num} swap={request.Swap} before={request.Before} from={request.SourceFixed}:{request.Source} to={request.TargetFixed}:{request.Target} saved={flag}", connection.ConnectionId);
			}
		}
		catch (Exception ex) when (((ex is ArgumentException || ex is InvalidDataException || ex is DbException || ex is InvalidOperationException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Error, "ROSTER", "Character order not saved: " + ex.GetType().Name, connection.ConnectionId);
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, CharacterOrderCn115.Reply(flag), encrypt: true)), "CN115 character order result", ct);
	}
}
