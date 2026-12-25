using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

// Public town presence, added after 1.0.3 (finished server has it from 1.0.8, see docs/互见与组队抓包.md).
// Sends nothing unless a second connection shares the scene, so single-connection traffic stays 1.0.3.
public sealed class Cn115TownPresence(ICharacterStore characters, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log)
{
	private sealed record Scene(byte Server, byte Channel, uint Town, uint Area);

	private sealed class Actor(GameConnectionState connection, long account, long character, Scene scene)
	{
		public GameConnectionState Connection { get; } = connection;

		public long Account { get; } = account;

		public long Character { get; } = character;

		public Scene Scene { get; } = scene;

		public byte Motion { get; set; } = 5;

		public ushort Speed { get; set; } = 100;
	}

	private const ushort PositionReport = 35;

	private const ushort MoveReport = 623;

	private readonly Dictionary<long, Actor> actors = new Dictionary<long, Actor>();

	public async Task ObserveAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Scene scene = Locate(c, out var account, out var character);
		actors.TryGetValue(c.ConnectionId, out Actor actor);
		if (actor != null && (actor.Scene != scene || actor.Character != character))
		{
			actors.Remove(c.ConnectionId);
			await RetireAsync(actor, ct);
			actor = null;
		}
		if (actor == null && scene != null)
		{
			actor = new Actor(c, account, character, scene);
			actors.Add(c.ConnectionId, actor);
			await JoinAsync(actor, ct);
		}
		if (actor != null && frame.Length > 13)
		{
			await RelayMovementAsync(actor, frame, ct);
		}
	}

	public async Task DisconnectAsync(GameConnectionState c, CancellationToken ct)
	{
		if (actors.Remove(c.ConnectionId, out Actor actor))
		{
			await RetireAsync(actor, ct);
		}
	}

	private static Scene? Locate(GameConnectionState c, out long account, out long character)
	{
		account = c.Session.AccountId ?? (-1);
		character = c.Session.SelectedCharacterId.GetValueOrDefault();
		byte[] keys = c.Cn115KeyMaterial;
		bool flag = !c.Disconnected.IsCancellationRequested && keys != null && keys.Length == 334 && c.Session.State == SessionState.CharacterSelected;
		if (!flag || account < 0 || character <= 0 || c.QuestAdventure != null || (c.SceneEntrySent && !c.TutorialReturnSent))
		{
			return null;
		}
		uint? questTownId = c.QuestTownId;
		if (!questTownId.HasValue)
		{
			return null;
		}
		return new Scene(c.Cn115ServerNo, c.Cn115ChannelNo, questTownId.GetValueOrDefault(), c.QuestTownArea);
	}

	private IEnumerable<Actor> Others(Actor actor)
	{
		return actors.Values.Where((Actor o) => o != actor && o.Character != actor.Character && o.Scene == actor.Scene).ToArray();
	}

	private async Task JoinAsync(Actor actor, CancellationToken ct)
	{
		foreach (Actor other in Others(actor))
		{
			await IntroduceAsync(actor, other, ct);
			await IntroduceAsync(other, actor, ct);
		}
	}

	private async Task RetireAsync(Actor actor, CancellationToken ct)
	{
		byte[] body = new byte[2];
		BinaryPrimitives.WriteUInt16LittleEndian(body, checked((ushort)actor.Character));
		foreach (Actor other in Others(actor).Where((Actor o) => o.Connection.QuestAdventure == null))
		{
			await SendAsync(other.Connection, 6, body, ct);
		}
	}

	// Same order as the finished server: mode 0, mode 1, then the placement.
	private async Task IntroduceAsync(Actor recipient, Actor subject, CancellationToken ct)
	{
		CharacterRecord character = characters.Find(subject.Account, subject.Character);
		if ((object)character == null)
		{
			return;
		}
		try
		{
			GameConnectionState connection = recipient.Connection;
			uint? explorerLevelSent = connection.ExplorerLevelSent;
			byte[] stats = inventory.BuildStats(connection, character);
			connection.ExplorerLevelSent = explorerLevelSent;
			await connection.Sink.SendAsync(inventory.BuildAppearance(connection, character), "CN115 town presence identity", ct);
			await connection.Sink.SendAsync(stats, "CN115 town presence stats", ct);
			GameConnectionState source = subject.Connection;
			byte[] array = Convert.FromHexString(options.TutorialAreaHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array, checked((ushort)subject.Character));
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), subject.Scene.Town);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), subject.Scene.Area);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(10), source.QuestTownX);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(12), source.QuestTownY);
			array[14] = subject.Motion;
			await SendAsync(connection, 23, array, ct);
		}
		catch (InvalidDataException ex)
		{
			log.Write(ProtocolLogLevel.Warn, "TOWN-PRESENCE", $"Introduce character={subject.Character} failed: {ex.Message}", recipient.Connection.ConnectionId);
		}
	}

	// C35 and C623 both start with x, y, motion, speed, which is also the body of N22 after the actor.
	private async Task RelayMovementAsync(Actor actor, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Span[0] != 1)
		{
			return;
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1));
		if (num != PositionReport && num != MoveReport)
		{
			return;
		}
		byte[] array;
		try
		{
			array = Cn115PacketCipher.Transform(actor.Connection.Cn115KeyMaterial, num, frame.Span.Slice(13), encrypt: false);
		}
		catch (ArgumentException)
		{
			return;
		}
		if (array.Length < 7)
		{
			return;
		}
		actor.Motion = array[4];
		actor.Speed = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(5));
		IEnumerable<Actor> enumerable = Others(actor);
		byte[] body = new byte[9];
		BinaryPrimitives.WriteUInt16LittleEndian(body, checked((ushort)actor.Character));
		array.AsSpan(0, 7).CopyTo(body.AsSpan(2));
		foreach (Actor item in enumerable)
		{
			await SendAsync(item.Connection, 22, body, ct);
		}
	}

	private async Task SendAsync(GameConnectionState c, ushort opcode, byte[] body, CancellationToken ct)
	{
		byte[] array = new byte[(body.Length + 15) / 16 * 16];
		body.CopyTo(array, 0);
		try
		{
			await c.Sink.SendAsync(GamePacketCn115.Seal(0, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), $"CN115 town presence N{opcode}", ct);
		}
		catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
		{
			log.Write(ProtocolLogLevel.Warn, "TOWN-PRESENCE", "Send failed: " + ex.Message, c.ConnectionId);
		}
	}
}
