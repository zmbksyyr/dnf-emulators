package character

import (
	"encoding/json"
	"strings"
	"testing"
)

func TestSetExpertJobWritesAndGuards(t *testing.T) {
	// The unknown key stands in for everything State does not model (the bag,
	// worn items, sockets): the merge must keep it, or handing in a transfer
	// quest would wipe the inventory.
	raw := json.RawMessage(`{"level":70,"expert_job":0,"bag":{"items":[{"slot":0,"template":3037,"amount":250}]}}`)
	saved, e := SetExpertJob(raw, 3)
	if e != nil {
		t.Fatal(e)
	}
	var st State
	if e = json.Unmarshal(saved, &st); e != nil {
		t.Fatal(e)
	}
	if st.ExpertJob != 3 {
		t.Fatalf("expert job = %d, want 3", st.ExpertJob)
	}
	var extras map[string]json.RawMessage
	if e = json.Unmarshal(saved, &extras); e != nil {
		t.Fatal(e)
	}
	if _, ok := extras["bag"]; !ok {
		t.Fatalf("bag lost during merge: %s", saved)
	}
	if again, e := SetExpertJob(saved, 3); e != nil || !json.Valid(again) {
		t.Fatalf("replaying the same profession must succeed: %v", e)
	}
	// The four transfer quests are source-declared [collision quest] peers, so a
	// second, different profession is never a legitimate write.
	if _, e := SetExpertJob(saved, 1); e == nil {
		t.Fatal("conflicting expert job overwrite accepted")
	}
}

func TestOldSaveReadsWithoutExpertJob(t *testing.T) {
	// Rollback compatibility: a save written before this field existed must
	// unmarshal as "not transferred" rather than error.
	var st State
	if e := json.Unmarshal([]byte(`{"level":50,"advancement":2}`), &st); e != nil {
		t.Fatal(e)
	}
	if st.ExpertJob != 0 {
		t.Fatalf("expert job = %d, want the zero value for an old save", st.ExpertJob)
	}
	out, e := json.Marshal(st)
	if e != nil {
		t.Fatal(e)
	}
	if strings.Contains(string(out), "expert_job") {
		t.Fatalf("omitempty must keep an untransferred character out of the save: %s", out)
	}
}
