package catalog

import (
	"dnflocal/internal/pvf"
	"os"
	"reflect"
	"strings"
	"testing"
)

func testOrdinaryRegistered(known map[uint32]bool, missing *[]string) func(int64, string) uint32 {
	return func(id int64, origin string) uint32 {
		if id == 0 {
			return 0
		}
		if id < 0 || id > 1<<32-1 {
			*missing = append(*missing, origin+":item:invalid")
			return 0
		}
		v := uint32(id)
		if known[v] {
			return v
		}
		*missing = append(*missing, origin+":item:missing")
		return 0
	}
}

func TestOrdinaryMonsterAndWorldParser(t *testing.T) {
	known := map[uint32]bool{12: true, 13: true}
	var missing []string
	reg := testOrdinaryRegistered(known, &missing)
	var cells []pvf.Token
	cells = append(cells, testOrdinaryTag("[skill]"), pvf.Token{Type: 0, Value: 1})
	cells = append(cells, testOrdinaryTag("[item]"))
	cells = append(cells, testOrdinaryInts(10, 5, 11, 0, 12, 3)...)
	cells = append(cells, testOrdinaryTag("[item]"))
	cells = append(cells, testOrdinaryInts(13, 2, 14, -1)...)
	cells = append(cells, testOrdinaryTag("[other]"), pvf.Token{Type: 0, Value: 99})
	rows, err := ordinaryParseMonsterPools(cells, "mon.py", reg)
	if err != nil {
		t.Fatal(err)
	}
	want := []OrdinaryWeightedDrop{{Item: 0, Weight: 5}, {Item: 12, Weight: 3}, {Item: 13, Weight: 2}}
	if !reflect.DeepEqual(rows, want) {
		t.Fatalf("monster rows=%+v want %+v", rows, want)
	}
	if len(missing) != 1 || missing[0] != "mon.py:item:missing" {
		t.Fatalf("missing=%v", missing)
	}
	if _, err := ordinaryParseMonsterPools(append([]pvf.Token{testOrdinaryTag("[item]")}, testOrdinaryInts(1)...), "x", reg); err == nil {
		t.Fatal("odd item pair accepted")
	}
	if _, err := ordinaryParseMonsterPools([]pvf.Token{testOrdinaryTag("[item]"), pvf.Token{Type: 6, Text: "[x]"}, pvf.Token{Type: 0, Value: 1}}, "x", reg); err == nil {
		t.Fatal("non-integer item pair accepted")
	}

	// World: mode must be zero, weight<=0 dropped, -1 terminates each key.
	vals := testOrdinaryInts(
		1, 0, 10, 5, 11, 0, 12, -2, -1,
		2, 0, 13, 4, -1,
		3, 0, 14, 0, -1,
	)
	world, err := ordinaryParseWorld(vals, reg)
	if err != nil {
		t.Fatal(err)
	}
	wantWorld := map[int][]OrdinaryWeightedDrop{
		1: {{Item: 0, Weight: 5}},
		2: {{Item: 13, Weight: 4}},
	}
	if !reflect.DeepEqual(world, wantWorld) {
		t.Fatalf("world=%+v want %+v", world, wantWorld)
	}
	if _, err := ordinaryParseWorld(testOrdinaryInts(1, 1, -1), reg); err == nil || err.Error() != "Unverified world drop mode" {
		t.Fatalf("world mode error=%v", err)
	}
	if _, err := ordinaryParseWorld(testOrdinaryInts(1, 0, 10, 5, -1, 1, 0, 11, 5, -1), reg); err == nil {
		t.Fatal("duplicate world key accepted")
	}
	if _, err := ordinaryParseWorld(testOrdinaryInts(1, 0, 10), reg); err == nil {
		t.Fatal("truncated world pool accepted")
	}
}

func testIndependentBlock(base [17]int, tail ...[]pvf.Token) []pvf.Token {
	out := make([]pvf.Token, 0, 17)
	for _, v := range base {
		out = append(out, pvf.Token{Type: 0, Value: int32(v)})
	}
	for _, part := range tail {
		out = append(out, part...)
	}
	return out
}

