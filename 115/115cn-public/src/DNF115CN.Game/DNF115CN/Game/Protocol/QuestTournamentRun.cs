using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class QuestTournamentRun
{
	public TournamentParticipant[][] Rounds { get; }

	public TournamentCard[][] Cards { get; }

	public uint Seed { get; }

	public int CompletedRounds { get; set; }

    public uint RewardExperience { get; set; }

	public bool CardsOpened { get; set; }

	public int[] Selected { get; } = new int[2] { -1, -1 };

	public bool Claimed => Selected.All((int i) => i >= 0);

	public Task? RefreshTask { get; set; }

	public QuestTournamentRun(QuestTournament spec, int level, Random random, Cn115GmMaterialRules? materials = null)
	{
		QuestTournamentRun questTournamentRun = this;
		Seed = (uint)random.Next();
		List<TournamentParticipant> list = spec.Enemies.OrderBy((TournamentParticipant _) => random.Next()).ToList();
		TournamentParticipant tournamentParticipant = list.MinBy((TournamentParticipant e) => e.Strength);
		list.Remove(tournamentParticipant);
		int num = random.Next(16);
		TournamentParticipant[] array = new TournamentParticipant[16];
		array[num] = new TournamentParticipant(0u, 0);
		array[num ^ 1] = tournamentParticipant;
		int num2 = 0;
		int num3 = 0;
		for (; num2 < 16; num2++)
		{
			if ((object)array[num2] == null)
			{
				array[num2] = list[num3++];
			}
		}
		Rounds = new TournamentParticipant[4][];
		Rounds[0] = array;
		int round;
		for (round = 1; round < 4; round++)
		{
			Rounds[round] = Enumerable.Range(0, Rounds[round - 1].Length / 2).Select((int i) =>
			{
				TournamentParticipant tournamentParticipant2 = questTournamentRun.Rounds[round - 1][i * 2];
				TournamentParticipant tournamentParticipant3 = questTournamentRun.Rounds[round - 1][i * 2 + 1];
				return (tournamentParticipant2.Code != 0) ? ((tournamentParticipant3.Code != 0) ? ((tournamentParticipant2.Strength <= tournamentParticipant3.Strength) ? ((tournamentParticipant2.Strength >= tournamentParticipant3.Strength) ? ((random.Next(2) != 0) ? tournamentParticipant3 : tournamentParticipant2) : tournamentParticipant3) : tournamentParticipant2) : tournamentParticipant3) : tournamentParticipant2;
			}).ToArray();
		}
		uint count = checked((uint)level * spec.GoldRate);
		Cards = new TournamentCard[2][]
		{
			new TournamentCard[2]
			{
				new TournamentCard(0u, count),
				new TournamentCard(0u, count)
			},
			new TournamentCard[2]
			{
				Material(),
				Material()
			}
		};
		if ((object)materials == null)
		{
			return;
		}
		for (int num4 = 0; num4 < Cards[1].Length; num4++)
		{
			PvfContentRewardRecipe.Selection[] array2 = materials.Roll(Seed, "tournament:" + num4);
			if (array2.Length > 1)
			{
				throw new InvalidDataException("Tournament cards support one material kind");
			}
			Cards[1][num4] = ((array2.Length == 0) ? new TournamentCard(0u, 0u) : new TournamentCard(array2[0].Item, array2[0].Count));
		}
		TournamentCard Material()
		{
			int num5 = random.Next(spec.Rewards.Sum((TournamentItem r) => r.Weight));
			TournamentItem[] rewards = spec.Rewards;
			foreach (TournamentItem tournamentItem in rewards)
			{
				num5 -= tournamentItem.Weight;
				if (num5 < 0)
				{
					return new TournamentCard(tournamentItem.Item, tournamentItem.Count);
				}
			}
			throw new InvalidDataException("Invalid tournament reward weights");
		}
	}

	public QuestAdventureProfile Populate(QuestAdventureProfile profile)
	{
		byte[][] array = new byte[4][];
		for (int i = 0; i < 4; i++)
		{
			TournamentParticipant tournamentParticipant = Rounds[i][Array.FindIndex(Rounds[i], (TournamentParticipant a) => a.Code == 0) ^ 1];
			byte[] array2 = new byte[22];
			BinaryPrimitives.WriteUInt16LittleEndian(array2, (ushort)i);
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(2), (uint)i);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(6), (ushort)(i + 1));
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(8), tournamentParticipant.Code);
			array2[12] = profile.BasisLevel;
			array2[13] = (byte)((i == 3) ? 3u : 0u);
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(17), 100u);
			array[i] = array2;
		}
		QuestAdventureRoom questAdventureRoom = profile.Rooms[0];
		StartMapCn115.Body map = questAdventureRoom.Map;
		BinaryPrimitives.WriteInt16LittleEndian(map.Prefix.AsSpan(19), profile.Tournament.X);
		BinaryPrimitives.WriteInt16LittleEndian(map.Prefix.AsSpan(21), profile.Tournament.Y);
		return profile with
		{
			Rooms = new QuestAdventureRoom[1] { questAdventureRoom with
			{
				BodyHex = Convert.ToHexString(StartMapCn115.Build(map with
				{
					Records = array
				}, questAdventureRoom.Compressed)),
				NonBlockingEntities = Array.Empty<ushort>(),
				ClearSignalEntities = Array.Empty<ushort>()
			} }
		};
	}

	public static TournamentActor[] Actors(QuestAdventureState run)
	{
		return run.Profile.Rooms[0].Map.Records.Select((byte[] r) => new TournamentActor(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)), BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)), r[12], r[13])).ToArray();
	}
}
