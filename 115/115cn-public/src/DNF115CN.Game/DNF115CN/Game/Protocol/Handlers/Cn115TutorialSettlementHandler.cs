using System;
using System.Buffers.Binary;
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

public sealed class Cn115TutorialSettlementHandler : IGameMessageHandler
{
	private readonly ICharacterStore _characters;

	private readonly Cn115BootstrapOptions _options;

	private readonly byte[] _result;

	private readonly byte[] _rewards;

	private readonly Cn115Progression? _progression;

	private readonly PvfTutorialCatalog? _tutorial;

	private readonly IProtocolLog? _log;

	public byte Category => 1;

	public ushort OpCode => 46;

	public Cn115Odyssey? Odyssey { get; set; }

	public Cn115TutorialSettlementHandler(ICharacterStore characters, Cn115BootstrapOptions options, Cn115Progression? progression = null, PvfTutorialCatalog? tutorial = null, IProtocolLog? log = null)
	{
		_characters = characters;
		_options = options;
		_progression = progression;
		_tutorial = tutorial;
		_log = log;
		_result = Convert.FromHexString(options.TutorialResultHex);
		_rewards = Convert.FromHexString(options.TutorialRewardsHex);
		if (options.TutorialSettlementEnabled && (!options.TutorialRoomsEnabled || _result.Length != 40 || _rewards.Length != 373 || _result[8] != 1 || _result[9] != 0 || _result[10] != 0))
		{
			throw new ArgumentException("Invalid captured tutorial settlement templates");
		}
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		long valueOrDefault = default;
		long valueOrDefault2 = default;
		int num2;
		if (_options.TutorialSettlementEnabled && connection.TutorialClearSent && !connection.TutorialSettlementSent && Cn110SettlementRequest.HasSupportedFrameLength(frame.Length) && connection.LoadingReplySent && connection.SceneRoomIndex == PvfTutorialCatalog.LastRoom(connection.TutorialDungeonId, _tutorial, _options.TutorialLastRoomIndex) && connection.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = connection.Session.AccountId;
			if (accountId.HasValue)
			{
				valueOrDefault = accountId.GetValueOrDefault();
				accountId = connection.Session.SelectedCharacterId;
				int num;
				if (accountId.HasValue)
				{
					valueOrDefault2 = accountId.GetValueOrDefault();
					num = 1;
				}
				else
				{
					num = 0;
				}
				num2 = ((num == 0) ? 1 : 0);
				goto IL_00f8;
			}
		}
		num2 = 1;
		goto IL_00f8;
		IL_00f8:
		bool flag = (byte)num2 != 0;
		if (!flag)
		{
			bool flag2 = ((valueOrDefault2 < 0 || valueOrDefault2 > 65535) ? true : false);
			flag = flag2;
		}
		if (!flag && connection.DungeonSelectionCharacterId == valueOrDefault2)
		{
			byte[] keys = connection.Cn115KeyMaterial;
			if (keys != null && keys.Length == 334)
			{
				CharacterRecord characterRecord = _characters.Find(valueOrDefault, valueOrDefault2);
				bool confirmed = connection.TutorialConfirmationSaved && !connection.TutorialReturnSent &&
					characterRecord is { Level: 2, TutorialCompleted: true };
				if ((object)characterRecord != null && (characterRecord.Level == 1 || confirmed))
				{
					Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
					byte[] array = _result.ToArray();
					BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(9), (ushort)valueOrDefault2);
					using MemoryStream buffer = new MemoryStream();
					using (ZLibStream zLibStream = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
					{
						zLibStream.Write(_rewards);
					}
					byte[] array2 = buffer.ToArray();
					byte[] padded = new byte[(array2.Length + 7) & -8];
					array2.CopyTo(padded, 0);
					CharacterRecord completed = confirmed ? characterRecord :
						(Odyssey != null && _progression != null && characterRecord.CreatedAsOdyssey)
						? (_progression.Store.CompleteTutorial(valueOrDefault, valueOrDefault2, Math.Max(_progression.MinimumTutorialFinalExperience, Odyssey.MinimumExperience(2))) ?? _progression.Complete(connection))
						: _progression?.Complete(connection);
					if (Odyssey != null && (object)completed != null && completed.CreatedAsOdyssey)
					{
						completed = Odyssey.PrepareSelection(completed);
					}
					connection.TutorialSettlementSent = true;
					await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 34, Cn115PacketCipher.Transform(keys, 34, array, encrypt: true)), "CN115 tutorial result with local actor (captured opaque fields)", ct).ConfigureAwait(continueOnCapturedContext: false);
					await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 35, Cn115PacketCipher.Transform(keys, 35, padded, encrypt: true), compressed: true), "CN115 captured tutorial reward display; no inventory grant", ct).ConfigureAwait(continueOnCapturedContext: false);
					if (_progression != null && (object)completed != null)
					{
						await _progression.SendExperienceAsync(connection, completed, ct).ConfigureAwait(continueOnCapturedContext: false);
						await _progression.SendQuestsAsync(connection, completed, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (Odyssey != null && (object)completed != null && completed.CreatedAsOdyssey)
					{
						await Odyssey.SendProgressAsync(connection, completed, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					return;
				}
			}
		}
		if (connection.TutorialClearSent && !connection.TutorialSettlementSent)
		{
			_log?.Write(ProtocolLogLevel.Warn, "TUTORIAL", $"C2S46 not accepted room={connection.SceneRoomIndex} length={frame.Length}", connection.ConnectionId);
		}
	}
}
