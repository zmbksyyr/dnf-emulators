// Read-only held-item audit; never consumes, grants, moves or repairs a save.
package main

import (
	"database/sql"
	"dnflocal/internal/catalog"
	"encoding/json"
	"flag"
	"fmt"
	_ "modernc.org/sqlite"
	"os"
	"path/filepath"
	"strings"
)

type row struct {
	Role                       int64
	Space, Slot                uint16
	Template, Quantity         uint32
	Kind, Source, Handler, Gap string
}

func main() {
	out := flag.String("out", "", "optional JSON report, no database changes")
	flag.Parse()
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	check := func(e error) {
		if e != nil {
			panic(e)
		}
	}
	g, e := catalog.LoadGameplay("../data/catalog/gameplay-quest-v105.json", hash)
	check(e)
	shops, e := catalog.LoadShops("../data/catalog/shops.json", hash)
	check(e)
	cera, e := catalog.LoadCeraShop("../data/catalog/cerashop.json", hash)
	check(e)
	potions, e := catalog.LoadFatiguePotions("../data/catalog/fatigue-potions-v112.json", hash)
	check(e)
	resolver := catalog.NewItemResolver(g, &shops, cera)
	path, e := filepath.Abs("../data/diagnostic-v64/characters.sqlite")
	check(e)
	db, e := sql.Open("sqlite", "file:"+filepath.ToSlash(path)+"?mode=ro")
	check(e)
	defer db.Close()
	rs, e := db.Query(`SELECT s.character_id,0,s.slot,s.template,s.quantity FROM stackable_items s JOIN characters c ON c.id=s.character_id WHERE c.account='local-stage1' UNION ALL SELECT i.character_id,i.space,i.slot,i.template,1 FROM items i JOIN characters c ON c.id=i.character_id WHERE c.account='local-stage1' ORDER BY 1,2,3`)
	check(e)
	defer rs.Close()
	var rows []row
	counts := map[string]int{}
	for rs.Next() {
		var r row
		check(rs.Scan(&r.Role, &r.Space, &r.Slot, &r.Template, &r.Quantity))
		def, ok := resolver.Item(r.Template)
		r.Kind = def.Kind
		r.Source = def.Source.Path
		if r.Source == "" {
			if p, ok := resolver.CeraItem(r.Template); ok {
				r.Source = p.Script
			} else if p, ok := shops.ItemByTemplate(r.Template); ok {
				r.Source = p.Script
			}
		}
		switch {
		case !ok:
			r.Gap = "definition absent from runtime catalog"
		case !def.Stackable:
			r.Handler = "equipment/avatar move, not consumable"
		case r.Template == 2660296 || r.Template == 2660297 || r.Template == 2683675:
			r.Handler = "CMD422 inventory expansion"
		case def.Kind == "[expert town potion]":
			if _, ok := potions.Items[r.Template]; ok {
				r.Handler = "CMD507 fatigue, source/expiry checks"
			} else {
				r.Gap = "town potion action not supported or incomplete rule"
			}
		case def.Kind == "[waste]":
			r.Handler = "CMD44 native potion effect"
		case def.Kind == "[booster]":
			v, ok := shops.ItemByTemplate(r.Template)
			if ok && len(v.Booster) > 0 {
				r.Handler = "CMD160 weighted booster"
			} else {
				r.Gap = "booster reward table absent"
			}
		case def.Kind == "[material]" || def.Kind == "[quest]":
			r.Handler = "material/quest owner, not direct use"
		default:
			r.Gap = "special item requires dedicated action owner"
		}
		if r.Gap != "" {
			counts[r.Gap]++
		}
		rows = append(rows, r)
	}
	check(rs.Err())
	b, e := json.MarshalIndent(map[string]any{"scope": "read-only held-item routing audit, not all PVF items or UI acceptance", "source": hash, "rows": rows, "gaps": counts}, "", "  ")
	check(e)
	if strings.TrimSpace(*out) != "" {
		check(os.WriteFile(*out, b, 0600))
	} else {
		fmt.Println(string(b))
	}
	fmt.Fprintf(os.Stderr, "held_rows=%d gaps=%v\n", len(rows), counts)
}
