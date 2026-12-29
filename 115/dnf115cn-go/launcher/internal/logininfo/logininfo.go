package logininfo

import (
	"bytes"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strings"
	"unicode/utf8"

	"dnflocal-launcher/internal/config"
)

const DLLName = "glauncher_sdk.dll"

type Info struct {
	Mode            string
	JSONPath        string
	CompactBytes    int
	BufferBytes     int
	MaxBytes        int
	JSONSHA256      string
	DLLPath         string
	DLLSize         int64
	DLLSHA256       string
	ProxyActive     bool
	JSONObjectKeys  int
	CompactJSON     string
	Account         string
	AccountInjected bool
}

// Prepare validates the login-info JSON payload and the DLL delivery route.
// Route A (passthrough) never touches the DLL; it only verifies that the
// original glauncher_sdk.dll is present beside the client executable.
// Route B (proxy-dll) verifies that the configured proxy DLL is already
// deployed into client.dir with matching SHA-256; it never writes to the
// client directory itself.
func Prepare(cfg *config.Config) (*Info, error) {
	return PrepareWithAccount(cfg, "")
}

// PrepareWithAccount behaves like Prepare and, when account is non-empty,
// adds an "account" field to the login-info JSON handed to the client through
// the proxy DLL. The password is never accepted or stored here. The local
// server currently ignores this field; it is delivered on a best-effort basis
// and always recorded in events without the password.
func PrepareWithAccount(cfg *config.Config, account string) (*Info, error) {
	account = strings.TrimSpace(account)
	if strings.ContainsRune(account, 0) {
		return nil, errors.New("login account contains NUL byte")
	}
	raw, err := os.ReadFile(cfg.LoginInfo.JSONFile)
	if err != nil {
		return nil, fmt.Errorf("read loginInfo.jsonFile %s: %w", cfg.LoginInfo.JSONFile, err)
	}
	raw = bytes.TrimPrefix(raw, []byte{0xEF, 0xBB, 0xBF})
	if !utf8.Valid(raw) {
		return nil, fmt.Errorf("login-info JSON is not valid UTF-8: %s", cfg.LoginInfo.JSONFile)
	}

	dec := json.NewDecoder(bytes.NewReader(raw))
	dec.UseNumber()
	var value any
	if err := dec.Decode(&value); err != nil {
		return nil, fmt.Errorf("parse login-info JSON: %w", err)
	}
	var extra any
	if err := dec.Decode(&extra); !errors.Is(err, io.EOF) {
		if err == nil {
			return nil, errors.New("login-info JSON has trailing data")
		}
		return nil, fmt.Errorf("parse login-info JSON trailing data: %w", err)
	}
	obj, ok := value.(map[string]any)
	if !ok || obj == nil {
		return nil, errors.New("login-info JSON must be an object")
	}

	var compactBytes []byte
	accountInjected := false
	if account != "" {
		obj["account"] = account
		marshaled, err := json.Marshal(obj)
		if err != nil {
			return nil, fmt.Errorf("encode login-info JSON with account: %w", err)
		}
		compactBytes = marshaled
		accountInjected = true
	} else {
		var compact bytes.Buffer
		if err := json.Compact(&compact, raw); err != nil {
			return nil, fmt.Errorf("compact login-info JSON: %w", err)
		}
		compactBytes = compact.Bytes()
	}
	bufferBytes := len(compactBytes) + 1 // trailing NUL for int(char* buf)
	if len(compactBytes) == 0 || bufferBytes > cfg.LoginInfo.MaxBytes {
		return nil, fmt.Errorf("login-info JSON size %d bytes (+NUL=%d) exceeds maxBytes %d", len(compactBytes), bufferBytes, cfg.LoginInfo.MaxBytes)
	}
	if bytes.IndexByte(compactBytes, 0) >= 0 {
		return nil, errors.New("login-info JSON contains a NUL byte")
	}
	sum := sha256.Sum256(compactBytes)

	info := &Info{
		Mode:            cfg.LoginInfo.Mode,
		JSONPath:        cfg.LoginInfo.JSONFile,
		CompactBytes:    len(compactBytes),
		BufferBytes:     bufferBytes,
		MaxBytes:        cfg.LoginInfo.MaxBytes,
		JSONSHA256:      hex.EncodeToString(sum[:]),
		JSONObjectKeys:  len(obj),
		CompactJSON:     string(compactBytes),
		Account:         account,
		AccountInjected: accountInjected,
	}

	dllPath := filepath.Join(cfg.Client.Dir, DLLName)
	dllStat, err := os.Stat(dllPath)
	if err != nil {
		return nil, fmt.Errorf("client.dir has no %s for route %s: %w", DLLName, cfg.LoginInfo.Mode, err)
	}
	if dllStat.IsDir() {
		return nil, fmt.Errorf("%s is a directory: %s", DLLName, dllPath)
	}
	dllSHA, err := fileSHA256(dllPath)
	if err != nil {
		return nil, fmt.Errorf("hash %s: %w", dllPath, err)
	}
	info.DLLPath = dllPath
	info.DLLSize = dllStat.Size()
	info.DLLSHA256 = dllSHA

	switch cfg.LoginInfo.Mode {
	case config.LoginModePassthrough:
		info.ProxyActive = false
	case config.LoginModeProxyDLL:
		proxyPath := cfg.LoginInfo.ProxyDLL
		if strings.TrimSpace(proxyPath) == "" {
			return nil, errors.New("loginInfo.proxyDll is empty")
		}
		proxyStat, err := os.Stat(proxyPath)
		if err != nil {
			return nil, fmt.Errorf("proxy DLL %s: %w", proxyPath, err)
		}
		if proxyStat.IsDir() {
			return nil, fmt.Errorf("proxy DLL is a directory: %s", proxyPath)
		}
		proxySHA, err := fileSHA256(proxyPath)
		if err != nil {
			return nil, fmt.Errorf("hash proxy DLL %s: %w", proxyPath, err)
		}
		if !strings.EqualFold(proxySHA, dllSHA) {
			return nil, fmt.Errorf("client.dir\\%s (sha256=%s) is not the configured proxy DLL (%s, sha256=%s); deploy the proxy into a working copy, never into the read-only F: client", DLLName, dllSHA, proxyPath, proxySHA)
		}
		info.ProxyActive = true
	}
	return info, nil
}

func fileSHA256(path string) (string, error) {
	f, err := os.Open(path)
	if err != nil {
		return "", err
	}
	defer f.Close()
	h := sha256.New()
	if _, err := io.Copy(h, f); err != nil {
		return "", err
	}
	return hex.EncodeToString(h.Sum(nil)), nil
}
