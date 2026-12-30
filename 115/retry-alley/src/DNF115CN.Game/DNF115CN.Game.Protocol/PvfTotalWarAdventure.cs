using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class PvfTotalWarAdventure(PvfGameContent content, PvfAdventureEnvelope envelope)
{
	public QuestAdventureProfile Build(TotalWarBattlefield field)
	{
		return new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>())).BuildTotalWar(content.GetTotalWar(), field, envelope);
	}

	public QuestAdventureProfile Prepare(TotalWarRun run)
	{
		TotalWarRun.SceneSet scenes = run.Scenes;
		if ((object)scenes != null && scenes.ContentFingerprint != content.Source.Fingerprint)
		{
			throw new InvalidDataException("Total War scene content changed since admission");
		}
		TotalWarBattlefield totalWarBattlefield = (((object)scenes == null) ? run.Battlefield : TotalWarBattlefield.Restore(content.GetTotalWar(), scenes.Origin));
		QuestAdventureProfile questAdventureProfile = Build(totalWarBattlefield);
		TotalWarRun.SceneSet value = Manifest(questAdventureProfile, totalWarBattlefield, content.Source.Fingerprint);
		if ((object)scenes == null)
		{
			run.BindScenes(value);
			return questAdventureProfile;
		}
		if (!((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(scenes).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(value)))
		{
			throw new InvalidDataException("Total War room templates differ from admission");
		}
		return questAdventureProfile;
	}

	public static TotalWarRun.SceneSet Manifest(QuestAdventureProfile profile, TotalWarBattlefield origin, string fingerprint)
	{
		return new TotalWarRun.SceneSet(fingerprint, origin.Capture(), profile.Rooms.Select(delegate(QuestAdventureRoom room)
		{
			StartMapCn115.Body map = room.Map;
			PvfTotalWarCatalog.Cell cell = new PvfTotalWarCatalog.Cell(map.Prefix[0], map.Prefix[1]);
			int[] special = origin.Actors(cell);
			return checked(new TotalWarRun.Scene(cell, (int)map.MapId, map.Records.Select(delegate(byte[] r, int slot)
			{
				int num = (int)BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8));
				return new TotalWarRun.SceneActor(slot, num, !room.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))), special.Contains(num));
			}).ToArray()));
		}).ToArray());
	}
}
