package catalog

import (
	"dnflocal/internal/pvf"
	"fmt"
	"reflect"
	"testing"
)

type testOrdinaryConfig struct {
	Rates      [][7]int32
	Rarity     [][9]int32
	TypeBonus  []float32
	DiffBonus  []float32
	Windows    [][3]int32
	Gold       [][3]int32
	Candidates []DropCandidate
	ClearCells []pvf.Token
}

func testOrdinaryTag(s string) pvf.Token { return pvf.Token{Type: 3, Text: s} }

func testOrdinaryInts(vals ...int32) []pvf.Token {
	out := make([]pvf.Token, 0, len(vals))
	for _, v := range vals {
		out = append(out, pvf.Token{Type: 0, Value: v})
	}
	return out
}

func testOrdinaryFloats(vals ...float32) []pvf.Token {
	out := make([]pvf.Token, 0, len(vals))
	for _, v := range vals {
		out = append(out, pvf.Token{Type: 2, Number: v})
	}
	return out
}

func testClearRewardCells(scalar float32, multipliers ...float32) []pvf.Token {
	var cells []pvf.Token
	cells = append(cells, testOrdinaryTag("[dungeon difficulty gold drop bonusrate]"))
	cells = append(cells, testOrdinaryTag("[dungeon type]"))
	cells = append(cells, testOrdinaryInts(-1)...)
	cells = append(cells, testOrdinaryFloats(append([]float32{scalar}, multipliers...)...)...)
	cells = append(cells, testOrdinaryTag("[/dungeon type]"))
	cells = append(cells, testOrdinaryTag("[/dungeon difficulty gold drop bonusrate]"))
	return cells
}

func defaultTestOrdinaryConfig() testOrdinaryConfig {
	row0 := [9]int32{700000, 964900, 990000, 1000000, 1000001, 1000002, 1000003, 1000004, 1000005}
	cfg := testOrdinaryConfig{
		Rates:  [][7]int32{{1, 200, 1000, 1000, 1000, 1000, 1000}},
		Rarity: [][9]int32{row0, row0, row0, row0},
		Windows: [][3]int32{
			{1, 0, 3}, {5, 3, 3}, {10, 5, 3}, {16, 7, 3}, {135, 35, -34}, {200, 100, 3},
		},
		// Real PVF rows from etc/itemdropinfo_common.etc.
		Gold: [][3]int32{{1, 17, 13}, {5, 44, 13}, {10, 83, 13}, {200, 4877, 9}},
	}
	for i := 0; i < 20; i++ {
		cfg.TypeBonus = append(cfg.TypeBonus, 1)
	}
	for i := 0; i < 25; i++ {
		cfg.DiffBonus = append(cfg.DiffBonus, 1)
	}
	cfg.ClearCells = testClearRewardCells(1.0199999809265137, 1.2999999523162842, 1.399999976158142, 1.600000023841858, 2.0)
	return cfg
}

func buildTestOrdinaryGameplay(t *testing.T, cfg testOrdinaryConfig) Gameplay {
	t.Helper()
	var mon []pvf.Token
	mon = append(mon, testOrdinaryTag("[drop prob]"))
	for _, row := range cfg.Rates {
		mon = append(mon, testOrdinaryInts(row[:]...)...)
	}
	mon = append(mon, testOrdinaryTag("[basis of rarity dicision]"))
	for _, row := range cfg.Rarity {
		mon = append(mon, testOrdinaryInts(row[:]...)...)
	}
	mon = append(mon, testOrdinaryTag("[monster type drop bonusrate]"))
	mon = append(mon, testOrdinaryFloats(cfg.TypeBonus...)...)
	mon = append(mon, testOrdinaryTag("[dungeon difficulty drop bonusrate]"))
	mon = append(mon, testOrdinaryFloats(cfg.DiffBonus...)...)
	mon = append(mon, testOrdinaryTag("[item drop ref table]"))
	for _, row := range cfg.Windows {
		mon = append(mon, testOrdinaryInts(row[:]...)...)
	}
	var common []pvf.Token
	common = append(common, testOrdinaryTag("[gold drop ref table]"))
	for _, row := range cfg.Gold {
		common = append(common, testOrdinaryInts(row[:]...)...)
	}
	clearCells := cfg.ClearCells
	if clearCells == nil {
		clearCells = testClearRewardCells(1.0199999809265137, 1.2999999523162842, 1.399999976158142, 1.600000023841858, 2.0)
	}
	return Gameplay{
		DropCandidates: cfg.Candidates,
		Rules: map[string]Script{
			"etc/itemdropinfo_monseter.etc":    {Path: "etc/itemdropinfo_monseter.etc", Cells: mon},
			"etc/itemdropinfo_common.etc":      {Path: "etc/itemdropinfo_common.etc", Cells: common},
			"etc/itemdropinfo_clearreward.etc": {Path: "etc/itemdropinfo_clearreward.etc", Cells: clearCells},
		},
	}
}

