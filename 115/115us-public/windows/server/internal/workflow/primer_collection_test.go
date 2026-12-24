package workflow

import (
	"bytes"
	"context"
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"dfolan/internal/database"
	"dfolan/internal/inventory"
	"encoding/json"
	"path/filepath"
	"strings"
	"sync"
	"testing"
)

func collectionWorkflowFixture(t *testing.T) (*ItemService, database.Character, database.Character, string) {
	t.Helper()
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "primer.sqlite3")
	store, err := database.Open(ctx, database.Config{Driver: database.DriverSQLite, SQLitePath: path, MaxConnections: 4})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(store.Close)
	account, err := store.DevelopmentAccount(ctx, "primer-test")
	if err != nil {
		t.Fatal(err)
	}
	source := pvf.ArchiveSnapshot{Checksum: strings.Repeat("a", 64)}
	state, err := inventory.SaveBag(json.RawMessage(`{"opaque":19}`), inventory.Bag{Version: "ordinary-bag-v1", Gold: 20, Items: []inventory.BagItem{{Slot: 121, Template: 3037, Amount: 20}}})
	if err != nil {
		t.Fatal(err)
	}
	state, err = inventory.SavePrimerCollection(state, inventory.PrimerCollection{Version: 1, Counts: map[uint32]uint32{501: 70, 502: 0}})
	if err != nil {
		t.Fatal(err)
	}
	first, err := store.CreateCharacter(ctx, database.Character{AccountID: account, Name: "primer-one", Request: []byte{1}, ConfigVersion: source.SaveIdentity(), State: state}, 2)
	if err != nil {
		t.Fatal(err)
	}
	second, err := store.CreateCharacter(ctx, database.Character{AccountID: account, Name: "primer-two", Request: []byte{2}, ConfigVersion: source.SaveIdentity(), State: state}, 2)
	if err != nil {
		t.Fatal(err)
	}
	rules := &catalog.PrimerCollectionRules{Source: source, Maximum: 100, ExchangeTake: 7, ExchangeGive: 3, Groups: []catalog.PrimerCollectionGroup{{Piece: 501}, {Piece: 502}}, ExchangeOptions: []catalog.TransformPaymentOption{{Number: 1, Gold: 2, Items: []catalog.TransformMaterial{{Template: 3037, Count: 3}}}}}
	return &ItemService{Store: store, Items: &inventory.ItemService{Catalog: catalog.LootCatalog{Source: source}, PrimerCollection: rules}}, first, second, path
}

func collectionReload(t *testing.T, store *database.Store, role database.Character) database.Character {
	t.Helper()
	roles, err := store.Characters(context.Background(), role.AccountID)
	if err != nil {
		t.Fatal(err)
	}
	for _, saved := range roles {
		if saved.ID == role.ID {
			return saved
		}
	}
	t.Fatal("missing role")
	return role
}

func TestPrimerCollectionTransactionReplayPersistenceAndOwnership(t *testing.T) {
	s, first, second, path := collectionWorkflowFixture(t)
	ctx := context.Background()
	action := inventory.PrimerCollectionAction{From: 501, To: 502, Batches: 2, Option: 1}
	saved, applied, err := s.PrimerCollection(ctx, first, action)
	if err != nil || !applied {
		t.Fatalf("apply %v %v", applied, err)
	}
	bag, _ := inventory.ReadBag(saved.State)
	c, _ := inventory.ReadPrimerCollection(saved.State)
	if bag.Gold != 16 || bag.Items[0].Amount != 14 || c.Counts[501] != 56 || c.Counts[502] != 6 {
		t.Fatalf("bad transaction: %+v %+v", bag, c)
	}
	replayed, applied, err := s.PrimerCollection(ctx, first, action)
	if err != nil || applied || !bytes.Equal(replayed.State, saved.State) {
		t.Fatalf("replay charged twice: %v %v", applied, err)
	}
	// The same action on another character must not collide in account events.
	if _, applied, err = s.PrimerCollection(ctx, second, action); err != nil || !applied {
		t.Fatalf("other character blocked: %v %v", applied, err)
	}
	// Repeated intentional requests from the new state remain legal.
	saved, applied, err = s.PrimerCollection(ctx, saved, action)
	if err != nil || !applied {
		t.Fatalf("legitimate repeat refused: %v %v", applied, err)
	}
	reopened, err := database.Open(ctx, database.Config{Driver: database.DriverSQLite, SQLitePath: path})
	if err != nil {
		t.Fatal(err)
	}
	defer reopened.Close()
	if reloaded := collectionReload(t, reopened, first); !bytes.Equal(reloaded.State, saved.State) {
		t.Fatal("collection not persisted")
	}
	other, err := s.Store.DevelopmentAccount(ctx, "primer-other-account")
	if err != nil {
		t.Fatal(err)
	}
	forged := saved
	forged.AccountID = other
	if _, _, err := s.PrimerCollection(ctx, forged, action); err == nil {
		t.Fatal("foreign character accepted")
	}
}

func TestPrimerCollectionTransactionFailureAndConcurrentReplay(t *testing.T) {
	s, role, _, _ := collectionWorkflowFixture(t)
	ctx := context.Background()
	before := collectionReload(t, s.Store, role)
	action := inventory.PrimerCollectionAction{From: 501, To: 502, Batches: 8, Option: 1} // 24 materials > 20
	if _, _, err := s.PrimerCollection(ctx, role, action); err == nil {
		t.Fatal("unfunded exchange succeeded")
	}
	if after := collectionReload(t, s.Store, role); !bytes.Equal(before.State, after.State) {
		t.Fatal("failure partly committed")
	}
	action.Batches = 2
	var wg sync.WaitGroup
	results := make(chan bool, 2)
	errors := make(chan error, 2)
	for i := 0; i < 2; i++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			_, applied, err := s.PrimerCollection(ctx, role, action)
			results <- applied
			errors <- err
		}()
	}
	wg.Wait()
	close(results)
	close(errors)
	count := 0
	for applied := range results {
		if applied {
			count++
		}
	}
	for err := range errors {
		if err != nil {
			t.Fatal(err)
		}
	}
	if count != 1 {
		t.Fatalf("concurrent operation applied %d times", count)
	}
	after := collectionReload(t, s.Store, role)
	c, _ := inventory.ReadPrimerCollection(after.State)
	if c.Counts[501] != 56 || c.Sequence != 1 {
		t.Fatalf("duplicate spend %+v", c)
	}
}
