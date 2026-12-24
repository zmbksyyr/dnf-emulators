package modlib

import (
	"archive/zip"
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"path"
	"path/filepath"
	"sort"
	"strings"

	"dfolauncher/internal/modkit"
)

// 本文件实现 zip 的**两种形态**识别、导入前校验与导出。
//
// 形态 A（单 mod，zip 根就是 mod 根）      形态 B（一组 mod，每个一个子目录）
// pkg.zip                                  pkg.zip
// ├── mod.json                             ├── one/
// ├── client/…                             │   ├── mod.json
// └── server/…                             │   └── client/…
//                                          └── two/
//                                              ├── mod.json
// 同一个包里混用两种形态会被拒绝（避免歧义，与 modkit-web §五 一致）。
// 导出同理：选 1 个走 A，选多个走 B。

// 体积 / 数量上限已于 2026-10-09 按业主要求**整体取消**（原：单 zip 512 MiB、
// 条目 2 万、解包总量 2 GiB、单个 mod 1 GiB、每包 100 个 mod）。
//
// 取消的只是"多大就不让进"这一类门槛；**安全类校验一条没动**，仍会拦：
// zip 内绝对路径 / 上跳（`..`）条目、落位目录名安全门、同一包内重复 id 与重复
// 目录名、清单 schema 与层目录存在性、权限位覆盖，以及引擎 LoadPackage 的判定。
//
// 注意 `extractZipFile` 曾借单 mod 上限做写入截断 —— 那条保护随本次一并去掉，
// 改成不解上限的完整拷贝（截断会静默产出损坏文件，比不限制更糟）。

// Candidate 是 zip 里识别出来的一个 mod（**只用于展示与落位决策**）。
type Candidate struct {
	Prefix   string   `json:"prefix"`   // zip 内前缀（"" = zip 根就是 mod 根）
	DirName  string   `json:"dirName"`  // 落位目录名（形态 A 取清单 id；形态 B 取目录名）
	ID       string   `json:"id"`       // 清单 id（宽松解析，坏清单也可能为空）
	Name     string   `json:"name"`     // 清单 name
	Version  string   `json:"version"`  // 清单 version
	Author   string   `json:"author"`   // 清单 author（"制作人"列）
	Layers   []string `json:"layers"`   // 声明的层
	Bytes    int64    `json:"bytes"`    // 该 mod 在包里的解包字节数
	Exists   bool     `json:"exists"`   // 目标目录已存在
	Problems []string `json:"problems"` // 引擎校验问题（空 = 通过）
	// Warnings 是**不阻断导入**的提示（当前只有一类：包内资源的 size/sha256 与清单声明不符）。
	//
	// 与 Problems 分开是有意的：业主 2026-10-06「去除 hash 校验」之后这类不符不再拒绝，
	// 界面那条"校验不通过（不能安装）"绝不能把它们渲染成问题 —— 它们只是提示。
	Warnings []string `json:"warnings,omitempty"`

	staged string // 暂存目录里的绝对路径（不序列化，导入时用）
}

// zipForm 是"读包 + 认形态"的中间结果。
type zipForm struct {
	prefix string
	files  map[string]bool
	bytes  int64
	manRaw []byte
}

// Inspect 只校验不落盘：认形态 → 解到暂存目录 → 交引擎判。暂存目录用完即删。
func (s *Store) Inspect(zipPath string) ([]Candidate, error) {
	cands, staging, err := s.stageZip(zipPath)
	if staging != "" {
		_ = os.RemoveAll(staging)
	}
	return cands, err
}

// ImportReport 是一次导入的结果。
type ImportReport struct {
	Zip    string `json:"zip"`
	DryRun bool   `json:"dryRun"`
	// Imported 是本次落位的目录名；DryRun 为 true 时表示"校验通过、会被落位"（没有真的写盘）。
	Imported   []string    `json:"imported"`
	Skipped    []string    `json:"skipped"`
	Candidates []Candidate `json:"candidates"`
}