func testOrdinaryTokens(parts ...any) []pvf.Token {
	var out []pvf.Token
	for _, part := range parts {
		switch v := part.(type) {
		case pvf.Token:
			out = append(out, v)
		case []pvf.Token:
			out = append(out, v...)
		}
	}
	return out
}

func TestOrdinaryIndependentParserAndValidation(t *testing.T) {
	known := map[uint32]bool{22: true, 23: true}
	var missing []string
	reg := testOrdinaryRegistered(known, &missing)
	base := [17]int{
		0, 42, 20, // type, monster key, item
		100, 200, 300, 400, 500, // probabilities
		1, 2, 3, 4, 5, // counts
		10, 20, 1, 1, // min, max, difficulty, form
	}
	var block []pvf.Token
	block = append(block, testIndependentBlock(base,
		testOrdinaryTokens(testOrdinaryTag("[list]"), testOrdinaryInts(20, 10, 21, 0, 22, 5), testOrdinaryTag("[/list]")),
		testOrdinaryTokens(testOrdinaryTag("[replace list]"),
			testOrdinaryTag("[dungeon condition]"), testOrdinaryInts(2, 100, 200),
			testOrdinaryTag("[/replace list]")),
		testOrdinaryTokens(testOrdinaryTag("[replace list]"),
			testOrdinaryTag("[dungeon condition]"), testOrdinaryInts(1, 300),
			testOrdinaryTag("[/replace list]")),
	)...)
	base2 := base
	base2[2] = 23
	base2[16] = 0 // form 0: no [list]
	block = append(block, testIndependentBlock(base2)...)

	replacementSeen := map[string]bool{}
	parsed, err := ordinaryParseIndependent(block, "ind.etc", reg, func(s string) {
		if !replacementSeen[s] {
			replacementSeen[s] = true
		}
	})
	if err != nil {
		t.Fatal(err)
	}
	entries := parsed[42]
	if len(entries) != 2 {
		t.Fatalf("entries=%+v", entries)
	}
	e := entries[0]
	wantPool := []OrdinaryWeightedDrop{{Item: 0, Weight: 10}, {Item: 22, Weight: 5}}
	if e.Type != 0 || e.Item != 0 || e.MinimumLevel != 10 || e.MaximumLevel != 20 || e.Difficulty != 1 {
		t.Fatalf("entry fields=%+v", e)
	}
	if e.Probabilities != [5]int{100, 200, 300, 400, 500} || e.Counts != [5]int{1, 2, 3, 4, 5} {
		t.Fatalf("entry tables=%+v", e)
	}
	if !reflect.DeepEqual(e.Pool, wantPool) {
		t.Fatalf("poll=%+v want %+v", e.Pool, wantPool)
	}
	if !reflect.DeepEqual(e.ExcludedDungeons, []int{100, 200, 300}) {
		t.Fatalf("excluded=%v", e.ExcludedDungeons)
	}
	if entries[1].Item != 23 || len(entries[1].Pool) != 0 {
		t.Fatalf("form0 entry=%+v", entries[1])
	}
	wantReplacement := map[string]bool{
		"challenge-replacement:100,200":     true,
		"challenge-replacement:100,200,300": true,
	}
	if !reflect.DeepEqual(replacementSeen, wantReplacement) {
		t.Fatalf("replacement rules=%v want %v", replacementSeen, wantReplacement)
	}
	wantMissing := map[string]bool{"ind.etc:item:missing": true}
	seenMissing := map[string]bool{}
	for _, m := range missing {
		if seenMissing[m] {
			continue
		}
		seenMissing[m] = true
		if !wantMissing[m] {
			t.Fatalf("unexpected missing=%v", missing)
		}
		delete(wantMissing, m)
	}
	if len(wantMissing) != 0 {
		t.Fatalf("missing not recorded: %v (all=%v)", wantMissing, missing)
	}

	invalid := []struct {
		name string
		mod  func(*[17]int)
		msg  string
	}{
		{"type2", func(b *[17]int) { b[0] = 2 }, "Unverified independent drop form"},
		{"form2", func(b *[17]int) { b[16] = 2 }, "Unverified independent drop form"},
		{"negative-prob", func(b *[17]int) { b[3] = -1 }, "Unverified independent drop form"},
		{"negative-count", func(b *[17]int) { b[12] = -1 }, "Unverified independent drop form"},
	}
	for _, tc := range invalid {
		t.Run(tc.name, func(t *testing.T) {
			b := base
			b[16] = 0
			tc.mod(&b)
			if _, err := ordinaryParseIndependent(testIndependentBlock(b), "x", reg, nil); err == nil || !strings.Contains(err.Error(), tc.msg) {
				t.Fatalf("err=%v want %s", err, tc.msg)
			}
		})
	}
	// form 1 requires [list].
	b := base
	if _, err := ordinaryParseIndependent(testIndependentBlock(b), "x", reg, nil); err == nil || !strings.Contains(err.Error(), "Missing drop block [list]") {
		t.Fatalf("form1 missing list err=%v", err)
	}
	// Malformed replacement condition/count.
	b[16] = 0
	if _, err := ordinaryParseIndependent(testIndependentBlock(b,
		testOrdinaryTokens(testOrdinaryTag("[replace list]"), testOrdinaryTag("[wrong]"), testOrdinaryInts(1, 5), testOrdinaryTag("[/replace list]")),
	), "x", reg, nil); err == nil || err.Error() != "Unknown independent replacement condition" {
		t.Fatalf("replacement condition err=%v", err)
	}
	for _, count := range []int32{0, 2} {
		bad := testIndependentBlock(b,
			testOrdinaryTokens(testOrdinaryTag("[replace list]"),
				testOrdinaryTag("[dungeon condition]"), testOrdinaryInts(count, 5),
				testOrdinaryTag("[/replace list]")),
		)
		if _, err := ordinaryParseIndependent(bad, "x", reg, nil); err == nil || err.Error() != "Invalid replacement dungeon count" {
			t.Fatalf("count=%d err=%v", count, err)
		}
	}
	if _, err := ordinaryParseIndependent(testOrdinaryInts(1, 2, 3), "x", reg, nil); err == nil || !strings.Contains(err.Error(), "Missing drop integer") {
		t.Fatalf("truncated err=%v", err)
	}
	if _, err := ordinaryDropBlock([]pvf.Token{testOrdinaryTag("[independent drop]"), pvf.Token{Type: 0, Value: 1}}, "[independent drop]"); err == nil || !strings.Contains(err.Error(), "Unclosed drop block") {
		t.Fatalf("unclosed err=%v", err)
	}
}

