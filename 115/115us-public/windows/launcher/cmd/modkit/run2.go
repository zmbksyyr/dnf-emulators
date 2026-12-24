package main

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"strings"

	"dfolauncher/internal/modkit"
)

// 本文件是四层（schema 2）的 CLI 实现。v1 的扁平路径仍保留在 main.go 里，
// 但四层入口是**唯一推荐入口**：包只接受带组织文件的 zip。
//
// 退出码约定（与既有 modkit 一致）：0 成功，1 错误，2 冲突/阻断。

// openModPackage 按"先 zip 后目录"的顺序打开一个包并返回四层清单。
//
// 默认只接受 zip（业主 2026-10-06 口径）；--allow-dir 放行目录形态，
// 仅用于开发自测，并在输出里显式提示。
func openModPackage(modPath string, allowDir bool) (*modkit.Manifest2, error) {
	if strings.TrimSpace(modPath) == "" {
		return nil, fmt.Errorf("缺少 --mod（指向 mod 包 .zip）")
	}
	info, err := os.Stat(modPath)
	if err != nil {
		return nil, err
	}
	if info.IsDir() {
		if !allowDir {
			return nil, fmt.Errorf("%s 是目录：四层引擎只接受带组织文件的 zip 包"+
				"（开发自测可加 --allow-dir）", modPath)
		}
		fmt.Fprintln(os.Stderr, "提示：正在以**目录形态**读取包（开发自测用，正式分发请打包成 zip）")
	}
	return modkit.LoadPackage(modPath, allowDir)
}

func resolveRoot(explicit string) string {
	if strings.TrimSpace(explicit) != "" {
		return explicit
	}
	// 默认：从可执行文件位置向上找一个含 server/work/dfo-lan 的目录。
	if exe, err := os.Executable(); err == nil {
		d := filepath.Dir(exe)
		for i := 0; i < 4; i++ {
			if isLauncherRoot(d) {
				return d
			}
			d = filepath.Dir(d)
		}
	}
	if wd, err := os.Getwd(); err == nil {
		return wd
	}
	return "."
}

func isLauncherRoot(dir string) bool {
	st, err := os.Stat(filepath.Join(dir, "server", "work", "dfo-lan", "go.mod"))
	return err == nil && !st.IsDir()
}

// ---------------------------------------------------------------------------
// verify
// ---------------------------------------------------------------------------

func cmdVerify2(args []string) error {
	fs := newVerifyFlags()

	if err := fs.Parse(args); err != nil {
		return err
	}
	m, err := openModPackage(*verifyMod, *verifyAllowDir)
	if err != nil {
		return err
	}
	info := map[string]any{
		"ok":          true,
		"id":          m.ID,
		"name":        m.Name,
		"version":     m.Version,
		"schema":      m.Schema,
		"package":     m.PackagePath(),
		"packageSHA":  m.PackageSHA(),
		"layers":      m.Layers.Present(),
		"permissions": m.Permissions,
		"requires":    m.Requires,
	}
	if *verifyJSON {
		b, _ := json.MarshalIndent(info, "", "  ")
		fmt.Println(string(b))
		return nil
	}
	fmt.Printf("清单 OK：%s（%s）v%s\n", m.ID, m.Name, m.Version)
	fmt.Printf("包：%s\n", m.PackagePath())
	fmt.Printf("包指纹：%s\n", m.PackageSHA())
	fmt.Printf("层：%s\n", strings.Join(m.Layers.Present(), " / "))
	fmt.Printf("权限：%s\n", strings.Join(m.Permissions, " / "))
	if len(m.Requires) > 0 {
		fmt.Printf("依赖：%s\n", strings.Join(m.Requires, " / "))
	}
	fmt.Println("组织文件、包内路径、每一条 source 的 size/sha256 均已核对通过。")
	return nil
}

// ---------------------------------------------------------------------------
// plan
// ---------------------------------------------------------------------------

func cmdPlan2(args []string) error {
	fs := newPlanFlags()

	if err := fs.Parse(args); err != nil {
		return err
	}
	if *planClient == "" {
		return fmt.Errorf("缺少 --client")
	}
	m, err := openModPackage(*planMod, *planAllowDir)
	if err != nil {
		return err
	}
	reg, err := modkit.LoadRegistry(*planClient)
	if err != nil {
		return err
	}
	p, err := modkit.BuildLayerPlanWithRoot(m, *planClient, reg, resolveRoot(*planRoot))
	if err != nil {
		return err
	}
	_ = resolveRoot(*planRoot) // 只用于校验能力；planServer 自己解析
	for _, line := range p.Format() {
		fmt.Println(line)
	}
	if p.Blocked() {
		os.Exit(2)
	}
	return nil
}

// ---------------------------------------------------------------------------
// install
// ---------------------------------------------------------------------------

func cmdInstall2(args []string) error {
	fs := newInstallFlags()

	if err := fs.Parse(args); err != nil {
		return err
	}
	if *installClient == "" {
		return fmt.Errorf("缺少 --client")
	}
	m, err := openModPackage(*installMod, *installAllowDir)
	if err != nil {
		return err
	}
	opts := &modkit.LayerOptions{
		DryRun:          *installDryRun,
		PwshPath:        *installPwsh,
		TimeoutMin:      *installTimeout,
		Root:            resolveRoot(*installRoot),
		SkipVerifyBuild: *installSkipVfy,
		Emit:            emitToStdout,
	}
	res, err := modkit.InstallLayers(*installClient, m, opts)
	if res != nil {
		for _, line := range res.Lines {
			fmt.Println(line)
		}
	}
	if err != nil {
		return err
	}
	return nil
}

