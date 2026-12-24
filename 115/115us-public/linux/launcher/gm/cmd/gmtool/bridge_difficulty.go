package main

import (
	"dfolauncher/gm/internal/gmapi"
	"dfolauncher/gm/internal/gmrules"
	"dfolauncher/gm/internal/mempatch"
	"dfolauncher/gm/internal/servercompat/catalog"
	"encoding/json"
	"fmt"
	"log"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"unicode"
)

func isDifficultyMethod(method string) bool {
	switch method {
	case "rules.meta", "rules.get", "rules.save", "rules.reset", "rules.blank", "rules.catalog", "rules.detail", "rules.preview", "rules.impact", "rules.import", "rules.export", "rules.selfcheck", "rules.caps", "patch.liveStatus", "patch.liveStart", "patch.liveStop", "patch.dllRemove":
		return true
	}
	return false
}

func (s *server) callDifficulty(req bridgeRequest) (any, error) {
	s.difficultyMu.Lock()
	defer s.difficultyMu.Unlock()
	if s.difficulty == nil {
		clientDir := filepath.Dir(s.paths.clientPVF)
		engine, err := gmapi.NewIntegrated(s.paths.root, s.paths.storage, clientDir, s.difficultyCatalog)
		if err != nil {
			return nil, err
		}
		mempatch.SetClientPathHint(filepath.Join(clientDir, "DFO.exe"))
		s.difficulty = engine
	}
	return s.difficulty.Call(gmapi.Request{Method: req.Method, Query: req.Query, Body: req.Body})
}

type difficultyCache struct {
	Schema   int             `json:"schema"`
	Checksum string          `json:"checksum"`
	Catalog  gmrules.Catalog `json:"catalog"`
}

// Reuse the same archive/file index/string pool that the GM has already loaded.
// Do not import maps or create another full dungeon/monster/item index.
func (s *server) difficultyCatalog() (gmrules.Catalog, error) {
	a, err := openGMArchive(s.paths.clientPVF)
	if err != nil {
		return gmrules.Catalog{}, err
	}
	checksum := a.Snapshot().Checksum
	cachePath := filepath.Join(filepath.Dir(s.paths.storage), "dungeons.gm-difficulty.catalog.json")
	const schema = 2
	var cached difficultyCache
	if raw, e := os.ReadFile(cachePath); e == nil && json.Unmarshal(raw, &cached) == nil && cached.Schema == schema && cached.Checksum == checksum && len(cached.Catalog.Dungeons) > 0 && cached.Catalog.Version == gmrules.Fingerprint(cached.Catalog.Dungeons) {
		return cached.Catalog, nil
	}
	index, err := catalog.ReadScript(a, "list/dungeon.lst")
	if err != nil {
		return gmrules.Catalog{}, err
	}
	rows, err := catalog.ParseIndex(index.Cells)
	if err != nil {
		return gmrules.Catalog{}, err
	}
	names, nameErr := clientStringTable(a, "string/dungeon.uv.str")
	nameDomain := ""
	if tokens, e := a.Tokens("list/n_string.lst"); e == nil {
		for i := 0; i+1 < len(tokens); i += 2 {
			if tokens[i].Type == 0 && tokens[i+1].Type == 6 && strings.EqualFold(strings.ReplaceAll(tokens[i+1].Text, "\\", "/"), "string/dungeon.uv.str") {
				nameDomain = strconv.Itoa(int(tokens[i].Value))
			}
		}
	}
	if nameErr != nil {
		log.Printf("副本中文名表不可用：%v", nameErr)
	}
	out := make([]gmrules.CatalogDungeon, 0, len(rows))
	skipped := 0
	for _, row := range rows {
		script, e := catalog.ResolveScript(a, row.Path)
		if e != nil {
			skipped++
			continue
		}
		dungeon, e := catalog.ParseDungeon(row.ID, script)
		if e != nil {
			skipped++
			continue
		}
		raw, e := json.Marshal(dungeon)
		if e != nil {
			return gmrules.Catalog{}, e
		}
		projected, e := gmrules.ProjectDungeon(raw)
		if e != nil {
			return gmrules.Catalog{}, e
		}
		// Use this client's actual name table, never the standalone's frozen snapshot.
		projected.NameZH = ""
		reference := projected.NameReference
		projected.NameZH = dungeonReferenceName(reference, nameDomain, names)
		out = append(out, projected)
	}
	if len(out) == 0 {
		return gmrules.Catalog{}, fmt.Errorf("当前 PVF 没有可用副本")
	}
	result := gmrules.NewCatalog(out)
	log.Printf("副本难度：复用 GM PVF，%d 个副本，跳过 %d 个无效脚本", len(out), skipped)
	raw, err := json.Marshal(difficultyCache{Schema: schema, Checksum: checksum, Catalog: result})
	if err == nil && os.MkdirAll(filepath.Dir(cachePath), 0755) == nil {
		temp, e := os.CreateTemp(filepath.Dir(cachePath), ".dungeon-catalog-*.tmp")
		if e == nil {
			path := temp.Name()
			_, e = temp.Write(raw)
			closeErr := temp.Close()
			if e == nil && closeErr == nil {
				_ = os.Rename(path, cachePath)
			}
			_ = os.Remove(path)
		}
	}
	return result, nil
}

func dungeonReferenceName(reference, domain string, names map[string]string) string {
	if domain == "" {
		return ""
	}
	prefix := "<" + domain + "::"
	if !strings.HasPrefix(reference, prefix) || !strings.HasSuffix(reference, ">") {
		return ""
	}
	key := strings.TrimSuffix(strings.TrimPrefix(reference, prefix), ">")
	name := strings.TrimSpace(names[key])
	if !strings.ContainsFunc(name, func(r rune) bool { return unicode.Is(unicode.Han, r) }) {
		return ""
	}
	return name
}
