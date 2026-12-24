// Package config 负责启动器涉及的两个既有配置文件的读写：
//
//   - server/launcher.local.json（client_dir / server_binary）
//   - server/work/dfo-lan/runtime/storage/local.json（数据库与缓存连接信息）
//
// 设计原则（设计文档 §8.1）：字段兼容、**未知字段原样保留**。
// 实现方式：以 map 承载整个文档，只修改目标键后回写，不做结构体投影，
// 避免服务端脚本将来新增字段时被启动器抹掉。
package config

import (
	"errors"
	"bytes"
	"encoding/json"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"sync"

	"dfolauncher/internal/toolpath"
)

// Doc 是一个 JSON 配置文档（无损读写）。
type Doc struct {
	path   string
	m      map[string]any
	exists bool
	// baseline 是 Open 时读到的原始字节（nil = 当时文件不存在）。
	//
	// 用途：**防止"内存里的旧设置整体写回"把别处进程刚写的字段覆盖掉**
	//（2026-10-05 业主真机：更新流程/别的启动器实例写进 launcher.settings.json 的
	// `update.branch` 被旧实例退出时的写回覆写成 `master`，于是服务端源被要求取
	// 只有启动器仓库才有的 master 分支 → 更新页报 HTTP 404）。
	// 写回前比对磁盘现状：变了就**跳过这次写**（宁可少写一次窗口状态，也不许破坏别处的改动）。
	baseline []byte
	// baselineKnown 表示"我们确实记过基线"（Open 到了已存在的文件）。文件一开始就不存在时不设，
	// 免得第一次保存被误判成"别处改过"。
	baselineKnown bool
}

// saveMu 串行化"读 → 改 → 写"整段。
//
// 为什么必须有：这些 API 的形状是 Open（读整份）→ Set → Save（写整份），两个调用方各自
// Open 再各自 Save 时，后写的一方会把先写的那份**整份覆盖**掉。真实并发写者是存在的 ——
// UI 线程（选客户端目录 / 在设置页换更新源）与后台重建协程（写 server_binary）、更新流程协程
// （写 update 段的 channel/follow_latest）会重叠；2026-10-04 的审计里已经用确定性用例复现了
// "两个调用都返回成功、但 client_dir 消失"。
//
// 拿锁的范围是"读改写整段"（见 UpdateSettings / UpdateLauncherFile），不是单次写：
// 只在 Save 里加锁是没用的 —— 丢更新发生在 Open 与 Save 之间。
var saveMu sync.Mutex

// Open 读取 JSON 文档；文件不存在时返回空文档（不报错）。
func Open(path string) (*Doc, error) {
	d := &Doc{path: path, m: map[string]any{}}
	data, err := os.ReadFile(path)
	if err != nil {
		if os.IsNotExist(err) {
			return d, nil
		}
		return nil, err
	}
	d.exists = true
	d.baseline = append([]byte(nil), data...)
	d.baselineKnown = true
	if len(data) > 0 {
		if err := json.Unmarshal(TrimBOM(data), &d.m); err != nil {
			return nil, err
		}
	}
	return d, nil
}

// TrimBOM 去掉 UTF-8 BOM 前缀（没有则原样返回）。
//
// 为什么必须做：这些配置文件的写手不只有启动器 —— 上游 Python 侧读它们时一律用
// encoding="utf-8-sig"（见 launch_local.py / configure_env.py），说明"允许带 BOM"是既有约定；
// 而 PowerShell 5.1 的 `Set-Content -Encoding UTF8`、记事本另存为、手写文件都会写出 BOM。
// encoding/json 遇到前导 BOM 会直接报 `invalid character 'ï'`，整份配置于是**静默读空**。
// 真实故障形态：server/launcher.local.json 带 BOM → client_dir 读不出来（界面显示
// "启动器配置：未配置"），自动发现即使命中目标目录也因 Open 报错而写不回去，
// 表现成"重启后仍然没有自动发现 DFO.exe"，且日志里一个字都没有。
//
// 因此：凡是读**外部可能生成**的 JSON（配置、清单、状态文件）都要先过一遍这里。
func TrimBOM(b []byte) []byte {
	if len(b) >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF {
		return b[3:]
	}
	return b
}

