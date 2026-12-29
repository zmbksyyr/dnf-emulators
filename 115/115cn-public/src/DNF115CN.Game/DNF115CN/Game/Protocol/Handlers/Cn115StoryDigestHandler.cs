using System;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Framing;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115StoryDigestHandler(SqliteStoryDigestStore store, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 1438;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length == 13 && connection.Session.State == SessionState.CharacterSelected)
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
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && connection.QuestTownId.HasValue && connection.QuestAdventure == null && !connection.QuestDungeonMenu && (!connection.DungeonSelectionCharacterId.HasValue || connection.TutorialReturnSent))
					{
						GameHeaderC2S gameHeaderC2S = GameHeaderC2S.Parse(frame.Span);
						if (gameHeaderC2S.Category != Category || gameHeaderC2S.OpCode != OpCode || gameHeaderC2S.Length != frame.Length)
						{
							return Task.CompletedTask;
						}
						var owner = connection.Session.ReadIdentity();
						if (owner.Account != valueOrDefault || owner.Character != valueOrDefault2 || !connection.Session.Owns(owner))
							return Task.CompletedTask;
						uint? num = store.Accept(valueOrDefault, valueOrDefault2);
						if (num.HasValue)
						{
							uint valueOrDefault3 = num.GetValueOrDefault();
							log.Write(ProtocolLogLevel.Info, "STORY-DIGEST", $"Accepted playback; saved level={valueOrDefault3}", connection.ConnectionId);
							return Cn110ClientPreferences.SendAsync(connection, owner, 0, StoryDigestCn115.Notification,
								StoryDigestCn115.Snapshot(valueOrDefault3), false, ct);
						}
						return Task.CompletedTask;
					}
				}
			}
		}
		return Task.CompletedTask;
	}

	public uint Read(long account, long character)
	{
		return store.Read(account, character);
	}

	public static Task SendSnapshotAsync(GameConnectionState connection, uint level, CancellationToken ct)
	{
		return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 1370, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 1370, StoryDigestCn115.Snapshot(level), encrypt: true)), $"CN115 saved story digest level={level}", ct);
	}
}