// Import 先整体校验、再落盘：**任何一份清单不过，整批不落**（不会留半个 mod）。
//
// 目标目录已存在时必须 overwrite=true，否则那个 mod 记为 skipped（其它照常导入）。
func (s *Store) Import(zipPath string, overwrite, dryRun bool) (ImportReport, error) {
	rep := ImportReport{Zip: filepath.Base(zipPath), DryRun: dryRun}
	cands, staging, err := s.stageZip(zipPath)
	if staging != "" {
		defer os.RemoveAll(staging)
	}
	if err != nil {
		return rep, err
	}
	rep.Candidates = cands

	var bad []string
	for _, c := range cands {
		if len(c.Problems) > 0 {
			bad = append(bad, fmt.Sprintf("%s：%s", c.DirName, strings.Join(c.Problems, "；")))
		}
	}
	if len(bad) > 0 {
		return rep, fmt.Errorf("校验没通过，未导入任何 mod：\n- %s", strings.Join(bad, "\n- "))
	}

	for _, c := range cands {
		dst := filepath.Join(s.Dir, c.DirName)
		exists := isDir(dst)
		if exists && !overwrite {
			rep.Skipped = append(rep.Skipped, c.DirName+"（已存在，未选择覆盖）")
			continue
		}
		if dryRun {
			rep.Imported = append(rep.Imported, c.DirName)
			continue
		}
		// 先删旧目录再改名：rename 到已存在的目录会失败。
		if exists {
			if err := os.RemoveAll(dst); err != nil {
				return rep, fmt.Errorf("覆盖 %s 失败：%w", c.DirName, err)
			}
		}
		if err := os.Rename(c.staged, dst); err != nil {
			return rep, fmt.Errorf("落位 %s 失败：%w", c.DirName, err)
		}
		rep.Imported = append(rep.Imported, c.DirName)
	}

	// 写操作完成，使缓存失效
	if len(rep.Imported) > 0 || len(rep.Skipped) > 0 {
		s.InvalidateCache()
	}

	return rep, nil
}

// stageZip 读包 → 认形态 → 解到暂存目录 → 逐个交给引擎校验。
//
// 返回的 staging 是暂存根目录（调用方负责删）：Inspect 直接删，Import 把候选目录 rename 走。
func (s *Store) stageZip(zipPath string) ([]Candidate, string, error) {
	if fi, err := os.Stat(zipPath); err != nil {
		return nil, "", fmt.Errorf("打不开 zip：%w", err)
	} else if fi.IsDir() {
		return nil, "", fmt.Errorf("只接受 .zip 形式的 mod 包（%s 是目录）", zipPath)
	}

	forms, err := scanZipForms(zipPath)
	if err != nil {
		return nil, "", err
	}

	staging, err := s.newStaging()
	if err != nil {
		return nil, "", err
	}

	zr, err := zip.OpenReader(zipPath)
	if err != nil {
		_ = os.RemoveAll(staging)
		return nil, "", fmt.Errorf("打不开 zip：%w", err)
	}
	defer zr.Close()

	cands := make([]Candidate, 0, len(forms))
	seenID := map[string]string{}
	seenDir := map[string]string{}
	for _, form := range forms {
		cand := Candidate{Prefix: form.prefix, Bytes: form.bytes}

		var loose struct {
			ID      string                     `json:"id"`
			Name    string                     `json:"name"`
			Version string                     `json:"version"`
			Author  string                     `json:"author"`
			Layers  map[string]json.RawMessage `json:"layers"`
		}
		if len(form.manRaw) > 0 {
			_ = json.Unmarshal(form.manRaw, &loose)
		}
		cand.ID = loose.ID
		cand.Name = firstNonEmpty(loose.Name, loose.ID)
		cand.Version = loose.Version
		cand.Author = loose.Author
		cand.Layers = layerNames(loose.Layers)

		if form.prefix == "" {
			// 根目录形态没有目录名 → 用清单 id 当落位目录名
			cand.DirName = loose.ID
			if strings.TrimSpace(cand.DirName) == "" {
				cand.Problems = append(cand.Problems, "无法确定落位目录名（根目录形态需要清单里有 id）")
			}
		} else {
			cand.DirName = path.Base(strings.TrimSuffix(form.prefix, "/"))
		}
		if cand.Name == "" {
			cand.Name = cand.DirName
		}
		// 落位目录名先过安全门**再拼路径**：这一步排在引擎校验之前，而名字来自
		// 包里的清单/目录名（不可信）。@ 之所以必须：`../evil` 这种 id 会让暂存目录
		// 把文件写到库外面去。
		if cand.DirName != "" && !safeDirName(cand.DirName) {
			cand.Problems = append(cand.Problems,
				fmt.Sprintf("落位目录名非法（不许路径分隔符、上跳、盘符或保留名）：%q", cand.DirName))
			cand.DirName = ""
		}
		if cand.DirName != "" {
			if prev, dup := seenDir[cand.DirName]; dup {
				cand.Problems = append(cand.Problems,
					fmt.Sprintf("落位目录名重复 %q（另一个在 %s）", cand.DirName, displayPrefix(prev)))
			} else {
				seenDir[cand.DirName] = form.prefix
			}
			if cand.ID != "" {
				if prev, dup := seenID[cand.ID]; dup {
					cand.Problems = append(cand.Problems,
						fmt.Sprintf("同一个包里出现重复 id %q（另一个在 %s）", cand.ID, displayPrefix(prev)))
				} else {
					seenID[cand.ID] = form.prefix
				}
			}
		}

		// 解到暂存目录，**由引擎的 LoadPackage 判**（清单结构 / 每层目录 / 包内文件存在）。
		// 包内 size/sha256 不符**不再是问题**（2026-10-06「去除 hash 校验」），
		// 引擎会把它作为提示返回，这里原样带进 Candidate.Warnings。
		if cand.DirName != "" {
			staged := filepath.Join(staging, cand.DirName)
			if err := extractCandidate(zr, form, staged); err != nil {
				cand.Problems = append(cand.Problems, "解包失败："+err.Error())
			} else {
				cand.staged = staged
				if m, err := modkit.LoadPackage(staged, true); err != nil {
					cand.Problems = append(cand.Problems, err.Error())
				} else {
					cand.Warnings = append(cand.Warnings, m.Warnings()...)
				}
			}
			cand.Exists = isDir(filepath.Join(s.Dir, cand.DirName))
		}

		sort.Strings(cand.Problems)
		sort.Strings(cand.Warnings)
		cands = append(cands, cand)
	}
	sort.Slice(cands, func(i, j int) bool { return cands[i].DirName < cands[j].DirName })
	return cands, staging, nil
}

