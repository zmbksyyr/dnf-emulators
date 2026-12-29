using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115MoveMapHandler : IGameMessageHandler
{
	private readonly ICharacterStore _characters;

	private readonly Cn115BootstrapOptions _options;

	private readonly IProtocolLog _log;

	private readonly PvfTutorialCatalog? _tutorial;

	private readonly StartMapCn115.Body[] _rooms;

	private readonly Cn115PartySceneSync? _sceneSync;

	private readonly Cn115PartyDirectory? _parties;

	private readonly Cn115Inventory? _inventory;

	private readonly byte[] _userState;

	public byte Category => 1;

	public ushort OpCode => 45;

	public Cn115MoveMapHandler(ICharacterStore characters, Cn115BootstrapOptions options, IProtocolLog log, PvfTutorialCatalog? tutorial = null, Cn115PartySceneSync? sceneSync = null, Cn115PartyDirectory? parties = null, Cn115Inventory? inventory = null)
	{
		_characters = characters;
		_options = options;
		_log = log;
		_tutorial = tutorial;
		_sceneSync = sceneSync;
		_parties = parties;
		_inventory = inventory;
		_userState = Convert.FromHexString(options.SceneUserStateHex);
		_rooms = (options.TutorialRoomsEnabled ? options.TutorialRooms.Select((Cn115TutorialRoomOptions cn115TutorialRoomOptions) => StartMapCn115.Parse(Convert.FromHexString(cn115TutorialRoomOptions.BodyHex), cn115TutorialRoomOptions.Compressed)).ToArray() : Array.Empty<StartMapCn115.Body>());
		if (!options.TutorialRoomsEnabled)
		{
			return;
		}
		if (!options.MonsterDeathEnabled || _rooms.Length == 0)
		{
			throw new ArgumentException("Tutorial rooms require the captured death/loading chain.");
		}
		for (int num = 0; num < _rooms.Length; num++)
		{
			StartMapCn115.Body body = _rooms[num];
			HashSet<ushort> hashSet = body.Records.Select((byte[] row) => TutorialSpawnCn115.Entity(row)).ToHashSet();
			PvfTutorialCatalog.Room room = tutorial?.RoomAt(options.DungeonSelectionId, num + 1);
			if (body.Prefix[0] != (((int?)room?.X) ?? (num + 1)) || body.Prefix[1] != (room?.Y ?? 0) || hashSet.Count != body.Records.Length)
			{
				throw new ArgumentException("Unexpected tutorial room identity/entities.");
			}
		}
		if (tutorial == null || tutorial.RoomCount(options.DungeonSelectionId) == _rooms.Length + 1)
		{
			return;
		}
		throw new ArgumentException("The prologue catalog disagrees with the captured room count.");
	}

	private StartMapCn115.Body Template(int index)
	{
		return _rooms[Math.Min(index, _rooms.Length - 1)];
	}

	private int RoomCount(GameConnectionState connection)
	{
		uint? tutorialDungeonId = connection.TutorialDungeonId;
		if (tutorialDungeonId.HasValue)
		{
			uint valueOrDefault = tutorialDungeonId.GetValueOrDefault();
			int? num = _tutorial?.RoomCount(valueOrDefault);
			if (num.HasValue)
			{
				int valueOrDefault2 = num.GetValueOrDefault();
				if (valueOrDefault2 > 0)
				{
					return valueOrDefault2;
				}
			}
		}
		return _rooms.Length + 1;
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (_options.TutorialRoomsEnabled && connection.SceneEntrySent && connection.LoadingReplySent && !connection.TutorialClearSent && frame.Length >= 29 && frame.Length <= 525 && (frame.Length - 13) % 16 == 0 && connection.SceneRoomIndex + 1 < RoomCount(connection) && connection.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = connection.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = connection.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					if (connection.DungeonSelectionCharacterId == valueOrDefault2)
					{
						byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
						if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
						{
							CharacterRecord characterRecord = _characters.Find(valueOrDefault, valueOrDefault2);
							if ((object)characterRecord != null && characterRecord.Level == 1)
							{
								byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
								PvfTutorialCatalog.Room room = _tutorial?.RoomAt(connection.TutorialDungeonId, connection.SceneRoomIndex + 1);
								if (array[0] != (((int?)room?.X) ?? (connection.SceneRoomIndex + 1)) || array[1] != (room?.Y ?? 0) || !Cn115TutorialRoomState.IsClear(connection))
								{
									_log.Write(ProtocolLogLevel.Warn, "SCENE", $"Rejected tutorial move room={connection.SceneRoomIndex} target=({array[0]},{array[1]}) clear={Cn115TutorialRoomState.IsClear(connection)} remaining=" + string.Join(',', connection.SceneMonsterIds.Except(connection.NonBlockingSceneEntities).Except(connection.DeadSceneMonsterIds)), connection.ConnectionId);
									return;
								}
								byte sceneRoomIndex = connection.SceneRoomIndex;
								StartMapCn115.Body body = Template(sceneRoomIndex);
								StartMapCn115.Body room2 = body;
								PvfTutorialCatalog.Room room3 = null;
								uint? tutorialDungeonId = connection.TutorialDungeonId;
								if (tutorialDungeonId.HasValue)
								{
									uint valueOrDefault3 = tutorialDungeonId.GetValueOrDefault();
									IReadOnlyList<PvfTutorialCatalog.Room> readOnlyList = _tutorial?.Rooms(valueOrDefault3);
									if (readOnlyList != null)
									{
										room3 = readOnlyList[sceneRoomIndex + 1];
										ushort entity = connection.TutorialEntityId;
										room2 = _tutorial.Build(room3, body, ref entity);
										connection.TutorialEntityId = entity;
									}
								}
								Cn115TutorialRoomOptions options = _options.TutorialRooms[Math.Min(sceneRoomIndex, _options.TutorialRooms.Count - 1)];
								byte[] array2 = StartMapCn115.Build(room2, options.Compressed);
								if (options.Compressed)
								{
									using MemoryStream memoryStream = new MemoryStream();
									using (ZLibStream zLibStream = new ZLibStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
									{
										zLibStream.Write(array2);
									}
									byte[] array3 = memoryStream.ToArray();
									array2 = new byte[(array3.Length + 7) & -8];
									array3.CopyTo(array2, 0);
								}
								connection.SceneRoomIndex++;
								connection.LoadingReplySent = false;
								connection.ClearSceneActors();
								for (int i = 0; i < room2.Records.Length; i++)
								{
									byte[] array4 = room2.Records[i];
									connection.TrackSceneActor(array4, (object)room3 != null && PvfTutorialCatalog.IsNonBlocking(room3, i));
								}
								if (_tutorial == null)
								{
									connection.NonBlockingSceneEntities.UnionWith(options.NonBlockingEntities);
								}
								await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 29, Cn115PacketCipher.Transform(cn115KeyMaterial, 29, array2, encrypt: true), options.Compressed), $"CN115 tutorial room {connection.SceneRoomIndex} map{room2.MapId}", ct).ConfigureAwait(continueOnCapturedContext: false);
								_log.Write(ProtocolLogLevel.Info, "SCENE", $"Moved to room{connection.SceneRoomIndex} map{room2.MapId} cell=({room2.Prefix[0]},{room2.Prefix[1]}) actors={room2.Records.Length} nonBlocking={connection.NonBlockingSceneEntities.Count} compressed={options.Compressed} plain={Convert.ToHexString(StartMapCn115.Build(room2, options.Compressed))}", connection.ConnectionId);
								if (_sceneSync != null && _inventory != null)
								{
									ushort partyId = _parties?.Find(connection)?.Id ?? 0;
									uint sceneDungeon = connection.TutorialDungeonId ?? _options.DungeonSelectionId;
									_sceneSync.Enter(connection, valueOrDefault, valueOrDefault2, partyId, sceneDungeon, connection.SceneRoomIndex);
									_sceneSync.Move(connection, connection.SceneRoomIndex);
									await _sceneSync.PublishAsync(connection, _characters, _inventory, _log, _userState, ct).ConfigureAwait(continueOnCapturedContext: false);
								}
								if ((object)room3 != null)
								{
									_log.Write(ProtocolLogLevel.Info, "TUTORIAL", $"Room{connection.SceneRoomIndex} dialogue inventory map{room3.Map} npc=[{string.Join(',', room3.Npcs.Select((PvfTutorialCatalog.Npc n) => n.Id))}] basicAction={(room3.BasicAction.Length == 0 ? "-" : room3.BasicAction)} cinematics=[{string.Join(',', room3.Cinematics)}] mapDialog={(room3.MapDialog.Length == 0 ? "-" : room3.MapDialog)} characters={room3.Characters.Count}", connection.ConnectionId);
								}
								return;
							}
						}
					}
				}
			}
		}
		if (connection.SceneEntrySent && !connection.TutorialClearSent)
		{
			_log.Write(ProtocolLogLevel.Warn, "SCENE", $"C2S45 not accepted room={connection.SceneRoomIndex} length={frame.Length} loaded={connection.LoadingReplySent}", connection.ConnectionId);
		}
	}
}