type testOrdinaryRandom struct {
	Values []int64
	Calls  []int64
}

func (r *testOrdinaryRandom) NextInt(max int64) (int64, error) {
	r.Calls = append(r.Calls, max)
	if len(r.Values) == 0 {
		return 0, fmt.Errorf("unexpected random call max=%d", max)
	}
	v := r.Values[0]
	r.Values = r.Values[1:]
	if v < 0 || v >= max {
		return 0, fmt.Errorf("random value %d outside [0,%d)", v, max)
	}
	return v, nil
}

func TestOrdinaryRollChannelsOneToThreeAndGoldOrder(t *testing.T) {
	cfg := defaultTestOrdinaryConfig()
	// Columns: levelMin levelMax gold ch1 ch2 ch3 ch4.
	// ch2 (equipment) passes; ch4 has 10000 but is never iterated.
	cfg.Rates = [][7]int32{{1, 200, 0, 0, 10000, 0, 10000}}
	cfg.Candidates = []DropCandidate{{ID: 100, Weight: 10, MinimumLevel: 5, Rarity: 0}}
	g := buildTestOrdinaryGameplay(t, cfg)
	rng := &testOrdinaryRandom{Values: []int64{0, 0, 0, 0, 0, 0}}
	got, err := g.RollOrdinary(Monster{Level: 5, Rank: 0}, 0, OrdinaryOptions{IncludeItems: true, IncludeGold: true}, rng)
	if err != nil {
		t.Fatal(err)
	}
	want := []OrdinaryReward{{Item: 100, Count: 1}}
	if !reflect.DeepEqual(got, want) {
		t.Fatalf("rewards=%+v want %+v", got, want)
	}
	wantCalls := []int64{10000, 10000, 10000, 1000000, 10, 10000}
	if !reflect.DeepEqual(rng.Calls, wantCalls) {
		t.Fatalf("rng calls=%v want %v", rng.Calls, wantCalls)
	}

	// Only channel 4 is non-zero: no channel 4 RNG call or reward.
	cfg = defaultTestOrdinaryConfig()
	cfg.Rates = [][7]int32{{1, 200, 0, 0, 0, 0, 10000}}
	g = buildTestOrdinaryGameplay(t, cfg)
	rng = &testOrdinaryRandom{Values: []int64{0, 0, 0, 0}}
	got, err = g.RollOrdinary(Monster{Level: 5, Rank: 0}, 0, OrdinaryOptions{IncludeItems: true, IncludeGold: true}, rng)
	if err != nil || len(got) != 0 {
		t.Fatalf("channel4-only rewards=%+v err=%v", got, err)
	}
	if !reflect.DeepEqual(rng.Calls, []int64{10000, 10000, 10000, 10000}) {
		t.Fatalf("channel4-only calls=%v", rng.Calls)
	}
}

func TestOrdinaryRollChannelsOneAndThreeStackableAndMissingWeight(t *testing.T) {
	cfg := defaultTestOrdinaryConfig()
	cfg.Rates = [][7]int32{{1, 200, 0, 10000, 10000, 10000, 0}}
	cfg.Candidates = []DropCandidate{
		{ID: 200, Weight: 7, MinimumLevel: 5, Rarity: 0, Stackable: true},
		{ID: 100, Weight: 3, MinimumLevel: 5, Rarity: 0},
		{ID: 101, Weight: 0, MinimumLevel: 5, Rarity: 0}, // missing creation rate => default 1
	}
	g := buildTestOrdinaryGameplay(t, cfg)
	rng := &testOrdinaryRandom{Values: []int64{
		0, 0, 0, // ch1 wins, rarity, pool pick 0
		0, 0, 3, // ch2 wins, rarity, equipment pool sum=4 -> picks ID101 (weight1)
		0, 0, 6, // ch3 wins, rarity, stackable pool sum=7 -> picks ID200
	}}
	got, err := g.RollOrdinary(Monster{Level: 5, Rank: 0}, 0, OrdinaryOptions{IncludeItems: true}, rng)
	if err != nil {
		t.Fatal(err)
	}
	want := []OrdinaryReward{{200, 1}, {101, 1}, {200, 1}}
	if !reflect.DeepEqual(got, want) {
		t.Fatalf("rewards=%+v want %+v", got, want)
	}
	wantCalls := []int64{10000, 1000000, 7, 10000, 1000000, 4, 10000, 1000000, 7}
	if !reflect.DeepEqual(rng.Calls, wantCalls) {
		t.Fatalf("rng calls=%v want %v", rng.Calls, wantCalls)
	}
}

