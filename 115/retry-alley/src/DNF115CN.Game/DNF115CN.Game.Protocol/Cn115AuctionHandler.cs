using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;


public enum Cn115AuctionCommand
{
	Browse = 0,
	Publish = 1,
	Buy = 2,
	Cancel = 3,
	Mine = 4,
	GoldBrowse = 5,
	GoldSell = 6,
	GoldBuy = 7,
	GoldCancel = 8
}









public static class Cn115AuctionFields
{
	public const int ItemType = 0;
	public const int ItemFlag = 1;
	public const int ItemIndex = 2;
	public const int ItemTail = 3;
	public const int MemberFlag = 4;
	public const int MemberIndex = 5;
	public const int StartValue = 6;
	public const int UpdateA = 7;
	public const int UpdateB = 8;
	public const int RejectCode = 9;

	public const int Count = 10;
}

/// <summary>
/// 一次拍卖请求的解析结果。Words 是解密后的 u32 词向量；Named 按 <see cref="Cn115AuctionFields"/> 下标取值。
/// 此处仅用于可选的本地词向量格式，不能作为原生请求证据。正式客户端由 Cn115NativeAuctionHandler 处理。
/// 不配置本地命令号时不注册；未显式启用业务写入时只记录命令和长度。
/// </summary>
public readonly record struct Cn115AuctionRequest(uint[] Words)
{
	public bool IsEmpty => Words.Length == 0;

	public uint Get(int index) => (uint)(index < Words.Length ? Words[index] : 0u);

	public long GetLong(int index) => (long)Get(index) | ((long)Get(index + 1) << 32);

	/// <summary>解析：body 长度必须是 4 的整数倍，否则视为布局未验证（返回 false，调用方只记日志不落库）。</summary>
	public static bool TryParse(ReadOnlySpan<byte> body, out Cn115AuctionRequest request)
	{
		request = default;
		if (body.Length == 0 || body.Length % 4 != 0 || body.Length > 4096)
		{
			return false;
		}
		uint[] words = new uint[body.Length / 4];
		for (int i = 0; i < words.Length; i++)
		{
			words[i] = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(i * 4, 4));
		}
		request = new Cn115AuctionRequest(words);
		return true;
	}
}












public sealed class Cn115AuctionProtocolOptions
{
	/// <summary>一份 opcode 绑定：browse=1001;publish=1002;buy=1003;cancel=1004;mine=1005;goldBrowse=…。</summary>
	public IReadOnlyDictionary<Cn115AuctionCommand, ushort> OpCodes { get; init; } = new Dictionary<Cn115AuctionCommand, ushort>();

	/// <summary>true 才会真正动背包/金币/邮件。默认 false = 只记录。</summary>
	public bool Armed { get; init; }

	
	public int ConfirmIntervalMilliseconds { get; init; } = 1000;

