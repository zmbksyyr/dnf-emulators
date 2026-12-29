using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;


























public sealed record AvatarPresetEntry(int PresetIndex, int Part, long Instance);

public enum AvatarPresetStatus
{
	Saved = 1,
	Loaded = 2,
	NotOwned = 3,
	NotAvatar = 4,
	DuplicatePart = 5,
	PresetOutOfRange = 6,
	PartOutOfRange = 7,
	UnknownPreset = 8,

	/// <summary>条目清单为空 ⇒ 拒绝。见 Save 的「清槽」说明：空清单**不得**走到 Replace（那会先 DELETE）。</summary>
	EmptySnapshot = 9,

	/// <summary>预设已验证但某一部位的原子换装失败。</summary>
	ApplyFailed = 10
}

public sealed record AvatarPresetSaveOutcome(AvatarPresetStatus Status, int Saved = 0);

public sealed record AvatarPresetApplyOutcome(AvatarPresetStatus Status, int Applied = 0)
{
	public bool Ok => Status == AvatarPresetStatus.Saved;
}

public sealed class Cn115AvatarPresetStore(SqliteConnectionFactory factory)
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
			command.CommandText = "CREATE TABLE IF NOT EXISTS character_avatar_preset(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    preset_index INTEGER NOT NULL CHECK(preset_index BETWEEN 0 AND 63),\r\n    part INTEGER NOT NULL CHECK(part BETWEEN 0 AND 63),\r\n    instance_id INTEGER NOT NULL,\r\n    PRIMARY KEY(character_id,preset_index,part))";
			command.ExecuteNonQuery();
			migrated = true;
		}
	}

	public IReadOnlyList<AvatarPresetEntry> List(long characterId, int presetIndex)
	{
		EnsureSchema();
		List<AvatarPresetEntry> entries = new List<AvatarPresetEntry>();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT preset_index, part, instance_id FROM character_avatar_preset WHERE character_id=$character AND preset_index=$preset ORDER BY part";
		command.Parameters.AddWithValue("$character", characterId);
		command.Parameters.AddWithValue("$preset", presetIndex);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			entries.Add(new AvatarPresetEntry(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt64(2)));
		}
		return entries;
	}

	/// <summary>
	/// 整槽替换（客户端「保存到此预设」语义）：先删后写，一条事务。
	/// <para>⚠ 空清单**禁止**进这里：DELETE + 插 0 条 = 把该预设槽清空（2026-10-27 的既有 bug 就是这样
	/// 被 3 字节请求触发的）。空清单现在是硬异常，调用方必须先在 Save 里被拦下。</para>
	/// </summary>
	public void Replace(long characterId, int presetIndex, IReadOnlyList<(int Part, long Instance)> parts)
	{
		ArgumentNullException.ThrowIfNull(parts);
		if (parts.Count == 0)
		{
			throw new InvalidDataException("Refusing to replace an avatar preset with zero entries (would clear the slot)");
		}
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction();
		using (SqliteCommand delete = connection.CreateCommand())
		{
			delete.Transaction = transaction;
			delete.CommandText = "DELETE FROM character_avatar_preset WHERE character_id=$character AND preset_index=$preset";
			delete.Parameters.AddWithValue("$character", characterId);
			delete.Parameters.AddWithValue("$preset", presetIndex);
			delete.ExecuteNonQuery();
		}
		foreach ((int Part, long Instance) part in parts)
		{
			using SqliteCommand insert = connection.CreateCommand();
			insert.Transaction = transaction;
			insert.CommandText = "INSERT INTO character_avatar_preset(character_id,preset_index,part,instance_id) VALUES($character,$preset,$part,$instance)";
			insert.Parameters.AddWithValue("$character", characterId);
			insert.Parameters.AddWithValue("$preset", presetIndex);
			insert.Parameters.AddWithValue("$part", part.Part);
			insert.Parameters.AddWithValue("$instance", part.Instance);
			insert.ExecuteNonQuery();
		}
		transaction.Commit();
	}

	public bool Delete(long characterId, int presetIndex)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "DELETE FROM character_avatar_preset WHERE character_id=$character AND preset_index=$preset";
		command.Parameters.AddWithValue("$character", characterId);
		command.Parameters.AddWithValue("$preset", presetIndex);
		return command.ExecuteNonQuery() > 0;
	}
}