func TestOrdinaryRarityAlwaysUsesRowZeroAndRankBoundary(t *testing.T) {
	cfg := defaultTestOrdinaryConfig()
	cfg.Rates = [][7]int32{{1, 200, 0, 0, 10000, 0, 0}}
	// Rows 1..3 would reject roll 500000 (all thresholds <500000 if used).
	for i := 1; i < len(cfg.Rarity); i++ {
		cfg.Rarity[i] = [9]int32{100, 200, 300, 400, 500, 600, 700, 800, 900}
	}
	cfg.Candidates = []DropCandidate{{ID: 100, Weight: 5, MinimumLevel: 5, Rarity: 0}}
	g := buildTestOrdinaryGameplay(t, cfg)
	rng := &testOrdinaryRandom{Values: []int64{0, 0, 499999, 0, 0}}
	got, err := g.RollOrdinary(Monster{Level: 5, Rank: 3}, 0, OrdinaryOptions{IncludeItems: true}, rng)
	if err != nil {
		t.Fatal(err)
	}
	if !reflect.DeepEqual(got, []OrdinaryReward{{100, 1}}) {
		t.Fatalf("rank3 row0 rarity rewards=%+v", got)
	}

	// roll = NextInt(1000000)+1 = 1000000 picks index 3 (threshold 1000000).
	cfg.Candidates = []DropCandidate{
		{ID: 103, Weight: 9, MinimumLevel: 5, Rarity: 3},
		{ID: 100, Weight: 1, MinimumLevel: 5, Rarity: 0},
	}
	g = buildTestOrdinaryGameplay(t, cfg)
	rng = &testOrdinaryRandom{Values: []int64{0, 0, 999999, 0, 0}}
	got, err = g.RollOrdinary(Monster{Level: 5, Rank: 0}, 0, OrdinaryOptions{IncludeItems: true}, rng)
	if err != nil {
		t.Fatal(err)
	}
	if !reflect.DeepEqual(got, []OrdinaryReward{{103, 1}}) {
		t.Fatalf("rarity threshold boundary rewards=%+v", got)
	}
}

func TestOrdinaryPoolWindowAndWeightBoundaries(t *testing.T) {
	g := Gameplay{DropCandidates: []DropCandidate{
		{ID: 1, Weight: 2, MinimumLevel: 0, Rarity: 0},
		{ID: 2, Weight: 2, MinimumLevel: 1, Rarity: 0},
		{ID: 3, Weight: 2, MinimumLevel: 8, Rarity: 0},
		{ID: 4, Weight: 2, MinimumLevel: 9, Rarity: 0},
		{ID: 5, Weight: 0, MinimumLevel: 5, Rarity: 0},                  // equipment missing weight => 1
		{ID: 6, Weight: 0, MinimumLevel: 5, Rarity: 0, Stackable: true}, // material weight0 stays excluded
		{ID: 7, Weight: 2, MinimumLevel: 5, Rarity: 1},
		{ID: 8, Weight: 2, MinimumLevel: 5, Rarity: 0, Stackable: true},
	}}
	rows := g.ordinaryPool(5, 0, false, [][3]int64{{5, 10, 3}})
	got := map[uint32]int64{}
	for _, r := range rows {
		got[r.ID] = r.Weight
	}
	want := map[uint32]int64{2: 2, 3: 2, 5: 1}
	if !reflect.DeepEqual(got, want) {
		t.Fatalf("level5 low=max(1,5-10)=1 high=8 pool=%v want %v", got, want)
	}
	matRows := g.ordinaryPool(5, 0, true, [][3]int64{{5, 10, 3}})
	if len(matRows) != 1 || matRows[0].ID != 8 || matRows[0].Weight != 2 {
		t.Fatalf("material pool=%+v", matRows)
	}

	// Real negative up row 135 35 -34 => low=100, high=101.
	g.DropCandidates = []DropCandidate{
		{ID: 10, Weight: 1, MinimumLevel: 99, Rarity: 0},
		{ID: 11, Weight: 1, MinimumLevel: 100, Rarity: 0},
		{ID: 12, Weight: 1, MinimumLevel: 101, Rarity: 0},
		{ID: 13, Weight: 1, MinimumLevel: 102, Rarity: 0},
	}
	rows = g.ordinaryPool(135, 0, false, [][3]int64{{135, 35, -34}})
	var ids []uint32
	for _, r := range rows {
		ids = append(ids, r.ID)
	}
	if !reflect.DeepEqual(ids, []uint32{11, 12}) {
		t.Fatalf("negative up pool=%v want [11 12]", ids)
	}
	if rows := g.ordinaryPool(77, 0, false, [][3]int64{{135, 35, -34}}); len(rows) != 0 {
		t.Fatalf("missing window rows=%v", rows)
	}
}