// scanZipForms 只做"读包 + 认形态"，不落盘、不校验。
func scanZipForms(zipPath string) ([]zipForm, error) {
	zr, err := zip.OpenReader(zipPath)
	if err != nil {
		return nil, fmt.Errorf("打不开 zip：%w", err)
	}
	defer zr.Close()
	if len(zr.File) == 0 {
		return nil, errors.New("zip 是空的")
	}

	byPrefix := map[string]*zipForm{}
	for _, f := range zr.File {
		name := strings.ReplaceAll(f.Name, "\\", "/")
		if strings.HasPrefix(name, "/") || strings.Contains(name, ":") {
			return nil, fmt.Errorf("zip 里有绝对路径条目：%s", f.Name)
		}
		for _, seg := range strings.Split(name, "/") {
			if seg == ".." {
				return nil, fmt.Errorf("zip 里有上跳路径条目：%s", f.Name)
			}
		}
		if f.FileInfo().IsDir() {
			continue
		}
		clean := path.Clean(name)
		// 名字里会不会出现 mod.json 决定这份文件属于哪个 mod 根。
		prefix := ""
		switch {
		case clean == ManifestName:
			prefix = ""
		case strings.HasSuffix(clean, "/"+ManifestName):
			prefix = strings.TrimSuffix(clean, ManifestName) // "a/b/"
		default:
			continue
		}
		form := byPrefix[prefix]
		if form == nil {
			form = &zipForm{prefix: prefix, files: map[string]bool{}}
			byPrefix[prefix] = form
		}
		raw, err := readZipFile(f, 1<<20)
		if err != nil {
			return nil, err
		}
		form.manRaw = raw
	}

	if len(byPrefix) == 0 {
		return nil, errors.New("zip 里找不到 mod.json" +
			"（形态 A：zip 根下直接放；形态 B：每个 mod 一个子目录）")
	}
	if _, both := byPrefix[""]; both && len(byPrefix) > 1 {
		return nil, errors.New("zip 里既有根目录形态的 mod.json 又有子目录形态的 mod：请只用其中一种")
	}

	// 第二次遍历：把每个文件归到"最长的那个 mod 根前缀"下，并统计字节数。
	for _, f := range zr.File {
		if f.FileInfo().IsDir() {
			continue
		}
		clean := path.Clean(strings.ReplaceAll(f.Name, "\\", "/"))
		best := ""
		for prefix := range byPrefix {
			if prefix == "" {
				continue
			}
			if strings.HasPrefix(clean, prefix) && len(prefix) > len(best) {
				best = prefix
			}
		}
		if best == "" {
			if form := byPrefix[""]; form != nil {
				form.files[clean] = true
				form.bytes += int64(f.UncompressedSize64)
			}
			continue
		}
		form := byPrefix[best]
		form.files[strings.TrimPrefix(clean, best)] = true
		form.bytes += int64(f.UncompressedSize64)
	}

	out := make([]zipForm, 0, len(byPrefix))
	for _, form := range byPrefix {
		if form.manRaw == nil {
			return nil, fmt.Errorf("zip 里的 %s 没有读到 %s", displayPrefix(form.prefix), ManifestName)
		}
		out = append(out, *form)
	}
	sort.Slice(out, func(i, j int) bool { return out[i].prefix < out[j].prefix })
	return out, nil
}

