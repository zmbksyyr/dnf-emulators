using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace DNF115CN.Game.Protocol;

/// <summary>公会内部业务结果码；不等于客户端 success/error 字段。</summary>
public enum GuildStatus : byte
{
	Ok = 0,
	NotInGuild = 1,
	AlreadyInGuild = 2,
	NotMaster = 3,
	NotFound = 4,
	NameTaken = 5,
	Conflict = 6,
	Invalid = 7,
	RulesUnavailable = 8,
	Cooldown = 9,
	NoUpgradeInProgress = 10,
	InsufficientResources = 11,
	Capacity = 12,
}

public readonly record struct GuildResult(GuildStatus Status, long Value)
{
	public bool Ok => Status == GuildStatus.Ok;

	public static GuildResult Success(long value = 0) => new(GuildStatus.Ok, value);

	public static GuildResult Fail(GuildStatus status) => new(status, 0);
}

/// <summary>NPC 一级的花费与时长。数值全部来自 PVF <c>etc/guildreform.etc</c>，由规则实现方注入。</summary>
public readonly record struct GuildNpcLevel(
	long NpcId,
	int Level,
	int RequiredTier,
	int GrantedTier,
	long DurationSeconds,
	long FundCost,
	long CrystalCost)
{
	// Native row +4 describes the current NPC tier; +8/+c are the upgrade requirement.
	public int CurrentTier => RequiredTier;
	public int UpgradeRequiredTier => GrantedTier;
	public int UpgradeRequiredGuildLevel { get; init; }
}

/// <summary>A native zero-based contract choice, in PVF order for the NPC's current level.</summary>
public readonly record struct GuildNpcContract(int Days, long FundCost);







public interface IGuildHallRules
{
	bool IsAvailable => true;

	bool TryLevel(long npcId, int level, out GuildNpcLevel level0);

	int MaxLevel(long npcId);

	long MaxCrystal { get; }

	int MaxContractDays { get; }

	long ContractPricePerDay(int tier);

	bool TryContract(long npcId, int level, int optionIndex, out GuildNpcContract option)
	{
		option = default;
		return false;
	}

	/// <summary>按公会经验判定档位（1=low … 5=conqueror）。</summary>
	int TierForExperience(long experience);

	/// <summary>Returns the inclusive lower XP bound for a tier and numeric level, or -1 when absent.</summary>
	long MinimumExperienceForGuildLevel(int tier, int level) => -1;
}

public sealed class Cn115GuildService(Cn115GuildStore store, IGuildHallRules? rules, TimeProvider clock)
{
	public TimeProvider Clock { get; } = clock;

	public IGuildHallRules? Rules { get; } = rules;

	
	public int RejoinCooldownSeconds { get; init; }

	public Cn115GuildStore Store { get; } = store;

	public Cn115GuildMemberProjection? MemberProjection { get; internal set; }

	public Cn115GuildTraining? Training { get; internal set; }

	// ---------------- 查询 ----------------

	public sealed record Detail(
		long GuildId,
		string Name,
		byte[] Introduction,
		int Rank,
		IReadOnlyList<Cn115GuildStore.MemberRow> Members,
		long Experience,
		long Fund,
		long Crystal,
		IReadOnlyList<Cn115GuildStore.NpcRow> Npcs);

