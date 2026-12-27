using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115SceneEntryHandler : IGameMessageHandler
{
	private readonly ICharacterStore _characters;

	private readonly Cn115BootstrapOptions _options;

	private readonly IProtocolLog _log;

	private readonly PvfTutorialCatalog? _tutorial;

	private readonly byte[] _info;

	private readonly byte[] _map;

	private readonly byte[] _status;

	private readonly byte[] _userState;

	public byte Category => 1;

	public ushort OpCode => 16;

	public Cn115SceneEntryHandler(ICharacterStore characters, Cn115BootstrapOptions options, IProtocolLog log, PvfTutorialCatalog? tutorial = null)
	{
		_characters = characters;
		_options = options;
		_log = log;
		_tutorial = tutorial;
		_status = Convert.FromHexString(options.SceneStatusHex);
		_userState = Convert.FromHexString(options.SceneUserStateHex);
		if (options.DungeonGateStateEnabled && (_status.Length != 16 || _userState.Length != 16 || _userState[0] != 1 || _userState[1] != 0 || _userState[2] != 0 || _userState[3] != 1))
		{
			throw new ArgumentException("Invalid captured initial scene status");
		}
		_info = (options.SceneEntryEnabled ? Convert.FromHexString(options.SceneInfoHex) : Array.Empty<byte>());
		_map = (options.SceneEntryEnabled ? Convert.FromHexString(options.SceneFirstMapHex) : Array.Empty<byte>());
		if (options.SceneEntryEnabled)
		{
			if (!options.DungeonSelectionEnabled || _info.Length != 64 || BinaryPrimitives.ReadUInt32LittleEndian(_info) != options.DungeonSelectionId)
			{
				throw new ArgumentException("The scene envelope template must carry the configured dungeon id.");
			}
			StartMapCn115.Body body = StartMapCn115.Parse(_map, compressed: false);
			if (body.Prefix[0] != 0 || body.Prefix[1] != 0)
			{
				throw new ArgumentException("The first-room template must be room zero.");
			}
			if (tutorial != null && (tutorial.Rooms(options.DungeonSelectionId) ?? throw new ArgumentException("The captured dungeon is absent from the prologue catalog."))[0].Map != body.MapId)
			{
				throw new ArgumentException("The prologue catalog disagrees with the captured first room.");
			}
		}
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!_options.SceneEntryEnabled || connection.SceneEntrySent || frame.Length != 45 || connection.Session.State != SessionState.CharacterSelected)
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
		long id = accountId.GetValueOrDefault();
		if (connection.DungeonSelectionCharacterId != id)
		{
			return;
		}
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		byte[] array = new byte[32];
		Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false).CopyTo(array, 0);
		uint dungeon = connection.TutorialDungeonId ?? _options.DungeonSelectionId;
		byte[] array2 = new byte[32];
		BinaryPrimitives.WriteUInt32LittleEndian(array2, dungeon);
		array2[9] = byte.MaxValue;
		array2[10] = byte.MaxValue;
		if (((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array2))
		{
			CharacterRecord characterRecord = _characters.Find(valueOrDefault, id);
			if ((object)characterRecord != null && characterRecord.Level == 1)
			{
				StartMapCn115.Body body = StartMapCn115.Parse(_map, compressed: false);
				StartMapCn115.Body first = body;
				connection.TutorialEntityId = _options.TutorialFirstEntityId;
				PvfTutorialCatalog.Room room = null;
				IReadOnlyList<PvfTutorialCatalog.Room> readOnlyList = _tutorial?.Rooms(dungeon);
				if (readOnlyList != null)
				{
					room = readOnlyList[0];
					ushort entity = connection.TutorialEntityId;
					first = _tutorial.Build(room, body, ref entity);
					connection.TutorialEntityId = entity;
				}
				byte[] array3 = _info.ToArray();
				BinaryPrimitives.WriteUInt32LittleEndian(array3, dungeon);
				IReadOnlyList<PvfTutorialCatalog.Room> readOnlyList2 = _tutorial?.Rooms(dungeon);
				if (readOnlyList2 != null && readOnlyList2.Count > 0)
				{
					array3[8] = readOnlyList2[readOnlyList2.Count - 1].X;
					array3[9] = readOnlyList2[readOnlyList2.Count - 1].Y;
				}
				byte[] map = StartMapCn115.Build(first, compressed: false);
				connection.SceneEntrySent = true;
				connection.SceneMonsterIds.Clear();
				connection.DeadSceneMonsterIds.Clear();
				connection.NonBlockingSceneEntities.Clear();
				for (int i = 0; i < first.Records.Length; i++)
				{
					byte[] array4 = first.Records[i];
					connection.SceneMonsterIds.Add(TutorialSpawnCn115.Entity(array4));
					if (TutorialSpawnCn115.IsCharacter(array4) || ((object)room != null && PvfTutorialCatalog.IsNonBlocking(room, i)))
					{
						connection.NonBlockingSceneEntities.Add(TutorialSpawnCn115.Entity(array4));
					}
				}
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 28, Cn115PacketCipher.Transform(keys, 28, array3, encrypt: true)), $"CN115 notification28 dungeon={dungeon}", ct).ConfigureAwait(continueOnCapturedContext: false);
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 29, Cn115PacketCipher.Transform(keys, 29, map, encrypt: true)), $"CN115 first-room notification29 map={first.MapId}", ct).ConfigureAwait(continueOnCapturedContext: false);
				_log.Write(ProtocolLogLevel.Info, "SCENE", $"Room0 map{first.MapId} cell=({first.Prefix[0]},{first.Prefix[1]}) actors={first.Records.Length} plain={Convert.ToHexString(map)}", connection.ConnectionId);
				if (_options.DungeonGateStateEnabled)
				{
					await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 36, Cn115PacketCipher.Transform(keys, 36, _status, encrypt: true)), "CN115 initial scene notification36 (captured fields)", ct).ConfigureAwait(continueOnCapturedContext: false);
					byte[] array5 = _userState.ToArray();
					BinaryPrimitives.WriteUInt16LittleEndian(array5.AsSpan(1), checked((ushort)id));
					await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 3, Cn115PacketCipher.Transform(keys, 3, array5, encrypt: true)), "CN115 local actor state=1 after first map", ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				_log.Write(ProtocolLogLevel.Info, "SCENE", $"Sent 28/29 for dungeon={dungeon} map={first.MapId} spawns={first.Records.Length}; awaiting client loading evidence", connection.ConnectionId);
				return;
			}
		}
		_log.Write(ProtocolLogLevel.Info, "SCENE", $"C2S16 outside the first-room trial; no response (dungeon={dungeon} request={Convert.ToHexString(array)})", connection.ConnectionId);
	}
}
