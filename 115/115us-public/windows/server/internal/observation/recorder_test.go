package observation

import (
	"context"
	"errors"
	"testing"
	"time"

	"dfolan/internal/database"
)

type fakeSink struct {
	rows map[string][]database.DailyMetric
	err  error
}

func (f *fakeSink) AddDailyMetrics(_ context.Context, day string, rows []database.DailyMetric) error {
	if f.err != nil {
		return f.err
	}
	if f.rows == nil {
		f.rows = make(map[string][]database.DailyMetric)
	}
	f.rows[day] = append(f.rows[day], rows...)
	return nil
}

func countRow(rows []database.DailyMetric, metric, position string, key int64) int64 {
	var total int64
	for _, row := range rows {
		if row.Metric == metric && row.Position == position && row.Key == key {
			total += row.Count
		}
	}
	return total
}

func TestRecorderFlushGroupsByUTC8Day(t *testing.T) {
	sink := new(fakeSink)
	r := NewRecorder(sink)
	// UTC 02:00 = UTC+8 10:00，仍属 2026-11-09。
	r.now = func() time.Time { return time.Date(2026, 11, 9, 2, 0, 0, 0, time.UTC) }
	r.RecordDropResult("ok")
	r.RecordDropResult("pool_not_ready")
	r.RecordAffixKeys("weapon", []uint32{100, 200, 100})
	r.RecordRerollResult("")
	r.RecordRerollResult("insufficient")
	if err := r.Flush(context.Background()); err != nil {
		t.Fatal(err)
	}
	rows := sink.rows["2026-11-09"]
	if len(rows) == 0 {
		t.Fatal("no rows flushed")
	}
	if got := countRow(rows, MetricDropResult, "ok", 0); got != 1 {
		t.Fatalf("drop ok = %d", got)
	}
	if got := countRow(rows, MetricDropResult, "pool_not_ready", 0); got != 1 {
		t.Fatalf("drop degrade = %d", got)
	}
	if got := countRow(rows, MetricAffixKey, "weapon", 100); got != 2 {
		t.Fatalf("affix key 100 = %d", got)
	}
	if got := countRow(rows, MetricRerollSuccess, "", 0); got != 1 {
		t.Fatalf("reroll success = %d", got)
	}
	if got := countRow(rows, MetricRerollFailure, "insufficient", 0); got != 1 {
		t.Fatalf("reroll failure = %d", got)
	}
}

func TestRecorderMergesBackOnSinkFailure(t *testing.T) {
	sink := &fakeSink{err: errors.New("db down")}
	r := NewRecorder(sink)
	r.now = func() time.Time { return time.Date(2026, 11, 9, 2, 0, 0, 0, time.UTC) }
	r.RecordDropResult("ok")
	if err := r.Flush(context.Background()); err == nil {
		t.Fatal("expected flush error")
	}
	snap := r.Snapshot()
	if len(snap) != 1 {
		t.Fatalf("expected pending to be kept, got %v", snap)
	}
}
