// [115US-NEW:activity-noti108] 二开新增（上游基线无此文件）
package main

// 5051 活动管理选项卡（2026-10-18）。
//
// 编目覆盖网关全部运营活动参数（wireprobe 侧 env）；读写共享文件
// configs/activity-settings.json —— 网关启动时把其中的键注入进程环境
// （见 wireprobe activity_settings.go），改完配置重启网关生效。
//
// 优先级（与网关侧一致）：默认值 < activity-settings.json < 部署 profile
// （configs/pvf-default.json 的 environment）< 启动会话环境 < 命令行 flags。
// 本选项卡把 profile 已覆盖的键标注为「被部署配置锁定」，避免运营改了不生效还找不到原因。

import (
	"dfolan/internal/localgm"
	"encoding/json"
	"fmt"
	"net/http"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"sync"
)

// activityParamType 控件类型：bool=开关，int=数字，text=文本。
type activityParamType string

const (
	activityBool activityParamType = "bool"
	activityInt  activityParamType = "int"
	activityText activityParamType = "text"
)

type activityParam struct {
	Env     string            `json:"env"`
	Type    activityParamType `json:"type"`
	Label   string            `json:"label"`
	Desc    string            `json:"desc"`
	Default string            `json:"default"`
	Hint    string            `json:"hint,omitempty"` // 取值说明
}

type activityGroup struct {
	ID    string          `json:"id"`
	Name  string          `json:"name"`
	Desc  string          `json:"desc"`
	Items []activityParam `json:"items"`
}

