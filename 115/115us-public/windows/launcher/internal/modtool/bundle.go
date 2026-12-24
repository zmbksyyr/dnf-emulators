package modtool

import (
	"archive/zip"
	"context"
	"crypto/sha256"
	_ "embed"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strings"

	"dfolauncher/internal/proc"
	"dfolauncher/internal/selfupdate"
	"dfolauncher/internal/update"
)

// 汉化资源清单（35 KB）随 exe 内嵌：它定义"有哪些资源、各自怎么拼"，体积小、又必须本地
// 可校验；**资源本体不内嵌**（2026-10-03 用户决策）—— 那是一个约 66 MB 的包，编进 exe 会让
// 每个玩家都背一个 100 MB 的启动器。现在改成"首次启用汉化时从发布仓库按需下载"，
// 只有真正用汉化的机器才占这份空间。

//go:embed assets/manifest.json
var localizationManifest []byte

// 资源包在发布仓库里的路径，以及下载后必须匹配的大小与哈希。
//
// 由 TestBundleConstantsMatchRepository 拿仓库里的真实文件把关：换了资源包却忘了改这里会红灯。
const (
	bundleRelPath  = "internal/modtool/assets/bundle.zip"
	bundleSize     = int64(68722654)
	bundleSHA256   = "61ad867297d119c93444ab0fb74f2b88dfca0373ff3f9f60900788e239d4a23c"
	bundleFileName = "localization-bundle.zip"
)

// BundleSize 返回汉化资源包的字节数（界面与日志提示用）。
func BundleSize() int64 { return bundleSize }

// bundlePath 是资源包在本机的缓存位置：与运行时资源同放在客户端的 .launcher-mods 下。
func bundlePath(client string) string {
	return filepath.Join(runtimeDir(client), bundleFileName)
}

// BundleReady 报告本机是否已有校验通过的资源包（不联网）。
func BundleReady(client string) bool {
	return client != "" && bundleMatches(bundlePath(client))
}

// bundleMatches 用"先比大小、再核哈希"判断缓存是否可用；缺文件或大小不符时不读内容。
func bundleMatches(path string) bool {
	info, err := os.Stat(path)
	if err != nil || !info.Mode().IsRegular() || info.Size() != bundleSize {
		return false
	}
	sum, err := update.FileSHA256(path)
	return err == nil && strings.EqualFold(sum, bundleSHA256)
}

// EnsureBundle 保证资源包在本机就位，返回它的路径。
//
// 已就位且校验通过时直接返回（一次 stat + 一次哈希，不发请求）；缺失或损坏时从启动器发布
// 仓库下载（endpoint/branch 就是自更新源），支持断点续传，完成后按大小与哈希校验。
// progress 可为 nil，签名是 (已下载, 总大小)。
//
// 只有一个源：业主 2026-10-07 已移除"取不到就改用备用源重下整份"那条路
// （EnsureBundleWithFallback 已删除），取不到就如实报错。
func EnsureBundle(ctx context.Context, client, endpoint, branch string, progress func(done, total int64)) (string, error) {
	if strings.TrimSpace(client) == "" {
		return "", fmt.Errorf("请先在首页选择游戏客户端")
	}
	path := bundlePath(client)
	if bundleMatches(path) {
		return path, nil
	}
	d := update.NewDownloader()
	d.Progress = progress
	url := selfupdate.RawURL(endpoint, branch, bundleRelPath)
	if err := d.Fetch(ctx, url, path, bundleSHA256, bundleSize); err != nil {
		return "", fmt.Errorf("下载汉化资源包（%.0f MB）失败：%w", float64(bundleSize)/(1024*1024), err)
	}
	return path, nil
}

type localizationAsset struct {
	Path   string   `json:"path"`
	Size   int64    `json:"size"`
	SHA256 string   `json:"sha256"`
	Parts  []string `json:"parts"`
}

type localizationPackage struct {
	Schema int                 `json:"schema"`
	Files  []localizationAsset `json:"files"`
}

func validLocalizationHash(value string) bool {
	decoded, err := hex.DecodeString(value)
	return err == nil && len(decoded) == sha256.Size && value == strings.ToLower(value)
}

