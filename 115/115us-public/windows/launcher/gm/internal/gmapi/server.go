// Package gmapi isolates dungeon rules and DLL control from account operations.
package gmapi

import (
	"dfolauncher/gm/internal/gmrules"
	"fmt"
	"os"
	"path/filepath"
	"sync"
)

// Server 持有一次会话里与副本难度有关的状态。
type Server struct {
	paths paths

	// Reuse the GM archive through the provided lazy catalog loader.
	rulesMu           sync.Mutex
	rulesCatalogCache *gmrules.Catalog
	catalogProvider   func() (gmrules.Catalog, error)

	// Serialize explicit install/stop/remove actions; closing GM leaves the DLL active.
	monsters monsterLiveState
}

// paths 与启动器里的同名字段语义一致（root = 整合包根目录）。
type paths struct {
	root    string
	storage string
	// clientDir 是客户端目录（缓存，首次用时解析）
	clientDir string
}

// DefaultStorageRel 是 local.json 相对根目录的约定位置；规则文件与目录缓存都放它旁边。
const DefaultStorageRel = "server/work/dfo-lan/runtime/storage/local.json"

// New 以整合包根目录创建一个接口层。
func New(root string) (*Server, error) {
	if root == "" {
		return nil, fmt.Errorf("没有指定整合包根目录")
	}
	abs, err := filepath.Abs(root)
	if err != nil {
		return nil, err
	}
	if _, err := os.Stat(abs); err != nil {
		return nil, fmt.Errorf("根目录不可访问：%w", err)
	}
	return &Server{paths: paths{root: abs, storage: filepath.Join(abs, DefaultStorageRel)}}, nil
}

// Root 返回整合包根目录。
func (s *Server) Root() string { return s.paths.root }

// StorageDir 返回规则文件所在目录（不存在时会被创建）。
func (s *Server) StorageDir() string {
	dir := s.rulesStorageDir()
	if dir != "" {
		_ = os.MkdirAll(dir, 0o755)
	}
	return dir
}

// WarmCatalog 预读副本目录（启动时调用一次；失败只记日志，使用页签时会再报错）。
func (s *Server) WarmCatalog() (string, error) {
	catalog, err := s.rulesCatalog()
	if err != nil {
		return "", err
	}
	return fmt.Sprintf("副本目录已就绪：%d 个副本，指纹 %s", len(catalog.Dungeons), catalog.Version), nil
}

// NewIntegrated uses the launcher's explicit paths and shared resource provider.
func NewIntegrated(root, storage, clientDir string, provider func() (gmrules.Catalog, error)) (*Server, error) {
	s, err := New(root)
	if err != nil {
		return nil, err
	}
	s.paths.storage = storage
	s.paths.clientDir = clientDir
	s.catalogProvider = provider
	return s, nil
}
