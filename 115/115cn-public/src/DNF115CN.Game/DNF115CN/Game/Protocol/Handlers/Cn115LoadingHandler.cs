using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115LoadingHandler : IGameMessageHandler
{
	private readonly ICharacterStore _characters;

	private readonly Cn115BootstrapOptions _options;

	private readonly IProtocolLog _log;

	private readonly PvfTutorialCatalog? _tutorial;

	private readonly byte[] _ack;

	private readonly byte[] _result;

	public byte Category => 1;

	public ushort OpCode => 37;

	public Cn115RaidPreparation? Preparation { get; set; }

	public Cn115LoadingHandler(ICharacterStore characters, Cn115BootstrapOptions options, IProtocolLog log, PvfTutorialCatalog? tutorial = null)
	{
		_characters = characters;
		_options = options;
		_log = log;
		_tutorial = tutorial;
		_ack = Convert.FromHexString(options.LoadingAckHex);
		_result = Convert.FromHexString(options.LoadingResultHex);
		if (options.LoadingReplyEnabled && (!options.SceneEntryEnabled || _ack.Length != 16 || _ack[0] != 1 || _result.Length != 16 || ((ReadOnlySpan<byte>)_result.AsSpan(0, 4)).IndexOfAnyExcept((byte)0) >= 0 || _result[4] != 2))
		{
			throw new ArgumentException("Invalid first-room loading trial configuration");
		}
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (Preparation != null && await Preparation.HandleDiregieLoadAsync(connection, 37, frame, ct))
		{
			return;
		}
		if (!_options.LoadingReplyEnabled || !connection.SceneEntrySent || connection.LoadingReplySent || connection.TutorialReturnSent || frame.Length != 29 || connection.Session.State != SessionState.CharacterSelected)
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
		if (connection.DungeonSelectionCharacterId != valueOrDefault2)
		{
			return;
		}
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		CharacterRecord characterRecord = _characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)characterRecord == null || characterRecord.Level != 1)
		{
			return;
		}
		if (((ReadOnlySpan<byte>)Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false).AsSpan()).IndexOfAnyExcept((byte)0) >= 0)
		{
			_log.Write(ProtocolLogLevel.Warn, "LOADING", "Unexpected C2S37 body; no reply", connection.ConnectionId);
			return;
		}
		connection.LoadingReplySent = true;
		connection.AiCompanionHooksWarmed = true;
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 37, Cn115PacketCipher.Transform(keys, 37, _ack, encrypt: true)), "CN115 first-room loading ACK (configured trailer)", ct).ConfigureAwait(continueOnCapturedContext: false);
		byte[] array = new byte[16];
		Cn115PacketCipher.Transform(keys, 30, _result, encrypt: true).CopyTo(array, 0);
		await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 30, array), "CN115 loading result 0/2 (configured trailer)", ct).ConfigureAwait(continueOnCapturedContext: false);
		PvfTutorialCatalog? tutorial = _tutorial;
		if (tutorial != null && tutorial.RoomAt(connection.TutorialDungeonId, connection.SceneRoomIndex)?.Map == 76027)
		{
			foreach (ushort item in connection.SceneMonsterIds.Where((ushort entity) => !connection.NonBlockingSceneEntities.Contains(entity) && !connection.DeadSceneMonsterIds.Contains(entity)))
			{
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 38, Cn115PacketCipher.Transform(keys, 38, MonsterDeathCn115.Build(item, Convert.FromHexString(_options.MonsterDeathTrailerHex)), encrypt: true)), "CN115 tutorial cinematic fodder death", ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		await Cn115TutorialRoomState.RetireScriptedActorsAsync(connection, _options, _tutorial, keys, ct).ConfigureAwait(continueOnCapturedContext: false);
		await Cn115TutorialRoomState.SendFinalClearAsync(connection, _options, _tutorial, keys, ct).ConfigureAwait(continueOnCapturedContext: false);
		_log.Write(ProtocolLogLevel.Info, "LOADING", "Accepted zero C2S37; sent 37/30; gameplay acceptance pending", connection.ConnectionId);
	}
}