func TestOrdinaryOccurrencesAndChoose(t *testing.T) {
	cases := []struct {
		name  string
		kind  int
		prob  int
		roll  int64
		want  int
		calls int
	}{
		{"type0-hit", 0, 1, 0, 1, 1},
		{"type0-miss", 0, 1, 1, 0, 1},
		{"type0-full", 0, 1000000, 999999, 1, 1},
		{"type1-exact-million-consumes", 1, 1000000, 999999, 1, 1},
		{"type1-rem-hit", 1, 1500000, 499999, 2, 1},
		{"type1-rem-miss", 1, 1500000, 500000, 1, 1},
		{"type1-multi-quotient", 1, 2500000, 499999, 3, 1},
		{"type1-multi-miss", 1, 2500000, 500000, 2, 1},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			rng := &testOrdinaryRandom{Values: []int64{tc.roll}}
			got, err := ordinaryOccurrences(tc.kind, tc.prob, rng)
			if err != nil {
				t.Fatal(err)
			}
			if got != tc.want || len(rng.Calls) != tc.calls || (tc.calls == 1 && rng.Calls[0] != 1000000) {
				t.Fatalf("got=%d calls=%v want %d", got, rng.Calls, tc.want)
			}
		})
	}
	rng := &testOrdinaryRandom{}
	if n, err := ordinaryOccurrences(99, 0, rng); err != nil || n != 0 || len(rng.Calls) != 0 {
		t.Fatalf("prob0 got=%d err=%v calls=%v", n, err, rng.Calls)
	}
	if n, err := ordinaryOccurrences(1, -5, rng); err != nil || n != 0 || len(rng.Calls) != 0 {
		t.Fatalf("negative prob got=%d err=%v calls=%v", n, err, rng.Calls)
	}
	if _, err := ordinaryOccurrences(2, 1, rng); err == nil || err.Error() != "Unknown independent probability mode" {
		t.Fatalf("invalid type err=%v", err)
	}
	if len(rng.Calls) != 0 {
		t.Fatalf("invalid type consumed rng: %v", rng.Calls)
	}

	pool := []OrdinaryWeightedDrop{{10, 2}, {0, 3}}
	rng = &testOrdinaryRandom{Values: []int64{2}}
	item, err := ordinaryChoose(pool, rng)
	if err != nil || item != 0 || !reflect.DeepEqual(rng.Calls, []int64{5}) {
		t.Fatalf("choose zero row item=%d err=%v calls=%v", item, err, rng.Calls)
	}
	rng = &testOrdinaryRandom{Values: []int64{2}}
	item, err = ordinaryChoose([]OrdinaryWeightedDrop{{10, 2}, {20, 3}}, rng)
	if err != nil || item != 20 || !reflect.DeepEqual(rng.Calls, []int64{5}) {
		t.Fatalf("choose item=%d err=%v calls=%v", item, err, rng.Calls)
	}
	rng = &testOrdinaryRandom{}
	if item, err := ordinaryChoose(nil, rng); err != nil || item != 0 || len(rng.Calls) != 0 {
		t.Fatalf("empty choose item=%d err=%v calls=%v", item, err, rng.Calls)
	}
}

