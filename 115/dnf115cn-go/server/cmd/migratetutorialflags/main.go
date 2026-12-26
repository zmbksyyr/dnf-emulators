package main

import (
	"bufio"
	"context"
	"crypto/sha256"
	"dnflocal/internal/characters"
	"encoding/hex"
	"encoding/json"
	"flag"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"sort"
	"time"
)

type wireEvent struct {
	Kind    string `json:"kind"`
	ID      int64  `json:"id"`
	Command uint16 `json:"command"`
	Fixture string `json:"fixture"`
	Time    string `json:"time"`
}

type evidence struct {
	Role       int64  `json:"role"`
	Flag       byte   `json:"flag"`
	Enabled    bool   `json:"enabled"`
	Time       string `json:"time"`
	Fixture    string `json:"fixture"`
	SHA256     string `json:"sha256"`
	RequestHex string `json:"request_hex"`
}

type audit struct {
	CreatedAt          string          `json:"created_at"`
	Database           string          `json:"database"`
	DatabaseSHA        string          `json:"database_sha256_before"`
	Backup             string          `json:"backup"`
	BackupSHA          string          `json:"backup_sha256"`
	Source             string          `json:"pvf_source_sha256"`
	Evidence           []evidence      `json:"evidence"`
	Restored           map[int64][]int `json:"restored_flags_by_role"`
	SkippedAbsentRoles []int64         `json:"skipped_absent_roles"`
}

func hashFile(path string) (string, error) {
	f, err := os.Open(path)
	if err != nil {
		return "", err
	}
	defer f.Close()
	h := sha256.New()
	if _, err = io.Copy(h, f); err != nil {
		return "", err
	}
	return hex.EncodeToString(h.Sum(nil)), nil
}

func copyFile(source, destination string) error {
	if _, err := os.Stat(destination); err == nil {
		sourceHash, sourceErr := hashFile(source)
		destinationHash, destinationErr := hashFile(destination)
		if sourceErr == nil && destinationErr == nil && sourceHash == destinationHash {
			return nil
		}
		return fmt.Errorf("different backup already exists: %s", destination)
	}
	if err := os.MkdirAll(filepath.Dir(destination), 0755); err != nil {
		return err
	}
	in, err := os.Open(source)
	if err != nil {
		return err
	}
	defer in.Close()
	out, err := os.OpenFile(destination, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
	if err != nil {
		return err
	}
	ok := false
	defer func() {
		out.Close()
		if !ok {
			os.Remove(destination)
		}
	}()
	if _, err = io.Copy(out, in); err != nil {
		return err
	}
	if err = out.Sync(); err != nil {
		return err
	}
	if err = out.Close(); err != nil {
		return err
	}
	ok = true
	return nil
}

func main() {
	database := flag.String("database", "../data/characters.sqlite", "character database")
	runtimeRoot := flag.String("runtime", "../runtime", "captured runtime root")
	backup := flag.String("backup", "../data/catalog/before-v58/characters-consistent.sqlite", "immutable pre-migration backup")
	output := flag.String("out", "../data/catalog/tutorial-flags-migration-v58.json", "audit output")
	source := flag.String("source", "", "exact current PVF checksum")
	flag.Parse()
	if len(*source) != 64 {
		panic("exact PVF checksum required")
	}
	dirs, err := filepath.Glob(filepath.Join(*runtimeRoot, "channel-*"))
	if err != nil {
		panic(err)
	}
	sort.Strings(dirs)
	var all []evidence
	for _, dir := range dirs {
		f, openErr := os.Open(filepath.Join(dir, "events.jsonl"))
		if os.IsNotExist(openErr) {
			continue
		}
		if openErr != nil {
			panic(openErr)
		}
		scanner := bufio.NewScanner(f)
		var role int64
		for scanner.Scan() {
			var event wireEvent
			if json.Unmarshal(scanner.Bytes(), &event) != nil {
				continue
			}
			if event.Kind == "character_selected" {
				role = event.ID
				continue
			}
			if event.Kind != "game_request" || event.Command != 143 {
				continue
			}
			if role < 1 {
				panic(fmt.Sprintf("CMD143 without selected role in %s", dir))
			}
			fixture := filepath.Join(dir, event.Fixture+".decrypted")
			body, readErr := os.ReadFile(fixture)
			if readErr != nil {
				panic(readErr)
			}
			guide, enabled, decodeErr := characters.DecodeTutorialFlag(body)
			if decodeErr != nil {
				panic(fmt.Sprintf("%s: %v", fixture, decodeErr))
			}
			hash, hashErr := hashFile(fixture)
			if hashErr != nil {
				panic(hashErr)
			}
			rel, _ := filepath.Rel(filepath.Dir(*output), fixture)
			all = append(all, evidence{role, guide, enabled, event.Time, filepath.ToSlash(rel), hash, hex.EncodeToString(body)})
		}
		if err = scanner.Err(); err != nil {
			f.Close()
			panic(err)
		}
		f.Close()
	}
	if len(all) == 0 {
		panic("no exact CMD143 evidence found")
	}
	databaseHash, err := hashFile(*database)
	if err != nil {
		panic(err)
	}
	backupHash, backupErr := hashFile(*backup)
	if os.IsNotExist(backupErr) {
		if err = copyFile(*database, *backup); err != nil {
			panic(err)
		}
		backupHash, err = hashFile(*backup)
		if err != nil || backupHash != databaseHash {
			panic("consistent backup hash mismatch")
		}
	} else if backupErr != nil {
		panic(backupErr)
	} else {
		// An existing immutable backup makes reruns idempotent. It remains the
		// recorded pre-migration database even after the live DB has changed.
		databaseHash = backupHash
	}
	store, err := characters.Open(*database)
	if err != nil {
		panic(err)
	}
	defer store.Close()
	changes := make(map[int64][]characters.TutorialFlagChange)
	for _, row := range all {
		changes[row.Role] = append(changes[row.Role], characters.TutorialFlagChange{Flag: row.Flag, Enabled: row.Enabled})
	}
	ctx := context.Background()
	roles, err := store.List(ctx)
	if err != nil {
		panic(err)
	}
	exists := make(map[int64]bool)
	for _, role := range roles {
		exists[role.ID] = true
	}
	var skipped []int64
	for role, rows := range changes {
		if !exists[role] {
			skipped = append(skipped, role)
			continue
		}
		if err = store.SetTutorialFlags(ctx, role, *source, rows); err != nil {
			panic(err)
		}
	}
	sort.Slice(skipped, func(i, j int) bool { return skipped[i] < skipped[j] })
	restored := make(map[int64][]int)
	for role := range changes {
		if !exists[role] {
			continue
		}
		flags, loadErr := store.TutorialFlags(ctx, role, *source)
		err = loadErr
		if err != nil {
			panic(err)
		}
		for _, flag := range flags {
			restored[role] = append(restored[role], int(flag))
		}
	}
	report := audit{CreatedAt: time.Now().UTC().Format(time.RFC3339Nano), Database: filepath.ToSlash(*database), DatabaseSHA: databaseHash, Backup: filepath.ToSlash(*backup), BackupSHA: backupHash, Source: *source, Evidence: all, Restored: restored, SkippedAbsentRoles: skipped}
	encoded, err := json.MarshalIndent(report, "", "  ")
	if err != nil {
		panic(err)
	}
	if err = os.WriteFile(*output, append(encoded, '\n'), 0644); err != nil {
		panic(err)
	}
	fmt.Printf("migrated %d exact CMD143 records across %d roles\n", len(all), len(restored))
}
