#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class SymbolEmblemResonanceException(ushort errorCode, string message) : IOException(message)
{
	public ushort ErrorCode { get; } = errorCode;
}

public sealed class Cn115SymbolEmblemResonance(
	SqliteInventoryStore store,
	SqliteSymbolEmblemResonanceStore resonance,
	Cn115ShopInventory? delivery,
	PvfSymbolEmblemResonanceCatalog catalog,
	Cn115BootstrapOptions options,
	Func<int, int, int>? random = null,
	TimeProvider? time = null)
{
	public sealed record Result(byte[] Response, byte[] Board, bool MailQueued, bool Replayed);

	private const int PackedResponseLength = SymbolEmblemResonanceCn115.ResponseSize + SymbolEmblemResonanceCn115.BoardSize;

	private readonly string _instance = Guid.NewGuid().ToString("N");

	public PvfSymbolEmblemResonanceCatalog Catalog => catalog;

	public static bool HandlesEtcAction(uint action)
	{
		return PvfSymbolEmblemTicket.HandlesAction(action);
	}

	private int Roll(int min, int max)
	{
		if (min >= max)
		{
			throw new ArgumentOutOfRangeException(nameof(max), "Invalid resonance roll bounds");
		}
		int value = (random ?? RandomNumberGenerator.GetInt32)(min, max);
		if (value < min || value >= max)
		{
			throw new InvalidDataException("Invalid symbol emblem resonance roll");
		}
		return value;
	}

	public byte[] ReadSymbols(CharacterRecord character)
	{
		SymbolEmblemResonanceRecord? row = resonance.Read(character.AccountId, character.Id);
		byte[] symbols = (row != null && row.Symbols.Length == SymbolEmblemResonanceCn115.SymbolsSize)
			? row.Symbols.ToArray()
			: catalog.DefaultSymbols();
		for (byte type = 0; type < SymbolEmblemResonanceCn115.SymbolCount; type++)
		{
			catalog.ResolveSlot(symbols, type);
		}
		return catalog.SyncMultiColor(symbols);
	}

	public byte[] ReadBoard(CharacterRecord character)
	{
		SymbolEmblemResonanceRecord? row = resonance.Read(character.AccountId, character.Id);
		if (row != null
			&& string.Equals(row.RulesHash, catalog.RulesHash, StringComparison.Ordinal)
			&& row.Board.Length == SymbolEmblemResonanceCn115.BoardSize)
		{
			if (row.Board[0x30] != 0)
			{
				// Validate stored active board structure before sending.
				SymbolEmblemResonanceCn115.ParseActiveBoardCards(row.Board);
			}
			return row.Board.ToArray();
		}
		return SymbolEmblemResonanceCn115.IdleBoardBytes();
	}

	public Result Start(CharacterRecord character, string key, byte[] identity)
	{
		SymbolEmblemResonanceCn115.ParseStart(identity);
		InventoryUseResult? existing = store.FindUse(character.AccountId, character.Id, key, identity);
		if (existing != null)
		{
			return Unpack(existing, mailQueued: false);
		}

		SymbolEmblemResonanceRecord? row = resonance.Read(character.AccountId, character.Id);
		byte[] symbols = ReadSymbols(character);

		if (row != null
			&& row.Board.Length == SymbolEmblemResonanceCn115.BoardSize
			&& string.Equals(row.RulesHash, catalog.RulesHash, StringComparison.Ordinal)
			&& row.Board[0x30] != 0
			&& !catalog.AllBaseMaxed(symbols))
		{
			SymbolEmblemResonanceCn115.Card[] existingCards = SymbolEmblemResonanceCn115.ParseActiveBoardCards(row.Board);
			bool allValid = existingCards.All(c => c.SymbolType == SymbolEmblemResonanceCn115.MultiColorSymbolType || !catalog.IsMax(symbols, c.SymbolType));
			if (allValid)
			{
				byte[] reusedBoard = row.Board.ToArray();
				return Commit(character, key, identity, row, symbols, reusedBoard, reusedBoard, Array.Empty<EquipmentMaterialConsumption>(), mail: null);
			}
		}

		SymbolEmblemResonanceCn115.Card[] cards = GenerateCards(symbols);
		byte[] activeBoard = SymbolEmblemResonanceCn115.EncodeBoard(cards, SymbolEmblemResonanceCn115.ResultIdle, null);
		return Commit(character, key, identity, row, symbols, activeBoard, activeBoard, Array.Empty<EquipmentMaterialConsumption>(), mail: null);
	}

	public Result Attempt(CharacterRecord character, string key, byte[] identity)
	{
		SymbolEmblemResonanceCn115.AttemptRequest request = SymbolEmblemResonanceCn115.ParseAttempt(identity);
		InventoryUseResult? existing = store.FindUse(character.AccountId, character.Id, key, identity);
		if (existing != null)
		{
			return Unpack(existing, mailQueued: false);
		}

		SymbolEmblemResonanceRecord? row = resonance.Read(character.AccountId, character.Id);
		if (row == null)
		{
			throw new InvalidDataException("Symbol emblem resonance board has not been started");
		}
		if (!string.Equals(row.RulesHash, catalog.RulesHash, StringComparison.Ordinal))
		{
			throw new InvalidDataException("Symbol emblem resonance rules hash changed; restart board");
		}

		SymbolEmblemResonanceCn115.Card[] cards = SymbolEmblemResonanceCn115.ParseActiveBoardCards(row.Board);
		byte selectedType = cards[request.CardIndex].SymbolType;
		byte[] symbols = catalog.SyncMultiColor(row.Symbols.ToArray());

		PvfSymbolEmblemResonanceCatalog.LevelRule selectedRule;
		if (selectedType == SymbolEmblemResonanceCn115.MultiColorSymbolType)
		{
			if (catalog.AllBaseMaxed(symbols))
			{
				throw new InvalidDataException("All symbol emblems are already maxed");
			}
			selectedRule = catalog.RuleForMultiColor(symbols);
		}
		else
		{
			selectedRule = catalog.RuleForBase(symbols, selectedType);
		}

		if (request.MaterialItemId != catalog.CostItemId)
		{
			throw new InvalidDataException("Selected material item does not match resonance cost item");
		}

		uint cost = selectedType == SymbolEmblemResonanceCn115.MultiColorSymbolType
			? catalog.MultiColorCost
			: selectedRule.Cost;

		List<EquipmentMaterialConsumption> materials = SelectMaterials(character, request.InventorySlot, catalog.CostItemId, cost);

		List<int> matchingIndices = Enumerable.Range(0, cards.Length)
			.Where(index => selectedType == SymbolEmblemResonanceCn115.MultiColorSymbolType
				|| cards[index].SymbolType == selectedType
				|| cards[index].SymbolType == SymbolEmblemResonanceCn115.MultiColorSymbolType)
			.ToList();

		int duplicateBonus = (selectedType < SymbolEmblemResonanceCn115.BaseSymbolCount && matchingIndices.Count > 1)
			? checked(matchingIndices.Count * catalog.DuplicateButtonBonusRate)
			: 0;
		int successRate = Math.Min(10000, checked(selectedRule.SuccessRateBasisPoints + duplicateBonus));
		bool succeeded = Roll(0, 10000) < successRate;

		List<int> chain = new List<int>();
		SpecialDungeonMail? failMail = null;

		if (succeeded)
		{
			Advance(symbols, selectedType);
			matchingIndices.Remove((int)request.CardIndex);
			foreach (int comboRate in catalog.ComboRates)
			{
				if (matchingIndices.Count == 0 || Roll(0, 10000) >= comboRate)
				{
					break;
				}
				int pick = Roll(0, matchingIndices.Count);
				int comboIndex = matchingIndices[pick];
				matchingIndices.RemoveAt(pick);
				chain.Add(comboIndex);
				byte comboType = cards[comboIndex].SymbolType;
				if (comboType == SymbolEmblemResonanceCn115.MultiColorSymbolType)
				{
					comboType = selectedType;
				}
				Advance(symbols, comboType);
			}
		}
		else
		{
			failMail = BuildFailRewardMail(character.AccountId, character.Id, key);
		}

		catalog.SyncMultiColor(symbols);

		uint outcome = succeeded
			? (chain.Count > 0 ? SymbolEmblemResonanceCn115.ResultGreatSuccess : SymbolEmblemResonanceCn115.ResultSuccess)
			: SymbolEmblemResonanceCn115.ResultFailure;

		byte[] settlementBoard = SymbolEmblemResonanceCn115.EncodeBoard(null, outcome, chain);
		byte[] idleBoard = SymbolEmblemResonanceCn115.IdleBoardBytes();

		return Commit(character, key, identity, row, symbols, idleBoard, settlementBoard, materials, failMail);
	}

	private SymbolEmblemResonanceCn115.Card[] GenerateCards(ReadOnlySpan<byte> symbols)
	{
		int[] weights = new int[SymbolEmblemResonanceCn115.BaseSymbolCount];
		long totalWeightLong = 0;
		for (byte type = 0; type < SymbolEmblemResonanceCn115.BaseSymbolCount; type++)
		{
			if (!catalog.IsMax(symbols, type))
			{
				int w = catalog.RuleForBase(symbols, type).Weight;
				weights[type] = w;
				totalWeightLong += w;
			}
		}
		if (totalWeightLong <= 0 || totalWeightLong > int.MaxValue)
		{
			throw new InvalidDataException("All symbol emblems are already maxed");
		}
		int totalWeight = (int)totalWeightLong;
		SymbolEmblemResonanceCn115.Card[] cards = new SymbolEmblemResonanceCn115.Card[SymbolEmblemResonanceCn115.CardCount];
		for (int i = 0; i < cards.Length; i++)
		{
			if (Roll(0, 10000) < catalog.MultiColorAppearanceRate)
			{
				cards[i] = new SymbolEmblemResonanceCn115.Card(
					SymbolEmblemResonanceCn115.MultiColorSymbolType,
					checked((uint)catalog.MultiColorAppearanceRate));
				continue;
			}
			int roll = Roll(0, totalWeight);
			byte picked = 0;
			for (byte type = 0; type < SymbolEmblemResonanceCn115.BaseSymbolCount - 1; type++)
			{
				if (roll < weights[type])
				{
					picked = type;
					goto Picked;
				}
				roll -= weights[type];
			}
			picked = SymbolEmblemResonanceCn115.BaseSymbolCount - 1;
			// If the last base symbol is maxed (weight == 0), find the last non-zero weight.
			if (weights[picked] == 0)
			{
				for (int fallback = SymbolEmblemResonanceCn115.BaseSymbolCount - 1; fallback >= 0; fallback--)
				{
					if (weights[fallback] > 0)
					{
						picked = (byte)fallback;
						break;
					}
				}
			}
		Picked:
			uint appearanceRate = checked((uint)(((long)weights[picked] * 10000L + totalWeight / 2) / totalWeight));
			cards[i] = new SymbolEmblemResonanceCn115.Card(picked, appearanceRate);
		}
		return cards;
	}

	private void Advance(byte[] symbols, byte symbolType)
	{
		if (symbolType == SymbolEmblemResonanceCn115.MultiColorSymbolType)
		{
			for (byte type = 0; type < SymbolEmblemResonanceCn115.BaseSymbolCount; type++)
			{
				if (!catalog.IsMax(symbols, type))
				{
					catalog.AdvanceBaseOneStep(symbols, type);
				}
			}
			return;
		}
		if (symbolType < SymbolEmblemResonanceCn115.BaseSymbolCount && !catalog.IsMax(symbols, symbolType))
		{
			catalog.AdvanceBaseOneStep(symbols, symbolType);
		}
	}

	private List<EquipmentMaterialConsumption> SelectMaterials(CharacterRecord character, int requestedSlot, uint itemId, uint requiredCount)
	{
		DateTimeOffset now = (time ?? TimeProvider.System).GetUtcNow();
		PvfContentRecord? stackable = delivery?.Stackable(itemId);
		PvfStackableInventoryRules.Rule? rule = stackable != null ? PvfStackableInventoryRules.Read(stackable) : null;
		byte preferredSpace = rule != null
			? (rule.AccountInventory ? SqliteAccountCommonItemStore.AccountInventorySpace : (rule.AccountCommon ? SqliteAccountCommonItemStore.Space : (byte)0))
			: SqliteAccountCommonItemStore.Space;

		IReadOnlyList<InventoryItemRecord> allRows = store.ListWithAccountCommonItems(character.AccountId, character.Id);
		List<InventoryItemRecord> candidates = new List<InventoryItemRecord>();
		foreach (InventoryItemRecord row in allRows)
		{
			if (row.Item != itemId || row.State.Length != 212 || row.Sockets.Length != 0 || row.Auxiliary.Length != 0)
			{
				continue;
			}
			if (row.Fusion != null && row.Fusion.Length > 0)
			{
				continue;
			}
			if (BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(2)) != itemId)
			{
				continue;
			}
			uint count = BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(6));
			if (count == 0 || count > int.MaxValue)
			{
				continue;
			}
			if (rule != null)
			{
				if (!Cn115MaterialInventory.CanConsume(row, rule))
				{
					continue;
				}
				if (Cn115ItemExpiration.IsExpired(row.State, rule.ExpirationLocal, now, options.LocalPermanentItems))
				{
					continue;
				}
			}
			else
			{
				bool allowedSpace = (row.Address.Space == 0 && row.Address.Slot >= 2)
					|| (SqliteAccountCommonItemStore.IsAccountSpace(row.Address.Space)
						&& row.Address.Slot >= 0
						&& row.Address.Slot <= SqliteAccountCommonItemStore.MaximumSlot(row.Address.Space));
				if (!allowedSpace)
				{
					continue;
				}
			}
			candidates.Add(row);
		}

		short slot = checked((short)requestedSlot);
		List<InventoryItemRecord> ordered = candidates
			.OrderBy(item => item.Address == new ItemAddress(preferredSpace, slot) ? 0
				: item.Address.Space == preferredSpace ? 1
				: item.Address == new ItemAddress(0, slot) ? 2
				: item.Address.Space == SqliteAccountCommonItemStore.Space ? 3
				: item.Address.Space == SqliteAccountCommonItemStore.AccountInventorySpace ? 4
				: 5)
			.ThenBy(item => item.Address.Slot)
			.ThenBy(item => item.Instance)
			.ToList();

		List<EquipmentMaterialConsumption> plan = new List<EquipmentMaterialConsumption>();
		uint remaining = requiredCount;
		foreach (InventoryItemRecord stack in ordered)
		{
			if (remaining == 0)
			{
				break;
			}
			uint available = BinaryPrimitives.ReadUInt32LittleEndian(stack.State.AsSpan(6));
			uint take = Math.Min(available, remaining);
			if (take > 0)
			{
				plan.Add(new EquipmentMaterialConsumption(stack, take));
				remaining -= take;
			}
		}

		if (remaining > 0)
		{
			throw new SymbolEmblemResonanceException(
				SymbolEmblemResonanceCn115.InsufficientMaterialErrorCode,
				$"Insufficient symbol emblem resonance material {itemId}: need {requiredCount}");
		}

		return plan;
	}

	private SpecialDungeonMail BuildFailRewardMail(long accountId, long characterId, string key)
	{
		uint rewardItem = catalog.FailReward.ItemId;
		uint rewardCount = catalog.FailReward.Count;
		MailAttachment[] attachments;
		if (delivery != null && delivery.Stackable(rewardItem) != null)
		{
			Cn115StackGrantPlanner.Plan plan = delivery.Plan(
				Array.Empty<InventoryItemRecord>(),
				[(rewardItem, rewardCount)],
				allowQuestItems: true)
				?? throw new InvalidDataException($"Unable to plan symbol emblem resonance fail reward {rewardItem}");
			attachments = plan.NewItems
				.Select(item => new MailAttachment(
					item.Item,
					BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6)),
					item.State,
					item.Sockets,
					item.Auxiliary))
				.ToArray();
		}
		else
		{
			byte[] state = new byte[212];
			BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), rewardItem);
			BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), rewardCount);
			attachments = [new MailAttachment(rewardItem, rewardCount, state, Array.Empty<byte>(), Array.Empty<byte>())];
		}
		long now = (time ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
		long expires = checked(now + Cn115Mail.DeliveryLifetimeSeconds);
		Guid mailReq = new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"symbol-emblem-fail:{accountId}:{characterId}:{key}")).AsSpan(0, 16));
		return new SpecialDungeonMail(mailReq, PvfSymbolEmblemResonanceCatalog.DefaultMailSender, now, expires, attachments);
	}

	private Result Commit(
		CharacterRecord character,
		string key,
		byte[] identity,
		SymbolEmblemResonanceRecord? expected,
		byte[] symbols,
		byte[] persistedBoard,
		byte[] wireBoard,
		IReadOnlyList<EquipmentMaterialConsumption> materials,
		SpecialDungeonMail? mail)
	{
		long nextRevision = checked((expected?.Revision ?? 0L) + 1L);
		SymbolEmblemResonanceRecord next = new SymbolEmblemResonanceRecord(nextRevision, catalog.RulesHash, symbols, persistedBoard);
		byte[] success = SymbolEmblemResonanceCn115.Success();
		byte[] packed = new byte[PackedResponseLength];
		success.CopyTo(packed, 0);
		wireBoard.CopyTo(packed, SymbolEmblemResonanceCn115.ResponseSize);

		InventoryUseResult committed = resonance.Commit(
			character.AccountId,
			character.Id,
			key,
			identity,
			expected,
			next,
			materials,
			packed,
			mail)
			?? throw new InvalidDataException("Symbol emblem resonance state or materials changed before commit");

		return Unpack(committed, mailQueued: !committed.Replayed && mail != null);
	}

	private static Result Unpack(InventoryUseResult committed, bool mailQueued)
	{
		if (committed.Response.Length != PackedResponseLength)
		{
			throw new InvalidDataException("Invalid stored symbol emblem resonance replay payload");
		}
		byte[] reply = committed.Response.AsSpan(0, SymbolEmblemResonanceCn115.ResponseSize).ToArray();
		byte[] board = committed.Response.AsSpan(SymbolEmblemResonanceCn115.ResponseSize, SymbolEmblemResonanceCn115.BoardSize).ToArray();
		return new Result(reply, board, mailQueued, committed.Replayed);
	}

	public InventoryUseResult UseTicket(
		CharacterRecord character,
		string key,
		byte[] identity,
		Cn115Inventory? inventory = null)
	{
		ArgumentNullException.ThrowIfNull(character);
		ArgumentNullException.ThrowIfNull(identity);

		EtcItemCn115.Request request = EtcItemCn115.Parse(identity);
		if (!HandlesEtcAction(request.Action)
			|| request.SourceSpace != 0
			|| request.SourceSlot < 3
			|| request.TargetSpace != 0
			|| request.TargetSlot != 0)
		{
			throw new InvalidDataException("Invalid symbol emblem ticket request");
		}

		InventoryUseResult? existing = store.FindUse(character.AccountId, character.Id, key, identity);
		if (existing != null)
		{
			return existing;
		}

		InventoryItemRecord item = store.List(character.AccountId, character.Id)
			.SingleOrDefault(i => i.Address == new ItemAddress(0, request.SourceSlot))
			?? throw new InvalidDataException("Missing owned symbol emblem ticket");

		PvfContentRecord script = delivery?.Stackable(item.Item)
			?? throw new InvalidDataException($"Missing symbol emblem ticket PVF for item {item.Item}");

		bool permanent = inventory?.ItemsNeverExpire ?? options.LocalPermanentItems;
		PvfSymbolEmblemTicket.Rule ticket = PvfSymbolEmblemTicket.Read(script, permanent);
		if (ticket.Action != request.Action)
		{
			throw new InvalidDataException($"Symbol emblem ticket item {item.Item} action {ticket.Action} does not match request action {request.Action}");
		}

		PvfStackableInventoryRules.Rule stackRule = PvfStackableInventoryRules.Read(script);
		DateTimeOffset now = (time ?? TimeProvider.System).GetUtcNow();
		if (!Cn115StackableSlots.CanPlace(stackRule, request.SourceSlot, options)
			|| item.State.Length != 212
			|| BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item
			|| item.Sockets.Length != 0
			|| item.Auxiliary.Length != 0
			|| (item.Fusion != null && item.Fusion.Length > 0))
		{
			throw new InvalidDataException($"Symbol emblem ticket {item.Item} slot or instance state is invalid");
		}

		uint count = BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6));
		if (count == 0 || count > int.MaxValue)
		{
			throw new InvalidDataException($"Symbol emblem ticket {item.Item} stack count is invalid");
		}

		if (character.Level < ticket.Use.MinimumLevel)
		{
			throw new InvalidDataException($"Symbol emblem ticket {item.Item} requires character level {ticket.Use.MinimumLevel}");
		}

		if (ticket.Use.Jobs.Length != 0 && !ticket.Use.Jobs.Contains("[all]"))
		{
			string? jobToken = inventory?.JobToken(character);
			if (jobToken == null || !ticket.Use.Jobs.Contains(jobToken))
			{
				throw new InvalidDataException($"Symbol emblem ticket {item.Item} job restriction failed");
			}
		}

		if (Cn115ItemExpiration.IsExpired(item.State, ticket.Use.ExpirationLocal, now, permanent))
		{
			throw new InvalidDataException($"Symbol emblem ticket {item.Item} is expired");
		}

		if (!permanent && ticket.PeriodDays.HasValue)
		{
			uint deadline = BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(Cn115ItemExpiration.Offset));
			if (deadline == 0 || deadline == uint.MaxValue)
			{
				throw new InvalidDataException($"Timed symbol emblem ticket {item.Item} lacks an instance deadline");
			}
		}

		SymbolEmblemResonanceRecord? row = resonance.Read(character.AccountId, character.Id);
		byte[] symbols = (row != null && row.Symbols.Length == SymbolEmblemResonanceCn115.SymbolsSize)
			? row.Symbols.ToArray()
			: catalog.DefaultSymbols();
		for (byte type = 0; type < SymbolEmblemResonanceCn115.SymbolCount; type++)
		{
			catalog.ResolveSlot(symbols, type);
		}
		catalog.SyncMultiColor(symbols);

		byte color = ticket.SymbolType;
		PvfSymbolEmblemResonanceCatalog.SymbolStep current = catalog.ResolveSlot(symbols, color);
		if (!catalog.StepsByType.TryGetValue(color, out PvfSymbolEmblemResonanceCatalog.SymbolStep[]? steps) || steps.Length == 0)
		{
			throw new InvalidDataException($"Missing symbol emblem progression ladder for color {color}");
		}

		if (ticket.Kind == PvfSymbolEmblemTicket.TicketKind.Grade)
		{
			PvfSymbolEmblemResonanceCatalog.SymbolStep? targetStep = steps
				.FirstOrDefault(s => s.Grade == ticket.TargetGrade && s.Level == 1);
			if (targetStep == null)
			{
				throw new InvalidDataException($"Symbol emblem grade ticket target (type={color}, grade={ticket.TargetGrade}, level=1) is outside catalog");
			}
			if (current.Grade >= ticket.TargetGrade)
			{
				throw new InvalidDataException($"Symbol emblem type={color} is already grade={current.Grade} (>= target grade={ticket.TargetGrade})");
			}
			symbols[color * 3 + 1] = targetStep.Grade;
			symbols[color * 3 + 2] = targetStep.Level;
		}
		else
		{
			byte maxGrade = steps[^1].Grade;
			if (ticket.TargetGrade > maxGrade)
			{
				throw new InvalidDataException($"Symbol emblem level ticket grade cap {ticket.TargetGrade} exceeds catalog max grade {maxGrade}");
			}
			if (current.Grade >= ticket.TargetGrade || catalog.IsMax(symbols, color))
			{
				throw new InvalidDataException($"Symbol emblem type={color} at ({current.Grade},{current.Level}) is ineligible for level ticket cap grade={ticket.TargetGrade}");
			}
			catalog.AdvanceBaseOneStep(symbols, color);
		}

		catalog.ResolveSlot(symbols, color);
		catalog.SyncMultiColor(symbols);

		long nextRevision = checked((row?.Revision ?? 0L) + 1L);
		byte[] persistedBoard = SymbolEmblemResonanceCn115.IdleBoardBytes();
		SymbolEmblemResonanceRecord next = new SymbolEmblemResonanceRecord(nextRevision, catalog.RulesHash, symbols, persistedBoard);
		byte[] reply = EtcItemCn115.Result(request, 0, 1u);
		EquipmentMaterialConsumption[] consumption = [new EquipmentMaterialConsumption(item, 1u)];

		return resonance.Commit(
			character.AccountId,
			character.Id,
			key,
			identity,
			row,
			next,
			consumption,
			reply,
			mail: null)
			?? throw new InvalidDataException("Symbol emblem resonance state or ticket changed before commit");
	}

	public async Task UseTicketAsync(
		GameConnectionState connection,
		CharacterRecord character,
		EtcItemCn115.Request request,
		byte[] identity,
		ushort seq,
		Cn115Inventory inventory,
		IProtocolLog log,
		CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
		if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
		{
			return;
		}
		byte[]? keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}

		InventoryUseResult result;
		try
		{
			if (connection.QuestAdventure != null
				|| connection.QuestDungeonMenu
				|| (connection.SceneEntrySent && !connection.TutorialReturnSent))
			{
				throw new InvalidDataException("Symbol emblem ticket requires town or Seria's room");
			}
			if (!connection.Session.Owns(stamp))
			{
				return;
			}
			string operationKey = ResolveTicketOperationKey(character.AccountId, character.Id, connection.ConnectionId, seq, identity);
			result = UseTicket(character, operationKey, identity, inventory);
			log.Write(
				ProtocolLogLevel.Info,
				"SYMBOL-RESONANCE",
				$"Ticket applied action={request.Action} slot={request.SourceSlot} replay={result.Replayed}",
				connection.ConnectionId);
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
		{
			log.Write(
				ProtocolLogLevel.Warn,
				"SYMBOL-RESONANCE",
				$"Symbol emblem ticket retained (action={request.Action}, slot={request.SourceSlot}): {ex.Message}",
				connection.ConnectionId);
			if (connection.Session.Owns(stamp))
			{
				byte[] failure = EtcItemCn115.Result(request, options.AvatarChangeFailureCode);
				await connection.Sink.SendAsync(
					GamePacketCn115.Seal(1, 507, Cn115PacketCipher.Transform(keys, 507, failure, encrypt: true)),
					"CN115 symbol emblem ticket rejected",
					ct).ConfigureAwait(false);
			}
			return;
		}

		if (!connection.Session.Owns(stamp))
		{
			return;
		}
		await connection.Sink.SendAsync(
			GamePacketCn115.Seal(1, 507, Cn115PacketCipher.Transform(keys, 507, result.Response, encrypt: true)),
			"CN115 symbol emblem ticket committed",
			ct).ConfigureAwait(false);
		if (!connection.Session.Owns(stamp))
		{
			return;
		}
		await inventory.SendBagsAsync(connection, character, ct, includeSymbolResonance: false).ConfigureAwait(false);
		if (!connection.Session.Owns(stamp))
		{
			return;
		}
		await inventory.RefreshAsync(connection, character, ct, includeBuffSwap: false, includeOath: false).ConfigureAwait(false);
		if (!connection.Session.Owns(stamp))
		{
			return;
		}
		await SendAsync(connection, character, ct).ConfigureAwait(false);
	}

	private string ResolveTicketOperationKey(long accountId, long characterId, long connectionId, ushort sequence, byte[] identity)
	{
		try
		{
			return Cn110ConsumableWireReplayR134.Key(accountId, characterId, "symbol-emblem-ticket", sequence, identity);
		}
		catch (InvalidOperationException)
		{
			return $"symbol-emblem-ticket:{_instance}:{connectionId}:{sequence}";
		}
	}

	public Task SendAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		if (connection.Session.AccountId != character.AccountId || connection.Session.SelectedCharacterId != character.Id)
		{
			return Task.CompletedTask;
		}
		byte[]? keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return Task.CompletedTask;
		}
		return SendBoardAsync(connection, ReadBoard(character), ct);
	}

	public Task SendBoardAsync(GameConnectionState connection, ReadOnlySpan<byte> board136, CancellationToken ct)
	{
		byte[]? keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return Task.CompletedTask;
		}
		byte[] wire144 = SymbolEmblemResonanceCn115.Snapshot(board136);
		return connection.Sink.SendAsync(
			GamePacketCn115.Seal(
				0,
				SymbolEmblemResonanceCn115.SnapshotNotification,
				Cn115PacketCipher.Transform(keys, SymbolEmblemResonanceCn115.SnapshotNotification, wire144, encrypt: true)),
			"CN115 symbol emblem resonance snapshot",
			ct);
	}
}
