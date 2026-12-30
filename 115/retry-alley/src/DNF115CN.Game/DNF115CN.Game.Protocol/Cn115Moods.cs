using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

// Fixed 56.2.17.0 PVF catalog from etc/emotionexpressiondata.etc.
// [SERVER_POLICY] Normal moods persist until cleared. Native opcode remains unbound.


/// <summary>
/// 心情状态。Mood = 0 表示无心情；Source 记录授予者（称号 id 或礼盒物品 id，可为 0）。
/// </summary>
public sealed record MoodStateCn115(long Account, long Character, int Mood, long Source, long ObtainedAt)
{
	public static MoodStateCn115 None(long account, long character)
	{
		return new MoodStateCn115(account, character, 0, 0L, 0L);
	}

	public bool HasMood => Mood > 0;
}

public enum MoodStatus
{
	Applied = 1,
	Cleared = 2,
	UnknownMood = 3,
	CatalogUnavailable = 4,
	InvalidIdentity = 5
}

public sealed record MoodOutcome(MoodStatus Status, MoodStateCn115? State = null)
{
	public bool Ok => Status is MoodStatus.Applied or MoodStatus.Cleared;
}

public sealed class Cn115MoodStore(SqliteConnectionFactory factory)
{
	private readonly object gate = new();

	private bool migrated;

	public void EnsureSchema()
	{
		lock (gate)
		{
			if (migrated)
			{
				return;
			}
			using SqliteConnection connection = factory.Open();
			using SqliteCommand command = connection.CreateCommand();
			command.CommandText = """
				CREATE TABLE IF NOT EXISTS cn115_character_mood(
					character_id INTEGER PRIMARY KEY,
					account_id   INTEGER NOT NULL,
					mood         INTEGER NOT NULL CHECK(mood > 0),
					source       INTEGER NOT NULL DEFAULT 0,
					obtained_at  INTEGER NOT NULL
				);
				""";
			command.ExecuteNonQuery();
			migrated = true;
		}
	}