// extractCandidate 把某个 mod 根下的文件解到 dst（保留相对目录结构）。
func extractCandidate(zr *zip.ReadCloser, form zipForm, dst string) error {
	if err := os.MkdirAll(dst, 0o755); err != nil {
		return err
	}
	for _, f := range zr.File {
		if f.FileInfo().IsDir() {
			continue
		}
		clean := path.Clean(strings.ReplaceAll(f.Name, "\\", "/"))
		var rel string
		if form.prefix == "" {
			rel = clean
		} else {
			if !strings.HasPrefix(clean, form.prefix) {
				continue
			}
			rel = strings.TrimPrefix(clean, form.prefix)
		}
		if rel == "" || !safeRel(rel) {
			continue
		}
		out := filepath.Join(dst, filepath.FromSlash(rel))
		if err := os.MkdirAll(filepath.Dir(out), 0o755); err != nil {
			return err
		}
		if err := extractZipFile(f, out); err != nil {
			return fmt.Errorf("解出 %s 失败：%w", f.Name, err)
		}
	}
	return nil
}

// Export 把选中的 mod 目录打包：**1 个 = zip 根就是 mod 根（形态 A）；多个 = 每个一个子目录（形态 B）**。
// 两种产物都能被本模块重新导入（自洽性由用例钉住）。
func (s *Store) Export(keys []string, w io.Writer) ([]string, error) {
	mods, err := s.pick(keys)
	if err != nil {
		return nil, err
	}
	if len(keys) == 0 {
		return nil, errors.New("没有选择要导出的 mod")
	}

	zw := zip.NewWriter(w)
	var names []string
	for _, m := range mods {
		src := filepath.Join(s.Dir, filepath.FromSlash(m.DirName))
		base := ""
		if len(mods) > 1 {
			base = strings.Trim(m.DirName, "/") + "/" // 形态 B
		}
		err := filepath.WalkDir(src, func(p string, d os.DirEntry, err error) error {
			if err != nil || d.IsDir() {
				return err
			}
			rel, err := filepath.Rel(src, p)
			if err != nil {
				return err
			}
			rel = filepath.ToSlash(rel)
			if !safeRel(rel) {
				return nil
			}
			fw, err := zw.Create(base + rel)
			if err != nil {
				return err
			}
			in, err := os.Open(p)
			if err != nil {
				return err
			}
			defer in.Close()
			_, err = io.Copy(fw, in)
			return err
		})
		if err != nil {
			_ = zw.Close()
			return names, err
		}
		names = append(names, m.DirName)
	}
	if err := zw.Close(); err != nil {
		return names, err
	}
	return names, nil
}

