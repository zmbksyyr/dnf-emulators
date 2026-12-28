// [115US-NEW:gmlocal] 二开新增（上游基线无此文件）
package main

// 应用配置持久化（exe 同目录 gmlocal.json）。

import (
	"encoding/base64"
	"encoding/json"
	"errors"
	"golang.org/x/sys/windows"
	"os"
	"path/filepath"
	"unsafe"
)

var (
	errClientDirEmpty   = errors.New("请先选择客户端目录")
	errClientDirMissing = errors.New("目录缺少 Script.pvf / DFO.exe / sk.dat，请选择正确的 DFO 客户端根目录")
)

type appConfig struct {
	ServerAddr        string `json:"server_addr"`
	Port              string `json:"port"`
	Username          string `json:"username"`
	RememberPassword  bool   `json:"remember_password"`
	Password          string `json:"password,omitempty"`
	ProtectedPassword string `json:"password_protected,omitempty"`
	ClientDir         string `json:"client_dir"`
}

const configFileName = "gmlocal.json"

func loadConfig(appDir string) *appConfig {
	cfg := &appConfig{
		Port:     "5051",
		Username: "admin",
	}
	b, err := os.ReadFile(filepath.Join(appDir, configFileName))
	if err != nil {
		return cfg
	}
	var saved appConfig
	if err := json.Unmarshal(b, &saved); err != nil {
		return cfg
	}
	if saved.ServerAddr != "" {
		cfg.ServerAddr = saved.ServerAddr
	}
	if saved.Port != "" {
		cfg.Port = saved.Port
	}
	if saved.Username != "" {
		cfg.Username = saved.Username
	}
	cfg.RememberPassword = saved.RememberPassword
	if saved.RememberPassword {
		cfg.Password = saved.Password
		if saved.ProtectedPassword != "" {
			if plain, err := protectPassword(saved.ProtectedPassword, false); err == nil {
				cfg.Password = plain
			}
		}
	}
	cfg.ClientDir = saved.ClientDir
	return cfg
}

func (c *appConfig) save(appDir string) error {
	saved := *c
	saved.Password = ""
	saved.ProtectedPassword = ""
	if c.RememberPassword && c.Password != "" {
		protected, err := protectPassword(c.Password, true)
		if err != nil {
			return err
		}
		saved.ProtectedPassword = protected
	}
	b, err := json.MarshalIndent(saved, "", "  ")
	if err != nil {
		return err
	}
	path := filepath.Join(appDir, configFileName)
	if err := os.WriteFile(path+".tmp", b, 0600); err != nil {
		return err
	}
	return os.Rename(path+".tmp", path)
}

// Windows DPAPI binds the remembered secret to the current Windows user.
func protectPassword(value string, encrypt bool) (string, error) {
	data := []byte(value)
	if !encrypt {
		var err error
		data, err = base64.StdEncoding.DecodeString(value)
		if err != nil {
			return "", err
		}
	}
	if len(data) == 0 {
		return "", nil
	}
	in := windows.DataBlob{Size: uint32(len(data)), Data: &data[0]}
	var out windows.DataBlob
	var err error
	if encrypt {
		err = windows.CryptProtectData(&in, nil, nil, 0, nil, windows.CRYPTPROTECT_UI_FORBIDDEN, &out)
	} else {
		err = windows.CryptUnprotectData(&in, nil, nil, 0, nil, windows.CRYPTPROTECT_UI_FORBIDDEN, &out)
	}
	if err != nil {
		return "", err
	}
	defer windows.LocalFree(windows.Handle(uintptr(unsafe.Pointer(out.Data))))
	result := unsafe.Slice(out.Data, int(out.Size))
	if encrypt {
		return base64.StdEncoding.EncodeToString(result), nil
	}
	return string(result), nil
}

// validateClientDir 校验客户端目录是否包含必需文件。
func validateClientDir(dir string) error {
	if dir == "" {
		return errClientDirEmpty
	}
	for _, name := range []string{"Script.pvf", "DFO.exe", "sk.dat"} {
		if _, err := os.Stat(filepath.Join(dir, name)); err != nil {
			return errClientDirMissing
		}
	}
	return nil
}
