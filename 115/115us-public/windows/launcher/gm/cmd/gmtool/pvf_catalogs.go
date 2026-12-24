package main

import (
	"bufio"
	"context"
	"dfolauncher/gm/internal/dbx"
	"dfolauncher/gm/internal/servercompat/catalog"
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"dfolauncher/gm/internal/servercompat/character"
	"dfolauncher/gm/internal/servercompat/inventory"
	"dfolauncher/gm/internal/servercompat/savecontract"
	"dfolauncher/gm/internal/servercompat/storage"
	"encoding/json"
	"fmt"
	"log"
	"os"
	"path/filepath"
	"time"
)

// 所有管理目录在连接数据库前装配，共享当前客户端归档。
type gmResourceCatalogs struct {
	archive     *pvf.Archive
	items       *catalog.ItemIndex
	loot        catalog.LootCatalog
	equipment   *inventory.EquipmentCatalog
	professions catalog.Characters
	learning    *character.LearningCatalog
	quests      catalog.QuestCatalog
	progression catalog.Progression
	odyssey     *catalog.OdysseyGrowth
}

func loadGMResourceCatalogs(p paths) (*gmResourceCatalogs, error) {
	log.Print("GM_PROGRESS: 正在直读当前客户端 PVF…")
	a, err := openGMArchive(p.clientPVF)
	if err != nil {
		return nil, err
	}
	// 2026-10-01（next146，与服务端 pvf 准备阶段同规则）：奥德赛系与无色小晶块的
	// 「源身份」令牌是**归档身份**（构建产物），不能钉死编译期历史哈希——GM 直读的是
	// 玩家当前客户端，换客户端/汉化/单机补丁都会换归档身份（同一份内容重打包即变，
	// 实测 7ef2db59… → be95d64e…，aradodyssey.etc 一字未改）。这里统一切到当次归档
	// checksum；真正决定结算语义的内容哈希仍由各目录自行钉死。
	catalog.SetOdysseySource(a.Snapshot().Checksum)
	inventory.SetClearCubeSource(a.Snapshot().Checksum)
	r := &gmResourceCatalogs{archive: a}
	if r.items, err = catalog.ImportItemIndex(a); err != nil {
		return nil, err
	}
	r.loot = catalog.LootCatalog{Source: a.Snapshot(), Items: map[uint32]catalog.LootItem{}}
	if err = r.loot.SupplementStackablesFromIndex(r.items); err != nil {
		return nil, err
	}
	full, err := inventory.FullEquipmentCatalogFromArchive(a)
	if err != nil {
		return nil, err
	}
	r.equipment = &inventory.EquipmentCatalog{Source: a.Snapshot(), Full: full}
	if err = inventory.ImportStackablePeriods(a, r.items); err != nil {
		return nil, err
	}
	inventory.SetCreaturePeriodSource(func(id uint32) (int32, bool) {
		d, err := r.equipment.Definition(id)
		if err != nil {
			return 0, false
		}
		v := d.Fields["[usable period]"]
		if len(v) == 0 || v[0].Type != 0 {
			return 0, false
		}
		return v[0].Value, true
	})
	log.Print("GM_PROGRESS: 正在直读职业、技能、任务和成长目录…")
	if r.professions, err = catalog.ImportCharacters(a); err != nil {
		return nil, err
	}
	if r.learning, err = character.ImportLearningCatalog(a, r.professions); err != nil {
		return nil, err
	}
	if r.quests, err = catalog.ImportQuests(a); err != nil {
		return nil, err
	}
	if r.progression, err = catalog.ImportProgression(a); err != nil {
		return nil, err
	}
	if r.odyssey, err = catalog.ImportOdysseyGrowth(a, r.items); err != nil {
		return nil, err
	}
	log.Printf("GM 资源目录已装配：来源=PVF 直读，归档=%s，校验=%s，物品=%d，任务=%d", a.Snapshot().Path, a.Snapshot().Checksum, len(r.items.Items), len(r.quests.Quests))
	return r, nil
}

// 只读已有角色的身份，兼容仍使用同源旧身份的服务端；GM 不代替服务端迁移。
func bindGMSaveIdentity(ctx context.Context, db dbx.DB, r *gmResourceCatalogs) error {
	rows, err := db.Query(ctx, dbx.Portable(`SELECT DISTINCT config_version FROM characters WHERE deleted_at IS NULL`).
		Op("核对存档身份"))
	if err != nil {
		return err
	}
	defer rows.Close()
	stored := ""
	found := false
	for rows.Next() {
		var version string
		if err = rows.Scan(&version); err != nil {
			return err
		}
		if found && version != stored {
			return fmt.Errorf("角色存档存在多种身份，请完成服务端存档迁移后重新打开 GM")
		}
		stored, found = version, true
	}
	if err = rows.Err(); err != nil {
		return err
	}
	if !found {
		stored = savecontract.Identity()
	}
	if err = savecontract.BindGMIdentity(stored, r.archive.Snapshot().Checksum); err != nil {
		return err
	}
	log.Printf("GM 存档兼容身份已核对：%s；仅选择运行时身份，未改写存档", stored)
	return nil
}

