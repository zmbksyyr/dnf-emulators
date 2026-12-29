package main

import (
	"dnflocal/internal/gamewire"
	"fmt"
)

// withSelectionStateSnapshots injects the three CN 115 selection snapshots that
// the reference select-character handler sends:
//   - NOTI1370 story digest accepted level immediately after the selection reply;
//   - NOTI2310 synopsis read set after the entry plan;
//   - NOTI426 UI guide completed set after the synopsis snapshot.
func withSelectionStateSnapshots(plan []entryPacket, storyDigestLevel uint32, synopsisIDs []int32, completedGuides []byte) ([]entryPacket, error) {
	storyBody := gamewire.StoryDigestSnapshot(storyDigestLevel)
	synopsisBody, err := gamewire.SynopsisSnapshot(synopsisIDs)
	if err != nil {
		return nil, fmt.Errorf("build synopsis snapshot: %w", err)
	}
	uiGuideBody, err := gamewire.BuildUiGuideSnapshot(completedGuides, gamewire.DefaultUiGuideTrailer())
	if err != nil {
		return nil, fmt.Errorf("build ui guide snapshot: %w", err)
	}
	out := make([]entryPacket, 0, len(plan)+3)
	insertedStory := false
	for _, p := range plan {
		out = append(out, p)
		if p.Name == "selection" && p.Kind == 1 && p.ID == 4 {
			out = append(out, entryPacket{
				Name: "story_digest_snapshot",
				Kind: 0,
				ID:   gamewire.StoryDigestNotificationOpcode,
				Body: storyBody,
			})
			insertedStory = true
		}
	}
	if !insertedStory {
		return nil, fmt.Errorf("entry plan missing selection packet")
	}
	out = append(out,
		entryPacket{
			Name: "synopsis_snapshot",
			Kind: 0,
			ID:   gamewire.SynopsisNotificationOpcode,
			Body: synopsisBody,
		},
		entryPacket{
			Name: "ui_guide_snapshot",
			Kind: 0,
			ID:   gamewire.UiGuideNotificationOpcode,
			Body: uiGuideBody,
		},
	)
	return out, nil
}