func TestOrdinaryGoldRealRowsMultiplierFloorAndGuarantee(t *testing.T) {
	cfg := defaultTestOrdinaryConfig()
	cfg.Rates = [][7]int32{{1, 200, 10000, 0, 0, 0, 0}}
	cfg.DiffBonus[1] = 0.5
	cfg.DiffBonus[2] = 0.01
	g := buildTestOrdinaryGameplay(t, cfg)
	opts := OrdinaryOptions{IncludeGold: true, IncludeItems: false}
	cases := []struct {
		name string
		mon  Monster
		diff byte
		rng  []int64
		want []OrdinaryReward
	}{
		{"level5-min", Monster{Level: 5, Rank: 0}, 0, []int64{0, 0}, []OrdinaryReward{{0, 13}}},
		{"level5-max", Monster{Level: 5, Rank: 0}, 0, []int64{0, 31}, []OrdinaryReward{{0, 44}}},
		{"floor-6.5", Monster{Level: 5, Rank: 0}, 1, []int64{0, 0}, []OrdinaryReward{{0, 6}}},
		{"max1-floor-zero", Monster{Level: 5, Rank: 0}, 2, []int64{0, 0}, []OrdinaryReward{{0, 1}}},
		{"last-or-default-level4", Monster{Level: 4, Rank: 0}, 0, []int64{0, 0}, []OrdinaryReward{{0, 13}}},
		{"level10-min", Monster{Level: 10, Rank: 0}, 0, []int64{0, 0}, []OrdinaryReward{{0, 13}}},
		{"level10-max", Monster{Level: 10, Rank: 0}, 0, []int64{0, 70}, []OrdinaryReward{{0, 83}}},
		{"level200-min", Monster{Level: 200, Rank: 0}, 0, []int64{0, 0}, []OrdinaryReward{{0, 9}}},
		{"level200-max", Monster{Level: 200, Rank: 0}, 0, []int64{0, 4868}, []OrdinaryReward{{0, 4877}}},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			rng := &testOrdinaryRandom{Values: tc.rng}
			got, err := g.RollOrdinary(tc.mon, tc.diff, opts, rng)
			if err != nil {
				t.Fatal(err)
			}
			if !reflect.DeepEqual(got, tc.want) {
				t.Fatalf("got=%+v want %+v", got, tc.want)
			}
		})
	}

	// Strict probability boundary: prob=1000, roll 999 wins, roll 1000 fails;
	// a failed gold chance does not consume the amount RNG.
	cfg = defaultTestOrdinaryConfig()
	cfg.Rates = [][7]int32{{1, 200, 1000, 0, 0, 0, 0}}
	g = buildTestOrdinaryGameplay(t, cfg)
	rng := &testOrdinaryRandom{Values: []int64{999, 0}}
	got, err := g.RollOrdinary(Monster{Level: 5, Rank: 0}, 0, opts, rng)
	if err != nil || !reflect.DeepEqual(got, []OrdinaryReward{{0, 13}}) {
		t.Fatalf("prob boundary win got=%+v err=%v", got, err)
	}
	rng = &testOrdinaryRandom{Values: []int64{1000}}
	got, err = g.RollOrdinary(Monster{Level: 5, Rank: 0}, 0, opts, rng)
	if err != nil || len(got) != 0 {
		t.Fatalf("prob boundary lose got=%+v err=%v", got, err)
	}
	if !reflect.DeepEqual(rng.Calls, []int64{10000}) {
		t.Fatalf("failed chance calls=%v", rng.Calls)
	}

	// Clamp to 10000 before comparing with Next(10000).
	cfg = defaultTestOrdinaryConfig()
	cfg.Rates = [][7]int32{{1, 200, 9000, 0, 0, 0, 0}}
	cfg.TypeBonus[0] = 2
	g = buildTestOrdinaryGameplay(t, cfg)
	rng = &testOrdinaryRandom{Values: []int64{9999, 0}}
	got, err = g.RollOrdinary(Monster{Level: 5, Rank: 0}, 0, opts, rng)
	if err != nil || !reflect.DeepEqual(got, []OrdinaryReward{{0, 13}}) {
		t.Fatalf("clamped chance got=%+v err=%v", got, err)
	}

	// GoldBasis override (A01 boundary for DungeonDrops) selects level10 row.
	rng = &testOrdinaryRandom{Values: []int64{0, 70}}
	got, err = g.RollOrdinary(Monster{Level: 5, Rank: 0}, 0, OrdinaryOptions{IncludeGold: true, GoldBasis: 10}, rng)
	if err != nil || !reflect.DeepEqual(got, []OrdinaryReward{{0, 83}}) {
		t.Fatalf("GoldBasis override got=%+v err=%v", got, err)
	}

	// includeGold=false with includeItems=false consumes no random values.
	rng = &testOrdinaryRandom{}
	got, err = g.RollOrdinary(Monster{Level: 5, Rank: 0}, 0, OrdinaryOptions{}, rng)
	if err != nil || len(got) != 0 || len(rng.Calls) != 0 {
		t.Fatalf("disabled channels got=%+v calls=%v err=%v", got, rng.Calls, err)
	}
}