// 诊断只执行 SELECT：不建表、不迁移、不写库。
//
// 以前这里自己拼一条「只读」的存储连接（连接参数里打开只读事务）。现在只有 SQLite 一档，
// 所以改走同一套打开路径（dbx.Open）——「只读」从连接参数变成「这条路径里没有任何写语句」，
// 与 SQLite 档的打开方式也一致（SQLite 档的 schema 由服务端负责，GM 不建库）。
func probeGMSaveCompatibility(p paths) error {
	r, err := loadGMResourceCatalogs(p)
	if err != nil {
		return err
	}
	p.resources = r
	c, err := storage.LoadConfig(p.storage)
	if err != nil {
		return err
	}
	ctx, cancel := context.WithTimeout(context.Background(), 30*time.Second)
	defer cancel()
	db, err := dbx.Open(ctx, c)
	if err != nil {
		return err
	}
	defer db.Close()
	if err = bindGMSaveIdentity(ctx, db, r); err != nil {
		return err
	}
	rows, err := db.Query(ctx, dbx.Portable(`SELECT id,profession,config_version,state FROM characters WHERE deleted_at IS NULL ORDER BY id`).
		Op("只读核对角色存档"))
	if err != nil {
		return err
	}
	defer rows.Close()
	s := &server{paths: p}
	count := 0
	for rows.Next() {
		var role storage.Character
		if err = rows.Scan(&role.ID, &role.Profession, &role.ConfigVersion, &role.State); err != nil {
			return err
		}
		if _, err = s.characterCatalog(role); err != nil {
			return fmt.Errorf("角色 %d 的职业校验失败：%w", role.ID, err)
		}
		if _, err = s.learningCatalog(role.ConfigVersion); err != nil {
			return fmt.Errorf("角色 %d 的技能校验失败：%w", role.ID, err)
		}
		if r.progression.Source.SaveIdentity() != role.ConfigVersion || r.quests.Source.SaveIdentity() != role.ConfigVersion {
			return fmt.Errorf("角色 %d 的成长或任务目录身份不匹配", role.ID)
		}
		fmt.Printf("角色 %d：职业定义、技能、成长和任务身份核对通过\n", role.ID)
		count++
	}
	if err = rows.Err(); err != nil {
		return err
	}
	fmt.Printf("只读存档兼容检查通过：%d 个角色，未写入数据库\n", count)
	return nil
}

func gmQuestCatalog(p paths) (catalog.QuestCatalog, error) {
	if p.resources != nil {
		return p.resources.quests, nil
	}
	if p.dataSource == "pvf" {
		a, err := openGMArchive(p.clientPVF)
		if err != nil {
			return catalog.QuestCatalog{}, err
		}
		return catalog.ImportQuests(a)
	}
	return catalog.LoadQuests(filepath.Join(p.configs, "quests.generated.json"))
}

func (s *server) learningCatalog(source string) (*character.LearningCatalog, error) {
	if s.paths.resources == nil {
		return character.LoadLearningCatalog(filepath.Join(s.paths.configs, "skills.release.json"), source)
	}
	c := s.paths.resources.learning
	if c.Source.SaveIdentity() != source {
		return nil, fmt.Errorf("技能目录与角色存档版本不匹配，已拒绝修改")
	}
	return c, nil
}

func (s *server) progressionCatalog() (catalog.Progression, error) {
	if s.paths.resources != nil {
		return s.paths.resources.progression, nil
	}
	return catalog.LoadProgression(filepath.Join(s.paths.configs, "progression.next25.json"))
}

func (s *server) odysseyCatalog() (*catalog.OdysseyGrowth, error) {
	if s.paths.resources != nil {
		return s.paths.resources.odyssey, nil
	}
	return catalog.LoadOdysseyGrowth(filepath.Join(s.paths.configs, "odyssey-growth-release.json"))
}

// 资源准备和预览诊断也使用当前索引，直读模式不回退到旧掉落或装备目录。
func loadGMItemIndex(p paths, o IndexOptions) (*ItemIndex, string, error) {
	if p.resources != nil {
		o.PVFIndex = p.resources.items
	} else if p.dataSource == "pvf" {
		a, err := openGMArchive(p.clientPVF)
		if err != nil {
			return nil, "", err
		}
		idx, err := catalog.ImportItemIndex(a)
		if err != nil {
			return nil, "", err
		}
		o.PVFIndex = idx
	}
	return LoadItemIndex(o)
}

// 展示准备函数使用当前索引的缓存副本；实际检索和发放仍以共享 PVF 为准。
func buildCurrentItemIndex(p paths, a *pvf.Archive) error {
	var idx *catalog.ItemIndex
	if p.resources != nil {
		idx = p.resources.items
	}
	if idx == nil {
		var err error
		idx, err = catalog.ImportItemIndex(a)
		if err != nil {
			return err
		}
	}
	f, err := os.Create(p.itemIndex)
	if err != nil {
		return err
	}
	defer f.Close()
	w := bufio.NewWriterSize(f, 1<<20)
	enc := json.NewEncoder(w)
	if _, err = fmt.Fprintf(w, "{\"source\":%q,\"count\":%d,\"items\":[", idx.Source.Checksum, len(idx.Items)); err != nil {
		return err
	}
	first := true
	entries := make([]catalog.ItemIndexEntry, 0, len(idx.Items))
	paths := make([]string, 0, len(idx.Items))
	for _, entry := range idx.Items {
		entries = append(entries, entry)
		paths = append(paths, entry.Path)
	}
	for _, position := range a.ReadOrder(paths) {
		entry := entries[position]
		item := IndexItem{ID: entry.ID, Path: entry.Path, Kind: entry.Kind, Rarity: -1}
		if entry.Kind == "stackable" {
			item.StackType, item.StackLimit, _ = idx.StackableInfo(entry.ID)
		}
		if !first {
			if _, err = w.WriteString(","); err != nil {
				return err
			}
		}
		if err = enc.Encode(item); err != nil {
			return err
		}
		first = false
	}
	if _, err = w.WriteString("]}"); err != nil {
		return err
	}
	if err = w.Flush(); err != nil {
		return err
	}
	return f.Close()
}
