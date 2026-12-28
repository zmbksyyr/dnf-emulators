package modkit

import (
	"archive/zip"
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"io"
	"os"
	"path"
	"path/filepath"
	"sort"
	"strings"
)

// Package 是**一个 mod 包**的只读视图。
//
// # 只接受"带组织文件的 zip"（业主 2026-10-06 定调）
//
// 正式分发形态只有一种：一个 zip，根目录必须有组织文件 `mod.json`（schema 2），
// 按层分子目录。目录形态**只在开发/自测时**由 OpenPackage 的 allowDir 参数放行，
// CLI 默认不接受，避免"看起来能装但其实不是分发格式"的混乱。
//
// 包内布局（约定即校验）：
//
//	mod.json                 组织文件（必需，schema 2）
//	README.md                可选
//	server/                  服务端层：Go 包 + hooks 声明（清单里声明）
//	pvf/                     PVF 层：.ps1 脚本与 kit
//	client/                  客户端层：整文件 / EXE 补丁
//	resource/                资源层：整 NPK 与条目 .img
//
// 约定校验做两件事：① 组织文件必须在根；② 清单里出现的每一层的目录必须存在
// （除非该层动作的 source 全部指向别的层目录——当前不支持跨层引用，故必须存在）。
type Package struct {
	Path    string // zip 或目录的绝对路径
	Dir     bool   // true = 目录形态（开发用）
	SHA256  string // zip 文件哈希；目录形态为组织文件哈希
	Size    int64  // 包文件字节数
	zr      *zip.ReadCloser
	members map[string]struct{} // zip 内全部成员（正斜杠、相对根）
}

// OpenPackage 打开一个 mod 包。allowDir 为 true 时允许目录形态（开发/自测）。
func OpenPackage(p string, allowDir bool) (*Package, error) {
	abs, err := filepath.Abs(p)
	if err != nil {
		return nil, err
	}
	info, err := os.Stat(abs)
	if err != nil {
		return nil, fmt.Errorf("包不存在：%w", err)
	}
	if info.IsDir() {
		if !allowDir {
			return nil, fmt.Errorf("只接受带组织文件的 zip 包（%s 是目录；开发自测请用 --allow-dir）", abs)
		}
		man := filepath.Join(abs, ManifestFile)
		sum, size, err := FileSHA256(man)
		if err != nil {
			return nil, fmt.Errorf("目录形态的包缺少根组织文件 %s：%w", ManifestFile, err)
		}
		return &Package{Path: abs, Dir: true, SHA256: sum, Size: size}, nil
	}
	if !strings.EqualFold(filepath.Ext(abs), ".zip") {
		return nil, fmt.Errorf("只接受 .zip 形式的 mod 包（收到 %s）", filepath.Base(abs))
	}
	zr, err := zip.OpenReader(abs)
	if err != nil {
		return nil, fmt.Errorf("zip 打开失败：%w", err)
	}
	sum, size, err := FileSHA256(abs)
	if err != nil {
		zr.Close()
		return nil, err
	}
	members := make(map[string]struct{}, len(zr.File))
	for _, f := range zr.File {
		name := cleanZipName(f.Name)
		if name == "" {
			continue
		}
		if strings.HasSuffix(f.Name, "/") {
			members[name+"/"] = struct{}{}
			continue
		}
		members[name] = struct{}{}
	}
	return &Package{Path: abs, SHA256: sum, Size: size, zr: zr, members: members}, nil
}

// Close 释放 zip 句柄。目录形态为空操作。
func (p *Package) Close() error {
	if p == nil || p.zr == nil {
		return nil
	}
	err := p.zr.Close()
	p.zr = nil
	return err
}

// cleanZipName 归一化 zip 成员名并**拒绝路径逃逸**（zip-slip）。
// 返回空串表示这个名字不许用。
func cleanZipName(name string) string {
	n := strings.ReplaceAll(name, "\\", "/")
	n = strings.TrimPrefix(n, "./")
	if n == "" || strings.HasPrefix(n, "/") || strings.Contains(n, "..") {
		return ""
	}
	if len(n) >= 2 && n[1] == ':' {
		return "" // 盘符
	}
	cleaned := path.Clean(n)
	if cleaned == "." || strings.HasPrefix(cleaned, "../") {
		return ""
	}
	return cleaned
}

// Has 报告包内是否存在某个成员（正斜杠相对路径）。
func (p *Package) Has(rel string) bool {
	if p == nil {
		return false
	}
	rel = cleanZipName(rel)
	if rel == "" {
		return false
	}
	if p.Dir {
		_, err := os.Stat(filepath.Join(p.Path, filepath.FromSlash(rel)))
		return err == nil
	}
	_, ok := p.members[rel]
	return ok
}

