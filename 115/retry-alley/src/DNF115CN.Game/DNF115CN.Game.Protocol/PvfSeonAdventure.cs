using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSeonAdventure(PvfGameContent content, PvfAdventureEnvelope envelope)
{
	public PvfSeonProfile Dusk(byte difficulty, Random random)
	{
		PvfNoblesseDuskCatalog noblesseDusk = content.GetNoblesseDusk();
		PvfSeonProfile pvfSeonProfile = Create(noblesseDusk.Common, difficulty, random);
		if (!pvfSeonProfile.ClearMonsters.Contains(noblesseDusk.BossMonster))
		{
			throw new InvalidDataException("Dusk final boss is missing");
		}
		foreach (PvfSeonDungeon.Cell cell in noblesseDusk.BonusCells)
		{
			QuestAdventureRoom questAdventureRoom = pvfSeonProfile.Profile.Rooms.Single((QuestAdventureRoom r) => r.Map.Prefix[0] == cell.X && r.Map.Prefix[1] == cell.Y);
			string path = content.Documents.Resolve("map", content.Documents.Index("map")[checked((int)questAdventureRoom.Map.MapId)]);
			int[] array = PvfSpecialFields.Integers(content.Source.Read(path), "event monster position");
			if (array.Length < 3 || array.Length % 3 != 0)
			{
				throw new InvalidDataException("Dusk bonus cell lacks event spawn position");
			}
		}
		return pvfSeonProfile with
		{
			BonusCells = noblesseDusk.BonusCells.ToArray()
		};
	}

	public PvfSeonProfile WhiteCloud(byte difficulty, Random random)
	{
		PvfWhiteCloudCatalog whiteCloud = content.GetWhiteCloud();
		PvfSeonProfile pvfSeonProfile = Create(whiteCloud.Common, difficulty, random);
		foreach (PvfWhiteCloudCatalog.Monster monster in whiteCloud.Monsters.Where((PvfWhiteCloudCatalog.Monster m) => m.Grade != "normal"))
		{
			QuestAdventureRoom room = pvfSeonProfile.Profile.Rooms.Single((QuestAdventureRoom r) => r.Map.Prefix[0] == monster.Cell.X && r.Map.Prefix[1] == monster.Cell.Y);
			if (monster.Codes.Any((uint code) => !room.Map.Records.Any((byte[] r) => BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) == code)))
			{
				throw new InvalidDataException("White Cloud authored encounter missing from room");
			}
		}
		return pvfSeonProfile;
	}

	public PvfSeonProfile Solidaris(byte difficulty, Random random)
	{
		PvfSolidarisCatalog rules = content.GetSolidaris();
		PvfSeonProfile pvfSeonProfile = Create(rules.Common, difficulty, random);
		PvfToken[] array = content.Source.Read("contents/2023/seon/solidaris/monster/yujin/action/incomming/incomming.act").ToArray();
		int num = Array.FindIndex(array, (PvfToken t) => t.Kind == 3 && t.Text == "[IS INDEX]");
		if (num < 0 || !array[num + 1].IsInteger)
		{
			throw new InvalidDataException("Missing Yujin authored arrival marker");
		}
		int bits = array[num + 1].Bits;
		PvfSeonDungeon.Cell[] array2 = rules.Layouts[difficulty].Where((PvfSolidarisCatalog.Layout l) => l.Yujin).SelectMany((PvfSolidarisCatalog.Layout l) => rules.Candidates[l.Candidate]).Distinct()
			.ToArray();
		PvfSeonDungeon.Cell[] array3 = array2;
		foreach (PvfSeonDungeon.Cell cell in array3)
		{
			QuestAdventureRoom questAdventureRoom = pvfSeonProfile.Profile.Rooms.Single((QuestAdventureRoom r) => SeonCell(r) == cell);
			string path = content.Documents.Resolve("map", content.Documents.Index("map")[checked((int)questAdventureRoom.Map.MapId)]);
			PvfToken[] tokens = content.Source.Read(path).ToArray();
			int[] array4 = PvfSpecialFields.Integers(tokens, "passive object");
			int[] array5 = PvfSpecialFields.Integers(tokens, "event monster position");
			if (array4.Length % 4 != 0 || !array4.Where((int _, int i) => i % 4 == 0).Contains(bits) || array5.Length < 3 || array5.Length % 3 != 0)
			{
				throw new InvalidDataException("Yujin route lacks authored marker/event spawn position");
			}
		}
		return pvfSeonProfile with
		{
			YujinCells = array2
		};
		static PvfSeonDungeon.Cell SeonCell(QuestAdventureRoom r)
		{
			return new PvfSeonDungeon.Cell(r.Map.Prefix[0], r.Map.Prefix[1]);
		}
	}

	private PvfSeonProfile Create(PvfSeonDungeon rules, byte difficulty, Random random)
	{
		return new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>())).BuildSeon(rules, difficulty, random, envelope);
	}
}
