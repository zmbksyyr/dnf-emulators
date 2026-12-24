package main

import (
	"encoding/json"
	"fmt"
	"strconv"
	"strings"
)

// These hints describe a read-only model, not permission to change a character.
// Definitions and default outfits always come from the selected local PVF.
func (s *server) localAppearanceProfile(req bridgeRequest) (*appearanceProfile, error) {
	if req.Method != "appearance.preview" && req.Method != "wardrobe.catalog" && req.Method != "wardrobe.resolve" && !(req.Method == "items" && req.Query.Get("category") == "avatar") {
		return nil, nil
	}
	var hints struct {
		Job        string `json:"job"`
		Profession *int   `json:"profession"`
		GrowType   int    `json:"grow_type"`
	}
	if req.Method == "appearance.preview" {
		if err := json.Unmarshal(req.Body, &hints); err != nil {
			return nil, fmt.Errorf("本机预览参数无效：%w", err)
		}
	} else {
		hints.Job = req.Query.Get("preview_job")
		if text := req.Query.Get("preview_profession"); text != "" {
			value, err := strconv.Atoi(text)
			if err != nil {
				return nil, fmt.Errorf("预览职业编号无效")
			}
			hints.Profession = &value
		}
		if text := req.Query.Get("preview_grow_type"); text != "" {
			value, err := strconv.Atoi(text)
			if err != nil {
				return nil, fmt.Errorf("预览转职编号无效")
			}
			hints.GrowType = value
		}
	}
	if s.paths.resources == nil {
		return nil, fmt.Errorf("本机PVF职业目录尚未准备")
	}
	if hints.GrowType < 0 || hints.GrowType > 15 {
		return nil, fmt.Errorf("预览转职编号无效")
	}
	if hints.Profession != nil && (*hints.Profession < 0 || *hints.Profession > 255) {
		return nil, fmt.Errorf("预览职业编号无效")
	}
	job := strings.Trim(strings.ToLower(hints.Job), "[] ")
	for id, profession := range s.paths.resources.professions.Professions {
		if job != "" {
			if strings.Trim(strings.ToLower(profession.Job), "[] ") != job {
				continue
			}
		} else if hints.Profession == nil || int(id) != *hints.Profession {
			continue
		}
		profile, err := profileFromProfession(profession)
		if err != nil {
			return nil, err
		}
		if hints.Profession != nil && int(id) == *hints.Profession {
			profile.GrowType = hints.GrowType
		}
		return &profile, nil
	}
	return nil, fmt.Errorf("本机PVF未找到预览职业，请重新选择职业")
}