func readLocalizationPackage() (localizationPackage, error) {
	var pack localizationPackage
	if err := json.Unmarshal(localizationManifest, &pack); err != nil {
		return pack, fmt.Errorf("读取内置汉化清单：%w", err)
	}
	if pack.Schema != 1 || len(pack.Files) == 0 {
		return pack, fmt.Errorf("内置汉化清单版本无效")
	}
	seen := map[string]bool{}
	required := map[string]bool{"localization.dll": true, "localization-host.exe": true,
		"zh-CN.dloc": true, "ui.dloc": true, "fonts.json": true,
		"images/inventory-original.img": true, "images/inventory-zh.img": true}
	for _, file := range pack.Files {
		font := strings.HasPrefix(file.Path, "fonts/") && validFontName(strings.TrimPrefix(file.Path, "fonts/"))
		if (!required[file.Path] && !font) || seen[strings.ToLower(file.Path)] || file.Size <= 0 ||
			file.Size > 1<<30 || !validLocalizationHash(file.SHA256) || len(file.Parts) == 0 || len(file.Parts) > 256 {
			return pack, fmt.Errorf("内置汉化资源条目无效：%s", file.Path)
		}
		seen[strings.ToLower(file.Path)] = true
		for _, part := range file.Parts {
			if !validLocalizationHash(part) {
				return pack, fmt.Errorf("内置汉化数据块无效")
			}
		}
	}
	for name := range required {
		if !seen[strings.ToLower(name)] {
			return pack, fmt.Errorf("内置汉化资源缺失：%s", name)
		}
	}
	return pack, nil
}

func localizationAssetMatches(target string, file localizationAsset) bool {
	info, err := os.Stat(target)
	if err != nil || !info.Mode().IsRegular() || info.Size() != file.Size {
		return false
	}
	hash, err := fontHash(target)
	return err == nil && hash == file.SHA256
}

func installLocalizationAsset(target string, file localizationAsset, entries map[string]*zip.File) error {
	return writeLocalizationFile(target, func(out io.Writer) error {
		hash, size := sha256.New(), int64(0)
		for _, part := range file.Parts {
			entry := entries["objects/"+part]
			if entry == nil || entry.UncompressedSize64 > uint64(file.Size-size) {
				return fmt.Errorf("内置汉化数据块缺失或超长：%s", file.Path)
			}
			input, err := entry.Open()
			if err != nil {
				return err
			}
			partHash := sha256.New()
			n, copyErr := io.Copy(io.MultiWriter(out, hash, partHash), io.LimitReader(input, file.Size-size+1))
			closeErr := input.Close()
			if copyErr != nil || closeErr != nil || n != int64(entry.UncompressedSize64) ||
				hex.EncodeToString(partHash.Sum(nil)) != part {
				return fmt.Errorf("汉化资源解压校验失败：%s", file.Path)
			}
			size += n
		}
		if size != file.Size || hex.EncodeToString(hash.Sum(nil)) != file.SHA256 {
			return fmt.Errorf("汉化资源完整性校验失败：%s", file.Path)
		}
		return nil
	})
}

// 调用方持有 operation；仅在游戏未运行时部署，不改启用状态、日志和原字体备份。
//
// 返回的 warning 非空表示"部分降级"：文本汉化（dll / 词典 / 字体）已经就位，只有装备栏图片
// 这一步被跳过。调用方据此把状态照样算作"已启用"，只是把原因告诉玩家。
func prepareRuntime(client string) (warning string, err error) {
	if len(proc.FindByName("DFO.exe")) > 0 {
		return "", fmt.Errorf("请先退出游戏，再准备汉化补丁")
	}
	pack, err := readLocalizationPackage()
	if err != nil {
		return "", err
	}
	// 资源本体不再内嵌（见文件头）：缺失时给出可照做的提示，而不是让 zip 读取报一句底层错误。
	// 正常路径由 EnsureBundle 先补齐；这里是"资源被删/复制了客户端目录"之类的兜底。
	if !bundleMatches(bundlePath(client)) {
		return "", fmt.Errorf("汉化资源包尚未就位（首次启用需下载约 %.0f MB）：请在「MOD 工具」页重新勾选一次",
			float64(bundleSize)/(1024*1024))
	}
	archive, err := zip.OpenReader(bundlePath(client))
	if err != nil {
		return "", fmt.Errorf("读取汉化资源包：%w", err)
	}
	defer archive.Close()
	entries := make(map[string]*zip.File, len(archive.File))
	for _, entry := range archive.File {
		if entries[entry.Name] != nil {
			return "", fmt.Errorf("内置汉化资源含重复数据块")
		}
		entries[entry.Name] = entry
	}
	for _, file := range pack.Files {
		target := filepath.Join(runtimeDir(client), filepath.FromSlash(file.Path))
		if localizationAssetMatches(target, file) {
			continue
		}
		if err = installLocalizationAsset(target, file, entries); err != nil {
			return "", fmt.Errorf("部署汉化资源 %s：%w", file.Path, err)
		}
	}
	if err = applyFonts(client); err != nil {
		return "", err
	}
	// 装备栏图片是**可选**的一步：它要原地改写 ImagePacks2 里的图集，只有客户端图集恰好是适配
	// 那一份时才敢动。图集不符 / 索引变化 / NPK 打不开等任何原因，都只降级成"图片没汉化"，
	// 不牵连上面已经就位的文本汉化 —— 2026-10-03 用户决策："文字汉化可用就行"。
	if err = applyInventoryImages(client); err != nil {
		return "装备栏图片汉化已跳过（" + err.Error() + "）", nil
	}
	return "", nil
}