public sealed class Cn115AvatarPresets(Cn115AvatarPresetStore store, Cn115Inventory inventory, PvfContentStore equipment, IProtocolLog log)
{
	/// <summary>[SERVER_POLICY] 本地最多保存 10 组预设。</summary>
	public int MaxPresets { get; init; } = 10;

	/// <summary>[SERVER_POLICY] 本地预设部位范围为 0 至 11，实际装备仍通过原有移动校验。</summary>
	public int MaxParts { get; init; } = 12;

	public IReadOnlyList<AvatarPresetEntry> Load(CharacterRecord character, int presetIndex)
	{
		if (presetIndex < 0 || presetIndex >= MaxPresets)
		{
			throw new ArgumentOutOfRangeException(nameof(presetIndex));
		}
		return store.List(character.Id, presetIndex);
	}

	/// <summary>
	/// 保存预设：逐条查归属与类型，部位不得重复。
	/// <para>空清单一律拒绝（<see cref="AvatarPresetStatus.EmptySnapshot"/>）：Save 的下游 Replace 是
	/// 「先 DELETE 整槽再插」，空清单会把槽写空。这是 1586「预设被清空」bug 的第二道闸
	/// （第一道在解析：3 字节请求里根本没有部位表，见 Cn115AvatarReplyShapes.TryReadPresetParts）。</para>
	/// </summary>
	public AvatarPresetSaveOutcome Save(CharacterRecord character, int presetIndex, IReadOnlyList<(int Part, long Instance)> parts)
	{
		ArgumentNullException.ThrowIfNull(parts);
		if (presetIndex < 0 || presetIndex >= MaxPresets)
		{
			return new AvatarPresetSaveOutcome(AvatarPresetStatus.PresetOutOfRange);
		}
		if (parts.Count == 0)
		{
			log.Write(ProtocolLogLevel.Warn, "AVATAR-PRESET", $"save preset={presetIndex} refused: empty entry list (would clear the slot)", 0L);
			return new AvatarPresetSaveOutcome(AvatarPresetStatus.EmptySnapshot);
		}
		IReadOnlyList<InventoryItemRecord> items = inventory.Items(character);
		HashSet<int> seen = new HashSet<int>();
		foreach ((int Part, long Instance) part in parts)
		{
			if (part.Part < 0 || part.Part >= MaxParts)
			{
				return new AvatarPresetSaveOutcome(AvatarPresetStatus.PartOutOfRange);
			}
			if (!seen.Add(part.Part))
			{
				return new AvatarPresetSaveOutcome(AvatarPresetStatus.DuplicatePart);
			}
			InventoryItemRecord? owned = items.FirstOrDefault((InventoryItemRecord i) =>
				i.Instance == part.Instance
				&& (i.Address.Space == 1 || (i.Address.Space == Cn115EquipmentSlots.EquippedSpace && i.Address.Slot == part.Part)));
			if (owned is null)
			{
				return new AvatarPresetSaveOutcome(AvatarPresetStatus.NotOwned);
			}
			if (inventory.Shape(owned.Item) != TownEquipmentCn115.Shape.Avatar)
			{
				return new AvatarPresetSaveOutcome(AvatarPresetStatus.NotAvatar);
			}
			var equipmentRecord = equipment.FindEquipment(owned.Item) ?? throw new InvalidDataException("Avatar instance has no PVF record");
            var type = PvfEquipmentRules.Read(equipmentRecord)?.Type;
            if (type == null || Cn115EquipmentSlots.Type(character,checked((short)part.Part),type) != type)
                return new AvatarPresetSaveOutcome(AvatarPresetStatus.PartOutOfRange);
		}
		store.Replace(character.Id, presetIndex, parts);
		log.Write(ProtocolLogLevel.Info, "AVATAR-PRESET", $"saved preset={presetIndex} parts={parts.Count}", 0L);
		return new AvatarPresetSaveOutcome(AvatarPresetStatus.Saved, parts.Count);
	}

