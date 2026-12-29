package characters

import (
	"context"
	"dnflocal/internal/catalog"
	"fmt"
)

func (s *Store) OpenLearnedSkills(ctx context.Context) error {
	_, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS learned_skills(character_id INTEGER NOT NULL,tree INTEGER NOT NULL,skill INTEGER NOT NULL,level INTEGER NOT NULL,spent INTEGER NOT NULL,source TEXT NOT NULL,PRIMARY KEY(character_id,tree,skill))`)
	return e
}
func (s *Store) RemainingSkillPoints(ctx context.Context, role int64, level byte, g catalog.Gameplay) ([2]uint16, error) {
	var out [2]uint16
	total, e := g.LevelSP(level)
	if e != nil {
		return out, e
	}
	if e = s.OpenLearnedSkills(ctx); e != nil {
		return out, e
	}
	rows, e := s.db.QueryContext(ctx, "SELECT tree,spent,source FROM learned_skills WHERE character_id=?", role)
	if e != nil {
		return out, e
	}
	defer rows.Close()
	spent := [2]uint64{}
	for rows.Next() {
		var tree int
		var n uint64
		var source string
		if e = rows.Scan(&tree, &n, &source); e != nil {
			return out, e
		}
		if tree < 0 || tree > 1 || source != g.Source.Checksum {
			return out, fmt.Errorf("skill point owner/source mismatch")
		}
		spent[tree] += n
	}
	if e = rows.Err(); e != nil {
		return out, e
	}
	// SP 是一个共用池,不是每棵树各一份。旧实现按树各算 `总量 - 该树已花`,第二棵树
	// 没学过东西时就会把**整池**当成剩余发出去。2026-09-16 v74 实测(角色 666,15 级,
	// 界面显示剩 55):客户端的每树剩余 SP 全局量 `0x14F9C2330` 读到 `[0, 570, 0, 0]`,
	// 570 正是 15 级的 SP 总量。进图门槛 `0x143CFBF10` 取的就是这个数组,于是算出
	// 570/(570+385-340) = 92.7% ≥ 阈值 75,客户端自己拦下进图并弹"技能为初始化状态"。
	// 按共用池只发一个剩余值后,同一组数据是 55/(55+385-340) = 55%,低于阈值。
	shared := spent[0] + spent[1]
	if shared > uint64(total) {
		return out, fmt.Errorf("spent SP exceeds source grants")
	}
	for tree := range out {
		out[tree] = total - uint16(shared)
	}
	return out, nil
}
