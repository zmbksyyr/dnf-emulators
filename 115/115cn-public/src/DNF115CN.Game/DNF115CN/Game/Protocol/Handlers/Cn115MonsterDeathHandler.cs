using System;
using System.Buffers.Binary;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115MonsterDeathHandler : IGameMessageHandler
{
	private readonly ICharacterStore _characters;

	private readonly Cn115BootstrapOptions _options;

	private readonly IProtocolLog _log;

	private readonly Cn115Progression? _progression;

	private readonly PvfTutorialCatalog? _tutorial;

	private readonly Cn115RaidPreparation? _raidPreparation;

	private readonly byte[] _trailer;

	public byte Category => 1;

	public ushort OpCode => 39;

	public Cn115MonsterDeathHandler(ICharacterStore characters, Cn115BootstrapOptions options, IProtocolLog log, Cn115Progression? progression = null, PvfTutorialCatalog? tutorial = null, Cn115RaidPreparation? raidPreparation = null)
	{
		_characters = characters;
		_options = options;
		_log = log;
		_progression = progression;
		_tutorial = tutorial;
		_raidPreparation = raidPreparation;
		_trailer = Convert.FromHexString(options.MonsterDeathTrailerHex);
		if (options.MonsterDeathEnabled && (!options.LoadingReplyEnabled || _trailer.Length != 5))
		{
			throw new ArgumentException("Invalid monster death trial configuration");
		}
		if (options.TutorialRoomsEnabled && Convert.FromHexString(options.TutorialClearBodyHex).Length != 16)
		{
			throw new ArgumentException("Invalid tutorial clear body");
		}
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (_raidPreparation != null && await _raidPreparation.HandleDiregieMonsterDeathAsync(connection, frame, ct))
		{
			return;
		}
		long? accountId;
		if (_options.MonsterDeathEnabled && connection.LoadingReplySent && frame.Length >= 21 && frame.Length <= 525 && (frame.Length - 13) % 8 == 0 && connection.Session.State == SessionState.CharacterSelected)
		{
			accountId = connection.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = connection.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					if (connection.DungeonSelectionCharacterId == valueOrDefault2)
					{
						byte[] keys = connection.Cn115KeyMaterial;
						if (keys != null && keys.Length == 334)
						{
							CharacterRecord characterRecord = _characters.Find(valueOrDefault, valueOrDefault2);
							if ((object)characterRecord != null && characterRecord.Level == 1)
							{
								byte[] array = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
								ushort monster = BinaryPrimitives.ReadUInt16LittleEndian(array);
								ushort source = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(4));
								ushort sourceFlags = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(6));
								PvfTutorialCatalog.Room room = _tutorial?.RoomAt(connection.TutorialDungeonId, connection.SceneRoomIndex);
								bool flag = _options.TutorialAssistedDeathsEnabled && _options.TutorialRoomsEnabled;
								bool num = source == valueOrDefault2 || (flag && (connection.NonBlockingSceneEntities.Contains(source) || (source == _options.TutorialUnattributedSourceId && ((object)room != null || connection.NonBlockingSceneEntities.Count != 0))));
								bool flag2 = connection.NonBlockingSceneEntities.Contains(monster);
								bool flag3 = flag2 && (object)room != null && connection.SceneMonsterIds.Order().Take(room.Monsters.Count).Contains(monster);
								if (!num || !connection.SceneMonsterIds.Contains(monster) || (flag2 && !flag3))
								{
									_log.Write(ProtocolLogLevel.Warn, "COMBAT", $"Rejected death room={connection.SceneRoomIndex} monster={monster} source={source} flags={sourceFlags} selected={valueOrDefault2}; known={connection.SceneMonsterIds.Contains(monster)}", connection.ConnectionId);
									return;
								}
								bool first = connection.DeadSceneMonsterIds.Add(monster);
								if (_progression != null && !flag2)
								{
									await _progression.MonsterAsync(connection, monster, ct).ConfigureAwait(continueOnCapturedContext: false);
								}
								await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 38, Cn115PacketCipher.Transform(keys, 38, MonsterDeathCn115.Build(monster, _trailer), encrypt: true)), "CN115 no-drop monster death confirmation", ct).ConfigureAwait(continueOnCapturedContext: false);
								_log.Write(ProtocolLogLevel.Info, "COMBAT", $"Confirmed monster={monster} source={source} flags={sourceFlags} first={first} dead={connection.DeadSceneMonsterIds.Count}/{connection.SceneMonsterIds.Count}; no rewards", connection.ConnectionId);
								await Cn115TutorialRoomState.RetireScriptedActorsAsync(connection, _options, _tutorial, keys, ct).ConfigureAwait(continueOnCapturedContext: false);
								await Cn115TutorialRoomState.SendFinalClearAsync(connection, _options, _tutorial, keys, ct).ConfigureAwait(continueOnCapturedContext: false);
								return;
							}
						}
					}
				}
			}
		}
		if (!connection.SceneEntrySent || connection.TutorialClearSent)
		{
			return;
		}
		IProtocolLog log = _log;
		DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(47, 4);
		defaultInterpolatedStringHandler.AppendLiteral("C2S39 not accepted room=");
		defaultInterpolatedStringHandler.AppendFormatted(connection.SceneRoomIndex);
		defaultInterpolatedStringHandler.AppendLiteral(" length=");
		defaultInterpolatedStringHandler.AppendFormatted(frame.Length);
		defaultInterpolatedStringHandler.AppendLiteral(" loaded=");
		defaultInterpolatedStringHandler.AppendFormatted(connection.LoadingReplySent);
		defaultInterpolatedStringHandler.AppendLiteral(" ");
		defaultInterpolatedStringHandler.AppendLiteral("level=");
		accountId = connection.Session.AccountId;
		byte? value;
		if (accountId.HasValue)
		{
			long valueOrDefault3 = accountId.GetValueOrDefault();
			accountId = connection.Session.SelectedCharacterId;
			if (accountId.HasValue)
			{
				long valueOrDefault4 = accountId.GetValueOrDefault();
				value = _characters.Find(valueOrDefault3, valueOrDefault4)?.Level;
				goto IL_0275;
			}
		}
		value = null;
		goto IL_0275;
		IL_0275:
		defaultInterpolatedStringHandler.AppendFormatted(value);
		log.Write(ProtocolLogLevel.Warn, "COMBAT", defaultInterpolatedStringHandler.ToStringAndClear(), connection.ConnectionId);
	}
}
