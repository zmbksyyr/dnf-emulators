using System;
using System.Buffers.Binary;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115DungeonSelectionHandler : IGameMessageHandler
{
	private readonly Cn115BootstrapOptions _options;

	private readonly ICharacterStore _characters;

	private readonly IProtocolLog _log;

	private readonly PvfTutorialCatalog? _tutorial;

	private readonly byte[] _plain;

	private readonly byte[] _gateArea;

	private readonly byte[] _gateNotice;

	public byte Category => 1;

	public ushort OpCode => 15;

	public Cn115DungeonSelectionHandler(ICharacterStore characters, Cn115BootstrapOptions options, IProtocolLog log, PvfTutorialCatalog? tutorial = null)
	{
		_characters = characters;
		_options = options;
		_log = log;
		_tutorial = tutorial;
		_gateArea = Convert.FromHexString(options.DungeonGateAreaHex);
		_gateNotice = Convert.FromHexString(options.DungeonGateNoticeHex);
		if (options.DungeonGateStateEnabled && (_gateArea.Length != 32 || _gateNotice.Length != 16 || BinaryPrimitives.ReadUInt16LittleEndian(_gateArea) != 0 || BinaryPrimitives.ReadUInt32LittleEndian(_gateArea.AsSpan(2)) != 38 || BinaryPrimitives.ReadUInt32LittleEndian(_gateArea.AsSpan(6)) != 255))
		{
			throw new ArgumentException("Invalid captured dungeon gate state");
		}
		_plain = (options.DungeonSelectionEnabled ? DungeonSelectionEmptyCn115.Build(new DungeonSelectionEmptyCn115.Body(Convert.FromHexString(options.DungeonSelectionFieldsHex), Convert.FromHexString(options.DungeonSelectionTrailerHex))) : Array.Empty<byte>());
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!_options.DungeonSelectionEnabled || connection.Session.State != SessionState.CharacterSelected || connection.DungeonSelectionCharacterId.HasValue)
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
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334 || frame.Length != 21)
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
		uint dungeon = BinaryPrimitives.ReadUInt32LittleEndian(array);
		CharacterRecord characterRecord = _characters.Find(valueOrDefault, valueOrDefault2);
		int roomCount = _tutorial?.RoomCount(dungeon) ?? 0;
		bool catalogued = ((_tutorial != null) ? (roomCount > 0) : (dungeon == _options.DungeonSelectionId));
		bool extensionClean = ((ReadOnlySpan<byte>)array.AsSpan(4)).IndexOfAnyExcept((byte)0) < 0;
		bool firstLevel = (object)characterRecord != null && characterRecord.Level == 1;
		if (!catalogued || !extensionClean || !firstLevel)
		{
			// 这里过去只打一行 Info 就 return：客户端收不到 23/26/27，会永久停在序章入口
			// （黑暗武士 job=9 请求 dungeon=10001，而引导目录只收 map/cataclysm/newtutorial/ ⇒ rooms=0 ⇒ 卡死）。
			// 现在拒绝一律带错误码，并把目录覆盖面写进日志：一眼能分清“目录缺这个序章”还是“客户端状态不对”。
			string errorCode = ((!catalogued) ? "PROLOGUE-DUNGEON-NOT-IN-CATALOG" : ((!extensionClean) ? "PROLOGUE-REQUEST-EXTENSION-NOT-ZERO" : "PROLOGUE-CHARACTER-NOT-FIRST-LEVEL"));
			_log.Write(ProtocolLogLevel.Warn, "DUNGEON", $"error={errorCode} C2S15 rejected; no reply (dungeon={dungeon} rooms={roomCount} job={characterRecord?.Job.ToString() ?? "?"} level={characterRecord?.Level.ToString() ?? "?"} extension={Convert.ToHexString(array.AsSpan(4))} catalog=[{string.Join(",", (_tutorial?.Dungeons ?? Array.Empty<uint>()).Order().Select((uint d) => d.ToString() + ":" + _tutorial.RoomCount(d)))}])", connection.ConnectionId);
		}
		else
		{
			connection.DungeonSelectionCharacterId = valueOrDefault2;
			connection.TutorialDungeonId = dungeon;
			if (_options.DungeonGateStateEnabled)
			{
				byte[] array2 = _gateArea.ToArray();
				BinaryPrimitives.WriteUInt16LittleEndian(array2, checked((ushort)valueOrDefault2));
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 23, Cn115PacketCipher.Transform(keys, 23, array2, encrypt: true)), "CN115 dungeon gate area=255 local actor", ct).ConfigureAwait(continueOnCapturedContext: false);
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 26, Cn115PacketCipher.Transform(keys, 26, _gateNotice, encrypt: true)), "CN115 captured dungeon gate notification26", ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 27, Cn115PacketCipher.Transform(keys, 27, _plain, encrypt: true)), "CN115 empty notification27 (configured values)", ct).ConfigureAwait(continueOnCapturedContext: false);
			_log.Write(ProtocolLogLevel.Info, "DUNGEON", $"Sent gateState={_options.DungeonGateStateEnabled} and notification27 for dungeon={dungeon}", connection.ConnectionId);
		}
	}
}
