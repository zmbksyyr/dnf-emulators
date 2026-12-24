package observation

import (
	"context"
	"fmt"
	"log"
	"math"
	"sync"
	"time"

	"dfolan/internal/crystal"
	"dfolan/internal/database"
)

// Recorder 在内存里累计四项日聚合，按固定间隔批量落到 daily_metrics。
//
// 设计约束：
//   - 热路径只做一次 map 自增，不直接写 SQLite；
//   - day 使用 crystal.DayKey（UTC+8），与 crystal.WeekKey 同一时区口径；
//   - 词缀 key 分布按「实际占比 - 配置权重占比」判定偏离：单 key 绝对偏差
//     > 20 个百分点且当日样本 >= 1000 才告警（D-49 / P4 §11.6 Q-06），
//     同一 day+position+key 只告警一次，避免刷屏；
//   - 晶体日桶不在这里写：crystal_ledger 已是唯一流水，按 day 聚合读取。

const (
	// MetricRerollSuccess 重铸成功次数。
	MetricRerollSuccess = "reroll_success"
	// MetricRerollFailure 重铸失败次数；position 为失败原因。
	MetricRerollFailure = "reroll_failure"
	// MetricAffixKey 词缀 key 分布；position=部位，key=词缀 key。
	MetricAffixKey = "affix_key"
	// MetricDropResult 掉落命中/降级；position=ok|pool_not_ready|generate_failed|write_failed。
	MetricDropResult = "drop_result"

	// DeviationThreshold 是单 key 占比允许的绝对偏差（20 个百分点）。
	DeviationThreshold = 0.20
	// DeviationMinSample 是触发偏离告警的最小样本量。
	DeviationMinSample = 1000
)

// Sink 是落库端；*database.Store 直接实现。
type Sink interface {
	AddDailyMetrics(ctx context.Context, day string, rows []database.DailyMetric) error
}

type pendingKey struct {
	day      string
	metric   string
	position string
	key      int64
}

// Recorder 并发安全；Sink 为 nil 时只累计不落库（便于单测/只读环境）。
type Recorder struct {
	sink Sink
	now  func() time.Time

	mu       sync.Mutex
	pending  map[pendingKey]int64
	expected map[string]map[uint32]float64
	alerted  map[pendingKey]bool
}

// NewRecorder 创建记录器。sink 可以为 nil。
func NewRecorder(sink Sink) *Recorder {
	return &Recorder{
		sink:     sink,
		now:      time.Now,
		pending:  make(map[pendingKey]int64),
		expected: make(map[string]map[uint32]float64),
		alerted:  make(map[pendingKey]bool),
	}
}

// SetExpected 登记某部位词缀 key 的期望占比（权重归一化后的 0..1）。
func (r *Recorder) SetExpected(position string, shares map[uint32]float64) {
	if r == nil || len(shares) == 0 {
		return
	}
	copied := make(map[uint32]float64, len(shares))
	for key, share := range shares {
		copied[key] = share
	}
	r.mu.Lock()
	r.expected[position] = copied
	r.mu.Unlock()
}

// RecordRerollResult 记录一次重铸结果；reason 为空表示成功。
func (r *Recorder) RecordRerollResult(reason string) {
	if r == nil {
		return
	}
	if reason == "" {
		r.observe(MetricRerollSuccess, "", 0, 1)
		return
	}
	r.observe(MetricRerollFailure, reason, 0, 1)
}

// RecordDropResult 记录一次可出词缀掉落的命中或降级结果。
func (r *Recorder) RecordDropResult(result string) {
	if r == nil || result == "" {
		return
	}
	r.observe(MetricDropResult, result, 0, 1)
}

// RecordAffixKeys 记录一次掷出的词缀 key（通常 4 个）。
func (r *Recorder) RecordAffixKeys(position string, keys []uint32) {
	if r == nil {
		return
	}
	for _, key := range keys {
		r.observe(MetricAffixKey, position, int64(key), 1)
	}
}

func (r *Recorder) observe(metric, position string, key, n int64) {
	day := crystal.DayKey(r.now())
	r.mu.Lock()
	r.pending[pendingKey{day: day, metric: metric, position: position, key: key}] += n
	r.mu.Unlock()
}