func TestOrdinaryGuardAndInvalidTables(t *testing.T) {
	for _, tc := range []struct {
		name string
		m    Monster
		diff byte
		opts OrdinaryOptions
	}{
		{"level0", Monster{Level: 0, Rank: 0}, 0, OrdinaryOptions{IncludeGold: true, IncludeItems: true}},
		{"rank4", Monster{Level: 5, Rank: 4}, 0, OrdinaryOptions{IncludeGold: true, IncludeItems: true}},
		{"difficulty5", Monster{Level: 5, Rank: 0}, 5, OrdinaryOptions{IncludeGold: true, IncludeItems: true}},
		{"old-gate", Monster{Level: 5, Rank: 0}, 0, OrdinaryOptions{IncludeGold: true, IncludeItems: true, Disabled: true}},
	} {
		t.Run(tc.name, func(t *testing.T) {
			rng := &testOrdinaryRandom{}
			got, err := (Gameplay{}).RollOrdinary(tc.m, tc.diff, tc.opts, rng)
			if err != nil || len(got) != 0 || len(rng.Calls) != 0 {
				t.Fatalf("guard got=%+v calls=%v err=%v", got, rng.Calls, err)
			}
		})
	}

	if _, err := (Gameplay{}).RollOrdinary(Monster{Level: 5, Rank: 0}, 0, OrdinaryOptions{IncludeGold: true}, nil); err == nil {
		t.Fatal("missing rules accepted")
	}
	// Bad [drop prob] width.
	g := buildTestOrdinaryGameplay(t, defaultTestOrdinaryConfig())
	g.Rules["etc/itemdropinfo_monseter.etc"] = Script{Cells: append([]pvf.Token{testOrdinaryTag("[drop prob]")}, testOrdinaryInts(1, 200, 1, 1, 1, 1)...)}
	if _, err := g.RollOrdinary(Monster{Level: 5, Rank: 0}, 0, OrdinaryOptions{IncludeGold: true}, nil); err == nil {
		t.Fatal("6-column drop prob accepted")
	}
	// Old gold row requirement r[1]>=1 && r[2]>=1.
	g = buildTestOrdinaryGameplay(t, defaultTestOrdinaryConfig())
	g.Rules["etc/itemdropinfo_common.etc"] = Script{Cells: append([]pvf.Token{testOrdinaryTag("[gold drop ref table]")}, testOrdinaryInts(5, 44, 0)...)}
	if _, err := g.RollOrdinary(Monster{Level: 5, Rank: 0}, 0, OrdinaryOptions{IncludeGold: true}, nil); err == nil {
		t.Fatal("zero gold max accepted")
	}
	// Negative rate is invalid.
	cfg := defaultTestOrdinaryConfig()
	cfg.TypeBonus[0] = -1
	g = buildTestOrdinaryGameplay(t, cfg)
	if _, err := g.RollOrdinary(Monster{Level: 5, Rank: 0}, 0, OrdinaryOptions{IncludeItems: true}, nil); err == nil {
		t.Fatal("negative type bonus accepted")
	}
}

