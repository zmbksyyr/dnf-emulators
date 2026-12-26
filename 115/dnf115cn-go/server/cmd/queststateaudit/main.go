package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/quest"
	"encoding/json"
	"flag"
	"fmt"
	"os"
)

func main() {
	db := flag.String("database", "../data/characters.sqlite", "character database")
	roleID := flag.Int64("role", 9, "role id")
	out := flag.String("out", "../data/catalog/quest-state-audit.json", "audit output")
	flag.Parse()
	starter, err := catalog.LoadStarter("../data/catalog/starter.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if err != nil {
		panic(err)
	}
	gameplay, err := catalog.LoadGameplay("../data/catalog/gameplay.json", starter.Source.Checksum)
	if err != nil {
		panic(err)
	}
	quests, err := catalog.LoadQuests("../data/catalog/quests.json")
	if err != nil {
		panic(err)
	}
	store, err := characters.Open(*db)
	if err != nil {
		panic(err)
	}
	defer store.Close()
	ctx := context.Background()
	roles, err := store.List(ctx)
	if err != nil {
		panic(err)
	}
	var role characters.Role
	for _, candidate := range roles {
		if candidate.ID == *roleID {
			role = candidate
		}
	}
	if role.ID == 0 {
		panic("role absent")
	}
	states, err := store.Quests(ctx, role.ID, starter.Source.Checksum)
	if err != nil {
		panic(err)
	}
	session := quest.Session{Catalog: &quests, Gameplay: &gameplay, Starter: &starter, Store: store, Role: role}
	ids := session.Available(states)
	type row struct {
		ID                     uint32
		Grade                  string
		Kind                   string
		MinimumLevel           uint32
		MaximumLevel           uint32
		Prerequisites          []uint32
		PrerequisiteGroups     [][]uint32
		CollisionQuests        []uint32
		ExposedByNPC           int32
		JobChangeQuest         int32
		HasCreatureRequirement bool
		HasExpertRequirement   bool
		Path                   string
		SHA256                 string
	}
	rows := make([]row, 0, len(ids))
	for _, id := range ids {
		definition := quests.Quests[id]
		rows = append(rows, row{ID: id, Grade: definition.Grade, Kind: definition.Kind, MinimumLevel: definition.MinimumLevel, MaximumLevel: definition.MaximumLevel, Prerequisites: definition.Prerequisites, PrerequisiteGroups: definition.PrerequisiteGroups, CollisionQuests: definition.CollisionQuests, ExposedByNPC: definition.ExposedByNPC, JobChangeQuest: definition.JobChangeQuest, HasCreatureRequirement: definition.HasCreatureRequirement, HasExpertRequirement: definition.HasExpertRequirement, Path: definition.Script.Path, SHA256: definition.Script.SHA256})
	}
	report := map[string]any{"source": starter.Source, "role": role, "states": states, "available": rows}
	b, err := json.MarshalIndent(report, "", "  ")
	if err != nil {
		panic(err)
	}
	if err = os.WriteFile(*out, b, 0644); err != nil {
		panic(err)
	}
	fmt.Printf("role=%d level=%d states=%d available=%d out=%s\n", role.ID, role.Level, len(states), len(rows), *out)
}
