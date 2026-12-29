package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/hex"
	"path/filepath"
	"testing"
)

func TestCapturedLearnAndDecreaseCommitAndReopen(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	c, e := catalog.LoadStarter("../../../data/catalog/starter.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	g, e := catalog.LoadGameplay("../../../data/catalog/gameplay.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	h, e := catalog.LoadHotbar("../../configs/initial-hotbar.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "learn.db")
	s, e := characters.Open(path)
	if e != nil {
		t.Fatal(e)
	}
	defer func() { s.Close() }()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := s.Create(ctx, "LearnTest", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	state, e := s.EnsureInitial(ctx, r, c)
	if e != nil {
		t.Fatal(e)
	}
	p, _ := c.Profession(0)
	trees, e := entrySkillTrees(p, state, h, characters.SkillLayout{})
	if e != nil {
		t.Fatal(e)
	}
	if _, _, e = s.AddExperience(ctx, r.ID, "test-level", g.ExperienceThresholds[2], g.Level); e != nil {
		t.Fatal(e)
	}
	r.Level = 4
	raw, _ := hex.DecodeString("0002050000012e00000100000000de8b61e7000000000000")
	next, packets, e := purchaseSkillPlan(s, r, c, g, h, trees, raw)
	if e != nil {
		t.Fatal(e)
	}
	if len(packets) != 3 || packets[0].ID != 29 {
		t.Fatal("no complete skill purchase result")
	}
	// 【§8 防复发锁 / DNF-058】当前 EXE 0x1456B9FD0 读:u8 树、u16 SP、u16、u8 条目数、
	// 条目×(u8 槽、u16 技能、u8 等级、u8 附加标志)、u8 最终模式、u8 附加段 A 标志、
	// u8 附加段 B 标志。成功字节 1 + 6 + 5n + 3 = 5n+10;少写两个附加标志时 3 条改动的
	// 应答只剩 1 字节填充,客户端 PACKET OVERFLOW → CMD217 断线(2026-09-16 v72 实测)。
	if want := 1 + 6 + 5*2 + 3; len(packets[0].Body) != want || packets[0].Body[len(packets[0].Body)-1] != 0 || packets[0].Body[len(packets[0].Body)-2] != 0 {
		t.Fatalf("skill purchase ack must be %d bytes with explicit zero trailing section flags: %x", want, packets[0].Body)
	}
	for _, id := range []uint16{5, 46} {
		found := false
		for _, skill := range next[0] {
			if skill.ID == id {
				found = true
				if !isSkillShortcutSlot(skill.Slot) {
					t.Fatalf("new active skill %d stayed outside current shortcut slots at %d", id, skill.Slot)
				}
			}
		}
		if !found {
			t.Fatalf("new active skill %d missing", id)
		}
	}
	// SP 是共用池:两棵树报同一个剩余值。旧断言 {55, 90} 里的 90 是 4 级的整池,
	// 正是 2026-09-16 v74 实测到客户端拿去算进图门槛的那种"第二棵树=整池"的值。
	points, e := s.RemainingSkillPoints(ctx, r.ID, 4, g)
	if e != nil || points != [2]uint16{55, 55} {
		t.Fatal("SP not debited per PVF costs as one shared pool", points, e)
	}
	s.Close()
	s, e = characters.Open(path)
	if e != nil {
		t.Fatal(e)
	}
	learned, e := s.LoadLearnedSkills(ctx, r.ID, hash)
	if e != nil || len(learned[0]) != 2 || len(learned[1]) != 0 {
		t.Fatal("learned skills did not persist", learned, e)
	}
	raw[4] = 1
	raw[8] = 1
	restored, _, e := purchaseSkillPlan(s, r, c, g, h, next, raw)
	if e != nil {
		t.Fatal(e)
	}
	points, e = s.RemainingSkillPoints(ctx, r.ID, 4, g)
	if e != nil || points != [2]uint16{90, 90} {
		t.Fatal("SP refund incorrect", points, e)
	}
	if _, _, e = purchaseSkillPlan(s, r, c, g, h, restored, raw); e == nil {
		t.Fatal("source initial ranks removed")
	}
	points, _ = s.RemainingSkillPoints(ctx, r.ID, 4, g)
	if points != [2]uint16{90, 90} {
		t.Fatal("failed purchase changed balance")
	}
}
