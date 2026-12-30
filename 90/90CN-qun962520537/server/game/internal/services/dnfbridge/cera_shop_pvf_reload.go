package dnfbridge

import (
	"os"
	"strings"
	"time"

	dnfpvf "longheng.io/server/internal/modules/dnf/pvf"
	platformpvf "longheng.io/server/internal/platform/pvf"
)

// 商城目录热重载。
//
// 正式服以前换 PVF 必须重启游戏服：etc/cerashop.etc 只在 Service 生命周期里解析一次，
// 改完商城文件不重启，结账仍按旧价格。这里改成按文件指纹（大小 + mtime）比对：
// 文件一变，下一次访问商城就用新档重建目录，重启不再必要。
//
// 只替换商城侧视图。初始装备、掉落、强化概率等仍读启动期归档——那些索引被大量
// 常驻结构引用，整体替换的收益远小于风险；商城单独持有一份归档，换代时旧视图
// 延后释放，在途结账不会读到已关闭的映射。

// ceraShopStaleArchiveGrace 是旧归档的保留时长。在途结账通常在毫秒级完成，
// 十分钟足够覆盖任何慢请求，又不会让每次发布都留下一个常驻映射。
var ceraShopStaleArchiveGrace = 10 * time.Minute

type pvfFileStamp struct {
	size int64
	mod  int64
}

func (s pvfFileStamp) known() bool { return s.size > 0 }

// ceraShopPVFView 是一次加载得到的 PVF 视图：source 供目录解析，
// release 在视图老化后释放底层归档（共享归档必须留空）。
type ceraShopPVFView struct {
	source  dnfpvf.Source
	release func()
}

func pvfFileStampAt(path string) (pvfFileStamp, bool) {
	info, err := os.Stat(path)
	if err != nil || info.IsDir() {
		return pvfFileStamp{}, false
	}
	return pvfFileStamp{size: info.Size(), mod: info.ModTime().UnixNano()}, true
}

func (s *Service) ceraShopPVFPath() string {
	if p := strings.TrimSpace(s.options.pvfPath); p != "" {
		return p
	}
	return defaultPVFPath
}

func (s *Service) ceraShopPVFMaxBytes() int64 {
	if s.options.pvfMaxBytes > 0 {
		return s.options.pvfMaxBytes
	}
	return platformpvf.DefaultMaxBytes
}

// loadCeraShopPVFView 为商城单独打开一份归档，并施加与启动期相同的读缓存预算。
func (s *Service) loadCeraShopPVFView(path string) (*ceraShopPVFView, error) {
	archive, err := platformpvf.LoadArchive(platformpvf.Options{Path: path, MaxBytes: s.ceraShopPVFMaxBytes()})
	if err != nil {
		return nil, err
	}
	if err := s.prepareLowMemoryPVFReadCaches(archive); err != nil {
		_ = archive.Close()
		return nil, err
	}
	return &ceraShopPVFView{
		source:  archive,
		release: func() { _ = archive.Close() },
	}, nil
}

// reloadCeraShopCatalogLocked 在 PVF 指纹变化时重建商城目录；调用方须持有 ceraShopMu。
// 首次加载不走这里（由 currentCeraShopCatalog 的原有路径完成），所以未记录指纹的
// 服务实例（含测试里直接注入目录的）不会被无谓地重读。
func (s *Service) reloadCeraShopCatalogLocked() {
	if s.ceraShopCatalog == nil || !s.ceraShopPvfStamp.known() {
		return
	}
	path := s.ceraShopPVFPath()
	stamp, ok := pvfFileStampAt(path)
	if !ok || stamp == s.ceraShopPvfStamp || stamp == s.ceraShopPvfFailedStamp {
		return
	}
	loader := s.loadCeraShopPVFView
	if s.ceraShopLoadView != nil {
		loader = s.ceraShopLoadView
	}
	view, err := loader(path)
	if err != nil {
		s.ceraShopPvfFailedStamp = stamp
		s.logWarn("dnf-cera-shop-pvf-reload-failed", "path", path, "size", stamp.size, "err", err.Error())
		return
	}
	catalog, err := newPVFCeraShopCatalog(view.source)
	if err != nil {
		if view.release != nil {
			view.release()
		}
		s.ceraShopPvfFailedStamp = stamp
		s.logWarn("dnf-cera-shop-pvf-reload-failed", "path", path, "size", stamp.size, "err", err.Error())
		return
	}
	previous := s.ceraShopRelease
	s.ceraShopCatalog = catalog
	s.ceraShopCatalogLoadErr = nil
	s.ceraShopPvfStamp = stamp
	s.ceraShopPvfFailedStamp = pvfFileStamp{}
	s.ceraShopRelease = view.release
	if previous != nil {
		time.AfterFunc(ceraShopStaleArchiveGrace, previous)
	}
	s.logInfo("dnf-cera-shop-pvf-reloaded", "path", path, "size", stamp.size, "products", len(catalog.products))
}