	/// <summary>
	/// [SERVER_POLICY] C2S 1586 carries only action/slot/flag; it has no item table.
	/// For action=0, snapshot the current effective avatar appearance into the selected slot.
	/// The current look link wins over the base worn avatar, matching the projection sent to clients.
	/// </summary>
	public AvatarPresetSaveOutcome SaveCurrent(CharacterRecord character, int presetIndex)
	{
		IReadOnlyList<InventoryItemRecord> items = inventory.Items(character);
		IReadOnlyDictionary<long, long> links = inventory.PersistenceStore.AppearanceLinks(character.AccountId, character.Id);
		List<(int Part, long Instance)> parts = new List<(int, long)>();
		foreach (InventoryItemRecord worn in items.Where((InventoryItemRecord i) =>
			i.Address.Space == Cn115EquipmentSlots.EquippedSpace
			&& i.Address.Slot >= 0
			&& i.Address.Slot < MaxParts
			&& inventory.Shape(i.Item) == TownEquipmentCn115.Shape.Avatar))
		{
			long instance = links.TryGetValue(worn.Instance, out long lookInstance) ? lookInstance : worn.Instance;
			InventoryItemRecord? selected = items.FirstOrDefault((InventoryItemRecord i) => i.Instance == instance);
			if (selected is null || inventory.Shape(selected.Item) != TownEquipmentCn115.Shape.Avatar)
			{
				return new AvatarPresetSaveOutcome(AvatarPresetStatus.NotAvatar);
			}
			parts.Add((worn.Address.Slot, instance));
		}
		return Save(character, presetIndex, parts);
	}

	/// <summary>
	/// 应用预设：先验证计划，再沿既有 Cn115Inventory.Move → SqliteInventoryStore.Swap
	/// 路径逐部位原子换装。每个部位使用独立幂等 operationKey，部分重试不会重复移动。
	/// </summary>
	public (AvatarPresetStatus Status, IReadOnlyList<AvatarPresetEntry> Plan) Plan(CharacterRecord character, int presetIndex)
	{
		IReadOnlyList<AvatarPresetEntry> entries = Load(character, presetIndex);
		if (entries.Count == 0)
		{
			return (AvatarPresetStatus.UnknownPreset, Array.Empty<AvatarPresetEntry>());
		}
		IReadOnlyList<InventoryItemRecord> items = inventory.Items(character);
		foreach (AvatarPresetEntry entry in entries)
		{
			InventoryItemRecord? owned = items.FirstOrDefault((InventoryItemRecord i) =>
				i.Instance == entry.Instance
				&& (i.Address.Space == 1 || (i.Address.Space == Cn115EquipmentSlots.EquippedSpace && i.Address.Slot == entry.Part)));
			if (owned is null)
			{
				return (AvatarPresetStatus.NotOwned, Array.Empty<AvatarPresetEntry>());
			}
			if (inventory.Shape(owned.Item) != TownEquipmentCn115.Shape.Avatar)
			{
				return (AvatarPresetStatus.NotAvatar, Array.Empty<AvatarPresetEntry>());
			}
		}
		return (AvatarPresetStatus.Loaded, entries);
	}

	public AvatarPresetApplyOutcome Apply(CharacterRecord character, int presetIndex, string operationKey, Action? ensureSelected = null)
	{
		if (string.IsNullOrWhiteSpace(operationKey) || operationKey.Length > 96)
		{
			throw new ArgumentException("Invalid avatar preset operation key", nameof(operationKey));
		}
		(AvatarPresetStatus Status, IReadOnlyList<AvatarPresetEntry> Plan) plan = Plan(character, presetIndex);
		if (plan.Status != AvatarPresetStatus.Loaded)
		{
			return new AvatarPresetApplyOutcome(plan.Status);
		}
        int applied;
        try
        {
            applied = inventory.ApplyAvatarPreset(character, presetIndex, plan.Plan, operationKey, ensureSelected);
        }
        catch (SqliteException ex)
        {
            log.Write(ProtocolLogLevel.Warn, "AVATAR-PRESET", $"apply rolled back slot={presetIndex} sqlite={ex.SqliteErrorCode}", 0L);
            return new AvatarPresetApplyOutcome(AvatarPresetStatus.ApplyFailed);
        }
        if (applied < 0) return new AvatarPresetApplyOutcome(AvatarPresetStatus.ApplyFailed);
		log.Write(ProtocolLogLevel.Info, "AVATAR-PRESET", $"applied preset={presetIndex} parts={plan.Plan.Count} moved={applied}", 0L);
		return new AvatarPresetApplyOutcome(AvatarPresetStatus.Saved, applied);
	}

	public Task SendBagsAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
		=> inventory.SendBagsAsync(connection, character, ct);

	public Task RefreshAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
		=> inventory.RefreshAsync(connection, character, ct);
}

