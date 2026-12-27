using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class OculusEncounter
{
	public sealed record Checkpoint(OculusBoard.Checkpoint Board, SemiraidEncounter.Checkpoint Combat);

	private readonly SemiraidEncounter combat;

	public OculusBoard Board { get; }

	public int Room => combat.Room;

	public PvfSeonDungeon.Cell Cell => new PvfSeonDungeon.Cell(Current.Map.Prefix[0], Current.Map.Prefix[1]);

	public QuestAdventureRoom Current => combat.Current;

	public PvfLegacyRaidScene Scene => combat.Scene;

	public bool Cleared => combat.Cleared;

	public bool Complete => Board.Complete;

	public IReadOnlySet<SemiraidEncounter.Death> Deaths => combat.Deaths;

	public OculusEncounter(PvfOculusCatalog rules, OculusBoard board, PvfOculusTemplate template)
	{
		Board = OculusBoard.Restore(rules, board.Capture());
		combat = new SemiraidEncounter(PvfOculusAdventure.Compose(rules, Board, template), requireClear: false, 0);
		if (Cell != rules.Modes[board.Mode].Entrances[0])
		{
			throw Bad("start cell");
		}
		ClearRoom();
	}

	private OculusEncounter(OculusBoard board, SemiraidEncounter encounter)
	{
		Board = board;
		combat = encounter;
	}

	public bool ActorAlive(int room, int slot)
	{
		return combat.ActorAlive(room, -1, slot);
	}

	public bool Kill(int room, int slot, uint monster)
	{
		if (Complete || !combat.Kill(room, -1, slot, monster))
		{
			return false;
		}
		ClearRoom();
		return true;
	}

	public bool Move(int x, int y, bool allowUncleared = false)
	{
		if (!Board.CanMove(Cell, new PvfSeonDungeon.Cell(x, y), Cleared | allowUncleared) || !combat.Move(x, y, nextLayer: false, allowUncleared))
		{
			return false;
		}
		ClearRoom();
		return true;
	}

	private void ClearRoom()
	{
		if (Cleared)
		{
			Board.Clear(Cell);
		}
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Board.Capture(), combat.Capture());
	}

	public static OculusEncounter Restore(PvfOculusCatalog rules, PvfOculusTemplate template, Checkpoint saved)
	{
		OculusBoard oculusBoard = OculusBoard.Restore(rules, saved.Board);
		PvfLegacyRaidScene pvfLegacyRaidScene = PvfOculusAdventure.Compose(rules, oculusBoard, template);
		if (JsonSerializer.Serialize(pvfLegacyRaidScene) != JsonSerializer.Serialize(saved.Combat.Scene))
		{
			// Only admit a saved scene produced by the exact previous builder for this board.
            var legacy = PvfOculusAdventure.Compose(rules, oculusBoard, template, legacy: true);
            if (JsonSerializer.Serialize(legacy) != JsonSerializer.Serialize(saved.Combat.Scene))
                throw Bad("changed encounter scene");
            saved = saved with { Combat = saved.Combat with { Scene = pvfLegacyRaidScene } };
		}
		SemiraidEncounter semiraidEncounter = SemiraidEncounter.Restore(saved.Combat);
		OculusEncounter oculusEncounter = new OculusEncounter(oculusBoard, semiraidEncounter);
		if (!oculusBoard.CanVisit(oculusEncounter.Cell) || saved.Combat.Layers.Count != 0)
		{
			throw Bad("current floor");
		}
		foreach (var room in pvfLegacyRaidScene.Profile.Rooms.Select((QuestAdventureRoom r, int i) => (r: r, i: i)))
		{
			PvfSeonDungeon.Cell cell = new PvfSeonDungeon.Cell(room.r.Map.Prefix[0], room.r.Map.Prefix[1]);
			if (saved.Combat.Deaths.Any((SemiraidEncounter.Death d) => d.Room == room.i) && !oculusBoard.CanVisit(cell))
			{
				throw Bad("unreachable death");
			}
			bool flag = room.r.Map.Records.Select((byte[] r, int slot) => (r: r, slot: slot)).All(((byte[] r, int slot) p) => room.r.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(p.r.AsSpan(6))) || saved.Combat.Deaths.Contains(new SemiraidEncounter.Death(room.i, -1, p.slot)));
			if ((oculusBoard.Cleared.Contains(cell) && !flag) || (((cell == oculusEncounter.Cell) & flag) && !oculusBoard.Cleared.Contains(cell)))
			{
				throw Bad("room progress");
			}
		}
		if (oculusBoard.Complete != semiraidEncounter.Defeated)
		{
			throw Bad("boss progress");
		}
		return oculusEncounter;
	}

	private static InvalidDataException Bad(string why)
	{
		return new InvalidDataException("Invalid Oculus encounter " + why);
	}
}
