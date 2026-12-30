// gmindex prepares GM static definitions offline, without a database or listener.
package main

import (
	"context"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"os"
	"os/signal"

	platformpvf "dnf90.local/gateway/internal/platform/pvf"
	"dnf90.local/gateway/internal/services/gmtool"
)

func main() {
	file := flag.String("pvf", "", "approved Script.pvf path")
	hash := flag.String("sha256", "", "full approved PVF SHA256")
	directory := flag.String("directory-index", "", "PVF disk directory file")
	summary := flag.String("item-index", "", "item summary path beside the output indexes")
	flag.Parse()
	if flag.NArg() != 0 || *file == "" || *hash == "" || *directory == "" || *summary == "" {
		flag.Usage()
		os.Exit(2)
	}
	ctx, cancel := signal.NotifyContext(context.Background(), os.Interrupt)
	defer cancel()
	if e := run(ctx, *file, *directory, *hash, *summary); e != nil {
		fmt.Fprintln(os.Stderr, e)
		os.Exit(1)
	}
}

func run(ctx context.Context, file, directory, hash, summary string) error {
	// Existing disk indexes are always validated against the supplied archive.
	// A stale or invalid index is never silently substituted or overwritten.
	if _, err := os.Lstat(directory); errors.Is(err, os.ErrNotExist) {
		if err := platformpvf.BuildDiskIndex(ctx, file, hash, directory); err != nil {
			return fmt.Errorf("build PVF directory: %w", err)
		}
	} else if err != nil {
		return err
	}
	source, e := platformpvf.OpenDisk(file, directory, hash)
	if e != nil {
		return e
	}
	defer source.Close()
	items, e := gmtool.BuildItemDetails(ctx, source, summary, nil)
	if e != nil {
		return fmt.Errorf("build item definitions: %w", e)
	}
	if info, err := os.Stat(summary); err != nil || !info.Mode().IsRegular() || info.Size() == 0 {
		return errors.New("item summary unavailable; prepare a fresh index directory")
	}
	quests, e := gmtool.BuildQuestIndex(ctx, source, summary)
	if e != nil {
		return fmt.Errorf("build quests: %w", e)
	}
	profession, e := gmtool.BuildProfessionIndex(ctx, source, summary)
	if e != nil {
		return fmt.Errorf("build professions: %w", e)
	}
	expert, e := gmtool.BuildExpertJobIndex(ctx, source, summary)
	if e != nil {
		return fmt.Errorf("build expert jobs: %w", e)
	}
	return json.NewEncoder(os.Stdout).Encode(map[string]any{"items": items, "quests": quests, "profession": profession, "expertJob": expert})
}
