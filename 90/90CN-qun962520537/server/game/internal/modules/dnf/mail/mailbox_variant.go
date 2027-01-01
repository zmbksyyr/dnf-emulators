package mail

// 排障期"邮箱列表投递变体"运行时热开关。
//
// 背景（2026-11-22 现场）：op96 打开邮箱的 ACK 与 class0/0x61 列表体都已按
// 当前客户端形状下发（packet_log 与 builder 输出逐字节一致），但客户端
// 「接收的邮件」列表仍然空白。为了在一次重启内二分"客户端到底认哪条帧"，
// 这里放一个进程内的原子开关；默认 "off"，不持久化，重启自动回 off。
//
// 变体（由 admin API action=mailbox_variant 切换，见 dnfbridge/game_admin_api.go）：
//   off       生产路径，逐字节等于改动前；
//   class1    额外再发一帧 class1/0x61（同一份列表 body）；
//   sweep     ACK 之后把同一份 0x61 body 以 class0 0x5d/0x5e/0x5f/0x60/0x62/0x63/
//             0x64/0x65 与 class1 0x60/0x61 各补发一帧（0x61/class0 仍由原逻辑发）；
//   senderfix 列表投影把 sender_character_id=0→收件人、sender_name=系统→收件人名、
//             read_flag 0→1（字段二分用，不落库）；
//   preopen   诊断/备用：玩家登录或切换场景完成时主动推一帧 class0/0x61
//             （flag=0，当前邮箱内容）预填仓库；op96 走旧 list-first（单次列表 → 80ms ACK）。
//   preopen2  同 preopen 的场景预填，但 op96 走默认 list→ACK→list（ACK 建窗后再补一份数据）。
//             默认 off，不影响生产路径。
//   ackfirst  诊断对比：op96 用旧顺序（ACK 立即 → 600ms 后列表帧）。
//
// 该文件是临时诊断件：结论落地后整块删除，不进入长期逻辑。
import (
	"strings"
	"sync/atomic"
)

// mailboxVariantMode 保存当前变体名，零值按 "off" 处理。
var mailboxVariantMode atomic.Value // string

// SetMailboxVariantMode 原子切换变体。调用方负责校验取值；非法值也会被存下来
// （等于关闭所有已知变体），避免热开关路径再引入失败分支。
func SetMailboxVariantMode(mode string) {
	mailboxVariantMode.Store(strings.ToLower(strings.TrimSpace(mode)))
}

// MailboxVariantMode 返回当前变体名；未设置时是 "off"。
func MailboxVariantMode() string {
	if value, ok := mailboxVariantMode.Load().(string); ok {
		return value
	}
	return "off"
}
