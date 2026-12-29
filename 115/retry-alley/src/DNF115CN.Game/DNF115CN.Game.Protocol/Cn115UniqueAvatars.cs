using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>PVF avatar tags. Shape eligibility requires an exact type in every equipped slot.</summary>
[Flags]
public enum UniqueAvatarFlags
{
	None = 0,
	Unique = 1,
	Spectrum = 2,
	Full = 4,
	Tong = 8
}

public sealed record UniqueAvatarInfo(long Instance, uint Item, UniqueAvatarFlags Flags, int UniqueTypeRaw);

public enum UniqueUpgradeStatus
{
	Ready = 1,
	NotOwned = 2,
	NotUnique = 3,
	AlreadyUpgraded = 4,
	UpgradeRuleUnknown = 5,
	InventoryChanged = 6
}

public sealed record UniqueUpgradePlan(UniqueUpgradeStatus Status, uint SourceItem = 0U, uint TargetItem = 0U, uint ConsumedItem = 0U, uint ConsumedCount = 0U)
{
	public bool Ok => Status == UniqueUpgradeStatus.Ready;
}

public interface IUniqueAvatarUpgrade
{
	bool TryResolve(PvfContentRecord source, out uint targetItem, out uint consumedItem, out uint consumedCount);
}

public sealed class UnresolvedUniqueAvatarUpgrade : IUniqueAvatarUpgrade
{
	public bool TryResolve(PvfContentRecord source, out uint targetItem, out uint consumedItem, out uint consumedCount)
	{
		targetItem = 0U;
		consumedItem = 0U;
		consumedCount = 0U;
		return false;
	}
}

public sealed class Cn115UniqueAvatars(Cn115Inventory inventory, PvfContentStore equipment, IUniqueAvatarUpgrade? upgrade = null, IProtocolLog? log = null)
{
	private readonly IUniqueAvatarUpgrade upgradeRule = upgrade ?? new UnresolvedUniqueAvatarUpgrade();

	public static UniqueAvatarFlags Classify(PvfContentRecord avatar)
	{
		if (avatar.Sections.ValueKind != JsonValueKind.Object) return UniqueAvatarFlags.None;
		UniqueAvatarFlags flags = UniqueAvatarFlags.None;
		if (avatar.Sections.TryGetProperty("[unique avatar type]", out _))
		{
			flags |= UniqueAvatarFlags.Unique;
		}
		if (avatar.Sections.TryGetProperty("[spectrum avatar]", out _))
		{
			flags |= UniqueAvatarFlags.Spectrum;
		}
		if (avatar.Sections.TryGetProperty("[full avatar]", out _))
		{
			flags |= UniqueAvatarFlags.Full;
		}
		if (avatar.Sections.TryGetProperty("[tong avatar]", out _))
		{
			flags |= UniqueAvatarFlags.Tong;
		}
		return flags;
	}

	/// <summary>Return the single PVF type without coercing strings or flattening ambiguous rows.</summary>
	public static int UniqueTypeRaw(PvfContentRecord avatar)
	{
		if (avatar.Sections.ValueKind != JsonValueKind.Object
			|| !avatar.Sections.TryGetProperty("[unique avatar type]", out JsonElement rows)
			|| rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 1
			|| rows[0].ValueKind != JsonValueKind.Array || rows[0].GetArrayLength() != 1
			|| rows[0][0].ValueKind != JsonValueKind.Number || !rows[0][0].TryGetInt32(out int type))
			return -1;
		return type;
	}

	public static bool TryGetFormType(PvfContentRecord avatar, out sbyte type)
	{
		int raw = UniqueTypeRaw(avatar);
		type = raw is >= 0 and <= sbyte.MaxValue ? (sbyte)raw : (sbyte)-1;
		return type >= 0;
	}

	public bool IsUnique(PvfContentRecord avatar)
	{
		return (Classify(avatar) & (UniqueAvatarFlags.Unique | UniqueAvatarFlags.Spectrum)) != UniqueAvatarFlags.None;
	}