// activityCatalog 是活动编目（静态）。加新参数时：往对应组 append 即可。
var activityCatalog = []activityGroup{
	{ID: "entry", Name: "活动入口与开放", Desc: "控制客户端活动窗口的入口点亮（NOTI108 EVENT_INFO 位图）。",
		Items: []activityParam{
			{Env: "DFO_EVENT_INFO_INCREMENTAL", Type: activityBool, Label: "增量开放官方活动时段（77 个 ID）",
				Desc: "进城全量表后逐条补发增量帧，点亮签到、直升、通行证、世界BOSS等全部活动与频道入口（自天青整合移植）", Default: "1"},
			{Env: "DFO_EVENT_INFO_ACTIVITY", Type: activityBool, Label: "运营活动行下发",
				Desc: "下发 331 每日签到、685 神谕模块研究的活动行（逐字节官服切片）", Default: "1"},
		}},
	{ID: "boostup", Name: "新手直升成长（662）", Desc: "新手成长活动：训练关卡、成长礼盒、胶囊与领奖。",
		Items: []activityParam{
			{Env: "DFO_BOOSTUP_EVENT", Type: activityBool, Label: "直升活动总开关",
				Desc: "662 新手成长活动总开关；缺 boostup PVF 域时自动降级为关并记 warning", Default: "1"},
			{Env: "DFO_BOOSTUP_CHALLENGE", Type: activityBool, Label: "毕业后挑战（665）",
				Desc: "662 毕业后的可选挑战源绑定与领奖", Default: "0"},
		}},
	{ID: "attendance", Name: "每日签到（331）", Desc: "7-Day Journey 每日签到活动。",
		Items: []activityParam{
			{Env: "DFO_ATTENDANCE_FORCE", Type: activityText, Label: "强制签到状态（调试）",
				Desc: "格式「已领天数:今天可领0|1」，如 3:1 = 前 3 天已领、第 4 天可领", Default: "", Hint: "留空 = 按角色存档"},
			{Env: "DFO_ATTENDANCE_CALENDAR", Type: activityText, Label: "签到日历文件",
				Desc: "自定义签到日历 JSON 路径", Default: "", Hint: "留空 = 按内置默认"},
		}},
	{ID: "oracle", Name: "神谕装备模块（685）", Desc: "奥拉蔻的装备模块研究活动。",
		Items: []activityParam{
			{Env: "DFO_ORACLE_ENTRY", Type: activityText, Label: "神谕入口", Desc: "off = 关闭神谕活动入口行下发", Default: "", Hint: "留空 = 开启"},
			{Env: "DFO_ORACLE_ROWS_RESET", Type: activityText, Label: "神谕行数重置", Desc: "on = 每次进本重置神谕行", Default: "", Hint: "留空 = 默认"},
		}},
	{ID: "odyssey", Name: "奥德赛赛季", Desc: "奥德赛（赛季）模式与奖励。",
		Items: []activityParam{
			{Env: "DFO_ODYSSEY_REWARDS_RELEASE", Type: activityBool, Label: "奥德赛奖励发放", Desc: "奥德赛奖励 release 档（实际发放）", Default: "0"},
			{Env: "DFO_ODYSSEY_MODE", Type: activityText, Label: "奥德赛模式覆盖", Desc: "覆盖会话的奥德赛模式判定", Default: "", Hint: "留空 = 按角色创建标记"},
		}},
	{ID: "ispins", Name: "伊斯频道", Desc: "伊斯宾斯军团频道的进入模式。",
		Items: []activityParam{
			{Env: "DFO_ISPINS_MODE", Type: activityText, Label: "伊斯模式", Desc: "unlimited = 不限进入次数", Default: "", Hint: "留空 = 每周限次"},
		}},
	{ID: "attunement", Name: "调律边境", Desc: "调律之边界奖励倍率与掉落调参。",
		Items: []activityParam{
			{Env: "DFO_ATTUNEMENT_QUANTITY_MULTIPLIER", Type: activityInt, Label: "奖励抽取倍数",
				Desc: "固定/追加奖励抽取倍数", Default: "1", Hint: "1..100"},
			{Env: "DFO_ATTUNEMENT_RARITY_WEIGHT_MULTIPLIER", Type: activityInt, Label: "稀有度权重倍数",
				Desc: "史诗/太初相对权重倍数（与其它档位归一化）", Default: "1", Hint: "1..100"},
			{Env: "DFO_ATTUNEMENT_REBALANCE", Type: activityBool, Label: "掉落调参",
				Desc: "本私服掉落调参（与官服显式差异）：征兆「无事发生」减半、固定池低档向高档倾斜", Default: "0"},
			{Env: "DFO_ATTUNEMENT_FIXED_TILT", Type: activityInt, Label: "固定池倾斜幅度",
				Desc: "普通/稀有各减这么多百分比权重（仅调参开启时生效）", Default: "25", Hint: "0..99，0 = 不动"},
		}},
	{ID: "fatigue", Name: "疲劳度", Desc: "疲劳消耗策略。",
		Items: []activityParam{
			{Env: "DFO_FATIGUE_FREE", Type: activityBool, Label: "免疲劳", Desc: "关闭疲劳消耗（进本与房间一起归零）。支持热切换：保存后即时下发网关，无需重启", Default: "0"},
		}},
	{ID: "event-switches", Name: "活动开关", Desc: "全服活动规则；保存后用于下一次副本入场与再次挑战。",
		Items: []activityParam{
			{Env: "DFO_DUNGEON_TICKET_FREE", Type: activityBool, Label: "副本免门票", Desc: "关闭：按副本规则检查并扣除门票，材料不足不能进入。开启：不要求持有门票，也不扣除门票。等级、任务、疲劳等条件仍按原规则执行。", Default: "0"},
		}},
	{ID: "shop", Name: "商店与金库", Desc: "普通商店、现金商城目录与个人金库购买。",
		Items: []activityParam{
			{Env: "DFO_SHOP_RELEASE", Type: activityBool, Label: "普通商店", Desc: "release 档普通商店", Default: "0"},
			{Env: "DFO_SHOP_OPEN_ALL", Type: activityBool, Label: "商城目录全开", Desc: "现金商城目录全量开放（含未上架路由）", Default: "0"},
			{Env: "DFO_VAULT_PURCHASE_RELEASE", Type: activityBool, Label: "金库购买", Desc: "release 档个人金库购买", Default: "0"},
		}},
	{ID: "oath", Name: "誓约保底", Desc: "隐藏 BOSS 的誓约装备保底。",
		Items: []activityParam{
			{Env: "DFO_OATH_PROGRESS_CLEARS", Type: activityInt, Label: "保底场次",
				Desc: "保底副本通关这么多场后必出一次；<=0 关闭保底", Default: "0", Hint: "0 = 关闭"},
			{Env: "DFO_OATH_PROGRESS_DUNGEONS", Type: activityText, Label: "保底副本号", Desc: "计入保底的副本号，逗号分隔", Default: "100005014"},
		}},
	{ID: "loot", Name: "掉落与蜜语", Desc: "掉落增强与蜜语时间（313）细节。",
		Items: []activityParam{
			{Env: "DFO_BOOST_AUTO_OVERFLOW_MAIL", Type: activityBool, Label: "强化溢出自动邮件", Desc: "强化结果溢出时自动转系统邮件", Default: "0"},
			{Env: "DFO_HONEYTIME_PERIOD_SLOT", Type: activityText, Label: "蜜语期间轨", Desc: "off = 不写「累计在线时长」期间轨（当前未接通）", Default: "", Hint: "留空 = 写真实秒数"},
		}},
}

const activitySettingsPath = "configs/activity-settings.json"

var activitySettingsMu sync.Mutex