func TestRealPVFOrdinaryTablesAndProbabilityPath(t *testing.T) {
	cfg := defaultTestOrdinaryConfig()
	cfg.Rates = [][7]int32{
		{1, 15, 986, 60, 250, 0, 0},
		{16, 23, 750, 30, 210, 17, 15},
		{24, 27, 675, 30, 209, 25, 10},
		{28, 30, 675, 30, 210, 17, 10},
		{31, 40, 675, 20, 200, 15, 10},
		{41, 50, 713, 10, 170, 5, 5},
		{51, 60, 750, 10, 150, 8, 5},
		{61, 70, 750, 10, 145, 8, 5},
		{71, 80, 750, 10, 140, 8, 5},
		{81, 200, 750, 10, 135, 8, 5},
	}
	cfg.Rarity = [][9]int32{
		{700000, 964900, 990000, 1000000, 1000001, 1000002, 1000003, 1000004, 1000005},
		{545500, 899500, 999500, 1000000, 1000001, 1000002, 1000003, 1000004, 1000005},
		{500000, 944900, 999900, 1000000, 1000001, 1000002, 1000003, 1000004, 1000005},
		{700000, 944900, 999000, 1000000, 1000001, 1000002, 1000003, 1000004, 1000005},
	}
	// Real bits decoded to float32 (native float cell values).
	cfg.TypeBonus = []float32{
		1, 2, 3, 6.599999904632568,
		1, 2, 3, 4,
		0.20000000298023224, 2, 7, 16.799999237060547,
		1, 2, 3, 4,
		1, 2, 3, 4,
	}
	cfg.DiffBonus = []float32{
		1, 1, 1, 1.399999976158142, 1.100000023841858,
		1, 1.399999976158142, 1.600000023841858, 2.200000047683716, 2,
		1, 1.399999976158142, 1.600000023841858, 2.200000047683716, 2,
		1, 1.399999976158142, 1.600000023841858, 2.200000047683716, 2,
		1, 1.399999976158142, 1.600000023841858, 2.200000047683716, 2,
	}
	cfg.Windows = [][3]int32{
		{1, 0, 3}, {5, 3, 3}, {10, 5, 3}, {16, 7, 3}, {135, 35, -34}, {200, 100, 3},
	}
	g := buildTestOrdinaryGameplay(t, cfg)
	tables, err := parseOrdinaryTables(g)
	if err != nil {
		t.Fatal(err)
	}
	if tables.rates[1] != [7]int64{16, 23, 750, 30, 210, 17, 15} {
		t.Fatalf("real rates row=%v", tables.rates[1])
	}
	if tables.typeBonus[2][0] != float64(float32(0.20000000298023224)) {
		t.Fatalf("real type bonus=%v", tables.typeBonus[2][0])
	}
	if tables.difficultyBonus[0][3] != float64(float32(1.399999976158142)) {
		t.Fatalf("real difficulty bonus=%v", tables.difficultyBonus[0][3])
	}
	if tables.windows[4] != [3]int64{135, 35, -34} {
		t.Fatalf("real negative-up window=%v", tables.windows[4])
	}

	// Level 1 row: gold prob 986, ch1 60, ch2 250*0.2=50, ch3 0.
	rng := &testOrdinaryRandom{Values: []int64{985, 0, 59, 999999, 49, 399999, 0}}
	got, err := g.RollOrdinary(Monster{Level: 1, Rank: 0}, 0, OrdinaryOptions{IncludeItems: true, IncludeGold: true}, rng)
	if err != nil {
		t.Fatal(err)
	}
	if !reflect.DeepEqual(got, []OrdinaryReward{{0, 13}}) {
		t.Fatalf("real table rewards=%+v", got)
	}
	wantCalls := []int64{10000, 5, 10000, 1000000, 10000, 1000000, 10000}
	if !reflect.DeepEqual(rng.Calls, wantCalls) {
		t.Fatalf("real table calls=%v want %v", rng.Calls, wantCalls)
	}
}

func TestClearGoldRollRealMultipliersAndBoundaries(t *testing.T) {
	cfg := defaultTestOrdinaryConfig()
	cfg.Gold = [][3]int32{{1, 17, 13}, {5, 44, 13}, {10, 83, 13}, {200, 4877, 9}}
	g := buildTestOrdinaryGameplay(t, cfg)
	d := Dungeon{Basis: 5}
	cases := []struct {
		name string
		diff byte
		rng  []int64
		want uint32
	}{
		{"diff0-min", 0, []int64{0}, 13},
		{"diff0-max", 0, []int64{31}, 44},
		{"diff1-array-1.3", 1, []int64{31}, 57},
		{"diff4-array-2.0", 4, []int64{0}, 26},
		{"diff5-scalar-fallback", 5, []int64{31}, 44},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			rng := &testOrdinaryRandom{Values: tc.rng}
			got, err := g.RollClearGold(d, tc.diff, rng)
			if err != nil {
				t.Fatal(err)
			}
			if got != tc.want {
				t.Fatalf("got=%d want %d", got, tc.want)
			}
		})
	}

	// No matching Gold row returns 0 without consuming RNG.
	rng := &testOrdinaryRandom{}
	got, err := g.RollClearGold(Dungeon{Basis: 0}, 0, rng)
	if err != nil || got != 0 || len(rng.Calls) != 0 {
		t.Fatalf("no-row clear gold got=%d calls=%v err=%v", got, rng.Calls, err)
	}

	// floor may produce 0; ClearGold has no max(1) guarantee.
	cfg = defaultTestOrdinaryConfig()
	cfg.ClearCells = testClearRewardCells(0.001, 1.2999999523162842, 1.399999976158142, 1.600000023841858, 2.0)
	g = buildTestOrdinaryGameplay(t, cfg)
	rng = &testOrdinaryRandom{Values: []int64{0}}
	got, err = g.RollClearGold(Dungeon{Basis: 5}, 0, rng)
	if err != nil || got != 0 {
		t.Fatalf("floor-zero clear gold got=%d err=%v", got, err)
	}

	// Invalid selected multiplier (zero), missing block and overflow.
	cfg = defaultTestOrdinaryConfig()
	cfg.ClearCells = testClearRewardCells(1, 0, 1.399999976158142, 1.600000023841858, 2.0)
	g = buildTestOrdinaryGameplay(t, cfg)
	if _, err := g.RollClearGold(Dungeon{Basis: 5}, 1, &testOrdinaryRandom{Values: []int64{0}}); err == nil {
		t.Fatal("zero selected clear multiplier accepted")
	}
	cfg = defaultTestOrdinaryConfig()
	cfg.ClearCells = []pvf.Token{testOrdinaryTag("[dungeon difficulty gold drop bonusrate]"), testOrdinaryTag("[/dungeon difficulty gold drop bonusrate]")}
	g = buildTestOrdinaryGameplay(t, cfg)
	if _, err := g.RollClearGold(Dungeon{Basis: 5}, 0, &testOrdinaryRandom{}); err == nil {
		t.Fatal("missing clear multiplier block accepted")
	}
	cfg = defaultTestOrdinaryConfig()
	cfg.ClearCells = testClearRewardCells(1e12, 1.2999999523162842, 1.399999976158142, 1.600000023841858, 2.0)
	g = buildTestOrdinaryGameplay(t, cfg)
	if _, err := g.RollClearGold(Dungeon{Basis: 5}, 5, &testOrdinaryRandom{Values: []int64{0}}); err == nil {
		t.Fatal("clear gold uint32 overflow accepted")
	}

	// [disable clear reward] preserves the existing trigger boundary.
	disabled := Dungeon{Basis: 5, Source: Script{Cells: []pvf.Token{testOrdinaryTag("[disable clear reward]")}}}
	rng = &testOrdinaryRandom{}
	got, err = g.RollClearGold(disabled, 0, rng)
	if err != nil || got != 0 || len(rng.Calls) != 0 {
		t.Fatalf("disabled clear gold got=%d calls=%v err=%v", got, rng.Calls, err)
	}
}