	public static Cn115AuctionProtocolOptions FromEnvironment()
	{
		Dictionary<Cn115AuctionCommand, ushort> map = new Dictionary<Cn115AuctionCommand, ushort>();
		string? raw = Environment.GetEnvironmentVariable("DNF_AUCTION_OPCODES");
		if (!string.IsNullOrWhiteSpace(raw))
		{
			foreach (string pair in raw.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				int eq = pair.IndexOf('=');
				if (eq <= 0)
				{
					continue;
				}
				if (Enum.TryParse(pair[..eq], ignoreCase: true, out Cn115AuctionCommand command)
					&& ushort.TryParse(pair[(eq + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort op)
					&& op != 0)
				{
					map[command] = op;
				}
			}
		}
		return new Cn115AuctionProtocolOptions
		{
			OpCodes = map,
			Armed = string.Equals(Environment.GetEnvironmentVariable("DNF_AUCTION_ARMED"), "1", StringComparison.Ordinal),
			ConfirmIntervalMilliseconds = Cn115AuctionOptions.IntFromEnv("DNF_AUCTION_CONFIRM_MS", 1000)
		};
	}
}

/// <summary>
/// 拍卖行 / 金币寄售的协议适配器（一个 opcode 一个实例）。
/// 收包 → 解密（Cn115PacketCipher，与全部 CN115 handler 同一套）→ 解析词向量 → 调域服务 → 回包（同 opcode 回显，
/// 与 Cn115ActivityEventHandler 等既有 handler 的约定一致）。
/// </summary>
public sealed class Cn115AuctionHandler(
	ushort opcode,
	Cn115AuctionCommand command,
	Cn115AuctionHouse? house,
	Cn115GoldConsignment? consignment,
	SqliteInventoryStore? inventory,
	Cn115AuctionProtocolOptions options,
	IProtocolLog log) : IGameMessageHandler
{
	private readonly Dictionary<long, long> lastConfirm = new Dictionary<long, long>();

	public byte Category => 1;

	public ushort OpCode => opcode;

	public Cn115AuctionCommand Command => command;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		byte[]? material = connection.Cn115KeyMaterial;
		if (material == null || material.Length != 334 || frame.Length <= 13)
		{
			return;
		}
		byte[] body = Cn115PacketCipher.Transform(material, opcode, frame.Span[13..], encrypt: false);
		// Record metadata only. The unarmed adapter must not persist player payloads.
		log.Write(ProtocolLogLevel.Info, "AUCTION-RAW", $"C{opcode} {command} len={body.Length} armed={options.Armed}", connection.ConnectionId);
		if (!options.Armed)
		{
			return;
		}
		if (!Cn115AuctionRequest.TryParse(body, out Cn115AuctionRequest request))
		{
			log.Write(ProtocolLogLevel.Warn, "AUCTION", $"C{opcode} {command} 布局未验证（len={body.Length}），按拒绝处理", connection.ConnectionId);
			await ReplyAsync(connection, material, Cn115AuctionReject.InvalidRequest, Array.Empty<uint>(), ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		long? account = connection.Session.AccountId;
		long? character = connection.Session.SelectedCharacterId;
		if (!account.HasValue || !character.HasValue || house == null)
		{
			return;
		}
		long now = Environment.TickCount64;
		if (options.ConfirmIntervalMilliseconds > 0 && command != Cn115AuctionCommand.Browse && command != Cn115AuctionCommand.Mine && command != Cn115AuctionCommand.GoldBrowse)
		{
			lock (lastConfirm)
			{
				if (lastConfirm.TryGetValue(connection.ConnectionId, out long previous) && now - previous < options.ConfirmIntervalMilliseconds)
				{
					log.Write(ProtocolLogLevel.Info, "AUCTION", $"C{opcode} 确认类请求过快（{now - previous}ms），按 Busy 拒绝", connection.ConnectionId);
					ReplyAsync(connection, material, Cn115AuctionReject.Busy, Array.Empty<uint>(), ct).GetAwaiter().GetResult();
					return;
				}
				lastConfirm[connection.ConnectionId] = now;
			}
		}
		Cn115AuctionOutcome outcome = command switch
		{
			Cn115AuctionCommand.Browse => await BrowseAsync(connection, material, request, ct).ConfigureAwait(continueOnCapturedContext: false),
			// [SERVER_POLICY] 仅本地可选词向量：ItemIndex / StartValue / ItemTail 到 (instance, unitPrice, quantity) 的绑定未验证。
			Cn115AuctionCommand.Publish => Publish(account.Value, character.Value, request, body, opcode),
			// [SERVER_POLICY] 仅本地可选词向量：listing 号取 ItemIndex(+ItemTail) 高/低 32 位，未验证。
			Cn115AuctionCommand.Buy => house.Buy(account.Value, character.Value, request.GetLong(Cn115AuctionFields.ItemIndex), $"{opcode}:{Convert.ToHexString(body)}", body),
			Cn115AuctionCommand.Cancel => house.Cancel(account.Value, character.Value, request.GetLong(Cn115AuctionFields.ItemIndex)),
			Cn115AuctionCommand.Mine => await MineAsync(connection, material, account.Value, character.Value, ct).ConfigureAwait(continueOnCapturedContext: false),
			Cn115AuctionCommand.GoldBrowse => await GoldBrowseAsync(connection, material, request, ct).ConfigureAwait(continueOnCapturedContext: false),
			// [SERVER_POLICY] 仅本地可选词向量：寄售金额/价格取 StartValue/UpdateA，未验证。
			Cn115AuctionCommand.GoldSell => consignment?.Sell(account.Value, character.Value, request.GetLong(Cn115AuctionFields.StartValue), request.Get(Cn115AuctionFields.UpdateA)) ?? Cn115AuctionOutcome.Fail(Cn115AuctionReject.Unavailable),
			Cn115AuctionCommand.GoldBuy => consignment?.Buy(account.Value, character.Value, request.GetLong(Cn115AuctionFields.ItemIndex), $"{opcode}:{Convert.ToHexString(body)}") ?? Cn115AuctionOutcome.Fail(Cn115AuctionReject.Unavailable),
			Cn115AuctionCommand.GoldCancel => consignment?.Cancel(account.Value, character.Value, request.GetLong(Cn115AuctionFields.ItemIndex)) ?? Cn115AuctionOutcome.Fail(Cn115AuctionReject.Unavailable),
			_ => Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest)
		};
		if (command != Cn115AuctionCommand.Browse && command != Cn115AuctionCommand.Mine && command != Cn115AuctionCommand.GoldBrowse)
		{
			await ReplyAsync(connection, material, outcome.Reject, new[] { (uint)outcome.ListingId, (uint)(outcome.ListingId >> 32), (uint)outcome.Gold, outcome.Quantity }, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private Cn115AuctionOutcome Publish(long account, long character, Cn115AuctionRequest request, byte[] body, ushort op)
	{
		if (house == null || inventory == null)
		{
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Unavailable);
		}
		string operationKey = $"{op}:{Convert.ToHexString(body)}";
		Cn115AuctionOutcome? resumed = house.ResumePublish(account, character, operationKey);
		if (resumed is not null)
			return resumed;
		long instance = request.GetLong(Cn115AuctionFields.ItemIndex);
		uint quantity = Math.Max(request.Get(Cn115AuctionFields.ItemTail), 1u);
		long unitPrice = request.Get(Cn115AuctionFields.StartValue);
		InventoryItemRecord? source = inventory.List(account, character).FirstOrDefault(i => i.Instance == instance);
		if (source == null)
		{
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.InventoryChanged);
		}
		return house.Publish(account, character, source, quantity, unitPrice, operationKey, body);
	}

	private async Task<Cn115AuctionOutcome> BrowseAsync(GameConnectionState connection, byte[] material, Cn115AuctionRequest request, CancellationToken ct)
	{
		uint? itemId = request.Get(Cn115AuctionFields.ItemType) == 0 ? null : request.Get(Cn115AuctionFields.ItemIndex);
		long min = request.Get(Cn115AuctionFields.StartValue);
		long max = min == 0 ? long.MaxValue : min;
		IReadOnlyList<uint> page = house == null
			? Array.Empty<uint>()
			: Flatten(house.Search(itemId, min, max, 50));
		await ReplyAsync(connection, material, Cn115AuctionReject.None, page, ct).ConfigureAwait(continueOnCapturedContext: false);
		return new Cn115AuctionOutcome(true, Cn115AuctionReject.None, 0L, 0L, 0u);
	}

	private async Task<Cn115AuctionOutcome> MineAsync(GameConnectionState connection, byte[] material, long account, long character, CancellationToken ct)
	{
		IReadOnlyList<uint> page = house == null ? Array.Empty<uint>() : Flatten(house.Mine(account, character));
		await ReplyAsync(connection, material, Cn115AuctionReject.None, page, ct).ConfigureAwait(continueOnCapturedContext: false);
		return new Cn115AuctionOutcome(true, Cn115AuctionReject.None, 0L, 0L, 0u);
	}

	private async Task<Cn115AuctionOutcome> GoldBrowseAsync(GameConnectionState connection, byte[] material, Cn115AuctionRequest request, CancellationToken ct)
	{
		uint hint = request.Get(Cn115AuctionFields.StartValue);
		List<uint> words = new List<uint>();
		if (consignment != null)
		{
			foreach (Cn115GoldOrder order in consignment.OnSale(hint, 50))
			{
				words.Add((uint)order.OrderId);
				words.Add((uint)(order.OrderId >> 32));
				words.Add((uint)Math.Min(order.Gold, uint.MaxValue));
				words.Add((uint)Math.Min(order.Price, uint.MaxValue));
			}
		}
		await ReplyAsync(connection, material, Cn115AuctionReject.None, words, ct).ConfigureAwait(continueOnCapturedContext: false);
		return new Cn115AuctionOutcome(true, Cn115AuctionReject.None, 0L, 0L, 0u);
	}

	



	private static IReadOnlyList<uint> Flatten(IReadOnlyList<Cn115AuctionListing> rows)
	{
		List<uint> words = new List<uint>(1 + rows.Count * 7) { (uint)rows.Count };
		foreach (Cn115AuctionListing row in rows)
		{
			words.Add((uint)row.ListingId);
			words.Add((uint)(row.ListingId >> 32));
			words.Add(row.ItemId);
			words.Add(row.Quantity);
			words.Add((uint)Math.Min(row.UnitPrice, uint.MaxValue));
			words.Add((uint)row.ExpiresAt);
			words.Add((uint)(row.ExpiresAt >> 32));
		}
		return words;
	}

	private async Task ReplyAsync(GameConnectionState connection, byte[] material, Cn115AuctionReject reject, IReadOnlyList<uint> words, CancellationToken ct)
	{
		byte[] body = new byte[4 + words.Count * 4];
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), (uint)reject);
		for (int i = 0; i < words.Count; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4 + i * 4, 4), words[i]);
		}
		byte[] sealedPacket = GamePacketCn115.Seal(1, opcode, Cn115PacketCipher.Transform(material, opcode, body, encrypt: true));
		await connection.Sink.SendAsync(sealedPacket, $"CN115 auction reply C{opcode} reject={(int)reject}", ct).ConfigureAwait(continueOnCapturedContext: false);
	}
}

