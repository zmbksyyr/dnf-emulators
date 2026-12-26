package main

import (
	"context"
	"dnflocal/internal/characters"
	"flag"
	"fmt"
)

func main() {
	path := flag.String("database", "", "isolated test database")
	flag.Parse()
	if *path == "" {
		panic("database required")
	}
	s, err := characters.Open(*path)
	if err != nil {
		panic(err)
	}
	defer s.Close()
	ctx := context.Background()
	steps := []struct {
		name string
		fn   func(context.Context) error
	}{
		{"gameplay", s.OpenGameplay}, {"quests", s.OpenQuests}, {"mail", s.OpenMail},
		{"cera_wallet_columns", s.EnsureCeraWallet},
		{"account_cera", s.OpenAccountCera}, {"admin", s.OpenAdmin},
		{"inventory_upgrade", s.OpenInventoryUpgrade}, {"learned_skills", s.OpenLearnedSkills},
		{"adventure_collection", s.OpenAdventureCollection}, {"world", s.OpenWorld},
	}
	for _, step := range steps {
		if err = step.fn(ctx); err != nil {
			panic(fmt.Sprintf("%s: %v", step.name, err))
		}
		fmt.Println("initialized", step.name)
	}
}
