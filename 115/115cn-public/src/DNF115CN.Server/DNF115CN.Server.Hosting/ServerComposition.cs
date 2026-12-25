using System;
using System.Buffers.Binary;
using System.Collections.Generic;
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

	public Cn115Mail? Mail { get; private set; }

	public Cn115GmDropRules? GmDrops { get; private set; }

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

	public Cn115GmConsole? Console { get; private set; }

	public Cn115GmAdministration? Administration { get; private set; }

	public int SchemaVersion { get; private set; }

	public PvfGameContent? Content { get; private set; }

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
		string text = config.ResolveAdvertiseAddress().ToString();
		ServerLog log = new ServerLog(config.ResolvePath(config.Diagnostics.LogDirectory), config.Diagnostics.DumpMaxBytes, config.Diagnostics.CaptureWire, config.ClientProfile);
		PvfGameContent live = null;
		Cn115LegionPreparation legions = null;
		Cn115RaidPreparation raidPreparation = null;
		Cn115RaidModuleRegistry raidModules = new Cn115RaidModuleRegistry(Array.Empty<ICn115RaidModule>());
		Cn115TotalWarPreparation totalWar = null;
		Cn115MeisterPreparation meister = null;
		Cn115CastlePreparation castle = null;
		Cn115OculusPreparation oculus = null;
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
			GameServices services2 = new GameServices(channelCatalog, config.BuildGameOptions(text, LoadKeyBlob(config, log), LoadHexPacket(config, log)), log);
			SqliteCharacterStore characters = new SqliteCharacterStore(database);
			PvfContentStore content = ((!config.Game.Bootstrap.EquipmentEnabled) ? null : (live?.Items ?? new PvfContentStore(config.ResolvePath(config.Game.Bootstrap.EquipmentContentPath))));
			bool flag = config.Game.Bootstrap.ItemRuntimeEnabled || config.Game.Bootstrap.ShopPurchaseEnabled;
			PvfContentStore pvfContentStore = ((!flag) ? null : (live?.Items ?? new PvfContentStore(config.ResolvePath(config.Game.Bootstrap.ShopStackablePath))));
			Cn115CashShopCatalog cn115CashShopCatalog = (flag ? new Cn115CashShopCatalog(live?.Shop ?? PvfFixture(config.ResolvePath(config.Game.Bootstrap.ShopCatalogPath))) : null);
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
				PvfAvatarAbilityCatalog? avatarAbilities = cn115CashShopCatalog?.AvatarAbilities;
				string text2 = ((live != null) ? "" : config.Game.Bootstrap.FameCatalogPath);
				obj = new Cn115Inventory(store, content2, bootstrap, avatarAbilities, cn115Premiums, pvfContentStore, (text2 != null) ? new PvfFameCatalog(live?.Fame ?? PvfFixture(config.ResolvePath(text2))) : null);
			}
			Cn115Inventory inventory = (Cn115Inventory)obj;
			Cn115RosterUnlocks rosterUnlocks = ((live == null) ? null : new Cn115RosterUnlocks(characters, live.GetPvfSpecialChannels()));
			if (inventory != null)
			{
				inventory.RosterUnlocks = rosterUnlocks;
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
			if (inventory != null && live != null)
			{
				inventory.WeiyangOdds = new PvfWeiyangOddCatalog(live.Weiyang.GetProperty("scripts").GetProperty("etc/gcontents/200618_miangdevilpalace/odddata.etc").GetProperty("tokens"));
			}
			Cn115ShopInventory cn115ShopInventory = ((flag && inventory != null) ? new Cn115ShopInventory(pvfContentStore, inventory, config.Game.Bootstrap) : null);
			if (devilContracts != null)
			{
				devilContracts.Delivery = cn115ShopInventory;
			}
			Cn115Storage cn115Storage = ((inventory != null && cn115ShopInventory != null) ? new Cn115Storage(new SqliteStorageStore(database, config.Game.Bootstrap.SelectionStorageCapacity), inventory, cn115ShopInventory, config.Game.Bootstrap, (live != null) ? new PvfStorageRules(live) : null) : null);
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
			})
			{
				IsNormal105 = (uint id) =>
				{
					PvfGameContent pvfGameContent = live;
					string value2;
					return pvfGameContent != null && pvfGameContent.Documents.Index("dungeon").TryGetValue((int)id, out value2) && PvfGmDropCatalog.IsNormal105(value2);
				}
			};
			Lazy<PvfGmDungeonCatalog> gmDungeonCatalog = ((live == null) ? null : new Lazy<PvfGmDungeonCatalog>(() => new PvfGmDungeonCatalog(live)));
			Lazy<Cn115GmDungeonRules> gmDungeonRules = ((gmDungeonCatalog == null) ? null : new Lazy<Cn115GmDungeonRules>(() => new Cn115GmDungeonRules(database.DatabasePath + ".dungeon-rules.json", gmDungeonCatalog.Value)));
			Cn115GmDungeonUsage gmUsage = ((gmDungeonRules == null) ? null : new Cn115GmDungeonUsage(new SqliteDungeonUsageStore(database), (uint dungeon) => File.Exists(database.DatabasePath + ".dungeon-rules.json") ? gmDungeonRules.Value.UsagePolicy(dungeon, (string message) =>
			{
				log.Write(LogLevel.Warn, "GM", message);
			}) : new GmDungeonUsagePolicy(), live.GetDungeonPotions().Items));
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
						goto IL_0dbe;
					}
				}
				array2 = Array.Empty<QuestAdventureProfile>();
			}
			goto IL_0dbe;
			IL_0e2c:
			QuestAdventureProfile[] array4;
			QuestAdventureProfile[] array3 = (QuestAdventureProfile[])array4;
			QuestAdventureProfile[] array5;
			HashSet<ushort> hashSet = (from quest in Cn115QuestEvidence.Entries.Select((Cn115QuestEvidence.Entry entry) => entry.Id).Concat(array.Select((QuestAdventureProfile profile) => profile.Quest)).Concat(array5.Select((QuestAdventureProfile profile) => profile.Quest))
				where quest != 0
				select quest).ToHashSet();
			HashSet<uint> hashSet2 = (from profile in array.Concat(array5).Concat(array3)
				select profile.Id).ToHashSet();
			PvfQuestChain pvfQuestChain;
			Cn115Progression progression;
			Cn115QuestRuntime runtime;
			Cn115Odyssey odyssey;
			Cn115BootstrapFlow bootstrap2;
			List<IGameMessageHandler> handlers;
			Cn115PartyDungeon? partyDungeon = null;
			SemaphoreSlim operationGate;
			Cn115Mail mail;
			Cn115Skills skills;
			Cn115OrdinaryCards ordinaryCards;
			Cn115GmQuickRoom gmQuickRoom;
			Cn115ArbitratorQualifications cn115ArbitratorQualifications;
			Cn115RaidRecruitment raidRecruitment;
			Cn115PartyCreateHandler partyCreate;
			Cn115PartyInvitations invitations;
			Cn115RandomBoxes cn115RandomBoxes;
			Cn115ContentRewards lotteryRewards;
			Cn115Activities activities;
			Cn115ActivityEvents activityEvents;
			Cn115SpecEvents cn115SpecEvents;
			Cn115PassEvents passes;
			Cn115EpicGrowthSimulator simulator;
			Cn115BoostUpTraining training;
			Cn115Fatigue oculusFatigue;
			PvfSpecialChannelCatalog specialChannels;
			PvfTayberrsCatalog tayberrsRules;
			Cn115StackableMovement stacks;
			PvfSkinCatalog pvfSkinCatalog;
			Cn115Skins cn115Skins;
			Cn115RosterBackgrounds cn115RosterBackgrounds;
			Cn115ShopInventory delivery;
			Cn115RubyCursePackages rubyPackages;
			Cn115AsrahanPreOptions asrahanOptions;
			Cn115StormOptions stormOptions;
			PvfAmplificationCatalog amplification;
			Cn115SkinSlots cn115SkinSlots;
			List<IGameMessageHandler> list2;
			SqliteCharacterStore characters3;
			Cn115AvatarChanges avatars;
			Cn115Inventory inventory3;
			Cn115BootstrapOptions bootstrap4;
			ServerLog log2;
			object travel;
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
				pvfQuestChain = ((config.Game.Bootstrap.QuestAdventureEnabled && content != null) ? new PvfQuestChain(content, pvfSkillCatalog, hashSet, hashSet2, cn115ShopInventory, new PvfTownQuestContext(live?.TownQuestContext ?? PvfFixture(config.ResolvePath(config.Game.Bootstrap.TownQuestContextPath))), live?.AirshipTravel) : null);
				progression = (config.Game.Bootstrap.ProgressionEnabled ? new Cn115Progression(characters, config.Game.Bootstrap, log, pvfQuestChain) : null);
				if (progression != null)
				{
					progression.Inventory = inventory;
				}
				if (progression != null && content != null)
				{
					progression.StoryRewards = new PvfQuestRewards(content);
				}
				runtime = ((pvfQuestChain != null) ? new Cn115QuestRuntime(characters, pvfQuestChain, inventory)
				{
					DevilContracts = devilContracts
				} : null);
				ChannelScriptCatalog odysseyChannels = ((live != null || config.Game.Bootstrap.Enabled) ? new ChannelScriptCatalog(ChannelScriptText.Decode(channelCatalog.ScriptPlaintext)) : null);
				odyssey = ((live != null && inventory != null && cn115ShopInventory != null && pvfQuestChain != null && progression != null) ? new Cn115Odyssey(new PvfOdysseyCatalog(live), new SqliteOdysseyStore(database), new SqliteInventoryStore(database), inventory, cn115ShopInventory, new PvfQuestRewards(content), live.Source.Fingerprint, pvfSkillCatalog, pvfQuestChain)
				{
					ChannelType = (GameConnectionState c) => odysseyChannels.Find(c.Cn115ServerNo, c.Cn115ChannelNo)?.Type,
					AccountEntryOpaquePrefix = config.Game.Bootstrap.OdysseyAccountEntryOpaquePrefix
				} : null);
				if (odyssey != null)
				{
					pvfQuestChain.Odyssey = odyssey.Catalog;
				}
				bootstrap2 = (config.Game.Bootstrap.Enabled ? new Cn115BootstrapFlow(config.Game.Bootstrap, characters, inventory)
				{
					Odyssey = odyssey,
					Channels = odysseyChannels,
					RosterUnlocks = rosterUnlocks,
					Fatigue = new Cn115Fatigue(new SqliteFatigueStore(database), config.Game.Bootstrap.Fatigue)
					{
						GmDrops = cn115GmDropRules,
						Premiums = cn115Premiums,
						BlackDiamond = blackDiamond
					}
				} : null);
				handlers = new List<IGameMessageHandler>();
				if (config.Game.Bootstrap.GapProtocolEnabled)
				{
					foreach (IGameMessageHandler gapHandler in Cn115GapReplyHandler.CreateAll(log))
					{
						handlers.Add(gapHandler);
					}
				}
				if (config.Game.FirstPacket == FirstPacketMode.Cn115 && inventory != null && live != null)
				{
					PvfWeiyangCatalog catalog = new PvfWeiyangCatalog(live.Weiyang);
					SqliteInventoryStore store2 = new SqliteInventoryStore(database);
					Cn115WeiyangCraftOptions cn115WeiyangCraftOptions = Cn115WeiyangCraftOptions.Load(config.ResolvePath(config.WeiyangCraftPath));
					Cn115WeiyangCraftDecisions decisions = (cn115WeiyangCraftOptions.Enabled ? new Cn115WeiyangApproximateCraft(inventory, catalog, cn115WeiyangCraftOptions).Create() : null);
					Cn115WeiyangCraftRequests service = new Cn115WeiyangCraftRequests(new Cn115WeiyangCraft(live.Items, new PvfWeiyangCompoundCostCatalog(catalog), inventory, store2), store2, inventory, catalog, new PvfWeiyangCompoundOutcomeCatalog(catalog), new PvfWeiyangFusionCatalog(catalog), new PvfWeiyangRewardCatalog(catalog), new Cn115WeiyangInstances(inventory, inventory.WeiyangOdds), decisions);
					ushort[] array6 = new ushort[4] { 1784, 1785, 1823, 1824 };
					foreach (ushort op in array6)
					{
						handlers.Add(new Cn115WeiyangCraftHandler(op, characters, service, inventory, store2, log, 105)
						{
							Storage = cn115Storage
						});
					}
				}
				operationGate = new SemaphoreSlim(1, 1);
				mail = null;
				skills = null;
				ordinaryCards = null;
				gmQuickRoom = null;
				cn115ArbitratorQualifications = null;
				Cn115PartyDirectory parties = new Cn115PartyDirectory();
				partyDungeon = new Cn115PartyDungeon(parties);
				Cn115RaidDirectory cn115RaidDirectory = new Cn115RaidDirectory();
				raidRecruitment = null;
				partyCreate = null;
				invitations = null;
				cn115RandomBoxes = null;
				lotteryRewards = null;
				activities = null;
				activityEvents = null;
				cn115SpecEvents = null;
				passes = null;
				simulator = null;
				training = null;
				if (live != null && inventory != null && cn115ShopInventory != null && pvfQuestChain != null && array3.Any((QuestAdventureProfile p) => p.IsBoostUpTraining))
				{
					PvfBoostUpTrainingModeCatalog pvfBoostUpTrainingModeCatalog = live.BoostUpTrainingMode(array3);
					Cn115ContentRewards rewards = new Cn115ContentRewards(inventory, cn115ShopInventory, live.GetContentRewardRecipe, live.GetPvfRewardOptions(), live.GetPvfEquipmentOptions(), live.GetPvfOptionSystems(), config.Game.Bootstrap.ShopEquipmentQuality)
					{
						ExpandCarrier = live.GetContentRewardPools().Expand,
						CarrierPools = live.GetContentRewardPools()
					};
					training = new Cn115BoostUpTraining(new SqliteBoostUpTrainingStore(database), new SqliteInventoryStore(database), characters, inventory, cn115ShopInventory, rewards, pvfBoostUpTrainingModeCatalog)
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
						OdysseyGrowth = odyssey?.Catalog,
						Options = config.Game.Bootstrap,
						Log = log,
						MinimumExperience = (byte level) => new PvfQuestRewards(content).MinimumExperience(level)
					};
					inventory.TrainingRestrictions = training.Restrictions;
					if (bootstrap2 != null)
					{
						bootstrap2.Training = training;
					}
					handlers.Add(new Cn115BoostUpTrainingHandler(2334, training, log));
					handlers.Add(new Cn115BoostUpTrainingHandler(1811, training, log));
					handlers.Add(new Cn115BoostUpTrainingHandler(2300, training, log));
				}
				if (config.Game.FirstPacket == FirstPacketMode.Cn115)
				{
					handlers.Add(new PlatformHandshakeHandler(config.Game.Cn115PlatformAckValue));
					handlers.Add(new GameHandshakeHandler(config.Game.Cn115PlatformAckValue));
					handlers.Add(new Cn115LoginHandler(accountService, LocalLoginSecret.LoadOrCreate(), log, null, bootstrap2));
					Cn115ExitGameHandler cn115ExitGameHandler = new Cn115ExitGameHandler(config.Game.Bootstrap, log);
					handlers.Add(cn115ExitGameHandler);
					handlers.Add(new Cn115ExitSummaryHandler(config.Game.Bootstrap, log));
					handlers.Add(new Cn115TutorialFlagHandler(characters, log));
					if (bootstrap2 != null)
					{
						if (inventory != null)
						{
							partyCreate = new Cn115PartyCreateHandler(parties, characters, inventory, config.Game.Bootstrap.PartyWire, log);
							partyCreate.IsOtherGroup = cn115RaidDirectory.Contains;
							partyCreate.PeerRelay = new Cn115PeerRelay(config.ResolveGameBindAddress(), config.Game.Bootstrap.PartyWire.PeerRelayFirstPort, config.Game.Bootstrap.PartyWire.PeerRelayPortCount, log);
							partyCreate.PeerAddress = IPAddress.Parse(text).GetAddressBytes();
							partyCreate.MemberFatigue = config.Game.Bootstrap.Fatigue.DailyLimit;
							handlers.Add(partyCreate);
							partyDungeon.Leave = partyCreate.LeaveAsync;
							partyCreate.PeerLinks = new Cn115PartyLinkHandler(parties, log);
							handlers.Add(partyCreate.PeerLinks);
							invitations = new Cn115PartyInvitations(parties, partyCreate, characters, inventory, new SqliteInventoryStore(database), config.Game.Bootstrap.PartyWire, log);
							invitations.IsOtherGroup = cn115RaidDirectory.Contains;
							partyCreate.Departed = invitations.Forget;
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
									EntryItems = pvfContentStore,
									GmDrops = cn115GmDropRules,
									Modules = raidModules,
									LegacyRaids = dictionary
								};
								invitations.OtherMode = raidRecruitment.HandleAsync;
								ushort[] array7 = new ushort[7] { 650, 656, 657, 661, 825, 1353, 814 };
								foreach (ushort opcode in array7)
								{
									handlers.Add(new Cn115RaidRecruitmentHandler(opcode, raidRecruitment));
								}
								PvfLegionCatalog legionCatalog = live.GetPvfLegions();
								SqliteSpecialDungeonStore sqliteSpecialDungeonStore = new SqliteSpecialDungeonStore(database);
								SqliteInventoryStore sqliteInventoryStore = new SqliteInventoryStore(database);
								PvfModernRaidCatalog pvfModernRaids = live.GetPvfModernRaids();
								ModernRaidRunStore runs = new ModernRaidRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, pvfModernRaids)
								{
									GmDrops = cn115GmDropRules
								};
								Cn115RaidAdmission cn115RaidAdmission = new Cn115RaidAdmission(cn115RaidDirectory, pvfModernRaids, live.GetPvfSpecialChannels(), runs, sqliteInventoryStore, characters, inventory, pvfContentStore)
								{
									ResetClock = legionCatalog.Definitions["Dimension Cloister"].Rotation.LocalBaseTime.TimeOfDay
								};
								LegacyRaidRunStore runs2 = new LegacyRaidRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, (int id) => raidRecruitment.LegacyRaids[id])
								{
									GmDrops = cn115GmDropRules
								};
								Cn115LegacyRaidAdmission admission = new Cn115LegacyRaidAdmission(cn115RaidDirectory, raidRecruitment.LegacyRaids, live.GetPvfSpecialChannels(), runs2, sqliteInventoryStore, characters, pvfContentStore)
								{
									ResetClock = cn115RaidAdmission.ResetClock,
									FiendWarSinglePlayerEnabled = config.Game.Bootstrap.FiendWarSinglePlayerEnabled,
									SirocoSinglePlayerEnabled = config.Game.Bootstrap.SirocoSinglePlayerEnabled,
									OzmaSinglePlayerEnabled = config.Game.Bootstrap.OzmaSinglePlayerEnabled
								};
								Cn115LegacyRaidPreparation cn115LegacyRaidPreparation = new Cn115LegacyRaidPreparation(cn115RaidDirectory, raidRecruitment.LegacyRaids, runs2, admission, projection, log)
								{
									OperationGate = operationGate,
									PotionRules = live.GetDungeonPotions()
								};
								handlers.Add(new Cn115LegacyRaidStartHandler(cn115LegacyRaidPreparation));
								handlers.Add(new Cn115FiendWarBossHandler(cn115LegacyRaidPreparation, 1546));
								handlers.Add(new Cn115FiendWarBossHandler(cn115LegacyRaidPreparation, 1562));
								handlers.Add(new Cn115OzmaSanityHandler(cn115LegacyRaidPreparation, 1899));
								handlers.Add(new Cn115OzmaSanityHandler(cn115LegacyRaidPreparation, 1901));
								raidPreparation = new Cn115RaidPreparation(cn115RaidDirectory, pvfModernRaids, runs, cn115RaidAdmission, projection, log)
								{
									OperationGate = operationGate,
									PotionRules = live.GetDungeonPotions(),
									Legacy = cn115LegacyRaidPreparation,
									NabelPartyWire = config.Game.Bootstrap.PartyWire,
									InaePartyWire = config.Game.Bootstrap.PartyWire,
									MistPartyWire = config.Game.Bootstrap.PartyWire
								};
								partyCreate.RaidPartyCreate = async (GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct) =>
								{
									bool flag2 = await raidPreparation.HandleMistPartyAsync(connection, frame, ct);
									if (!flag2)
									{
										flag2 = await raidPreparation.HandleInaePartyAsync(connection, frame, ct);
									}
									bool flag3 = flag2;
									if (!flag3)
									{
										flag3 = await raidPreparation.HandleNabelPartyAsync(connection, frame, ct);
									}
									return flag3;
								};
								raidRecruitment.Modern = raidPreparation;
								handlers.Add(new Cn115RaidMapOrderHandler(cn115LegacyRaidPreparation, raidPreparation));
								handlers.Add(new Cn115RaidPreparationHandler(raidPreparation));
								raidRecruitment.Legacy = cn115LegacyRaidPreparation;
								handlers.Add(new Cn115RaidMovieHandler(raidPreparation));
								handlers.Add(new Cn115RaidBidHandler(raidPreparation));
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
									ResetClock = legionCatalog.Definitions["Dimension Cloister"].Rotation.LocalBaseTime.TimeOfDay
								};
								partyCreate.LegionCounters = legions.PartyCounters;
								PvfTotalWarCatalog totalWar2 = live.GetTotalWar();
								totalWar = new Cn115TotalWarPreparation(parties, new TotalWarRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, totalWar2)
								{
									GmDrops = cn115GmDropRules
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
								handlers.Add(new Cn115LegionLeaveHandler(legions, new Cn115PartyLeaveHandler(partyCreate, new Cn115TotalWarLeaveHandler(totalWar))));
								handlers.Add(new Cn115LegionPreparationHandler(1646, legions, totalWar));
								PvfMeisterCatalog meister2 = live.GetMeister();
								meister = new Cn115MeisterPreparation(parties, new MeisterRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, meister2, MeisterPhases)
								{
									GmDrops = cn115GmDropRules
								}, sqliteSpecialDungeonStore, meister2, MeisterPhases, characters, sqliteInventoryStore, inventory, pvfContentStore, new Cn115Fatigue(new SqliteFatigueStore(database), config.Game.Bootstrap.Fatigue)
								{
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
								ushort[] array8 = new ushort[4] { 13, 1736, 1987, 1991 };
								foreach (ushort op2 in array8)
								{
									IGameMessageHandler gameMessageHandler = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == op2);
									if (gameMessageHandler != null)
									{
										handlers.Remove(gameMessageHandler);
									}
									handlers.Add(new Cn115MeisterHandler(op2, meister, gameMessageHandler));
								}
								PvfCastleCatalog destroyedCastle = live.GetDestroyedCastle();
								castle = new Cn115CastlePreparation(parties, new CastleRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, destroyedCastle)
								{
									GmDrops = cn115GmDropRules
								}, sqliteSpecialDungeonStore, destroyedCastle, CastleScene, characters, sqliteInventoryStore, inventory, pvfContentStore, new Cn115Fatigue(new SqliteFatigueStore(database), config.Game.Bootstrap.Fatigue)
								{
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
								ushort[] array9 = new ushort[6] { 13, 1736, 1646, 2008, 2009, 2010 };
								foreach (ushort op3 in array9)
								{
									IGameMessageHandler gameMessageHandler2 = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == op3);
									if (gameMessageHandler2 != null)
									{
										handlers.Remove(gameMessageHandler2);
									}
									handlers.Add(new Cn115CastleHandler(op3, castle, gameMessageHandler2));
								}
								PvfSeonCatalog[] array10 = new PvfSeonCatalog[3]
								{
									new PvfSeonCatalog(live.GetWhiteCloud()),
									new PvfSeonCatalog(live.GetSolidaris()),
									new PvfSeonCatalog(live.GetNoblesseDusk())
								};
								foreach (PvfSeonCatalog seonRules in array10)
								{
									Cn115SeonPreparation item = new Cn115SeonPreparation(parties, new SeonRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, seonRules)
									{
										GmDrops = cn115GmDropRules
									}, sqliteSpecialDungeonStore, seonRules, (byte difficulty, Random random) =>
									{
										if (seonScenes == null)
										{
											throw new InvalidOperationException("Seon scenes are not attached");
										}
										PvfSeonAdventure pvfSeonAdventure = seonScenes;
										PvfSeonProfile result = ((seonRules.Dusk == null) ? ((seonRules.WhiteCloud == null) ? pvfSeonAdventure.Solidaris(difficulty, random) : pvfSeonAdventure.WhiteCloud(difficulty, random)) : pvfSeonAdventure.Dusk(difficulty, random));
										return result;
									}, characters, sqliteInventoryStore, inventory, pvfContentStore, new Cn115Fatigue(new SqliteFatigueStore(database), config.Game.Bootstrap.Fatigue)
									{
										GmDrops = cn115GmDropRules,
										Premiums = cn115Premiums,
										BlackDiamond = blackDiamond
									}, log)
									{
										OperationGate = operationGate,
										PublishParty = partyCreate.PublishAsync,
										NeverExpire = config.Game.Bootstrap.LocalPermanentItems,
										StartFailureCode = config.Game.Bootstrap.SeonStartFailureCode
									};
									seon.Add(item);
								}
								ushort[] array11 = new ushort[8] { 13, 1736, 1646, 2130, 2131, 2132, 2133, 2084 };
								foreach (ushort op4 in array11)
								{
									IGameMessageHandler gameMessageHandler3 = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == op4);
									if (gameMessageHandler3 != null)
									{
										handlers.Remove(gameMessageHandler3);
									}
									handlers.Add(new Cn115SeonHandler(op4, seon, gameMessageHandler3));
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
								handlers.Add(new Cn115LegionPreparationHandler(2294, legions));
								handlers.Add(new Cn115LegionPreparationHandler(2355, legions));
								handlers.Add(new Cn115LegionPreparationHandler(2356, legions));
								PvfOculusCatalog oculus2 = live.GetOculus();
								oculusFatigue = new Cn115Fatigue(new SqliteFatigueStore(database), config.Game.Bootstrap.Fatigue)
								{
									GmDrops = cn115GmDropRules,
									Premiums = cn115Premiums,
									BlackDiamond = blackDiamond
								};
								specialChannels = live.GetPvfSpecialChannels();
								Cn115SingleDungeonBindings bindings = new Cn115SingleDungeonBindings(live.GetSingleDungeons(), new SqliteSpecialDungeonBindings(database), TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes), TimeSpan.FromHours(config.Game.Bootstrap.Fatigue.ResetHour))
								{
									GmDrops = cn115GmDropRules,
									ActiveBindings = (long account, DateTimeOffset now) => raidPreparation?.ActiveInaeBindings(account, now) ?? Array.Empty<(int, long)>()
								};
								tayberrsRules = live.GetTayberrs();
								TayberrsRunStore runs3 = new TayberrsRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, tayberrsRules, TayberrsTemplate, config.Game.Bootstrap.TayberrsDisconnectSeconds)
								{
									Bindings = bindings,
									GmDrops = cn115GmDropRules
								};
								tayberrs = new Cn115TayberrsPreparation(parties, runs3, sqliteSpecialDungeonStore, tayberrsRules, TayberrsTemplate, characters, sqliteInventoryStore, inventory, new Cn115TayberrsAdmission(tayberrsRules, live.GetTayberrsGates(), characters, sqliteInventoryStore, content, inventory.Fame, oculusFatigue, runs3, TayberrsPeriod, config.Game.Bootstrap.LocalPermanentItems), oculusFatigue, config.Game.Bootstrap.TayberrsDisconnectSeconds, log)
								{
									OperationGate = operationGate,
									PublishParty = partyCreate.PublishAsync
								};
								PvfAssaultCatalog assault2 = live.GetAssault();
								AssaultRunStore runs4 = new AssaultRunStore(sqliteSpecialDungeonStore, sqliteInventoryStore, assault2, AssaultTemplate, config.Game.Bootstrap.AssaultDisconnectSeconds, AssaultPeriod)
								{
									GmDrops = cn115GmDropRules
								};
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
									TimeItemSource = (uint num28) => live.Items.FindStackable(num28),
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
								ushort[] array12 = new ushort[4] { 13, 1736, 1646, 1737 };
								foreach (ushort op5 in array12)
								{
									IGameMessageHandler gameMessageHandler4 = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == op5);
									if (gameMessageHandler4 != null)
									{
										handlers.Remove(gameMessageHandler4);
									}
									handlers.Add(new Cn115OculusHandler(op5, oculus, gameMessageHandler4));
								}
								ushort[] array13 = new ushort[6] { 13, 1736, 1646, 1852, 1853, 1854 };
								foreach (ushort op6 in array13)
								{
									IGameMessageHandler gameMessageHandler5 = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == op6);
									if (gameMessageHandler5 != null)
									{
										handlers.Remove(gameMessageHandler5);
									}
									handlers.Add(new Cn115BlackPurgatoryHandler(op6, blackPurgatory, gameMessageHandler5));
								}
							}
						}
						cn115ExitGameHandler.BeforeExit = ((legions == null) ? null : new Func<GameConnectionState, ushort, CancellationToken, Task>(legions.ExitGameAsync));
						handlers.Add(new Cn115ReturnSelectionHandler(config.Game.Bootstrap, log)
						{
							BeforeReturnSelection = ((legions == null) ? null : new Func<GameConnectionState, ushort, CancellationToken, Task>(legions.ReturnToSelectionAsync))
						});
						handlers.Add(new Cn115RosterRequestHandler(bootstrap2));
						handlers.Add(new Cn115CharacterOrderHandler(characters, bootstrap2.Capacity, log));
						stacks = null;
						pvfSkinCatalog = ((live != null) ? new PvfSkinCatalog(live.SkinStorage) : null);
						cn115Skins = ((pvfSkinCatalog != null && inventory != null && pvfContentStore != null) ? new Cn115Skins(pvfSkinCatalog, new SqliteSkinStore(database), new SqliteInventoryStore(database), pvfContentStore, inventory, config.Game.Bootstrap) : null);
						if (cn115Skins != null)
						{
							handlers.Add(new Cn115SkinSelectionHandler(characters, cn115Skins, log));
						}
						cn115RosterBackgrounds = ((live != null && inventory != null && pvfContentStore != null) ? new Cn115RosterBackgrounds(new PvfRosterBackgroundCatalog(live.Documents.Tokens("etc/selectcharacterver2/selectcharacterver2.etc")), new SqliteRosterBackgroundStore(database), new SqliteInventoryStore(database), pvfContentStore, inventory, config.Game.Bootstrap, log) : null);
						if (cn115RosterBackgrounds != null)
						{
							bootstrap2.RosterBackgrounds = cn115RosterBackgrounds;
							handlers.Add(new Cn115RosterBackgroundHandler(cn115RosterBackgrounds, log));
						}
						if (flag)
						{
							if (inventory == null)
							{
								throw new InvalidDataException("Item runtime requires the owned inventory service");
							}
							handlers.Add(new Cn115SkillMaterialHandler(characters, new SqliteInventoryStore(database), log, new Cn115ItemDiscard(new SqliteInventoryStore(database), inventory, new Cn115ShopInventory(pvfContentStore, inventory, config.Game.Bootstrap)), inventory));
							handlers.Add(new Cn115EquipmentAwakeningHandler(characters, new Cn115EquipmentAwakening(new SqliteInventoryStore(database), new SqliteAccountMaterialStore(database), content, pvfContentStore, config.Game.Bootstrap), inventory, log));
							inventory.MagicSeals = ((live != null) ? new PvfMagicSealCatalog(live) : new PvfMagicSealCatalog(config.ResolvePath(config.Game.Bootstrap.MagicSealCatalogPath)));
							handlers.Add(new Cn115MagicSealHandler(characters, new Cn115MagicSeal(new SqliteInventoryStore(database), inventory.MagicSeals), inventory, log));
							delivery = cn115ShopInventory ?? throw new InvalidDataException("Item runtime requires the delivery planner");
							rubyPackages = null;
							if (live != null)
							{
								PvfOptionSystemsCatalog pvfOptionSystems = live.GetPvfOptionSystems();
								watcherGauge = new Cn115WatcherGauge(live.GetWatcher(), new SqliteWatcherGaugeStore(database), new SqliteInventoryStore(database), characters, (uint id) => live.Items.FindStackable(id), inventory, config.Game.Bootstrap, log);
								arbitratorGauge = new Cn115ArbitratorGauge(live.GetArbitrator(), new SqliteArbitratorProgressStore(database), new SqliteInventoryStore(database), characters, (uint id) => live.Items.FindStackable(id), inventory, config.Game.Bootstrap, log);
								asrahanLibraryGauge = new Cn115AsrahanLibraryGauge(live.GetAsrahanLibrary(), new SqliteAsrahanLibraryProgressStore(database), new SqliteInventoryStore(database), characters, new SqliteSpecialDungeonStore(database), (uint id) => live.Items.FindStackable(id), inventory, config.Game.Bootstrap, log);
								Cn115ContentRewards contentRewards = new Cn115ContentRewards(inventory, delivery, live.GetContentRewardRecipe, live.GetPvfRewardOptions(), live.GetPvfEquipmentOptions(), pvfOptionSystems, config.Game.Bootstrap.ShopEquipmentQuality)
								{
									ExpandCarrier = live.GetContentRewardPools().Expand,
									CarrierPools = live.GetContentRewardPools(),
									GmDrops = cn115GmDropRules,
									DungeonDifficulty = (uint dungeon) => PvfGmDropCatalog.ConfigurationDifficulty(live, dungeon)
								};
								ordinaryCards = new Cn115OrdinaryCards(new PvfOrdinaryCardCatalog(live, cn115GmDropRules), contentRewards, inventory)
								{
									DevilContracts = devilContracts
								};
								lotteryRewards = contentRewards;
								legions?.AttachRewards(contentRewards);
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
								RubyCurseRunStore runs5 = new RubyCurseRunStore(sqliteSpecialDungeonStore2, new SqliteRubyCurseStore(database), sqliteInventoryStore2, rubyCurse2, rubyOptions.ReservedAccountValue)
								{
									GmDrops = cn115GmDropRules
								};
								Cn115Fatigue cn115Fatigue = new Cn115Fatigue(new SqliteFatigueStore(database), config.Game.Bootstrap.Fatigue)
								{
									GmDrops = cn115GmDropRules,
									Premiums = cn115Premiums,
									BlackDiamond = blackDiamond
								};
								PvfDazzlementCatalog dazzlement2 = live.GetDazzlement();
								DazzlementRunStore runs6 = new DazzlementRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, new SqliteDazzlementStore(database), dazzlement2, DazzlementTemplate, config.Game.Bootstrap.Dazzlement.DisconnectSeconds, new SqliteSpecialDungeonBindings(database))
								{
									GmDrops = cn115GmDropRules
								};
								dazzlement = new Cn115DazzlementPreparation(runs6, sqliteSpecialDungeonStore2, dazzlement2, DazzlementTemplate, new Cn115DazzlementAdmission(dazzlement2, live.GetStormGates(), parties, characters), characters, inventory, contentRewards, config.Game.Bootstrap.Dazzlement, log)
								{
									OperationGate = operationGate
								};
								PvfGraveCatalog grave2 = live.GetGrave();
								Cn115GraveOptions grave3 = config.Game.Bootstrap.Grave;
								grave3.Validate();
								GraveRunStore runs7 = new GraveRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, new SqliteSpecialDungeonBindings(database), grave2, grave3, GraveTemplate)
								{
									GmDrops = cn115GmDropRules
								};
								grave = new Cn115GravePreparation(runs7, sqliteSpecialDungeonStore2, grave2, GraveTemplate, new Cn115GraveAdmission(grave2, live.GetStormGates(), parties, characters, runs7), characters, inventory, contentRewards, grave3, log)
								{
									OperationGate = operationGate,
									AccountBindings = new Cn115SingleDungeonBindings(live.GetSingleDungeons(), new SqliteSpecialDungeonBindings(database), TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes), TimeSpan.FromHours(config.Game.Bootstrap.Fatigue.ResetHour))
								};
								PvfOriginCatalog origin2 = live.GetOrigin();
								OriginRunStore runs8 = new OriginRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, origin2, OriginTemplate, config.Game.Bootstrap.OriginDisconnectSeconds);
								origin = new Cn115OriginPreparation(runs8, sqliteSpecialDungeonStore2, origin2, OriginTemplate, new Cn115OriginAdmission(origin2, live.GetStormGates(), parties, characters, inventory, runs8), characters, inventory, contentRewards, config.Game.Bootstrap.OriginDisconnectSeconds, log)
								{
									OperationGate = operationGate
								};
								PvfInflorescenceCatalog inflorescence2 = live.GetInflorescence();
								int inflorescenceDisconnectSeconds = config.Game.Bootstrap.InflorescenceDisconnectSeconds;
								InflorescenceRunStore runs9 = new InflorescenceRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, inflorescence2, inflorescenceDisconnectSeconds)
								{
									GmDrops = cn115GmDropRules
								};
								inflorescence = new Cn115InflorescencePreparation(runs9, sqliteSpecialDungeonStore2, inflorescence2, InflorescenceTemplate, new Cn115InflorescenceAdmission(inflorescence2, live.GetStormGates(), parties, characters, sqliteInventoryStore2, content, inventory, cn115Fatigue, runs9, config.Game.Bootstrap.LocalPermanentItems), characters, inventory, cn115Fatigue, contentRewards, inflorescenceDisconnectSeconds, log)
								{
									OperationGate = operationGate
								};
								PvfGriefCatalog grief2 = live.GetGrief();
								GriefRunStore runs10 = new GriefRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, grief2, GriefTemplate, config.Game.Bootstrap.GriefDisconnectSeconds, cn115Fatigue.Day)
								{
									GmDrops = cn115GmDropRules
								};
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
								ArbitratorRunStore runs12 = new ArbitratorRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, arbitrator2, ArbitratorTemplate, arbitrator3.DisconnectSeconds)
								{
									GmDrops = cn115GmDropRules,
									Qualifications = cn115ArbitratorQualifications
								};
								Cn115ArbitratorRewards cn115ArbitratorRewards = new Cn115ArbitratorRewards(arbitrator2, live.GetArbitratorRewards(), contentRewards, progress, arbitrator3, inventory, live.GetPvfEquipmentOptions(), pvfOptionSystems, live.GetContentRewardRecipe)
								{
									GmDrops = cn115GmDropRules
								};
								arbitrator = new Cn115ArbitratorPreparation(parties, runs12, sqliteSpecialDungeonStore2, arbitrator2, ArbitratorTemplate, characters, sqliteInventoryStore2, inventory, new Cn115ArbitratorAdmission(arbitrator2, live.GetStormGates(), characters, sqliteInventoryStore2, progress, content, inventory, cn115Fatigue, config.Game.Bootstrap.LocalPermanentItems, cn115ArbitratorQualifications)
								{
									GmDrops = cn115GmDropRules
								}, cn115Fatigue, cn115ArbitratorRewards.Prepare, arbitratorGauge, arbitrator3.DisconnectSeconds, log)
								{
									OperationGate = operationGate,
									PublishParty = partyCreate.PublishAsync
								};
								PvfAsrahanLibraryCatalog asrahanLibrary2 = live.GetAsrahanLibrary();
								Cn115AsrahanLibraryOptions asrahanLibrary3 = config.Game.Bootstrap.AsrahanLibrary;
								asrahanLibrary3.Validate();
								SqliteAsrahanLibraryProgressStore progress2 = new SqliteAsrahanLibraryProgressStore(database);
								AsrahanLibraryRunStore runs13 = new AsrahanLibraryRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, asrahanLibrary2, AsrahanLibraryTemplate, asrahanLibrary3.DisconnectSeconds)
								{
									GmDrops = cn115GmDropRules
								};
								Cn115AsrahanLibraryRewards cn115AsrahanLibraryRewards = new Cn115AsrahanLibraryRewards(asrahanLibrary2, live.GetAsrahanLibraryRewards(), contentRewards, progress2, asrahanLibrary3, inventory, live.GetPvfEquipmentOptions(), pvfOptionSystems)
								{
									GmDrops = cn115GmDropRules
								};
								asrahanLibrary = new Cn115AsrahanLibraryPreparation(parties, runs13, sqliteSpecialDungeonStore2, asrahanLibrary2, AsrahanLibraryTemplate, characters, sqliteInventoryStore2, inventory, new Cn115AsrahanLibraryAdmission(asrahanLibrary2, live.GetStormGates(), characters, sqliteInventoryStore2, progress2, content, inventory, cn115Fatigue, config.Game.Bootstrap.LocalPermanentItems)
								{
									GmDrops = cn115GmDropRules
								}, cn115Fatigue, cn115AsrahanLibraryRewards.Prepare, asrahanLibraryGauge, asrahanLibrary3.DisconnectSeconds, log)
								{
									OperationGate = operationGate,
									PublishParty = partyCreate.PublishAsync
								};
								PvfAsrahanScriptoriumCatalog asrahanScriptorium2 = live.GetAsrahanScriptorium();
								Cn115AsrahanScriptoriumOptions asrahanScriptorium3 = config.Game.Bootstrap.AsrahanScriptorium;
								asrahanScriptorium3.Validate();
								AsrahanScriptoriumRunStore runs14 = new AsrahanScriptoriumRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, asrahanScriptorium2, asrahanScriptorium3)
								{
									GmDrops = cn115GmDropRules
								};
								unchecked
								{
									asrahanScriptorium = new Cn115AsrahanScriptoriumPreparation(runs14, sqliteSpecialDungeonStore2, asrahanScriptorium2, AsrahanScriptoriumTemplate, new Cn115AsrahanScriptoriumAdmission(asrahanScriptorium2, live.GetStormGates(), parties, characters, sqliteInventoryStore2, content, inventory, cn115Fatigue, runs14, asrahanScriptorium3, config.Game.Bootstrap.LocalPermanentItems), characters, inventory, cn115Fatigue, contentRewards, new Cn115AsrahanScriptoriumRewards(asrahanScriptorium2, live.GetSpecialGroundDrops((uint)asrahanScriptorium2.Dungeon), contentRewards, live.IsContentGroundRecipe), asrahanScriptorium3, log)
									{
										OperationGate = operationGate
									};
									ushort[] array14 = new ushort[2] { 2200, 2201 };
									foreach (ushort opcode2 in array14)
									{
										handlers.Add(new Cn115AsrahanScriptoriumHandler(opcode2, asrahanScriptorium));
									}
									PvfAsrahanPreCatalog asrahanRules = live.GetAsrahanPre();
									asrahanOptions = config.Game.Bootstrap.AsrahanPre;
									asrahanOptions.Validate();
									AsrahanPreRunStore runs15 = new AsrahanPreRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, asrahanRules, AsrahanPreTemplate, AsrahanWeek)
									{
										GmDrops = cn115GmDropRules
									};
									asrahanPre = new Cn115AsrahanPrePreparation(parties, runs15, sqliteSpecialDungeonStore2, asrahanRules, AsrahanPreTemplate, characters, sqliteInventoryStore2, inventory, new Cn115AsrahanPreChannel(new ChannelScriptCatalog(ChannelScriptText.Decode(channelCatalog.ScriptPlaintext)), live.GetPvfSpecialChannels(), asrahanRules, characters, inventory), contentRewards, AsrahanWeek, (int mode, string week) => asrahanOptions.Plan(asrahanRules, mode, week, Random.Shared), asrahanOptions.Growth(), asrahanOptions.VoteSeconds, log)
									{
										OperationGate = operationGate,
										PublishParty = partyCreate.PublishAsync,
										PotionRules = live.GetDungeonPotions()
									};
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
									ushort[] array15 = new ushort[6] { 13, 1736, 1992, 2145, 2146, 2147 };
									foreach (ushort op7 in array15)
									{
										IGameMessageHandler gameMessageHandler6 = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == op7);
										if (gameMessageHandler6 != null)
										{
											handlers.Remove(gameMessageHandler6);
										}
										handlers.Add(new Cn115AsrahanPreHandler(op7, asrahanPre, gameMessageHandler6));
									}
									PvfStormCatalog storm2 = live.GetStorm();
									stormOptions = config.Game.Bootstrap.Storm;
									stormOptions.Validate();
									StormRunStore runs16 = new StormRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, storm2, StormTemplate, stormOptions.DisconnectSeconds, StormWeek)
									{
										GmDrops = cn115GmDropRules
									};
									storm = new Cn115StormPreparation(parties, runs16, sqliteSpecialDungeonStore2, storm2, StormTemplate, characters, sqliteInventoryStore2, inventory, new Cn115StormAdmission(storm2, live.GetStormGates(), characters, sqliteInventoryStore2, new SqliteSpecialDungeonBindings(database), content, inventory, cn115Fatigue, runs16, StormWeek, config.Game.Bootstrap.LocalPermanentItems), cn115Fatigue, StormWeek, stormOptions.DisconnectSeconds, log)
									{
										OperationGate = operationGate,
										Rewards = contentRewards,
										PublishParty = partyCreate.PublishAsync
									};
									foreach (PvfStormCatalog.Variant value3 in storm2.Variants.Values)
									{
										storm.AttachGroundRewards(live.GetSpecialGroundDrops((uint)value3.Dungeon, value3.Weekly ? "dgn_normal" : "dgn_hell"), contentRewards, live.IsContentGroundRecipe, live.GetContentRewardRecipe);
									}
									PvfWatcherCatalog watcher3 = live.GetWatcher();
									config.Game.Bootstrap.WatcherRandom.Validate();
									watcher = new Cn115WatcherPreparation(new WatcherRunStore(sqliteSpecialDungeonStore2, sqliteInventoryStore2, watcher3, WatcherTemplate, config.Game.Bootstrap.WatcherDisconnectSeconds)
									{
										GmDrops = cn115GmDropRules
									}, sqliteSpecialDungeonStore2, watcher3, WatcherTemplate, new Cn115WatcherAdmission(watcher3, live.GetWatcherGates(), parties, characters, sqliteInventoryStore2, new SqliteWatcherGaugeStore(database), content, cn115Fatigue, config.Game.Bootstrap.LocalPermanentItems)
									{
										GmDrops = cn115GmDropRules
									}, characters, sqliteInventoryStore2, new SqliteWatcherGaugeStore(database), inventory, watcherGauge, config.Game.Bootstrap.WatcherDisconnectSeconds, log)
									{
										OperationGate = operationGate,
										LocalRandom = config.Game.Bootstrap.WatcherRandom,
										GmDrops = cn115GmDropRules,
										Rewards = new Cn115WatcherRewards(watcher3, live.GetWatcherRewards(), inventory)
									};
									rubyCurse = new Cn115RubyCursePreparation(runs5, sqliteSpecialDungeonStore2, rubyCurse2, (int dungeon, uint seed) => rubyScenes?.Build(dungeon, seed) ?? throw new InvalidOperationException("Ruby scenes are not attached"), new Cn115RubyCurseAdmission(rubyCurse2, live.GetRubyCurseGates(), parties, characters, sqliteInventoryStore2, cn115Fatigue), characters, sqliteInventoryStore2, inventory, new Cn115RubyCurseAwards(sqliteInventoryStore2, contentRewards), new Cn115RubyCurseProjection(rubyCurse2, Convert.FromHexString(rubyOptions.ReservedCharacterHex)), (DateTimeOffset now) => live.GetPvfSpecialChannels().Week(now, TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes), TimeSpan.FromHours(config.Game.Bootstrap.Fatigue.ResetHour), rubyOptions.LocalResetDay), log)
									{
										OperationGate = operationGate,
										FailureCode = rubyOptions.FailureCode,
										LocalRandom = rubyOptions.LocalRandom
									};
									ushort[] array16 = new ushort[2] { 1720, 1876 };
									foreach (ushort opcode3 in array16)
									{
										handlers.Add(new Cn115RubyCurseHandler(opcode3, rubyCurse));
									}
									if (blackPurgatory != null)
									{
										foreach (PvfBlackPurgatoryCatalog.Mode item2 in live.GetBlackPurgatory().Modes.Values.Where((PvfBlackPurgatoryCatalog.Mode m) => live.HasSpecialGroundDrops((uint)m.Dungeon)))
										{
											blackPurgatory.AttachGroundRewards(live.GetSpecialGroundDrops((uint)item2.Dungeon), contentRewards, live.IsContentGroundRecipe, live.GetContentRewardRecipe);
										}
									}
									if (oculus != null)
									{
										foreach (PvfOculusCatalog.Mode item3 in live.GetOculus().Modes.Values.Where((PvfOculusCatalog.Mode m) => live.HasSpecialGroundDrops((uint)m.Dungeon)))
										{
											oculus.AttachGroundRewards(live.GetSpecialGroundDrops((uint)item3.Dungeon), contentRewards, live.IsContentGroundRecipe, live.GetContentRewardRecipe);
										}
									}
								}
								meister?.AttachGroundRewards(live.GetSpecialGroundDrops((uint)live.GetMeister().Phases[1].Dungeon), contentRewards, live.IsContentGroundRecipe, live.GetContentRewardRecipe);
								castle?.AttachGroundRewards(live.GetSpecialGroundDrops((uint)live.GetDestroyedCastle().Dungeon), contentRewards, live.IsContentGroundRecipe, live.GetContentRewardRecipe);
								foreach (Cn115SeonPreparation item4 in seon)
								{
									item4.AttachRewards(contentRewards);
									item4.AttachGroundRewards(live.GetSpecialGroundDrops(item4.Dungeon), contentRewards, live.IsContentGroundRecipe, live.GetContentRewardRecipe);
								}
								raidPreparation?.AttachRewards(live.GetPvfRaidRewards(), new SqliteInventoryStore(database), contentRewards);
								raidPreparation?.Legacy?.AttachRewards(new SqliteInventoryStore(database), contentRewards);
								raidPreparation?.Legacy?.AttachGroundRewards(characters, inventory, (uint dungeon) => (!live.HasSpecialGroundDrops(dungeon)) ? null : new Cn115SpecialGroundRewards(live.GetSpecialGroundDrops(dungeon), contentRewards, live.IsContentGroundRecipe, live.GetContentRewardRecipe));
								raidPreparation?.AttachAuction(live.GetPvfRaidRewards(), live.GetPvfRaidAuctionRules(), new SqliteInventoryStore(database), contentRewards);
								raidPreparation?.Legacy?.AttachAuction(live.GetPvfRaidAuctionRules(), new SqliteInventoryStore(database), contentRewards);
								inventory.OptionSystems = pvfOptionSystems;
								inventory.OptionCollection = new Cn115OptionCollection(new SqliteInventoryStore(database), inventory, delivery, live.GetPvfEquipmentOptions(), pvfOptionSystems.Collection);
								Cn115OptionSystems service2 = new Cn115OptionSystems(new SqliteInventoryStore(database), pvfContentStore, inventory, live.GetPvfEquipmentOptions(), pvfOptionSystems, null, config.Game.Bootstrap);
								Cn115EquipmentFusion fusion = new Cn115EquipmentFusion(new SqliteInventoryStore(database), inventory, delivery)
								{
									MaterialCatalog = pvfContentStore,
									FusionCosts = config.Game.Bootstrap.OptionFusionCosts,
									SeparationCosts = config.Game.Bootstrap.OptionSeparationCosts
								};
								ushort[] array17 = new ushort[7] { 2013, 2014, 2173, 2136, 2137, 1739, 1740 };
								foreach (ushort opCode in array17)
								{
									handlers.Add(new Cn115OptionSystemsHandler(characters, service2, inventory, log, opCode)
									{
										Fusion = fusion,
										FailureCode = config.Game.Bootstrap.OptionSystemFailureCode
									});
								}
							}
							string path = config.ResolvePath(config.Game.Bootstrap.AmplificationCatalogPath);
							amplification = null;
							if (content != null && (live != null || File.Exists(path)))
							{
								amplification = new PvfAmplificationCatalog(live?.Amplification ?? PvfFixture(path));
								Cn115EquipmentEnhancements service3 = new Cn115EquipmentEnhancements(new SqliteInventoryStore(database), content, pvfContentStore, amplification, config.Game.Bootstrap)
								{
									TrainingRestrictions = inventory.TrainingRestrictions
								};
								handlers.Add(new Cn115EquipmentEnhancementHandler(characters, service3, inventory, log, 272));
								handlers.Add(new Cn115EquipmentEnhancementHandler(characters, service3, inventory, log, 205));
							}
							if (live != null && cn115ShopInventory != null)
							{
								handlers.Add(new Cn115EquipmentUpgradeHandler(characters, new Cn115EquipmentUpgrade(new SqliteInventoryStore(database), inventory, cn115ShopInventory, config.Game.Bootstrap, new PvfEquipmentUpgradeCatalog(live.Source.Read), live.GetPvfOptionSystems()), inventory, log));
							}
							List<IGameMessageHandler> list = handlers;
							SqliteCharacterStore characters2 = characters;
							SqliteInventoryStore store3 = new SqliteInventoryStore(database);
							PvfContentStore equipment = content;
							PvfContentStore stackables = pvfContentStore;
							Cn115Inventory inventory2 = inventory;
							Cn115BootstrapOptions bootstrap3 = config.Game.Bootstrap;
							PvfPortableAmplification? portable;
							if (live != null)
							{
								portable = new PvfPortableAmplification(live.Amplification);
							}
							else
							{
								portable = (File.Exists(path) ? new PvfPortableAmplification(path) : null);
							}
							list.Add(new Cn115UpgradeTicketHandler(characters2, new Cn115UpgradeTickets(store3, equipment, stackables, inventory2, bootstrap3, null, portable, null, (live != null) ? new PvfPortableReinforcement(live.Reinforcement) : null, (live != null) ? new PvfPaidUpgrade(live.Reinforcement, live.Amplification) : null), inventory, config.Game.Bootstrap, log));
							if (live != null)
							{
								handlers.Add(new Cn115ForgingHandler(characters, new Cn115Forging(new SqliteInventoryStore(database), content, pvfContentStore, inventory, new PvfForgingCatalog(live.Forging)), inventory, config.Game.Bootstrap, log));
							}
							if (asrahanPre != null && live != null)
							{
								asrahanPre.RecoveryItems = new Cn115AsrahanRecovery(live.GetAsrahanPre(), new SqliteSpecialDungeonStore(database), new SqliteInventoryStore(database), (uint num28) => live.Items.FindStackable(num28), inventory, config.Game.Bootstrap, (DateTimeOffset at) => config.Game.Bootstrap.AsrahanPre.Week(at, config.Game.Bootstrap.Fatigue), asrahanPre.ReconcileAsync, log);
							}
							cn115SkinSlots = new Cn115SkinSlots(characters, new SqliteInventoryStore(database), pvfContentStore, inventory, config.Game.Bootstrap, log);
							handlers.Add(new Cn115SkinSlotHandler(characters, cn115SkinSlots, log));
							string text4 = ((live != null) ? "" : config.Game.Bootstrap.AvatarChangeCatalogPath);
							if (text4 != null)
							{
								list2 = handlers;
								characters3 = characters;
								avatars = new Cn115AvatarChanges(new SqliteInventoryStore(database), content, pvfContentStore, inventory, new PvfAvatarChangeCatalog(live?.AvatarChange ?? PvfFixture(config.ResolvePath(text4)), content));
								inventory3 = inventory;
								bootstrap4 = config.Game.Bootstrap;
								log2 = log;
								if (progression != null)
								{
									PvfQuestTravel pvfQuestTravel = pvfQuestChain?.Travel;
									if ((object)pvfQuestTravel != null)
									{
										travel = new Cn115QuestTravel(new SqliteInventoryStore(database), characters, inventory, cn115ShopInventory, progression, pvfQuestTravel, config.Game.Bootstrap, log);
										goto IL_74a2;
									}
								}
								travel = null;
								goto IL_74a2;
							}
							goto IL_7633;
						}
						goto IL_91f6;
					}
				}
				goto IL_c95d;
			}
			IL_74a2:
			list2.Add(new Cn115EtcItemHandler(characters3, avatars, inventory3, bootstrap4, log2, (Cn115QuestTravel?)travel)
			{
				Training = training,
				Skins = cn115Skins,
				RosterBackgrounds = cn115RosterBackgrounds,
				SkinSlots = cn115SkinSlots,
				FatigueRecovery = new Cn115FatigueRecovery(new Cn115Fatigue(new SqliteFatigueStore(database), config.Game.Bootstrap.Fatigue)
				{
					GmDrops = cn115GmDropRules,
					Premiums = cn115Premiums,
					BlackDiamond = blackDiamond
				}, new SqliteInventoryStore(database), pvfContentStore, inventory, config.Game.Bootstrap, log),
				Oculus = oculus,
				WatcherGauge = watcherGauge,
				ArbitratorGauge = arbitratorGauge,
				AsrahanLibraryGauge = asrahanLibraryGauge,
				AsrahanRecovery = asrahanPre?.RecoveryItems,
				CustomOptions = new Cn115CustomOptionCubes(new SqliteInventoryStore(database), pvfContentStore, inventory, PvfEquipmentOptions.Default)
			});
			goto IL_7633;
			IL_c95d:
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
					catch (Exception ex) when ((ex is IOException || ex is InvalidDataException) ? true : false)
					{
						log.Write(LogLevel.Warn, "BOOT", "客户端串表不可用，GM 显示名回退为脚本引用：" + ex.Message);
					}
				}
			}
			if (pvfStringTable != null)
			{
				log.Write(LogLevel.Info, "BOOT", $"客户端串表 {pvfStringTable.Tables} 张、{pvfStringTable.Entries} 条");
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
					catch (Exception ex2) when ((ex2 is IOException || ex2 is InvalidDataException) ? true : false)
					{
						log.Write(LogLevel.Warn, "BOOT", "物品索引不可用，GM 分类浏览关闭：" + ex2.Message);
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
				catch (Exception ex3) when ((ex3 is IOException || ex3 is InvalidDataException) ? true : false)
				{
					log.Write(LogLevel.Warn, "BOOT", "图标包不可用，GM 只显示文字：" + ex3.Message);
				}
			}
			if (npkIconPack != null)
			{
				log.Write(LogLevel.Info, "BOOT", $"客户端图标表 {npkIconPack.Sheets} 张");
			}
			Cn115GmConsole cn115GmConsole = new Cn115GmConsole(new SqliteGmConsoleStore(database), new SqliteInventoryStore(database), characters, inventory, content, pvfContentStore, pvfStringTable, pvfItemIndex, cn115ShopInventory, npkIconPack);
			Cn115GmAdministration administration = new Cn115GmAdministration(characters, new SqliteInventoryStore(database), new SqliteCashShopStore(database), (content != null) ? new PvfQuestRewards(content) : null, pvfQuestChain, log)
			{
				Operations = new SqliteGmStore(database),
				SkillCatalog = pvfSkillCatalog,
				Content = content,
				Bootstrap = config.Game.Bootstrap,
				Strings = pvfStringTable,
				Storage = cn115Storage,
				StorageNames = cn115GmConsole.Names,
				SkillPreferences = new SqliteSkillStore(database),
				Skills = skills,
				BlackDiamond = blackDiamond
			};
			if (raidModuleFactories.Count != raidModules.RaidIds.Count)
			{
				throw new InvalidOperationException("Raid modules require the live CN recruitment composition");
			}
			Cn115TownPresence townPresence = (inventory != null) ? new Cn115TownPresence(characters, inventory, config.Game.Bootstrap, log) : null;
			Cn115TutorialSkip tutorialSkip = (progression != null && Environment.GetEnvironmentVariable("DNF115CN_TUTORIAL_SKIP") == "1") ? new Cn115TutorialSkip(progression, characters, log) : null;
			ServerComposition serverComposition = new ServerComposition(config, log, text, database, accountService, channelCatalog, sessions, new ChannelDispatcher(services), new GameDispatcher(services2, raidModules.WrapHandlers(handlers))
			{
				GmUsage = gmUsage,
				OperationGate = operationGate,
				UnknownReconcileInterval = TimeSpan.FromMilliseconds(100L),
				BeforeDispatch = async (GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct) =>
				{
					if (inventory != null)
					{
						Cn115Fatigue cn115Fatigue2 = bootstrap2?.Fatigue;
						if (cn115Fatigue2 != null)
						{
							await blackDiamond.ObserveAsync(connection, characters, inventory, cn115Fatigue2, ct).ConfigureAwait(continueOnCapturedContext: false);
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
					activityEvents?.Tick(connection);
					await raidModules.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
				},
				EveryFrame = async (GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct) =>
				{
					if (tutorialSkip != null)
					{
						await tutorialSkip.ObserveAsync(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (townPresence != null)
					{
						await townPresence.ObserveAsync(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (partyDungeon != null)
					{
						await partyDungeon.ObserveAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
				},
				AfterDispatch = async (GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct) =>
				{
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
							long valueOrDefault = accountId.GetValueOrDefault();
							accountId = connection.Session.SelectedCharacterId;
							if (accountId.HasValue)
							{
								long valueOrDefault2 = accountId.GetValueOrDefault();
								CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
								if ((object)characterRecord != null && (object)training?.State(characterRecord) != null)
								{
									goto IL_02e2;
								}
							}
						}
						await odyssey.ReconcileTownAsync(connection, frame, progression, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					goto IL_02e2;
					IL_02e2:
					gmQuickRoom?.Observe(connection);
					invitations?.Observe(connection);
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
						await legions.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
						await legions.ObserveEligibilityAsync(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (totalWar != null)
					{
						await totalWar.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (meister != null)
					{
						await meister.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (castle != null)
					{
						await castle.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					foreach (Cn115SeonPreparation item5 in seon)
					{
						await item5.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (oculus != null)
					{
						await oculus.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (blackPurgatory != null)
					{
						await blackPurgatory.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (tayberrs != null)
					{
						await tayberrs.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (rubyCurse != null)
					{
						await rubyCurse.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (assault != null)
					{
						await assault.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (watcher != null)
					{
						await watcher.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (arbitrator != null)
					{
						await arbitrator.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (asrahanLibrary != null)
					{
						await asrahanLibrary.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (asrahanScriptorium != null)
					{
						await asrahanScriptorium.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (spiritHeaven != null)
					{
						await spiritHeaven.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (grief != null)
					{
						await grief.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (grave != null)
					{
						await grave.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (origin != null)
					{
						await origin.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (inflorescence != null)
					{
						await inflorescence.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (dazzlement != null)
					{
						await dazzlement.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (asrahanPre != null)
					{
						await asrahanPre.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (storm != null)
					{
						await storm.ReconcileAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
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
				},
				AfterDisconnect = async (GameConnectionState connection) =>
				{
					try
					{
						await raidModules.DisconnectAsync(connection).ConfigureAwait(continueOnCapturedContext: false);
					}
					catch (Exception value2)
					{
						log.Write(LogLevel.Warn, "RAID_MODULES", $"Disconnect cleanup: {value2}");
					}
					training?.Disconnect(connection);
					activityEvents?.Disconnect(connection);
					gmQuickRoom?.Remove(connection);
					if (townPresence != null)
					{
						await townPresence.DisconnectAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					invitations?.Observe(connection);
					if (raidRecruitment != null)
					{
						await raidRecruitment.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (raidPreparation != null)
					{
						await raidPreparation.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (legions != null)
					{
						await legions.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (totalWar != null)
					{
						await totalWar.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (meister != null)
					{
						await meister.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (castle != null)
					{
						await castle.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					foreach (Cn115SeonPreparation item6 in seon)
					{
						await item6.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (oculus != null)
					{
						await oculus.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (blackPurgatory != null)
					{
						await blackPurgatory.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (tayberrs != null)
					{
						await tayberrs.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (rubyCurse != null)
					{
						await rubyCurse.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (assault != null)
					{
						await assault.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (watcher != null)
					{
						await watcher.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (arbitrator != null)
					{
						await arbitrator.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (asrahanLibrary != null)
					{
						await asrahanLibrary.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (asrahanScriptorium != null)
					{
						await asrahanScriptorium.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (spiritHeaven != null)
					{
						await spiritHeaven.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (grief != null)
					{
						await grief.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (grave != null)
					{
						await grave.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (origin != null)
					{
						await origin.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (inflorescence != null)
					{
						await inflorescence.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (dazzlement != null)
					{
						await dazzlement.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (asrahanPre != null)
					{
						await asrahanPre.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (storm != null)
					{
						await storm.ReconcileAsync(connection, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
					if (partyCreate != null)
					{
						await partyCreate.ReconcileAsync(CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					}
				}
			})
			{
				Training = training,
				Mail = mail,
				GmDrops = cn115GmDropRules,
				GmDungeonCatalog = gmDungeonCatalog,
				GmDungeonRules = gmDungeonRules,
				GmDropCatalog = gmDropCatalog,
				Activities = activities,
				SpecEvents = cn115SpecEvents,
				Passes = passes,
				Simulator = simulator,
				GmQuickRoom = gmQuickRoom,
				ArbitratorQualifications = cn115ArbitratorQualifications,
				Legions = legions,
				Raids = raidPreparation,
				TotalWar = totalWar,
				Meister = meister,
				Castle = castle,
				Oculus = oculus,
				WatcherGauge = watcherGauge,
				ArbitratorGauge = arbitratorGauge,
				Watcher = watcher,
				AsrahanPre = asrahanPre,
				AsrahanLibrary = asrahanLibrary,
				AsrahanScriptorium = asrahanScriptorium,
				AsrahanLibraryGauge = asrahanLibraryGauge,
				Storm = storm,
				Arbitrator = arbitrator,
				SpiritHeaven = spiritHeaven,
				Grief = grief,
				Grave = grave,
				Origin = origin,
				Inflorescence = inflorescence,
				Dazzlement = dazzlement,
				BlackPurgatory = blackPurgatory,
				Tayberrs = tayberrs,
				RubyCurse = rubyCurse,
				Assault = assault,
				Seon = seon.ToArray(),
				Console = cn115GmConsole,
				Administration = administration,
				SchemaVersion = num,
				Content = live
			};
			serverComposition.RaidModules = raidModules;
			return serverComposition;
			IL_7633:
			SqliteCharacterStore characters4 = characters;
			SqliteInventoryStore store4 = new SqliteInventoryStore(database);
			Cn115Inventory inventory4 = inventory;
			Cn115BootstrapOptions bootstrap5 = config.Game.Bootstrap;
			string text5 = ((live != null) ? "" : config.Game.Bootstrap.DanjinCatalogPath);
			cn115RandomBoxes = new Cn115RandomBoxes(characters4, store4, inventory4, delivery, bootstrap5, (text5 != null) ? new PvfDanjinCatalog(live?.Danjin ?? PvfFixture(config.ResolvePath(text5))) : null, log, null, cn115CashShopCatalog.Premiums, cn115Premiums)
			{
				LotteryRewards = lotteryRewards
			};
			if (live != null)
			{
				handlers.Add(new Cn115DiamondVendingHandler(characters, new SqliteInventoryStore(database), inventory, delivery, config.Game.Bootstrap, new PvfDiamondVendingCatalog(live), blackDiamond, cn115CashShopCatalog.Premiums, cn115Premiums, log));
				PvfStringTable activityStrings = new PvfStringTable(live.Documents);
				Lazy<PvfActivityCatalog?> activityCatalog = new Lazy<PvfActivityCatalog>(() =>
				{
					try
					{
						return live.Activities(activityStrings);
					}
					catch (Exception ex4)
					{
						log.Write(LogLevel.Warn, "GM", "PVF 活动目录不可用，只下发默认活动：" + ex4.Message);
						return (PvfActivityCatalog?)null;
					}
				});
				ushort[] second = Cn115SpecialChannelEvents.Build(channelCatalog, live.GetPvfSpecialChannels(), live.GetPvfLegions());
				activities = new Cn115Activities(database.DatabasePath, cn115RandomBoxes.DefaultEvents.Concat(second).Concat(Cn115WeiyangRuntime.TownEvents(live)), () => activityCatalog.Value, null, config.Game.Bootstrap.RandomBoxEventColor);
				cn115RandomBoxes.Activities = activities;
				Task.Run(() => activityCatalog.Value);
				Lazy<PvfActivityEventScripts?> activityScripts = new Lazy<PvfActivityEventScripts>(() =>
				{
					try
					{
						return live.ActivityEventScripts(activityStrings);
					}
					catch (Exception ex4)
					{
						log.Write(LogLevel.Warn, "ACTIVITY", "PVF 活动脚本不可用，活动领取不响应：" + ex4.Message);
						return (PvfActivityEventScripts?)null;
					}
				});
				Cn115Activities activeEvents = activities;
				Lazy<PvfSpecEventScripts?> specScripts = new Lazy<PvfSpecEventScripts>(() =>
				{
					try
					{
						return live.SpecEventScripts(activityStrings);
					}
					catch (Exception ex4)
					{
						log.Write(LogLevel.Warn, "ACTIVITY", "PVF 特训任务脚本不可用，任务活动不响应：" + ex4.Message);
						return (PvfSpecEventScripts?)null;
					}
				});
				cn115SpecEvents = new Cn115SpecEvents(new SqliteActivityEventStore(database), Cn115ActivityEvents.Planner(delivery), () => specScripts.Value, () => activeEvents.ActiveIds().ToArray(), config.Game.Bootstrap.Fatigue, log);
				Lazy<PvfPassEvents?> passScripts = new Lazy<PvfPassEvents>(() =>
				{
					try
					{
						return live.PassEvents(activityStrings);
					}
					catch (Exception ex4)
					{
						log.Write(LogLevel.Warn, "ACTIVITY", "PVF 通行券脚本不可用，通行券不响应：" + ex4.Message);
						return (PvfPassEvents?)null;
					}
				});
				SqliteFatigueStore sqliteFatigueStore = new SqliteFatigueStore(database);
				passes = new Cn115PassEvents(new SqliteActivityEventStore(database), Cn115ActivityEvents.Planner(delivery), () => passScripts.Value, () => activeEvents.ActiveIds().ToArray(), config.Game.Bootstrap.Fatigue, log)
				{
					FatigueLedger = sqliteFatigueStore.Find
				};
				handlers.Add(new Cn115PassClaimHandler(passes, characters, log));
				Lazy<PvfEpicGrowthSimulator?> simulatorRules = new Lazy<PvfEpicGrowthSimulator>(() =>
				{
					try
					{
						return live.EpicGrowthSimulator(activityStrings);
					}
					catch (Exception ex4)
					{
						log.Write(LogLevel.Warn, "ACTIVITY", "PVF 星蕴石养成模拟机脚本不可用，模拟机不响应：" + ex4.Message);
						return (PvfEpicGrowthSimulator?)null;
					}
				});
				Cn115SpecEvents bandEvents = cn115SpecEvents;
				simulator = new Cn115EpicGrowthSimulator(new SqliteActivityEventStore(database), Cn115ActivityEvents.Planner(delivery), () => simulatorRules.Value, () => activeEvents.ActiveIds().ToArray(), config.Game.Bootstrap.Fatigue, log)
				{
					FatigueBuffBought = (GameConnectionState connection, CharacterRecord character, CancellationToken ct) => bandEvents.RecordAsync(connection, character, "affected by other event", new int[2] { 2662, 3 }, ct)
				};
				activityEvents = new Cn115ActivityEvents(new SqliteActivityEventStore(database), Cn115ActivityEvents.Planner(delivery), () => activityScripts.Value, () => activeEvents.ActiveIds().ToArray(), characters, config.Game.Bootstrap.Fatigue, log)
				{
					ActivityName = (int id) => activityCatalog.Value?.Find(id)?.Name,
					SpecEvents = cn115SpecEvents,
					Passes = passes,
					Simulator = simulator
				};
				if (training != null)
				{
					Lazy<PvfBoostUpCapsuleRewards?> capsuleRewards = new Lazy<PvfBoostUpCapsuleRewards>(() => live.BoostUpCapsuleRewards(activityStrings));
					training.Capsules = new Cn115BoostUpCapsules(new SqliteActivityEventStore(database), Cn115ActivityEvents.Planner(delivery), () => capsuleRewards.Value, log);
				}
			}
			handlers.Add(new Cn115RandomBoxHandler(cn115RandomBoxes));
			handlers.Add(new Cn115DanjinJarHandler(cn115RandomBoxes));
			handlers.Add(new Cn115NotebookHandler(cn115RandomBoxes, 208));
			handlers.Add(new Cn115NotebookHandler(cn115RandomBoxes, 1122));
			handlers.Add(new Cn115StarEmblemHandler(characters, inventory, new Cn115StarEmblems(new SqliteInventoryStore(database), pvfContentStore, config.Game.Bootstrap), config.Game.Bootstrap, log));
			mail = new Cn115Mail(new SqliteInventoryStore(database), inventory, delivery, content, pvfContentStore, amplification, (live != null) ? new PvfForgingCatalog(live.Forging) : null)
			{
				Weiyang = ((live == null) ? null : new Lazy<Cn115GmWeiyang>(() => new Cn115GmWeiyang(live, inventory, new SqliteInventoryStore(database), Cn115WeiyangLootOptions.Load(config.ResolvePath("weiyang-loot.json")).CompassTailHex)))
			};
			ushort[] array18 = new ushort[2] { 95, 96 };
			foreach (ushort opcode4 in array18)
			{
				handlers.Add(new Cn115MailHandler(opcode4, mail, characters, inventory, log));
			}
			handlers.Add(new Cn115ArmoryCreationHandler(characters, new Cn115ArmoryCreation(new SqliteInventoryStore(database), inventory, delivery, config.Game.Bootstrap), inventory, config.Game.Bootstrap, log)
			{
				Storage = cn115Storage
			});
			PvfSoleEquipmentCatalog soleEquipment = inventory.SoleEquipment;
			if (soleEquipment != null)
			{
				Cn115SoleEquipment service4 = new Cn115SoleEquipment(new SqliteInventoryStore(database), inventory, delivery, config.Game.Bootstrap, soleEquipment);
				ushort[] array19 = new ushort[2] { 2289, 2290 };
				foreach (ushort op8 in array19)
				{
					handlers.Add(new Cn115SoleEquipmentHandler(op8, characters, service4, inventory, config.Game.Bootstrap, log));
				}
			}
			if (live != null)
			{
				if (pvfSkillCatalog != null)
				{
					handlers.Add(new Cn115EquipmentInheritanceHandler(characters, new Cn115EquipmentInheritance(new SqliteInventoryStore(database), content, pvfContentStore, new PvfEquipmentInheritance(live.EquipmentUpgrade, pvfSkillCatalog), inventory), inventory, config.Game.Bootstrap, log));
				}
				Cn115NpcFavor cn115NpcFavor = new Cn115NpcFavor(new SqliteInventoryStore(database), new SqliteNpcFavorStore(database), delivery, new PvfNpcFavorCatalog(live.Source), config.Game.Bootstrap);
				inventory.NpcFavor = cn115NpcFavor;
				PvfEmblemUpgradeCatalog catalog2 = new PvfEmblemUpgradeCatalog(live.Source);
				handlers.Add(new Cn115AvatarDisjointHandler(characters, new Cn115AvatarDisjoint(new SqliteInventoryStore(database), inventory, delivery, new PvfAvatarDisjointCatalog(live)), inventory, log));
				handlers.Add(new Cn115AvatarRecastHandler(characters, new Cn115AvatarRecast(new SqliteInventoryStore(database), inventory, delivery, new PvfAvatarRecastCatalog(live)), inventory, log));
				inventory.AccountCommonItemsEnabled = true;
				inventory.ArtifactAvatars = new Cn115ArtifactAvatars(inventory);
				handlers.Add(new Cn115ArtifactAvatarHandler(characters, inventory, inventory.ArtifactAvatars, log));
				Cn115EmblemUpgrade cn115EmblemUpgrade = new Cn115EmblemUpgrade(new SqliteInventoryStore(database), new SqliteEmblemUpgradeStore(database), delivery, catalog2, config.Game.Bootstrap);
				inventory.EmblemUpgrade = cn115EmblemUpgrade;
				handlers.Add(new Cn115EmblemUpgradeHandler(characters, cn115EmblemUpgrade, inventory, config.Game.Bootstrap, log));
				handlers.Add(new Cn115EmblemDisjointHandler(characters, new Cn115EmblemDisjoint(new SqliteInventoryStore(database), delivery, catalog2, config.Game.Bootstrap), inventory, config.Game.Bootstrap, log));
				Cn115OathSelection cn115OathSelection = new Cn115OathSelection(new SqliteOathSelectionStore(database), new SqliteInventoryStore(database), new PvfOathSelectionCatalog(live.Source), config.Game.Bootstrap);
				inventory.OathSelection = cn115OathSelection;
				handlers.Add(new Cn115OathSelectionHandler(characters, cn115OathSelection, config.Game.Bootstrap, log));
				Cn115KnightShields cn115KnightShields = new Cn115KnightShields(new SqliteInventoryStore(database), characters, inventory, new PvfKnightShieldCatalog(live), config.Game.Bootstrap);
				inventory.KnightShields = cn115KnightShields;
				handlers.Add(new Cn115KnightShieldsHandler(characters, cn115KnightShields, log));
				inventory.Creatures = new Cn115Creatures(new SqliteCreatureStore(database), inventory, new PvfCreatureGrowthCatalog(live.Source), config.Game.Bootstrap);
				log.Write(ProtocolLogLevel.Info, "CREATURE", "Local non-official test rules: ordinary/story clear grants one creature experience per distinct loaded base room; online worn dungeon creature loses 60 satiety/hour, other carried creatures recover 10/hour; feed restores 100 and worn creature auto-feeds at 10 or less. Dedicated content remains separate. Equipping a current PVF egg to slot 26 hatches it using its verified output as a local compatibility rule.");
				handlers.Add(new Cn115NpcFavorHandler(characters, cn115NpcFavor, inventory, config.Game.Bootstrap, log));
				if (cn115Premiums != null)
				{
					Cn115CubeContract cn115CubeContract = new Cn115CubeContract(new SqliteCubeContractStore(database), new SqlitePremiumStore(database), new SqliteInventoryStore(database), new PvfCubeContractCatalog(live.Source), config.Game.Bootstrap);
					inventory.CubeContract = cn115CubeContract;
					cn115Premiums.CubeContract = cn115CubeContract;
					handlers.Add(new Cn115CubeContractHandler(characters, cn115CubeContract, inventory, config.Game.Bootstrap, log));
				}
			}
			handlers.Add(new Cn115PrimerTransformHandler(characters, new Cn115PrimerTransform(new SqliteInventoryStore(database), inventory, delivery, config.Game.Bootstrap), inventory, config.Game.Bootstrap, log)
			{
				Storage = cn115Storage
			});
			handlers.Add(new Cn115ArmoryTransformHandler(characters, new Cn115ArmoryTransform(new SqliteInventoryStore(database), inventory, delivery, config.Game.Bootstrap)
			{
				Training = training
			}, inventory, config.Game.Bootstrap, log)
			{
				Storage = cn115Storage
			});
			string text6 = ((live != null) ? "" : config.Game.Bootstrap.DisjointCatalogPath);
			if (text6 != null)
			{
				handlers.Add(new Cn115DisjointHandler(characters, new SqliteInventoryStore(database), inventory, delivery, content, new Cn115DisjointRules(live?.Disjoint ?? PvfFixture(config.ResolvePath(text6)), config.Game.Bootstrap.DisjointHighGroupAt115), new PvfDisjointNpcCatalog(live?.DisjointNpcs ?? PvfFixture(config.ResolvePath(config.Game.Bootstrap.DisjointNpcCatalogPath))), log, config.Game.Bootstrap.NpcSellPermille, (live == null) ? null : new PvfWeiyangDisjointCatalog(live.Weiyang.GetProperty("scripts").GetProperty("etc/gcontents/200618_miangdevilpalace/miangdevilpalacedisjointdata.etc").GetProperty("tokens")))
				{
					Training = training
				});
			}
			string text7 = ((live != null) ? "" : config.Game.Bootstrap.NpcShopCatalogPath);
			if (text7 != null)
			{
				PvfNpcShopCatalog npcCatalog = new PvfNpcShopCatalog(live?.NpcShop ?? PvfFixture(config.ResolvePath(text7)));
				ushort[] array20 = new ushort[2] { 21, 22 };
				foreach (ushort opcode5 in array20)
				{
					handlers.Add(new Cn115NpcShopHandler(opcode5, characters, new SqliteInventoryStore(database), new SqliteCashShopStore(database), inventory, delivery, content, npcCatalog, log, config.Game.Bootstrap.NpcSellPermille)
					{
						NpcAllowed = (GameConnectionState c, uint npc) =>
						{
							Cn115OculusPreparation cn115OculusPreparation = oculus;
							return (cn115OculusPreparation == null || cn115OculusPreparation.AllowsShop(c, npc)) && (raidRecruitment?.Legacy?.AllowsShop(c, npc, npcCatalog) ?? (!npcCatalog.IsPreyMerchant(npc)));
						},
						PurchaseDay = new Cn115Fatigue(new SqliteFatigueStore(database), config.Game.Bootstrap.Fatigue)
						{
							GmDrops = cn115GmDropRules,
							Premiums = cn115Premiums,
							BlackDiamond = blackDiamond
						}.Day,
						PurchaseWeek = ((live == null) ? null : ((Func<DateTimeOffset, string>)((DateTimeOffset now) => live.GetPvfSpecialChannels().Week(now, TimeSpan.FromMinutes(config.Game.Bootstrap.Fatigue.UtcOffsetMinutes), TimeSpan.FromHours(config.Game.Bootstrap.Fatigue.ResetHour)))))
					});
				}
			}
			stacks = new Cn115StackableMovement(new SqliteInventoryStore(database), delivery, config.Game.Bootstrap);
			if (devilContracts != null)
			{
				handlers.Add(devilContracts);
				handlers.Add(new Cn115DevilRepairHandler(characters, new SqliteInventoryStore(database), inventory, devilContracts, log));
				handlers.Add(new Cn115DevilStaminaHandler(new SqliteInventoryStore(database), devilContracts));
			}
			PvfEmblemListCatalog emblems = ((live == null) ? null : new PvfEmblemListCatalog(live.EmblemLists, pvfSkillCatalog));
			handlers.Add(new Cn115PackageOpenHandler(characters, new SqliteInventoryStore(database), inventory, delivery, log, null, 160, cn115CashShopCatalog.Premiums, cn115Premiums, config.Game.Bootstrap, emblems)
			{
				RubyPackages = rubyPackages,
				TrainingRestrictions = training?.Restrictions
			});
			handlers.Add(new Cn115PackageOpenHandler(characters, new SqliteInventoryStore(database), inventory, delivery, log, null, 510, cn115CashShopCatalog.Premiums, cn115Premiums, config.Game.Bootstrap, emblems));
			handlers.Add(new Cn115StackableUseHandler(characters, new SqliteInventoryStore(database), inventory, delivery, log, null, legions, raidPreparation, totalWar)
			{
				DevilContracts = cn115CashShopCatalog?.DevilContracts
			});
			inventory.Disguises = new Cn115Disguises(inventory);
			handlers.Add(new Cn115DisguiseHandler(211, characters, inventory.Disguises, log));
			handlers.Add(new Cn115DisguiseHandler(212, characters, inventory.Disguises, log));
			handlers.Add(new Cn115CompoundItemHandler(characters, new SqliteInventoryStore(database), inventory, delivery, config.Game.Bootstrap, log));
			goto IL_91f6;
			IL_91f6:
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
					ushort[] array21 = new ushort[2] { 40, 41 };
					foreach (ushort opcode6 in array21)
					{
						handlers.Add(new Cn115CharacterLifeHandler(opcode6, characters, inventory, sqliteCashShopStore, cn115CashShopCatalog, cn115CashBalanceHandler, new SqliteAdventureStore(database), log, (live == null) ? null : new Func<uint, bool?>(live.MapCanRebirth), legions, raidPreparation, totalWar, meister, castle));
					}
				}
				if (config.Game.Bootstrap.ShopPurchaseEnabled)
				{
					handlers.Add(new Cn115ShopPurchaseHandler(cn115CashShopCatalog, cn115ShopInventory, sqliteCashShopStore, characters, inventory, cn115CashBalanceHandler, log, cn115Premiums, cn115Storage, passes));
				}
			}
			handlers.Add(new Cn115NameCheckHandler(characters, config.Game.Bootstrap, log));
			handlers.Add(new Cn115CreateCharacterHandler(characters, config.Game.Bootstrap, bootstrap2, log, pvfSkillCatalog)
			{
				Odyssey = odyssey
			});
			handlers.Add(new Cn115DeleteCharacterHandler(characters, bootstrap2, log));
			Cn115SkillSlots cn115SkillSlots = (config.Game.Bootstrap.TownSkillInfoEnabled ? new Cn115SkillSlots(new SqliteSkillSlotStore(database), config.Game.Bootstrap) : null);
			if (pvfSkillCatalog != null)
			{
				if (cn115SkillSlots == null)
				{
					throw new InvalidDataException("Skill learning requires N19 initialization");
				}
				Cn115Skills cn115Skills = new Cn115Skills(new SqliteSkillStore(database), pvfSkillCatalog, characters, config.Game.Bootstrap, cn115Premiums);
				skills = cn115Skills;
				cn115SkillSlots.Learning = cn115Skills;
				if (inventory != null)
				{
					inventory.Skills = cn115Skills;
					if (live != null)
					{
						Cn115BuffSwap cn115BuffSwap = new Cn115BuffSwap(new SqliteBuffSwapStore(database), new SqliteInventoryStore(database), new SqliteStorageStore(database, config.Game.Bootstrap.SelectionStorageCapacity), inventory, new PvfBuffSwapCatalog(live.Source));
						inventory.BuffSwap = cn115BuffSwap;
						handlers.Add(new Cn115BuffSwapHandler(characters, cn115BuffSwap, log));
					}
					handlers.Add(new Cn115AwakeningHandler(characters, cn115Skills, inventory, log));
				}
				if (progression != null)
				{
					progression.Skills = cn115Skills;
				}
				ushort[] array22 = new ushort[3] { 29, 483, 2179 };
				foreach (ushort opcode7 in array22)
				{
					handlers.Add(new Cn115SkillLearningHandler(opcode7, characters, cn115Skills, config.Game.Bootstrap, log));
				}
				ushort[] array23 = new ushort[4] { 331, 500, 502, 2347 };
				foreach (ushort opcode8 in array23)
				{
					handlers.Add(new Cn115SkillPreferencesHandler(opcode8, characters, cn115Skills, log));
				}
			}
			if (cn115SkillSlots != null)
			{
				handlers.Add(new Cn115SkillSlotHandler(characters, cn115SkillSlots, config.Game.Bootstrap, log));
			}
			Cn115Hotkeys hotkeys = new Cn115Hotkeys(new SqliteHotkeyStore(database), log);
			Cn115ClientSettingsHandler clientSettings = new Cn115ClientSettingsHandler(new SqliteClientSettingsStore(database), config.Game.Bootstrap, log)
			{
				Hotkeys = hotkeys,
				DungeonGuides = dungeonGuides
			};
			bootstrap2.RestoreAccountSettingsAsync = (GameConnectionState connection, CancellationToken ct) => clientSettings.RestoreAccountAsync(connection, connection.Session.AccountId.Value, ct);
			if (cn115RandomBoxes != null)
			{
				bootstrap2.SendActiveEventsAsync = cn115RandomBoxes.SendEventsAsync;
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
			string text8 = ((live != null) ? "" : config.Game.Bootstrap.DefaultSkinCatalogPath);
			Cn115DefaultSkins defaultSkins = ((text8 != null) ? new Cn115DefaultSkins(live?.DefaultSkins ?? PvfFixture(config.ResolvePath(text8)), config.Game.Bootstrap.DefaultSkinTrailerHex) : null);
			handlers.Add(new Cn115UiGuideHandler(sqliteUiGuideStore, log));
			Cn115ExplorerClub explorer = null;
			if (live != null && inventory != null && cn115ShopInventory != null)
			{
				explorer = new Cn115ExplorerClub(live.ExplorerClub, new SqliteExplorerStore(database), characters, inventory, cn115ShopInventory)
				{
					CollectionCatalog = live.ExplorerCollection
				};
				inventory.ExplorerLevel = (CharacterRecord character) => explorer.EffectLevel(character.AccountId);
				if (odyssey != null)
				{
					odyssey.AdventurerLevel = explorer.EffectLevel;
				}
				ushort[] array24 = new ushort[6] { 1395, 1406, 1468, 1469, 1470, 2139 };
				foreach (ushort opcode9 in array24)
				{
					handlers.Add(new Cn115ExplorerClubHandler(opcode9, explorer, characters, inventory, log));
				}
			}
			Cn115SpecialChannelTown specialTown = ((live == null) ? null : new Cn115SpecialChannelTown(new ChannelScriptCatalog(ChannelScriptText.Decode(channelCatalog.ScriptPlaintext)), live.GetPvfSpecialChannels(), live.GetPvfSpecialChannelRooms(), characters));
			if (live != null)
			{
				log.Write(LogLevel.Info, "BOOT", $"特殊频道落点 {live.GetPvfSpecialChannelRooms().Rooms.Count} 个；无城门未投影类型 [{string.Join(',', live.GetPvfSpecialChannelRooms().Unplaced)}]");
			}
			PvfTownCatalog loginTowns = ((live == null) ? null : new PvfTownCatalog(live.Towns));
			if (training != null || activityEvents != null)
			{
				ushort[] array25 = new ushort[2] { 680, 681 };
				foreach (ushort opcode10 in array25)
				{
					handlers.Add(new Cn115ActivityEventHandler(opcode10, activityEvents, (training == null) ? null : new Cn115BoostUpTrainingHandler(opcode10, training, log), log));
				}
			}
			Cn115SelectCharacterHandler cn115SelectCharacterHandler = new Cn115SelectCharacterHandler(characters, new SqliteAccountStore(database), config.Game.Bootstrap, log, progression, inventory, cn115Premiums, cn115SkillSlots, cn115RandomBoxes, sqliteUiGuideStore, defaultSkins, cn115SynopsisReadHandler, cn115StoryDigestHandler)
			{
				Training = training,
				ExplorerClub = explorer,
				Odyssey = odyssey,
				Storage = cn115Storage,
				Skins = cn115Skins,
				Hotkeys = hotkeys,
				ClientSettings = clientSettings,
				ProjectChannelTown = ProjectChannelTown,
				Fatigue = bootstrap2?.Fatigue,
				BlackDiamond = blackDiamond,
				Wishes = cn115WishItemsHandler,
				ActivityEvents = activityEvents
			};
			handlers.Add(cn115SelectCharacterHandler);
			handlers.Add(new Cn115ReturnTownReadyHandler(cn115SelectCharacterHandler));
			if (inventory != null)
			{
				handlers.Add(new Cn115MoveItemHandler(characters, inventory, config.Game.Bootstrap, log, stacks, cn115Storage));
			}
			if (cn115Storage != null && inventory != null)
			{
				ushort[] array26 = new ushort[5] { 20, 305, 306, 307, 308 };
				foreach (ushort op9 in array26)
				{
					handlers.Add(new Cn115StorageHandler(op9, characters, cn115Storage, inventory, log));
				}
			}
			if (inventory != null && progression != null)
			{
				handlers.Add(new Cn115QuestFinishHandler(characters, progression, inventory, cn115ShopInventory ?? throw new InvalidDataException("Quest rewards require the item runtime"), new PvfQuestRewards(content), config.Game.Bootstrap, log, runtime, cn115Premiums)
				{
					SpecEvents = cn115SpecEvents
				});
			}
			string text9 = ((live != null) ? "" : config.Game.Bootstrap.TutorialCatalogPath);
			PvfTutorialCatalog tutorial = ((text9 != null) ? new PvfTutorialCatalog(live?.Tutorial ?? PvfFixture(config.ResolvePath(text9))) : null);
			handlers.Add(new Cn115DungeonSelectionHandler(characters, config.Game.Bootstrap, log, tutorial));
			handlers.Add(new Cn115SceneEntryHandler(characters, config.Game.Bootstrap, log, tutorial));
			handlers.Add(new Cn115LoadingHandler(characters, config.Game.Bootstrap, log, tutorial));
			handlers.Add(new Cn115MonsterDeathHandler(characters, config.Game.Bootstrap, log, progression, tutorial));
			handlers.Add(new Cn115MoveMapHandler(characters, config.Game.Bootstrap, log, tutorial));
			handlers.Add(new Cn115StoryEdgeHandler(characters, config.Game.Bootstrap));
			handlers.Add(new Cn115TutorialSettlementHandler(characters, config.Game.Bootstrap, progression, tutorial, log));
			Cn115AcceptQuestHandler cn115AcceptQuestHandler = ((progression == null) ? null : new Cn115AcceptQuestHandler(characters, progression, config.Game.Bootstrap));
			if (cn115AcceptQuestHandler != null)
			{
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
				bool[] array27 = new bool[2] { true, false };
				foreach (bool prepare in array27)
				{
					handlers.Add(new Cn115PastQuestsHandler(prepare, characters, progression, config.Game.Bootstrap, log));
				}
			}
			handlers.Add(new Cn115TutorialReturnHandler(characters, config.Game.Bootstrap));
			handlers.Add(new Cn115SettlementKeyHandler(characters, config.Game.Bootstrap));
			checked
			{
				if (config.Game.Bootstrap.QuestAdventureEnabled)
				{
					if (content == null || progression == null || pvfQuestChain == null)
					{
						throw new InvalidOperationException("Quest adventure requires equipment content and progression");
					}
					SqliteCharacterStore characters5 = characters;
					Cn115Progression progression2 = progression;
					PvfQuestRewards rewards2 = new PvfQuestRewards(content);
					Cn115BootstrapOptions bootstrap6 = config.Game.Bootstrap;
					ServerLog log3 = log;
					string profilePath = config.ResolvePath(config.Game.Bootstrap.QuestAdventurePath);
					string ordinaryAdventurePath = config.Game.Bootstrap.OrdinaryAdventurePath;
					string ordinaryProfilePath = ((ordinaryAdventurePath != null) ? config.ResolvePath(ordinaryAdventurePath) : null);
					string text10 = ((live != null) ? "" : config.Game.Bootstrap.OrdinaryRewardsPath);
					PvfOrdinaryRewards ordinaryRewards = ((text10 != null) ? new PvfOrdinaryRewards(live?.OrdinaryRewards ?? PvfFixture(config.ResolvePath(text10)), config.Game.Bootstrap.OrdinaryMissingCreationWeight)
					{
						GmDrops = cn115GmDropRules,
						IsStackable = (uint num28) => (object)content.FindStackable(num28) != null,
						EquipmentRarity = (uint num28) =>
						{
							PvfContentRecord pvfContentRecord = content.FindEquipment(num28);
							return ((object)pvfContentRecord == null) ? (-1) : ((int)PvfNpcShopCatalog.Scalar(pvfContentRecord, "[rarity]"));
						}
					} : null);
					Cn115Inventory inventory5 = inventory;
					PvfTownCatalog towns = new PvfTownCatalog(live?.Towns ?? PvfFixture(config.ResolvePath(config.Game.Bootstrap.TownCatalogPath)));
					string questAdventureCatalogPath2 = config.Game.Bootstrap.QuestAdventureCatalogPath;
					string questProfilePath = ((questAdventureCatalogPath2 != null) ? config.ResolvePath(questAdventureCatalogPath2) : null);
					string text11 = ((live != null) ? "" : config.Game.Bootstrap.AbyssRewardsPath);
					Cn115QuestAdventure adventure = new Cn115QuestAdventure(characters5, progression2, rewards2, bootstrap6, log3, profilePath, runtime, ordinaryProfilePath, ordinaryRewards, inventory5, towns, questProfilePath, (text11 != null) ? new PvfAbyssRewards(live?.AbyssRewards ?? PvfFixture(config.ResolvePath(text11)))
					{
						GmDrops = cn115GmDropRules,
						EquipmentRarity = (uint num28) =>
						{
							PvfContentRecord pvfContentRecord = live?.Items.FindEquipment(num28);
							return ((object)pvfContentRecord == null) ? (-1) : ((int)PvfNpcShopCatalog.Scalar(pvfContentRecord, "[rarity]"));
						}
					} : null, pvfAdventureCatalog, (live != null && inventory != null) ? Cn115WeiyangRuntime.Create(live, inventory, new SqliteInventoryStore(database), new SqliteAdventureStore(database), config.ResolvePath("weiyang-protocol.json")) : null, pvfSkinCatalog)
					{
						LegacyHell = ((live != null && (object)pvfAdventureTemplates != null && pvfContentStore != null) ? new Cn115LegacyHell(live, pvfAdventureTemplates, new SqliteInventoryStore(database), characters, pvfContentStore, config.Game.Bootstrap) : null),
						Wisdom = ((live != null && (object)pvfAdventureTemplates != null) ? new Cn115Wisdom(live, pvfAdventureTemplates, new SqliteInventoryStore(database), characters, inventory, config.Game.Bootstrap)
						{
							GmDrops = cn115GmDropRules,
							Wishes = sqliteWishStore
						} : null),
						Training = training,
						SpecEvents = cn115SpecEvents,
						Passes = passes,
						OperationGate = operationGate,
						GmDrops = cn115GmDropRules,
						ExplorerClub = explorer,
						Odyssey = odyssey,
						Settlement = ((live == null) ? null : new Cn115DungeonSettlement(characters, live.DungeonExperience, live.ExplorerClub, new PvfQuestRewards(content), config.Game.Bootstrap.SupportedTownMaximumLevel)
						{
							AccountExperience = new SqliteExplorerStore(database).ContributedExperience,
							Odyssey = odyssey,
							Creatures = inventory?.Creatures,
							Premiums = cn115Premiums
						})
					};
					cn115AcceptQuestHandler.Adventure = adventure;
					cn115SelectCharacterHandler.RestoreAdventureAsync = async (GameConnectionState connection, CharacterRecord player, CancellationToken ct) =>
					{
						if (training != null)
						{
							await training.RestoreAsync(connection, player, ct);
						}
						await adventure.RestoreWeiyangAsync(connection, player, ct);
					};
					gmQuickRoom = new Cn115GmQuickRoom(new SqliteAccountStore(database), adventure);
					adventure.SpecialChannelTown = specialTown;
					adventure.PartyDungeon = partyDungeon;
					if (partyDungeon != null)
					{
						partyDungeon.ReleaseLoading = adventure.ReleasePartyLoadingAsync;
					}
					adventure.OrdinaryCards = ordinaryCards;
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
						raidPreparation.AttachNabel(new PvfNabelAdventure(live, pvfAdventureTemplates.Ordinary).Build);
						PvfInaeAdventure pvfInaeAdventure = new PvfInaeAdventure(live, pvfAdventureTemplates.Ordinary);
						raidPreparation.AttachInae(pvfInaeAdventure.Build, pvfInaeAdventure.Placement);
						PvfMistRaidAdventure pvfMistRaidAdventure = new PvfMistRaidAdventure(live, pvfAdventureTemplates.Quest);
						raidPreparation.AttachMistAdventure(pvfMistRaidAdventure.Build, pvfMistRaidAdventure.Spawn, pvfMistRaidAdventure.Cross);
						ushort[] array28 = new ushort[4] { 2188, 2192, 2193, 2194 };
						foreach (ushort opcode11 in array28)
						{
							handlers.Add(new Cn115BakalBattleHandler(opcode11, raidPreparation));
						}
						PvfLegacyRaidAdventure pvfLegacyRaidAdventure = new PvfLegacyRaidAdventure(live, pvfAdventureTemplates.Ordinary);
						raidPreparation.Legacy?.AttachAdventure(adventure, pvfLegacyRaidAdventure.Build, pvfLegacyRaidAdventure.MazeCount, pvfLegacyRaidAdventure.Choices, new PvfPreyTravel(live, live.GetPvfRaid(PvfRaidKind.Prey)), (PvfRaidCatalog raid) => PvfRaidTownGate.Read(live, raid));
						ushort[] array29 = new ushort[14]
						{
							2062, 2070, 654, 2072, 2074, 2305, 2309, 2304, 2346, 2307,
							2272, 2273, 2059, 2069
						};
						foreach (ushort opcode12 in array29)
						{
							handlers.Add(new Cn115BakalBattleHandler(opcode12, raidPreparation));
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
						foreach (Cn115SeonPreparation item7 in seon)
						{
							item7.Attach(adventure);
							item7.Recover();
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
					foreach (ushort op10 in opCodes)
					{
						IGameMessageHandler gameMessageHandler7 = handlers.SingleOrDefault((IGameMessageHandler h) => h.Category == 1 && h.OpCode == op10);
						if (gameMessageHandler7 != null)
						{
							handlers.Remove(gameMessageHandler7);
						}
						handlers.Add(new Cn115QuestAdventureHandler(op10, adventure, gameMessageHandler7));
					}
				}
				goto IL_c95d;
			}
			IL_0dbe:
			array5 = array2;
			array4 = pvfAdventureCatalog?.Ordinary;
			if (array4 == null)
			{
				if (config.Game.Bootstrap.QuestAdventureEnabled)
				{
					string ordinaryAdventurePath2 = config.Game.Bootstrap.OrdinaryAdventurePath;
					if (ordinaryAdventurePath2 != null)
					{
						array4 = LoadAdventureProfiles(config.ResolvePath(ordinaryAdventurePath2));
						goto IL_0e2c;
					}
				}
				array4 = Array.Empty<QuestAdventureProfile>();
			}
			goto IL_0e2c;
			string AsrahanWeek(DateTimeOffset now)
			{
				return asrahanOptions.Week(now, config.Game.Bootstrap.Fatigue);
			}
			AssaultRunStore.Period AssaultPeriod(DateTimeOffset now)
			{
				string text12 = oculusFatigue.Day(now);
				return new AssaultRunStore.Period(text12, (int)DateOnly.ParseExact(text12, "yyyy-MM-dd", CultureInfo.InvariantCulture).DayOfWeek);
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
				object obj3;
				if (cn115AsrahanPreChannel == null || !cn115AsrahanPreChannel.Matches(c))
				{
					Cn115BlackPurgatoryChannel cn115BlackPurgatoryChannel = blackPurgatory?.Channel;
					if (cn115BlackPurgatoryChannel == null || !cn115BlackPurgatoryChannel.Matches(c))
					{
						Cn115OculusChannel cn115OculusChannel = oculus?.Channel;
						obj3 = ((cn115OculusChannel != null && cn115OculusChannel.Matches(c)) ? cn115OculusChannel.Project(c, player) : (specialTown?.Project(c, player) ?? player));
					}
					else
					{
						obj3 = cn115BlackPurgatoryChannel.Project(c, player);
					}
				}
				else
				{
					obj3 = cn115AsrahanPreChannel.Project(c, player);
				}
				CharacterRecord characterRecord = (CharacterRecord)obj3;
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
			try
			{
				raidModules.DisposeAsync().AsTask().GetAwaiter()
					.GetResult();
			}
			catch (Exception value)
			{
				log.Write(LogLevel.Warn, "RAID_MODULES", $"Startup cleanup: {value}");
			}
			legions?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			raidPreparation?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			totalWar?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			meister?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			castle?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			oculus?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			blackPurgatory?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			rubyCurse?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			assault?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			watcher?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			arbitrator?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			asrahanLibrary?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			asrahanScriptorium?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			spiritHeaven?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			grief?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			dazzlement?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			inflorescence?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			storm?.DisposeAsync().AsTask().GetAwaiter()
				.GetResult();
			foreach (Cn115SeonPreparation item8 in seon)
			{
				item8.DisposeAsync().AsTask().GetAwaiter()
					.GetResult();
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
			if (!asrahanPreTemplates.TryGetValue(key, out PvfLegacyRaidScene value2))
			{
				return asrahanPreTemplates[key] = asrahanPreScenes?.Build(plan) ?? throw new InvalidOperationException("Asrahan Pre scenes are not attached");
			}
			return value2;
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
			if (!blackPurgatoryTemplates.TryGetValue((mode, maze), out PvfLegacyRaidScene value2))
			{
				return blackPurgatoryTemplates[(mode, maze)] = blackPurgatoryScenes?.Build(live.GetBlackPurgatory(), mode, maze) ?? throw new InvalidOperationException("Black Purgatory scenes are not attached");
			}
			return value2;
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
			if (!oculusTemplates.TryGetValue(mode, out PvfOculusTemplate value2))
			{
				return oculusTemplates[mode] = oculusScenes?.Template(live.GetOculus(), mode) ?? throw new InvalidOperationException("Oculus scenes are not attached");
			}
			return value2;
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
		GameConnectionHandler handler2 = new GameConnectionHandler(Log, GameDispatcher, Sessions, Config.Diagnostics.DumpRawReads, Config.Game.FirstPacket == FirstPacketMode.Cn115, (IPEndPoint client, IPEndPoint server) => GmNativeRuntime.BindPotionDisplay(Config, client, server));
		List<ListenerDefinition> list = new List<ListenerDefinition>
		{
			new ListenerDefinition(Config.ChannelPort, handler, TimeSpan.FromMilliseconds(Config.Channel.WriteGapMs), TimeSpan.FromSeconds(Config.Channel.IdleTimeoutSeconds))
		};
		foreach (int gamePort in Config.GamePorts)
		{
			list.Add(new ListenerDefinition(gamePort, handler2, TimeSpan.FromMilliseconds(Config.Game.WriteGapMs), TimeSpan.FromSeconds(Config.Game.IdleTimeoutSeconds), Config.ResolveGameBindAddress()));
		}
		int relayPort = (int)Config.Game.Bootstrap.RelayPort;
		if (relayPort > 0 && list.All((ListenerDefinition l) => l.Port != relayPort))
		{
			list.Add(new ListenerDefinition(relayPort, new RelayHeartbeatHandler(), TimeSpan.Zero, TimeSpan.FromSeconds(Config.Game.IdleTimeoutSeconds), Config.ResolveGameBindAddress()));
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
		if (Legions != null)
		{
			await Legions.DisposeAsync();
		}
		if (Raids != null)
		{
			await Raids.DisposeAsync();
		}
		Exception raidModuleError = null;
		try
		{
			await RaidModules.DisposeAsync();
		}
		catch (Exception ex)
		{
			raidModuleError = ex;
		}
		if (TotalWar != null)
		{
			await TotalWar.DisposeAsync();
		}
		if (Meister != null)
		{
			await Meister.DisposeAsync();
		}
		if (Castle != null)
		{
			await Castle.DisposeAsync();
		}
		if (Oculus != null)
		{
			await Oculus.DisposeAsync();
		}
		if (BlackPurgatory != null)
		{
			await BlackPurgatory.DisposeAsync();
		}
		if (Tayberrs != null)
		{
			await Tayberrs.DisposeAsync();
		}
		if (RubyCurse != null)
		{
			await RubyCurse.DisposeAsync();
		}
		if (Assault != null)
		{
			await Assault.DisposeAsync();
		}
		if (Watcher != null)
		{
			await Watcher.DisposeAsync();
		}
		if (AsrahanPre != null)
		{
			await AsrahanPre.DisposeAsync();
		}
		if (Storm != null)
		{
			await Storm.DisposeAsync();
		}
		if (Arbitrator != null)
		{
			await Arbitrator.DisposeAsync();
		}
		if (AsrahanLibrary != null)
		{
			await AsrahanLibrary.DisposeAsync();
		}
		if (AsrahanScriptorium != null)
		{
			await AsrahanScriptorium.DisposeAsync();
		}
		if (SpiritHeaven != null)
		{
			await SpiritHeaven.DisposeAsync();
		}
		if (Grief != null)
		{
			await Grief.DisposeAsync();
		}
		if (Grave != null)
		{
			await Grave.DisposeAsync();
		}
		if (Origin != null)
		{
			await Origin.DisposeAsync();
		}
		if (Inflorescence != null)
		{
			await Inflorescence.DisposeAsync();
		}
		if (Dazzlement != null)
		{
			await Dazzlement.DisposeAsync();
		}
		foreach (Cn115SeonPreparation item in Seon)
		{
			await item.DisposeAsync();
		}
		Content?.Dispose();
		Log.Dispose();
		if (raidModuleError != null)
		{
			ExceptionDispatchInfo.Capture(raidModuleError).Throw();
		}
	}
}
