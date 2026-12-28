// dfo115gmtool —— 115us 单机服 GM 工具。
//
// 用法：
//
//	DFO115GMTool.exe -root D:\115us
//
// 启动后只在 127.0.0.1 上监听一个随机端口，并自动打开浏览器界面。
// 所有发放都走仓库既有的事务 + 幂等 + 审计路径（与 cmd/admin 完全一致），
// 不直接改表、不凭空造物品。
package main

import (
	"context"
	"crypto/rand"
	"dfolauncher/gm/internal/dbx"
	"dfolauncher/gm/internal/gmapi"
	"dfolauncher/gm/internal/servercompat/admin"
	"dfolauncher/gm/internal/servercompat/catalog"
	"dfolauncher/gm/internal/servercompat/inventory"
	"dfolauncher/gm/internal/servercompat/storage"
	"encoding/hex"
	"encoding/json"
	"flag"
	"fmt"
	"io"
	"log"
	"net"
	"net/http"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"runtime/debug"
	"runtime/pprof"
	"strconv"
	"strings"
	"sync"
	"time"
	"unicode/utf8"

	"golang.org/x/text/encoding/simplifiedchinese"
)

type paths struct {
	resourceCache  string
	dataSource     string
	resources      *gmResourceCatalogs
	lazyDetails    bool
	root           string
	storage        string
	configs        string
	namesZH        string
	namesEN        string
	namesClient    string
	itemIndex      string
	equipmentSlots string
	equipmentJobs  string
	itemRarity     string
	itemDetail     string
	itemText       string
	lootCatalog    string
	bagRules       string
	equipCatalog   string
	clientPVF      string
	equipmentFull  string
}

// 独立发布包 D:\115us\gm-tool 里的默认路径。
// 找不到时 LoadItemIndex 会回落到 loot + equipment 目录，名字则回落到 names.zh.json。
const (
	// defaultItemIndex 是全量物品库（386230 件）。
	defaultItemIndex = `D:\115us\gm-tool\configs\items.index.json`
	// defaultNamesClient 是 names.go 从客户端内层 PVF 的 string/*.uv.str 文本表
	// 导出的名字表 —— 这才是游戏里显示的名字，优先于 runtime/l10n/names.zh.json。
	defaultNamesClient = `D:\115us\gm-tool\configs\names.client.json`
	// defaultEquipmentSlots 是 names.go 从装备目录导出的 id -> [部位cell, 最低等级] 表。
	defaultEquipmentSlots = `D:\115us\gm-tool\configs\equipment.slots.json`
	// defaultEquipmentJobs 是 name.go 从每件装备的 [usable job] 导出的职业限制表（只收录有限制的）。
	defaultEquipmentJobs = `D:\115us\gm-tool\configs\equipment.jobs.json`
	// defaultItemRarity 是每件物品的 [rarity] 导出表（覆盖全部物品，不只是装备）。
	defaultItemRarity = `D:\115us\gm-tool\configs\item.rarity.json`
	// defaultItemDetail 是装备参数的导出表（悬停详情卡的"装备参数/物品信息"来源）。
	defaultItemDetail = `D:\115us\gm-tool\configs\item.detail.json`
	// defaultItemText 是物品说明文本表（基础说明/详细说明/物品背景），由中文客户端文本表抽出。
	defaultItemText = `D:\115us\gm-tool\configs\item.text.json`
	// defaultEquipmentFull 是对客户端内层 PVF 全量遍历得到的装备目录（121726 行），
	// 用来补齐 configs/equipment.current37.json（19955 行）没覆盖到的物品。
	// 由上游仓库的 cmd/equipmentfull 产出；缺失时 -build-data 只用 current37。
	defaultEquipmentFull = `D:\115us\upstream\repo\server\work\dfo-lan\configs\equipment-full.json`
)

func resolvePaths(root string) paths {
	base := filepath.Join(root, "server", "work", "dfo-lan")
	l10n := filepath.Join(base, "runtime", "l10n")
	configs := filepath.Join(base, "configs")
	return paths{
		root:           root,
		storage:        filepath.Join(base, "runtime", "storage", "local.json"),
		configs:        configs,
		namesZH:        filepath.Join(l10n, "names.zh.json"),
		namesEN:        filepath.Join(l10n, "names.en.json"),
		namesClient:    defaultNamesClient,
		itemIndex:      defaultItemIndex,
		equipmentSlots: defaultEquipmentSlots,
		equipmentJobs:  defaultEquipmentJobs,
		itemRarity:     defaultItemRarity,
		itemDetail:     defaultItemDetail,
		itemText:       defaultItemText,
		lootCatalog:    filepath.Join(configs, "loot.next25.json"),
		bagRules:       filepath.Join(configs, "inventory.next29.json"),
		equipCatalog:   filepath.Join(configs, "equipment.current37.json"),
		clientPVF:      filepath.Join(root, "client", "Script.pvf"),
		equipmentFull:  defaultEquipmentFull,
	}
}

// applyOverrides 用命令行显式给出的目录覆盖默认路径。
// 独立发布包 D:\115us\gm-tool 通过 scripts/gmweb.py 传入它自己的 configs 路径。
func (p *paths) applyOverrides(lootCatalog, bagRules, equipCatalog, itemIndex, namesClient, equipmentSlots, equipmentJobs, itemRarity, itemDetail, itemText string) {
	for _, o := range []struct {
		v   string
		dst *string
	}{
		{lootCatalog, &p.lootCatalog},
		{bagRules, &p.bagRules},
		{equipCatalog, &p.equipCatalog},
		{itemIndex, &p.itemIndex},
		{namesClient, &p.namesClient},
		{equipmentSlots, &p.equipmentSlots},
		{equipmentJobs, &p.equipmentJobs},
		{itemRarity, &p.itemRarity},
		{itemDetail, &p.itemDetail},
		{itemText, &p.itemText},
	} {
		if strings.TrimSpace(o.v) != "" {
			*o.dst = o.v
		}
	}
}

// resolveDataFile 按候选顺序挑一个真实存在的文件，让发布包可以整体搬到任意路径。
// 显式给出的路径优先；否则依次尝试传入的候选目录（物品库同目录 / exe 的 ../configs /
// exe 同目录 configs / -root 环境的 configs），最后才是本机的历史默认路径。
// 全都不存在时返回第一个候选，方便报错时指向它。
func resolveDataFile(explicit, name string, dirs []string, fallback string) string {
	if strings.TrimSpace(explicit) != "" {
		return explicit
	}
	var candidates []string
	for _, d := range dirs {
		if strings.TrimSpace(d) == "" {
			continue
		}
		candidates = append(candidates, filepath.Join(d, name))
	}
	if fallback != "" {
		candidates = append(candidates, fallback)
	}
	for _, c := range candidates {
		if fi, err := os.Stat(c); err == nil && !fi.IsDir() {
			return c
		}
	}
	if len(candidates) > 0 {
		return candidates[0]
	}
	return ""
}

type server struct {
	desktopMu       sync.Mutex
	resourcesOnly   bool
	resourceProfile *appearanceProfile
	difficulty      *gmapi.Server
	difficultyMu    sync.Mutex
	metadataCursor  int
	store           *storage.Store
	admin           *admin.Service
	index           *ItemIndex
	paths           paths
	token           string
	loot            catalog.LootCatalog
	started         time.Time
	operator        string
	iconMap         *iconMap
	// >>> [115US-MOD:gmtool-5051] 5051 GM后台
	noIcons bool
	// <<< [115US-MOD:gmtool-5051]
	icons              *iconStore
	classNames         *classNames
	detailMap          *detailMapFile
	itemTexts          *itemTextStore
	avatarMap          *avatarMapFile
	avatarSets         *avatarSetCatalog
	wardrobeMembership map[uint32][]string
	anims              *animCache
	appearanceChecks   map[string]error
	// 角色立绘的 PVF 解析结果，进程内常驻（一个进程只服务一个客户端资源目录）。
	artMu         sync.Mutex
	cutscenes     map[cutsceneKey][]cutsceneEntry
	awakenings    map[int]awakeningSets
	professionChr map[int]string
}

