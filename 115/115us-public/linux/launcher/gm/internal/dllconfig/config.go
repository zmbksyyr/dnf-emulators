// Package dllconfig defines the file protocol shared by the editor and DLL.
package dllconfig

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"time"
)

const (
	Version    = "0.3.0"
	DLLName    = "115us-difficulty.dll"
	Directory  = ".115us-gmtool"
	ConfigName = "difficulty.json"
)

type Config struct {
	Schema      int    `json:"schema"`
	Enabled     bool   `json:"enabled"`
	Root        string `json:"root"`
	RulesPath   string `json:"rulesPath"`
	CatalogPath string `json:"catalogPath"`
	Revision    string `json:"revision"`
}

func Dir(client string) string        { return filepath.Join(client, Directory) }
func ConfigPath(client string) string { return filepath.Join(Dir(client), ConfigName) }
func StatusPath(client string, pid uint32) string {
	return filepath.Join(Dir(client), fmt.Sprintf("status-%d.json", pid))
}

func Read(path string, out any) error {
	f, err := os.Open(path)
	if err != nil {
		return err
	}
	defer f.Close()
	i, err := f.Stat()
	if err != nil {
		return err
	}
	if i.Size() > 4<<20 {
		return fmt.Errorf("DLL配置文件过大")
	}
	return json.NewDecoder(f).Decode(out)
}

func ReadConfig(path string) (Config, error) {
	var c Config
	err := Read(path, &c)
	if err != nil {
		return c, err
	}
	if c.Schema != 1 || !filepath.IsAbs(c.Root) || !filepath.IsAbs(c.RulesPath) || !filepath.IsAbs(c.CatalogPath) || c.Revision == "" {
		return c, fmt.Errorf("DLL配置版本或路径无效")
	}
	return c, nil
}

// Write replaces the complete document atomically; readers never see partial JSON.
func Write(path string, v any) error {
	b, err := json.MarshalIndent(v, "", "  ")
	if err != nil {
		return err
	}
	if err = os.MkdirAll(filepath.Dir(path), 0755); err != nil {
		return err
	}
	f, err := os.CreateTemp(filepath.Dir(path), ".dll-write-*")
	if err != nil {
		return err
	}
	defer os.Remove(f.Name())
	if _, err = f.Write(b); err == nil {
		err = f.Sync()
	}
	closeErr := f.Close()
	if err != nil {
		return err
	}
	if closeErr != nil {
		return closeErr
	}
	return os.Rename(f.Name(), path)
}

func (c *Config) Stamp() { c.Revision = fmt.Sprintf("%d", time.Now().UnixNano()) }
