#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Full official-parity runtime for event 2966 (艾娜的奇迹加速特训营 / BoostUpPass).
/// Tracks per-character EXP/level (1..20), certificate purchase (106974 / 490720095) + purchase box (490720096),
/// daily free/paid login rewards (490720097 / 490720098), level 1..20 free/paid rewards,
/// claim-all, guide/splash bitmask (C681), and Conquest/Legion/Raid extra rewards.
/// </summary>
public sealed class Cn115BoostUpPass
{
	private sealed class CharacterState
	{
		public int Level { get; set; } = 1;

		public int Exp { get; set; }

		public bool Paid { get; set; }

		public bool PurchaseRewardSent { get; set; }

		public string LoginDay { get; set; } = "";

		public bool FreeLoginClaimed { get; set; }

		public bool PaidLoginClaimed { get; set; }

		public uint FreeLevelsMask { get; set; }

		public uint PaidLevelsMask { get; set; }

		public byte GuideMask { get; set; }
	}

	private sealed class AccountState
	{
		public Dictionary<long, CharacterState> Characters { get; set; } = new();
	}

	private const int MailLifetimeSeconds = 2592000;

	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

	private readonly SqliteActivityEventStore store;
	private readonly Func<uint, uint, IReadOnlyList<MailAttachment>?> plan;
	private readonly Func<PvfBoostUpPass?> scripts;
	private readonly Func<IReadOnlyCollection<ushort>> active;
	private readonly IProtocolLog log;
	private readonly TimeSpan offset;
	private readonly TimeSpan reset;

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	/// <summary>
	/// Official DNF restricts BoostUpPass HUD & certificate to BoostUp characters (event 662).
	/// When null, all characters are treated as eligible.
	/// </summary>
	public Func<CharacterRecord, bool>? IsEligible { get; set; }

	private long Now => Clock.GetUtcNow().ToUnixTimeSeconds();

	public Cn115BoostUpPass(
		SqliteActivityEventStore store,
		Func<uint, uint, IReadOnlyList<MailAttachment>?> plan,
		Func<PvfBoostUpPass?> scripts,
		Func<IReadOnlyCollection<ushort>> active,
		Cn115FatigueOptions day,
		IProtocolLog log)
	{
		if (day.UtcOffsetMinutes < -840 || day.UtcOffsetMinutes > 840 || day.ResetHour < 0 || day.ResetHour > 23)
		{
			throw new InvalidDataException("Invalid game day policy");
		}
		this.store = store;
		this.plan = plan;
		this.scripts = scripts;
		this.active = active;
		this.log = log;
		offset = TimeSpan.FromMinutes(day.UtcOffsetMinutes);
		reset = TimeSpan.FromHours(day.ResetHour);
	}

	public PvfBoostUpPass? ActiveScript()
	{
		if (!active().Contains((ushort)BoostUpPassCn115.EventId))
		{
			return null;
		}
		return scripts();
	}

	public bool IsCertificateItem(uint item)
	{
		PvfBoostUpPass? script = scripts();
		return script != null && script.CertificateItem == item;
	}

	public bool OwnsPaidTier(long account, long character)
	{
		PvfBoostUpPass? script = ActiveScript();
		if (script == null)
		{
			return false;
		}
		AccountState state = Load(account, script).State;
		return state.Characters.TryGetValue(character, out CharacterState? cs) && cs.Paid;
	}

	public bool Eligible(CharacterRecord character) =>
		IsEligible == null || IsEligible(character);

	public ActivityStateGrant? PaidTierGrant(CharacterRecord character, uint item)
	{
		PvfBoostUpPass? script = ActiveScript();
		if (script == null || script.CertificateItem != item || !Eligible(character))
		{
			return null;
		}
		return new ActivityStateGrant(script.Event, script.Edition, (string? json) =>
		{
			AccountState accountState = json == null
				? new AccountState()
				: JsonSerializer.Deserialize<AccountState>(json, Json) ?? new AccountState();
			CharacterState cs = GetOrCreate(accountState, character.Id);
			if (cs.Paid)
			{
				return null;
			}
			cs.Paid = true;
			return JsonSerializer.Serialize(accountState, Json);
		});
	}