/// <summary>
/// 装配点：GameDispatcher 的派发表里只有一行
/// <c>Cn115AuctionRegistration.Attach(services.Log, handlers)</c>，
/// 这里负责读环境变量、建独立库、装配域服务，并且跳过已被主表占用的 opcode。
///
/// 环境变量：
///   DNF_AUCTION_OPCODES   = browse=…;publish=…;buy=…;cancel=…;mine=…;goldBrowse=…;goldSell=…;goldBuy=…;goldCancel=…
///   DNF_AUCTION_ARMED     = 1 才允许动资产（默认只记录）
///   DNF_AUCTION_DB        = 拍卖行独立库路径（默认 &lt;cwd&gt;/data/auction.db）
///   DNF_AUCTION_MAIN_DB   = 主角色库路径（默认自动探测 &lt;cwd&gt;/data/dnf115cn.db）
///   DNF_AUCTION_FEE_PERMILLE / _LISTING_SECONDS / _MAX_LISTINGS
///   DNF_AUCTION_CONSIGN_COMMODITY = 金币寄售走点券购买通道时用的商品号
/// </summary>
public static class Cn115AuctionRegistration
{
	private static readonly object Gate = new object();

	private static IReadOnlyList<Cn115AuctionHandler>? registered;

	private static Cn115AuctionHouse? houseService;

