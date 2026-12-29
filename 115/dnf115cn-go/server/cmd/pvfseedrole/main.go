package main

import (
	"context"
	"dnflocal/internal/characters"
	"flag"
	"fmt"
)

func main() {
	path := flag.String("database", "", "isolated database")
	policy := flag.String("policy", "configs/characters.json", "character policy")
	name := flag.String("name", "LocalTest", "test role name")
	flag.Parse()
	if *path == "" { panic("database required") }
	p, err := characters.LoadPolicy(*policy)
	if err != nil { panic(err) }
	s, err := characters.Open(*path, p)
	if err != nil { panic(err) }
	defer s.Close()
	ctx := context.Background()
	rows, err := s.List(ctx)
	if err != nil { panic(err) }
	if len(rows) == 0 {
		// ordinary, non-Odyssey, growth branch 0; same 12-byte option shape as creation dialog
		opts := []byte{0, 0, 0, 0, 255, 0, 0, 0, 0, 0, 0, 0}
		r, e := s.Create(ctx, *name, 0, opts)
		if e != nil { panic(e) }
		fmt.Printf("created slot=%d id=%d name=%s profession=%d growth=%d\n", r.Slot, r.ID, r.Name, r.Profession, r.Growth)
		rows, _ = s.List(ctx)
	}
	for _, r := range rows { fmt.Printf("role slot=%d id=%d name=%s profession=%d growth=%d\n", r.Slot, r.ID, r.Name, r.Profession, r.Growth) }
}