func main() {
	// 桌面 GM 不采用服务器吞吐优先的默认堆增长比例，尊重显式环境配置。
	if os.Getenv("GOGC") == "" {
		debug.SetGCPercent(40)
	}
	if os.Getenv("GOMEMLIMIT") == "" {
		debug.SetMemoryLimit(3 << 30)
	}
	resourceBridge := flag.Bool("resource-bridge", false, "本地展示与难度管道，不连接存档或监听端口")
	stdio := flag.Bool("stdio", false, "启动器专用管理管道，不监听端口、不打开浏览器、不启动存储")
	startStorageFlag := flag.Bool("start-storage", false, "用户主动连接管理工具时，仅检查已有存档")
	dataSource := flag.String("data-source", "pvf", "游戏资源来源：pvf 直读当前客户端，json 显式兼容旧目录")
	root := flag.String("root", `D:\115us`, "115us 环境根目录")
	listen := flag.String("listen", "127.0.0.1:0", "本地监听地址")
	openBrowser := flag.Bool("open", true, "启动后自动打开浏览器")
	operator := flag.String("operator", "gm-tool", "审计里记录的操作用户")
	// 兼容独立发布包 D:\115us\gm-tool 的启动参数（scripts/gmweb.py 会全部传进来）。
	storagePath := flag.String("storage", "", "local.json 路径（默认 -root 下的 runtime/storage/local.json）")
	itemIndexPath := flag.String("item-index", "", "JSON 兼容模式的物品索引路径；PVF 模式直接使用当前客户端索引")
	lootCatalog := flag.String("loot-catalog", "", "掉落目录路径（默认 -root 下的 configs/loot.next25.json）")
	bagRules := flag.String("bag-rules", "", "背包规则路径（默认 -root 下的 configs/inventory.next29.json）")
	equipCatalog := flag.String("equipment-catalog", "", "装备目录路径（默认 -root 下的 configs/equipment.current37.json）")
	// 名字与部位这两个"和游戏对齐"的数据源，见 names.go 的包注释。
	namesClient := flag.String("names-client", "",
		"客户端 PVF 文本表导出的名字表 names.client.json（游戏里显示的名字；留空则自动查找，缺失时回落到 runtime/l10n/names.zh.json）")
	equipmentSlots := flag.String("equipment-slots", "",
		"装备部位/等级表 equipment.slots.json（留空则自动查找，缺失时回落到只用 -equipment-catalog 分部位）")
	equipmentJobs := flag.String("equipment-jobs", "",
		"职业限制表 equipment.jobs.json（留空则自动查找；缺失时所有物品按通用处理）")
	itemRarity := flag.String("item-rarity", "",
		"品质表 item.rarity.json（留空则自动查找；缺失时品质沿用物品库里的值）")
	itemText := flag.String("item-text", "",
		"物品说明文本表 item.text.json（留空则自动查找；缺失时详情卡不显示说明文本）")
	itemDetail := flag.String("item-detail", "",
		"装备参数表 item.detail.json（留空则自动查找；缺失时详情卡只显示基础信息）")
	// -build-data 是离线的一次性数据准备步骤，不需要数据库，也不碰 runtime/l10n/*。
	buildData := flag.Bool("build-data", false,
		"只生成 names.client.json 与 equipment.slots.json 后退出（不需要数据库）")
	iconMapFlag := flag.String("icon-map", "",
		"物品图标映射表 icon-map.json（留空则自动查找；缺失时图标功能自动降级）")
	buildIconMap := flag.Bool("build-icon-map", false,
		"只生成 icon-map.json 后退出（读内层 PVF 取每个物品的 [icon]，需要几分钟，不连数据库）")
	// >>> [115US-MOD:gmtool-5051] 5051 GM后台
	noIcons := flag.Bool("no-icons", true,
		"禁用物品图标（默认禁用）：跳过首次准备里的图标索引生成、不加载 icon-map、item.icon 返回错误——网页端不需要图标，砍掉这条链路可大幅降低首次准备时长与读取量")
	// <<< [115US-MOD:gmtool-5051]
	iconProbe := flag.Uint("icon-probe", 0,
		"诊断：打印该物品定义的 [icon] 解析过程后退出（需要读内层 PVF）")
	itemProbe := flag.Uint("item-probe", 0,
		"诊断：打印该物品定义的全文后退出（需要读内层 PVF，不连数据库）")
	detailProbe := flag.String("detail-probe", "",
		"诊断：打印物品悬停详情后退出，多个 ID 用逗号分隔（不连数据库）")
	scriptProbe := flag.String("script-probe", "", "诊断：只读输出客户端 PVF 内指定脚本（不连数据库）")
	sectionSurvey := flag.Int("section-survey", 0,
		"诊断：扫描装备定义、按出现次数打印前 N 个段名后退出（不连数据库）")
	stringProbe := flag.String("string-probe", "",
		"诊断：在客户端字符串表里按子串搜 key/值后退出（不连数据库）")
	tableProbe := flag.Bool("table-probe", false,
		"诊断：列出内层 PVF 里全部 string/*.uv.str 文本表后退出（不连数据库）")
	npkProbe := flag.String("npk-probe", "",
		"诊断：列出该 NPK 的条目并解帧为 PNG 后退出（不连数据库）")
	npkAudit := flag.String("npk-audit", "", "只读检查指定目录全部时装 NPK 的帧与配色，不输出图片、不连接数据库")
	npkMatch := flag.String("npk-match", "", "诊断：配合 -npk-probe 过滤条目名")
	npkOut := flag.String("npk-out", "", "诊断：配合 -npk-probe 指定 PNG 输出目录")
	npkFrames := flag.Int("npk-frames", 1, "诊断：配合 -npk-probe 指定每项解多少帧")
	npkLimit := flag.Int("npk-limit", 6, "诊断：配合 -npk-probe 指定最多列几项")
	npkSearch := flag.String("npk-search", "", "诊断：在 ImagePacks2 全量 NPK 里按条目名子串搜索后退出")
	prepareResources := flag.Bool("prepare-resources", false, "仅从本地客户端准备 GM 缓存，不连接数据库")
	saveCompatProbe := flag.Bool("save-compat-probe", false, "只读核对存档身份与职业定义，不修改存档")
	resourceSeeds := flag.String("resource-seeds", "", "小型中文修正字典目录")
	clientDir := flag.String("client-dir", "", "启动器所选客户端目录")
	warmAnim := flag.Bool("warm-anim", false, "从客户端预读全部站立动画并写入缓存")
	buildAvatarMap := flag.Bool("build-avatar-map", false, "导出时装外观映射（物品→部位/贴图编号/层，供运行时零 PVF 依赖）")
	buildAvatarData := flag.String("build-avatar-data", "", "全量提取时装定义及来源记录到指定目录，不连接数据库")
	buildQuestTextPath := flag.String("build-quest-text", "", "导出当前客户端任务名称和说明，不连接数据库")
	buildItemNamesPath := flag.String("build-item-names", "", "按原始定义导出道具名称及中韩对照到指定文件，不连接数据库")
	checkAvatarData := flag.String("check-avatar-data", "", "离线校验指定目录的全量时装数据与详情链路")
	appearJob := flag.String("appearance-job", "", "诊断：角色职业（配合 -appearance-probe）")
	appearAudit := flag.Bool("appearance-audit", false, "只读核对全部时装的站街及进图贴图、配色与帧引用，不连接数据库")
	appearPart := flag.String("appearance-part", "", "外观检查限定部位，例如 skin；留空检查全部时装")
	avatarSetAudit := flag.Bool("avatar-set-audit", false, "只读整理并核对时装套装关联，不连接数据库")
	appearItems := flag.String("appearance-items", "", "诊断：时装物品 ID，逗号分隔（配合 -appearance-probe）")
	appearOut := flag.String("appearance-out", "", "诊断：合成图输出目录（配合 -appearance-probe）")
	appearAction := flag.String("appearance-action", "stay", "诊断：动作名（配合 -appearance-probe）")
	imagePacks := flag.String("image-packs", "", "诊断：ImagePacks2 目录（配合 -npk-search）")
	pathProbe := flag.String("path-probe", "",
		"诊断：按子串搜索内层 PVF 的文件路径后退出（不连数据库）")
	contentProbe := flag.String("content-probe", "",
		"诊断：在客户端 PVF 脚本文本里按子串搜索后退出（不连数据库）")
	portraitProbe := flag.Bool("portrait-probe", false,
		"诊断：逐职业解析角色头像与各级觉醒立绘后退出（不连数据库）")
	portraitOut := flag.String("portrait-out", "", "诊断：立绘 PNG 输出目录（配合 -portrait-probe）")
	conditionSurvey := flag.Int("condition-survey", 0,
		"诊断：统计 [if]/[then] 条件块里的段名与次数、打印前 N 个后退出（不连数据库）")
	effectKeys := flag.Int("effect-keys", 0,
		"诊断：统计装备效果里的词条 key 与次数、打印前 N 个后退出（不连数据库）")
	buildSlotMap := flag.Bool("build-slot-map", false,
		"只重建 equipment.slots.json 与 equipment.jobs.json（遍历内层 PVF 的 [equipment type]/[usable job]，不连数据库）")
	classProbe := flag.Bool("class-probe", false,
		"诊断：打印由客户端名字表推导出的职业名表后退出")
	clientPVF := flag.String("client-pvf", "", "客户端 Script.pvf 或已解密内层 PVF")
	equipmentFull := flag.String("equipment-full", defaultEquipmentFull,
		"-build-data：可选的补充装备目录（用于提高部位覆盖率）")
	// 下面三个参数独立包会传，但本工具的发放路径（admin.Service + inventory.Awarder）
	// 不使用角色模板/成长/经验规则，因此只接受不生效。
	charCatalog := flag.String("character-catalog", "", "（可接受但忽略）角色模板目录")
	progCatalog := flag.String("progression-catalog", "", "（可接受但忽略）成长目录")
	progRules := flag.String("progression-rules", "", "（可接受但忽略）经验规则")
	heapProfile := flag.String("heap-profile", "", "诊断：退出时保存 Go 堆快照，不启动诊断网络端口")
	flag.Parse()
	if *heapProfile != "" {
		defer func() {
			runtime.GC()
			f, err := os.Create(*heapProfile)
			if err != nil {
				log.Printf("保存堆快照失败：%v", err)
				return
			}
			defer f.Close()
			if err = pprof.WriteHeapProfile(f); err != nil {
				log.Printf("保存堆快照失败：%v", err)
			}
		}()
	}
	if (*stdio || *resourceBridge) && strings.TrimSpace(*clientDir) == "" {
		log.Fatal("GM 管道必须使用启动器传入的客户端目录")
	}
	if *clientDir == "" {
		*clientDir = filepath.Join(*root, "client")
	}
	if *stdio || *clientPVF == "" {
		*clientPVF = filepath.Join(*clientDir, "Script.pvf")
	}

	if *imagePacks == "" {
		*imagePacks = filepath.Join(filepath.Dir(*clientPVF), "ImagePacks2")
	}

	// 发布包可能被解压到任意路径（不是 D:\115us），所以这几个数据文件按候选目录
	// 自动定位：物品库同目录 → exe 的 ../configs（发布包里就是它自己的 configs）
	// → exe 同目录 configs → -root 环境的 configs。显式传入的路径永远优先。
	exeDir := ""
	if exe, e := os.Executable(); e == nil {
		exeDir = filepath.Dir(exe)
	}
	defaultDirs := func(extra ...string) []string {
		dirs := append([]string{}, extra...)
		if exeDir != "" {
			dirs = append(dirs, filepath.Join(exeDir, "..", "configs"), filepath.Join(exeDir, "configs"))
		}
		dirs = append(dirs, filepath.Join(*root, "server", "work", "dfo-lan", "configs"))
		return dirs
	}
	itemIndexResolved := resolveDataFile(*itemIndexPath, "items.index.json", defaultDirs(), defaultItemIndex)
	namesClientResolved := resolveDataFile(*namesClient, "names.client.json",
		defaultDirs(filepath.Dir(itemIndexResolved)), defaultNamesClient)
	equipmentSlotsResolved := resolveDataFile(*equipmentSlots, "equipment.slots.json",
		defaultDirs(filepath.Dir(itemIndexResolved)), defaultEquipmentSlots)
	equipmentJobsResolved := resolveDataFile(*equipmentJobs, "equipment.jobs.json",
		defaultDirs(filepath.Dir(itemIndexResolved)), defaultEquipmentJobs)
	itemRarityResolved := resolveDataFile(*itemRarity, "item.rarity.json",
		defaultDirs(filepath.Dir(itemIndexResolved)), defaultItemRarity)
	itemTextResolved := resolveDataFile(*itemText, "item.text.json",
		defaultDirs(filepath.Dir(itemIndexResolved)), defaultItemText)
	itemDetailResolved := resolveDataFile(*itemDetail, "item.detail.json",
		defaultDirs(filepath.Dir(itemIndexResolved)), defaultItemDetail)
	iconMapResolved := resolveDataFile(*iconMapFlag, "icon-map.json",
		defaultDirs(filepath.Dir(itemIndexResolved)), filepath.Join(*root, "gm-tool", "configs", "icon-map.json"))

	p := resolvePaths(*root)
	clientArchiveCache.optionalLocalization = *resourceBridge
	if *resourceBridge {
		if strings.TrimSpace(*clientDir) == "" || *dataSource != "pvf" {
			log.Fatal("资源管道需要本地客户端及PVF模式")
		}
		p.resourceCache = filepath.Join(*root, "resource-cache")
		p.storage = filepath.Join(*root, "rules", "local.json")
	}
	p.dataSource = strings.ToLower(strings.TrimSpace(*dataSource))
	if p.dataSource != "pvf" && p.dataSource != "json" {
		log.Fatal("数据来源仅支持 pvf 或 json")
	}
	if strings.TrimSpace(*storagePath) != "" {
		p.storage = *storagePath
	}
	p.applyOverrides(*lootCatalog, *bagRules, *equipCatalog, itemIndexResolved, namesClientResolved, equipmentSlotsResolved, equipmentJobsResolved, itemRarityResolved, itemDetailResolved, itemTextResolved)
	// 显式给了配置路径时，configs 目录以用户给的为准（独立包不在 -root 下面）。
	p.configs = filepath.Dir(p.lootCatalog)
	p.clientPVF, p.equipmentFull = *clientPVF, *equipmentFull
	if *saveCompatProbe {
		if err := probeGMSaveCompatibility(p); err != nil {
			log.Fatalf("只读存档兼容检查失败：%v", err)
		}
		return
	}
	if *buildQuestTextPath != "" {
		if err := buildQuestText(p, *clientPVF, *buildQuestTextPath); err != nil {
			log.Fatal(err)
		}
		return
	}
	if *buildItemNamesPath != "" {
		if err := buildItemNames(p, *clientPVF, *buildItemNamesPath); err != nil {
			log.Fatal(err)
		}
		return
	}
	if *avatarSetAudit {
		sets, err := loadAvatarSets(p)
		if err != nil {
			log.Fatal(err)
		}
		counts := map[string]int{}
		for _, set := range sets.Sets {
			counts[set.Job+"/"+set.Family]++
		}
		b, _ := json.Marshal(counts)
		fmt.Printf("时装套装关联：%d 组；职业分布：%s\n", len(sets.Sets), b)
		return
	}
	if *checkAvatarData != "" {
		if err := checkAvatarCatalog(p, *checkAvatarData); err != nil {
			log.Fatal(err)
		}
		return
	}
	if *buildAvatarData != "" {
		if err := buildAvatarCatalog(p, *clientPVF, *buildAvatarData); err != nil {
			log.Fatal(err)
		}
		return
	}

	// 数据准备模式：只读 PVF/装备目录，写两个新文件，不连数据库。
	if *buildData {
		if err := buildDataFiles(p); err != nil {
			log.Fatalf("-build-data 失败：%v", err)
		}
		return
	}
	// 图标映射表准备模式：读内层 PVF 取每个物品的 [icon]，只写一张几 MB 的表。
	if *buildIconMap {
		if err := buildIconMapFiles(p, *clientPVF, iconMapResolved); err != nil {
			log.Fatalf("-build-icon-map 失败：%v", err)
		}
		return
	}
	if *iconProbe > 0 {
		if err := probeIconField(p, uint32(*iconProbe), *clientPVF); err != nil {
			log.Fatalf("-icon-probe 失败：%v", err)
		}
		return
	}
	if *itemProbe > 0 {
		if err := probeItemDef(p, uint32(*itemProbe), *clientPVF); err != nil {
			log.Fatalf("-item-probe 失败：%v", err)
		}
		return
	}
	if *warmAnim {
		if err := warmAnimCache(p, *clientPVF); err != nil {
			log.Fatalf("-warm-anim 失败：%v", err)
		}
		return
	}
	if *buildAvatarMap {
		out := filepath.Join(p.configs, "avatar.appearance.json")
		if err := buildAvatarMapFiles(p, *clientPVF, out); err != nil {
			log.Fatalf("-build-avatar-map 失败：%v", err)
		}
		return
	}
	if *appearAudit {
		if err := auditAppearance(p, *clientPVF, *appearPart); err != nil {
			log.Fatal(err)
		}
		return
	}
	if *appearJob != "" && *appearOut != "" {
		if err := probeAppearance(p, *clientPVF, *clientPVF, *appearJob, *appearItems, *appearOut, *appearAction); err != nil {
			log.Fatalf("-appearance-probe 失败：%v", err)
		}
		return
	}
	if *npkSearch != "" {
		if err := probeNPKSearch(*imagePacks, *npkSearch, 30); err != nil {
			log.Fatalf("-npk-search 失败：%v", err)
		}
		return
	}
	if *npkAudit != "" {
		if err := auditAvatarNPK(*npkAudit); err != nil {
			log.Fatalf("时装资源检查失败：%v", err)
		}
		return
	}
	if *npkProbe != "" {
		if err := probeNPK(*npkProbe, *npkMatch, *npkOut, *npkFrames, *npkLimit); err != nil {
			log.Fatalf("-npk-probe 失败：%v", err)
		}
		return
	}
	if *pathProbe != "" {
		for _, needle := range strings.Split(*pathProbe, ",") {
			if err := probePaths(p, *clientPVF, strings.TrimSpace(needle), 100); err != nil {
				log.Fatalf("-path-probe 失败：%v", err)
			}
		}
		return
	}
	if *contentProbe != "" {
		for _, needle := range strings.Split(*contentProbe, ",") {
			if err := probeContent(p, *clientPVF, strings.TrimSpace(needle), 40); err != nil {
				log.Fatalf("-content-probe 失败：%v", err)
			}
		}
		return
	}
	if *portraitProbe {
		if err := probePortraits(p, *clientPVF, *portraitOut); err != nil {
			log.Fatalf("-portrait-probe 失败：%v", err)
		}
		return
	}
	if *conditionSurvey > 0 {
		if err := surveyConditionSections(p, *clientPVF, *conditionSurvey); err != nil {
			log.Fatalf("-condition-survey 失败：%v", err)
		}
		return
	}
	if *effectKeys > 0 {
		if err := surveyEffectKeys(p, *clientPVF, *effectKeys); err != nil {
			log.Fatalf("-effect-keys 失败：%v", err)
		}
		return
	}
	if *tableProbe {
		if err := probeTables(p, *clientPVF); err != nil {
			log.Fatalf("-table-probe 失败：%v", err)
		}
		return
	}
	if *stringProbe != "" {
		if err := probeStrings(p, *clientPVF, *stringProbe, 20); err != nil {
			log.Fatalf("-string-probe 失败：%v", err)
		}
		return
	}
	if *sectionSurvey > 0 {
		if err := surveySections(p, *clientPVF, *sectionSurvey); err != nil {
			log.Fatalf("-section-survey 失败：%v", err)
		}
		return
	}
	if *scriptProbe != "" {
		archive, err := openGMArchive(*clientPVF)
		if err != nil {
			log.Fatal(err)
		}
		for _, path := range strings.Split(*scriptProbe, ",") {
			path = strings.TrimSpace(path)
			text, err := archive.ReadText(path)
			if err != nil {
				log.Fatal(err)
			}
			fmt.Printf("脚本：%s\n%s\n", path, text)
		}
		return
	}
	if *detailProbe != "" {
		for _, value := range strings.Split(*detailProbe, ",") {
			id, err := strconv.ParseUint(strings.TrimSpace(value), 10, 32)
			if err != nil || id == 0 {
				log.Fatalf("详情诊断的物品 ID 无效：%s", value)
			}
			if err := probeItemDetail(p, uint32(id)); err != nil {
				log.Fatalf("-detail-probe 失败：%v", err)
			}
		}
		return
	}
	// 部位表重建：遍历内层 PVF 的 [equipment type]，把 9.9 万件装备分类补全。
	if *buildSlotMap {
		if err := buildSlotMapFiles(p, *clientPVF, p.equipmentSlots, p.equipmentJobs, p.itemRarity, p.itemDetail); err != nil {
			log.Fatalf("-build-slot-map 失败：%v", err)
		}
		return
	}

	if p.dataSource == "pvf" || *prepareResources {
		resources, err := loadGMResourceCatalogs(p)
		if err != nil {
			log.Fatalf("装配 GM 直读目录失败：%v", err)
		}
		p.resources = resources
		seeds := *resourceSeeds
		if seeds == "" {
			seeds = filepath.Join(exeDir, "configs")
		}
		// >>> [115US-MOD:gmtool-5051] 5051 GM后台
		prepared, err := prepareLocalResources(p, seeds, *noIcons)
		// <<< [115US-MOD:gmtool-5051]
		if err != nil {
			log.Fatalf("准备本地 GM 资源失败：%v", err)
		}
		p = prepared
		iconMapResolved = filepath.Join(filepath.Dir(p.itemIndex), "icon-map.json")
		if *prepareResources {
			fmt.Fprintln(os.Stdout, filepath.Dir(p.itemIndex))
			return
		}
	}

	if *resourceBridge {
		if err := serveDesktopResources(p, iconMapResolved); err != nil {
			log.Fatal(err)
		}
		return
	}

	for _, o := range []struct{ name, v string }{
		{"-character-catalog", *charCatalog},
		{"-progression-catalog", *progCatalog},
		{"-progression-rules", *progRules},
	} {
		if strings.TrimSpace(o.v) != "" {
			log.Printf("说明：%s 已接受但本工具不使用（发放只依赖掉落/装备目录与背包规则），忽略 %s", o.name, o.v)
		}
	}

	for _, f := range []string{p.storage} {
		if _, err := os.Stat(f); err != nil {
			log.Fatalf("路径不存在：%s（用 -root 指定 115us 根目录，或用 -storage 指定 local.json）", f)
		}
	}

	cfg, err := storage.LoadConfig(p.storage)
	if err != nil {
		log.Fatalf("读取存储配置失败：%v", err)
	}
	// 存储没起来就自己准备好（SQLite 档没有进程可起，只检查存档文件；见 storage.go）。
	// 这里用已经解析好的 cfg，不再自己再读一遍文件 —— LoadConfig 已经剥过 BOM，
	// 多读一遍只是在同一份配置上多留一个会漂移的解析点。
	if !*stdio || *startStorageFlag {
		if note, e := startStorage(cfg); e != nil {
			if *stdio {
				log.Fatalf("自动启动存储失败：%v", e)
			}
			log.Printf("自动启动存储失败：%v", e)
		} else if note != "" {
			log.Printf("%s", note)
		}
	}
	ctx, cancel := context.WithTimeout(context.Background(), 20*time.Second)
	defer cancel()
	if *stdio {
		cfg.ApplicationName = "dfo-gm-bridge"
		if cfg.MaxConnections > 0 && cfg.MaxConnections < 4 {
			cfg.MaxConnections = 4
		}
	}
	if engine, e := dbx.EngineForConfig(cfg); e == nil {
		log.Printf("GM_PROGRESS: 存储档位 %s，正在连接…", engine)
	} else {
		log.Print("GM_PROGRESS: 正在连接存储…")
	}
	store, err := storage.Open(ctx, cfg)
	if err != nil {
		log.Fatalf("%s", storageOpenFailure(cfg, err))
	}
	defer store.Close()
	if p.resources != nil {
		if err := bindGMSaveIdentity(ctx, store.DB, p.resources); err != nil {
			log.Fatalf("核对 GM 存档身份失败：%v", err)
		}
	}
	if err := store.MigrateMailbox(ctx); err != nil {
		log.Fatalf("准备邮箱结构失败：%v", err)
	}
	log.Print("GM_PROGRESS: 存储已连接，正在加载物品目录…")

	// 直读模式下用当次归档 checksum 覆盖背包规则里的历史批次标记（与服务端 next146 同规则），
	// 否则规则表里的旧值会与运行时 loot.Source.Checksum 不等，直接判成"不同源"。
	bagSource := ""
	if p.resources != nil {
		bagSource = p.resources.loot.Source.Checksum
	}
	rules, err := inventory.LoadBagRules(p.bagRules, bagSource)
	if err != nil {
		log.Fatalf("载入背包规则失败：%v", err)
	}
	var loot catalog.LootCatalog
	var gear *inventory.EquipmentCatalog
	if p.resources != nil {
		loot, gear = p.resources.loot, p.resources.equipment
		if rules.Source != loot.Source.Checksum {
			log.Fatal("发放背包策略与当前 PVF 不同源")
		}
	} else {
		loot, err = catalog.LoadLoot(p.lootCatalog)
		if err != nil {
			log.Fatalf("载入物品目录失败：%v", err)
		}
		if *stdio {
			if err = loot.SupplementStackables(p.itemIndex); err != nil {
				log.Fatalf("载入全量堆叠物目录失败：%v", err)
			}
		}
		gear, err = inventory.LoadEquipmentCatalog(p.equipCatalog, loot.Source.Checksum)
		if err != nil {
			log.Printf("警告：装备目录不可用（%v），本次只能发放普通物品", err)
		}
		if *stdio && gear != nil {
			full, err := inventory.OpenFullEquipmentCatalog(filepath.Join(p.configs, "equipment-full"), loot.Source.Checksum)
			if err != nil {
				log.Fatalf("全量装备目录不可用：%v", err)
			}
			defer full.Close()
			gear.Full = full
		}
		if err = inventory.LoadStackablePeriods(filepath.Join(p.configs, "stackable-periods.json")); err != nil {
			log.Fatalf("载入物品期限目录失败：%v", err)
		}
	}
	svc := &admin.Service{Store: store, Operator: *operator}
	svc.Awarder = &inventory.Awarder{Catalog: loot, Rules: rules, Equipment: gear}

	// 锻造规则：GM 读服务端**同一份** configs/refine.json（服务端 internal/inventory/refine.go:57-103
	// 就是从它取 max_level 与 record_offset）。读不到就整体拒绝锻造发放，绝不退回某个默认偏移 ——
	// 行内那一格是业主实机校准的对象，两边必须用同一个数：一边写 76、另一边按 77 读，
	// 是最难查的那种"看起来成功、游戏里是乱的"。
	refinePath := resolveDataFile("", "refine.json", refineRuleDirs(p), "")
	if err = admin.LoadRefineRules(refinePath); err != nil {
		log.Printf("警告：锻造规则 %s 不可用（%v），本次不允许发放锻造等级（服务端在同样条件下也整体拒绝锻造）", refinePath, err)
	}

	// 名字表 66MB，物品库 43MB，部分只读一次并常驻；名字表加载时就裁到 name_/growtype_name_/common_rarity_ 三类键。
	// 客户端名字表（names.client.json）是游戏里真正显示的文本，优先于 names.zh.json。
	indexStarted := time.Now()
	clientNames := loadNames(p.namesClient)
	if (*stdio || p.resources != nil) && len(clientNames) == 0 {
		log.Print("GM_PROGRESS: 正在读取物品名称，首次需解析客户端资源…")
		clientNames, err = readClientNames(p.clientPVF)
		if err != nil {
			log.Printf("无法读取中文名称，暂时显示资源路径：%v", err)
		}
	}
	if p.resources != nil && len(clientNames) == 0 {
		log.Fatal("当前客户端 PVF 名称表为空")
	}
	if len(clientNames) == 0 {
		log.Printf("警告：客户端名字表 %s 不可用，物品名回落到 runtime/l10n/names.zh.json（可能与游戏显示不一致，可用 -build-data 生成）", p.namesClient)
	}
	slotMap := loadSlotMap(p.equipmentSlots)
	if len(slotMap) == 0 {
		log.Printf("提示：装备部位表 %s 不可用，装备部位只用现役装备目录 %s 判定", p.equipmentSlots, p.equipCatalog)
	}
	jobsMap := loadJobsMap(p.equipmentJobs)
	if len(jobsMap) == 0 {
		log.Printf("提示：职业限制表 %s 不可用，所有物品按通用（[all]）处理", p.equipmentJobs)
	}
	rarityMap := loadRarityMap(p.itemRarity)
	if len(rarityMap) == 0 {
		log.Printf("提示：品质表 %s 不可用，品质沿用物品库里的值（多数会显示为未知）", p.itemRarity)
	}
	detailMap := loadDetailMap(p.itemDetail)
	if detailMap == nil {
		log.Printf("提示：详情表 %s 不可用，悬停详情卡只显示基础信息", p.itemDetail)
	}
	itemTexts := loadItemTextStore(p.itemText)
	if itemTexts == nil {
		log.Printf("提示：物品说明文本表 %s 不可用，详情卡不显示基础/详细说明与物品背景", p.itemText)
	}
	log.Print("GM_PROGRESS: 正在建立物品检索索引…")
	var pvfIndex *catalog.ItemIndex
	var namesZH, namesEN NameTable
	if p.resources != nil {
		pvfIndex = p.resources.items
	} else {
		namesZH, namesEN = loadNames(p.namesZH), loadNames(p.namesEN)
	}
	index, note, err := LoadItemIndex(IndexOptions{
		PVFIndex:    pvfIndex,
		Configs:     p.configs,
		IndexPath:   p.itemIndex,
		Gear:        gear,
		SlotMap:     slotMap,
		JobsMap:     jobsMap,
		RarityMap:   rarityMap,
		NamesClient: clientNames,
		NamesZH:     namesZH,
		NamesEN:     namesEN,
	})
	if note != "" {
		log.Printf("提示：%s", note)
	}
	if err != nil {
		log.Fatalf("建立物品索引失败：%v", err)
	}
	log.Printf("物品索引来自 %s，载入 %d 件，耗时 %s", index.Source(), index.Count(), time.Since(indexStarted).Round(time.Millisecond))
	log.Printf("名字来源：客户端 PVF 文本表 %d 条（游戏显示名）", len(clientNames))

	// >>> [115US-MOD:drop-rate] 掉宝倍率
	// token 优先取环境变量 GM_BRIDGE_TOKEN：服务器部署时由启动脚本注入，
	// 便于 5051 反向代理用同一密钥回源；未设置时回落到启动时随机生成（本地单机用法）。
	token := os.Getenv("GM_BRIDGE_TOKEN")
	if token == "" {
		buf := make([]byte, 16)
		_, _ = rand.Read(buf)
		token = hex.EncodeToString(buf)
	}
	// <<< [115US-MOD:drop-rate]
	s := &server{
		store: store, admin: svc, index: index, paths: p,
		// >>> [115US-MOD:drop-rate] 掉宝倍率
		token: token, loot: loot, started: time.Now(), operator: *operator,
		noIcons: *noIcons,
		// <<< [115US-MOD:drop-rate]
		classNames: buildClassNames(index.namesClient),
		detailMap:  detailMap,
		itemTexts:  itemTexts,
	}
	// >>> [115US-MOD:drop-rate] 掉宝倍率
	if !*noIcons {
		s.iconMap = loadIconMap(iconMapResolved)
	}
	// <<< [115US-MOD:drop-rate]
	if *classProbe {
		s.printClassNames()
		return
	}
	// >>> [115US-MOD:drop-rate] 掉宝倍率
	if *noIcons {
		log.Print("提示：物品图标功能已禁用（-no-icons，默认禁用）：首次准备跳过图标索引，item.icon 返回错误")
	} else if s.iconMap == nil {
		// <<< [115US-MOD:drop-rate]
		log.Printf("提示：图标映射表 %s 不存在，物品图标将显示占位；可用 -build-icon-map 生成", iconMapResolved)
	}

	if *stdio {
		// 资源索引准备沿用初始化进度与长超时，避免首次悬停详情触发普通 RPC 超时。
		log.Print("GM_PROGRESS: 正在准备低内存客户端资源索引…")
		if _, err := openGMArchive(p.clientPVF); err != nil {
			log.Fatalf("准备客户端资源索引失败：%v", err)
		}
		log.Print("GM_PROGRESS: 管理通道已就绪，正在读取账号和角色…")
		// 归还初始化 JSON 解码和索引构建留下的临时页，避免闲置时占住峰值内存。
		debug.FreeOSMemory()
		if err := s.serveBridge(os.Stdin, os.Stdout); err != nil {
			log.Print(err)
		}
		return
	}
	mux := http.NewServeMux()
	mux.HandleFunc("/", s.handleIndex)
	mux.HandleFunc("/api/overview", s.auth(s.handleOverview))
	mux.HandleFunc("/api/characters", s.auth(s.handleCharacters))
	mux.HandleFunc("/api/character", s.auth(s.handleCharacter))
	mux.HandleFunc("/api/items", s.auth(s.handleItems))
	mux.HandleFunc("/api/types", s.auth(s.handleTypes))
	mux.HandleFunc("/api/filters", s.auth(s.handleFilters))
	mux.HandleFunc("/api/grant", s.auth(s.handleGrant))
	mux.HandleFunc("/api/equipment/send", s.auth(s.handleEquipmentInstance))
	mux.HandleFunc("/api/equipment/send-batch", s.auth(s.handleEquipmentInstanceBatch))
	mux.HandleFunc("/api/history", s.auth(s.handleHistory))
	mux.HandleFunc("/api/desktop/capabilities", s.auth(s.desktopCapabilities))
	mux.HandleFunc("/api/desktop/call", s.auth(s.desktopCall))

	ln, err := net.Listen("tcp", *listen)
	if err != nil {
		log.Fatalf("监听失败：%v", err)
	}
	url := fmt.Sprintf("http://%s/?token=%s", ln.Addr().String(), s.token)
	log.Printf("DFO 115 GM 工具已启动：%s", url)
	log.Printf("物品索引 %d 件（客户端名字表 %d 条，汉化兜底表 %d 条）", index.Count(), len(index.namesClient), len(index.namesZH))
	if *openBrowser {
		go func() {
			time.Sleep(300 * time.Millisecond)
			openURL(url)
		}()
	}
	if err := http.Serve(ln, mux); err != nil {
		log.Fatal(err)
	}
}