// Members 返回包内全部成员（稳定排序）。目录形态返回实际文件列表。
func (p *Package) Members() ([]string, error) {
	if p == nil {
		return nil, fmt.Errorf("包未打开")
	}
	if !p.Dir {
		out := make([]string, 0, len(p.members))
		for name := range p.members {
			if strings.HasSuffix(name, "/") {
				continue
			}
			out = append(out, name)
		}
		sort.Strings(out)
		return out, nil
	}
	var out []string
	err := filepath.Walk(p.Path, func(full string, info os.FileInfo, err error) error {
		if err != nil {
			return err
		}
		if info.IsDir() {
			return nil
		}
		rel, err := filepath.Rel(p.Path, full)
		if err != nil {
			return err
		}
		out = append(out, filepath.ToSlash(rel))
		return nil
	})
	if err != nil {
		return nil, err
	}
	sort.Strings(out)
	return out, nil
}

// HashOf 计算包内某个成员的 sha256 与字节数。
func (p *Package) HashOf(rel string) (string, int64, error) {
	r, size, err := p.Open(rel)
	if err != nil {
		return "", 0, err
	}
	defer r.Close()
	h := sha256.New()
	n, err := io.Copy(h, r)
	if err != nil {
		return "", 0, err
	}
	if n != size {
		return "", 0, fmt.Errorf("读取 %s 时长度不一致：读到 %d，清单声明 %d", rel, n, size)
	}
	return hex.EncodeToString(h.Sum(nil)), size, nil
}

// Open 打开包内一个成员用于读取，并返回它的声明字节数。
func (p *Package) Open(rel string) (io.ReadCloser, int64, error) {
	if p == nil {
		return nil, 0, fmt.Errorf("包未打开")
	}
	rel = cleanZipName(rel)
	if rel == "" {
		return nil, 0, fmt.Errorf("包内路径非法：%q", rel)
	}
	if p.Dir {
		full := filepath.Join(p.Path, filepath.FromSlash(rel))
		st, err := os.Stat(full)
		if err != nil {
			return nil, 0, fmt.Errorf("包内缺少 %s：%w", rel, err)
		}
		if st.IsDir() {
			return nil, 0, fmt.Errorf("包内 %s 是目录，不是文件", rel)
		}
		f, err := os.Open(full)
		if err != nil {
			return nil, 0, err
		}
		return f, st.Size(), nil
	}
	for _, f := range p.zr.File {
		if cleanZipName(f.Name) == rel && !strings.HasSuffix(f.Name, "/") {
			rc, err := f.Open()
			if err != nil {
				return nil, 0, err
			}
			return rc, int64(f.UncompressedSize64), nil
		}
	}
	return nil, 0, fmt.Errorf("包内缺少 %s", rel)
}

// ManifestBytes 读取根组织文件。
func (p *Package) ManifestBytes() ([]byte, error) {
	r, _, err := p.Open(ManifestFile)
	if err != nil {
		return nil, fmt.Errorf("包根缺少组织文件 %s：%w", ManifestFile, err)
	}
	defer r.Close()
	b, err := io.ReadAll(r)
	if err != nil {
		return nil, err
	}
	if len(b) == 0 {
		return nil, fmt.Errorf("组织文件 %s 为空", ManifestFile)
	}
	return b, nil
}

// LoadPackage 打开包、读组织文件、按 schema 解析并做**包级约定校验**。
//
// allowDir 只影响是否接受目录形态；包级约定（组织文件在根、声明层的目录存在、
// 清单声明的包内源文件确实在包里）在两种形态下都强制。
//
// 包内资源的 size/sha256 **不再强制一致**（业主 2026-10-06）：不符只记一条提示
// （见 verifyPackageContent 与 Manifest2.Warnings），安装照走 —— 提示会一路带到
// 计划与安装输出里。
func LoadPackage(p string, allowDir bool) (*Manifest2, error) {
	pkg, err := OpenPackage(p, allowDir)
	if err != nil {
		return nil, err
	}
	raw, err := pkg.ManifestBytes()
	if err != nil {
		pkg.Close()
		return nil, err
	}
	schema, err := SchemaOf(raw)
	if err != nil {
		pkg.Close()
		return nil, err
	}
	if schema != Schema2 {
		pkg.Close()
		if schema == Schema {
			return nil, fmt.Errorf("包 %s 是旧 schema %d 的扁平清单；"+
				"四层引擎只接受 schema %d（可用 modkit migrate 转换后重新打包）",
				filepath.Base(p), schema, Schema2)
		}
		return nil, fmt.Errorf("包 %s 的组织文件 schema %d 不被支持", filepath.Base(p), schema)
	}
	m, err := LoadManifest2(raw, pkg.Path+"!/"+ManifestFile)
	if err != nil {
		pkg.Close()
		return nil, err
	}
	m.pkg = pkg.Path
	m.pkgSHA = pkg.SHA256
	m.fromDir = pkg.Dir

	if err := verifyPackageLayout(pkg, m); err != nil {
		pkg.Close()
		return nil, err
	}
	warns, err := verifyPackageContent(pkg, m)
	if err != nil {
		pkg.Close()
		return nil, err
	}
	m.pkgWarnings = warns
	pkg.Close()
	return m, nil
}

