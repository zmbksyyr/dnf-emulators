package dnfbridge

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
	"strconv"
	"sync"
	"time"

	"longheng.io/server/internal/modules/dnf/adminapi"
)

// The game service is the single writer. Operate on one section at a time so
// editing drop rates doesn't overwrite a raid change or the assist allowlist.
var gmHotWriteMu sync.Mutex

// Keep just the most recent acknowledgement per section. If a response was
// lost, the same request can be retried without increasing the version. A
// subsequent save or a restart still has the revision check as a backstop.
var gmHotAcknowledged = map[string]gmHotReceipt{}

type gmHotReceipt struct {
	key     string
	request [32]byte
	saved   string
}

const gmHotFileLimit = 2 << 20
const gmRaidSection = "raidConfig"

func decodeGMSection(raw json.RawMessage, v any) error {
	raw = bytes.TrimSpace(raw)
	if len(raw) == 0 || raw[0] != '{' {
		return errors.New("配置必须是 JSON 对象")
	}
	d := json.NewDecoder(bytes.NewReader(raw))
	d.DisallowUnknownFields()
	if d.Decode(v) != nil || d.Decode(new(any)) != io.EOF {
		return errors.New("配置字段或类型有误")
	}
	return nil
}

func readGMSections() (map[string]json.RawMessage, error) {
	file, err := os.Open(gmGmConfigPath())
	if err != nil {
		return nil, err
	}
	defer file.Close()
	data, err := io.ReadAll(io.LimitReader(file, gmHotFileLimit+1))
	if err != nil || len(data) > gmHotFileLimit {
		return nil, errors.New("无法读取游戏热更新配置")
	}
	var sections map[string]json.RawMessage
	if json.Unmarshal(data, &sections) != nil || sections == nil {
		return nil, errors.New("游戏配置不是有效的对象")
	}
	return sections, nil
}

func saveGMSections(sections map[string]json.RawMessage) error {
	path := gmGmConfigPath()
	info, err := os.Lstat(path)
	if err != nil || !info.Mode().IsRegular() {
		return errors.New("需要独立的游戏配置文件")
	}
	data, err := json.MarshalIndent(sections, "", "  ")
	if err != nil || len(data)+1 > gmHotFileLimit {
		return errors.New("游戏配置过大")
	}
	f, err := os.CreateTemp(filepath.Dir(path), ".gm-config-*.tmp")
	if err != nil {
		return err
	}
	defer os.Remove(f.Name())
	if _, err = f.Write(append(data, '\n')); err == nil {
		err = f.Sync()
	}
	if e := f.Close(); err == nil {
		err = e
	}
	if err != nil {
		return err
	}
	return os.Rename(f.Name(), path)
}

func gmHotSnapshot(section string, value any) *adminapi.HotSettings {
	// The typed documents only contain JSON scalars, slices and maps.
	payload, err := json.Marshal(value)
	if err != nil {
		return nil
	}
	sum := sha256.Sum256(append([]byte(section+"\x00"), payload...))
	return &adminapi.HotSettings{Revision: hex.EncodeToString(sum[:]), Config: payload}
}