func openURL(url string) {
	switch runtime.GOOS {
	case "windows":
		// 不隐藏：rundll32 是 GUI 子系统程序，不会分配控制台。
		_ = exec.Command("rundll32", "url.dll,FileProtocolHandler", url).Start()
	case "darwin":
		// 不隐藏：非 Windows 分支（macOS 的 open 由 launchd 打开 URL，与控制台无关）。
		_ = exec.Command("open", url).Start()
	default:
		// 不隐藏：非 Windows 分支（xdg-open 不是 Windows 控制台程序）。
		_ = exec.Command("xdg-open", url).Start()
	}
}

func (s *server) auth(next http.HandlerFunc) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		tok := r.URL.Query().Get("token")
		if tok == "" {
			tok = r.Header.Get("X-GM-Token")
		}
		if tok != s.token {
			http.Error(w, "unauthorized", http.StatusUnauthorized)
			return
		}
		next(w, r)
	}
}

// >>> [115US-MOD:gmtool-5051] 5051 GM后台
// accountLock 从反向代理注入的 X-GM-Account-Lock 头读取账号锁定 ID。
// 返回 0 表示未锁定（5051 主 GM 会话直连，全量权限）。
// 该头只起限制作用：伪造只能让自己看到更少数据，无法越权。
func accountLock(r *http.Request) int64 {
	v := r.Header.Get("X-GM-Account-Lock")
	if v == "" {
		return 0
	}
	n, _ := strconv.ParseInt(v, 10, 64)
	return n
}

