// Package sourcepolicy 承载「更新源固定为主源、源切换禁用」这一条策略的**执行与说明**。
//
// 业主 2026-10-07 原话：「更新源固定为服务端 https://gitgud.io/fuckworld/115、启动器
// https://gitgud.io/yh9/115us-dfolauncher，其他的源删除，默认为主源，**不支持源切换功能
// （禁用即可，只支持自定义编辑）**，不再支持源自动回退到备用源功能」。
//
// 为什么单独成包（而不是写在 cmd/launcher 里）：
//
//  1. cmd/launcher 的可执行文件带 requireAdministrator 清单（rsrc.syso），它的**测试二进制**
//     也继承了该清单 —— 在那里放用例会让非提权环境下的 `go test ./...` 直接失败；
//  2. 这条策略需要被"真的调用一次并断言报错"，而不只是扫源码看有没有删干净，所以它必须住在
//     一个能被普通单测直接调用的包里。
//
// 界面上那两个下拉与"应用"按钮已经删掉（internal/appui/ui/app.js + index.html），但**动作本身
// 保留并一律明确报错**：老界面、老脚本或第三方自动化打过来时，必须看到"为什么没生效"以及
// "要自定义该去改哪里"，而不是以为切换成功了（静默忽略用户设置正是要避免的困惑）。
//
// 自定义出口始终开着：手工编辑 launcher.settings.json 的 update.endpoint / selfupdate.endpoint
// 仍然生效（internal/config 的 UpdateSource / SelfUpdateSource 照读）。
package sourcepolicy

import (
	"encoding/json"
	"fmt"

	"dfolauncher/internal/appui"
	"dfolauncher/internal/config"
)

// SourceSwitchUpdate / SourceSwitchSelfUpdate 是两个"源切换"动作的方法名。
const (
	SourceSwitchUpdate     = "update.setSource"
	SourceSwitchSelfUpdate = "selfupdate.setSource"
)

// Methods 返回全部被禁用的源切换动作（单测与文档共用同一份）。
func Methods() []string {
	return []string{SourceSwitchUpdate, SourceSwitchSelfUpdate}
}

// Registrar 是注册动作所需的最小接口（*appui.App 自然满足它）。
//
// 抽出来只为让单测能用一个"记账用"的替身接住 Handler 并直接调用它 —— appui.App 的
// handler() 是未导出的，测试没法从外部取回已注册的动作。
type Registrar interface {
	Handle(method string, h appui.Handler)
}

// RegisterGuards 把两个源切换动作注册成"明确报错"的入口。
func RegisterGuards(app Registrar, root func() string) {
	for _, method := range Methods() {
		m := method
		app.Handle(m, func(p json.RawMessage) (any, error) {
			// 参数照样解析：格式坏掉时报错要如实说是参数问题，不能都推给"功能已禁用"。
			var args struct {
				Endpoint string `json:"endpoint"`
				Branch   string `json:"branch"`
			}
			if err := json.Unmarshal(p, &args); err != nil {
				return nil, err
			}
			return nil, DisabledError(m, root())
		})
	}
}

// DisabledError 给出"为什么没生效 + 自定义该去哪儿改"的明确说明。
//
// 报错里必须带上**当前固定的那个源**与**设置文件路径**：玩家照着这一句就能自己完成自定义，
// 而不是去猜"到底固定成什么了"。
func DisabledError(method, root string) error {
	settings := config.SettingsPath(root)
	switch method {
	case SourceSwitchUpdate:
		ep, _, _ := config.UpdateSource(root)
		return fmt.Errorf("更新源已固定为服务端主源 %s，不再支持源切换（业主 2026-10-07 定稿）；"+
			"如需自定义，请直接编辑设置文件 %s 的 update.endpoint / update.branch，保存后重启启动器生效。"+
			"注意：取不到就是如实报错，不会自动回退到别的源。", ep, settings)
	case SourceSwitchSelfUpdate:
		ep, _ := config.SelfUpdateSource(root)
		return fmt.Errorf("启动器更新源已固定为发布仓库 %s，不再支持源切换（业主 2026-10-07 定稿）；"+
			"如需自定义，请直接编辑设置文件 %s 的 selfupdate.endpoint / selfupdate.branch，保存后重启启动器生效。"+
			"注意：取不到就是如实报错，不会自动回退到别的源。", ep, settings)
	default:
		return fmt.Errorf("未知的源切换动作 %q：更新源已固定，不再支持源切换。", method)
	}
}
