package modtool

import (
	"context"
	"fmt"
	"os"
	"path/filepath"
)

// 汉化启动宿主：把 localization.dll 注入客户端的那一对文件。文件名与内置清单里的条目一致
// （见 bundle.go 的 required 表），所以要改名字就必须同时改清单。
//
// 2026-10-05 起「开始游戏」不再由启动器 exec 客户端，而是走服务端编排程序
// （`dfolauncher launch --root <包根>`，与整合包两条路线脚本同一条路）。汉化要生效，就必须让
// 编排程序改走这个宿主 —— 通道是环境变量 DFO_CLIENT_WRAPPER / DFO_CLIENT_WRAPPER_DLL
// （键名只定义在启动器 internal/run 的 clientWrapperEnvKey 与服务端 internal/launcher 里）：
// 宿主自己起客户端并把 `READY <游戏客户端 pid>` 写到 stdout，与 StartClient 是同一份协议。
const (
	wrapperHostName = "localization-host.exe"
	wrapperDLLName  = "localization.dll"
)

// Wrapper 是"把汉化 dll 注入客户端"要用的两个绝对路径。
type Wrapper struct {
	Host string // localization-host.exe
	DLL  string // localization.dll
}

// Ready 报告这一对文件是否都在盘上（都是普通文件）。
func (w Wrapper) Ready() bool {
	return wrapperRegularFile(w.Host) && wrapperRegularFile(w.DLL)
}

// WrapperPaths 报告汉化启动宿主与 dll 现在的落地情况（只读盘，不下载、不部署、不改启用状态）。
//
// 未启用汉化时返回零值 + nil：调用方据此**不**注入任何包装变量 —— 未启用汉化时的启动行为
// 与没有汉化这套东西时逐字相同。
func WrapperPaths(client string) (Wrapper, error) {
	if !RuntimeEnabled(client) {
		return Wrapper{}, nil
	}
	dir := runtimeDir(client)
	pair := Wrapper{
		Host: filepath.Join(dir, wrapperHostName),
		DLL:  filepath.Join(dir, wrapperDLLName),
	}
	if !pair.Ready() {
		return Wrapper{}, fmt.Errorf("汉化启动宿主尚未就位：%s", dir)
	}
	return pair, nil
}

// EnsureWrapper 保证汉化启动宿主与 dll 就位并返回它们的路径；未启用汉化时什么都不做。
//
// 正常路径上资源在「MOD 工具」页启用汉化时就下载并解压好了（见 cmd/launcher 的 mods.set
// 分支），这里只做几次 stat。会走到补齐分支的只有三种情形：资源包被删、客户端目录被复制到
// 另一台机器、上次解压不完整 —— 都按与启用时**同一套代码**处理：先要资源包（缺就按
// endpoint/branch 下载），再由 prepareRuntime 逐项核哈希后解压。
//
// ctx 必须带超时：这一步跑在「开始游戏」的启动流程里，资源包约 66 MB，不能无限等
// （调用方给的预算见 run.localizationEnsureTimeout）。
//
// 只有一个源：业主 2026-10-07 已移除"资源包取不到就改用备用源重取"那条路
// （EnsureWrapperWithFallback 已删除），取不到就如实报错。
func EnsureWrapper(ctx context.Context, client, endpoint, branch string, progress func(done, total int64)) (Wrapper, error) {
	if !RuntimeEnabled(client) {
		return Wrapper{}, nil
	}
	if pair, err := WrapperPaths(client); err == nil {
		return pair, nil
	}
	if !BundleReady(client) {
		if _, err := EnsureBundle(ctx, client, endpoint, branch, progress); err != nil {
			return Wrapper{}, err
		}
	}
	// 与 StartClient / enableRuntime 同一把锁、同一个准备流程：游戏在跑时 prepareRuntime 会
	// 明确拒绝，绝不会一边玩游戏一边改写资源。
	operation.Lock()
	_, err := prepareRuntime(client)
	operation.Unlock()
	if err != nil {
		return Wrapper{}, err
	}
	pair, err := WrapperPaths(client)
	if err != nil {
		return Wrapper{}, fmt.Errorf("汉化资源解压后启动宿主仍不完整：%w", err)
	}
	return pair, nil
}

// wrapperRegularFile 报告 path 是不是一个普通文件（与 bundleMatches 同一口径的只读判断）。
func wrapperRegularFile(path string) bool {
	info, err := os.Stat(path)
	return err == nil && info.Mode().IsRegular()
}
