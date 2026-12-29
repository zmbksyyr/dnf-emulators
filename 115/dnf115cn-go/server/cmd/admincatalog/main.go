// Build an offline, bounded-query item index. Never opens the character save.
package main

import (
	"database/sql"
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/json"
	"flag"
	"fmt"
	_ "modernc.org/sqlite"
	"os"
	"path/filepath"
	"strconv"
	"strings"
)

func main() {
	output := flag.String("out", "../data/catalog/admin-items-v114.sqlite", "new output index; refuses overwrite")
	flag.Parse()
	check := func(e error) {
		if e != nil {
			panic(e)
		}
	}
	if _, e := os.Stat(*output); !os.IsNotExist(e) {
		panic("output already exists")
	}
	a, e := pvf.LoadArchive(pvf.Options{Path: "../data/Script.inner.pvf", MaxBytes: 2 * 1024 * 1024 * 1024})
	check(e)
	stringTokens, e := a.Tokens("list/n_string.lst")
	check(e)
	stringPaths, e := catalog.IndexedPaths(stringTokens)
	check(e)
	texts := map[string]string{}
	for id, path := range stringPaths {
		raw, e := a.ReadText(path)
		if e != nil {
			continue
		}
		for _, line := range strings.Split(raw, "\n") {
			k, v, ok := strings.Cut(strings.TrimSuffix(line, "\r"), ">")
			if ok && !strings.HasPrefix(k, "//") {
				texts[fmt.Sprintf("<%d::%s>", id, k)] = v
			}
		}
	}
	check(os.MkdirAll(filepath.Dir(*output), 0755))
	db, e := sql.Open("sqlite", *output)
	check(e)
	defer db.Close()
	_, e = db.Exec(`CREATE TABLE meta(key TEXT PRIMARY KEY,value TEXT);CREATE TABLE items(id INTEGER PRIMARY KEY,name TEXT NOT NULL,kind TEXT NOT NULL,source TEXT NOT NULL,sha TEXT NOT NULL,stackable INTEGER NOT NULL,stack_limit INTEGER NOT NULL,durability INTEGER NOT NULL,expires TEXT NOT NULL,mail_reason TEXT NOT NULL);CREATE INDEX item_name ON items(name);CREATE INDEX item_kind_id ON items(kind,id);CREATE TABLE gaps(id INTEGER,path TEXT,error TEXT)`)
	check(e)
	tx, e := db.Begin()
	check(e)
	defer tx.Rollback()
	_, e = tx.Exec(`INSERT INTO meta VALUES('source',?)`, a.Snapshot().Checksum)
	check(e)
	insert, e := tx.Prepare(`INSERT INTO items VALUES(?,?,?,?,?,?,?,?,?,?)`)
	check(e)
	defer insert.Close()
	counts := map[string]int{}
	for _, list := range []string{"list/stackable.lst", "list/equipment.lst"} {
		tokens, e := a.Tokens(list)
		check(e)
		index, e := catalog.IndexedPaths(tokens)
		check(e)
		stackable := strings.Contains(list, "stackable")
		for id, path := range index {
			s, err := catalog.ResolveScript(a, path)
			if err != nil {
				_, e = tx.Exec(`INSERT INTO gaps VALUES(?,?,?)`, id, path, err.Error())
				check(e)
				counts["unresolved"]++
				continue
			}
			values := map[string][]pvf.Token{}
			var tag string
			for _, c := range s.Cells {
				if c.Type == 3 {
					tag = c.Text
				} else {
					values[tag] = append(values[tag], c)
				}
			}
			text := func(tag string) string {
				v := values[tag]
				if len(v) == 0 {
					return ""
				}
				if v[0].Reference != "" {
					return texts[v[0].Reference]
				}
				return v[0].Text
			}
			number := func(tag string) int32 {
				v := values[tag]
				if len(v) == 1 && v[0].Type == 0 {
					return v[0].Value
				}
				return 0
			}
			name := text("[name]")
			if name == "" {
				name = "未解析名称 #" + strconv.FormatUint(uint64(id), 10)
				counts["unnamed"]++
			}
			kind := text("[equipment type]")
			if stackable {
				kind = text("[stackable type]")
			}
			limit, dura := number("[stack limit]"), number("[durability]")
			expiry := text("[expiration date]")
			reason := ""
			if !stackable {
				reason = "装备/时装附件领取协议尚未开放"
			} else if _, _, ok := catalog.StackableSlotRange(kind); !ok {
				reason = "背包页未适配"
			} else if limit <= 0 {
				reason = "PVF未给出堆叠上限"
			}
			for _, tag := range []string{"[expiration date]", "[usable period]", "[daily delete item]"} {
				if len(values[tag]) > 0 {
					reason = "限时道具：实例有效期尚未适配"
				}
			}
			_, e = insert.Exec(id, name, kind, s.Path, s.SHA256, stackable, limit, dura, expiry, reason)
			check(e)
			counts["items"]++
			if reason == "" {
				counts["mailable"]++
			}
		}
		fmt.Println(list, counts)
	}
	b, e := json.Marshal(counts)
	check(e)
	_, e = tx.Exec(`INSERT INTO meta VALUES('counts',?)`, string(b))
	check(e)
	check(tx.Commit())
	_, e = db.Exec(`ANALYZE`)
	check(e)
	fmt.Println("DONE", *output, string(b))
}
