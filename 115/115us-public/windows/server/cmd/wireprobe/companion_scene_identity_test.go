package main

import (
	"context"
	"dfolan/internal/adventureelite"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"fmt"
	"testing"

	"github.com/stretchr/testify/require"
)

func TestCompanionSceneIdentityKeepsTagIDsDistinctAcrossReconnects(t *testing.T) {
	owner := database.Character{ID: 3, AccountID: 7, WireID: 2}
	for _, actor := range []uint16{1, 2, 3, 4, 5, 30000} {
		t.Run(fmt.Sprint(actor), func(t *testing.T) {
			seen := map[uint16]bool{actor: true}
			var snapshots []protocol.TagCharacter
			for i, roster := range []uint16{3, 4, 5} {
				original := database.Character{ID: int64(41 + i), AccountID: 7, WireID: roster, Name: fmt.Sprint("Companion", i)}
				projected, err := companionSceneRole(owner, original, actor)
				require.NoError(t, err)
				require.False(t, seen[projected.WireID], "owner and all companions need distinct tag IDs")
				seen[projected.WireID] = true
				require.Equal(t, roster, original.WireID)
				require.Equal(t, original.ID, projected.ID)
				require.Equal(t, original.AccountID, projected.AccountID)
				repeated, err := companionSceneRole(owner, original, actor)
				require.NoError(t, err)
				require.Equal(t, projected, repeated)
				snapshots = append(snapshots, protocol.TagCharacter{WireID: projected.WireID, Name: original.Name, Level: 115})
			}
			_, err := protocol.AdventureEliteCharacterInfo(actor, []byte{2, 3, 4}, snapshots)
			require.NoError(t, err)
			_, err = protocol.TagCharacterInfo(actor, snapshots)
			require.NoError(t, err, "mine tag container has the same identity contract")
		})
	}
}

func TestCompanionSceneIdentityRejectsUnownedOrInvalidRoster(t *testing.T) {
	owner := database.Character{ID: 3, AccountID: 7, WireID: 2}
	for _, other := range []database.Character{
		{ID: 41, AccountID: 8, WireID: 3},
		{ID: 3, AccountID: 7, WireID: 3},
		{ID: 41, AccountID: 7, WireID: 2},
		{ID: 41, AccountID: 7, WireID: 0},
		{ID: 41, AccountID: 7, WireID: 65535},
	} {
		_, err := companionSceneRole(owner, other, 3)
		require.Error(t, err)
	}
}

func TestEliteSnapshotAfterReconnectDoesNotCollideWithRoster(t *testing.T) {
	t.Setenv(adventureelite.EnvKey, "1")
	w, companion, slot := eliteEligibilityWorld(t, 100, 2, false)
	ctx := context.Background()
	ownerRoster := w.role.WireID
	request := eliteEligibilityRequest(t, slot, 19)
	_, err := w.setAdventureElite(ctx, request, request, "reconnect-identity")
	require.NoError(t, err)
	for _, actor := range []uint16{ownerRoster, companion.WireID, 30000, companion.WireID} {
		w.role.WireID = actor
		packets, err := w.adventureEliteSnapshotPackets(ctx, 2)
		require.NoError(t, err)
		snapshot, err := w.characters.TagCharacterSnapshot(companion)
		require.NoError(t, err)
		if actor == companion.WireID {
			snapshot.WireID = ownerRoster
		}
		want, err := protocol.AdventureEliteCharacterInfo(actor, []byte{byte(slot)}, []protocol.TagCharacter{snapshot})
		require.NoError(t, err)
		found := false
		for _, packet := range packets {
			if packet.ID == 1382 {
				found = true
				require.Equal(t, want, packet.Payload)
			}
		}
		require.True(t, found)
		rows, err := w.store.Characters(ctx, w.account)
		require.NoError(t, err)
		for _, row := range rows {
			if row.ID == w.role.ID {
				require.Equal(t, ownerRoster, row.WireID)
			}
			if row.ID == companion.ID {
				require.Equal(t, companion.WireID, row.WireID)
				require.Equal(t, companion.State, row.State)
			}
		}
	}
}
