using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110BufferRentalService
{
	public sealed record VisualAvatar(int ItemId, ushort Color1, ushort Color2);

	public sealed record VisualPayload(byte Job, byte GrowType, byte SecondGrowType, int Level, ushort Egavo, int SkinWeaponItemId, byte WeaponAmplify, int WeaponAmplifyItemId, byte WeaponEnchant, int WeaponSkinItemId, byte WeaponUpgrade, byte WeaponUpgradeStage, VisualAvatar[] Avatars);

	public const ushort RegisterOpcode = 2401;

	public const ushort OpenOpcode = 2402;

	public const ushort RentOpcode = 2403;

	public const ushort RewardOpcode = 2404;

	public const ushort RewardNoticeOpcode = 2847;

	public static readonly ushort[] AllOps = new ushort[4] { 2401, 2402, 2403, 2404 };

	private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
	{
		PropertyNamingPolicy = null,
		DefaultIgnoreCondition = JsonIgnoreCondition.Never,
		WriteIndented = false
	};

	private readonly Cn110MercenaryGroupCatalog _catalog;

	private readonly Cn110MercenaryGroupService _mercenaryGroup;

	private readonly Cn110BufferRentalStore _store;

	private readonly ICharacterStore _characters;

	private readonly Cn115Inventory _inventory;

	private readonly IProtocolLog _log;

	private readonly Func<IEnumerable<GameConnectionState>>? _activeConnectionsProvider;

	private readonly TimeProvider _clock;

	private readonly ConcurrentDictionary<string, long> _recentApiTokens = new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);

	public Cn110BufferRentalService(Cn110MercenaryGroupCatalog catalog, Cn110MercenaryGroupService mercenaryGroup, Cn110BufferRentalStore store, ICharacterStore characters, Cn115Inventory inventory, IProtocolLog log, Func<IEnumerable<GameConnectionState>>? activeConnectionsProvider = null, TimeProvider? clock = null)
	{
		_catalog = catalog;
		_mercenaryGroup = mercenaryGroup;
		_store = store;
		_characters = characters;
		_inventory = inventory;
		_log = log;
		_activeConnectionsProvider = activeConnectionsProvider;
		_clock = clock ?? TimeProvider.System;
	}

	public static string ComputeApiToken(byte serverNo, ulong relaySessionKey, ushort channelWord)
	{
		string s = $"{serverNo:x2}{relaySessionKey:x16}{channelWord:x4}";
		return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(s))).ToLowerInvariant();
	}

	public void RegisterSession(long accountId, byte serverNo, ushort channelNo, ulong relaySessionKey)
	{
		if (accountId > 0 && relaySessionKey != 0L)
		{
			_recentApiTokens[ComputeApiToken(serverNo, relaySessionKey, channelNo)] = accountId;
			_recentApiTokens[ComputeApiToken(serverNo, relaySessionKey, ushort.MaxValue)] = accountId;
			_recentApiTokens[ComputeApiToken(serverNo, relaySessionKey, 0)] = accountId;
			if (serverNo != 0)
			{
				_recentApiTokens[ComputeApiToken(0, relaySessionKey, channelNo)] = accountId;
				_recentApiTokens[ComputeApiToken(0, relaySessionKey, ushort.MaxValue)] = accountId;
			}
			if (serverNo != 1)
			{
				_recentApiTokens[ComputeApiToken(1, relaySessionKey, channelNo)] = accountId;
				_recentApiTokens[ComputeApiToken(1, relaySessionKey, ushort.MaxValue)] = accountId;
			}
			if (_recentApiTokens.Count > 4096)
			{
				_recentApiTokens.Clear();
			}
		}
	}

	public long? ResolveAccountByApiToken(string? apiToken)
	{
		if (string.IsNullOrWhiteSpace(apiToken))
		{
			return null;
		}
		string text = apiToken.Trim();
		if (_activeConnectionsProvider != null)
		{
			foreach (GameConnectionState item in _activeConnectionsProvider())
			{
				long? accountId = item.Session.AccountId;
				if (accountId.HasValue)
				{
					long valueOrDefault = accountId.GetValueOrDefault();
					ulong relaySessionKey = item.RelaySessionKey;
					byte cn115ServerNo = item.Cn115ServerNo;
					ushort cn115ChannelNo = item.Cn115ChannelNo;
					if (MatchesToken(text, cn115ServerNo, relaySessionKey, cn115ChannelNo) || MatchesToken(text, cn115ServerNo, relaySessionKey, ushort.MaxValue) || MatchesToken(text, cn115ServerNo, relaySessionKey, 0) || (cn115ServerNo != 1 && (MatchesToken(text, 1, relaySessionKey, cn115ChannelNo) || MatchesToken(text, 1, relaySessionKey, ushort.MaxValue))) || (cn115ServerNo != 0 && (MatchesToken(text, 0, relaySessionKey, cn115ChannelNo) || MatchesToken(text, 0, relaySessionKey, ushort.MaxValue))) || MatchesToken(text, cn115ServerNo, (ulong)valueOrDefault, cn115ChannelNo) || MatchesToken(text, cn115ServerNo, (ulong)valueOrDefault, ushort.MaxValue))
					{
						_recentApiTokens[text] = valueOrDefault;
						return valueOrDefault;
					}
				}
			}
		}
		if (_recentApiTokens.TryGetValue(text, out var value))
		{
			return value;
		}
		return null;
	}

	private static bool MatchesToken(string needle, byte serverNo, ulong uid, ushort channelWord)
	{
		if (uid != 0L)
		{
			return string.Equals(needle, ComputeApiToken(serverNo, uid, channelWord), StringComparison.OrdinalIgnoreCase);
		}
		return false;
	}

	public bool HasUnclaimedRewards(long accountId)
	{
		return _store.HasUnclaimedRewards(accountId);
	}

	public string HandleHttpRequestJson(string rawBody)
	{
		try
		{
			if (string.IsNullOrWhiteSpace(rawBody))
			{
				return JsonSerializer.Serialize(new
				{
					error = 0,
					buffer_rental = Array.Empty<object>()
				}, JsonOptions);
			}
			using JsonDocument jsonDocument = JsonDocument.Parse(rawBody);
			JsonElement rootElement = jsonDocument.RootElement;
			if (rootElement.ValueKind != JsonValueKind.Object)
			{
				return JsonSerializer.Serialize(new
				{
					error = 0,
					buffer_rental = Array.Empty<object>()
				}, JsonOptions);
			}
			string text = ((rootElement.TryGetProperty("api", out var value) && value.ValueKind == JsonValueKind.String) ? value.GetString() : null);
			JsonElement value2;
			int value3;
			switch ((rootElement.TryGetProperty("req_type", out value2) && value2.TryGetInt32(out value3)) ? value3 : 0)
			{
			case 5:
			{
				int[] channels = _catalog.RentableChannels.Keys.OrderBy((int k) => k).ToArray();
				var buffer_rental_statistic = (from s in _store.ChannelStatistics(channels)
					select new
					{
						rental_channel = s.RentalChannel,
						open_sum = s.OpenSum,
						rent_sum = s.RentSum
					}).ToArray();
				return JsonSerializer.Serialize(new
				{
					error = 0,
					buffer_rental_statistic = buffer_rental_statistic
				}, JsonOptions);
			}
			case 4:
			{
				if (rootElement.TryGetProperty("id", out var value4) && value4.ValueKind == JsonValueKind.Array)
				{
					List<long> list = new List<long>();
					foreach (JsonElement item in value4.EnumerateArray())
					{
						if (item.TryGetInt64(out var value5) && value5 > 0)
						{
							list.Add(value5);
						}
					}
					IReadOnlyList<Cn110BufferRentalRecord> records = _store.ListByIds(list);
					return SerializeBufferRentalList(records);
				}
				if (rootElement.TryGetProperty("rental_channel", out var value6) && value6.TryGetInt32(out var value7) && value7 > 0)
				{
					IReadOnlyList<Cn110BufferRentalRecord> records2 = _store.ListOpenByChannel(value7);
					return SerializeBufferRentalList(records2);
				}
				long? num = ResolveAccountByApiToken(text);
				if (num.HasValue)
				{
					IReadOnlyList<Cn110BufferRentalRecord> records3 = _store.ListByAccount(num.Value);
					return SerializeBufferRentalList(records3);
				}
				_log.Write(ProtocolLogLevel.Info, "BUFFER-RENTAL", "HTTP req_type=4 my-list token unmatched prefix=" + ((text != null && text.Length >= 8) ? text.Substring(0, 8) : (text ?? "null")) + "; returning empty list");
				return JsonSerializer.Serialize(new
				{
					error = 0,
					buffer_rental = Array.Empty<object>()
				}, JsonOptions);
			}
			default:
				return JsonSerializer.Serialize(new
				{
					error = 0,
					buffer_rental = Array.Empty<object>(),
					buffer_rental_statistic = Array.Empty<object>()
				}, JsonOptions);
			}
		}
		catch (Exception ex) when ((ex is JsonException || ex is FormatException || ex is InvalidOperationException) ? true : false)
		{
			_log.Write(ProtocolLogLevel.Warn, "BUFFER-RENTAL", "HTTP JSON parse error: " + ex.Message);
			return JsonSerializer.Serialize(new
			{
				error = 0,
				buffer_rental = Array.Empty<object>()
			}, JsonOptions);
		}
	}

	private string SerializeBufferRentalList(IReadOnlyList<Cn110BufferRentalRecord> records)
	{
		List<object> list = new List<object>(records.Count);
		foreach (Cn110BufferRentalRecord record in records)
		{
			int cur_fame_value = record.FameCur;
			CharacterRecord characterRecord = _characters.Find(record.AccountId, record.BufferId);
			if (characterRecord != null)
			{
				cur_fame_value = checked((int)Math.Min(_inventory.Fame(characterRecord), 2147483647u));
			}
			VisualPayload visualPayload = DeserializeOrDefaultVisual(record);
			list.Add(new
			{
				id = checked((int)record.BufferId),
				job = (int)record.Job,
				charac_name = record.CharacName,
				rental_channel = record.RentalChannel,
				rental_fee = record.RentalFee,
				cur_fame_value = cur_fame_value,
				regist_fame_value = record.FameRegist,
				server_no = (int)record.ServerNo,
				rental_cnt = record.RentalCount,
				stat = new
				{
					bS = record.BasicStat,
					bD = record.BasicDamage,
					aS = record.AwakeningStat,
					aD = record.AwakeningDamage
				},
				visual = new
				{
					j = (int)visualPayload.Job,
					gT = (int)visualPayload.GrowType,
					sGT = (int)visualPayload.SecondGrowType,
					l = visualPayload.Level,
					eGAVO = (int)visualPayload.Egavo,
					sWII = visualPayload.SkinWeaponItemId,
					wA = (int)visualPayload.WeaponAmplify,
					wAI = visualPayload.WeaponAmplifyItemId,
					wE = (int)visualPayload.WeaponEnchant,
					wSI = visualPayload.WeaponSkinItemId,
					wU = (int)visualPayload.WeaponUpgrade,
					wUS = (int)visualPayload.WeaponUpgradeStage,
					vD = visualPayload.Avatars.Select((VisualAvatar a) => new
					{
						iI = a.ItemId,
						c1 = (int)a.Color1,
						c2 = (int)a.Color2
					}).ToArray()
				}
			});
		}
		return JsonSerializer.Serialize(new
		{
			error = 0,
			buffer_rental = list
		}, JsonOptions);
	}

	public async Task HandleAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length < 13)
		{
			return;
		}
		CharacterRecord characterRecord = _characters.Find(valueOrDefault, valueOrDefault2);
		if (!(characterRecord == null))
		{
			RegisterSession(valueOrDefault, c.Cn115ServerNo, c.Cn115ChannelNo, c.RelaySessionKey);
			byte[] plain = ((frame.Length > 13) ? Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false) : Array.Empty<byte>());
			switch (opcode)
			{
			case 2401:
				await HandleRegisterAsync(c, characterRecord, plain, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 2402:
				await HandleOpenAsync(c, characterRecord, plain, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 2403:
				await HandleRentAsync(c, characterRecord, plain, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 2404:
				await HandleRewardAsync(c, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			}
		}
	}

	private async Task HandleRegisterAsync(GameConnectionState c, CharacterRecord player, byte[] plain, CancellationToken ct)
	{
		long num = ((plain.Length >= 9) ? BinaryPrimitives.ReadInt64LittleEndian(plain.AsSpan(1, 8)) : 0);
		int num2 = ((plain.Length >= 13) ? BinaryPrimitives.ReadInt32LittleEndian(plain.AsSpan(9, 4)) : 0);
		int num3 = ((plain.Length >= 17) ? BinaryPrimitives.ReadInt32LittleEndian(plain.AsSpan(13, 4)) : 0);
		int num4 = ((plain.Length >= 21) ? BinaryPrimitives.ReadInt32LittleEndian(plain.AsSpan(17, 4)) : 0);
		int num5 = ((plain.Length >= 25) ? BinaryPrimitives.ReadInt32LittleEndian(plain.AsSpan(21, 4)) : 0);
		if (num > 0)
		{
			Cn110BufferRentalRecord cn110BufferRentalRecord = _store.Unregister(player.AccountId, num);
			if (cn110BufferRentalRecord == null)
			{
				await SendErrorAsync(c, 2401, 441, ct).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			byte[] plain2 = EncodeRegisterReply(cn110BufferRentalRecord, cn110BufferRentalRecord.BufferId, DeserializeOrDefaultVisual(cn110BufferRentalRecord), null);
			_log.Write(ProtocolLogLevel.Info, "BUFFER-RENTAL", $"Unregistered bufferId={cn110BufferRentalRecord.BufferId} account={player.AccountId}", c.ConnectionId);
			await SendAsync(c, 1, 2401, plain2, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		if (!_catalog.BufferJobs.Contains(player.Job))
		{
			_log.Write(ProtocolLogLevel.Warn, "BUFFER-RENTAL", $"Rejected non-buffer job={player.Job} character={player.Id}", c.ConnectionId);
			await SendErrorAsync(c, 2401, 21, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		num2 = ((num2 <= 0) ? _catalog.DefaultBasicStat : Math.Min(num2, _catalog.MaxBasicStat));
		num3 = ((num3 <= 0) ? _catalog.DefaultBasicDamage : Math.Min(num3, _catalog.MaxBasicDamage));
		num4 = ((num4 <= 0) ? _catalog.DefaultBasicStat : Math.Min(num4, _catalog.MaxAwakeningStat));
		num5 = ((num5 <= 0) ? _catalog.DefaultBasicDamage : Math.Min(num5, _catalog.MaxAwakeningDamage));
		Cn110MercenaryGroupService.Snapshot snapshot = _mercenaryGroup.EvaluateAccount(player.AccountId, c.Cn115ServerNo);
		int num6 = checked((int)Math.Min(_inventory.Fame(player), 2147483647u));
		VisualPayload visualPayload = BuildVisual(player);
		string visualJson = JsonSerializer.Serialize(visualPayload, JsonOptions);
		byte serverNo = (byte)((c.Cn115ServerNo == 0) ? 1 : c.Cn115ServerNo);
		long updatedAt = _clock.GetUtcNow().ToUnixTimeSeconds();
		Cn110BufferRentalRecord incoming = new Cn110BufferRentalRecord(player.Id, player.AccountId, serverNo, player.Job, player.Growth, player.Awakening, player.Level, player.Name, num6, num6, num2, num3, num4, num5, 0, 0, 0, 0, 0L, visualJson, updatedAt);
		var (flag, flag2, cn110BufferRentalRecord2) = _store.RegisterOrRefresh(incoming, snapshot.RegistableCount);
		if (!flag || cn110BufferRentalRecord2 == null)
		{
			_log.Write(ProtocolLogLevel.Warn, "BUFFER-RENTAL", $"Rejected C2401 slot limit reached maxSlots={snapshot.RegistableCount} mercLv={snapshot.Level} account={player.AccountId}", c.ConnectionId);
			await SendErrorAsync(c, 2401, 18, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		byte[] plain3 = EncodeRegisterReply(cn110BufferRentalRecord2, 0L, visualPayload, player.NameBytes);
		_log.Write(ProtocolLogLevel.Info, "BUFFER-RENTAL", $"C2401 {(flag2 ? "refreshed" : "registered")} bufferId={cn110BufferRentalRecord2.BufferId} job={cn110BufferRentalRecord2.Job} fame={cn110BufferRentalRecord2.FameRegist} stats=({num2},{num3},{num4},{num5})", c.ConnectionId);
		await SendAsync(c, 1, 2401, plain3, ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleOpenAsync(GameConnectionState c, CharacterRecord player, byte[] plain, CancellationToken ct)
	{
		long num = ((plain.Length >= 9) ? BinaryPrimitives.ReadInt64LittleEndian(plain.AsSpan(1, 8)) : 0);
		int num2 = ((plain.Length >= 13) ? BinaryPrimitives.ReadInt32LittleEndian(plain.AsSpan(9, 4)) : 0);
		int num3 = ((plain.Length >= 17) ? BinaryPrimitives.ReadInt32LittleEndian(plain.AsSpan(13, 4)) : 0);
		Cn110BufferRentalRecord cn110BufferRentalRecord = _store.Find(num);
		if (cn110BufferRentalRecord == null || cn110BufferRentalRecord.AccountId != player.AccountId)
		{
			await SendErrorAsync(c, 2402, 441, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		if (num2 != 0)
		{
			if (!_catalog.RentableChannels.TryGetValue(num2, out Cn110MercenaryGroupCatalog.RentableChannel value))
			{
				await SendErrorAsync(c, 2402, 441, ct).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			if (_mercenaryGroup.EvaluateAccount(player.AccountId, c.Cn115ServerNo).Level < value.RequiredMercenaryLevel)
			{
				await SendErrorAsync(c, 2402, 441, ct).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			if (num3 < value.MinFee || num3 > value.MaxFee)
			{
				await SendErrorAsync(c, 2402, 441, ct).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			int num4 = cn110BufferRentalRecord.FameRegist;
			CharacterRecord characterRecord = _characters.Find(player.AccountId, num);
			if ((object)characterRecord != null)
			{
				num4 = Math.Max(num4, checked((int)Math.Min(_inventory.Fame(characterRecord), 2147483647u)));
			}
			if (num4 < value.RequiredFame)
			{
				await SendErrorAsync(c, 2402, 441, ct).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
		}
		else
		{
			num3 = 0;
		}
		if (!_store.UpdateOpen(player.AccountId, num, num2, num3, _clock.GetUtcNow().ToUnixTimeSeconds()))
		{
			await SendErrorAsync(c, 2402, 441, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		byte[] array = new byte[22];
		array[0] = 1;
		BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(6, 8), num);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(14, 4), num2);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(18, 4), num3);
		_log.Write(ProtocolLogLevel.Info, "BUFFER-RENTAL", $"C2402 opened bufferId={num} channel={num2} fee={num3}", c.ConnectionId);
		await SendAsync(c, 1, 2402, array, ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleRentAsync(GameConnectionState c, CharacterRecord player, byte[] plain, CancellationToken ct)
	{
		long bufferId = ((plain.Length >= 9) ? BinaryPrimitives.ReadInt64LittleEndian(plain.AsSpan(1, 8)) : 0);
		long nowUnix = _clock.GetUtcNow().ToUnixTimeSeconds();
		Cn110BufferRentalRentResult result = _store.RentWithGoldPayment(player.AccountId, player.Id, bufferId, nowUnix);
		if (!result.Ok || result.Record == null)
		{
			await SendErrorAsync(c, 2403, (ushort)((result.ErrorCode == 0) ? 441 : result.ErrorCode), ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		byte[] array = new byte[146];
		array[0] = 1;
		BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(6, 8), result.Record.BufferId);
		WriteBinaryVisual(DeserializeOrDefaultVisual(result.Record), array.AsSpan(14, 132));
		_log.Write(ProtocolLogLevel.Info, "BUFFER-RENTAL", $"C2403 rented bufferId={result.Record.BufferId} fee={result.Record.RentalFee} renterChar={player.Id}", c.ConnectionId);
		await SendAsync(c, 1, 2403, array, ct).ConfigureAwait(continueOnCapturedContext: false);
		if (result.Record.RentalFee > 0)
		{
			await _inventory.SendBagsAsync(c, player, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		if (_activeConnectionsProvider == null)
		{
			return;
		}
		foreach (GameConnectionState item in _activeConnectionsProvider())
		{
			if (item.Session.AccountId != result.Record.AccountId || item.Session.State != SessionState.CharacterSelected || item.Disconnected.IsCancellationRequested)
			{
				continue;
			}
			byte[] cn115KeyMaterial = item.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				try
				{
					await SendAsync(item, 0, 2847, new byte[1] { 1 }, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				catch
				{
				}
			}
		}
	}

	private async Task HandleRewardAsync(GameConnectionState c, CharacterRecord player, CancellationToken ct)
	{
		Cn110MercenaryGroupService.Snapshot snapshot = _mercenaryGroup.EvaluateAccount(player.AccountId, c.Cn115ServerNo);
		long nowUnix = _clock.GetUtcNow().ToUnixTimeSeconds();
		Cn110BufferRentalClaimResult claimed = _store.ClaimRewardsWithGoldCredit(player.AccountId, player.Id, snapshot.CommissionRate, nowUnix);
		byte[] array = new byte[429];
		array[0] = 1;
		int num = Math.Min(claimed.Items.Count, 20);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(5, 4), num);
		for (int i = 0; i < num; i++)
		{
			Cn110BufferRentalClaimItem cn110BufferRentalClaimItem = claimed.Items[i];
			int num2 = 9 + i * 21;
			BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(num2, 8), cn110BufferRentalClaimItem.BufferId);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num2 + 8, 4), cn110BufferRentalClaimItem.RentalFee);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num2 + 12, 4), cn110BufferRentalClaimItem.RentalChannel);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num2 + 16, 4), cn110BufferRentalClaimItem.ClaimedRentalCount);
			array[num2 + 20] = (cn110BufferRentalClaimItem.IsActive ? ((byte)1) : ((byte)0));
		}
		_log.Write(ProtocolLogLevel.Info, "BUFFER-RENTAL", $"C2404 claimed items={num} commission={snapshot.CommissionRate}% netGold={claimed.NetGoldCredited} account={player.AccountId}", c.ConnectionId);
		await SendAsync(c, 1, 2404, array, ct).ConfigureAwait(continueOnCapturedContext: false);
		byte b = (_store.HasUnclaimedRewards(player.AccountId) ? ((byte)1) : ((byte)0));
		await SendAsync(c, 0, 2847, new byte[1] { b }, ct).ConfigureAwait(continueOnCapturedContext: false);
		if (claimed.NetGoldCredited != 0)
		{
			await _inventory.SendBagsAsync(c, player, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private static byte[] EncodeRegisterReply(Cn110BufferRentalRecord record, long deletedId, VisualPayload visual, byte[]? nameBytes)
	{
		byte[] array = new byte[205];
		array[0] = 1;
		Span<byte> span = array.AsSpan(1, 204);
		BinaryPrimitives.WriteInt64LittleEndian(span.Slice(5, 8), deletedId);
		BinaryPrimitives.WriteInt32LittleEndian(span.Slice(13, 4), record.BasicStat);
		BinaryPrimitives.WriteInt32LittleEndian(span.Slice(17, 4), record.BasicDamage);
		BinaryPrimitives.WriteInt32LittleEndian(span.Slice(21, 4), record.AwakeningStat);
		BinaryPrimitives.WriteInt32LittleEndian(span.Slice(25, 4), record.AwakeningDamage);
		BinaryPrimitives.WriteInt64LittleEndian(span.Slice(29, 8), record.BufferId);
		WriteBinaryVisual(visual, span.Slice(37, 132));
		span[169] = record.ServerNo;
		Cn110MercenaryGroupService.WriteGbkFixed(record.CharacName, nameBytes, span.Slice(170, 30));
		BinaryPrimitives.WriteInt32LittleEndian(span.Slice(200, 4), record.FameRegist);
		return array;
	}

	private VisualPayload BuildVisual(CharacterRecord player)
	{
		VisualAvatar[] array = new VisualAvatar[13];
		for (int i = 0; i < 13; i++)
		{
			array[i] = new VisualAvatar(0, 0, 0);
		}
		int weaponSkinItemId = 0;
		byte weaponUpgrade = 0;
		try
		{
			IReadOnlyList<InventoryItemRecord> source = _inventory.Items(player);
			int num = 0;
			foreach (InventoryItemRecord item in from inventoryItemRecord in source
				where inventoryItemRecord.Address.Space == 3
				orderby inventoryItemRecord.Address.Slot
				select inventoryItemRecord)
			{
				if (item.Address.Slot == 12)
				{
					weaponSkinItemId = checked((int)item.Item);
					if (item.State.Length >= 212)
					{
						weaponUpgrade = EquipmentEnhancementCn115.Read(item.State).Reinforcement;
					}
					continue;
				}
				short slot = item.Address.Slot;
				if (slot >= 14 && slot <= 26)
				{
					int num2 = item.Address.Slot - 14;
					if (num2 >= 0 && num2 < 13)
					{
						array[num2] = new VisualAvatar(checked((int)item.Item), 0, 0);
					}
				}
				else if (item.Address.Slot <= 10 && num < 13 && _inventory.Shape(item.Item) == TownEquipmentCn115.Shape.Avatar)
				{
					array[num++] = new VisualAvatar(checked((int)item.Item), 0, 0);
				}
			}
		}
		catch
		{
		}
		return new VisualPayload(player.Job, player.Growth, player.Awakening, player.Level, 0, 0, 0, 0, 0, weaponSkinItemId, weaponUpgrade, 0, array);
	}

	private static VisualPayload DeserializeOrDefaultVisual(Cn110BufferRentalRecord rec)
	{
		if (!string.IsNullOrWhiteSpace(rec.VisualJson))
		{
			try
			{
				VisualPayload visualPayload = JsonSerializer.Deserialize<VisualPayload>(rec.VisualJson, JsonOptions);
				if (visualPayload != null)
				{
					VisualAvatar[] array = new VisualAvatar[13];
					for (int i = 0; i < 13; i++)
					{
						array[i] = ((visualPayload.Avatars != null && i < visualPayload.Avatars.Length) ? visualPayload.Avatars[i] : new VisualAvatar(0, 0, 0));
					}
					return visualPayload with
					{
						Avatars = array
					};
				}
			}
			catch
			{
			}
		}
		VisualAvatar[] array2 = new VisualAvatar[13];
		for (int j = 0; j < 13; j++)
		{
			array2[j] = new VisualAvatar(0, 0, 0);
		}
		return new VisualPayload(rec.Job, rec.GrowType, rec.SecondGrow, rec.Level, 0, 0, 0, 0, 0, 0, 0, 0, array2);
	}

	private static void WriteBinaryVisual(VisualPayload v, Span<byte> dest)
	{
		dest.Clear();
		dest[0] = v.Job;
		dest[1] = v.GrowType;
		dest[2] = v.SecondGrowType;
		for (int i = 0; i < 13; i++)
		{
			int num = 3 + i * 8;
			VisualAvatar visualAvatar = ((v.Avatars != null && i < v.Avatars.Length) ? v.Avatars[i] : new VisualAvatar(0, 0, 0));
			BinaryPrimitives.WriteInt32LittleEndian(dest.Slice(num, 4), visualAvatar.ItemId);
			BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(num + 4, 2), visualAvatar.Color1);
			BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(num + 6, 2), visualAvatar.Color2);
		}
		BinaryPrimitives.WriteInt32LittleEndian(dest.Slice(107, 4), v.WeaponSkinItemId);
		dest[111] = v.WeaponUpgrade;
		dest[112] = v.WeaponAmplify;
		dest[113] = v.WeaponUpgradeStage;
		dest[114] = v.WeaponEnchant;
		BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(115, 2), v.Egavo);
		BinaryPrimitives.WriteInt32LittleEndian(dest.Slice(117, 4), v.SkinWeaponItemId);
		BinaryPrimitives.WriteInt32LittleEndian(dest.Slice(121, 4), v.Level);
		BinaryPrimitives.WriteInt32LittleEndian(dest.Slice(125, 4), v.WeaponAmplifyItemId);
	}

	private static Task SendErrorAsync(GameConnectionState c, ushort opcode, ushort errorCode, CancellationToken ct)
	{
		byte[] array = new byte[3] { 0, 0, 0 };
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1, 2), errorCode);
		return SendAsync(c, 1, opcode, array, ct);
	}

	private static Task SendAsync(GameConnectionState c, byte category, ushort opcode, byte[] plain, CancellationToken ct)
	{
		byte[] keys = c.Cn115KeyMaterial ?? throw new InvalidOperationException("Missing CN115 cipher keys");
		int num = opcode % 14;
		int num2 = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 16 : 8);
		byte[] array = new byte[(plain.Length + num2 - 1) / num2 * num2];
		plain.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(keys, opcode, array, encrypt: true)), $"CN115 BufferRental {(char)((category == 0) ? 78 : 83)}{opcode}", ct);
	}
}