// Exists 报告文件是否已存在。
func (d *Doc) Exists() bool { return d.exists }

// Path 返回文档路径。
func (d *Doc) Path() string { return d.path }

// Get 读取字符串字段（缺失或非字符串时返回空串）。
func (d *Doc) Get(key string) string {
	if v, ok := d.m[key].(string); ok {
		return v
	}
	return ""
}

// GetAny 读取任意字段。
func (d *Doc) GetAny(key string) any { return d.m[key] }

// Set 设置字段。
func (d *Doc) Set(key string, v any) { d.m[key] = v }

// Has 报告字段是否存在。
func (d *Doc) Has(key string) bool {
	_, ok := d.m[key]
	return ok
}

// Save 回写文档（2 空格缩进 + 尾随换行，与既有脚本风格一致）。
//
// 写盘是**原子**的（临时文件 + rename）：这些文件被写坏（半个 JSON、空文件）的后果不是"报错"
// 而是**静默读空** —— 上面 TrimBOM 那段注释记录过同样的故障形态（整份配置读不出来、
// 界面显示"未配置"、日志里一个字都没有）。崩溃/断电/两个写者交错都不该产生半个文件。
func (d *Doc) Save() error {
	saveMu.Lock()
	defer saveMu.Unlock()
	return d.saveLocked()
}

// ErrSettingsChangedOnDisk 表示"这份文档在内存里改过之后，磁盘上的文件又被别的进程改过"。
//
// 这时**不写回**（宁可丢掉本次改动，也不许覆盖别处的更新）。调用方可以据此只记一条日志；
// 需要"合并"的场景请用 UpdateSettings / UpdateLauncherFile（它们在写锁内重读再改）。
var ErrSettingsChangedOnDisk = errors.New("设置文件已被其它进程改写，本次不写回（避免覆盖别处的更新）")

// changedOnDisk 报告"磁盘上的文件与 Open 时读到的基线不同了"。
func (d *Doc) changedOnDisk() bool {
	if !d.baselineKnown {
		return false
	}
	now, err := os.ReadFile(d.path)
	if err != nil {
		// 读不到（被删/被占）：交给写盘那一步去报错，不在这里拦。
		return false
	}
	return !bytes.Equal(now, d.baseline)
}

// saveLocked 在已持有 saveMu 时写盘（供 Save 与 UpdateSettings/UpdateLauncherFile 复用）。
func (d *Doc) saveLocked() error {
	if changed := d.changedOnDisk(); changed {
		return ErrSettingsChangedOnDisk
	}
	data, err := json.MarshalIndent(d.m, "", "  ")
	if err != nil {
		return err
	}
	data = append(data, '\n')
	if err := os.MkdirAll(filepath.Dir(d.path), 0o755); err != nil {
		return err
	}
	if err := writeFileAtomic(d.path, data, 0o644); err != nil {
		return err
	}
	d.exists = true
	// 写成功之后基线跟着更新：后续再保存不会被自己的写入误判成"别处改过"。
	d.baseline = append([]byte(nil), data...)
	d.baselineKnown = true
	return nil
}

// writeFileAtomic 先写同目录临时文件再 rename 覆盖，保证读到的永远是完整 JSON。
//
// rename 失败时（目标被别的程序占着，例如玩家用记事本打开着配置）退回直接覆盖写：
// 内容能写下去比"严格原子"更重要，此时也只剩这一条路。
func writeFileAtomic(path string, data []byte, perm os.FileMode) error {
	tmp := path + ".tmp"
	if err := os.WriteFile(tmp, data, perm); err != nil {
		return err
	}
	if err := os.Rename(tmp, path); err != nil {
		_ = os.Remove(tmp)
		return os.WriteFile(path, data, perm)
	}
	return nil
}

// UpdateLauncherFile 在写锁内对 server/launcher.local.json 做一次"读 → 改 → 写"。
//
// fn 在锁内被调用，应当只修改传入的文档（不要在里面再调 Save/UpdateXxx，会自锁死）。
func UpdateLauncherFile(root string, fn func(*Doc) error) error {
	return updateFile(LauncherPath(root), fn)
}

