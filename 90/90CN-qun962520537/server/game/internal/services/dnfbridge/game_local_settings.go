package dnfbridge

import (
	"os"
	"strings"
)

const gmGmConfigPathEnv = "DNFBRIDGE_GM_CONFIG_PATH"
const gmGmConfigDefault = "configs/gm-config.json"

func gmGmConfigPath() string {
	if value := strings.TrimSpace(envString(gmGmConfigPathEnv, "")); value != "" {
		return value
	}
	return gmGmConfigDefault
}

// gmReadFirstAvailable 依次尝试多个候选路径，返回第一个能读到的内容。
func gmReadFirstAvailable(paths ...string) ([]byte, string, error) {
	var lastErr error
	for _, path := range paths {
		path = strings.TrimSpace(path)
		if path == "" {
			continue
		}
		data, err := os.ReadFile(path)
		if err == nil {
			return data, path, nil
		}
		lastErr = err
	}
	if lastErr == nil {
		lastErr = os.ErrNotExist
	}
	return nil, "", lastErr
}
