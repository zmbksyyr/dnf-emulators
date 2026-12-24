package main

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func writeItemNameFixture(t *testing.T, dir string, translations avatarNameTranslations) {
	t.Helper()
	catalog := itemNameCatalog{Version: 1, Items: map[string]itemNameEntry{
		"10303351": {Name: "새로운 아이템", Original: "새로운 아이템", Source: "原始名称待补译", Path: "stackable/example.stk", Reference: "<13::name_10303351>", StackLimit: 99},
		"2":        {Name: "회복약", Original: "회복약", Source: "原始名称待补译"},
		"3":        {Name: "Event Token", Original: "Event Token", Source: "原始名称待补译"},
	}}
	catalog.Source.Checksum = "fixture-client"
	for name, value := range map[string]any{"item.names.source.json": catalog, "item.names.zh.json": translations} {
		data, err := json.Marshal(value)
		if err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(filepath.Join(dir, name), data, 0600); err != nil {
			t.Fatal(err)
		}
	}
}

func TestLoadItemNamesMissingTranslationKeepsOriginal(t *testing.T) {
	dir := t.TempDir()
	writeItemNameFixture(t, dir, avatarNameTranslations{Version: 1, CatalogSourceChecksum: "fixture-client", Items: map[string]avatarNameTranslation{
		"회복약": {Name: "恢复药", Source: "已校对补译"},
	}})
	items, err := loadItemNames(dir)
	if err != nil {
		t.Fatalf("one missing display translation must not prevent loading the GM item index: %v", err)
	}
	missing := items["10303351"]
	if missing.Name != "새로운 아이템" || missing.Original != "새로운 아이템" || !strings.Contains(missing.Source, "待补译") {
		t.Fatalf("missing translation lost its original name or status: %+v", missing)
	}
	if missing.Path != "stackable/example.stk" || missing.Reference != "<13::name_10303351>" || missing.StackLimit != 99 {
		t.Fatalf("display fallback changed item metadata: %+v", missing)
	}
	if items["2"].Name != "恢复药" || items["2"].Source != "已校对补译" || items["2"].Original != "회복약" {
		t.Fatalf("existing translation changed: %+v", items["2"])
	}
	if items["3"].Name != "Event Token" || strings.Contains(items["3"].Source, "待补译") {
		t.Fatalf("Latin name incorrectly marked untranslated: %+v", items["3"])
	}
}

func TestLoadItemNamesStillRejectsInvalidTranslationData(t *testing.T) {
	for _, tc := range []struct {
		name        string
		version     int
		checksum    string
		translation string
	}{
		{"different resource", 1, "other-client", "新物品"},
		{"unsupported version", 2, "fixture-client", "新物品"},
		{"blank translation", 1, "fixture-client", " "},
		{"unfinished dictionary entry", 1, "fixture-client", "새로운 아이템"},
	} {
		t.Run(tc.name, func(t *testing.T) {
			dir := t.TempDir()
			writeItemNameFixture(t, dir, avatarNameTranslations{Version: tc.version, CatalogSourceChecksum: tc.checksum, Items: map[string]avatarNameTranslation{
				"새로운 아이템": {Name: tc.translation, Source: "dictionary"},
				"회복약":     {Name: "恢复药", Source: "dictionary"},
			}})
			if _, err := loadItemNames(dir); err == nil {
				t.Fatal("invalid translation data was accepted")
			}
		})
	}
}
