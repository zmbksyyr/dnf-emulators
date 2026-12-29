package main

import (
	"database/sql"
	"dnflocal/internal/characters"
	"fmt"
	"strings"
	"testing"
)

func TestMissingMaterialNoticeUsesPVFNameAndBatchDeficit(t *testing.T) {
	db, e := sql.Open("sqlite", "file:../../../data/catalog/admin-items-v114.sqlite?mode=ro")
	if e != nil {
		t.Fatal(e)
	}
	defer db.Close()
	text := itemUseRefusal(fmt.Errorf("open: %w", &characters.MissingMaterialError{Template: 490708135, Have: 3, Need: 10}), db)
	for _, want := range []string{"圣者遗物箱", "需要10个", "现有3个", "还差7个", "未消耗"} {
		if !strings.Contains(text, want) {
			t.Fatal(text, want)
		}
	}
	text = itemUseRefusal(fmt.Errorf("not a plain weighted-box request"), db)
	if !strings.Contains(text, "尚未适配") || !strings.Contains(text, "并非材料不足") {
		t.Fatal(text)
	}
}