	public MoodStateCn115 Read(long account, long character)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT mood,source,obtained_at FROM cn115_character_mood WHERE character_id=$c AND account_id=$a";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$a", account);
		using SqliteDataReader reader = command.ExecuteReader();
		if (!reader.Read())
		{
			return MoodStateCn115.None(account, character);
		}
		return new MoodStateCn115(account, character, reader.GetInt32(0), reader.GetInt64(1), reader.GetInt64(2));
	}

	public void Set(long account, long character, int mood, long source, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_character_mood(character_id,account_id,mood,source,obtained_at)
			VALUES($c,$a,$m,$s,$now)
			ON CONFLICT(character_id) DO UPDATE SET
				mood=excluded.mood, source=excluded.source, obtained_at=excluded.obtained_at
			""";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$m", mood);
		command.Parameters.AddWithValue("$s", source);
		command.Parameters.AddWithValue("$now", now);
		command.ExecuteNonQuery();
	}

	public bool Clear(long account, long character)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "DELETE FROM cn115_character_mood WHERE character_id=$c AND account_id=$a";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$a", account);
		return command.ExecuteNonQuery() > 0;
	}
}

public sealed class Cn115Moods(Cn115MoodStore store, IProtocolLog log)
{
	/// <summary>Explicit normal mood IDs from the pinned PVF EMOTION INFO table.</summary>
	public static readonly IReadOnlyDictionary<int, string> PvfMoods = new Dictionary<int, string>
	{
		[1] = "joy",
		[2] = "love",
		[3] = "fun",
		[4] = "grief",
		[5] = "anger",
		[6] = "annoyed",
		[7] = "busy",
		[8] = "complex",
		[9] = "gloom",
		[10] = "challenge",
		[11] = "withyou",
		[12] = "curseontower",
		[13] = "ancientdungeon",
		[14] = "dimension",
		[15] = "selfregard",
		[16] = "autumn",
		[17] = "hungry",
		[18] = "collect",
		[19] = "aradnoble",
		[20] = "hurtedmind",
		[21] = "godofwar",
		[22] = "garbage",
		[23] = "curious",
		[24] = "spring",
		[25] = "perceive",
		[26] = "jealious",
		[27] = "lively",
		[28] = "comfortable",
		[29] = "cool",
		[30] = "ominousness",
		[31] = "wish",
		[32] = "purity",
		[33] = "charisma",
		[34] = "DnfFairyBack_07",
		[35] = "SageOfArad01_00",
		[36] = "MoneyPaper",
		[37] = "GuildSaver_00",
		[38] = "GrowthCapsule_00",
		[39] = "stuck_00",
		[40] = "HotDebut_00",
		[41] = "ColdThanIceBottom_06",
		[42] = "FateDiceA_00",
		[43] = "EpicTwinkle_00",
		[44] = "sportsman_03",
		[45] = "IFLDBottom_00",
		[46] = "AngerFire_00",
		[47] = "DarkEnergy_00",
	};

	private static readonly IReadOnlyDictionary<string, string> NormalAnimations = new Dictionary<string, string>(StringComparer.Ordinal)
	{
		["joy"] = "Common/EmotionExpression/joy_normal.ani",
		["love"] = "Common/EmotionExpression/love_normal.ani",
		["fun"] = "Common/EmotionExpression/fun_normal.ani",
		["grief"] = "Common/EmotionExpression/grief_normal.ani",
		["anger"] = "Common/EmotionExpression/anger_normal.ani",
		["annoyed"] = "Common/EmotionExpression/annoyed_normal.ani",
		["busy"] = "Common/EmotionExpression/busy_normal.ani",
		["complex"] = "Common/EmotionExpression/complex_normal.ani",
		["gloom"] = "Common/EmotionExpression/gloom_normal.ani",
		["challenge"] = "Common/EmotionExpression/challenge_normal.ani",
		["withyou"] = "Common/EmotionExpression/withyou_normal.ani",
		["curseontower"] = "Common/EmotionExpression/curseontower_normal.ani",
		["ancientdungeon"] = "Common/EmotionExpression/ancientdungeon_normal.ani",
		["dimension"] = "Common/EmotionExpression/dimension_normal.ani",
		["selfregard"] = "Common/EmotionExpression/selfregard_normal.ani",
		["autumn"] = "Common/EmotionExpression/autumn_normal.ani",
		["hungry"] = "Common/EmotionExpression/hungry_normal.ani",
		["collect"] = "Common/EmotionExpression/collect_normal.ani",
		["aradnoble"] = "Common/EmotionExpression/aradnoble_normal.ani",
		["hurtedmind"] = "Common/EmotionExpression/hurtedmind_normal.ani",
		["godofwar"] = "Common/EmotionExpression/godofwar_normal.ani",
		["garbage"] = "Common/EmotionExpression/garbage_normal.ani",
		["curious"] = "Common/EmotionExpression/curious_normal.ani",
		["spring"] = "Common/EmotionExpression/spring_normal.ani",
		["perceive"] = "Common/EmotionExpression/perceive_normal.ani",
		["jealious"] = "Common/EmotionExpression/jealious_normal.ani",
		["lively"] = "Common/EmotionExpression/lively_normal.ani",
		["comfortable"] = "Common/EmotionExpression/comfortable_normal.ani",
		["cool"] = "Common/EmotionExpression/cool_normal.ani",
		["ominousness"] = "Common/EmotionExpression/ominousness_normal.ani",
		["wish"] = "Common/EmotionExpression/wish_normal.ani",
		["purity"] = "Common/EmotionExpression/purity_normal.ani",
		["charisma"] = "Common/EmotionExpression/charisma_normal.ani",
		["DnfFairyBack_07"] = "Common/EmotionExpression/DnfFairyBack_07.ani",
		["SageOfArad01_00"] = "Common/EmotionExpression/SageOfArad02_00.ani",
		["MoneyPaper"] = "Common/EmotionExpression/MoneyPaper.ani",
		["GuildSaver_00"] = "Common/EmotionExpression/GuildSaver_00.ani",
		["GrowthCapsule_00"] = "Common/EmotionExpression/GrowthCapsule_00.ani",
		["stuck_00"] = "Common/EmotionExpression/stuck_loop_00.ani",
		["HotDebut_00"] = "Common/EmotionExpression/HotDebut_00.ani",
		["ColdThanIceBottom_06"] = "Common/EmotionExpression/ColdThanIceBottom_06.ani",
		["FateDiceA_00"] = "Common/EmotionExpression/FateDiceB_00.ani",
		["EpicTwinkle_00"] = "Common/EmotionExpression/EpicTwinkle_00.ani",
		["sportsman_03"] = "Common/EmotionExpression/sportsman_03.ani",
		["IFLDBottom_00"] = "Common/EmotionExpression/IFLDBottom_00.ani",
		["AngerFire_00"] = "Common/EmotionExpression/AngerFire_00.ani",
		["DarkEnergy_00"] = "Common/EmotionExpression/DarkEnergy_00.ani",
	};

	public static string AnimationPath(string key) => NormalAnimations.TryGetValue(key, out string? path)
		? path : throw new ArgumentOutOfRangeException(nameof(key));

	public IReadOnlyDictionary<int, string>? Catalog { get; init; }

	public Func<long> Clock { get; init; } = static () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	private IReadOnlyDictionary<int, string> Effective => Catalog ?? PvfMoods;

	public IReadOnlyList<(int Id, string Key)> Available()
	{
		return Effective.OrderBy(static p => p.Key).Select(static p => (p.Key, p.Value)).ToArray();
	}

	public MoodStateCn115 Current(long account, long character)
	{
		return store.Read(account, character);
	}

	/// <summary>设置心情。mood = 0 走清除；未知 id 拒绝，不落库。</summary>
	public MoodOutcome Apply(long account, long character, int mood, long source = 0L)
	{
		if (account <= 0 || character <= 0)
		{
			return new MoodOutcome(MoodStatus.InvalidIdentity);
		}
		if (mood == 0)
		{
			bool removed = store.Clear(account, character);
			log.Write(ProtocolLogLevel.Info, "MOOD", $"character={character} cleared={removed}", 0L);
			return new MoodOutcome(MoodStatus.Cleared, MoodStateCn115.None(account, character));
		}
		if (!Effective.ContainsKey(mood))
		{
			return new MoodOutcome(MoodStatus.UnknownMood);
		}
		MoodStateCn115 current = store.Read(account, character);
		if (current.Mood == mood)
		{
			// 幂等：同一心情不刷新获得时间（否则「限时心情」语义会被重放拖长）。
			return new MoodOutcome(MoodStatus.Applied, current);
		}
		long now = Clock();
		store.Set(account, character, mood, source, now);
		MoodStateCn115 applied = new MoodStateCn115(account, character, mood, source, now);
		log.Write(ProtocolLogLevel.Info, "MOOD", $"character={character} mood={mood}({Effective[mood]}) source={source}", 0L);
		return new MoodOutcome(MoodStatus.Applied, applied);
	}
}

/// <summary>
/// 心情处理器骨架。opcode 未取证 ⇒ 不实现 IGameMessageHandler，不注册。
/// </summary>
public sealed class Cn115MoodHandler(Cn115Moods moods, ICharacterStore characters, IProtocolLog log)
{
	
	public const ushort RequestOpCode = Cn115AvatarFamilyWire.PendingOpCode;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		// Local mood changes use GmSocialApi; no pinned game request is bound.
		// Fail explicitly if a custom host calls an unbound adapter directly.
		ct.ThrowIfCancellationRequested();
		throw new NotSupportedException("Cn115Moods has no native request binding in this baseline.");
	}
}
