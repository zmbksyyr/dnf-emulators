package main

import (
	"fmt"
	"net/http"
	"strconv"
	"time"

	"dfolan/internal/crystal"
)

// crystalWeekKey 接受任意日期（YYYY-MM-DD），归一到 UTC+8 周一；留空取当前周。
// 复用写入侧的 crystal.WeekKey，保证 GM 查询与入库口径完全一致。
func crystalWeekKey(raw string) (string, error) {
	if raw == "" {
		return crystal.WeekKey(time.Now()), nil
	}
	t, err := time.ParseInLocation("2006-01-02", raw, time.FixedZone("CST", 8*60*60))
	if err != nil {
		return "", fmt.Errorf("周起始日期格式应为 YYYY-MM-DD")
	}
	return crystal.WeekKey(t), nil
}

// handleGMCrystalWeek 只读：某账号某一自然周的产出/消耗/净变化，按 tier、source 拆分。
func (s *server) handleGMCrystalWeek(w http.ResponseWriter, r *http.Request) {
	if !dashboardRequest(w, r, http.MethodGet, nil) {
		return
	}
	account, _ := strconv.ParseInt(r.URL.Query().Get("account"), 10, 64)
	if account <= 0 {
		writeErr(w, http.StatusBadRequest, "请先选择账号")
		return
	}
	week, err := crystalWeekKey(r.URL.Query().Get("week"))
	if err != nil {
		writeErr(w, http.StatusBadRequest, "%v", err)
		return
	}
	summary, err := s.admin.Store.CrystalWeekSummary(r.Context(), account, week)
	if err != nil {
		writeErr(w, http.StatusInternalServerError, "读取晶体周账失败：%v", err)
		return
	}
	writeJSON(w, map[string]any{"summary": summary})
}

// handleGMCrystalWeekTop 只读：全服某一自然周总发放 Top N，用于发现异常产出。
func (s *server) handleGMCrystalWeekTop(w http.ResponseWriter, r *http.Request) {
	if !dashboardRequest(w, r, http.MethodGet, nil) {
		return
	}
	week, err := crystalWeekKey(r.URL.Query().Get("week"))
	if err != nil {
		writeErr(w, http.StatusBadRequest, "%v", err)
		return
	}
	limit, _ := strconv.Atoi(r.URL.Query().Get("limit"))
	if limit <= 0 {
		limit = 20
	}
	producers, err := s.admin.Store.CrystalWeekTopProducers(r.Context(), week, limit)
	if err != nil {
		writeErr(w, http.StatusInternalServerError, "读取全服晶体周产出失败：%v", err)
		return
	}
	writeJSON(w, map[string]any{"week_key": week, "producers": producers})
}
