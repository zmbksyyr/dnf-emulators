package dnfbridge

// 内辅 v1.0.0.9 的机器可读回执：`@A1` + 紧凑 JSON（规格 §1）。
//
// 只在两种情况下出现：
//   - 命令带 `--req`（pick）；
//   - 命令带 `preview` / `commit` 子命令（sell / disjoint）。
//
// 其余情况（旧内辅、聊天框手打、admin 后台）继续是纯中文文本，旧客户端不受影响。
// 失败统一为 `@A1{"ok":false,"err":"<code>","out":"<中文原因>"}`，err 取值见
// assistErr* 常量（与规格 §1 一字不差），客户端按 err 决定是否弹"重新预览"类提示。
//
// 回执一律单行：gmReply 会按行拆分发给聊天框，多行会被切成多条消息。

import "encoding/json"

const (
	// assistReplyPrefix 是机器可读回执的固定前缀。
	assistReplyPrefix = "@A1"

	// 失败码（规格 §1）。新增取值必须同时改客户端状态机，故这里只列规格内的。
	assistErrStale        = "stale"        // 预览快照过期/背包已变化
	assistErrNoGrades     = "nogrades"     // 没有符合品级的候选
	assistErrNotInDungeon = "notindungeon" // 不在副本内（pick）
	assistErrFull         = "full"         // 背包/金币上限不足
	assistErrCap          = "cap"          // 能力串缺失/过期/不匹配
	assistErrBadArgs      = "badargs"      // 参数不合法
	assistErrBusy         = "busy"         // 事务/依赖暂时不可用
)

// assistErrorReply 是失败回执（成功回执用各自的 struct，字段顺序即 JSON 顺序）。
type assistErrorReply struct {
	OK  bool   `json:"ok"`
	Err string `json:"err"`
	Out string `json:"out"`
}

// assistPickReply 是 //pick --req 的成功回执（规格 §2）。
// remain = 本房间仍可拾取且符合品级的掉落数；full = 本次有拾取失败（通常是背包已满）。
type assistPickReply struct {
	T      string `json:"t"`
	OK     bool   `json:"ok"`
	Req    string `json:"req"`
	Picked int    `json:"picked"`
	Slots  int    `json:"slots"`
	Full   bool   `json:"full"`
	Remain int    `json:"remain"`
	Out    string `json:"out"`
}

// assistSellItem 是出售预览里的一行候选。
type assistSellItem struct {
	Slot   int16  `json:"slot"`
	ID     uint32 `json:"id"`
	Rarity int64  `json:"rarity"`
	Name   string `json:"name"`
	Price  int64  `json:"price"`
}

// assistSellPreviewReply 是 `sell preview` 的回执（规格 §3）。
type assistSellPreviewReply struct {
	T      string           `json:"t"`
	Ph     string           `json:"ph"`
	Snap   string           `json:"snap"`
	Count  int              `json:"count"`
	Gold   int64            `json:"gold"`
	Grades []int64          `json:"grades"`
	Items  []assistSellItem `json:"items"`
	Out    string           `json:"out"`
}

// assistSellCommitReply 是 `sell commit` 的回执（规格 §3）。
type assistSellCommitReply struct {
	T     string `json:"t"`
	Ph    string `json:"ph"`
	OK    bool   `json:"ok"`
	Req   string `json:"req"`
	Count int    `json:"count"`
	Gold  int64  `json:"gold"`
	Out   string `json:"out"`
}

// assistDisjointPreviewReply 是 `disjoint preview` 的回执（规格 §4）：
// count + 按品级分档件数 byRarity + snap。byRarity 的键是 PVF rarity 的十进制串。
type assistDisjointPreviewReply struct {
	T        string        `json:"t"`
	Ph       string        `json:"ph"`
	Snap     string        `json:"snap"`
	Count    int           `json:"count"`
	ByRarity map[int64]int `json:"byRarity"`
	Out      string        `json:"out"`
}

// assistDisjointCommitReply 是 `disjoint commit` 的回执（规格 §4，按规格不带 req）。
type assistDisjointCommitReply struct {
	T        string        `json:"t"`
	Ph       string        `json:"ph"`
	OK       bool          `json:"ok"`
	Count    int           `json:"count"`
	ByRarity map[int64]int `json:"byRarity"`
	Out      string        `json:"out"`
}

// assistReplyJSON 把回执结构编成单行 `@A1{...}`。
//
// 编码失败在生产上不可能发生（全是 string/int/bool/map），但仍然要给出可解析的
// 失败回执，不能让玩家看到一个空的 @A1。
func assistReplyJSON(payload any) string {
	data, err := json.Marshal(payload)
	if err != nil {
		return assistReplyPrefix + `{"ok":false,"err":"busy","out":"回执编码失败"}`
	}
	return assistReplyPrefix + string(data)
}

// assistErrReply 生成失败回执。
func assistErrReply(code, out string) string {
	return assistReplyJSON(assistErrorReply{OK: false, Err: code, Out: out})
}