// readActivitySettings 读当前持久化配置；文件缺失返回空 map。
func readActivitySettings() (map[string]string, error) {
	raw, err := os.ReadFile(activitySettingsPath)
	if err != nil {
		if os.IsNotExist(err) {
			return map[string]string{}, nil
		}
		return nil, err
	}
	var file struct {
		Settings map[string]string `json:"settings"`
	}
	if err := json.Unmarshal(raw, &file); err != nil {
		return nil, err
	}
	if file.Settings == nil {
		file.Settings = map[string]string{}
	}
	return file.Settings, nil
}

// deployedActivityLocks 从部署 profile（configs/pvf-default.json）提取已覆盖的活动键，
// 供 UI 标注「被部署配置锁定」。文件缺失时返回空集。
func deployedActivityLocks() map[string]string {
	locks := map[string]string{}
	raw, err := os.ReadFile("configs/pvf-default.json")
	if err != nil {
		return locks
	}
	var profile struct {
		Environment map[string]string `json:"environment"`
	}
	if json.Unmarshal(raw, &profile) != nil {
		return locks
	}
	for _, g := range activityCatalog {
		for _, p := range g.Items {
			if v, ok := profile.Environment[p.Env]; ok {
				locks[p.Env] = v
			}
		}
	}
	return locks
}

// deployedProfilePath 是部署 profile（ServerLauncher 读取的启动配置），其中
// environment 是活动参数最高优先级来源。
const deployedProfilePath = "configs/pvf-default.json"

// updateDeployedEnvironment 把变更写入部署 profile 的 environment：
// 非空值 upsert、空值删除该键（回到代码默认）。部署 profile 是锁定键唯一
// 生效入口，因此失败时报错返回，不做静默降级。
func updateDeployedEnvironment(changes map[string]string) (int, error) {
	raw, err := os.ReadFile(deployedProfilePath)
	if err != nil {
		return 0, fmt.Errorf("读取部署配置失败：%w", err)
	}
	var doc map[string]json.RawMessage
	if err := json.Unmarshal(raw, &doc); err != nil {
		return 0, fmt.Errorf("解析部署配置失败：%w", err)
	}
	env := map[string]string{}
	if rawEnv, ok := doc["environment"]; ok {
		if err := json.Unmarshal(rawEnv, &env); err != nil {
			return 0, fmt.Errorf("解析部署配置 environment 失败：%w", err)
		}
	}
	applied := 0
	for key, value := range changes {
		if value == "" {
			if _, ok := env[key]; ok {
				delete(env, key)
				applied++
			}
			continue
		}
		if env[key] != value {
			env[key] = value
			applied++
		}
	}
	if applied == 0 {
		return 0, nil
	}
	rawEnv, err := json.Marshal(env)
	if err != nil {
		return 0, err
	}
	doc["environment"] = rawEnv
	out, err := json.MarshalIndent(doc, "", "  ")
	if err != nil {
		return 0, err
	}
	if err := writeActivityFile(deployedProfilePath, out); err != nil {
		return 0, fmt.Errorf("写入部署配置失败：%w", err)
	}
	return applied, nil
}

func writeActivityFile(path string, data []byte) error {
	f, err := os.CreateTemp(filepath.Dir(path), ".activity-*.tmp")
	if err != nil {
		return err
	}
	name := f.Name()
	defer os.Remove(name)
	if _, err = f.Write(data); err != nil {
		f.Close()
		return err
	}
	if err = f.Sync(); err != nil {
		f.Close()
		return err
	}
	if err = f.Close(); err != nil {
		return err
	}
	return os.Rename(name, path)
}

func (s *server) handleActivitiesGet(w http.ResponseWriter, r *http.Request) {
	activitySettingsMu.Lock()
	defer activitySettingsMu.Unlock()
	settings, err := readActivitySettings()
	if err != nil {
		writeErr(w, http.StatusInternalServerError, "读取活动配置失败：%v", err)
		return
	}
	_, statErr := os.Stat(activitySettingsPath)
	_ = statErr // 目录不存在时保存会自动创建；这里只探测文件本身
	writeJSON(w, map[string]any{"ok": true, "groups": activityCatalog,
		"settings": settings, "locked": deployedActivityLocks(), "path": activitySettingsPath,
		"restart_hint": "免疲劳、免门票保存后尝试即时下发网关；免门票从下一次入场生效。下发失败需重启网关。其他活动参数需重启网关。"})
}