	/// <summary>列出玩家名下所有稀有/光谱时装（时装栏 space=1）。</summary>
	public IReadOnlyList<UniqueAvatarInfo> Owned(CharacterRecord character)
	{
		List<UniqueAvatarInfo> found = new List<UniqueAvatarInfo>();
		foreach (InventoryItemRecord item in inventory.Items(character))
		{
			if (item.Address.Space != 1)
			{
				continue;
			}
			PvfContentRecord? record = equipment.FindEquipment(item.Item);
			if (record is null)
			{
				continue;
			}
			UniqueAvatarFlags flags = Classify(record);
			if (flags == UniqueAvatarFlags.None)
			{
				continue;
			}
			found.Add(new UniqueAvatarInfo(item.Instance, item.Item, flags, UniqueTypeRaw(record)));
		}
		return found;
	}

	/// <summary>稀有化前置校验 + 产物决策（产物/消耗由注入规则给，缺则 Unknown）。</summary>
	public UniqueUpgradePlan PlanUpgrade(CharacterRecord character, long instance)
	{
		InventoryItemRecord? owned = inventory.Items(character).FirstOrDefault((InventoryItemRecord i) => i.Instance == instance && i.Address.Space == 1);
		if (owned is null)
		{
			return new UniqueUpgradePlan(UniqueUpgradeStatus.NotOwned);
		}
		PvfContentRecord record = equipment.FindEquipment(owned.Item) ?? throw new InvalidDataException("Avatar instance has no PVF record");
		UniqueAvatarFlags flags = Classify(record);
		if ((flags & UniqueAvatarFlags.Unique) != UniqueAvatarFlags.None)
		{
			return new UniqueUpgradePlan(UniqueUpgradeStatus.AlreadyUpgraded, owned.Item);
		}
		if (flags == UniqueAvatarFlags.None)
		{
			// 既不是稀有也不是光谱/整套/同款 —— 不属于稀有化候选。
			return new UniqueUpgradePlan(UniqueUpgradeStatus.NotUnique, owned.Item);
		}
		if (!upgradeRule.TryResolve(record, out uint targetItem, out uint consumedItem, out uint consumedCount))
		{
			log?.Write(ProtocolLogLevel.Warn, "UNIQUE-AVATAR", "Upgrade rule unresolved: [unique avatar type] semantics not established", 0L);
			return new UniqueUpgradePlan(UniqueUpgradeStatus.UpgradeRuleUnknown, owned.Item);
		}
		// 转换预览只读；正式扣料与交付由 Cn115AvatarPolicy 在同一事务内执行。
		return new UniqueUpgradePlan(UniqueUpgradeStatus.Ready, owned.Item, targetItem, consumedItem, consumedCount);
	}
}

public sealed class Cn115UniqueAvatarsHandler(Cn115UniqueAvatars service, ICharacterStore characters, IProtocolLog log)
{
	
	public const ushort RequestOpCode = Cn115AvatarFamilyWire.PendingOpCode;

	/// <summary>
	/// 候选载荷：[4B 时装 instance]（稀有化/查询都按实例定位）。
	/// 仅解析本地实例引用，不作为原生请求注册。
	/// </summary>
	public static long ParseInstance(ReadOnlySpan<byte> body)
	{
		if (body.Length < 4)
		{
			throw new InvalidDataException("Unique avatar request is shorter than 4 bytes");
		}
		long instance = BinaryPrimitives.ReadInt32LittleEndian(body);
		if (instance <= 0)
		{
			throw new InvalidDataException("Unique avatar request has a non-positive instance");
		}
		return instance;
	}

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		// Cn115AvatarPolicy owns local conversion and atomic delivery; this is not a native request.
		// Fail explicitly if a custom host calls an unbound adapter directly.
		ct.ThrowIfCancellationRequested();
		throw new NotSupportedException("Cn115UniqueAvatars has no native request binding in this baseline.");
	}
}
