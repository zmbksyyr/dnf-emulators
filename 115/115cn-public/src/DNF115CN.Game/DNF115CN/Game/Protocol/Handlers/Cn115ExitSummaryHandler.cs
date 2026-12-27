using System;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Framing;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115ExitSummaryHandler(Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly byte[] reply = ExitSummaryCn115.Success(Convert.FromHexString(options.ExitSummaryStatisticsHex));

	public byte Category => 1;

	public ushort OpCode => 2286;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 13 || !connection.Session.AccountId.HasValue || connection.Session.State < SessionState.Authenticated)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
		{
			GameHeaderC2S gameHeaderC2S = GameHeaderC2S.Parse(frame.Span);
			if (gameHeaderC2S.Category == Category && gameHeaderC2S.OpCode == OpCode && gameHeaderC2S.Length == frame.Length)
			{
				await connection.Sink.SendAsync(GamePacketCn115.Seal(Category, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, reply, encrypt: true)), "CN115 exit dialog statistics", ct);
				log.Write(ProtocolLogLevel.Info, "EXIT", "Exit dialog statistics sent; awaiting the client's exit choice", connection.ConnectionId);
			}
		}
	}
}