// verifyPackageLayout 校验"按约定组织"：清单声明的每一层，包内必须有对应目录。
func verifyPackageLayout(pkg *Package, m *Manifest2) error {
	for _, layer := range m.Layers.Present() {
		dir := LayerDir(layer)
		if !pkg.Has(dir+"/") && !pkgHasPrefix(pkg, dir+"/") {
			return fmt.Errorf("包内缺少 %s 层目录（清单声明了 %s 层）", dir, layer)
		}
	}
	return nil
}

// pkgHasPrefix 判断包内是否有以某前缀开头的成员（zip 里目录条目未必显式存在）。
func pkgHasPrefix(pkg *Package, prefix string) bool {
	if pkg.Dir {
		st, err := os.Stat(filepath.Join(pkg.Path, filepath.FromSlash(strings.TrimSuffix(prefix, "/"))))
		return err == nil && st.IsDir()
	}
	for name := range pkg.members {
		if strings.HasPrefix(name, prefix) {
			return true
		}
	}
	return false
}

// verifyPackageContent 核对清单里每个"包内资源"的 sha256/size 与实际字节。
//
// 判据分两档（业主 2026-10-06 定调：「去除 hash 校验」）：
//
//   - **缺文件**仍然是硬错误：清单声明的包内文件在包里找不到，安装根本没有内容可用；
//   - **size/sha256 不符只是提示**：不再"任何一条不符就整包拒绝"。
//     为什么：哈希门挡住的从来不是"内容坏了"，而是"这一份与你手上那份不是同一版"
//     —— 玩家换过客户端 EXE / 重打过包就会被一律拒绝，而真正决定补丁落在哪里的
//     是逐字节 before 校验（见 applyBytePatches / applyPackedFile）。所以这里改成
//     如实报出"实测 X ≠ 声明 Y"，把决定权交回操作者，安装照走。
//
// 声明本身是可选的（size<=0 或 sha 为空 = 没声明），没声明就不比对，
// 用运行期实测的哈希登记还原凭据（这是既有语义，`{work}` 产物一直这么做）。
//
// 返回的 []string 是提示行，由调用方（LoadPackage → Manifest2.Warnings）带给计划与安装输出。
func verifyPackageContent(pkg *Package, m *Manifest2) ([]string, error) {
	type want struct {
		layer, source string
		size          int64
		sha           string
	}
	var wants []want
	if l := m.Layers.Client; l != nil {
		for _, op := range l.Ops {
			if op.Kind == KindFileAdd || op.Kind == KindFileRepl {
				wants = append(wants, want{LayerClient, op.Source, op.Size, op.SHA256})
			}
		}
	}
	if l := m.Layers.PVF; l != nil {
		for _, op := range l.Ops {
			if op.Kind == PVFKindReplace {
				wants = append(wants, want{LayerPVF, op.Source, op.Size, op.SHA256})
			}
		}
	}
	if l := m.Layers.Resource; l != nil {
		for _, op := range l.Ops {
			switch op.Kind {
			case ResKindArchiveAdd, ResKindArchiveReplace:
				wants = append(wants, want{LayerResource, op.Source, op.Size, op.SHA256})
			case ResKindEntries:
				for _, e := range op.Entries {
					wants = append(wants, want{LayerResource, e.Source, e.Size, e.SHA256})
				}
			}
		}
	}
	var warns []string
	for _, w := range wants {
		if !pkg.Has(w.source) {
			return warns, fmt.Errorf("%s 层声明的包内文件不存在：%s", w.layer, w.source)
		}
		got, size, err := pkg.HashOf(w.source)
		if err != nil {
			return warns, fmt.Errorf("%s 层读取 %s 失败：%w", w.layer, w.source, err)
		}
		if w.size > 0 && size != w.size {
			warns = append(warns, fmt.Sprintf(
				"%s 层 %s 字节数与清单声明不符：实测 %d，声明 %d（不再拒绝安装，按包内实际内容落位）",
				w.layer, w.source, size, w.size))
		}
		if w.sha != "" && !strings.EqualFold(got, w.sha) {
			warns = append(warns, fmt.Sprintf(
				"%s 层 %s 哈希与清单声明不符：实测 %s，声明 %s（不再拒绝安装，按包内实际内容落位）",
				w.layer, w.source, short(got), short(w.sha)))
		}
	}
	return warns, nil
}

// serverLayerDir 返回某个服务端 mod 在包内的 Go 包目录（清单 package 字段）。
func (m *Manifest2) serverLayerDir() string {
	if m.Layers.Server == nil {
		return ""
	}
	p := strings.TrimSpace(m.Layers.Server.Package)
	if p == "" || p == "." {
		return LayerServer
	}
	return path.Join(LayerServer, strings.Trim(p, "/"))
}