	public async Task EnsurePurchaseRewardAndNotifyAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		PvfBoostUpPass? script = ActiveScript();
		if (script == null || !Eligible(character))
		{
			return;
		}
		EnsurePurchaseReward(character, script);
		await SendStateAsync(connection, character, script, ct);
	}

	public async Task SendTownAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		PvfBoostUpPass? script = ActiveScript();
		if (script == null || !Eligible(character))
		{
			return;
		}
		EnsurePurchaseReward(character, script);
		await SendStateAsync(connection, character, script, ct);
	}

	public async Task<bool> HandleAsync(
		GameConnectionState connection,
		CharacterRecord character,
		ushort opcode,
		ActivityEventCn115.Command command,
		CancellationToken ct)
	{
		if (command.Event != BoostUpPassCn115.EventId)
		{
			return false;
		}
		PvfBoostUpPass? script = ActiveScript();
		if (script == null)
		{
			return false;
		}

		if (opcode == 681)
		{
			if (command.Word(0) == 1u)
			{
				byte mask = (byte)(command.Word(1) & 0xffu);
				var owner = Cn110ProjectionIdentityR1680.Capture(connection, character);
				if (!Cn110ProjectionIdentityR1680.Owns(connection, character, owner)) return true;
				bool saved = Update(character.AccountId, script, state =>
				{
					CharacterState cs = GetOrCreate(state, character.Id);
					byte updated = (byte)(cs.GuideMask | mask);
					if (updated == cs.GuideMask)
					{
						return false;
					}
					cs.GuideMask = updated;
					return true;
				});
				// Update returns false both for a duplicate mask and for failed optimistic writes.
				if (!saved && (GetOrCreate(Load(character.AccountId, script).State, character.Id).GuideMask & mask) != mask)
				{
					await SendReplyAsync(connection, 681, ActivityClaimStatus.Conflict, [], ct);
					return true;
				}
				await SendStateAsync(connection, character, script, ct);
				if (!Cn110ProjectionIdentityR1680.Owns(connection, character, owner)) return true;
				await SendReplyAsync(connection, 681, ActivityClaimStatus.Applied, [1u, mask], ct);
				return true;
			}
			await SendReplyAsync(connection, 681, ActivityClaimStatus.Conflict, Array.Empty<uint>(), ct);
			return true;
		}

		if (opcode == 680)
		{
			if (!Eligible(character))
			{
				await SendReplyAsync(connection, 680, ActivityClaimStatus.Conflict, Array.Empty<uint>(), ct);
				return true;
			}

			uint mode = command.Word(0);
			if (mode == 0u)
			{
				uint tier = command.Word(1);
				ActivityClaimStatus status = ClaimLoginReward(character, script, tier);
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2966 login claim char={character.Id} tier={tier} result={status}", connection.ConnectionId);
				await SendStateAsync(connection, character, script, ct);
				await SendReplyAsync(connection, 680, status, [0u, tier], ct);
				return true;
			}

			if (mode == 1u)
			{
				uint tier = command.Word(1);
				uint levelWord = command.Word(2);
				ActivityClaimStatus status = levelWord == uint.MaxValue
					? ClaimAllLevelRewards(character, script)
					: ClaimSingleLevelReward(character, script, tier, (int)Math.Min(levelWord, int.MaxValue));
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2966 level claim char={character.Id} tier={tier} level={(levelWord == uint.MaxValue ? "all" : levelWord.ToString(CultureInfo.InvariantCulture))} result={status}", connection.ConnectionId);
				await SendStateAsync(connection, character, script, ct);
				await SendReplyAsync(connection, 680, status, [1u, tier, levelWord], ct);
				return true;
			}

			await SendReplyAsync(connection, 680, ActivityClaimStatus.Conflict, Array.Empty<uint>(), ct);
			return true;
		}

		return false;
	}

	public async Task RecordDungeonAsync(
		GameConnectionState connection,
		CharacterRecord character,
		int dungeonId,
		string run,
		CancellationToken ct)
	{
		PvfBoostUpPass? script = ActiveScript();
		if (script == null || !Eligible(character) || string.IsNullOrWhiteSpace(run))
		{
			return;
		}
		int exp = script.DungeonMissionExp(dungeonId);
		if (exp <= 0)
		{
			return;
		}
		await ApplyMissionExpAsync(connection, character, script, $"c{character.Id}:dungeon:{dungeonId}:{run}", exp, null, ct);
	}

	public async Task RecordContentAsync(
		GameConnectionState connection,
		CharacterRecord character,
		string content,
		int dungeonId,
		string run,
		CancellationToken ct)
	{
		PvfBoostUpPass? script = ActiveScript();
		if (script == null || !Eligible(character) || string.IsNullOrWhiteSpace(run))
		{
			return;
		}

		int exp = 0;
		ActivityRewardItem? extra = null;
		int? semiRaidId = ResolveSemiRaidContentId(content, dungeonId);
		if (IsConquestContent(content))
		{
			exp = script.ConquestMissionExp();
			if (semiRaidId.HasValue)
			{
				extra = script.FindSemiRaidExtraReward(semiRaidId.Value);
			}
		}
		else if (ResolveLegionId(content) is int legionId)
		{
			exp = script.LegionMissionExp(legionId);
			extra = script.FindSemiRaidExtraReward(legionId);
		}
		else if (dungeonId > 0)
		{
			exp = script.DungeonMissionExp(dungeonId);
		}

		if (exp <= 0 && extra == null)
		{
			return;
		}

		await ApplyMissionExpAsync(connection, character, script, $"c{character.Id}:content:{content}:{run}", exp, extra, ct);
	}

	public async Task RecordRaidAsync(
		GameConnectionState connection,
		CharacterRecord character,
		int raid,
		string difficulty,
		bool inae,
		string run,
		CancellationToken ct)
	{
		PvfBoostUpPass? script = ActiveScript();
		if (script == null || !Eligible(character) || string.IsNullOrWhiteSpace(run))
		{
			return;
		}
		int raidId = inae ? 13 : raid;
		int exp = script.RaidMissionExp(raidId);
		int diffIndex = ResolveRaidDifficulty(difficulty);
		ActivityRewardItem? extra = script.FindRaidExtraReward(raidId, diffIndex);
		if (exp <= 0 && extra == null)
		{
			return;
		}
		await ApplyMissionExpAsync(connection, character, script, $"c{character.Id}:raid:{raidId}:{diffIndex}:{run}", exp, extra, ct);
	}

	private async Task ApplyMissionExpAsync(
		GameConnectionState connection,
		CharacterRecord character,
		PvfBoostUpPass script,
		string claimKey,
		int rawExp,
		ActivityRewardItem? extraReward,
		CancellationToken ct)
	{
		int gainedExp = rawExp > 0 ? (int)Math.Min(int.MaxValue, Cn110ActivityReliefR1700.Progress(rawExp)) : 0;
		ActivityClaimStatus status = ActivityClaimStatus.Conflict;
		for (int attempt = 0; attempt < 3; attempt++)
		{
			(ActivityEventRecord? record, AccountState state) = Load(character.AccountId, script);
			CharacterState cs = GetOrCreate(state, character.Id);
			bool progressed = ApplyExp(cs, script, gainedExp);
			ActivityRewardMail? mail = extraReward != null
				? Mail(character.AccountId, script, claimKey, [extraReward])
				: null;
			if (!progressed && mail == null)
			{
				return;
			}
			string fp = Fingerprint(script, claimKey, gainedExp, extraReward);
			status = store.Claim(
				character.AccountId,
				character.Id,
				script.Event,
				script.Edition,
				record?.Revision ?? 0,
				JsonSerializer.Serialize(state, Json),
				claimKey,
				fp,
				mail,
				Now);
			if (status != ActivityClaimStatus.Stale)
			{
				break;
			}
		}

		if (status is ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2966 progress char={character.Id} key={claimKey} exp=+{gainedExp} extra={extraReward?.Item ?? 0} result={status}", connection.ConnectionId);
			await SendStateAsync(connection, character, script, ct);
		}
	}

	private static bool ApplyExp(CharacterState cs, PvfBoostUpPass script, int addExp)
	{
		int maxLevel = Math.Min(script.MaxLevel, BoostUpPassCn115.MaxLevel);
		if (cs.Level < 1) cs.Level = 1;
		if (cs.Level >= maxLevel)
		{
			cs.Level = maxLevel;
			cs.Exp = 0;
			return false;
		}
		if (addExp <= 0)
		{
			return false;
		}
		int beforeLevel = cs.Level;
		int beforeExp = cs.Exp;
		long total = (long)cs.Exp + addExp;
		while (cs.Level < maxLevel)
		{
			int need = script.ExpRequiredFor(cs.Level);
			if (need <= 0)
			{
				break;
			}
			if (total >= need)
			{
				total -= need;
				cs.Level++;
			}
			else
			{
				break;
			}
		}
		if (cs.Level >= maxLevel)
		{
			cs.Level = maxLevel;
			cs.Exp = 0;
		}
		else
		{
			cs.Exp = (int)Math.Min(ushort.MaxValue, total);
		}
		return cs.Level != beforeLevel || cs.Exp != beforeExp;
	}

	private void EnsurePurchaseReward(CharacterRecord character, PvfBoostUpPass script)
	{
		for (int attempt = 0; attempt < 3; attempt++)
		{
			(ActivityEventRecord? record, AccountState state) = Load(character.AccountId, script);
			CharacterState cs = GetOrCreate(state, character.Id);
			if (!cs.Paid || cs.PurchaseRewardSent)
			{
				return;
			}
			cs.PurchaseRewardSent = true;
			string key = $"c{character.Id}:purchase";
			ActivityRewardMail? mail = Mail(character.AccountId, script, key, [script.PurchaseReward]);
			if (mail == null)
			{
				return;
			}
			ActivityClaimStatus status = store.Claim(
				character.AccountId,
				character.Id,
				script.Event,
				script.Edition,
				record?.Revision ?? 0,
				JsonSerializer.Serialize(state, Json),
				key,
				Fingerprint(script, key, 0, script.PurchaseReward),
				mail,
				Now);
			if (status != ActivityClaimStatus.Stale)
			{
				return;
			}
		}
	}

	private ActivityClaimStatus ClaimLoginReward(CharacterRecord character, PvfBoostUpPass script, uint tier)
	{
		if (tier > 1u)
		{
			return ActivityClaimStatus.Conflict;
		}
		string today = DayKey(Now);
		ActivityRewardItem reward = tier == 0u ? script.FreeLoginReward : script.PaidLoginReward;
		string key = $"c{character.Id}:login:{today}:{tier}";
		string fp = Fingerprint(script, key, 0, reward);
		for (int attempt = 0; attempt < 3; attempt++)
		{
			(ActivityEventRecord? record, AccountState state) = Load(character.AccountId, script);
			CharacterState cs = GetOrCreate(state, character.Id);
			RollDay(cs, today);
			if (tier == 1u && !cs.Paid)
			{
				return ActivityClaimStatus.Conflict;
			}
			bool already = tier == 0u ? cs.FreeLoginClaimed : cs.PaidLoginClaimed;
			if (already)
			{
				return store.IsClaimOwnerR118(character.AccountId, character.Id, script.Event, script.Edition, key, fp)
					? ActivityClaimStatus.Replayed
					: ActivityClaimStatus.Conflict;
			}
			if (tier == 0u) cs.FreeLoginClaimed = true;
			else cs.PaidLoginClaimed = true;
			ActivityRewardMail? mail = Mail(character.AccountId, script, key, [reward]);
			if (mail == null)
			{
				return ActivityClaimStatus.Conflict;
			}
			ActivityClaimStatus status = store.Claim(
				character.AccountId,
				character.Id,
				script.Event,
				script.Edition,
				record?.Revision ?? 0,
				JsonSerializer.Serialize(state, Json),
				key,
				fp,
				mail,
				Now);
			if (status != ActivityClaimStatus.Stale)
			{
				return status;
			}
		}
		return ActivityClaimStatus.Stale;
	}

	private ActivityClaimStatus ClaimSingleLevelReward(CharacterRecord character, PvfBoostUpPass script, uint tier, int level)
	{
		if (tier > 1u || level < 1 || level > BoostUpPassCn115.MaxLevel)
		{
			return ActivityClaimStatus.Conflict;
		}
		PvfBoostUpPass.LevelReward? row = script.FindLevelReward(level);
		if (row == null)
		{
			return ActivityClaimStatus.Conflict;
		}
		ActivityRewardItem reward = tier == 0u ? row.Free : row.Paid;
		string key = $"c{character.Id}:lv:{tier}:{level}";
		string fp = Fingerprint(script, key, 0, reward);
		uint bit = 1u << level;
		for (int attempt = 0; attempt < 3; attempt++)
		{
			(ActivityEventRecord? record, AccountState state) = Load(character.AccountId, script);
			CharacterState cs = GetOrCreate(state, character.Id);
			if (cs.Level < level || (tier == 1u && !cs.Paid))
			{
				return ActivityClaimStatus.Conflict;
			}
			uint mask = tier == 0u ? cs.FreeLevelsMask : cs.PaidLevelsMask;
			if ((mask & bit) != 0u)
			{
				return store.IsClaimOwnerR118(character.AccountId, character.Id, script.Event, script.Edition, key, fp)
					? ActivityClaimStatus.Replayed
					: ActivityClaimStatus.Conflict;
			}
			if (tier == 0u) cs.FreeLevelsMask |= bit;
			else cs.PaidLevelsMask |= bit;
			ActivityRewardMail? mail = Mail(character.AccountId, script, key, [reward]);
			if (mail == null)
			{
				return ActivityClaimStatus.Conflict;
			}
			ActivityClaimStatus status = store.Claim(
				character.AccountId,
				character.Id,
				script.Event,
				script.Edition,
				record?.Revision ?? 0,
				JsonSerializer.Serialize(state, Json),
				key,
				fp,
				mail,
				Now);
			if (status != ActivityClaimStatus.Stale)
			{
				return status;
			}
		}
		return ActivityClaimStatus.Stale;
	}

	private ActivityClaimStatus ClaimAllLevelRewards(CharacterRecord character, PvfBoostUpPass script)
	{
		int granted = 0;
		ActivityClaimStatus last = ActivityClaimStatus.Conflict;
		AccountState snapshot = Load(character.AccountId, script).State;
		CharacterState current = GetOrCreate(snapshot, character.Id);
		int maxLv = Math.Min(current.Level, BoostUpPassCn115.MaxLevel);
		for (int lv = 1; lv <= maxLv; lv++)
		{
			uint bit = 1u << lv;
			if ((current.FreeLevelsMask & bit) == 0u && script.FindLevelReward(lv) != null)
			{
				last = ClaimSingleLevelReward(character, script, 0u, lv);
				if (last is ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed)
				{
					granted++;
				}
				else if (last == ActivityClaimStatus.MailboxFull)
				{
					break;
				}
			}
			if (current.Paid && (current.PaidLevelsMask & bit) == 0u && script.FindLevelReward(lv) != null)
			{
				last = ClaimSingleLevelReward(character, script, 1u, lv);
				if (last is ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed)
				{
					granted++;
				}
				else if (last == ActivityClaimStatus.MailboxFull)
				{
					break;
				}
			}
		}
		return granted > 0 ? ActivityClaimStatus.Applied : last;
	}

	private Task SendStateAsync(GameConnectionState connection, CharacterRecord character, PvfBoostUpPass script, CancellationToken ct)
	{
		AccountState state = Load(character.AccountId, script).State;
		CharacterState cs = GetOrCreate(state, character.Id);
		RollDay(cs, DayKey(Now));
		byte[] body = BoostUpPassCn115.BuildState(
			(ushort)Math.Clamp(cs.Exp, 0, ushort.MaxValue),
			(byte)Math.Clamp(cs.Level, 1, BoostUpPassCn115.MaxLevel),
			cs.Paid,
			cs.FreeLoginClaimed,
			cs.PaidLoginClaimed,
			cs.FreeLevelsMask,
			cs.PaidLevelsMask,
			cs.GuideMask);
		return Send(connection, 0, BoostUpPassCn115.StateNotification, body, "CN115 activity2966 BoostUpPass state", ct);
	}

	private Task SendReplyAsync(GameConnectionState connection, ushort opcode, ActivityClaimStatus status, uint[] words, CancellationToken ct)
	{
		bool ok = status is ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed;
		byte[] body = ok
			? ActivityEventCn115.Success(opcode, BoostUpPassCn115.EventId, words)
			: ActivityEventCn115.Failure(opcode, (ushort)(status == ActivityClaimStatus.MailboxFull ? 118 : 8), BoostUpPassCn115.EventId);
		return Send(connection, 1, opcode, body, $"CN115 activity2966 reply {status}", ct);
	}

	private (ActivityEventRecord? Record, AccountState State) Load(long account, PvfBoostUpPass script)
	{
		ActivityEventRecord? record = store.Find(account, script.Event);
		AccountState state = record?.Edition == script.Edition
			? JsonSerializer.Deserialize<AccountState>(record.State, Json) ?? new AccountState()
			: new AccountState();
		return (record, state);
	}

	private bool Update(long account, PvfBoostUpPass script, Func<AccountState, bool> change)
	{
		for (int i = 0; i < 3; i++)
		{
			(ActivityEventRecord? record, AccountState state) = Load(account, script);
			if (!change(state))
			{
				return false;
			}
			if (store.Save(account, script.Event, script.Edition, record?.Revision ?? 0, JsonSerializer.Serialize(state, Json), Now))
			{
				return true;
			}
		}
		return false;
	}

	private static CharacterState GetOrCreate(AccountState account, long characterId)
	{
		if (!account.Characters.TryGetValue(characterId, out CharacterState? cs))
		{
			cs = new CharacterState { Level = 1 };
			account.Characters[characterId] = cs;
		}
		if (cs.Level < 1)
		{
			cs.Level = 1;
		}
		return cs;
	}

	private static void RollDay(CharacterState cs, string today)
	{
		if (cs.LoginDay != today)
		{
			cs.LoginDay = today;
			cs.FreeLoginClaimed = false;
			cs.PaidLoginClaimed = false;
		}
	}

	private string DayKey(long unix) =>
		DateOnly.FromDateTime((DateTimeOffset.FromUnixTimeSeconds(unix).ToOffset(offset) - reset).DateTime)
			.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

	private ActivityRewardMail? Mail(long account, PvfBoostUpPass script, string key, IReadOnlyList<ActivityRewardItem> items)
	{
		var attachments = new List<MailAttachment>();
		foreach (ActivityRewardItem item in items)
		{
			IReadOnlyList<MailAttachment>? planned = plan(item.Item, item.Count);
			if (planned == null || planned.Count == 0)
			{
				return null;
			}
			attachments.AddRange(planned);
		}
		return new ActivityRewardMail(
			new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"boostuppass|{account}|{script.Event}|{script.Edition}|{key}")).AsSpan(0, 16)),
			Cn115ActivityEvents.Sender(script.MailSender, script.Event),
			attachments,
			checked(Now + MailLifetimeSeconds));
	}

	private static string Fingerprint(PvfBoostUpPass script, string key, int exp, ActivityRewardItem? item) =>
		Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			script.Event,
			script.Edition,
			key,
			exp,
			item
		})));

	private static bool IsConquestContent(string content) => content is
		"subjugation" or "moon-lake" or "apostate-castle" or "final-trial" or
		"azure-main" or "temple-of-death" or "grand-turtle-library" or "unshackled-nightmare";

	private static int? ResolveSemiRaidContentId(string content, int dungeonId) => content switch
	{
		"moon-lake" => 24,
		"azure-main" => 25,
		"temple-of-death" => 26,
		"unshackled-nightmare" => 31,
		"grand-turtle-library" => 35,
		"apostate-castle" => 36,
		"final-trial" => 37,
		"subjugation" => dungeonId switch
		{
			100004137 => 24,
			100004131 => 25,
			100004134 => 26,
			100004520 => 31,
			100005013 => 35,
			100003630 => 36,
			100005214 => 37,
			_ => null
		},
		_ => null
	};

	private static int? ResolveLegionId(string content) => content switch
	{
		Cn110LegionTerminalCompletionR57.Venus => 106,
		Cn110LegionTerminalCompletionR57.Apocalypse => 107,
		_ => null
	};

	private static int ResolveRaidDifficulty(string difficulty) =>
		(difficulty ?? "").ToLowerInvariant() switch
		{
			"normal" => 0,
			"hard" => 1,
			"single" => 2,
			"match" => 3,
			"heroes" => 4,
			_ => 0
		};

	private static Task Send(GameConnectionState connection, byte category, ushort opcode, byte[] body, string description, CancellationToken ct)
	{
		byte[]? keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return Task.CompletedTask;
		}
		return connection.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(keys, opcode, body, encrypt: true)), description, ct);
	}
}
