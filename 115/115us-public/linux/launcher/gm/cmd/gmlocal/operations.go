package main

import (
	"bytes"
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"math"
	"net/http"
	"os"
	"path/filepath"
	"regexp"
	"strings"
)

var operationIDPattern = regexp.MustCompile(`^gmlocal-[0-9a-f]{32}$`)

func newOperationID() (string, error) {
	b := make([]byte, 16)
	if _, err := rand.Read(b); err != nil {
		return "", err
	}
	return "gmlocal-" + hex.EncodeToString(b), nil
}

func integer(p map[string]any, key string, min, max float64) (uint64, error) {
	n, ok := p[key].(float64)
	if !ok || math.IsNaN(n) || math.IsInf(n, 0) || math.Trunc(n) != n || n < min || n > max {
		return 0, fmt.Errorf("%s 必须是 %.0f–%.0f 的整数", key, min, max)
	}
	return uint64(n), nil
}

// Every character mutation revalidates ownership against the server, never
// trusts the last selected row or an ID recovered from a stale UI response.
func (c *remoteClient) checkTarget(p map[string]any) error {
	a, err := integer(p, "account", 1, 9007199254740991)
	if err != nil {
		return err
	}
	id, err := integer(p, "character", 1, 9007199254740991)
	if err != nil {
		return err
	}
	chars, _, err := c.characters(a)
	if err != nil {
		return err
	}
	for _, ch := range chars {
		if ch.CharacterID == id && !ch.Deleted {
			return nil
		}
	}
	return errors.New("目标角色不存在、已删除或不属于当前账号，请重新查询")
}

func (c *remoteClient) result(method, path string, body any) (map[string]any, error) {
	var out map[string]any
	if err := c.call(method, path, body, &out); err != nil {
		return nil, err
	}
	if method == http.MethodPost && out["ok"] != true {
		return nil, apiError(str(out, "error"), "服务器未返回成功回执，请核对操作记录")
	}
	if ok, exists := out["ok"]; exists && ok != true {
		return nil, apiError(str(out, "error"), "操作失败")
	}
	return out, nil
}

type operationRecord struct {
	Server  string          `json:"server"`
	User    string          `json:"user"`
	Method  string          `json:"method"`
	Request json.RawMessage `json:"request"`
	Result  map[string]any  `json:"result,omitempty"`
}

// Persist identity BEFORE sending. A retry with the same ID is bound to the
// same server, operator and payload; the server's existing grant ID provides
// transactional deduplication even after a lost response or app restart.
func (c *remoteClient) grantOperation(method string, p map[string]any) (map[string]any, error) {
	id := str(p, "id")
	if !operationIDPattern.MatchString(id) {
		return nil, errors.New("缺少有效操作流水号")
	}
	paths := map[string]string{"grant": "/gm/api/grant", "equipmentSend": "/gm/api/equipment/send", "equipmentBatch": "/gm/api/equipment/send-batch"}
	path, ok := paths[method]
	if !ok {
		return nil, errors.New("不支持的发放操作")
	}
	if err := c.checkTarget(p); err != nil {
		return nil, err
	}
	if method == "grant" {
		if d := str(p, "delivery"); d != "" && d != "mail" {
			return nil, errors.New("发放方式无效")
		}
		for _, k := range []string{"gold", "cera"} {
			if _, err := integer(p, k, 0, math.MaxUint32); err != nil {
				return nil, err
			}
		}
		items, ok := p["items"].([]any)
		if !ok || len(items) > 100 {
			return nil, errors.New("单批最多 100 种物品")
		}
		if len(items) == 0 && num(p, "gold") == 0 && num(p, "cera") == 0 {
			return nil, errors.New("没有可发放内容")
		}
		for _, raw := range items {
			it, ok := raw.(map[string]any)
			if !ok {
				return nil, errors.New("物品格式无效")
			}
			for _, k := range []string{"template", "amount"} {
				if _, err := integer(it, k, 1, math.MaxUint32); err != nil {
					return nil, err
				}
			}
		}
	} else {
		rows := []any{p}
		if method == "equipmentBatch" {
			rows, ok = p["items"].([]any)
			if !ok || len(rows) == 0 || len(rows) > 100 {
				return nil, errors.New("装备清单需为 1–100 件")
			}
		}
		for _, raw := range rows {
			it, ok := raw.(map[string]any)
			if !ok {
				return nil, errors.New("装备参数无效")
			}
			if _, err := integer(it, "template", 1, math.MaxUint32); err != nil {
				return nil, err
			}
			if _, err := integer(it, "level", 0, 31); err != nil {
				return nil, err
			}
			mode := str(it, "instance_mode")
			if mode != "reinforce" && mode != "amplify" && mode != "refine" {
				return nil, errors.New("请选择强化、增幅或锻造")
			}
			if mode == "amplify" {
				if _, err := integer(it, "amplify_type", 1, 4); err != nil {
					return nil, err
				}
			}
			// Content-specific rules and authoritative limits stay on the server.
			if _, exists := it["refine_level"]; exists {
				if _, err := integer(it, "refine_level", 0, 255); err != nil {
					return nil, err
				}
			}
		}
	}
	raw, err := json.Marshal(p)
	if err != nil {
		return nil, err
	}
	record := operationRecord{Server: c.serverBase(), User: c.username, Method: method, Request: raw}
	dir := filepath.Join(appDir, "operations")
	if err := os.MkdirAll(dir, 0700); err != nil {
		return nil, err
	}
	file := filepath.Join(dir, id+".json")
	if prior, err := os.ReadFile(file); err == nil {
		var saved operationRecord
		if json.Unmarshal(prior, &saved) != nil || saved.Server != record.Server || saved.User != record.User || saved.Method != method || !bytes.Equal(saved.Request, raw) {
			return nil, errors.New("操作流水号已用于其他目标或内容，拒绝复用")
		}
		if saved.Result != nil {
			return saved.Result, nil
		}
	} else if !os.IsNotExist(err) {
		return nil, err
	} else {
		// Compact JSON preserves the canonical request bytes on reload.
		data, _ := json.Marshal(record)
		if err := os.WriteFile(file, data, 0600); err != nil {
			return nil, err
		}
	}
	out, err := c.result(http.MethodPost, path, p)
	if err != nil {
		return nil, fmt.Errorf("%w；请保留本流水号重试或查询发放记录，不要新建相同发放", err)
	}
	record.Result = out
	data, _ := json.Marshal(record)
	if err := os.WriteFile(file, data, 0600); err != nil {
		out["local_warning"] = "服务端已成功，本地回执保存失败；请按流水号查询记录"
	}
	return out, nil
}