// requireLock 校验目标账号是否匹配锁定头；不匹配时写 403 并返回 false。
func requireLock(w http.ResponseWriter, r *http.Request, accountID int64) bool {
	lock := accountLock(r)
	if lock <= 0 {
		return true
	}
	if accountID != lock {
		writeErr(w, http.StatusForbidden, "无权操作其他账号")
		return false
	}
	return true
}

// <<< [115US-MOD:gmtool-5051]
func writeJSON(w http.ResponseWriter, v any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	_ = json.NewEncoder(w).Encode(v)
}

func writeErr(w http.ResponseWriter, code int, format string, args ...any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.WriteHeader(code)
	_ = json.NewEncoder(w).Encode(map[string]any{"error": fmt.Sprintf(format, args...)})
}

func (s *server) handleIndex(w http.ResponseWriter, r *http.Request) {
	if r.URL.Path != "/" {
		http.NotFound(w, r)
		return
	}
	w.Header().Set("Content-Type", "text/html; charset=utf-8")
	_, _ = w.Write([]byte(strings.ReplaceAll(indexHTML, "__TOKEN__", s.token)))
}

type accountRow struct {
	ID       int64  `json:"id"`
	Username string `json:"username"`
}

func (s *server) handleOverview(w http.ResponseWriter, r *http.Request) {
	ctx, cancel := context.WithTimeout(r.Context(), 10*time.Second)
	defer cancel()
	// >>> [115US-MOD:gmtool-5051] 5051 GM后台
	lock := accountLock(r)
	var rows dbx.Rows
	var err error
	if lock > 0 {
		rows, err = s.store.DB.Query(ctx, dbx.Same(`SELECT id, username FROM accounts WHERE id=$1 ORDER BY id`).
			Op("读取锁定账号"), lock)
	} else {
		rows, err = s.store.DB.Query(ctx, dbx.Same(`SELECT id, username FROM accounts ORDER BY id`).
			Op("读取账号列表"))
	}
	// <<< [115US-MOD:gmtool-5051]
	if err != nil {
		writeErr(w, 500, "读取账号失败：%v", err)
		return
	}
	defer rows.Close()
	accounts := []accountRow{}
	for rows.Next() {
		var a accountRow
		if err := rows.Scan(&a.ID, &a.Username); err != nil {
			writeErr(w, 500, "读取账号失败：%v", err)
			return
		}
		accounts = append(accounts, a)
	}
	writeJSON(w, map[string]any{
		"accounts":      accounts,
		"items":         s.index.Count(),
		"types":         s.index.Types(),
		"index_source":  s.index.Source(),
		"data_source":   s.paths.dataSource,
		"pvf_archive":   s.paths.clientPVF,
		"pvf_checksum":  s.loot.Source.Checksum,
		"grade_cap":     s.loot.MaximumGrade,
		"root":          s.paths.root,
		"operator":      s.operator,
		"started":       s.started.Format(time.RFC3339),
		"engine_online": true,
	})
}

