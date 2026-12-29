package catalog

import (
	"dnflocal/internal/pvf"
	"testing"
)

func maze(t *testing.T, blocks ...[]pvf.Token) Script {
	t.Helper()
	cells := []pvf.Token{
		tag("[basis level]"), num(92),
		tag("[start map]"), num(0), num(1),
		tag("[boss map]"), num(5), num(0),
	}
	for _, b := range blocks {
		cells = append(cells, tag("[map specification]"))
		cells = append(cells, b...)
	}
	_ = t
	return Script{Path: "test.dgn", Cells: cells}
}

// A layered row names alternates of the cell it repeats. It must not become a
// room of its own, or the server would spawn a grid cell the client does not
// have.
func TestLayeredRowAttachesAlternatesToItsCell(t *testing.T) {
	d, e := projectMaze(1, maze(t, []pvf.Token{
		str("map"), num(0), num(1), num(100016019),
		str("map"), num(2), num(0), num(100016022),
		str("layered"), num(2), num(0), num(100016023),
		str("boss"), num(9), num(0), num(100016030),
	}), false)
	if e != nil {
		t.Fatal(e)
	}
	if len(d.Rooms) != 3 {
		t.Fatalf("layered row became a room: %+v", d.Rooms)
	}
	if d.Rooms[1].ID != 100016022 || len(d.Rooms[1].Layered) != 1 || d.Rooms[1].Layered[0] != 100016023 {
		t.Fatalf("alternates not attached to the source cell: %+v", d.Rooms[1])
	}
	if len(d.Rooms[0].Layered) != 0 || len(d.Rooms[2].Layered) != 0 {
		t.Fatalf("alternates leaked to another cell: %+v", d.Rooms)
	}
}

// The boss cell of 03_skycastle carries four scene maps.
func TestLayeredRowKeepsEverySourceAlternate(t *testing.T) {
	d, e := projectMaze(1, maze(t, []pvf.Token{
		str("boss"), num(0), num(0), num(100015998),
		str("layered"), num(0), num(0), num(100016000), num(100016001), num(100016002), num(100016003),
	}), false)
	if e != nil {
		t.Fatal(e)
	}
	if len(d.Rooms) != 1 || len(d.Rooms[0].Layered) != 4 {
		t.Fatalf("source alternates dropped: %+v", d.Rooms)
	}
	if d.Rooms[0].Layered[3] != 100016003 {
		t.Fatalf("alternate order lost: %v", d.Rooms[0].Layered)
	}
}

func TestLayeredRowWithoutItsCellIsReported(t *testing.T) {
	_, e := projectMaze(1, maze(t, []pvf.Token{
		str("map"), num(0), num(1), num(100016019),
		str("layered"), num(4), num(4), num(100016023),
	}), false)
	if e == nil {
		t.Fatal("layered row naming an unlisted cell must not be projected silently")
	}
}

func TestLayeredRowWithoutAlternatesIsReported(t *testing.T) {
	_, e := projectMaze(1, maze(t, []pvf.Token{
		str("map"), num(0), num(1), num(100016019),
		str("layered"), num(0), num(1),
	}), false)
	if e == nil {
		t.Fatal("an empty layered row must not be projected silently")
	}
}

// venus.dgn declares [map specification] twice: the first body is empty.
func TestEmptyFirstMapSpecificationDoesNotHideThePopulatedBlock(t *testing.T) {
	full := []pvf.Token{str("map"), num(0), num(1), num(100016461)}
	d, e := projectMaze(1, maze(t, nil, full), false)
	if e != nil {
		t.Fatal(e)
	}
	if len(d.Rooms) != 1 || d.Rooms[0].ID != 100016461 {
		t.Fatalf("populated second block was missed: %+v", d.Rooms)
	}
	d, e = projectMaze(1, maze(t, full, full), false)
	if e != nil {
		t.Fatal(e)
	}
	if len(d.Rooms) != 1 {
		t.Fatalf("a re-declared tag must keep reading the first body: %+v", d.Rooms)
	}
}