func (c *remoteClient) mutate(method string, p map[string]any) (map[string]any, error) {
	if method == "grant" || method == "equipmentSend" || method == "equipmentBatch" {
		return c.grantOperation(method, p)
	}
	switch method {
	case "setLevel", "setGold", "vaultSend":
		if err := c.checkTarget(p); err != nil {
			return nil, err
		}
		id := num(p, "character")
		if method == "setLevel" {
			if _, err := integer(p, "level", 1, 115); err != nil {
				return nil, err
			}
			out, err := c.result(http.MethodPost, "/api/gm/character/level", map[string]any{"character_id": id, "level": p["level"]})
			if err == nil {
				out["note"] = "仅修改等级数值，不重算成长属性；角色重新登录后核对。"
			}
			return out, err
		}
		if method == "setGold" {
			if _, err := integer(p, "gold", 0, math.MaxUint32); err != nil {
				return nil, err
			}
			out, err := c.result(http.MethodPost, "/api/gm/character/gold", map[string]any{"character_id": id, "gold": p["gold"]})
			if err == nil {
				out["note"] = "已设置目标总额；该接口不提供在线刷新，请重新登录核对。"
			}
			return out, err
		}
		for _, k := range []string{"template", "amount"} {
			if _, err := integer(p, k, 1, math.MaxUint32); err != nil {
				return nil, err
			}
		}
		out, err := c.result(http.MethodPost, "/api/vault/send", p)
		if err == nil {
			out["note"] = "个人仓库已保存，请重新打开仓库或重新登录核对。"
		}
		return out, err
	case "grantCera", "changePassword", "renameAccount":
		a, err := c.accountFind(str(p, "username"))
		if err != nil {
			return nil, err
		}
		id, err := integer(p, "account", 1, 9007199254740991)
		if err != nil {
			return nil, err
		}
		if a.AccountID != id {
			return nil, errors.New("账号已变化，请重新查询")
		}
		if method == "grantCera" {
			n := num(p, "amount")
			if n == 0 || math.IsNaN(n) || math.Trunc(n) != n || n < -1e9 || n > 1e9 {
				return nil, errors.New("点券数量须为非零整数，单次最多正负十亿")
			}
			out, err := c.result(http.MethodPost, "/api/gm/cera/grant", map[string]any{"account_id": id, "amount": n, "reason": str(p, "reason")})
			if err != nil {
				return nil, fmt.Errorf("%w；此接口无流水去重，请先重新查询账号余额再决定是否重试", err)
			}
			return out, nil
		}
		if method == "changePassword" {
			pw, _ := p["new_password"].(string)
			if len(pw) < 6 {
				return nil, errors.New("密码至少 6 位")
			}
			return c.result(http.MethodPost, "/api/gm/account/password", map[string]any{"username": a.Username, "new_password": pw})
		}
		return c.result(http.MethodPost, "/api/gm/account/rename", map[string]any{"old_username": a.Username, "new_username": str(p, "new_username")})
	case "mailRevoke":
		id, err := integer(p, "id", 1, 9007199254740991)
		if err != nil {
			return nil, err
		}
		return c.result(http.MethodPost, "/api/mail/revoke", map[string]any{"id": id})
	}
	return nil, errors.New("不支持的写入操作")
}

func operationMethod(method string) bool {
	return strings.Contains("|setLevel|setGold|vaultSend|grantCera|changePassword|renameAccount|mailRevoke|grant|equipmentSend|equipmentBatch|", "|"+method+"|")
}
