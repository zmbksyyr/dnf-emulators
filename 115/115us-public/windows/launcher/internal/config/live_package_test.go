package config

import (
	"os"
	"testing"
)

// integrationRoot 是业主现场那台机器上的整合包目录（自检用；不存在就跳过）。
const integrationRoot = `C:\Game\dof\115us\115`

// TestLiveIntegrationPackageWiring 对着**真实整合包**核对"这次生效的是哪个源"。
//
// 为什么值得留一条：配置里同时有 update 段与 selfupdate 段，而"发布仓库侧"到底读哪一段是
// 由 sourceField 的优先级决定的（update 段优先）。业主改了设置文件之后，这条用例能立刻说出
// "服务端侧/自更新侧各自实际用的是哪一个源"，避免"我改的是 A 段、生效的是 B 段"这种只有玩家
// 才会遇到的事故。
//
// 业主 2026-10-07 定稿"更新源固定为主源、其它源删除、不再支持自动回退"之后，这里不再有
// 备用源可比 —— 只核对两端各自生效的唯一源，并且它们必须是各自的内置主源（除非玩家自定义）。
//
// 整合包不在本机（或还没配置）时跳过 —— 它不是单测环境的一部分。
func TestLiveIntegrationPackageWiring(t *testing.T) {
	if _, err := os.Stat(SettingsPath(integrationRoot)); err != nil {
		t.Skipf("本机没有整合包设置文件（%s）：跳过", SettingsPath(integrationRoot))
	}
	ep, br := ReleaseSource(integrationRoot)
	sep, sbr := SelfUpdateSource(integrationRoot)
	t.Logf("服务端侧（依赖清单/预编译包）源=%s @ %s", ep, br)
	t.Logf("启动器自更新侧            源=%s @ %s", sep, sbr)
	if ep == "" || br == "" {
		t.Fatalf("整合包的服务端侧源没解析出来：%q@%q", ep, br)
	}
	if sep == "" || sbr == "" {
		t.Fatalf("整合包的自更新侧源没解析出来：%q@%q", sep, sbr)
	}
	// 业主要求的固定主源：除非玩家自己改过设置，否则两端读到的必须就是这两项。
	if ep != defaultUpdateEndpoint && !t.Failed() {
		t.Logf("提示：本机服务端侧源已被自定义为 %s（内置主源是 %s）", ep, defaultUpdateEndpoint)
	}
	if sep != defaultSelfUpdateEndpoint && !t.Failed() {
		t.Logf("提示：本机自更新侧源已被自定义为 %s（内置主源是 %s）", sep, defaultSelfUpdateEndpoint)
	}
}
