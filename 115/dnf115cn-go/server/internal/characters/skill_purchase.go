package characters

import (
	"context"
	"dnflocal/internal/catalog"
	"encoding/binary"
	"fmt"
)

type SkillChange struct {
	ID       uint16
	Decrease bool
	Amount   byte
}
type SkillPurchase struct {
	Tree      byte
	Changes   []SkillChange
	FinalMode byte
}
type LearnedSkill struct {
	ID    uint16
	Level byte
	Spent uint32
}

func DecodeSkillPurchase(b []byte) (SkillPurchase, error) {
	var r SkillPurchase
	if len(b) < 8 || len(b)%8 != 0 {
		return r, fmt.Errorf("invalid skill purchase envelope")
	}
	r.Tree = b[0]
	if r.Tree == 255 {
		r.Tree = 0
	}
	n := int(b[1])
	if r.Tree > 1 || n == 0 || 2+n*4+4 > len(b) {
		return r, fmt.Errorf("invalid skill purchase count/tree")
	}
	seen := map[uint16]bool{}
	for i := 0; i < n; i++ {
		o := 2 + i*4
		id := binary.LittleEndian.Uint16(b[o:])
		if id == 0 || seen[id] || b[o+2] > 1 || b[o+3] == 0 {
			return r, fmt.Errorf("invalid skill rank change")
		}
		seen[id] = true
		r.Changes = append(r.Changes, SkillChange{id, b[o+2] == 1, b[o+3]})
	}
	r.FinalMode = b[2+n*4]
	for _, v := range b[2+n*4+1 : 2+n*4+4] {
		if v != 0 {
			return r, fmt.Errorf("unknown skill purchase alignment")
		}
	}
	return r, nil // bytes beyond written fields are current cipher padding
}
func (s *Store) LoadLearnedSkills(ctx context.Context, role int64, source string) ([2][]LearnedSkill, error) {
	var out [2][]LearnedSkill
	if e := s.OpenLearnedSkills(ctx); e != nil {
		return out, e
	}
	rows, e := s.db.QueryContext(ctx, "SELECT tree,skill,level,spent,source FROM learned_skills WHERE character_id=? ORDER BY skill", role)
	if e != nil {
		return out, e
	}
	defer rows.Close()
	for rows.Next() {
		var tree int
		var v LearnedSkill
		var src string
		if e = rows.Scan(&tree, &v.ID, &v.Level, &v.Spent, &src); e != nil {
			return out, e
		}
		if tree < 0 || tree > 1 || src != source {
			return out, fmt.Errorf("learned skill source mismatch")
		}
		out[tree] = append(out[tree], v)
	}
	return out, rows.Err()
}
func (s *Store) PurchaseSkills(ctx context.Context, role int64, request SkillPurchase, p catalog.Profession, base [2]map[uint16]byte, g catalog.Gameplay) ([2][]LearnedSkill, [2]uint16, error) {
	var out [2][]LearnedSkill
	var remaining [2]uint16
	if request.Tree > 1 || len(request.Changes) == 0 {
		return out, remaining, fmt.Errorf("invalid skill purchase")
	}
	if e := s.OpenLearnedSkills(ctx); e != nil {
		return out, remaining, e
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return out, remaining, e
	}
	defer tx.Rollback()
	var level, profession byte
	var options []byte
	if e = tx.QueryRowContext(ctx, "SELECT level,profession,options FROM characters WHERE id=? AND account='local-stage1'", role).Scan(&level, &profession, &options); e != nil {
		return out, remaining, e
	}
	if profession != p.ID {
		return out, remaining, fmt.Errorf("skill profession not owned")
	}
	growth := CreationGrowth(options)
	total, e := g.LevelSP(level)
	if e != nil {
		return out, remaining, e
	}
	saved := [2]map[uint16]LearnedSkill{{}, {}}
	levels := [2]map[uint16]byte{{}, {}}
	for tree := range levels {
		for id, rank := range base[tree] {
			levels[tree][id] = rank
		}
	}
	rows, e := tx.QueryContext(ctx, "SELECT tree,skill,level,spent,source FROM learned_skills WHERE character_id=?", role)
	if e != nil {
		return out, remaining, e
	}
	for rows.Next() {
		var tree int
		var v LearnedSkill
		var src string
		if e = rows.Scan(&tree, &v.ID, &v.Level, &v.Spent, &src); e != nil {
			rows.Close()
			return out, remaining, e
		}
		if tree < 0 || tree > 1 || src != g.Source.Checksum {
			rows.Close()
			return out, remaining, fmt.Errorf("learned state source mismatch")
		}
		saved[tree][v.ID] = v
		levels[tree][v.ID] = v.Level
	}
	e = rows.Err()
	rows.Close()
	if e != nil {
		return out, remaining, e
	}
	tree := request.Tree
	for _, change := range request.Changes {
		old := levels[tree][change.ID]
		target := int(old) + int(change.Amount)
		if change.Decrease {
			target = int(old) - int(change.Amount)
		}
		if target < 0 || target > 255 {
			return out, remaining, fmt.Errorf("skill rank out of range")
		}
		levels[tree][change.ID] = byte(target)
		cost, e := p.SkillLearningCost(change.ID, old, byte(target), base[tree][change.ID], level, growth, levels[tree])
		if e != nil {
			return out, remaining, e
		}
		saved[tree][change.ID] = LearnedSkill{change.ID, byte(target), cost}
	}
	changed := map[uint16]bool{}
	for _, change := range request.Changes {
		changed[change.ID] = true
	}
	if e = p.ValidateSkillDependencies(levels[tree], changed); e != nil {
		return out, remaining, e
	}
	// 与 RemainingSkillPoints 一致:SP 是一个共用池。按树各算会把没学过东西的第二棵树
	// 的剩余发成整池,客户端进图门槛就会把角色当成"一点没花"(见 skill_points.go 的实测)。
	shared := uint64(0)
	for t := range saved {
		for _, v := range saved[t] {
			shared += uint64(v.Spent)
			out[t] = append(out[t], v)
		}
	}
	if shared > uint64(total) {
		return out, remaining, fmt.Errorf("insufficient source SP")
	}
	for t := range remaining {
		remaining[t] = total - uint16(shared)
	}
	for _, c := range request.Changes {
		v := saved[tree][c.ID]
		if _, e = tx.ExecContext(ctx, "INSERT INTO learned_skills VALUES(?,?,?,?,?,?) ON CONFLICT(character_id,tree,skill) DO UPDATE SET level=excluded.level,spent=excluded.spent WHERE learned_skills.source=excluded.source", role, tree, v.ID, v.Level, v.Spent, g.Source.Checksum); e != nil {
			return out, remaining, e
		}
	}
	return out, remaining, tx.Commit()
}
