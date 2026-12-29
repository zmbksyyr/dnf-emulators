package main

import (
	"dnflocal/internal/pvf"
	"encoding/json"
	"flag"
	"fmt"
	"os"
	"path/filepath"
	"strings"
)

func main() {
	source := flag.String("pvf", "../data/Script.inner.pvf", "separate decoded PVF")
	output := flag.String("out", "../data/catalog", "catalog output directory")
	queries := flag.String("paths", "", "comma separated exact archive paths")
	typed := flag.Bool("tokens", false, "retain original script cells and raw bytes for exact path queries")
	flag.Parse()
	a, err := pvf.LoadArchive(pvf.Options{Path: *source, MaxBytes: 2 * 1024 * 1024 * 1024})
	if err != nil {
		panic(err)
	}
	if err = os.MkdirAll(*output, 0755); err != nil {
		panic(err)
	}
	if *queries != "" {
		for _, name := range strings.Split(*queries, ",") {
			text, err := a.ReadText(name)
			if err != nil {
				fmt.Printf("UNAVAILABLE %s: %v\n", name, err)
				continue
			}
			target := filepath.Join(*output, filepath.FromSlash(name)+".txt")
			if err = os.MkdirAll(filepath.Dir(target), 0755); err != nil {
				panic(err)
			}
			if err = os.WriteFile(target, []byte(text), 0644); err != nil {
				panic(err)
			}
			fmt.Printf("DECODED %s %d bytes\n", name, len(text))
			if *typed {
				cells, err := a.Tokens(name)
				if err != nil {
					panic(err)
				}
				b, err := json.MarshalIndent(cells, "", "  ")
				if err != nil {
					panic(err)
				}
				if err = os.WriteFile(target+".tokens.json", b, 0644); err != nil {
					panic(err)
				}
				raw, err := a.ReadRaw(name)
				if err != nil {
					panic(err)
				}
				if err = os.WriteFile(target+".bin", raw, 0644); err != nil {
					panic(err)
				}
			}
		}
		return
	}
	files := a.Files()
	raw, _ := json.MarshalIndent(files, "", "  ")
	if err = os.WriteFile(filepath.Join(*output, "files.json"), raw, 0644); err != nil {
		panic(err)
	}
	sampleCount := 0
	for _, f := range files {
		name := strings.ToLower(f.ArchivePath)
		if (strings.HasPrefix(name, "character/") && strings.HasSuffix(name, ".chr")) || name == "etc/tutorial/tutorialflow.etc" || name == "character/character.lst" {
			text, err := a.ReadText(f.ArchivePath)
			if err != nil {
				panic(fmt.Errorf("read %s: %w", f.ArchivePath, err))
			}
			if len(text) == 0 {
				panic(fmt.Errorf("empty text for %s", f.ArchivePath))
			}
			target := filepath.Join(*output, filepath.FromSlash(f.ArchivePath)+".txt")
			if err = os.MkdirAll(filepath.Dir(target), 0755); err != nil {
				panic(err)
			}
			if err = os.WriteFile(target, []byte(text), 0644); err != nil {
				panic(err)
			}
			sampleCount++
			fmt.Printf("DECODED %s %d bytes\n", f.ArchivePath, len(text))
		}
	}
	report := map[string]any{"archive": a.Snapshot(), "decoded_character_and_tutorial_files": sampleCount, "real_client_character_created": false}
	raw, _ = json.MarshalIndent(report, "", "  ")
	if err = os.WriteFile(filepath.Join(*output, "validation.json"), raw, 0644); err != nil {
		panic(err)
	}
	fmt.Println(string(raw))
}
