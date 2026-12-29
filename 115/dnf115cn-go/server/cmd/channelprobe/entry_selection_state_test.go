package main

import (
	"bytes"
	"testing"
)

func TestSelectionStateSnapshotsOrderAndBodies(t *testing.T) {
	plan := []entryPacket{
		{Name: "namespace_identity", Kind: 0, ID: 2435},
		{Name: "selection", Kind: 1, ID: 4, Body: []byte{1}},
		{Name: "actor_basic", Kind: 0, ID: 2},
		{Name: "world_initialization_complete", Kind: 0, ID: 124},
	}
	got, err := withSelectionStateSnapshots(plan, 115, []int32{2, 13}, []byte{16, 65})
	if err != nil {
		t.Fatal(err)
	}
	names := make([]string, len(got))
	for i, p := range got {
		names[i] = p.Name
	}
	wantNames := []string{
		"namespace_identity", "selection", "story_digest_snapshot", "actor_basic",
		"world_initialization_complete", "synopsis_snapshot", "ui_guide_snapshot",
	}
	if len(names) != len(wantNames) {
		t.Fatalf("entry packets = %v, want %v", names, wantNames)
	}
	for i := range names {
		if names[i] != wantNames[i] {
			t.Fatalf("entry packet[%d] = %s, want %s", i, names[i], wantNames[i])
		}
	}
	story := got[2]
	if story.Kind != 0 || story.ID != 1370 || len(story.Body) != 16 || story.Body[0] != 115 {
		t.Fatalf("story snapshot = kind %d id %d body %x", story.Kind, story.ID, story.Body)
	}
	synopsis := got[5]
	if synopsis.Kind != 0 || synopsis.ID != 2310 || len(synopsis.Body) != 16 || synopsis.Body[1] != 2 {
		t.Fatalf("synopsis snapshot = kind %d id %d body %x", synopsis.Kind, synopsis.ID, synopsis.Body)
	}
	guide := got[6]
	if guide.Kind != 0 || guide.ID != 426 || !bytes.Equal(guide.Body, []byte{2, 16, 65, 0, 0, 0, 0, 0}) {
		t.Fatalf("ui guide snapshot = kind %d id %d body %x", guide.Kind, guide.ID, guide.Body)
	}
}
