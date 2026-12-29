using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// CN115 1.1.0 迷雾誓约 / 赛季等级服务。
/// S2C 2798 = 每周经验来源快照, S2C 2852 = 太初誓约获取历史;
/// C2S 2405 = 获取太初誓约(第 4 字节为誓约列表索引), C2S 2416 = 领取阶段奖励(第 1 字节起 uint32 为阶段值 40/60/80)。
/// </summary>
public sealed class Cn115Season
{
    public const ushort WeeklySnapshotOpCode = 2798;
    public const ushort OathHistoryOpCode = 2852;
    public const ushort StageRewardOpCode = 2416;
    public const ushort AcquireOathOpCode = 2405;
    public const uint ExpItemAction = 394;

    private readonly SqliteSeasonStore _store;
    private readonly Cn115Inventory _inventory;
    private readonly Cn115ShopInventory _planning;
    private readonly PvfSeasonLevelCatalog _catalog;
    private readonly IProtocolLog _log;
    private static readonly ConditionalWeakTable<GameConnectionState, byte[]> LastWeekly = new();
    private static readonly ConditionalWeakTable<GameConnectionState, byte[]> LastHistory = new();
    private readonly Func<CharacterRecord, uint>? _fame;

    public PvfSeasonLevelCatalog Catalog => _catalog;

    public SqliteSeasonStore Store => _store;

    /// <summary>
    /// 1.1.0 0x1093580：返回写入 mode0 EntityTail 的当前迷雾誓约/赛季等级（未满最小等级返回 0）。
    /// </summary>
    public uint CurrentLevel(CharacterRecord character)
    {
        if (character.Level < _catalog.MinimumCharacterLevel)
        {
            return 0u;
        }
        SeasonLevelState? state = _store.Read(character.AccountId, _catalog.SeasonId);
        return _catalog.Level(state?.Experience ?? 0u);
    }

    public Cn115Season(
        SqliteSeasonStore store,
        Cn115Inventory inventory,
        Cn115ShopInventory planning,
        PvfSeasonLevelCatalog catalog,
        IProtocolLog log,
        Func<CharacterRecord, uint>? fame = null)
    {
        _store = store;
        _inventory = inventory;
        _planning = planning;
        _catalog = catalog;
        _log = log;
        _fame = fame;
    }

    public static string WeekKey(DateTimeOffset now)
    {
        // DNF 周重置为周四 06:00（本地 UTC+8）。
        DateTimeOffset local = now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        int sinceThursday = ((int)local.DayOfWeek - (int)DayOfWeek.Thursday + 7) % 7;
        return local.Date.AddDays(-sinceThursday).ToString("yyyy-MM-dd");
    }

