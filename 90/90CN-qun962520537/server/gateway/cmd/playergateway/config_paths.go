package main

import (
	"crypto/sha256"
	"encoding/hex"
	"os"
	"path/filepath"
)

// Resolve private files from the directory of gateway.json. An empty attribute
// stays empty so a missing release directory never publishes the working tree.
func resolveGatewayPaths(c *config, base string) {
	resolve := func(name string) string {
		if name == "" || filepath.IsAbs(name) {
			return name
		}
		return filepath.Join(base, name)
	}
	c.ReleaseDir = resolve(c.ReleaseDir)
	c.RegisterBindings = resolve(c.RegisterBindings)
	c.Certificate = resolve(c.Certificate)
	c.Key = resolve(c.Key)
	if c.QQBotListen != "" && c.QQBotToken == "" {
		c.QQBotToken = os.Getenv("MO90_QQ_BOT_TOKEN")
	}
	if h := c.Hub; h != nil {
		h.DataDir = resolve(h.DataDir)
		h.ProfileFile = resolve(h.ProfileFile)
		h.SigningKeyFile = resolve(h.SigningKeyFile)
		if h.AdminTokenSHA256 == "" {
			if token := os.Getenv("MO90_HUB_ADMIN_TOKEN"); len(token) >= 32 {
				sum := sha256.Sum256([]byte(token))
				h.AdminTokenSHA256 = hex.EncodeToString(sum[:])
			}
		}
		if d := h.Baidu; d != nil {
			d.CredentialsFile = resolve(d.CredentialsFile)
			d.ArtifactsFile = resolve(d.ArtifactsFile)
		}
		if d := h.OpenList; d != nil {
			d.TokenFile = resolve(d.TokenFile)
			d.ArtifactsFile = resolve(d.ArtifactsFile)
		}
	}
}