func (s *server) handleActivitiesSet(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		writeErr(w, http.StatusMethodNotAllowed, "请使用 POST 保存")
		return
	}
	activitySettingsMu.Lock()
	defer activitySettingsMu.Unlock()
	var body struct {
		Settings map[string]string `json:"settings"`
	}
	if err := json.NewDecoder(r.Body).Decode(&body); err != nil {
		writeErr(w, http.StatusBadRequest, "请求体不是合法 JSON：%v", err)
		return
	}
	clean := make(map[string]string, len(body.Settings))
	known := map[string]bool{}
	for _, g := range activityCatalog {
		for _, p := range g.Items {
			known[p.Env] = true
		}
	}
	for env, value := range body.Settings {
		if !known[env] {
			writeErr(w, http.StatusBadRequest, "未知活动参数：%s", env)
			return
		}
		clean[env] = strings.TrimSpace(value) // 空串 = 清除该键（锁定键：从部署 profile 删除；其余：从活动配置删除）
	}
	if v, ok := clean["DFO_DUNGEON_TICKET_FREE"]; ok && v != "" && v != "0" && v != "1" {
		writeErr(w, http.StatusBadRequest, "免门票只接受开启或关闭")
		return
	}
	// 分流：部署 profile 已有的键优先级最高，改它们必须直接更新 profile，
	// 否则改了也不生效；其余键走 activity-settings.json。
	locks := deployedActivityLocks()
	profileChanges := map[string]string{}
	fileSettings := map[string]string{}
	for env, value := range clean {
		if _, ok := locks[env]; ok {
			profileChanges[env] = value
		} else if value != "" {
			fileSettings[env] = value
		}
	}
	profileApplied := 0
	if len(profileChanges) > 0 {
		applied, uerr := updateDeployedEnvironment(profileChanges)
		if uerr != nil {
			writeErr(w, http.StatusInternalServerError, "%v", uerr)
			return
		}
		profileApplied = applied
	}
	settings, err := readActivitySettings()
	if err != nil {
		writeErr(w, http.StatusInternalServerError, "读取现有活动配置失败：%v", err)
		return
	}
	for env := range clean {
		delete(settings, env) // Only submitted keys change; other tabs retain their settings.
	}
	for env, value := range fileSettings {
		settings[env] = value
	}
	if len(clean) > 0 {
		if err := os.MkdirAll("configs", 0o755); err != nil {
			writeErr(w, http.StatusInternalServerError, "创建 configs 目录失败：%v", err)
			return
		}
		out := struct {
			Comment  string            `json:"comment"`
			Settings map[string]string `json:"settings"`
		}{Comment: "5051 活动管理选项卡写入；网关重启后生效。值为空串的参数未启用（按默认）。", Settings: settings}
		raw, err := json.MarshalIndent(out, "", "  ")
		if err != nil {
			writeErr(w, http.StatusInternalServerError, "序列化活动配置失败：%v", err)
			return
		}
		if err := writeActivityFile(activitySettingsPath, append(raw, '\n')); err != nil {
			writeErr(w, http.StatusInternalServerError, "写入活动配置失败：%v", err)
			return
		}
	}
	keys := make([]string, 0, len(clean))
	for env := range clean {
		keys = append(keys, env)
	}
	sort.Strings(keys)
	resp := map[string]any{"ok": true, "saved": len(clean), "profile_applied": profileApplied,
		"keys": keys, "restart": true}
	// 免疲劳热切换：网关按房间在运行期读取开关，保存后经 localgm 桥即时下发，
	// 无需重启。旧版网关没有 /fatigue-free 路径、或网关未在线时推送失败 —
	// 配置已持久化，回退为重启后生效，此处只上报状态不阻断保存。
	if v, ok := clean["DFO_FATIGUE_FREE"]; ok {
		free := v == "1"
		hot := map[string]any{"fatigue_free": free, "applied": false}
		if d, derr := localgm.Read(s.dbPath); derr == nil {
			reqBody, _ := json.Marshal(map[string]bool{"free": free})
			res, cerr := localgm.Call(r.Context(), d, &localgm.Request{Path: "/fatigue-free", Body: reqBody})
			switch {
			case cerr != nil:
				hot["error"] = cerr.Error()
			case res.Status != 200:
				hot["error"] = string(res.Body)
			default:
				hot["applied"] = true
			}
		} else {
			hot["error"] = derr.Error()
		}
		resp["hot"] = hot
	}
	if v, ok := clean["DFO_DUNGEON_TICKET_FREE"]; ok {
		hot := map[string]any{"free": v == "1", "applied": false}
		if d, err := localgm.Read(s.dbPath); err == nil {
			body, _ := json.Marshal(map[string]bool{"free": v == "1"})
			res, err := localgm.Call(r.Context(), d, &localgm.Request{Path: "/dungeon-ticket-free", Body: body})
			if err != nil {
				hot["error"] = err.Error()
			} else if res.Status != 200 {
				hot["error"] = string(res.Body)
			} else {
				hot["applied"] = true
			}
		} else {
			hot["error"] = err.Error()
		}
		resp["ticket_hot"] = hot
	}
	writeJSON(w, resp)
}