// pick 把键列表解析成列表项（顺序与入参一致，重复键只处理一次）。
func (s *Store) pick(keys []string) ([]Mod, error) {
	seen := map[string]bool{}
	out := make([]Mod, 0, len(keys))
	for _, k := range keys {
		norm := strings.Trim(strings.ReplaceAll(strings.TrimSpace(k), "\\", "/"), "/")
		if norm == "" || seen[strings.ToLower(norm)] {
			continue
		}
		seen[strings.ToLower(norm)] = true
		m, ok, err := s.findByKey(norm)
		if err != nil {
			return nil, err
		}
		if !ok {
			return nil, fmt.Errorf("列表里没有这一项：%s", k)
		}
		out = append(out, m)
	}
	return out, nil
}

// ---------------------------------------------------------------------------
// 小组件
// ---------------------------------------------------------------------------

// newStaging 在库根下开一个点开头的暂存目录（不会被列表扫到）。
func (s *Store) newStaging() (string, error) {
	var buf [8]byte
	if _, err := rand.Read(buf[:]); err != nil {
		return "", err
	}
	dir := filepath.Join(s.Dir, stagingPrefix+hex.EncodeToString(buf[:]))
	if err := os.MkdirAll(dir, 0o755); err != nil {
		return "", err
	}
	return dir, nil
}

// safeRel 判断包内相对路径是否安全（不许绝对路径、盘符、上跳）。
func safeRel(p string) bool {
	if p == "" {
		return false
	}
	q := strings.ReplaceAll(p, "\\", "/")
	if strings.HasPrefix(q, "/") || strings.Contains(q, ":") {
		return false
	}
	clean := path.Clean(q)
	if clean == "." || clean == ".." || strings.HasPrefix(clean, "../") {
		return false
	}
	return true
}

// safeDirName 判断"落位目录名"能不能直接拿来拼路径。
//
// 它是**路径安全门**，不是 id 校验：id 的合法性（小写字母/数字/./-）由引擎的
// Manifest2.Validate 判，这里只负责挡住"能把文件写到库外面去"的名字。
func safeDirName(name string) bool {
	if name == "" || name == "." || name == ".." {
		return false
	}
	if strings.HasPrefix(name, ".") {
		return false // 点开头：与导入暂存目录同一命名空间，且列表按约定不认它
	}
	if strings.ContainsAny(name, `/\:*?"<>|`) {
		return false // 分隔符、盘符、Windows 保留字符
	}
	if strings.HasSuffix(name, ".") || strings.HasSuffix(name, " ") {
		return false // Windows 会静默去掉尾部的点/空格，导致"名字对不上"
	}
	// 保留设备名（CON / NUL / COM1 …）：在 Windows 上无法作为普通目录名使用。
	base := strings.ToUpper(name)
	if i := strings.IndexAny(base, "."); i >= 0 {
		base = base[:i]
	}
	switch base {
	case "CON", "PRN", "AUX", "NUL",
		"COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
		"LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9":
		return false
	}
	return true
}

func readZipFile(f *zip.File, cap int64) ([]byte, error) {
	if int64(f.UncompressedSize64) > cap {
		return nil, fmt.Errorf("%s 过大", f.Name)
	}
	rc, err := f.Open()
	if err != nil {
		return nil, err
	}
	defer rc.Close()
	return io.ReadAll(io.LimitReader(rc, cap))
}

func extractZipFile(f *zip.File, out string) error {
	rc, err := f.Open()
	if err != nil {
		return err
	}
	defer rc.Close()
	w, err := os.OpenFile(out, os.O_CREATE|os.O_TRUNC|os.O_WRONLY, 0o644)
	if err != nil {
		return err
	}
	defer w.Close()
	// 上限取消后不再做写入截断：原来借单 mod 上限的 LimitReader 会在超大文件上
	// **静默截断**（不报错、直接产出损坏文件），比不设限更危险。
	_, err = io.Copy(w, rc)
	return err
}

func isDir(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.IsDir()
}

// displayPrefix 把 zip 内的空前缀写成"zip 根"，其余原样。
func displayPrefix(prefix string) string {
	if prefix == "" {
		return "zip 根"
	}
	return strings.TrimSuffix(prefix, "/")
}