// Flush 把当前累计写入 Sink。失败时把未落库部分合并回内存，下次重试。
func (r *Recorder) Flush(ctx context.Context) error {
	if r == nil {
		return nil
	}
	r.mu.Lock()
	batch := r.pending
	r.pending = make(map[pendingKey]int64)
	expected := r.expected
	alerted := r.alerted
	r.mu.Unlock()

	if len(batch) == 0 {
		return nil
	}
	byDay := make(map[string][]database.DailyMetric)
	for key, count := range batch {
		byDay[key.day] = append(byDay[key.day], database.DailyMetric{
			Metric: key.metric, Position: key.position, Key: key.key, Count: count,
		})
	}
	if r.sink != nil {
		for day, rows := range byDay {
			if err := r.sink.AddDailyMetrics(ctx, day, rows); err != nil {
				r.mergeBack(batch, day)
				return err
			}
		}
	}

	r.checkDeviation(batch, expected, alerted)
	return nil
}

func (r *Recorder) mergeBack(batch map[pendingKey]int64, day string) {
	r.mu.Lock()
	defer r.mu.Unlock()
	for key, count := range batch {
		if key.day == day {
			r.pending[key] += count
		}
	}
}

func (r *Recorder) checkDeviation(batch map[pendingKey]int64, expected map[string]map[uint32]float64, alerted map[pendingKey]bool) {
	if len(expected) == 0 {
		return
	}
	type positionDay struct {
		day      string
		position string
	}
	totals := make(map[positionDay]int64)
	for key, count := range batch {
		if key.metric != MetricAffixKey {
			continue
		}
		totals[positionDay{day: key.day, position: key.position}] += count
	}
	for pd, total := range totals {
		if total < DeviationMinSample {
			continue
		}
		shares := expected[pd.position]
		if len(shares) == 0 {
			continue
		}
		for key, count := range batch {
			if key.metric != MetricAffixKey || key.day != pd.day || key.position != pd.position {
				continue
			}
			observed := float64(count) / float64(total)
			want := shares[uint32(key.key)]
			if math.Abs(observed-want) <= DeviationThreshold {
				continue
			}
			r.mu.Lock()
			alertKey := pendingKey{day: pd.day, metric: "alert", position: pd.position, key: key.key}
			if alerted[alertKey] {
				r.mu.Unlock()
				continue
			}
			alerted[alertKey] = true
			r.mu.Unlock()
			log.Printf("affix_distribution_deviation day=%s position=%s key=%d observed=%.1f%% expected=%.1f%% sample=%d threshold=%.0f%%",
				pd.day, pd.position, key.key, observed*100, want*100, total, DeviationThreshold*100)
		}
	}
}

// Start 启动周期 flush；返回的 stop 会停止 goroutine 并做最后一次 flush。
func (r *Recorder) Start(every time.Duration) func() {
	if r == nil || every <= 0 {
		return func() {}
	}
	stop := make(chan struct{})
	done := make(chan struct{})
	go func() {
		defer close(done)
		ticker := time.NewTicker(every)
		defer ticker.Stop()
		for {
			select {
			case <-ticker.C:
				r.flushWithTimeout()
			case <-stop:
				return
			}
		}
	}()
	var once sync.Once
	return func() {
		once.Do(func() {
			close(stop)
			<-done
			r.flushWithTimeout()
		})
	}
}

func (r *Recorder) flushWithTimeout() {
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	if err := r.Flush(ctx); err != nil {
		log.Printf("daily_metrics_flush_failed: %v", err)
	}
}

// Snapshot 返回当前内存累计的副本（诊断与测试用）。
func (r *Recorder) Snapshot() map[string]int64 {
	if r == nil {
		return nil
	}
	r.mu.Lock()
	defer r.mu.Unlock()
	out := make(map[string]int64, len(r.pending))
	for key, count := range r.pending {
		out[fmt.Sprintf("%s|%s|%s|%d", key.day, key.metric, key.position, key.key)] = count
	}
	return out
}
