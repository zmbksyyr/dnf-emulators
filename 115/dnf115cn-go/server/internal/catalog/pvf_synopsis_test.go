package catalog

import "testing"

func TestParseSynopsisText(t *testing.T) {
	text := "[first check time] `2025-01-16`\n[synopsis info]\n [list]\n  [index] 2\n  [quest index] 3226\n [/list]\n [list]\n  [index] 13\n  [quest index] 21290\n [/list]\n[/synopsis info]\n"
	got, err := ParseSynopsisText(text)
	if err != nil {
		t.Fatal(err)
	}
	if len(got.Quests) != 2 || got.Quests[2] != 3226 || got.Quests[13] != 21290 || !got.Has(13) || got.Has(3) {
		t.Fatalf("parsed synopsis quests = %#v", got.Quests)
	}
	if _, err := ParseSynopsisText("[synopsis info][/synopsis info]"); err == nil {
		t.Fatal("empty catalog accepted")
	}
	dup := "[synopsis info][list][index] 2 [quest index] 3226 [/list][list][index] 2 [quest index] 3330 [/list][/synopsis info]"
	if _, err := ParseSynopsisText(dup); err == nil {
		t.Fatal("duplicate synopsis index accepted")
	}
	nested := "[synopsis info][list][list][index] 2 [quest index] 3226 [/list][/list][/synopsis info]"
	if _, err := ParseSynopsisText(nested); err == nil {
		t.Fatal("nested synopsis entry accepted")
	}
}
