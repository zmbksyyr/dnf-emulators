package main

import (
	"context"
	"errors"
	"fmt"
	"sync"
	"time"
)

// Only read-only previews/catalogs use this controller. Registration happens
// before dispatching work, so a cancel cannot overtake a queued request.
type previewController struct {
	mu         sync.Mutex
	id         string
	generation uint64
	cancel     context.CancelFunc
}

var previews previewController
var catalogReads previewController

func (p *previewController) begin(id string) (context.Context, func()) {
	return p.beginWithTimeout(id, 60*time.Second)
}

func (p *previewController) beginWithTimeout(id string, timeout time.Duration) (context.Context, func()) {
	p.mu.Lock()
	if p.cancel != nil {
		p.cancel()
	}
	ctx, cancel := context.WithTimeout(context.Background(), timeout)
	p.generation++
	generation := p.generation
	p.id, p.cancel = id, cancel
	p.mu.Unlock()
	return ctx, func() {
		cancel()
		p.mu.Lock()
		if p.generation == generation {
			p.id, p.cancel = "", nil
		}
		p.mu.Unlock()
	}
}

func (p *previewController) stop(id string) bool {
	p.mu.Lock()
	defer p.mu.Unlock()
	if id == "" || p.id != id || p.cancel == nil {
		return false
	}
	p.cancel()
	return true
}

func catalogReadError(err error) error {
	if errors.Is(err, context.Canceled) {
		return fmt.Errorf("本机目录读取已取消，已选搭配保留")
	}
	if errors.Is(err, context.DeadlineExceeded) {
		return fmt.Errorf("本机目录读取超过30秒，已停止；可重新选择分类或职业")
	}
	return err
}