type characterRow struct {
	ID          int64           `json:"id"`
	WireID      int             `json:"wire_id"`
	Name        string          `json:"name"`
	Profession  int             `json:"profession"`
	ClassName   string          `json:"class_name"`
	Awakening   int             `json:"awakening"`
	Advancement int             `json:"advancement"`
	Level       int             `json:"level"`
	Experience  uint64          `json:"experience"`
	Gold        uint32          `json:"gold"`
	CreatedAt   time.Time       `json:"created_at"`
	State       json.RawMessage `json:"state,omitempty"`
}

func (s *server) classOf(profession int) string {
	key := "growtype_name_" + strconv.Itoa(profession)
	if v := s.index.namesClient[key]; v != "" {
		return v
	}
	if v := s.index.namesZH[key]; v != "" {
		return v
	}
	if v := s.index.namesEN[key]; v != "" {
		return v
	}
	return "职业 " + strconv.Itoa(profession)
}

// classOfRole 用"职业大类 + 转职分支"算职业显示名。
//
// 关键：characters.profession 是**职业大类**（即 gmProfessionNames 的键：11 = 鬼剑士系），
// 而 state.advancement 才是该大类下的**转职分支**（5 = 刃影）。
// 早期代码直接拿 profession 去查 growtype_name_<n>（那是转职细分索引），
// 两个索引空间混用，于是 Alice（女鬼剑士·刃影）被显示成"武神"（男格斗家散打的觉醒名）。
func (s *server) classOfRole(profession, advancement int) string {
	if names, ok := gmProfessionNames[byte(profession)]; ok && advancement >= 0 && advancement < len(names) {
		if n := names[advancement]; n != "" {
			return n
		}
	}
	return s.classOf(profession)
}

