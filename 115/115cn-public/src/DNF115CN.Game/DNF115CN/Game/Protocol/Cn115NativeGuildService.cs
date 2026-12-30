using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115NativeGuildService(SqliteConnectionFactory database, Cn110GuildR28 guild, ICharacterStore characters, Cn115Inventory? inventory, Cn115TownPresence? townPresence, Cn115PartyDirectory? parties, IProtocolLog log, TimeProvider? clock = null, PvfGuildCatalog? catalog = null)
{
	private sealed class CreateDraft
	{
		public long CharacterId { get; init; }

		public string GuildName { get; set; } = string.Empty;

		public string PromoteMessage { get; set; } = string.Empty;

		public byte GuildType { get; set; }

		public bool PermitApproved { get; set; }

		public long? PendingSupporterConnectionId { get; set; }

		public GameConnectionState? PendingSupporterConnection { get; set; }
	}

	private sealed record PendingPermit(GameConnectionState LeaderConnection, long LeaderCharacterId, long SupporterCharacterId, DateTimeOffset Expires);

	private sealed record PendingGuildInvite(GameConnectionState InviterConnection, long InviterCharacterId, string InviterName, long GuildId, string GuildName, long TargetCharacterId, DateTimeOffset Expires);

	private sealed class LoginSyncMarker
	{
		public long CharacterId;

		public bool Synced;

		public (LogicalSession.IdentityStamp Owner, uint Id)? StoneBuff;
	}

	public sealed class Handler(ushort opcode, Cn115NativeGuildService service) : IGameMessageHandler
	{
		public byte Category => 1;

		public ushort OpCode => opcode;

		public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
		{
			return service.HandleAsync(connection, opcode, frame, ct);
		}
	}

	public const byte CategoryCmd = 1;

	public const byte CategoryNoti = 0;

	public const ushort OpGuildMemberList = 67;

	public const ushort OpCreateRight = 68;

	public const ushort OpMemberNaming = 125;

	public const ushort OpSetMemberRank = 126;

	public const ushort OpGuildAllMemberList = 140;

	public const ushort OpInvite = 151;

	public const ushort OpReplyInvite = 152;

	public const ushort OpSecedeOrKick = 153;

	public const ushort OpUpdateNotice = 154;

	public const ushort OpDelegateMaster = 155;

	public const ushort OpCheckName = 156;

	public const ushort OpOpenCreateWindow = 158;

	public const ushort OpRenameGuild = 179;

	public const ushort OpWriteMemberMemo = 224;

	public const ushort OpGuildCargoPush = 247;

	public const ushort OpGuildCargoPop = 248;

	public const ushort OpGuildCargoMove = 249;

	public const ushort OpGuildCargo = 261;

	public const ushort OpGuildCargoHistory = 262;

	public const ushort OpUpgradeGuildCargo = 265;

	public const ushort OpDisbandGuild = 303;

	public const ushort OpRefreshGuildInfo = 339;

	public const ushort OpCheckJoinGuild = 347;

	public const ushort OpRequestJoinGuild = 348;

	public const ushort OpCancelJoinGuild = 349;

	public const ushort OpApproveJoinGuild = 350;

	public const ushort OpDenyJoinGuild = 351;

	public const ushort OpGuildJoinList = 352;

	public const ushort OpJoinGuildInfo = 365;

	public const ushort OpCheckPromoteMsg = 731;

	public const ushort OpModifyPromoteSettings = 732;

	public const ushort OpRequestCreatePermit = 733;

	public const ushort OpReplyCreatePermit = 734;

	public const ushort OpCancelCreate = 735;

	public const ushort OpMyCharsGuildInfo = 736;

	public const ushort OpSearchGuildForJoin = 737;

	public const ushort OpTodayAttendanceDetail = 738;

	public const ushort OpGuildMileageHistory = 739;

	public const ushort OpChangeGradeMask = 740;

	public const ushort OpChangeGradeName = 741;

	public const ushort OpBuyGuildContents = 753;

	public const ushort OpRecommendGuild = 754;

	public const ushort OpChangeGuildMark = 779;

	public const ushort OpSetRepresentative = 805;

	public const ushort OpSetGuildFlagAura = 826;

	public const ushort OpGetHongbaoList = 1294;

	public const ushort OpRewardGuildSpecEvent = 1299;

	public const ushort OpGuildSpecInfo = 1300;

	public const ushort OpSearchGuildList = 1445;

	public const ushort OpAccountGuildList = 1446;

	public const ushort OpAllMemberGrade = 1447;

	public const ushort OpGuildRankingInfo = 1498;

	public const ushort OpGuildRankingList = 1499;

	public const ushort OpGuildRankingDetail = 1500;

	public const ushort OpHallUpgradePopupInfo = 1762;

	public const ushort OpHallNpcRequest = 1763;

	public const ushort OpFestivalMinigameStart = 1764;

	public const ushort OpFestivalMinigameEnd = 1765;

	public const ushort OpGuildMiniGameDance = 1778;

	public const ushort NotiGuildEnter = 58;

	public const ushort NotiGuildSecede = 59;

	public const ushort NotiGuildMarkChanged = 60;

	public const ushort NotiGuildInfo = 70;

	public const ushort NotiGuildCreate = 71;

	public const ushort NotiGuildMemberGrade = 127;

	public const ushort NotiGuildMemberRankChanged = 140;

	public const ushort NotiGuildNotice = 141;

	public const ushort NotiGuildInvite = 147;

	public const ushort NotiGuildInviteReply = 148;

	public const ushort NotiGuildMasterDelegate = 149;

	public const ushort NotiGuildExpelled = 151;

	public const ushort NotiGuildMemberMemo = 197;

	public const ushort NotiGuildRenamed = 218;

	public const ushort NotiGuildTagSync = 283;

	public const ushort NotiGuildDisbanded = 289;

	public const ushort NotiJoinGuildInfo = 308;

	public const ushort NotiCreatePermitAsk = 672;

	public const ushort NotiCreatePermitResult = 673;

	public const ushort NotiCreatePermitCancel = 674;

	public const ushort NotiGuildSpecNewby = 1241;

	public const ushort NotiGuildSpecProgress = 1242;

	public const ushort NotiGuildMemberCoin = 1706;

	public const ushort NotiGuildNpcInfo = 1810;

	public const ushort NotiCharacterAddBuff = 473;
	public const ushort NotiCharacterDelBuff = 474;
	public const ushort NotiGuildNpcInfoAll = 1811;

	public const ushort NotiGuildNpcBenefitInfo = 1812;

	public const ushort NotiGuildNpcBenefitInfoAll = 1813;

	public const ushort NotiGuildTrainerBuffInfo = 1814;

	public const ushort NotiGuildMiniGame = 1911;

	public static readonly ushort[] HandledOpCodes = new ushort[59]
	{
		67, 68, 125, 126, 140, 151, 152, 153, 154, 155,
		156, 158, 179, 224, 247, 248, 249, 261, 262, 265,
		303, 339, 347, 348, 349, 350, 351, 352, 365, 731,
		732, 733, 734, 735, 736, 737, 738, 739, 740, 741,
		753, 754, 779, 805, 826, 1294, 1299, 1300, 1445, 1446,
		1447, 1498, 1499, 1500, 1762, 1763, 1764, 1765, 1778
	};

	private static readonly Encoding Gbk = InitializeGbk();

	private static readonly string[] DefaultRankNames = new string[6] { "", "会长", "副会长", "优秀成员", "一般成员", "新成员" };

	private static readonly uint[] DefaultRankMasks = new uint[6] { 0u, 4294967295u, 2097151u, 0u, 0u, 520u };

	private readonly TimeProvider time = clock ?? TimeProvider.System;

	private readonly PvfGuildCatalog guildCatalog = catalog ?? PvfGuildCatalog.Load(null);

	private readonly ConcurrentDictionary<long, CreateDraft> drafts = new ConcurrentDictionary<long, CreateDraft>();

	private readonly ConcurrentDictionary<long, PendingPermit> pendingPermits = new ConcurrentDictionary<long, PendingPermit>();

	private readonly ConcurrentDictionary<long, PendingGuildInvite> pendingInvites = new ConcurrentDictionary<long, PendingGuildInvite>();

	private readonly ConcurrentDictionary<long, byte> pendingSyncCharacters = new ConcurrentDictionary<long, byte>();

	private readonly ConditionalWeakTable<GameConnectionState, LoginSyncMarker> loginSync = new ConditionalWeakTable<GameConnectionState, LoginSyncMarker>();

	private readonly bool _inventoryIdentityWired = WireInventoryGuildIdentity(inventory, guild);

	public Cn115ShopInventory? Delivery { get; set; }

	public Cn115Mail? Mail { get; set; }

	public PvfContentStore? EquipmentContent { get; set; }

	public Cn115RaidDirectory? Raids { get; set; }

	private static bool WireInventoryGuildIdentity(Cn115Inventory? inv, Cn110GuildR28 guildStore)
	{
		if (inv != null && inv.GuildEntityIdentity == null)
		{
			inv.GuildEntityIdentity = (CharacterRecord ch) =>
			{
				NativeGuildEntityIdentity nativeGuildEntityIdentity = guildStore.ReadGuildEntityIdentity(ch.Id);
				return ((object)nativeGuildEntityIdentity == null) ? null : new GuildIdentityCn115.Entry(nativeGuildEntityIdentity.GuildId, GuildIdentityCn115.EncodeNameGbk(nativeGuildEntityIdentity.Name), nativeGuildEntityIdentity.Mark, nativeGuildEntityIdentity.Rank, 0);
			};
		}
		return true;
	}

	private static Encoding InitializeGbk()
	{
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		return Encoding.GetEncoding(936);
	}

	public IEnumerable<IGameMessageHandler> CreateHandlers()
	{
		return ((IEnumerable<ushort>)HandledOpCodes).Select((Func<ushort, IGameMessageHandler>)((ushort op) => new Handler(op, this)));
	}

	public void ResetConnectionSync(GameConnectionState connection)
	{
		loginSync.Remove(connection);
		drafts.TryRemove(connection.ConnectionId, out CreateDraft _);
		pendingPermits.TryRemove(connection.ConnectionId, out PendingPermit _);
		pendingInvites.TryRemove(connection.ConnectionId, out PendingGuildInvite _);
	}

	public long? ResolveGuildHallGroup(GameConnectionState connection, uint town, uint area)
	{
		if (town == 8)
		{
			long? selectedCharacterId = connection.Session.SelectedCharacterId;
			if (selectedCharacterId.HasValue)
			{
				long valueOrDefault = selectedCharacterId.GetValueOrDefault();
				if (valueOrDefault > 0)
				{
					selectedCharacterId = guild.GetGuildIdForCharacter(valueOrDefault);
					if (selectedCharacterId.HasValue)
					{
						long valueOrDefault2 = selectedCharacterId.GetValueOrDefault();
						if (valueOrDefault2 > 0)
						{
							return 281474976710656L + valueOrDefault2;
						}
					}
					return null;
				}
			}
		}
		return null;
	}

	public async Task SyncOnTownEnteredAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		if (character.Id <= 0 || connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
		{
			pendingSyncCharacters.TryRemove(character.Id, out var _);
			LoginSyncMarker orCreateValue = loginSync.GetOrCreateValue(connection);
			lock (orCreateValue)
			{
				orCreateValue.CharacterId = character.Id;
				orCreateValue.Synced = true;
			}
			await PerformLoginAttendanceAndSyncAsync(connection, character, sendAppearanceRefresh: false, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	public async Task TrySyncLoginAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		if (character.Id <= 0 || connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || connection.PendingReturnTownCharacterId.HasValue || connection.QuestAdventure != null)
		{
			return;
		}
		bool flag = pendingSyncCharacters.TryRemove(character.Id, out var _);
		LoginSyncMarker orCreateValue = loginSync.GetOrCreateValue(connection);
		lock (orCreateValue)
		{
			if (!flag && orCreateValue.CharacterId == character.Id && orCreateValue.Synced)
			{
				return;
			}
			orCreateValue.CharacterId = character.Id;
			orCreateValue.Synced = true;
		}
		await PerformLoginAttendanceAndSyncAsync(connection, character, flag, ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task PerformLoginAttendanceAndSyncAsync(GameConnectionState connection, CharacterRecord character, bool sendAppearanceRefresh, CancellationToken ct)
	{
		NativeGuildSnapshot nativeGuildSnapshot = guild.ReadNativeGuildSnapshot(character.Id);
		if (nativeGuildSnapshot == null)
		{
			return;
		}
		int maxFunds = guildCatalog.MaxFundsForStoneLevel(nativeGuildSnapshot.HallRank);
		GuildItemDeliveryPlan weeklyRewardPlan = BuildGuildItemDeliveryPlan(character, guildCatalog.WeeklyContribRewardItemId, guildCatalog.WeeklyContribRewardCount, "guild-weekly-reward", "公会每周贡献");
		NativeGuildActivityGrantResult attend = guild.RecordDailyAttendance(character.Id, maxFunds, guildCatalog.MaxCrystal, guildCatalog.WeeklyContribAim, guildCatalog.DailyAttendanceNpcBonusHours, guildCatalog.WeeklyResetDayOfWeek, weeklyRewardPlan);
		bool bagChanged = attend.WeeklyRewardDeliveredToBag;
		if (attend.WeeklyRewardDeliveredInTx && !attend.WeeklyRewardDeliveredToBag)
		{
			connection.MailPollAt = 0;
		}
		if (attend.Applied)
		{
			bool flag;
			if (attend.CoinsToDeliver != 0)
			{
				uint num = (uint)guildCatalog.MaxPrivateCoinsForStoneLevel(attend.StoneLevel);
				uint num2 = guild.CountCharacterItem(character.Id, 490011648u);
				uint num3 = ((num2 < num) ? Math.Min(attend.CoinsToDeliver, num - num2) : 0u);
				flag = num3 != 0;
				if (flag)
				{
					flag = await DeliverGuildItemAsync(connection, character, 490011648u, num3, $"guild-attend-coin:{nativeGuildSnapshot.TodayDay}", ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				if (flag)
				{
					bagChanged = true;
				}
			}
			flag = attend.WeeklyRewardUnlocked && !attend.WeeklyRewardDeliveredInTx;
			if (flag)
			{
				flag = await DeliverGuildItemAsync(connection, character, guildCatalog.WeeklyContribRewardItemId, guildCatalog.WeeklyContribRewardCount, $"guild-weekly-reward:{guild.CurrentWeekString(guildCatalog.WeeklyResetDayOfWeek)}", ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			if (flag)
			{
				bagChanged = true;
			}
		}
		NativeGuildSnapshot snapshot = guild.ReadNativeGuildSnapshot(character.Id);
		if (snapshot == null)
		{
			return;
		}
		if (sendAppearanceRefresh)
		{
			await RefreshGuildAppearanceAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		await SendGuildSilentSyncAsync(connection, character, snapshot, ct).ConfigureAwait(continueOnCapturedContext: false);
		if (sendAppearanceRefresh)
		{
			await BroadcastGuildTagToVisiblePeersAsync(connection, character, snapshot.GuildId, snapshot.Name, ct).ConfigureAwait(continueOnCapturedContext: false);
			if (inventory != null)
			{
				await inventory.SyncGuildCombatBonusIfChangedAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		if (bagChanged && inventory != null)
		{
			await inventory.SendBagsAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	public async Task SyncOnlineCharacterAsync(long characterId, CancellationToken ct)
	{
		if (characterId <= 0)
		{
			return;
		}
		GameConnectionState conn = FindOnlineConnectionByCharacterId(characterId);
		if (conn != null && conn.QuestAdventure == null && conn.QuestTownId.HasValue)
		{
			long? accountId = conn.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				CharacterRecord ch = characters.Find(valueOrDefault, characterId);
				if ((object)ch != null)
				{
					pendingSyncCharacters.TryRemove(characterId, out var _);
					LoginSyncMarker orCreateValue = loginSync.GetOrCreateValue(conn);
					lock (orCreateValue)
					{
						orCreateValue.CharacterId = characterId;
						orCreateValue.Synced = true;
					}
					await RefreshGuildAppearanceAsync(conn, ch, ct).ConfigureAwait(continueOnCapturedContext: false);
					NativeGuildSnapshot snapshot = guild.ReadNativeGuildSnapshot(characterId);
					if (!(snapshot != null))
					{
						await SyncGuardianStoneAsync(conn, characterId, null, ct).ConfigureAwait(false);
						await SendAsync(conn, 0, 127, BuildN127MemberGrade(6), "GUILD-GRADE-CLEAR-N127", ct).ConfigureAwait(continueOnCapturedContext: false);
						await SendAsync(conn, 0, 283, BuildN283GuildTagSync(checked((ushort)characterId), 0L, string.Empty), "GUILD-TAG-CLEAR-N283", ct).ConfigureAwait(continueOnCapturedContext: false);
						await BroadcastGuildTagToVisiblePeersAsync(conn, ch, 0L, string.Empty, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					else
					{
						await SendGuildSilentSyncAsync(conn, ch, snapshot, ct).ConfigureAwait(continueOnCapturedContext: false);
						await BroadcastGuildTagToVisiblePeersAsync(conn, ch, snapshot.GuildId, snapshot.Name, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (inventory != null)
					{
						await inventory.SyncGuildCombatBonusIfChangedAsync(conn, ch, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					return;
				}
			}
		}
		pendingSyncCharacters[characterId] = 1;
	}

	public async Task SyncOnlineGuildAsync(long guildId, CancellationToken ct)
	{
		if (guildId <= 0)
		{
			return;
		}
		foreach (GameConnectionState conn in GetOnlineGuildMembers(guildId))
		{
			long? accountId = conn.Session.AccountId;
			if (!accountId.HasValue)
			{
				continue;
			}
			long acc = accountId.GetValueOrDefault();
			accountId = conn.Session.SelectedCharacterId;
			if (!accountId.HasValue)
			{
				continue;
			}
			long cid = accountId.GetValueOrDefault();
			NativeGuildSnapshot snap = guild.ReadNativeGuildSnapshot(cid);
			if (snap == null)
			{
				continue;
			}
			await SendAsync(conn, 0, 127, BuildN127MemberGrade(ToClientGuildGrade(snap.MyRank)), "GUILD-GRADE-N127", ct).ConfigureAwait(continueOnCapturedContext: false);
			await SendAsync(conn, 0, 70, BuildN70GuildInfo(snap, conn.Cn115ServerNo, time.GetUtcNow(), guildCatalog, 0), "GUILD-INFO-N70", ct).ConfigureAwait(continueOnCapturedContext: false);
			await SendHallSyncAsync(conn, snap, ct).ConfigureAwait(continueOnCapturedContext: false);
			if (inventory != null)
			{
				CharacterRecord characterRecord = characters.Find(acc, cid);
				if ((object)characterRecord != null)
				{
					await inventory.SyncGuildCombatBonusIfChangedAsync(conn, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
		}
	}

	public async Task HandleAsync(GameConnectionState connection, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		var owner = connection.Session.ReadIdentity();
		if (owner.Account is not long valueOrDefault || owner.Character is not long valueOrDefault2 || !connection.Session.Owns(owner))
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
		if (!(characterRecord == null))
		{
			byte[] body;
			try
			{
				body = Cn115TitleBookWire.OpenBody(connection, opcode, frame.Span);
			}
			catch (Exception ex) when ((ex is InvalidDataException || ex is InvalidOperationException) ? true : false)
			{
				log.Write(ProtocolLogLevel.Warn, "NATIVE-GUILD", $"C{opcode} decrypt failed: {ex.Message}", connection.ConnectionId);
				return;
			}
			if (!connection.Session.Owns(owner)) return;
			switch (opcode)
			{
			case 158:
				drafts[connection.ConnectionId] = new CreateDraft
				{
					CharacterId = valueOrDefault2
				};
				break;
			case 156:
				await HandleCheckNameAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 731:
				await HandleCheckPromoteMessageAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 733:
				await HandleRequestCreatePermitAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 734:
				await HandleReplyCreatePermitAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 735:
				await HandleCancelCreateAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 68:
				await HandleCreateRightAsync(connection, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 67:
			case 140:
				await HandleMemberListAsync(connection, characterRecord, opcode, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 339:
				await HandleRefreshGuildInfoAsync(connection, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 151:
				await HandleInviteAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 152:
				await HandleReplyInviteAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 125:
				await HandleMemberNamingAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 126:
				await HandleSetMemberRankAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 153:
				await HandleSecedeOrKickAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 154:
				await HandleUpdateNoticeAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 155:
				await HandleDelegateMasterAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 179:
				await HandleRenameGuildAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 224:
				await HandleWriteMemberMemoAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 247:
				await HandleGuildCargoPushAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 248:
				await HandleGuildCargoPopAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 249:
				await HandleGuildCargoMoveAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 261:
				await HandleGuildCargoAsync(connection, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 262:
				await HandleGuildCargoHistoryAsync(connection, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 265:
				await HandleUpgradeGuildCargoAsync(connection, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 303:
				await HandleDisbandGuildAsync(connection, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 347:
				ushort joinError = guild.CheckJoinEligibility(characterRecord.Id);
				await SendAsync(connection, 1, 347, joinError == 0 ? new byte[1] { 1 } : BuildErrorReply(joinError), "GUILD-CHECKJOIN-347", ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 348:
				await HandleRequestJoinGuildAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 349:
				await HandleCancelJoinGuildAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 350:
				await HandleApproveJoinGuildAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 351:
				await HandleDenyJoinGuildAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 352:
				await HandleGuildJoinListAsync(connection, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 365:
				await HandleJoinGuildInfoAsync(connection, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 732:
				await HandleModifyPromoteSettingsAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 736:
				await HandleMyCharsGuildInfoAsync(connection, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 737:
				await HandleSearchGuildForJoinAsync(connection, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 738:
				await HandleTodayAttendanceDetailAsync(connection, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 739:
				await HandleGuildMileageHistoryAsync(connection, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 740:
				await HandleChangeGradeMaskAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 741:
				await HandleChangeGradeNameAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 753:
				await HandleBuyGuildContentsAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 754:
				await HandleRecommendGuildAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 779:
				await HandleChangeGuildMarkAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 805:
				await HandleSetRepresentativeAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 826:
				await HandleSetGuildFlagAuraAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 1294:
				await SendAsync(connection, 1, 1294, new byte[5] { 1, 0, 0, 0, 0 }, "GUILD-HONGBAO-1294", ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 1299:
				await HandleRewardGuildSpecEventAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 1300:
				await HandleGuildSpecInfoAsync(connection, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 1445:
				await HandleSearchGuildListAsync(connection, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 1446:
				await HandleAccountGuildListAsync(connection, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 1447:
				await HandleAllMemberGradeAsync(connection, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 1498:
				await HandleGuildRankingInfoAsync(connection, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 1499:
				await HandleGuildRankingListAsync(connection, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 1500:
				await HandleGuildRankingDetailAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 1762:
				NativeGuildSnapshot? hall = guild.ReadNativeGuildSnapshot(characterRecord.Id);
				if (hall == null)
				{
					await SendAsync(connection, 1, 1762, BuildErrorReply(0x12), "GUILD-HALL-1762", ct);
					break;
				}
				await SendAsync(connection, 1, 1762, new byte[1] { 1 }, "GUILD-HALL-1762", ct);
				if (connection.Session.Owns(owner)) await SendHallSyncAsync(connection, hall, ct, restoreBenefits: false);
				break;
			case 1763:
				await HandleHallNpcRequestAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 1764:
				await HandleFestivalMinigameStartAsync(connection, characterRecord, body, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]), ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 1765:
				await HandleFestivalMinigameEndAsync(connection, characterRecord, body, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]), ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			case 1778:
				await HandleGuildMiniGameDanceAsync(connection, characterRecord, body, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			}
		}
	}

	private async Task HandleCheckNameAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		bool flag = Cn115GuildWire110.TryReadGuildName(body, 0, out string name) && !Cn115GuildWire110.IsNameTaken(database, name);
		if (flag)
		{
			CreateDraft createDraft = drafts.GetOrAdd(connection.ConnectionId, (long _) => new CreateDraft
			{
				CharacterId = character.Id
			});
			if (createDraft.CharacterId != character.Id)
			{
				createDraft = new CreateDraft
				{
					CharacterId = character.Id
				};
				drafts[connection.ConnectionId] = createDraft;
			}
			createDraft.GuildName = name;
			createDraft.PermitApproved = false;
		}
		await SendAsync(connection, 1, 156, Cn115GuildWire110.BuildNameCheckReply(flag), "GUILD-CHECK-156", ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleCheckPromoteMessageAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		bool flag = TryReadGbkString(body, 0, 160, out string value);
		if (flag)
		{
			CreateDraft createDraft = drafts.GetOrAdd(connection.ConnectionId, (long _) => new CreateDraft
			{
				CharacterId = character.Id
			});
			if (createDraft.CharacterId != character.Id)
			{
				createDraft = new CreateDraft
				{
					CharacterId = character.Id
				};
				drafts[connection.ConnectionId] = createDraft;
			}
			createDraft.PromoteMessage = value;
		}
		await SendAsync(connection, 1, 731, Cn115GuildWire110.BuildNameCheckReply(flag), "GUILD-CHECK-731", ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleRequestCreatePermitAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		if (body.Length < 5)
		{
			await SendAsync(connection, 1, 733, BuildErrorReply(1), "GUILD-PERMIT-733", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		if (guild.GetGuildIdForCharacter(character.Id).HasValue)
		{
			await SendAsync(connection, 1, 733, BuildErrorReply(33), "GUILD-PERMIT-733", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		byte guildType = body[0];
		TryReadGbkString(body, 1, 64, out string value);
		CreateDraft draft = drafts.GetOrAdd(connection.ConnectionId, (long _) => new CreateDraft
		{
			CharacterId = character.Id
		});
		if (draft.CharacterId != character.Id)
		{
			draft = new CreateDraft
			{
				CharacterId = character.Id
			};
			drafts[connection.ConnectionId] = draft;
		}
		if (string.IsNullOrWhiteSpace(draft.GuildName))
		{
			if (!Cn115GuildWire110.TryReadGuildName(body, 1, out string name))
			{
				await SendAsync(connection, 1, 733, BuildErrorReply(1), "GUILD-PERMIT-733", ct).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			draft.GuildName = name;
		}
		if (Cn115GuildWire110.IsNameTaken(database, draft.GuildName))
		{
			await SendAsync(connection, 1, 733, BuildErrorReply(1), "GUILD-PERMIT-733", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		draft.GuildType = guildType;
		GameConnectionState supporterConn = FindOnlinePartySupporter(connection, character.Id, value);
		if (supporterConn != null)
		{
			long? selectedCharacterId = supporterConn.Session.SelectedCharacterId;
			if (selectedCharacterId.HasValue)
			{
				long supporterCharId = selectedCharacterId.GetValueOrDefault();
				draft.PermitApproved = false;
				draft.PendingSupporterConnectionId = supporterConn.ConnectionId;
				draft.PendingSupporterConnection = supporterConn;
				pendingPermits[supporterConn.ConnectionId] = new PendingPermit(connection, character.Id, supporterCharId, time.GetUtcNow().AddMinutes(2.0));
				await SendAsync(connection, 1, 733, new byte[1] { 1 }, "GUILD-PERMIT-733", ct).ConfigureAwait(continueOnCapturedContext: false);
				await SendAsync(supporterConn, 0, 672, BuildN672AskPermit(character.Name, guildType, draft.GuildName, draft.PromoteMessage), "GUILD-PERMIT-N672", ct).ConfigureAwait(continueOnCapturedContext: false);
				log.Write(ProtocolLogLevel.Info, "NATIVE-GUILD", $"C733 party permit asked leader={character.Id} supporter={supporterCharId} name={draft.GuildName}", connection.ConnectionId);
				return;
			}
		}
		draft.PermitApproved = true;
		draft.PendingSupporterConnectionId = null;
		draft.PendingSupporterConnection = null;
		await SendAsync(connection, 1, 733, new byte[1] { 1 }, "GUILD-PERMIT-733", ct).ConfigureAwait(continueOnCapturedContext: false);
		await SendAsync(connection, 0, 673, new byte[1] { 1 }, "GUILD-PERMIT-N673", ct).ConfigureAwait(continueOnCapturedContext: false);
		log.Write(ProtocolLogLevel.Info, "NATIVE-GUILD", $"C733 solo permit approved leader={character.Id} name={draft.GuildName}", connection.ConnectionId);
	}

	private async Task HandleReplyCreatePermitAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		if (body.Length < 1 || !pendingPermits.TryRemove(connection.ConnectionId, out PendingPermit permit))
		{
			await SendAsync(connection, 1, 734, BuildErrorReply(45), "GUILD-PERMIT-734", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		if (permit.SupporterCharacterId != character.Id || permit.Expires <= time.GetUtcNow())
		{
			await SendAsync(connection, 1, 734, BuildErrorReply(45), "GUILD-PERMIT-734", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		bool accepted = body[0] == 1;
		await SendAsync(connection, 1, 734, new byte[1] { 1 }, "GUILD-PERMIT-734", ct).ConfigureAwait(continueOnCapturedContext: false);
		if (drafts.TryGetValue(permit.LeaderConnection.ConnectionId, out CreateDraft value) && value.CharacterId == permit.LeaderCharacterId)
		{
			value.PermitApproved = accepted;
			value.PendingSupporterConnectionId = null;
			value.PendingSupporterConnection = null;
		}
		if (!permit.LeaderConnection.Disconnected.IsCancellationRequested && permit.LeaderConnection.Session.SelectedCharacterId == permit.LeaderCharacterId)
		{
			byte[] cn115KeyMaterial = permit.LeaderConnection.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				await SendAsync(permit.LeaderConnection, 0, 673, new byte[1] { accepted ? ((byte)1) : ((byte)0) }, "GUILD-PERMIT-N673", ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private async Task HandleCancelCreateAsync(GameConnectionState connection, CancellationToken ct)
	{
		if (!drafts.TryRemove(connection.ConnectionId, out CreateDraft value))
		{
			return;
		}
		long? pendingSupporterConnectionId = value.PendingSupporterConnectionId;
		if (!pendingSupporterConnectionId.HasValue)
		{
			return;
		}
		long valueOrDefault = pendingSupporterConnectionId.GetValueOrDefault();
		if (!pendingPermits.TryRemove(valueOrDefault, out PendingPermit _))
		{
			return;
		}
		GameConnectionState pendingSupporterConnection = value.PendingSupporterConnection;
		if (pendingSupporterConnection != null && !pendingSupporterConnection.Disconnected.IsCancellationRequested)
		{
			byte[] cn115KeyMaterial = pendingSupporterConnection.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				await SendAsync(pendingSupporterConnection, 0, 674, new byte[1], "GUILD-PERMIT-N674", ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private async Task HandleCreateRightAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		if (!drafts.TryGetValue(connection.ConnectionId, out CreateDraft draft) || draft.CharacterId != character.Id || !draft.PermitApproved || string.IsNullOrWhiteSpace(draft.GuildName))
		{
			await SendAsync(connection, 1, 68, BuildErrorReply(45), "GUILD-CREATE-68", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		NativeGuildCreateResult result = guild.CreateNativeGuild(character.AccountId, character.Id, draft.GuildName, draft.PromoteMessage);
		if (result.Status != NativeGuildCreateStatus.Created)
		{
			await SendAsync(connection, 1, 68, BuildErrorReply(result.Status switch
			{
				NativeGuildCreateStatus.InsufficientGold => (ushort)1, 
				NativeGuildCreateStatus.NameTaken => (ushort)31, 
				NativeGuildCreateStatus.AlreadyInGuild => (ushort)33, 
				NativeGuildCreateStatus.WaitingCooldown => (ushort)104, 
				_ => (ushort)45, 
			}), "GUILD-CREATE-68", ct).ConfigureAwait(continueOnCapturedContext: false);
			log.Write(ProtocolLogLevel.Warn, "NATIVE-GUILD", $"C68 rejected actor={character.Id} name={draft.GuildName} status={result.Status}", connection.ConnectionId);
			return;
		}
		drafts.TryRemove(connection.ConnectionId, out CreateDraft _);
		NativeGuildSnapshot snapshot = guild.ReadNativeGuildSnapshot(character.Id);
		await SendAsync(connection, 1, 68, new byte[1] { 1 }, "GUILD-CREATE-68", ct).ConfigureAwait(continueOnCapturedContext: false);
		if (snapshot != null)
		{
			await SendAsync(connection, 0, 71, BuildN71GuildCreate(snapshot.GuildId, snapshot.Name), "GUILD-CREATE-N71", ct).ConfigureAwait(continueOnCapturedContext: false);
			await SendAsync(connection, 0, 283, BuildN283GuildTagSync(checked((ushort)character.Id), snapshot.GuildId, snapshot.Name), "GUILD-TAG-N283", ct).ConfigureAwait(continueOnCapturedContext: false);
			await SendAsync(connection, 0, 127, BuildN127MemberGrade(ToClientGuildGrade(snapshot.MyRank)), "GUILD-GRADE-N127", ct).ConfigureAwait(continueOnCapturedContext: false);
			await SendAsync(connection, 0, 70, BuildN70GuildInfo(snapshot, connection.Cn115ServerNo, time.GetUtcNow(), guildCatalog, 0), "GUILD-INFO-N70", ct).ConfigureAwait(continueOnCapturedContext: false);
			await SendAsync(connection, 0, 58, BuildN58GuildEnter(snapshot.GuildId, character.Id, snapshot.Name, character.Name), "GUILD-ENTER-N58", ct).ConfigureAwait(continueOnCapturedContext: false);
			await SendHallSyncAsync(connection, snapshot, ct).ConfigureAwait(continueOnCapturedContext: false);
			await RefreshGuildAppearanceAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
			await BroadcastGuildTagToVisiblePeersAsync(connection, character, snapshot.GuildId, snapshot.Name, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		if (inventory != null)
		{
			await inventory.SendGroundGoldAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
			await inventory.SyncGuildCombatBonusIfChangedAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		log.Write(ProtocolLogLevel.Info, "NATIVE-GUILD", $"C68 created guild #{result.GuildId} '{draft.GuildName}' leader={character.Id}", connection.ConnectionId);
	}

	private async Task HandleMemberListAsync(GameConnectionState connection, CharacterRecord character, ushort opcode, CancellationToken ct)
	{
		NativeGuildSnapshot snapshot = guild.ReadNativeGuildSnapshot(character.Id);
		if (snapshot == null)
		{
			await SendAsync(connection, 1, opcode, BuildErrorReply(1), $"GUILD-MEMBERS-{opcode}", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		await SendAsync(connection, 0, 127, BuildN127MemberGrade(ToClientGuildGrade(snapshot.MyRank)), "GUILD-GRADE-N127", ct).ConfigureAwait(continueOnCapturedContext: false);
		Dictionary<long, byte> onlineChannels = BuildOnlineChannelMap();
		byte[] plain = BuildMemberListReply(opcode, snapshot, connection.Cn115ServerNo, onlineChannels, time.GetUtcNow());
		await SendAsync(connection, 1, opcode, plain, $"GUILD-MEMBERS-{opcode}", ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleRefreshGuildInfoAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		NativeGuildSnapshot nativeGuildSnapshot = guild.ReadNativeGuildSnapshot(character.Id);
		if (!(nativeGuildSnapshot == null))
		{
			await SendGuildSilentSyncAsync(connection, character, nativeGuildSnapshot, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private async Task HandleAllMemberGradeAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		NativeGuildSnapshot nativeGuildSnapshot = guild.ReadNativeGuildSnapshot(character.Id);
		if (nativeGuildSnapshot == null)
		{
			await SendAsync(connection, 1, 1447, BuildErrorReply(34), "GUILD-GRADE-1447", ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		else
		{
			await SendAsync(connection, 1, 1447, BuildS1447MemberGradeList(nativeGuildSnapshot, connection.Cn115ServerNo), "GUILD-GRADE-1447", ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private async Task HandleTodayAttendanceDetailAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		long? guildIdForCharacter = guild.GetGuildIdForCharacter(character.Id);
		if (!guildIdForCharacter.HasValue)
		{
			await SendAsync(connection, 1, 738, new byte[3] { 1, 0, 0 }, "GUILD-ATTEND-738", ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		else
		{
			List<string> names = guild.ReadTodayAttendanceNames(guildIdForCharacter.Value);
			await SendAsync(connection, 1, 738, BuildS738AttendanceDetail(names), "GUILD-ATTEND-738", ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private async Task HandleHallNpcRequestAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		if (body.Length < 13)
		{
			await SendAsync(connection, 1, 1763, BuildS1763Reply(0u, 1u), "GUILD-HALL-1763", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		int num = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(1, 4));
		int npcId = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5, 4)));
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(9, 4));
		NativeGuildNpcState updatedNpc;
		switch (num)
		{
		case 1:
		{
			NativeGuildSnapshot nativeGuildSnapshot3 = guild.ReadNativeGuildSnapshot(character.Id);
			if (nativeGuildSnapshot3 == null || !guildCatalog.Npcs.TryGetValue(npcId, out PvfGuildNpcDef value2))
			{
				await SendAsync(connection, 1, 1763, BuildS1763Reply(1u, 14u), "GUILD-HALL-1763", ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			}
			NativeGuildNpcState nativeGuildNpcState = nativeGuildSnapshot3.Npcs?.FirstOrDefault((NativeGuildNpcState n) => n.NpcId == npcId) ?? new NativeGuildNpcState(npcId, 1, 0L, 0L);
			int currentGuildLevel = guildCatalog.ResolveGuildLevel(nativeGuildSnapshot3.HallRank, nativeGuildSnapshot3.Exp);
			if (!value2.Levels.TryGetValue(nativeGuildNpcState.Level, out PvfGuildNpcLevelDef value3) || nativeGuildNpcState.Level >= value2.MaxLevel)
			{
				await SendAsync(connection, 1, 1763, BuildS1763Reply(1u, 14u), "GUILD-HALL-1763", ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			}
			NativeGuildOpResult res = guild.UpgradeNativeHallNpc(character.Id, npcId, value2.MaxLevel, value3.RequiredGrade, value3.RequiredLevel, currentGuildLevel, value3.FundsCost, value3.CrystalCost, value3.DurationSeconds, out updatedNpc);
			if (!res.Success)
			{
				uint upgradeErrorCode = res.ErrorCode switch
				{
					4 => 18u, // 已有公会剧情角色正在进行升级。同一时间只能升级一个公会剧情角色。
					5 => (npcId == 400001060) ? 22u : 14u, // 22: 公会经验值达到最大值后，即可升级守护石; 14: 未满足升级条件，无法升级。
					_ => 14u, // 未满足升级条件，无法升级。
				};
				await SendAsync(connection, 1, 1763, BuildS1763Reply(1u, upgradeErrorCode), "GUILD-HALL-1763", ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			else
			{
				await SendAsync(connection, 1, 1763, BuildS1763Reply(1u, 0u), "GUILD-HALL-1763", ct).ConfigureAwait(continueOnCapturedContext: false);
				await BroadcastGuildHallNpcAndInfoAsync(res.GuildId, updatedNpc, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			break;
		}
		case 2:
		{
			int days = Math.Clamp((int)num2, 1, 90);
			NativeGuildSnapshot nativeGuildSnapshot5 = guild.ReadNativeGuildSnapshot(character.Id);
			bool flag = nativeGuildSnapshot5 == null;
			if (!flag)
			{
				bool flag2 = ((npcId < 400001064 || npcId > 400001067) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				await SendAsync(connection, 1, 1763, BuildS1763Reply(2u, 95u), "GUILD-HALL-1763", ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			}
			NativeGuildNpcState nativeGuildNpcState2 = nativeGuildSnapshot5.Npcs?.FirstOrDefault((NativeGuildNpcState n) => n.NpcId == npcId) ?? new NativeGuildNpcState(npcId, 1, 0L, 0L);
			int fundsCost = guildCatalog.ResolveContractCost(nativeGuildNpcState2.Level, days);
			NativeGuildOpResult res = guild.ExtendNativeHallNpcContract(character.Id, npcId, days, fundsCost, out updatedNpc);
			if (!res.Success)
			{
				await SendAsync(connection, 1, 1763, BuildS1763Reply(2u, 95u), "GUILD-HALL-1763", ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			}
			await SendAsync(connection, 1, 1763, BuildS1763Reply(2u, 0u), "GUILD-HALL-1763", ct).ConfigureAwait(continueOnCapturedContext: false);
			await BroadcastGuildHallNpcAndInfoAsync(res.GuildId, updatedNpc, ct, npcId == 400001064).ConfigureAwait(continueOnCapturedContext: false);
			break;
		}
		case 3:
		{
			int num6 = checked((int)num2);
			if (num6 < 5001 || num6 > 5016)
			{
				await HandleActivateOrCraftBenefitAsync(connection, character, 3, npcId, num6, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			}
			int slotIndex = num6 - 5001;
			guildCatalog.Benefits.TryGetValue(num6, out PvfGuildBenefitDef value4);
			int coinCost = ((value4 != null && string.Equals(value4.CostType, "member coins", StringComparison.OrdinalIgnoreCase)) ? value4.CostAmount : 0);
			int goldCost = ((value4 != null && string.Equals(value4.SecondCostType, "gold", StringComparison.OrdinalIgnoreCase)) ? value4.SecondCostAmount : 0);
			NativeGuildOpResult res = guild.UnlockTrainerBuffSlot(character.Id, slotIndex, coinCost, goldCost);
			if (!res.Success)
			{
				await SendAsync(connection, 1, 1763, BuildS1763Reply(3u, res.ErrorCode switch
				{
					2 => 10u, 
					3 => 21u, 
					_ => 17u, 
				}), "GUILD-HALL-1763", ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			}
			await SendAsync(connection, 1, 1763, BuildS1763Reply(3u, 0u), "GUILD-HALL-1763", ct).ConfigureAwait(continueOnCapturedContext: false);
			NativeGuildSnapshot nativeGuildSnapshot4 = guild.ReadNativeGuildSnapshot(character.Id);
			if (nativeGuildSnapshot4 != null)
			{
				await SendAsync(connection, 0, 1814, BuildN1814TrainerBuffs(nativeGuildSnapshot4.TrainerBuffStates), "GUILD-TRAINER-N1814", ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			if (res.BagOrGoldChanged && inventory != null)
			{
				await inventory.SendGroundGoldAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
				await inventory.SendBagsAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			if (inventory != null)
			{
				await inventory.SyncGuildCombatBonusIfChangedAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			break;
		}
		case 4:
		{
			int benefitId = checked((int)num2);
			await HandleActivateOrCraftBenefitAsync(connection, character, 4, npcId, benefitId, ct).ConfigureAwait(continueOnCapturedContext: false);
			break;
		}
		case 5:
		{
			int num5 = checked((int)num2);
			bool isCommon = guildCatalog.Benefits.TryGetValue(num5, out PvfGuildBenefitDef value) && value.IsCommon;
			NativeGuildOpResult res = guild.DeactivateNativeHallBenefit(character.Id, num5);
			await SendAsync(connection, 1, 1763, BuildS1763Reply(5u, (!res.Success) ? 1u : 0u), "GUILD-HALL-1763", ct).ConfigureAwait(continueOnCapturedContext: false);
			if (!res.Success)
			{
				break;
			}
			if (isCommon)
			{
				await BroadcastGuildBenefitsToOnlineMembersAsync(res.GuildId, ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			}
			NativeGuildSnapshot nativeGuildSnapshot2 = guild.ReadNativeGuildSnapshot(character.Id);
			if (nativeGuildSnapshot2 != null)
			{
				await SendAsync(connection, 0, 1813, BuildN1813AllBenefits(nativeGuildSnapshot2.GuildBenefits, nativeGuildSnapshot2.PersonalBenefits), "GUILD-BENEFIT-N1813", ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			break;
		}
		case 6:
		{
			List<int> list = new List<int>(4);
			int num3 = Math.Min(12, Math.Max(0, (body.Length - 9) / 4));
			for (int i = 0; i < num3; i++)
			{
				uint num4 = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(9 + i * 4, 4));
				if (num4 >= 5001 && num4 <= 5016)
				{
					list.Add((int)(num4 - 5001));
				}
			}
			NativeGuildOpResult res = guild.SaveTrainerBuffSelection(character.Id, list);
			await SendAsync(connection, 1, 1763, BuildS1763Reply(6u, (!res.Success) ? 1u : 0u), "GUILD-HALL-1763", ct).ConfigureAwait(continueOnCapturedContext: false);
			if (res.Success)
			{
				NativeGuildSnapshot nativeGuildSnapshot = guild.ReadNativeGuildSnapshot(character.Id);
				if (nativeGuildSnapshot != null)
				{
					await SendAsync(connection, 0, 1814, BuildN1814TrainerBuffs(nativeGuildSnapshot.TrainerBuffStates), "GUILD-TRAINER-N1814", ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				if (inventory != null)
				{
					await inventory.SyncGuildCombatBonusIfChangedAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
			break;
		}
		default:
			await SendAsync(connection, 1, 1763, BuildS1763Reply((uint)num, 1u), "GUILD-HALL-1763", ct).ConfigureAwait(continueOnCapturedContext: false);
			break;
		}
	}

	private async Task HandleActivateOrCraftBenefitAsync(GameConnectionState connection, CharacterRecord character, int reqType, int packetNpcId, int benefitId, CancellationToken ct)
	{
		if (!guildCatalog.Benefits.TryGetValue(benefitId, out PvfGuildBenefitDef def))
		{
			await SendAsync(connection, 1, 1763, BuildS1763Reply((uint)reqType, 17u), "GUILD-HALL-1763", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		int npcId = ((packetNpcId >= 400001060 && packetNpcId <= 400001067) ? packetNpcId : def.NpcId);
		int fundsCost = (string.Equals(def.CostType, "public funds", StringComparison.OrdinalIgnoreCase) ? def.CostAmount : 0);
		int num = (string.Equals(def.CostType, "member coins", StringComparison.OrdinalIgnoreCase) ? def.CostAmount : 0);
		int num2 = (string.Equals(def.SecondCostType, "gold", StringComparison.OrdinalIgnoreCase) ? def.SecondCostAmount : 0);
		if (string.Equals(def.CostType, "gold", StringComparison.OrdinalIgnoreCase))
		{
			num2 += def.CostAmount;
		}
		if (string.Equals(def.SecondCostType, "member coins", StringComparison.OrdinalIgnoreCase))
		{
			num += def.SecondCostAmount;
		}
		int crystalGrant = (string.Equals(def.BenefitType, "pure will crystal craft", StringComparison.OrdinalIgnoreCase) ? Math.Max(1, def.Param2) : 0);
		GuildItemDeliveryPlan? craftedPlan = (string.Equals(def.BenefitType, "crafting item", StringComparison.OrdinalIgnoreCase) && def.Param1 > 0 && def.Param2 > 0)
			? BuildGuildItemDeliveryPlan(character, (uint)def.Param1, (uint)def.Param2, $"guild-alch-{benefitId}-{time.GetUtcNow().ToUnixTimeSeconds()}", "公会炼金")
			: null;
		NativeGuildOpResult res = guild.ActivateNativeHallBenefit(character.Id, benefitId, npcId, def.RequiredNpcLevel, def.IsCommon, fundsCost, num, num2, def.DurationMinutes, crystalGrant, out NativeGuildBenefitState updatedBenefit, craftedPlan);
		if (!res.Success)
		{
			uint resultCode;
			if (reqType != 4)
			{
				resultCode = ((res.ErrorCode == 2) ? 10u : 21u);
			}
			else
			{
				resultCode = res.ErrorCode switch
				{
					2 => 17u, // 相关材料或金币不足，无法进行生产
					4 => 23u, // 升级过程中，无法进行生产。
					_ => 14u, // 剧情角色等级过低，无法进行生产。
				};
			}
			await SendAsync(connection, 1, 1763, BuildS1763Reply((uint)reqType, resultCode), "GUILD-HALL-1763", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		if (craftedPlan != null)
		{
			connection.MailPollAt = 0;
		}
		bool craftedDelivered = craftedPlan != null && res.BagOrGoldChanged;
		await SendAsync(connection, 1, 1763, BuildS1763Reply((uint)reqType, 0u), "GUILD-HALL-1763", ct).ConfigureAwait(continueOnCapturedContext: false);
		byte[] plain = BuildN1812BenefitInfo(updatedBenefit);
		if (def.IsCommon)
		{
			await BroadcastGuildPacketToOnlineMembersAsync(res.GuildId, 0, 1812, plain, "GUILD-BENEFIT-N1812", ct).ConfigureAwait(continueOnCapturedContext: false);
			await BroadcastGuildBenefitsToOnlineMembersAsync(res.GuildId, ct).ConfigureAwait(continueOnCapturedContext: false);
			if (fundsCost > 0 || crystalGrant > 0)
			{
				await BroadcastGuildInfoToOnlineMembersAsync(res.GuildId, ct, syncCombat: false, 0).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		else
		{
			await SendAsync(connection, 0, 1812, plain, "GUILD-BENEFIT-N1812", ct).ConfigureAwait(continueOnCapturedContext: false);
			NativeGuildSnapshot nativeGuildSnapshot = guild.ReadNativeGuildSnapshot(character.Id);
			if (nativeGuildSnapshot != null)
			{
				await SendAsync(connection, 0, 1813, BuildN1813AllBenefits(nativeGuildSnapshot.GuildBenefits, nativeGuildSnapshot.PersonalBenefits), "GUILD-BENEFIT-N1813", ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		if ((res.BagOrGoldChanged | craftedDelivered) && inventory != null)
		{
			await inventory.SendGroundGoldAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
			await inventory.SendBagsAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private async Task HandleBuyGuildContentsAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		if (body.Length < 4)
		{
			await SendAsync(connection, 1, 753, BuildErrorReply(36), "GUILD-BUY-753", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		int contentId = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(0, 4)));
		if (!guildCatalog.Contents.TryGetValue(contentId, out PvfGuildContentDef def))
		{
			await SendAsync(connection, 1, 753, BuildErrorReply(36), "GUILD-BUY-753", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		GuildItemDeliveryPlan? contentItemPlan = (def.Kind == 10 && def.ItemId > 0)
			? BuildGuildItemDeliveryPlan(character, (uint)def.ItemId, 1u, $"guild-content-{contentId}-{time.GetUtcNow().ToUnixTimeSeconds()}", "公会商店")
			: null;
		NativeGuildOpResult res = guild.BuyNativeGuildContent(character.Id, def.Kind, def.Value, def.Days, def.Cost, def.CurrencyType, contentItemPlan);
		if (!res.Success)
		{
			await SendAsync(connection, 1, 753, BuildErrorReply(res.ErrorCode), "GUILD-BUY-753", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		if (contentItemPlan != null)
		{
			connection.MailPollAt = 0;
		}
		bool itemDelivered = contentItemPlan != null && res.BagOrGoldChanged;
		byte[] array = new byte[6] { 1, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2, 4), (uint)contentId);
		await SendAsync(connection, 1, 753, array, "GUILD-BUY-753", ct).ConfigureAwait(continueOnCapturedContext: false);
		if ((res.BagOrGoldChanged | itemDelivered) && inventory != null)
		{
			await inventory.SendBagsAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		long guildId = res.GuildId;
		int kind = def.Kind;
		bool syncCombat = ((kind == 3 || kind == 5) ? true : false);
		await BroadcastGuildInfoToOnlineMembersAsync(guildId, ct, syncCombat, 0).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleGuildRankingInfoAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		long? guildId = guild.GetGuildIdForCharacter(character.Id);
		if (!guildId.HasValue)
		{
			await SendAsync(connection, 1, 1498, BuildErrorReply(34), "GUILD-RANK-1498", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		NativeGuildRankingSummary summary = guild.ComputeAllGuildRankings().FirstOrDefault((NativeGuildRankingSummary r) => r.GuildId == guildId.Value);
		await SendAsync(connection, 1, 1498, BuildS1498GuildRankingInfo(guildId.Value, summary), "GUILD-RANK-1498", ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleGuildRankingListAsync(GameConnectionState connection, byte[] body, CancellationToken ct)
	{
		byte searchType = (byte)((body.Length < 1) ? 1 : body[0]);
		ushort page = (ushort)((body.Length < 4) ? 1 : Math.Max((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2, 2))));
		List<NativeGuildRankingSummary> all = guild.ComputeAllGuildRankings();
		await SendAsync(connection, 1, 1499, BuildS1499GuildRankingList(searchType, page, all), "GUILD-RANK-1499", ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleGuildRankingDetailAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		long? guildIdForCharacter = guild.GetGuildIdForCharacter(character.Id);
		List<NativeGuildRankingSummary> source = guild.ComputeAllGuildRankings();
		long targetGuildId = ((body.Length >= 4) ? BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(0, 4)) : guildIdForCharacter.GetValueOrDefault());
		NativeGuildRankingSummary summary = source.FirstOrDefault((NativeGuildRankingSummary r) => r.GuildId == targetGuildId);
		await SendAsync(connection, 1, 1500, BuildS1500RankingDetail(summary), "GUILD-RANK-1500", ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleInviteAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		if (body.Length < 5 || !TryReadGbkString(body, 1, 48, out string value))
		{
			await SendAsync(connection, 1, 151, BuildErrorReply(3), "GUILD-INVITE-151", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		NativeGuildSnapshot snapshot = guild.ReadNativeGuildSnapshot(character.Id);
		if (snapshot == null || snapshot.MyRank > 2)
		{
			await SendAsync(connection, 1, 151, BuildErrorReply(39), "GUILD-INVITE-151", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		GameConnectionState targetConn = FindOnlineCharacterByName(connection, value, out CharacterRecord targetChar);
		if (targetConn == null || targetChar == null || targetChar.Id == character.Id)
		{
			await SendAsync(connection, 1, 151, BuildErrorReply(3), "GUILD-INVITE-151", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		if (guild.GetGuildIdForCharacter(targetChar.Id).HasValue)
		{
			await SendAsync(connection, 1, 151, BuildErrorReply(34), "GUILD-INVITE-151", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		pendingInvites[targetConn.ConnectionId] = new PendingGuildInvite(connection, character.Id, character.Name, snapshot.GuildId, snapshot.Name, targetChar.Id, time.GetUtcNow().AddMinutes(2.0));
		await SendAsync(connection, 1, 151, new byte[1] { 1 }, "GUILD-INVITE-151", ct).ConfigureAwait(continueOnCapturedContext: false);
		await SendAsync(targetConn, 0, 147, BuildN147GuildInvite(snapshot, character.Name), "GUILD-INVITE-N147", ct).ConfigureAwait(continueOnCapturedContext: false);
		log.Write(ProtocolLogLevel.Info, "NATIVE-GUILD", $"C151 inviter={character.Id} target={targetChar.Id} guild=#{snapshot.GuildId}", connection.ConnectionId);
	}

	private async Task HandleReplyInviteAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		if (body.Length < 1 || !pendingInvites.TryRemove(connection.ConnectionId, out PendingGuildInvite invite) || invite.TargetCharacterId != character.Id || invite.Expires <= time.GetUtcNow())
		{
			await SendAsync(connection, 1, 152, BuildErrorReply(45), "GUILD-INVITE-152", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		if (body[0] != 1)
		{
			await SendAsync(connection, 1, 152, new byte[1] { 1 }, "GUILD-INVITE-152", ct).ConfigureAwait(continueOnCapturedContext: false);
			if (!invite.InviterConnection.Disconnected.IsCancellationRequested)
			{
				byte[] cn115KeyMaterial = invite.InviterConnection.Cn115KeyMaterial;
				if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
				{
					await SendAsync(invite.InviterConnection, 0, 148, BuildN148InviteReply(accepted: false, character.Name), "GUILD-INVITE-N148", ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
			return;
		}
		NativeGuildJoinStatus nativeGuildJoinStatus = guild.JoinNativeGuild(invite.GuildId, character.Id);
		if (nativeGuildJoinStatus != NativeGuildJoinStatus.Joined)
		{
			await SendAsync(connection, 1, 152, BuildErrorReply(nativeGuildJoinStatus switch
			{
				NativeGuildJoinStatus.AlreadyInGuild => (ushort)34, 
				NativeGuildJoinStatus.WaitingCooldown => (ushort)104, 
				_ => (ushort)45, 
			}), "GUILD-INVITE-152", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		await SendAsync(connection, 1, 152, new byte[1] { 1 }, "GUILD-INVITE-152", ct).ConfigureAwait(continueOnCapturedContext: false);
		if (!invite.InviterConnection.Disconnected.IsCancellationRequested)
		{
			byte[] cn115KeyMaterial = invite.InviterConnection.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				await SendAsync(invite.InviterConnection, 0, 148, BuildN148InviteReply(accepted: true, character.Name), "GUILD-INVITE-N148", ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		await NotifyMemberJoinedAsync(connection, character, invite.GuildId, ct).ConfigureAwait(continueOnCapturedContext: false);
		log.Write(ProtocolLogLevel.Info, "NATIVE-GUILD", $"C152 joined guild #{invite.GuildId} member={character.Id}", connection.ConnectionId);
	}

	private async Task HandleUpdateNoticeAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		int offset = 0;
		if (!TryReadGbkStringAllowEmpty(body, ref offset, 512, out string notice))
		{
			await SendAsync(connection, 1, 154, BuildErrorReply(7), "GUILD-NOTICE-154", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		NativeGuildOpResult res = guild.UpdateGuildNotice(character.Id, notice);
		if (!res.Success)
		{
			await SendAsync(connection, 1, 154, BuildErrorReply(res.ErrorCode), "GUILD-NOTICE-154", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		await SendAsync(connection, 1, 154, new byte[1] { 1 }, "GUILD-NOTICE-154", ct).ConfigureAwait(continueOnCapturedContext: false);
		await BroadcastGuildPacketToOnlineMembersAsync(res.GuildId, 0, 141, BuildN141GuildNotice(notice), "GUILD-NOTICE-N141", ct).ConfigureAwait(continueOnCapturedContext: false);
		await BroadcastGuildInfoToOnlineMembersAsync(res.GuildId, ct, syncCombat: false, 0).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleModifyPromoteSettingsAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		if (body.Length < 8)
		{
			await SendAsync(connection, 1, 732, BuildErrorReply(7), "GUILD-SETTINGS-732", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		uint changeMask = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(0, 4));
		int offset = 4;
		if (!TryReadGbkStringAllowEmpty(body, ref offset, 512, out string value) || body.Length < offset + 6)
		{
			await SendAsync(connection, 1, 732, BuildErrorReply(7), "GUILD-SETTINGS-732", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		bool autoJoin = body[offset] != 0;
		uint tagsMask = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset + 1, 4));
		byte joinType = body[offset + 5];
		NativeGuildOpResult res = guild.UpdateGuildSettings(character.Id, changeMask, value, autoJoin, tagsMask, joinType);
		if (!res.Success)
		{
			await SendAsync(connection, 1, 732, BuildErrorReply(res.ErrorCode), "GUILD-SETTINGS-732", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		await SendAsync(connection, 1, 732, new byte[1] { 1 }, "GUILD-SETTINGS-732", ct).ConfigureAwait(continueOnCapturedContext: false);
		await BroadcastGuildInfoToOnlineMembersAsync(res.GuildId, ct, syncCombat: false, 0).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleChangeGradeMaskAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		if (body.Length < 5)
		{
			await SendAsync(connection, 1, 740, BuildErrorReply(36), "GUILD-MASK-740", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		int clientGradeIndex = body[0];
		uint permMask = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1, 4));
		NativeGuildOpResult res = guild.UpdateGuildRankMask(character.Id, clientGradeIndex, permMask);
		if (!res.Success)
		{
			await SendAsync(connection, 1, 740, BuildErrorReply(res.ErrorCode), "GUILD-MASK-740", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		await SendAsync(connection, 1, 740, new byte[1] { 1 }, "GUILD-MASK-740", ct).ConfigureAwait(continueOnCapturedContext: false);
		await BroadcastGuildInfoToOnlineMembersAsync(res.GuildId, ct, syncCombat: false, 0).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleChangeGradeNameAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		if (body.Length < 5 || !TryReadGbkString(body, 1, 48, out string value))
		{
			await SendAsync(connection, 1, 741, BuildErrorReply(159), "GUILD-RANKNAME-741", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		int clientGradeIndex = body[0];
		NativeGuildOpResult res = guild.UpdateGuildRankName(character.Id, clientGradeIndex, value);
		if (!res.Success)
		{
			await SendAsync(connection, 1, 741, BuildErrorReply(res.ErrorCode), "GUILD-RANKNAME-741", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		await SendAsync(connection, 1, 741, new byte[1] { 1 }, "GUILD-RANKNAME-741", ct).ConfigureAwait(continueOnCapturedContext: false);
		await BroadcastGuildInfoToOnlineMembersAsync(res.GuildId, ct, syncCombat: false, 0).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleSetMemberRankAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		if (body.Length < 6)
		{
			await SendAsync(connection, 1, 126, BuildErrorReply(36), "GUILD-RANK-126", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		int offset = 1;
		if (!TryReadGbkStringAllowEmpty(body, ref offset, 48, out string value) || string.IsNullOrWhiteSpace(value) || body.Length < offset + 1)
		{
			await SendAsync(connection, 1, 126, BuildErrorReply(36), "GUILD-RANK-126", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		byte newClientRank = (byte)Math.Clamp((int)body[offset], 2, 5);
		NativeGuildOpResult res = guild.ChangeMemberRank(character.Id, value, newClientRank);
		if (!res.Success)
		{
			await SendAsync(connection, 1, 126, BuildErrorReply(res.ErrorCode), "GUILD-RANK-126", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		await SendAsync(connection, 1, 126, new byte[1] { 1 }, "GUILD-RANK-126", ct).ConfigureAwait(continueOnCapturedContext: false);
		GameConnectionState targetConn = FindOnlineConnectionByCharacterId(res.TargetCharacterId);
		if (targetConn != null)
		{
			await SendAsync(targetConn, 0, 127, BuildN127MemberGrade(newClientRank), "GUILD-GRADE-N127", ct).ConfigureAwait(continueOnCapturedContext: false);
			await SendAsync(targetConn, 0, 140, new byte[1] { newClientRank }, "GUILD-RANK-N140", ct).ConfigureAwait(continueOnCapturedContext: false);
			long? accountId = targetConn.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				CharacterRecord characterRecord = characters.Find(valueOrDefault, res.TargetCharacterId);
				if ((object)characterRecord != null)
				{
					await RefreshGuildAppearanceAsync(targetConn, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
		}
		await BroadcastGuildInfoToOnlineMembersAsync(res.GuildId, ct, syncCombat: false, 0).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleMemberNamingAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		int offset = 0;
		if (!TryReadGbkStringAllowEmpty(body, ref offset, 48, out string value) || !TryReadGbkStringAllowEmpty(body, ref offset, 48, out string value2))
		{
			await SendAsync(connection, 1, 125, BuildErrorReply(36), "GUILD-TITLE-125", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		NativeGuildOpResult res = guild.SetMemberTitle(character.Id, value, value2);
		if (!res.Success)
		{
			await SendAsync(connection, 1, 125, BuildErrorReply(res.ErrorCode), "GUILD-TITLE-125", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		await SendAsync(connection, 1, 125, new byte[1] { 1 }, "GUILD-TITLE-125", ct).ConfigureAwait(continueOnCapturedContext: false);
		await BroadcastGuildInfoToOnlineMembersAsync(res.GuildId, ct, syncCombat: false, 0).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleWriteMemberMemoAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		int offset = 0;
		if (!TryReadGbkStringAllowEmpty(body, ref offset, 80, out string memo))
		{
			await SendAsync(connection, 1, 224, BuildErrorReply(7), "GUILD-MEMO-224", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		NativeGuildOpResult res = guild.WriteMemberMemo(character.Id, memo);
		if (!res.Success)
		{
			await SendAsync(connection, 1, 224, BuildErrorReply(res.ErrorCode), "GUILD-MEMO-224", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		await SendAsync(connection, 1, 224, new byte[1] { 1 }, "GUILD-MEMO-224", ct).ConfigureAwait(continueOnCapturedContext: false);
		await BroadcastGuildPacketToOnlineMembersAsync(res.GuildId, 0, 197, BuildN197MemberMemo(character.Name, memo), "GUILD-MEMO-N197", ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleSetRepresentativeAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		int offset = 1;
		TryReadGbkStringAllowEmpty(body, ref offset, 48, out string value);
		NativeGuildOpResult nativeGuildOpResult = guild.SetRepresentative(character.AccountId, character.Id, value);
		if (!nativeGuildOpResult.Success)
		{
			await SendAsync(connection, 1, 805, BuildErrorReply(nativeGuildOpResult.ErrorCode), "GUILD-REP-805", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		await SendAsync(connection, 1, 805, new byte[1] { 1 }, "GUILD-REP-805", ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleSecedeOrKickAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		int offset = 1;
		TryReadGbkStringAllowEmpty(body, ref offset, 48, out string value);
		NativeGuildLeaveResult res = guild.LeaveOrKickMember(character.Id, value);
		if (!res.Success)
		{
			await SendAsync(connection, 1, 153, BuildErrorReply(res.ErrorCode), "GUILD-SECEDE-153", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		byte actionType = (byte)(res.IsSelfLeave ? 1 : 2);
		await SendAsync(connection, 1, 153, BuildS153SecedeReply(actionType, res.GuildName, res.TargetName, connection.Cn115ServerNo), "GUILD-SECEDE-153", ct).ConfigureAwait(continueOnCapturedContext: false);
		GameConnectionState targetConn = ((res.TargetCharacterId == character.Id) ? connection : FindOnlineConnectionByCharacterId(res.TargetCharacterId));
		if (targetConn != null)
		{
			long? accountId = targetConn.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				CharacterRecord targetChar = characters.Find(valueOrDefault, res.TargetCharacterId);
				await SyncGuardianStoneAsync(targetConn, res.TargetCharacterId, null, ct).ConfigureAwait(false);
				await SendAsync(targetConn, 0, 127, BuildN127MemberGrade(6), "GUILD-GRADE-CLEAR-N127", ct).ConfigureAwait(continueOnCapturedContext: false);
				await SendAsync(targetConn, 0, 151, Array.Empty<byte>(), "GUILD-EXPEL-N151", ct).ConfigureAwait(continueOnCapturedContext: false);
				await SendAsync(targetConn, 0, 283, BuildN283GuildTagSync(checked((ushort)res.TargetCharacterId), 0L, string.Empty), "GUILD-TAG-CLEAR-N283", ct).ConfigureAwait(continueOnCapturedContext: false);
				if (targetChar != null)
				{
					await RefreshGuildAppearanceAsync(targetConn, targetChar, ct).ConfigureAwait(continueOnCapturedContext: false);
					await BroadcastGuildTagToVisiblePeersAsync(targetConn, targetChar, 0L, string.Empty, ct).ConfigureAwait(continueOnCapturedContext: false);
					if (inventory != null)
					{
						await inventory.SyncGuildCombatBonusIfChangedAsync(targetConn, targetChar, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
				}
			}
		}
		byte[] plain = BuildN59GuildSecede(res.GuildId, res.TargetCharacterId, actionType, res.GuildName, res.TargetName);
		await BroadcastGuildPacketToOnlineMembersAsync(res.GuildId, 0, 59, plain, "GUILD-SECEDE-N59", ct).ConfigureAwait(continueOnCapturedContext: false);
		await BroadcastGuildInfoToOnlineMembersAsync(res.GuildId, ct, syncCombat: false, 0).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleDelegateMasterAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		int offset = 1;
		if (!TryReadGbkStringAllowEmpty(body, ref offset, 48, out string value) || string.IsNullOrWhiteSpace(value))
		{
			await SendAsync(connection, 1, 155, BuildErrorReply(86), "GUILD-DELEGATE-155", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		NativeGuildOpResult res = guild.DelegateMaster(character.Id, value);
		if (!res.Success)
		{
			await SendAsync(connection, 1, 155, BuildErrorReply(res.ErrorCode), "GUILD-DELEGATE-155", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		await SendAsync(connection, 1, 155, new byte[1] { 1 }, "GUILD-DELEGATE-155", ct).ConfigureAwait(continueOnCapturedContext: false);
		await SendAsync(connection, 0, 127, BuildN127MemberGrade(2), "GUILD-GRADE-N127", ct).ConfigureAwait(continueOnCapturedContext: false);
		await RefreshGuildAppearanceAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
		GameConnectionState newLeaderConn = FindOnlineConnectionByCharacterId(res.TargetCharacterId);
		if (newLeaderConn != null)
		{
			await SendAsync(newLeaderConn, 0, 127, BuildN127MemberGrade(1), "GUILD-GRADE-N127", ct).ConfigureAwait(continueOnCapturedContext: false);
			long? accountId = newLeaderConn.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				CharacterRecord characterRecord = characters.Find(valueOrDefault, res.TargetCharacterId);
				if ((object)characterRecord != null)
				{
					await RefreshGuildAppearanceAsync(newLeaderConn, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
		}
		await BroadcastGuildPacketToOnlineMembersAsync(res.GuildId, 0, 149, BuildN149MasterDelegate(res.TargetName), "GUILD-DELEGATE-N149", ct).ConfigureAwait(continueOnCapturedContext: false);
		await BroadcastGuildInfoToOnlineMembersAsync(res.GuildId, ct, syncCombat: false, 0).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleDisbandGuildAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		NativeGuildOpResult nativeGuildOpResult = guild.DisbandGuild(character.Id, out List<long> formerMembers);
		if (!nativeGuildOpResult.Success)
		{
			await SendAsync(connection, 1, 303, BuildErrorReply(nativeGuildOpResult.ErrorCode), "GUILD-DISBAND-303", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		await SendAsync(connection, 1, 303, new byte[1] { 1 }, "GUILD-DISBAND-303", ct).ConfigureAwait(continueOnCapturedContext: false);
		HashSet<long> hashSet = formerMembers.ToHashSet();
		if (!hashSet.Contains(character.Id))
		{
			hashSet.Add(character.Id);
		}
		foreach (long memberId in hashSet)
		{
			GameConnectionState memberConn = ((memberId == character.Id) ? connection : FindOnlineConnectionByCharacterId(memberId));
			if (memberConn == null || memberConn.Disconnected.IsCancellationRequested)
			{
				continue;
			}
			byte[] cn115KeyMaterial = memberConn.Cn115KeyMaterial;
			if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
			{
				continue;
			}
			ushort actorId = checked((ushort)memberId);
			await SyncGuardianStoneAsync(memberConn, memberId, null, ct).ConfigureAwait(false);
			await SendAsync(memberConn, 0, 127, BuildN127MemberGrade(6), "GUILD-GRADE-CLEAR-N127", ct).ConfigureAwait(continueOnCapturedContext: false);
			await SendAsync(memberConn, 0, 289, BuildN289GuildDisbanded(actorId), "GUILD-DISBAND-N289", ct).ConfigureAwait(continueOnCapturedContext: false);
			await SendAsync(memberConn, 0, 283, BuildN283GuildTagSync(actorId, 0L, string.Empty), "GUILD-TAG-CLEAR-N283", ct).ConfigureAwait(continueOnCapturedContext: false);
			long? accountId = memberConn.Session.AccountId;
			if (!accountId.HasValue)
			{
				continue;
			}
			long valueOrDefault = accountId.GetValueOrDefault();
			CharacterRecord ch = characters.Find(valueOrDefault, memberId);
			if ((object)ch != null)
			{
				await RefreshGuildAppearanceAsync(memberConn, ch, ct).ConfigureAwait(continueOnCapturedContext: false);
				await BroadcastGuildTagToVisiblePeersAsync(memberConn, ch, 0L, string.Empty, ct).ConfigureAwait(continueOnCapturedContext: false);
				if (inventory != null)
				{
					await inventory.SyncGuildCombatBonusIfChangedAsync(memberConn, ch, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
		}
	}

	private async Task HandleRenameGuildAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		if (body.Length < 7 || !TryReadGbkString(body, 3, 48, out string value))
		{
			await SendAsync(connection, 1, 179, BuildErrorReply(106), "GUILD-RENAME-179", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		NativeGuildOpResult res = guild.RenameGuild(character.Id, value);
		if (!res.Success)
		{
			await SendAsync(connection, 1, 179, BuildErrorReply(res.ErrorCode), "GUILD-RENAME-179", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		await SendAsync(connection, 1, 179, new byte[1] { 1 }, "GUILD-RENAME-179", ct).ConfigureAwait(continueOnCapturedContext: false);
		await BroadcastGuildPacketToOnlineMembersAsync(res.GuildId, 0, 218, BuildN218GuildRenamed(res.TargetName), "GUILD-RENAME-N218", ct).ConfigureAwait(continueOnCapturedContext: false);
		foreach (GameConnectionState conn in GetOnlineGuildMembers(res.GuildId))
		{
			long? accountId = conn.Session.AccountId;
			if (!accountId.HasValue)
			{
				continue;
			}
			long valueOrDefault = accountId.GetValueOrDefault();
			accountId = conn.Session.SelectedCharacterId;
			if (accountId.HasValue)
			{
				long valueOrDefault2 = accountId.GetValueOrDefault();
				CharacterRecord ch = characters.Find(valueOrDefault, valueOrDefault2);
				if ((object)ch != null)
				{
					await SendAsync(conn, 0, 283, BuildN283GuildTagSync(checked((ushort)valueOrDefault2), res.GuildId, res.TargetName), "GUILD-TAG-N283", ct).ConfigureAwait(continueOnCapturedContext: false);
					await RefreshGuildAppearanceAsync(conn, ch, ct).ConfigureAwait(continueOnCapturedContext: false);
					await BroadcastGuildTagToVisiblePeersAsync(conn, ch, res.GuildId, res.TargetName, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
		}
		await BroadcastGuildInfoToOnlineMembersAsync(res.GuildId, ct, syncCombat: false, 0).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleChangeGuildMarkAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		if (body.Length < 4)
		{
			await SendAsync(connection, 1, 779, BuildErrorReply(36), "GUILD-MARK-779", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		uint packedMark = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(0, 4));
		NativeGuildOpResult res = guild.ChangeGuildMark(character.Id, packedMark);
		if (!res.Success)
		{
			await SendAsync(connection, 1, 779, BuildErrorReply(res.ErrorCode), "GUILD-MARK-779", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		await SendAsync(connection, 1, 779, new byte[1] { 1 }, "GUILD-MARK-779", ct).ConfigureAwait(continueOnCapturedContext: false);
		byte[] array = new byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian(array, checked((uint)res.GuildId));
		await BroadcastGuildPacketToOnlineMembersAsync(res.GuildId, 0, 60, array, "GUILD-MARK-N60", ct).ConfigureAwait(continueOnCapturedContext: false);
		foreach (GameConnectionState onlineGuildMember in GetOnlineGuildMembers(res.GuildId))
		{
			long? accountId = onlineGuildMember.Session.AccountId;
			if (!accountId.HasValue)
			{
				continue;
			}
			long valueOrDefault = accountId.GetValueOrDefault();
			accountId = onlineGuildMember.Session.SelectedCharacterId;
			if (accountId.HasValue)
			{
				long valueOrDefault2 = accountId.GetValueOrDefault();
				CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
				if ((object)characterRecord != null)
				{
					await RefreshGuildAppearanceAsync(onlineGuildMember, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
		}
		await BroadcastGuildInfoToOnlineMembersAsync(res.GuildId, ct, syncCombat: false, 0).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleRequestJoinGuildAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		int offset = 0;
		if (!TryReadGbkStringAllowEmpty(body, ref offset, 128, out string value) || !TryReadGbkStringAllowEmpty(body, ref offset, 512, out string value2))
		{
			await SendAsync(connection, 1, 348, BuildErrorReply(2), "GUILD-APPLY-348", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		uint num = ((body.Length >= offset + 4) ? BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset, 4)) : 0u);
		(bool Success, ushort ErrorCode, bool InstantJoined, long GuildId, string GuildName) res = guild.SubmitJoinRequest(character.Id, num, value, value2);
		if (!res.Success)
		{
			await SendAsync(connection, 1, 348, BuildErrorReply(res.ErrorCode), "GUILD-APPLY-348", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		await SendAsync(connection, 1, 348, BuildS348JoinRequestReply(res.GuildId, res.GuildName, value2), "GUILD-APPLY-348", ct).ConfigureAwait(continueOnCapturedContext: false);
		if (res.InstantJoined)
		{
			await NotifyMemberJoinedAsync(connection, character, res.GuildId, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private async Task HandleCancelJoinGuildAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		long guildId = ((body.Length >= 4) ? BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(0, 4)) : 0);
		bool cancelled = (body.Length == 0 || body.Length >= 4) && guild.CancelJoinRequest(character.Id, guildId);
		await SendAsync(connection, 1, 349, cancelled ? new byte[1] { 1 } : BuildErrorReply(45), "GUILD-CANCELAPPLY-349", ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleApproveJoinGuildAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		if (body.Length < 5)
		{
			await SendAsync(connection, 1, 350, BuildS350ErrorReply(38, 0u, 0), "GUILD-APPROVE-350", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		uint applicantId = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(0, 4));
		byte b = body[4];
		NativeGuildOpResult res = guild.ApproveJoinRequest(character.Id, applicantId);
		if (!res.Success)
		{
			await SendAsync(connection, 1, 350, BuildS350ErrorReply(res.ErrorCode, applicantId, b), "GUILD-APPROVE-350", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		byte[] array = new byte[6] { 1, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1, 4), applicantId);
		array[5] = b;
		await SendAsync(connection, 1, 350, array, "GUILD-APPROVE-350", ct).ConfigureAwait(continueOnCapturedContext: false);
		GameConnectionState gameConnectionState = FindOnlineConnectionByCharacterId(applicantId);
		if (gameConnectionState == null)
		{
			return;
		}
		long? accountId = gameConnectionState.Session.AccountId;
		if (accountId.HasValue)
		{
			long valueOrDefault = accountId.GetValueOrDefault();
			CharacterRecord characterRecord = characters.Find(valueOrDefault, applicantId);
			if ((object)characterRecord != null)
			{
				await NotifyMemberJoinedAsync(gameConnectionState, characterRecord, res.GuildId, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private async Task HandleDenyJoinGuildAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
	{
		if (body.Length < 4)
		{
			await SendAsync(connection, 1, 351, BuildErrorReply(38), "GUILD-DENY-351", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(0, 4));
		NativeGuildOpResult nativeGuildOpResult = guild.DenyJoinRequest(character.Id, num);
		await SendAsync(connection, 1, 351, (!nativeGuildOpResult.Success) ? BuildErrorReply(nativeGuildOpResult.ErrorCode) : new byte[1] { 1 }, "GUILD-DENY-351", ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleGuildJoinListAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		long? guildIdForCharacter = guild.GetGuildIdForCharacter(character.Id);
		if (!guildIdForCharacter.HasValue)
		{
			await SendAsync(connection, 1, 352, new byte[5] { 1, 0, 0, 0, 0 }, "GUILD-JOINLIST-352", ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		else
		{
			List<NativeGuildJoinRequestInfo> requests = guild.ListJoinRequests(guildIdForCharacter.Value);
			Dictionary<long, byte> onlineChannels = BuildOnlineChannelMap();
			await SendAsync(connection, 1, 352, BuildS352JoinListReply(requests, onlineChannels, connection.Cn115ServerNo), "GUILD-JOINLIST-352", ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private async Task HandleSearchGuildListAsync(GameConnectionState connection, byte[] body, CancellationToken ct)
	{
		byte page = (byte)((body.Length >= 6) ? body[5] : 0);
		string value = string.Empty;
		if (body.Length >= 10)
		{
			int offset = 6;
			TryReadGbkStringAllowEmpty(body, ref offset, 128, out value);
		}
		List<NativeGuildSearchEntry> entries = guild.SearchGuilds(value);
		await SendAsync(connection, 1, 1445, BuildS1445SearchGuildReply(page, entries), "GUILD-SEARCH-1445", ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleAccountGuildListAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		var (guilds, chars) = guild.ReadAccountGuilds(character.AccountId);
		await SendAsync(connection, 1, 1446, BuildS1446AccountGuildReply(guilds, chars, connection.Cn115ServerNo), "GUILD-ACC-1446", ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleGuildCargoAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		long? guildIdForCharacter = guild.GetGuildIdForCharacter(character.Id);
		if (!guildIdForCharacter.HasValue)
		{
			await SendAsync(connection, 1, 261, BuildErrorReply(36), "GUILD-CARGO-261", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		var (capacity, items) = guild.ReadGuildCargo(guildIdForCharacter.Value);
		await SendAsync(connection, 1, 261, BuildS261GuildCargo(capacity, items), "GUILD-CARGO-261", ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleGuildCargoHistoryAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		long? guildIdForCharacter = guild.GetGuildIdForCharacter(character.Id);
		if (!guildIdForCharacter.HasValue)
		{
			await SendAsync(connection, 1, 262, BuildErrorReply(36), "GUILD-CARGOHIST-262", ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		List<NativeGuildCargoLog> logs = guild.ReadGuildCargoHistory(guildIdForCharacter.Value);
		await SendAsync(connection, 1, 262, BuildS262GuildCargoHistory(logs), "GUILD-CARGOHIST-262", ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task NotifyMemberJoinedAsync(GameConnectionState memberConn, CharacterRecord memberChar, long guildId, CancellationToken ct)
	{
		NativeGuildSnapshot snapshot = guild.ReadNativeGuildSnapshot(memberChar.Id);
		if (snapshot == null)
		{
			return;
		}
		await SendAsync(memberConn, 0, 283, BuildN283GuildTagSync(checked((ushort)memberChar.Id), snapshot.GuildId, snapshot.Name), "GUILD-TAG-N283", ct).ConfigureAwait(continueOnCapturedContext: false);
		await SendAsync(memberConn, 0, 127, BuildN127MemberGrade(ToClientGuildGrade(snapshot.MyRank)), "GUILD-GRADE-N127", ct).ConfigureAwait(continueOnCapturedContext: false);
		await SendAsync(memberConn, 0, 70, BuildN70GuildInfo(snapshot, memberConn.Cn115ServerNo, time.GetUtcNow(), guildCatalog, 0), "GUILD-INFO-N70", ct).ConfigureAwait(continueOnCapturedContext: false);
		await SendHallSyncAsync(memberConn, snapshot, ct).ConfigureAwait(continueOnCapturedContext: false);
		await RefreshGuildAppearanceAsync(memberConn, memberChar, ct).ConfigureAwait(continueOnCapturedContext: false);
		byte[] n58 = BuildN58GuildEnter(snapshot.GuildId, memberChar.Id, snapshot.Name, memberChar.Name);
		await SendAsync(memberConn, 0, 58, n58, "GUILD-ENTER-N58", ct).ConfigureAwait(continueOnCapturedContext: false);
		foreach (GameConnectionState onlineGuildMember in GetOnlineGuildMembers(guildId))
		{
			if (onlineGuildMember != memberConn)
			{
				await SendAsync(onlineGuildMember, 0, 58, n58, "GUILD-ENTER-PEER-N58", ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		await BroadcastGuildTagToVisiblePeersAsync(memberConn, memberChar, snapshot.GuildId, snapshot.Name, ct).ConfigureAwait(continueOnCapturedContext: false);
		if (inventory != null)
		{
			await inventory.SyncGuildCombatBonusIfChangedAsync(memberConn, memberChar, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private async Task SendGuildSilentSyncAsync(GameConnectionState connection, CharacterRecord character, NativeGuildSnapshot snapshot, CancellationToken ct)
	{
		await SendAsync(connection, 0, 283, BuildN283GuildTagSync(checked((ushort)character.Id), snapshot.GuildId, snapshot.Name), "GUILD-TAG-N283", ct).ConfigureAwait(continueOnCapturedContext: false);
		await SendAsync(connection, 0, 127, BuildN127MemberGrade(ToClientGuildGrade(snapshot.MyRank)), "GUILD-GRADE-N127", ct).ConfigureAwait(continueOnCapturedContext: false);
		await SendAsync(connection, 0, 70, BuildN70GuildInfo(snapshot, connection.Cn115ServerNo, time.GetUtcNow(), guildCatalog, 0), "GUILD-INFO-N70", ct).ConfigureAwait(continueOnCapturedContext: false);
		await SendHallSyncAsync(connection, snapshot, ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task SendHallSyncAsync(GameConnectionState connection, NativeGuildSnapshot snapshot, CancellationToken ct, bool restoreBenefits = true)
	{
		var owner = connection.Session.ReadIdentity();
		if (!connection.Session.Owns(owner) || owner.Character is not long ch || guild.GetGuildIdForCharacter(ch) != snapshot.GuildId) return;
		await SendAsync(connection, 0, 1811, BuildN1811AllNpcs(snapshot.Npcs), "GUILD-HALL-N1811", ct).ConfigureAwait(continueOnCapturedContext: false);
		if (!connection.Session.Owns(owner)) return;
		await SendAsync(connection, 0, 1813, BuildN1813AllBenefits(snapshot.GuildBenefits, snapshot.PersonalBenefits), "GUILD-BENEFIT-N1813", ct).ConfigureAwait(continueOnCapturedContext: false);
		if (!connection.Session.Owns(owner)) return;
		// C1762 只查大厅，保持 1811 → 1813 → 1814；仅进城、入会等补发常驻效果。
		if (restoreBenefits)
		{
			foreach (var benefit in (snapshot.GuildBenefits ?? []).Concat(snapshot.PersonalBenefits ?? []))
			{
				if (!connection.Session.Owns(owner)) return;
				await SendAsync(connection, 0, 1812, BuildN1812BenefitInfo(benefit), "GUILD-BENEFIT-RESTORE-N1812", ct).ConfigureAwait(false);
			}
			if (!connection.Session.Owns(owner)) return;
			await SyncGuardianStoneAsync(connection, ch, snapshot, ct).ConfigureAwait(false);
			if (!connection.Session.Owns(owner)) return;
		}
		await SendAsync(connection, 0, 1814, BuildN1814TrainerBuffs(snapshot.TrainerBuffStates), "GUILD-TRAINER-N1814", ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task SyncGuardianStoneAsync(GameConnectionState connection, long character, NativeGuildSnapshot? snapshot, CancellationToken ct)
	{
		var owner = connection.Session.ReadIdentity();
		if (owner.Character != character || !connection.Session.Owns(owner)) return;
		int level = snapshot?.Npcs?.FirstOrDefault(n => n.NpcId == 400001060)?.Level ?? 0;
		uint id = level <= 0 ? 0u : (uint)(1275 + Math.Min(level, 5));
		var marker = loginSync.GetOrCreateValue(connection);
		if (marker.StoneBuff is { } old && old.Owner == owner)
		{
			if (old.Id == id) return;
			await SendAsync(connection, 0, NotiCharacterDelBuff, BuildN474VariousBuffRemove(old.Id), "GUILD-STONE-N474", ct).ConfigureAwait(false);
			if (!connection.Session.Owns(owner)) return;
		}
		marker.StoneBuff = null;
		if (id == 0) return;
		await SendAsync(connection, 0, NotiCharacterAddBuff, BuildN473VariousBuff(id), "GUILD-STONE-N473", ct).ConfigureAwait(false);
		if (connection.Session.Owns(owner)) marker.StoneBuff = (owner, id);
	}

	private async Task RefreshGuildAppearanceAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		if (inventory != null && inventory.CanBuildAppearance && !connection.Disconnected.IsCancellationRequested)
		{
			byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				byte[] array = inventory.BuildAppearance(connection, character);
				await connection.Sink.SendAsync(array, "CN115 guild appearance sync", ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private async Task BroadcastGuildInfoToOnlineMembersAsync(long guildId, CancellationToken ct, bool syncCombat = false, byte noticeFlag = 0)
	{
		foreach (GameConnectionState conn in GetOnlineGuildMembers(guildId))
		{
			long? accountId = conn.Session.AccountId;
			if (!accountId.HasValue)
			{
				continue;
			}
			long acc = accountId.GetValueOrDefault();
			accountId = conn.Session.SelectedCharacterId;
			if (!accountId.HasValue)
			{
				continue;
			}
			long cid = accountId.GetValueOrDefault();
			NativeGuildSnapshot snap = guild.ReadNativeGuildSnapshot(cid);
			if (snap == null)
			{
				continue;
			}
			await SendAsync(conn, 0, 127, BuildN127MemberGrade(ToClientGuildGrade(snap.MyRank)), "GUILD-GRADE-N127", ct).ConfigureAwait(continueOnCapturedContext: false);
			await SendAsync(conn, 0, 70, BuildN70GuildInfo(snap, conn.Cn115ServerNo, time.GetUtcNow(), guildCatalog, noticeFlag), "GUILD-INFO-N70", ct).ConfigureAwait(continueOnCapturedContext: false);
			if (syncCombat && inventory != null)
			{
				CharacterRecord characterRecord = characters.Find(acc, cid);
				if ((object)characterRecord != null)
				{
					await inventory.SyncGuildCombatBonusIfChangedAsync(conn, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
		}
	}

	private async Task BroadcastGuildHallNpcAndInfoAsync(long guildId, NativeGuildNpcState npc, CancellationToken ct, bool syncCoachCombat = false)
	{
		byte[] n1810 = BuildN1810SingleNpc(npc);
		foreach (GameConnectionState conn in GetOnlineGuildMembers(guildId))
		{
			long? accountId = conn.Session.AccountId;
			if (!accountId.HasValue)
			{
				continue;
			}
			long acc = accountId.GetValueOrDefault();
			accountId = conn.Session.SelectedCharacterId;
			if (!accountId.HasValue)
			{
				continue;
			}
			long cid = accountId.GetValueOrDefault();
			await SendAsync(conn, 0, 1810, n1810, "GUILD-HALL-N1810", ct).ConfigureAwait(continueOnCapturedContext: false);
			NativeGuildSnapshot snap = guild.ReadNativeGuildSnapshot(cid);
			if (!(snap != null))
			{
				continue;
			}
			await SendAsync(conn, 0, 70, BuildN70GuildInfo(snap, conn.Cn115ServerNo, time.GetUtcNow(), guildCatalog, 0), "GUILD-INFO-N70", ct).ConfigureAwait(continueOnCapturedContext: false);
			if (npc.NpcId == 400001060)
			{
				await SyncGuardianStoneAsync(conn, cid, snap, ct).ConfigureAwait(false);
				await SendAsync(conn, 0, 1813, BuildN1813AllBenefits(snap.GuildBenefits, snap.PersonalBenefits), "GUILD-STONE-N1813", ct).ConfigureAwait(false);
			}
			if (!syncCoachCombat)
			{
				continue;
			}
			await SendAsync(conn, 0, 1814, BuildN1814TrainerBuffs(snap.TrainerBuffStates), "GUILD-TRAINER-N1814", ct).ConfigureAwait(continueOnCapturedContext: false);
			if (inventory != null)
			{
				CharacterRecord characterRecord = characters.Find(acc, cid);
				if ((object)characterRecord != null)
				{
					await inventory.SyncGuildCombatBonusIfChangedAsync(conn, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
		}
	}

	private async Task BroadcastGuildBenefitsToOnlineMembersAsync(long guildId, CancellationToken ct)
	{
		foreach (GameConnectionState onlineGuildMember in GetOnlineGuildMembers(guildId))
		{
			long? selectedCharacterId = onlineGuildMember.Session.SelectedCharacterId;
			if (selectedCharacterId.HasValue)
			{
				long valueOrDefault = selectedCharacterId.GetValueOrDefault();
				NativeGuildSnapshot nativeGuildSnapshot = guild.ReadNativeGuildSnapshot(valueOrDefault);
				if (nativeGuildSnapshot != null)
				{
					await SendAsync(onlineGuildMember, 0, 1813, BuildN1813AllBenefits(nativeGuildSnapshot.GuildBenefits, nativeGuildSnapshot.PersonalBenefits), "GUILD-BENEFIT-N1813", ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
		}
	}

	private async Task BroadcastGuildPacketToOnlineMembersAsync(long guildId, byte category, ushort opcode, byte[] plain, string tag, CancellationToken ct)
	{
		foreach (GameConnectionState onlineGuildMember in GetOnlineGuildMembers(guildId))
		{
			await SendAsync(onlineGuildMember, category, opcode, plain, tag, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private List<GameConnectionState> GetOnlineGuildMembers(long guildId)
	{
		List<GameConnectionState> list = new List<GameConnectionState>();
		if (townPresence == null || guildId <= 0)
		{
			return list;
		}
		foreach (GameConnectionState allSelectedCharacterConnection in townPresence.GetAllSelectedCharacterConnections())
		{
			if (allSelectedCharacterConnection.Disconnected.IsCancellationRequested)
			{
				continue;
			}
			byte[] cn115KeyMaterial = allSelectedCharacterConnection.Cn115KeyMaterial;
			if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
			{
				continue;
			}
			long? selectedCharacterId = allSelectedCharacterConnection.Session.SelectedCharacterId;
			if (selectedCharacterId.HasValue)
			{
				long valueOrDefault = selectedCharacterId.GetValueOrDefault();
				if (guild.GetGuildIdForCharacter(valueOrDefault) == guildId)
				{
					list.Add(allSelectedCharacterConnection);
				}
			}
		}
		return list;
	}

	private GameConnectionState? FindOnlineConnectionByCharacterId(long characterId)
	{
		if (townPresence == null || characterId <= 0)
		{
			return null;
		}
		foreach (GameConnectionState allSelectedCharacterConnection in townPresence.GetAllSelectedCharacterConnections())
		{
			if (!allSelectedCharacterConnection.Disconnected.IsCancellationRequested)
			{
				byte[] cn115KeyMaterial = allSelectedCharacterConnection.Cn115KeyMaterial;
				if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && allSelectedCharacterConnection.Session.SelectedCharacterId == characterId)
				{
					return allSelectedCharacterConnection;
				}
			}
		}
		return null;
	}

	private async Task BroadcastGuildTagToVisiblePeersAsync(GameConnectionState actorConn, CharacterRecord character, long guildId, string guildName, CancellationToken ct)
	{
		if (townPresence == null)
		{
			return;
		}
		byte[] tag = BuildN283GuildTagSync(checked((ushort)character.Id), guildId, guildName);
		foreach (GameConnectionState interactablePeer in townPresence.GetInteractablePeers(actorConn))
		{
			if (!interactablePeer.Disconnected.IsCancellationRequested)
			{
				byte[] cn115KeyMaterial = interactablePeer.Cn115KeyMaterial;
				if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
				{
					await SendAsync(interactablePeer, 0, 283, tag, "GUILD-TAG-PEER-N283", ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
		}
	}

	private GameConnectionState? FindOnlinePartySupporter(GameConnectionState leaderConn, long leaderCharId, string supporterName)
	{
		if (parties == null || townPresence == null)
		{
			return null;
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(leaderConn);
		if (snapshot == null)
		{
			return null;
		}
		HashSet<long> hashSet = (from m in snapshot.Members
			where m.Character != leaderCharId && m.Account != leaderConn.Session.AccountId
			select m.Character).ToHashSet();
		if (hashSet.Count == 0)
		{
			return null;
		}
		GameConnectionState gameConnectionState = null;
		foreach (GameConnectionState activeTownConnection in townPresence.GetActiveTownConnections())
		{
			if (activeTownConnection == leaderConn)
			{
				continue;
			}
			long? accountId = activeTownConnection.Session.AccountId;
			if (!accountId.HasValue)
			{
				continue;
			}
			long valueOrDefault = accountId.GetValueOrDefault();
			accountId = activeTownConnection.Session.SelectedCharacterId;
			if (!accountId.HasValue)
			{
				continue;
			}
			long valueOrDefault2 = accountId.GetValueOrDefault();
			if (!hashSet.Contains(valueOrDefault2) || guild.GetGuildIdForCharacter(valueOrDefault2).HasValue)
			{
				continue;
			}
			CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
			if (!(characterRecord == null))
			{
				if (!string.IsNullOrWhiteSpace(supporterName) && string.Equals(characterRecord.Name, supporterName, StringComparison.OrdinalIgnoreCase))
				{
					return activeTownConnection;
				}
				if (gameConnectionState == null)
				{
					gameConnectionState = activeTownConnection;
				}
			}
		}
		return gameConnectionState;
	}

	private GameConnectionState? FindOnlineCharacterByName(GameConnectionState requester, string targetName, out CharacterRecord? targetChar)
	{
		targetChar = null;
		if (townPresence == null)
		{
			return null;
		}
		foreach (GameConnectionState activeTownConnection in townPresence.GetActiveTownConnections())
		{
			if (activeTownConnection == requester || activeTownConnection.Cn115ServerNo != requester.Cn115ServerNo)
			{
				continue;
			}
			long? accountId = activeTownConnection.Session.AccountId;
			if (!accountId.HasValue)
			{
				continue;
			}
			long valueOrDefault = accountId.GetValueOrDefault();
			accountId = activeTownConnection.Session.SelectedCharacterId;
			if (accountId.HasValue)
			{
				long valueOrDefault2 = accountId.GetValueOrDefault();
				CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
				if (characterRecord != null && string.Equals(characterRecord.Name, targetName, StringComparison.OrdinalIgnoreCase))
				{
					targetChar = characterRecord;
					return activeTownConnection;
				}
			}
		}
		return null;
	}

	private Dictionary<long, byte> BuildOnlineChannelMap()
	{
		Dictionary<long, byte> dictionary = new Dictionary<long, byte>();
		if (townPresence == null)
		{
			return dictionary;
		}
		foreach (GameConnectionState allSelectedCharacterConnection in townPresence.GetAllSelectedCharacterConnections())
		{
			long? selectedCharacterId = allSelectedCharacterConnection.Session.SelectedCharacterId;
			if (selectedCharacterId.HasValue)
			{
				long valueOrDefault = selectedCharacterId.GetValueOrDefault();
				dictionary[valueOrDefault] = allSelectedCharacterConnection.Cn115ChannelNo;
			}
		}
		return dictionary;
	}

	private CharacterRecord? FindCharacterForFame(long characterId)
	{
		if (townPresence == null)
		{
			return null;
		}
		foreach (GameConnectionState allSelectedCharacterConnection in townPresence.GetAllSelectedCharacterConnections())
		{
			if (allSelectedCharacterConnection.Session.SelectedCharacterId == characterId)
			{
				long? accountId = allSelectedCharacterConnection.Session.AccountId;
				if (accountId.HasValue)
				{
					long valueOrDefault = accountId.GetValueOrDefault();
					return characters.Find(valueOrDefault, characterId);
				}
			}
		}
		return null;
	}

	private Task SendAsync(GameConnectionState connection, byte category, ushort opcode, byte[] plain, string tag, CancellationToken ct)
	{
		return Cn115TitleBookWire.SendAsync(connection, category, opcode, plain, tag, log, ct);
	}

	private static byte[] BuildErrorReply(ushort errorCode)
	{
		return new byte[3]
		{
			0,
			(byte)errorCode,
			(byte)(errorCode >> 8)
		};
	}

	private static byte[] BuildS350ErrorReply(ushort errorCode, uint applicantId, byte serverNo)
	{
		byte[] array = new byte[8]
		{
			0,
			(byte)errorCode,
			(byte)(errorCode >> 8),
			0,
			0,
			0,
			0,
			0
		};
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3, 4), applicantId);
		array[7] = serverNo;
		return array;
	}

	private static bool TryReadGbkString(ReadOnlySpan<byte> body, int offset, int maxBytes, out string value)
	{
		value = string.Empty;
		if (offset < 0 || body.Length < offset + 4)
		{
			return false;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(offset, 4));
		if (num == 0 || num > (uint)maxBytes || body.Length < offset + 4 + (int)num)
		{
			return false;
		}
		string text = Gbk.GetString(body.Slice(offset + 4, (int)num)).Trim();
		if (text.Length == 0 || text.Any(char.IsControl))
		{
			return false;
		}
		value = text;
		return true;
	}

	private static bool TryReadGbkStringAllowEmpty(ReadOnlySpan<byte> body, ref int offset, int maxBytes, out string value)
	{
		value = string.Empty;
		if (offset < 0 || body.Length < offset + 4)
		{
			return false;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(offset, 4));
		if (num > (uint)maxBytes || body.Length < offset + 4 + (int)num)
		{
			return false;
		}
		offset += 4;
		if (num == 0)
		{
			return true;
		}
		string text = Gbk.GetString(body.Slice(offset, (int)num)).Replace("\0", string.Empty).Trim();
		offset += (int)num;
		value = text;
		return true;
	}

	private static void WriteGbkString(BinaryWriter writer, string text, int maxExclusiveBytes)
	{
		byte[] array = (string.IsNullOrEmpty(text) ? Array.Empty<byte>() : Gbk.GetBytes(text));
		if (array.Length >= maxExclusiveBytes)
		{
			array = TruncateGbk(text, maxExclusiveBytes - 1);
		}
		writer.Write((uint)array.Length);
		if (array.Length != 0)
		{
			writer.Write(array);
		}
	}

	private static void WriteGbkBytes(BinaryWriter writer, byte[] raw, int maxExclusiveBytes)
	{
		int num = Math.Min(raw.Length, Math.Max(0, maxExclusiveBytes - 1));
		writer.Write((uint)num);
		if (num > 0)
		{
			writer.Write(raw, 0, num);
		}
	}

	private static void WriteFixedGbk(Span<byte> dest, string text)
	{
		dest.Clear();
		if (!string.IsNullOrEmpty(text) && dest.Length > 1)
		{
			TruncateGbk(text, dest.Length - 1).CopyTo(dest);
		}
	}

	private static byte[] TruncateGbk(string text, int maxBytes)
	{
		if (maxBytes <= 0 || string.IsNullOrEmpty(text))
		{
			return Array.Empty<byte>();
		}
		for (int num = text.Length; num > 0; num--)
		{
			byte[] bytes = Gbk.GetBytes(text.Substring(0, num));
			if (bytes.Length <= maxBytes)
			{
				return bytes;
			}
		}
		return Array.Empty<byte>();
	}

	public static byte[] BuildN672AskPermit(string leaderName, byte guildType, string guildName, string promoteMsg)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		WriteGbkString(binaryWriter, leaderName, 256);
		binaryWriter.Write(guildType);
		WriteGbkString(binaryWriter, guildName, 256);
		WriteGbkString(binaryWriter, promoteMsg, 256);
		return memoryStream.ToArray();
	}

	public static byte[] BuildN71GuildCreate(long guildId, string guildName)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(checked((uint)guildId));
		WriteGbkString(binaryWriter, guildName, 50);
		return memoryStream.ToArray();
	}

	public static byte[] BuildN58GuildEnter(long guildId, long characterId, string guildName, string charName)
	{
		checked
		{
			using MemoryStream memoryStream = new MemoryStream();
			using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
			binaryWriter.Write((uint)guildId);
			binaryWriter.Write((uint)characterId);
			WriteGbkString(binaryWriter, guildName, 31);
			WriteGbkString(binaryWriter, charName, 31);
			return memoryStream.ToArray();
		}
	}

	public static byte[] BuildN59GuildSecede(long guildId, long characterId, byte actionType, string guildName, string charName)
	{
		checked
		{
			using MemoryStream memoryStream = new MemoryStream();
			using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
			binaryWriter.Write((uint)guildId);
			binaryWriter.Write((uint)characterId);
			binaryWriter.Write(actionType);
			WriteGbkString(binaryWriter, guildName, 31);
			WriteGbkString(binaryWriter, charName, 31);
			return memoryStream.ToArray();
		}
	}

	public static byte[] BuildN283GuildTagSync(ushort actorId, long guildId, string guildName)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(actorId);
		binaryWriter.Write(checked((uint)guildId));
		WriteGbkString(binaryWriter, guildName, 256);
		return memoryStream.ToArray();
	}

	public static byte[] BuildN141GuildNotice(string notice)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter writer = new BinaryWriter(memoryStream);
		WriteGbkString(writer, notice, 256);
		return memoryStream.ToArray();
	}

	public static byte[] BuildN149MasterDelegate(string newLeaderName)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter writer = new BinaryWriter(memoryStream);
		WriteGbkString(writer, newLeaderName, 50);
		return memoryStream.ToArray();
	}

	public static byte[] BuildN197MemberMemo(string charName, string memo)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter writer = new BinaryWriter(memoryStream);
		WriteGbkString(writer, charName, 64);
		WriteGbkString(writer, memo, 64);
		return memoryStream.ToArray();
	}

	public static byte[] BuildN218GuildRenamed(string newGuildName)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter writer = new BinaryWriter(memoryStream);
		WriteGbkString(writer, newGuildName, 64);
		return memoryStream.ToArray();
	}

	public static byte[] BuildN289GuildDisbanded(ushort actorId)
	{
		byte[] array = new byte[6];
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(0, 4), 0u);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(4, 2), actorId);
		return array;
	}

	public static byte NormalizeServerNo(byte serverNo)
	{
		return (byte)((serverNo < 1 || serverNo > 249) ? 1 : serverNo);
	}

	public static byte ToClientGuildGrade(int dbRank)
	{
		return (byte)Math.Clamp(dbRank, 1, 5);
	}

	public static byte[] BuildN127MemberGrade(byte grade)
	{
		return new byte[1] { grade };
	}

	public static byte[] BuildN70GuildInfo(NativeGuildSnapshot snapshot, byte serverNo, DateTimeOffset now, PvfGuildCatalog? catalog = null, byte noticeFlag = 0)
	{
		PvfGuildCatalog? obj = catalog ?? PvfGuildCatalog.Load(null);
		int num = Math.Clamp(snapshot.HallRank - 1, 0, 4);
		int value = obj.ResolveGuildLevel(snapshot.HallRank, snapshot.Exp);
		long val = ((snapshot.CreatedAt > 0) ? snapshot.CreatedAt : Math.Max(1L, now.ToUnixTimeSeconds()));
		ushort num2 = checked((ushort)Math.Clamp(snapshot.Members.Count, 1, 65535));
		long todayStart = now.ToUnixTimeSeconds() - 86400;
		ushort value2 = checked((ushort)Math.Clamp(Enumerable.Count(snapshot.Members, (NativeGuildMemberInfo m) => string.Equals(m.SignDay, snapshot.TodayDay, StringComparison.Ordinal) || m.LastLogin >= todayStart), 1, num2));
		byte value3 = ToClientGuildGrade(snapshot.MyRank);
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		WriteGbkString(binaryWriter, snapshot.Name, 50);
		binaryWriter.Write((byte)Math.Clamp(value, 1, 20));
		binaryWriter.Write((byte)0);
		binaryWriter.Write(num2);
		binaryWriter.Write((byte)Math.Clamp(snapshot.HallRank, 1, 10));
		WriteGbkString(binaryWriter, snapshot.Motto, 256);
		binaryWriter.Write(value3);
		binaryWriter.Write((byte)1);
		binaryWriter.Write((byte)0);
		binaryWriter.Write(snapshot.Mark);
		binaryWriter.Write(checked((uint)Math.Max(0, snapshot.Funds)));
		WriteGbkString(binaryWriter, snapshot.LeaderName, 1024);
		WriteGbkString(binaryWriter, snapshot.MyMemberTitle, 17);
		binaryWriter.Write(value2);
		WriteGbkString(binaryWriter, snapshot.About, 256);
		byte[] array = new byte[168];
		Dictionary<int, NativeGuildRankInfo> dictionary = snapshot.Ranks?.ToDictionary((NativeGuildRankInfo r) => r.Rank) ?? new Dictionary<int, NativeGuildRankInfo>();
		for (int num3 = 0; num3 < 6; num3++)
		{
			int num4 = num3 * 28;
			uint value4;
			string text;
			if (num3 == 0)
			{
				value4 = 0u;
				text = string.Empty;
			}
			else
			{
				dictionary.TryGetValue(num3, out var value5);
				value4 = ((num3 == 1) ? uint.MaxValue : (value5?.Mask ?? DefaultRankMasks[num3]));
				text = ((!string.IsNullOrWhiteSpace(value5?.Name)) ? value5.Name : DefaultRankNames[num3]);
			}
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num4, 4), value4);
			WriteFixedGbk(array.AsSpan(num4 + 4, 24), text);
		}
		binaryWriter.Write(array);
		bool permanentGuildStat = snapshot.Npcs?.Any((NativeGuildNpcState n) => n.NpcId == 400001060 && n.Level >= 1) == true
			|| snapshot.GuildBenefits?.Any((NativeGuildBenefitState b) => b.BenefitId is 1003 or 1008 or 1013 or 1018 or 1023) == true
			|| snapshot.StatBuffUntil > now.ToUnixTimeSeconds();
		binaryWriter.Write(permanentGuildStat ? (byte)1 : (byte)0);
		if (permanentGuildStat)
		{
			// N70 guild contents: contentId=1 永久公会属性，客户端据此在 HUD 显示“永久公会属性”状态图标。
			binaryWriter.Write((byte)1);
			binaryWriter.Write(0u);
			binaryWriter.Write((byte)0);
			binaryWriter.Write(0u);
		}
		binaryWriter.Write(snapshot.Mileage);
		binaryWriter.Write((byte)0);
		binaryWriter.Write(snapshot.FlagId);
		binaryWriter.Write(snapshot.AuraId);
		binaryWriter.Write((ushort)0);
		binaryWriter.Write(snapshot.Open ? ((byte)1) : ((byte)0));
		binaryWriter.Write(NormalizeServerNo(serverNo));
		binaryWriter.Write(snapshot.Tags);
		binaryWriter.Write(snapshot.JoinType);
		checked
		{
			binaryWriter.Write((uint)Math.Max(1L, val));
			binaryWriter.Write((uint)num);
			binaryWriter.Write((uint)Math.Clamp(value, 1, 10));
			binaryWriter.Write((ulong)Math.Max(0, snapshot.Exp));
			binaryWriter.Write(snapshot.TodayExp);
			binaryWriter.Write((uint)Math.Max(0, snapshot.Funds));
			binaryWriter.Write((uint)Math.Max(0, snapshot.Crystal));
			binaryWriter.Write(noticeFlag);
			return memoryStream.ToArray();
		}
	}

	public byte[] BuildMemberListReply(ushort opcode, NativeGuildSnapshot snapshot, byte serverNo, IReadOnlyDictionary<long, byte> onlineChannels, DateTimeOffset now)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		ushort num;
		ulong num2;
		checked
		{
			binaryWriter.Write((uint)snapshot.GuildId);
			num = (ushort)Math.Min(snapshot.Members.Count, 65535);
			if ((opcode == 67 || opcode == 140) ? true : false)
			{
				WriteGbkString(binaryWriter, snapshot.Name, 31);
				binaryWriter.Write(num);
			}
			binaryWriter.Write(num);
			num2 = (ulong)Math.Max(1L, now.ToUnixTimeSeconds());
		}
		uint value = (uint)Math.Max(100, guildCatalog.WeeklyContribAim);
		byte normalizedServerNo = NormalizeServerNo(serverNo);
		for (int i = 0; i < num; i++)
		{
			NativeGuildMemberInfo nativeGuildMemberInfo = snapshot.Members[i];
			byte value2 = ToClientGuildGrade(nativeGuildMemberInfo.Rank);
			byte value3 = (onlineChannels.TryGetValue(nativeGuildMemberInfo.CharacterId, out var value4) ? value4 : byte.MaxValue);
			uint num3 = nativeGuildMemberInfo.Fame;
			if (inventory != null)
			{
				CharacterRecord characterRecord = FindCharacterForFame(nativeGuildMemberInfo.CharacterId);
				if (characterRecord != null)
				{
					uint num4 = inventory.Fame(characterRecord);
					if (num4 != 0)
					{
						num3 = num4;
					}
				}
				else if (num3 == 0 && inventory.FameMaximum != null)
				{
					num3 = inventory.FameMaximum.GetMax(nativeGuildMemberInfo.CharacterId);
				}
			}
			ulong value5 = ((nativeGuildMemberInfo.LastLogin > 0) ? ((ulong)nativeGuildMemberInfo.LastLogin) : num2);
			binaryWriter.Write(checked((uint)nativeGuildMemberInfo.CharacterId));
			WriteGbkBytes(binaryWriter, nativeGuildMemberInfo.NameBytes, 31);
			WriteGbkString(binaryWriter, nativeGuildMemberInfo.Memo, 21);
			binaryWriter.Write((ushort)nativeGuildMemberInfo.Level);
			binaryWriter.Write(nativeGuildMemberInfo.Job);
			binaryWriter.Write(AwakeningCn115.PackGrowth(nativeGuildMemberInfo.Growth, nativeGuildMemberInfo.Awakening));
			binaryWriter.Write(value2);
			binaryWriter.Write(nativeGuildMemberInfo.Representative ? ((byte)1) : ((byte)0));
			binaryWriter.Write(value3);
			binaryWriter.Write((byte)0);
			binaryWriter.Write((byte)0);
			binaryWriter.Write((byte)0);
			binaryWriter.Write(0u);
			binaryWriter.Write(value5);
			binaryWriter.Write((byte)0);
			WriteGbkBytes(binaryWriter, nativeGuildMemberInfo.ExplorerNameBytes, 31);
			binaryWriter.Write(string.Equals(nativeGuildMemberInfo.SignDay, snapshot.TodayDay, StringComparison.Ordinal) ? ((byte)1) : ((byte)0));
			binaryWriter.Write(normalizedServerNo);
			binaryWriter.Write((byte)0);
			binaryWriter.Write((byte)0);
			binaryWriter.Write(nativeGuildMemberInfo.WeeklyContrib);
			binaryWriter.Write(nativeGuildMemberInfo.TotalContrib);
			binaryWriter.Write(value);
			binaryWriter.Write((byte)0);
			binaryWriter.Write((byte)0);
			binaryWriter.Write(num3);
			binaryWriter.Write(0u);
		}
		if ((uint)(opcode - 140) <= 1u)
		{
			binaryWriter.Write(0uL);
		}
		return memoryStream.ToArray();
	}

	public static byte[] BuildN1810SingleNpc(NativeGuildNpcState npc)
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(0, 4), npc.NpcId);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4, 4), npc.Level);
		checked
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8, 4), (int)Math.Clamp(npc.UpgradeFinishTime, 0L, 2147483647L));
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(12, 4), (int)Math.Clamp(npc.ContractEndTime, 0L, 2147483647L));
			return array;
		}
	}

	public static byte[] BuildN1811AllNpcs(IReadOnlyList<NativeGuildNpcState>? npcs)
	{
		byte[] array = new byte[128];
		Dictionary<int, NativeGuildNpcState> dictionary = npcs?.ToDictionary((NativeGuildNpcState n) => n.NpcId) ?? new Dictionary<int, NativeGuildNpcState>();
		for (int num = 0; num < 8; num++)
		{
			int num2 = 400001060 + num;
			NativeGuildNpcState nativeGuildNpcState = (dictionary.TryGetValue(num2, out var value) ? value : new NativeGuildNpcState(num2, 1, 0L, 0L));
			int num3 = num * 16;
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num3, 4), nativeGuildNpcState.NpcId);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num3 + 4, 4), nativeGuildNpcState.Level);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num3 + 8, 4), checked((int)Math.Clamp(nativeGuildNpcState.UpgradeFinishTime, 0L, 2147483647L)));
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num3 + 12, 4), checked((int)Math.Clamp(nativeGuildNpcState.ContractEndTime, 0L, 2147483647L)));
		}
		return array;
	}

	public static byte[] BuildN473VariousBuff(uint buffId)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		binaryWriter.Write(buffId);
		binaryWriter.Write(new byte[12]);
		return memoryStream.ToArray();
	}

	public static byte[] BuildN474VariousBuffRemove(uint buffId)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		binaryWriter.Write(buffId);
		return memoryStream.ToArray();
	}

	public static byte[] BuildN1812BenefitInfo(NativeGuildBenefitState benefit)
	{
		byte[] array = new byte[12];
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(0, 4), benefit.BenefitId);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(4, 2), benefit.Value);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(6, 2), 0);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8, 4), checked((uint)Math.Clamp(benefit.ExpireAt, 0L, 4294967295L)));
		return array;
	}

	public static byte[] BuildN1813AllBenefits(IReadOnlyList<NativeGuildBenefitState>? commonBenefits, IReadOnlyList<NativeGuildBenefitState>? personalBenefits)
	{
		byte[] array = new byte[1080];
		if (commonBenefits != null)
		{
			int num = Math.Min(40, commonBenefits.Count);
			for (int i = 0; i < num; i++)
			{
				BuildN1812BenefitInfo(commonBenefits[i]).CopyTo(array.AsSpan(i * 12, 12));
			}
		}
		if (personalBenefits != null)
		{
			int num2 = Math.Min(50, personalBenefits.Count);
			for (int j = 0; j < num2; j++)
			{
				BuildN1812BenefitInfo(personalBenefits[j]).CopyTo(array.AsSpan(480 + j * 12, 12));
			}
		}
		return array;
	}

	public static byte[] BuildN1814TrainerBuffs(byte[]? states)
	{
		byte[] array = new byte[16];
		states?.AsSpan(0, Math.Min(16, states.Length)).CopyTo(array);
		return array;
	}

	public static byte[] BuildN1706MemberCoin(uint coins)
	{
		byte[] array = new byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian(array, coins);
		return array;
	}

	public static byte[] BuildS1763Reply(uint reqType, uint resultCode)
	{
		byte[] array = new byte[9] { 1, 0, 0, 0, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1, 4), reqType);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(5, 4), resultCode);
		return array;
	}

	public static byte[] BuildS1498GuildRankingInfo(long guildId, NativeGuildRankingSummary? summary)
	{
		byte[] array = new byte[117];
		array[0] = 1;
		Span<byte> span = array.AsSpan(1, 116);
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0, 4), checked((uint)guildId));
		if (summary == null)
		{
			return array;
		}
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(4, 4), (uint)Math.Max(0, summary.LastMonthRank));
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(8, 4), summary.LastMonthScore);
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(12, 4), (uint)Math.Max(0, summary.CurrentRank));
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(16, 4), summary.CurrentScore);
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(20, 4), (uint)Math.Max(0, summary.LastMonthRank));
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(24, 4), summary.LastMonthScore);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(28, 4), summary.MemberCountScore);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(32, 4), summary.WeeklyActiveScore);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(36, 4), summary.DungeonProgressScore);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(76, 4), summary.ExplorerLevelScore);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(80, 4), summary.PvpLevelScore);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(92, 4), summary.WeeklyContribScore);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(52, 4), summary.MemberCountScore);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(56, 4), summary.WeeklyActiveScore);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(60, 4), summary.DungeonProgressScore);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(96, 4), summary.ExplorerLevelScore);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(100, 4), summary.PvpLevelScore);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(112, 4), summary.WeeklyContribScore);
		return array;
	}

	public static byte[] BuildS1499GuildRankingList(byte searchType, ushort page, IReadOnlyList<NativeGuildRankingSummary> all)
	{
		int num = ((searchType != 1) ? Math.Max(0, (page - 1) * 20) : 0);
		int num2 = ((searchType == 1) ? Math.Min(3, all.Count) : Math.Min(20, Math.Max(0, all.Count - num)));
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		binaryWriter.Write(searchType);
		byte[] array;
		checked
		{
			binaryWriter.Write((ushort)Math.Min(all.Count, 65535));
			binaryWriter.Write((ushort)num2);
			array = new byte[84];
		}
		for (int i = 0; i < num2; i++)
		{
			NativeGuildRankingSummary nativeGuildRankingSummary = all[num + i];
			Array.Clear(array);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(0, 4), checked((uint)nativeGuildRankingSummary.GuildId));
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4, 4), nativeGuildRankingSummary.CurrentRank);
			BinaryPrimitives.WriteSingleLittleEndian(array.AsSpan(8, 4), nativeGuildRankingSummary.CurrentScore);
			array[12] = ((nativeGuildRankingSummary.CurrentRank <= 3) ? ((byte)1) : ((byte)0));
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(16, 4), nativeGuildRankingSummary.Mark);
			WriteFixedGbk(array.AsSpan(20, 27), nativeGuildRankingSummary.GuildName);
			WriteFixedGbk(array.AsSpan(47, 31), nativeGuildRankingSummary.LeaderName);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(78, 2), nativeGuildRankingSummary.MemberCount);
			binaryWriter.Write(array);
		}
		return memoryStream.ToArray();
	}

	public static byte[] BuildS1500RankingDetail(NativeGuildRankingSummary? summary)
	{
		byte[] array = new byte[161];
		array[0] = 1;
		if (summary != null)
		{
			Span<byte> span = array.AsSpan(1, 160);
			BinaryPrimitives.WriteInt32LittleEndian(span.Slice(0, 4), (int)summary.MemberCountScore);
			BinaryPrimitives.WriteInt32LittleEndian(span.Slice(4, 4), (int)summary.WeeklyActiveScore);
			BinaryPrimitives.WriteInt32LittleEndian(span.Slice(8, 4), (int)summary.WeeklyContribScore);
			BinaryPrimitives.WriteInt32LittleEndian(span.Slice(12, 4), (int)summary.DungeonProgressScore);
			BinaryPrimitives.WriteInt32LittleEndian(span.Slice(16, 4), (int)summary.ExplorerLevelScore);
			BinaryPrimitives.WriteInt32LittleEndian(span.Slice(20, 4), (int)summary.PvpLevelScore);
		}
		return array;
	}

	public static byte[] BuildS153SecedeReply(byte actionType, string guildName, string targetName, byte serverNo = 0)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		binaryWriter.Write(actionType);
		WriteGbkString(binaryWriter, guildName, 50);
		binaryWriter.Write((serverNo >= 1 && serverNo <= 249) ? serverNo : ((byte)0));
		WriteGbkString(binaryWriter, targetName, 50);
		return memoryStream.ToArray();
	}

	public static byte[] BuildS348JoinRequestReply(long guildId, string guildName, string applyMsg)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		binaryWriter.Write(checked((uint)guildId));
		WriteGbkString(binaryWriter, guildName, 512);
		WriteGbkString(binaryWriter, applyMsg, 512);
		binaryWriter.Write(0u);
		binaryWriter.Write((byte)0);
		return memoryStream.ToArray();
	}

	public static byte[] BuildS352JoinListReply(IReadOnlyList<NativeGuildJoinRequestInfo> requests, IReadOnlyDictionary<long, byte> onlineChannels, byte serverNo = 1)
	{
		byte normalizedServerNo = NormalizeServerNo(serverNo);
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		binaryWriter.Write((uint)requests.Count);
		foreach (NativeGuildJoinRequestInfo request in requests)
		{
			binaryWriter.Write(checked((uint)request.CharacterId));
			WriteGbkString(binaryWriter, request.Name, 512);
			binaryWriter.Write(request.Job);
			binaryWriter.Write(AwakeningCn115.PackGrowth(request.Growth, request.Awakening));
			binaryWriter.Write(request.Level);
			binaryWriter.Write((byte)0);
			WriteGbkString(binaryWriter, request.Message, 512);
			binaryWriter.Write(request.Fame);
			binaryWriter.Write(onlineChannels.ContainsKey(request.CharacterId) ? ((byte)1) : ((byte)0));
			binaryWriter.Write(normalizedServerNo);
		}
		return memoryStream.ToArray();
	}

	public static byte[] BuildS738AttendanceDetail(IReadOnlyList<string> names)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		ushort num = checked((ushort)Math.Min(names.Count, 65535));
		binaryWriter.Write(num);
		for (int i = 0; i < num; i++)
		{
			WriteGbkString(binaryWriter, names[i], 128);
		}
		return memoryStream.ToArray();
	}

	public static byte[] BuildS1445SearchGuildReply(byte page, IReadOnlyList<NativeGuildSearchEntry> entries)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		binaryWriter.Write((uint)entries.Count);
		binaryWriter.Write(page);
		byte b = (byte)Math.Min(entries.Count, 255);
		binaryWriter.Write(b);
		for (int i = 0; i < b; i++)
		{
			NativeGuildSearchEntry nativeGuildSearchEntry = entries[i];
			binaryWriter.Write(checked((uint)nativeGuildSearchEntry.GuildId));
			binaryWriter.Write((byte)Math.Clamp(nativeGuildSearchEntry.HallRank, 1, 5));
			binaryWriter.Write(checked((uint)Math.Max(0, nativeGuildSearchEntry.Exp)));
			binaryWriter.Write(nativeGuildSearchEntry.MemberCount);
			binaryWriter.Write(nativeGuildSearchEntry.Mark);
			WriteGbkString(binaryWriter, nativeGuildSearchEntry.Name, 256);
			WriteGbkString(binaryWriter, nativeGuildSearchEntry.LeaderName, 256);
			WriteGbkString(binaryWriter, nativeGuildSearchEntry.About, 256);
			binaryWriter.Write(nativeGuildSearchEntry.Tags);
			binaryWriter.Write(nativeGuildSearchEntry.JoinType);
			binaryWriter.Write(nativeGuildSearchEntry.Open ? ((byte)1) : ((byte)0));
		}
		return memoryStream.ToArray();
	}

	public static byte[] BuildS1446AccountGuildReply(IReadOnlyList<NativeGuildSearchEntry> guilds, IReadOnlyList<NativeAccountGuildCharEntry> chars, byte serverNo = 1)
	{
		byte normalizedServerNo = NormalizeServerNo(serverNo);
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		byte b = (byte)Math.Min(guilds.Count, 255);
		binaryWriter.Write(b);
		for (int i = 0; i < b; i++)
		{
			NativeGuildSearchEntry nativeGuildSearchEntry = guilds[i];
			binaryWriter.Write(checked((uint)nativeGuildSearchEntry.GuildId));
			binaryWriter.Write((byte)Math.Clamp(nativeGuildSearchEntry.HallRank, 1, 5));
			binaryWriter.Write(checked((uint)Math.Max(0, nativeGuildSearchEntry.Exp)));
			binaryWriter.Write(nativeGuildSearchEntry.MemberCount);
			binaryWriter.Write(nativeGuildSearchEntry.Mark);
			WriteGbkString(binaryWriter, nativeGuildSearchEntry.Name, 256);
			WriteGbkString(binaryWriter, nativeGuildSearchEntry.LeaderName, 256);
			WriteGbkString(binaryWriter, nativeGuildSearchEntry.About, 256);
			binaryWriter.Write(nativeGuildSearchEntry.JoinType);
			binaryWriter.Write(nativeGuildSearchEntry.Open ? ((byte)1) : ((byte)0));
		}
		byte b2 = (byte)Math.Min(chars.Count, 255);
		binaryWriter.Write(b2);
		for (int j = 0; j < b2; j++)
		{
			binaryWriter.Write(checked((uint)chars[j].GuildId));
			binaryWriter.Write(normalizedServerNo);
			WriteGbkString(binaryWriter, chars[j].CharacterName, 256);
		}
		return memoryStream.ToArray();
	}

	public static byte[] BuildS1447MemberGradeList(NativeGuildSnapshot snapshot, byte serverNo = 1)
	{
		byte normalizedServerNo = NormalizeServerNo(serverNo);
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		ushort num;
		checked
		{
			binaryWriter.Write((uint)snapshot.GuildId);
			num = (ushort)Math.Min(snapshot.Members.Count, 65535);
			binaryWriter.Write(num);
			binaryWriter.Write(num);
		}
		for (int i = 0; i < num; i++)
		{
			NativeGuildMemberInfo nativeGuildMemberInfo = snapshot.Members[i];
			binaryWriter.Write(normalizedServerNo);
			WriteGbkBytes(binaryWriter, nativeGuildMemberInfo.NameBytes, 50);
			binaryWriter.Write(ToClientGuildGrade(nativeGuildMemberInfo.Rank));
			binaryWriter.Write((byte)0);
			binaryWriter.Write((byte)0);
		}
		return memoryStream.ToArray();
	}

	public static byte[] BuildS261GuildCargo(ushort capacity, IReadOnlyList<NativeGuildCargoItem> items)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		binaryWriter.Write((uint)capacity);
		ushort num = checked((ushort)Math.Min(items.Count, 65535));
		binaryWriter.Write(num);
		for (int i = 0; i < num; i++)
		{
			binaryWriter.Write(items[i].State);
		}
		return memoryStream.ToArray();
	}

	public static byte[] BuildS262GuildCargoHistory(IReadOnlyList<NativeGuildCargoLog> logs)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		binaryWriter.Write((uint)logs.Count);
		byte[] array = new byte[57];
		foreach (NativeGuildCargoLog log in logs)
		{
			Array.Clear(array);
			WriteFixedGbk(array.AsSpan(0, 30), log.Name);
			array[30] = (byte)(log.Action & 0xFF);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(31, 4), checked((uint)Math.Max(0L, log.At)));
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(35, 4), log.ItemId);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(39, 4), log.Count);
			binaryWriter.Write(array);
		}
		return memoryStream.ToArray();
	}

	public static byte[] BuildN147GuildInvite(NativeGuildSnapshot snapshot, string inviterName)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		WriteGbkString(binaryWriter, snapshot.Name, 50);
		WriteGbkString(binaryWriter, inviterName, 128);
		WriteGbkString(binaryWriter, snapshot.About, 256);
		checked
		{
			binaryWriter.Write((uint)Math.Clamp(snapshot.HallRank, 1, 20));
			binaryWriter.Write((ushort)snapshot.Members.Count);
			binaryWriter.Write((byte)0);
			binaryWriter.Write((uint)snapshot.GuildId);
			WriteGbkString(binaryWriter, snapshot.LeaderName, 48);
		}
		binaryWriter.Write((uint)snapshot.MaxMembers);
		binaryWriter.Write(0u);
		binaryWriter.Write(0u);
		binaryWriter.Write(0u);
		binaryWriter.Write((byte)0);
		binaryWriter.Write((byte)0);
		return memoryStream.ToArray();
	}

	public static byte[] BuildN148InviteReply(bool accepted, string inviteeName)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(accepted ? ((byte)1) : ((byte)0));
		WriteGbkString(binaryWriter, inviteeName, 50);
		return memoryStream.ToArray();
	}
}