func TestOrdinaryDropSourcesRollOrderAndWorldGate(t *testing.T) {
	cfg := defaultTestOrdinaryConfig()
	cfg.Rates = nil
	cfg.Windows = nil
	g := buildTestOrdinaryGameplay(t, cfg)
	g.DropSources = &OrdinaryDropSources{
		Monsters: map[uint32][]OrdinaryWeightedDrop{
			42: {{10, 3}, {20, 1}},
		},
		Independent: map[uint32][]OrdinaryIndependentDrop{
			42: {
				{Type: 0, Probabilities: [5]int{500000, 0, 0, 0, 0}, Counts: [5]int{2, 0, 0, 0, 0}, MinimumLevel: 10, MaximumLevel: 10,
					Pool: []OrdinaryWeightedDrop{{30, 5}, {0, 5}}},
				{Type: 1, Item: 40, Probabilities: [5]int{1500000, 0, 0, 0, 0}, Counts: [5]int{1, 0, 0, 0, 0}, Difficulty: -1},
				{Type: 0, Item: 41, Probabilities: [5]int{1000000, 0, 0, 0, 0}, Counts: [5]int{1, 0, 0, 0, 0}, Difficulty: 1},
				{Type: 0, Item: 43, Probabilities: [5]int{1000000, 0, 0, 0, 0}, Counts: [5]int{1, 0, 0, 0, 0}, MinimumLevel: 11, Difficulty: -1},
				{Type: 0, Item: 44, Probabilities: [5]int{1000000, 0, 0, 0, 0}, Counts: [5]int{1, 0, 0, 0, 0}, Difficulty: -1, ExcludedDungeons: []int{123}},
			},
		},
		World: map[int][]OrdinaryWeightedDrop{
			5: {{50, 7}},
		},
	}
	rng := &testOrdinaryRandom{Values: []int64{3, 499999, 9, 500000, 499999, 6, 0}}
	opts := OrdinaryOptions{IncludeItems: true, DungeonLevel: 10, DungeonID: 123}
	got, err := g.RollOrdinary(Monster{Template: 42, Level: 5, Rank: 0}, 0, opts, rng)
	if err != nil {
		t.Fatal(err)
	}
	want := []OrdinaryReward{{20, 1}, {40, 1}, {40, 1}, {50, 1}}
	if !reflect.DeepEqual(got, want) {
		t.Fatalf("rewards=%+v want %+v", got, want)
	}
	wantCalls := []int64{4, 1000000, 10, 1000000, 1000000, 100000, 7}
	if !reflect.DeepEqual(rng.Calls, wantCalls) {
		t.Fatalf("calls=%v want %v", rng.Calls, wantCalls)
	}

	// ExcludeWorld skips the World lookup and RNG entirely.
	opts.ExcludeWorld = true
	rng = &testOrdinaryRandom{Values: []int64{3, 499999, 9, 500000, 499999}}
	got, err = g.RollOrdinary(Monster{Template: 42, Level: 5, Rank: 0}, 0, opts, rng)
	if err != nil {
		t.Fatal(err)
	}
	if !reflect.DeepEqual(got, []OrdinaryReward{{20, 1}, {40, 1}, {40, 1}}) {
		t.Fatalf("exclude-world rewards=%+v", got)
	}
	if !reflect.DeepEqual(rng.Calls, []int64{4, 1000000, 10, 1000000, 1000000}) {
		t.Fatalf("exclude-world calls=%v", rng.Calls)
	}

	// Non-matching monster id: only World is consulting (level 5 row).
	rng = &testOrdinaryRandom{Values: []int64{7}}
	got, err = g.RollOrdinary(Monster{Template: 99, Level: 5, Rank: 0}, 0, OrdinaryOptions{IncludeItems: true}, rng)
	if err != nil || len(got) != 0 || !reflect.DeepEqual(rng.Calls, []int64{100000}) {
		t.Fatalf("world miss got=%+v err=%v calls=%v", got, err, rng.Calls)
	}

	// IncludeItems=false returns gold-only before DropSources.
	rng = &testOrdinaryRandom{}
	got, err = g.RollOrdinary(Monster{Template: 42, Level: 5, Rank: 0}, 0, OrdinaryOptions{IncludeItems: false}, rng)
	if err != nil || len(got) != 0 || len(rng.Calls) != 0 {
		t.Fatalf("includeItems=false got=%+v err=%v calls=%v", got, err, rng.Calls)
	}
}