func (s *Service) serveHotSettings(req adminapi.Request, out *adminapi.Response) {
	fail := func(code, message string) { out.OK = false; out.ErrorCode = code; out.Error = message }
	unavailable := func() { fail("hot_config_unavailable", "游戏配置不可用") }
	if req.HotSection != abyssDropConfigKey && req.HotSection != gmRaidSection {
		unavailable()
		return
	}
	gmHotWriteMu.Lock()
	defer gmHotWriteMu.Unlock()
	doc, err := readGMSections()
	if err != nil {
		unavailable()
		return
	}
	abyss := defaultGMAbyss()
	raids := defaultGMRaids()
	var model any = &abyss
	if req.HotSection == gmRaidSection {
		model = &raids
	}
	if raw, ok := doc[req.HotSection]; ok {
		if decodeGMSection(raw, model) != nil {
			unavailable()
			return
		}
	}
	current := gmHotSnapshot(req.HotSection, model)
	if current == nil {
		unavailable()
		return
	}
	if req.Action == adminapi.ActionHotRead {
		out.Hot = current
		return
	}
	if req.Hot == nil || len(req.HotMutation) < 16 || len(req.HotMutation) > 128 {
		fail("invalid_hot_config", "缺少配置或保存编号")
		return
	}
	request := sha256.Sum256(append([]byte(req.Hot.Revision+"\x00"), req.Hot.Config...))
	prior := gmHotAcknowledged[req.HotSection]
	if prior.key == req.HotMutation {
		if prior.saved == current.Revision && prior.request == request {
			out.Hot = current
			return
		}
		fail("revision_conflict", "保存编号已使用，请刷新配置")
		return
	}
	if current.Revision != req.Hot.Revision {
		fail("revision_conflict", "配置版本已经更新")
		return
	}
	// Never decode the request over the old maps. Removing an override or
	// clearing a pool must remove its contents from the saved document too.
	now := time.Now().UTC().Format(time.RFC3339Nano)
	switch req.HotSection {
	case abyssDropConfigKey:
		var next gmAbyssDropConfig
		if err = decodeGMSection(req.Hot.Config, &next); err == nil {
			err = next.validateForGM()
		}
		next.UpdatedAt, next.UpdatedBy = now, "MokeGM"
		model = &next
	case gmRaidSection:
		var next gmRaidDocument
		if err = decodeGMSection(req.Hot.Config, &next); err == nil {
			err = next.validate()
		}
		if err == nil {
			err = s.validateRaidItems(next)
		}
		next.Version, next.UpdatedAt, next.UpdatedBy = raids.Version+1, now, "MokeGM"
		model = &next
	}
	if err != nil {
		fail("invalid_hot_config", err.Error())
		return
	}
	saved := gmHotSnapshot(req.HotSection, model)
	if saved == nil {
		unavailable()
		return
	}
	doc[req.HotSection] = saved.Config
	if saveGMSections(doc) != nil {
		unavailable()
		return
	}
	gmHotAcknowledged[req.HotSection] = gmHotReceipt{key: req.HotMutation, request: request, saved: saved.Revision}
	out.Hot = saved
}

func defaultGMAbyss() gmAbyssDropConfig {
	base := abyssDropHotDefault()
	c := gmAbyssDropConfig{Multiplier: base.Multiplier, EpicMultiplier: base.EpicMultiplier, ChanceMultiplier: base.ChanceMultiplier,
		EpicRoadMultiplier: base.EpicRoadMultiplier, EpicTotalChancePpm: base.EpicTotalChancePpm,
		EpicCountWeights: map[string]int{}, FragmentAmounts: map[string]int{}, PerDungeon: map[string]gmAbyssDropEpicPool{}}
	for k, v := range base.EpicCountWeights {
		c.EpicCountWeights[strconv.Itoa(k)] = v
	}
	return c
}

func (c gmAbyssDropConfig) validateForGM() error {
	if c.EpicRoadMultiplier < 1 || c.EpicRoadMultiplier > 10 {
		return errors.New("史诗之路倍数须在 1 到 10 之间")
	}
	if c.FragmentAmounts == nil || c.PerDungeon == nil || len(c.PerDungeon) > 512 {
		return errors.New("请提供碎片数量和副本覆盖表，最多 512 个副本")
	}
	checkPool := func(weights map[string]int, ppm int) bool {
		if ppm < 0 || ppm > abyssEpicTotalChanceBound {
			return false
		}
		sum := 0
		for k, v := range weights {
			if len(k) != 1 || k < "1" || k > "4" || v < 0 || v > abyssEpicTotalChanceBound {
				return false
			}
			sum += v
		}
		return sum > 0
	}
	if !checkPool(c.EpicCountWeights, c.EpicTotalChancePpm) {
		return errors.New("全局史诗概率或件数权重无效")
	}
	for id, pool := range c.PerDungeon {
		n, e := strconv.ParseInt(id, 10, 64)
		if e != nil || n < 1 || n > abyssDropPerDungeonMaxID || strconv.FormatInt(n, 10) != id || !checkPool(pool.EpicCountWeights, pool.EpicTotalChancePpm) {
			return errors.New("副本编号、史诗概率或件数权重无效")
		}
	}
	for k := range c.FragmentAmounts {
		if len(k) != 1 || k < "0" || k > "4" {
			return errors.New("碎片难度须为 0 到 4")
		}
	}
	// Run the same field checks as the live drop reader. A successful save
	// must not silently fall back to defaults in any of its consumers.
	raw, err := json.Marshal(map[string]any{abyssDropConfigKey: c})
	if err != nil {
		return errors.New("深渊配置数据无效")
	}
	if invalid := readAbyssDropHot(raw).Invalid; len(invalid) != 0 {
		return fmt.Errorf("深渊配置 %s 超出有效范围", invalid[0])
	}
	return nil
}