	public GuildResult TryDetail(long characterId, out Detail detail)
	{
		detail = null!;
		(long GuildId, int Rank, byte[] Memo)? membership = Store.Membership(characterId);
		if (membership is null)
		{
			return GuildResult.Fail(GuildStatus.NotInGuild);
		}

		Cn115GuildStore.DetailRow? row = Store.Detail(membership.Value.GuildId);
		if (row is null)
		{
			return GuildResult.Fail(GuildStatus.NotFound);
		}

		Cn115GuildStore.HallRow hall = Store.Hall(row.GuildId);
		Store.FinishDueUpgrades(row.GuildId, Clock.GetUtcNow().ToUnixTimeSeconds());
		Store.Visit(row.GuildId, characterId, Clock.GetUtcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
		detail = new Detail(row.GuildId, row.Name, row.Introduction, membership.Value.Rank,
			Store.Members(row.GuildId), hall.Experience, hall.Fund, hall.Crystal, Store.Npcs(row.GuildId));
		return GuildResult.Success(row.GuildId);
	}

	public IReadOnlyList<Cn115GuildStore.DirectoryRow> Search(string? nameLike, int page, int pageSize)
	{
		int limit = Math.Clamp(pageSize, 1, 100);
		return Store.Search(nameLike, (long)Math.Max(0, page) * limit, limit);
	}

	// ---------------- 申请 / 审批 ----------------

	/// <summary>按**公会名**申请（op 737 带的是名字，不是 id）。</summary>
	public GuildResult Apply(long characterId, string guildName, byte[] message)
	{
		long? resolved = Store.GuildIdByName(guildName);
		if (resolved is not long guildId)
		{
			return GuildResult.Fail(GuildStatus.NotFound);
		}
		if (message.Length > 120)
		{
			return GuildResult.Fail(GuildStatus.Invalid);
		}
		if (Store.Membership(characterId) is not null)
		{
			return GuildResult.Fail(GuildStatus.AlreadyInGuild);
		}
		if (Store.Detail(guildId) is null)
		{
			return GuildResult.Fail(GuildStatus.NotFound);
		}
		long? leftAt = Store.LeftAt(characterId);
		if (leftAt is long at && RejoinCooldownSeconds > 0 &&
			Clock.GetUtcNow().ToUnixTimeSeconds() - at < RejoinCooldownSeconds)
		{
			return GuildResult.Fail(GuildStatus.Cooldown);
		}
		return Store.Apply(characterId, guildId, message)
			? GuildResult.Success(guildId)
			: GuildResult.Fail(GuildStatus.Conflict);
	}

	public GuildResult Applications(long masterCharacterId, out IReadOnlyList<Cn115GuildStore.ApplicationRow> rows)
	{
		rows = Array.Empty<Cn115GuildStore.ApplicationRow>();
		GuildResult authority = RequireMaster(masterCharacterId, out long guildId);
		if (!authority.Ok)
		{
			return authority;
		}
		rows = Store.Applications(guildId);
		return GuildResult.Success(guildId);
	}

	public GuildResult Approve(long masterCharacterId, long applicantCharacterId)
	{
		GuildResult authority = RequireMaster(masterCharacterId, out long guildId);
		if (!authority.Ok)
		{
			return authority;
		}
		if (Store.Membership(applicantCharacterId) is not null)
		{
			return GuildResult.Fail(GuildStatus.AlreadyInGuild);
		}
		return Store.Approve(guildId, applicantCharacterId)
			? GuildResult.Success(applicantCharacterId)
			: GuildResult.Fail(GuildStatus.NotFound);
	}

	public GuildResult Reject(long masterCharacterId, long applicantCharacterId)
	{
		GuildResult authority = RequireMaster(masterCharacterId, out long guildId);
		if (!authority.Ok)
		{
			return authority;
		}
		return Store.Reject(guildId, applicantCharacterId)
			? GuildResult.Success(applicantCharacterId)
			: GuildResult.Fail(GuildStatus.NotFound);
	}

	// ---------------- 公告 / 留言 ----------------

	public Cn115GuildStore.NoticeResult SetNotice(long characterId,
		Cn115GuildStore.NoticeIdentity identity, Cn115GuildWire.NoticeRequest request,
		Action ensureCurrentSelection) => Store.SetNotice(characterId, identity, request, ensureCurrentSelection);

	public GuildResult SetNotice(long characterId, byte[] introduction)
	{
		if (introduction.Length > Cn115GuildStore.MaxIntroductionBytes)
		{
			return GuildResult.Fail(GuildStatus.Invalid);
		}
		GuildResult authority = RequireMaster(characterId, out long guildId);
		if (!authority.Ok)
		{
			return authority;
		}
		return Store.SetNotice(guildId, introduction) ? GuildResult.Success(guildId) : GuildResult.Fail(GuildStatus.NotFound);
	}

	/// <summary>C732 is distinct from the C154 notice. All authority checks and
	/// selected-field updates are performed again under the store's write lock.</summary>
	public Cn115GuildStore.SettingsResult SetSettings(long characterId,
		Cn115GuildStore.SettingsIdentity identity, Cn115GuildWire.SettingsRequest request,
		Action ensureCurrentSelection) => Store.SetSettings(characterId, identity, request, ensureCurrentSelection);

	/// <summary>成员留言 ≤40B；本人可改自己的，会长可改全公会（唯一有硬证据的权限就是"会长唯一"）。</summary>
	public GuildResult SetMemo(long actorCharacterId, long targetCharacterId, byte[] memo)
	{
		if (memo.Length > 40)
		{
			return GuildResult.Fail(GuildStatus.Invalid);
		}
		(long GuildId, int Rank, byte[] Memo)? actor = Store.Membership(actorCharacterId);
		if (actor is null)
		{
			return GuildResult.Fail(GuildStatus.NotInGuild);
		}
		(long GuildId, int Rank, byte[] Memo)? target = Store.Membership(targetCharacterId);
		if (target is null || target.Value.GuildId != actor.Value.GuildId)
		{
			return GuildResult.Fail(GuildStatus.NotInGuild);
		}
		if (actorCharacterId != targetCharacterId && actor.Value.Rank != 1)
		{
			return GuildResult.Fail(GuildStatus.NotMaster);
		}
		return Store.SetMemo(targetCharacterId, memo)
			? GuildResult.Success(targetCharacterId)
			: GuildResult.Fail(GuildStatus.NotFound);
	}

	// ---------------- 退出 ----------------

	public GuildResult Leave(long characterId)
	{
		if (Store.Membership(characterId) is null)
		{
			return GuildResult.Fail(GuildStatus.NotInGuild);
		}
		// 转让会长 / 解散公会都交给 SQL 触发器，C# 不参与，避免并发下出现"两个会长"
		return Store.Leave(characterId, Clock.GetUtcNow().ToUnixTimeSeconds())
			? GuildResult.Success(characterId)
			: GuildResult.Fail(GuildStatus.Conflict);
	}

	// ---------------- 大厅 ----------------

	/// <summary>Actual C1763 path. Rules only build a quote; current authority,
	/// quote state, resources and durable replay are checked under the write lock.</summary>
	public Cn115GuildStore.HallResult ExecuteHall(long characterId, Cn115GuildStore.HallIdentity identity,
		Cn115GuildWire.HallRequest request, byte[] requestBody, Action ensureCurrentSelection)
	{
		requestBody = (byte[])requestBody.Clone();
		ensureCurrentSelection();
		long now = Clock.GetUtcNow().ToUnixTimeSeconds();
		GuildResult authority = RequireMaster(characterId, out long guildId);
		var plan = new Cn115GuildStore.HallPlan(authority.Status, guildId, now);
		if (authority.Ok)
		{
			var npc = Store.Npc(guildId, request.NpcId);
			var hall = Store.Hall(guildId);
			int level = npc?.Level ?? 1;
			if (npc is { UpgradeEnd: > 0 } && npc.UpgradeEnd <= now) level++;
			plan = plan with { BeforeNpc = npc, Experience = hall.Experience, EffectiveLevel = level };
			if (Rules is null || !Rules.IsAvailable) plan = plan with { Status = GuildStatus.RulesUnavailable };
			else if (request.Action == Cn115GuildWire.HallRequest.ActionUpgrade)
			{
				if (level >= Rules.MaxLevel(request.NpcId)) plan = plan with { Status = GuildStatus.Invalid };
				else if (!Rules.TryLevel(request.NpcId, level, out var cost)) plan = plan with { Status = GuildStatus.RulesUnavailable };
				else
				{
					long minimum = Rules.MinimumExperienceForGuildLevel(cost.UpgradeRequiredTier, cost.UpgradeRequiredGuildLevel);
					if (Rules.TierForExperience(hall.Experience) < cost.UpgradeRequiredTier || minimum < 0 || hall.Experience < minimum
						|| hall.Fund < cost.FundCost || hall.Crystal < cost.CrystalCost)
						plan = plan with { Status = GuildStatus.InsufficientResources };
					else if (cost.FundCost < 0 || cost.CrystalCost < 0 || cost.DurationSeconds <= 0 || now < 0
						|| now > uint.MaxValue - cost.DurationSeconds)
						plan = plan with { Status = GuildStatus.Invalid };
					else plan = plan with { FundCost = cost.FundCost, CrystalCost = cost.CrystalCost, UpgradeEnd = now + cost.DurationSeconds };
				}
			}
			else if (request.Action == Cn115GuildWire.HallRequest.ActionContract)
			{
				int optionIndex = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(request.Extra.AsSpan(0, 4));
				if (!Rules.TryContract(request.NpcId, level, optionIndex, out var option)
					|| option.Days <= 0 || option.Days > Rules.MaxContractDays || option.FundCost < 0)
					plan = plan with { Status = GuildStatus.Invalid };
				else if (hall.Fund < option.FundCost) plan = plan with { Status = GuildStatus.InsufficientResources };
				else
				{
					long limit = (long)Rules.MaxContractDays * 86400L;
					if (now < 0 || limit < 0 || now > uint.MaxValue - limit
						|| npc is not null && (npc.UpgradeEnd < 0 || npc.UpgradeEnd > uint.MaxValue || npc.ContractEnd < 0 || npc.ContractEnd > uint.MaxValue))
						plan = plan with { Status = GuildStatus.Invalid };
					else plan = plan with { FundCost = option.FundCost, AddSeconds = (long)option.Days * 86400L, Maximum = now + limit };
				}
			}
			else plan = plan with { Status = GuildStatus.Invalid };
		}
		ensureCurrentSelection();
		return Store.ExecuteHallAtomic(characterId, identity, request, requestBody, plan, ensureCurrentSelection,
			() => Clock.GetUtcNow().ToUnixTimeSeconds());
	}

	public GuildResult Hall(long characterId, out Cn115GuildStore.HallRow hall, out IReadOnlyList<Cn115GuildStore.NpcRow> npcs)
	{
		hall = null!;
		npcs = Array.Empty<Cn115GuildStore.NpcRow>();
		(long GuildId, int Rank, byte[] Memo)? membership = Store.Membership(characterId);
		if (membership is null)
		{
			return GuildResult.Fail(GuildStatus.NotInGuild);
		}
		hall = Store.Hall(membership.Value.GuildId);
		Store.FinishDueUpgrades(membership.Value.GuildId, Clock.GetUtcNow().ToUnixTimeSeconds());
		npcs = Store.Npcs(membership.Value.GuildId);
		return GuildResult.Success(membership.Value.GuildId);
	}

	
	public GuildResult StartUpgrade(long masterCharacterId, long npcId)
	{
		GuildResult authority = RequireMaster(masterCharacterId, out long guildId);
		if (!authority.Ok)
		{
			return authority;
		}
		if (Rules is null || !Rules.IsAvailable)
		{
			return GuildResult.Fail(GuildStatus.RulesUnavailable);
		}
		long now = Clock.GetUtcNow().ToUnixTimeSeconds();
		Store.FinishDueUpgrades(guildId, now);
		int level = Store.Npc(guildId, npcId)?.Level ?? 1;
		if (level >= Rules.MaxLevel(npcId))
		{
			return GuildResult.Fail(GuildStatus.Invalid);
		}
		// The native preview selects the current NPC level row (0x52060bf),
		// whose funds/crystal/deadline describe the transition to the next level.
		if (!Rules.TryLevel(npcId, level, out GuildNpcLevel cost))
		{
			return GuildResult.Fail(GuildStatus.RulesUnavailable);
		}
		Cn115GuildStore.HallRow hall = Store.Hall(guildId);
		int tier = Rules.TierForExperience(hall.Experience);
		if (tier < cost.UpgradeRequiredTier)
		{
			// The preview reads PVF row +8 and +0xc as the required guild tier/level.
			return GuildResult.Fail(GuildStatus.InsufficientResources);
		}
		// The native PVF rows contain inclusive ranges. The target row's lower bound,
		// not its upper/end-of-level value, is the minimum XP for this requirement.
		long requiredExperience = Rules.MinimumExperienceForGuildLevel(cost.UpgradeRequiredTier,
			cost.UpgradeRequiredGuildLevel);
		if (requiredExperience < 0 || hall.Experience < requiredExperience)
			return GuildResult.Fail(GuildStatus.InsufficientResources);
		if (hall.Fund < cost.FundCost || hall.Crystal < cost.CrystalCost)
		{
			return GuildResult.Fail(GuildStatus.InsufficientResources);
		}
		if (cost.DurationSeconds <= 0 || now < 0 || now > uint.MaxValue - cost.DurationSeconds)
		{
			return GuildResult.Fail(GuildStatus.Invalid);
		}
		long end = now + cost.DurationSeconds;
		GuildStatus status = Store.StartUpgradeAtomic(guildId, npcId, cost.FundCost, cost.CrystalCost, end, level);
		if (status != GuildStatus.Ok) return GuildResult.Fail(status);
		return GuildResult.Success(end);
	}

	/// <summary>完成升级：无在途 → 「该公会没有进行中的升级。」</summary>
	public GuildResult FinishUpgrade(long characterId, long npcId, bool force)
	{
		(long GuildId, int Rank, byte[] Memo)? membership = Store.Membership(characterId);
		if (membership is null)
		{
			return GuildResult.Fail(GuildStatus.NotInGuild);
		}
		if (!force && membership.Value.Rank != 1)
		{
			return GuildResult.Fail(GuildStatus.NotMaster);
		}
		long now = Clock.GetUtcNow().ToUnixTimeSeconds();
		bool done = force
			? Store.ForceFinishUpgrade(membership.Value.GuildId, npcId)
			: Store.FinishUpgrade(membership.Value.GuildId, npcId, now);
		return done ? GuildResult.Success(npcId) : GuildResult.Fail(GuildStatus.NoUpgradeInProgress);
	}

	/// <summary>买契约（会长）：累计上限来自 PVF <c>[npc contract limit days]</c>，默认 90 天。</summary>
	public GuildResult BuyContractOption(long masterCharacterId, long npcId, int optionIndex)
	{
		GuildResult authority = RequireMaster(masterCharacterId, out long guildId);
		if (!authority.Ok) return authority;
		if (Rules is null || !Rules.IsAvailable) return GuildResult.Fail(GuildStatus.RulesUnavailable);
		Store.FinishDueUpgrades(guildId, Clock.GetUtcNow().ToUnixTimeSeconds());
		int level = Store.Npc(guildId, npcId)?.Level ?? 1;
		if (!Rules.TryContract(npcId, level, optionIndex, out GuildNpcContract option))
			return GuildResult.Fail(GuildStatus.Invalid);
		if (option.Days <= 0 || option.Days > Rules.MaxContractDays || option.FundCost < 0)
			return GuildResult.Fail(GuildStatus.Invalid);
		if (Store.Hall(guildId).Fund < option.FundCost)
			return GuildResult.Fail(GuildStatus.InsufficientResources);
		long now = Clock.GetUtcNow().ToUnixTimeSeconds();
		long extensionLimit = (long)Rules.MaxContractDays * 86400L;
		if (now < 0 || extensionLimit < 0 || now > uint.MaxValue - extensionLimit
			|| Store.Npc(guildId, npcId) is { } existing
				&& (existing.UpgradeEnd < 0 || existing.UpgradeEnd > uint.MaxValue
					|| existing.ContractEnd < 0 || existing.ContractEnd > uint.MaxValue))
			return GuildResult.Fail(GuildStatus.Invalid);
		long maximum = now + extensionLimit;
		GuildStatus status = Store.BuyContractAtomic(guildId, npcId, option.FundCost,
			(long)option.Days * 86400L, maximum, now, level);
		return status == GuildStatus.Ok ? GuildResult.Success(option.FundCost) : GuildResult.Fail(status);
	}

	/// <summary>Compatibility API for explicit-day administration; native C1763 uses BuyContractOption.</summary>
	public GuildResult BuyContract(long masterCharacterId, long npcId, int days)
	{
		GuildResult authority = RequireMaster(masterCharacterId, out long guildId);
		if (!authority.Ok)
		{
			return authority;
		}
		if (Rules is null || !Rules.IsAvailable)
		{
			return GuildResult.Fail(GuildStatus.RulesUnavailable);
		}
		if (days <= 0)
		{
			return GuildResult.Fail(GuildStatus.Invalid);
		}
		Cn115GuildStore.NpcRow? npc = Store.Npc(guildId, npcId);
		if (npc is null && !Rules.TryLevel(npcId, 1, out _))
		{
			return GuildResult.Fail(GuildStatus.NotFound);
		}
		Cn115GuildStore.HallRow hall = Store.Hall(guildId);
		int tier = Rules.TierForExperience(hall.Experience);
		long pricePerDay = Rules.ContractPricePerDay(tier);
		if (pricePerDay < 0 || pricePerDay > long.MaxValue / days) return GuildResult.Fail(GuildStatus.Invalid);
		long total = pricePerDay * days;
		if (hall.Fund < total)
		{
			return GuildResult.Fail(GuildStatus.InsufficientResources);
		}
		long now = Clock.GetUtcNow().ToUnixTimeSeconds();
		long maxUnix = now + (long)Rules.MaxContractDays * 86400L;
		long add = (long)days * 86400L;
		GuildStatus status = Store.BuyContractAtomic(guildId, npcId, total, add, maxUnix, now);
		if (status != GuildStatus.Ok) return GuildResult.Fail(status);
		return GuildResult.Success(total);
	}

	/// <summary>GM 投资源（/gm/tool/guild-hall）。上限来自 PVF <c>[guild crystal max]</c>。</summary>
	public GuildResult GrantResources(long guildId, long experience, long fund, long crystal)
	{
		if (Rules is null || !Rules.IsAvailable)
		{
			return GuildResult.Fail(GuildStatus.RulesUnavailable);
		}
		if (experience < 0 || fund < 0 || crystal < 0)
		{
			return GuildResult.Fail(GuildStatus.Invalid);
		}
		return Store.GrantHall(guildId, experience, fund, crystal, Rules.MaxCrystal)
			? GuildResult.Success(guildId)
			: GuildResult.Fail(GuildStatus.Capacity);
	}

	private GuildResult RequireMaster(long characterId, out long guildId)
	{
		guildId = 0;
		(long GuildId, int Rank, byte[] Memo)? membership = Store.Membership(characterId);
		if (membership is null)
		{
			return GuildResult.Fail(GuildStatus.NotInGuild);
		}
		guildId = membership.Value.GuildId;
		// 唯一有硬证据的权限判据：rank=1 且被 guild_single_master 唯一索引保证唯一
		return membership.Value.Rank == 1 ? GuildResult.Success(guildId) : GuildResult.Fail(GuildStatus.NotMaster);
	}
}

/// <summary>
/// 公会文本：CP936 严格编解码 + 往返字节比对（与宿主既有的角色名检查同款纪律）。
/// 失败一律拒绝，不做"尽力而为"的替换，避免写出客户端显示不出来的名字。
/// </summary>
public static class Cn115GuildText
{
	private static readonly Encoding Cp936 = CreateCp936();

	private static Encoding CreateCp936()
	{
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
	}

	public static bool TryDecode(ReadOnlySpan<byte> bytes, int maxBytes, out string text, out string error)
	{
		text = string.Empty;
		if (bytes.Length == 0 || bytes.Length > maxBytes)
		{
			error = $"length {bytes.Length} not in 1..{maxBytes}";
			return false;
		}
		try
		{
			string decoded = Cp936.GetString(bytes);
			if (string.IsNullOrWhiteSpace(decoded) || decoded.Any(char.IsControl))
			{
				error = "blank or control characters";
				return false;
			}
			if (!Cp936.GetBytes(decoded).AsSpan().SequenceEqual(bytes))
			{
				error = "cp936 round-trip mismatch";
				return false;
			}
			text = decoded;
			error = string.Empty;
			return true;
		}
		catch (Exception ex) when (ex is ArgumentException or EncoderFallbackException or DecoderFallbackException)
		{
			error = ex.Message;
			return false;
		}
	}

	public static byte[] Encode(string text) => Cp936.GetBytes(text);
}