public sealed class Cn115AvatarPresetsHandler(Cn115AvatarPresets service, ICharacterStore characters, IProtocolLog log)
{
	
	// 取证 2026-10-27（rebuild\guild\evidence\opcode_attribution.json，置信度 A）：
	//   0x089C68E/0x089C886/0x08B5642 预设应用/重置/预览 body buf[3]
	public const ushort RequestOpCode = 1586;

	/// <summary>
	/// C2S 1586 的**真实**形状：3 B = <c>[action][slot][flag]</c>（0x089C68E / 0x089C886 / 0x08B5642
	/// 三个发送点都 `mov r8d,3; call 0x1dab70(stream,buf,3)`），以及 VA 0x140CBCA40 第 4 个发送点的
	/// 6 B = <c>00 00 00 00 [slot] [skipApply]</c>（`sub_1401DAB70(builder,&amp;v26,6)`）。
	/// 字段证据见 <see cref="Cn115PresetRequest"/> 与 evidence/ida1586.json。
	/// <para>旧实现按「[op][slot][count] + count×(1+4)」读：真实请求 {action,slot,0} 被读成
	/// count=0 ⇒ Save(index, 空) ⇒ Replace 先 DELETE 该槽再插 0 条 = **把预设槽清空**。
	/// 本方法不再尝试从请求里恢复部位表（3 B / 6 B / 16 B 里都没有这张表），只做形状解析；
	/// 16 B 是 AES 块对 3/6 B 的零填充，必须一并接受。</para>
	/// </summary>
	public static bool TryParseRequest(ReadOnlySpan<byte> body, out Cn115PresetRequest request, out string? error)
	{
		return Cn115AvatarReplyShapes.TryReadPresetRequest(body, out request, out error);
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (Cn115AvatarFamilyWire.IsPending(RequestOpCode))
		{
			throw new InvalidOperationException("Avatar preset C2S opcode is not established yet; do not register this handler");
		}
		if (connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		if (connection.Session.AccountId is not long accountId || connection.Session.SelectedCharacterId is not long characterId)
		{
			return;
		}
		CharacterRecord? character = characters.Find(accountId, characterId);
		if (character is null)
		{
			return;
		}
		byte[] body = Cn115AvatarFamilyWire.OpenBody(connection, RequestOpCode, frame.Span);
		if (!TryParseRequest(body, out Cn115PresetRequest request, out string? shapeError))
		{
			// 解析失败 = 拒绝：既不写库（尤其不能写 0 条），也不回包。DFO_REPLY_PRESET=2 也不越过这条，
			// 因为连槽号都不可信时回包只会让客户端去「应用」一个随机槽。
			log.Write(
				ProtocolLogLevel.Warn,
				"AVATAR-PRESET",
				$"REQUEST-SHAPE-REJECT write=0 reply=0 len={body.Length} hex={Convert.ToHexString(body.AsSpan(0, Math.Min(body.Length, 32)))} detail={shapeError}",
				connection.ConnectionId);
			return;
		}
		// 请求不含部位/实例表。当前策略把 action=0/flag=0 定义为保存当前有效外观，
		// action=1/flag=1 定义为应用已保存槽；这两个语义明确标记为 SERVER_POLICY，不能冒充原生字段结论。
		bool hasPartTable = Cn115AvatarReplyShapes.TryReadPresetParts(body, out (int Part, long Instance)[] parts);
		if (hasPartTable && parts.Length > 0)
		{
			// 结构上不可达（TryReadPresetParts 恒 false）。留着是为了「形状结论若被推翻」时立刻在这里炸，
			// 而不是悄悄回到「按请求写 0 条」的老路。
			throw new InvalidDataException("1586 grew a part table; revisit the no-write ruling before saving");
		}
		bool savePolicy = request.Action == 0 && !request.WantsApply;
		bool applyPolicy = request.Action == 1 && request.WantsApply;
		bool savedOnServer = false;
		bool appliedOnServer = false;
		if (savePolicy && !Cn115AvatarReplySender.Probe(Cn115AvatarReplyKind.Preset))
		{
			AvatarPresetSaveOutcome saved = service.SaveCurrent(character, request.PresetIndex);
			if (saved.Status != AvatarPresetStatus.Saved)
			{
				log.Write(ProtocolLogLevel.Warn, "AVATAR-PRESET", $"save refused status={saved.Status} slot={request.PresetIndex} parts={saved.Saved}", connection.ConnectionId);
				return;
			}
			savedOnServer = true;
			log.Write(ProtocolLogLevel.Info, "AVATAR-PRESET", $"save committed slot={request.PresetIndex} parts={saved.Saved} policy=current-effective-appearance", connection.ConnectionId);
		}
		else if (applyPolicy && !Cn115AvatarReplySender.Probe(Cn115AvatarReplyKind.Preset))
		{
			string operationKey = $"preset:{character.Id}:{request.PresetIndex}:{Guid.NewGuid():N}";
			var selection = Cn115TitleSync.CaptureSelection(connection);
            void CheckSelection()
            {
                ct.ThrowIfCancellationRequested();
                if (!Cn115TitleSync.IsCurrentSelection(connection, accountId, characterId, selection))
                    throw new OperationCanceledException("Selection changed during avatar switch");
            }
            AvatarPresetApplyOutcome applied;
            try { applied = service.Apply(character, request.PresetIndex, operationKey, CheckSelection); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return; }
			if (!applied.Ok)
			{
				log.Write(ProtocolLogLevel.Warn, "AVATAR-PRESET", $"apply refused status={applied.Status} slot={request.PresetIndex} moved={applied.Applied}", connection.ConnectionId);
				return;
			}
			appliedOnServer = true;
			log.Write(ProtocolLogLevel.Info, "AVATAR-PRESET", $"apply committed slot={request.PresetIndex} moved={applied.Applied}", connection.ConnectionId);
		}
		else if (!Cn115AvatarReplySender.Probe(Cn115AvatarReplyKind.Preset))
		{
			log.Write(ProtocolLogLevel.Warn, "AVATAR-PRESET", $"request refused policy=action-0-save/action-1-apply {request.Describe()}", connection.ConnectionId);
			return;
		}
		string bodyForm = body.Length switch
		{
			Cn115AvatarReplyShapes.PresetRequestCipherBodyLength => "16B-padded",
			Cn115AvatarReplyShapes.PresetRequestBodyLengthLong => "6B",
			_ => "3B"
		};
		log.Write(
			ProtocolLogLevel.Info,
			"AVATAR-PRESET",
			$"server-policy form={bodyForm} {request.Describe()} inRange={(request.PresetIndex < service.MaxPresets ? 1 : 0)} write={((savedOnServer || appliedOnServer) ? 1 : 0)} reason={(savedOnServer ? "current-effective-appearance" : appliedOnServer ? "validated-plan" : "shape-probe")} char={character.Id}",
			connection.ConnectionId);
		await ReplyAsync(connection, request, ct).ConfigureAwait(continueOnCapturedContext: false);
		if (appliedOnServer)
		{
			await service.SendBagsAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
			await service.RefreshAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	/// <summary>
	/// 1586 回包（cat1，固定 6 字节）。DFO_REPLY_PRESET=0 默认不发；=1 在保存/应用成功后发；=2 形状探针：任何合法请求都发。
	/// 第 6 字节由 DFO_REPLY_PRESET_APPLY 决定：默认启用应用（第 6 字节为 0）；
	/// 显式设置 0/false 才让客户端跳过「应用」、只把窗口重画（0x8b1f5a 的 jne 跳过支）。
	/// </summary>
	private async Task ReplyAsync(GameConnectionState connection, Cn115PresetRequest request, CancellationToken ct)
	{
		Cn115AvatarReplyKind kind = Cn115AvatarReplyKind.Preset;
		int mode = Cn115AvatarReplySender.Mode(kind);
		if (mode == 0)
		{
			return;
		}
		if (mode == 1 && !(request.WantsApply || request.Action == 0))
		{
			log.Write(ProtocolLogLevel.Debug, "AVATAR-REPLY", $"preset sent=0 reason=mode1-nonbusiness-action {request.Describe()}", connection.ConnectionId);
			return;
		}
		// Server-side save/apply owns the state change; the reply must not trigger a second local apply.
		bool apply = false;
		byte[] payload = Cn115AvatarReplyShapes.PresetResult(request.PresetIndex, apply);
		await Cn115AvatarReplySender.SendAsync(connection, kind, payload, $"{request.Describe()} apply={apply}", log, ct).ConfigureAwait(continueOnCapturedContext: false);
	}
}