	private static Cn115GoldConsignment? consignmentService;
	private static Cn115AuctionExpiryWorker? expiryWorker;
    private static Cn115GoldRecoveryWorker? recoveryWorker;
    static Cn115AuctionRegistration() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    {
        expiryWorker?.Dispose();
        recoveryWorker?.Dispose();
    };

	/// <summary>
	/// 到期扫单入口：宿主在空闲/心跳路径周期调用（返回本轮处理的挂单+寄售单数量）。
	/// 没有这一步，过期挂单会一直躺在 auction_listing(status=0) 里，卖家拿不回物品。
	/// </summary>
	public static int SweepExpired()
	{
		int handled = 0;
		if (houseService != null)
		{
			handled += houseService.ExpireDue();
		}
		if (consignmentService != null)
		{
			handled += consignmentService.ExpireDue(houseService?.Options.ExpireBatch ?? 50);
		}
		return handled;
	}

	public static IReadOnlyList<IGameMessageHandler> Attach(IProtocolLog log, IEnumerable<IGameMessageHandler> existing,
		string? authoritativeMainDatabasePath = null, Cn115Inventory? inventory = null, ICharacterStore? characters = null, PvfAuctionBundleCatalog? bundleCatalog = null)
	{
		ArgumentNullException.ThrowIfNull(log);
		ArgumentNullException.ThrowIfNull(existing);
		// Exact native wire registration is independent of optional legacy opcode
		// maps and Armed. Do not run the unverified word-parser assembly path.
		IGameMessageHandler[] registered = existing.ToArray();
		return Cn115NativeAuctionRegistration.Attach(log, registered, authoritativeMainDatabasePath, inventory, characters,
			registered.OfType<DNF115CN.Game.Protocol.Handlers.Cn115CashBalanceHandler>().SingleOrDefault(), bundleCatalog);
	}

	public static IReadOnlyList<Cn115AuctionHandler> Handlers(IProtocolLog log)
	{
		lock (Gate)
		{
			return registered ??= Build(log);
		}
	}