// updateFile 是 UpdateLauncherFile 的通用形式。
func updateFile(path string, fn func(*Doc) error) error {
	saveMu.Lock()
	defer saveMu.Unlock()
	d, err := Open(path)
	if err != nil {
		return err
	}
	if err := fn(d); err != nil {
		return err
	}
	return d.saveLocked()
}

// ---------- 路径约定 ----------

// LauncherPath 返回 server/launcher.local.json 的路径。
func LauncherPath(root string) string {
	return filepath.Join(root, "server", "launcher.local.json")
}

// StorageDir 返回运行时存储目录。
func StorageDir(root string) string {
	return filepath.Join(root, "server", "work", "dfo-lan", "runtime", "storage")
}

// LocalJSONPath 返回 local.json 的路径。
func LocalJSONPath(root string) string {
	return filepath.Join(StorageDir(root), "local.json")
}

// ---------- 高层便捷 API ----------

// ClientDir 读取 launcher.local.json 的 client_dir，并解析成绝对路径。
//
// 相对路径以 <root>/server 为基准，与服务端脚本 launch_local.py 的 ROOT 一致
// （check.resolveServerPath 也是这个约定）；这样整合包被搬到别的盘或别的机器后
// 配置依然有效。未配置时返回空串，调用方据此提示玩家选择客户端目录。
func ClientDir(root string) string {
	d, err := Open(LauncherPath(root))
	if err != nil {
		return ""
	}
	return resolveClientDir(root, d.Get("client_dir"))
}

// resolveClientDir 把 client_dir 的取值解析成绝对路径；空值返回空串。
func resolveClientDir(root, value string) string {
	if value == "" {
		return ""
	}
	p := filepath.FromSlash(value)
	if !filepath.IsAbs(p) {
		p = filepath.Join(root, "server", p)
	}
	return filepath.Clean(p)
}

// localClientRel 是「客户端就在 <root>/client」时写进配置的相对路径。
// 基准是 server/，所以要先回退一层；与服务端脚本的写法保持一致。
const localClientRel = "../client"

// SetClientDir 写入 client_dir（保留其它字段），并在同一个文件里顺带补齐服务端的硬依赖
// 字段 server_binary（见 EnsureServerBinary）。返回的 fix 非 nil 表示顺带改过
// server_binary，调用方据此记日志；写盘失败时返回 error。
//
// 如果目录正好是标准发布布局的 <root>/client，则写相对路径 ../client 而不是绝对路径：
// 整合包换盘符、换机器后无需任何修正，也不会在配置里留下别的机器的绝对路径。
func SetClientDir(root, dir string) (*ServerBinaryFix, error) {
	d, err := Open(LauncherPath(root))
	if err != nil {
		return nil, err
	}
	value := filepath.ToSlash(dir)
	if abs, err := filepath.Abs(dir); err == nil {
		if samePath(abs, filepath.Join(root, "client")) {
			value = localClientRel
		}
	}
	d.Set("client_dir", value)
	// 写 client_dir 往往就是"启动器第一次建出这份配置"的时刻（上游已停止跟踪该文件），
	// 此时缺 server_binary 会让服务端脚本直接以 KeyError 退出 —— 详见 EnsureServerBinary。
	fix := applyServerBinary(root, d)
	if err := d.Save(); err != nil {
		return nil, err
	}
	return fix, nil
}

// samePath 判断两个路径是否指向同一位置（Windows 下大小写不敏感）。
func samePath(a, b string) bool {
	if a == "" || b == "" {
		return false
	}
	ca, err1 := filepath.Abs(a)
	cb, err2 := filepath.Abs(b)
	if err1 != nil || err2 != nil {
		return false
	}
	ca, cb = filepath.Clean(ca), filepath.Clean(cb)
	if runtime.GOOS == "windows" {
		return strings.EqualFold(ca, cb)
	}
	return ca == cb
}

