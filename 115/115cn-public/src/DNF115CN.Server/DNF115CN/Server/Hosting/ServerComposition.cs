using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Accounts;
using DNF115CN.Game.Channels;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol;
using DNF115CN.Protocol.Channel;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;
using DNF115CN.Server.Configuration;
using DNF115CN.Server.Diagnostics;

namespace DNF115CN.Server.Hosting;

public sealed class ServerComposition : IAsyncDisposable
{
	private ConcurrentDictionary<long, GameConnectionState>? _activeGameConnections;
	private Cn115PeerRelay? _peerRelay;

	public ServerConfig Config { get; }

	public ServerLog Log { get; }

	public string AdvertiseAddress { get; }

	public SqliteConnectionFactory Database { get; }

	public AccountService Accounts { get; }

	public ChannelCatalog Catalog { get; }

	public LogicalSessionStore Sessions { get; }

	public ChannelDispatcher ChannelDispatcher { get; }

	public GameDispatcher GameDispatcher { get; }

	public Cn115BoostUpTraining? Training { get; private set; }

	public Cn115AiCompanionService? AiCompanions { get; private set; }
	private ModBridge? _scriptBridge;

	public Cn115AiDungeonLearningService? AiDungeonLearning { get; private set; }

	public bool IsAccountInDungeon(long accountId, int dungeonId)
	{
		if (accountId <= 0 || dungeonId <= 0 || _activeGameConnections == null)
		{
			return false;
		}
		foreach (GameConnectionState conn in _activeGameConnections.Values)
		{
			if (conn.Session.AccountId == accountId && Cn115AiCompanionService.IsConnectionInDungeon(conn, dungeonId))
			{
				return true;
			}
		}
		return false;
	}

	internal byte[]? TryBuildVisitorTactics(long accountId)
	{
		if (accountId <= 0 || AiCompanions == null || _activeGameConnections == null) return null;
		var current = _activeGameConnections.Values
			.Where(c => c.Session.AccountId == accountId && !c.StreamBroken && !c.Disconnected.IsCancellationRequested)
			.Take(2).ToArray();
		return current.Length == 1 ? AiCompanions.TryBuildVisitorTactics(accountId, current[0]) : null;
	}

	// Readiness belongs to one game connection, so a new login has to report it again.
	internal bool IsCompanionBridgeReady(long accountId)
	{
		if (accountId <= 0 || _activeGameConnections == null) return false;
		var current = _activeGameConnections.Values
			.Where(c => c.Session.AccountId == accountId && !c.StreamBroken && !c.Disconnected.IsCancellationRequested)
			.Take(2).ToArray();
		return current.Length == 1 && current[0].CanDeployTownVisitors;
	}

	public async Task<bool> TryRearmAccountColdStartAsync(long accountId, string reason, CancellationToken ct)
	{
		if (accountId <= 0 || AiCompanions == null || _activeGameConnections == null)
		{
			return false;
		}
		SemaphoreSlim? gate = GameDispatcher?.OperationGate;
		bool locked = false;
		if (gate != null)
		{
			await gate.WaitAsync(ct).ConfigureAwait(false);
			locked = true;
		}
		try
		{
			// The launcher reports account, not a window id. Never enable party slots in a different game.
			var current = _activeGameConnections.Values.Where(c => c.Session.AccountId == accountId && !c.Disconnected.IsCancellationRequested && !c.StreamBroken).ToArray();
			if (current.Length != 1 && reason == "ready62-zero-spawn") return false;
			bool anyRearmed = false;
			foreach (GameConnectionState conn in current)
			{
				if (await AiCompanions.TryRearmActiveDungeonColdStartAsync(conn, reason, ct).ConfigureAwait(false))
				{
					anyRearmed = true;
				}
			}
			return anyRearmed;
		}
		finally
		{
			if (locked)
			{
				gate!.Release();
			}
		}
	}

	public Cn115NativeGuildService? NativeGuild { get; private set; }

	public Cn115CashShopCatalog? CashShopCatalog { get; private set; }

	public Cn115TitleWire110Store? TitleBookStore { get; private set; }

	public Cn115TitleAchievementStore? TitleAchievementStore { get; private set; }

	public Cn115TitleAchievementCatalog? TitleAchievementCatalog { get; private set; }

	public Cn115Skills? ExtraComboSkills { get; private set; }

	public Cn110ExpertJobs? ExpertJobs { get; private set; }

	public PvfAmplificationCatalog? Amplification { get; private set; }

	public Cn115Mail? Mail { get; private set; }

	public Cn115GmDropRules? GmDrops { get; private set; }

	public Cn115Odyssey? Odyssey { get; private set; }

	public PvfGuildCatalog? GuildCatalog { get; private set; }

	public Cn110MercenaryGroupService? MercenaryGroup { get; private set; }

	public Cn110BufferRentalService? BufferRental { get; private set; }

	public Cn115RepresentativeCharacterService? RepresentativeCharacter { get; private set; }

	public Lazy<PvfGmDungeonCatalog>? GmDungeonCatalog { get; private set; }

	public Lazy<Cn115GmDungeonRules>? GmDungeonRules { get; private set; }

	public PvfGmDropCatalog? GmDropCatalog { get; private set; }

	public Cn115Activities? Activities { get; private set; }

	public Cn115SpecEvents? SpecEvents { get; private set; }

	public Cn115PassEvents? Passes { get; private set; }

	public Cn115EpicGrowthSimulator? Simulator { get; private set; }

	public Cn115GmQuickRoom? GmQuickRoom { get; private set; }

	public Cn115ArbitratorQualifications? ArbitratorQualifications { get; private set; }

	public Cn115LegionPreparation? Legions { get; private set; }

	public Cn115Season? SeasonLevel { get; private set; }

	public Cn115RaidPreparation? Raids { get; private set; }

	public Cn115RaidModuleRegistry RaidModules { get; private set; } = Cn115RaidModuleRegistry.Empty;

	public Cn115TotalWarPreparation? TotalWar { get; private set; }

	public Cn115MeisterPreparation? Meister { get; private set; }

	public Cn115CastlePreparation? Castle { get; private set; }

	public Cn115OculusPreparation? Oculus { get; private set; }

	public Cn115WatcherGauge? WatcherGauge { get; private set; }

	public Cn115ArbitratorGauge? ArbitratorGauge { get; private set; }

	public Cn115AsrahanLibraryGauge? AsrahanLibraryGauge { get; private set; }

	public Cn115BlackPurgatoryPreparation? BlackPurgatory { get; private set; }

	public Cn115TayberrsPreparation? Tayberrs { get; private set; }

	public Cn115RubyCursePreparation? RubyCurse { get; private set; }

	public Cn115AssaultPreparation? Assault { get; private set; }

	public Cn115WatcherPreparation? Watcher { get; private set; }

	public Cn115AsrahanPrePreparation? AsrahanPre { get; private set; }

	public Cn115Conquest115Preparation? Conquest115 { get; private set; }

	public Cn115StormPreparation? Storm { get; private set; }

	public Cn115ArbitratorPreparation? Arbitrator { get; private set; }

	public Cn115AsrahanLibraryPreparation? AsrahanLibrary { get; private set; }

	public Cn115AsrahanScriptoriumPreparation? AsrahanScriptorium { get; private set; }

	public Cn115GriefPreparation? Grief { get; private set; }

	public Cn115GravePreparation? Grave { get; private set; }

	public Cn115OriginPreparation? Origin { get; private set; }

	public Cn115InflorescencePreparation? Inflorescence { get; private set; }

	public Cn115DazzlementPreparation? Dazzlement { get; private set; }

	public Cn115SpiritHeavenPreparation? SpiritHeaven { get; private set; }

	public IReadOnlyList<Cn115SeonPreparation> Seon { get; private set; } = Array.Empty<Cn115SeonPreparation>();

	public Cn115Marriage? Marriage { get; private set; }

	public Cn115GmConsole? Console { get; private set; }

	public Cn115GmAdministration? Administration { get; private set; }

	public int SchemaVersion { get; private set; }

	public PvfGameContent? Content { get; private set; }

	public (int OnlinePlayers, int OnlineCharacters) GetOnlineCounts()
	{
		ConcurrentDictionary<long, GameConnectionState>? connections = _activeGameConnections;
		if (connections == null || connections.IsEmpty)
		{
			return (0, 0);
		}
		HashSet<long>? accounts = null;
		HashSet<long>? characters = null;
		foreach (GameConnectionState conn in connections.Values)
		{
			if (conn.StreamBroken || conn.Disconnected.IsCancellationRequested)
			{
				continue;
			}
			long? accountId = conn.Session.AccountId;
			if (!accountId.HasValue)
			{
				continue;
			}
			accounts ??= new HashSet<long>();
			accounts.Add(accountId.Value);
			if (conn.Session.State == SessionState.CharacterSelected && conn.Session.SelectedCharacterId is long charId && charId > 0)
			{
				characters ??= new HashSet<long>();
				characters.Add(charId);
			}
		}
		return (accounts?.Count ?? 0, characters?.Count ?? 0);
	}

