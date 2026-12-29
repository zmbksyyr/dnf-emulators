package main

import (
	"context"
	"database/sql"
	"dnflocal/internal/catalog"
	"dnflocal/internal/channel"
	"dnflocal/internal/characters"
	"dnflocal/internal/cnlogin56515"
	"dnflocal/internal/cryptoref"
	"dnflocal/internal/gamewire"
	"dnflocal/internal/pvf"
	"dnflocal/internal/quest"
	"dnflocal/internal/tutorial"
	"dnflocal/internal/world"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"flag"
	"fmt"
	"net"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"
)

func main() {
	cfg := flag.String("config", "configs/channel.json", "source-derived local directory")
	directoryFixtures := flag.String("directory-fixtures", "", "optional folder containing directory.bin for msg18 only")
	directoryGID := flag.Uint64("directory-gid", 0, "fixture group to advertise (0: all groups)")
	scriptFixture := flag.String("script-fixture", "", "optional raw script.bin for msg10")
	channelPortBase := flag.Int("channel-port-base", 0, "experimental: give each directory record its own loopback game port starting at this base (0 = off)")
	out := flag.String("out", "../runtime/channel01", "probe evidence directory")
	seconds := flag.Int("seconds", 240, "bounded lifetime")
	entryGap := flag.Int("entry-gap-ms", 0, "diagnostic spacing between entry packets")
	entryLimit := flag.Int("entry-limit", 0, "diagnostic: send only first N entry-plan packets, 0 sends all")
	skipAreaBinding := flag.Bool("skip-area-binding", false, "diagnostic: omit old NOTI24 area_actor_binding entry packet")
	dbPath := flag.String("database", "../data/characters.sqlite", "persistent local character database")
	policyPath := flag.String("character-policy", "configs/characters.json", "local initial character policy")
	starterPath := flag.String("starter-catalog", "../data/catalog/starter.json", "current PVF initial attributes and skills")
	sourceChecksum := flag.String("source-pvf-sha256", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07", "expected decoded PVF hash; all catalogs must match")
	clientBuild := flag.String("client-build", "55.9.19.0", "exact protocol build")
	legacyCera := flag.String("legacy-role-cera", "false", "true preserves existing role wallets until explicit account migration")
	dungeonPath := flag.String("tutorial-dungeons", "../data/catalog/tutorial-dungeons.json", "current PVF tutorial rooms")
	hotbarPath := flag.String("initial-hotbar", "configs/initial-hotbar.json", "official-reference initial hotbar")
	gameplayPath := flag.String("gameplay-catalog", "../data/catalog/gameplay.json", "current PVF monster and item rules")
	pvfPath := flag.String("pvf-path", "", "optional source PVF for runtime 56.5 catalogs (etc/amplifyitem.etc, etc/upgrade.etc, etc/amplifyupgrade.etc)")
	randomOptionPath := flag.String("random-option-catalog", "../data/catalog/random-options.json", "current PVF random-option rules")
	worldPath := flag.String("world-catalog", "../data/catalog/world.json", "current PVF town portals")
	questPath := flag.String("quest-catalog", "../data/catalog/quests.json", "current PVF quests")
	questDungeonPath := flag.String("quest-dungeons", "../data/catalog/quest-dungeons.json", "current PVF initial story mazes")
	odysseyPath := flag.String("odyssey-catalog", "../data/catalog/odyssey.json", "current PVF Arad Odyssey rules")
	odysseyDungeonPath := flag.String("odyssey-dungeons", "../data/catalog/odyssey-dungeons.json", "current PVF Arad Odyssey mazes")
	adventurePath := flag.String("adventure-catalog", "../data/catalog/adventure-collection.json", "current PVF adventure collection groups")
	shopPath := flag.String("shop-catalog", "../data/catalog/shops.json", "current PVF NPC shops")
	walletPath := flag.String("local-wallet", "configs/local-wallet.json", "local cera/point balances (no payment channel locally)")
	ceraShopPath := flag.String("cerashop-catalog", "../data/catalog/cerashop.json", "current PVF cera shop catalog")
	fatiguePotionPath := flag.String("fatigue-potions", "", "optional exact55 source fatigue potion catalog")
	boxPath := flag.String("box-catalog", "", "optional source-backed weighted box catalog")
	avatarBoxPath := flag.String("avatar-box-catalog", "", "source whole-category avatar selections")
	expertPath := flag.String("expert-catalog", "", "exact PVF expert profession initialization")
	itemNamesPath := flag.String("item-name-index", "", "optional read-only PVF item names for actionable refusals")
	channelAddr := flag.String("channel-addr", "127.0.0.1:0", "directory listener address (pin it to re-bind the same port across restarts)")
	gameAddr := flag.String("game-addr", "127.0.0.2:0", "game listener address (pin it to re-bind the same port across restarts)")
	flag.Parse()
	preloginID, profileErr := preloginCommand(*clientBuild)
	if profileErr != nil {
		panic(profileErr)
	}
	if *entryGap < 0 || *entryGap > 1000 {
		panic("invalid diagnostic entry gap")
	}
	c, e := channel.Load(*cfg)
	if e != nil {
		panic(e)
	}
	dirConfig := c
	if *directoryFixtures != "" || *directoryGID != 0 || *scriptFixture != "" {
		if *scriptFixture != "" {
			dirConfig, e = dirConfig.WithScriptFixture(*scriptFixture)
			if e != nil {
				panic(e)
			}
		}
	}
	if *directoryFixtures != "" || *directoryGID != 0 {
		dirConfig, e = dirConfig.WithDirectoryFixtures(*directoryFixtures, *directoryGID)
		if e != nil {
			panic(e)
		}
	}
	var recordIdentities []channel.DirectoryRecordIdentity
	if *channelPortBase != 0 {
		if *channelPortBase < 1024 {
			panic("channel-port-base must be >= 1024")
		}
		dirConfig, recordIdentities, e = dirConfig.WithDirectoryPortBase(*channelPortBase)
		if e != nil {
			panic(e)
		}
	}
	if *seconds < 0 || *seconds > 900 {
		panic("invalid duration")
	}
	if e = os.MkdirAll(*out, 0755); e != nil {
		panic(e)
	}
	policy, e := characters.LoadPolicy(*policyPath)
	if e != nil {
		panic(e)
	}
	store, e := characters.Open(*dbPath, policy)
	if e != nil {
		panic(e)
	}
	defer store.Close()
	starter, e := catalog.LoadStarter(*starterPath, *sourceChecksum)
	if e != nil {
		panic(e)
	}
	dungeons, e := catalog.LoadDungeons(*dungeonPath, starter.Source.Checksum)
	if e != nil {
		panic(e)
	}
	hotbar, e := catalog.LoadHotbar(*hotbarPath, starter.Source.Checksum)
	if e != nil {
		panic(e)
	}
	gameplay, e := catalog.LoadGameplay(*gameplayPath, starter.Source.Checksum)
	if e != nil {
		panic(e)
	}
	var amplification *catalog.Amplification
	var upgradeTickets *catalog.UpgradeTicketCatalog
	var equipmentUpgrade *catalog.EquipmentUpgradeCatalog
	var forgeCatalog *catalog.ForgeCatalog
	var pvfEquipment *catalog.PVFEquipmentLookup
	var pvfArchive *pvf.Archive
	var synopsisCatalog catalog.SynopsisCatalog
	var channelTownTable *world.ChannelTownTable
	if *pvfPath != "" {
		archive, loadErr := pvf.LoadArchive(pvf.Options{Path: *pvfPath, MaxBytes: 2 << 30})
		if loadErr != nil {
			panic(fmt.Sprintf("load amplification PVF %s: %v", *pvfPath, loadErr))
		}
		if archive.Snapshot().Checksum != starter.Source.Checksum {
			panic(fmt.Sprintf("amplification PVF checksum %s does not match starter %s", archive.Snapshot().Checksum, starter.Source.Checksum))
		}
		pvfArchive = archive
		loaded, ampErr := catalog.ImportAmplification(archive)
		if ampErr != nil {
			panic(fmt.Sprintf("import amplification catalog: %v", ampErr))
		}
		amplification = &loaded
		tickets, ticketErr := catalog.ImportUpgradeTicketCatalog(archive)
		if ticketErr != nil {
			panic(fmt.Sprintf("import upgrade ticket catalog: %v", ticketErr))
		}
		upgradeTickets = tickets
		upgradeCatalog, upgradeErr := catalog.ImportEquipmentUpgradeCatalog(archive, tickets)
		if upgradeErr != nil {
			panic(fmt.Sprintf("import equipment upgrade catalog: %v", upgradeErr))
		}
		equipmentUpgrade = upgradeCatalog
		forged, forgeErr := catalog.ImportForgeCatalog(archive)
		if forgeErr != nil {
			panic(fmt.Sprintf("import forge catalog: %v", forgeErr))
		}
		forgeCatalog = forged
		equipmentLookup, lookupErr := catalog.NewPVFEquipmentLookup(archive)
		if lookupErr != nil {
			panic(fmt.Sprintf("import PVF equipment lookup: %v", lookupErr))
		}
		pvfEquipment = equipmentLookup
		synopses, synopsisErr := catalog.ImportSynopsisCatalog(archive)
		if synopsisErr != nil {
			panic(fmt.Sprintf("import PVF synopsis catalog: %v", synopsisErr))
		}
		synopsisCatalog = synopses
	}
	if e = store.OpenGameplay(context.Background()); e != nil {
		panic(e)
	}
	if e = store.OpenAccountCera(context.Background()); e != nil {
		panic(e)
	}
	if e = store.OpenInventoryUpgrade(context.Background()); e != nil {
		panic(e)
	}
	if e = store.OpenSelectionState(context.Background()); e != nil {
		panic(e)
	}
	if e = store.OpenUpgradePotionState(context.Background()); e != nil {
		panic(e)
	}
	var fatiguePotions catalog.FatiguePotions
	if *fatiguePotionPath != "" {
		if *clientBuild != "55.9.19.0" {
			panic("fatigue potion protocol only validated for55")
		}
		fatiguePotions, e = catalog.LoadFatiguePotions(*fatiguePotionPath, starter.Source.Checksum)
		if e != nil {
			panic(e)
		}
		if e = store.OpenFatiguePotions(context.Background()); e != nil {
			panic(e)
		}
	}
	if *legacyCera != "true" && *legacyCera != "false" {
		panic("invalid legacy-role-cera mode")
	}
	if *legacyCera == "true" {
		e = store.EnableLegacyCera(context.Background())
	} else {
		e = store.ValidateAccountCeraMigration(context.Background())
	}
	if e != nil {
		panic(e)
	}
	if *clientBuild == "55.9.19.0" {
		if e = store.OpenMail(context.Background()); e != nil {
			panic(e)
		}
	}
	randomOptions, e := catalog.LoadRandomOptions(*randomOptionPath, starter.Source.Checksum)
	if e != nil {
		panic(e)
	}
	wc, e := catalog.LoadWorld(*worldPath)
	if e != nil {
		panic(e)
	}
	if pvfArchive != nil {
		table, tableErr := world.LoadChannelTownTable(pvfArchive, &wc)
		if tableErr != nil {
			panic(fmt.Sprintf("load channel town table: %v", tableErr))
		}
		channelTownTable = table
	}
	qc, e := catalog.LoadQuests(*questPath)
	if e != nil {
		panic(e)
	}
	var experts catalog.ExpertJobs
	if *expertPath != "" {
		experts, e = catalog.LoadExpertJobs(*expertPath, starter.Source.Checksum)
		if e != nil {
			panic(e)
		}
	}
	questDungeons, e := catalog.LoadDungeons(*questDungeonPath, starter.Source.Checksum)
	if e != nil {
		panic(e)
	}
	odyssey := loadOdysseyRuntime(*odysseyPath, *odysseyDungeonPath, starter.Source.Checksum)
	if !odyssey.Ready {
		fmt.Fprintln(os.Stderr, "arad odyssey disabled:", odyssey.Problem)
	}
	adventure, e := catalog.LoadAdventureCollection(*adventurePath, starter.Source.Checksum)
	if e != nil {
		panic(e)
	}
	shops, e := catalog.LoadShops(*shopPath, starter.Source.Checksum)
	if e != nil {
		panic(e)
	}
	// 本地钱包:点券/积分这类余额。货币行的格位含义还在定位中(configs/local-wallet.json
	// 的 probe 就是用来打标的),所以这里只把配置里的行原样带上,零配置时行为与以前完全一致。
	wallet, e := characters.LoadWallet(*walletPath)
	if e != nil {
		panic(e)
	}
	walletRows := make([]gamewire.ItemRecord, 0, len(wallet.Probe))
	for _, row := range wallet.Probe {
		walletRows = append(walletRows, gamewire.CurrencyRecord(row.Slot, row.Template, row.Amount))
	}
	// The merged local-wallet.json still has legacy 55.9-era probes enabled.
	// They emit old AvatarInventoryList / SpaceItemUpdate / actor_detail shapes
	// which have not been verified against the 56.5 readers. Since the sole
	// entry path now emits builder565 frames, keep all three legacy switches
	// off regardless of the old config values.
	avatarEntryDelivery = false
	avatarCapacityDelivery = false
	avatarActorDetailRefresh = false
	// 进游戏到"推装扮栏存货"之间的等待,见 entry.go 的 avatarRowsDelay 注释。
	avatarRowsDelay = time.Duration(wallet.CeraShopAvatarEntryDelay) * time.Second
	if wallet.CeraShopAvatarRowMode != "" {
		avatarRowMode = wallet.CeraShopAvatarRowMode
	}
	if wallet.CeraShopAvatarChannel != "" {
		avatarChannel = wallet.CeraShopAvatarChannel
	}
	avatarRowLimit = wallet.CeraShopAvatarRowLimit
	ceraShop, e := catalog.LoadCeraShop(*ceraShopPath, starter.Source.Checksum)
	if e != nil {
		panic(e)
	}
	// catalogItem 解析物品的固有属性(种类/是否可堆叠/堆叠上限):**游戏目录 → NPC 商店
	// 目录 → 商城目录**,三层收在 catalog.ItemResolver 里(见 item_lookup.go 的取证说明)。
	// 商城那一层是 2026-09-17 v90 补的:商城的时装既不在 gameplay.json 也不在 NPC 商店
	// 货架上,缺这层就会把"穿时装"的请求拒掉(`item_move_rejected: ... (kind "")`)。
	//
	// 定义在 main 的作用域里(而不是连接处理器内部),是为了让 entry.go 的入口投递也能
	// 通过 itemByTemplate 用到同一份判定(见 itemclass.go)。
	itemResolver := catalog.NewItemResolver(gameplay, &shops, ceraShop)
	var boxRules catalog.BoxRules
	var avatarBoxes catalog.AvatarBoxes
	if *avatarBoxPath != "" {
		avatarBoxes, e = catalog.LoadAvatarBoxes(*avatarBoxPath, starter.Source.Checksum)
		if e != nil {
			panic(e)
		}
	}
	var itemNames *sql.DB
	if *itemNamesPath != "" {
		absolute, err := filepath.Abs(*itemNamesPath)
		if err != nil {
			panic(err)
		}
		itemNames, e = sql.Open("sqlite", "file:"+filepath.ToSlash(absolute)+"?mode=ro")
		if e != nil {
			panic(e)
		}
		defer itemNames.Close()
		itemNames.SetMaxOpenConns(1)
		var hash string
		if e = itemNames.QueryRow("SELECT value FROM meta WHERE key='source'").Scan(&hash); e != nil || hash != starter.Source.Checksum {
			panic("item names PVF mismatch")
		}
	}
	if *boxPath != "" {
		boxRules, e = catalog.LoadBoxRules(*boxPath, starter.Source.Checksum)
		if e != nil {
			panic(e)
		}
	}
	catalogItem := func(id uint32) (catalog.Item, bool) {
		if v, ok := avatarBoxes.Items[id]; ok {
			return v.Item, true
		}
		if v, ok := boxRules.Items[id]; ok {
			return v, true
		}
		if v, ok := itemResolver.Item(id); ok {
			return v, true
		}
		if upgradeTickets != nil {
			if v, ok := upgradeTickets.StackableDef(id); ok {
				return v, true
			}
		}
		if pvfEquipment != nil {
			if v, ok := pvfEquipment.Item(id); ok {
				return v, true
			}
		}
		if itemNames != nil {
			ctx, cancel := context.WithTimeout(context.Background(), time.Second)
			defer cancel()
			v, err := catalog.IndexedAdminItem(ctx, itemNames, id)
			return v, err == nil
		}
		return catalog.Item{}, false
	}
	itemByTemplate = catalogItem
	if wc.Source.Checksum != starter.Source.Checksum || qc.Source.Checksum != starter.Source.Checksum {
		panic("world/quest PVF mismatch")
	}
	if e = store.OpenWorld(context.Background()); e != nil {
		panic(e)
	}
	if e = store.OpenQuests(context.Background()); e != nil {
		panic(e)
	}
	log, e := os.OpenFile(filepath.Join(*out, "events.jsonl"), os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0644)
	if e != nil {
		panic(e)
	}
	defer log.Close()
	var mu sync.Mutex
	event := func(v map[string]any) {
		mu.Lock()
		defer mu.Unlock()
		v["time"] = time.Now().UTC()
		b, _ := json.Marshal(v)
		fmt.Fprintln(log, string(b))
		log.Sync()
		fmt.Println(string(b))
	}
	if channelTownTable != nil {
		event(map[string]any{
			"kind": "channel_town_table_loaded", "rooms": len(channelTownTable.Rooms),
			"admissions":       len(channelTownTable.Admissions),
			"rooms_path":       world.ChannelInfoTablePath,
			"admissions_paths": []string{world.ChannelEnterableTablePath, world.ChannelDetailsTablePath},
		})
	}
	if amplification != nil {
		event(map[string]any{
			"kind": "amplify_catalog_loaded", "source_path": amplification.Source.Path,
			"source_sha256": amplification.Source.Checksum, "source_size": amplification.Source.Size,
			"books": len(amplification.Books), "minimum_level": amplification.MinimumEquipmentLevel,
			"options": len(amplification.OptionNames), "rarities": len(amplification.RarityNames),
		})
	}
	if upgradeTickets != nil {
		event(map[string]any{
			"kind": "upgrade_ticket_catalog_loaded", "source_path": upgradeTickets.Source.Path,
			"source_sha256": upgradeTickets.Source.Checksum, "source_size": upgradeTickets.Source.Size,
			"rows_normal": upgradeTickets.RowsNormal, "rows_amplify": upgradeTickets.RowsAmplify,
			"tickets":         upgradeTickets.TicketFamilies(),
			"ticket_families": []string{"fixed_reinforce", "fixed_amplify", "portable_reinforce", "portable_amplify"},
		})
	} else {
		event(map[string]any{"kind": "upgrade_ticket_catalog_missing", "error": "start server with -pvf-path to load etc/upgrade.etc and etc/amplifyupgrade.etc"})
	}
	if forgeCatalog != nil {
		event(map[string]any{
			"kind": "forge_catalog_loaded", "source_path": forgeCatalog.Source.Path,
			"source_sha256": forgeCatalog.Source.Checksum, "source_size": forgeCatalog.Source.Size,
			"max": forgeCatalog.Maximum, "levels": len(forgeCatalog.Levels),
			"grade_materials": len(forgeCatalog.GradeMaterials), "modern_materials": len(forgeCatalog.ModernMaterials),
			"rarity_weights": len(forgeCatalog.RarityWeights), "modern_rarity_weights": len(forgeCatalog.ModernRarityWeights),
		})
	} else {
		event(map[string]any{"kind": "forge_catalog_missing", "error": "start server with -pvf-path to load etc/upgrade_separate.etc"})
	}
	game, e := net.Listen("tcp4", *gameAddr)
	if e != nil {
		panic(e)
	}
	defer game.Close()
	directory, e := net.Listen("tcp4", *channelAddr)
	if e != nil {
		panic(e)
	}
	defer directory.Close()
	b, _ := json.MarshalIndent(map[string]any{"channel": directory.Addr().String(), "game": game.Addr().String(), "pid": os.Getpid(), "real_client_character_created": false}, "", "  ")
	if e = os.WriteFile(filepath.Join(*out, "run.json"), b, 0644); e != nil {
		panic(e)
	}
	go func() {
		for {
			conn, e := directory.Accept()
			if e != nil {
				return
			}
			go func() {
				event(map[string]any{"kind": "channel_connected"})
				e := channel.Handle(conn, dirConfig, game.Addr().String(), event)
				msg := ""
				if e != nil {
					msg = e.Error()
				}
				event(map[string]any{"kind": "channel_finished", "success": e == nil, "error": msg})
			}()
		}
	}()
	type gameAccept struct {
		conn net.Conn
		port int
	}
	incoming := make(chan gameAccept, 64)
	acceptInto := func(l net.Listener) {
		for {
			conn, e := l.Accept()
			if e != nil {
				return
			}
			port := 0
			if a, ok := l.Addr().(*net.TCPAddr); ok {
				port = a.Port
			}
			incoming <- gameAccept{conn: conn, port: port}
		}
	}
	go acceptInto(game)
	recordByPort := map[int]channel.DirectoryRecordIdentity{}
	for _, id := range recordIdentities {
		recordByPort[id.Port] = id
	}
	if len(recordIdentities) > 0 {
		var listeners []net.Listener
		for _, rec := range recordIdentities {
			l, le := net.Listen("tcp4", fmt.Sprintf("127.0.0.1:%d", rec.Port))
			if le != nil {
				panic(fmt.Sprintf("channel port %d: %v", rec.Port, le))
			}
			listeners = append(listeners, l)
			go acceptInto(l)
		}
		event(map[string]any{"kind": "channel_ports_ready", "count": len(listeners), "first": recordIdentities[0].Port, "last": recordIdentities[len(recordIdentities)-1].Port})
		defer func() {
			for _, l := range listeners {
				l.Close()
			}
		}()
	}
	go func() {
		for ac := range incoming {
			conn := ac.conn
			selected := recordByPort[ac.port]
			go func() {
				defer conn.Close()
				// Per-connection copy of the channel identity: a record served on
				// its own port answers with both its own directory group (server)
				// and its own channel number. With only ChannelID replaced, the
				// client resolved names in the config server's script block and
				// showed another section's channel for the same number.
				c := c
				if selected.Port != 0 {
					c = c.WithRecordIdentity(selected)
				}
				event(map[string]any{"kind": "game_connected", "local_port": ac.port,
					"record_gid": selected.GID, "record_ordinal": selected.Ordinal,
					"record_channel_no": selected.ChannelNo, "identity_server": c.ServerID,
					"identity_channel": c.ChannelID, "identity_type": c.Type})
				base := fmt.Sprintf("game-%d", time.Now().UnixNano())
				hello, keys, e := cnlogin56515.GenerateBootstrap([]byte("dnflocal-cn56515"))
				if e != nil {
					return
				}
				if _, e = conn.Write(hello); e != nil {
					return
				}
				event(map[string]any{"kind": "game_bootstrap_sent", "bytes": len(hello)})
				// INFO: the login reply payload[3] carries the channel row's declared
				// type (CN 56.5.15.0 channelLoginResponse writes ch.Type there).
				officialSession, officialErr := cnlogin56515.NewOfficialSession(keys, byte(c.Type))
				if officialErr != nil {
					event(map[string]any{"kind": "official_login_init_error", "channel_type": c.Type, "error": officialErr.Error()})
					return
				}
				officialActive := true
				channelInfo565 := newChannelInfo565Session(c, keys)
				prelogged, prechecked, logged := false, false, false
				var selected *characters.Role
				var mailAlarmRole int64
				mailAlarmCount := -1
				var currentSkillTrees [2][]gamewire.Skill
				var tutorialSession *tutorial.Session
				var deferredBirth []entryPacket
				landingPending := false
				// DNF-057:当前客户端在城镇场景激活时(CNTownModule::Proc → 14709a890)
				// 清空装备名望比较表 14f0d0120 并只从主背包/时装/宠物管理器重登记,
				// 穿戴(空间3)只在 NOTI14 处理时登记一次;因此每次发出城镇落点(NOTI23)后,
				// 在客户端激活场景后的第一条 CMD35 再补发一次穿戴列表。
				wornRefreshPending := false
				// DNF-057 补充(2026-09-16 用户实测):登录落在赛丽亚房间时客户端不发 CMD35,
				// 上面的补发永远不触发,每次上线背包都先出现箭头,换角色再换回(经城镇 CMD35)
				// 才正常。因此城镇落点(NOTI23)之后再加两条兜底:登录后第一条
				// CMD2423(UPDATE_NEW_COMBAT_VALUE,v70 实测在入场包后 ~70-150 ms、场景就绪
				// 后出现)和 2.5 s 定时器,各补发一次穿戴列表;CMD35 路径保持不变。
				entryCombatRefreshPending := false
				var wornFallbackAt time.Time
				// DNF-091:入场那份 actor_detail(装备段留空)的正文副本,以及"本次进入角色
				// 是否已经在场景就绪后补发过带装备段的那一份"。装备段必须在场景就绪之后发
				// (参考实现的 userinfo 是 deferred 到 enter scene state 才补一次),
				// 所以入场正文要留着,供 refreshWorn 那条腿补发时套用同一份正文。
				var actorDetailEntryBody []byte
				actorDetailRefreshed := false
				// Inventory delivery belongs to this connection/selection, not all players.
				var avatarRowsAt time.Time
				dungeonWornRefreshPending := false
				var townSession *world.Session
				var questSession *quest.Session
				normalGate := false
				selectorReturnPending := false
				var autoCardAt time.Time
				// “开始下个任务”:结果窗 CMD72 {1,1,1} 应答后由服务端主动推送下一剧情副本
				// (客户端 146e64e60 对 action 1 只显示“稍后将移动到下一个地下城”并等待,
				// v70 实测之后不再发 CMD16);延迟 1 s 让客户端先处理应答与紧随的 {1,3,1}。
				var nextDungeonAt time.Time
				var nextDungeon *tutorial.Session
				var sentSequence uint64
				send := func(kind byte, id uint16, payload []byte) error {
					if kind == 0 && id == 2 {
						var err error
						if gamewire.IsEntry565ActorBody(payload) {
							payload, err = gamewire.WithActorChannel565(payload, c.ServerID, c.ChannelID)
						} else {
							payload, err = gamewire.WithActorChannel(payload, c.ServerID, c.ChannelID)
						}
						if err != nil {
							return err
						}
						// The expert-job write goes through the legacy basic layout.
						// The 56.5 178-byte blob does not have its fields mapped yet.
						if payload[0] == 0 && selected != nil && !gamewire.IsEntry565ActorBasic(payload) {
							state, err := store.ExpertJob(context.Background(), selected.ID)
							if err != nil {
								return err
							}
							payload, err = gamewire.WithExpertJob(payload, state)
							if err != nil {
								return err
							}
						}
					}
					if kind == 0 && id == 13 && len(payload) >= 5 && payload[0] == 0 && selected != nil {
						level, err := store.InventoryExpansion(context.Background(), selected.ID)
						if err != nil {
							return err
						}
						payload = append([]byte(nil), payload...)
						binary.LittleEndian.PutUint16(payload[1:3], level<<3)
					}
					// Keep every response across role switches and repeated mutations.
					// The old name-only fixtures overwrote the previous role's entry.
					sentSequence++
					fixture := fmt.Sprintf("%s-send-%06d-kind-%d-id-%d.bin", base, sentSequence, kind, id)
					if err := os.WriteFile(filepath.Join(*out, fixture), payload, 0600); err != nil {
						return err
					}
					var wire []byte
					if kind == 0 && id == 1 {
						// CHANNELINFO shares id1 with bootstrap but is not a
						// cryptoref command: 4B LE length + C000 inverse.
						wire = gamewire.ChannelInfo565Wire(payload)
					} else {
						var enc []byte
						enc, e = cryptoref.EncryptPayload(keys[:334], id, payload)
						if e != nil {
							return e
						}
						wire = gamewire.ServerFrame(kind, id, enc)
					}
					_, e = conn.Write(wire)
					if e == nil {
						if kind == 0 && id == 23 {
							wornRefreshPending = true
							entryCombatRefreshPending = true
							wornFallbackAt = time.Now().Add(2500 * time.Millisecond)
						}
						if kind == 0 && id == 30 {
							// DNF-057:副本每个房间就绪(NOTI30)后同样补发一次穿戴列表,
							// 在客户端就绪后的第一条副本请求时发送;用户在副本内仍见箭头。
							dungeonWornRefreshPending = true
						}
						var roleID int64
						if selected != nil {
							roleID = selected.ID
						}
						event(map[string]any{"kind": "server_packet_sent", "sequence": sentSequence, "role": roleID, "type": kind, "command": id, "plain_bytes": len(payload), "fixture": fixture})
					}
					return e
				}
				resultReturnToTown := func(kind string) bool {
					// 按结果窗“返回城镇”(CMD72 {1,2,1},v70 用户实测可用)的既定推送把角色送回
					// 城镇落点:NOTI3 状态 + 落点(23/24)+ 任务状态刷新。调用方保证
					// selected/townSession/tutorialSession 非空。返回 false 表示连接已失效。
					if err := townSession.Validate(townSession.Position); err != nil {
						event(map[string]any{"kind": "result_return_rejected", "error": err.Error()})
						return true
					}
					state := binary.LittleEndian.AppendUint16([]byte{1}, uint16(selected.ID))
					state = append(state, 0)
					if send(0, 3, state) != nil {
						return false
					}
					for _, p := range townSession.Placement() {
						if send(p.Kind, p.ID, p.Body) != nil {
							return false
						}
					}
					tutorialSession.Active = false
					normalGate = false
					selectorReturnPending = true
					if questSession != nil {
						qp, err := questSession.Refresh()
						if err != nil {
							event(map[string]any{"kind": "result_quest_restore_error", "error": err.Error()})
						} else {
							for _, p := range qp {
								if send(p.Kind, p.ID, p.Body) != nil {
									return false
								}
							}
						}
					}
					event(map[string]any{"kind": kind, "role": selected.ID, "position": townSession.Position})
					return true
				}
				// The equipment section is a full snapshot, not an avatar delta.
				// Build it from every persisted space-3 item. Native row decoding
				// includes the previously omitted u16/u8 helpers (142/134 bytes).
				// Scene-ready triggers once; a committed avatar move forces a fresh
				// snapshot with current XP/skills. False means transport failure.
				refreshActorDetail := func(reason string, items []characters.Item, role int64, force bool) bool {
					if gamewire.IsEntry565ActorDetail(actorDetailEntryBody) {
						if len(actorDetailEntryBody) == 0 || (!force && actorDetailRefreshed) {
							return true
						}
						xp, err := store.TotalExperience(context.Background(), role)
						if err != nil {
							event(map[string]any{"kind": "actor_detail_refresh_error", "reason": reason, "role": role, "error": err.Error()})
							return true
						}
						body, err := equipmentDetailBody(actorDetailEntryBody, role, items, currentSkillTrees, xp)
						if err != nil {
							event(map[string]any{"kind": "actor_detail_refresh_error", "reason": reason, "role": role, "error": err.Error()})
							return true
						}
						if send(0, 2, body) != nil {
							return false
						}
						actorDetailRefreshed = true
						rows := int(body[gamewire.ActorDetail565EquipmentOffset])
						event(map[string]any{"kind": "actor_detail_refreshed", "reason": reason, "role": role, "layout": "56.5", "rows": rows, "equipment_rows": rows, "plain_bytes": len(body)})
						return true
					}
					if !avatarActorDetailRefresh || (!force && actorDetailRefreshed) || len(actorDetailEntryBody) == 0 {
						return true
					}
					rows := wornAvatarsFor(items)
					if !force && len(rows) == 0 {
						// Keep the accepted no-avatar entry path unchanged. Removing the
						// final avatar is force=true and MUST publish the now-empty slots.
						event(map[string]any{"kind": "actor_detail_refresh_skipped", "reason": reason, "why": "no worn avatar rows", "role": role})
						actorDetailRefreshed = true
						return true
					}
					xp, err := store.TotalExperience(context.Background(), role)
					if err != nil {
						event(map[string]any{"kind": "actor_detail_refresh_error", "reason": reason, "role": role, "error": err.Error()})
						return true
					}
					body, err := equipmentDetailBody(actorDetailEntryBody, role, items, currentSkillTrees, xp)
					if err != nil {
						// A partial snapshot would clear unrepresented equipment on the
						// client. Do not publish it and do not erase the saved items.
						event(map[string]any{"kind": "actor_detail_refresh_error", "reason": reason, "role": role, "error": err.Error()})
						return true
					}
					if send(0, 2, body) != nil {
						return false
					}
					actorDetailRefreshed = true
					event(map[string]any{"kind": "actor_detail_refreshed", "reason": reason, "role": role, "rows": len(rows), "equipment_rows": body[actorDetailEquipmentOffset], "plain_bytes": len(body)})
					return true
				}
				// refreshWorn 按当前数据库穿戴状态补发一次 NOTI14 空间3 列表(客户端
				// 14573fc40 分支 14573fe60:actor->vf1F58(slot) 取或建、vf378 直接登记到
				// 名望比较表 14f0d0120)。返回 false 表示连接已失效,调用方应退出。
				refreshWorn := func(reason string, extra map[string]any) bool {
					if selected == nil {
						return true
					}
					items, err := store.Items(context.Background(), selected.ID)
					if err != nil {
						event(map[string]any{"kind": "worn_refresh_error", "error": err.Error(), "reason": reason})
						return true
					}
					// Build all body objects before NOTI14 re-registers the comparison
					// table. Its space-3 branch cannot create missing avatar slots.
					if !refreshActorDetail(reason+"_actor_detail", items, selected.ID, false) {
						return false
					}
					// 逐行判定行尾:空间 3 里如果有**已装备的时装**(物品表类型 ≤ 11),
					// 那条行是 224 字节而不是 212(见 spaceRowsFor)。以前这里写死
					// ItemList(3,…) 的纯 212,身上带时装时会让客户端把后面那条记录的
					// 字节当成块长度读走。
					worn := spaceRowsFor(items, 3)
					if len(worn) > 0 {
						if send(0, 14, gamewire.SpaceItemUpdate(3, worn)) != nil {
							return false
						}
						ev := map[string]any{"kind": reason, "role": selected.ID, "count": len(worn)}
						for k, v := range extra {
							ev[k] = v
						}
						event(ev)
					}
					// 56.5 first-entry path quarantines the legacy full-bag packet in
					// withInventory. Publish the authoritative main inventory (space 0:
					// gold row + every persisted bag row) at the same post-entry moment
					// the town actor and worn rows are refreshed. Without this the client
					// still treats its bag as empty, so the first CMD19 drag reports an
					// occupied slot as id=0 and can become a blind swap on the server.
					gold, goldErr := store.Gold(context.Background(), selected.ID)
					if goldErr != nil {
						event(map[string]any{"kind": "main_inventory_refresh_error", "role": selected.ID, "reason": reason, "error": goldErr.Error()})
						return true
					}
					bagRows := 0
					for _, item := range items {
						if item.Space == 0 {
							bagRows++
						}
					}
					snapshot := gamewire.MainInventorySnapshot(items, gold)
					if send(0, 13, snapshot) != nil {
						return false
					}
					event(map[string]any{"kind": "main_inventory_refreshed", "role": selected.ID, "reason": reason, "bag_rows": bagRows, "gold": gold, "plain_bytes": len(snapshot)})
					return true
				}
				// 装备图鉴的"已登记"状态只来自服务端主动发的两条通知(客户端管理器
				// 唯一数据源,CMD2139 应答成功后也不会重新请包):
				//   NOTI1331 = 头部(日期/概要位图),头 u16 必须回当前角色号;
				//   NOTI2425 = 登记模板表 + 已登记组号表(决定格位点亮与"已登记数/
				//   需要数"计数),组号按当前 PVF 的 adventurecollection.cos 换算。
				// 关键顺序:必须在 CMD2139 应答(0x1440C6360)与 CMD1395 应答之前发出,
				// 因为客户端在这两个应答的处理里会立刻整窗重建格位;通知晚到的话,
				// 格位图标会被随后的局部刷新补上,但"(0/1)"这类计数会定格在重建时
				// 的旧值(2026-09-16 实测:格位有了、计数仍是 0/1)。
				adventureNotify := func(reason string) bool {
					if selected == nil {
						return true
					}
					templates, err := store.AdventureRegisteredTemplates(context.Background(), selected.ID, starter.Source.Checksum)
					if err != nil {
						event(map[string]any{"kind": "adventure_collection_notify_error", "reason": reason, "error": err.Error()})
						return true
					}
					now := time.Now()
					date := uint32(now.Year())*10000 + uint32(now.Month())*100 + uint32(now.Day())
					body, err := gamewire.AdventureCollectionNotify(templates, uint16(selected.ID), date)
					if err != nil {
						event(map[string]any{"kind": "adventure_collection_notify_error", "reason": reason, "error": err.Error()})
						return true
					}
					groups := make([]uint32, 0, len(templates))
					for _, template := range templates {
						if index, ok := adventure.Group(1, template); ok {
							groups = append(groups, index)
						}
					}
					query, err := gamewire.AdventureCollectionQueryNotify(1, templates, groups)
					if err != nil {
						event(map[string]any{"kind": "adventure_collection_notify_error", "reason": reason, "error": err.Error()})
						return true
					}
					if send(0, 1331, body) != nil || send(0, 2425, query) != nil {
						return false
					}
					event(map[string]any{"kind": "adventure_collection_notify_sent", "role": selected.ID, "reason": reason, "templates": templates, "groups": groups, "plain_bytes": len(body) + len(query)})
					return true
				}
				// catalogItem / avatarTypeRow 都定义在 main 的作用域里(见上面与
				// itemclass.go):入口投递与城镇处理器必须用同一份"行尾 u32 要不要带"的判定。
				// saleValue 是出售单价:取物品自身的 [value];游戏目录查不到时(商店商品)
				// 回退到商店目录里同一份 PVF 记录的 [value],缺 [value] 时按与
				// gameplay.SaleValue 相同的既有口径退回 [price];两者都取不到才拒绝。
				saleValue := func(template uint32) (uint32, error) {
					if value, err := gameplay.SaleValue(template); err == nil && value > 0 {
						return value, nil
					}
					if row, ok := shops.ItemByTemplate(template); ok {
						if row.Value > 0 {
							return row.Value, nil
						}
						if row.Price > 0 {
							return row.Price, nil
						}
					}
					return 0, fmt.Errorf("item %d has no source [value]", template)
				}
				roster := func() error {
					rows, e := store.List(context.Background())
					if e != nil {
						return e
					}
					for index := range rows {
						items, err := store.Items(context.Background(), rows[index].ID)
						if err != nil {
							return err
						}
						rows[index].Worn = items
					}
					payload, e := characters.List(rows)
					if e != nil {
						return e
					}
					if e = send(0, 2, payload); e != nil {
						return e
					}
					event(map[string]any{"kind": "character_list_sent", "count": len(rows), "plain_bytes": len(payload)})
					return nil
				}
				enterRole := func(r characters.Role) bool {
					state, err := store.EnsureInitial(context.Background(), r, starter)
					if err != nil {
						event(map[string]any{"kind": "initial_state_error", "error": err.Error()})
						return false
					}
					if err = store.EnsureInitialEquipment(context.Background(), r, starter, gameplay); err != nil {
						event(map[string]any{"kind": "initial_equipment_error", "error": err.Error()})
						return false
					}
					state.RemainingSP, err = store.RemainingSkillPoints(context.Background(), r.ID, r.Level, gameplay)
					if err != nil {
						event(map[string]any{"kind": "skill_points_restore_error", "error": err.Error()})
						return false
					}
					layout, err := store.LoadSkillLayout(context.Background(), r.ID, starter.Source.Checksum)
					if err == nil {
						state.Learned, err = store.LoadLearnedSkills(context.Background(), r.ID, starter.Source.Checksum)
					}
					if err != nil {
						event(map[string]any{"kind": "skill_layout_restore_error", "error": err.Error()})
						return false
					}
					r.TutorialFlags, err = store.TutorialFlags(context.Background(), r.ID, starter.Source.Checksum)
					if err != nil {
						event(map[string]any{"kind": "tutorial_flags_restore_error", "error": err.Error()})
						return false
					}
					storyDigestLevel, err := store.StoryDigestLevel(context.Background(), r.ID)
					if err != nil {
						event(map[string]any{"kind": "story_digest_restore_error", "error": err.Error()})
						return false
					}
					uiGuides, err := store.UIGuides(context.Background(), r.ID)
					if err != nil {
						event(map[string]any{"kind": "ui_guide_restore_error", "error": err.Error()})
						return false
					}
					synopsisIDs, err := store.ReadSynopses(context.Background(), r.ID)
					if err != nil {
						event(map[string]any{"kind": "synopsis_restore_error", "error": err.Error()})
						return false
					}
					filteredSynopsisIDs := make([]int32, 0, len(synopsisIDs))
					for _, id := range synopsisIDs {
						if synopsisCatalog.Has(id) {
							filteredSynopsisIDs = append(filteredSynopsisIDs, id)
						}
					}
					plan, err := prepareEntryFor(c.ServerID, c.ChannelID, c.Type, r, state, starter, hotbar, layout)
					if err != nil {
						event(map[string]any{"kind": "select_rejected", "error": err.Error()})
						return false
					}
					// 角色信息包里的字段打标探针:点券/代币券/欢乐代币券/积分这几个余额
					// 客户端显示为 0,而"库存快照里补货币行"已实测无效(那几条行被当成
					// 装备/物品放进快捷栏),所以它们只可能来自角色信息包。把若干个零区里的
					// u32 分别填成互不相同的数字,进游戏看货币目录显示成哪个数即可定位。
					for _, probe := range wallet.UserInfo {
						for i := range plan {
							if plan[i].Name != probe.Packet {
								continue
							}
							if probe.Offset < 0 || probe.Offset+4 > len(plan[i].Body) {
								event(map[string]any{"kind": "wallet_probe_out_of_range", "packet": probe.Packet, "offset": probe.Offset, "bytes": len(plan[i].Body)})
								continue
							}
							binary.LittleEndian.PutUint32(plan[i].Body[probe.Offset:], probe.Amount)
							event(map[string]any{"kind": "wallet_probe", "packet": probe.Packet, "offset": probe.Offset, "amount": probe.Amount, "note": probe.Guess})
						}
					}
					items, err := store.Items(context.Background(), r.ID)
					if err != nil {
						event(map[string]any{"kind": "inventory_restore_error", "error": err.Error()})
						return false
					}
					xp, err := store.TotalExperience(context.Background(), r.ID)
					if err != nil {
						event(map[string]any{"kind": "experience_restore_error", "error": err.Error()})
						return false
					}
					// 金库容量必须随 entrance 一起下发:客户端 0x146d87c50 用容量换算
					// 库存等级,缺这档时按等级 0 取名字表会越界(见 gamewire.PersonalVault)。
					vaultCapacity, vaultItems, vaultErr := store.Vault(context.Background(), r.ID)
					if vaultErr != nil {
						event(map[string]any{"kind": "vault_restore_error", "error": vaultErr.Error()})
						return false
					}
					plan = withInventory(plan, items, r.Level, xp, vaultContents{Capacity: vaultCapacity, Items: vaultItems}, state.RemainingSP)
					plan, err = withSelectionStateSnapshots(plan, storyDigestLevel, filteredSynopsisIDs, uiGuides)
					if err != nil {
						event(map[string]any{"kind": "selection_state_snapshot_error", "error": err.Error()})
						return false
					}
					for i := range plan {
						if plan[i].Name != "actor_basic" {
							continue
						}
						if gamewire.IsEntry565ActorBasic(plan[i].Body) {
							// 56.5 carries worn items inside actor_basic (mode0) so the
							// native appearance table is populated before the actor is
							// created. Without rows the client falls back to the default
							// unarmed/profession look even though mode1 knows the gear.
							plan[i].Body, err = gamewire.AttachActorBasic565Equipment(plan[i].Body, items)
							if err != nil {
								event(map[string]any{"kind": "appearance_restore_error", "error": err.Error()})
								return false
							}
							wornRows := 0
							for _, it := range items {
								if it.Space == 3 {
									wornRows++
								}
							}
							event(map[string]any{"kind": "actor_basic565_equipment_attached", "role": r.ID, "worn_rows": wornRows, "plain_bytes": len(plan[i].Body)})
						} else {
							plan[i].Body, err = gamewire.BasicWithEquipment(plan[i].Body, r.Name, items)
							if err != nil {
								event(map[string]any{"kind": "appearance_restore_error", "error": err.Error()})
								return false
							}
						}
					}
					profession, err := starter.Profession(r.Profession)
					if err != nil {
						return false
					}
					nextSkillTrees, err := entrySkillTrees(profession, state, hotbar, layout)
					if err != nil {
						event(map[string]any{"kind": "skill_layout_restore_error", "error": err.Error()})
						return false
					}
					route, err := starter.TutorialFor(profession.Job, 0)
					if err != nil {
						return false
					}
					position, err := store.LoadPosition(context.Background(), r.ID, starter.Source.Checksum, characters.Position{Town: route.Town, Area: route.Area, X: route.X, Y: route.Y})
					if err != nil {
						event(map[string]any{"kind": "world_restore_error", "error": err.Error()})
						return false
					}
					if state.BirthStage == "pending" {
						position = characters.Position{Town: route.Town, Area: route.Area, X: route.X, Y: route.Y}
					}
					townSession = &world.Session{Catalog: &wc, Store: store, Role: r, Position: position}
					if state.BirthStage == "complete" {
						savedPosition := position
						projected := false
						channelType := uint32(c.Type)
						if channelTownTable == nil {
							event(map[string]any{"kind": "channel_town_projection_skipped", "role": r.ID, "channel_type": channelType, "reason": "table_unavailable"})
						} else if _, mapped := channelTownTable.Rooms[channelType]; !mapped {
							event(map[string]any{"kind": "channel_town_projection_skipped", "role": r.ID, "channel_type": channelType, "reason": "no_room_mapping"})
						} else {
							completed := map[uint32]bool{}
							var questErr error
							if _, ok := channelTownTable.UnlockQuest(channelType); ok {
								quests, qerr := store.Quests(context.Background(), r.ID, starter.Source.Checksum)
								if qerr != nil {
									questErr = qerr
								} else {
									for _, q := range quests {
										if q.Status == "completed" {
											completed[uint32(q.ID)] = true
										}
									}
								}
							}
							if questErr != nil {
								event(map[string]any{"kind": "channel_town_projection_skipped", "role": r.ID, "channel_type": channelType, "reason": "quest_source_error: " + questErr.Error()})
							} else {
								candidate, ok, reason := channelTownTable.ProjectPosition(savedPosition, channelType, r.Level, r.Growth, state.BirthStage == "complete", completed)
								if !ok {
									event(map[string]any{"kind": "channel_town_projection_skipped", "role": r.ID, "channel_type": channelType, "reason": reason})
								} else {
									townSession.Position = candidate
									if validateErr := townSession.Validate(candidate); validateErr != nil {
										event(map[string]any{"kind": "channel_town_projection_skipped", "role": r.ID, "channel_type": channelType, "reason": "invalid_landing: " + validateErr.Error()})
									} else {
										position = candidate
										townSession.Position = position
										if err = store.SavePosition(context.Background(), r.ID, starter.Source.Checksum, position); err != nil {
											event(map[string]any{"kind": "channel_town_position_save_error", "role": r.ID, "channel_type": channelType, "error": err.Error()})
											return false
										}
										event(map[string]any{"kind": "channel_town_projected", "role": r.ID, "channel_type": channelType, "town": position.Town, "area": position.Area, "x": position.X, "y": position.Y, "source": world.ChannelInfoTablePath})
										projected = true
									}
								}
							}
						}
						if !projected {
							townSession.Position = savedPosition
							position, err = townSession.ReloginPosition()
							if err != nil && channelTownTable != nil && channelTownTable.ContainsTown(savedPosition.Town) {
								if _, mapped := channelTownTable.Rooms[uint32(c.Type)]; !mapped {
									anchor := characters.Position{Town: route.Town, Area: route.Area, X: route.X, Y: route.Y}
									townSession.Position = anchor
									if recovered, recoverErr := townSession.ReloginPosition(); recoverErr == nil {
										position = recovered
										err = nil
										event(map[string]any{"kind": "channel_town_stale_position_recovered", "role": r.ID, "channel_type": uint32(c.Type), "saved_town": savedPosition.Town, "saved_area": savedPosition.Area, "anchor": anchor, "position": position})
									} else {
										townSession.Position = savedPosition
									}
								}
							}
							if err != nil {
								event(map[string]any{"kind": "relogin_position_error", "error": err.Error()})
								return false
							}
							townSession.Position = position
							if err = store.SavePosition(context.Background(), r.ID, starter.Source.Checksum, position); err != nil {
								event(map[string]any{"kind": "relogin_position_save_error", "error": err.Error()})
								return false
							}
							event(map[string]any{"kind": "relogin_seria_position", "position": position})
						}
					}
					if err = townSession.Validate(position); err != nil {
						event(map[string]any{"kind": "world_restore_error", "error": err.Error()})
						return false
					}
					gold, err := store.Gold(context.Background(), r.ID)
					if err != nil {
						return false
					}
					for j := range plan {
						switch plan[j].Name {
						case "actor_placement":
							plan[j].Body = gamewire.UserArea(uint16(r.ID), position.Town, position.Area, position.X, position.Y)
						case "area_actor_binding":
							plan[j].Body = gamewire.AreaUsers(uint16(r.ID), position.Town, position.Area, position.X, position.Y)
						case "inventory_restored":
							rows := []gamewire.ItemRecord{gamewire.GoldRecord(gold)}
							// 本地钱包(点券/积分这类只能由服务端给的余额)跟在金币行后面,
							// 行形状相同、只换格位;数值来自 server/configs/local-wallet.json。
							rows = append(rows, walletRows...)
							for _, i := range items {
								if i.Space == 0 {
									rows = append(rows, gamewire.StoredItemRecord(i))
								}
							}
							plan[j].Body = gamewire.ItemList(0, rows, true)
							expansion, err := store.InventoryExpansion(context.Background(), r.ID)
							if err != nil {
								return false
							}
							binary.LittleEndian.PutUint16(plan[j].Body[1:3], expansion<<3)
						}
					}
					questSession = &quest.Session{ExpertJobs: &experts, Dungeons: &questDungeons, Catalog: &qc, Gameplay: &gameplay, Starter: &starter, Store: store, Role: r, World: townSession}
					deferredBirth = nil
					if state.BirthStage == "pending" {
						plan, deferredBirth, err = splitBirthEntry(plan, r, state, starter, hotbar)
						if err != nil {
							event(map[string]any{"kind": "birth_entry_error", "error": err.Error()})
							return false
						}
					}
					selected = &r
					entryPlanSent := 0
					for _, p := range plan {
						if *skipAreaBinding && p.Name == "area_actor_binding" {
							event(map[string]any{"kind": "entry_packet_skipped", "name": p.Name, "command": p.ID, "reason": "diagnostic_skip_area_binding"})
							continue
						}
						if err = send(p.Kind, p.ID, p.Body); err != nil {
							return false
						}
						if p.Name == "actor_detail" {
							// 入场这份的装备段是空的(与 v95 一致);留一份副本给
							// refreshActorDetail 在场景就绪后补发带时装的那一份用。
							actorDetailEntryBody = append([]byte(nil), p.Body...)
							actorDetailRefreshed = false
						}
						os.WriteFile(filepath.Join(*out, fmt.Sprintf("%s-entry-%s.bin", base, p.Name)), p.Body, 0600)
						event(map[string]any{"kind": "entry_packet_sent", "name": p.Name, "plain_bytes": len(p.Body), "command": p.ID})
						entryPlanSent++
						if *entryLimit > 0 && entryPlanSent >= *entryLimit {
							break
						}
						if *entryGap > 0 {
							time.Sleep(time.Duration(*entryGap) * time.Millisecond)
						}
					}
					if *entryLimit > 0 && entryPlanSent >= *entryLimit {
						event(map[string]any{"kind": "entry_prefix_only", "packets": entryPlanSent, "role": r.ID})
						return true
					}
					// Restore the saved expert module after the actor exists.
					expertState, expertErr := store.ExpertJob(context.Background(), r.ID)
					if expertErr != nil {
						return false
					}
					if expertState.Type != 0 {
						info, err := gamewire.ExpertJobInfo(expertState)
						if err != nil || send(0, 205, info) != nil {
							return false
						}
					}
					// 列表类型打标(已实测会闪退,配置默认留空):各列表有自己的记录形状,
					// 塞主背包形状的记录进去客户端直接崩,所以这段只在配置显式要求时才会发。
					for _, probe := range wallet.ListProbe {
						rows := []gamewire.ItemRecord{gamewire.CurrencyRecord(probe.Slot, 0, probe.Amount)}
						body := gamewire.ItemList(byte(probe.List), rows, false)
						if err = send(0, 13, body); err != nil {
							return false
						}
						event(map[string]any{"kind": "wallet_list_probe", "list": probe.List, "slot": probe.Slot, "amount": probe.Amount, "bytes": len(body)})
					}
					// 点券/代币券/欢乐代币券余额:NOTI53(见 gamewire.CeraBalance 的取证注释)。
					// 数值以数据库为准、初值来自配置(set_cera_v79.py 建列与写初值),
					// 这样界面显示的余额和购买时扣的是同一个数。
					cera, ceraErr := store.Cera(context.Background(), r.ID, wallet.Cera)
					if ceraErr != nil {
						event(map[string]any{"kind": "cera_read_failed", "error": ceraErr.Error()})
						return false
					}
					if err = send(0, 53, gamewire.CeraBalance(cera, wallet.Token, wallet.HappyToken)); err != nil {
						return false
					}
					event(map[string]any{"kind": "cera_balance_sent", "reason": "entry", "role": r.ID, "cera": cera, "token": wallet.Token, "happy_token": wallet.HappyToken})
					// CMD64 应答打标探针:按配置逐条当 kind=1/id=64 发,每条之间留 3 秒,
					// 客户端读到包尾会回报 CMD217(正文含命令号),用它对齐时间判定哪条形状错。
					for index, hexBody := range wallet.CeraShopAckProbe {
						body, decodeErr := hex.DecodeString(strings.TrimSpace(hexBody))
						if decodeErr != nil {
							event(map[string]any{"kind": "cerashop_ack_probe_bad_hex", "index": index, "error": decodeErr.Error()})
							continue
						}
						if index > 0 {
							time.Sleep(3 * time.Second)
						}
						if err = send(1, 64, body); err != nil {
							return false
						}
						event(map[string]any{"kind": "cerashop_ack_probe_sent", "index": index, "bytes": len(body)})
					}
					// NOTI64(通知 64)打标探针:同一条命令号的**通知**处理器是"公告/消息"形状。
					for index, hexBody := range wallet.CeraShopNoticeProbe {
						body, decodeErr := hex.DecodeString(strings.TrimSpace(hexBody))
						if decodeErr != nil {
							event(map[string]any{"kind": "cerashop_notice_probe_bad_hex", "index": index, "error": decodeErr.Error()})
							continue
						}
						if index > 0 {
							time.Sleep(3 * time.Second)
						}
						if err = send(0, 64, body); err != nil {
							return false
						}
						event(map[string]any{"kind": "cerashop_notice_probe_sent", "index": index, "bytes": len(body)})
					}
					selected = &r
					// 装扮栏(空间 1)存货的投递放在进游戏之后(见 entry.go 里 avatarEntryDelivery 的注释):
					// 用主循环的定时器触发,不依赖 CMD63(它不是周期心跳)。
					avatarRowsAt = time.Time{}
					if avatarEntryDelivery || avatarCapacityDelivery {
						avatarRowsAt = time.Now().Add(avatarRowsDelay)
					}
					currentSkillTrees = nextSkillTrees
					tutorialSession, err = tutorial.New(starter, dungeons, r.Profession, uint16(r.ID))
					if err == nil {
						tutorialSession.Store = store
						tutorialSession.Role = r.ID
						tutorialSession.Gameplay = &gameplay
						tutorialSession.RandomOptions = &randomOptions
						tutorialSession.Run = fmt.Sprintf("%s-role-%d", base, r.ID)
						tutorialSession.FatigueLimit = r.Fatigue
						tutorialSession.FatigueUsed = r.FatigueUsed
						tutorialSession.OnClear = questSession.ClearMap
						// Persisted BirthStage=="complete" is written atomically
						// with tutorial_progress.complete=1. Such a role may enter
						// ordinary dungeons, but never restart the first tutorial.
						tutorialSession.Graduated = state.BirthStage == "complete"
						room, e := store.TutorialRoom(context.Background(), r.ID, starter.Source.Checksum)
						if e != nil {
							event(map[string]any{"kind": "tutorial_restore_error", "error": e.Error()})
							return false
						}
						if room != 0 {
							found := false
							for _, candidate := range tutorialSession.Dungeon.Rooms {
								if candidate.ID == room {
									tutorialSession.Room = candidate
									found = true
									break
								}
							}
							if !found {
								event(map[string]any{"kind": "tutorial_restore_error", "error": "stored room absent from source"})
								return false
							}
						}
					}
					if err != nil {
						event(map[string]any{"kind": "tutorial_prepare_error", "error": err.Error()})
					}
					event(map[string]any{"kind": "character_selected", "id": r.ID, "profession": r.Profession, "skills": len(state.Skills), "skill_tree_rows": [2]int{len(nextSkillTrees[0]), len(nextSkillTrees[1])}, "tutorial_graduated": tutorialSession != nil && tutorialSession.Graduated, "world_entry_complete": false})
					// NOTI108: after character selection the official client expects the
					// active-event list. Event-gated legion/raid channels only open when
					// their [open event] / ENABLE_CHANNEL_TAB_EVENT_ID is listed here.
					openEvents := channelOpenEvents565(dirConfig.Script())
					if len(openEvents) > 0 {
						payload108, buildErr := gamewire.ActiveEvents565(openEvents)
						if buildErr != nil {
							event(map[string]any{"kind": "active_events_108_build_error", "error": buildErr.Error()})
						} else if sendErr := send(0, 108, payload108); sendErr != nil {
							event(map[string]any{"kind": "active_events_108_send_error", "error": sendErr.Error()})
						} else {
							event(map[string]any{"kind": "active_events_108_sent", "ids": openEvents, "count": len(openEvents), "plain_bytes": len(payload108)})
						}
					}
					// 565 completed town roles publish the same persisted quest
					// refresh already used by the verified tutorial-landing path
					// (NOTI291/342/21). Roles still inside the first tutorial keep
					// the minimal bootstrap; the shared decision also preserves
					// the legacy 55.9 behaviour.
					if shouldRestoreEntryQuests(len(deferredBirth), actorDetailEntryBody, state.BirthStage) {
						// 登录首次下发任务状态之前先把图鉴类条件已经满足的任务补记
						// (remaining=0),否则客户端任务面板会一直显示条件未完成。
						if changed, settleErr := questSession.SettleAdventureCollection(); settleErr != nil {
							event(map[string]any{"kind": "quest_restore_error", "error": settleErr.Error()})
						} else if changed {
							event(map[string]any{"kind": "adventure_collection_quest_settled", "role": r.ID})
						}
						qp, err := questSession.Refresh()
						if err != nil {
							event(map[string]any{"kind": "quest_restore_error", "error": err.Error()})
							return false
						}
						for _, p := range qp {
							if send(p.Kind, p.ID, p.Body) != nil {
								return false
							}
							event(map[string]any{"kind": p.Name, "command": p.ID, "plain_bytes": len(p.Body)})
						}
					}
					return true
				}
				clearSelectionState := func() {
					selected = nil
					currentSkillTrees = [2][]gamewire.Skill{}
					tutorialSession = nil
					townSession = nil
					questSession = nil
					deferredBirth = nil
					normalGate = false
					landingPending = false
					selectorReturnPending = false
					nextDungeon = nil
					nextDungeonAt = time.Time{}
					wornFallbackAt = time.Time{}
					avatarRowsAt = time.Time{}
					actorDetailEntryBody = nil
					actorDetailRefreshed = false
					entryCombatRefreshPending = false
					wornRefreshPending = false
				}
				for i := 0; ; i++ {
					// The probe lifetime bounds the session; character UI input may
					// legitimately remain idle longer than the old capture timeout.
					// Current card flow auto-selects the free row after four seconds;
					// use the socket deadline as this session's single-threaded timer.
					deadline := autoCardAt
					for _, at := range []time.Time{nextDungeonAt, wornFallbackAt, avatarRowsAt} {
						if !at.IsZero() && (deadline.IsZero() || at.Before(deadline)) {
							deadline = at
						}
					}
					conn.SetReadDeadline(deadline)
					frame, e := gamewire.ReadClient(conn)
					if e != nil {
						if ne, ok := e.(net.Error); ok && ne.Timeout() && !avatarRowsAt.IsZero() && !time.Now().Before(avatarRowsAt) {
							avatarRowsAt = time.Time{}
							if selected != nil {
								if err := deliverAvatarInventory(store, selected.ID, send); err != nil {
									event(map[string]any{"kind": "avatar_delivery_error", "error": err.Error()})
								} else {
									event(map[string]any{"kind": "avatar_delivery_sent", "role": selected.ID})
								}
							}
							continue
						}
						if ne, ok := e.(net.Error); ok && ne.Timeout() && !wornFallbackAt.IsZero() && !time.Now().Before(wornFallbackAt) {
							wornFallbackAt = time.Time{}
							if wornRefreshPending && len(deferredBirth) == 0 && selected != nil && townSession != nil {
								if !refreshWorn("worn_refreshed_after_entry_timer", map[string]any{"position": townSession.Position, "delay_ms": 2500}) {
									return
								}
							}
							continue
						}
						if ne, ok := e.(net.Error); ok && ne.Timeout() && !nextDungeonAt.IsZero() && !time.Now().Before(nextDungeonAt) {
							nextDungeonAt = time.Time{}
							session := nextDungeon
							nextDungeon = nil
							if session == nil || selected == nil {
								continue
							}
							packets, startErr := session.StartAfterResult()
							if startErr != nil {
								event(map[string]any{"kind": "result_next_dungeon_start_error", "error": startErr.Error(), "dungeon": session.Dungeon.ID})
								continue
							}
							tutorialSession = session
							normalGate = true
							for _, p := range packets {
								if send(p.Kind, p.ID, p.Body) != nil {
									return
								}
								os.WriteFile(filepath.Join(*out, fmt.Sprintf("%s-%s.bin", base, p.Name)), p.Body, 0600)
								event(map[string]any{"kind": "next_" + p.Name, "command": p.ID, "plain_bytes": len(p.Body), "dungeon": session.Dungeon.ID, "map": session.Room.ID})
							}
							event(map[string]any{"kind": "result_next_dungeon_started", "role": selected.ID, "dungeon": session.Dungeon.ID, "quest": session.Dungeon.QuestID, "map": session.Room.ID})
							continue
						}
						if ne, ok := e.(net.Error); ok && ne.Timeout() && !autoCardAt.IsZero() && !time.Now().Before(autoCardAt) {
							autoCardAt = time.Time{}
							if tutorialSession == nil {
								continue
							}
							packets, cardErr := tutorialSession.Settlement(71, []byte{0})
							if cardErr != nil {
								event(map[string]any{"kind": "card_auto_select_rejected", "error": cardErr.Error()})
								continue
							}
							for _, p := range packets {
								if send(p.Kind, p.ID, p.Body) != nil {
									return
								}
								event(map[string]any{"kind": "card_auto_" + p.Name, "command": p.ID, "plain_bytes": len(p.Body)})
							}
							continue
						}
						event(map[string]any{"kind": "game_read_end", "error": e.Error()})
						return
					}
					if officialActive {
						reply, summary, pe := officialSession.Process(frame.Raw)
						if pe != nil {
							event(map[string]any{"kind": "official_login_error", "command": frame.ID, "error": pe.Error()})
							return
						}
						if len(reply) > 0 {
							if _, we := conn.Write(reply); we != nil {
								return
							}
						}
						event(map[string]any{"kind": "official_login_step", "command": frame.ID, "plain_bytes": summary.PlainBytes, "reply_bytes": len(reply), "state": officialSession.State(),
							"provider": summary.Provider, "login_flag": summary.LoginFlag, "context": summary.ContextCode, "final_flag": summary.FinalFlag, "version": summary.VersionWords})
						if officialSession.State() == "login-reply-sent" {
							delivery, alreadySent, sendErr := channelInfo565.SendOnce(send)
							if sendErr != nil {
								event(map[string]any{"kind": "channel_info_error", "error": sendErr.Error()})
								return
							}
							if !alreadySent {
								event(map[string]any{
									"kind": "channel_info_sent", "command": 1, "type": 0,
									"server_id": c.ServerID, "channel_id": c.ChannelID,
									"source_type": c.SourceType, "keys_bytes": len(keys),
									"plain_bytes": len(delivery.Body), "seed": delivery.Seed,
									"server_time": delivery.ServerTime,
								})
							}
							officialActive = false
							logged, prechecked, prelogged = true, true, true
						}
						continue
					}
					name := fmt.Sprintf("%s-request-%d-id-%d.bin", base, i, frame.ID)
					os.WriteFile(filepath.Join(*out, name), frame.Raw, 0600)
					event(map[string]any{"kind": "game_request", "command": frame.ID, "type": frame.Kind, "bytes": len(frame.Raw), "fixture": name})
					plain, e := cryptoref.DecryptPayload(keys[:334], frame.ID, frame.Raw[13:])
					if e != nil {
						event(map[string]any{"kind": "decrypt_failed", "command": frame.ID, "error": e.Error()})
						return
					}
					os.WriteFile(filepath.Join(*out, name+".decrypted"), plain, 0600)
					if frame.Kind == 1 && frame.ID == cnlogin56515.CommandGate2496 {
						// After CHANNELINFO activation the client sends another
						// encrypted gate2496 on the already-authenticated game
						// socket. It is a valid Gate2496Request, not an ordinary
						// gameplay command; acknowledge it with the canonical
						// accepted gate reply while keeping the current role
						// login state untouched.
						if _, gateErr := cnlogin56515.DecodeGate2496(plain); gateErr != nil {
							event(map[string]any{"kind": "gate2496_invalid", "error": gateErr.Error()})
						} else {
							reply, replyErr := cnlogin56515.EncodeGateReply(keys[:334], cnlogin56515.CommandGate2496, true, 0)
							if replyErr != nil {
								event(map[string]any{"kind": "gate2496_reply_error", "error": replyErr.Error()})
								return
							}
							if _, writeErr := conn.Write(reply); writeErr != nil {
								return
							}
							event(map[string]any{"kind": "gate2496_reply_sent", "command": 2496, "accepted": true, "plain_bytes": len(plain), "reply_bytes": len(reply)})
							continue
						}
					}
					if frame.Kind == 1 && frame.ID == cnlogin56515.CommandGate1554 && !officialActive {
						// After CHANNELINFO and the character-list exchange the
						// client sends a second Gate1554 (empty account, capacity
						// 64, env 9) on the already-authenticated game socket.
						// Validate it with the structured decoder and answer the
						// canonical accepted gate reply; do not route it to the
						// legacy local-stage1 prelogin shape check below.
						if _, gateErr := cnlogin56515.DecodeGate1554(plain); gateErr != nil {
							event(map[string]any{"kind": "gate1554_invalid", "error": gateErr.Error()})
						} else {
							reply, replyErr := cnlogin56515.EncodeGateReply(keys[:334], cnlogin56515.CommandGate1554, true, 0)
							if replyErr != nil {
								event(map[string]any{"kind": "gate1554_reply_error", "error": replyErr.Error()})
								return
							}
							if _, writeErr := conn.Write(reply); writeErr != nil {
								return
							}
							event(map[string]any{"kind": "gate1554_reply_sent", "command": 1554, "accepted": true, "plain_bytes": len(plain), "reply_bytes": len(reply)})
							continue
						}
					}
					// Poll durable unread state in the existing connection loop. No
					// concurrent socket writer; offline recipients get it after login.
					if selected != nil && frame.ID == 1270 && *clientBuild == "55.9.19.0" {
						oldUsed, _, fatigueErr := store.FatigueState(context.Background(), selected.ID)
						if fatigueErr == nil {
							fatigueErr = store.RefreshDailyFatigue(context.Background(), time.Now())
						}
						if fatigueErr != nil {
							event(map[string]any{"kind": "fatigue_refresh_error", "error": fatigueErr.Error()})
							return
						}
						used, limit, fatigueErr := store.FatigueState(context.Background(), selected.ID)
						if fatigueErr != nil {
							return
						}
						selected.FatigueUsed = used
						selected.Fatigue = limit
						if tutorialSession != nil {
							tutorialSession.FatigueUsed = used
							tutorialSession.FatigueLimit = limit
						}
						if oldUsed != used {
							if send(0, 36, gamewire.FatigueState(used, limit)) != nil {
								return
							}
							event(map[string]any{"kind": "daily_fatigue_reset", "role": selected.ID, "used": used, "limit": limit})
						}
						mails, mailErr := store.Mails(context.Background(), selected.ID)
						if mailErr != nil {
							event(map[string]any{"kind": "mail_alarm_error", "error": mailErr.Error()})
						} else {
							unread := 0
							for _, m := range mails {
								if m.State == 1 {
									unread++
								}
							}
							if mailAlarmRole != selected.ID || mailAlarmCount != unread {
								if send(0, 99, binary.LittleEndian.AppendUint16(nil, uint16(unread))) != nil {
									return
								}
								mailAlarmRole, mailAlarmCount = selected.ID, unread
							}
						}
					}
					if logged && frame.ID == 2285 && len(plain) == 0 {
						//145a27200 EXIT_GAME requests the optional end-session
						//briefing before the actual CMD3 exit confirmation. The
						//current handler14569ae90 requires128 bytes and opens
						//the exit window even with no populated briefing rows.
						//No gameplay reward or progression is granted here.
						body := make([]byte, 129)
						body[0] = 1
						if send(1, 2285, body) != nil {
							return
						}
						event(map[string]any{"kind": "exit_briefing_empty", "scope": "no supported optional content summary; exit confirmation unlocked"})
						continue
					}
					if logged && frame.ID == 2286 {
						if err := gamewire.ValidateExitSummaryRequest(plain); err != nil {
							event(map[string]any{"kind": "exit_summary_rejected", "command": 2286, "error": err.Error()})
							continue
						}
						stats := gamewire.DefaultExitSummaryStatistics()
						body, err := gamewire.ExitSummaryReply(stats)
						if err != nil {
							event(map[string]any{"kind": "exit_summary_encode_error", "command": 2286, "error": err.Error()})
							continue
						}
						if send(1, 2286, body) != nil {
							return
						}
						event(map[string]any{"kind": "exit_summary_sent", "command": 2286, "plain_bytes": len(body), "statistics_bytes": len(stats)})
						continue
					}
					if logged && frame.ID == 7 {
						if err := gamewire.ValidateMenu(7, plain); err != nil {
							event(map[string]any{"kind": "menu_request_rejected", "command": 7, "error": err.Error()})
							continue
						}
						if send(1, 7, gamewire.MenuAck()) != nil {
							return
						}
						clearSelectionState()
						event(map[string]any{"kind": "menu_acknowledged", "command": 7})
						continue
					}
					if logged && frame.ID == 3 {
						if err := gamewire.ValidateMenu(3, plain); err != nil {
							event(map[string]any{"kind": "menu_request_rejected", "command": 3, "error": err.Error()})
							continue
						}
						destination := plain[0]
						if send(1, 3, gamewire.ExitGameReply(gamewire.ExitGameReplyValueDefault)) != nil {
							return
						}
						clearSelectionState()
						event(map[string]any{"kind": "menu_acknowledged", "command": 3, "destination": destination, "plain_bytes": 16})
						event(map[string]any{"kind": "exit_game_reply_sent", "command": 3, "destination": destination, "reply_value": gamewire.ExitGameReplyValueDefault, "plain_bytes": 16, "close": "await_client"})
						// ExitGameCn115.Success is a 16-byte body. The client owns
						// closing the socket (and, for destination==1, channel
						// handoff); wait for EOF/timeout instead of closing first.
						conn.SetReadDeadline(time.Now().Add(5 * time.Second))
						for {
							nextFrame, waitErr := gamewire.ReadClient(conn)
							if waitErr != nil {
								if ne, ok := waitErr.(net.Error); ok && ne.Timeout() {
									event(map[string]any{"kind": "exit_game_wait_timeout", "command": 3, "timeout_ms": 5000})
								} else {
									event(map[string]any{"kind": "exit_game_client_closed", "command": 3, "error": waitErr.Error()})
								}
								return
							}
							event(map[string]any{"kind": "exit_game_unexpected_after_reply", "command": 3, "next_command": nextFrame.ID, "bytes": len(nextFrame.Raw)})
						}
					}
					if frame.ID == 4 && logged {
						r, err := store.Select(context.Background(), plain)
						if err != nil {
							event(map[string]any{"kind": "select_rejected", "error": err.Error()})
							if send(1, 4, characters.Refusal()) != nil {
								return
							}
							continue
						}
						if selected != nil && selected.ID == r.ID {
							event(map[string]any{"kind": "duplicate_selection_ignored", "id": r.ID})
							continue
						}
						if !enterRole(r) {
							return
						}
					}
					if selected != nil && frame.ID == 1417 && frame.Kind == 1 {
						// CINEMATIC_SCENE_SKIP is fire-and-forget in the current
						// EXE: registrations-all has no class-1 receive handler.
						// Never echo this command; the prior [0,3] reply was
						// interpreted as an unrelated state and caused the crash.
						event(map[string]any{"kind": "cinematic_scene_skip_observed", "request_hex": fmt.Sprintf("%x", plain), "reply": "none"})
						continue
					}
					if selected != nil && townSession != nil && frame.ID == 1418 && (tutorialSession == nil || !tutorialSession.Active) {
						packets, err := townSession.PreviousVillage(plain)
						if err != nil {
							event(map[string]any{"kind": "previous_village_rejected", "error": err.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							continue
						}
						for _, p := range packets {
							if send(p.Kind, p.ID, p.Body) != nil {
								return
							}
						}
						if questSession != nil {
							if err = questSession.SettlePosition(); err != nil {
								event(map[string]any{"kind": "quest_position_error", "error": err.Error()})
							}
						}
						event(map[string]any{"kind": "previous_village_sent", "role": selected.ID, "position": townSession.Position})
						continue
					}
					if frame.ID == 72 && selected != nil && tutorialSession != nil && tutorialSession.Normal && tutorialSession.Completed && !tutorialSession.Active && len(plain) >= 3 && plain[0] == 1 && plain[1] == 3 {
						// 结果窗“开始下个任务”(146e620d0(win,3,1))总是先由 1449f50a0 发 {1,1,1} 或
						// {1,2,1},再发 {1,3,1}。v71 实测(06:56:29Z,副本 1000)客户端本地路线无下一张时
						// 第一条就是 {1,2,1},服务端已按返回城镇结束会话;这条只需应答,不再进入结算。
						if send(1, 72, []byte{1, plain[0], plain[1]}) != nil {
							return
						}
						event(map[string]any{"kind": "result_action_ack_after_return", "role": selected.ID})
						continue
					}
					if frame.ID == 2423 && entryCombatRefreshPending && wornRefreshPending && len(deferredBirth) == 0 && selected != nil && townSession != nil && (tutorialSession == nil || !tutorialSession.Active) {
						// 登录后第一条战斗力更新请求:城镇/赛丽亚房间场景已就绪,比较表已重建。
						entryCombatRefreshPending = false
						if !refreshWorn("worn_refreshed_after_combat_value_update", map[string]any{"position": townSession.Position}) {
							return
						}
						// The ready request already triggered delivery. Do not repeat
						// the same entry refresh 2.5 seconds later; CMD35 remains intact.
						if actorDetailRefreshed || !avatarActorDetailRefresh {
							wornFallbackAt = time.Time{}
						}
					}
					if selected != nil && townSession != nil && (frame.ID == 35 || frame.ID == 36) && (tutorialSession == nil || !tutorialSession.Active) {
						if landingPending && frame.ID == 36 {
							r, err := gamewire.DecodeAreaChange(plain)
							route := tutorialSession.Route
							if err != nil || r.Town != route.Town || r.Area != route.Area || r.X != route.X || r.Y != route.Y {
								event(map[string]any{"kind": "tutorial_return_request_rejected", "request_hex": fmt.Sprintf("%x", plain)})
								continue
							}
							if send(1, 36, []byte{1}) != nil {
								return
							}
							for _, p := range townSession.Placement() {
								if send(p.Kind, p.ID, p.Body) != nil {
									return
								}
							}
							landingPending = false
							qp, err := questSession.Refresh()
							if err != nil {
								return
							}
							for _, p := range qp {
								if send(p.Kind, p.ID, p.Body) != nil {
									return
								}
							}
							event(map[string]any{"kind": "tutorial_landed_at_source_town", "position": townSession.Position})
							continue
						}
						if frame.ID == 35 && wornRefreshPending && len(deferredBirth) == 0 {
							// 第一条城镇位置更新只在场景激活后出现,此时比较表已被清空重建。
							wornRefreshPending = false
							if !refreshWorn("worn_refreshed_after_town_activation", map[string]any{"position": townSession.Position}) {
								return
							}
							// 客户端图鉴管理器每次登录都是空的,落城就绪后主动补发一次
							// NOTI1331,保证重登后已登记的格位依然点亮。
							if !adventureNotify("after_town_activation") {
								return
							}
						}
						packets, err := townSession.Handle(frame.ID, plain)
						if err != nil {
							event(map[string]any{"kind": "town_request_rejected", "command": frame.ID, "error": err.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							if frame.ID == 36 {
								r, e := gamewire.DecodeAreaChange(plain)
								if e == nil {
									if send(1, 36, gamewire.AreaFailure(4, r.Town, r.Area)) != nil {
										return
									}
								}
							}
							continue
						}
						for _, p := range packets {
							if send(p.Kind, p.ID, p.Body) != nil {
								return
							}
							event(map[string]any{"kind": p.Name, "command": p.ID, "position": townSession.Position})
						}
						if questSession != nil {
							if err = questSession.SettlePosition(); err != nil {
								event(map[string]any{"kind": "quest_position_error", "error": err.Error()})
							}
						}
					}
					if selected != nil && townSession != nil && frame.ID == 1418 && (tutorialSession == nil || !tutorialSession.Active) {
						packets, err := townSession.PreviousVillage(plain)
						if err != nil {
							event(map[string]any{"kind": "previous_village_rejected", "error": err.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							continue
						}
						for _, packet := range packets {
							if send(packet.Kind, packet.ID, packet.Body) != nil {
								return
							}
						}
						if questSession != nil {
							questSession.World = townSession
							if err = questSession.SettlePosition(); err != nil {
								event(map[string]any{"kind": "quest_position_error", "error": err.Error()})
							}
						}
						event(map[string]any{"kind": "previous_village_sent", "role": selected.ID, "position": townSession.Position})
						continue
					}
					if selected != nil && questSession != nil && frame.ID >= 31 && frame.ID <= 34 {
						packets, err := questSession.Handle(frame.ID, plain)
						if err != nil {
							event(map[string]any{"kind": "quest_request_rejected", "command": frame.ID, "error": err.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							if send(1, frame.ID, []byte{0, 19, 0}) != nil {
								return
							}
							continue
						}
						expertChanged := false
						for _, p := range packets {
							expertChanged = expertChanged || p.Name == "expert_profession_changed"
						}
						if expertChanged {
							var info []byte
							currentSkillTrees, info, err = expertSkills55(store, questSession.Role, starter, gameplay, hotbar)
							if err != nil {
								event(map[string]any{"kind": "expert_refresh_error", "error": err.Error()})
								return
							}
							if send(0, 19, info) != nil {
								return
							}
							for i := range packets {
								if packets[i].Kind == 1 && packets[i].ID == 34 {
									b := packets[i].Body
									packets[i].Body, err = gamewire.ExpertQuestFinished(binary.LittleEndian.Uint16(b[1:]), binary.LittleEndian.Uint32(b[4:]), currentSkillTrees)
									if err != nil {
										return
									}
								}
							}
						}
						for _, p := range packets {
							if send(p.Kind, p.ID, p.Body) != nil {
								return
							}
							event(map[string]any{"kind": p.Name, "command": p.ID, "plain_bytes": len(p.Body)})
						}
					}
					if selected != nil && townSession != nil && frame.ID == 132 && (normalGate || selectorReturnPending) && (tutorialSession == nil || !tutorialSession.Active) {
						packets, err := townSession.ReturnFromSelector(plain)
						if err != nil {
							event(map[string]any{"kind": "selector_return_rejected", "error": err.Error()})
							continue
						}
						for _, p := range packets {
							if send(p.Kind, p.ID, p.Body) != nil {
								return
							}
						}
						normalGate = false
						selectorReturnPending = true
						event(map[string]any{"kind": "selector_return_sent", "role": selected.ID, "position": townSession.Position})
						continue
					}
					if selectorReturnPending && frame.ID == 37 {
						valid := len(plain) == 16
						for _, v := range plain {
							valid = valid && v == 0
						}
						if !valid {
							event(map[string]any{"kind": "selector_return_loading_rejected"})
							continue
						}
						if send(1, 37, []byte{1}) != nil {
							return
						}
						selectorReturnPending = false
						event(map[string]any{"kind": "selector_return_loaded"})
						continue
					}
					if selected != nil && townSession != nil && consumeSelectorReturnFinalizer(&selectorReturnPending, frame.ID, plain) {
						event(map[string]any{"kind": "selector_return_finalized", "role": selected.ID, "response": "none"})
						continue
					}
					if selected != nil && townSession != nil && frame.ID == 15 && len(plain) == 8 && binary.LittleEndian.Uint32(plain) == 0 {
						a := wc.Areas[catalog.AreaKey(townSession.Position.Town, townSession.Position.Area)]
						// An odyssey character opens its own level list instead of
						// walking to a source dungeon gate, so the odyssey mode owns
						// this prepare request wherever the client sends it. The
						// ordinary path keeps the source gate requirement.
						odysseyGate := odyssey.Ready && selected.Mode == characters.CharacterModeOdyssey
						if a.Kind != "[dungeon gate]" && !odysseyGate {
							event(map[string]any{"kind": "normal_gate_rejected", "reason": "not in source dungeon gate"})
							send(1, 15, []byte{0, 4, 0})
							continue
						}
						normalGate = true
						selectorReturnPending = false
						if send(1, 15, []byte{1}) != nil || send(0, 27, make([]byte, 45)) != nil {
							return
						}
						event(map[string]any{"kind": "normal_dungeon_gate_prepared"})
						continue
					}
					// Arad Odyssey: the odyssey client picks a tier from its own
					// level list (aradodyssey.etc [dungeon list by level]) rather
					// than from a story quest, so its selection is answered from the
					// odyssey catalog. Every other character keeps the story path
					// below, and a failed lookup falls through to it unchanged.
					if selected != nil && questSession != nil && odyssey.Ready && selected.Mode == characters.CharacterModeOdyssey && frame.ID == 16 && len(plain) >= 4 {
						if tutorialSession != nil && tutorialSession.Active {
							if send(1, 16, []byte{0, 4, 0}) != nil {
								return
							}
							event(map[string]any{"kind": "odyssey_dungeon_rejected", "reason": "already in an active dungeon"})
							continue
						}
						chosen, chooseErr := odyssey.Choose(plain, questSession.Role.Level)
						if chooseErr != nil {
							event(map[string]any{"kind": "odyssey_dungeon_rejected", "dungeon": binary.LittleEndian.Uint32(plain), "reason": chooseErr.Error()})
							send(1, 16, []byte{0, 4, 0})
							continue
						}
						session, err := tutorial.NewQuestDungeon(chosen, uint16(selected.ID))
						if err != nil {
							return
						}
						session.Store = store
						session.Role = selected.ID
						session.Gameplay = &gameplay
						session.RandomOptions = &randomOptions
						// Clearing a tier is what grants the next level, so the source
						// level write hangs off the same clear owner the story dungeons
						// use. Store.AddExperience keeps one authority for the level and
						// its event key makes a replayed clear a no-op.
						tier := chosen.ID
						session.OnClear = func(mapID uint32) error {
							if err := questSession.ClearMap(mapID); err != nil {
								return err
							}
							level, items, err := odyssey.Advance(context.Background(), store, gameplay, selected.ID, tier, questSession.Role.Level)
							if err != nil {
								return err
							}
							if level != questSession.Role.Level {
								questSession.Role.Level = level
								if townSession != nil {
									townSession.Role.Level = level
								}
								event(map[string]any{"kind": "odyssey_level_granted", "role": selected.ID, "dungeon": tier, "level": level})
							}
							for _, item := range items {
								event(map[string]any{"kind": "odyssey_level_reward", "role": selected.ID, "level": level, "item": item})
							}
							return nil
						}
						session.Run = fmt.Sprintf("%s-odyssey-%d", base, time.Now().UnixNano())
						session.FatigueLimit = selected.Fatigue
						session.FatigueUsed = selected.FatigueUsed
						tutorialSession = session
						event(map[string]any{"kind": "odyssey_dungeon_selected", "role": selected.ID, "dungeon": chosen.ID, "level": questSession.Role.Level, "map": session.Room.ID})
					}
					if selected != nil && questSession != nil && normalGate && frame.ID == 16 && len(plain) >= 4 {
						id := binary.LittleEndian.Uint32(plain)
						if tutorialSession != nil && tutorialSession.Active {
							if send(1, 16, []byte{0, 4, 0}) != nil {
								return
							}
							event(map[string]any{"kind": "quest_dungeon_rejected", "reason": "already in an active dungeon"})
							continue
						}
						qs, err := store.Quests(context.Background(), selected.ID, starter.Source.Checksum)
						if err != nil {
							return
						}
						accepted := map[uint16]bool{}
						for _, q := range qs {
							if q.Status == "accepted" {
								accepted[q.ID] = true
							}
						}
						chosen, chooseErr := chooseStoryMaze(questDungeons, plain, accepted, questSession.Role.Level)
						if chooseErr != nil {
							event(map[string]any{"kind": "quest_dungeon_rejected", "dungeon": id, "reason": chooseErr.Error()})
							send(1, 16, []byte{0, 4, 0})
							continue
						}
						tutorialSession, err = tutorial.NewQuestDungeon(chosen, uint16(selected.ID))
						if err != nil {
							return
						}
						tutorialSession.Store = store
						tutorialSession.Role = selected.ID
						tutorialSession.Gameplay = &gameplay
						tutorialSession.RandomOptions = &randomOptions
						tutorialSession.OnClear = questSession.ClearMap
						tutorialSession.Run = fmt.Sprintf("%s-normal-%d", base, time.Now().UnixNano())
						tutorialSession.FatigueLimit = selected.Fatigue
						tutorialSession.FatigueUsed = selected.FatigueUsed
					}
					if selected != nil && townSession != nil && frame.ID == 42 && len(plain) == 0 {
						if tutorialSession == nil || !tutorialSession.Active {
							continue
						}
						if !tutorialSession.Normal {
							// CMD42 is the client's first-tutorial completion return.
							// Scripted profession intros may never set Completed on the
							// server; persisting only the combat-marker case sent those
							// roles to town without saving completion, so every later
							// selection restarted the tutorial.
							combatMarker := tutorialSession.Completed
							position, err := finishTutorialReturn(context.Background(), store, starter.Source.Checksum, tutorialSession)
							if err != nil {
								event(map[string]any{"kind": "tutorial_finish_error", "error": err.Error()})
								continue
							}
							townSession.Position = position
							landingPending = true
							normalGate = false
							if send(1, 42, []byte{1}) != nil {
								return
							}
							state := binary.LittleEndian.AppendUint16([]byte{1}, uint16(selected.ID))
							state = append(state, 0)
							if send(0, 3, state) != nil {
								return
							}
							event(map[string]any{"kind": "tutorial_completion_committed", "landing": position, "combat_marker": combatMarker})
							continue
						}
						tutorialSession.Active = false
						normalGate = false
						if send(1, 42, []byte{1}) != nil {
							return
						}
						state := binary.LittleEndian.AppendUint16([]byte{1}, uint16(selected.ID))
						state = append(state, 0)
						if send(0, 3, state) != nil {
							return
						}
						for _, p := range townSession.Placement() {
							if send(p.Kind, p.ID, p.Body) != nil {
								return
							}
						}
						if questSession != nil {
							total, err := store.TotalExperience(context.Background(), selected.ID)
							if err != nil {
								return
							}
							questSession.Role.Level = gameplay.Level(total)
							townSession.Role.Level = questSession.Role.Level
							qp, err := questSession.Refresh()
							if err != nil {
								return
							}
							for _, p := range qp {
								if send(p.Kind, p.ID, p.Body) != nil {
									return
								}
							}
						}
						event(map[string]any{"kind": "dungeon_return_to_town", "position": townSession.Position})
						continue
					}
					if selected != nil && frame.ID == 29 {
						if len(deferredBirth) > 0 || tutorialSession != nil && tutorialSession.Active {
							if send(1, 29, characters.Refusal()) != nil {
								return
							}
							event(map[string]any{"kind": "skill_purchase_rejected", "error": "learning requires a loaded town actor"})
							continue
						}
						next, packets, err := purchaseSkillPlan(store, *selected, starter, gameplay, hotbar, currentSkillTrees, plain)
						if err != nil {
							event(map[string]any{"kind": "skill_purchase_rejected", "error": err.Error()})
							if send(1, 29, characters.Refusal()) != nil {
								return
							}
							continue
						}
						currentSkillTrees = next
						for _, p := range packets {
							if send(p.Kind, p.ID, p.Body) != nil {
								return
							}
							os.WriteFile(filepath.Join(*out, base+"-"+p.Name+".bin"), p.Body, 0600)
						}
						event(map[string]any{"kind": "skill_purchase_saved", "role": selected.ID, "request_hex": fmt.Sprintf("%x", plain)})
						continue
					}
					if selected != nil && frame.ID == 1395 {
						advReq, advErr := gamewire.DecodeAdventureInfoRequest(plain)
						if advErr != nil || advReq.RoleID != selected.ID {
							event(map[string]any{"kind": "adventure_info_rejected", "request_hex": fmt.Sprintf("%x", plain), "error": fmt.Sprint(advErr)})
							continue
						}
						if advReq.Version == "565" {
							// 565 request uses u32 role id + 12 zero bytes. The old
							// 5534-byte roster reply is not accepted by the 565
							// client, so do not answer with it; wait for the real
							// 565 response layout (see 阻塞.md BLK-03).
							event(map[string]any{"kind": "adventure_info_565_deferred", "role": selected.ID, "request_hex": fmt.Sprintf("%x", plain)})
							continue
						}
						roles, err := store.List(context.Background())
						if err != nil {
							event(map[string]any{"kind": "adventure_info_error", "error": err.Error()})
							continue
						}
						body, err := gamewire.AdventureInfo(uint16(selected.ID), roles)
						if err != nil {
							event(map[string]any{"kind": "adventure_info_error", "error": err.Error()})
							continue
						}
						// 先补发登记状态再回应答:客户端在这个应答的处理里就会重建
						// 图鉴格位,通知必须已经在本地管理器里。
						if !adventureNotify("before_adventure_info") {
							return
						}
						if send(1, 1395, body) != nil {
							return
						}
						event(map[string]any{"kind": "adventure_info_sent", "role": selected.ID, "plain_bytes": len(body)})
						continue
					}
					if selected != nil && frame.ID == 2139 {
						// 冒险图鉴"添加装备"。此前服务端对 CMD2139 完全不应答,
						// 客户端 1440c6360 收不到任何东西,按钮就"没反应"。
						request, err := characters.DecodeAdventureRegistration(plain)
						if err == nil && (len(deferredBirth) > 0 || tutorialSession != nil && tutorialSession.Active) {
							err = fmt.Errorf("adventure collection registration requires a loaded town actor")
						}
						// v67/v70 两次实测该字段都是 1,且登记对象都取自背包;
						// 出现其它值说明是本版本尚未取证的空间,拒绝而不是猜。
						if err == nil && (request.Space != 1 || request.Kind != 0) {
							err = fmt.Errorf("unverified adventure collection space %d/%d", request.Space, request.Kind)
						}
						var template uint32
						if err == nil {
							template, err = store.RegisterAdventureCollectionItem(context.Background(), selected.ID, starter.Source.Checksum, request)
						}
						var items []characters.Item
						var gold uint32
						if err == nil {
							items, err = store.Items(context.Background(), selected.ID)
						}
						if err == nil {
							gold, err = store.Gold(context.Background(), selected.ID)
						}
						if err != nil {
							event(map[string]any{"kind": "adventure_registration_rejected", "error": err.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							if send(1, 2139, characters.Refusal()) != nil {
								return
							}
							continue
						}
						// 2026-09-16 v78:登记成功即按确认框原文消耗装备(RegisterAdventureCollection
						// Item 在同一事务里删除该格并写登记表),图鉴点亮由服务端主动发的
						// NOTI1331 + NOTI2425 完成。两条通知必须**先于**应答发出:客户端在
						// 应答(0x1440C6360)里就整窗重建格位,通知晚到会让"(0/1)"计数
						// 定格在重建时的旧值、任务条件也判定不通过。
						if !adventureNotify("before_registration_ack") {
							return
						}
						if send(1, 2139, gamewire.AdventureCollectionRegistered()) != nil ||
							send(0, 13, gamewire.MainInventorySnapshot(items, gold)) != nil {
							return
						}
						event(map[string]any{"kind": "adventure_registration_saved", "role": selected.ID, "slot": request.Slot, "template": template})
						if questSession != nil {
							// 登记已由服务端确认:把"登记装备"类任务的条件记账推进
							// (remaining=0)。客户端不能本地判定图鉴条件,只有服务端
							// 把进度记上,任务面板才会允许交任务(否则死锁)。
							if changed, advErr := questSession.SettleAdventureCollection(); advErr != nil {
								event(map[string]any{"kind": "adventure_registration_quest_progress_error", "error": advErr.Error()})
							} else if changed {
								event(map[string]any{"kind": "adventure_registration_quest_progressed", "role": selected.ID, "template": template})
							}
							qp, questErr := questSession.Refresh()
							if questErr != nil {
								event(map[string]any{"kind": "adventure_registration_quest_refresh_error", "error": questErr.Error()})
								continue
							}
							for _, p := range qp {
								if send(p.Kind, p.ID, p.Body) != nil {
									return
								}
							}
						}
						continue
					}
					if selected != nil && frame.ID == 21 && frame.Kind == 1 {
						// 商店购买(NPC 商店,含赛利亚/铁匠等)。客户端确认框按下购买后发
						// CMD21:itemIndex=模板号、data=数量、shopIndex=itemshop.lst 商店号、
						// npcIndex=[NPC]、packetType=7/9/10、slotId=[item] 格号。
						// 商店号、NPC、格号、模板号四项必须与当前 PVF 商店目录同时对上才成交,
						// 单价/耐久/堆叠上限也全部取自该目录,不按客户端给的值臆造。
						request, err := characters.DecodeBuyRequest(plain)
						var shopItem catalog.ShopItem
						if err == nil {
							shopItem, err = shops.Item(request.Shop, int32(request.NPC), request.Slot, request.Template)
						}
						if err == nil && len(deferredBirth) > 0 {
							err = fmt.Errorf("buy request while the town actor is still loading")
						}
						if err == nil && shopItem.PurchasePending != "" {
							err = fmt.Errorf("shop exchange not supported: %s", shopItem.PurchasePending)
						}
						if err == nil && shopItem.MinimumLevel > 0 && int32(selected.Level) < shopItem.MinimumLevel {
							err = fmt.Errorf("shop item requires level %d, character is %d", shopItem.MinimumLevel, selected.Level)
						}
						if err == nil {
							// 实测(2026-09-16,商店 15/(r)EquipmentShop7 格 9 装备):
							// 客户端装备购买把 data 发 0——这一格不是装备的数量。装备按
							// 目录里 stackable.lst/equipment.lst 的归属判定单件成交,
							// 可堆叠商品才用 data 作为数量。
							if request.Quantity == 0 {
								request.Quantity = 1
							}
						}
						var slotMin, slotMax uint16
						if err == nil && shopItem.Stackable {
							// 可堆叠商品必须放进它该在的那一页:[material] 121-176、
							// [waste] 65-120(与背包整理的格位规则同源)。未取证的
							// 种类宁可拒绝,也不能放进错页——那会让客户端判定
							// "该格不允许此物品",之后连拖动都做不了。
							var ok bool
							if slotMin, slotMax, ok = characters.StackableSlotRange(shopItem.Kind); !ok {
								err = fmt.Errorf("shop item %d kind %q has no sourced bag page", request.Template, shopItem.Kind)
							}
						}
						var purchased characters.PurchasedItem
						var gold uint32
						var secondaryCurrency uint32
						var preservedCera uint32
						if err == nil {
							secondaryCurrency, err = store.SecondaryCurrency(context.Background(), selected.ID)
						}
						if err == nil {
							preservedCera, err = store.StoredCera(context.Background(), selected.ID)
						}
						if err == nil {
							origin := fmt.Sprintf("shop:%d:%d:%d:%d", request.Shop, request.NPC, request.Slot, time.Now().UnixNano())
							purchased, gold, err = store.BuyItem(context.Background(), selected.ID, origin, request, shopItem.Price, shopItem.Durability, shopItem.Stackable, shopItem.StackLimit, slotMin, slotMax, shopItem.PurchaseMaterials...)
						}
						if err != nil {
							event(map[string]any{"kind": "buy_rejected", "error": err.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							// 失败也要回包:与出售同样的教训,客户端在等待应答,
							// 不回包购买确认框会一直挂着。
							if send(1, 21, characters.Refusal()) != nil {
								return
							}
							message := strings.ReplaceAll(strings.ReplaceAll(itemUseRefusal(err, itemNames), "开启", "购买"), "礼盒", "材料或金币")
							if body, e := gamewire.SystemNotice(uint16(selected.ID), message); e == nil {
								if send(0, 12, body) != nil {
									return
								}
							}
							continue
						}
						// 应答里已经带了成交物品的 212 字节记录,客户端据此加入背包;
						// 再补一份全背包快照会让客户端整表重建并跳到新物品所在页
						// (实测:买可堆叠物品后界面总跳到材料页),所以购买不再补发。
						if send(1, 21, gamewire.BoughtItem(gold, purchased.Item, secondaryCurrency, preservedCera)) != nil {
							return
						}
						if len(shopItem.PurchaseMaterials) > 0 {
							items, e := store.Items(context.Background(), selected.ID)
							if e != nil {
								return
							}
							if send(0, 13, gamewire.MainInventorySnapshot(items, gold)) != nil {
								return
							}
							event(map[string]any{"kind": "shop_material_purchase_committed", "role": selected.ID, "template": request.Template, "quantity": request.Quantity, "materials": shopItem.PurchaseMaterials})
						}
						event(map[string]any{"kind": "buy_settled", "role": selected.ID, "shop": request.Shop, "npc": request.NPC, "slot": request.Slot, "template": request.Template, "quantity": request.Quantity, "spent": purchased.Spent, "gold": gold, "source_price": shopItem.Price, "durability": shopItem.Durability, "stackable": shopItem.Stackable, "script": shopItem.Script})
						continue
					}
					if selected != nil && frame.Kind == 1 && frame.ID == 507 {
						dungeon := tutorialSession != nil && tutorialSession.Active
						if dungeon && !tutorialSession.Loaded {
							event(map[string]any{"kind": "fatigue_potion_rejected", "error": "dungeon not loaded"})
							continue
						}
						packets, used, limit, err := useFatiguePotion55(store, selected.ID, plain, fatiguePotions, dungeon)
						if err != nil {
							event(map[string]any{"kind": "fatigue_potion_rejected", "error": err.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							continue
						}
						selected.FatigueUsed = used
						selected.Fatigue = limit
						if tutorialSession != nil {
							tutorialSession.FatigueUsed = used
							tutorialSession.FatigueLimit = limit
						}
						for _, packet := range packets {
							if send(packet.Kind, packet.ID, packet.Body) != nil {
								return
							}
							event(map[string]any{"kind": packet.Name, "role": selected.ID, "used": used, "limit": limit})
						}
						continue
					}
					if selected != nil && frame.Kind == 1 && frame.ID == 400 {
						packets, err := upgradeVault55(store, selected.ID, plain, tutorialSession != nil && tutorialSession.Active)
						if err != nil {
							event(map[string]any{"kind": "vault_upgrade_rejected", "error": err.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							if send(1, 400, characters.Refusal()) != nil {
								return
							}
							notice, noticeErr := gamewire.SystemNotice(uint16(selected.ID), err.Error())
							if noticeErr != nil || send(0, 12, notice) != nil {
								return
							}
							continue
						}
						for _, packet := range packets {
							if send(packet.Kind, packet.ID, packet.Body) != nil {
								return
							}
							event(map[string]any{"kind": packet.Name, "role": selected.ID})
						}
						continue
					}
					if selected != nil && frame.Kind == 1 && frame.ID == 422 {
						var err error
						var item characters.Item
						var level uint16
						if len(plain) != 8 || tutorialSession != nil && tutorialSession.Active {
							err = fmt.Errorf("invalid inventory expansion request")
						} else {
							for _, b := range plain[2:] {
								if b != 0 {
									err = fmt.Errorf("nonzero inventory expansion padding")
								}
							}
							if err == nil {
								item, level, err = store.UpgradeInventory(context.Background(), selected.ID, binary.LittleEndian.Uint16(plain))
							}
						}
						if err != nil {
							event(map[string]any{"kind": "inventory_expansion_rejected", "error": err.Error()})
							if send(0, 297, []byte{0, 1, 0, 0}) != nil {
								return
							}
							notice, noticeErr := gamewire.SystemNotice(uint16(selected.ID), err.Error())
							if noticeErr != nil || send(0, 12, notice) != nil {
								return
							}
							continue
						}
						row := gamewire.StoredItemRecord(item)
						if item.Quantity == 0 {
							row = gamewire.EmptyItemRecord(item.Slot)
						}
						if send(0, 14, gamewire.ItemList(0, []gamewire.ItemRecord{row}, false)) != nil {
							return
						}
						items, err := store.Items(context.Background(), selected.ID)
						if err != nil {
							return
						}
						gold, err := store.Gold(context.Background(), selected.ID)
						if err != nil {
							return
						}
						if send(0, 13, gamewire.MainInventorySnapshot(items, gold)) != nil {
							return
						}
						// Native registration14576b300: result is NOTI297, not CMD422.
						if send(0, 297, []byte{byte(level)}) != nil {
							return
						}
						event(map[string]any{"kind": "inventory_expanded", "role": selected.ID, "level": level})
						continue
					}
					if selected != nil && frame.Kind == 1 && frame.ID == commandUpgradeTicket {
						// 56.5.15.0 CMD80: upgrade/amplification ticket and 2B paid upgrade use.
						// 2A fixed/portable tickets + 2B paid/safe materials; 2C potion
						// bonuses are read by portable/paid non-safe rolls.
						if len(frame.Raw) < 37 || (len(frame.Raw)-13)%4 != 0 {
							event(map[string]any{"kind": "upgrade_80_silent_drop", "role": selected.ID,
								"frame_bytes": len(frame.Raw), "error": "op80 frame length gate (<37 or non-4-aligned)"})
							continue
						}
						frameSequence := uint16(0)
						if len(frame.Raw) >= 13 {
							frameSequence = binary.LittleEndian.Uint16(frame.Raw[11:13])
						}
						job := ""
						if prof, profErr := starter.Profession(selected.Profession); profErr == nil {
							job = prof.Job
						}
						outcome := processUpgradeTicket80(context.Background(), store, upgradeTickets, selected.ID, int(selected.Level), job, plain, frameSequence, time.Now(), nil)
						if send(1, frame.ID, outcome.Response) != nil {
							return
						}
						rewardEvents := make([]map[string]any, 0, len(outcome.Rewards))
						for _, reward := range outcome.Rewards {
							rewardEvents = append(rewardEvents, map[string]any{
								"slot": reward.Slot, "template": reward.Item, "count": reward.Count,
							})
						}
						baseEvent := map[string]any{
							"role": selected.ID, "frame_sequence": frameSequence,
							"request_hex": fmt.Sprintf("%x", plain), "response_hex": fmt.Sprintf("%x", outcome.Response),
							"key": outcome.Key, "request_hash": outcome.RequestHash,
							"mode": outcome.Mode, "method": outcome.Method,
							"previous_level": outcome.PreviousLevel, "new_level": outcome.NewLevel,
							"failure_result": outcome.OutputFailureResult, "won": outcome.Won,
							"chance": outcome.Chance, "roll": outcome.Roll,
							"source_slot": outcome.SourceSlot, "source_item": outcome.SourceItem,
							"source_before": outcome.SourceBefore, "remaining": outcome.Remaining,
							"consumed_protection_slot": outcome.ConsumedProtection,
							"protection_item":          outcome.ProtectionItem,
							"target_space":             outcome.TargetSpace, "target_slot": outcome.TargetSlot,
							"target_item": outcome.TargetItem, "gold": outcome.Gold,
							"paid": outcome.Paid, "safe": outcome.Safe,
							"chance_base": outcome.ChanceBase, "potion_item": outcome.PotionItem,
							"potion_bonus": outcome.PotionBonus, "gold_before": outcome.GoldBefore,
							"gold_cost":              outcome.GoldCost,
							"failure_counter_before": outcome.FailureCounterBefore,
							"failure_counter_after":  outcome.FailureCounterAfter,
							"material_count":         outcome.MaterialCount,
							"destroyed":              outcome.Destroyed,
							"rewards":                rewardEvents,
							"replayed":               outcome.Replayed,
						}
						switch {
						case outcome.Committed:
							baseEvent["kind"] = "upgrade_80_ok"
							event(baseEvent)
							if outcome.Replayed {
								event(map[string]any{"kind": "upgrade_80_replay", "role": selected.ID, "key": outcome.Key, "replayed": true,
									"response_hex": fmt.Sprintf("%x", outcome.Response)})
							}
						case outcome.Unsupported:
							baseEvent["kind"] = "upgrade_80_unsupported"
							baseEvent["error"] = outcome.Err
							event(baseEvent)
						case outcome.Rejected:
							baseEvent["kind"] = "upgrade_80_rejected"
							baseEvent["error"] = outcome.Err
							event(baseEvent)
						default:
							baseEvent["kind"] = "upgrade_80_failed"
							baseEvent["error"] = outcome.Err
							event(baseEvent)
						}
						if outcome.Committed && outcome.Destroyed && !outcome.Replayed {
							event(map[string]any{
								"kind": "upgrade_80_destroyed", "role": selected.ID,
								"target_space": outcome.TargetSpace, "target_slot": outcome.TargetSlot,
								"target_item":    outcome.TargetItem,
								"previous_level": outcome.PreviousLevel, "new_level": outcome.NewLevel,
								"failure_result": outcome.FailureResult,
								"gold_cost":      outcome.GoldCost,
								"material_item":  outcome.SourceItem, "material_count": outcome.MaterialCount,
								"rewards": rewardEvents, "guarantee": true,
							})
							notice := gamewire.EncodeDestructionNotice()
							if send(0, 488, notice) != nil {
								return
							}
							event(map[string]any{
								"kind": "upgrade_80_destruction_notice_sent", "role": selected.ID,
								"command": 488, "plain_bytes": len(notice),
							})
						}
						latest, listErr := store.Items(context.Background(), selected.ID)
						if listErr != nil {
							event(map[string]any{"kind": "upgrade_80_refresh_error", "role": selected.ID, "error": listErr.Error()})
							continue
						}
						goldNow, goldErr := store.Gold(context.Background(), selected.ID)
						if goldErr != nil {
							event(map[string]any{"kind": "upgrade_80_refresh_error", "role": selected.ID, "error": goldErr.Error()})
							goldNow = outcome.Gold
						}
						slots, hasSlots := gamewire.UpgradeTicketSlots(outcome.Response)
						bagsSent := false
						if outcome.Committed && hasSlots {
							for _, addr := range slots {
								var body []byte
								var slotErr error
								if addr.Space == 0 && addr.Slot == 0 {
									body, slotErr = gamewire.EncodeEquipmentEditGold(goldNow)
								} else {
									var state212 []byte
									if it, found := findSlotItem(latest, addr.Space, uint16(addr.Slot)); found {
										if addr.Space == 0 && it.ID == 0 {
											state212 = upgradeTicketVirtualStackState(it)
										} else {
											rec := gamewire.StoredItemRecord(it)
											state212 = append([]byte(nil), rec[:]...)
										}
									}
									body, slotErr = gamewire.EncodeEquipmentEditSlot(addr.Space, addr.Slot, state212)
								}
								if slotErr != nil {
									event(map[string]any{"kind": "upgrade_80_slot_error", "role": selected.ID, "space": addr.Space, "slot": addr.Slot, "error": slotErr.Error()})
									continue
								}
								if send(0, 14, body) != nil {
									return
								}
								event(map[string]any{"kind": "upgrade_80_slot_update", "role": selected.ID,
									"space": addr.Space, "slot": addr.Slot, "plain_bytes": len(body),
									"body_hex": fmt.Sprintf("%x", body)})
							}
						} else {
							snapshot := gamewire.MainInventorySnapshot(latest, goldNow)
							if send(0, 13, snapshot) != nil {
								return
							}
							bagsSent = true
							event(map[string]any{"kind": "upgrade_80_bags_snapshot", "role": selected.ID, "reason": "upgrade_80",
								"plain_bytes": len(snapshot), "gold": goldNow})
						}
						if outcome.TargetSpace == 3 {
							if basicBody, basicErr := gamewire.UserInfoBasic565WithEquipment(uint16(selected.ID), selected.Name, selected.Profession, selected.Growth, selected.Level, latest); basicErr != nil {
								event(map[string]any{"kind": "upgrade_80_refresh_error", "role": selected.ID, "error": basicErr.Error()})
							} else if send(0, 2, basicBody) != nil {
								return
							} else {
								event(map[string]any{"kind": "actor_basic565_appearance_refreshed", "role": selected.ID, "reason": "upgrade_80", "plain_bytes": len(basicBody)})
							}
							xp, xpErr := store.TotalExperience(context.Background(), selected.ID)
							if xpErr != nil {
								event(map[string]any{"kind": "upgrade_80_refresh_error", "role": selected.ID, "error": xpErr.Error()})
							} else if packets, packetsErr := avatarVisualRefreshPackets(*selected, latest, actorDetailEntryBody, currentSkillTrees, xp); packetsErr != nil {
								event(map[string]any{"kind": "upgrade_80_refresh_error", "role": selected.ID, "error": packetsErr.Error()})
							} else {
								for _, p := range packets {
									if send(p.Kind, p.ID, p.Body) != nil {
										return
									}
									event(map[string]any{"kind": p.Name, "role": selected.ID, "reason": "upgrade_80", "plain_bytes": len(p.Body)})
								}
							}
						}
						bagRows := 0
						for _, item := range latest {
							if item.Space == 0 {
								bagRows++
							}
						}
						event(map[string]any{"kind": "upgrade_80_refreshed", "role": selected.ID,
							"target_space": outcome.TargetSpace, "target_slot": outcome.TargetSlot,
							"bag_rows": bagRows, "gold": goldNow, "bags_sent": bagsSent})
						continue
					}
					if selected != nil && frame.Kind == 1 && frame.ID == commandEquipmentUpgrade {
						// 56.5.15.0 CMD2135: equipment upgrade via
						// etc/newrandomoption/equipmentupgrade.cos (mode 1/2).
						frameSequence := uint16(0)
						if len(frame.Raw) >= 13 {
							frameSequence = binary.LittleEndian.Uint16(frame.Raw[11:13])
						}
						engine := equipUpgradeEngine{catalog: equipmentUpgrade, store: store}
						outcome := engine.process(context.Background(), *selected, frameSequence, plain)
						if send(1, frame.ID, outcome.Response) != nil {
							return
						}
						materialEvents := make([]map[string]any, 0, len(outcome.Materials))
						for _, m := range outcome.Materials {
							materialEvents = append(materialEvents, map[string]any{
								"slot": m.Slot, "template": m.Template, "before": m.Before, "after": m.After,
							})
						}
						baseEvent := map[string]any{
							"role": selected.ID, "frame_sequence": frameSequence,
							"request_hex": outcome.RequestHex, "response_hex": fmt.Sprintf("%x", outcome.Response),
							"key": outcome.Key, "request_hash": outcome.HashHex,
							"mode": outcome.Mode, "space": outcome.Space, "slot": outcome.Slot,
							"target_item_id": outcome.TargetItemID, "source_item": outcome.SourceItem, "result_item": outcome.ResultItem,
							"state_before_hex": fmt.Sprintf("%x", outcome.StateBefore),
							"state_after_hex":  fmt.Sprintf("%x", outcome.StateAfter),
							"gold_before":      outcome.GoldBefore, "gold_cost": outcome.GoldCost, "gold_after": outcome.GoldAfter,
							"materials": materialEvents, "worn": outcome.Worn, "replayed": outcome.Replayed,
							"cleared_random_options": outcome.ClearedRandomOptions,
						}
						switch outcome.Status {
						case "ok":
							baseEvent["kind"] = "equip_upgrade_2135_ok"
							event(baseEvent)
						case "replay":
							baseEvent["kind"] = "equip_upgrade_2135_replay"
							event(baseEvent)
						default:
							baseEvent["error_code"] = outcome.ErrorCode
							baseEvent["error"] = outcome.Error
							if outcome.Status == "material_shortage" {
								baseEvent["kind"] = "equip_upgrade_2135_material_shortage"
							} else if outcome.Status == "rejected" {
								baseEvent["kind"] = "equip_upgrade_2135_rejected"
							} else {
								baseEvent["kind"] = "equip_upgrade_2135_failed"
							}
							event(baseEvent)
						}
						if outcome.Status != "ok" && outcome.Status != "replay" {
							continue
						}
						latest, listErr := store.Items(context.Background(), selected.ID)
						if listErr != nil {
							event(map[string]any{"kind": "equip_upgrade_2135_refresh_error", "role": selected.ID, "error": listErr.Error()})
							continue
						}
						goldNow, goldErr := store.Gold(context.Background(), selected.ID)
						if goldErr != nil {
							event(map[string]any{"kind": "equip_upgrade_2135_refresh_error", "role": selected.ID, "error": goldErr.Error()})
							goldNow = outcome.GoldAfter
						}
						snapshot := gamewire.MainInventorySnapshot(latest, goldNow)
						if send(0, 13, snapshot) != nil {
							return
						}
						event(map[string]any{"kind": "equip_upgrade_2135_bags_snapshot", "role": selected.ID,
							"reason": "equip_upgrade_2135", "plain_bytes": len(snapshot), "gold": goldNow})
						if outcome.Space == 3 {
							if basicBody, basicErr := gamewire.UserInfoBasic565WithEquipment(uint16(selected.ID), selected.Name, selected.Profession, selected.Growth, selected.Level, latest); basicErr != nil {
								event(map[string]any{"kind": "equip_upgrade_2135_refresh_error", "role": selected.ID, "error": basicErr.Error()})
							} else if send(0, 2, basicBody) != nil {
								return
							} else {
								event(map[string]any{"kind": "actor_basic565_appearance_refreshed", "role": selected.ID, "reason": "equip_upgrade_2135", "plain_bytes": len(basicBody)})
							}
							xp, xpErr := store.TotalExperience(context.Background(), selected.ID)
							if xpErr != nil {
								event(map[string]any{"kind": "equip_upgrade_2135_refresh_error", "role": selected.ID, "error": xpErr.Error()})
							} else if packets, packetsErr := avatarVisualRefreshPackets(*selected, latest, actorDetailEntryBody, currentSkillTrees, xp); packetsErr != nil {
								event(map[string]any{"kind": "equip_upgrade_2135_refresh_error", "role": selected.ID, "error": packetsErr.Error()})
							} else {
								for _, p := range packets {
									if send(p.Kind, p.ID, p.Body) != nil {
										return
									}
									event(map[string]any{"kind": p.Name, "role": selected.ID, "reason": "equip_upgrade_2135", "plain_bytes": len(p.Body)})
								}
							}
						}
						bagRows := 0
						for _, item := range latest {
							if item.Space == 0 {
								bagRows++
							}
						}
						event(map[string]any{"kind": "equip_upgrade_2135_refreshed", "role": selected.ID,
							"mode": outcome.Mode, "space": outcome.Space, "slot": outcome.Slot,
							"result_item": outcome.ResultItem, "bag_rows": bagRows, "gold": goldNow})
						continue
					}
					if selected != nil && frame.Kind == 1 && frame.ID == commandEquipAmplify {
						// 56.5.15.0 CMD205: equipment amplification book use.
						// Stage-3 module01 implements [invest option], [reinvest option]
						// and [random invest upgrade option]; batch random stays refused.
						frameSequence := uint16(0)
						if len(frame.Raw) >= 13 {
							frameSequence = binary.LittleEndian.Uint16(frame.Raw[11:13])
						}
						outcome := processInvest205(context.Background(), store, amplification, selected.ID, plain, frameSequence, defaultAmplifyLevelRoller)
						if !outcome.Committed {
							reason := outcome.Reason
							if reason == 0 {
								reason = amplifyReasonDefault
							}
							if send(1, frame.ID, investRefusal(reason)) != nil {
								return
							}
							event(map[string]any{
								"kind": "amplify_205_rejected", "role": selected.ID, "reason": reason,
								"error": outcome.Err, "request_hex": fmt.Sprintf("%x", plain),
								"frame_sequence": frameSequence,
							})
							continue
						}
						if send(1, frame.ID, outcome.Response) != nil {
							return
						}
						event(map[string]any{
							"kind": "amplify_205_ok", "role": selected.ID, "replayed": outcome.Replayed,
							"frame_sequence": frameSequence, "request_hex": fmt.Sprintf("%x", plain),
							"response_hex": fmt.Sprintf("%x", outcome.Response),
							"source_slot":  outcome.Request.SourceSlot, "source_item": outcome.Request.SourceItem,
							"target_space": outcome.Request.TargetSpace, "target_slot": outcome.Request.TargetSlot,
							"target_item": outcome.Request.TargetItem, "option": outcome.Request.Option,
							"option_name": outcome.OptionName, "rarity": outcome.Rarity, "book_kind": outcome.Book.Kind,
							"remaining": outcome.Remaining, "reinforcement": outcome.Growth.Reinforcement,
							"amplify_type": outcome.Growth.AmplifyType, "amplify_value": outcome.Growth.AmplifyValue,
							"card": outcome.Growth.Card, "card_level": outcome.Growth.CardLevel,
						})
						// NOTI14 first row: source bag slot after deduction or deletion.
						var sourceRow gamewire.ItemRecord
						if outcome.Remaining == 0 {
							sourceRow = gamewire.EmptyItemRecord(uint16(outcome.Request.SourceSlot))
						} else {
							sourceAfter := outcome.SourceAfter
							sourceAfter.Space = 0
							sourceAfter.Slot = uint16(outcome.Request.SourceSlot)
							sourceAfter.Template = outcome.Request.SourceItem
							sourceAfter.Quantity = outcome.Remaining
							sourceRow = gamewire.StoredItemRecord(sourceAfter)
						}
						sourceBody := gamewire.SpaceItemUpdate(0, []gamewire.SpaceRow{{Record: sourceRow}})
						if send(0, 14, sourceBody) != nil {
							return
						}
						event(map[string]any{
							"kind": "amplify_205_slot_update", "role": selected.ID, "slot_kind": "source",
							"space": 0, "slot": outcome.Request.SourceSlot, "template": outcome.Request.SourceItem,
							"remaining": outcome.Remaining, "plain_bytes": len(sourceBody),
							"record_hex": fmt.Sprintf("%x", sourceRow[:]),
						})
						// NOTI14 second row: target equipment state (bag space 0 or worn space 3).
						targetSpace := byte(outcome.Request.TargetSpace)
						targetAfter := outcome.TargetAfter
						targetAfter.Space = targetSpace
						targetAfter.Slot = uint16(outcome.Request.TargetSlot)
						targetAfter.Template = outcome.Request.TargetItem
						targetRow, rowErr := gamewire.StoredItemRecordWithGrowth(targetAfter, outcome.TargetState)
						if rowErr != nil {
							event(map[string]any{"kind": "amplify_205_target_state_error", "role": selected.ID, "error": rowErr.Error()})
							continue
						}
						var targetBody []byte
						if targetSpace == 0 {
							targetBody = gamewire.SpaceItemUpdate(0, []gamewire.SpaceRow{{Record: targetRow}})
						} else {
							latest, listErr := store.Items(context.Background(), selected.ID)
							if listErr != nil {
								event(map[string]any{"kind": "amplify_205_refresh_error", "role": selected.ID, "error": listErr.Error()})
								continue
							}
							targetBody = gamewire.SpaceItemUpdate(3, spaceRowsFor(latest, 3))
						}
						if send(0, 14, targetBody) != nil {
							return
						}
						event(map[string]any{
							"kind": "amplify_205_slot_update", "role": selected.ID, "slot_kind": "target",
							"space": targetSpace, "slot": outcome.Request.TargetSlot, "template": outcome.Request.TargetItem,
							"plain_bytes": len(targetBody), "record_hex": fmt.Sprintf("%x", targetRow[:]),
							"reinforcement": outcome.Growth.Reinforcement, "amplify_type": outcome.Growth.AmplifyType,
							"amplify_value": outcome.Growth.AmplifyValue,
						})
						// Authoritative refresh: 56.5 worn appearance/stats when target is worn,
						// then main inventory snapshot (gold row + all space-0 rows).
						latest, listErr := store.Items(context.Background(), selected.ID)
						if listErr != nil {
							event(map[string]any{"kind": "amplify_205_refresh_error", "role": selected.ID, "error": listErr.Error()})
							continue
						}
						if targetSpace == 3 {
							if basicBody, basicErr := gamewire.UserInfoBasic565WithEquipment(uint16(selected.ID), selected.Name, selected.Profession, selected.Growth, selected.Level, latest); basicErr != nil {
								event(map[string]any{"kind": "amplify_205_refresh_error", "role": selected.ID, "error": basicErr.Error()})
							} else if send(0, 2, basicBody) != nil {
								return
							} else {
								event(map[string]any{"kind": "actor_basic565_appearance_refreshed", "role": selected.ID, "reason": "amplify_205", "plain_bytes": len(basicBody)})
							}
							xp, xpErr := store.TotalExperience(context.Background(), selected.ID)
							if xpErr != nil {
								event(map[string]any{"kind": "amplify_205_refresh_error", "role": selected.ID, "error": xpErr.Error()})
							} else if packets, packetsErr := avatarVisualRefreshPackets(*selected, latest, actorDetailEntryBody, currentSkillTrees, xp); packetsErr != nil {
								event(map[string]any{"kind": "amplify_205_refresh_error", "role": selected.ID, "error": packetsErr.Error()})
							} else {
								for _, p := range packets {
									if send(p.Kind, p.ID, p.Body) != nil {
										return
									}
									event(map[string]any{"kind": p.Name, "role": selected.ID, "reason": "amplify_205", "plain_bytes": len(p.Body)})
								}
							}
						}
						gold, goldErr := store.Gold(context.Background(), selected.ID)
						if goldErr != nil {
							event(map[string]any{"kind": "amplify_205_refresh_error", "role": selected.ID, "error": goldErr.Error()})
							continue
						}
						bagRows := 0
						for _, item := range latest {
							if item.Space == 0 {
								bagRows++
							}
						}
						snapshot := gamewire.MainInventorySnapshot(latest, gold)
						if send(0, 13, snapshot) != nil {
							return
						}
						event(map[string]any{"kind": "amplify_205_refreshed", "role": selected.ID, "bag_rows": bagRows, "gold": gold, "plain_bytes": len(snapshot)})
						continue
					}
					if selected != nil && frame.Kind == 1 && frame.ID == commandEquipForge {
						// 56.5.15.0 CMD430: equipment forging (normal material,
						// fixed forging ticket, portable forge). The receipt is
						// 16B on success/normal failure and 4B on validation or
						// commit exceptions.
						frameSequence := uint16(0)
						if len(frame.Raw) >= 13 {
							frameSequence = binary.LittleEndian.Uint16(frame.Raw[11:13])
						}
						if tutorialSession != nil && tutorialSession.Active {
							outcome := forge430Outcome{Response: gamewire.EncodeForgeFailure(gamewire.ForgeFailureCode), Rejected: true, Err: "Forging requires town"}
							if send(1, frame.ID, outcome.Response) != nil {
								return
							}
							event(map[string]any{"kind": "forge_430_rejected", "role": selected.ID, "error": outcome.Err,
								"request_hex": fmt.Sprintf("%x", plain), "response_hex": fmt.Sprintf("%x", outcome.Response)})
							continue
						}
						job := ""
						if prof, profErr := starter.Profession(selected.Profession); profErr == nil {
							job = prof.Job
						}
						outcome := processForge430(context.Background(), store, forgeCatalog, selected.ID, int(selected.Level), job, int(selected.Growth), plain, frameSequence, time.Now(), nil)
						if send(1, frame.ID, outcome.Response) != nil {
							return
						}
						baseEvent := map[string]any{
							"role": selected.ID, "frame_sequence": frameSequence,
							"request_hex": fmt.Sprintf("%x", plain), "response_hex": fmt.Sprintf("%x", outcome.Response),
							"key": outcome.Key, "request_hash": outcome.RequestHash,
							"path": outcome.Path, "mode": outcome.Request.Mode,
							"previous_level": outcome.PreviousLevel, "new_level": outcome.NewLevel,
							"won": outcome.Won, "roll": outcome.Roll, "weight": outcome.Weight,
							"target_space": outcome.Request.Space, "target_slot": outcome.Request.Slot,
							"target_item":   outcome.Request.Item,
							"material_slot": outcome.Request.MaterialSlot, "material_item": outcome.MaterialItem,
							"material_before": outcome.MaterialBefore, "remaining": outcome.Remaining,
							"replayed": outcome.Replayed,
						}
						switch {
						case outcome.Committed:
							baseEvent["kind"] = "forge_430_ok"
							event(baseEvent)
							if outcome.Replayed {
								event(map[string]any{"kind": "forge_430_replay", "role": selected.ID, "key": outcome.Key, "replayed": true,
									"response_hex": fmt.Sprintf("%x", outcome.Response)})
							}
						case outcome.Rejected:
							baseEvent["kind"] = "forge_430_rejected"
							baseEvent["error"] = outcome.Err
							event(baseEvent)
						default:
							baseEvent["kind"] = "forge_430_failed"
							baseEvent["error"] = outcome.Err
							event(baseEvent)
						}
						latest, listErr := store.Items(context.Background(), selected.ID)
						if listErr != nil {
							event(map[string]any{"kind": "forge_430_refresh_error", "role": selected.ID, "error": listErr.Error()})
							continue
						}
						goldNow, goldErr := store.Gold(context.Background(), selected.ID)
						if goldErr != nil {
							event(map[string]any{"kind": "forge_430_refresh_error", "role": selected.ID, "error": goldErr.Error()})
							continue
						}
						resp := outcome.Response
						receipt16 := outcome.Committed && len(resp) == 16 && resp[0] == 1
						targetSpace := outcome.Request.Space
						if receipt16 {
							targetSpace = resp[10]
						}
						if receipt16 {
							targetSlot := int16(binary.LittleEndian.Uint16(resp[11:13]))
							materialSlot := int16(binary.LittleEndian.Uint16(resp[1:3]))
							remaining := binary.LittleEndian.Uint32(resp[3:7])
							// NOTI14 #1: target equipment row (post-forge state, including offset 87).
							if target, found := findSlotItem(latest, targetSpace, uint16(targetSlot)); !found || target.ID <= 0 {
								event(map[string]any{"kind": "forge_430_slot_error", "role": selected.ID, "slot_kind": "target", "error": "target missing after forge", "space": targetSpace, "slot": targetSlot})
							} else {
								rec := gamewire.StoredItemRecord(target)
								state212 := append([]byte(nil), rec[:]...)
								body, slotErr := gamewire.EncodeEquipmentEditSlot(targetSpace, targetSlot, state212)
								if slotErr != nil {
									event(map[string]any{"kind": "forge_430_slot_error", "role": selected.ID, "slot_kind": "target", "error": slotErr.Error()})
								} else if send(0, 14, body) != nil {
									return
								} else {
									event(map[string]any{"kind": "forge_430_slot_update", "role": selected.ID, "slot_kind": "target",
										"space": targetSpace, "slot": targetSlot, "template": target.Template,
										"plain_bytes": len(body), "body_hex": fmt.Sprintf("%x", body),
										"forging_level": outcome.NewLevel})
								}
							}
							// NOTI14 #2: material row. When count reaches zero, C#
							// forging:true emits an all-zero 212B row (never the -1 delete marker).
							if remaining == 0 {
								state212 := make([]byte, 212)
								body, slotErr := gamewire.EncodeEquipmentEditSlot(0, materialSlot, state212)
								if slotErr != nil {
									event(map[string]any{"kind": "forge_430_slot_error", "role": selected.ID, "slot_kind": "material", "error": slotErr.Error()})
								} else if send(0, 14, body) != nil {
									return
								} else {
									event(map[string]any{"kind": "forge_430_slot_update", "role": selected.ID, "slot_kind": "material",
										"space": 0, "slot": materialSlot, "remaining": 0, "zero_row": true,
										"plain_bytes": len(body), "body_hex": fmt.Sprintf("%x", body)})
								}
							} else if material, found := findSlotItem(latest, 0, uint16(materialSlot)); !found || material.Template == 0 {
								event(map[string]any{"kind": "forge_430_slot_error", "role": selected.ID, "slot_kind": "material", "error": "material missing after forge", "slot": materialSlot})
							} else {
								rec := gamewire.StoredItemRecord(material)
								state212 := append([]byte(nil), rec[:]...)
								body, slotErr := gamewire.EncodeEquipmentEditSlot(0, materialSlot, state212)
								if slotErr != nil {
									event(map[string]any{"kind": "forge_430_slot_error", "role": selected.ID, "slot_kind": "material", "error": slotErr.Error()})
								} else if send(0, 14, body) != nil {
									return
								} else {
									event(map[string]any{"kind": "forge_430_slot_update", "role": selected.ID, "slot_kind": "material",
										"space": 0, "slot": materialSlot, "template": material.Template, "remaining": remaining,
										"plain_bytes": len(body), "body_hex": fmt.Sprintf("%x", body)})
								}
							}
						}
						// Cn115ForgingHandler calls RefreshAsync unconditionally after
						// op430, for bag (space 0) and worn (space 3) targets alike.
						// A 16B receipt (array[0]==1, including normal failure [8]=1)
						// already sent its NOTI14 target/material rows; only the 4B
						// failure path falls back to the full NOTI13 bag snapshot.
						// Blueprint order on that fallback is SendBagsAsync before
						// RefreshAsync.
						if !receipt16 {
							snapshot := gamewire.MainInventorySnapshot(latest, goldNow)
							if send(0, 13, snapshot) != nil {
								return
							}
							event(map[string]any{"kind": "forge_430_bags_snapshot", "role": selected.ID,
								"reason": "forge_430", "receipt16": receipt16, "plain_bytes": len(snapshot), "gold": goldNow})
						}
						xp, xpErr := store.TotalExperience(context.Background(), selected.ID)
						if xpErr != nil {
							event(map[string]any{"kind": "forge_430_refresh_error", "role": selected.ID, "error": xpErr.Error()})
						} else if packets, packetsErr := forgeSuccessRefreshFrames(*selected, latest, actorDetailEntryBody, currentSkillTrees, xp); packetsErr != nil {
							event(map[string]any{"kind": "forge_430_refresh_error", "role": selected.ID, "error": packetsErr.Error()})
						} else {
							for _, p := range packets {
								if send(p.Kind, p.ID, p.Body) != nil {
									return
								}
								event(map[string]any{"kind": p.Name, "role": selected.ID, "reason": "forge_430", "plain_bytes": len(p.Body)})
							}
						}
						bagRows := 0
						for _, item := range latest {
							if item.Space == 0 {
								bagRows++
							}
						}
						event(map[string]any{"kind": "forge_430_refreshed", "role": selected.ID,
							"target_space": targetSpace, "target_slot": outcome.Request.Slot,
							"material_slot": outcome.Request.MaterialSlot, "bag_rows": bagRows,
							"gold": goldNow, "receipt16": receipt16, "noti13_sent": !receipt16})
						continue
					}
					if selected != nil && frame.ID == 44 && frame.Kind == 1 && (tutorialSession == nil || !tutorialSession.Active) {
						// CMD44 ENUM_CMDPACKET_USE_STACKABLE:使用道具。
						//   - 普通消耗品(药水):效果由客户端按 PVF 自己结算,服务端只扣一格;
						//   - 开箱道具([stackable type] [booster]):按 `[booster info]` 的
						//     权重表抽奖,扣掉本体(以及 [need material] 材料),把开出的
						//     物品写进存档,再补一份权威背包快照让客户端看到结果。
						// 排布与教学会话里的既有一致:16 字节(格号 u16、模板号 u32 在 [7..11],
						// 第 2 与第 15 字节必须为 0)。
						slot := binary.LittleEndian.Uint16(plain)
						template := uint32(0)
						if len(plain) == 16 && plain[2] == 0 && plain[15] == 0 {
							template = binary.LittleEndian.Uint32(plain[7:])
						}
						def, known := catalogItem(template)
						if len(plain) != 16 || plain[2] != 0 || plain[15] != 0 {
							event(map[string]any{"kind": "consumable_rejected", "error": "unexpected consumable envelope", "request_hex": fmt.Sprintf("%x", plain)})
							continue
						}
						if !known || !def.Stackable {
							event(map[string]any{"kind": "consumable_rejected", "error": fmt.Sprintf("item %d is not a sourced consumable", template), "request_hex": fmt.Sprintf("%x", plain)})
							continue
						}
						if upgradeTickets != nil {
							rule, matched, potionErr := upgradeTickets.UpgradePotionRule(template)
							if potionErr != nil {
								event(map[string]any{"kind": "upgrade_potion_rejected", "role": selected.ID, "slot": slot, "template": template, "error": potionErr.Error()})
								if send(1, 44, characters.Refusal()) != nil {
									return
								}
								continue
							}
							if matched {
								now := time.Now()
								rejectReason := ""
								if townSession == nil {
									rejectReason = "upgrade potion can only be used in town"
								}
								job := ""
								if prof, profErr := starter.Profession(selected.Profession); profErr == nil {
									job = prof.Job
								}
								var src characters.Item
								if rejectReason == "" {
									itemsNow, itemErr := store.Items(context.Background(), selected.ID)
									if itemErr != nil {
										event(map[string]any{"kind": "upgrade_potion_rejected", "role": selected.ID, "slot": slot, "template": template, "error": itemErr.Error()})
										if send(1, 44, characters.Refusal()) != nil {
											return
										}
										continue
									}
									found := false
									src, found = findSlotItem(itemsNow, 0, slot)
									if !found || src.ID != 0 || src.Template != template || src.Quantity == 0 {
										rejectReason = fmt.Sprintf("upgrade potion missing at slot %d", slot)
									} else if err := upgradeTickets.CheckUpgradePotionEligibility(rule, int(selected.Level), job, src.Quantity, upgradeTicketVirtualStackState(src), now); err != nil {
										rejectReason = err.Error()
									}
								}
								if rejectReason != "" {
									event(map[string]any{"kind": "upgrade_potion_rejected", "role": selected.ID, "slot": slot, "template": template, "mode": rule.Mode, "error": rejectReason})
									if send(1, 44, characters.Refusal()) != nil {
										return
									}
									continue
								}
								used, useErr := store.UseUpgradePotion(context.Background(), characters.UpgradePotionUse{
									Role: selected.ID, Slot: slot, Template: template, Mode: byte(rule.Mode),
									Group: rule.Group, Bonus: rule.Bonus, DurationMs: rule.DurationMs, NowMs: now.UnixMilli(),
								})
								if useErr != nil {
									event(map[string]any{"kind": "upgrade_potion_rejected", "role": selected.ID, "slot": slot, "template": template, "mode": rule.Mode, "error": useErr.Error()})
									if send(1, 44, characters.Refusal()) != nil {
										return
									}
									continue
								}
								ack := append([]byte{1}, plain[:11]...)
								row := gamewire.StoredItemRecord(used)
								if used.Quantity == 0 {
									row = gamewire.EmptyItemRecord(used.Slot)
								}
								if send(1, 44, ack) != nil ||
									send(0, 14, gamewire.ItemList(0, []gamewire.ItemRecord{row}, false)) != nil {
									return
								}
								effects, fxErr := store.UpgradePotionEffects(context.Background(), selected.ID, now.UnixMilli())
								if fxErr != nil {
									event(map[string]any{"kind": "upgrade_potion_timer_error", "role": selected.ID, "slot": slot, "template": template, "error": fxErr.Error()})
									continue
								}
								entries := make([]gamewire.UpgradePotionTimer, 0, len(effects))
								for _, eff := range effects {
									entries = append(entries, gamewire.UpgradePotionTimer{Item: eff.Item, Seconds: eff.RemainingSeconds(now.UnixMilli())})
								}
								body := gamewire.EncodeUpgradePotionTimers(entries)
								if len(body) == 0 {
									continue
								}
								if send(0, 257, body) != nil {
									return
								}
								event(map[string]any{"kind": "upgrade_potion_used", "role": selected.ID, "slot": slot, "template": template,
									"mode": rule.Mode, "group": rule.Group, "bonus": rule.Bonus, "duration_ms": rule.DurationMs,
									"until_ms": now.UnixMilli() + int64(rule.DurationMs), "remaining": used.Quantity,
									"timers_count": len(entries), "timer_body_hex": fmt.Sprintf("%x", body)})
								continue
							}
						}
						shopRow, _ := shops.ItemByTemplate(template)
						if len(shopRow.Booster) == 0 {
							// Do not consume an arbitrary special item as a health potion.
							// Its own action owner must validate and persist the effect.
							if def.Kind != "[waste]" {
								event(map[string]any{"kind": "consumable_rejected", "error": "special item action not implemented", "template": template, "item_kind": def.Kind})
								if send(1, 44, characters.Refusal()) != nil {
									return
								}
								continue
							}
							// 普通消耗品
							used, err := store.ConsumeStackable(context.Background(), selected.ID, slot, template)
							if err != nil {
								event(map[string]any{"kind": "consumable_rejected", "error": err.Error(), "request_hex": fmt.Sprintf("%x", plain)})
								continue
							}
							ack := append([]byte{1}, plain[:11]...)
							row := gamewire.StoredItemRecord(used)
							if used.Quantity == 0 {
								row = gamewire.EmptyItemRecord(used.Slot)
							}
							if send(1, 44, ack) != nil ||
								send(0, 14, gamewire.ItemList(0, []gamewire.ItemRecord{row}, false)) != nil {
								return
							}
							event(map[string]any{"kind": "consumable_used", "role": selected.ID, "slot": slot, "template": template, "remaining": used.Quantity})
							continue
						}
						// 开箱:先按权重抽一条,并把它需要落位的全部信息从目录里取齐;
						// 只要有一条奖励无法解析(未取证的种类/缺格位页),整次开箱拒绝,
						// 不消耗玩家的箱子,也不放半个奖励进去。
						picked, err := rollBooster(shopRow.Booster)
						if err != nil {
							event(map[string]any{"kind": "booster_rejected", "error": err.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							continue
						}
						rewardDef, rewardKnown := catalogItem(picked.Template)
						reward := characters.BoosterReward{Template: picked.Template, Count: picked.Count, Durability: rewardDef.Durability}
						if picked.Template == 2 {
							err = fmt.Errorf("booster reward template 2 is not an item in the current PVF")
						} else if !rewardKnown {
							err = fmt.Errorf("booster reward %d is absent from the catalog", picked.Template)
						} else if rewardDef.Stackable {
							reward.Stackable = true
							reward.StackLimit = rewardDef.StackLimit
							var ok bool
							reward.SlotMin, reward.SlotMax, ok = characters.StackableSlotRange(rewardDef.Kind)
							if !ok {
								err = fmt.Errorf("booster reward %d kind %q has no sourced bag page", picked.Template, rewardDef.Kind)
							}
						}
						if err != nil {
							event(map[string]any{"kind": "booster_rejected", "error": err.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							continue
						}
						origin := fmt.Sprintf("booster:%d:%d:%d", selected.ID, template, time.Now().UnixNano())
						used, granted, err := store.UseBooster(context.Background(), characters.BoosterUse{
							Role: selected.ID, Origin: origin, Slot: slot, Template: template,
							Material: shopRow.NeedMaterial, MaterialCount: shopRow.NeedMaterialCount,
							Rewards: []characters.BoosterReward{reward},
						})
						if err != nil {
							event(map[string]any{"kind": "booster_rejected", "error": err.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							continue
						}
						ack := append([]byte{1}, plain[:11]...)
						boxRow := gamewire.StoredItemRecord(used)
						if used.Quantity == 0 {
							boxRow = gamewire.EmptyItemRecord(used.Slot)
						}
						if send(1, 44, ack) != nil ||
							send(0, 14, gamewire.ItemList(0, []gamewire.ItemRecord{boxRow}, false)) != nil {
							return
						}
						items, itemErr := store.Items(context.Background(), selected.ID)
						if itemErr != nil {
							event(map[string]any{"kind": "booster_snapshot_error", "error": itemErr.Error()})
							continue
						}
						gold, _ := store.Gold(context.Background(), selected.ID)
						if send(0, 13, gamewire.MainInventorySnapshot(items, gold)) != nil {
							return
						}
						event(map[string]any{"kind": "booster_used", "role": selected.ID, "slot": slot, "template": template, "material": shopRow.NeedMaterial, "material_count": shopRow.NeedMaterialCount, "reward_template": picked.Template, "reward_count": picked.Count, "reward_slot": granted[0].Slot, "remaining": used.Quantity})
						continue
					}
					if selected != nil && frame.Kind == 1 && *clientBuild == "55.9.19.0" && (frame.ID == 94 || frame.ID == 95 || frame.ID == 96 || frame.ID == 134 || frame.ID == 315 || frame.ID == 324) {
						packets, mailErr := mailboxPackets(context.Background(), store, *selected, frame.ID, plain, fmt.Sprintf("%s:%d", base, i))
						if mailErr != nil {
							event(map[string]any{"kind": "mail_request_rejected", "role": selected.ID, "command": frame.ID, "error": mailErr.Error()})
							if send(1, frame.ID, []byte{0, 1, 0}) != nil {
								return
							}
						} else {
							for _, p := range packets {
								if send(p.Kind, p.ID, p.Body) != nil {
									return
								}
								event(map[string]any{"kind": p.Name, "role": selected.ID, "command": p.ID, "plain_bytes": len(p.Body)})
							}
						}
						continue
					}
					if selected != nil && frame.ID == 160 && frame.Kind == 1 {
						// CMD160 ENUM_CMDPACKET_USE_BOOSTER_ITEM:开箱道具的专用使用命令
						// (2026-09-16 实测:在背包里双击 [booster] 箱子,客户端显示冷却
						// 但只发这条包;服务端此前完全没有分支,所以箱子既不消耗也没奖励)。
						// 请求实测 8 字节:`u16 格号 + u8 1 + 4 字节 0`。
						var box characters.Item
						var granted []characters.BoosterGranted
						slot, batch, err := gamewire.DecodeWeightedBooster(plain)
						selection := len(plain) > 8
						if selection && len(plain) >= 8 {
							slot = binary.LittleEndian.Uint16(plain)
							batch = 1
							err = nil
						}
						var template uint32
						if err == nil {
							items, listErr := store.Items(context.Background(), selected.ID)
							if listErr != nil {
								err = listErr
							} else {
								for _, row := range items {
									if row.Space == 0 && row.Slot == slot {
										template = row.Template
									}
								}
								if template == 0 {
									err = fmt.Errorf("slot %d holds no stored item", slot)
								}
							}
						}
						row, known := shops.ItemByTemplate(template)
						if *boxPath != "" {
							row, known = boxRules.Boxes[template]
						}
						if err == nil && !known && !selection {
							err = fmt.Errorf("item %d is absent from the catalog", template)
						}
						if err == nil {
							if selection {
								box, granted, err = openAvatarBox(store, questSession.Role, template, plain, avatarBoxes)
							} else if int32(questSession.Role.Level) < row.MinimumLevel {
								err = fmt.Errorf("box minimum level not reached")
							} else {
								box, granted, err = openBoosterBatch(store, selected.ID, slot, template, row, catalogItem, batch)
							}
						}
						if err != nil {
							event(map[string]any{"kind": "booster_rejected", "error": err.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							// 失败也要回包:客户端在等应答,不回包它会一直挂在开箱动作上。
							if send(1, 160, characters.Refusal()) != nil {
								return
							}
							message := itemUseRefusal(err, itemNames)
							notice, noticeErr := gamewire.SystemNotice(uint16(selected.ID), message)
							if noticeErr != nil {
								event(map[string]any{"kind": "item_use_notice_error", "error": noticeErr.Error()})
							} else {
								if send(0, 12, notice) != nil {
									return
								}
								event(map[string]any{"kind": "item_use_failure_notice", "role": selected.ID, "message": message})
							}
							continue
						}
						// 应答里的"使用物"(模板号 + 格号)必须是刚被消耗的那个箱子:
						// 客户端拿它跟自己记着的开箱目标比对,对不上就跳过清格与刷新。
						if send(1, 160, gamewire.UsedBooster(slot, template, granted)) != nil {
							return
						}
						boxRow := gamewire.StoredItemRecord(box)
						if box.Quantity == 0 {
							boxRow = gamewire.EmptyItemRecord(box.Slot)
						}
						if send(0, 14, gamewire.ItemList(0, []gamewire.ItemRecord{boxRow}, false)) != nil {
							return
						}
						items, itemErr := store.Items(context.Background(), selected.ID)
						if itemErr != nil {
							event(map[string]any{"kind": "booster_snapshot_error", "error": itemErr.Error()})
							continue
						}
						gold, _ := store.Gold(context.Background(), selected.ID)
						if send(0, 13, gamewire.MainInventorySnapshot(items, gold)) != nil {
							return
						}
						if selection {
							if send(0, 13, gamewire.AvatarInventoryList(0, spaceRowsFor(items, 1))) != nil {
								return
							}
						}
						rewards := make([]map[string]any, 0, len(granted))
						for _, r := range granted {
							rewards = append(rewards, map[string]any{"template": r.Template, "count": r.Count, "slot": r.Slot})
						}
						event(map[string]any{"kind": "booster_used", "role": selected.ID, "slot": slot, "template": template, "rewards": rewards, "remaining": box.Quantity})
						continue
					}
					if selected != nil && townSession != nil && frame.ID == 862 && len(deferredBirth) == 0 && (tutorialSession == nil || !tutorialSession.Active) {
						// CMD862 ENUM_CMDPACKET_SYNC_ITEM_SPACE:客户端要求服务端重发某
						// 个空间的权威内容(正文 = u8 空间号,本机 23/23 份抓包都是 0xFF =
						// "不限",见 characters.DecodeSyncItemSpace 的取证)。
						//
						// 它出现的位置很说明问题:登录后的开面板序列(63/433/67/120/707/120
						// 之后)、进城之后(CMD36 的应答后面)、进副本之后、以及
						// **MOVE_ITEMSPACE(CMD19)处理器内部**(0x1456D396A/0x1456D5223)。
						// 也就是每次客户端本地动了物品、或刚打开需要显示背包的界面,
						// 它就问一次;发送器自带 1000 毫秒限流。
						//
						// 客户端对 862 **没有**接收处理器,要的是既有通知通道上的列表,
						// 所以这里不回同号包,按 entry 序列已经验证过的那两条推:
						// 空间 0 → NOTI13 主背包权威快照;空间 3 → NOTI14 已穿戴列表。
						// 空间 1(装扮)刻意不发:它的行要按物品表类型多带一个 u32,历史上
						// 发错形状会让客户端当场 0xC0000409(见 entry.go 里
						// avatarEntryDelivery 的注释),而此刻是不是"容器已就绪"没法判定。
						space, sErr := characters.DecodeSyncItemSpace(plain)
						if sErr != nil {
							event(map[string]any{"kind": "item_space_sync_rejected", "error": sErr.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							continue
						}
						snapshot, snapErr := store.Items(context.Background(), selected.ID)
						if snapErr != nil {
							event(map[string]any{"kind": "item_space_sync_failed", "error": snapErr.Error(), "space": space.Space})
							continue
						}
						gold, _ := store.Gold(context.Background(), selected.ID)
						sent := make([]string, 0, 2)
						if space.Space == 0 || space.Space == characters.SyncItemSpaceAll {
							if send(0, 13, gamewire.MainInventorySnapshot(snapshot, gold)) != nil {
								return
							}
							sent = append(sent, "space0-id13")
						}
						if space.Space == 3 || space.Space == characters.SyncItemSpaceAll {
							// 与 refreshWorn 同一条通道、同一个坑:空间 3 的行要逐行判定
							// 行尾(已装备的时装是 224 字节),见 spaceRowsFor。
							if send(0, 14, gamewire.SpaceItemUpdate(3, spaceRowsFor(snapshot, 3))) != nil {
								return
							}
							sent = append(sent, "space3-id14")
						}
						event(map[string]any{"kind": "item_space_sync_sent", "role": selected.ID, "space": space.Space, "packets": sent})
						continue
					}
					if selected != nil && frame.ID == 20 && frame.Kind == 1 && (tutorialSession == nil || !tutorialSession.Active) {
						// CMD20 ENUM_CMDPACKET_SORT_ITEM: 768B plaintext =
						// u16 A + u16 380 + 380*u16 old->new permutation + 2*u16 zero.
						// Client's inbound CMD20 handler (sub_1450A7620) only decodes/logs
						// PB_ENUM_CMDPACKET_SORT_ITEM and does not refresh inventory; sorting
						// must reorder persisted stackable slots and publish NOTI13 snapshot
						// so the UI converges on stored truth.
						sortReq, decodeErr := gamewire.DecodeBagSort(plain)
						if decodeErr != nil {
							event(map[string]any{"kind": "bag_sort_rejected", "role": selected.ID,
								"error": decodeErr.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							continue
						}
						result, sortErr := store.SortStackableByPermutation(context.Background(), selected.ID, sortReq.Permutation)
						if sortErr != nil {
							event(map[string]any{"kind": "bag_sort_rejected", "role": selected.ID,
								"error": sortErr.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							continue
						}
						items, itemErr := store.Items(context.Background(), selected.ID)
						if itemErr != nil {
							event(map[string]any{"kind": "bag_sort_refresh_error", "role": selected.ID, "error": itemErr.Error()})
							continue
						}
						gold, _ := store.Gold(context.Background(), selected.ID)
						if send(0, 13, gamewire.MainInventorySnapshot(items, gold)) != nil {
							return
						}
						event(map[string]any{"kind": "bag_sort_ok", "role": selected.ID,
							"a": sortReq.A, "count": sortReq.Count,
							"rows_moved": result.RowsMoved, "moved": result.Moved,
							"refresh": "noti13-main-inventory", "refresh_rows": len(items)})
						continue
					}
					if selected != nil && frame.ID == 19 && (tutorialSession == nil || !tutorialSession.Active) {
						// CMD19 ENUM_CMDPACKET_MOVE_ITEMSPACE:背包内拖动(空间 0→0)与
						// 穿脱装备(空间 0↔3)。"整理"按钮实际发 CMD20，不走 CMD19。
						// (characters.DecodeBagMove 是同一份解析)。
						move, err := characters.DecodeBagMove(plain)
						// 每一次 CMD19 都把解出来的端点记一条:被拒的包本来就会记 request_hex,
						// 但"客户端到底点了什么"只有解码后才看得出来(2026-09-17 排查"看不出来
						// 到底点了哪里"时缺的就是这条)。纯观测,不参与判定。
						if err == nil {
							event(map[string]any{"kind": "item_move_request", "role": selected.ID,
								"from_space": move.FromSpace, "from_slot": move.FromSlot, "from_id": move.FromID,
								"amount": move.Amount, "to_space": move.ToSpace, "to_slot": move.ToSlot, "to_id": move.ToID})
						}
						switch {
						case err != nil:
						case move.FromSpace == 0 && move.ToSpace == 0:
							result, moveErr := store.MoveBagSlotsWith(context.Background(), selected.ID, move.FromSlot, move.ToSlot, move.FromID, move.ToID, move.Amount, catalogItem)
							if moveErr != nil {
								err = moveErr
								break
							}
							ack := gamewire.ItemMoveAck(0, move.FromSlot, 0, move.ToSlot)
							// ack 里的数量是提交后的实际叠数;回 0 会让客户端退回
							// "1 个"的显示(教学会话里的同一条注释)。
							binary.LittleEndian.PutUint32(ack[4:], result.Amount)
							if send(1, 19, ack) != nil {
								return
							}
							event(map[string]any{"kind": "bag_move_ack", "role": selected.ID, "from": move.FromSlot, "to": move.ToSlot, "amount": result.Amount})
							continue
						case (move.FromSpace == 0 && move.ToSpace == 3) || (move.FromSpace == 3 && move.ToSpace == 0):
							from, to := move.FromSpace, move.ToSpace
							src, dst := move.FromSlot, move.ToSlot
							id, destinationID := move.FromID, move.ToID
							// 实测右键脱下把空背包格放在前面、已穿戴物品放在后面,
							// 这里统一成"从装备到背包",应答顺序保持原样。判定收在
							// normalizeMoveEndpoints 里(时装那条 1↔3 用的是同一份)。
							if normalized, ok := normalizeMoveEndpoints(move); ok {
								from, to = normalized.FromSpace, normalized.ToSpace
								src, dst = normalized.FromSlot, normalized.ToSlot
								id, destinationID = normalized.FromID, normalized.ToID
							}
							wearing := from == 0 && to == 3 && src >= 9 && src <= 64
							removing := from == 3 && to == 0 && dst >= 9 && dst <= 64
							if !wearing && !removing {
								err = fmt.Errorf("unsupported equipment move direction")
								break
							}
							if move.Amount > 1 {
								err = fmt.Errorf("equipment moves carry one unit")
								break
							}
							item, ok := catalogItem(uint32(id))
							if !ok {
								err = fmt.Errorf("equipment absent from source catalog")
								break
							}
							if fitErr := checkEquipmentSlotFit(item, wearing, src, dst); fitErr != nil {
								err = fitErr
								break
							}
							if destinationID != 0 {
								destination, ok := catalogItem(uint32(destinationID))
								if !ok || destination.Stackable {
									err = fmt.Errorf("destination equipment absent from source catalog")
									break
								}
								destinationBody, known := characters.BodySlots[destination.Kind]
								if !known || wearing && destinationBody != dst || removing && destinationBody != src {
									err = fmt.Errorf("destination item does not fit exchanged body slot")
									break
								}
							}
							// The client may still believe a target slot is empty and send
							// destinationID=0. SwapEquipmentSlots intentionally accepts that
							// blind endpoint for the same-body drag path, so the server must
							// itself verify what the store actually holds at the destination.
							// Otherwise a necklace sitting in bag slot 9 got exchanged into
							// weapon slot 12 when a sword was dragged out, and the sword could
							// no longer be equipped back. Check the held item's real body part
							// whenever the client reports no destination identity.
							if destinationID == 0 {
								stored, listErr := store.Items(context.Background(), selected.ID)
								if listErr != nil {
									err = listErr
									break
								}
								expectedBody := dst
								if removing {
									expectedBody = src
								}
								for _, held := range stored {
									if held.Space != to || held.Slot != dst {
										continue
									}
									heldDef, known := catalogItem(held.Template)
									heldBody, bodyKnown := characters.BodySlots[heldDef.Kind]
									if !known || heldDef.Stackable || !bodyKnown || heldBody != expectedBody {
										if known {
											err = fmt.Errorf("occupied destination slot holds %s (template %d), which does not fit body slot %d", heldDef.Kind, held.Template, expectedBody)
										} else {
											err = fmt.Errorf("occupied destination slot holds uncatalogued template %d", held.Template)
										}
									}
									break
								}
							}
							if err != nil {
								break
							}
							result, swapErr := store.SwapEquipmentSlots(context.Background(), selected.ID, from, src, to, dst, uint32(id), uint32(destinationID))
							if swapErr != nil {
								err = swapErr
								break
							}
							latest, itemsErr := store.Items(context.Background(), selected.ID)
							if itemsErr != nil {
								event(map[string]any{"kind": "equipment_move_state_error", "role": selected.ID, "error": itemsErr.Error()})
								return
							}
							sourceRow, destinationRow, rowErr := equipmentMoveRecords(result, latest, src, dst)
							if rowErr != nil {
								event(map[string]any{"kind": "equipment_move_state_error", "role": selected.ID, "error": rowErr.Error()})
								return
							}
							if send(1, 19, gamewire.ItemMoveAck(move.FromSpace, move.FromSlot, move.ToSpace, move.ToSlot)) != nil ||
								send(0, 14, gamewire.ItemList(from, []gamewire.ItemRecord{sourceRow}, false)) != nil ||
								send(0, 14, gamewire.ItemList(to, []gamewire.ItemRecord{destinationRow}, false)) != nil {
								return
							}
							event(map[string]any{"kind": "equipment_move_ack", "role": selected.ID, "from_space": from, "from": src, "to_space": to, "to": dst, "template": id, "destination": destinationID})
							// Slot rows (NOTI14) alone only update the inventory list; the live
							// character model is rebuilt from a complete NOTI2 mode1 actor-detail
							// snapshot. Mirror the avatar branch's post-swap refresh here with
							// the same verified 56.5 packet builder so weapon/armor models follow
							// the equipped items instead of staying stale until re-entry.
							if gamewire.IsEntry565ActorDetail(actorDetailEntryBody) {
								// 56.5 live appearance table comes from actor_basic (mode0) worn
								// rows. Re-send it with the new equipped set before mode1 so the
								// model/appearance updates together with the equipment panel.
								basicBody, basicErr := gamewire.UserInfoBasic565WithEquipment(uint16(selected.ID), selected.Name, selected.Profession, selected.Growth, selected.Level, latest)
								if basicErr != nil {
									event(map[string]any{"kind": "equipment_appearance_refresh_error", "role": selected.ID, "error": basicErr.Error()})
									return
								}
								if send(0, 2, basicBody) != nil {
									return
								}
								event(map[string]any{"kind": "actor_basic565_appearance_refreshed", "role": selected.ID, "reason": "equipment_move_committed", "template": id, "plain_bytes": len(basicBody)})
								xp, xpErr := store.TotalExperience(context.Background(), selected.ID)
								if xpErr != nil {
									event(map[string]any{"kind": "equipment_appearance_refresh_error", "role": selected.ID, "error": xpErr.Error()})
									return
								}
								packets, packetsErr := avatarVisualRefreshPackets(*selected, latest, actorDetailEntryBody, currentSkillTrees, xp)
								if packetsErr != nil {
									event(map[string]any{"kind": "equipment_appearance_refresh_error", "role": selected.ID, "error": packetsErr.Error()})
									return
								}
								for _, p := range packets {
									if send(p.Kind, p.ID, p.Body) != nil {
										return
									}
									event(map[string]any{"kind": p.Name, "role": selected.ID, "reason": "equipment_move_committed", "template": id, "plain_bytes": len(p.Body)})
								}
								actorDetailRefreshed = true
								goldNow, goldErr := store.Gold(context.Background(), selected.ID)
								if goldErr != nil {
									event(map[string]any{"kind": "equipment_appearance_refresh_error", "role": selected.ID, "error": goldErr.Error()})
									return
								}
								if send(0, 13, gamewire.MainInventorySnapshot(latest, goldNow)) != nil {
									return
								}
								event(map[string]any{"kind": "equipment_appearance_refreshed", "role": selected.ID, "template": id, "worn_rows": len(spaceRowsFor(latest, 3)), "reason": "equipment_move_committed"})
							}
							continue
						case (move.FromSpace == 1 && move.ToSpace == 3) || (move.FromSpace == 3 && move.ToSpace == 1):
							// **穿/脱时装**:此前这条落进 default(拒绝),用户实测"装扮栏有了但无法装备"。
							// 时装存在空间 1、穿在身上是空间 3 的时装配件位,`SwapEquipmentSlots`
							// 本身就接受任意 from/to 空间,所以直接复用,格位用客户端给的
							// (拖动已经把它放到目标格)。
							// 判定用**客户端自己的那张类型表**(`avatarTypeRow` → 精确 12 个
							// 时装部件名,见 itemclass.go),不用 `strings.Contains(kind,"avatar")`
							// —— 后者会把商城礼券 `[avatar gift]` 也当穿戴物放行(它是 1 件
							// 可堆叠礼券,`[定义+0x848]` 不在 0..11)。
							// 参考实现(115-main)同一语义:那边用 `strings.HasSuffix(kind," avatar]")`。
							//
							// **端点归一**(2026-09-17 实测两次):脱下时客户端把**空的那一头放在前面**
							// —— `from_space=1 from_slot=0 from_id=0 → to_space=3 to_slot=8 to_id=412580072`
							// (23:58:02 与 23:58:03 两条,当时被我们以 `kind ""` 拒掉,用户看到的就是
							// "穿上去了但脱不下来")。上面 0↔3 那条用的是同一份归一。
							normalized, ok := normalizeMoveEndpoints(move)
							if !ok {
								err = fmt.Errorf("space 1/3 move names no item")
								break
							}
							fromSpace, fromSlot, fromID := normalized.FromSpace, normalized.FromSlot, normalized.FromID
							toSpace, toSlot, toID := normalized.ToSpace, normalized.ToSlot, normalized.ToID
							dragged, known := catalogItem(fromID)
							if !known || !avatarTypeRow(fromID) {
								err = fmt.Errorf("space 1/3 move source is not an avatar (kind %q, known=%v)", dragged.Kind, known)
								break
							}
							if toID != 0 && !avatarTypeRow(toID) {
								held, known := catalogItem(toID)
								err = fmt.Errorf("space 1/3 move destination is not an avatar (kind %q, known=%v)", held.Kind, known)
								break
							}
							wore, wearErr := store.SwapEquipmentSlots(context.Background(), selected.ID, fromSpace, fromSlot, toSpace, toSlot, fromID, toID)
							if wearErr != nil {
								err = wearErr
								break
							}
							backRow := gamewire.EmptyItemRecord(fromSlot)
							// backAvatar 描述"回到源格的那条记录,客户端查表 (0x145F17180) 会不会为真"。
							// 删格行 (template = ^uint32(0)) 与未知模板查表失败 ⇒ 客户端只读两段空块、
							// **不读尾部 u32**,少填这 4 字节会让下一条行错位(见 gamewire.SpaceRow)。
							backAvatar := false
							if wore.DestinationHad {
								// 脱下/换装:目标格原来的那件回到空间 1 的源格。
								backRow = gamewire.StoredItemRecord(characters.Item{Space: fromSpace, Slot: fromSlot, Template: wore.DestinationMoved.Template, Durability: wore.DestinationMoved.Durability})
								backAvatar = avatarTypeRow(wore.DestinationMoved.Template)
							}
							avatarRow := gamewire.SpaceRow{
								Record:                gamewire.StoredItemRecord(characters.Item{Space: toSpace, Slot: toSlot, Template: wore.SourceMoved.Template, Durability: wore.SourceMoved.Durability}),
								TableTypeAtMostEleven: true,
							}
							// 空间 1 与空间 3 的时装行都是"212 + 两段空块 + 尾部 u32 = 224 字节"
							// (见 gamewire.SpaceItemUpdate / SpaceRow 的取证)。空间 3 之前用
							// ItemList 发纯 212,对时装是**少 12 字节**,已改为同一条通道。
							space1Body := []byte(nil)
							if fromSpace == 1 {
								space1Body = gamewire.SpaceItemUpdate(1, []gamewire.SpaceRow{{Record: backRow, TableTypeAtMostEleven: backAvatar}})
							}
							space3Body := []byte(nil)
							if fromSpace == 3 {
								space3Body = gamewire.SpaceItemUpdate(3, []gamewire.SpaceRow{{Record: backRow, TableTypeAtMostEleven: backAvatar}})
							}
							if send(1, 19, gamewire.ItemMoveAck(move.FromSpace, move.FromSlot, move.ToSpace, move.ToSlot)) != nil {
								return
							}
							if toSpace == 1 {
								if send(0, 14, gamewire.SpaceItemUpdate(1, []gamewire.SpaceRow{avatarRow})) != nil {
									return
								}
							} else if send(0, 14, gamewire.SpaceItemUpdate(3, []gamewire.SpaceRow{avatarRow})) != nil {
								return
							}
							if space1Body != nil {
								if send(0, 14, space1Body) != nil {
									return
								}
							}
							if space3Body != nil {
								if send(0, 14, space3Body) != nil {
									return
								}
							}
							// Both slots have committed. Mode1 alone updates body objects,
							// not the character appearance table. Read the current saved
							// role (including a level gained since login), then publish both
							// representations in this response turn without a timer.
							snapshot, snapshotErr := store.Items(context.Background(), selected.ID)
							if snapshotErr != nil {
								event(map[string]any{"kind": "avatar_refresh_error", "role": selected.ID, "error": snapshotErr.Error()})
							} else if avatarActorDetailRefresh || gamewire.IsEntry565ActorDetail(actorDetailEntryBody) {
								roles, refreshErr := store.List(context.Background())
								var currentRole characters.Role
								if refreshErr == nil {
									for _, saved := range roles {
										if saved.ID == selected.ID {
											currentRole = saved
											break
										}
									}
								}
								var xp uint64
								if refreshErr == nil {
									xp, refreshErr = store.TotalExperience(context.Background(), selected.ID)
								}
								var packets []entryPacket
								if refreshErr == nil {
									packets, refreshErr = avatarVisualRefreshPackets(currentRole, snapshot, actorDetailEntryBody, currentSkillTrees, xp)
								}
								if refreshErr != nil {
									event(map[string]any{"kind": "avatar_refresh_error", "role": selected.ID, "error": refreshErr.Error()})
								} else {
									for _, p := range packets {
										if send(p.Kind, p.ID, p.Body) != nil {
											return
										}
										event(map[string]any{"kind": p.Name, "role": selected.ID, "reason": "avatar_move_committed", "plain_bytes": len(p.Body)})
									}
									actorDetailRefreshed = true
								}
							}
							event(map[string]any{"kind": "avatar_equip_ack", "role": selected.ID, "from_space": move.FromSpace, "from": move.FromSlot, "to_space": move.ToSpace, "to": move.ToSlot, "template": move.FromID})
							continue
						case move.FromSpace == 1 && move.ToSpace == 1:
							// **装扮栏内部换位(拖动 / 整理)**:此前这条落进 default,回
							// `unsupported item move spaces 1->1`。2026-09-17 19:52:44 实测到客户端
							// 自己发过一条(`from_slot=2 from_id=0 → to_slot=4 to_id=412580072`,
							// 也就是"把第 4 格那件挪到空着的第 2 格"),被拒之后**整个会话再也没发过
							// 任何移动包** —— 用户看到的就是"装扮栏里看得到、却穿不上"。
							// 端点归一(空的那头在后)见 normalizeMovePair 的取证注释。
							shuffledMove, pairOK := normalizeMoveEndpoints(move)
							if !pairOK {
								err = fmt.Errorf("avatar inventory move names no item")
								break
							}
							srcSlot, dstSlot, srcID, dstID := shuffledMove.FromSlot, shuffledMove.ToSlot, shuffledMove.FromID, shuffledMove.ToID
							if !avatarTypeRow(srcID) {
								moved, known := catalogItem(srcID)
								err = fmt.Errorf("space 1/1 move source is not an avatar (kind %q, known=%v)", moved.Kind, known)
								break
							}
							if dstID != 0 && !avatarTypeRow(dstID) {
								held, known := catalogItem(dstID)
								err = fmt.Errorf("space 1/1 move destination is not an avatar (kind %q, known=%v)", held.Kind, known)
								break
							}
							shuffled, shuffleErr := store.SwapEquipmentSlots(context.Background(), selected.ID, 1, srcSlot, 1, dstSlot, srcID, dstID)
							if shuffleErr != nil {
								err = shuffleErr
								break
							}
							// 应答与"每件一条包"的约定同 1↔3 分支:行尾 u32 由物品表类型决定
							// (`avatarTypeRow`),清空的格子写删格行并且**不带**那 4 字节。
							sourceRow := gamewire.SpaceRow{Record: gamewire.EmptyItemRecord(srcSlot)}
							if shuffled.DestinationHad {
								sourceRow = gamewire.SpaceRow{
									Record:                gamewire.StoredItemRecord(characters.Item{Space: 1, Slot: srcSlot, Template: shuffled.DestinationMoved.Template, Durability: shuffled.DestinationMoved.Durability}),
									TableTypeAtMostEleven: avatarTypeRow(shuffled.DestinationMoved.Template),
								}
							}
							destinationRow := gamewire.SpaceRow{
								Record:                gamewire.StoredItemRecord(characters.Item{Space: 1, Slot: dstSlot, Template: shuffled.SourceMoved.Template, Durability: shuffled.SourceMoved.Durability}),
								TableTypeAtMostEleven: avatarTypeRow(shuffled.SourceMoved.Template),
							}
							if send(1, 19, gamewire.ItemMoveAck(move.FromSpace, move.FromSlot, move.ToSpace, move.ToSlot)) != nil {
								return
							}
							if send(0, 14, gamewire.SpaceItemUpdate(1, []gamewire.SpaceRow{sourceRow})) != nil {
								return
							}
							if send(0, 14, gamewire.SpaceItemUpdate(1, []gamewire.SpaceRow{destinationRow})) != nil {
								return
							}
							event(map[string]any{"kind": "avatar_shuffle_ack", "role": selected.ID, "from": srcSlot, "to": dstSlot, "template": srcID, "destination": dstID})
							continue
						case move.FromSpace == characters.VaultSpace || move.ToSpace == characters.VaultSpace:
							// **金库存取(空间 2 / Safe)**:此前这条落进 default,把物品拖进
							// 金库只会拿到拒绝包,东西放不进去。容器号、容量换算与行长度的
							// 取证见 characters.VaultSpace 与 gamewire.PersonalVault 的注释。
							result, vaultErr := store.MoveVaultSlot(context.Background(), selected.ID,
								characters.VaultEndpoint{Space: move.FromSpace, Slot: move.FromSlot, Template: move.FromID},
								characters.VaultEndpoint{Space: move.ToSpace, Slot: move.ToSlot, Template: move.ToID},
								move.Amount, catalogItem)
							if vaultErr != nil {
								err = vaultErr
								break
							}
							ack := gamewire.ItemMoveAck(move.FromSpace, move.FromSlot, move.ToSpace, move.ToSlot)
							// ack 的数量 = 提交后的实际移动量(与背包移动同一条实测经验:
							// 回 0 会让客户端退回"1 个"的显示)。
							binary.LittleEndian.PutUint32(ack[4:], result.Amount)
							if send(1, 19, ack) != nil {
								return
							}
							// 两端各发一条提交后状态的增量。金库那一端必须发:被取空的格位
							// 要显式写 ^uint32(0) 才会被客户端删掉(0x14573fc... 的删除判定是
							// item+2 == -1),否则会留下一个"0 金币"的残影格 —— 参考实现
							// (115-main 的 docs/金库功能实现迁移报告.md)记录过同一现象,
							// 这里的行长度按本机 EXE 取纯 212 字节,没有照搬它的 181。
							for j := range result.Rows {
								endpoint := result.Endpoints[j]
								row := gamewire.EmptyItemRecord(endpoint.Slot)
								avatarType := false
								if result.Present[j] {
									row = gamewire.StoredItemRecord(result.Rows[j])
									// 金库(空间 2)本身不带长度前缀块,但**尾部 u32 仍按物品表类型**:
									// 把时装拖进金库时那条行要多 4 字节,否则后面的行整体错位。
									avatarType = avatarTypeRow(result.Rows[j].Template)
								}
								if send(0, 14, gamewire.SpaceItemUpdate(endpoint.Space, []gamewire.SpaceRow{{Record: row, TableTypeAtMostEleven: avatarType}})) != nil {
									return
								}
							}
							event(map[string]any{
								"kind": "vault_move_ack", "role": selected.ID,
								"from_space": move.FromSpace, "from": move.FromSlot, "from_template": move.FromID,
								"to_space": move.ToSpace, "to": move.ToSlot, "to_template": move.ToID,
								"amount": result.Amount,
							})
							continue
						default:
							err = fmt.Errorf("unsupported item move spaces %d->%d", move.FromSpace, move.ToSpace)
						}
						if err != nil {
							event(map[string]any{"kind": "item_move_rejected", "error": err.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							// 失败也要回包:客户端在等应答,不回包拖动状态会挂住。
							if send(1, 19, gamewire.ItemMoveRefusal(move.FromSpace, move.ToSpace)) != nil {
								return
							}
							// The client's local slot view may now disagree with the store (for
							// example it thought a held item's slot was empty). Re-publish the
							// authoritative bag + worn rows after a refusal so the UI converges
							// on persisted truth instead of retrying against stale slots.
							if selected != nil {
								if !refreshWorn("worn_refreshed_after_move_rejected", map[string]any{"rejected_error": err.Error()}) {
									return
								}
							}
						}
						continue
					}
					if selected != nil && frame.ID == 18 && frame.Kind == 1 {
						// 丢弃物品(ENUM_CMDPACKET_DELETE_ITEM)。用户 v78 实测反馈
						// "无法正常丢弃 然后也无法挪动了":客户端发出 CMD18 后一直等应答,
						// 服务端此前没有任何分支,确认框不关、后续拖动也一起被挡住。
						// 请求排布与 NOTI18 排布见 internal/characters/discard.go 与
						// internal/gamewire/discard.go 的取证注释。
						request, err := characters.DecodeDiscardRequest(plain)
						if err == nil && request.Space != 0 {
							// 只处理实测过的空间(主背包),其它空间没有取证,如实拒绝。
							err = fmt.Errorf("discard from space %d is not sourced", request.Space)
						}
						var discarded characters.Item
						if err == nil {
							discarded, err = store.Discard(context.Background(), selected.ID, request)
						}
						if err != nil {
							event(map[string]any{"kind": "discard_rejected", "error": err.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							// 失败也要回包:不回包客户端的丢弃确认框会一直挂着。
							if send(1, 18, characters.Refusal()) != nil {
								return
							}
							continue
						}
						if send(1, 18, gamewire.DiscardAck(request.Body)) != nil {
							return
						}
						// NOTI18(gamewire.DeletedItems)本轮**不发**:应答正文里的条目已经会让
						// 客户端自己按条目刷新管理器,而 2026-09-16 实测发空正文应答时客户端
						// 闪退,先把新包数量压到最少定位原因;NOTI13 权威快照紧随其后,背包显示
						// 仍然正确。若实测发现客户端需要 NOTI18 才摘格子,再把它加回来。
						items, itemErr := store.Items(context.Background(), selected.ID)
						if itemErr != nil {
							event(map[string]any{"kind": "discard_snapshot_error", "error": itemErr.Error()})
							continue
						}
						gold, _ := store.Gold(context.Background(), selected.ID)
						if send(0, 13, gamewire.MainInventorySnapshot(items, gold)) != nil {
							return
						}
						event(map[string]any{"kind": "item_discarded", "role": selected.ID, "slot": request.Slot, "template": request.Template, "count": request.Count, "remaining": discarded.Quantity})
						continue
					}
					if selected != nil && frame.ID == 707 && frame.Kind == 1 {
						// CMD707 ENUM_CMDPACKET_SHOP_PURCHASE_COUNT:商城/面板上的
						// "这件东西我还能买几次"查询(请求正文 = u32 商品号,见
						// characters.DecodeShopPurchaseCountQuery 的取证)。
						//
						// 客户端对 707 **有**接收处理器 0x1456E8C80,此前服务端从不回答
						// (177 个会话、330 次请求,本机全量审计里排第 6),它每次开商城
						// 都白等一次。应答形状见 gamewire.ShopPurchaseCounts:六段
						// "段计数 + 条目"是**无条件**读的,最小正文 = 1 分发标志 + 24 字节。
						//
						// 内容按"我们真的有什么"给:本机服务端不记录商店购买额度,
						// PVF 的额度字段也没有投影进任何目录,所以发六段全 0(没有任何
						// 一条购买计数记录)。**不编造额度** —— 编一个"还能买 10 次"
						// 会直接变成客户端界面上的假数字。
						query, qerr := characters.DecodeShopPurchaseCountQuery(plain)
						if qerr != nil {
							event(map[string]any{"kind": "shop_purchase_count_rejected", "error": qerr.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							continue
						}
						if send(1, 707, gamewire.ShopPurchaseCounts(nil)) != nil {
							return
						}
						event(map[string]any{"kind": "shop_purchase_count_sent", "role": selected.ID, "item": query.ItemID, "records": 0, "bytes": len(gamewire.ShopPurchaseCounts(nil))})
						continue
					}
					if selected != nil && frame.ID == 2036 {
						// CMD2036 ENUM_CMDPACKET_CERASHOP_ACTION:17 字节正文
						// (发送器 0x140ACC000 只写一段固定 0x11=17 字节,末 4 字节是入参
						// ecx;本机 104 份抓包、64 个会话,长度全为 24 = 17 + 密文补齐)。
						// 客户端对 2036 **没有**接收处理器,所以这里只留证、不回包、不改状态:
						// 17 字节里前 13 字节的来源没取证,按它改任何东西都是猜。
						event(map[string]any{"kind": "cerashop_action_observed", "role": selected.ID, "bytes": len(plain), "request_hex": fmt.Sprintf("%x", plain), "reply": "none (client has no 2036 handler)"})
						continue
					}
					if selected != nil && frame.ID == 63 {
						// CMD63 ENUM_CMDPACKET_CERA:客户端周期性问点券余额(空请求)。
						// 应答不是命令包 —— 客户端对 CMD63 没有命令处理器,余额是
						// **NOTI53** 推下来的(见 gamewire.CeraBalance 的取证注释)。
						ceraNow, ceraErr := store.Cera(context.Background(), selected.ID, wallet.Cera)
						if ceraErr != nil {
							event(map[string]any{"kind": "cera_read_failed", "error": ceraErr.Error()})
							continue
						}
						if sendErr := send(0, 53, gamewire.CeraBalance(ceraNow, wallet.Token, wallet.HappyToken)); sendErr != nil {
							return
						}
						event(map[string]any{"kind": "cera_balance_sent", "reason": "cmd63", "role": selected.ID, "cera": ceraNow})
						// **不要在这里加"通知打标"之类的试验发包**:2026-09-16 实测,空正文的
						// NOTI29(`cmd=29 bytes=0`)发出后约 2 秒客户端就 0xC0000005 闪退
						// (见 runtime/diagnostic-v78-20260916-234921/events.jsonl 与 client.log),
						// 之前几次"进游戏/买时装就闪退"都是它。任何空正文的通知都不能发。
						continue
					}
					if selected != nil && frame.ID == 64 && frame.Kind == 1 {
						// CMD64 ENUM_CMDPACKET_BUY_CERASHOP_ITEM:商城(点券)购买。请求排布与
						// 应答形状见 characters.DecodeCeraPurchase / gamewire.CeraPurchaseAck
						// 的取证注释(用 2026-09-16 用户真实购买捕获核对过请求)。
						purchase, err := characters.DecodeCeraPurchase(plain)
						var product catalog.CeraShopProduct
						var granted characters.Item
						var after uint32
						if err == nil && len(purchase.Items) != 1 {
							err = fmt.Errorf("only single-row cera purchases are sourced")
						}
						if err == nil {
							row, known := ceraShop.Product(purchase.Items[0].CommodityID)
							if !known {
								err = fmt.Errorf("commodity %d is absent from the cera shop catalog", purchase.Items[0].CommodityID)
							} else {
								product = row
							}
						}
						var placement characters.ItemPlacement
						if err == nil {
							// 商城物品的种类看它自己的 PVF 脚本(已并进商城目录),
							// 不去查掉落/任务/商店目录——那两份目录里没有商城货。
							placement = characters.ItemPlacement{Template: product.ItemID, Stackable: product.Stackable, StackLimit: product.StackLimit}
							switch {
							case product.Section == "[avatar]":
								// 时装落装扮背包(空间 1)。空间 1 的**投递**只有 NOTI14 一条路:
								// 这里走 id 14 是**实现选择**,不是"客户端读不了 id 13"——
								// 订正(2026-09-17,v90):NOTI13 的列表类型 1 **能带记录**
								// (见 gamewire.AvatarInventoryInit / SpaceItemUpdate 的取证)。
								// 时装增量走 id 14,且它的行要带 4 字节类型扩展。
								placement.Avatar = true
							case product.Stackable:
								min, max, ok := characters.StackableSlotRange(product.Kind)
								if !ok {
									err = fmt.Errorf("commodity %d grants kind %q with no sourced bag page", product.CommodityID, product.Kind)
								}
								placement.SlotMin, placement.SlotMax = min, max
							default:
								// 装备:进主背包 9-64(与 placeEquipment 同一规则)。这里不查身位映射,
								// 因为"能不能放进背包"与"能不能穿上"是两件事,身位只影响后者。
								placement.SlotMin, placement.SlotMax = 9, 64
							}
						}
						if err == nil {
							origin := fmt.Sprintf("cerashop:%d:%d:%d", selected.ID, product.CommodityID, time.Now().UnixNano())
							after, granted, err = store.PurchaseWithCera(context.Background(), selected.ID, product.CeraPrice, origin, placement, product.Count)
						}
						if err != nil {
							event(map[string]any{"kind": "cera_purchase_rejected", "error": err.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							// 失败也回包:客户端在等应答。同时照推一次余额,窗口里的数字不会停在旧值。
							if send(1, 64, gamewire.CeraPurchaseFailure()) != nil {
								return
							}
							now, ceraErr := store.Cera(context.Background(), selected.ID, wallet.Cera)
							if ceraErr == nil {
								if send(0, 53, gamewire.CeraBalance(now, wallet.Token, wallet.HappyToken)) != nil {
									return
								}
							}
							continue
						}
						// 分类传 -1(全表扫描):商城对象里的分区下标是 0..34,填商品号会让客户端
						// 寻址到分区向量外面闪退(见 gamewire.CeraPurchaseAck 的取证注释)。
						//
						// 奖励行留给"商城购物奖励"赠品:普通购买为 0 行。购买物本身由商品号在客户端的
						// 商城目录里查表显示,实际到账由随后的背包/装扮更新完成;把商品塞进奖励行会让
						// 客户端按赠品流程处理,等待窗反而收不掉(2026-09-17 实测)。
						//
						// 尾部第 ③ 个 u32 必须是**本次成交数量**:处理器入口拿它调
						// 0x140AC95E0(ctx, 商品号, -1, 数量) 结清客户端购物车表项。数量对不上时表项
						// 留着,成功处理器末尾的 `cmp [ctx+0x1420], 0` 判定未结清,直接跳过 E7C 等待窗
						// 关闭与 E77 结果窗创建 —— 这就是"回包到了、弹窗不消失"的成因。
						quantity := product.Count
						if quantity == 0 {
							quantity = 1
						}
						ack := gamewire.CeraPurchaseAck(gamewire.CeraCategoryAll, product.CommodityID, quantity, nil)
						// The client sends CMD64 before it commits the purchase controller state
						// (sender 0x1402B9754 returns, then writes state 3/1 at +0x88/+0x8D).
						// A loopback reply arrived in about 1.5 ms and ran the handler's B3B-window
						// close before that state/window registration completed. Give the UI one
						// frame to finish the send path; this is applied only after the atomic
						// checkout has committed and before the single authoritative ACK.
						time.Sleep(100 * time.Millisecond)
						// 顺序照参考实现(90CN):应答 → 余额 → 主背包权威快照。
						//
						// 2026-09-17 已定位"正在购买,请稍候"的两个成因:①成功体漏了尾部 3×u32+u8,
						// 读包器下溢触发 CMD217;②尾部第 ③ 个 u32(成交数量)没给,购物车表项不结清。
						// 现在整包 37 字节(零赠品行)且带数量。历史 24/44/65/85/86/108/129/130/233
						// 试验包、重复应答、NOTI64 与 CMD22/CMD2036 解锁都不要恢复。
						if send(1, 64, ack) != nil {
							return
						}
						if send(0, 53, gamewire.CeraBalance(after, wallet.Token, wallet.HappyToken)) != nil {
							return
						}
						if placement.Avatar && granted.Space == 1 {
							// 时装:投递空间 1 的那一条(NOTI14)。行形状按客户端自己的读序:
							// 212 记录 + 两段长度前缀块 + 尾部 u32 = **224 字节**(取证见
							// gamewire.SpaceItemUpdate;修正前的 212+4 = 216 少 8 字节,
							// 会让客户端把下一行的记录当成"块长度"读走)。
							// 扩展字段先给 0:客户端对类型 > 11 的物品也拿 0 走同一条容器接口
							// (构造默认值);时装该字段的取值语义(待实测)未定。
							row := gamewire.SpaceRow{Record: gamewire.StoredItemRecord(granted), TableTypeAtMostEleven: true}
							if send(0, 14, gamewire.SpaceItemUpdate(1, []gamewire.SpaceRow{row})) != nil {
								return
							}
						} else {
							items, itemErr := store.Items(context.Background(), selected.ID)
							if itemErr == nil {
								gold, _ := store.Gold(context.Background(), selected.ID)
								if send(0, 13, gamewire.MainInventorySnapshot(items, gold)) != nil {
									return
								}
							}
						}
						event(map[string]any{"kind": "cera_purchase_settled", "role": selected.ID, "commodity": product.CommodityID, "item": product.ItemID, "count": product.Count, "cera_price": product.CeraPrice, "cera_after": after, "slot": granted.Slot})
						continue
					}
					if selected != nil && frame.ID == 22 {
						// 出售物品。客户端在发出 CMD22 的同时把全局 SELL_ITEM 包锁
						// (0x14F07EB00)置 1,只有 CMD22 的应答(成功或失败都算)
						// 才会在 0x1456e5a97 把它清掉。服务端此前完全不应答,
						// 所以 2026-09-16 v75 里那一次出售之后,确认框的"确定"和
						// 一键出售窗口的"出售"按钮就都变成静默无效了。
						request, err := characters.DecodeSellRequest(plain)
						if err == nil && (len(deferredBirth) > 0 || tutorialSession != nil && tutorialSession.Active && !tutorialSession.Loaded) {
							err = fmt.Errorf("sell request while loading")
						}
						var sold []characters.SoldItem
						var gold uint32
						if err == nil {
							sold, gold, err = store.SellItems(context.Background(), selected.ID, request, saleValue)
						}
						var items []characters.Item
						if err == nil {
							items, err = store.Items(context.Background(), selected.ID)
						}
						if err != nil {
							event(map[string]any{"kind": "sell_rejected", "error": err.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							// 失败也必须回包,否则客户端的包锁永远解不开。
							if send(1, 22, characters.Refusal()) != nil {
								return
							}
							continue
						}
						if send(1, 22, gamewire.SoldItems(gold, sold)) != nil ||
							send(0, 13, gamewire.MainInventorySnapshot(items, gold)) != nil {
							return
						}
						rows := make([]map[string]any, 0, len(sold))
						for _, r := range sold {
							value, price, priceErr := gameplay.ItemPrices(r.Template)
							row := map[string]any{"slot": r.Slot, "template": r.Template, "quantity": r.Quantity, "unit": r.Unit, "source_value": value, "source_price": price}
							if priceErr != nil {
								row["source_error"] = priceErr.Error()
							}
							rows = append(rows, row)
						}
						event(map[string]any{"kind": "sell_settled", "role": selected.ID, "npc": request.NPC, "param": request.Param, "gold": gold, "rows": rows})
						continue
					}
					if selected != nil && frame.ID == 28 {
						p, err := starter.Profession(selected.Profession)
						if err == nil && (len(deferredBirth) > 0 || tutorialSession != nil && tutorialSession.Active && !tutorialSession.Loaded) {
							err = fmt.Errorf("skill move while loading")
						}
						var next [2][]gamewire.Skill
						var ack []byte
						if err == nil {
							next, ack, err = changeSkillSlots(p, currentSkillTrees, plain)
						}
						if err == nil {
							err = store.SaveSkillLayout(context.Background(), selected.ID, starter.Source.Checksum, storedSkillLayout(next))
						}
						if err != nil {
							event(map[string]any{"kind": "skill_move_rejected", "error": err.Error()})
							if send(1, 28, characters.Refusal()) != nil {
								return
							}
						} else {
							currentSkillTrees = next
							if send(1, 28, ack) != nil {
								return
							}
							event(map[string]any{"kind": "skill_layout_saved", "role": selected.ID, "tree": plain[0], "from": plain[1], "to": plain[2]})
						}
						continue
					}
					if selected != nil && frame.ID == 26 {
						request, requestErr := gamewire.DecodeDisjointRequest(plain)
						if requestErr == nil && (len(deferredBirth) > 0 || tutorialSession != nil && tutorialSession.Active) {
							requestErr = fmt.Errorf("disjoint requires a loaded town actor")
						}
						var sources []characters.Item
						if requestErr == nil {
							items, e := store.Items(context.Background(), selected.ID)
							requestErr = e
							for _, wanted := range request.SourceSlots {
								var source characters.Item
								for _, item := range items {
									if item.Space == 0 && item.Slot == wanted && item.ID != 0 {
										source = item
										break
									}
								}
								if source.ID == 0 {
									requestErr = fmt.Errorf("disjoint source item absent")
									break
								}
								sources = append(sources, source)
							}
						}
						var reward catalog.DisjointReward
						var stored characters.Item
						if requestErr == nil {
							for index, source := range sources {
								one, e := gameplay.DisjointEquipment(source.Template)
								if e != nil {
									requestErr = e
									break
								}
								if index == 0 {
									reward.Template = one.Template
								} else if reward.Template != one.Template {
									requestErr = fmt.Errorf("selected equipment resolves to different base cube types")
									break
								}
								if ^uint32(0)-reward.Count < one.Count {
									requestErr = fmt.Errorf("disjoint reward total overflow")
									break
								}
								reward.Count += one.Count
							}
						}
						if requestErr == nil {
							definition, ok := gameplay.Items[reward.Template]
							if !ok || !definition.Stackable {
								requestErr = fmt.Errorf("PVF disjoint reward definition absent")
							} else {
								bounds := [2]uint16{65, 120}
								if definition.Kind == "[material]" {
									bounds = [2]uint16{121, 176}
								}
								templates := make([]uint32, len(sources))
								for index := range sources {
									templates[index] = sources[index].Template
								}
								stored, requestErr = store.DisjointEquipmentBatch(context.Background(), selected.ID, request.SourceSlots, templates, reward.Template, reward.Count, definition.StackLimit, bounds[0], bounds[1])
							}
						}
						if requestErr != nil {
							event(map[string]any{"kind": "equipment_disjoint_rejected", "error": requestErr.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							if send(1, 26, []byte{0, 4}) != nil {
								return
							}
						} else {
							items, refreshErr := store.Items(context.Background(), selected.ID)
							if refreshErr == nil {
								var gold uint32
								gold, refreshErr = store.Gold(context.Background(), selected.ID)
								if refreshErr == nil {
									if send(1, 26, gamewire.DisjointSuccess(request, stored.Slot, reward.Template, reward.Count)) != nil || send(0, 13, gamewire.MainInventorySnapshot(items, gold)) != nil {
										return
									}
								}
							}
							if refreshErr != nil {
								event(map[string]any{"kind": "equipment_disjoint_refresh_error", "error": refreshErr.Error()})
								return
							}
							event(map[string]any{"kind": "equipment_disjoint_committed", "role": selected.ID, "source_slots": request.SourceSlots, "source_count": len(sources), "reward_slot": stored.Slot, "reward_template": reward.Template, "reward_granted": reward.Count, "reward_total": stored.Quantity, "pvf": gameplay.Rules["etc/disjoint.etc"].SHA256})
						}
						continue
					}
					if selected != nil && townSession != nil && len(deferredBirth) == 0 && (tutorialSession == nil || !tutorialSession.Active) && frame.ID == 1438 {
						if validateErr := gamewire.ValidateStoryDigestRequest(plain); validateErr != nil {
							event(map[string]any{"kind": "story_digest_rejected", "error": validateErr.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							continue
						}
						level, acceptErr := store.AcceptStoryDigest(context.Background(), selected.ID)
						if acceptErr != nil {
							event(map[string]any{"kind": "story_digest_persist_error", "error": acceptErr.Error()})
							continue
						}
						event(map[string]any{"kind": "story_digest_accepted", "role": selected.ID, "level": level})
						if send(0, gamewire.StoryDigestNotificationOpcode, gamewire.StoryDigestSnapshot(level)) != nil {
							return
						}
						event(map[string]any{"kind": "story_digest_snapshot_sent", "role": selected.ID, "level": level, "reason": "accept", "plain_bytes": gamewire.StoryDigestSnapshotSize})
						continue
					}
					if selected != nil && frame.ID == 495 {
						guide, guideErr := gamewire.ParseUiGuideCompleted(plain)
						if guideErr != nil {
							event(map[string]any{"kind": "ui_guide_rejected", "error": guideErr.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							continue
						}
						saved, saveErr := store.CompleteUIGuide(context.Background(), selected.ID, guide)
						if saveErr != nil {
							event(map[string]any{"kind": "ui_guide_persist_error", "error": saveErr.Error(), "role": selected.ID, "guide": guide})
							continue
						}
						if !saved {
							event(map[string]any{"kind": "ui_guide_not_saved", "role": selected.ID, "guide": guide})
							continue
						}
						event(map[string]any{"kind": "ui_guide_persisted", "role": selected.ID, "guide": guide})
						continue
					}
					if selected != nil && frame.ID == 2079 {
						synopsisID, synopsisErr := gamewire.ParseSynopsisReadID(plain)
						if synopsisErr != nil {
							event(map[string]any{"kind": "synopsis_read_rejected", "error": synopsisErr.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							continue
						}
						if !synopsisCatalog.Has(synopsisID) {
							event(map[string]any{"kind": "synopsis_read_ignored", "role": selected.ID, "synopsis": synopsisID, "reason": "absent_from_catalog"})
							continue
						}
						saved, saveErr := store.MarkSynopsisRead(context.Background(), selected.ID, synopsisID)
						if saveErr != nil {
							event(map[string]any{"kind": "synopsis_read_persist_error", "error": saveErr.Error(), "role": selected.ID, "synopsis": synopsisID})
							continue
						}
						if !saved {
							event(map[string]any{"kind": "synopsis_read_not_saved", "role": selected.ID, "synopsis": synopsisID})
							continue
						}
						allIDs, readErr := store.ReadSynopses(context.Background(), selected.ID)
						if readErr != nil {
							event(map[string]any{"kind": "synopsis_snapshot_read_error", "error": readErr.Error(), "role": selected.ID})
							continue
						}
						readSet := make([]int32, 0, len(allIDs))
						for _, id := range allIDs {
							if synopsisCatalog.Has(id) {
								readSet = append(readSet, id)
							}
						}
						body, buildErr := gamewire.SynopsisSnapshot(readSet)
						if buildErr != nil {
							event(map[string]any{"kind": "synopsis_snapshot_build_error", "error": buildErr.Error(), "role": selected.ID})
							continue
						}
						if send(0, gamewire.SynopsisNotificationOpcode, body) != nil {
							return
						}
						event(map[string]any{"kind": "synopsis_read_saved", "role": selected.ID, "synopsis": synopsisID, "quest": synopsisCatalog.Quests[synopsisID], "read_count": len(readSet), "plain_bytes": len(body)})
						continue
					}
					if selected != nil && frame.ID == 143 {
						flag, enabled, flagErr := characters.DecodeTutorialFlag(plain)
						if flagErr != nil {
							event(map[string]any{"kind": "tutorial_flag_rejected", "error": flagErr.Error(), "request_hex": fmt.Sprintf("%x", plain)})
							continue
						}
						if flagErr = store.SetTutorialFlag(context.Background(), selected.ID, starter.Source.Checksum, flag, enabled); flagErr != nil {
							event(map[string]any{"kind": "tutorial_flag_persist_error", "error": flagErr.Error(), "flag": flag, "enabled": enabled})
							continue
						}
						event(map[string]any{"kind": "tutorial_flag_persisted", "role": selected.ID, "flag": flag, "enabled": enabled})
						if send(1, 143, gamewire.TutorialFlagAck()) != nil {
							return
						}
						event(map[string]any{"kind": "tutorial_flag_ack_sent", "command": 143, "flag": flag, "enabled": enabled, "plain_bytes": 16})
						if tutorialSession == nil {
							continue
						}
					}
					if selected != nil && tutorialSession != nil && tutorialSession.Loaded && dungeonWornRefreshPending && frame.ID != 37 {
						// 客户端在 NOTI30 之后才发出的第一条请求(实测为 CMD585/1417/38)说明
						// 副本场景与本地角色已就绪;此时补发穿戴列表,重登记比较表参照物。
						dungeonWornRefreshPending = false
						if !refreshWorn("worn_refreshed_after_dungeon_room_ready", map[string]any{"trigger": frame.ID, "map": tutorialSession.Room.ID}) {
							return
						}
					}
					if selected != nil && tutorialSession != nil && (frame.ID == 15 || frame.ID == 16 || frame.ID == 19 || frame.ID == 37 || frame.ID == 39 || frame.ID == 43 || frame.ID == 44 || frame.ID == 143 || frame.ID == 45 || frame.ID == 117 || frame.ID == 191 || frame.ID == 46 || frame.ID == 47 || frame.ID == 393 || frame.ID >= 69 && frame.ID <= 72) {
						if frame.ID == 46 && tutorialSession.ResultPackets == nil && questSession != nil {
							tutorialSession.QuestExperiencePreview = questSession.CompletionExperience
						}
						packets, err := tutorialSession.Handle(frame.ID, plain)
						if err != nil {
							event(map[string]any{"kind": "tutorial_request_rejected", "command": frame.ID, "error": err.Error()})
							if frame.ID == 16 {
								if send(1, 16, []byte{0, 4, 0}) != nil {
									return
								}
							}
							if frame.ID == 19 && len(plain) >= 12 {
								if send(1, 19, gamewire.ItemMoveRefusal(plain[0], plain[11])) != nil {
									return
								}
							}
							if frame.ID == 393 {
								if send(1, 393, []byte{0}) != nil {
									return
								}
							}
							continue
						}
						for _, p := range packets {
							if send(p.Kind, p.ID, p.Body) != nil {
								return
							}
							os.WriteFile(filepath.Join(*out, fmt.Sprintf("%s-%s.bin", base, p.Name)), p.Body, 0600)
							event(map[string]any{"kind": p.Name, "command": p.ID, "plain_bytes": len(p.Body), "dungeon": tutorialSession.Dungeon.ID, "map": tutorialSession.Room.ID})
						}
						if frame.ID == 70 && tutorialSession.CardPhase == 2 {
							autoCardAt = time.Now().Add(4 * time.Second)
							event(map[string]any{"kind": "card_auto_select_armed", "delay_ms": 4000})
						} else if frame.ID == 71 || frame.ID == 72 || frame.ID == 16 {
							autoCardAt = time.Time{}
						}
						if frame.ID == 72 && len(plain) >= 3 && plain[0] == 1 && plain[1] == 2 && tutorialSession.Normal && tutorialSession.Completed && townSession != nil {
							if !resultReturnToTown("result_return_to_town_sent") {
								return
							}
							continue
						}
						if frame.ID == 72 && len(plain) >= 3 && plain[0] == 1 && plain[1] == 1 && tutorialSession.Normal && tutorialSession.Completed && townSession != nil && questSession != nil {
							// “开始下个任务”:客户端结果窗 146e620d0(win,3,1) 经 1449f50a0 先发 {1,1,1}
							// 再发 {1,3,1};两条都由上面的结算应答确认。action 1 之后客户端只等服务端
							// 推送(v70 实测),因此这里按当前任务表选出下一张剧情副本并定时推送
							// NOTI36/28/29;找不到候选时回退为返回城镇,不让结果窗停在等待态。
							if total, err := store.TotalExperience(context.Background(), selected.ID); err == nil {
								questSession.Role.Level = gameplay.Level(total)
							}
							next, chooseErr := questSession.NextClearMapDungeon(tutorialSession.Dungeon.ID)
							if chooseErr != nil {
								event(map[string]any{"kind": "result_next_dungeon_fallback_town", "role": selected.ID, "reason": chooseErr.Error()})
								if !resultReturnToTown("result_return_to_town_sent") {
									return
								}
								continue
							}
							session, err := tutorial.NewQuestDungeon(next, uint16(selected.ID))
							if err != nil {
								event(map[string]any{"kind": "result_next_dungeon_fallback_town", "role": selected.ID, "reason": err.Error()})
								if !resultReturnToTown("result_return_to_town_sent") {
									return
								}
								continue
							}
							session.Store = store
							session.Role = selected.ID
							session.Gameplay = &gameplay
							session.RandomOptions = &randomOptions
							session.OnClear = questSession.ClearMap
							session.Run = fmt.Sprintf("%s-normal-%d", base, time.Now().UnixNano())
							session.FatigueLimit = tutorialSession.FatigueLimit
							session.FatigueUsed = tutorialSession.FatigueUsed
							nextDungeon = session
							nextDungeonAt = time.Now().Add(time.Second)
							event(map[string]any{"kind": "result_next_dungeon_scheduled", "role": selected.ID, "dungeon": next.ID, "quest": next.QuestID, "map": session.Room.ID, "delay_ms": 1000})
							continue
						}
						if frame.ID == 37 {
							for _, p := range deferredBirth {
								if send(p.Kind, p.ID, p.Body) != nil {
									return
								}
								event(map[string]any{"kind": "birth_after_loading", "name": p.Name, "command": p.ID, "plain_bytes": len(p.Body)})
							}
							deferredBirth = nil
						}
					}
					if questSession != nil && questSession.Dirty {
						packets, err := questSession.Refresh()
						if err != nil {
							return
						}
						for _, p := range packets {
							if send(p.Kind, p.ID, p.Body) != nil {
								return
							}
							event(map[string]any{"kind": p.Name, "command": p.ID, "plain_bytes": len(p.Body)})
						}
					}
					if frame.ID == preloginID || frame.ID == 1554 {
						// Exact registrations: 2459 -> 14569e330; 1554 -> 1456a06a0.
						// Both success branches consume only the dispatcher's success
						// byte and advance the local login state machine.
						if frame.ID == 1554 && !prelogged {
							return
						}
						if len(plain) < 16 || binary.LittleEndian.Uint32(plain[:4]) != 12 || string(plain[4:16]) != "local-stage1" {
							return
						}
						payload := []byte{1}
						enc, e := cryptoref.EncryptPayload(keys[:334], frame.ID, payload)
						if e != nil {
							return
						}
						response := gamewire.ServerFrame(1, frame.ID, enc)
						if _, e = conn.Write(response); e != nil {
							return
						}
						prelogged = true
						if frame.ID == 1554 {
							prechecked = true
						}
						event(map[string]any{"kind": "prelogin_response", "command": frame.ID, "bytes": len(response), "identity": "synthetic_local_account"})
					}
					if frame.ID == 1 && prechecked {
						// Current CN success-path reads in 14569e860 require the
						// additional account flags absent from the old DFO fixture.
						// Local test profile: adult age 30, no PC-room, no optional
						// strings/blobs, and disabled optional service flags.
						// The uint64 at offset 5 is unconditionally read at 14569eb32.
						payload := make([]byte, 57)
						payload[0] = 1
						payload[1] = 30
						binary.LittleEndian.PutUint64(payload[5:13], uint64(time.Now().Unix()))
						enc, e := cryptoref.EncryptPayload(keys[:334], 1, payload)
						if e != nil {
							return
						}
						response := gamewire.ServerFrame(1, 1, enc)
						if _, e = conn.Write(response); e != nil {
							return
						}
						event(map[string]any{"kind": "login_response", "plain_bytes": len(payload), "wire_bytes": len(response)})
						logged = true
					}
					if frame.ID == 8 && logged {
						// Observed request is uint16 slot (ffff for all), then mode.
						if len(plain) < 3 || plain[2] != 2 {
							event(map[string]any{"kind": "unsupported_userinfo_mode", "request_hex": fmt.Sprintf("%x", plain), "selected": selected != nil})
							continue
						}
						if e := roster(); e != nil {
							return
						}
					}
					if frame.ID == 684 && logged {
						name, _, e := characters.NameRequest(plain)
						ok := false
						if e == nil {
							ok, e = store.Available(context.Background(), name)
						}
						payload := characters.Refusal()
						if e == nil && ok {
							payload = []byte{1}
						}
						if e = send(1, 684, payload); e != nil {
							return
						}
						event(map[string]any{"kind": "name_checked", "name": name, "available": ok})
					}
					if frame.ID == 5 && logged {
						job, name, options, e := characters.CreateRequest(plain)
						var role characters.Role
						if e == nil {
							profession, err := starter.Profession(job)
							if err != nil {
								e = err
							} else if branch, err := profession.CreationPreset(options, 1); err != nil {
								e = err
							} else if branch.Index != characters.CreationGrowth(options) {
								e = fmt.Errorf("creation branch does not match current PVF")
							}
						}
						if e == nil {
							role, e = store.Create(context.Background(), name, job, options)
						}
						if e != nil {
							// The 12 creation option bytes are the client's own record of the
							// mode and growth chosen in the create dialog. Normal creation on
							// this build is 00 00 00 00 ff 00 <growth> 00 00 00 00 00; anything
							// else is retained verbatim so an unmodelled dialog mode (for
							// example the Arad Odyssey entry) can be identified from evidence
							// instead of being guessed at.
							event(map[string]any{"kind": "create_rejected", "error": e.Error(), "creation_options_hex": fmt.Sprintf("%x", options)})
							if e = send(1, 5, characters.Refusal()); e != nil {
								return
							}
							continue
						}
						if e = send(1, 5, characters.CreateSuccess(role.Slot, role.Name)); e != nil {
							return
						}
						event(map[string]any{"kind": "character_committed", "id": role.ID, "slot": role.Slot, "name": role.Name, "profession": role.Profession, "growth": role.Growth, "creation_options_hex": fmt.Sprintf("%x", role.Options)})
						if role.Mode == characters.CharacterModeOdyssey {
							// Arad Odyssey's own rule file grants [create reward] the
							// moment the character exists. The box lands in the bag the
							// entry snapshot already carries, so it shows up without a
							// separate packet: entering the role sends the space-0 list.
							if items, grantErr := odyssey.GrantCreateReward(context.Background(), store, role.ID); grantErr != nil {
								event(map[string]any{"kind": "odyssey_create_reward_failed", "role": role.ID, "error": grantErr.Error()})
							} else {
								for _, item := range items {
									event(map[string]any{"kind": "odyssey_create_reward", "role": role.ID, "item": item.Template, "slot": item.Slot, "quantity": item.Quantity})
								}
							}
						}
						store.Export(context.Background(), filepath.Join(*out, "characters.json"))
						if e = roster(); e != nil {
							return
						}
						if !enterRole(role) {
							return
						}
						event(map[string]any{"kind": "created_character_auto_entered", "id": role.ID, "profession": role.Profession})
					}
					if frame.ID == 6 && logged {
						slot, name, err := characters.DeleteRequest(plain)
						if err == nil && selected != nil {
							err = fmt.Errorf("cannot delete while a character is entered")
						}
						if err == nil {
							err = store.Delete(context.Background(), slot, name)
						}
						if err != nil {
							event(map[string]any{"kind": "delete_rejected", "error": err.Error()})
							if send(1, 6, characters.Refusal()) != nil {
								return
							}
							continue
						}
						if send(1, 6, characters.DeleteSuccess(slot)) != nil {
							return
						}
						if roster() != nil {
							return
						}
						event(map[string]any{"kind": "character_deleted", "slot": slot, "name": name})
					}
					if frame.ID == 295 && logged {
						r, err := characters.DecodeOrder(plain)
						if err == nil && selected != nil {
							err = fmt.Errorf("roster drag while entered")
						}
						if err == nil {
							err = store.Reorder(context.Background(), r)
						}
						body := []byte{1}
						if err != nil {
							body = []byte{0, 19, 0}
							event(map[string]any{"kind": "roster_order_rejected", "error": err.Error()})
						} else {
							event(map[string]any{"kind": "roster_order_saved", "request": r})
						}
						if send(1, 295, body) != nil {
							return
						}
					}
				}
			}()
		}
	}()
	event(map[string]any{"kind": "ready", "channel": directory.Addr().String(), "game": game.Addr().String()})
	if *seconds == 0 {
		select {}
	}
	time.Sleep(time.Duration(*seconds) * time.Second)
}