// HasClientFiles 报告目录是否包含客户端三件套（DFO.exe / Script.pvf / sk.dat）。
func HasClientFiles(dir string) bool {
	if dir == "" {
		return false
	}
	for _, name := range []string{"DFO.exe", "Script.pvf", "sk.dat"} {
		st, err := os.Stat(filepath.Join(dir, name))
		if err != nil || !st.Mode().IsRegular() {
			return false
		}
	}
	return true
}

// DiscoverClient 在若干候选位置自动查找可用的客户端目录（玩家不该被要求理解目录结构）。
// 返回命中的绝对路径；未找到返回空串。
func DiscoverClient(root string) string {
	if root == "" {
		return ""
	}
	candidates := []string{
		filepath.Join(root, "client"),                             // 标准发布布局
		filepath.Join(root, "..", "client"),                       // 同级目录
		filepath.Join(root, "game", "client"),                     // 常见变体
		filepath.Join(root, "server", "work", "dfo_probe_client"), // 开发者布局
	}
	for _, c := range candidates {
		if HasClientFiles(c) {
			if abs, err := filepath.Abs(c); err == nil {
				return filepath.Clean(abs)
			}
			return filepath.Clean(c)
		}
	}
	return ""
}

// ---------- server_binary 维护 ----------

// DefaultServerBinary 是 server_binary 缺失且 launcher.example.json 没给出可用值时
// 的回退值。
//
// ★ 2026-10-01 起，上游把**全量 PVF 直读**定为默认启动模式：`server/README-先看这里.md`
// 明确写 `bin/wireprobe-pvf.exe` 是"2026-10-01 用户确认的全量PVF默认程序……**三个根启动
// 入口默认使用它**"，`configs/pvf-default.json` 固定内层 PVF 的 7ef 源身份；
// 原 `bin/wireprobe-dungeon39.exe` 降级为"历史回退"。
//
// 因此默认值跟随上游一起换成 PVF 程序。注意上游 `server/launcher.example.json` **没有**
// 跟着改（仍写 dungeon39）—— 它只是随包发布的样板、玩家机器上的
// `launcher.local.json` 才是真值，所以这里必须用代码常量兜底，不能只信 example。
// 选取顺序见 pickDefaultServerBinary：声明为旧基准（或未声明）时 PVF 程序优先，
// 声明了其它程序则照旧信声明，最后回退到 LegacyServerBinary 历史基准。
const DefaultServerBinary = "work/dfo-lan/bin/wireprobe-pvf.exe"

// LegacyServerBinary 是 PVF 直读成为默认之前的 39 版归档基准。
//
// 保留它只作**历史回退**：PVF 程序不在盘上、而 39 版还在时（尚未重新构建的旧整合包），
// 继续用 39 版能起服，比直接报"服务端程序缺失"更友好。它同时也是
// launcher.example.json 在新布局前的旧声明值。
const LegacyServerBinary = "work/dfo-lan/bin/wireprobe-dungeon39.exe"

// ExamplePath 返回 server/launcher.example.json 的路径（上游随包发布的配置样板）。
func ExamplePath(root string) string {
	return filepath.Join(root, "server", "launcher.example.json")
}

// ResolveServerPath 把以 server/ 为基准的相对路径解析成绝对路径；绝对路径原样返回。
//
// 基准与两份服务端脚本的 ROOT 一致：launch_local.py 里
// PROJECT=<root>/server/work/dfo-lan、ROOT=PROJECT.parent.parent=<root>/server，
// 所以配置里的 `work/dfo-lan/bin/x.exe` 指的是 `<root>/server/work/dfo-lan/bin/x.exe`。
func ResolveServerPath(root, p string) string {
	if p == "" {
		return ""
	}
	pp := filepath.FromSlash(p)
	if filepath.IsAbs(pp) {
		return filepath.Clean(pp)
	}
	return filepath.Join(root, "server", pp)
}

// ServerBinaryFix 描述一次 server_binary 维护动作，供调用方写日志。
type ServerBinaryFix struct {
	Old    string // 原值（字段缺失时为空串）
	New    string // 改写后的值
	Reason string // 为什么改：缺失 / 指向的文件不存在
}

