using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Framing;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115UiGuideHandler(SqliteUiGuideStore store, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 495;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length == 21 && connection.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = connection.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = connection.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
					{
						GameHeaderC2S gameHeaderC2S = GameHeaderC2S.Parse(frame.Span);
						if (gameHeaderC2S.Category != Category || gameHeaderC2S.OpCode != OpCode || gameHeaderC2S.Length != frame.Length)
						{
							return Task.CompletedTask;
						}
						try
						{
							byte b = UiGuideCn115.ParseCompleted(Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false));
							if (store.Complete(valueOrDefault, valueOrDefault2, b))
							{
								log.Write(ProtocolLogLevel.Info, "UI-GUIDE", $"Saved completed guide={b} character={valueOrDefault2}", connection.ConnectionId);
							}
						}
						catch (InvalidDataException ex)
						{
							log.Write(ProtocolLogLevel.Warn, "UI-GUIDE", ex.Message, connection.ConnectionId);
						}
						return Task.CompletedTask;
					}
				}
			}
		}
		return Task.CompletedTask;
	}
}