// ---------------------------------------------------------------------------
// uninstall
// ---------------------------------------------------------------------------

func cmdUninstall2(args []string) error {
	fs := newUninstallFlags()

	if err := fs.Parse(args); err != nil {
		return err
	}
	if *uninstallClient == "" || *uninstallID == "" {
		return fmt.Errorf("缺少 --client 或 --id")
	}
	res, err := modkit.UninstallLayers(*uninstallClient, *uninstallID, &modkit.UninstallOptions{
		DryRun: *uninstallDryRun,
		Root:   resolveRoot(*uninstallRoot),
		Force:  *uninstallForce,
		Emit:   emitToStdout,
	})
	if res != nil {
		for _, line := range res.Lines {
			fmt.Println(line)
		}
	}
	return err
}

// ---------------------------------------------------------------------------
// layers：把引擎认识的四层接口打印出来（mod 作者与操作者的权威清单）
// ---------------------------------------------------------------------------

func cmdLayers(args []string) error {
	fs := newLayersFlags()

	if err := fs.Parse(args); err != nil {
		return err
	}
	type opView struct {
		Kind  string `json:"kind"`
		Extra string `json:"extra,omitempty"`
	}
	out := map[string]any{}
	out["layers"] = modkit.AllLayers
	out["clientKinds"] = modkit.ClientOpKinds
	out["pvfKinds"] = modkit.PVFOpKinds
	out["resourceKinds"] = modkit.ResOpKinds
	points := make([]map[string]any, 0, len(modkit.HookPoints))
	names := make([]string, 0, len(modkit.HookPoints))
	for n := range modkit.HookPoints {
		names = append(names, n)
	}
	sort.Strings(names)
	for _, n := range names {
		p := modkit.HookPoints[n]
		points = append(points, map[string]any{"name": p.Name, "when": p.When, "allowedHostOps": p.Allowed})
	}
	out["serverHookPoints"] = points
	out["hostOps"] = modkit.HostOpNames()
	out["permissions"] = []string{
		modkit.PermFileWrite, modkit.PermExePatch, modkit.PermExecScript,
		modkit.PermServerHook, modkit.PermServerScript, modkit.PermPVFMerge,
		modkit.PermResourceNPK, modkit.PermResourceIndex,
	}
	out["serverModDir"] = modkit.ServerModsDir
	if *layersJSON {
		b, _ := json.MarshalIndent(out, "", "  ")
		fmt.Println(string(b))
		return nil
	}
	fmt.Println("四层：", strings.Join(modkit.AllLayers, " / "))
	fmt.Println()
	fmt.Println("client 层 kind：", strings.Join(modkit.ClientOpKinds, " / "))
	fmt.Println("pvf 层 kind：   ", strings.Join(modkit.PVFOpKinds, " / "))
	fmt.Println("resource 层 kind：", strings.Join(modkit.ResOpKinds, " / "))
	fmt.Println()
	fmt.Println("服务端钩子点（mod 只能声明这里已有的钩子名）：")
	for _, n := range names {
		p := modkit.HookPoints[n]
		fmt.Printf("  %-18s %s\n", p.Name, p.When)
		if len(p.Allowed) > 0 {
			fmt.Printf("  %-18s   可用宿主机操作：%s\n", "", strings.Join(p.Allowed, ", "))
		} else {
			fmt.Printf("  %-18s   不允许任何宿主机操作（只能读自己声明的数据）\n", "")
		}
	}
	fmt.Println()
	fmt.Println("宿主机操作（服务端暴露给 mod 的全部能力）：", strings.Join(modkit.HostOpNames(), " / "))
	fmt.Println()
	fmt.Println("服务端层落位目录：服务端模块内", modkit.ServerModsDir+"/<mod-id>/")
	return nil
}

// ---------------------------------------------------------------------------
// migrate：旧扁平清单 → 四层清单
// ---------------------------------------------------------------------------

func cmdMigrate(args []string) error {
	fs := newMigrateFlags()

	if err := fs.Parse(args); err != nil {
		return err
	}
	if *migrateIn == "" || *migrateOut == "" {
		return fmt.Errorf("缺少 --mod 或 --out")
	}
	v1, err := modkit.LoadManifestLegacy(*migrateIn)
	if err != nil {
		return err
	}
	m2, err := modkit.MigrateV1ToV2(v1)
	if err != nil {
		return err
	}
	b, err := json.MarshalIndent(m2, "", "  ")
	if err != nil {
		return err
	}
	if err := os.WriteFile(*migrateOut, append(b, '\n'), 0o644); err != nil {
		return err
	}
	fmt.Printf("已写出 %s\n", *migrateOut)
	fmt.Println("下一步（迁移只做结构搬家，语义要你确认）：")
	fmt.Println("  1) 检查分层是否正确：原 script 挂载一律迁到了 pvf 层；")
	fmt.Println("  2) 补齐 permissions（缺哪个会被 verify 直接指出来）；")
	fmt.Println("  3) 按四层目录重新打包：mod.json 放根，内容放 server/ pvf/ client/ resource/；")
	fmt.Println("  4) modkit verify --mod <新包.zip> 通过后再装。")
	return nil
}