func (s *server) characters(ctx context.Context, account int64) ([]characterRow, error) {
	rows, err := s.store.DB.Query(ctx, dbx.Portable(`SELECT id,wire_id,name,profession,state,created_at
 FROM characters WHERE account_id=$1 AND deleted_at IS NULL ORDER BY wire_id`).
		Op("读取账号下的角色"), account)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	out := []characterRow{}
	for rows.Next() {
		var c characterRow
		var state json.RawMessage
		if err := rows.Scan(&c.ID, &c.WireID, &c.Name, &c.Profession, &state, &c.CreatedAt); err != nil {
			return nil, err
		}
		var fields struct {
			Level       byte   `json:"level"`
			Experience  uint64 `json:"experience"`
			Advancement byte   `json:"advancement"`
			Awakening   byte   `json:"awakening"`
			Inventory   struct {
				Gold uint32 `json:"gold"`
			} `json:"inventory"`
		}
		_ = json.Unmarshal(state, &fields)
		c.Level = int(fields.Level)
		c.Experience = fields.Experience
		c.Gold = fields.Inventory.Gold
		c.Advancement = int(fields.Advancement)
		c.Awakening = int(fields.Awakening)
		c.ClassName = s.classOfRoleFull(c.Profession, int(fields.Advancement), int(fields.Awakening))
		c.State = state
		out = append(out, c)
	}
	return out, rows.Err()
}

func (s *server) handleCharacters(w http.ResponseWriter, r *http.Request) {
	account, err := strconv.ParseInt(r.URL.Query().Get("account"), 10, 64)
	if err != nil || account == 0 {
		writeErr(w, 400, "缺少或不合法的一 account 参数")
		// >>> [115US-MOD:gmtool-5051] 5051 GM后台
		return
	}
	if !requireLock(w, r, account) {
		// <<< [115US-MOD:gmtool-5051]
		return
	}
	ctx, cancel := context.WithTimeout(r.Context(), 10*time.Second)
	defer cancel()
	list, err := s.characters(ctx, account)
	if err != nil {
		writeErr(w, 500, "读取角色失败：%v", err)
		return
	}
	cera, _ := s.store.AccountCera(ctx, account)
	writeJSON(w, map[string]any{"characters": list, "cera": cera})
}

// bagView 是给界面看的背包快照。
type bagView struct {
	Collection   string `json:"collection"`
	Group        byte   `json:"group"`
	Revision     string `json:"revision"`
	CanEditCount bool   `json:"can_edit_count"`
	StackLimit   uint32 `json:"stack_limit,omitempty"`
	Space        byte   `json:"space"`
	Slot         uint16 `json:"slot"`
	ID           uint32 `json:"template"`
	Name         string `json:"name"`
	Count        uint32 `json:"count"`
	Worn         bool   `json:"worn"`
	// 下面几项从物品库补齐，供前端做分类筛选与品质标注。
	Kind        string `json:"kind,omitempty"`
	TypeLabel   string `json:"type_label,omitempty"`
	Rarity      int32  `json:"rarity"`
	RarityLabel string `json:"rarity_label,omitempty"`
	Level       int32  `json:"level"`
}

// bagEntry 给背包条目补上分类与品质（物品库里有就填）。
func (s *server) bagEntry(v bagView) bagView {
	if e, ok := s.index.Get(v.ID); ok {
		if e.Name != "" {
			v.Name = e.Name
		}
		v.Kind, v.TypeLabel = e.Kind, e.TypeLabel
		v.Rarity, v.RarityLabel, v.Level = e.Rarity, e.RarityLabel, e.Level
		if v.Collection == "items" && e.Kind == "stackable" {
			v.StackLimit = e.StackLimit
			if v.StackLimit == 0 {
				v.StackLimit = s.loot.Items[v.ID].StackLimit
			}
			if v.StackLimit == 0 && s.admin != nil && s.admin.Awarder != nil {
				v.StackLimit = s.admin.Awarder.Rules.MissingStackLimit
			}
			v.CanEditCount = v.StackLimit > 0
		}
	}
	return v
}

func (s *server) handleCharacter(w http.ResponseWriter, r *http.Request) {
	id, err := strconv.ParseInt(r.URL.Query().Get("id"), 10, 64)
	if err != nil || id == 0 {
		writeErr(w, 400, "缺少或不合法的一 id 参数")
		return
	}
	ctx, cancel := context.WithTimeout(r.Context(), 10*time.Second)
	defer cancel()
	var (
		c          characterRow
		account    int64
		state      json.RawMessage
		profession int
	)
	err = s.store.DB.QueryRow(ctx, dbx.Portable(`SELECT id,account_id,wire_id,name,profession,state,created_at
 FROM characters WHERE id=$1 AND deleted_at IS NULL`).
		Op("读取单个角色"), id).
		Scan(&c.ID, &account, &c.WireID, &c.Name, &profession, &state, &c.CreatedAt)
	if err != nil {
		writeErr(w, 404, "角色不存在：%v", err)
		// >>> [115US-MOD:wire-id] 运行期actor编号
		return
	}
	if !requireLock(w, r, account) {
		// <<< [115US-MOD:wire-id]
		return
	}
	c.Profession = profession

	var summary struct {
		Level           byte                 `json:"level"`
		Experience      uint64               `json:"experience"`
		SkillPoints     [2]uint16            `json:"skill_points"`
		TechniquePoints [2]uint16            `json:"technique_points"`
		CurrencySlot2   uint32               `json:"currency_slot2"`
		Advancement     byte                 `json:"advancement"`
		Awakening       byte                 `json:"awakening"`
		Attributes      map[string]float32   `json:"attributes"`
		LearnedSkills   [2]map[uint16]byte   `json:"learned_skills"`
		SkillSlots      [2]map[uint16]uint16 `json:"skill_slots"`
		Inventory       struct {
			Gold  uint32 `json:"gold"`
			Items []struct {
				Slot             uint16 `json:"slot"`
				Template, Amount uint32
			} `json:"items"`
			Equipment []struct {
				Slot       uint16 `json:"slot"`
				Template   uint32 `json:"template"`
				Durability uint16 `json:"durability"`
			} `json:"equipment"`
			Worn []struct {
				Slot       uint16 `json:"slot"`
				Template   uint32 `json:"template"`
				Durability uint16 `json:"durability"`
			} `json:"worn"`
		} `json:"inventory"`
	}
	if err := json.Unmarshal(state, &summary); err != nil {
		writeErr(w, 500, "角色存档不是可识别的一 JSON：%v", err)
		return
	}
	c.ClassName = s.classOfRoleFull(profession, int(summary.Advancement), int(summary.Awakening))
	c.Advancement = int(summary.Advancement)
	c.Awakening = int(summary.Awakening)
	c.Level, c.Experience, c.Gold = int(summary.Level), summary.Experience, summary.Inventory.Gold
	c.State = nil

	bag, err := s.gmInventoryView(state)
	if err != nil {
		writeErr(w, 500, "读取完整背包失败：%v", err)
		return
	}
	cera, _ := s.store.AccountCera(ctx, account)
	writeJSON(w, map[string]any{
		"character": c,
		"account":   account,
		"cera":      cera,
		"summary": map[string]any{
			"level":            summary.Level,
			"experience":       summary.Experience,
			"skill_points":     summary.SkillPoints,
			"technique_points": summary.TechniquePoints,
			"currency_slot2":   summary.CurrencySlot2,
			"advancement":      summary.Advancement,
			"awakening":        summary.Awakening,
			"attributes":       summary.Attributes,
			"learned_skills":   summary.LearnedSkills,
			"skill_slots":      summary.SkillSlots,
		},
		"bag": bag,
	})
}

