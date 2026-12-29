using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

internal static class Cn115TutorialRoomState
{
	public static bool IsClear(GameConnectionState connection)
	{
		return connection.SceneMonsterIds.All((ushort entity) => connection.NonBlockingSceneEntities.Contains(entity) || connection.DeadSceneMonsterIds.Contains(entity));
	}

	public static async Task RetireScriptedActorsAsync(GameConnectionState connection, Cn115BootstrapOptions options, PvfTutorialCatalog? tutorial, byte[] keys, CancellationToken ct)
	{
		if (!connection.LoadingReplySent || connection.TutorialReturnSent || !IsClear(connection))
		{
			return;
		}
		PvfTutorialCatalog.Room room = tutorial?.RoomAt(connection.TutorialDungeonId, connection.SceneRoomIndex);
		if ((object)room == null)
		{
			return;
		}
		ushort[] entities = connection.SceneMonsterIds.Order().ToArray();
		foreach (int slot in room.RetireAfterCombatSlots.Order())
		{
			if (slot < entities.Length && !connection.DeadSceneMonsterIds.Contains(entities[slot]))
			{
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 38, Cn115PacketCipher.Transform(keys, 38, MonsterDeathCn115.Build(entities[slot], Convert.FromHexString(options.MonsterDeathTrailerHex)), encrypt: true)), "CN115 tutorial scripted actor retired", ct);
				connection.DeadSceneMonsterIds.Add(entities[slot]);
			}
		}
	}

	public static async Task SendFinalClearAsync(GameConnectionState connection, Cn115BootstrapOptions options, PvfTutorialCatalog? tutorial, byte[] keys, CancellationToken ct)
	{
		if (options.TutorialRoomsEnabled && !connection.TutorialClearSent && connection.LoadingReplySent && connection.SceneRoomIndex == PvfTutorialCatalog.LastRoom(connection.TutorialDungeonId, tutorial, options.TutorialLastRoomIndex) && IsClear(connection))
		{
			byte[] array = Convert.FromHexString(options.TutorialClearBodyHex);
			if (array.Length != 16)
			{
				throw new InvalidOperationException("Invalid configured tutorial clear body");
			}
			connection.TutorialClearSent = true;
			await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 31, Cn115PacketCipher.Transform(keys, 31, array, encrypt: true)), "CN115 final tutorial room clear (configured opaque fields)", ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}
}