func testOrdinarySection(tag string, inner ...pvf.Token) []pvf.Token {
	out := []pvf.Token{testOrdinaryTag(tag)}
	out = append(out, inner...)
	out = append(out, testOrdinaryTag("[/"+tag[1:]))
	return out
}

func testOrdinaryValueTag(s string) pvf.Token { return pvf.Token{Type: 6, Text: s} }

func testOrdinaryIntSection(tag string, v int32) []pvf.Token {
	return testOrdinarySection(tag, pvf.Token{Type: 0, Value: v})
}

func TestOrdinaryCandidateImportFiltersAndStackLimitBoundary(t *testing.T) {
	for _, prefix := range []string{"cash/", "quest/", "recipe/", "temp/", "event/", "emblem/", "monstercard/", "monster card/"} {
		if !ordinaryStackableExcluded("stackable\\" + prefix + "row.stk") {
			t.Fatalf("stackable path prefix %q not excluded", prefix)
		}
	}
	if ordinaryStackableExcluded("stackable/throw/stone1.stk") {
		t.Fatal("ordinary throw stackable was excluded")
	}

	var equip []pvf.Token
	equip = append(equip, testOrdinarySection("[equipment type]", testOrdinaryValueTag("[weapon]"))...)
	equip = append(equip, testOrdinarySection("[usable job]", testOrdinaryValueTag("[all]"))...)
	equip = append(equip, testOrdinaryIntSection("[minimum level]", 5)...)
	equip = append(equip, testOrdinaryIntSection("[rarity]", 2)...)
	item, cand, ok := parseOrdinaryEquipment(77, Script{Cells: equip})
	if !ok || item.ID != 77 || item.Kind != "[weapon]" || item.MinimumLevel != 5 || cand.Weight != 0 || cand.MinimumLevel != 5 || cand.Rarity != 2 || cand.Stackable {
		t.Fatalf("equipment missing creation rate item=%+v cand=%+v ok=%v", item, cand, ok)
	}
	equip = append(equip, testOrdinaryIntSection("[creation rate]", 50)...)
	_, cand, ok = parseOrdinaryEquipment(77, Script{Cells: equip})
	if !ok || cand.Weight != 50 {
		t.Fatalf("equipment creation rate cand=%+v ok=%v", cand, ok)
	}
	var noJob []pvf.Token
	noJob = append(noJob, testOrdinarySection("[equipment type]", testOrdinaryValueTag("[weapon]"))...)
	noJob = append(noJob, testOrdinaryIntSection("[minimum level]", 5)...)
	if _, _, ok := parseOrdinaryEquipment(78, Script{Cells: noJob}); ok {
		t.Fatal("equipment without usable job accepted")
	}
	var wrongKind []pvf.Token
	wrongKind = append(wrongKind, testOrdinarySection("[equipment type]", testOrdinaryValueTag("[title]"))...)
	wrongKind = append(wrongKind, testOrdinarySection("[usable job]", testOrdinaryValueTag("[all]"))...)
	wrongKind = append(wrongKind, testOrdinaryIntSection("[minimum level]", 5)...)
	if _, _, ok := parseOrdinaryEquipment(79, Script{Cells: wrongKind}); ok {
		t.Fatal("non-equipment kind accepted")
	}

	var stack []pvf.Token
	stack = append(stack, testOrdinaryIntSection("[creation rate]", 750)...)
	stack = append(stack, testOrdinaryIntSection("[grade]", 12)...)
	stack = append(stack, testOrdinaryIntSection("[rarity]", 0)...)
	stack = append(stack, testOrdinarySection("[stackable type]", testOrdinaryValueTag("[throw]"), pvf.Token{Type: 0, Value: 1})...)
	item, cand, ok = parseOrdinaryStackable(6001, Script{Cells: stack})
	if !ok || item.StackLimit != DefaultStackLimit || cand.Weight != 750 || cand.Grade != 12 || !cand.Stackable {
		t.Fatalf("stackable missing limit item=%+v cand=%+v ok=%v", item, cand, ok)
	}
	stackZero := append(append([]pvf.Token(nil), stack...), testOrdinaryIntSection("[stack limit]", 0)...)
	item, cand, ok = parseOrdinaryStackable(6002, Script{Cells: stackZero})
	if !ok || item.StackLimit != DefaultStackLimit || cand.Weight != 750 || cand.Grade != 12 || !cand.Stackable {
		t.Fatalf("stackable zero limit item=%+v cand=%+v ok=%v", item, cand, ok)
	}
	stackNegative := append(append([]pvf.Token(nil), stack...), testOrdinaryIntSection("[stack limit]", -1)...)
	if _, reason := parseGroundStackable(6003, Script{Cells: stackNegative}); reason != "invalid-stack-limit" {
		t.Fatalf("negative stack limit reason=%q", reason)
	}
	stack = append(stack, testOrdinaryIntSection("[stack limit]", 999)...)
	item, cand, ok = parseOrdinaryStackable(6002, Script{Cells: stack})
	if !ok || item.StackLimit != 999 || cand.Weight != 750 || cand.Grade != 12 || !cand.Stackable {
		t.Fatalf("stackable explicit limit item=%+v cand=%+v ok=%v", item, cand, ok)
	}
	var zeroRate []pvf.Token
	zeroRate = append(zeroRate, testOrdinaryIntSection("[creation rate]", 0)...)
	zeroRate = append(zeroRate, testOrdinaryIntSection("[minimum level]", 1)...)
	zeroRate = append(zeroRate, testOrdinarySection("[stackable type]", testOrdinaryValueTag("[throw]"), pvf.Token{Type: 0, Value: 1})...)
	zeroRate = append(zeroRate, testOrdinaryIntSection("[stack limit]", 10)...)
	if _, _, ok := parseOrdinaryStackable(6003, Script{Cells: zeroRate}); ok {
		t.Fatal("zero creation rate accepted")
	}
	var rarity9 []pvf.Token
	rarity9 = append(rarity9, testOrdinaryIntSection("[creation rate]", 1)...)
	rarity9 = append(rarity9, testOrdinaryIntSection("[minimum level]", 1)...)
	rarity9 = append(rarity9, testOrdinaryIntSection("[rarity]", 9)...)
	rarity9 = append(rarity9, testOrdinarySection("[stackable type]", testOrdinaryValueTag("[throw]"), pvf.Token{Type: 0, Value: 1})...)
	rarity9 = append(rarity9, testOrdinaryIntSection("[stack limit]", 10)...)
	if _, _, ok := parseOrdinaryStackable(6004, Script{Cells: rarity9}); ok {
		t.Fatal("rarity 9 accepted")
	}
}

