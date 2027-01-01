package adminapi

import "encoding/json"

const (
	ActionHotRead = "read_hot_config"
	ActionHotSave = "save_hot_config"
)

// HotSettings carries one isolated document, never the full GM file.
type HotSettings struct {
	Revision string          `json:"revision"`
	Config   json.RawMessage `json:"config"`
}