func (s *server) handleTypes(w http.ResponseWriter, r *http.Request) {
	writeJSON(w, map[string]any{"types": s.index.Types()})
}

// handleFilters 返回部位 / 等级档 / 品级三个筛选维度的可选值与数量。
//
// 与 /api/types 的分工：/api/types 是"客户端页签 + 装备部位"的树，
// /api/filters 是筛选控件的数据源，另外把覆盖率与品级名来源一并说清楚，
// 免得界面上的数量看起来没有出处。
func (s *server) handleFilters(w http.ResponseWriter, r *http.Request) {
	writeJSON(w, s.index.Filters())
}

func (s *server) handleItems(w http.ResponseWriter, r *http.Request) {
	query := r.URL.Query()
	f := ItemFilter{
		Q:        query.Get("q"),
		Type:     query.Get("type"),
		Slot:     query.Get("slot"),
		LevelMin: atoiDefault(query.Get("level_min"), 0),
		LevelMax: atoiDefault(query.Get("level_max"), 0),
		Limit:    atoiDefault(query.Get("limit"), 60),
	}
	// rarity= 接受品级序号（8）或中文名（太初）。写错的值直接 400，
	// 不要静默给出空结果 —— 否则"筛不出来"会被当成工具坏了。
	if raw := strings.TrimSpace(query.Get("rarity")); raw != "" {
		n, ok := s.index.RarityIndex(raw)
		if !ok {
			writeErr(w, 400, "rarity 只能是品级序号 0~%d 或品级中文名（如 太初 / 史诗）", len(defaultRarityLabels)-1)
			return
		}
		f.Rarity, f.RaritySet = n, true
	}
	if f.LevelMin > 0 && f.LevelMax > 0 && f.LevelMin > f.LevelMax {
		writeErr(w, 400, "level_min 不能大于 level_max")
		return
	}
	items := s.index.Search(f)
	writeJSON(w, map[string]any{
		"items":     items,
		"type":      f.Type,
		"slot":      f.Slot,
		"q":         f.Q,
		"rarity":    f.Rarity,
		"level_min": f.LevelMin,
		"level_max": f.LevelMax,
		"count":     len(items),
	})
}

// atoiDefault 解析整数，失败或为空时给默认值。
func atoiDefault(s string, def int) int {
	if strings.TrimSpace(s) == "" {
		return def
	}
	n, err := strconv.Atoi(strings.TrimSpace(s))
	if err != nil {
		return def
	}
	return n
}

// buildDataFiles 是本工具的离线数据准备步骤（-build-data，见 names.go）：
// 从客户端内层 PVF 的文本表导出游戏显示名，并把装备目录里的
// [equipment type] / [minimum level] 抽成一张紧凑表。两个产物都写在
// D:\115us\gm-tool\configs 下，不动 runtime/l10n/*（汉化流水线还在用）。
func buildDataFiles(p paths) error {
	log.Printf("从客户端内层 PVF 导出显示名：%s -> %s", p.clientPVF, p.namesClient)
	n, err := buildClientNames(p.clientPVF, p.namesClient)
	if err != nil {
		return err
	}
	log.Printf("名字表导出完成：%d 条（name_/growtype_name_/common_rarity_）", n)

	if p.dataSource == "pvf" {
		return buildSlotMapFiles(p, p.clientPVF, p.equipmentSlots, p.equipmentJobs, p.itemRarity, p.itemDetail)
	}
	log.Printf("从装备目录导出部位与最低等级：%s + %s -> %s", p.equipCatalog, p.equipmentFull, p.equipmentSlots)
	m, used, err := buildEquipmentSlots(p.equipmentSlots, p.equipCatalog, p.equipmentFull)
	if err != nil {
		return err
	}
	log.Printf("部位表导出完成：%d 件（来源 %s）", m, strings.Join(used, " + "))
	return nil
}

func (s *server) handleHistory(w http.ResponseWriter, r *http.Request) {
	account, err := strconv.ParseInt(r.URL.Query().Get("account"), 10, 64)
	if err != nil || account == 0 {
		writeErr(w, 400, "缺少或不合法的一 account 参数")
		return
	}
	// >>> [115US-MOD:gmtool-5051] 5051 GM后台
	if !requireLock(w, r, account) {
		return
	}
	// <<< [115US-MOD:gmtool-5051]
	ctx, cancel := context.WithTimeout(r.Context(), 10*time.Second)
	defer cancel()
	rows, err := s.store.DB.Query(ctx, dbx.Portable(`SELECT grant_id,coalesce(character_id,0),operator,reason,request,receipt,created_at
 FROM admin_grants WHERE account_id=$1 ORDER BY created_at DESC LIMIT 100`).
		Op("读取发放记录"), account)
	if err != nil {
		writeErr(w, 500, "读取发放记录失败：%v", err)
		return
	}
	defer rows.Close()
	type historyItem struct {
		Template uint32 `json:"template"`
		Amount   uint32 `json:"amount"`
		Name     string `json:"name"`
	}
	type hist struct {
		GrantID   string          `json:"grant_id"`
		Character int64           `json:"character_id"`
		Operator  string          `json:"operator"`
		Reason    string          `json:"reason"`
		Request   json.RawMessage `json:"request"`
		Receipt   json.RawMessage `json:"receipt"`
		Items     []historyItem   `json:"items,omitempty"`
		At        time.Time       `json:"at"`
	}
	out := []hist{}
	for rows.Next() {
		var h hist
		if err := rows.Scan(&h.GrantID, &h.Character, &h.Operator, &h.Reason, &h.Request, &h.Receipt, &h.At); err != nil {
			writeErr(w, 500, "读取发放记录失败：%v", err)
			return
		}
		var request storage.Grant
		if json.Unmarshal(h.Request, &request) == nil {
			for _, item := range request.Items {
				name := fmt.Sprintf("模板 %d", item.Template)
				if entry, ok := s.index.Get(item.Template); ok && entry.Name != "" {
					name = entry.Name
				}
				h.Items = append(h.Items, historyItem{Template: item.Template, Amount: item.Amount, Name: name})
			}
		}
		out = append(out, h)
	}
	writeJSON(w, map[string]any{"history": out})
}

type grantRequest struct {
	ID        string `json:"id"`
	Account   int64  `json:"account"`
	Character int64  `json:"character"`
	Delivery  string `json:"delivery"`
	Cera      int64  `json:"cera"`
	Gold      uint32 `json:"gold"`
	Reason    string `json:"reason"`
	Items     []struct {
		Template uint32 `json:"template"`
		Amount   uint32 `json:"amount"`
	} `json:"items"`
}

func (s *server) handleGrant(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		writeErr(w, 405, "只接受 POST")
		return
	}
	body, err := io.ReadAll(io.LimitReader(r.Body, 1<<20))
	if err != nil {
		writeErr(w, 400, "读取请求失败：%v", err)
		return
	}
	// 浏览器 fetch 一定发 UTF-8；但用 GBK 控制台 curl 时中文会变成非法字节，
	// 这里做一次兜底转换，避免审计里的发放原因变成乱码。
	if !utf8.Valid(body) {
		if fixed, e := simplifiedchinese.GB18030.NewDecoder().Bytes(body); e == nil {
			body = fixed
		}
	}
	var req grantRequest
	if err := json.Unmarshal(body, &req); err != nil {
		writeErr(w, 400, "请求体不是合法 JSON：%v", err)
		return
	}
	if req.Account == 0 {
		writeErr(w, 400, "缺少账号")
		return
	}
	// >>> [115US-MOD:gmtool-5051] 5051 GM后台
	if !requireLock(w, r, req.Account) {
		return
	}
	// <<< [115US-MOD:gmtool-5051]
	if req.Reason == "" {
		req.Reason = "GM 工具发放"
	}
	g := storage.Grant{
		ID:        fmt.Sprintf("gm-%d-%s", time.Now().UnixNano(), s.token[:6]),
		AccountID: req.Account,
		Character: req.Character,
		Delivery:  req.Delivery,
		Cera:      req.Cera,
		Gold:      req.Gold,
		Reason:    req.Reason,
		Operator:  s.operator,
	}
	if req.ID != "" {
		g.ID = req.ID
	}
	for _, it := range req.Items {
		if it.Template == 0 || it.Amount == 0 {
			continue
		}
		g.Items = append(g.Items, storage.GrantItem{Template: it.Template, Amount: it.Amount})
	}
	ctx, cancel := context.WithTimeout(r.Context(), 20*time.Second)
	defer cancel()
	receipt, applied, err := s.admin.Apply(ctx, g)
	if err != nil {
		writeErr(w, 400, "发放失败：%v", err)
		return
	}
	msg := "发放成功。"
	note := "游戏内的角色如果正在线上，需要重新选择角色（或小退再进）才能看到新的金币/物品。"
	if len(receipt.Materials) > 0 {
		msg = "发放成功，晶体与灵魂材料已存入账号晶体仓库。"
	}
	if g.Delivery == "mail" {
		msg = "GM 邮件发送成功。"
		note = "在线角色打开游戏邮箱即可领取；若邮箱已经打开，关闭后重新打开。"
	}
	if !applied {
		msg = "该笔发放已存在，未重复发放。"
	}
	writeJSON(w, map[string]any{
		"ok": true, "applied": applied, "message": msg,
		"grant_id": g.ID, "receipt": receipt,
		"note": note,
	})
}