func TestOrdinaryOptionalDifficultyWindowAndEmptyRatesDefaults(t *testing.T) {
	cfg := defaultTestOrdinaryConfig()
	cfg.Rates = nil
	cfg.Windows = nil
	cfg.DiffBonus = nil
	g := buildTestOrdinaryGameplay(t, cfg)
	tables, err := parseOrdinaryTables(g)
	if err != nil {
		t.Fatal(err)
	}
	for ch := 0; ch < 5; ch++ {
		for d := 0; d < 5; d++ {
			if tables.difficultyBonus[ch][d] != 1 {
				t.Fatalf("missing difficulty table bonus[%d][%d]=%v", ch, d, tables.difficultyBonus[ch][d])
			}
		}
	}
	if len(tables.windows) != 0 || len(tables.rates) != 0 {
		t.Fatalf("optional tables rates=%d windows=%d", len(tables.rates), len(tables.windows))
	}
	rng := &testOrdinaryRandom{}
	got, err := g.RollOrdinary(Monster{Level: 5, Rank: 0}, 0, OrdinaryOptions{IncludeGold: true, IncludeItems: true}, rng)
	if err != nil || len(got) != 0 || len(rng.Calls) != 0 {
		t.Fatalf("empty rates roll got=%+v calls=%v err=%v", got, rng.Calls, err)
	}
}
