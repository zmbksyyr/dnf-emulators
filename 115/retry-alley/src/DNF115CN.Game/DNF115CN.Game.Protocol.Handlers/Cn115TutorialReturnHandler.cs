using System;
using System.Buffers.Binary;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115TutorialReturnHandler : IGameMessageHandler
{
	private readonly ICharacterStore _characters;

	private readonly Cn115BootstrapOptions _options;

	private readonly byte[] _return;

	private readonly byte[] _area;

	private readonly byte[] _users;

	private readonly byte[] _ack;

	private readonly Cn115PartySceneSync? _sceneSync;

	public byte Category => 1;

	public ushort OpCode => 36;

	public Cn115TutorialReturnHandler(ICharacterStore characters, Cn115BootstrapOptions options, Cn115PartySceneSync? sceneSync = null)
	{
		_characters = characters;
		_options = options;
		_sceneSync = sceneSync;
		_return = Convert.FromHexString(options.TutorialReturnHex);
		_area = Convert.FromHexString(options.TutorialAreaHex);
		_users = Convert.FromHexString(options.TutorialAreaUsersHex);
		_ack = Convert.FromHexString(options.LoadingAckHex);
		if (options.TutorialSettlementEnabled && (_return.Length != 16 || _area.Length != 32 || _users.Length != 24 || _area[0] != 0 || _area[1] != 0 || _users[10] != 0 || _users[11] != 0 || BinaryPrimitives.ReadUInt32LittleEndian(_area.AsSpan(2)) != 38 || BinaryPrimitives.ReadUInt32LittleEndian(_users) != 38 || _ack.Length != 16 || _ack[0] != 1))
		{
			throw new ArgumentException("Invalid tutorial town return templates");
		}
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		byte[] cn115KeyMaterial = default(byte[]);
		long valueOrDefault = default(long);
		long valueOrDefault2 = default(long);
		int num2;
		if (_options.TutorialSettlementEnabled && connection.TutorialSettlementSent && !connection.TutorialReturnSent && frame.Length == 45 && connection.Session.State == SessionState.CharacterSelected)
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
				goto IL_00b0;
			}
		}
		num2 = 1;
		goto IL_00b0;
		IL_014f:
		bool flag2;
		bool flag = !flag2;
		goto IL_0156;
		IL_0156:

		if (!flag)
		{
			if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
			{
				throw new InvalidOperationException($"TUTORIAL-RETURN decrypt-null-keys connLen={(connection.Cn115KeyMaterial == null ? "null" : connection.Cn115KeyMaterial.Length.ToString())} selChar={connection.DungeonSelectionCharacterId} frameLen={frame.Length}");
			}
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
			if (BinaryPrimitives.ReadUInt32LittleEndian(array) == 38 && BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(4)) == 0)
			{
				await ReturnAsync(connection, valueOrDefault2, cn115KeyMaterial, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		return;
		IL_00b0:
		bool flag3 = (byte)num2 != 0;
		if (!flag3)
		{
			flag2 = ((valueOrDefault2 < 0 || valueOrDefault2 > 65535) ? true : false);
			flag3 = flag2;
		}
		int num3;
		if (!flag3 && connection.DungeonSelectionCharacterId == valueOrDefault2)
		{
			cn115KeyMaterial = connection.Cn115KeyMaterial;
			num3 = ((cn115KeyMaterial == null || cn115KeyMaterial.Length != 334) ? 1 : 0);
		}
		else
		{
			num3 = 1;
		}
		flag = (byte)num3 != 0;
		if (!flag)
		{
			CharacterRecord characterRecord = _characters.Find(valueOrDefault, valueOrDefault2);
			if ((object)characterRecord != null)
			{
				byte level = characterRecord.Level;
				if ((uint)(level - 1) <= 1u)
				{
					flag2 = true;
					goto IL_014f;
				}
			}
			flag2 = false;
			goto IL_014f;
		}
		goto IL_0156;
	}

	internal async Task ReturnAsync(GameConnectionState connection, long id, byte[] keys, CancellationToken ct)
	{
		byte[] area = _area.ToArray();
		byte[] users = _users.ToArray();
		BinaryPrimitives.WriteUInt16LittleEndian(area, (ushort)id);
		BinaryPrimitives.WriteUInt16LittleEndian(users.AsSpan(10), (ushort)id);
		connection.TutorialReturnSent = true;
		connection.LoadingReplySent = false;
		if (_sceneSync != null)
		{
			_sceneSync.Leave(connection);
		}
		connection.QuestTownId = BinaryPrimitives.ReadUInt32LittleEndian(area.AsSpan(2));
		connection.QuestTownArea = BinaryPrimitives.ReadUInt32LittleEndian(area.AsSpan(6));
		connection.QuestTownX = BinaryPrimitives.ReadUInt16LittleEndian(area.AsSpan(10));
		connection.QuestTownY = BinaryPrimitives.ReadUInt16LittleEndian(area.AsSpan(12));
		connection.ClearSceneActors();
		await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 36, Cn115PacketCipher.Transform(keys, 36, _return, encrypt: true)), "CN115 captured tutorial return notification", ct).ConfigureAwait(continueOnCapturedContext: false);
		if (connection.TutorialSettlementKeyRequested)
		{
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 42, Cn115PacketCipher.Transform(keys, 42, _ack, encrypt: true)), "CN115 settlement key ACK", ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 23, Cn115PacketCipher.Transform(keys, 23, area, encrypt: true)), "CN115 town38 area0 local user", ct).ConfigureAwait(continueOnCapturedContext: false);
		await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 24, Cn115PacketCipher.Transform(keys, 24, users, encrypt: true)), "CN115 town38 area0 local user list", ct).ConfigureAwait(continueOnCapturedContext: false);
		await Cn115TownQuestRefresh.RestoreUserStateAsync(connection, id, ct).ConfigureAwait(continueOnCapturedContext: false);
	}
}