// SetServerBinary 把 server_binary 显式写成指定值（相对 server/ 的路径），返回本次改动；
// 值本来就一致时返回 nil。
//
// 与 EnsureServerBinary 的分工：那个负责"缺失/失效时兜底成默认值"，本函数用于**主动切换**
// —— 典型场景是用包内 Go 编出候选版后切到它（见 internal/serverbuild）。调用方负责在日志里
// 说明切换原因。
func SetServerBinary(root, rel string) (*ServerBinaryFix, error) {
	if root == "" || rel == "" {
		return nil, nil
	}
	d, err := Open(LauncherPath(root))
	if err != nil {
		return nil, err
	}
	cur := d.Get("server_binary")
	if cur == rel {
		return nil, nil
	}
	d.Set("server_binary", rel)
	if err := d.Save(); err != nil {
		return nil, err
	}
	return &ServerBinaryFix{Old: cur, New: rel}, nil
}

// EnsureServerBinary 保证 server/launcher.local.json 的 server_binary 是一个**能用**的
// 值；已经是有效值时一律不动（尊重玩家/发布方自己指定的服务端程序）。返回的 fix 非 nil
// 表示文件被改写，调用方据此记一条日志。
//
// 为什么必须有这一步：server_binary 是服务端脚本的硬依赖 —— launch_local.py 第 129 行
// 直接取 `local["server_binary"]`，取不到就是 KeyError，被 main() 打印成
// `ERROR: 'server_binary'` 并以 exit status 1 结束，玩家看到的就是"启动失败"。
// 而上游 115us 于 ef35db8 用 `git rm --cached` 停止跟踪这个文件（它本就是"每人本地"的
// 配置），于是**通过 git 获取整合包的机器上根本没有这个文件**，这份配置完全由启动器
// 自己建；启动器此前只写 client_dir，建出来的文件缺 server_binary，玩家一点「开始游戏」
// 就必失败（实测故障：面板日志尾部只有 `[启动] ERROR: 'server_binary'`）。
//
// 文件不存在时什么都不做（不凭空造出配置）：那种情况由「自动发现客户端」路径负责创建
// 文件并写 client_dir，随后本函数自然会把 server_binary 补齐。
func EnsureServerBinary(root string) (*ServerBinaryFix, error) {
	if root == "" {
		return nil, nil
	}
	d, err := Open(LauncherPath(root))
	if err != nil {
		return nil, err
	}
	if !d.Exists() {
		return nil, nil
	}
	fix := applyServerBinary(root, d)
	if fix == nil {
		return nil, nil
	}
	if err := d.Save(); err != nil {
		return nil, err
	}
	return fix, nil
}

// ServerBinaryRel 读取 launcher.local.json 里声明的 server_binary（未配置时返回空串）。
//
// 与 check 包的读取口径一致：只读声明值，不回退到默认值 —— 调用方若需要"实际会用哪个
// 程序"，应当用 EnsureServerBinary 或 HasUsableServerBinary 先确保配置可用。
func ServerBinaryRel(root string) string {
	if root == "" {
		return ""
	}
	d, err := Open(LauncherPath(root))
	if err != nil || !d.Exists() {
		return ""
	}
	return strings.TrimSpace(d.Get("server_binary"))
}

// applyServerBinary 就地把 server_binary 修正为可用值；无需改动时返回 nil（不写盘）。
//
// 值已经等于默认值、但那个文件仍不在盘上时不做任何事（返回 nil）：改写没有意义，
// 反复重写文件反而会掩盖现场；这种"盘上没有可用服务端程序"的情况由启动流程就地编译
// （见 cmd/launcher 的 autoPrepare），体检里那一项只报 info、写明"会自动编译"，
// 不再以 error 吓玩家去手动处理。
func applyServerBinary(root string, d *Doc) *ServerBinaryFix {
	cur := d.Get("server_binary")
	next, reason := serverBinaryValue(root, cur)
	if reason == "" || next == cur {
		return nil
	}
	d.Set("server_binary", next)
	return &ServerBinaryFix{Old: cur, New: next, Reason: reason}
}

