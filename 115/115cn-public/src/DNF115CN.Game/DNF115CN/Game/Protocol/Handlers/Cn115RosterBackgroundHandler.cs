using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115RosterBackgroundHandler(Cn115RosterBackgrounds backgrounds, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 1725;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.RosterReady)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length != 29)
		{
			return;
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
		ushort? rosterBackgroundSequence = connection.RosterBackgroundSequence;
		if (rosterBackgroundSequence.HasValue)
		{
			ushort valueOrDefault2 = rosterBackgroundSequence.GetValueOrDefault();
			if ((ushort)(num - valueOrDefault2) >= 32768)
			{
				return;
			}
		}
		try
		{
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
			if (num == connection.RosterBackgroundSequence)
			{
				byte[] rosterBackgroundRequest = connection.RosterBackgroundRequest;
				if (rosterBackgroundRequest == null || !((ReadOnlySpan<byte>)rosterBackgroundRequest.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array))
				{
					return;
				}
			}
			else
			{
                _ = Cn110AccountUnlockWireReplayR145.RosterBackgroundSelection(valueOrDefault, num, array);
				backgrounds.Select(valueOrDefault, RosterBackgroundCn115.Parse(array));
				connection.RosterBackgroundSequence = num;
				connection.RosterBackgroundRequest = array;
			}
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is InvalidOperationException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "ROSTER-BG", "Background selection rejected: " + ex.Message, connection.ConnectionId);
		}
		await backgrounds.SendSnapshotAsync(connection, ct);
	}
}
