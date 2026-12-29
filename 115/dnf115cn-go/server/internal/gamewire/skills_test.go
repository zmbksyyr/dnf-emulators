package gamewire

import (
	"encoding/hex"
	"encoding/json"
	"os"
	"testing"
)

func TestSkillRowsMatchCurrentNativeSerializer(t *testing.T) {
	raw, e := os.ReadFile("testdata/cn-native-skill-rows.json")
	if e != nil {
		t.Fatal(e)
	}
	var f struct {
		Rows []struct {
			ID    uint16
			Level byte
			Slot  uint16
			Hex   string `json:"native_hex"`
		}
	}
	if e = json.Unmarshal(raw, &f); e != nil {
		t.Fatal(e)
	}
	if len(f.Rows) != 8 {
		t.Fatal("native oracle fixture incomplete")
	}
	for _, r := range f.Rows {
		if got := hex.EncodeToString(SkillRow(Skill{r.ID, r.Level, r.Slot})); got != r.Hex {
			t.Fatalf("native mismatch id=%d got=%s want=%s", r.ID, got, r.Hex)
		}
	}
}