	public async Task NotifyOdysseyCreationLimitsChangedAsync(CancellationToken ct, bool holdOperationGate = true)
	{
		if (Odyssey == null || _activeGameConnections == null)
		{
			return;
		}
		SemaphoreSlim gate = (holdOperationGate ? GameDispatcher.OperationGate : null);
		if (gate != null)
		{
			await gate.WaitAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		try
		{
			GameConnectionState[] array = _activeGameConnections.Values.ToArray();
			foreach (GameConnectionState conn in array)
			{
				if (!conn.Disconnected.IsCancellationRequested && conn.Session.State == SessionState.RosterReady && conn.Session.AccountId.HasValue)
				{
					try
					{
						await Odyssey.SendAccountAsync(conn, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					catch (Exception ex) when (!(ex is OperationCanceledException))
					{
						Log.Write(LogLevel.Warn, "ODYSSEY", "推送奥德赛开关变更失败: " + ex.Message, conn.ConnectionId);
					}
				}
			}
		}
		finally
		{
			gate?.Release();
		}
	}

	private ServerComposition(ServerConfig config, ServerLog log, string advertiseAddress, SqliteConnectionFactory database, AccountService accounts, ChannelCatalog catalog, LogicalSessionStore sessions, ChannelDispatcher channelDispatcher, GameDispatcher gameDispatcher)
	{
		Config = config;
		Log = log;
		AdvertiseAddress = advertiseAddress;
		Database = database;
		Accounts = accounts;
		Catalog = catalog;
		Sessions = sessions;
		ChannelDispatcher = channelDispatcher;
		GameDispatcher = gameDispatcher;
	}

	public static ServerComposition Create(ServerConfig config)
	{
		return CreateCore(config, auditFixtures: false, Array.Empty<Func<Cn115RaidModuleContext, ICn115RaidModule>>());
	}

	public static ServerComposition Create(ServerConfig config, IReadOnlyList<Func<Cn115RaidModuleContext, ICn115RaidModule>> raidModuleFactories)
	{
		return CreateCore(config, auditFixtures: false, raidModuleFactories);
	}

	public static ServerComposition CreateForAudit(ServerConfig config)
	{
		if (!PvfAuditFixtures.Installed)
		{
			throw new InvalidOperationException("Audit fixtures must be explicitly installed by a test executable");
		}
		return CreateCore(config, auditFixtures: true, Array.Empty<Func<Cn115RaidModuleContext, ICn115RaidModule>>());
	}

	public static ServerComposition CreateForAudit(ServerConfig config, IReadOnlyList<Func<Cn115RaidModuleContext, ICn115RaidModule>> raidModuleFactories)
	{
		if (!PvfAuditFixtures.Installed)
		{
			throw new InvalidOperationException("Audit fixtures must be explicitly installed by a test executable");
		}
		return CreateCore(config, auditFixtures: true, raidModuleFactories);
	}

	private static ServerComposition CreateCore(ServerConfig config, bool auditFixtures, IReadOnlyList<Func<Cn115RaidModuleContext, ICn115RaidModule>> raidModuleFactories)
	{
		ArgumentNullException.ThrowIfNull(raidModuleFactories, "raidModuleFactories");
		Cn110ActivityReliefR1700.Configure(config.Game.ActivityRelief);
		ModernRaidRun.AllowSmallGroupStart = true;
		RaidRun.AllowSmallGroupStart = true;
		string text = config.ResolveAdvertiseAddress().ToString();
		ServerLog log = new ServerLog(config.ResolvePath(config.Diagnostics.LogDirectory), config.Diagnostics.DumpMaxBytes, config.Diagnostics.CaptureWire, config.ClientProfile, config.Diagnostics.LogPackets);
		PvfGameContent live = null;
		Cn115LegionPreparation legions = null;
		Cn115Season seasonLevel = null;
		Cn115RaidPreparation raidPreparation = null;
		Cn115RaidModuleRegistry raidModules = new Cn115RaidModuleRegistry(Array.Empty<ICn115RaidModule>());
		Cn115TotalWarPreparation totalWar = null;
		Cn115MeisterPreparation meister = null;
		Cn115CastlePreparation castle = null;
		Cn115OculusPreparation oculus = null;
		Cn115NativeGuildService nativeGuild = null;
		Cn110MercenaryGroupService cn110MercenaryGroupService = null;
		Cn110BufferRentalService bufferRental = null;
		Cn110ParadoxCommandsR25 cn110ParadoxCommandsR = null;
		Cn115WatcherGauge watcherGauge = null;
		Cn115ArbitratorGauge arbitratorGauge = null;
		Cn115AsrahanLibraryGauge asrahanLibraryGauge = null;
		Cn115BlackPurgatoryPreparation blackPurgatory = null;
		Cn115TayberrsPreparation tayberrs = null;
		Cn115RubyCursePreparation rubyCurse = null;
		Cn115AssaultPreparation assault = null;
		Cn115WatcherPreparation watcher = null;
		Cn115ArbitratorPreparation arbitrator = null;
		Cn115AsrahanLibraryPreparation asrahanLibrary = null;
		Cn115AsrahanScriptoriumPreparation asrahanScriptorium = null;
		Cn115DazzlementPreparation dazzlement = null;
		PvfDazzlementAdventure dazzlementScenes = null;
		Cn115GravePreparation grave = null;
		Cn115OriginPreparation origin = null;
		PvfOriginAdventure originScenes = null;
		Cn115InflorescencePreparation inflorescence = null;
		PvfLegacyRaidAdventure inflorescenceScenes = null;
		PvfGraveAdventure graveScenes = null;
		Cn115GriefPreparation grief = null;
		PvfGriefAdventure griefScenes = null;
		Cn115SpiritHeavenPreparation spiritHeaven = null;
		PvfSpiritHeavenAdventure spiritHeavenScenes = null;
		PvfLegacyRaidAdventure arbitratorScenes = null;
		PvfLegacyRaidAdventure asrahanLibraryScenes = null;
		PvfLegacyRaidAdventure asrahanScriptoriumScenes = null;
		Cn115AsrahanPrePreparation asrahanPre = null;
		PvfAsrahanPreAdventure asrahanPreScenes = null;
		Dictionary<string, PvfLegacyRaidScene> asrahanPreTemplates = new Dictionary<string, PvfLegacyRaidScene>();
		Cn115Conquest115Preparation conquest115 = null;
		Cn115BorderlineRuntime? borderline = null;
		PvfConquest115Adventure conquest115Scenes = null;
		Cn115StormPreparation storm = null;
		PvfLegacyRaidAdventure stormScenes = null;
		PvfLegacyRaidAdventure watcherScenes = null;
		PvfLegacyRaidAdventure assaultScenes = null;
		PvfRubyCurseAdventure rubyScenes = null;
		PvfLegacyRaidAdventure tayberrsScenes = null;
		PvfLegacyRaidAdventure blackPurgatoryScenes = null;
		Dictionary<(int Mode, int Maze), PvfLegacyRaidScene> blackPurgatoryTemplates = new Dictionary<(int, int), PvfLegacyRaidScene>();
		PvfOculusAdventure oculusScenes = null;
		Dictionary<int, PvfOculusTemplate> oculusTemplates = new Dictionary<int, PvfOculusTemplate>();
		List<Cn115SeonPreparation> seon = new List<Cn115SeonPreparation>();
		PvfSeonAdventure seonScenes = null;
		PvfCastleAdventure castleScenes = null;
		PvfMeisterAdventure meisterScenes = null;
		try
		{
			if (!auditFixtures)
			{
				live = new PvfGameContent(PvfContentSource.OpenAsync(config.RequireClientDirectory(), config.ResolvePvfCacheDirectory()).GetAwaiter().GetResult());
				live.Documents.Index("equipment");
				live.Documents.Index("stackable");
				live.Documents.Index("quest");
				live.GetPvfCharacterStats();
				live.GetPvfEquipmentArmory();
				live.GetPvfEquipment115();
				live.Install();
				log.Write(LogLevel.Info, "PVF", "pinned=" + live.Source.Fingerprint + " cache=" + live.Source.CachePath);
			}
			SqliteConnectionFactory database = new SqliteConnectionFactory(config.ResolveDatabasePath());
			Cn115DungeonGuides dungeonGuides = new Cn115DungeonGuides(new SqliteDungeonGuideStore(database), log)
			{
				CharacterOptions = new Cn115CharacterOptions(new SqliteCharacterOptionStore(database), log)
			};
			int num = new SqliteBootstrapStore(database).Migrate();
			log.Write(LogLevel.Info, "STORE", $"存档 {database.DatabasePath} schema v{num}");
			AccountService accountService = new AccountService(new SqliteAccountStore(database), config.BuildAccountOptions());
			int num2 = accountService.PurgeExpiredSessions();
			if (num2 > 0)
			{
				log.Write(LogLevel.Info, "STORE", $"清理过期登录会话 {num2} 条");
			}
			ChannelCatalog channelCatalog = new ChannelCatalog(config.BuildDirectory(text), LoadScript(config, log, (live == null) ? null : new PvfStringTable(live.Documents)));
			ChannelSessionKeyProvider keys = new ChannelSessionKeyProvider(config.Channel.KeySuffix);
			LogicalSessionStore sessions = new LogicalSessionStore(TimeSpan.FromMinutes(Math.Max(1, config.Login.LogicalSessionIdleMinutes)));
			ChannelServices services = new ChannelServices(channelCatalog, keys, config.BuildChannelOptions(), accountService, log);
			GameServices gameServices = new GameServices(channelCatalog, config.BuildGameOptions(text, LoadKeyBlob(config, log), LoadHexPacket(config, log)), log);
			SqliteCharacterStore characters = new SqliteCharacterStore(database);
			PvfContentStore content = ((!config.Game.Bootstrap.EquipmentEnabled) ? null : (live?.Items ?? new PvfContentStore(config.ResolvePath(config.Game.Bootstrap.EquipmentContentPath))));
			bool flag = config.Game.Bootstrap.ItemRuntimeEnabled || config.Game.Bootstrap.ShopPurchaseEnabled;
			PvfContentStore pvfContentStore = ((!flag) ? null : (live?.Items ?? new PvfContentStore(config.ResolvePath(config.Game.Bootstrap.ShopStackablePath))));
			string extraProductsPath = (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DFO_SHOP_EXTRA")) ? config.ResolvePath("shop-extra.json") : null);
			Cn115CashShopCatalog cn115CashShopCatalog = (flag ? new Cn115CashShopCatalog(live?.Shop ?? PvfFixture(config.ResolvePath(config.Game.Bootstrap.ShopCatalogPath)), extraProductsPath) : null);
			if (cn115CashShopCatalog != null && cn115CashShopCatalog.ExtraProductsLoaded > 0)
			{
				log.Write(LogLevel.Info, "SHOP", $"已加载扩展商城条目 {cn115CashShopCatalog.ExtraProductsLoaded} 项（来源：{cn115CashShopCatalog.ExtraProductsSource}）");
			}
			ITitleCatalogCn115 titleCatalog = ((content != null) ? new PvfTitleCatalogCn115((int id) => content.FindEquipment(id)) : null);
			Cn115TitleWire110Store titleBookStore = new Cn115TitleWire110Store(database, 10, titleCatalog);
			titleBookStore.EnsureSchema();
			Cn115TitleAchievementStore titleAchievementStore = new Cn115TitleAchievementStore(database);
			titleAchievementStore.EnsureSchema();
			Cn115EliteCompanionStore eliteCompanionStore = new Cn115EliteCompanionStore(database);
			eliteCompanionStore.EnsureSchema();
			Cn115FameMaximumStore fameMaximumStore = new Cn115FameMaximumStore(database);
			fameMaximumStore.EnsureSchema();
			PvfTitleCollectionCatalog titleCollectionCatalog = null;
			Cn115TitleAchievementCatalog titleAchievementCatalog = null;
			if (live != null)
			{
				try
				{
					titleCollectionCatalog = PvfTitleCollectionCatalog.FromContent(live.TitleBook);
					int value = titleBookStore.RestoreCatalogMappings(titleCollectionCatalog);
					log.Write(LogLevel.Info, "TITLE-110", $"称号簿目录就绪：entries={titleCollectionCatalog.Count} restoredWildcards={value}");
				}
				catch (Exception ex) when (!(ex is OperationCanceledException))
				{
					log.Write(LogLevel.Warn, "TITLE-110", "称号簿 PVF 目录加载失败，将按客户端坐标工作: " + ex.Message);
				}
				try
				{
					titleAchievementCatalog = Cn115TitleAchievementCatalog.LoadFromPvf(live.Source);
					log.Write(LogLevel.Info, "TITLE-ACHIEVEMENT", $"称号成就目录就绪：quests={titleAchievementCatalog.Count}");
				}
				catch (Exception ex2) when (!(ex2 is OperationCanceledException))
				{
					log.Write(LogLevel.Warn, "TITLE-ACHIEVEMENT", "称号成就 PVF 目录加载失败: " + ex2.Message);
				}
			}
			Cn115BlackDiamond blackDiamond = new Cn115BlackDiamond(new SqliteBlackDiamondStore(database));
			Cn115Premiums cn115Premiums = ((cn115CashShopCatalog != null) ? new Cn115Premiums(new SqlitePremiumStore(database), null, cn115CashShopCatalog.PremiumEffects) : null);
			PvfDevilContractCatalog pvfDevilContractCatalog = cn115CashShopCatalog?.DevilContracts;
			Cn115DevilContracts devilContracts = ((pvfDevilContractCatalog != null) ? new Cn115DevilContracts(new SqliteDevilContractStore(database), new SqliteInventoryStore(database), pvfDevilContractCatalog)
			{
				Log = log,
				OpaqueHeader = config.Game.Bootstrap.DevilContractOpaqueHeader,
				OpaqueRows = config.Game.Bootstrap.DevilContractOpaqueRows,
				QuestAssistantBonusPercent = config.Game.Bootstrap.QuestAssistantBonusPercent
			} : null);
			if (cn115Premiums != null)
			{
				cn115Premiums.DevilContracts = devilContracts;
			}
			object obj;
			if (content == null)
			{
				obj = null;
			}
			else
			{
				SqliteInventoryStore store = new SqliteInventoryStore(database);
				PvfContentStore content2 = content;
				Cn115BootstrapOptions bootstrap = config.Game.Bootstrap;
				PvfAvatarAbilityCatalog avatarAbilities = cn115CashShopCatalog?.AvatarAbilities;
				string text2 = ((live != null) ? "" : config.Game.Bootstrap.FameCatalogPath);
				obj = new Cn115Inventory(store, content2, bootstrap, avatarAbilities, cn115Premiums, pvfContentStore, (text2 != null) ? new PvfFameCatalog(live?.Fame ?? PvfFixture(config.ResolvePath(text2))) : null);
			}
			Cn115Inventory inventory = (Cn115Inventory)obj;
			Cn115RosterUnlocks rosterUnlocks = ((live == null) ? null : new Cn115RosterUnlocks(characters, live.GetPvfSpecialChannels()));
			if (inventory != null)
			{
				inventory.RosterUnlocks = rosterUnlocks;
				inventory.TitleUseItems = titleAchievementCatalog?.UseItems;
			}
			if (inventory != null)
			{
				inventory.BlackDiamond = blackDiamond;
			}
			if (inventory != null)
			{
				inventory.DevilContracts = cn115CashShopCatalog?.DevilContracts;
			}
			if (inventory != null && live != null)
			{
				inventory.SoleEquipment = new PvfSoleEquipmentCatalog(live.SoleEquipment);
			}
			if (inventory != null)
			{
				inventory.FameMaximum = fameMaximumStore;
			}
			if (inventory != null && live != null)
			{
				inventory.EquipmentPoints = new PvfEquipmentPointCatalog(live.Source, live.GetPvfEquipment115());
			}
			if (inventory != null && live != null)
			{
				JsonElement property = live.Weiyang.GetProperty("scripts").GetProperty("etc/gcontents/200618_miangdevilpalace/odddata.etc").GetProperty("tokens");
				inventory.WeiyangOdds = new PvfWeiyangOddCatalog(property);
				inventory.WeiyangFame = new PvfWeiyangFameCatalog(property, inventory.WeiyangOdds);
				inventory.SymbolFame = new PvfSymbolFameCatalog(live.Source);
				inventory.SeasonFame = new PvfSeasonFameCatalog(live.Source);
				inventory.OathReinforcementFameR1790 = new PvfOathReinforcementFameCatalog(live.Source);
				SqliteInventoryStore fameStoreR1724 = new SqliteInventoryStore(database);
				inventory.AccountExperience = (CharacterRecord character) => fameStoreR1724.SeasonExperienceR1724(character.AccountId);
			}
			Cn115ShopInventory cn115ShopInventory = ((flag && inventory != null) ? new Cn115ShopInventory(pvfContentStore, inventory, config.Game.Bootstrap) : null);
			if (devilContracts != null)
			{
				devilContracts.Delivery = cn115ShopInventory;
			}
			Cn115Storage cn115Storage = ((inventory != null && cn115ShopInventory != null) ? new Cn115Storage(new SqliteStorageStore(database, config.Game.Bootstrap.SelectionStorageCapacity), inventory, cn115ShopInventory, config.Game.Bootstrap, (live != null) ? new PvfStorageRules(live) : null) : null);
			if (inventory != null && cn115Storage != null && live != null)
			{
				inventory.EquipmentVault = new Cn110EquipmentVault(new SqliteDungeonGuideStore(database), new Lazy<ushort>(() => Cn110EquipmentVault.ReadDefault(live.Source.ReadCompiledTable("etc/unifiedoption/unifiedoption.ctp"))), cn115Storage);
			}
			string text3 = ((live != null) ? "" : config.Game.Bootstrap.SkillCatalogPath);
			PvfSkillCatalog pvfSkillCatalog = ((text3 != null) ? new PvfSkillCatalog(live?.Skills ?? PvfFixture(config.ResolvePath(text3))) : null);
			PvfAdventureTemplates pvfAdventureTemplates = ((live != null && config.Game.Bootstrap.QuestAdventureEnabled) ? (JsonSerializer.Deserialize<PvfAdventureTemplates>(File.ReadAllText(config.ResolvePath(config.AdventureProtocolPath)), ServerConfig.JsonOptions) ?? throw new InvalidDataException("Missing CN115 protocol envelopes")) : null);
			PvfAdventureCatalog pvfAdventureCatalog = (((object)pvfAdventureTemplates == null) ? null : live.Adventures(pvfAdventureTemplates, config.Game.Bootstrap.EnableExperimentalCheckpointQuests));
			PvfGmDropCatalog gmDropCatalog = ((live == null) ? null : new PvfGmDropCatalog(live, pvfAdventureCatalog)
			{
				LibraryOptions = config.Game.Bootstrap.AsrahanLibrary,
				WatcherOptions = config.Game.Bootstrap.WatcherRandom,
				WisdomOptions = config.Game.Bootstrap.Wisdom
			});
			Cn115GmDropRules cn115GmDropRules = new Cn115GmDropRules(database.DatabasePath, (DropRateState state) =>
			{
				gmDropCatalog?.Validate(state);
			}, new DungeonAccessSettings(IgnoreItemPeriodLimits: config.Game.Bootstrap.DefaultIgnoreItemPeriodLimits))
			{
				IsNormal105 = (uint id) =>
				{
					PvfGameContent pvfGameContent2 = live;
					string value4;
					return pvfGameContent2 != null && pvfGameContent2.Documents.Index("dungeon").TryGetValue((int)id, out value4) && PvfGmDropCatalog.IsNormal105(value4);
				}
			};
			if (devilContracts != null)
			{
				devilContracts.GmDrops = cn115GmDropRules;
			}
			Lazy<PvfGmDungeonCatalog> gmDungeonCatalog = ((live == null) ? null : new Lazy<PvfGmDungeonCatalog>(() => new PvfGmDungeonCatalog(live)));
			Lazy<Cn115GmDungeonRules> gmDungeonRules = ((gmDungeonCatalog == null) ? null : new Lazy<Cn115GmDungeonRules>(() => new Cn115GmDungeonRules(database.DatabasePath + ".dungeon-rules.json", gmDungeonCatalog.Value)));
			Cn115GmDungeonUsage gmUsage = ((gmDungeonRules == null) ? null : new Cn115GmDungeonUsage(new SqliteDungeonUsageStore(database), (uint dungeon) => (!File.Exists(database.DatabasePath + ".dungeon-rules.json")) ? new GmDungeonUsagePolicy() : gmDungeonRules.Value.UsagePolicy(dungeon, (string message) =>
			{
				log.Write(LogLevel.Warn, "GM", message);
			}), live.GetDungeonPotions().Items));
			QuestAdventureProfile[] array = ((config.Game.Bootstrap.QuestAdventureEnabled && live == null) ? LoadAdventureProfiles(config.ResolvePath(config.Game.Bootstrap.QuestAdventurePath)) : Array.Empty<QuestAdventureProfile>());
			QuestAdventureProfile[] array2 = pvfAdventureCatalog?.Quests;
			if (array2 == null)
			{
				if (config.Game.Bootstrap.QuestAdventureEnabled)
				{
					string questAdventureCatalogPath = config.Game.Bootstrap.QuestAdventureCatalogPath;
					if (questAdventureCatalogPath != null)
					{
						array2 = LoadAdventureProfiles(config.ResolvePath(questAdventureCatalogPath));
						goto IL_16ddc;
					}
				}
				array2 = Array.Empty<QuestAdventureProfile>();
			}
			goto IL_16ddc;
			IL_d6b6:
			SqliteCharacterStore characters2 = characters;
			SqliteInventoryStore store2 = new SqliteInventoryStore(database);
			Cn115Inventory inventory2 = inventory;
			Cn115BootstrapOptions bootstrap2 = config.Game.Bootstrap;
			string text4 = ((live != null) ? "" : config.Game.Bootstrap.DanjinCatalogPath);
			Cn115ShopInventory cn115ShopInventory2;
			Cn115RandomBoxes cn115RandomBoxes = new Cn115RandomBoxes(characters2, store2, inventory2, cn115ShopInventory2, bootstrap2, (text4 != null) ? new PvfDanjinCatalog(live?.Danjin ?? PvfFixture(config.ResolvePath(text4))) : null, log, null, cn115CashShopCatalog.Premiums, cn115Premiums);
			Cn115ContentRewards lotteryRewards;
			cn115RandomBoxes.LotteryRewards = lotteryRewards;
			Cn115RandomBoxes cn115RandomBoxes2 = cn115RandomBoxes;
			List<IGameMessageHandler> handlers;
			Cn115Activities activities;
			Cn115BoostUpTraining training;
			Cn115SpecEvents cn115SpecEvents2;
			Cn115PassEvents passes;
			Cn115BoostUpPass boostUpPass;
			Cn115EpicGrowthSimulator simulator;
			Cn115ActivityEvents activityEvents;
			if (live != null)
			{
				handlers.Add(new Cn115DiamondVendingHandler(characters, new SqliteInventoryStore(database), inventory, cn115ShopInventory2, config.Game.Bootstrap, new PvfDiamondVendingCatalog(live), blackDiamond, cn115CashShopCatalog.Premiums, cn115Premiums, log));
				PvfStringTable activityStrings = new PvfStringTable(live.Documents);
				Lazy<PvfActivityCatalog?> activityCatalog = new Lazy<PvfActivityCatalog>(() =>
				{
					try
					{
						return live.Activities(activityStrings);
					}
					catch (Exception ex11)
					{
						log.Write(LogLevel.Warn, "GM", "PVF 活动目录不可用，只下发默认活动：" + ex11.Message);
						return (PvfActivityCatalog)null;
					}
				});
				ushort[] second = Cn115SpecialChannelEvents.Build(channelCatalog, live.GetPvfSpecialChannels(), live.GetPvfLegions());
				activities = new Cn115Activities(database.DatabasePath, cn115RandomBoxes2.DefaultEvents.Concat(second).Concat(Cn115WeiyangRuntime.TownEvents(live)).Concat(Cn110BoostUpActivityR56.Defaults(training, activityCatalog.Value)), () => activityCatalog.Value, null, config.Game.Bootstrap.RandomBoxEventColor, config.Game.Bootstrap.LocalPermanentItems);
				cn115RandomBoxes2.Activities = activities;
				Task.Run(() => activityCatalog.Value);
				Lazy<PvfActivityEventScripts?> activityScripts = new Lazy<PvfActivityEventScripts>(() =>
				{
					try
					{
						return live.ActivityEventScripts(activityStrings);
					}
					catch (Exception ex11)
					{
						log.Write(LogLevel.Warn, "ACTIVITY", "PVF 活动脚本不可用，活动领取不响应：" + ex11.Message);
						return (PvfActivityEventScripts)null;
					}
				});
				Cn115Activities activeEvents = activities;
				Lazy<PvfSpecEventScripts?> specScripts = new Lazy<PvfSpecEventScripts>(() =>
				{
					try
					{
						return live.SpecEventScripts(activityStrings);
					}
					catch (Exception ex11)
					{
						log.Write(LogLevel.Warn, "ACTIVITY", "PVF 特训任务脚本不可用，任务活动不响应：" + ex11.Message);
						return (PvfSpecEventScripts)null;
					}
				});
				Cn115SpecEvents cn115SpecEvents = new Cn115SpecEvents(new SqliteActivityEventStore(database), Cn115ActivityEvents.Planner(cn115ShopInventory2), () => specScripts.Value, () => activeEvents.ActiveIds().ToArray(), config.Game.Bootstrap.Fatigue, log);
				cn115SpecEvents.LocalPermanentItems = config.Game.Bootstrap.LocalPermanentItems;
				cn115SpecEvents.CompletedQuests = characters.CompletedQuests;
				cn115SpecEvents2 = cn115SpecEvents;
				Lazy<PvfPassEvents?> passScripts = new Lazy<PvfPassEvents>(() =>
				{
					try
					{
						return live.PassEvents(activityStrings);
					}
					catch (Exception ex11)
					{
						log.Write(LogLevel.Warn, "ACTIVITY", "PVF 通行券脚本不可用，通行券不响应：" + ex11.Message);
						return (PvfPassEvents)null;
					}
				});
				SqliteFatigueStore sqliteFatigueStore = new SqliteFatigueStore(database);
				Cn115PassEvents cn115PassEvents = new Cn115PassEvents(new SqliteActivityEventStore(database), Cn115ActivityEvents.Planner(cn115ShopInventory2), () => passScripts.Value, () => activeEvents.ActiveIds().ToArray(), config.Game.Bootstrap.Fatigue, log);
				cn115PassEvents.FatigueLedger = sqliteFatigueStore.Find;
				cn115PassEvents.DailyPlayTaskLedger = (long _, long charId) => database.PlayTasks?.CountDailyCompleted(charId) ?? default((int, int));
				cn115PassEvents.LocalPermanentItems = config.Game.Bootstrap.LocalPermanentItems;
				passes = cn115PassEvents;
				handlers.Add(new Cn115PassClaimHandler(passes, characters, log));
				Lazy<PvfBoostUpPass?> boostUpPassScript = new Lazy<PvfBoostUpPass>(() =>
				{
					try
					{
						return live.BoostUpPass(activityStrings);
					}
					catch (Exception ex11)
					{
						log.Write(LogLevel.Warn, "ACTIVITY", "PVF 艾娜奇迹加速特训营脚本不可用，特训营不响应：" + ex11.Message);
						return (PvfBoostUpPass?)null;
					}
				});
				Cn115BoostUpTraining boostUpTraining = training;
				Cn115BoostUpPass cn115BoostUpPass = new Cn115BoostUpPass(new SqliteActivityEventStore(database), Cn115ActivityEvents.Planner(cn115ShopInventory2), () => boostUpPassScript.Value, () => activeEvents.ActiveIds().ToArray(), config.Game.Bootstrap.Fatigue, log);
				cn115BoostUpPass.IsEligible = ((boostUpTraining == null) ? null : ((Func<CharacterRecord, bool>)((CharacterRecord ch) => boostUpTraining.State(ch) != null)));
				boostUpPass = cn115BoostUpPass;
				Lazy<PvfEpicGrowthSimulator?> simulatorRules = new Lazy<PvfEpicGrowthSimulator>(() =>
				{
					try
					{
						return live.EpicGrowthSimulator(activityStrings);
					}
					catch (Exception ex11)
					{
						log.Write(LogLevel.Warn, "ACTIVITY", "PVF 星蕴石养成模拟机脚本不可用，模拟机不响应：" + ex11.Message);
						return (PvfEpicGrowthSimulator)null;
					}
				});
				Cn115SpecEvents bandEvents = cn115SpecEvents2;
				Cn115EpicGrowthSimulator cn115EpicGrowthSimulator = new Cn115EpicGrowthSimulator(new SqliteActivityEventStore(database), Cn115ActivityEvents.Planner(cn115ShopInventory2), () => simulatorRules.Value, () => activeEvents.ActiveIds().ToArray(), config.Game.Bootstrap.Fatigue, log);
				cn115EpicGrowthSimulator.FatigueBuffBought = (GameConnectionState connection, CharacterRecord character, CancellationToken ct) => bandEvents.RecordAsync(connection, character, "affected by other event", new int[2] { 2662, 3 }, ct);
				simulator = cn115EpicGrowthSimulator;
				activityEvents = new Cn115ActivityEvents(new SqliteActivityEventStore(database), Cn115ActivityEvents.Planner(cn115ShopInventory2), () => activityScripts.Value, () => activeEvents.ActiveIds().ToArray(), characters, config.Game.Bootstrap.Fatigue, log)
				{
					ActivityName = (int id) => activityCatalog.Value?.Find(id)?.Name,
					SpecEvents = cn115SpecEvents2,
					Passes = passes,
					Simulator = simulator,
					BoostUpPass = boostUpPass
				};
				if (training != null)
				{
					Lazy<PvfBoostUpCapsuleRewards?> capsuleRewards = new Lazy<PvfBoostUpCapsuleRewards>(() => live.BoostUpCapsuleRewards(activityStrings));
					training.Capsules = new Cn115BoostUpCapsules(new SqliteActivityEventStore(database), Cn115ActivityEvents.Planner(cn115ShopInventory2), () => capsuleRewards.Value, log);
					training.BoostUpPass = boostUpPass;
				}
			}
			handlers.Add(new Cn115RandomBoxHandler(cn115RandomBoxes2));
			handlers.Add(new Cn115DanjinJarHandler(cn115RandomBoxes2));
			handlers.Add(new Cn115NotebookHandler(cn115RandomBoxes2, 208));
			handlers.Add(new Cn115NotebookHandler(cn115RandomBoxes2, 1122));
			handlers.Add(new Cn115StarEmblemHandler(characters, inventory, new Cn115StarEmblems(new SqliteInventoryStore(database), pvfContentStore, config.Game.Bootstrap), config.Game.Bootstrap, log));
			PvfAmplificationCatalog amplification;
			Cn115Mail mail = new Cn115Mail(new SqliteInventoryStore(database), inventory, cn115ShopInventory2, content, pvfContentStore, amplification, (live != null) ? new PvfForgingCatalog(live.Forging) : null)
			{
				Weiyang = ((live == null) ? null : new Lazy<Cn115GmWeiyang>(() => new Cn115GmWeiyang(live, inventory, new SqliteInventoryStore(database), Cn115WeiyangLootOptions.Load(config.ResolvePath("weiyang-loot.json")).CompassTailHex)))
			};
			Cn110EconomicWireReplayR130.Configure(database);
			Cn110CharacterLifecycleReplayR143.Configure(database);
			Cn110SkillWireReplayR139.Configure(database);
			Cn110SkillAtomicReplayR140.Configure(database);
			Cn110MailReplayWireR126 mailReplayR = new Cn110MailReplayWireR126(mail, new Cn110MailReplayStoreR126(database, TimeProvider.System));
			foreach (Cn115PartyCreateHandler item3 in handlers.OfType<Cn115PartyCreateHandler>())
			{
				item3.MailReplayR126 = mailReplayR;
			}
			ushort[] array3 = new ushort[2] { 95, 96 };
			ushort[] array4 = array3;
			foreach (ushort opcode in array4)
			{
				handlers.Add(new Cn115MailHandler(opcode, mail, characters, inventory, log));
			}
			handlers.Add(new Cn115ArmoryCreationHandler(characters, new Cn115ArmoryCreation(new SqliteInventoryStore(database), inventory, cn115ShopInventory2, config.Game.Bootstrap, cn115Storage), inventory, config.Game.Bootstrap, log)
			{
				Storage = cn115Storage
			});
			PvfSoleEquipmentCatalog soleEquipment = inventory.SoleEquipment;
			if (soleEquipment != null)
			{
				Cn115SoleEquipment service = new Cn115SoleEquipment(new SqliteInventoryStore(database), inventory, cn115ShopInventory2, config.Game.Bootstrap, soleEquipment);
				inventory.SoleEquipmentService = service;
				ushort[] array5 = new ushort[3] { 2289, 2290, 2475 };
				ushort[] array6 = array5;
				foreach (ushort op in array6)
				{
					handlers.Add(new Cn115SoleEquipmentHandler(op, characters, service, inventory, config.Game.Bootstrap, log, cn115Storage));
				}
			}
			Cn110EquipmentBulkPayments bulkPayments;
			Cn115RaidRecruitment raidRecruitment;
			Cn115StackableMovement stacks;
			Cn115RubyCursePackages rubyPackages;
			PvfQuestChain pvfQuestChain;
			checked
			{
				if (live != null)
				{
					if (pvfSkillCatalog != null)
					{
						handlers.Add(new Cn115EquipmentInheritanceHandler(characters, new Cn115EquipmentInheritance(new SqliteInventoryStore(database), content, pvfContentStore, new PvfEquipmentInheritance(live.EquipmentUpgrade, pvfSkillCatalog), inventory)
						{
							BulkPayments = bulkPayments
						}, inventory, config.Game.Bootstrap, log));
					}
					Cn115NpcFavor cn115NpcFavor = new Cn115NpcFavor(new SqliteInventoryStore(database), new SqliteNpcFavorStore(database), cn115ShopInventory2, new PvfNpcFavorCatalog(live.Source), config.Game.Bootstrap);
					inventory.NpcFavor = cn115NpcFavor;
					PvfEmblemUpgradeCatalog catalog = new PvfEmblemUpgradeCatalog(live.Source);
					handlers.Add(new Cn115AvatarDisjointHandler(characters, new Cn115AvatarDisjoint(new SqliteInventoryStore(database), inventory, cn115ShopInventory2, new PvfAvatarDisjointCatalog(live)), inventory, log));
					inventory.TownBotShop = cn115CashShopCatalog;
					inventory.TownBotAvatars = new PvfAvatarRecastCatalog(live);
					handlers.Add(new Cn115AvatarRecastHandler(characters, new Cn115AvatarRecast(new SqliteInventoryStore(database), inventory, cn115ShopInventory2, inventory.TownBotAvatars), inventory, log));
					inventory.AccountCommonItemsEnabled = true;
					inventory.ArtifactAvatars = new Cn115ArtifactAvatars(inventory);
					handlers.Add(new Cn115ArtifactAvatarHandler(characters, inventory, inventory.ArtifactAvatars, log));
					Cn115EmblemUpgrade cn115EmblemUpgrade = new Cn115EmblemUpgrade(new SqliteInventoryStore(database), new SqliteEmblemUpgradeStore(database), cn115ShopInventory2, catalog, config.Game.Bootstrap);
					inventory.EmblemUpgrade = cn115EmblemUpgrade;
					handlers.Add(new Cn115EmblemUpgradeHandler(characters, cn115EmblemUpgrade, inventory, config.Game.Bootstrap, log));
					handlers.Add(new Cn115EmblemDisjointHandler(characters, new Cn115EmblemDisjoint(new SqliteInventoryStore(database), cn115ShopInventory2, catalog, config.Game.Bootstrap), inventory, config.Game.Bootstrap, log));
					PvfSymbolEmblemResonanceCatalog symbolResonanceCatalog = new PvfSymbolEmblemResonanceCatalog(live.Source);
					Cn115SymbolEmblemResonance symbolResonance = new Cn115SymbolEmblemResonance(new SqliteInventoryStore(database), new SqliteSymbolEmblemResonanceStore(database), cn115ShopInventory2, symbolResonanceCatalog, config.Game.Bootstrap);
					inventory.SymbolEmblemResonance = symbolResonance;
					handlers.Add(new Cn115SymbolEmblemResonanceHandler(SymbolEmblemResonanceCn115.StartOpCode, characters, symbolResonance, inventory, config.Game.Bootstrap, log, mail));
					handlers.Add(new Cn115SymbolEmblemResonanceHandler(SymbolEmblemResonanceCn115.AttemptOpCode, characters, symbolResonance, inventory, config.Game.Bootstrap, log, mail));
					Cn115OathSelection cn115OathSelection = new Cn115OathSelection(new SqliteOathSelectionStore(database), new SqliteInventoryStore(database), new PvfOathSelectionCatalog(live.Source), config.Game.Bootstrap)
					{
						EquipmentRarity = item => inventory.Equipment(item) is { } record
							? (int)PvfNpcShopCatalog.Scalar(record, "[rarity]") : -1
					};
					inventory.OathSelection = cn115OathSelection;
					handlers.Add(new Cn115OathSelectionHandler(characters, cn115OathSelection, config.Game.Bootstrap, log));
					PvfSeasonLevelCatalog pvfSeasonLevelCatalog = new PvfSeasonLevelCatalog(live.Source);
					log.Write(ProtocolLogLevel.Info, "CN115-SEASON", $"PVF season={pvfSeasonLevelCatalog.SeasonId} minLevel={pvfSeasonLevelCatalog.MinimumCharacterLevel} maxOath={pvfSeasonLevelCatalog.MaximumOathAcquisitions} oathItems={pvfSeasonLevelCatalog.OathEquipment.Length} rewards={pvfSeasonLevelCatalog.LevelRewards.Length} dungeons={pvfSeasonLevelCatalog.Dungeons.Count} raidAreas={pvfSeasonLevelCatalog.RaidAreas.Count} penaltyRanges={pvfSeasonLevelCatalog.PenaltyRanges.Length}");
					SqliteSeasonStore sqliteSeasonStore = new SqliteSeasonStore(database);
					int num5 = sqliteSeasonStore.RepairWeeklySourceTypes(pvfSeasonLevelCatalog.SeasonId, from kv in pvfSeasonLevelCatalog.RaidAreas
						where kv.Value.Type == "legion"
						select kv.Key, from kv in pvfSeasonLevelCatalog.RaidAreas
						where kv.Value.Type == "raid"
						select kv.Key);
					if (num5 > 0)
					{
						log.Write(ProtocolLogLevel.Info, "CN115-SEASON", $"Repaired {num5} legacy account_season_week source_type row(s)");
					}
					Cn115Season cn115Season = new Cn115Season(sqliteSeasonStore, inventory, cn115ShopInventory2, pvfSeasonLevelCatalog, log, inventory.Fame);
					inventory.SeasonLevel = cn115Season;
					seasonLevel = cn115Season;
					if (legions != null)
					{
						legions.SeasonClear = (CharacterRecord seasonCharacter, int raidArea, string difficulty, string seasonRun) =>
						{
							byte b;
							switch (difficulty)
							{
							case "normal":
							case "solo":
								b = 0;
								break;
							case "expert":
							case "hard":
								b = 1;
								break;
							case "single":
							case "master":
								b = 2;
								break;
							case "king":
							case "match":
								b = 3;
								break;
							default:
								b = 0;
								break;
							}
							byte difficulty2 = b;
							cn115Season.OnRaidClear(seasonCharacter, (uint)raidArea, difficulty2, seasonRun);
						};
						legions.SeasonNotify = async (GameConnectionState seasonConnection, CharacterRecord seasonCharacter, CancellationToken seasonToken) =>
						{
							await cn115Season.SendAsync(seasonConnection, seasonCharacter, seasonToken).ConfigureAwait(continueOnCapturedContext: false);
							await inventory.RefreshAsync(seasonConnection, seasonCharacter, seasonToken, includeBuffSwap: false, includeOath: false).ConfigureAwait(continueOnCapturedContext: false);
						};
					}
					if (raidPreparation != null)
					{
						raidPreparation.SeasonRaidClear = (CharacterRecord seasonCharacter, int raidId, string difficulty, string seasonRun) =>
						{
							byte b;
							switch (difficulty)
							{
							case "normal":
							case "solo":
								b = 0;
								break;
							case "expert":
							case "hard":
								b = 1;
								break;
							case "single":
							case "master":
								b = 2;
								break;
							case "king":
							case "match":
								b = 3;
								break;
							default:
								b = 0;
								break;
							}
							byte difficulty2 = b;
							cn115Season.OnRaidClear(seasonCharacter, (uint)raidId, difficulty2, seasonRun);
						};
						raidPreparation.SeasonRaidNotify = async (GameConnectionState seasonConnection, CharacterRecord seasonCharacter, CancellationToken seasonToken) =>
						{
							await cn115Season.SendAsync(seasonConnection, seasonCharacter, seasonToken).ConfigureAwait(continueOnCapturedContext: false);
							await inventory.RefreshAsync(seasonConnection, seasonCharacter, seasonToken, includeBuffSwap: false, includeOath: false).ConfigureAwait(continueOnCapturedContext: false);
						};
					}
					handlers.Add(new Cn115SeasonStageHandler(characters, cn115Season, log));
					handlers.Add(new Cn115SeasonOathHandler(characters, cn115Season, log));
					PvfSkyExplorationCatalog pvfSkyExplorationCatalog = PvfSkyExplorationCatalog.TryLoad(live.Source, live.Items, new PvfStringTable(live.Documents).Expand);
					if (pvfSkyExplorationCatalog != null)
					{
						SqliteSkyExplorationStore sqliteSkyExplorationStore = new SqliteSkyExplorationStore(database);
						sqliteSkyExplorationStore.EnsureSchema();
						Cn115SkyExploration cn115SkyExploration = new Cn115SkyExploration(sqliteSkyExplorationStore, new SqliteInventoryStore(database), inventory, cn115ShopInventory2, config.Game.Bootstrap, pvfSkyExplorationCatalog, log);
						cn115SkyExploration.Storage = cn115Storage;
						cn115SkyExploration.Mail = mail;
						Cn115SkyExploration cn115SkyExploration2 = cn115SkyExploration;
						inventory.SkyExploration = cn115SkyExploration2;
						handlers.Add(new Cn115SkyExplorationHandler(2425, characters, cn115SkyExploration2, log));
						handlers.Add(new Cn115SkyExplorationHandler(2426, characters, cn115SkyExploration2, log));
						handlers.Add(new Cn115SkyExplorationHandler(2427, characters, cn115SkyExploration2, log));
						log.Write(ProtocolLogLevel.Info, "SKY-EXPLORATION", $"光辉蹊径就绪：routes={pvfSkyExplorationCatalog.Routes.Count} accelItem={pvfSkyExplorationCatalog.AccelMaterialItemId} reduce={pvfSkyExplorationCatalog.AccelReduceSeconds}s");
					}
					Cn115KnightShields cn115KnightShields = new Cn115KnightShields(new SqliteInventoryStore(database), characters, inventory, new PvfKnightShieldCatalog(live), config.Game.Bootstrap);
					inventory.KnightShields = cn115KnightShields;
					handlers.Add(new Cn115KnightShieldsHandler(characters, cn115KnightShields, log));
					PvfCreatureGrowthCatalog pvfCreatureGrowthCatalog = new PvfCreatureGrowthCatalog(live.Source);
					inventory.Creatures = new Cn115Creatures(new SqliteCreatureStore(database), inventory, pvfCreatureGrowthCatalog, config.Game.Bootstrap);
					handlers.Add(new Cn110CreatureHatchHandler(characters, new SqliteInventoryStore(database), inventory, pvfCreatureGrowthCatalog.Find, log));
					handlers.Add(new Cn110CreatureRenameHandler(characters, new SqliteInventoryStore(database), new SqliteCreatureStore(database), inventory, cn115ShopInventory2, pvfCreatureGrowthCatalog.Find, pvfCreatureGrowthCatalog.Level, new PvfStringTable(live.Documents).Expand, log));
					log.Write(ProtocolLogLevel.Info, "CREATURE", "Local non-official test rules: creature experience is committed with actual charged fatigue; online worn dungeon creature loses 60 satiety/hour, other carried creatures recover 10/hour; feed restores 100 and worn creature auto-feeds at 10 or less. Equipping a current PVF egg to slot 26 hatches it using its verified output as a local compatibility rule.");
					handlers.Add(new Cn115NpcFavorHandler(characters, cn115NpcFavor, inventory, config.Game.Bootstrap, log));
					if (cn115Premiums != null)
					{
						Cn115CubeContract cn115CubeContract = new Cn115CubeContract(new SqliteCubeContractStore(database), new SqlitePremiumStore(database), new SqliteInventoryStore(database), new PvfCubeContractCatalog(live.Source), config.Game.Bootstrap);
						inventory.CubeContract = cn115CubeContract;
						cn115Premiums.CubeContract = cn115CubeContract;
						handlers.Add(new Cn115CubeContractHandler(characters, cn115CubeContract, inventory, config.Game.Bootstrap, log));
					}
				}
				handlers.Add(new Cn115PrimerTransformHandler(characters, new Cn115PrimerTransform(new SqliteInventoryStore(database), inventory, cn115ShopInventory2, config.Game.Bootstrap)
				{
					BulkPayments = bulkPayments,
					AwakeningCatalog = live?.GetPvfEquipment115()
				}, inventory, config.Game.Bootstrap, log)
				{
					Storage = cn115Storage
				});
				var armoryTransform = new Cn115ArmoryTransform(new SqliteInventoryStore(database), inventory, cn115ShopInventory2, config.Game.Bootstrap, cn115Storage)
				{
					Training = training
				};
				handlers.Add(new Cn115ArmoryTransformHandler(characters, armoryTransform, inventory, config.Game.Bootstrap, log)
				{
					Storage = cn115Storage
				});
				if (live != null && pvfContentStore != null)
				{
					handlers.Add(new Cn115HolyEquipmentHandler(characters, armoryTransform, inventory, log));
					var morphStore = new SqliteInventoryStore(database);
					var morph = new Cn115WeaponMorph(morphStore, inventory, config.Game.Bootstrap, TimeProvider.System)
						{ Restricted = item => training?.Restrictions?.Read(item) != null };
					handlers.Add(new Cn115WeaponMorphHandler(characters, morphStore, inventory, morph, log));
					log.Write(ProtocolLogLevel.Info, "WEAPON-MORPH", "Weapon Morph 1.0.2 active");
				}
				string text5 = ((live != null) ? "" : config.Game.Bootstrap.DisjointCatalogPath);
				if (text5 != null)
				{
					inventory.AutoArmory = new Cn110AutoArmory(new SqliteInventoryStore(database), new SqliteDungeonGuideStore(database), inventory, cn115ShopInventory2, new Cn115DisjointRules(live?.Disjoint ?? PvfFixture(config.ResolvePath(text5)), config.Game.Bootstrap.DisjointHighGroupAt115), log, config.Game.Bootstrap.NpcSellPermille);
					handlers.Add(new Cn115DisjointHandler(characters, new SqliteInventoryStore(database), inventory, cn115ShopInventory2, content, new Cn115DisjointRules(live?.Disjoint ?? PvfFixture(config.ResolvePath(text5)), config.Game.Bootstrap.DisjointHighGroupAt115), new PvfDisjointNpcCatalog(live?.DisjointNpcs ?? PvfFixture(config.ResolvePath(config.Game.Bootstrap.DisjointNpcCatalogPath))), log, config.Game.Bootstrap.NpcSellPermille, (live == null) ? null : new PvfWeiyangDisjointCatalog(live.Weiyang.GetProperty("scripts").GetProperty("etc/gcontents/200618_miangdevilpalace/miangdevilpalacedisjointdata.etc").GetProperty("tokens")))
					{
						Training = training
					});
				}
				ushort[] array7 = new ushort[2] { 2345, 2363 };
				foreach (ushort num7 in array7)
				{
					bool flag2 = num7 == 2363;
					string section = (flag2 ? "delezie weapon material" : "void soul");
					if (inventory.Armory.Catalog.Rules.GetProperty("journal").EnumerateArray().Any((JsonElement n) => n.GetProperty("name").GetString() == section))
					{
						Cn110ArmoryExtraction cn110ArmoryExtraction = new Cn110ArmoryExtraction(new SqliteInventoryStore(database), new Cn110ArmoryTransactions(database), inventory, cn115ShopInventory2, config.Game.Bootstrap, new Cn110ExtractionCatalog(inventory.Armory.Catalog.Rules, flag2, live?.BoostUpTrainingGroups()), flag2, cn115Storage);
						handlers.Add(new Cn110ArmoryExtractionHandler(num7, characters, cn110ArmoryExtraction, inventory, log, cn115Storage));
						if (flag2)
						{
							inventory.Armory.SendExtractionUsage = cn110ArmoryExtraction.SendUsageAsync;
						}
					}
				}
				string text6 = ((live != null) ? "" : config.Game.Bootstrap.NpcShopCatalogPath);
				if (text6 != null)
				{
					PvfNpcShopCatalog npcCatalog = new PvfNpcShopCatalog(live?.NpcShop ?? PvfFixture(config.ResolvePath(text6)));
					ushort[] array8 = new ushort[3] { 21, 22, 707 };
					ushort[] array9 = array8;
					foreach (ushort opcode2 in array9)
					{
						handlers.Add(new Cn115NpcShopHandler(opcode2, characters, new SqliteInventoryStore(database), new SqliteCashShopStore(database), inventory, cn115ShopInventory2, content, npcCatalog, log, config.Game.Bootstrap.NpcSellPermille)
						{
							NpcAllowed = (GameConnectionState c, uint npc) =>
							{
								Cn115OculusPreparation cn115OculusPreparation = oculus;
								return (cn115OculusPreparation == null || cn115OculusPreparation.AllowsShop(c, npc)) && (raidRecruitment?.Legacy?.AllowsShop(c, npc, npcCatalog) ?? (!npcCatalog.IsPreyMerchant(npc)));
							},
							PurchaseOffset = TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes),
							GmDrops = cn115GmDropRules,
							PurchaseDay = new Cn115Fatigue(new SqliteFatigueStore(database), config.Game.Bootstrap.Fatigue)
							{
								PrepareCreatureExperience = (long account, long id, uint amount) =>
								{
									CharacterRecord characterRecord = characters.Find(account, id);
									return ((object)characterRecord == null) ? null : inventory?.Creatures?.PrepareFatigue(characterRecord, amount);
								},
								GmDrops = cn115GmDropRules,
								Premiums = cn115Premiums,
								BlackDiamond = blackDiamond
							}.Day,
							PurchaseWeek = ((live == null) ? null : ((Func<DateTimeOffset, string>)((DateTimeOffset now) => live.GetPvfSpecialChannels().Week(now, TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes), TimeSpan.FromHours(config.Game.Bootstrap.Fatigue.ResetHour)))))
						});
					}
				}
				stacks = new Cn115StackableMovement(new SqliteInventoryStore(database), cn115ShopInventory2, config.Game.Bootstrap);
				if (devilContracts != null)
				{
					handlers.Add(devilContracts);
					handlers.Add(new Cn115DevilStaminaHandler(new SqliteInventoryStore(database), devilContracts));
				}
				if (live != null)
				{
					handlers.Add(new Cn110EquipmentRepairHandler(characters, new SqliteInventoryStore(database), inventory, () => Cn110RepairPricing.FromContent(live), log, (devilContracts == null) ? null : new Cn115DevilRepairHandler(characters, new SqliteInventoryStore(database), inventory, devilContracts, log)));
				}
				else if (devilContracts != null)
				{
					handlers.Add(new Cn115DevilRepairHandler(characters, new SqliteInventoryStore(database), inventory, devilContracts, log));
				}
				PvfEmblemListCatalog emblems = ((live == null) ? null : new PvfEmblemListCatalog(live.EmblemLists, pvfSkillCatalog));
				handlers.Add(new Cn115PackageOpenHandler(characters, new SqliteInventoryStore(database), inventory, cn115ShopInventory2, log, null, 160, cn115CashShopCatalog.Premiums, cn115Premiums, config.Game.Bootstrap, emblems)
				{
					RubyPackages = rubyPackages,
					TrainingRestrictions = training?.Restrictions,
					CarrierPools = live?.GetContentRewardPools()
				});
				handlers.Add(new Cn115PackageOpenHandler(characters, new SqliteInventoryStore(database), inventory, cn115ShopInventory2, log, null, 510, cn115CashShopCatalog.Premiums, cn115Premiums, config.Game.Bootstrap, emblems)
				{
					CarrierPools = live?.GetContentRewardPools()
				});
				List<IGameMessageHandler> list = handlers;
				Cn115StackableUseHandler cn115StackableUseHandler = new Cn115StackableUseHandler(characters, new SqliteInventoryStore(database), inventory, cn115ShopInventory2, log, null, legions, raidPreparation, totalWar)
				{
					DevilContracts = cn115CashShopCatalog?.DevilContracts,
					Storage = cn115Storage
				};
				PvfDocuments pvfDocuments = pvfContentStore?.Runtime;
				cn115StackableUseHandler.SceneRules = ((pvfDocuments != null) ? new Cn110ConsumableSceneRules(pvfDocuments) : null);
				list.Add(cn115StackableUseHandler);
				if (pvfQuestChain != null && inventory != null && pvfContentStore != null)
				{
					inventory.StoryBooks = new Cn110StoryBooks(new SqliteInventoryStore(database), new Cn110StoryBookStore(database), characters, inventory, pvfQuestChain, (uint num42) => pvfContentStore.FindStackable(num42), log);
					pvfQuestChain.StoryBookUnlocked = inventory.StoryBooks.IsUnlocked;
				}
				inventory.Disguises = new Cn115Disguises(inventory);
				if (pvfContentStore != null)
				{
					inventory.AccountItems = new Cn110AccountItems(new SqliteInventoryStore(database), new Cn110MoodStore(database), new SqliteSkinStore(database), inventory, (uint num42) => pvfContentStore.FindStackable(num42), config.Game.Bootstrap, log);
					inventory.Disguises.AccountItems = inventory.AccountItems;
					handlers.Add(new Cn110MoodHandler(characters, new Cn110MoodStore(database), inventory, log));
				}
				handlers.Add(new Cn115DisguiseHandler(211, characters, inventory.Disguises, log));
				handlers.Add(new Cn115DisguiseHandler(212, characters, inventory.Disguises, log));
				handlers.Add(new Cn115CompoundItemHandler(characters, new SqliteInventoryStore(database), inventory, cn115ShopInventory2, config.Game.Bootstrap, log)
				{
					EquipmentRecipes = new Cn110EquipmentRecipes(new SqliteInventoryStore(database), inventory, cn115ShopInventory2, config.Game.Bootstrap, cn115Storage)
				});
				handlers.Add(new Cn115LimitCubeHandler(characters, new Cn115LimitCube(new SqliteInventoryStore(database), inventory, cn115ShopInventory2), inventory, log));
				Cn115ItemTransformation cn115ItemTransformation = new Cn115ItemTransformation(new SqliteInventoryStore(database), inventory, cn115ShopInventory2);
				handlers.Add(new Cn115ItemTransformationHandler(characters, cn115ItemTransformation, inventory, log));
				handlers.Add(new Cn115ChoiceItemTransformationHandler(characters, cn115ItemTransformation, inventory, log));
				goto IL_105fb;
			}
			IL_105fb:
			if (config.Game.Bootstrap.ShopPurchaseEnabled && !config.Game.Bootstrap.CashBalanceEnabled)
			{
				throw new InvalidDataException("Shop requires the cash balance service");
			}
			if (config.Game.Bootstrap.CashBalanceEnabled)
			{
				SqliteCashShopStore sqliteCashShopStore = new SqliteCashShopStore(database);
				Cn115CashBalanceHandler cn115CashBalanceHandler = new Cn115CashBalanceHandler(sqliteCashShopStore, config.Game.Bootstrap);
				handlers.Add(cn115CashBalanceHandler);
				if (inventory != null && cn115CashShopCatalog != null)
				{
					ushort[] array10 = new ushort[2] { 40, 41 };
					ushort[] array11 = array10;
					foreach (ushort opcode3 in array11)
					{
						handlers.Add(new Cn115CharacterLifeHandler(opcode3, characters, inventory, sqliteCashShopStore, cn115CashShopCatalog, cn115CashBalanceHandler, new SqliteAdventureStore(database), log, (live == null) ? null : new Func<uint, bool?>(live.MapCanRebirth), legions, raidPreparation, totalWar, meister, castle));
					}
				}
				if (config.Game.Bootstrap.ShopPurchaseEnabled)
				{
					handlers.Add(new Cn115ShopPurchaseHandler(cn115CashShopCatalog, cn115ShopInventory, sqliteCashShopStore, characters, inventory, cn115CashBalanceHandler, log, cn115Premiums, cn115Storage, passes, boostUpPass)
					{
						CharacterNames = new Cn110CharacterNameStore(database),
						GmDrops = cn115GmDropRules
					});
				}
			}
			if (!handlers.Any((IGameMessageHandler h) => h.Category == 1 && h.OpCode == 404))
			{
				handlers.Add(new Cn115TitleWire110Handler(titleBookStore, characters, log, 404, () => titleCollectionCatalog, allowEquipSource: false, Cn115TitleReplyShape110.Live110, titleAchievementStore.GetAnimation));
			}
			if (!handlers.Any((IGameMessageHandler h) => h.Category == 1 && h.OpCode == 405))
			{
				handlers.Add(new Cn115TitleWire110Handler(titleBookStore, characters, log, 405, () => titleCollectionCatalog, allowEquipSource: false, Cn115TitleReplyShape110.Live110, titleAchievementStore.GetAnimation));
			}
			if (!handlers.Any((IGameMessageHandler h) => h.Category == 1 && h.OpCode == 409))
			{
				handlers.Add(new Cn115TitleAchievementHandler(titleAchievementStore, () => titleAchievementCatalog, characters, log, inventory, titleBookStore, titleCollectionCatalog, config.Game.Bootstrap.ShopEquipmentQuality));
			}
			if (!handlers.Any((IGameMessageHandler h) => h.Category == 1 && h.OpCode == 560))
			{
				handlers.Add(new Cn115TitleAnimationHandler(titleAchievementStore, characters, log, titleCatalog));
			}
			if (!handlers.Any((IGameMessageHandler h) => h.Category == 1 && h.OpCode == 1719))
			{
				handlers.Add(new Cn115EliteCompanionHandler(eliteCompanionStore, characters, log));
			}
			if (!handlers.Any((IGameMessageHandler h) => h.Category == 1 && h.OpCode == 1499))
			{
				handlers.Add(new Cn115LoginAck1499Handler(characters, log));
			}
			if (!handlers.Any((IGameMessageHandler h) => h.Category == 1 && h.OpCode == 2251))
			{
				handlers.Add(new Cn115InteractAck2251Handler(characters, log));
			}
			handlers.Add(new Cn115NameCheckHandler(characters, config.Game.Bootstrap, log));
			Cn115BootstrapFlow bootstrap3;
			Cn115PartyCreateHandler partyCreate;
			handlers.Add(new Cn110CharacterRenameHandler(characters, new SqliteInventoryStore(database), new Cn110CharacterNameStore(database), bootstrap3, log, inventory, cn115ShopInventory)
			{
				IsOtherGroup = partyCreate?.IsOtherGroup
			});
			Cn115Odyssey odyssey;
			handlers.Add(new Cn115CreateCharacterHandler(characters, config.Game.Bootstrap, bootstrap3, log, pvfSkillCatalog)
			{
				Odyssey = odyssey
			});
			handlers.Add(new Cn115DeleteCharacterHandler(characters, bootstrap3, log));
			Cn115SkillSlots cn115SkillSlots = (config.Game.Bootstrap.TownSkillInfoEnabled ? new Cn115SkillSlots(new SqliteSkillSlotStore(database), config.Game.Bootstrap) : null);
			Cn115Skills skills2;
			Cn115Progression progression;
			if (pvfSkillCatalog != null)
			{
				if (cn115SkillSlots == null)
				{
					throw new InvalidDataException("Skill learning requires N19 initialization");
				}
				Cn115Skills skills = (cn115SkillSlots.Learning = (skills2 = new Cn115Skills(new SqliteSkillStore(database), pvfSkillCatalog, characters, config.Game.Bootstrap, cn115Premiums)
				{
					AwakeningQuests = pvfQuestChain,
					GmRules = cn115GmDropRules
				}));
				if (inventory != null)
				{
					inventory.Skills = skills;
					if (live != null)
					{
						Cn115BuffSwap cn115BuffSwap = new Cn115BuffSwap(new SqliteBuffSwapStore(database), new SqliteInventoryStore(database), new SqliteStorageStore(database, config.Game.Bootstrap.SelectionStorageCapacity), inventory, new PvfBuffSwapCatalog(live.Source));
						inventory.BuffSwap = cn115BuffSwap;
						handlers.Add(new Cn115BuffSwapHandler(characters, cn115BuffSwap, log));
					}
					handlers.Add(new Cn115AwakeningHandler(characters, skills, inventory, log));
				}
				if (progression != null)
				{
					progression.Skills = skills;
				}
				ushort[] array12 = new ushort[3] { 29, 483, 2179 };
				ushort[] array13 = array12;
				foreach (ushort opcode4 in array13)
				{
					handlers.Add(new Cn115SkillLearningHandler(opcode4, characters, skills, config.Game.Bootstrap, log));
				}
				ushort[] array14 = new ushort[12]
				{
					331, 500, 502, 2347, 1905, 332, 778, 2178, 2255, 2257,
					2258, 2348
				};
				ushort[] array15 = array14;
				foreach (ushort opcode5 in array15)
				{
					handlers.Add(new Cn115SkillPreferencesHandler(opcode5, characters, skills, log));
				}
			}
			if (cn115SkillSlots != null)
			{
				handlers.Add(new Cn115SkillSlotHandler(characters, cn115SkillSlots, config.Game.Bootstrap, log));
			}
			Cn110ClientPreferences cn110ClientPreferences = new Cn110ClientPreferences(new Cn110PreferenceStore(database), new SqliteCharacterOptionStore(database), log, (live == null) ? null : ((Func<byte[]>)(() => Cn110PreferenceWire.DefaultHiddenChannels(live.Source.Read("etc/clientchannelinfo.etc")))));
			cn110ClientPreferences.QuickOptions = new Cn110QuickOptions(new SqliteCharacterOptionStore(database), log);
			Cn110SkillGuides cn110SkillGuides = new Cn110SkillGuides(new Cn110PreferenceStore(database), log);
			if (skills2 != null)
			{
				skills2.Guides = cn110SkillGuides;
			}
			ushort[] saveOperations = Cn110ClientPreferences.SaveOperations;
			foreach (ushort opCode in saveOperations)
			{
				handlers.Add(new Cn110PreferenceHandler(opCode, cn110ClientPreferences));
			}
			handlers.Add(cn110SkillGuides);
			List<IGameMessageHandler> list2 = handlers;
			IGameMessageHandler item;
			if (raidPreparation == null)
			{
				IGameMessageHandler gameMessageHandler = new Cn110LatencyEchoHandler();
				item = gameMessageHandler;
			}
			else
			{
				IGameMessageHandler gameMessageHandler = new Cn115RaidDiregieLoadHandler(raidPreparation, 1716);
				item = gameMessageHandler;
			}
			list2.Add(item);
			Cn115Hotkeys hotkeys = new Cn115Hotkeys(new SqliteHotkeyStore(database), log);
			Cn115ClientSettingsHandler clientSettings = new Cn115ClientSettingsHandler(new SqliteClientSettingsStore(database), config.Game.Bootstrap, log)
			{
				Preferences = cn110ClientPreferences,
				Hotkeys = hotkeys,
				DungeonGuides = dungeonGuides
			};
			bootstrap3.RestoreAccountSettingsAsync = (GameConnectionState connection, CancellationToken ct) => clientSettings.RestoreAccountAsync(connection, connection.Session.AccountId.Value, ct);
			if (cn115RandomBoxes2 != null)
			{
				bootstrap3.SendActiveEventsAsync = cn115RandomBoxes2.SendEventsAsync;
			}
			handlers.Add(dungeonGuides);
			handlers.Add(clientSettings);
			SqliteUiGuideStore sqliteUiGuideStore = new SqliteUiGuideStore(database);
			Cn115SynopsisReadHandler cn115SynopsisReadHandler = ((live == null) ? null : new Cn115SynopsisReadHandler(new SqliteSynopsisStore(database), live.GetPvfSynopses(), log));
			if (cn115SynopsisReadHandler != null)
			{
				handlers.Add(cn115SynopsisReadHandler);
			}
			SqliteWishStore sqliteWishStore = new SqliteWishStore(database);
			Cn115WishItemsHandler cn115WishItemsHandler = ((live == null) ? null : new Cn115WishItemsHandler(sqliteWishStore, live.Items, log));
			if (cn115WishItemsHandler != null)
			{
				handlers.Add(cn115WishItemsHandler);
			}
			Cn115StoryDigestHandler cn115StoryDigestHandler = new Cn115StoryDigestHandler(new SqliteStoryDigestStore(database), log);
			handlers.Add(cn115StoryDigestHandler);
			string text7 = ((live != null) ? "" : config.Game.Bootstrap.DefaultSkinCatalogPath);
			Cn115DefaultSkins defaultSkins = ((text7 != null) ? new Cn115DefaultSkins(live?.DefaultSkins ?? PvfFixture(config.ResolvePath(text7)), config.Game.Bootstrap.DefaultSkinTrailerHex) : null);
			handlers.Add(new Cn115UiGuideHandler(sqliteUiGuideStore, log));
			Cn115ExplorerClub explorer = null;
			Cn115TownPresence townPresence;
			if (live != null && inventory != null && cn115ShopInventory != null)
			{
				explorer = new Cn115ExplorerClub(live.ExplorerClub, new SqliteExplorerStore(database), characters, inventory, cn115ShopInventory)
				{
					CollectionCatalog = live.ExplorerCollection,
					TownPresence = townPresence
				};
				if (bootstrap3 != null)
				{
					bootstrap3.ExplorerClub = explorer;
				}
				inventory.ExplorerLevel = (CharacterRecord character) => explorer.EffectLevel(character.AccountId);
				inventory.ExplorerName = character => explorer.AccountName(character.AccountId);
				if (odyssey != null)
				{
					odyssey.AdventurerLevel = explorer.EffectLevel;
				}
				ushort[] array16 = new ushort[6] { 1395, 1406, 1468, 1469, 1470, 2139 };
				ushort[] array17 = array16;
				foreach (ushort opcode6 in array17)
				{
					handlers.Add(new Cn115ExplorerClubHandler(opcode6, explorer, characters, inventory, log));
				}
			}
			if (live != null && cn115ShopInventory != null)
			{
				Cn110MaterialMarketR30 cn110MaterialMarketR = new Cn110MaterialMarketR30(database, TimeProvider.System, (uint id) => (cn115ShopInventory.Reject(id) == null) ? Cn110MarketMaterialsR30.Limit(live.Items.FindStackable(id), config.Game.Bootstrap.ShopDefaultStackLimit) : 0u);
				cn110MaterialMarketR.RecoverExpiredR320();
				Cn110VaultMoveReplayR128 vaultMoveR = ((cn115Storage == null) ? null : new Cn110VaultMoveReplayR128(cn115Storage));
				Cn110ItemLockReplayR129 itemLockR = ((cn115Storage == null) ? null : new Cn110ItemLockReplayR129(cn115Storage));
				Cn110MarketBagListingR127 marketBagR = new Cn110MarketBagListingR127(database, TimeProvider.System, (uint id) => (cn115ShopInventory.Reject(id) == null) ? Cn110MarketMaterialsR30.Limit(live.Items.FindStackable(id), config.Game.Bootstrap.ShopDefaultStackLimit) : 0u);
				Cn110ScriptShopStoreR122 scriptShopR = new Cn110ScriptShopStoreR122(database, TimeProvider.System, (uint id) => (cn115ShopInventory.Reject(id) == null) ? Cn110MarketMaterialsR30.Limit(live.Items.FindStackable(id), config.Game.Bootstrap.ShopDefaultStackLimit) : 0u);
				Cn110FriendGiftStoreR124 friendGiftR = new Cn110FriendGiftStoreR124(database, TimeProvider.System, (uint id) => (cn115ShopInventory.Reject(id) == null) ? Cn110MarketMaterialsR30.Limit(live.Items.FindStackable(id), config.Game.Bootstrap.ShopDefaultStackLimit) : 0u);
				Lazy<Dictionary<uint, string?>> names = new Lazy<Dictionary<uint, string>>(() =>
				{
					PvfStringTable strings = new PvfStringTable(live.Documents);
					return SqliteAccountMaterialStore.ItemIds.ToDictionary((uint id) => id, (uint id) => Cn110MarketMaterialsR30.Name(live.Items.FindStackable(id), strings.Expand));
				});
				cn110MaterialMarketR.MaterialName = (uint id) => names.Value.GetValueOrDefault(id);
				foreach (Cn115PartyCreateHandler item4 in handlers.OfType<Cn115PartyCreateHandler>())
				{
					item4.MaterialMarket = cn110MaterialMarketR;
					item4.MarketBagR127 = marketBagR;
					item4.VaultMoveR128 = vaultMoveR;
					item4.ItemLockR129 = itemLockR;
					item4.ScriptShopR122 = scriptShopR;
					item4.FriendGiftR124 = friendGiftR;
				}
			}
			PvfGuildCatalog guildCatalog = PvfGuildCatalog.Load(live?.Source);
			PvfGuildCatalog guildCatalog2 = guildCatalog;
			int value2 = ((int.TryParse(Environment.GetEnvironmentVariable("DNF115CN_GUILD_CREATE_GOLD"), out var result) && result > 0) ? result : guildCatalog.FoundingGold);
			Cn110GuildR28 guild = new Cn110GuildR28(database, TimeProvider.System, TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes), value2)
			{
				HallSetting = (string key) => Environment.GetEnvironmentVariable(key) ?? guildCatalog.HallSetting(key),
				CoachBuffByLevel = guildCatalog.CoachBuff,
				TrainerSlotBuffByIndex = guildCatalog.TrainerSlotBuff,
				StatBuffBonus = guildCatalog.StatBuff,
				StatBuffDailyFunds = guildCatalog.StatBuffDailyFunds
			};
			if (inventory != null)
			{
				inventory.GuildCombatBonus = (CharacterRecord ch) => guild.ActivePersistentCombatBonus(ch.Id);
				inventory.GuildEntityIdentity = (CharacterRecord ch) =>
				{
					NativeGuildEntityIdentity nativeGuildEntityIdentity = guild.ReadGuildEntityIdentity(ch.Id);
					return ((object)nativeGuildEntityIdentity == null) ? null : new GuildIdentityCn115.Entry(nativeGuildEntityIdentity.GuildId, GuildIdentityCn115.EncodeNameGbk(nativeGuildEntityIdentity.Name), nativeGuildEntityIdentity.Mark, nativeGuildEntityIdentity.Rank, 0);
				};
				inventory.GuildUpgradeBonusPercent = guild.ActiveEnhanceBonusPercent;
				inventory.GuildForgingBonusPercent = guild.ActiveForgingBonusPercent;
				if (inventory.EmblemUpgrade != null)
				{
					inventory.EmblemUpgrade.GuildEmblemBonusPercent = guild.ActiveEmblemCompoundBonusPercent;
				}
			}
			foreach (Cn115PartyCreateHandler item5 in handlers.OfType<Cn115PartyCreateHandler>())
			{
				item5.Guild = guild;
			}
			foreach (Cn115ChatHandler item6 in handlers.OfType<Cn115ChatHandler>())
			{
				item6.Guild = guild;
			}
			Cn115RaidDirectory cn115RaidDirectory;
			nativeGuild = new Cn115NativeGuildService(database, guild, characters, inventory, townPresence, partyCreate?.Directory, log, null, guildCatalog)
			{
				Delivery = cn115ShopInventory,
				Mail = mail,
				EquipmentContent = content,
				Raids = cn115RaidDirectory
			};
			handlers.RemoveAll((IGameMessageHandler h) => h is Cn115LoginAck1499Handler);
			foreach (IGameMessageHandler guildHandler in nativeGuild.CreateHandlers())
			{
				if (!handlers.Any((IGameMessageHandler h) => h.Category == guildHandler.Category && h.OpCode == guildHandler.OpCode))
				{
					handlers.Add(guildHandler);
				}
			}
			Cn110GuildWarehouseR152 guildWarehouseR = new Cn110GuildWarehouseR152(database, TimeProvider.System, (uint id) => (live != null && cn115ShopInventory != null && cn115ShopInventory.Reject(id) == null) ? Cn110MarketMaterialsR30.Limit(live.Items.FindStackable(id), config.Game.Bootstrap.ShopDefaultStackLimit) : 0u);
			foreach (Cn115PartyCreateHandler item7 in handlers.OfType<Cn115PartyCreateHandler>())
			{
				item7.GuildWarehouseR152 = guildWarehouseR;
			}
			database.PlayTasks = new Cn110PlayTasksR28(database, TimeProvider.System, TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes));
			if (live != null && cn115ShopInventory != null)
			{
				database.PlayTasks.MaterialStackLimit = (uint id) =>
				{
					PvfContentRecord pvfContentRecord = live.Items.FindStackable(id);
					if ((object)pvfContentRecord == null || cn115ShopInventory.Reject(id) != null)
					{
						return 0u;
					}
					PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(pvfContentRecord);
					return (rule.Type == "[material]" && !rule.ExpirationLocal.HasValue && !rule.MonthlyDeletion) ? (rule.StackLimit ?? config.Game.Bootstrap.ShopDefaultStackLimit) : 0u;
				};
			}
			string environmentVariable = Environment.GetEnvironmentVariable("DNF115CN_RADIANT_PATH_RULES");
			if (environmentVariable != null)
			{
				int length = environmentVariable.Length;
				if (length > 0)
				{
					try
					{
						if (new FileInfo(environmentVariable).Length > 65536)
						{
							throw new InvalidDataException("Rules file is too large");
						}
						database.PlayTasks.ConfigurePaths(File.ReadAllText(environmentVariable));
					}
					catch (Exception ex3) when ((ex3 is IOException || ex3 is UnauthorizedAccessException || ex3 is InvalidDataException || ex3 is ArgumentException || ex3 is NotSupportedException || ex3 is JsonException) ? true : false)
					{
						log.Write(LogLevel.Warn, "BOOT", "光辉蹊径配置无效，新探索已停用。" + ex3.Message);
					}
				}
			}
			string environmentVariable2 = Environment.GetEnvironmentVariable("DNF115CN_FOREST_TOUR_RULES");
			if (environmentVariable2 != null)
			{
				int length = environmentVariable2.Length;
				if (length > 0)
				{
					try
					{
						if (new FileInfo(environmentVariable2).Length > 65536)
						{
							throw new InvalidDataException("Rules file is too large");
						}
						database.PlayTasks.ConfigureTour(File.ReadAllText(environmentVariable2));
					}
					catch (Exception ex4) when ((ex4 is IOException || ex4 is UnauthorizedAccessException || ex4 is InvalidDataException || ex4 is ArgumentException || ex4 is NotSupportedException || ex4 is JsonException) ? true : false)
					{
						log.Write(LogLevel.Warn, "BOOT", "林间巡演配置无效，已停用。" + ex4.Message);
					}
				}
			}
			string environmentVariable3 = Environment.GetEnvironmentVariable("DNF115CN_MIST_OATH_RULES");
			if (environmentVariable3 != null)
			{
				int length = environmentVariable3.Length;
				if (length > 0)
				{
					try
					{
						if (new FileInfo(environmentVariable3).Length > 262144)
						{
							throw new InvalidDataException("Rules file is too large");
						}
						database.PlayTasks.ConfigureMistOath(File.ReadAllText(environmentVariable3));
					}
					catch (Exception ex5) when ((ex5 is IOException || ex5 is UnauthorizedAccessException || ex5 is InvalidDataException || ex5 is ArgumentException || ex5 is NotSupportedException || ex5 is JsonException) ? true : false)
					{
						log.Write(LogLevel.Warn, "BOOT", "迷雾誓约配置无效，已停用。" + ex5.Message);
					}
				}
			}
			database.PlayTasks.MistActivityEnabled = (int id) => activities?.ActiveIds().Contains(checked((ushort)id)) ?? false;
			foreach (Cn115PartyCreateHandler item8 in handlers.OfType<Cn115PartyCreateHandler>())
			{
				item8.PlayTasks = database.PlayTasks;
			}
			Cn110DailyGiftR47 cn110DailyGiftR = new Cn110DailyGiftR47(database, TimeProvider.System, TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes));
			Cn115CashBalanceHandler cn115CashBalanceHandler2 = new Cn115CashBalanceHandler(new SqliteCashShopStore(database), config.Game.Bootstrap);
			foreach (Cn115PartyCreateHandler item9 in handlers.OfType<Cn115PartyCreateHandler>())
			{
				item9.DailyGift = cn110DailyGiftR;
				item9.DailyGiftBalance = cn115CashBalanceHandler2;
			}
			foreach (Cn115ShopPurchaseHandler item10 in handlers.OfType<Cn115ShopPurchaseHandler>())
			{
				item10.SystemMallGift = cn110DailyGiftR;
				item10.SystemMallGiftBalance = cn115CashBalanceHandler2;
				item10.SystemMallFatigueItem = 10362564u;
			}
			log.Write(LogLevel.Warn, "BOOT", "Phase9.1 TEST BUILD: mall gift 15900001 and fatigue 15900002 routes enabled");
			string environmentVariable4 = Environment.GetEnvironmentVariable("DNF115CN_SHOP_PRODUCTS");
			string text8 = (string.IsNullOrWhiteSpace(environmentVariable4) ? Path.Combine(AppContext.BaseDirectory, "config", "cn115-r48-seria-gift-shop.json") : environmentVariable4);
			if (File.Exists(text8))
			{
				try
				{
					if (new FileInfo(text8).Length > 32768)
					{
						throw new InvalidDataException("Shop products file too large");
					}
					Cn110SeriaGiftShelf cn110SeriaGiftShelf = Cn110SeriaGiftShelf.FromFile(text8);
					if (cn110SeriaGiftShelf != null)
					{
						foreach (Cn115NpcShopHandler item11 in handlers.OfType<Cn115NpcShopHandler>())
						{
							item11.DailyGiftShelf = cn110SeriaGiftShelf;
							item11.DailyGift = cn110DailyGiftR;
							item11.DailyGiftBalance = cn115CashBalanceHandler2;
						}
						log.Write(LogLevel.Info, "BOOT", $"Seria daily gift shelf route enabled for item {cn110SeriaGiftShelf.Item}");
					}
				}
				catch (Exception ex6) when ((ex6 is IOException || ex6 is UnauthorizedAccessException || ex6 is InvalidDataException || ex6 is ArgumentException || ex6 is NotSupportedException || ex6 is KeyNotFoundException || ex6 is InvalidOperationException || ex6 is FormatException || ex6 is OverflowException || ex6 is JsonException) ? true : false)
				{
					log.Write(LogLevel.Warn, "BOOT", "Seria shop gift disabled: " + ex6.Message);
				}
			}
			Cn110PlayClubR26 cn110PlayClubR = new Cn110PlayClubR26(database, TimeProvider.System, TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes));
			if (townPresence != null)
			{
				cn110PlayClubR.Presence = townPresence.ClubPresence;
			}
			cn110PlayClubR.CanCheckRemoval = () =>
			{
				try
				{
					using Process process = Process.GetCurrentProcess();
					if (!string.Equals(process.ProcessName, "dotnet", StringComparison.OrdinalIgnoreCase))
					{
						Process[] processesByName = Process.GetProcessesByName(process.ProcessName);
						try
						{
							return processesByName.Length == 1;
						}
						finally
						{
							Process[] array63 = processesByName;
							foreach (Process process2 in array63)
							{
								process2.Dispose();
							}
						}
					}
					return true;
				}
				catch (Win32Exception)
				{
					return false;
				}
				catch (InvalidOperationException)
				{
					return false;
				}
			};
			if (live != null)
			{
				cn110PlayClubR.RewardAvailable = (uint id) => live.Items.FindStackable(id) != null;
			}
			foreach (Cn115PartyCreateHandler item12 in handlers.OfType<Cn115PartyCreateHandler>())
			{
				item12.ClubCommand = cn110PlayClubR.Execute;
			}
			if (townPresence != null)
			{
				Cn110FriendWireR27 cn110FriendWireR = new Cn110FriendWireR27(new Cn110FriendsR27(database), townPresence);
				Cn110SocialReplayWireR125 socialReplayR = new Cn110SocialReplayWireR125(new Cn110SocialReplayStoreR125(database, TimeProvider.System), townPresence);
				if (live != null)
				{
					cn110FriendWireR.Chronicle = new Cn110ChronicleR32(new Cn110StoryBookStore(database), live.GetPvfSynopses().Quests, (int id) => live.Items.FindQuest(id), new PvfStringTable(live.Documents).Expand);
				}
				foreach (Cn115PartyCreateHandler item13 in handlers.OfType<Cn115PartyCreateHandler>())
				{
					item13.Friends = cn110FriendWireR;
					item13.SocialReplayR125 = socialReplayR;
				}
			}
			Cn115SpecialChannelTown specialTown = ((live == null) ? null : new Cn115SpecialChannelTown(new ChannelScriptCatalog(ChannelScriptText.Decode(channelCatalog.ScriptPlaintext)), live.GetPvfSpecialChannels(), live.GetPvfSpecialChannelRooms(), characters));
			if (specialTown != null && live != null && inventory != null)
			{
				specialTown.SpecialAdmission = new Cn110SpecialAdmissionR24(live.Source.Read, (CharacterRecord player) => inventory.Fame(player), (CharacterRecord player, int quest) => characters.CompletedQuests(player.AccountId, player.Id).Contains((uint)quest));
				Cn110ParadoxCommandsR25 cn110ParadoxCommandsR2 = new Cn110ParadoxCommandsR25(new Cn110ParadoxStoreR25(database), new Lazy<Cn110ParadoxBoardR25>(() => Cn110ParadoxBoardR25.Load(live.Source)), TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes), TimeProvider.System)
				{
					FreeEntryMaterials = () => cn115GmDropRules.Access.FreeEntryMaterials
				};
				cn110ParadoxCommandsR = cn110ParadoxCommandsR2;
				foreach (Cn115PartyCreateHandler item14 in handlers.OfType<Cn115PartyCreateHandler>())
				{
					item14.SpecialAdmissionTown = specialTown;
					item14.WorldBossResultR192 = new Cn110WorldBossResultStoreR192(database).Describe;
					item14.ParadoxCommand = cn110ParadoxCommandsR2.Execute;
					item14.ParadoxDiscover = cn110ParadoxCommandsR2.Discover;
				}
			}
			IReadOnlySet<(uint Town, uint Area)> privateTownAreas;
			if (live != null)
			{
				log.Write(LogLevel.Info, "BOOT", $"特殊频道落点 {live.GetPvfSpecialChannelRooms().Rooms.Count} 个；无城门未投影类型 [{string.Join(',', live.GetPvfSpecialChannelRooms().Unplaced)}]");
				if (privateTownAreas != null)
				{
					log.Write(LogLevel.Info, "BOOT", $"私人房间/赛丽亚门禁区域 {privateTownAreas.Count} 个");
				}
			}
			PvfTownCatalog loginTowns = ((live == null) ? null : new PvfTownCatalog(live.Towns));
			if (training != null || activityEvents != null)
			{
				ushort[] array18 = new ushort[2] { 680, 681 };
				ushort[] array19 = array18;
				foreach (ushort opcode7 in array19)
				{
					handlers.Add(new Cn115ActivityEventHandler(opcode7, activityEvents, (training == null) ? null : new Cn115BoostUpTrainingHandler(opcode7, training, log), log));
				}
			}
			object obj2;
			if (live == null || !live.Source.Contains("etc/dungeonetc/dungeonincountinfo.etc"))
			{
				obj2 = null;
			}
			else
			{
				Cn115ConquestEntrySync cn115ConquestEntrySync = new Cn115ConquestEntrySync(new PvfDungeonIncountCatalog(live.Source.Read("etc/dungeonetc/dungeonincountinfo.etc")), new SqliteSpecialDungeonStore(database), config.Game.Bootstrap.Fatigue, log);
				cn115ConquestEntrySync.GmDrops = cn115GmDropRules;
				obj2 = cn115ConquestEntrySync;
			}
			Cn115ConquestEntrySync conquestEntries = (Cn115ConquestEntrySync)obj2;
			if (conquest115 != null)
			{
				conquest115.ConquestEntries = conquestEntries;
			}
			Cn115SelectCharacterHandler cn115SelectCharacterHandler = new Cn115SelectCharacterHandler(characters, new SqliteAccountStore(database), config.Game.Bootstrap, log, progression, inventory, cn115Premiums, cn115SkillSlots, cn115RandomBoxes2, sqliteUiGuideStore, defaultSkins, cn115SynopsisReadHandler, cn115StoryDigestHandler);
			Cn110ExpertJobs cn110ExpertJobs;
			cn115SelectCharacterHandler.ExpertJobs = cn110ExpertJobs;
			cn115SelectCharacterHandler.Training = training;
			cn115SelectCharacterHandler.ExplorerClub = explorer;
			cn115SelectCharacterHandler.Odyssey = odyssey;
			cn115SelectCharacterHandler.Storage = cn115Storage;
			Cn115Skins cn115Skins;
			cn115SelectCharacterHandler.Skins = cn115Skins;
			cn115SelectCharacterHandler.Hotkeys = hotkeys;
			cn115SelectCharacterHandler.ClientSettings = clientSettings;
			cn115SelectCharacterHandler.ProjectChannelTown = ProjectChannelTown;
			cn115SelectCharacterHandler.SpecialChannelRejectionNotice = ((specialTown == null) ? null : ((Func<GameConnectionState, CharacterRecord, string?>)((GameConnectionState c, CharacterRecord player) =>
			{
				if (training != null && training.State(player) is { Completed: false } && player.TownId == training.Catalog.Town)
				{
					return null;
				}
				return specialTown.IneligibilityReason(c, player);
			})));
			cn115SelectCharacterHandler.Fatigue = bootstrap3?.Fatigue;
			cn115SelectCharacterHandler.BlackDiamond = blackDiamond;
			cn115SelectCharacterHandler.Wishes = cn115WishItemsHandler;
			cn115SelectCharacterHandler.ActivityEvents = activityEvents;
			cn115SelectCharacterHandler.ConquestEntries = conquestEntries;
			cn115SelectCharacterHandler.RetryClubReward = cn110PlayClubR.RetryPendingReward;
			cn115SelectCharacterHandler.AccountCapacityR1795 = ((bootstrap3 == null) ? null : new Func<long, int>(bootstrap3.CapacityFor));
			cn115SelectCharacterHandler.AfterTownInitializedAsync = ((nativeGuild == null) ? null : new Func<GameConnectionState, CharacterRecord, CancellationToken, Task>(nativeGuild.SyncOnTownEnteredAsync));
			cn115SelectCharacterHandler.RemediateStoredItems = ((inventory != null && cn115ShopInventory != null) ? ((Action<CharacterRecord>)((CharacterRecord ch) =>
			{
				Cn110VirtualItemRemediation.RemediateStoredItems(ch, new SqliteInventoryStore(database), inventory, cn115ShopInventory, lotteryRewards, log);
			})) : null);
			Cn115SelectCharacterHandler cn115SelectCharacterHandler2 = cn115SelectCharacterHandler;
			if (cn110ExpertJobs != null && inventory != null && live != null)
			{
				Cn110ExpertMachineCatalog catalog2 = new Cn110ExpertMachineCatalog(live.Documents, cn110ExpertJobs.Catalog);
				ushort[] array20 = new ushort[2] { 236, 240 };
				foreach (ushort opcode8 in array20)
				{
					handlers.Add(new Cn110ExpertMachineHandler(opcode8, characters, new SqliteInventoryStore(database), inventory, cn110ExpertJobs, catalog2, log));
				}
			}
			if (cn110ExpertJobs != null && inventory != null && cn115ShopInventory != null && content != null && live != null)
			{
				Cn110ManaExtraction extraction = new Cn110ManaExtraction(live.Documents, cn110ExpertJobs.Catalog, new Cn115DisjointRules(live.Disjoint, config.Game.Bootstrap.DisjointHighGroupAt115));
				handlers.Add(new Cn110ManaExtractionHandler(characters, new SqliteInventoryStore(database), inventory, cn115ShopInventory, content, cn110ExpertJobs, extraction, config.Game.Bootstrap, log)
				{
					Training = training
				});
			}
			if (cn110ExpertJobs != null && inventory != null && cn115ShopInventory != null && content != null && live != null)
			{
				Cn110ExpertEnchant catalog3 = new Cn110ExpertEnchant(live.Documents, cn110ExpertJobs.Catalog);
				handlers.Add(new Cn110ExpertEnchantHandler(characters, new SqliteInventoryStore(database), inventory, cn115ShopInventory, content, cn110ExpertJobs, catalog3, config.Game.Bootstrap, log, cn115Storage, progression));
			}
			if (inventory != null && cn115ShopInventory != null && content != null && live != null)
			{
				Cn110BakalCraft craft = new Cn110BakalCraft(new SqliteInventoryStore(database), inventory, cn115ShopInventory, new Cn110BakalCraftCatalog(live.Documents, content), config.Game.Bootstrap, cn115Storage);
				handlers.Add(new Cn110BakalCraftHandler(characters, craft, inventory, cn115Storage, log));
			}
			if (cn110ExpertJobs != null && inventory != null && cn115ShopInventory != null && content != null && live != null)
			{
				Cn110ExpertDisjoint rules = new Cn110ExpertDisjoint(live.Documents, new Cn115DisjointRules(live.Disjoint, config.Game.Bootstrap.DisjointHighGroupAt115), config.Game.Bootstrap.DisjointHighGroupAt115);
				handlers.Add(new Cn110ExpertDisjointHandler(characters, new SqliteInventoryStore(database), inventory, cn115ShopInventory, content, cn110ExpertJobs, rules, log, config.Game.Bootstrap.NpcSellPermille)
				{
					Training = training,
					Weiyang = new PvfWeiyangDisjointCatalog(live.Weiyang.GetProperty("scripts").GetProperty("etc/gcontents/200618_miangdevilpalace/miangdevilpalacedisjointdata.etc").GetProperty("tokens"))
				});
			}
			handlers.Add(cn115SelectCharacterHandler2);
			handlers.Add(new Cn115ReturnTownReadyHandler(cn115SelectCharacterHandler2));
			Cn115PartyInvitations invitations;
			if (inventory != null)
			{
				handlers.Add(new Cn115MoveItemHandler(characters, inventory, config.Game.Bootstrap, log, stacks, cn115Storage)
				{
					Invitations = invitations
				});
			}
			if (cn115Storage != null && inventory != null)
			{
				handlers.Add(new Cn110ItemSpaceSyncHandler(characters, inventory, cn115Storage));
				ushort[] array21 = new ushort[2] { 705, 706 };
				foreach (ushort op2 in array21)
				{
					handlers.Add(new Cn110SortLockHandler(op2, characters, cn115Storage, inventory, log));
				}
				ushort[] array22 = new ushort[5] { 20, 305, 306, 307, 308 };
				ushort[] array23 = array22;
				foreach (ushort op3 in array23)
				{
					handlers.Add(new Cn115StorageHandler(op3, characters, cn115Storage, inventory, log));
				}
				handlers.Add(new Cn115UpgradeCargoHandler(characters, cn115Storage, inventory, log));
				handlers.Add(new Cn115CargoTransportHandler(characters, cn115Storage, inventory, log));
			}
			if (inventory != null && pvfContentStore != null)
			{
				Cn115InventoryUpgrade cn115InventoryUpgrade = new Cn115InventoryUpgrade(new SqliteInventoryStore(database), pvfContentStore, inventory);
				handlers.Add(new Cn115UpgradeInventoryHandler(characters, cn115InventoryUpgrade, inventory, log));
			}
			Cn115QuestRuntime cn115QuestRuntime;
			if (inventory != null && progression != null)
			{
				handlers.Add(new Cn115QuestFinishHandler(characters, progression, inventory, cn115ShopInventory ?? throw new InvalidDataException("Quest rewards require the item runtime"), new PvfQuestRewards(content), config.Game.Bootstrap, log, cn115QuestRuntime, cn115Premiums)
				{
					ExpertJobs = cn110ExpertJobs,
					SpecEvents = cn115SpecEvents2
				});
			}
			if (inventory != null && progression != null && cn115ShopInventory != null)
			{
				handlers.Add(new Cn115ProficiencyUseHandler(characters, new SqliteInventoryStore(database), inventory, cn115ShopInventory, progression, log));
			}
			if (inventory != null && progression != null && pvfContentStore != null && content != null)
			{
				handlers.Add(new Cn115LevelUpTicketHandler(
					characters,
					new Cn115LevelUpTickets(
						database,
						pvfContentStore,
						inventory,
						progression.StoryRewards ?? new PvfQuestRewards(content),
						pvfSkillCatalog,
						config.Game.Bootstrap),
					inventory,
					progression,
					log)
				{
					Odyssey = odyssey
				});
			}
			string text9 = ((live != null) ? "" : config.Game.Bootstrap.TutorialCatalogPath);
			PvfTutorialCatalog tutorial = ((text9 != null) ? new PvfTutorialCatalog(live?.Tutorial ?? PvfFixture(config.ResolvePath(text9))) : null);
			handlers.Add(new Cn115DungeonSelectionHandler(characters, config.Game.Bootstrap, log, tutorial));
			handlers.Add(new Cn115SceneEntryHandler(characters, config.Game.Bootstrap, log, tutorial));
			handlers.Add(new Cn115LoadingHandler(characters, config.Game.Bootstrap, log, tutorial)
			{
				Preparation = raidPreparation
			});
			handlers.Add(new Cn115MonsterDeathHandler(characters, config.Game.Bootstrap, log, progression, tutorial, raidPreparation));
			handlers.Add(new Cn115MoveMapHandler(characters, config.Game.Bootstrap, log, tutorial));
			handlers.Add(new Cn115StoryEdgeHandler(characters, config.Game.Bootstrap));
			handlers.Add(new Cn115TutorialConfirmHandler(characters, config.Game.Bootstrap, progression, tutorial, odyssey));
			handlers.Add(new Cn115TutorialSettlementHandler(characters, config.Game.Bootstrap, progression, tutorial, log)
			{
				Odyssey = odyssey
			});
			Cn115AcceptQuestHandler cn115AcceptQuestHandler = ((progression == null) ? null : new Cn115AcceptQuestHandler(characters, progression, config.Game.Bootstrap));
			if (cn115AcceptQuestHandler != null)
			{
				cn115AcceptQuestHandler.Runtime = cn115QuestRuntime;
				handlers.Add(cn115AcceptQuestHandler);
			}
			if (progression != null)
			{
				handlers.Add(new Cn115AbandonQuestHandler(characters, progression, log));
			}
			if (progression != null)
			{
				handlers.Add(new Cn115QuestProgressHandler(progression, config.Game.Bootstrap));
			}
			if (pvfQuestChain != null && live != null)
			{
				handlers.Add(new Cn115ImageCommunicationHandler(characters, new SqliteInventoryStore(database), pvfQuestChain, new PvfImageCommunication(live.Documents.Script("etc/imagecommunication.etc"), live.Items), log, null, config.Game.Bootstrap.ImageCommunicationReserved));
			}
			if (progression != null)
			{
				bool[] array24 = new bool[2] { true, false };
				bool[] array25 = array24;
				foreach (bool prepare in array25)
				{
					handlers.Add(new Cn115PastQuestsHandler(prepare, characters, progression, config.Game.Bootstrap, log));
				}
			}
			handlers.Add(new Cn115TutorialReturnHandler(characters, config.Game.Bootstrap));
			handlers.Add(new Cn115SettlementKeyHandler(characters, config.Game.Bootstrap, progression, log));
			PvfSkinCatalog pvfSkinCatalog;
			SemaphoreSlim operationGate;
			Cn115GmQuickRoom gmQuickRoom;
			Cn115OrdinaryCards cn115OrdinaryCards;
			checked
			{
				if (config.Game.Bootstrap.QuestAdventureEnabled)
				{
					if (content == null || progression == null || pvfQuestChain == null)
					{
						throw new InvalidOperationException("Quest adventure requires equipment content and progression");
					}
					SqliteCharacterStore characters3 = characters;
					Cn115Progression progression2 = progression;
					PvfQuestRewards rewards = new PvfQuestRewards(content);
					Cn115BootstrapOptions bootstrap4 = config.Game.Bootstrap;
					ServerLog log2 = log;
					string profilePath = config.ResolvePath(config.Game.Bootstrap.QuestAdventurePath);
					string ordinaryAdventurePath = config.Game.Bootstrap.OrdinaryAdventurePath;
					string ordinaryProfilePath = ((ordinaryAdventurePath != null) ? config.ResolvePath(ordinaryAdventurePath) : null);
					string text10 = ((live != null) ? "" : config.Game.Bootstrap.OrdinaryRewardsPath);
					object obj3;
					if (text10 == null)
					{
						obj3 = null;
					}
					else
					{
						PvfOrdinaryRewards pvfOrdinaryRewards = new PvfOrdinaryRewards(live?.OrdinaryRewards ?? PvfFixture(config.ResolvePath(text10)), config.Game.Bootstrap.OrdinaryMissingCreationWeight);
						pvfOrdinaryRewards.GmDrops = cn115GmDropRules;
						pvfOrdinaryRewards.WeaponBias = ((live == null) ? null : Cn110WeaponBias.ForContent(live));
						pvfOrdinaryRewards.IsStackable = (uint num42) => (object)content.FindStackable(num42) != null;
						pvfOrdinaryRewards.EquipmentRarity = (uint num42) =>
						{
							PvfContentRecord pvfContentRecord = content.FindEquipment(num42);
							return ((object)pvfContentRecord != null) ? ((int)PvfNpcShopCatalog.Scalar(pvfContentRecord, "[rarity]")) : (-1);
						};
						obj3 = pvfOrdinaryRewards;
					}
					PvfOrdinaryRewards ordinaryRewards = (PvfOrdinaryRewards)obj3;
					Cn115Inventory cn115Inventory = inventory;
					PvfTownCatalog towns = new PvfTownCatalog(live?.Towns ?? PvfFixture(config.ResolvePath(config.Game.Bootstrap.TownCatalogPath)));
					string questAdventureCatalogPath2 = config.Game.Bootstrap.QuestAdventureCatalogPath;
					string questProfilePath = ((questAdventureCatalogPath2 != null) ? config.ResolvePath(questAdventureCatalogPath2) : null);
					string text11 = ((live != null) ? "" : config.Game.Bootstrap.AbyssRewardsPath);
					Cn115QuestAdventure adventure = new Cn115QuestAdventure(characters3, progression2, rewards, bootstrap4, log2, profilePath, cn115QuestRuntime, ordinaryProfilePath, ordinaryRewards, cn115Inventory, towns, questProfilePath, (text11 != null) ? new PvfAbyssRewards(live?.AbyssRewards ?? PvfFixture(config.ResolvePath(text11)))
					{
						Content = live,
						GmDrops = cn115GmDropRules,
						EquipmentRarity = (uint num42) =>
						{
							PvfContentRecord pvfContentRecord = live?.Items.FindEquipment(num42);
							return ((object)pvfContentRecord != null) ? ((int)PvfNpcShopCatalog.Scalar(pvfContentRecord, "[rarity]")) : (-1);
						}
					} : null, pvfAdventureCatalog, (live != null && inventory != null) ? Cn115WeiyangRuntime.Create(live, inventory, new SqliteInventoryStore(database), new SqliteAdventureStore(database), config.ResolvePath("weiyang-protocol.json")) : null, pvfSkinCatalog)
					{
						EndkeeperOmen = ((live != null && cn115Inventory != null) ? new Cn115EndkeeperOmen(live, characters3, cn115Inventory, new SqliteEndkeeperProgressStore(database)) : null),
						SpecialRuleStoreR151 = new SqliteSpecialDungeonStore(database),
						WorldBossResultsR192 = new Cn110WorldBossResultStoreR192(database),
						OrdinaryTerminalStoreR270 = new Cn110OrdinaryTerminalStoreR270(database),
						AdventureTerminalStoreR278 = new Cn110AdventureTerminalStoreR278(database),
						CardClaimDeliveryStoreR286 = new Cn110CardClaimDeliveryStoreR286(database),
						OrdinarySoloStoreR302 = new SqliteAdventureStore(database),
						OrdinarySoloPvfR302 = live?.Source.Fingerprint,
						StorySoloStoreR319 = new SqliteAdventureStore(database),
						StorySoloPvfR319 = live?.Source.Fingerprint,
						PaidDungeonStoreR159 = new SqliteAdventureStore(database),
						TunerAdventureStoreR167 = new SqliteAdventureStore(database),
						TunerAdmissionStoreR167 = new SqliteSpecialDungeonStore(database),
						TunerPvfFingerprintR167 = live?.Source.Fingerprint,
						OrdinaryPartiesR175 = partyCreate?.Directory,
						ReleasePreviousOtherGroup = (GameConnectionState conn, ushort seq, byte[] body, CancellationToken ct) =>
							partyCreate?.ReleasePreviousOtherGroup is { } release ? release(conn, seq, body, ct) : Task.CompletedTask,
						OrdinaryPartyPublisher = partyCreate,
						OrdinaryPartyStoreR175 = new SqliteAdventureStore(database),
						OrdinaryPartyPvfR175 = live?.Source.Fingerprint,
						LegacyHell = ((live != null && (object)pvfAdventureTemplates != null && pvfContentStore != null) ? new Cn115LegacyHell(live, pvfAdventureTemplates, new SqliteInventoryStore(database), characters, pvfContentStore, config.Game.Bootstrap)
						{
							GmDrops = cn115GmDropRules
						} : null),
						Wisdom = ((live != null && (object)pvfAdventureTemplates != null) ? new Cn115Wisdom(live, pvfAdventureTemplates, new SqliteInventoryStore(database), characters, inventory, config.Game.Bootstrap)
						{
							GmDrops = cn115GmDropRules,
							Wishes = sqliteWishStore
						} : null),
						Training = training,
						SpecEvents = cn115SpecEvents2,
						Passes = passes,
						BoostUpPass = boostUpPass,
						WeeklyActivity = activityEvents,
						FameMaximum = fameMaximumStore,
						SharedPlayTasks = database.PlayTasks,
						OperationGate = operationGate,
						GmDrops = cn115GmDropRules,
						ExplorerClub = explorer,
						Odyssey = odyssey,
						Settlement = ((live == null) ? null : new Cn115DungeonSettlement(characters, live.DungeonExperience, live.ExplorerClub, new PvfQuestRewards(content), config.Game.Bootstrap.SupportedTownMaximumLevel)
						{
							ExperiencePotionInventory = inventory,
							AccountExperience = new SqliteExplorerStore(database).ContributedExperience,
							Odyssey = odyssey,
							Creatures = inventory?.Creatures,
							Premiums = cn115Premiums,
							GuildDungeonExpBonusPercent = guild.ActiveDungeonExpBonusPercent,
							SeasonClear = (CharacterRecord seasonCharacter, uint seasonDungeon, byte seasonDifficulty, string seasonRun) =>
							{
								inventory?.SeasonLevel?.OnDungeonClear(seasonCharacter, seasonDungeon, seasonDifficulty, seasonRun);
							}
						})
					};
					adventure.NativeGuild = nativeGuild;
					if (live != null && lotteryRewards != null)
					{
						adventure.SeaGroundRewards = (uint dungeon) => new Cn115SpecialGroundRewards(live.GetSpecialGroundDrops(dungeon), lotteryRewards, live.IsContentGroundRecipe, live.GetContentRewardRecipe);
					}
					if (live != null && pvfAdventureTemplates != null && partyCreate != null)
					{
						adventure.ParadoxBattles = new Cn110ParadoxBattlesR26(live, pvfAdventureTemplates, new Cn110ParadoxBattleStoreR26(database), TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes))
						{
							FreeEntryMaterials = () => cn115GmDropRules.Access.FreeEntryMaterials
						};
						adventure.ParadoxTownBoard = partyCreate.ParadoxCommand;
						adventure.ParadoxDiscover = partyCreate.ParadoxDiscover;
						partyCreate.ParadoxNode = adventure.ParadoxNode;
						adventure.MineBattle = new Cn110MineBattleR33(live, pvfAdventureTemplates, new Cn110MineWeekStoreR33(database), TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes));
						partyCreate.MineR33 = adventure.OpenMineR33;
						Cn115RedMineRuntime cn115RedMineRuntime = new Cn115RedMineRuntime(adventure.MineBattle, characters, adventure, log)
						{
							FameResolver = inventory != null ? inventory.Fame : null,
							InventoryStore = new SqliteInventoryStore(database),
							Skills = skills2,
							IgnoreAdmissionLimits = () => cn115GmDropRules.Access.IgnoreWeeklyEntryLimits
						};
						adventure.RedMineNative = cn115RedMineRuntime;
						if (conquest115 != null)
						{
							conquest115.RedMineNative = cn115RedMineRuntime;
						}
						ushort[] allOps = RedMineCn115.AllOps;
						foreach (ushort opMine in allOps)
						{
							IGameMessageHandler gameMessageHandler2 = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == opMine);
							if (gameMessageHandler2 != null)
							{
								handlers.Remove(gameMessageHandler2);
							}
							handlers.Add(new Cn115RedMineHandler(opMine, cn115RedMineRuntime));
						}
					}
					cn115AcceptQuestHandler.Adventure = adventure;
					cn115SelectCharacterHandler2.RestoreAdventureAsync = async (GameConnectionState connection, CharacterRecord player, CancellationToken ct) =>
					{
						await adventure.DeliverPendingEndkeeperOmenAsync(connection, player, ct);
						if (training != null)
						{
							await training.RestoreAsync(connection, player, ct);
						}
						await adventure.RestoreWeiyangAsync(connection, player, ct);
						await adventure.ShowParadoxTownBoard(connection, player, ct);
						if (connection.QuestTownId != 238)
						{
							await adventure.SyncMercenaryStateAsync(connection, player, ct);
						}
						if (adventure.RedMineNative != null)
						{
							await adventure.RedMineNative.SyncTownAsync(connection, player, ct);
						}
						if (adventure.Borderline != null)
						{
							await adventure.Borderline.SyncTownAsync(connection, player, ct);
						}
					};
					gmQuickRoom = new Cn115GmQuickRoom(new SqliteAccountStore(database), adventure);
					adventure.SpecialChannelTown = specialTown;
					adventure.ConquestEntries = conquestEntries;
					adventure.Fatigue = bootstrap3?.Fatigue;
					if (live != null && bootstrap3?.Fatigue != null)
					{
						adventure.OrdinaryFatigue = new Cn110OrdinaryFatigue(live, new SqliteInventoryStore(database), bootstrap3.Fatigue, config.Game.Bootstrap.Fatigue);
					}
					adventure.OrdinaryCards = cn115OrdinaryCards;
					if (live != null && cn115OrdinaryCards != null)
					{
						cn115OrdinaryCards.Subjugation = Cn110SubjugationRewards.Create(live);
					}
					if (live != null)
					{
						adventure.Subjugation = Cn110Subjugation.Create(live, database, config.Game.Bootstrap.LocalPermanentItems);
						adventure.Subjugation.GmDrops = cn115GmDropRules;
					}
					if (live != null && cn115OrdinaryCards != null)
					{
						cn115OrdinaryCards.Subjugation = Cn110SubjugationRewards.Create(live);
					}
					if (live != null)
					{
						adventure.Subjugation = Cn110Subjugation.Create(live, database, config.Game.Bootstrap.LocalPermanentItems);
						adventure.Subjugation.GmDrops = cn115GmDropRules;
						adventure.Subjugation.Parties = partyCreate?.Directory;
					}
					if (live != null && partyCreate != null)
					{
						adventure.OrdinaryTournament = new Cn110OrdinaryTournament(live, new SqliteInventoryStore(database), characters, partyCreate.Directory, config.Game.Bootstrap.LocalPermanentItems)
						{
							GmDrops = cn115GmDropRules
						};
					}
					if (live != null && partyCreate != null)
					{
						adventure.TunerAdmission = new Cn110TunerAdmission(live, new SqliteInventoryStore(database), partyCreate.Directory, config.Game.Bootstrap.LocalPermanentItems)
						{
							Alternatives = (live.Source.Contains("etc/detectionstone.etc") ? new Cn110MaterialAlternatives(live.Documents) : null)
						};
					}
					if (adventure.TunerAdmission != null)
					{
						foreach (Cn115ChatHandler item15 in handlers.OfType<Cn115ChatHandler>())
						{
							item15.AbyssAdventure = adventure;
						}
					}
					foreach (Cn115ExitGameHandler item16 in handlers.OfType<Cn115ExitGameHandler>())
					{
						Func<GameConnectionState, ushort, CancellationToken, Task> prevBeforeExit = item16.BeforeExit;
						item16.BeforeExit = async (GameConnectionState connection, ushort sequence, CancellationToken token) =>
						{
							adventure.CloseOnExplicitExit(connection);
							if (conquest115 != null)
							{
								await conquest115.ExitGameAsync(connection, sequence, token).ConfigureAwait(continueOnCapturedContext: false);
							}
							if (prevBeforeExit != null)
							{
								await prevBeforeExit(connection, sequence, token).ConfigureAwait(continueOnCapturedContext: false);
							}
						};
					}
					foreach (Cn115ReturnSelectionHandler item17 in handlers.OfType<Cn115ReturnSelectionHandler>())
					{
						Func<GameConnectionState, ushort, CancellationToken, Task> prevBeforeReturnSelection = item17.BeforeReturnSelection;
						item17.BeforeReturnSelection = async (GameConnectionState connection, ushort sequence, CancellationToken token) =>
						{
							adventure.CloseOnExplicitExit(connection);
							if (conquest115 != null)
							{
								await conquest115.ReturnToSelectionAsync(connection, sequence, token).ConfigureAwait(continueOnCapturedContext: false);
							}
							if (prevBeforeReturnSelection != null)
							{
								await prevBeforeReturnSelection(connection, sequence, token).ConfigureAwait(continueOnCapturedContext: false);
							}
						};
					}
					if (legions != null && live != null && (object)pvfAdventureTemplates != null)
					{
						PvfLegionAdventure pvfLegionAdventure = new PvfLegionAdventure(live, pvfAdventureTemplates.Ordinary, config.Game.Bootstrap.LegionClearDelaysMilliseconds);
						legions.AttachAdventure(adventure, pvfLegionAdventure.Stage, pvfLegionAdventure.DeathMilliseconds);
						legions.Recover();
					}
					if (raidPreparation != null && live != null && (object)pvfAdventureTemplates != null)
					{
						PvfBakalAdventure pvfBakalAdventure = new PvfBakalAdventure(live, pvfAdventureTemplates.Ordinary);
						raidPreparation.AttachAdventure(adventure, pvfBakalAdventure.Build);
						if (legions != null)
						{
							legions.Raids = raidPreparation;
						}
						adventure.PartyRunStoreR1729 = new SqliteSpecialDungeonStore(database);
						ChannelScriptCatalog michaelaChannels = new ChannelScriptCatalog(ChannelScriptText.Decode(channelCatalog.ScriptPlaintext));
						raidPreparation.AttachMichaelaField(adventure, () => Cn110MichaelaFieldR32.ReadField(live, pvfAdventureTemplates));
						raidPreparation.AttachDiregieSingleR1740(adventure, () => Cn110DiregieSinglePlayableR1740.Read(live, pvfAdventureTemplates, PvfDiregieCatalog.Dialect.Single), () => Cn110DiregieSinglePlayableR1740.Read(live, pvfAdventureTemplates, PvfDiregieCatalog.Dialect.Normal), (PvfDiregieCatalog.Dialect dialect) => Cn110DiregieSinglePlayableR1740.Read(live, pvfAdventureTemplates, dialect));
						raidPreparation.AttachMichaelaLobby(() => Cn110MichaelaLobbyR31.ReadHome(live, pvfAdventureTemplates), (GameConnectionState c) =>
						{
							ChannelScriptCatalog.Entry entry = michaelaChannels.Find(c.Cn115ServerNo, c.Cn115ChannelNo);
							return (object)entry != null && entry.Type == 121 && entry.Dungeon == "[michaela_raid]";
						}, () => Cn110MichaelaOpeningR33.Read(live.Source.ReadCompiledTable("contents/2026/fallensaintmichaela/etc/michaelaraid.normal.ctp"), live.Source.ReadCompiledTable("contents/2026/fallensaintmichaela/etc/michaelaraid.normal.object.ctp")));
						try
						{
							live.GetPvfDiregieRaid();
							live.GetDiregieNodeRooms();
							live.GetDiregieFieldRoom();
							raidPreparation.WarmupDiregieRoutes();
							raidPreparation.WarmupMichaelaRoutes();
						}
						catch (Exception ex7) when ((ex7 is IOException || ex7 is InvalidDataException || ex7 is PvfFormatException || ex7 is KeyNotFoundException) ? true : false)
						{
							log.Write(LogLevel.Warn, "PVF", "狄瑞吉/米歇尔团本启动期预热跳过: " + ex7.Message);
						}
						raidPreparation.AttachNabel(new PvfNabelAdventure(live, pvfAdventureTemplates.Ordinary).Build);
						PvfInaeAdventure pvfInaeAdventure = new PvfInaeAdventure(live, pvfAdventureTemplates.Ordinary);
						raidPreparation.AttachInae(pvfInaeAdventure.Build, pvfInaeAdventure.Placement);
						PvfMistRaidAdventure pvfMistRaidAdventure = new PvfMistRaidAdventure(live, pvfAdventureTemplates.Quest);
						raidPreparation.AttachMistAdventure(pvfMistRaidAdventure.Build, pvfMistRaidAdventure.Spawn, pvfMistRaidAdventure.Cross);
						ushort[] array26 = new ushort[4] { 2188, 2192, 2193, 2194 };
						ushort[] array27 = array26;
						foreach (ushort opcode9 in array27)
						{
							handlers.Add(new Cn115BakalBattleHandler(opcode9, raidPreparation));
						}
						PvfLegacyRaidAdventure pvfLegacyRaidAdventure = new PvfLegacyRaidAdventure(live, pvfAdventureTemplates.Ordinary);
						raidPreparation.Legacy?.AttachAdventure(adventure, pvfLegacyRaidAdventure.Build, pvfLegacyRaidAdventure.MazeCount, pvfLegacyRaidAdventure.Choices, new PvfPreyTravel(live, live.GetPvfRaid(PvfRaidKind.Prey)), (PvfRaidCatalog raid) => PvfRaidTownGate.Read(live, raid));
						ushort[] array28 = new ushort[14]
						{
							2062, 2070, 654, 2072, 2074, 2305, 2309, 2304, 2346, 2307,
							2272, 2273, 2059, 2069
						};
						ushort[] array29 = array28;
						foreach (ushort opcode10 in array29)
						{
							handlers.Add(new Cn115BakalBattleHandler(opcode10, raidPreparation));
						}
					}
					if (totalWar != null && live != null && (object)pvfAdventureTemplates != null)
					{
						PvfTotalWarAdventure pvfTotalWarAdventure = new PvfTotalWarAdventure(live, pvfAdventureTemplates.Ordinary);
						totalWar.AttachAdventure(adventure, pvfTotalWarAdventure.Prepare);
						totalWar.Recover();
					}
					if (meister != null && live != null && (object)pvfAdventureTemplates != null)
					{
						meisterScenes = new PvfMeisterAdventure(live, pvfAdventureTemplates.Ordinary);
						meister.Attach(adventure);
						meister.Recover();
					}
					if (castle != null && live != null && (object)pvfAdventureTemplates != null)
					{
						castleScenes = new PvfCastleAdventure(live, pvfAdventureTemplates.Ordinary);
						castle.Attach(adventure);
						castle.Recover();
					}
					if (seon.Count > 0 && live != null && (object)pvfAdventureTemplates != null)
					{
						seonScenes = new PvfSeonAdventure(live, pvfAdventureTemplates.Ordinary);
						foreach (Cn115SeonPreparation item18 in seon)
						{
							item18.Attach(adventure);
							item18.Recover();
						}
					}
					if (oculus != null && live != null && (object)pvfAdventureTemplates != null)
					{
						oculusScenes = new PvfOculusAdventure(live, pvfAdventureTemplates.Ordinary);
						adventure.OculusChannel = oculus.Channel;
						oculus.Attach(adventure);
						oculus.Recover();
					}
					if (blackPurgatory != null && live != null && (object)pvfAdventureTemplates != null)
					{
						blackPurgatoryScenes = new PvfLegacyRaidAdventure(live, pvfAdventureTemplates.Ordinary);
						adventure.BlackPurgatoryChannel = blackPurgatory.Channel;
						blackPurgatory.Attach(adventure);
						blackPurgatory.Recover();
					}
					if (tayberrs != null && live != null && (object)pvfAdventureTemplates != null)
					{
						tayberrsScenes = new PvfLegacyRaidAdventure(live, pvfAdventureTemplates.Ordinary);
						tayberrs.Attach(adventure);
						tayberrs.Recover();
					}
					if (assault != null && live != null && (object)pvfAdventureTemplates != null)
					{
						assaultScenes = new PvfLegacyRaidAdventure(live, pvfAdventureTemplates.Ordinary);
						assault.Attach(adventure);
						assault.Recover();
					}
					if (dazzlement != null && live != null && (object)pvfAdventureTemplates != null)
					{
						dazzlementScenes = new PvfDazzlementAdventure(live, live.GetDazzlement(), pvfAdventureTemplates.Ordinary);
						dazzlement.Attach(adventure);
						dazzlement.Recover();
					}
					if (grave != null && live != null && (object)pvfAdventureTemplates != null)
					{
						graveScenes = new PvfGraveAdventure(live, live.GetGrave(), pvfAdventureTemplates.Ordinary);
						grave.Attach(adventure);
						grave.Recover();
					}
					if (origin != null && live != null && (object)pvfAdventureTemplates != null)
					{
						originScenes = new PvfOriginAdventure(live, live.GetOrigin(), pvfAdventureTemplates.Ordinary);
						origin.Attach(adventure);
						origin.Recover();
					}
					if (grief != null && live != null && (object)pvfAdventureTemplates != null)
					{
						griefScenes = new PvfGriefAdventure(live, live.GetGrief(), pvfAdventureTemplates.Ordinary);
						grief.Attach(adventure);
						grief.Recover();
					}
					if (inflorescence != null && live != null && (object)pvfAdventureTemplates != null)
					{
						inflorescenceScenes = new PvfLegacyRaidAdventure(live, pvfAdventureTemplates.Ordinary);
						inflorescence.Attach(adventure);
						inflorescence.Recover();
					}
					if (spiritHeaven != null && live != null && (object)pvfAdventureTemplates != null)
					{
						spiritHeavenScenes = new PvfSpiritHeavenAdventure(live, pvfAdventureTemplates.Ordinary);
						spiritHeaven.Attach(adventure);
						spiritHeaven.Recover();
					}
					if (arbitrator != null && live != null && (object)pvfAdventureTemplates != null)
					{
						arbitratorScenes = new PvfLegacyRaidAdventure(live, pvfAdventureTemplates.Ordinary);
						arbitrator.Attach(adventure);
						arbitrator.Recover();
					}
					if (asrahanLibrary != null && live != null && (object)pvfAdventureTemplates != null)
					{
						asrahanLibraryScenes = new PvfLegacyRaidAdventure(live, pvfAdventureTemplates.Ordinary);
						asrahanLibrary.Attach(adventure);
						asrahanLibrary.Recover();
					}
					if (asrahanScriptorium != null && live != null && (object)pvfAdventureTemplates != null)
					{
						asrahanScriptoriumScenes = new PvfLegacyRaidAdventure(live, pvfAdventureTemplates.Ordinary);
						asrahanScriptorium.Attach(adventure);
						asrahanScriptorium.Recover();
					}
					if (asrahanPre != null && live != null && (object)pvfAdventureTemplates != null)
					{
						asrahanPreScenes = new PvfAsrahanPreAdventure(live, live.GetAsrahanPre(), pvfAdventureTemplates.Ordinary);
						asrahanPre.Attach(adventure);
						asrahanPre.Recover();
					}
					if (conquest115 != null && live != null && (object)pvfAdventureTemplates != null)
					{
						conquest115Scenes = new PvfConquest115Adventure(live, pvfAdventureTemplates.Ordinary);
						conquest115.Attach(adventure);
						conquest115.Recover();
						borderline?.Attach(adventure);
						ushort[] array30 = new ushort[2] { 2272, 2273 };
						ushort[] array31 = array30;
						foreach (ushort opVote in array31)
						{
							IGameMessageHandler gameMessageHandler3 = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == opVote);
							if (gameMessageHandler3 != null)
							{
								handlers.Remove(gameMessageHandler3);
							}
							handlers.Add(new Cn115Conquest115Handler(opVote, conquest115, gameMessageHandler3));
						}
					}
					if (storm != null && live != null && (object)pvfAdventureTemplates != null)
					{
						stormScenes = new PvfLegacyRaidAdventure(live, pvfAdventureTemplates.Ordinary);
						storm.Attach(adventure);
						storm.Recover();
					}
					if (watcher != null && live != null && (object)pvfAdventureTemplates != null)
					{
						watcherScenes = new PvfLegacyRaidAdventure(live, pvfAdventureTemplates.Ordinary);
						watcher.Attach(adventure);
						watcher.Recover();
					}
					if (rubyCurse != null && live != null && (object)pvfAdventureTemplates != null)
					{
						rubyScenes = new PvfRubyCurseAdventure(live, pvfAdventureTemplates.Ordinary);
						rubyCurse.Attach(adventure);
					}
					ushort[] opCodes = Cn115QuestAdventure.OpCodes;
					ushort[] array32 = opCodes;
					foreach (ushort op10 in array32)
					{
						IGameMessageHandler gameMessageHandler4 = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == op10);
						if (gameMessageHandler4 != null)
						{
							handlers.Remove(gameMessageHandler4);
						}
						handlers.Add(new Cn115QuestAdventureHandler(op10, adventure, gameMessageHandler4));
					}
					if (inventory != null && cn115ShopInventory != null)
						handlers.Add(new Cn115PlayerDrop(new SqliteInventoryStore(database), inventory, cn115ShopInventory, characters));
				}
				goto IL_bbd6;
			}
			IL_bbd6:
			PvfStringTable pvfStringTable = null;
			if (live != null)
			{
				pvfStringTable = new PvfStringTable(live.Documents);
			}
			else
			{
				string stringTablePath = config.Game.Bootstrap.StringTablePath;
				if (stringTablePath != null && stringTablePath.Length > 0)
				{
					try
					{
						pvfStringTable = new PvfStringTable(config.ResolvePath(stringTablePath));
					}
					catch (Exception ex8) when (((ex8 is IOException || ex8 is InvalidDataException) ? 1 : 0) != 0)
					{
						log.Write(LogLevel.Warn, "BOOT", "客户端串表不可用，GM 显示名回退为脚本引用：" + ex8.Message);
					}
				}
			}
			if (pvfStringTable != null)
			{
				log.Write(LogLevel.Info, "BOOT", $"客户端串表 {pvfStringTable.Tables} 张、{pvfStringTable.Entries} 条");
			}
			if (inventory != null && pvfContentStore != null)
			{
				inventory.AvatarCapacity = new Cn110AvatarExpansion(new Cn110AvatarCapacityStore(database), new SqliteInventoryStore(database), inventory, (uint num42) => pvfContentStore.FindStackable(num42), (string text13) => pvfStringTable?.Expand(text13) ?? text13, config.Game.Bootstrap, log);
				inventory.CharacterSlotCapacity = new Cn110CharacterSlotExpansionR1792(new Cn110CharacterCapacityR1791(database), new SqliteInventoryStore(database), inventory, (uint num42) => pvfContentStore.FindStackable(num42), (string text13) => pvfStringTable?.Expand(text13) ?? text13, bootstrap3.Capacity, log);
			}
			if (inventory != null)
			{
				inventory.GoldCarry = new Cn110GoldCarry(new Cn110GoldCarryStore(database), characters, inventory, config.Game.Bootstrap, log);
				handlers.Add(inventory.GoldCarry);
			}
			if (inventory != null && pvfContentStore != null)
			{
				inventory.AvatarPresets = new Cn110AvatarPresets(new Cn110AvatarPresetStore(database, config.Game.Bootstrap.AvatarPresetInitialCount), new SqliteInventoryStore(database), characters, inventory, (uint num42) => pvfContentStore.FindStackable(num42), (string text13) => pvfStringTable?.Expand(text13) ?? text13, config.Game.Bootstrap, log);
				foreach (IGameMessageHandler item19 in inventory.AvatarPresets.Handlers())
				{
					handlers.Add(item19);
				}
			}
			if (inventory != null && pvfContentStore != null)
			{
				handlers.Add(new Cn110AvatarOptionBox(characters, new SqliteInventoryStore(database), inventory, (uint num42) => pvfContentStore.FindStackable(num42), log));
			}
			if (inventory != null && pvfContentStore != null)
			{
				handlers.Add(new Cn110AvatarDye(characters, new SqliteInventoryStore(database), inventory, (uint num42) => pvfContentStore.FindStackable(num42), config.Game.Bootstrap, log));
			}
			PvfItemIndex pvfItemIndex = null;
			if (live != null)
			{
				pvfItemIndex = new PvfItemIndex(live.Documents, pvfStringTable);
			}
			else
			{
				string itemIndexPath = config.Game.Bootstrap.ItemIndexPath;
				if (itemIndexPath != null && itemIndexPath.Length > 0)
				{
					try
					{
						pvfItemIndex = new PvfItemIndex(config.ResolvePath(itemIndexPath));
					}
					catch (Exception ex9) when (((ex9 is IOException || ex9 is InvalidDataException) ? 1 : 0) != 0)
					{
						log.Write(LogLevel.Warn, "BOOT", "物品索引不可用，GM 分类浏览关闭：" + ex9.Message);
					}
				}
			}
			if (pvfItemIndex != null && live == null)
			{
				log.Write(LogLevel.Info, "BOOT", $"物品索引 {pvfItemIndex.Total} 条，其中 {pvfItemIndex.ResolvedNames} 条有中文名");
			}
			NpkIconPack npkIconPack = null;
			string iconPackPath = config.Game.Bootstrap.IconPackPath;
			if (iconPackPath != null && iconPackPath.Length > 0)
			{
				try
				{
					npkIconPack = new NpkIconPack(config.ResolvePath(iconPackPath));
				}
				catch (Exception ex10) when (((ex10 is IOException || ex10 is InvalidDataException) ? 1 : 0) != 0)
				{
					log.Write(LogLevel.Warn, "BOOT", "图标包不可用，GM 只显示文字：" + ex10.Message);
				}
			}
			if (npkIconPack != null)
			{
				log.Write(LogLevel.Info, "BOOT", $"客户端图标表 {npkIconPack.Sheets} 张");
			}
			Cn115GmConsole cn115GmConsole = new Cn115GmConsole(new SqliteGmConsoleStore(database), new SqliteInventoryStore(database), characters, inventory, content, pvfContentStore, pvfStringTable, pvfItemIndex, cn115ShopInventory, npkIconPack);
			Cn115GmAdministration cn115GmAdministration = new Cn115GmAdministration(characters, new SqliteInventoryStore(database), new SqliteCashShopStore(database), (content != null) ? new PvfQuestRewards(content) : null, pvfQuestChain, log);
			cn115GmAdministration.Operations = new SqliteGmStore(database);
			cn115GmAdministration.SkillCatalog = pvfSkillCatalog;
			cn115GmAdministration.Content = content;
			cn115GmAdministration.Bootstrap = config.Game.Bootstrap;
			cn115GmAdministration.Strings = pvfStringTable;
			cn115GmAdministration.Storage = cn115Storage;
			cn115GmAdministration.StorageNames = cn115GmConsole.Names;
			cn115GmAdministration.SkillPreferences = new SqliteSkillStore(database);
			cn115GmAdministration.Skills = skills2;
			cn115GmAdministration.BlackDiamond = blackDiamond;
			Cn115GmAdministration administration = cn115GmAdministration;
			if (raidModuleFactories.Count != raidModules.RaidIds.Count)
			{
				throw new InvalidOperationException("Raid modules require the live CN recruitment composition");
			}
			Cn110DungeonCampPresence cn110DungeonCampPresence;
			if (townPresence != null)
			{
				Func<GameConnectionState, uint, uint, long?> baseCampGroup = ((cn110DungeonCampPresence == null) ? null : new Func<GameConnectionState, uint, uint, long?>(cn110DungeonCampPresence.Group));
				townPresence.CampGroup = (GameConnectionState c, uint town, uint area) => (town != 8) ? baseCampGroup?.Invoke(c, town, area) : nativeGuild?.ResolveGuildHallGroup(c, town, area);
			}
			if (invitations != null && townPresence != null)
			{
				invitations.IsVisiblePeer = townPresence.CanInteract;
			}
			if (invitations != null)
			{
				int num24 = handlers.FindIndex((IGameMessageHandler h) => h.Category == 1 && h.OpCode == 13);
				if (num24 < 0)
				{
					throw new InvalidOperationException("Missing C13 fallback for ordinary party lifecycle");
				}
				handlers[num24] = new Cn110OrdinaryPartyLeaveHandler(invitations, handlers[num24]);
				int num25 = handlers.FindIndex((IGameMessageHandler h) => h.Category == 1 && h.OpCode == 14);
				if (num25 >= 0)
				{
					handlers[num25] = new Cn110OrdinaryPartyWalkoutHandler(invitations, handlers[num25]);
				}
				else
				{
					handlers.Add(new Cn110OrdinaryPartyWalkoutHandler(invitations));
				}
			}
			ConcurrentDictionary<long, long> onlineCharactersByConnection = new ConcurrentDictionary<long, long>();
			ConcurrentDictionary<long, GameConnectionState> activeGameConnections = new ConcurrentDictionary<long, GameConnectionState>();
			Cn115QuestAdventure cn115QuestAdventure = handlers.OfType<Cn115QuestAdventureHandler>().FirstOrDefault()?.Adventure;
			if (inventory != null && config.Game.FirstPacket == FirstPacketMode.Cn115)
			{
				var achievements = inventory.Achievements = new Cn115Achievements(database, characters, inventory);
				handlers.Add(new Cn115Achievements.Request(1983, achievements));
				handlers.Add(new Cn115Achievements.Request(1984, achievements));
				if (cn115QuestAdventure != null)
				{
					var home = cn115QuestAdventure.DungeonLife = new Cn115DungeonLife(database);
					foreach (ushort op in new ushort[] { 1908, 1922, 1928 })
						handlers.Add(new Cn115DungeonLife.Request(op, home));
				}
			}
			if (inventory != null && handlers.OfType<Cn115ChatHandler>().FirstOrDefault() is { } marriageChat)
			{
				var marriage = new Cn115Marriage(database, characters, inventory, log, townPresence);
				if (content != null) marriage.ConfigureScoreCatalog(content);
				marriageChat.Marriage = marriage;
				foreach (var select in handlers.OfType<Cn115SelectCharacterHandler>()) select.Marriage = marriage;
				if (cn115QuestAdventure != null)
				{
					cn115QuestAdventure.Marriage = marriage;
					marriage.CanVisit = cn115QuestAdventure.AllowsPartnerVisit;
				}
				if (townPresence != null)
				{
					var street = townPresence.IsPublicTownArea;
					var camp = townPresence.CampGroup;
					townPresence.IsPublicTownArea = (town,area) => !Cn115DungeonLife.IsHome(town) && town != 101 && (town,area) != (39u,6u) && street?.Invoke(town,area) == true;
					townPresence.CampGroup = (conn,town,area) => Cn115DungeonLife.IsHome(town) ? null : town == 101 || (town,area) == (39u,6u)
						? marriage.PrivateGroup(conn,town) : camp?.Invoke(conn,town,area);
				}
				foreach (var shop in handlers.OfType<Cn115NpcShopHandler>()) shop.Marriage = marriage;
				foreach (ushort op in Cn115Marriage.Commands)
					handlers.Add(new Cn115MarriageHandler(op, marriage));
			}
			if (live != null && inventory != null)
			{
				Cn110MercenaryGroupCatalog cn110MercenaryGroupCatalog = Cn110MercenaryGroupCatalog.TryLoad(live.Source);
				if (cn110MercenaryGroupCatalog != null)
				{
					byte defaultServerNo = (byte)((config.Servers.Count <= 0) ? 1 : checked((byte)Math.Clamp(config.Servers[0].ServerId, 1, 255)));
					cn110MercenaryGroupService = new Cn110MercenaryGroupService(cn110MercenaryGroupCatalog, new Cn110MercenaryGroupStore(database), characters, inventory, defaultServerNo);
					bufferRental = new Cn110BufferRentalService(cn110MercenaryGroupCatalog, cn110MercenaryGroupService, new Cn110BufferRentalStore(database), characters, inventory, log, () => activeGameConnections.Values);
					if (cn110ParadoxCommandsR != null)
					{
						cn110ParadoxCommandsR.MercenaryTicketBonuses = cn110MercenaryGroupService.DailyTicketBonuses;
					}
					if (cn115QuestAdventure != null)
					{
						cn115QuestAdventure.MercenaryGroup = cn110MercenaryGroupService;
						cn115QuestAdventure.HasUnclaimedBufferRentalReward = bufferRental.HasUnclaimedRewards;
					}
					ushort[] allOps2 = Cn110BufferRentalService.AllOps;
					foreach (ushort brOp in allOps2)
					{
						IGameMessageHandler gameMessageHandler5 = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == brOp);
						if (gameMessageHandler5 != null)
						{
							handlers.Remove(gameMessageHandler5);
						}
						handlers.Add(new Cn110BufferRentalHandler(brOp, bufferRental));
					}
					log.Write(LogLevel.Info, "BOOT", $"佣兵团特性与辅助派遣已启用（等级上限 Lv{cn110MercenaryGroupCatalog.MaxPlayableLevel}，可派遣频道 [{string.Join(',', cn110MercenaryGroupCatalog.RentableChannels.Keys.Order())}]）");
				}
			}
			Cn115RepresentativeCharacterService? representativeCharacter = null;
			if (inventory != null)
			{
				Cn115RepresentativeCharacterStore repStore = new Cn115RepresentativeCharacterStore(database);
				repStore.EnsureSchema();
				byte repServerNo = (byte)((config.Servers.Count <= 0) ? 1 : checked((byte)Math.Clamp(config.Servers[0].ServerId, 1, 255)));
				representativeCharacter = new Cn115RepresentativeCharacterService(
					repStore,
					characters,
					inventory,
					new SqliteInventoryStore(database),
					new Cn110AvatarPresetStore(database, config.Game.Bootstrap.AvatarPresetInitialCount),
					new Cn110PreferenceStore(database),
					cn110ExpertJobs,
					repServerNo,
					log,
					() => activeGameConnections.Values,
					bufferRental != null ? bufferRental.ResolveAccountByApiToken : null);
				handlers.RemoveAll((IGameMessageHandler h) => h.Category == 1 && h.OpCode is Cn115RepresentativeCharacterService.SetRepresentativeOpcode or Cn115RepresentativeCharacterService.InitCommunityStateOpcode);
				handlers.Add(new Cn115RepresentativeCharacterService.SetHandler(representativeCharacter));
				handlers.Add(new Cn115RepresentativeCharacterService.InitCommunityStateHandler(log));
			}
			string localClientDirectory = ((OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(config.ClientDirectory)) ? config.ResolvePath(config.ClientDirectory) : null);
			Cn115AiDungeonLearningService aiDungeonLearning = new Cn115AiDungeonLearningService(database, log);
			aiDungeonLearning.EnsureSchema();
			Cn115AiCompanionService aiCompanions = new Cn115AiCompanionService(database, eliteCompanionStore, characters, config.Game.Bootstrap, log, inventory, skills2, progression, cn115QuestRuntime, (content != null) ? new PvfQuestRewards(content) : null, cn115QuestAdventure?.OrdinaryRewards, cn115QuestAdventure?.Settlement)
			{
				IsCharacterOnline = (long charId) => onlineCharactersByConnection.Values.Any((long v) => v == charId),
				LocalClientDirectory = localClientDirectory,
				BuffSwap = inventory?.BuffSwap,
				DungeonLearning = aiDungeonLearning
			};
			aiCompanions.EnsureSchema();
			aiCompanions.TryWriteLocalTacticsLua(null);
			if (raidPreparation != null)
			{
				raidPreparation.DungeonLearning = aiDungeonLearning;
			}
			foreach (Cn115CharacterLifeHandler lifeHandler in handlers.OfType<Cn115CharacterLifeHandler>())
			{
				lifeHandler.DungeonLearning = aiDungeonLearning;
			}
			if (townPresence != null)
			{
				townPresence.AiCompanions = aiCompanions;
				townPresence.Inventory = inventory;
				townPresence.Characters = characters;
				aiCompanions.TownPresence = townPresence;
			}
			if (partyCreate != null)
			{
				aiCompanions.PartyCreate = partyCreate;
				aiCompanions.OrdinaryParties = partyCreate.Directory;
				aiCompanions.IsInOtherGroup = invitations?.IsOtherGroup;
				if (partyCreate.NativeFriends != null)
				{
					partyCreate.NativeFriends.AiCompanions = aiCompanions;
					partyCreate.NativeFriends.Inventory = inventory;
					aiCompanions.NativeFriends = partyCreate.NativeFriends;
				}
			}
			if (invitations != null)
			{
				invitations.AiCompanions = aiCompanions;
			}
			if (raidRecruitment != null)
			{
				raidRecruitment.AiCompanions = aiCompanions;
				raidRecruitment.TownPresence = townPresence;
				raidRecruitment.NativeFriends = partyCreate?.NativeFriends;
			}
			byte[] scriptPlaintext = channelCatalog.ScriptPlaintext;
			if (scriptPlaintext != null)
			{
				int length = scriptPlaintext.Length;
				if (length > 0)
				{
					ChannelScriptCatalog aiRaidChannels = new ChannelScriptCatalog(ChannelScriptText.Decode(scriptPlaintext));
					aiCompanions.IsRaidChannel = (GameConnectionState conn) =>
					{
						ChannelScriptCatalog.Entry entry = aiRaidChannels.Find(conn.Cn115ServerNo, conn.Cn115ChannelNo);
						if (entry == null) return false;
						string d = entry.Dungeon;
						return d.Contains("raid", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("fiendwar", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("michaela", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("nabel", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("siroco", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("ozma", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("legion", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("apocalypse", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("pre_bakal", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("pre_asrahan", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("borderline", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("moonlake", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("azuremain", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("temple_of_death", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("u_nightmare", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("grand_turtle_lib", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("castle_of_apostate", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("the_final_trial", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("defOfAfterGlow", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("world_boss", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("memory_of_feat", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("oculus", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("black_purgatory", StringComparison.OrdinalIgnoreCase)
							|| d.Contains("bleeding_mine", StringComparison.OrdinalIgnoreCase);
					};
				}
			}
			if (cn115QuestAdventure != null)
			{
				cn115QuestAdventure.AiCompanions = aiCompanions;
			}
			foreach (Cn115EliteCompanionHandler item20 in handlers.OfType<Cn115EliteCompanionHandler>())
			{
				item20.AiCompanions = aiCompanions;
			}
			bool flag3 = false;
			foreach (Cn115BoostUpTrainingHandler item21 in handlers.OfType<Cn115BoostUpTrainingHandler>())
			{
				if (item21.OpCode == 1811)
				{
					item21.AiCompanions = aiCompanions;
					flag3 = true;
				}
			}
			if (!flag3)
			{
				handlers.Add(new Cn115AiCompanionTagHandler(aiCompanions));
			}
			if (skills2 != null && Environment.GetEnvironmentVariable("DNF115CN_COMBO_PRESETS") == "1"
				&& IPAddress.IsLoopback(config.ResolveGameBindAddress()) && IPAddress.IsLoopback(config.ResolveAdvertiseAddress()))
			{
				skills2.EnableNativeCombos(log);
				foreach (var chat in handlers.OfType<Cn115ChatHandler>()) chat.NativeCombos = skills2;
			}
			foreach (Cn115ChatHandler item22 in handlers.OfType<Cn115ChatHandler>())
			{
				item22.AiCompanions = aiCompanions;
			}
			foreach (Cn115AcceptQuestHandler item23 in handlers.OfType<Cn115AcceptQuestHandler>())
			{
				item23.AiCompanions = aiCompanions;
			}
			foreach (Cn115QuestProgressHandler item24 in handlers.OfType<Cn115QuestProgressHandler>())
			{
				item24.AiCompanions = aiCompanions;
			}
			foreach (Cn115QuestFinishHandler item25 in handlers.OfType<Cn115QuestFinishHandler>())
			{
				item25.AiCompanions = aiCompanions;
			}
			foreach (Cn115ExitGameHandler item26 in handlers.OfType<Cn115ExitGameHandler>())
			{
				Action<GameConnectionState, byte> prevOnExitDest = item26.OnExitDestination;
				item26.OnExitDestination = (GameConnectionState connection, byte destination) =>
				{
					prevOnExitDest?.Invoke(connection, destination);
					nativeGuild?.ResetConnectionSync(connection);
					if (destination == 1)
					{
						aiCompanions.OnChannelHandoff(connection);
					}
					else
					{
						aiCompanions.OnReturnToCharacterSelect(connection);
					}
				};
			}
			foreach (Cn115ReturnSelectionHandler item27 in handlers.OfType<Cn115ReturnSelectionHandler>())
			{
				Func<GameConnectionState, ushort, CancellationToken, Task> prevBeforeReturnSelection2 = item27.BeforeReturnSelection;
				item27.BeforeReturnSelection = async (GameConnectionState connection, ushort sequence, CancellationToken token) =>
				{
					nativeGuild?.ResetConnectionSync(connection);
					aiCompanions.OnReturnToCharacterSelect(connection);
					if (prevBeforeReturnSelection2 != null)
					{
						await prevBeforeReturnSelection2(connection, sequence, token).ConfigureAwait(continueOnCapturedContext: false);
					}
				};
			}
			ServerComposition serverComposition = new ServerComposition(config, log, text, database, accountService, channelCatalog, sessions, new ChannelDispatcher(services), new GameDispatcher(gameServices, raidModules.WrapHandlers(handlers))
			{
				GmUsage = gmUsage,
				OpenRequestCache = database.Open,
				RequestTiming = RequestLatency.Mark,
				OperationGate = operationGate,
				UnknownReconcileInterval = TimeSpan.FromMilliseconds(100L),
				BeforeDispatch = async (GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct) =>
				{
					activeGameConnections[connection.ConnectionId] = connection;
					if (bufferRental != null)
					{
						long? accountId = connection.Session.AccountId;
						if (accountId.HasValue)
						{
							long valueOrDefault = accountId.GetValueOrDefault();
							if (connection.RelaySessionKey != 0L)
							{
								bufferRental.RegisterSession(valueOrDefault, connection.Cn115ServerNo, connection.Cn115ChannelNo, connection.RelaySessionKey);
							}
						}
					}
					GameConnectionState gameConnectionState = connection;
					if (gameConnectionState.RestoreTownCompanionSelection == null)
					{
						gameConnectionState.RestoreTownCompanionSelection = aiCompanions.RestoreTownSelectionAsync;
					}
					gameConnectionState = connection;
					if (gameConnectionState.BindAiCompanionRun == null)
					{
						gameConnectionState.BindAiCompanionRun = aiCompanions.BindRunRoster;
					}
					if (connection.Session.State == SessionState.CharacterSelected)
					{
						long? accountId = connection.Session.SelectedCharacterId;
						if (accountId.HasValue)
						{
							long valueOrDefault2 = accountId.GetValueOrDefault();
							onlineCharactersByConnection[connection.ConnectionId] = valueOrDefault2;
							goto IL_0173;
						}
					}
					onlineCharactersByConnection.TryRemove(connection.ConnectionId, out var _);
					goto IL_0173;
					IL_0173:
					townPresence?.Attach(connection);
					if (inventory != null)
					{
						Cn115Fatigue cn115Fatigue3 = bootstrap3?.Fatigue;
						if (cn115Fatigue3 != null)
						{
							await blackDiamond.ObserveAsync(connection, characters, inventory, cn115Fatigue3, ct).ConfigureAwait(continueOnCapturedContext: false);
						}
					}
					training?.BeforeDispatch(connection, frame);
					if (inventory?.BuffSwap != null)
					{
						connection.TrackCharacterProjection();
					}
					Cn115Creatures cn115Creatures = inventory?.Creatures;
					if (cn115Creatures != null)
					{
						await cn115Creatures.TickAsync(connection, characters, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					Cn115Disguises cn115Disguises = inventory?.Disguises;
					if (cn115Disguises != null)
					{
						await cn115Disguises.TickAsync(connection, characters, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (activityEvents != null)
					{
						await activityEvents.TickAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					await raidModules.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
				},
				AfterDispatch = async (GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct) =>
				{
					ushort dispatchedOp = (ushort)((frame.Length >= 3) ? BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1)) : 0);
					bool flag12 = connection.QuestAdventure != null;
					bool flag13 = flag12;
					if (flag13)
					{
						bool flag14;
						switch (dispatchedOp)
						{
						case 35:
						case 39:
						case 45:
						case 654:
						case 2305:
							flag14 = true;
							break;
						default:
							flag14 = false;
							break;
						}
						flag13 = flag14;
					}
					if (flag13)
					{
						if (raidPreparation != null && connection.QuestAdventure.Raid != null)
						{
							await raidPreparation.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
						}
						return;
					}
					using ActiveSpecialDungeonLookup activeRuns = new ActiveSpecialDungeonLookup(database);
					if (connection.Session.State == SessionState.CharacterSelected)
					{
						long? selectedCharacterId = connection.Session.SelectedCharacterId;
						if (selectedCharacterId.HasValue)
						{
							long titleSyncChar = selectedCharacterId.GetValueOrDefault();
							await Cn115TitleBookWire.TrySyncLoginAsync(connection, titleBookStore, titleSyncChar, log, ct).ConfigureAwait(continueOnCapturedContext: false);
							await Cn115TitleAchievementWire.TrySyncLoginAsync(connection, titleAchievementStore, titleSyncChar, log, ct).ConfigureAwait(continueOnCapturedContext: false);
							selectedCharacterId = connection.Session.AccountId;
							if (selectedCharacterId.HasValue)
							{
								long parityAccount = selectedCharacterId.GetValueOrDefault();
								aiCompanions.OnCharacterEntered(connection, parityAccount, titleSyncChar);
								await Cn115EliteCompanionWire.TrySyncLoginAsync(connection, eliteCompanionStore, parityAccount, titleSyncChar, log, ct).ConfigureAwait(continueOnCapturedContext: false);
								await Cn115StarShardSyncWire.TrySyncLoginAsync(connection, database, parityAccount, titleSyncChar, log, ct).ConfigureAwait(continueOnCapturedContext: false);
								CharacterRecord fameChar = characters.Find(parityAccount, titleSyncChar);
								if ((object)fameChar != null)
								{
									await Cn115FameMaximumWire.TrySyncLoginAsync(connection, inventory, fameMaximumStore, fameChar, log, ct).ConfigureAwait(continueOnCapturedContext: false);
									if (nativeGuild != null)
									{
										await nativeGuild.TrySyncLoginAsync(connection, fameChar, ct).ConfigureAwait(continueOnCapturedContext: false);
									}
								}
							}
						}
					}
					townPresence?.ObserveMotion(connection, frame.Span);
					if (skills2 != null && frame.Length >= 13 && frame.Span[0] == 1 && BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1)) == 37 && (connection.QuestAdventure?.Loaded ?? false))
					{
						long? selectedCharacterId = connection.Session.AccountId;
						if (selectedCharacterId.HasValue)
						{
							long valueOrDefault = selectedCharacterId.GetValueOrDefault();
							selectedCharacterId = connection.Session.SelectedCharacterId;
							if (selectedCharacterId.HasValue)
							{
								long valueOrDefault2 = selectedCharacterId.GetValueOrDefault();
								CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
								if ((object)characterRecord != null)
								{
									await skills2.RestoreSwitchesAsync(connection, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
								}
							}
						}
					}
					if (devilContracts != null)
					{
						await devilContracts.ObserveAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (training != null)
					{
						await training.AfterDispatchAsync(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (odyssey != null && progression != null)
					{
						long? accountId = connection.Session.AccountId;
						if (accountId.HasValue)
						{
							long valueOrDefault3 = accountId.GetValueOrDefault();
							accountId = connection.Session.SelectedCharacterId;
							if (accountId.HasValue)
							{
								long valueOrDefault4 = accountId.GetValueOrDefault();
								CharacterRecord characterRecord2 = characters.Find(valueOrDefault3, valueOrDefault4);
								if ((object)characterRecord2 != null && (object)training?.State(characterRecord2) != null)
								{
									goto IL_0a12;
								}
							}
						}
						await odyssey.ReconcileTownAsync(connection, frame, progression, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					goto IL_0a12;
					IL_0a12:
					gmQuickRoom?.Observe(connection);
					if (dispatchedOp == 4)
					{
						Cn115NativeFriends cn115NativeFriends2 = partyCreate?.NativeFriends;
						if (cn115NativeFriends2 != null)
						{
							await cn115NativeFriends2.SyncAsync(connection, ct, sendRepresentName: true);
						}
					}
					invitations?.Observe(connection);
					if (invitations != null)
					{
						await invitations.ReconcileOrdinaryLeavesAsync(CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (townPresence != null)
					{
						await townPresence.ReconcileAsync(CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (raidRecruitment != null)
					{
						await raidRecruitment.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (raidPreparation != null)
					{
						await raidPreparation.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					await raidModules.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					if (legions != null)
					{
						await legions.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
						await legions.ObserveEligibilityAsync(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (totalWar != null)
					{
						await totalWar.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (meister != null)
					{
						await meister.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (castle != null)
					{
						await castle.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					foreach (Cn115SeonPreparation item28 in seon)
					{
						await item28.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (oculus != null)
					{
						await oculus.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (blackPurgatory != null)
					{
						await blackPurgatory.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (tayberrs != null)
					{
						await tayberrs.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (rubyCurse != null)
					{
						await rubyCurse.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (assault != null)
					{
						await assault.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (watcher != null)
					{
						await watcher.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (arbitrator != null)
					{
						await arbitrator.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (asrahanLibrary != null)
					{
						await asrahanLibrary.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (asrahanScriptorium != null)
					{
						await asrahanScriptorium.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (spiritHeaven != null)
					{
						await spiritHeaven.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (grief != null)
					{
						await grief.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (grave != null)
					{
						await grave.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (origin != null)
					{
						await origin.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (inflorescence != null)
					{
						await inflorescence.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (dazzlement != null)
					{
						await dazzlement.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (asrahanPre != null)
					{
						await asrahanPre.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (conquest115 != null)
					{
						await conquest115.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (storm != null)
					{
						await storm.ReconcileAsync(connection, ct, activeRuns).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (watcherGauge != null)
					{
						await watcherGauge.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (arbitratorGauge != null)
					{
						await arbitratorGauge.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (asrahanLibraryGauge != null)
					{
						await asrahanLibraryGauge.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (partyCreate != null)
					{
						await partyCreate.ReconcileAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (activities != null)
					{
						await activities.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (mail != null)
					{
						await mail.NotifyAsync(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					Cn115BuffSwap cn115BuffSwap2 = inventory?.BuffSwap;
					if (cn115BuffSwap2 != null && frame.Length >= 13 && handlers.Any((IGameMessageHandler h) => h.Category == frame.Span[0] && h.OpCode == BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1))))
					{
						await cn115BuffSwap2.ReconcileAsync(connection, frame, characters, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (frame.Length >= 13 && frame.Span[0] == 1)
					{
						ushort aiTrackOp = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1));
						if (aiTrackOp is 5 or 6 or 29 or 30 or 483 or 2179 or 2178 or 331 or 332 or 500 or 502 or 778 or 1905 or 2255 or 2257 or 2258 or 2347 or 2348)
						{
							aiCompanions.MarkTacticsDirty();
						}
					}
				},
				AfterDisconnect = async (GameConnectionState connection) =>
				{
					void SafeDisconnectSync(string tag, Action step)
					{
						try
						{
							step();
						}
						catch (Exception exSync)
						{
							log.Write(LogLevel.Warn, tag, "Disconnect cleanup: " + exSync.Message);
						}
					}
					async Task SafeDisconnectAsync(string tag, Func<Task> step)
					{
						try
						{
							await step().ConfigureAwait(continueOnCapturedContext: false);
						}
						catch (Exception exAsync)
						{
							log.Write(LogLevel.Warn, tag, "Disconnect cleanup: " + exAsync.Message);
						}
					}
					activeGameConnections.TryRemove(connection.ConnectionId, out GameConnectionState _);
					onlineCharactersByConnection.TryRemove(connection.ConnectionId, out var _);
					if (nativeGuild != null)
					{
						SafeDisconnectSync("NATIVE_GUILD", () => nativeGuild.ResetConnectionSync(connection));
					}
					SafeDisconnectSync("AI_COMPANIONS", () => aiCompanions.OnConnectionDisconnected(connection));
					try
					{
						await raidModules.DisconnectAsync(connection).ConfigureAwait(continueOnCapturedContext: false);
					}
					catch (Exception value6)
					{
						log.Write(LogLevel.Warn, "RAID_MODULES", $"Disconnect cleanup: {value6}");
					}
					if (training != null)
					{
						SafeDisconnectSync("TRAINING", () => training.Disconnect(connection));
					}
					if (activityEvents != null)
					{
						SafeDisconnectSync("ACTIVITY_EVENTS", () => activityEvents.Disconnect(connection));
					}
					if (gmQuickRoom != null)
					{
						SafeDisconnectSync("GM_QUICK_ROOM", () => gmQuickRoom.Remove(connection));
					}
					if (invitations != null)
					{
						SafeDisconnectSync("INVITATIONS", () => invitations.Observe(connection));
						await SafeDisconnectAsync("INVITATIONS", () => invitations.ReconcileOrdinaryLeavesAsync(CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (townPresence != null)
					{
						await SafeDisconnectAsync("TOWN_PRESENCE", () => townPresence.ReconcileAsync(CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (raidRecruitment != null)
					{
						await SafeDisconnectAsync("RAID_RECRUITMENT", () => raidRecruitment.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (raidPreparation != null)
					{
						await SafeDisconnectAsync("RAID_PREPARATION", () => raidPreparation.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (legions != null)
					{
						await SafeDisconnectAsync("LEGIONS", () => legions.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (totalWar != null)
					{
						await SafeDisconnectAsync("TOTAL_WAR", () => totalWar.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (meister != null)
					{
						await SafeDisconnectAsync("MEISTER", () => meister.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (castle != null)
					{
						await SafeDisconnectAsync("CASTLE", () => castle.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					foreach (Cn115SeonPreparation item29 in seon)
					{
						Cn115SeonPreparation currentSeon = item29;
						await SafeDisconnectAsync("SEON", () => currentSeon.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (oculus != null)
					{
						await SafeDisconnectAsync("OCULUS", () => oculus.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (blackPurgatory != null)
					{
						await SafeDisconnectAsync("BLACK_PURGATORY", () => blackPurgatory.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (tayberrs != null)
					{
						await SafeDisconnectAsync("TAYBERRS", () => tayberrs.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (rubyCurse != null)
					{
						await SafeDisconnectAsync("RUBY_CURSE", () => rubyCurse.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (assault != null)
					{
						await SafeDisconnectAsync("ASSAULT", () => assault.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (watcher != null)
					{
						await SafeDisconnectAsync("WATCHER", () => watcher.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (arbitrator != null)
					{
						await SafeDisconnectAsync("ARBITRATOR", () => arbitrator.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (asrahanLibrary != null)
					{
						await SafeDisconnectAsync("ASRAHAN_LIBRARY", () => asrahanLibrary.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (asrahanScriptorium != null)
					{
						await SafeDisconnectAsync("ASRAHAN_SCRIPTORIUM", () => asrahanScriptorium.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (spiritHeaven != null)
					{
						await SafeDisconnectAsync("SPIRIT_HEAVEN", () => spiritHeaven.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (grief != null)
					{
						await SafeDisconnectAsync("GRIEF", () => grief.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (grave != null)
					{
						await SafeDisconnectAsync("GRAVE", () => grave.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (origin != null)
					{
						await SafeDisconnectAsync("ORIGIN", () => origin.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (inflorescence != null)
					{
						await SafeDisconnectAsync("INFLORESCENCE", () => inflorescence.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (dazzlement != null)
					{
						await SafeDisconnectAsync("DAZZLEMENT", () => dazzlement.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (asrahanPre != null)
					{
						await SafeDisconnectAsync("ASRAHAN_PRE", () => asrahanPre.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (conquest115 != null)
					{
						await SafeDisconnectAsync("CONQUEST115", () => conquest115.DisconnectAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
						await SafeDisconnectAsync("CONQUEST115", () => conquest115.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (storm != null)
					{
						await SafeDisconnectAsync("STORM", () => storm.ReconcileAsync(connection, CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (cn115QuestAdventure != null)
					{
						await SafeDisconnectAsync("PARTY_LOADING", () => cn115QuestAdventure.ReleaseRelayLoadAsync(connection.QuestAdventure, CancellationToken.None)).ConfigureAwait(false);
					}
					if (partyCreate != null)
					{
						await SafeDisconnectAsync("PARTY_CREATE", () => partyCreate.ReconcileAsync(CancellationToken.None)).ConfigureAwait(continueOnCapturedContext: false);
					}
				}
			});
			serverComposition._peerRelay = partyCreate?.PeerRelay;
			serverComposition.Training = training;
			serverComposition.AiCompanions = aiCompanions;
			serverComposition.AiDungeonLearning = aiDungeonLearning;
			serverComposition.Mail = mail;
			serverComposition.GmDrops = cn115GmDropRules;
			serverComposition.Odyssey = odyssey;
			serverComposition.GmDungeonCatalog = gmDungeonCatalog;
			serverComposition.GmDungeonRules = gmDungeonRules;
			serverComposition.GmDropCatalog = gmDropCatalog;
			serverComposition.Activities = activities;
			serverComposition.SpecEvents = cn115SpecEvents2;
			serverComposition.Passes = passes;
			serverComposition.Simulator = simulator;
			serverComposition.GmQuickRoom = gmQuickRoom;
			Cn115ArbitratorQualifications cn115ArbitratorQualifications;
			serverComposition.ArbitratorQualifications = cn115ArbitratorQualifications;
			serverComposition.Legions = legions;
			serverComposition.SeasonLevel = seasonLevel;
			serverComposition.Raids = raidPreparation;
			serverComposition.TotalWar = totalWar;
			serverComposition.Meister = meister;
			serverComposition.Castle = castle;
			serverComposition.Oculus = oculus;
			serverComposition.WatcherGauge = watcherGauge;
			serverComposition.ArbitratorGauge = arbitratorGauge;
			serverComposition.Watcher = watcher;
			serverComposition.AsrahanPre = asrahanPre;
			serverComposition.Conquest115 = conquest115;
			serverComposition.AsrahanLibrary = asrahanLibrary;
			serverComposition.AsrahanScriptorium = asrahanScriptorium;
			serverComposition.AsrahanLibraryGauge = asrahanLibraryGauge;
			serverComposition.Storm = storm;
			serverComposition.Arbitrator = arbitrator;
			serverComposition.SpiritHeaven = spiritHeaven;
			serverComposition.Grief = grief;
			serverComposition.Grave = grave;
			serverComposition.Origin = origin;
			serverComposition.Inflorescence = inflorescence;
			serverComposition.Dazzlement = dazzlement;
			serverComposition.BlackPurgatory = blackPurgatory;
			serverComposition.Tayberrs = tayberrs;
			serverComposition.RubyCurse = rubyCurse;
			serverComposition.Assault = assault;
			serverComposition.Seon = seon.ToArray();
			serverComposition.Console = cn115GmConsole;
			serverComposition.Marriage = handlers.OfType<Cn115ChatHandler>().FirstOrDefault()?.Marriage;
			serverComposition.Administration = administration;
			serverComposition.SchemaVersion = num;
			serverComposition.Content = live;
			ServerComposition serverComposition2 = serverComposition;
			serverComposition2._activeGameConnections = activeGameConnections;
			serverComposition2.ExtraComboSkills = skills2;
			serverComposition2.CashShopCatalog = cn115CashShopCatalog;
			serverComposition2.TitleBookStore = titleBookStore;
			serverComposition2.TitleAchievementStore = titleAchievementStore;
			serverComposition2.TitleAchievementCatalog = titleAchievementCatalog;
			serverComposition2.ExpertJobs = cn110ExpertJobs;
			serverComposition2.Amplification = amplification;
			serverComposition2.RaidModules = raidModules;
			serverComposition2.NativeGuild = nativeGuild;
			serverComposition2.GuildCatalog = guildCatalog2;
			serverComposition2.MercenaryGroup = cn110MercenaryGroupService;
			serverComposition2.BufferRental = bufferRental;
			serverComposition2.RepresentativeCharacter = representativeCharacter;
			PvfGameContent pvfGameContent = live;
			if (pvfGameContent != null && pvfGameContent.Source.ArchiveOpened)
			{
				live.Source.ReleaseArchive();
				GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
				log.Write(LogLevel.Info, "PVF", $"已释放启动期 PVF 内存映像以节省服务器内存 (cache hits={live.Source.CacheHits} misses={live.Source.CacheMisses})");
			}
			if (!auditFixtures && townPresence != null && live != null &&
				IPAddress.IsLoopback(IPAddress.Parse(config.BindAddress)) && IPAddress.IsLoopback(config.ResolveGameBindAddress()) &&
				IPAddress.IsLoopback(config.ResolveAdvertiseAddress()) &&
				(string.IsNullOrWhiteSpace(config.Game.Bootstrap.RelayAddress) ||
				 IPAddress.TryParse(config.Game.Bootstrap.RelayAddress, out var relayIp) && IPAddress.IsLoopback(relayIp)))
			{
				try
				{
					serverComposition2._scriptBridge = ModBridge.TryStart();
					if (serverComposition2._scriptBridge is { } bridge)
					{
						townPresence.ScriptBridge = bridge;
						log.Write(LogLevel.Info, "MOD-TOWN", $"Local bridge online: {bridge.Robots.Count} robots");
					}
				}
				catch (Exception e)
				{
					log.Write(LogLevel.Warn, "MOD-TOWN", $"Local bridge unavailable: {e.GetType().Name}");
				}
			}
			return serverComposition2;
			IL_16ddc:
			QuestAdventureProfile[] array33 = array2;
			QuestAdventureProfile[] array34 = pvfAdventureCatalog?.Ordinary;
			if (array34 == null)
			{
				if (config.Game.Bootstrap.QuestAdventureEnabled)
				{
					string ordinaryAdventurePath2 = config.Game.Bootstrap.OrdinaryAdventurePath;
					if (ordinaryAdventurePath2 != null)
					{
						array34 = LoadAdventureProfiles(config.ResolvePath(ordinaryAdventurePath2));
						goto IL_13bf;
					}
				}
				array34 = Array.Empty<QuestAdventureProfile>();
			}
			goto IL_13bf;
			IL_13bf:
			QuestAdventureProfile[] array35 = array34;
			HashSet<ushort> hashSet = (from quest in Cn115QuestEvidence.Entries.Select((Cn115QuestEvidence.Entry entry) => entry.Id).Concat(array.Select((QuestAdventureProfile profile) => profile.Quest)).Concat(array33.Select((QuestAdventureProfile profile) => profile.Quest))
				where quest != 0
				select quest).ToHashSet();
			HashSet<uint> hashSet2 = (from profile in array.Concat(array33).Concat(array35)
				select profile.Id).ToHashSet();
			cn110ExpertJobs = ((live == null) ? null : new Cn110ExpertJobs(new Cn110ExpertJobCatalog(live.Documents), new Cn110ExpertJobStore(database)));
			if (inventory != null)
			{
				inventory.ExpertJobs = cn110ExpertJobs;
			}
			if (live != null && inventory != null && cn115ShopInventory != null)
			{
				inventory.TutorialRewards = new Cn110TutorialRewards(live, new SqliteInventoryStore(database), inventory, cn115ShopInventory);
			}
			cn115RaidDirectory = null;
			guildCatalog2 = null;
			raidRecruitment = null;
			cn110DungeonCampPresence = null;
			privateTownAreas = live?.GetPrivateTownAreas();
			townPresence = ((config.Game.FirstPacket == FirstPacketMode.Cn115) ? new Cn115TownPresence(Convert.FromHexString(config.Game.Bootstrap.DungeonGateAreaHex), log)
			{
				IsPublicTownArea = (uint town, uint area) => town != 0 && town != 8 && !((privateTownAreas != null) ? privateTownAreas.Contains((town, area)) : (town == 38 && area == 1))
			} : null);
			bulkPayments = ((cn115ShopInventory == null) ? null : new Cn110EquipmentBulkPayments(new SqliteInventoryStore(database), cn115ShopInventory, config.Game.Bootstrap, cn115Storage, (live == null) ? null : new Lazy<Cn110MaterialAlternatives>(() => new Cn110MaterialAlternatives(live.Documents)))
			{
				CharacterVault = inventory?.EquipmentVault
			});
			amplification = null;
			ChannelScriptCatalog odysseyChannels;
			Cn115PartyDirectory parties;
			checked
			{
				if (live != null && inventory != null && config.Game.Bootstrap.Enabled && config.Game.Bootstrap.QuestAdventureEnabled)
				{
					hashSet2.Add((uint)live.GetWhiteCloud().Common.Dungeon);
					hashSet2.Add((uint)live.GetSolidaris().Common.Dungeon);
					hashSet2.Add((uint)live.GetNoblesseDusk().Common.Dungeon);
					if (flag)
					{
						hashSet2.Add((uint)live.GetGrave().Dungeon);
						hashSet2.Add((uint)live.GetOrigin().Dungeon);
						foreach (int key2 in live.GetDazzlement().Variants.Keys)
						{
							hashSet2.Add((uint)key2);
						}
						PvfWatcherCatalog watcher2 = live.GetWatcher();
						foreach (int key3 in watcher2.Variants.Keys)
						{
							hashSet2.Add((uint)key3);
						}
						hashSet.Add((ushort)watcher2.UnlockQuest);
					}
				}
				pvfQuestChain = ((config.Game.Bootstrap.QuestAdventureEnabled && content != null) ? new PvfQuestChain(content, pvfSkillCatalog, hashSet, hashSet2, cn115ShopInventory, new PvfTownQuestContext(live?.TownQuestContext ?? PvfFixture(config.ResolvePath(config.Game.Bootstrap.TownQuestContextPath))), live?.AirshipTravel, cn110ExpertJobs) : null);
				if (pvfQuestChain != null && inventory != null)
				{
					pvfQuestChain.NabelQuestFame = inventory.Fame;
				}
				progression = (config.Game.Bootstrap.ProgressionEnabled ? new Cn115Progression(characters, config.Game.Bootstrap, log, pvfQuestChain) : null);
				if (progression != null)
				{
					progression.Inventory = inventory;
				}
				if (progression != null && content != null)
				{
					progression.StoryRewards = new PvfQuestRewards(content);
				}
				object obj4;
				if (pvfQuestChain == null)
				{
					obj4 = null;
				}
				else
				{
					Cn115QuestRuntime cn115QuestRuntime2 = new Cn115QuestRuntime(characters, pvfQuestChain, inventory);
					cn115QuestRuntime2.DevilContracts = devilContracts;
					obj4 = cn115QuestRuntime2;
				}
				cn115QuestRuntime = (Cn115QuestRuntime)obj4;
				odysseyChannels = ((live != null || config.Game.Bootstrap.Enabled) ? new ChannelScriptCatalog(ChannelScriptText.Decode(channelCatalog.ScriptPlaintext)) : null);
				if (odysseyChannels != null)
				{
					gameServices.SpecialChannelIdentity = new Cn110SpecialChannelIdentity(channelCatalog, odysseyChannels);
				}
				odyssey = ((live != null && inventory != null && cn115ShopInventory != null && pvfQuestChain != null && progression != null) ? new Cn115Odyssey(new PvfOdysseyCatalog(live), new SqliteOdysseyStore(database), new SqliteInventoryStore(database), inventory, cn115ShopInventory, new PvfQuestRewards(content), live.Source.Fingerprint, pvfSkillCatalog, pvfQuestChain)
				{
					ChannelType = (GameConnectionState c) => odysseyChannels.Find(c.Cn115ServerNo, c.Cn115ChannelNo)?.Type,
					AccountEntryOpaquePrefix = config.Game.Bootstrap.OdysseyAccountEntryOpaquePrefix,
					GmDrops = cn115GmDropRules
				} : null);
				if (odyssey != null)
				{
					pvfQuestChain.Odyssey = odyssey.Catalog;
				}
				Cn110CharacterCapacityR1791 cn110CharacterCapacityR = new Cn110CharacterCapacityR1791(database);
				cn110CharacterCapacityR.EnsureSchema();
				int baseline = BinaryPrimitives.ReadUInt16LittleEndian(Convert.FromHexString(config.Game.Bootstrap.RosterHeaderHex).AsSpan(3));
				int num27 = cn110CharacterCapacityR.ReconcileExistingRosters(baseline);
				if (num27 > 0)
				{
					log.Write(LogLevel.Info, "CHARACTER-CAPACITY", $"Reconciled imported roster capacity rows={num27}");
				}
				bootstrap3 = (config.Game.Bootstrap.Enabled ? new Cn115BootstrapFlow(config.Game.Bootstrap, characters, inventory)
				{
					AccountAdditionalCapacityR1791 = cn110CharacterCapacityR.Additional,
					Odyssey = odyssey,
					Channels = odysseyChannels,
					RosterUnlocks = rosterUnlocks,
					Fatigue = new Cn115Fatigue(new SqliteFatigueStore(database), config.Game.Bootstrap.Fatigue)
					{
						PrepareCreatureExperience = (long account, long id, uint amount) =>
						{
							CharacterRecord characterRecord = characters.Find(account, id);
							return ((object)characterRecord == null) ? null : inventory?.Creatures?.PrepareFatigue(characterRecord, amount);
						},
						GmDrops = cn115GmDropRules,
						Premiums = cn115Premiums,
						BlackDiamond = blackDiamond
					}
				} : null);
				handlers = new List<IGameMessageHandler>();
				if (config.Game.FirstPacket == FirstPacketMode.Cn115 && inventory != null && live != null)
				{
					PvfWeiyangCatalog catalog4 = new PvfWeiyangCatalog(live.Weiyang);
					SqliteInventoryStore store3 = new SqliteInventoryStore(database);
					Cn115WeiyangCraftOptions cn115WeiyangCraftOptions = Cn115WeiyangCraftOptions.Load(config.ResolvePath(config.WeiyangCraftPath));
					Cn115WeiyangCraftDecisions decisions = (cn115WeiyangCraftOptions.Enabled ? new Cn115WeiyangApproximateCraft(inventory, catalog4, cn115WeiyangCraftOptions).Create() : null);
					Cn115WeiyangCraftRequests service2 = new Cn115WeiyangCraftRequests(new Cn115WeiyangCraft(live.Items, new PvfWeiyangCompoundCostCatalog(catalog4), inventory, store3)
					{
						Vault = cn115Storage,
						InitialVaultCapacity = config.Game.Bootstrap.SelectionStorageCapacity
					}, store3, inventory, catalog4, new PvfWeiyangCompoundOutcomeCatalog(catalog4), new PvfWeiyangFusionCatalog(catalog4), new PvfWeiyangRewardCatalog(catalog4), new Cn115WeiyangInstances(inventory, inventory.WeiyangOdds), decisions);
					ushort[] array36 = new ushort[4] { 1784, 1785, 1823, 1824 };
					ushort[] array37 = array36;
					foreach (ushort op11 in array37)
					{
						handlers.Add(new Cn115WeiyangCraftHandler(op11, characters, service2, inventory, store3, log, 1)
						{
							Storage = cn115Storage
						});
					}
					handlers.Add(new Cn115WeiyangFundingHandler(characters, store3, log));
				}
				operationGate = new SemaphoreSlim(1, 1);
				if (townPresence != null) townPresence.OperationGate = operationGate;
				mail = null;
				skills2 = null;
				cn115OrdinaryCards = null;
				gmQuickRoom = null;
				cn115ArbitratorQualifications = null;
				parties = new Cn115PartyDirectory();
				cn115RaidDirectory = new Cn115RaidDirectory
				{
					RecruitmentScope = Cn110RaidWave3.RecruitmentScope(channelCatalog),
					ReserveRaidId = new Cn110RaidSequence(database).Reserve
				};
				if (live != null)
				{
					cn110DungeonCampPresence = new Cn110DungeonCampPresence(live, parties, cn115RaidDirectory);
				}
				raidRecruitment = null;
				partyCreate = null;
				invitations = null;
				cn115RandomBoxes2 = null;
				lotteryRewards = null;
				activities = null;
				activityEvents = null;
				cn115SpecEvents2 = null;
				passes = null;
				simulator = null;
				boostUpPass = null;
				training = null;
				if (live != null && inventory != null && cn115ShopInventory != null && pvfQuestChain != null && array35.Any((QuestAdventureProfile p) => p.IsBoostUpTraining))
				{
					PvfBoostUpTrainingModeCatalog pvfBoostUpTrainingModeCatalog = live.BoostUpTrainingMode(array35);
					Cn115ContentRewards cn115ContentRewards = new Cn115ContentRewards(inventory, cn115ShopInventory, live.GetContentRewardRecipe, live.GetPvfRewardOptions(), live.GetPvfEquipmentOptions(), live.GetPvfOptionSystems(), config.Game.Bootstrap.ShopEquipmentQuality);
					cn115ContentRewards.FindRewardCharacter = characters.Find;
					cn115ContentRewards.ExpandCarrier = live.GetContentRewardPools().Expand;
					cn115ContentRewards.CarrierPools = live.GetContentRewardPools();
					Cn115ContentRewards rewards2 = cn115ContentRewards;
					training = new Cn115BoostUpTraining(new SqliteBoostUpTrainingStore(database), new SqliteInventoryStore(database), characters, inventory, cn115ShopInventory, rewards2, pvfBoostUpTrainingModeCatalog)
					{
						Enrollment = live.BoostUpTrainingEnrollment(pvfBoostUpTrainingModeCatalog, pvfQuestChain),
						QuestClear = live.BoostUpTrainingQuestClear(pvfBoostUpTrainingModeCatalog),
						QuestChain = pvfQuestChain,
						Spawn = live.BoostUpTrainingSpawn(pvfBoostUpTrainingModeCatalog),
						CompletedExit = live.BoostUpTrainingExit(),
						EquipmentBoxes = live.BoostUpTrainingEquipmentBoxes(),
						Restrictions = live.BoostUpTrainingItemRestrictions(),
						Groups = live.BoostUpTrainingGroups(),
						SupportApc = live.BoostUpTrainingSupportApc(),
						SkillStore = new SqliteSkillStore(database),
						PremiumStore = new SqlitePremiumStore(database),
						Progression = progression,
						Odyssey = odyssey,
						Options = config.Game.Bootstrap,
						Log = log,
						MinimumExperience = (byte level) => new PvfQuestRewards(content).MinimumExperience(level)
					};
					inventory.TrainingRestrictions = training.Restrictions;
					PvfBoostUpTrainingItemRestrictions restrictions = training.Restrictions;
					if (restrictions != null)
					{
						restrictions.ActiveTraining = (CharacterRecord player) =>
						{
							BoostUpTrainingState boostUpTrainingState = training.State(player);
							return (object)boostUpTrainingState != null && !boostUpTrainingState.Completed;
						};
					}
					if (bootstrap3 != null)
					{
						bootstrap3.Training = training;
					}
					handlers.Add(new Cn115BoostUpTrainingHandler(2334, training, log));
					handlers.Add(new Cn115BoostUpTrainingHandler(1811, training, log));
					handlers.Add(new Cn115BoostUpTrainingHandler(2300, training, log));
				}
			}
			Cn115Fatigue oculusFatigue;
			PvfSpecialChannelCatalog specialChannels;
			PvfTayberrsCatalog tayberrsRules;
			Cn115RosterBackgrounds cn115RosterBackgrounds;
			Cn115AsrahanPreOptions asrahanOptions;
			Cn115StormOptions stormOptions;
			Cn115SkinSlots cn115SkinSlots;
			List<IGameMessageHandler> list4;
			SqliteCharacterStore characters5;
			Cn115AvatarChanges avatars;
			Cn115Inventory inventory4;
			Cn115BootstrapOptions bootstrap6;
			ServerLog log3;
			object obj5;
			if (config.Game.FirstPacket == FirstPacketMode.Cn115)
			{
				handlers.Add(new PlatformHandshakeHandler(config.Game.Cn115PlatformAckValue));
				handlers.Add(new GameHandshakeHandler(config.Game.Cn115PlatformAckValue));
				Cn115ChannelHandoffs handoffs = new Cn115ChannelHandoffs(accountService, odysseyChannels);
				handlers.Add(new Cn115LoginHandler(accountService, log, null, bootstrap3, config.Login.AllowLegacyJwt ? LocalLoginSecret.LoadOrCreate() : null, handoffs));
				Cn115ExitGameHandler cn115ExitGameHandler = new Cn115ExitGameHandler(config.Game.Bootstrap, log, handoffs);
				handlers.Add(cn115ExitGameHandler);
				handlers.Add(new Cn115ExitSummaryHandler(config.Game.Bootstrap, log));
				handlers.Add(new Cn115TutorialFlagHandler(characters, log)
				{
					Inventory = inventory,
					Progression = progression,
					Odyssey = odyssey
				});
				Cn115ChatHandler cn115ChatHandler = new Cn115ChatHandler(characters, log, townPresence, parties, cn115RaidDirectory);
				cn115ChatHandler.SoleEquipment = inventory?.SoleEquipmentService;
				handlers.Add(cn115ChatHandler);
				if (bootstrap3 != null)
				{
					if (inventory != null)
					{
						partyCreate = new Cn115PartyCreateHandler(parties, characters, inventory, config.Game.Bootstrap.PartyWire, log);
						partyCreate.RosterFatigue = bootstrap3.Fatigue;
						partyCreate.TownPresence = townPresence;
						Cn115NativeFriends cn115NativeFriends = new Cn115NativeFriends(partyCreate, characters, database, log);
						partyCreate.NativeFriends = cn115NativeFriends;
						cn115ChatHandler.NativeFriends = cn115NativeFriends;
						ushort[] array38 = new ushort[4] { 1431, 1432, 1434, 1677 };
						foreach (ushort op12 in array38)
						{
							handlers.Add(new Cn115NativeFriends.Request(op12, cn115NativeFriends));
						}
						if (townPresence != null)
						{
							townPresence.Parties = parties;
							townPresence.Raids = cn115RaidDirectory;
						}
						Cn115PartyCreateHandler cn115PartyCreateHandler = partyCreate;
						uint cn115UdpPort = config.Game.Cn115UdpPort1;
						cn115PartyCreateHandler.DefaultUdpPort = (ushort)((cn115UdpPort != 0 && cn115UdpPort <= 65535) ? checked((ushort)config.Game.Cn115UdpPort1) : 0);
						partyCreate.IsOtherGroup = cn115RaidDirectory.Contains;
						handlers.Add(partyCreate);
						handlers.Add(new Cn115SetUdpEndpointHandler(log));
						int partyLinkIndex = handlers.Count;
						handlers.Add(partyCreate.ConfigurePeerRelay(config.ResolveGameBindAddress(), config.ResolveAdvertiseAddress(),
							new Cn115PartyDiagnosticHandler(2116, log, parties, cn115RaidDirectory)));
						handlers.Add(new Cn115PartyDiagnosticHandler(960, log));
						handlers.Add(new Cn115PartyDiagnosticHandler(217, log));
						invitations = new Cn115PartyInvitations(parties, partyCreate, characters, inventory, new SqliteInventoryStore(database), config.Game.Bootstrap.PartyWire, log);
						invitations.IsOtherGroup = cn115RaidDirectory.Contains;
						handlers.Add(new Cn115PartyInvitationHandler(10, invitations));
						handlers.Add(new Cn115PartyInvitationHandler(11, invitations));
						if (live != null)
						{
							Cn115RaidProjection projection = new Cn115RaidProjection(characters, inventory, config.Game.Bootstrap.RaidWire);
							Dictionary<int, PvfRaidCatalog> dictionary = Enum.GetValues<PvfRaidKind>().Select(live.GetPvfRaid).ToDictionary((PvfRaidCatalog r) => r.ClientRaidId);
							Cn115RaidModuleContext moduleContext = new Cn115RaidModuleContext(live, cn115RaidDirectory, parties, characters, database, projection, log);
							raidModules = Cn115RaidModuleRegistry.Create(((IEnumerable<Func<Cn115RaidModuleContext, ICn115RaidModule>>)raidModuleFactories).Select((Func<Func<Cn115RaidModuleContext, ICn115RaidModule>, Func<ICn115RaidModule>>)((Func<Cn115RaidModuleContext, ICn115RaidModule> factory) => () => factory(moduleContext))));
							raidModules.ValidateExistingIds(dictionary.Keys.Concat(live.GetPvfModernRaids().Entries.Keys));
							raidRecruitment = new Cn115RaidRecruitment(cn115RaidDirectory, parties, live.GetPvfModernRaids(), characters, projection, log, new SqliteInventoryStore(database))
							{
								MichaelaRecruitment = (byte[] options) => PvfMichaelaCatalog.Recruitment(live.Source.ReadCompiledTable, options),
								DiregieRecruitment = (byte[] options) =>
								{
									PvfDiregieCatalog.Limits common = live.GetPvfDiregieRaid().Common;
									return new Cn115RaidDirectory.Limits(common.RaidMembers, common.RaidParties);
								},
								EntryItems = pvfContentStore,
								GmDrops = cn115GmDropRules,
								Modules = raidModules,
								LegacyRaids = dictionary
							};
							invitations.OtherMode = raidRecruitment.HandleAsync;
							ushort[] array39 = new ushort[8] { 650, 656, 657, 661, 825, 1353, 814, 883 };
							ushort[] array40 = array39;
							foreach (ushort opcode11 in array40)
							{
								handlers.Add(new Cn115RaidRecruitmentHandler(opcode11, raidRecruitment));
							}
							PvfLegionCatalog legionCatalog = live.GetPvfLegions();
							SqliteSpecialDungeonStore sqliteSpecialDungeonStore = new SqliteSpecialDungeonStore(database);
							SqliteInventoryStore sqliteInventoryStore = new SqliteInventoryStore(database);
							if (live.Source.Contains("contents/2025/azuremain/etc/main.cos"))
							{
								partyCreate.AzureRecruitment = new Cn110AzureRecruitment(() => Cn110AzureRecruitment.Read(live.Source.Read, live.GetSingleDungeons()), sqliteSpecialDungeonStore, new SqliteSpecialDungeonBindings(database), config.Game.Bootstrap.Fatigue, cn115GmDropRules);
							}
							PvfModernRaidCatalog pvfModernRaids = live.GetPvfModernRaids();
							RaidSquadFriendlyOptions raidSquadFriendlyOptions = config.Game.RaidSquadFriendly?.Clone() ?? new RaidSquadFriendlyOptions();
							if (raidSquadFriendlyOptions.Enabled)
							{
								log.Write(ProtocolLogLevel.Info, "RAID", $"RaidSquadFriendly enabled: timeLimit={raidSquadFriendlyOptions.RaidTimeLimitMinutes}m, legacyDungeonLimit={raidSquadFriendlyOptions.LegacyDungeonLimitMinutes}m, failGaugeScale={raidSquadFriendlyOptions.FailGaugeRateScale:0.###}, wipeTimerStretch={raidSquadFriendlyOptions.WipeTimerStretchFactor:0.###}x, preventWipe={raidSquadFriendlyOptions.PreventGaugeWipeFailure}, maxRetreatRetry={raidSquadFriendlyOptions.MaxRetreatRetrySeconds?.ToString() ?? "official"}s");
							}
							ModernRaidRunStore modernRaidRunStore = new ModernRaidRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, pvfModernRaids);
							modernRaidRunStore.GmDrops = cn115GmDropRules;
							modernRaidRunStore.SquadFriendly = raidSquadFriendlyOptions;
							ModernRaidRunStore runs = modernRaidRunStore;
							Cn115RaidAdmission cn115RaidAdmission = new Cn115RaidAdmission(cn115RaidDirectory, pvfModernRaids, live.GetPvfSpecialChannels(), runs, sqliteInventoryStore, characters, inventory, pvfContentStore);
							cn115RaidAdmission.ResetClock = legionCatalog.Definitions["Dimension Cloister"].Rotation.LocalBaseTime.TimeOfDay;
							cn115RaidAdmission.SquadFriendly = raidSquadFriendlyOptions;
							Cn115RaidAdmission cn115RaidAdmission2 = cn115RaidAdmission;
							LegacyRaidRunStore legacyRaidRunStore = new LegacyRaidRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, (int id) => raidRecruitment.LegacyRaids[id]);
							legacyRaidRunStore.GmDrops = cn115GmDropRules;
							legacyRaidRunStore.SquadFriendly = raidSquadFriendlyOptions;
							LegacyRaidRunStore runs2 = legacyRaidRunStore;
							Cn115LegacyRaidAdmission cn115LegacyRaidAdmission = new Cn115LegacyRaidAdmission(cn115RaidDirectory, raidRecruitment.LegacyRaids, live.GetPvfSpecialChannels(), runs2, sqliteInventoryStore, characters, pvfContentStore);
							cn115LegacyRaidAdmission.ResetClock = cn115RaidAdmission2.ResetClock;
							cn115LegacyRaidAdmission.FiendWarSinglePlayerEnabled = config.Game.Bootstrap.FiendWarSinglePlayerEnabled;
							cn115LegacyRaidAdmission.SirocoSinglePlayerEnabled = config.Game.Bootstrap.SirocoSinglePlayerEnabled;
							cn115LegacyRaidAdmission.OzmaSinglePlayerEnabled = config.Game.Bootstrap.OzmaSinglePlayerEnabled;
							cn115LegacyRaidAdmission.SquadFriendly = raidSquadFriendlyOptions;
							Cn115LegacyRaidAdmission admission = cn115LegacyRaidAdmission;
							Cn115LegacyRaidPreparation cn115LegacyRaidPreparation = new Cn115LegacyRaidPreparation(cn115RaidDirectory, raidRecruitment.LegacyRaids, runs2, admission, projection, log)
							{
								OperationGate = operationGate,
								PotionRules = live.GetDungeonPotions()
							};
							Cn115LegacyRaidStartHandler cn115LegacyRaidStartHandler = new Cn115LegacyRaidStartHandler(cn115LegacyRaidPreparation);
							handlers.Add(cn115LegacyRaidStartHandler);
							handlers.Add(new Cn115FiendWarBossHandler(cn115LegacyRaidPreparation, 1546));
							handlers.Add(new Cn115FiendWarBossHandler(cn115LegacyRaidPreparation, 1562));
							handlers.Add(new Cn115OzmaSanityHandler(cn115LegacyRaidPreparation, 1899));
							handlers.Add(new Cn115OzmaSanityHandler(cn115LegacyRaidPreparation, 1901));
							raidPreparation = new Cn115RaidPreparation(cn115RaidDirectory, pvfModernRaids, runs, cn115RaidAdmission2, projection, log)
							{
								Content = live,
								Bootstrap = config.Game.Bootstrap,
								OperationGate = operationGate,
								PotionRules = live.GetDungeonPotions(),
								Legacy = cn115LegacyRaidPreparation,
								NabelPartyWire = config.Game.Bootstrap.PartyWire,
								RosterFatigue = bootstrap3.Fatigue,
								InaePartyWire = config.Game.Bootstrap.PartyWire,
								PublishClearQuests = ((progression == null) ? null : ((Func<GameConnectionState, long, long, CancellationToken, Task>)((GameConnectionState c, long account, long character, CancellationToken token) => progression.SendProgressAsync(c, account, character, token)))),
								MistPartyWire = config.Game.Bootstrap.PartyWire,
								PartyRunStoreR1729 = sqliteSpecialDungeonStore,
								MichaelaHardRules = (config.Game.MichaelaHardRules?.Clone() ?? new MichaelaHardRulesOptions()),
								SquadFriendly = raidSquadFriendlyOptions
							};
							if (devilContracts != null)
							{
								devilContracts.Preparation = raidPreparation;
							}
							cn115LegacyRaidStartHandler.FallbackAsync = async (GameConnectionState connection, ushort num42, ReadOnlyMemory<byte> frame, CancellationToken ct) =>
							{
								byte? b = cn115RaidDirectory.Find(connection)?.Options.Raid;
								bool flag12;
								if (b.HasValue)
								{
									byte valueOrDefault = b.GetValueOrDefault();
									if ((uint)(valueOrDefault - 14) <= 1u)
									{
										flag12 = true;
										goto IL_0069;
									}
								}
								flag12 = false;
								goto IL_0069;
								IL_0069:
								if (flag12)
								{
									await raidPreparation.HandleAsync(connection, frame, ct);
									return true;
								}
								return false;
							};
							partyCreate.RaidPartyCreate = async (GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct) =>
							{
								if (await raidPreparation.HandleRaidResumeCommandAsync(connection, frame, ct))
								{
									return true;
								}
								if (await raidPreparation.HandleMichaelaTitle(connection, frame, ct))
								{
									return true;
								}
								if (await raidPreparation.HandleMichaelaPartyR1784(connection, frame, ct))
								{
									return true;
								}
								if (await raidPreparation.HandleDiregiePartyAsync(connection, frame, ct))
								{
									return true;
								}
								if (await raidPreparation.HandleDiregiePartyR1780(connection, frame, ct))
								{
									return true;
								}
								bool flag12 = await raidPreparation.HandleMistPartyAsync(connection, frame, ct);
								if (!flag12)
								{
									flag12 = await raidPreparation.HandleInaePartyAsync(connection, frame, ct);
								}
								bool flag13 = flag12;
								if (!flag13)
								{
									flag13 = await raidPreparation.HandleNabelPartyAsync(connection, frame, ct);
								}
								if (!flag13)
								{
									flag13 = await raidPreparation.HandleBakalPartyAsync(connection, frame, ct);
								}
								return flag13;
							};
							raidRecruitment.Modern = raidPreparation;
							cn115ChatHandler.LocalCommand = (GameConnectionState connection, long acc, long ch, string cmd, CancellationToken ct) => Task.FromResult(raidPreparation.ExecuteRaidResumeCommandR1796(new SpecialDungeonOwner(acc, ch), cmd, connection));
							partyCreate.ReleasePreviousOtherGroup = async (GameConnectionState connection, ushort seq, byte[] idBody, CancellationToken ct) =>
							{
								await cn115LegacyRaidPreparation.ReleasePreviousChannelAsync(connection, seq, idBody, ct).ConfigureAwait(continueOnCapturedContext: false);
								await raidPreparation.ReleasePreviousChannelAsync(connection, seq, idBody, ct).ConfigureAwait(continueOnCapturedContext: false);
								await raidModules.ReleasePreviousChannelAsync(connection, seq, idBody, ct).ConfigureAwait(continueOnCapturedContext: false);
							};
							invitations.ReleasePreviousOtherGroup = partyCreate.ReleasePreviousOtherGroup;
							invitations.HasReleasablePreviousOtherGroup = (GameConnectionState connection) =>
								cn115RaidDirectory.FindPreviousChannelMembership(connection) != null;
							handlers.Add(new Cn115RaidMapOrderHandler(cn115LegacyRaidPreparation, raidPreparation));
							handlers.Add(new Cn115RaidPreparationHandler(raidPreparation));
							handlers.Add(new Cn110DiregieCountdownHandlerR1786(raidPreparation));
							handlers.Add(new Cn115RaidDiregieWithdrawHandler(raidPreparation));
							handlers.Add(new Cn115RaidDiregieLoadHandler(raidPreparation, 585));
							handlers.Add(new Cn115RaidDiregieLoadHandler(raidPreparation, 38));
							handlers.Add(new Cn115RaidDiregieLoadHandler(raidPreparation, 283));
							handlers.Add(new Cn115RaidDiregieLoadHandler(raidPreparation, 117));
							raidPreparation.DiregieClearFieldDelay = TimeSpan.FromMilliseconds(1500L);
							raidRecruitment.Legacy = cn115LegacyRaidPreparation;
							handlers.Add(new Cn115RaidMovieHandler(raidPreparation));
							handlers.Add(new Cn115RaidBidHandler(raidPreparation));
							var wire = config.Game.Bootstrap.PartyWire;
							if (wire.PeerRelayEnabled)
							{
								var relay = new Cn115PeerRelay(config.ResolveGameBindAddress(), wire.PeerRelayFirstPort, wire.PeerRelayPortCount);
								var raidLinks = new Cn115RaidLinks(relay, config.ResolveAdvertiseAddress());
								handlers[partyLinkIndex] = raidPreparation.AttachCombatLinks(raidLinks, handlers[partyLinkIndex]);
							}
							raidPreparation.Recover();
							legions = new Cn115LegionPreparation(parties, legionCatalog, live.GetPvfSpecialChannels(), new LegionRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, legionCatalog)
							{
								GmDrops = cn115GmDropRules
							}, sqliteSpecialDungeonStore, sqliteInventoryStore, characters, inventory, (string name) => legionCatalog.CountdownMilliseconds(name, (string p) => live.Source.Read(p).ToArray()), log)
							{
								EnableCloisterMorosAcceptanceRotation = config.Game.Bootstrap.EnableCloisterMorosAcceptanceRotation,
								OperationGate = operationGate,
								PublishParty = partyCreate.PublishAsync,
								PotionRules = live.GetDungeonPotions(),
								ResetClock = legionCatalog.Definitions["Dimension Cloister"].Rotation.LocalBaseTime.TimeOfDay,
								Raids = raidPreparation
							};
							partyCreate.LegionCounters = legions.PartyCounters;
							PvfTotalWarCatalog totalWar2 = live.GetTotalWar();
							totalWar = new Cn115TotalWarPreparation(parties, new TotalWarRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, totalWar2)
							{
								GmDrops = cn115GmDropRules,
								SquadFriendly = raidSquadFriendlyOptions
							}, sqliteSpecialDungeonStore, totalWar2, log)
							{
								OperationGate = operationGate,
								PublishParty = partyCreate.PublishAsync,
								Channels = live.GetPvfSpecialChannels(),
								Characters = characters,
								Inventory = inventory,
								PotionRules = live.GetDungeonPotions(),
								Wire = config.Game.Bootstrap.TotalWarWire,
								ResetClock = legionCatalog.Definitions["Dimension Cloister"].Rotation.LocalBaseTime.TimeOfDay
							};
							handlers.Add(new Cn115TotalWarStartHandler(totalWar));
							handlers.Add(new Cn115TotalWarAbandonHandler(totalWar));
							handlers.Add(new Cn115LegionLeaveHandler(legions, new Cn115TotalWarLeaveHandler(totalWar)));
							handlers.Add(new Cn115LegionPreparationHandler(1646, legions, totalWar));
							PvfMeisterCatalog meister2 = live.GetMeister();
							meister = new Cn115MeisterPreparation(parties, new MeisterRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, meister2, MeisterPhases)
							{
								GmDrops = cn115GmDropRules
							}, sqliteSpecialDungeonStore, meister2, MeisterPhases, characters, sqliteInventoryStore, inventory, pvfContentStore, new Cn115Fatigue(new SqliteFatigueStore(database), config.Game.Bootstrap.Fatigue)
							{
								PrepareCreatureExperience = (long account, long id, uint amount) =>
								{
									CharacterRecord characterRecord = characters.Find(account, id);
									return ((object)characterRecord == null) ? null : inventory?.Creatures?.PrepareFatigue(characterRecord, amount);
								},
								GmDrops = cn115GmDropRules,
								Premiums = cn115Premiums,
								BlackDiamond = blackDiamond
							}, log)
							{
								OperationGate = operationGate,
								PublishParty = partyCreate.PublishAsync,
								NeverExpire = config.Game.Bootstrap.LocalPermanentItems,
								StartFailureCode = config.Game.Bootstrap.MeisterStartFailureCode
							};
							ushort[] array41 = new ushort[4] { 13, 1736, 1987, 1991 };
							ushort[] array42 = array41;
							foreach (ushort op13 in array42)
							{
								IGameMessageHandler gameMessageHandler6 = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == op13);
								if (gameMessageHandler6 != null)
								{
									handlers.Remove(gameMessageHandler6);
								}
								handlers.Add(new Cn115MeisterHandler(op13, meister, gameMessageHandler6));
							}
							PvfCastleCatalog destroyedCastle = live.GetDestroyedCastle();
							castle = new Cn115CastlePreparation(parties, new CastleRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, destroyedCastle)
							{
								GmDrops = cn115GmDropRules
							}, sqliteSpecialDungeonStore, destroyedCastle, CastleScene, characters, sqliteInventoryStore, inventory, pvfContentStore, new Cn115Fatigue(new SqliteFatigueStore(database), config.Game.Bootstrap.Fatigue)
							{
								PrepareCreatureExperience = (long account, long id, uint amount) =>
								{
									CharacterRecord characterRecord = characters.Find(account, id);
									return ((object)characterRecord == null) ? null : inventory?.Creatures?.PrepareFatigue(characterRecord, amount);
								},
								GmDrops = cn115GmDropRules,
								Premiums = cn115Premiums,
								BlackDiamond = blackDiamond
							}, log)
							{
								OperationGate = operationGate,
								PublishParty = partyCreate.PublishAsync,
								NeverExpire = config.Game.Bootstrap.LocalPermanentItems,
								StartFailureCode = config.Game.Bootstrap.CastleStartFailureCode,
								RewardOptions = config.Game.Bootstrap.CastleRewards
							};
							ushort[] array43 = new ushort[6] { 13, 1736, 1646, 2008, 2009, 2010 };
							ushort[] array44 = array43;
							foreach (ushort op14 in array44)
							{
								IGameMessageHandler gameMessageHandler7 = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == op14);
								if (gameMessageHandler7 != null)
								{
									handlers.Remove(gameMessageHandler7);
								}
								handlers.Add(new Cn115CastleHandler(op14, castle, gameMessageHandler7));
							}
							PvfSeonCatalog[] array45 = new PvfSeonCatalog[3]
							{
								new PvfSeonCatalog(live.GetWhiteCloud()),
								new PvfSeonCatalog(live.GetSolidaris()),
								new PvfSeonCatalog(live.GetNoblesseDusk())
							};
							PvfSeonCatalog[] array46 = array45;
							foreach (PvfSeonCatalog seonRules in array46)
							{
								Cn115SeonPreparation cn115SeonPreparation = new Cn115SeonPreparation(parties, new SeonRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, seonRules)
								{
									GmDrops = cn115GmDropRules
								}, sqliteSpecialDungeonStore, seonRules, (byte difficulty, Random random) =>
								{
									if (seonScenes == null)
									{
										throw new InvalidOperationException("Seon scenes are not attached");
									}
									PvfSeonAdventure pvfSeonAdventure = seonScenes;
									PvfSeonProfile result2 = ((seonRules.Dusk != null) ? pvfSeonAdventure.Dusk(difficulty, random) : ((seonRules.WhiteCloud == null) ? pvfSeonAdventure.Solidaris(difficulty, random) : pvfSeonAdventure.WhiteCloud(difficulty, random)));
									return result2;
								}, characters, sqliteInventoryStore, inventory, pvfContentStore, new Cn115Fatigue(new SqliteFatigueStore(database), config.Game.Bootstrap.Fatigue)
								{
									PrepareCreatureExperience = (long account, long id, uint amount) =>
									{
										CharacterRecord characterRecord = characters.Find(account, id);
										return ((object)characterRecord == null) ? null : inventory?.Creatures?.PrepareFatigue(characterRecord, amount);
									},
									GmDrops = cn115GmDropRules,
									Premiums = cn115Premiums,
									BlackDiamond = blackDiamond
								}, log);
								cn115SeonPreparation.OperationGate = operationGate;
								cn115SeonPreparation.PublishParty = partyCreate.PublishAsync;
								cn115SeonPreparation.NeverExpire = config.Game.Bootstrap.LocalPermanentItems;
								cn115SeonPreparation.StartFailureCode = config.Game.Bootstrap.SeonStartFailureCode;
								Cn115SeonPreparation item2 = cn115SeonPreparation;
								seon.Add(item2);
							}
							ushort[] array47 = new ushort[8] { 13, 1736, 1646, 2130, 2131, 2132, 2133, 2084 };
							ushort[] array48 = array47;
							foreach (ushort op15 in array48)
							{
								IGameMessageHandler gameMessageHandler8 = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == op15);
								if (gameMessageHandler8 != null)
								{
									handlers.Remove(gameMessageHandler8);
								}
								handlers.Add(new Cn115SeonHandler(op15, seon, gameMessageHandler8));
							}
							handlers.Add(new Cn115LegionPreparationHandler(2043, legions));
							handlers.Add(new Cn115LegionPreparationHandler(2044, legions));
							handlers.Add(new Cn115LegionPreparationHandler(2047, legions));
							handlers.Add(new Cn115LegionPreparationHandler(2080, legions));
							handlers.Add(new Cn115LegionPreparationHandler(2143, legions));
							handlers.Add(new Cn115LegionPreparationHandler(2045, legions));
							handlers.Add(new Cn115LegionPreparationHandler(2046, legions));
							handlers.Add(new Cn115LegionPreparationHandler(2227, legions));
							handlers.Add(new Cn115LegionPreparationHandler(2291, legions));
							handlers.Add(new Cn115LegionPreparationHandler(2292, legions));
							handlers.Add(new Cn115LegionPreparationHandler(2294, legions));
							handlers.Add(new Cn115LegionPreparationHandler(2355, legions));
							handlers.Add(new Cn115LegionPreparationHandler(2356, legions));
							PvfOculusCatalog oculus2 = live.GetOculus();
							oculusFatigue = new Cn115Fatigue(new SqliteFatigueStore(database), config.Game.Bootstrap.Fatigue)
							{
								PrepareCreatureExperience = (long account, long id, uint amount) =>
								{
									CharacterRecord characterRecord = characters.Find(account, id);
									return ((object)characterRecord == null) ? null : inventory?.Creatures?.PrepareFatigue(characterRecord, amount);
								},
								GmDrops = cn115GmDropRules,
								Premiums = cn115Premiums,
								BlackDiamond = blackDiamond
							};
							specialChannels = live.GetPvfSpecialChannels();
							Cn115SingleDungeonBindings cn115SingleDungeonBindings = new Cn115SingleDungeonBindings(live.GetSingleDungeons(), new SqliteSpecialDungeonBindings(database), TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes), TimeSpan.FromHours(config.Game.Bootstrap.Fatigue.ResetHour));
							cn115SingleDungeonBindings.GmDrops = cn115GmDropRules;
							cn115SingleDungeonBindings.ActiveBindings = (long account, DateTimeOffset now) => raidPreparation?.ActiveInaeBindings(account, now) ?? Array.Empty<(int, long)>();
							Cn115SingleDungeonBindings bindings = cn115SingleDungeonBindings;
							tayberrsRules = live.GetTayberrs();
							TayberrsRunStore tayberrsRunStore = new TayberrsRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, tayberrsRules, TayberrsTemplate, config.Game.Bootstrap.TayberrsDisconnectSeconds);
							tayberrsRunStore.Bindings = bindings;
							tayberrsRunStore.GmDrops = cn115GmDropRules;
							TayberrsRunStore runs3 = tayberrsRunStore;
							tayberrs = new Cn115TayberrsPreparation(parties, runs3, sqliteSpecialDungeonStore, tayberrsRules, TayberrsTemplate, characters, sqliteInventoryStore, inventory, new Cn115TayberrsAdmission(tayberrsRules, live.GetTayberrsGates(), characters, sqliteInventoryStore, content, inventory.Fame, oculusFatigue, runs3, TayberrsPeriod, config.Game.Bootstrap.LocalPermanentItems), oculusFatigue, config.Game.Bootstrap.TayberrsDisconnectSeconds, log)
							{
								OperationGate = operationGate,
								PublishParty = partyCreate.PublishAsync
							};
							PvfAssaultCatalog assault2 = live.GetAssault();
							AssaultRunStore assaultRunStore = new AssaultRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, assault2, AssaultTemplate, config.Game.Bootstrap.AssaultDisconnectSeconds, AssaultPeriod);
							assaultRunStore.GmDrops = cn115GmDropRules;
							AssaultRunStore runs4 = assaultRunStore;
							assault = new Cn115AssaultPreparation(parties, runs4, sqliteSpecialDungeonStore, assault2, AssaultTemplate, characters, sqliteInventoryStore, inventory, new Cn115AssaultAdmission(assault2, live.GetAssaultGates(), characters, sqliteInventoryStore, content, oculusFatigue, runs4, AssaultPeriod, config.Game.Bootstrap.LocalPermanentItems)
							{
								Reserved0 = config.Game.Bootstrap.AssaultReserved0,
								Reserved1 = config.Game.Bootstrap.AssaultReserved1
							}, oculusFatigue, AssaultPeriod, config.Game.Bootstrap.AssaultDisconnectSeconds, log)
							{
								OperationGate = operationGate,
								PublishParty = partyCreate.PublishAsync
							};
							handlers.Add(new Cn115AssaultHandler(assault));
							oculus = new Cn115OculusPreparation(parties, new OculusRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, oculus2, OculusTemplate)
							{
								Bindings = bindings,
								GmDrops = cn115GmDropRules
							}, sqliteSpecialDungeonStore, oculus2, OculusTemplate, characters, sqliteInventoryStore, inventory, oculusFatigue, (DateTimeOffset now) => new OculusRunStore.Period(oculusFatigue.Day(now), specialChannels.Week(now, TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes), TimeSpan.FromHours(config.Game.Bootstrap.Fatigue.ResetHour))), log)
							{
								OperationGate = operationGate,
								PublishParty = partyCreate.PublishAsync,
								TimeItemSource = (uint num42) => live.Items.FindStackable(num42),
								GuideImage = (SpecialDungeonOwner owner) => dungeonGuides.OculusImage(owner.Account, owner.Character),
								NativeAdditionalCounters = Convert.FromHexString(config.Game.Bootstrap.OculusAdditionalCountersHex),
								Channel = new Cn115OculusChannel(new ChannelScriptCatalog(ChannelScriptText.Decode(channelCatalog.ScriptPlaintext)), specialChannels, oculus2, characters),
								StartFailureCode = config.Game.Bootstrap.OculusStartFailureCode,
								RewardCondition = (SpecialDungeonOwner _, int _) => false
							};
							PvfBlackPurgatoryCatalog blackRules = live.GetBlackPurgatory();
							blackPurgatory = new Cn115BlackPurgatoryPreparation(parties, new BlackPurgatoryRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, blackRules, BlackPurgatoryTemplate)
							{
								Bindings = bindings,
								GmDrops = cn115GmDropRules
							}, sqliteSpecialDungeonStore, blackRules, BlackPurgatoryTemplate, characters, sqliteInventoryStore, inventory, oculusFatigue, (DateTimeOffset now) => new BlackPurgatoryRunStore.Period(oculusFatigue.Day(now), specialChannels.Week(now, TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes), TimeSpan.FromHours(config.Game.Bootstrap.Fatigue.ResetHour), blackRules.Entry.ResetDay)), log)
							{
								OperationGate = operationGate,
								PublishParty = partyCreate.PublishAsync,
								Channel = new Cn115BlackPurgatoryChannel(new ChannelScriptCatalog(ChannelScriptText.Decode(channelCatalog.ScriptPlaintext)), specialChannels, blackRules, characters),
								NativeStateValue = config.Game.Bootstrap.BlackPurgatoryNativeStateValue,
								StartFailureCode = config.Game.Bootstrap.BlackPurgatoryStartFailureCode,
								RewardCondition = (SpecialDungeonOwner _, int _) => false
							};
							partyCreate.ValidateCreate = (GameConnectionState c, PartyCn115.CreateRequest request) =>
							{
								legions?.ValidateRecruitment(c, request);
								oculus.ValidateRecruitment(c, request);
								blackPurgatory.ValidateRecruitment(c, request);
							};
							ushort[] array49 = new ushort[4] { 13, 1736, 1646, 1737 };
							ushort[] array50 = array49;
							foreach (ushort op16 in array50)
							{
								IGameMessageHandler gameMessageHandler9 = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == op16);
								if (gameMessageHandler9 != null)
								{
									handlers.Remove(gameMessageHandler9);
								}
								handlers.Add(new Cn115OculusHandler(op16, oculus, gameMessageHandler9));
							}
							ushort[] array51 = new ushort[6] { 13, 1736, 1646, 1852, 1853, 1854 };
							ushort[] array52 = array51;
							foreach (ushort op17 in array52)
							{
								IGameMessageHandler gameMessageHandler10 = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == op17);
								if (gameMessageHandler10 != null)
								{
									handlers.Remove(gameMessageHandler10);
								}
								handlers.Add(new Cn115BlackPurgatoryHandler(op17, blackPurgatory, gameMessageHandler10));
							}
						}
					}
					cn115ExitGameHandler.BeforeExit = ((raidRecruitment == null && legions == null) ? null : ((Func<GameConnectionState, ushort, CancellationToken, Task>)(async (GameConnectionState connection, ushort sequence, CancellationToken token) =>
					{
						if (raidRecruitment != null)
						{
							await raidRecruitment.ExitGameAsyncR1755(connection, sequence, token).ConfigureAwait(continueOnCapturedContext: false);
						}
						if (legions != null)
						{
							await legions.ExitGameAsync(connection, sequence, token).ConfigureAwait(continueOnCapturedContext: false);
						}
					})));
					handlers.Add(new Cn115ReturnSelectionHandler(config.Game.Bootstrap, log)
					{
						BeforeReturnSelection = ((legions == null) ? null : new Func<GameConnectionState, ushort, CancellationToken, Task>(legions.ReturnToSelectionAsync))
					});
					handlers.Add(new Cn115RosterRequestHandler(bootstrap3)
					{
						Social = partyCreate
					});
					handlers.Add(new Cn115CharacterOrderHandler(characters, bootstrap3, log));
					stacks = null;
					pvfSkinCatalog = ((live != null) ? new PvfSkinCatalog(live.SkinStorage) : null);
					cn115Skins = ((pvfSkinCatalog != null && inventory != null && pvfContentStore != null) ? new Cn115Skins(pvfSkinCatalog, new SqliteSkinStore(database), new SqliteInventoryStore(database), pvfContentStore, inventory, config.Game.Bootstrap) { WeaponRegistration = true } : null);
					if (cn115Skins != null)
					{
						inventory.SelectedWeaponLook = cn115Skins.ActiveWeapon;
						inventory.WeaponSkins = cn115Skins;
						handlers.Add(new Cn115SkinSelectionHandler(characters, cn115Skins, log));
					}
					cn115RosterBackgrounds = ((live != null && inventory != null && pvfContentStore != null) ? new Cn115RosterBackgrounds(new PvfRosterBackgroundCatalog(live.Documents.Tokens("etc/selectcharacterver2/selectcharacterver2.etc")), new SqliteRosterBackgroundStore(database), new SqliteInventoryStore(database), pvfContentStore, inventory, config.Game.Bootstrap, log) : null);
					if (cn115RosterBackgrounds != null)
					{
						bootstrap3.RosterBackgrounds = cn115RosterBackgrounds;
						handlers.Add(new Cn115RosterBackgroundHandler(cn115RosterBackgrounds, log));
					}
					if (flag)
					{
						if (inventory == null)
						{
							throw new InvalidDataException("Item runtime requires the owned inventory service");
						}
						handlers.Add(new Cn115SkillMaterialHandler(characters, new SqliteInventoryStore(database), log, new Cn115ItemDiscard(new SqliteInventoryStore(database), inventory, new Cn115ShopInventory(pvfContentStore, inventory, config.Game.Bootstrap)), inventory));
						handlers.Add(new Cn115EquipmentAwakeningHandler(characters, new Cn115EquipmentAwakening(new SqliteInventoryStore(database), new SqliteAccountMaterialStore(database), content, pvfContentStore, config.Game.Bootstrap)
						{
							BulkPayments = bulkPayments,
							Inventory = inventory
						}, inventory, log));
						inventory.MagicSeals = ((live != null) ? new PvfMagicSealCatalog(live) : new PvfMagicSealCatalog(config.ResolvePath(config.Game.Bootstrap.MagicSealCatalogPath)));
						handlers.Add(new Cn115MagicSealHandler(characters, new Cn115MagicSeal(new SqliteInventoryStore(database), inventory.MagicSeals), inventory, log));
						cn115ShopInventory2 = cn115ShopInventory ?? throw new InvalidDataException("Item runtime requires the delivery planner");
						rubyPackages = null;
						if (live != null)
						{
							PvfOptionSystemsCatalog pvfOptionSystems = live.GetPvfOptionSystems();
							watcherGauge = new Cn115WatcherGauge(live.GetWatcher(), new SqliteWatcherGaugeStore(database), new SqliteInventoryStore(database), characters, (uint id) => live.Items.FindStackable(id), inventory, config.Game.Bootstrap, log);
							arbitratorGauge = new Cn115ArbitratorGauge(live.GetArbitrator(), new SqliteArbitratorProgressStore(database), new SqliteInventoryStore(database), characters, (uint id) => live.Items.FindStackable(id), inventory, config.Game.Bootstrap, log);
							asrahanLibraryGauge = new Cn115AsrahanLibraryGauge(live.GetAsrahanLibrary(), new SqliteAsrahanLibraryProgressStore(database), new SqliteInventoryStore(database), characters, new SqliteSpecialDungeonStore(database), (uint id) => live.Items.FindStackable(id), inventory, config.Game.Bootstrap, log);
							Cn115ContentRewards contentRewards = new Cn115ContentRewards(inventory, cn115ShopInventory2, live.GetContentRewardRecipe, live.GetPvfRewardOptions(), live.GetPvfEquipmentOptions(), pvfOptionSystems, config.Game.Bootstrap.ShopEquipmentQuality)
							{
								FindRewardCharacter = characters.Find,
								ExpandCarrier = live.GetContentRewardPools().Expand,
								CarrierPools = live.GetContentRewardPools(),
								GmDrops = cn115GmDropRules,
								DungeonDifficulty = (uint dungeon) => PvfGmDropCatalog.ConfigurationDifficulty(live, dungeon)
							};
							Cn115OrdinaryCards cn115OrdinaryCards2 = new Cn115OrdinaryCards(new PvfOrdinaryCardCatalog(live, cn115GmDropRules), contentRewards, inventory);
							cn115OrdinaryCards2.DevilContracts = devilContracts;
							cn115OrdinaryCards = cn115OrdinaryCards2;
							lotteryRewards = contentRewards;
							legions?.AttachRewards(contentRewards);
							if (legions?.Awards != null)
							{
								legions.Awards.Quests = pvfQuestChain;
							}
							totalWar?.AttachRewards(new SqliteInventoryStore(database), contentRewards);
							meister?.AttachRewards(contentRewards);
							castle?.AttachRewards(contentRewards);
							oculus?.AttachRewards(contentRewards);
							blackPurgatory?.AttachRewards(contentRewards);
							tayberrs?.AttachRewards(contentRewards);
							Cn115RubyCurseOptions rubyOptions = config.Game.Bootstrap.RubyCurse;
							rubyOptions.Validate();
							PvfRubyCurseCatalog rubyCurse2 = live.GetRubyCurse();
							rubyPackages = new Cn115RubyCursePackages(new PvfRubyCursePackages(rubyCurse2, (uint id) => live.Items.FindStackable(id), (uint id) => live.Items.FindEquipment(id)), contentRewards);
							SqliteInventoryStore sqliteInventoryStore2 = new SqliteInventoryStore(database);
							SqliteSpecialDungeonStore sqliteSpecialDungeonStore2 = new SqliteSpecialDungeonStore(database);
							RubyCurseRunStore rubyCurseRunStore = new RubyCurseRunStore(sqliteSpecialDungeonStore2, new SqliteRubyCurseStore(database), sqliteInventoryStore2, rubyCurse2, rubyOptions.ReservedAccountValue);
							rubyCurseRunStore.GmDrops = cn115GmDropRules;
							RubyCurseRunStore runs5 = rubyCurseRunStore;
							Cn115Fatigue cn115Fatigue = new Cn115Fatigue(new SqliteFatigueStore(database), config.Game.Bootstrap.Fatigue);
							cn115Fatigue.PrepareCreatureExperience = (long account, long id, uint amount) =>
							{
								CharacterRecord characterRecord = characters.Find(account, id);
								return ((object)characterRecord == null) ? null : inventory?.Creatures?.PrepareFatigue(characterRecord, amount);
							};
							cn115Fatigue.GmDrops = cn115GmDropRules;
							cn115Fatigue.Premiums = cn115Premiums;
							cn115Fatigue.BlackDiamond = blackDiamond;
							Cn115Fatigue cn115Fatigue2 = cn115Fatigue;
							PvfDazzlementCatalog dazzlement2 = live.GetDazzlement();
							DazzlementRunStore dazzlementRunStore = new DazzlementRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, new SqliteDazzlementStore(database), dazzlement2, DazzlementTemplate, config.Game.Bootstrap.Dazzlement.DisconnectSeconds, new SqliteSpecialDungeonBindings(database));
							dazzlementRunStore.GmDrops = cn115GmDropRules;
							DazzlementRunStore runs6 = dazzlementRunStore;
							dazzlement = new Cn115DazzlementPreparation(runs6, sqliteSpecialDungeonStore2, dazzlement2, DazzlementTemplate, new Cn115DazzlementAdmission(dazzlement2, live.GetStormGates(), parties, characters), characters, inventory, contentRewards, config.Game.Bootstrap.Dazzlement, log)
							{
								OperationGate = operationGate
							};
							PvfGraveCatalog grave2 = live.GetGrave();
							Cn115GraveOptions grave3 = config.Game.Bootstrap.Grave;
							grave3.Validate();
							GraveRunStore graveRunStore = new GraveRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, new SqliteSpecialDungeonBindings(database), grave2, grave3, GraveTemplate);
							graveRunStore.GmDrops = cn115GmDropRules;
							GraveRunStore runs7 = graveRunStore;
							grave = new Cn115GravePreparation(runs7, sqliteSpecialDungeonStore2, grave2, GraveTemplate, new Cn115GraveAdmission(grave2, live.GetStormGates(), parties, characters, runs7), characters, inventory, contentRewards, grave3, log)
							{
								OperationGate = operationGate,
								AccountBindings = new Cn115SingleDungeonBindings(live.GetSingleDungeons(), new SqliteSpecialDungeonBindings(database), TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes), TimeSpan.FromHours(config.Game.Bootstrap.Fatigue.ResetHour))
							};
							PvfOriginCatalog origin2 = live.GetOrigin();
							OriginRunStore runs8 = new OriginRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, origin2, OriginTemplate, config.Game.Bootstrap.OriginDisconnectSeconds)
							{
								GmDrops = cn115GmDropRules
							};
							origin = new Cn115OriginPreparation(runs8, sqliteSpecialDungeonStore2, origin2, OriginTemplate, new Cn115OriginAdmission(origin2, live.GetStormGates(), parties, characters, inventory, runs8), characters, inventory, contentRewards, config.Game.Bootstrap.OriginDisconnectSeconds, log)
							{
								OperationGate = operationGate
							};
							PvfInflorescenceCatalog inflorescence2 = live.GetInflorescence();
							int inflorescenceDisconnectSeconds = config.Game.Bootstrap.InflorescenceDisconnectSeconds;
							InflorescenceRunStore inflorescenceRunStore = new InflorescenceRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, inflorescence2, inflorescenceDisconnectSeconds);
							inflorescenceRunStore.GmDrops = cn115GmDropRules;
							InflorescenceRunStore runs9 = inflorescenceRunStore;
							inflorescence = new Cn115InflorescencePreparation(runs9, sqliteSpecialDungeonStore2, inflorescence2, InflorescenceTemplate, new Cn115InflorescenceAdmission(inflorescence2, live.GetStormGates(), parties, characters, sqliteInventoryStore2, content, inventory, cn115Fatigue2, runs9, config.Game.Bootstrap.LocalPermanentItems), characters, inventory, cn115Fatigue2, contentRewards, inflorescenceDisconnectSeconds, log)
							{
								OperationGate = operationGate
							};
							PvfGriefCatalog grief2 = live.GetGrief();
							GriefRunStore griefRunStore = new GriefRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, grief2, GriefTemplate, config.Game.Bootstrap.GriefDisconnectSeconds, cn115Fatigue2.Day);
							griefRunStore.GmDrops = cn115GmDropRules;
							GriefRunStore runs10 = griefRunStore;
							grief = new Cn115GriefPreparation(runs10, sqliteSpecialDungeonStore2, grief2, GriefTemplate, new Cn115GriefAdmission(grief2, live.GetStormGates(), parties, characters, sqliteInventoryStore2, content, runs10, config.Game.Bootstrap.LocalPermanentItems), characters, inventory, contentRewards, config.Game.Bootstrap.GriefDisconnectSeconds, log)
							{
								OperationGate = operationGate
							};
							PvfSpiritHeavenCatalog spiritHeaven2 = live.GetSpiritHeaven();
							SpiritHeavenRunStore runs11 = new SpiritHeavenRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, spiritHeaven2, SpiritHeavenTemplate, config.Game.Bootstrap.SpiritHeavenDisconnectSeconds);
							spiritHeaven = new Cn115SpiritHeavenPreparation(runs11, sqliteSpecialDungeonStore2, spiritHeaven2, SpiritHeavenTemplate, new Cn115SpiritHeavenAdmission(spiritHeaven2, live.GetStormGates(), parties, characters), characters, inventory, contentRewards, config.Game.Bootstrap.SpiritHeavenDisconnectSeconds, log)
							{
								OperationGate = operationGate
							};
							PvfArbitratorCatalog arbitrator2 = live.GetArbitrator();
							Cn115ArbitratorOptions arbitrator3 = config.Game.Bootstrap.Arbitrator;
							arbitrator3.Validate();
							cn115ArbitratorQualifications = new Cn115ArbitratorQualifications(arbitrator2, new SqliteArbitratorEntitlementStore(database));
							SqliteArbitratorProgressStore progress = new SqliteArbitratorProgressStore(database);
							ArbitratorRunStore arbitratorRunStore = new ArbitratorRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, arbitrator2, ArbitratorTemplate, arbitrator3.DisconnectSeconds);
							arbitratorRunStore.GmDrops = cn115GmDropRules;
							arbitratorRunStore.Qualifications = cn115ArbitratorQualifications;
							ArbitratorRunStore runs12 = arbitratorRunStore;
							Cn115ArbitratorRewards cn115ArbitratorRewards = new Cn115ArbitratorRewards(arbitrator2, live.GetArbitratorRewards(), contentRewards, progress, arbitrator3, inventory, live.GetPvfEquipmentOptions(), pvfOptionSystems, live.GetContentRewardRecipe);
							cn115ArbitratorRewards.GmDrops = cn115GmDropRules;
							Cn115ArbitratorRewards cn115ArbitratorRewards2 = cn115ArbitratorRewards;
							arbitrator = new Cn115ArbitratorPreparation(parties, runs12, sqliteSpecialDungeonStore2, arbitrator2, ArbitratorTemplate, characters, sqliteInventoryStore2, inventory, new Cn115ArbitratorAdmission(arbitrator2, live.GetStormGates(), characters, sqliteInventoryStore2, progress, content, inventory, cn115Fatigue2, config.Game.Bootstrap.LocalPermanentItems, cn115ArbitratorQualifications)
							{
								GmDrops = cn115GmDropRules
							}, cn115Fatigue2, cn115ArbitratorRewards2.Prepare, arbitratorGauge, arbitrator3.DisconnectSeconds, log)
							{
								OperationGate = operationGate,
								PublishParty = partyCreate.PublishAsync
							};
							PvfAsrahanLibraryCatalog asrahanLibrary2 = live.GetAsrahanLibrary();
							Cn115AsrahanLibraryOptions asrahanLibrary3 = config.Game.Bootstrap.AsrahanLibrary;
							asrahanLibrary3.Validate();
							SqliteAsrahanLibraryProgressStore progress2 = new SqliteAsrahanLibraryProgressStore(database);
							AsrahanLibraryRunStore asrahanLibraryRunStore = new AsrahanLibraryRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, asrahanLibrary2, AsrahanLibraryTemplate, asrahanLibrary3.DisconnectSeconds);
							asrahanLibraryRunStore.GmDrops = cn115GmDropRules;
							AsrahanLibraryRunStore runs13 = asrahanLibraryRunStore;
							Cn115AsrahanLibraryRewards cn115AsrahanLibraryRewards = new Cn115AsrahanLibraryRewards(asrahanLibrary2, live.GetAsrahanLibraryRewards(), contentRewards, progress2, asrahanLibrary3, inventory, live.GetPvfEquipmentOptions(), pvfOptionSystems);
							cn115AsrahanLibraryRewards.GmDrops = cn115GmDropRules;
							Cn115AsrahanLibraryRewards cn115AsrahanLibraryRewards2 = cn115AsrahanLibraryRewards;
							asrahanLibrary = new Cn115AsrahanLibraryPreparation(parties, runs13, sqliteSpecialDungeonStore2, asrahanLibrary2, AsrahanLibraryTemplate, characters, sqliteInventoryStore2, inventory, new Cn115AsrahanLibraryAdmission(asrahanLibrary2, live.GetStormGates(), characters, sqliteInventoryStore2, progress2, content, inventory, cn115Fatigue2, config.Game.Bootstrap.LocalPermanentItems)
							{
								GmDrops = cn115GmDropRules
							}, cn115Fatigue2, cn115AsrahanLibraryRewards2.Prepare, asrahanLibraryGauge, asrahanLibrary3.DisconnectSeconds, log)
							{
								OperationGate = operationGate,
								PublishParty = partyCreate.PublishAsync
							};
							PvfAsrahanScriptoriumCatalog asrahanScriptorium2 = live.GetAsrahanScriptorium();
							Cn115AsrahanScriptoriumOptions asrahanScriptorium3 = config.Game.Bootstrap.AsrahanScriptorium;
							asrahanScriptorium3.Validate();
							AsrahanScriptoriumRunStore asrahanScriptoriumRunStore = new AsrahanScriptoriumRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, asrahanScriptorium2, asrahanScriptorium3);
							asrahanScriptoriumRunStore.GmDrops = cn115GmDropRules;
							AsrahanScriptoriumRunStore runs14 = asrahanScriptoriumRunStore;
							asrahanScriptorium = new Cn115AsrahanScriptoriumPreparation(runs14, sqliteSpecialDungeonStore2, asrahanScriptorium2, AsrahanScriptoriumTemplate, new Cn115AsrahanScriptoriumAdmission(asrahanScriptorium2, live.GetStormGates(), parties, characters, sqliteInventoryStore2, content, inventory, cn115Fatigue2, runs14, asrahanScriptorium3, config.Game.Bootstrap.LocalPermanentItems), characters, inventory, cn115Fatigue2, contentRewards, new Cn115AsrahanScriptoriumRewards(asrahanScriptorium2, live.GetSpecialGroundDrops((uint)asrahanScriptorium2.Dungeon), contentRewards, live.IsContentGroundRecipe), asrahanScriptorium3, log)
							{
								OperationGate = operationGate
							};
							ushort[] array53 = new ushort[2] { 2200, 2201 };
							ushort[] array54 = array53;
							foreach (ushort opcode12 in array54)
							{
								handlers.Add(new Cn115AsrahanScriptoriumHandler(opcode12, asrahanScriptorium));
							}
							PvfAsrahanPreCatalog asrahanRules = live.GetAsrahanPre();
							asrahanOptions = config.Game.Bootstrap.AsrahanPre;
							asrahanOptions.Validate();
							AsrahanPreRunStore asrahanPreRunStore = new AsrahanPreRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, asrahanRules, AsrahanPreTemplate, AsrahanWeek);
							asrahanPreRunStore.GmDrops = cn115GmDropRules;
							AsrahanPreRunStore runs15 = asrahanPreRunStore;
							asrahanPre = new Cn115AsrahanPrePreparation(parties, runs15, sqliteSpecialDungeonStore2, asrahanRules, AsrahanPreTemplate, characters, sqliteInventoryStore2, inventory, new Cn115AsrahanPreChannel(new ChannelScriptCatalog(ChannelScriptText.Decode(channelCatalog.ScriptPlaintext)), live.GetPvfSpecialChannels(), asrahanRules, characters, inventory), contentRewards, AsrahanWeek, (int mode, string week) => asrahanOptions.Plan(asrahanRules, mode, week, Random.Shared), asrahanOptions.Growth(), asrahanOptions.VoteSeconds, log)
							{
								OperationGate = operationGate,
								PublishParty = partyCreate.PublishAsync,
								PotionRules = live.GetDungeonPotions()
							};
							if (cn115QuestRuntime != null && pvfQuestChain != null)
							{
								asrahanPre.SpiralQuest = new Cn110SpiralQuest(cn115QuestRuntime, pvfQuestChain, sqliteInventoryStore2, characters);
							}
							partyCreate.AsrahanPreCounters = asrahanPre.PartyCounters;
							Action<GameConnectionState, PartyCn115.CreateRequest> priorValidateCreate = partyCreate.ValidateCreate;
							partyCreate.ValidateCreate = (GameConnectionState c, PartyCn115.CreateRequest request) =>
							{
								priorValidateCreate?.Invoke(c, request);
								asrahanPre.ValidateRecruitment(c, request);
							};
							if (live.HasSpecialGroundDrops((uint)asrahanRules.Dungeon))
							{
								asrahanPre.AttachGroundRewards(live.GetSpecialGroundDrops((uint)asrahanRules.Dungeon), contentRewards, live.IsContentGroundRecipe, live.GetContentRewardRecipe);
							}
							ushort[] array55 = new ushort[6] { 13, 1736, 1992, 2145, 2146, 2147 };
							ushort[] array56 = array55;
							foreach (ushort op18 in array56)
							{
								IGameMessageHandler gameMessageHandler11 = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == op18);
								if (gameMessageHandler11 != null)
								{
									handlers.Remove(gameMessageHandler11);
								}
								handlers.Add(new Cn115AsrahanPreHandler(op18, asrahanPre, gameMessageHandler11));
							}
							if (live.Source.Contains("contents/2026/castleoftheapostate/etc/castleoftheapostate.ctp") && live.Source.Contains("contents/2026/thefinaltrial/etc/thefinaltrial.ctp"))
							{
								PvfApostateCastleCatalog apostateCastle = live.GetApostateCastle();
								PvfFinalTrialCatalog finalTrial = live.GetFinalTrial();
								bool flag4 = live.Source.Contains("contents/2025/azuremain/etc/main.cos");
								PvfAzureMainCatalog pvfAzureMainCatalog = (flag4 ? live.GetAzureMain() : null);
								PvfConquest115DropPool azureDrops = (flag4 ? live.GetAzureMainDrops() : null);
								PvfSingleDungeonCatalog.Group azureBindingGroup = ((pvfAzureMainCatalog != null) ? live.GetSingleDungeons().Find(pvfAzureMainCatalog.Dungeon) : null);
								SqliteSpecialDungeonBindings bindings2 = new SqliteSpecialDungeonBindings(database);
								Func<int, QuestAdventureProfile> azureScene = (flag4 ? ((Func<int, QuestAdventureProfile>)((int maze) => conquest115Scenes?.AzureMain(maze) ?? throw new InvalidOperationException("Conquest 115 scenes are not attached"))) : null);
								bool flag5 = live.Source.Contains("contents/2026/grandconstellationturtlelibrary/etc/grandconstellationturtlelibrary.ctp");
								PvfZodiacLibraryCatalog pvfZodiacLibraryCatalog = (flag5 ? live.GetZodiacLibrary() : null);
								Func<IReadOnlyList<uint>, QuestAdventureProfile> zodiacScene = (flag5 ? ((Func<IReadOnlyList<uint>, QuestAdventureProfile>)((IReadOnlyList<uint> named) => conquest115Scenes?.ZodiacLibrary(named) ?? throw new InvalidOperationException("Conquest 115 scenes are not attached"))) : null);
								bool flag6 = live.Source.Contains("contents/2025/moonlake/etc/moonlake.cos");
								PvfMoonLakeCatalog pvfMoonLakeCatalog = (flag6 ? live.GetMoonLake() : null);
								PvfSingleDungeonCatalog.Group moonLakeBindingGroup = ((pvfMoonLakeCatalog != null) ? live.GetSingleDungeons().Find(pvfMoonLakeCatalog.CounterDungeon) : null);
								Func<int, int, QuestAdventureProfile> moonLakeScene = (flag6 ? ((Func<int, int, QuestAdventureProfile>)((int floor, int maze) => conquest115Scenes?.MoonLakeFloor(floor, maze) ?? throw new InvalidOperationException("Conquest 115 scenes are not attached"))) : null);
								bool flag7 = live.Source.Contains("contents/2025/templeofdeath/etc/templeofdeath.cos");
								PvfTempleOfDeathCatalog pvfTempleOfDeathCatalog = (flag7 ? live.GetTempleOfDeath() : null);
								PvfSingleDungeonCatalog.Group templeOfDeathBindingGroup = ((pvfTempleOfDeathCatalog != null) ? live.GetSingleDungeons().Find(pvfTempleOfDeathCatalog.CounterDungeon) : null);
								Func<int, int, QuestAdventureProfile> templeOfDeathScene = (flag7 ? ((Func<int, int, QuestAdventureProfile>)((int phase, int maze) => conquest115Scenes?.TempleOfDeathPhase(phase, maze) ?? throw new InvalidOperationException("Conquest 115 scenes are not attached"))) : null);
								bool flag8 = live.Source.Contains("contents/2025/unshacklednightmare/etc/normal.ctp") && live.Source.Contains("contents/2025/unshacklednightmare/etc/challenge.ctp");
								PvfNightmareCatalog pvfNightmareCatalog = (flag8 ? live.GetNightmare() : null);
								Func<int, bool, QuestAdventureProfile> nightmareScene = (flag8 ? ((Func<int, bool, QuestAdventureProfile>)((int dgn, bool ch) => conquest115Scenes?.NightmareDungeon(dgn, ch) ?? throw new InvalidOperationException("Conquest 115 scenes are not attached"))) : null);
								bool flag9 = live.Source.Contains("contents/2026/defianceofafterglow/etc/main.ctp") && live.Source.Contains("contents/2026/defianceofafterglow/etc/augment.ctp");
								PvfEmberResistanceCatalog pvfEmberResistanceCatalog = (flag9 ? live.GetEmberResistance() : null);
								PvfSingleDungeonCatalog.Group emberBindingGroup = ((pvfEmberResistanceCatalog != null) ? live.GetSingleDungeons().Find(pvfEmberResistanceCatalog.CounterDungeon) : null);
								Func<int, QuestAdventureProfile> emberScene = (flag9 ? ((Func<int, QuestAdventureProfile>)((int dgn) => conquest115Scenes?.EmberStage(dgn) ?? throw new InvalidOperationException("Conquest 115 scenes are not attached"))) : null);
								bool flag10 = live.Source.Contains("contents/2025/worldbosscontagion/etc/main.ctp");
								PvfWorldBossCatalog pvfWorldBossCatalog = (flag10 ? live.GetWorldBoss() : null);
								Func<int, QuestAdventureProfile> worldBossScene = (flag10 ? ((Func<int, QuestAdventureProfile>)((int dgn) => conquest115Scenes?.WorldBossDungeon(dgn) ?? throw new InvalidOperationException("Conquest 115 scenes are not attached"))) : null);
								bool flag11 = live.Source.Contains("contents/2025/memoryoffeat/etc/main.cos");
								PvfDreamTowerCatalog pvfDreamTowerCatalog = (flag11 ? live.GetDreamTower() : null);
								Func<int, QuestAdventureProfile> dreamTowerScene = (flag11 ? ((Func<int, QuestAdventureProfile>)((int fl) => conquest115Scenes?.DreamTowerFloor(fl) ?? throw new InvalidOperationException("Conquest 115 scenes are not attached"))) : null);
								Conquest115RunStore conquest115RunStore = new Conquest115RunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, apostateCastle, finalTrial, (int maze) => conquest115Scenes?.ApostateCastle(maze) ?? throw new InvalidOperationException("Conquest 115 scenes are not attached"), (int floor, uint? boss) => conquest115Scenes?.FinalTrialFloor(floor, boss) ?? throw new InvalidOperationException("Conquest 115 scenes are not attached"));
								conquest115RunStore.GmDrops = cn115GmDropRules;
								conquest115RunStore.AzureCatalog = pvfAzureMainCatalog;
								conquest115RunStore.AzureScene = azureScene;
								conquest115RunStore.AzureBindingGroup = azureBindingGroup;
								conquest115RunStore.ZodiacCatalog = pvfZodiacLibraryCatalog;
								conquest115RunStore.ZodiacScene = zodiacScene;
								conquest115RunStore.MoonLakeCatalog = pvfMoonLakeCatalog;
								conquest115RunStore.MoonLakeScene = moonLakeScene;
								conquest115RunStore.MoonLakeBindingGroup = moonLakeBindingGroup;
								conquest115RunStore.TempleOfDeathCatalog = pvfTempleOfDeathCatalog;
								conquest115RunStore.TempleOfDeathScene = templeOfDeathScene;
								conquest115RunStore.TempleOfDeathBindingGroup = templeOfDeathBindingGroup;
								conquest115RunStore.NightmareCatalog = pvfNightmareCatalog;
								conquest115RunStore.NightmareScene = nightmareScene;
								conquest115RunStore.EmberCatalog = pvfEmberResistanceCatalog;
								conquest115RunStore.EmberScene = emberScene;
								conquest115RunStore.EmberBindingGroup = emberBindingGroup;
								conquest115RunStore.WorldBossCatalog = pvfWorldBossCatalog;
								conquest115RunStore.WorldBossScene = worldBossScene;
								conquest115RunStore.DreamTowerCatalog = pvfDreamTowerCatalog;
								conquest115RunStore.DreamTowerScene = dreamTowerScene;
								Conquest115RunStore runs16 = conquest115RunStore;
								TimeSpan conquestOffset = TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes);
								TimeSpan conquestReset = TimeSpan.FromHours(config.Game.Bootstrap.Fatigue.ResetHour);
								conquest115 = new Cn115Conquest115Preparation(parties, runs16, sqliteSpecialDungeonStore2, apostateCastle, finalTrial, (int maze) => conquest115Scenes?.ApostateCastle(maze) ?? throw new InvalidOperationException("Conquest 115 scenes are not attached"), (int floor, uint? boss) => conquest115Scenes?.FinalTrialFloor(floor, boss) ?? throw new InvalidOperationException("Conquest 115 scenes are not attached"), characters, inventory, contentRewards, cn115Fatigue2, (DateTimeOffset now) => PvfDungeonIncountCatalog.Period(new PvfDungeonIncountCatalog.Entry(new int[1], 1, 1, 4), now, conquestOffset, conquestReset), log)
								{
									OperationGate = operationGate,
									PublishParty = partyCreate.PublishAsync,
									GmDrops = cn115GmDropRules,
									AzureRules = pvfAzureMainCatalog,
									AzureDrops = azureDrops,
									AzureScene = azureScene,
									AzureBindingGroup = azureBindingGroup,
									Bindings = bindings2,
									ZodiacRules = pvfZodiacLibraryCatalog,
									ZodiacScene = zodiacScene,
									MoonLakeRules = pvfMoonLakeCatalog,
									MoonLakeScene = moonLakeScene,
									MoonLakeBindingGroup = moonLakeBindingGroup,
									TempleOfDeathRules = pvfTempleOfDeathCatalog,
									TempleOfDeathScene = templeOfDeathScene,
									TempleOfDeathBindingGroup = templeOfDeathBindingGroup,
									NightmareRules = pvfNightmareCatalog,
									NightmareScene = nightmareScene,
									EmberRules = pvfEmberResistanceCatalog,
									EmberScene = emberScene,
									EmberBindingGroup = emberBindingGroup,
									WorldBossRules = pvfWorldBossCatalog,
									WorldBossScene = worldBossScene,
									DreamTowerRules = pvfDreamTowerCatalog,
									DreamTowerScene = dreamTowerScene
								};
								partyCreate.Conquest115Counters = conquest115.PartyCounters;
								partyCreate.BeforeCastleCreate = conquest115.ReleaseDisconnectedSoloTrialAsync;
								Action<GameConnectionState, PartyCn115.CreateRequest> priorValidateForConquest = partyCreate.ValidateCreate;
								partyCreate.ValidateCreate = (GameConnectionState c, PartyCn115.CreateRequest request) =>
								{
									priorValidateForConquest?.Invoke(c, request);
									conquest115.ValidateRecruitment(c, request);
								};
								ushort[] array57 = new ushort[27]
								{
									13, 1646, 1736, 2268, 2269, 2270, 2271, 2275, 2277, 2278,
									2281, 2282, 2283, 2285, 2315, 2316, 2350, 2351, 2352, 2353,
									2372, 2392, 2422, 2423, 2424, 2471, 2472
								};
								ushort[] array58 = array57;
								foreach (ushort opC115 in array58)
								{
									IGameMessageHandler gameMessageHandler12 = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == opC115);
									if (gameMessageHandler12 != null)
									{
										handlers.Remove(gameMessageHandler12);
									}
									handlers.Add(new Cn115Conquest115Handler(opC115, conquest115, gameMessageHandler12));
								}
							}
							borderline = new Cn115BorderlineRuntime(
								parties,
								characters,
								sqliteInventoryStore2,
								inventory,
								new Cn110BorderlineStore(database),
								adventure: null,
								TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes),
								log)
							{
								LivePvf = live,
								AdventureTemplates = pvfAdventureTemplates,
								Fatigue = cn115Fatigue2,
								GmDrops = cn115GmDropRules,
								FameResolver = inventory.Fame
							};
							Action<GameConnectionState, PartyCn115.CreateRequest> priorValidateForBorderline = partyCreate.ValidateCreate;
							partyCreate.ValidateCreate = (GameConnectionState c, PartyCn115.CreateRequest request) =>
							{
								priorValidateForBorderline?.Invoke(c, request);
								borderline.ValidateRecruitment(c, request);
							};
							foreach (ushort opBl in BorderlineCn115.AllOps)
							{
								IGameMessageHandler? existingBl = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == opBl);
								if (existingBl != null)
								{
									handlers.Remove(existingBl);
								}
								handlers.Add(new Cn115BorderlineHandler(opBl, borderline, existingBl));
							}
							PvfStormCatalog storm2 = live.GetStorm();
							stormOptions = config.Game.Bootstrap.Storm;
							stormOptions.Validate();
							StormRunStore stormRunStore = new StormRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, storm2, StormTemplate, stormOptions.DisconnectSeconds, StormWeek);
							stormRunStore.GmDrops = cn115GmDropRules;
							StormRunStore runs17 = stormRunStore;
							storm = new Cn115StormPreparation(parties, runs17, sqliteSpecialDungeonStore2, storm2, StormTemplate, characters, sqliteInventoryStore2, inventory, new Cn115StormAdmission(storm2, live.GetStormGates(), characters, sqliteInventoryStore2, new SqliteSpecialDungeonBindings(database), content, inventory, cn115Fatigue2, runs17, StormWeek, config.Game.Bootstrap.LocalPermanentItems), cn115Fatigue2, StormWeek, stormOptions.DisconnectSeconds, log)
							{
								OperationGate = operationGate,
								Rewards = contentRewards,
								PublishParty = partyCreate.PublishAsync
							};
							foreach (PvfStormCatalog.Variant value7 in storm2.Variants.Values)
							{
								storm.AttachGroundRewards(live.GetSpecialGroundDrops((uint)value7.Dungeon, value7.Weekly ? "dgn_normal" : "dgn_hell"), contentRewards, live.IsContentGroundRecipe, live.GetContentRewardRecipe);
							}
							PvfWatcherCatalog watcher3 = live.GetWatcher();
							config.Game.Bootstrap.WatcherRandom.Validate();
							watcher = new Cn115WatcherPreparation(new WatcherRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, watcher3, WatcherTemplate, config.Game.Bootstrap.WatcherDisconnectSeconds)
							{
								GmDrops = cn115GmDropRules
							}, sqliteSpecialDungeonStore2, watcher3, WatcherTemplate, new Cn115WatcherAdmission(watcher3, live.GetWatcherGates(), parties, characters, sqliteInventoryStore2, new SqliteWatcherGaugeStore(database), content, cn115Fatigue2, config.Game.Bootstrap.LocalPermanentItems)
							{
								GmDrops = cn115GmDropRules
							}, characters, sqliteInventoryStore2, new SqliteWatcherGaugeStore(database), inventory, watcherGauge, config.Game.Bootstrap.WatcherDisconnectSeconds, log)
							{
								OperationGate = operationGate,
								LocalRandom = config.Game.Bootstrap.WatcherRandom,
								GmDrops = cn115GmDropRules,
								Rewards = new Cn115WatcherRewards(watcher3, live.GetWatcherRewards(), inventory)
							};
							rubyCurse = new Cn115RubyCursePreparation(runs5, sqliteSpecialDungeonStore2, rubyCurse2, (int dungeon, uint seed) => rubyScenes?.Build(dungeon, seed) ?? throw new InvalidOperationException("Ruby scenes are not attached"), new Cn115RubyCurseAdmission(rubyCurse2, live.GetRubyCurseGates(), parties, characters, sqliteInventoryStore2, cn115Fatigue2), characters, sqliteInventoryStore2, inventory, new Cn115RubyCurseAwards(sqliteInventoryStore2, contentRewards), new Cn115RubyCurseProjection(rubyCurse2, Convert.FromHexString(rubyOptions.ReservedCharacterHex)), (DateTimeOffset now) => live.GetPvfSpecialChannels().Week(now, TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes), TimeSpan.FromHours(config.Game.Bootstrap.Fatigue.ResetHour), rubyOptions.LocalResetDay), log)
							{
								OperationGate = operationGate,
								FailureCode = rubyOptions.FailureCode,
								LocalRandom = rubyOptions.LocalRandom
							};
							ushort[] array59 = new ushort[2] { 1720, 1876 };
							ushort[] array60 = array59;
							foreach (ushort opcode13 in array60)
							{
								handlers.Add(new Cn115RubyCurseHandler(opcode13, rubyCurse));
							}
							if (blackPurgatory != null)
							{
								foreach (PvfBlackPurgatoryCatalog.Mode item30 in live.GetBlackPurgatory().Modes.Values.Where((PvfBlackPurgatoryCatalog.Mode m) => live.HasSpecialGroundDrops((uint)m.Dungeon)))
								{
									blackPurgatory.AttachGroundRewards(live.GetSpecialGroundDrops((uint)item30.Dungeon), contentRewards, live.IsContentGroundRecipe, live.GetContentRewardRecipe);
								}
							}
							if (oculus != null)
							{
								foreach (PvfOculusCatalog.Mode item31 in live.GetOculus().Modes.Values.Where((PvfOculusCatalog.Mode m) => live.HasSpecialGroundDrops((uint)m.Dungeon)))
								{
									oculus.AttachGroundRewards(live.GetSpecialGroundDrops((uint)item31.Dungeon), contentRewards, live.IsContentGroundRecipe, live.GetContentRewardRecipe);
								}
							}
							checked
							{
								meister?.AttachGroundRewards(live.GetSpecialGroundDrops((uint)live.GetMeister().Phases[1].Dungeon), contentRewards, live.IsContentGroundRecipe, live.GetContentRewardRecipe);
								castle?.AttachGroundRewards(live.GetSpecialGroundDrops((uint)live.GetDestroyedCastle().Dungeon), contentRewards, live.IsContentGroundRecipe, live.GetContentRewardRecipe);
								foreach (Cn115SeonPreparation item32 in seon)
								{
									item32.AttachRewards(contentRewards);
									item32.AttachGroundRewards(live.GetSpecialGroundDrops(item32.Dungeon), contentRewards, live.IsContentGroundRecipe, live.GetContentRewardRecipe);
								}
								raidPreparation?.AttachRewards(live.GetPvfRaidRewards(), new SqliteInventoryStore(database), contentRewards);
								Cn115RaidAwards cn115RaidAwards = raidPreparation?.Awards;
								if (cn115RaidAwards != null && pvfQuestChain != null)
								{
									cn115RaidAwards.ClearQuestPlan = (SpecialDungeonOwner owner, ModernRaidRun run) =>
									{
										int raidId = run.RaidId;
										return (unchecked((uint)(raidId - 11)) <= 1u) ? Cn110RaidClearQuest.Progress(owner, run.RaidId, run.PhaseIndex + 1, run.Difficulty, characters.ActiveQuests(owner.Account, owner.Character), pvfQuestChain.Objective) : Array.Empty<SpecialDungeonQuestProgress>();
									};
								}
								raidPreparation?.Legacy?.AttachRewards(new SqliteInventoryStore(database), contentRewards);
								raidPreparation?.Legacy?.AttachGroundRewards(characters, inventory, (uint dungeon) => live.HasSpecialGroundDrops(dungeon) ? new Cn115SpecialGroundRewards(live.GetSpecialGroundDrops(dungeon), contentRewards, live.IsContentGroundRecipe, live.GetContentRewardRecipe) : null);
								raidPreparation?.AttachAuction(live.GetPvfRaidRewards(), live.GetPvfRaidAuctionRules(), new SqliteInventoryStore(database), contentRewards);
								raidPreparation?.Legacy?.AttachAuction(live.GetPvfRaidAuctionRules(), new SqliteInventoryStore(database), contentRewards);
								inventory.OptionSystems = pvfOptionSystems;
								inventory.OptionCollection = new Cn115OptionCollection(new SqliteInventoryStore(database), inventory, cn115ShopInventory2, live.GetPvfEquipmentOptions(), pvfOptionSystems.Collection);
								Cn115OptionSystems service3 = new Cn115OptionSystems(new SqliteInventoryStore(database), pvfContentStore, inventory, live.GetPvfEquipmentOptions(), pvfOptionSystems, null, config.Game.Bootstrap);
								Cn115EquipmentFusion cn115EquipmentFusion = new Cn115EquipmentFusion(new SqliteInventoryStore(database), inventory, cn115ShopInventory2);
								cn115EquipmentFusion.MaterialCatalog = pvfContentStore;
								cn115EquipmentFusion.FusionCosts = config.Game.Bootstrap.OptionFusionCosts;
								cn115EquipmentFusion.SeparationCosts = config.Game.Bootstrap.OptionSeparationCosts;
								Cn115EquipmentFusion fusion = cn115EquipmentFusion;
								ushort[] array61 = new ushort[7] { 2013, 2014, 2173, 2136, 2137, 1739, 1740 };
								ushort[] array62 = array61;
								foreach (ushort opCode2 in array62)
								{
									handlers.Add(new Cn115OptionSystemsHandler(characters, service3, inventory, log, opCode2)
									{
										Fusion = fusion,
										FailureCode = config.Game.Bootstrap.OptionSystemFailureCode
									});
								}
							}
						}
						string path = config.ResolvePath(config.Game.Bootstrap.AmplificationCatalogPath);
						amplification = null;
						if (content != null && (live != null || File.Exists(path)))
						{
							amplification = new PvfAmplificationCatalog(live?.Amplification ?? PvfFixture(path));
							Cn115EquipmentEnhancements cn115EquipmentEnhancements = new Cn115EquipmentEnhancements(new SqliteInventoryStore(database), content, pvfContentStore, amplification, config.Game.Bootstrap);
							cn115EquipmentEnhancements.TrainingRestrictions = inventory.TrainingRestrictions;
							cn115EquipmentEnhancements.Inventory = inventory;
							Cn115EquipmentEnhancements service4 = cn115EquipmentEnhancements;
							var titleEnchants = new Cn115TitleRandomEnchants(new SqliteInventoryStore(database), content, pvfContentStore, log, config.Game.Bootstrap)
							{
								Inventory = inventory,
								TrainingRestrictions = inventory.TrainingRestrictions
							};
							handlers.Add(new Cn115EquipmentEnhancementHandler(characters, service4, inventory, log, 272, titleEnchants));
							handlers.Add(new Cn115EquipmentEnhancementHandler(characters, service4, inventory, log, 205));
							Cn115EquipmentPurify cn115EquipmentPurify = new Cn115EquipmentPurify(new SqliteInventoryStore(database), content, pvfContentStore, amplification, config.Game.Bootstrap)
							{
								TrainingRestrictions = inventory.TrainingRestrictions,
								Inventory = inventory
							};
							handlers.Add(new Cn115EquipmentPurifyHandler(characters, cn115EquipmentPurify, inventory, log, config.Game.Bootstrap));
						}
						if (content != null && pvfContentStore != null && inventory != null)
						{
							Cn115EquipmentQuality cn115EquipmentQuality = new Cn115EquipmentQuality(new SqliteInventoryStore(database), content, pvfContentStore, config.Game.Bootstrap, cn115Storage);
							cn115EquipmentQuality.TrainingRestrictions = inventory.TrainingRestrictions;
							cn115EquipmentQuality.Inventory = inventory;
							handlers.Add(new Cn115EquipmentQualityHandler(characters, cn115EquipmentQuality, log, cn115Storage));
						}
						if (live != null && cn115ShopInventory != null)
						{
							handlers.Add(new Cn115EquipmentUpgradeHandler(characters, new Cn115EquipmentUpgrade(new SqliteInventoryStore(database), inventory, cn115ShopInventory, config.Game.Bootstrap, new PvfEquipmentUpgradeCatalog(live.Source.Read), live.GetPvfOptionSystems())
							{
								BulkPayments = bulkPayments
							}, inventory, log));
							var michaelaCatalog = new PvfMichaelaEquipmentUpgradeCatalog(live.Source.ReadRaw);
							var diregieCatalog = new PvfDiregieEquipmentUpgradeCatalog(live.Source.ReadRaw);
							inventory.Armory.ConfigureStages(michaelaCatalog, diregieCatalog);
							handlers.Add(new Cn115MichaelaEquipmentUpgradeHandler(characters, new Cn115MichaelaEquipmentUpgrade(new SqliteInventoryStore(database), inventory, cn115ShopInventory, config.Game.Bootstrap, michaelaCatalog)
							{
								BulkPayments = bulkPayments
							}, inventory, log));
							handlers.Add(new Cn115DiregieEquipmentUpgradeHandler(characters, new Cn115DiregieEquipmentUpgrade(new SqliteInventoryStore(database), new SqliteDiregieUnlockStore(database), inventory, cn115ShopInventory, config.Game.Bootstrap, diregieCatalog)
							{
								BulkPayments = bulkPayments
							}, inventory, log));
						}
						else
						{
							handlers.Add(new Cn115DirigiArmorUpgradeProbeHandler(log));
						}
						List<IGameMessageHandler> list3 = handlers;
						SqliteCharacterStore characters4 = characters;
						SqliteInventoryStore store4 = new SqliteInventoryStore(database);
						PvfContentStore equipment = content;
						PvfContentStore stackables = pvfContentStore;
						Cn115Inventory inventory3 = inventory;
						Cn115BootstrapOptions bootstrap5 = config.Game.Bootstrap;
						PvfPortableAmplification portable;
						if (live == null)
						{
							portable = (File.Exists(path) ? new PvfPortableAmplification(path) : null);
						}
						else
						{
							portable = new PvfPortableAmplification(live.Amplification);
						}
						list3.Add(new Cn115UpgradeTicketHandler(characters4, new Cn115UpgradeTickets(store4, equipment, stackables, inventory3, bootstrap5, null, portable, null, (live != null) ? new PvfPortableReinforcement(live.Reinforcement) : null, (live != null) ? new PvfPaidUpgrade(live.Reinforcement, live.Amplification) : null), inventory, config.Game.Bootstrap, log));
						if (live != null)
						{
							handlers.Add(new Cn115ForgingHandler(characters, new Cn115Forging(new SqliteInventoryStore(database), content, pvfContentStore, inventory, new PvfForgingCatalog(live.Forging)), inventory, config.Game.Bootstrap, log));
						}
						if (asrahanPre != null && live != null)
						{
							asrahanPre.RecoveryItems = new Cn115AsrahanRecovery(live.GetAsrahanPre(), new SqliteSpecialDungeonStore(database), new SqliteInventoryStore(database), (uint num42) => live.Items.FindStackable(num42), inventory, config.Game.Bootstrap, (DateTimeOffset at) => config.Game.Bootstrap.AsrahanPre.Week(at, config.Game.Bootstrap.Fatigue), asrahanPre.ReconcileAsync, log);
						}
						cn115SkinSlots = new Cn115SkinSlots(characters, new SqliteInventoryStore(database), pvfContentStore, inventory, config.Game.Bootstrap, log);
						handlers.Add(new Cn115SkinSlotHandler(characters, cn115SkinSlots, log));
						string text12 = ((live != null) ? "" : config.Game.Bootstrap.AvatarChangeCatalogPath);
						if (text12 != null)
						{
							list4 = handlers;
							characters5 = characters;
							avatars = new Cn115AvatarChanges(new SqliteInventoryStore(database), content, pvfContentStore, inventory, new PvfAvatarChangeCatalog(live?.AvatarChange ?? PvfFixture(config.ResolvePath(text12)), content));
							inventory4 = inventory;
							bootstrap6 = config.Game.Bootstrap;
							log3 = log;
							if (progression != null)
							{
								PvfQuestTravel pvfQuestTravel = pvfQuestChain?.Travel;
								if ((object)pvfQuestTravel != null)
								{
									obj5 = new Cn115QuestTravel(new SqliteInventoryStore(database), characters, inventory, cn115ShopInventory, progression, pvfQuestTravel, config.Game.Bootstrap, log);
									goto IL_b98a;
								}
							}
							obj5 = null;
							goto IL_b98a;
						}
						goto IL_d6b6;
					}
					goto IL_105fb;
				}
			}
			goto IL_bbd6;
			IL_b98a:
			list4.Add(new Cn110MonsterGradeHandler(characters5, inventory4));
			list4.Add(new Cn115EtcItemHandler(characters5, avatars, inventory4, bootstrap6, log3, (Cn115QuestTravel)obj5)
			{
				GmDrops = cn115GmDropRules,
				Training = training,
				Skins = cn115Skins,
				RosterBackgrounds = cn115RosterBackgrounds,
				SkinSlots = cn115SkinSlots,
				FatigueRecovery = new Cn115FatigueRecovery(new Cn115Fatigue(new SqliteFatigueStore(database), config.Game.Bootstrap.Fatigue)
				{
					PrepareCreatureExperience = (long account, long id, uint amount) =>
					{
						CharacterRecord characterRecord = characters.Find(account, id);
						return ((object)characterRecord == null) ? null : inventory?.Creatures?.PrepareFatigue(characterRecord, amount);
					},
					GmDrops = cn115GmDropRules,
					Premiums = cn115Premiums,
					BlackDiamond = blackDiamond
				}, new SqliteInventoryStore(database), pvfContentStore, inventory, config.Game.Bootstrap, log),
				Oculus = oculus,
				WatcherGauge = watcherGauge,
				ArbitratorGauge = arbitratorGauge,
				AsrahanLibraryGauge = asrahanLibraryGauge,
				AsrahanRecovery = asrahanPre?.RecoveryItems,
				Storage = cn115Storage,
				OdysseyMemory = ((pvfContentStore == null) ? null : new Cn115OdysseyMemoryTicket(new SqliteInventoryStore(database), pvfContentStore, inventory, config.Game.Bootstrap, log)),
				SelectedWeapon = ((live == null || cn115ShopInventory == null) ? null : new Cn110SelectedWeapon(new SqliteInventoryStore(database), inventory, cn115ShopInventory, config.Game.Bootstrap, new Lazy<Cn110SelectedWeaponCatalog>(() => new Cn110SelectedWeaponCatalog(live.Source.ReadCompiledTable("etc/expandstackableitems.ctp"), live.Source.ReadCompiledTable("etc/costs.ctp"))))),
				CustomOptions = new Cn115CustomOptionCubes(new SqliteInventoryStore(database), pvfContentStore, inventory, PvfEquipmentOptions.Default)
			});
			goto IL_d6b6;
			string AsrahanWeek(DateTimeOffset now)
			{
				return asrahanOptions.Week(now, config.Game.Bootstrap.Fatigue);
			}
			AssaultRunStore.Period AssaultPeriod(DateTimeOffset now)
			{
				string text13 = oculusFatigue.Day(now);
				return new AssaultRunStore.Period(text13, (int)DateOnly.ParseExact(text13, "yyyy-MM-dd", CultureInfo.InvariantCulture).DayOfWeek);
			}
			CharacterRecord? ProjectChannelTown(GameConnectionState c, CharacterRecord player)
			{
				if (training != null)
				{
					BoostUpTrainingState boostUpTrainingState = training.State(player);
					if ((object)boostUpTrainingState != null && !boostUpTrainingState.Completed && player.TownId == training.Catalog.Town)
					{
						return player;
					}
				}
				PvfTownCatalog pvfTownCatalog = loginTowns;
				if (pvfTownCatalog != null && pvfTownCatalog.DisablesSavePoint(player.TownId))
				{
					player = Cn115SpecialChannelTown.OrdinaryArrival(player);
				}
				Cn115AsrahanPreChannel cn115AsrahanPreChannel = asrahanPre?.Channel;
				object obj7;
				if (cn115AsrahanPreChannel == null || !cn115AsrahanPreChannel.Matches(c))
				{
					Cn115BlackPurgatoryChannel cn115BlackPurgatoryChannel = blackPurgatory?.Channel;
					if (cn115BlackPurgatoryChannel == null || !cn115BlackPurgatoryChannel.Matches(c))
					{
						Cn115OculusChannel cn115OculusChannel = oculus?.Channel;
						obj7 = ((cn115OculusChannel != null && cn115OculusChannel.Matches(c)) ? cn115OculusChannel.Project(c, player) : (specialTown?.Project(c, player) ?? player));
					}
					else
					{
						obj7 = cn115BlackPurgatoryChannel.Project(c, player);
					}
				}
				else
				{
					obj7 = cn115AsrahanPreChannel.Project(c, player);
				}
				CharacterRecord characterRecord = (CharacterRecord)obj7;
				if ((object)characterRecord == null)
				{
					return null;
				}
				uint townId = characterRecord.TownId;
				Cn115AsrahanPreChannel cn115AsrahanPreChannel2 = asrahanPre?.Channel;
				if (cn115AsrahanPreChannel2 == null || !cn115AsrahanPreChannel2.Contains(townId) || cn115AsrahanPreChannel2.Matches(c))
				{
					Cn115BlackPurgatoryChannel cn115BlackPurgatoryChannel2 = blackPurgatory?.Channel;
					if (cn115BlackPurgatoryChannel2 == null || !cn115BlackPurgatoryChannel2.Contains(townId) || cn115BlackPurgatoryChannel2.Matches(c))
					{
						Cn115OculusChannel cn115OculusChannel2 = oculus?.Channel;
						if ((cn115OculusChannel2 == null || !cn115OculusChannel2.Contains(townId) || cn115OculusChannel2.Matches(c)) && (specialTown == null || !specialTown.Contains(townId) || specialTown.Room(c)?.Town == townId))
						{
							return characterRecord;
						}
					}
				}
				return Cn115SpecialChannelTown.OrdinaryArrival(characterRecord);
			}
			string StormWeek(DateTimeOffset time)
			{
				return stormOptions.Week(time, config.Game.Bootstrap.Fatigue);
			}
			TayberrsRunStore.Period TayberrsPeriod(DateTimeOffset now)
			{
				return new TayberrsRunStore.Period(oculusFatigue.Day(now), specialChannels.Week(now, TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes), TimeSpan.FromHours(config.Game.Bootstrap.Fatigue.ResetHour), tayberrsRules.ResetDay));
			}
		}
		catch
		{
			void SafeStartupDispose(string tag, IAsyncDisposable? resource)
			{
				if (resource == null)
				{
					return;
				}
				try
				{
					resource.DisposeAsync().AsTask().GetAwaiter()
						.GetResult();
				}
				catch (Exception exCleanup)
				{
					log.Write(LogLevel.Warn, tag, $"Startup cleanup: {exCleanup.Message}");
				}
			}
			try
			{
				raidModules.DisposeAsync().AsTask().GetAwaiter()
					.GetResult();
			}
			catch (Exception value3)
			{
				log.Write(LogLevel.Warn, "RAID_MODULES", $"Startup cleanup: {value3}");
			}
			SafeStartupDispose("LEGIONS", legions);
			SafeStartupDispose("RAID_PREPARATION", raidPreparation);
			SafeStartupDispose("TOTAL_WAR", totalWar);
			SafeStartupDispose("MEISTER", meister);
			SafeStartupDispose("CASTLE", castle);
			SafeStartupDispose("OCULUS", oculus);
			SafeStartupDispose("BLACK_PURGATORY", blackPurgatory);
			SafeStartupDispose("TAYBERRS", tayberrs);
			SafeStartupDispose("RUBY_CURSE", rubyCurse);
			SafeStartupDispose("ASSAULT", assault);
			SafeStartupDispose("WATCHER", watcher);
			SafeStartupDispose("ASRAHAN_PRE", asrahanPre);
			SafeStartupDispose("ARBITRATOR", arbitrator);
			SafeStartupDispose("ASRAHAN_LIBRARY", asrahanLibrary);
			SafeStartupDispose("ASRAHAN_SCRIPTORIUM", asrahanScriptorium);
			SafeStartupDispose("SPIRIT_HEAVEN", spiritHeaven);
			SafeStartupDispose("GRIEF", grief);
			SafeStartupDispose("GRAVE", grave);
			SafeStartupDispose("ORIGIN", origin);
			SafeStartupDispose("DAZZLEMENT", dazzlement);
			SafeStartupDispose("INFLORESCENCE", inflorescence);
			SafeStartupDispose("STORM", storm);
			SafeStartupDispose("CONQUEST115", conquest115);
			foreach (Cn115SeonPreparation item33 in seon)
			{
				SafeStartupDispose("SEON", item33);
			}
			live?.Dispose();
			log.Dispose();
			throw;
		}
		PvfLegacyRaidScene ArbitratorTemplate(int maze, byte difficulty)
		{
			return arbitratorScenes?.Build(live.GetArbitrator(), maze, difficulty) ?? throw new InvalidOperationException("Arbitrator scenes are not attached");
		}
		PvfLegacyRaidScene AsrahanLibraryTemplate(int maze, byte difficulty)
		{
			if (maze != 0 || difficulty != live.GetAsrahanLibrary().Difficulty)
			{
				throw new InvalidDataException("Unsupported Library scene selection");
			}
			return asrahanLibraryScenes?.Build(live.GetAsrahanLibrary()) ?? throw new InvalidOperationException("Library scene is not attached");
		}
		PvfLegacyRaidScene AsrahanPreTemplate(AsrahanPrePlan plan)
		{
			string key = JsonSerializer.Serialize(plan.Capture());
			if (!asrahanPreTemplates.TryGetValue(key, out PvfLegacyRaidScene value4))
			{
				return asrahanPreTemplates[key] = asrahanPreScenes?.Build(plan) ?? throw new InvalidOperationException("Asrahan Pre scenes are not attached");
			}
			return value4;
		}
		PvfLegacyRaidScene AsrahanScriptoriumTemplate()
		{
			return asrahanScriptoriumScenes?.Build(live.GetAsrahanScriptorium()) ?? throw new InvalidOperationException("Scriptorium scene is not attached");
		}
		PvfLegacyRaidScene AssaultTemplate(int dungeon)
		{
			return assaultScenes?.Build(live.GetAssault(), dungeon, 0) ?? throw new InvalidOperationException("Assault scenes are not attached");
		}
		PvfLegacyRaidScene BlackPurgatoryTemplate(int mode, int maze)
		{
			if (!blackPurgatoryTemplates.TryGetValue((mode, maze), out PvfLegacyRaidScene value4))
			{
				return blackPurgatoryTemplates[(mode, maze)] = blackPurgatoryScenes?.Build(live.GetBlackPurgatory(), mode, maze) ?? throw new InvalidOperationException("Black Purgatory scenes are not attached");
			}
			return value4;
		}
		PvfCastleProfile CastleScene(byte difficulty, Random random)
		{
			return castleScenes?.Create(difficulty, random) ?? throw new InvalidOperationException("Castle scenes are not attached");
		}
		PvfLegacyRaidScene DazzlementTemplate(int dungeon)
		{
			return dazzlementScenes?.Build(dungeon) ?? throw new InvalidOperationException("Dazzlement scenes are not attached");
		}
		PvfLegacyRaidScene GraveTemplate(int floor, bool bonus)
		{
			return graveScenes?.Build(floor, bonus) ?? throw new InvalidOperationException("Grave scenes are not attached");
		}
		PvfLegacyRaidScene GriefTemplate(int floor)
		{
			return griefScenes?.Build(floor) ?? throw new InvalidOperationException("Grief scenes are not attached");
		}
		PvfLegacyRaidScene InflorescenceTemplate()
		{
			return inflorescenceScenes?.Build(live.GetInflorescence()) ?? throw new InvalidOperationException("Infinite Inflorescence scene is not attached");
		}
		PvfMeisterPhaseProfile[] MeisterPhases(byte difficulty)
		{
			if (meisterScenes == null)
			{
				throw new InvalidOperationException("Laboratory scenes are not attached");
			}
			PvfMeisterAdventure pvfMeisterAdventure = meisterScenes;
			return new PvfMeisterPhaseProfile[2]
			{
				pvfMeisterAdventure.Phase(0, difficulty),
				pvfMeisterAdventure.Phase(1, difficulty)
			};
		}
		PvfOculusTemplate OculusTemplate(int mode)
		{
			if (!oculusTemplates.TryGetValue(mode, out PvfOculusTemplate value4))
			{
				return oculusTemplates[mode] = oculusScenes?.Template(live.GetOculus(), mode) ?? throw new InvalidOperationException("Oculus scenes are not attached");
			}
			return value4;
		}
		PvfLegacyRaidScene OriginTemplate(int greed)
		{
			return originScenes?.Build(greed) ?? throw new InvalidOperationException("Tower of Origin scenes are not attached");
		}
		SpiritHeavenScene SpiritHeavenTemplate(uint seed, byte difficulty)
		{
			return spiritHeavenScenes?.Build(seed, difficulty) ?? throw new InvalidOperationException("Spirit Heaven scenes are not attached");
		}
		PvfLegacyRaidScene StormTemplate(int dungeon, int maze)
		{
			return stormScenes?.Build(live.GetStorm(), dungeon, maze) ?? throw new InvalidOperationException("Storm scenes are not attached");
		}
		PvfLegacyRaidScene TayberrsTemplate(int dungeon)
		{
			return tayberrsScenes?.Build(live.GetTayberrs(), dungeon, 0) ?? throw new InvalidOperationException("Tayberrs scenes are not attached");
		}
		PvfLegacyRaidScene WatcherTemplate(int dungeon, int maze)
		{
			return watcherScenes?.Build(live.GetWatcher(), dungeon, maze) ?? throw new InvalidOperationException("Watcher scenes are not attached");
		}
	}

	private static JsonElement PvfFixture(string path)
	{
		if (!PvfAuditFixtures.Installed)
		{
			throw new InvalidOperationException("Exported PVF data is only an audit fixture");
		}
		using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllBytes(path));
		return jsonDocument.RootElement.Clone();
	}

	private static QuestAdventureProfile[] LoadAdventureProfiles(string path)
	{
		return JsonSerializer.Deserialize<QuestAdventureProfile[]>(File.ReadAllText(path), new JsonSerializerOptions
		{
			PropertyNameCaseInsensitive = true
		}) ?? throw new InvalidDataException("Missing adventure profiles: " + path);
	}

	public IReadOnlyList<ListenerDefinition> BuildListeners()
	{
		ChannelConnectionHandler handler = new ChannelConnectionHandler(Log, ChannelDispatcher, Sessions, Config.Diagnostics.DumpRawReads, Config.Channel.BatchRepliesPerRead);
		GmNativeRuntime.PotionDisplayMonitor potionDisplayMonitor = GmNativeRuntime.CreatePotionDisplayMonitor(Config);
		GameConnectionHandler handler2 = new GameConnectionHandler(Log, GameDispatcher, Sessions, Config.Diagnostics.DumpRawReads, Config.Game.FirstPacket == FirstPacketMode.Cn115, potionDisplayMonitor.Bind);
		List<ListenerDefinition> list = new List<ListenerDefinition>
		{
			new ListenerDefinition(Config.ChannelPort, handler, TimeSpan.FromMilliseconds(Config.Channel.WriteGapMs), TimeSpan.FromSeconds(Config.Channel.IdleTimeoutSeconds))
		};
		foreach (int gamePort in Config.GamePorts)
		{
			list.Add(new ListenerDefinition(gamePort, handler2, TimeSpan.FromMilliseconds(Config.Game.WriteGapMs), TimeSpan.FromSeconds(Config.Game.IdleTimeoutSeconds), Config.ResolveGameBindAddress()));
		}
		int num = checked((int)Config.Game.Bootstrap.RelayPort);
		if (num > 0 && num <= 65535 && num != Config.ChannelPort && num != Config.HttpPort && !Config.GamePorts.Contains(num))
		{
			LocalCompanionSocketSink handler3 = new LocalCompanionSocketSink();
			IPAddress iPAddress = Config.ResolveGameBindAddress();
			list.Add(new ListenerDefinition(num, handler3, TimeSpan.Zero, TimeSpan.FromMinutes(10L), iPAddress));
			// An advertised relay behind NAT is not an additional local interface.
			bool NeedSecondBind(IPAddress ip)
			{
				if (ip.Equals(iPAddress) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return false;
				if (iPAddress.Equals(IPAddress.Any)) return false;
				return IPAddress.IsLoopback(ip) || System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
					.Any(n => n.GetIPProperties().UnicastAddresses.Any(a => ip.Equals(a.Address)));
			}
			if (IPAddress.TryParse(Config.Game.Bootstrap.RelayAddress?.Trim(), out IPAddress address) && NeedSecondBind(address))
			{
				list.Add(new ListenerDefinition(num, handler3, TimeSpan.Zero, TimeSpan.FromMinutes(10L), address));
			}
		}
		return list;
	}

	private static byte[] LoadScript(ServerConfig config, ServerLog log, PvfStringTable? strings = null)
	{
		string text = config.ResolvePath(config.Channel.ScriptPath);
		if (File.Exists(text))
		{
			string text2 = File.ReadAllText(text, Encoding.UTF8).Replace("\r\n", "\n");
			if (strings != null)
			{
				text2 = ChannelScriptLocalization.Resolve(text2, strings.Find);
			}
			log.Write(LogLevel.Info, "BOOT", "频道脚本来自 " + text);
			return ChannelScriptText.Encode(text2);
		}
		log.Write(LogLevel.Warn, "BOOT", "频道脚本文件不存在 " + text + "，使用内置最小脚本（US 110 形状，DOF 115 台改 很可能不认）");
		List<string> list = new List<string>();
		foreach (ServerEntryConfig server in config.Servers)
		{
			list.Add($"[server] {server.ServerId}");
			foreach (ChannelEntryConfig channel in server.Channels)
			{
				list.Add(string.Concat($"{channel.ChannelNo,5} `{server.DisplayName}` 22 `[bel_myre_duchy]`", string.Concat(Enumerable.Repeat("  0.0", 11)), " ``"));
			}
			list.Add("[/server]");
			list.Add(string.Empty);
		}
		return ChannelScriptText.Encode(string.Join('\n', list) + "\n");
	}

	private static byte[]? LoadKeyBlob(ServerConfig config, ServerLog log)
	{
		string text = config.ResolvePath(config.Game.KeyBlobPath);
		if (!File.Exists(text))
		{
			return null;
		}
		byte[] array = File.ReadAllBytes(text);
		if (array.Length == 334)
		{
			return array;
		}
		log.Write(LogLevel.Warn, "BOOT", $"密钥材料 {text} 长度 {array.Length} 不是 {334}，忽略");
		return null;
	}

	private static byte[]? LoadHexPacket(ServerConfig config, ServerLog log)
	{
		if (config.Game.FirstPacket != FirstPacketMode.HexFile)
		{
			return null;
		}
		string text = config.ResolvePath(config.Game.FirstPacketHexFile);
		if (File.Exists(text))
		{
			return Hex.Parse(File.ReadAllText(text));
		}
		log.Write(LogLevel.Warn, "BOOT", "首包十六进制文件不存在 " + text);
		return null;
	}

	public async ValueTask DisposeAsync()
	{
		_scriptBridge?.Dispose();
		_peerRelay?.Dispose();
		async Task SafeDisposeAsync(string tag, IAsyncDisposable? resource)
		{
			if (resource == null)
			{
				return;
			}
			try
			{
				await resource.DisposeAsync();
			}
			catch (Exception exDispose)
			{
				Log.Write(LogLevel.Warn, tag, "Shutdown cleanup: " + exDispose.Message);
			}
		}
		await SafeDisposeAsync("LEGIONS", Legions);
		await SafeDisposeAsync("RAIDS", Raids);
		Exception raidModuleError = null;
		try
		{
			await RaidModules.DisposeAsync();
		}
		catch (Exception ex)
		{
			raidModuleError = ex;
		}
		await SafeDisposeAsync("TOTAL_WAR", TotalWar);
		await SafeDisposeAsync("MEISTER", Meister);
		await SafeDisposeAsync("CASTLE", Castle);
		await SafeDisposeAsync("OCULUS", Oculus);
		await SafeDisposeAsync("BLACK_PURGATORY", BlackPurgatory);
		await SafeDisposeAsync("TAYBERRS", Tayberrs);
		await SafeDisposeAsync("RUBY_CURSE", RubyCurse);
		await SafeDisposeAsync("ASSAULT", Assault);
		await SafeDisposeAsync("WATCHER", Watcher);
		await SafeDisposeAsync("ASRAHAN_PRE", AsrahanPre);
		await SafeDisposeAsync("CONQUEST115", Conquest115);
		await SafeDisposeAsync("STORM", Storm);
		await SafeDisposeAsync("ARBITRATOR", Arbitrator);
		await SafeDisposeAsync("ASRAHAN_LIBRARY", AsrahanLibrary);
		await SafeDisposeAsync("ASRAHAN_SCRIPTORIUM", AsrahanScriptorium);
		await SafeDisposeAsync("SPIRIT_HEAVEN", SpiritHeaven);
		await SafeDisposeAsync("GRIEF", Grief);
		await SafeDisposeAsync("GRAVE", Grave);
		await SafeDisposeAsync("ORIGIN", Origin);
		await SafeDisposeAsync("INFLORESCENCE", Inflorescence);
		await SafeDisposeAsync("DAZZLEMENT", Dazzlement);
		foreach (Cn115SeonPreparation item in Seon)
		{
			await SafeDisposeAsync("SEON", item);
		}
		Content?.Dispose();
		Log.Dispose();
		if (raidModuleError != null)
		{
			ExceptionDispatchInfo.Capture(raidModuleError).Throw();
		}
	}
}
