using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
namespace DNF115CN.Game.Protocol;
public sealed class Cn115ExplorerClub(PvfExplorerClubCatalog catalog, SqliteExplorerStore store, ICharacterStore characters, Cn115Inventory inventory, Cn115ShopInventory delivery, TimeProvider? time = null)
{
	private readonly TimeProvider clock = time ?? TimeProvider.System;
	private readonly ExplorerCurrencyRule[] currencies = catalog.Shops.Values.Select((ExplorerClubShop s) => new ExplorerCurrencyRule(s.Index, s.Maximum, s.ExperiencePerPoint, s.PointsPerStep, s.ResetPoints)).ToArray();
	public PvfExplorerCollectionCatalog? CollectionCatalog { get; set; }
	public byte[]? AccountName(long account) => store.ReadName(account);
	public IReadOnlyList<long> RegisteredCharacters(long account) => store.RegisteredCharacters(account);

	private string Period => clock.GetUtcNow().ToOffset(TimeSpan.FromHours(8)).AddHours(-6.0)
		.ToString("yyyyMM", CultureInfo.InvariantCulture);
	private static ExplorerCharacterCn115 ProjectCharacter(GameConnectionState connection, CharacterRecord c)
	{
		return checked(new ExplorerCharacterCn115(c.Job, c.Growth, (uint)c.Id, (uint)c.Id, c.NameBytes, connection.Cn115ServerNo, c.Awakening, c.Level));
	}
	public byte[] Candidates(GameConnectionState connection, long account, ExplorerClassCn115 request)
	{
		ExplorerCharacterCn115[] array = (from c in characters.List(account)
			where c.Job == request.Job && c.Growth == request.Growth && c.Awakening >= request.Awakening
			orderby c.Id
			select ProjectCharacter(connection, c)).ToArray();
		return ExplorerCollectionCn115.CandidatesReply(connection.Cn115ServerNo, array);
	}
	public byte[] RegisterCharacter(GameConnectionState connection, long account, ExplorerCharacterRegistrationCn115 request)
	{
		if (request.Server == connection.Cn115ServerNo && request.Class.Awakening == 2)
		{
			CharacterRecord characterRecord = characters.Find(account, request.Character);
			if ((object)characterRecord != null && characterRecord.Job == request.Class.Job && characterRecord.Growth == request.Class.Growth && store.RegisterCharacter(account, characterRecord.Id, characterRecord.Job, characterRecord.Growth, 2))
			{
				return ExplorerCollectionCn115.CharacterReply(ProjectCharacter(connection, characterRecord));
			}
		}
		return ExplorerClubCn115.PurchaseReply(success: false, 3);
	}
	public byte[] RemoveCharacter(long account, ExplorerClassCn115 request)
	{
		return ExplorerClubCn115.PurchaseReply(request.Awakening == 2 && store.RemoveCharacter(account, request.Job, request.Growth), 3);
	}
	public async Task SendBooksAsync(GameConnectionState connection, long account, CancellationToken ct)
	{
		if (CollectionCatalog != null)
		{
			for (uint book = 0u; book < 2; book++)
			{
				ExplorerBookState explorerBookState = store.Book(account, book);
				await SendAsync(connection, 0, 2425, ExplorerCollectionCn115.Book(book, explorerBookState.Items, explorerBookState.Groups), ct);
			}
		}
	}
	public (ExplorerRegistrationStatus Status, uint Item) RegisterBook(CharacterRecord character, ExplorerBookRegistrationCn115 request, string operation)
	{
		if (CollectionCatalog == null || request.Book > 1 || request.Operation != 0 || request.Space != 0 || (long)request.Slot > 32767L)
		{
			return (Status: ExplorerRegistrationStatus.Invalid, Item: 0u);
		}
		ExplorerCollectionReceipt explorerCollectionReceipt = store.FindBookRegistration(character.AccountId, operation);
		if ((object)explorerCollectionReceipt != null)
		{
			if (explorerCollectionReceipt.Character != character.Id || explorerCollectionReceipt.Book != request.Book || explorerCollectionReceipt.Slot != request.Slot)
			{
				return (Status: ExplorerRegistrationStatus.Invalid, Item: 0u);
			}
			return (Status: ExplorerRegistrationStatus.AlreadyRegistered, Item: explorerCollectionReceipt.Item);
		}
		ExplorerCollectionBook explorerCollectionBook = CollectionCatalog.Books[(int)request.Book];
		InventoryItemRecord inventoryItemRecord = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, (short)request.Slot));
		if ((object)inventoryItemRecord != null && inventoryItemRecord.State.Length == 212)
		{
			uint? num = explorerCollectionBook.Resolve(inventoryItemRecord.Item);
			if (num.HasValue)
			{
				uint canonical = num.GetValueOrDefault();
				bool flag = (object)inventory.Rule(inventoryItemRecord.Item) != null;
				bool num2;
				if (!flag)
				{
					if ((object)delivery.Stackable(inventoryItemRecord.Item) == null)
					{
						goto IL_0194;
					}
					num2 = inventoryItemRecord.Address.Slot < 65;
				}
				else
				{
					num2 = !inventory.CanPlace(character, inventoryItemRecord, inventoryItemRecord.Address);
				}
				if (!num2)
				{
					uint count = (flag ? 1u : BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6)));
					List<ExplorerCollectionPlan> list = new List<ExplorerCollectionPlan>();
					foreach (ExplorerCollectionGroup item in explorerCollectionBook.Groups.Where((ExplorerCollectionGroup g) => g.Items.Contains(canonical)))
					{
						List<MailAttachment> list2 = new List<MailAttachment>();
						bool supported = true;
						foreach (ExplorerCollectionReward reward in item.Rewards)
						{
							if (reward.Type == 2)
							{
								continue;
							}
							if (reward.Type != 0)
							{
								supported = false;
								continue;
							}
							Cn115StackGrantPlanner.Plan plan = delivery.Plan(Array.Empty<InventoryItemRecord>(), new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((reward.Id, reward.Count)));
							if ((object)plan == null)
							{
								supported = false;
								continue;
							}
							CashShopDelivery[] newItems = plan.NewItems;
							foreach (CashShopDelivery cashShopDelivery in newItems)
							{
								list2.Add(new MailAttachment(cashShopDelivery.Item, ((object)inventory.Rule(cashShopDelivery.Item) != null) ? 1u : BinaryPrimitives.ReadUInt32LittleEndian(cashShopDelivery.State.AsSpan(6)), cashShopDelivery.State, cashShopDelivery.Sockets, cashShopDelivery.Auxiliary));
							}
						}
						list.Add(new ExplorerCollectionPlan(item.Id, item.Items, item.Required, supported, list2));
					}
					return (Status: store.RegisterBook(character.AccountId, character.Id, request.Book, inventoryItemRecord, canonical, CollectionCatalog.ConsumeItem, count, list, clock.GetUtcNow().ToUnixTimeSeconds(), operation), Item: canonical);
				}
				goto IL_0194;
			}
		}
		return (Status: ExplorerRegistrationStatus.Invalid, Item: 0u);
		IL_0194:
		return (Status: ExplorerRegistrationStatus.Invalid, Item: 0u);
	}
	public uint EffectLevel(long account)
	{
		long? num = store.ContributedExperience(account);
		if (num.HasValue)
		{
			long valueOrDefault = num.GetValueOrDefault();
			return catalog.Project(valueOrDefault).Level;
		}
		return 0u;
	}
	public byte[]? Query(GameConnectionState connection, long account, ExplorerQueryCn115 request)
        => QueryCore(connection, account, request, false);
    public Cn115TownPresence? TownPresence { get; set; }
    public byte[]? QueryVisible(GameConnectionState viewer, ExplorerQueryCn115 request)
    {
        var stamp = viewer.Session.ReadIdentity();
        if (!viewer.Session.Owns(stamp) || request.Mode > 2 || request.Character == stamp.Character ||
            TownPresence?.VisibleAccount(viewer, request.Character) is not long target) return null;
        IReadOnlyList<CharacterRecord> targetChars = characters.List(target);
        if (!targetChars.Any(c => c.Id == request.Character)) return null;
        if (request.Mode == 2)
        {
            HashSet<long> registered = store.RegisteredCharacters(target).ToHashSet();
            ExplorerCharacterCn115[] registeredList = (from c in targetChars
                where registered.Contains(c.Id)
                orderby c.Job, c.Growth
                select ProjectCharacter(viewer, c)).ToArray();
            ExplorerClassCn115[] attained = (from c in targetChars
                where c.Growth > 0
                group c by (Job: c.Job, Growth: c.Growth) into g
                orderby g.Key.Job, g.Key.Growth
                select new ExplorerClassCn115(g.Key.Job, g.Key.Growth, g.Max((CharacterRecord c) => c.Awakening))).ToArray();
            if (!viewer.Session.Owns(stamp) || TownPresence.VisibleAccount(viewer, request.Character) != target) return null;
            return ExplorerClubCn115.Roster(request, viewer.Cn115ServerNo, viewer.Cn115ChannelNo, ExplorerCollectionCn115.Roster(registeredList, attained));
        }
        if (store.VisibleOverview(target, request.Character) is not { } overview) return null;
        var level = catalog.Project(overview.Experience);
        var created = DateTimeOffset.Parse(overview.CreatedAt, CultureInfo.InvariantCulture).ToOffset(TimeSpan.FromHours(8));
        if (!viewer.Session.Owns(stamp) || TownPresence.VisibleAccount(viewer, request.Character) != target) return null;
        return checked(ExplorerClubCn115.Overview(request, viewer.Cn115ServerNo, viewer.Cn115ChannelNo,
            (uint)(created.Year * 10000 + created.Month * 100 + created.Day), overview.Name,
            new ExplorerOverviewCn115(level.Level, level.Experience, (ushort)targetChars.Count, new Dictionary<byte,(uint,uint)>(), new Dictionary<uint,uint>())));
    }
    internal Task SendRosterOverviewAsync(GameConnectionState connection, long account, ushort actor, CancellationToken ct)
    {
        if (connection.Session.AccountId != account || connection.Session.SelectedCharacterId.HasValue) return Task.CompletedTask;
        var overview = QueryCore(connection, account, new ExplorerQueryCn115(actor, 0u), true);
        return overview == null ? Task.CompletedTask : SendAsync(connection, 0, 1331, overview[1..], ct);
    }
    private byte[]? QueryCore(GameConnectionState connection, long account, ExplorerQueryCn115 request, bool forRoster)
	{
		IReadOnlyList<CharacterRecord> readOnlyList = characters.List(account);
		if ((!forRoster && request.Character != connection.Session.SelectedCharacterId) || !readOnlyList.Any((CharacterRecord c) => c.Id == request.Character))
		{
			return null;
		}
		ExplorerAccountState explorerAccountState = store.Read(account, currencies, Period);
		if ((object)explorerAccountState == null)
		{
			return null;
		}
		if (request.Mode == 2)
		{
			HashSet<long> registered = store.RegisteredCharacters(account).ToHashSet();
			ExplorerCharacterCn115[] registered2 = (from c in readOnlyList
				where registered.Contains(c.Id)
				orderby c.Job, c.Growth
				select ProjectCharacter(connection, c)).ToArray();
			ExplorerClassCn115[] attained = (from c in readOnlyList
				where c.Growth > 0
				group c by (Job: c.Job, Growth: c.Growth) into g
				orderby g.Key.Job, g.Key.Growth
				select new ExplorerClassCn115(g.Key.Job, g.Key.Growth, g.Max((CharacterRecord c) => c.Awakening))).ToArray();
			return ExplorerClubCn115.Roster(request, connection.Cn115ServerNo, connection.Cn115ChannelNo, ExplorerCollectionCn115.Roster(registered2, attained));
		}
		(uint, ulong) tuple = catalog.Project(explorerAccountState.Experience);
		DateTimeOffset dateTimeOffset = DateTimeOffset.Parse(explorerAccountState.CreatedAt, CultureInfo.InvariantCulture).ToOffset(TimeSpan.FromHours(8));
		return checked(ExplorerClubCn115.Overview(request, connection.Cn115ServerNo, connection.Cn115ChannelNo, (uint)(dateTimeOffset.Year * 10000 + dateTimeOffset.Month * 100 + dateTimeOffset.Day), explorerAccountState.Name, new ExplorerOverviewCn115(tuple.Item1, tuple.Item2, (ushort)readOnlyList.Count, explorerAccountState.Wallets.ToDictionary((ExplorerWallet w) => w.Shop, (ExplorerWallet w) => (Points: w.Points, Remainder: w.Remainder)), explorerAccountState.Purchases)));
	}
	public async Task SendSnapshotAsync(GameConnectionState connection, long account, long character, CancellationToken ct)
	{
		byte[] array = Query(connection, account, new ExplorerQueryCn115(checked((ushort)character), 0u));
		if (array != null)
		{
			await SendAsync(connection, 0, 1331, array[1..], ct);
		}
	}
	public ExplorerPurchaseStatus Purchase(GameConnectionState connection, CharacterRecord character, string operation, ExplorerPurchaseCn115 order)
	{
		ExplorerPurchaseStatus? explorerPurchaseStatus = store.FindPurchase(character.AccountId, character.Id, operation, order.Shop, order.Item, order.Quantity);
		if (explorerPurchaseStatus.HasValue)
		{
			return explorerPurchaseStatus.Value;
		}
		if (!catalog.Shops.TryGetValue(order.Shop, out ExplorerClubShop value) || !value.Offers.TryGetValue(order.Item, out ExplorerClubOffer value2))
		{
			return ExplorerPurchaseStatus.Invalid;
		}
		if (order.Quantity > value2.Limit)
		{
			return ExplorerPurchaseStatus.Limit;
		}
		if (delivery.Reject(order.Item) != null)
		{
			return ExplorerPurchaseStatus.Invalid;
		}
		inventory.BuildBags(connection, character);
		Cn115StackGrantPlanner.Plan plan = delivery.Plan(inventory.Items(character), new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((order.Item, order.Quantity)), avatarLastSlot: inventory.AvatarLastSlot(character));
		if ((object)plan == null)
		{
			return ExplorerPurchaseStatus.Inventory;
		}
		return store.Purchase(character.AccountId, character.Id, operation, checked(new ExplorerPurchaseRule(order.Shop, order.Item, (uint)value2.Price, (uint)value2.Limit, catalog.RequiredCharacterExperience(value2.Level))), order.Quantity, currencies, Period, plan.NewItems, plan.Updates);
	}
	public static Task SendAsync(GameConnectionState connection, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		bool flag = body.Length > 256;
		if (flag)
		{
			using MemoryStream memoryStream = new MemoryStream();
			using (ZLibStream zLibStream = new ZLibStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
			{
				zLibStream.Write(body);
			}
			body = memoryStream.ToArray();
		}
		int num = opcode % 14;
		bool flag2 = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? true : false);
		int num2;
		if (flag2)
		{
			num2 = 16;
		}
		else
		{
			num2 = ((opcode % 14 == 10) ? 4 : 8);
		}
		Array.Resize(ref body, (body.Length + num2 - 1) / num2 * num2);
		return connection.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, opcode, body, encrypt: true), flag), $"CN115 explorer category={category} opcode={opcode}", ct);
	}
}