	private static IReadOnlyList<Cn115AuctionHandler> Build(IProtocolLog log)
	{
		Cn115AuctionProtocolOptions protocol = Cn115AuctionProtocolOptions.FromEnvironment();
		if (protocol.OpCodes.Count == 0)
		{
			log.Write(ProtocolLogLevel.Info, "AUCTION", "拍卖行未注册：DNF_AUCTION_OPCODES 未配置（opcode 数值缺证据，详见 Cn115AuctionHandler 注释）", null);
			// Never create an auction database or enable handlers from this recovery-only path.
			// If a prior run has an auction database, however, load it and keep expiring item listings
			// even while the unverified packet opcodes remain disabled.
			string mainPath = Environment.GetEnvironmentVariable("DNF_AUCTION_MAIN_DB") ?? ProbeMainDatabase();
			string auctionPath = Environment.GetEnvironmentVariable("DNF_AUCTION_DB")
				?? Path.Combine(Path.GetDirectoryName(mainPath) ?? ".", "auction.db");
			if (!File.Exists(mainPath) || !File.Exists(auctionPath))
			{
				return Array.Empty<Cn115AuctionHandler>();
			}
		}
		try
		{
			string mainDb = Environment.GetEnvironmentVariable("DNF_AUCTION_MAIN_DB") ?? ProbeMainDatabase();
			string auctionDb = Environment.GetEnvironmentVariable("DNF_AUCTION_DB")
				?? Path.Combine(Path.GetDirectoryName(mainDb) ?? ".", "auction.db");
			SqliteConnectionFactory main = new SqliteConnectionFactory(mainDb);
			SqliteInventoryStore inventory = new SqliteInventoryStore(main);
			SqliteCashShopStore cash = new SqliteCashShopStore(main);
			Cn115AuctionStore store = new Cn115AuctionStore(auctionDb);
			Cn115AuctionOptions house = new Cn115AuctionOptions
			{
				FeePermille = Cn115AuctionOptions.IntFromEnv("DNF_AUCTION_FEE_PERMILLE", 50),
				ListingSeconds = Cn115AuctionOptions.IntFromEnv("DNF_AUCTION_LISTING_SECONDS", 86400),
				MaxListings = Cn115AuctionOptions.IntFromEnv("DNF_AUCTION_MAX_LISTINGS", 10)
			};
			Cn115GoldConsignmentOptions consign = new Cn115GoldConsignmentOptions
			{
				Commodity = (uint)Cn115AuctionOptions.IntFromEnv("DNF_AUCTION_CONSIGN_COMMODITY", 0)
			};
			Cn115AuctionHouse houseService = new Cn115AuctionHouse(store, inventory, log, house);
			Cn115GoldConsignment consignService = new Cn115GoldConsignment(store, inventory, new Cn115CashShopLedger(cash, consign), log, consign);
			Cn115AuctionRegistration.houseService = houseService;
			Cn115AuctionRegistration.consignmentService = consignService;
			Cn115AuctionRegistration.expiryWorker = new Cn115AuctionExpiryWorker(houseService, log);
            if (Environment.GetEnvironmentVariable("DNF_AUCTION_RECOVERY_ENABLED") == "1") recoveryWorker = new Cn115GoldRecoveryWorker(consignService, log, house.ExpireBatch);
			List<Cn115AuctionHandler> handlers = new List<Cn115AuctionHandler>();
			foreach (KeyValuePair<Cn115AuctionCommand, ushort> pair in protocol.OpCodes)
			{
				handlers.Add(new Cn115AuctionHandler(pair.Value, pair.Key, houseService, consignService, inventory, protocol, log));
			}
			log.Write(ProtocolLogLevel.Info, "AUCTION", $"拍卖行已注册 {handlers.Count} 个 opcode，armed={(protocol.Armed ? 1 : 0)}，db={auctionDb}", null);
			return handlers;
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, "AUCTION", $"拍卖行装配失败：{ex.GetType().Name}: {ex.Message}", null);
			return Array.Empty<Cn115AuctionHandler>();
		}
	}

	private static string ProbeMainDatabase()
	{
		foreach (string root in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
		{
			string candidate = Path.Combine(root, "data", "dnf115cn.db");
			if (File.Exists(candidate))
			{
				return candidate;
			}
		}
		return Path.Combine(Directory.GetCurrentDirectory(), "data", "dnf115cn.db");
	}
}