func TestOrdinaryDropSourcesFiltersAndCounts(t *testing.T) {
	// Isolate DropSources RNG calls from the standard channel rolls.
	cfg := defaultTestOrdinaryConfig()
	cfg.Rates = nil
	cfg.Windows = nil
	g := buildTestOrdinaryGameplay(t, cfg)
	g.DropSources = &OrdinaryDropSources{
		Independent: map[uint32][]OrdinaryIndependentDrop{
			7: {
				{Type: 0, Item: 101, Probabilities: [5]int{1000000, 1000000, 1000000, 1000000, 1000000},
					Counts: [5]int{1, 1, 1, 1, 1}, MinimumLevel: 10, MaximumLevel: 20, Difficulty: 1, ExcludedDungeons: []int{99}},
			},
		},
	}
	base := OrdinaryOptions{IncludeItems: true, DungeonLevel: 10, DungeonID: 5}
	for _, tc := range []struct {
		name string
		diff byte
		opts OrdinaryOptions
	}{
		{"min-level", 1, OrdinaryOptions{IncludeItems: true, DungeonLevel: 9, DungeonID: 5}},
		{"max-level", 1, OrdinaryOptions{IncludeItems: true, DungeonLevel: 21, DungeonID: 5}},
		{"difficulty", 2, OrdinaryOptions{IncludeItems: true, DungeonLevel: 10, DungeonID: 5}},
		{"excluded-dungeon", 1, OrdinaryOptions{IncludeItems: true, DungeonLevel: 10, DungeonID: 99}},
	} {
		t.Run(tc.name, func(t *testing.T) {
			rng := &testOrdinaryRandom{}
			got, err := g.RollOrdinary(Monster{Template: 7, Level: 5, Rank: 0}, tc.diff, tc.opts, rng)
			if err != nil || len(got) != 0 || len(rng.Calls) != 0 {
				t.Fatalf("filtered got=%+v err=%v calls=%v", got, err, rng.Calls)
			}
		})
	}
	rng := &testOrdinaryRandom{Values: []int64{0}}
	got, err := g.RollOrdinary(Monster{Template: 7, Level: 5, Rank: 0}, 1, base, rng)
	if err != nil || !reflect.DeepEqual(got, []OrdinaryReward{{101, 1}}) {
		t.Fatalf("match got=%+v err=%v", got, err)
	}

	// Count=2, type1, prob=1000000: Occurrences is evaluated once per count
	// iteration and consumes two independent Next(1e6) calls.
	g.DropSources.Independent[7] = []OrdinaryIndependentDrop{{
		Type: 1, Item: 102, Probabilities: [5]int{0, 1000000, 0, 0, 0},
		Counts: [5]int{0, 2, 0, 0, 0}, Difficulty: -1,
	}}
	rng = &testOrdinaryRandom{Values: []int64{0, 1}}
	got, err = g.RollOrdinary(Monster{Template: 7, Level: 5, Rank: 0}, 1, base, rng)
	if err != nil || !reflect.DeepEqual(got, []OrdinaryReward{{102, 1}, {102, 1}}) {
		t.Fatalf("count2 got=%+v err=%v", got, err)
	}
	if !reflect.DeepEqual(rng.Calls, []int64{1000000, 1000000}) {
		t.Fatalf("count2 calls=%v", rng.Calls)
	}

	// Pool present supersedes Item; missing registered Item=0 still yields 0
	// after Choose and is not appended.
	g.DropSources.Independent[7] = []OrdinaryIndependentDrop{{
		Type: 0, Item: 103, Probabilities: [5]int{0, 1000000, 0, 0, 0},
		Counts: [5]int{0, 1, 0, 0, 0}, Difficulty: -1,
		Pool: []OrdinaryWeightedDrop{{0, 3}, {104, 2}},
	}}
	rng = &testOrdinaryRandom{Values: []int64{0, 3}}
	got, err = g.RollOrdinary(Monster{Template: 7, Level: 5, Rank: 0}, 1, base, rng)
	if err != nil || !reflect.DeepEqual(got, []OrdinaryReward{{104, 1}}) {
		t.Fatalf("pool choose got=%+v err=%v", got, err)
	}
	if !reflect.DeepEqual(rng.Calls, []int64{1000000, 5}) {
		t.Fatalf("pool choose calls=%v", rng.Calls)
	}
}