// serverBinaryValue 决定 server_binary 该取什么值；reason 为空表示现值可用。
func serverBinaryValue(root, cur string) (string, string) {
	if cur != "" && isFile(ResolveServerPath(root, cur)) {
		return cur, ""
	}
	if cur == "" {
		return pickDefaultServerBinary(root), "缺失"
	}
	return pickDefaultServerBinary(root), "指向的文件不存在"
}

// HasUsableServerBinary 报告「当前配置指向的服务端程序是否在盘上」。
//
// 与 serverBinaryValue 同源：先看 launcher.local.json 的显式取值，为空或指向不存在的
// 文件时再按默认候选（PVF 直读优先）判断。调用方用它在启动前决定"要不要就地编译"。
func HasUsableServerBinary(root string) bool {
	if root == "" {
		return false
	}
	cur := ""
	if d, err := Open(LauncherPath(root)); err == nil {
		cur = d.Get("server_binary")
	}
	next, reason := serverBinaryValue(root, cur)
	return reason == "" && isFile(ResolveServerPath(root, next))
}

// pickDefaultServerBinary 挑选默认服务端程序：**发布方声明优先**，但识别"声明是旧值、
// 盘上已有新的 PVF 直读程序"这一过渡期情形。
//
// 契约保持：`launcher.example.json` 是随包发布的样板，发布方换默认服务端程序时启动器
// 应自动跟随、无需改代码（见 config_test.TestEnsureServerBinaryPrefersExample）。
//
// 2026-10-01 的过渡期例外：上游把 `bin/wireprobe-pvf.exe`（全量 PVF 直读）定为默认程序、
// 却**没有同步改** `launcher.example.json`（仍写 dungeon39 历史基准）。若原样"信声明"，
// 新装/缺 server_binary 的机器会被写成 39 版、跑 JSON 模式，与上游默认行为背离。
// 因此当声明恰好等于**旧基准**且盘上存在 PVF 程序时，改用 PVF 程序 —— 只对这一个已知
// 旧值破例，不改变"发布方声明任意其它程序优先"的一般契约。
//
// 都取不到时返回首个候选，让服务端脚本报 "Missing dependency: <路径>"，
// 比 KeyError 可诊断。
func pickDefaultServerBinary(root string) string {
	var declared string
	if ex, err := Open(ExamplePath(root)); err == nil {
		declared = strings.TrimSpace(ex.Get("server_binary"))
	}
	// staleLegacy 为真表示"声明是旧基准"（或压根没声明）：此时 PVF 程序才是当前默认。
	staleLegacy := declared == "" || declared == LegacyServerBinary
	cands := make([]string, 0, 3)
	if staleLegacy {
		cands = append(cands, DefaultServerBinary)
		// 声明虽旧，仍留在候选里：旧整合包上只有 39 版可用时也不会挑空。
		if declared != "" {
			cands = append(cands, declared)
		}
	} else {
		// 发布方明确声明了别的程序：照常优先（保持原契约）。
		cands = append(cands, declared, DefaultServerBinary)
	}
	cands = append(cands, LegacyServerBinary)
	for _, c := range cands {
		if isFile(ResolveServerPath(root, c)) {
			return c
		}
	}
	return cands[0]
}

// ---------- 便携 Go 工具链 ----------

// GoExe 返回可用的 Go 工具链路径：优先整合包自带的 tools/go，其次 PATH 中的 go。
//
// 为什么需要它：服务端源码在仓库里，编译产物 bin/*.exe 却不在（server/work/dfo-lan/.gitignore
// 排除 /bin/）。玩家更新源码后盘上仍是旧程序，一旦源码新增命令行参数，启动脚本按"配置文件
// 存在"追加参数就会让旧程序直接退出（flag provided but not defined → exit status 1）。
// 有了这个路径，启动器就能用包内的 Go 就地编译出与源码匹配的服务端程序。
// 找不到返回空串（调用方据此退化成"移出配置"的兼容方式）。
func GoExe(root string) string {
	if root == "" {
		return ""
	}
	if p := toolpath.GoExe(root); isFile(p) {
		return p
	}
	if p, err := exec.LookPath("go"); err == nil {
		return p
	}
	return ""
}

// isFile 报告路径是否存在且为普通文件。
func isFile(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.Mode().IsRegular()
}