func (s *server) handleEquipmentInstance(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		writeErr(w, http.StatusMethodNotAllowed, "只接受 POST")
		return
	}
	body, err := io.ReadAll(io.LimitReader(r.Body, 1<<20))
	if err != nil {
		writeErr(w, http.StatusBadRequest, "读取请求失败：%v", err)
		return
	}
	var req admin.EquipmentInstanceRequest
	if err = json.Unmarshal(body, &req); err != nil {
		writeErr(w, http.StatusBadRequest, "请求体不是合法 JSON：%v", err)
		return
	}
	// >>> [115US-MOD:gmtool-5051] 5051 GM后台
	if !requireLock(w, r, req.Account) {
		return
	}
	// <<< [115US-MOD:gmtool-5051]
	ctx, cancel := context.WithTimeout(r.Context(), 20*time.Second)
	defer cancel()
	receipt, applied, err := s.admin.ApplyEquipmentInstance(ctx, req)
	if err != nil {
		writeErr(w, http.StatusBadRequest, "装备实例发放失败：%v", err)
		return
	}
	writeJSON(w, map[string]any{
		"ok": true, "applied": applied, "message": equipmentInstanceMessage(applied, []admin.EquipmentInstanceReceipt{receipt}),
		"grant_id": receipt.Grant, "receipt": receipt,
		"note": equipmentInstanceNote([]admin.EquipmentInstanceReceipt{receipt}),
	})
}

// handleEquipmentInstanceBatch 是列表页的批量入口：每行自带模式/等级/属性，
// 整批在**一笔**事务里完成（任何一行不合法就整批拒绝，报错带行号）。
func (s *server) handleEquipmentInstanceBatch(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		writeErr(w, http.StatusMethodNotAllowed, "只接受 POST")
		return
	}
	body, err := io.ReadAll(io.LimitReader(r.Body, 1<<20))
	if err != nil {
		writeErr(w, http.StatusBadRequest, "读取请求失败：%v", err)
		return
	}
	var req admin.EquipmentInstanceBatchRequest
	if err = json.Unmarshal(body, &req); err != nil {
		writeErr(w, http.StatusBadRequest, "请求体不是合法 JSON：%v", err)
		// >>> [115US-MOD:gmtool-5051] 5051 GM后台
		return
	}
	if !requireLock(w, r, req.Account) {
		// <<< [115US-MOD:gmtool-5051]
		return
	}
	ctx, cancel := context.WithTimeout(r.Context(), 20*time.Second)
	defer cancel()
	receipt, applied, err := s.admin.ApplyEquipmentInstanceBatch(ctx, req)
	if err != nil {
		writeErr(w, http.StatusBadRequest, "装备实例发放失败：%v", err)
		return
	}
	writeJSON(w, map[string]any{
		"ok": true, "applied": applied, "message": equipmentInstanceMessage(applied, receipt.Items),
		"grant_id": receipt.Grant, "receipts": receipt.Items,
		"note": equipmentInstanceNote(receipt.Items),
	})
}

// refineRuleDirs 列出锻造规则的候选目录：当前 configs 目录优先，其次 -root 环境里的
// 服务端 configs（独立发布包的 configs 里没有 refine.json，但同一个包根下通常有服务端树）。
// 与服务端同一条不变量：两份都取不到 ⇒ 拒绝锻造发放，而不是猜偏移。
func refineRuleDirs(p paths) []string {
	dirs := []string{p.configs}
	if strings.TrimSpace(p.root) != "" {
		dirs = append(dirs, filepath.Join(p.root, "server", "work", "dfo-lan", "configs"))
	}
	return dirs
}

// amplifyTypeNames 与界面上的四个增幅属性一一对应（记录里的 1..4）。
var amplifyTypeNames = [5]string{"", "体力", "精神", "力量", "智力"}

// equipmentInstanceMessage 组装实例发放的成功文案（界面直接显示）。
//
// 锻造是**正交字段**（业主核定：强化与锻造可以共存），所以它单独拼在方式后面：
// 一件「强化 +12 且锻造 +8」的武器必须两件事都说出来，不能只报强化 +12。
func equipmentInstanceMessage(applied bool, receipts []admin.EquipmentInstanceReceipt) string {
	if !applied {
		return "该笔装备实例发放已存在，未重复发放。"
	}
	if len(receipts) == 0 {
		return "装备实例发放完成。"
	}
	labels := make([]string, 0, len(receipts))
	for _, r := range receipts {
		label := ""
		switch r.Mode {
		case "amplify":
			name := "未知属性"
			if r.AmplifyType >= 1 && int(r.AmplifyType) < len(amplifyTypeNames) {
				name = amplifyTypeNames[r.AmplifyType]
			}
			label = fmt.Sprintf("增幅 +%d %s", r.Level, name)
		case "refine":
			label = fmt.Sprintf("锻造 +%d", r.Level)
		case "reinforce":
			label = fmt.Sprintf("强化 +%d", r.Level)
		}
		if r.Mode != "refine" && r.RefineLevel != nil {
			if label == "" {
				label = fmt.Sprintf("锻造 +%d", *r.RefineLevel)
			} else {
				label = fmt.Sprintf("%s 且 锻造 +%d", label, *r.RefineLevel)
			}
		}
		labels = append(labels, label)
	}
	if len(labels) == 1 {
		return fmt.Sprintf("装备已发放到背包并写入%s", labels[0])
	}
	return fmt.Sprintf("%d 件装备已发放到背包并各自写入：%s", len(labels), strings.Join(labels, "、"))
}

// equipmentInstanceNote 说明"界面必须知道"的几件事：
//  1. 生效时机（游戏内重新选择角色或小退重进）；
//  2. 红字初始值是怎么来的：**服务端落库时"摇值即等级"**（增幅等级与红字数值一起写，
//     见 admin/equipment_instance.go 的 amplifyValueForLevel 与其中的服务端 file:line），
//     所以 GM 按增幅等级自动推导；只有"打完书之后升级过"的装备拿不到那个数，需显式给；
//  3. 锻造写了哪几格：服务端权威字段 refine 一定写；行内那一格按服务端 configs/refine.json
//     的 record_offset 写，偏移越界时只写状态字段（回执 refine_offset = -1）。
//
// ★ 锻造按 refine_state_written 判定（不是按 mode）：锻造与强化/增幅是正交的两件事，
// 「强化 +12 且锻造 +8」的行 mode 是 reinforce，只看 mode 会把锻造那一格漏报。
func equipmentInstanceNote(receipts []admin.EquipmentInstanceReceipt) string {
	note := "请在游戏内重新选择角色或小退重进后查看。"
	derived, explicit, refined, refineStateOnly := 0, 0, 0, 0
	for _, r := range receipts {
		if r.Mode == "amplify" {
			if r.AmplifyValueDerived {
				derived++
			} else {
				explicit++
			}
		}
		if r.RefineStateWritten {
			refined++
			if r.RefineOffset != nil && *r.RefineOffset < 0 {
				refineStateOnly++
			}
		}
	}
	if derived > 0 {
		note += fmt.Sprintf(" 其中 %d 件的红字初始值按服务端的「摇值即等级」规则由增幅等级自动推导（internal/inventory/amplify.go:303-313、411-413）：新装备上它是正确的；要复刻「书摇 3~6、后来升到更高」的装备需显式给 amplify_value。", derived)
	}
	if explicit > 0 {
		note += fmt.Sprintf(" 其中 %d 件的红字初始值由调用方显式指定。", explicit)
	}
	if refined > 0 {
		note += " 锻造等级已写入服务端权威字段 refine 与装备行内偏移（偏移取自服务端 configs/refine.json 的 record_offset，与服主实机校准的那个值同源）；锻造与强化/增幅可以共存（服务端两边写的是不同的格子），但只有武器能锻造。"
	}
	if refineStateOnly > 0 {
		note += fmt.Sprintf(" 其中 %d 件只写了服务端状态字段：配置里的 record_offset 越界，行内那一格没有写入者（客户端要重开锻造窗口/重登后才按服务端状态显示）。", refineStateOnly)
	}
	return note
}

var _ = strings.TrimSpace