func TestRealPVFOrdinaryDropSourcesParse(t *testing.T) {
	pvfPath := os.Getenv("DNF_AMPLIFY_PVF")
	if pvfPath == "" {
		t.Skip("DNF_AMPLIFY_PVF not set")
	}
	if _, err := os.Stat(pvfPath); err != nil {
		t.Skip("real PVF not available")
	}
	a, err := pvf.LoadArchive(pvf.Options{Path: pvfPath, MaxBytes: 2 << 30})
	if err != nil {
		t.Fatal(err)
	}
	// Empty Items makes every reference resolve to 0/missing; the parser
	// still must consume every real monster/world/independent token stream.
	g := Gameplay{Source: a.Snapshot(), Items: map[uint32]Item{}}
	if err := g.ImportOrdinaryDropSources(a); err != nil {
		t.Fatal(err)
	}
	src := g.DropSources
	if src == nil || len(src.Monsters) == 0 || len(src.Independent) == 0 || len(src.World) == 0 {
		t.Fatalf("real drop sources incomplete: %+v", src)
	}
	if len(src.World[1]) == 0 || len(src.Independent[61672]) == 0 {
		t.Fatalf("real known source keys missing: world1=%d ind61672=%d", len(src.World[1]), len(src.Independent[61672]))
	}
	if len(src.MissingReferences) == 0 {
		t.Fatal("empty Items should register missing references")
	}
	if len(src.ReplacementRules) == 0 {
		t.Fatal("real replace lists should be recorded as replacement rules")
	}
	for _, entry := range src.MissingReferences {
		if strings.HasPrefix(entry, "challenge-replacement:") {
			t.Fatalf("parsed replacement rule leaked into MissingReferences: %s", entry)
		}
	}
}