// 100016099.map uses team 50 and 100016422.map uses team 2.
func TestMonsterTeamAcceptsSourceTeamNumbers(t *testing.T) {
	s := Script{Path: "test.map", Cells: []pvf.Token{
		tag("[monster]"),
		num(64001), num(1), num(0), num(438), num(248), num(0), num(1), num(1),
		str("[fixed]"), str("[normal]"),
		num(64000), num(1), num(0), num(853), num(335), num(0), num(1), num(1),
		str("[fixed]"), str("[normal]"),
		tag("[monster team]"), num(50), num(2),
	}}
	out, e := projectMonsters(s, 50)
	if e != nil {
		t.Fatal(e)
	}
	if len(out) != 2 || out[0].Team != 50 || out[1].Team != 2 {
		t.Fatalf("source team numbers not retained: %+v", out)
	}
}

func TestMonsterTeamOutsideByteRangeIsReported(t *testing.T) {
	s := Script{Path: "test.map", Cells: []pvf.Token{
		tag("[monster]"),
		num(64001), num(1), num(0), num(438), num(248), num(0), num(1), num(1),
		tag("[monster team]"), num(300),
	}}
	if _, e := projectMonsters(s, 50); e == nil {
		t.Fatal("a team number the protocol cannot carry must be reported")
	}
}

// The single unset row in 100016332_hh.map must resolve to the dungeon basis
// instead of rejecting the whole of Ozma.
func TestUnsetMonsterLevelUsesTheDungeonBasis(t *testing.T) {
	s := Script{Path: "test.map", Cells: []pvf.Token{
		tag("[monster]"),
		num(109019135), num(0), num(0), num(164), num(1150), num(0), num(1), num(1),
		str("[fixed]"), str("[normal]"),
	}}
	out, e := projectMonsters(s, 92)
	if e != nil {
		t.Fatal(e)
	}
	if len(out) != 1 || out[0].Level != 92 {
		t.Fatalf("unset level did not fall back to the basis: %+v", out)
	}
}

// 57801.map keeps the tutorial shape: template x y ? faction rank 0 0.
func TestAICharacterRowKeepsTheTutorialShape(t *testing.T) {
	rows, e := aiCharacterRows([]pvf.Token{
		num(70001), num(119), num(244), num(0), str("[character]"), str("[normal]"), num(0), num(0),
	})
	if e != nil {
		t.Fatal(e)
	}
	if len(rows) != 1 || rows[0].Template != 70001 || rows[0].Rank != 0 || !rows[0].Friendly || rows[0].Index != 0 {
		t.Fatalf("tutorial row misread: %+v", rows)
	}
}

// 100016079_boss.map inserts [cinematic] before the rank.
func TestAICharacterRowAcceptsTheOdysseySceneTag(t *testing.T) {
	rows, e := aiCharacterRows([]pvf.Token{
		num(2006), num(2838), num(619), num(0), str("[character]"), str("[cinematic]"), str("[normal]"), num(0), num(0),
		num(55425), num(2699), num(482), num(0), str("[character]"), str("[cinematic]"), str("[normal]"), num(0), num(0),
	})
	if e != nil {
		t.Fatal(e)
	}
	if len(rows) != 2 {
		t.Fatalf("scene-tagged rows misaligned: %+v", rows)
	}
	if rows[1].Template != 55425 || rows[1].Index != 1 || rows[1].Rank != 0 {
		t.Fatalf("second row misread: %+v", rows[1])
	}
}

func TestAICharacterRowKeepsBossRank(t *testing.T) {
	rows, e := aiCharacterRows([]pvf.Token{
		num(90001), num(1), num(2), num(0), str("[monster]"), str("[boss]"), num(0), num(0),
	})
	if e != nil {
		t.Fatal(e)
	}
	if len(rows) != 1 || rows[0].Rank != 3 || rows[0].Friendly {
		t.Fatalf("boss rank lost: %+v", rows)
	}
}

func TestAICharacterRowsRejectATruncatedRow(t *testing.T) {
	if _, e := aiCharacterRows([]pvf.Token{
		num(2006), num(2838), num(619), num(0), str("[character]"), str("[cinematic]"), str("[normal]"), num(0),
	}); e == nil {
		t.Fatal("a row missing its trailing numbers must be reported")
	}
	if _, e := aiCharacterRows([]pvf.Token{
		num(2006), num(2838), num(619), num(0), str("[character]"), num(0), num(0),
	}); e == nil {
		t.Fatal("a row with no rank tag must be reported")
	}
}
