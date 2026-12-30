using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Framing;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115SynopsisReadHandler(SqliteSynopsisStore store, PvfSynopsisCatalog catalog, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 2079;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 21 || connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		GameHeaderC2S gameHeaderC2S = GameHeaderC2S.Parse(frame.Span);
		if (gameHeaderC2S.Category == Category && gameHeaderC2S.OpCode == OpCode && gameHeaderC2S.Length == frame.Length)
		{
			int id = SynopsisCn115.ReadId(Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false));
			if (catalog.Quests.TryGetValue(id, out var quest) && store.MarkRead(valueOrDefault, valueOrDefault2, id))
			{
				await SendSnapshotAsync(connection, valueOrDefault, valueOrDefault2, ct);
				log.Write(ProtocolLogLevel.Info, "SYNOPSIS", $"Saved synopsis={id} quest={quest}; restored read set N2310", connection.ConnectionId);
			}
		}
	}

	public Task SendSnapshotAsync(GameConnectionState connection, long account, long character, CancellationToken ct)
	{
		int[] array = store.Read(account, character).Where(catalog.Quests.ContainsKey).ToArray();
		byte[] array2 = SynopsisCn115.Snapshot(array);
		return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 2310, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 2310, array2, encrypt: true)), $"CN115 synopsis read set count={array.Length}", ct);
	}
}