    public async Task SendAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, bool force = false)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
            return;
        byte[]? keys = connection.Cn115KeyMaterial;
        if (keys == null || keys.Length != 334)
            return;
        SeasonLevelState state = _store.ReadOrCreate(character.AccountId, _catalog.SeasonId);
        string week = WeekKey(DateTimeOffset.UtcNow);
        IReadOnlyList<SeasonWeekRow> rows = _store.ReadWeek(character.AccountId, _catalog.SeasonId, week);
        byte[] weekly = BuildWeeklyPayload(rows, state);
        // 1.1.0 抓包顺序：C0 2852（8字节，先）→ C0 2798（后）。
        IReadOnlyList<SeasonOathHistoryRow> history = _store.ReadOathHistory(character.AccountId, _catalog.SeasonId);
        byte[] oathHistory = BuildOathHistoryPayload(history);
        bool sameHistory = LastHistory.TryGetValue(connection, out byte[]? previousHistory) && previousHistory.AsSpan().SequenceEqual(oathHistory);
        if (force || !sameHistory)
        {
            if (!connection.Session.Owns(stamp)) return;
            LastHistory.AddOrUpdate(connection, oathHistory);
            await connection.Sink.SendAsync(
                GamePacketCn115.Seal(0, OathHistoryOpCode, Cn115PacketCipher.Transform(keys, OathHistoryOpCode, oathHistory, encrypt: true)),
                "CN115 season primeval oath history", ct).ConfigureAwait(false);
        }
        bool sameWeekly = LastWeekly.TryGetValue(connection, out byte[]? previousWeekly) && previousWeekly.AsSpan().SequenceEqual(weekly);
        if (force || !sameWeekly)
        {
            if (!connection.Session.Owns(stamp)) return;
            LastWeekly.AddOrUpdate(connection, weekly);
            await connection.Sink.SendAsync(
                GamePacketCn115.Seal(0, WeeklySnapshotOpCode, Cn115PacketCipher.Transform(keys, WeeklySnapshotOpCode, weekly, encrypt: true)),
                "CN115 season weekly experience snapshot", ct).ConfigureAwait(false);
            _log.Write(ProtocolLogLevel.Info, "CN115-SEASON",
                $"Pushed 2798 weekly rows={rows.Count} exp={state.Experience} claimed={state.ClaimedRewards}", connection.ConnectionId);
        }
    }

    public uint WeeklyDungeonCount(CharacterRecord character, uint dungeonId)
    {
        string week = WeekKey(DateTimeOffset.UtcNow);
        uint count = 0;
        foreach (SeasonWeekRow row in _store.ReadWeek(character.AccountId, _catalog.SeasonId, week))
        {
            if (row.SourceId == dungeonId)
            {
                count = checked(count + row.Count);
            }
        }
        return count;
    }

    public async Task<bool> HandleStageRewardAsync(GameConnectionState connection, CharacterRecord character, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
            return false;
        byte[] keys = RequireKeys(connection);
        byte[] plain = Decrypt(keys, StageRewardOpCode, frame);
        if (plain.Length != 5 && plain.Length != 8)
        {
            _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "Invalid 2416 request length", connection.ConnectionId);
            return false;
        }
        uint stage = BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(1));
        SeasonLevelReward? reward = _catalog.FindReward(stage);
        if (reward == null)
        {
            _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", $"Unknown Mist Oath stage reward {stage}", connection.ConnectionId);
            return false;
        }
        if (character.Level < _catalog.MinimumCharacterLevel)
        {
            _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "Mist Oath requires the current PVF minimum character level", connection.ConnectionId);
            return false;
        }
        try
        {
            SeasonLevelState state = _store.ReadOrCreate(character.AccountId, _catalog.SeasonId);
            if ((state.ClaimedRewards & reward.BitMask) != 0 || _catalog.Level(state.Experience) < reward.Level)
            {
                _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "Mist Oath stage has not been earned or was already claimed", connection.ConnectionId);
                return false;
            }
            IReadOnlyList<InventoryItemRecord> stored = _inventory.Store.List(character.AccountId, character.Id);
            Cn115StackGrantPlanner.Plan? plan = _planning.Plan(stored, new[] { (reward.Item, reward.Count) });
            if (plan == null)
            {
                _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "Mist Oath reward does not fit the owned inventory", connection.ConnectionId);
                return false;
            }
            if (!connection.Session.Owns(stamp))
            {
                return false;
            }
            SeasonLevelState? updated = _store.ClaimStage(character.AccountId, _catalog.SeasonId, reward.BitMask, reward.Level, _catalog.Level);
            if (updated == null)
            {
                _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "Mist Oath state or inventory changed concurrently", connection.ConnectionId);
                return false;
            }
            int index = 0;
            foreach (CashShopDelivery delivery in plan.NewItems)
            {
                string grantKey = $"season-stage:{character.AccountId}:{_catalog.SeasonId}:{reward.Level}:{index++}";
                if (!_inventory.Store.Grant(character.AccountId, character.Id, grantKey, delivery.Item, delivery.Address,
                        delivery.State, delivery.Sockets, delivery.Auxiliary, delivery.AvatarSuffix))
                {
                    _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "Mist Oath stage reward grant skipped " + grantKey, connection.ConnectionId);
                }
            }
            _log.Write(ProtocolLogLevel.Info, "CN115-SEASON", $"CN115 saved Mist Oath stage reward={stage} bit={reward.BitMask}", connection.ConnectionId);
            if (!connection.Session.Owns(stamp)) return true;
            await _inventory.SendBagsAsync(connection, character, ct).ConfigureAwait(false);
            if (!connection.Session.Owns(stamp)) return true;
            await SendAsync(connection, character, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "2416 not applied: " + ex.Message, connection.ConnectionId);
            return false;
        }
    }

    public async Task<bool> HandleAcquireOathAsync(GameConnectionState connection, CharacterRecord character, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
            return false;
        byte[] keys = RequireKeys(connection);
        byte[] plain = Decrypt(keys, AcquireOathOpCode, frame);
        if (plain.Length != 5 && plain.Length != 8)
        {
            _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "Invalid 2405 request length", connection.ConnectionId);
            return false;
        }
        uint index = plain[4];
        if (character.Level < _catalog.MinimumCharacterLevel)
        {
            _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "Mist Oath requires the current PVF minimum character level", connection.ConnectionId);
            return false;
        }
        if (index >= _catalog.OathEquipment.Length)
        {
            _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", $"Unknown Mist Oath oath index {index}", connection.ConnectionId);
            return false;
        }
        uint item = _catalog.OathEquipment[index];
        try
        {
            SeasonLevelState state = _store.ReadOrCreate(character.AccountId, _catalog.SeasonId);
            if (state.Acquisitions >= _catalog.MaximumOathAcquisitions || _catalog.AcquisitionCount(state.Experience) <= state.Acquisitions)
            {
                _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "No earned Mist Oath acquisition is available", connection.ConnectionId);
                return false;
            }
            IReadOnlyList<InventoryItemRecord> stored = _inventory.Store.List(character.AccountId, character.Id);
            if (stored.Any(i => i.Item == item))
            {
                _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "The character already owns the selected primeval oath", connection.ConnectionId);
                return false;
            }
            Cn115StackGrantPlanner.Plan? plan = _planning.Plan(stored, new[] { (item, 1u) });
            if (plan == null)
            {
                _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "Mist Oath reward does not fit the owned inventory", connection.ConnectionId);
                return false;
            }
            if (!connection.Session.Owns(stamp))
            {
                return false;
            }
            byte[] name = Encoding.UTF8.GetBytes(character.Name ?? string.Empty);
            uint createdAt = checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            SeasonLevelState? updated = _store.AcquireOath(character.AccountId, _catalog.SeasonId,
                _catalog.MaximumOathAcquisitions, _catalog.AcquisitionCount, item, name, createdAt);
            if (updated == null)
            {
                _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "Mist Oath state or inventory changed concurrently", connection.ConnectionId);
                return false;
            }
            int deliveryIndex = 0;
            foreach (CashShopDelivery delivery in plan.NewItems)
            {
                string grantKey = $"season-oath:{character.AccountId}:{_catalog.SeasonId}:{updated.Acquisitions}:{deliveryIndex++}";
                if (!_inventory.Store.Grant(character.AccountId, character.Id, grantKey, delivery.Item, delivery.Address,
                        delivery.State, delivery.Sockets, delivery.Auxiliary, delivery.AvatarSuffix))
                {
                    _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "Mist Oath acquisition grant skipped " + grantKey, connection.ConnectionId);
                }
            }
            _log.Write(ProtocolLogLevel.Info, "CN115-SEASON", $"CN115 saved Mist Oath oath={index} item={item}", connection.ConnectionId);
            if (!connection.Session.Owns(stamp)) return true;
            await _inventory.SendBagsAsync(connection, character, ct).ConfigureAwait(false);
            if (!connection.Session.Owns(stamp)) return true;
            await SendAsync(connection, character, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "2405 not applied: " + ex.Message, connection.ConnectionId);
            return false;
        }
    }

    /// <summary>副本通关时按 PVF [dungeon categories] 与惩罚规则入账每周赛季经验。</summary>
    public SeasonLevelState? OnDungeonClear(CharacterRecord character, uint dungeonId, byte difficulty, string runId)
    {
        SeasonDungeonCategory? category = _catalog.FindDungeon(dungeonId);
        if (category == null || category.CsOnly) return null;
        uint sourceType = _catalog.CategorySourceType(category.Type);
        if (sourceType == 0) return null;
        uint baseExp = category.ExperienceFor(difficulty);
        if (baseExp == 0) return null;
        uint fame = _fame?.Invoke(character) ?? 0;
        uint ratio = _catalog.PenaltyRatio(character.Level, fame, category.PenaltyRule);
        uint gain = checked((uint)((ulong)baseExp * ratio / 100u));
        if (gain == 0) return null;
        string week = WeekKey(DateTimeOffset.UtcNow);
        string eventKey = $"dungeon:{character.AccountId}:{runId}";
        SeasonLevelState? updated = _store.AddWeekExperience(character.AccountId, _catalog.SeasonId, week,
            character.Id, dungeonId, sourceType, 0, 1, gain, 0, difficulty, ratio, eventKey);
        if (updated != null)
            _log.Write(ProtocolLogLevel.Info, "CN115-SEASON",
                $"Season weekly experience dungeon={dungeonId} difficulty={difficulty} type={sourceType} base={baseExp} ratio={ratio} gain={gain} total={updated.Experience}");
        return updated;
    }

    /// <summary>攻坚战通关时按 PVF [dungeon categories] 的 [raid area] 分类与惩罚规则入账每周赛季经验。</summary>
    public SeasonLevelState? OnRaidClear(CharacterRecord character, uint raidArea, byte difficulty, string runId)
    {
        SeasonDungeonCategory? category = _catalog.FindRaidArea(raidArea);
        if (category == null || category.CsOnly) return null;
        uint sourceType = _catalog.CategorySourceType(category.Type);
        if (sourceType == 0) return null;
        uint baseExp = category.ExperienceFor(difficulty);
        if (baseExp == 0) return null;
        uint fame = _fame?.Invoke(character) ?? 0;
        uint ratio = _catalog.PenaltyRatio(character.Level, fame, category.PenaltyRule);
        uint gain = checked((uint)((ulong)baseExp * ratio / 100u));
        if (gain == 0) return null;
        string week = WeekKey(DateTimeOffset.UtcNow);
        string eventKey = $"raid:{character.AccountId}:{runId}";
        SeasonLevelState? updated = _store.AddWeekExperience(character.AccountId, _catalog.SeasonId, week,
            character.Id, raidArea, sourceType, 0, 1, gain, 0, difficulty, ratio, eventKey);
        if (updated != null)
            _log.Write(ProtocolLogLevel.Info, "CN115-SEASON",
                $"Season weekly experience raid={raidArea} difficulty={difficulty} type={sourceType} base={baseExp} ratio={ratio} gain={gain} total={updated.Experience}");
        return updated;
    }

    /// <summary>
    /// 使用迷雾誓约/迷雾记忆/光辉记忆经验道具（etc action 394，PVF [season level system exp]）。
    /// 涵盖全部 64 个同类堆叠道具（其中未配置有效经验值的占位项会安全拒绝、不消耗道具）。
    /// </summary>
    public async Task UseExpItemAsync(
        GameConnectionState connection,
        CharacterRecord character,
        EtcItemCn115.Request request,
        byte[] identity,
        ushort sequence,
        Cn115BootstrapOptions options,
        CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
            return;
        byte[] keys = RequireKeys(connection);
        byte[] response;
        uint grantedExp = 0;
        uint grantedItemId = 0;
        string? creditEventKey = null;
        string? creditWeek = null;
        uint creditSourceId = 0;
        uint creditSourceType = 0;
        uint creditDifficulty = 0;
        uint creditRatio = 100;
        bool shouldRefresh = false;

        try
        {
            if (request.Action != ExpItemAction || request.SourceSpace != 0 || request.TargetSpace != 0 || request.TargetSlot != 0)
                throw new InvalidDataException("Invalid season experience item request");

            string operationKey = Cn110ConsumableWireReplayR134.Key(character.AccountId, character.Id, "season-exp", sequence, identity);
            InventoryUseResult? existing = _inventory.Store.FindUse(character.AccountId, character.Id, operationKey, identity);
            if (existing != null)
            {
                response = existing.Response;
                shouldRefresh = response.Length > 0 && response[0] == 1;
            }
            else
            {
                if (connection.QuestDungeonMenu || connection.QuestAdventure != null || (connection.SceneEntrySent && !connection.TutorialReturnSent))
                    throw new InvalidDataException("Season experience item requires town or Seria's room");

                InventoryItemRecord item = _inventory.Items(character)
                    .SingleOrDefault(i => i.Address == new ItemAddress(0, request.SourceSlot))
                    ?? throw new InvalidDataException("Missing season experience item");
                PvfContentRecord script = _planning.Stackable(item.Item)
                    ?? throw new InvalidDataException("Missing season experience item PVF definition");
                if (!Cn115StackableSlots.CanPlace(PvfStackableInventoryRules.Read(script), request.SourceSlot, options) ||
                    item.State.Length != 212 ||
                    BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item)
                    throw new InvalidDataException("Invalid season experience item slot or state");

                DateTimeOffset now = DateTimeOffset.UtcNow;
                if (Cn115ItemExpiration.IsExpired(item.State, ReadFixedExpiration(script), now, _inventory.ItemsNeverExpire))
                    throw new InvalidDataException("Season experience item is expired");

                int minLevel = Math.Max(checked((int)_catalog.MinimumCharacterLevel), Math.Max(0, ReadOptionalInt(script, "[minimum level]")));
                if (character.Level < minLevel)
                    throw new InvalidDataException($"Season experience item requires character level {minLevel}");

                string[] usableJobs = ReadStringTokens(script, "[usable job]");
                if (usableJobs.Length != 0 && !usableJobs.Contains("[all]"))
                {
                    string? jobToken = _inventory.JobToken(character);
                    if (jobToken == null || !usableJobs.Contains(jobToken))
                        throw new InvalidDataException("Season experience item job restriction");
                }

                int[] expArgs = ReadSeasonExpArgs(script);
                if (expArgs.Length != 3 || expArgs[0] is < 1 or > 6 || expArgs[1] <= 0 || expArgs[2] is < 0 or > 255)
                    throw new InvalidDataException("Invalid [season level system exp] parameters");

                bool isRaidArea = expArgs[0] is 3 or 4;
                SeasonDungeonCategory category = _catalog.FindExpItemCategory(checked((uint)expArgs[1]), isRaidArea)
                    ?? throw new InvalidDataException($"Unknown season experience source {expArgs[1]}");
                uint sourceType = _catalog.CategorySourceType(category.Type);
                if (sourceType == 0)
                    throw new InvalidDataException($"Unknown season experience category type '{category.Type}'");

                uint baseExp = category.ExperienceFor(checked((byte)expArgs[2]));
                if (baseExp == 0)
                    throw new InvalidDataException($"Season experience item {item.Item} has zero configured experience (index={expArgs[2]})");

                string week = WeekKey(now);
                SeasonLevelState currentState = _store.ReadOrCreate(character.AccountId, _catalog.SeasonId);
                uint maxExp = _catalog.MaximumExperience;
                if (maxExp > 0 && currentState.Experience >= maxExp)
                    throw new InvalidDataException("Mist Oath level is already at maximum");

                uint ratio = 100u;
                if (category.PenaltyRule != 0)
                {
                    uint weeklySourceExp = 0u;
                    foreach (SeasonWeekRow row in _store.ReadWeek(character.AccountId, _catalog.SeasonId, week))
                    {
                        if (row.SourceType == sourceType)
                            weeklySourceExp = checked(weeklySourceExp + row.Experience);
                    }
                    ratio = _catalog.PenaltyRatio(character.Level, weeklySourceExp, category.PenaltyRule);
                }

                uint gain = checked((uint)((ulong)baseExp * ratio / 100u));
                if (maxExp > 0)
                {
                    uint remaining = maxExp - currentState.Experience;
                    if (gain > remaining) gain = remaining;
                }
                if (gain == 0)
                    throw new InvalidDataException("Season experience gain is zero");

                uint count = BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6));
                if (count == 0)
                    throw new InvalidDataException("Empty season experience item stack");

                byte[]? nextState = count == 1 ? null : item.State.ToArray();
                if (nextState != null)
                    BinaryPrimitives.WriteUInt32LittleEndian(nextState.AsSpan(6), count - 1);

                creditEventKey = $"season-exp-item:{operationKey}";
                creditWeek = week;
                creditSourceId = checked((uint)expArgs[1]);
                creditSourceType = sourceType;
                creditDifficulty = checked((uint)expArgs[2]);
                creditRatio = ratio;
                grantedExp = gain;
                grantedItemId = item.Item;

                byte[] okReply = EtcItemCn115.Result(request, 0, 1u);
                InventoryUseResult committed = _inventory.Store.UseOnce(
                    character.AccountId, character.Id, operationKey, identity, item, nextState,
                    Array.Empty<InventoryGrant>(), okReply, null, null, null, 0L, null, null,
                    null, null, null, null, null, null, null, null, null, null, null, null, null, null, 0)
                    ?? throw new InvalidDataException("Season experience item inventory conflict");

                // AddWeekExperience is idempotent via account_season_credit PRIMARY KEY(account_id, season, event_key).
                SeasonLevelState? updated = _store.AddWeekExperience(
                    character.AccountId, _catalog.SeasonId, creditWeek, character.Id,
                    creditSourceId, creditSourceType, 0, 1, grantedExp, 0, creditDifficulty, creditRatio, creditEventKey);

                response = committed.Response;
                shouldRefresh = true;
                _log.Write(ProtocolLogLevel.Info, "CN115-SEASON",
                    $"Used season exp item={grantedItemId} source={creditSourceId} type={creditSourceType} idx={creditDifficulty} ratio={creditRatio} gain={grantedExp} total={updated?.Experience ?? currentState.Experience} replay={committed.Replayed}",
                    connection.ConnectionId);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            _log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "Season exp item retained: " + ex.Message, connection.ConnectionId);
            response = EtcItemCn115.Result(request, options.AvatarChangeFailureCode);
        }

        if (!connection.Session.Owns(stamp)) return;
        byte[] padded = SkillLearningCn115.Pad(response, 16);
        await connection.Sink.SendAsync(
            GamePacketCn115.Seal(1, 507, Cn115PacketCipher.Transform(keys, 507, padded, encrypt: true)),
            "CN115 season exp item result", ct).ConfigureAwait(false);
        if (!connection.Session.Owns(stamp)) return;
        await _inventory.SendBagsAsync(connection, character, ct).ConfigureAwait(false);
        if (shouldRefresh && connection.Session.Owns(stamp))
        {
            await SendAsync(connection, character, ct, force: true).ConfigureAwait(false);
            if (connection.Session.Owns(stamp))
                await _inventory.RefreshAsync(connection, character, ct, includeBuffSwap: false, includeOath: false).ConfigureAwait(false);
        }
    }

    private static DateTime? ReadFixedExpiration(PvfContentRecord script)
    {
        string[] values = ReadStringTokens(script, "[expiration date]");
        if (values.Length == 1 && DateTime.TryParseExact(
                values[0].Trim(), "yyyy-MM-dd HH:mm:ss",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime parsed))
            return parsed;
        return null;
    }

    private static int ReadOptionalInt(PvfContentRecord script, string tag)
    {
        int[] values = ReadIntTokens(script, tag);
        return values.Length == 1 ? values[0] : 0;
    }

    private static int[] ReadSeasonExpArgs(PvfContentRecord script)
    {
        if (script.Sections.TryGetProperty("[action type]", out var action) && action.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var row in action.EnumerateArray())
            {
                if (row.ValueKind != System.Text.Json.JsonValueKind.Array || row.GetArrayLength() < 4 ||
                    row[0].ValueKind != System.Text.Json.JsonValueKind.String ||
                    !string.Equals(row[0].GetString(), "[season level system exp]", StringComparison.Ordinal))
                    continue;
                var args = new List<int>(row.GetArrayLength() - 1);
                for (int i = 1; i < row.GetArrayLength(); i++)
                {
                    if (row[i].ValueKind != System.Text.Json.JsonValueKind.Number || !row[i].TryGetInt32(out int value))
                        return Array.Empty<int>();
                    args.Add(value);
                }
                return args.ToArray();
            }
        }
        return ReadIntTokens(script, "[season level system exp]");
    }

    private static int[] ReadIntTokens(PvfContentRecord script, string tag)
    {
        if (!script.Sections.TryGetProperty(tag, out var rows) || rows.ValueKind != System.Text.Json.JsonValueKind.Array)
            return Array.Empty<int>();
        var list = new List<int>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
            foreach (var v in row.EnumerateArray())
                if (v.ValueKind == System.Text.Json.JsonValueKind.Number && v.TryGetInt32(out int n))
                    list.Add(n);
        }
        return list.ToArray();
    }

    private static string[] ReadStringTokens(PvfContentRecord script, string tag)
    {
        if (!script.Sections.TryGetProperty(tag, out var rows) || rows.ValueKind != System.Text.Json.JsonValueKind.Array)
            return Array.Empty<string>();
        var list = new List<string>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
            foreach (var v in row.EnumerateArray())
                if (v.ValueKind == System.Text.Json.JsonValueKind.String && v.GetString() is { Length: > 0 } s)
                    list.Add(s);
        }
        return list.ToArray();
    }

    private static byte[] RequireKeys(GameConnectionState connection)
    {
        byte[]? keys = connection.Cn115KeyMaterial;
        if (keys == null || keys.Length != 334) throw new InvalidDataException("Missing CN115 cipher material");
        return keys;
    }

    private static byte[] Decrypt(byte[] keys, ushort opcode, ReadOnlyMemory<byte> frame)
    {
        if (frame.Length < 13) throw new InvalidDataException("CN115 frame is truncated");
        return Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
    }

    private byte[] BuildWeeklyPayload(IReadOnlyList<SeasonWeekRow> rows, SeasonLevelState state)
    {
        const int rowSize = 28;
        byte[] payload = new byte[4 + rows.Count * rowSize + 8];
        Span<byte> span = payload;
        BinaryPrimitives.WriteUInt32LittleEndian(span, checked((uint)rows.Count));
        int offset = 4;
        // 1.1.0 与官方抓包：每个经验来源行共享的 11 字节前缀全为 0（不是 season id）。
        // 写成非 0 会被客户端当作阶段达成/升级标记，导致每次推送 2798 都播迷雾誓约升级动画。
        byte[] defaults = new byte[11];
        foreach (SeasonWeekRow row in rows)
        {
            Span<byte> r = span.Slice(offset, rowSize);
            defaults.AsSpan(0, 4).CopyTo(r.Slice(0, 4));
            BinaryPrimitives.WriteUInt32LittleEndian(r.Slice(4, 4), row.SourceId);
            BinaryPrimitives.WriteUInt32LittleEndian(r.Slice(8, 4), row.SourceType);
            BinaryPrimitives.WriteUInt32LittleEndian(r.Slice(12, 4), row.Count);
            BinaryPrimitives.WriteUInt32LittleEndian(r.Slice(16, 4), row.Experience);
            defaults.AsSpan(4, 4).CopyTo(r.Slice(20, 4));
            r[24] = row.ClientSource;
            defaults.AsSpan(8, 3).CopyTo(r.Slice(25, 3));
            offset += rowSize;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(offset, 4), state.Experience);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(offset + 4, 4), state.ClaimedRewards);
        return payload;
    }

    private static byte[] BuildOathHistoryPayload(IReadOnlyList<SeasonOathHistoryRow> rows)
    {
        using var stream = new MemoryStream();
        Span<byte> u = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(u, checked((uint)rows.Count));
        stream.Write(u);
        // 1.1.0 抓包：无记录时 C0 2852 为 8 字节全 0（4字节计数 + 4字节保留）。
        BinaryPrimitives.WriteUInt32LittleEndian(u, 0u);
        stream.Write(u);
        foreach (SeasonOathHistoryRow row in rows)
        {
            byte[] name = row.CharacterName ?? Array.Empty<byte>();
            BinaryPrimitives.WriteUInt32LittleEndian(u, checked((uint)name.Length));
            stream.Write(u);
            stream.Write(name);
            BinaryPrimitives.WriteUInt32LittleEndian(u, row.ItemId);
            stream.Write(u);
            BinaryPrimitives.WriteUInt32LittleEndian(u, row.CreatedAt);
            stream.Write(u);
        }
        return stream.ToArray();
    }
}
