//go:build windows

package dllbridge

import (
	"bytes"
	"crypto/sha256"
	"debug/pe"
	"dfolauncher/gm/internal/dllconfig"
	"dfolauncher/gm/internal/gmrules"
	"embed"
	"encoding/hex"
	"fmt"
	"os"
	"path/filepath"
)

//go:embed all:assets
var assets embed.FS

type manifest struct {
	Version string            `json:"version"`
	Files   map[string]string `json:"files"`
}

func hash(b []byte) string { h := sha256.Sum256(b); return hex.EncodeToString(h[:]) }
func sameFile(path string, b []byte) bool {
	old, err := os.ReadFile(path)
	return err == nil && bytes.Equal(old, b)
}

func verifyDLL(b []byte) error {
	p, err := pe.NewFile(bytes.NewReader(b))
	if err != nil {
		return err
	}
	defer p.Close()
	if p.Machine != pe.IMAGE_FILE_MACHINE_AMD64 || p.Characteristics&pe.IMAGE_FILE_DLL == 0 {
		return fmt.Errorf("补丁必须为x64 DLL")
	}
	return nil
}

// Install refuses to replace an unrelated proxy or patch. Only our recorded hashes
// or byte-identical embedded assets may be updated. DFO.exe is never changed.
func Install(client string, c dllconfig.Config, catalog gmrules.Catalog) error {
	m := manifest{Version: dllconfig.Version, Files: map[string]string{}}
	dir := dllconfig.Dir(client)
	var previous manifest
	_ = dllconfig.Read(filepath.Join(dir, "manifest.json"), &previous)
	files := map[string][]byte{}
	for _, name := range []string{"dinput8.dll", dllconfig.DLLName} {
		b, err := assets.ReadFile("assets/" + name)
		if err != nil {
			return fmt.Errorf("缺少内置DLL，请先执行DLL构建：%w", err)
		}
		if err := verifyDLL(b); err != nil {
			return err
		}
		target := filepath.Join(dir, name)
		if name == "dinput8.dll" {
			target = filepath.Join(client, name)
		}
		old, err := os.ReadFile(target)
		if err != nil && !os.IsNotExist(err) {
			return err
		}
		if err == nil && !bytes.Equal(old, b) && (previous.Files[name] == "" || hash(old) != previous.Files[name]) {
			return fmt.Errorf("已有其他补丁 %s；为避免覆盖原有功能，未安装", target)
		}
		files[target] = b
		m.Files[name] = hash(b)
	}
	if err := os.MkdirAll(dir, 0755); err != nil {
		return err
	}
	// Keep this catalog compact; the DLL never parses the 294 MB original index.
	compact := gmrules.Catalog{Version: catalog.Version}
	for _, d := range catalog.Dungeons {
		compact.Dungeons = append(compact.Dungeons, gmrules.CatalogDungeon{ID: d.ID, MinLevel: d.MinLevel, MinLevelKnown: d.MinLevelKnown})
	}
	if err := dllconfig.Write(c.CatalogPath, compact); err != nil {
		return err
	}
	// Place the worker before the proxy, so next startup cannot see a missing worker.
	for _, name := range []string{dllconfig.DLLName, "dinput8.dll"} {
		target := filepath.Join(dir, name)
		if name == "dinput8.dll" {
			target = filepath.Join(client, name)
		}
		if !sameFile(target, files[target]) {
			if err := os.WriteFile(target, files[target], 0644); err != nil {
				return fmt.Errorf("安装%s失败（已加载的DLL需重启游戏后更新）：%w", name, err)
			}
		}
	}
	if err := dllconfig.Write(filepath.Join(dir, "manifest.json"), m); err != nil {
		return err
	}
	return dllconfig.Write(dllconfig.ConfigPath(client), c)
}

func VerifyInstalled(client string) (bool, error) {
	for _, name := range []string{"dinput8.dll", dllconfig.DLLName} {
		want, err := assets.ReadFile("assets/" + name)
		if err != nil {
			return false, err
		}
		path := filepath.Join(dllconfig.Dir(client), name)
		if name == "dinput8.dll" {
			path = filepath.Join(client, name)
		}
		if !sameFile(path, want) {
			return false, nil
		}
	}
	return true, nil
}

// Remove is only allowed after the game exits, and never deletes unknown files.
func Remove(client string) error {
	var m manifest
	dir := dllconfig.Dir(client)
	if err := dllconfig.Read(filepath.Join(dir, "manifest.json"), &m); err != nil {
		return err
	}
	for _, name := range []string{"dinput8.dll", dllconfig.DLLName} {
		p := filepath.Join(dir, name)
		if name == "dinput8.dll" {
			p = filepath.Join(client, name)
		}
		b, err := os.ReadFile(p)
		if os.IsNotExist(err) {
			continue
		}
		if err != nil {
			return err
		}
		if m.Files[name] == "" || hash(b) != m.Files[name] {
			return fmt.Errorf("文件已变更，未删除：%s", p)
		}
	}
	for _, name := range []string{"dinput8.dll", dllconfig.DLLName} {
		p := filepath.Join(dir, name)
		if name == "dinput8.dll" {
			p = filepath.Join(client, name)
		}
		if err := os.Remove(p); err != nil && !os.IsNotExist(err) {
			return err
		}
	}
	return nil
}
