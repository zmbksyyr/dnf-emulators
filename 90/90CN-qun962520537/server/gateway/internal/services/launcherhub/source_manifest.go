package launcherhub

import (
	"context"
	"errors"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"strings"
)

// A local source uses staged signed manifests. They are private until a GM
// explicitly publishes a compatible candidate. Public clients receive only
// the signed bootstrap and the blobs named by that publication.
func (h *Hub) readSourceManifest(ctx context.Context, source Source, channel string) ([]byte, error) {
	if err := source.validate(); err != nil || (channel != "stable" && channel != "preview") {
		return nil, errors.New("invalid source or channel")
	}
	endpoint := strings.TrimRight(source.Endpoint, "/")
	if endpoint == strings.TrimRight(h.profile.ApiURL, "/") {
		root, err := os.OpenRoot(h.cfg.DataDir)
		if err != nil {
			return nil, errors.New("local source unavailable")
		}
		defer root.Close()
		path := filepath.Join("channels", channel, "manifest.signed.json")
		info, err := root.Lstat(path)
		if err != nil || !info.Mode().IsRegular() || info.Size() < 1 || info.Size() > MaxManifest {
			return nil, errors.New("local signed manifest missing or invalid")
		}
		f, err := root.Open(path)
		if err != nil {
			return nil, errors.New("cannot open local signed manifest")
		}
		defer f.Close()
		raw, err := io.ReadAll(io.LimitReader(f, MaxManifest+1))
		if err != nil || len(raw) > MaxManifest {
			return nil, errors.New("cannot read local signed manifest")
		}
		return raw, nil
	}
	if endpoint == localPlayerOrigin {
		return nil, errors.New("local sources require the same local player profile")
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, endpoint+"/channels/"+channel+"/manifest.signed.json", nil)
	if err != nil {
		return nil, errors.New("invalid source address")
	}
	req.Header.Set("Accept-Encoding", "identity")
	client := h.sourceClient(source)
	defer client.CloseIdleConnections()
	response, err := client.Do(req)
	if err != nil {
		return nil, errors.New("source TLS/connection failed")
	}
	return boundedResponse(response, MaxManifest)
}
