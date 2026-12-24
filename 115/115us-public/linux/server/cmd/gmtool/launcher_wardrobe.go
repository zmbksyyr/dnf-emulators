package main

import (
	"bytes"
	"context"
	"database/sql"
	"dfolan/internal/database"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log"
	"net/http"
	"sort"
	"strconv"
	"strings"
	"time"
)

type wardrobeInput struct {
	ID        string   `json:"id"`
	Character int64    `json:"character"`
	Source    string   `json:"source"`
	Items     []uint32 `json:"items"`
	Price     int64    `json:"price"`
	Revision  int64    `json:"revision"`
	Title     string   `json:"title"`
	Share     int64    `json:"share"`
	Add       bool     `json:"add"`
}
type wardrobeBridgeInput struct {
	CheckOnly bool                    `json:"check_only"`
	ID        string                  `json:"id"`
	Account   int64                   `json:"account"`
	Character int64                   `json:"character"`
	Source    string                  `json:"source"`
	Items     []uint32                `json:"items"`
	Price     int64                   `json:"price"`
	Policy    database.WardrobePolicy `json:"policy"`
}

func (s *server) wardrobeBridge(ctx context.Context, method string, input wardrobeBridgeInput) (json.RawMessage, error) {
	if s.gmbridgeTarget == "" || s.gmbridgeToken == "" {
		return nil, fmt.Errorf("时装云端服务未配置，请联系管理员")
	}
	if method != "wardrobe.validate" && method != "wardrobe.purchase" && method != "wardrobe.equipped" &&
		method != "character.equipped" && method != "character.fame" {
		return nil, fmt.Errorf("不允许的工坊操作")
	}
	body, err := json.Marshal(map[string]any{"method": method, "body": input})
	if err != nil {
		return nil, err
	}
	ctx, cancel := context.WithTimeout(ctx, 90*time.Second)
	defer cancel()
	req, err := http.NewRequestWithContext(ctx, http.MethodPost, strings.TrimRight(s.gmbridgeTarget, "/")+"/api/desktop/call", bytes.NewReader(body))
	if err != nil {
		return nil, err
	}
	req.Header.Set("Content-Type", "application/json")
	req.Header.Set("X-GM-Token", s.gmbridgeToken)
	client := &http.Client{Timeout: 90 * time.Second, CheckRedirect: func(_ *http.Request, _ []*http.Request) error { return http.ErrUseLastResponse }}
	resp, err := client.Do(req)
	if err != nil {
		return nil, fmt.Errorf("时装服务暂未响应，请保留订单并重试")
	}
	defer resp.Body.Close()
	raw, err := io.ReadAll(io.LimitReader(resp.Body, 2<<20))
	if err != nil {
		return nil, err
	}
	var status struct {
		Error string `json:"error"`
	}
	if json.Unmarshal(raw, &status) != nil {
		return nil, fmt.Errorf("时装服务返回无效数据")
	}
	if resp.StatusCode != 200 || status.Error != "" {
		if status.Error == "" {
			status.Error = "请更新并启动配套 gmbridge"
		}
		return nil, fmt.Errorf("%s", status.Error)
	}
	return raw, nil
}
func (s *server) wardrobeLoginReply(w http.ResponseWriter, r *http.Request, id int64, username, ticket string, registered bool) {
	token, err := s.launcher.NewWardrobeSession(r.Context(), id)
	if err != nil {
		writeErr(w, 500, "玩家会话创建失败，请重试")
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "account_id": id, "username": username, "ticket": ticket, "auto_registered": registered, "wardrobe_token": token})
}
func (s *server) registerWardrobeRoutes(mux *http.ServeMux) {
	mux.HandleFunc("/api/launcher/wardrobe/", s.handlePlayerWardrobe)
	mux.HandleFunc("/api/launcher/character/", s.handlePlayerCharacter)
	mux.HandleFunc("/api/launcher/admin/wardrobe/", s.gmAuth("*", s.handleAdminWardrobe))
	mux.HandleFunc("/wardrobe-admin", s.gmAuth("*", func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Type", "text/html; charset=utf-8")
		w.Header().Set("Cache-Control", "no-store")
		_, _ = io.WriteString(w, wardrobeAdminHTML)
	}))
}
func (s *server) handlePlayerWardrobe(w http.ResponseWriter, r *http.Request) {
	w.Header().Set("Cache-Control", "no-store")
	token := strings.TrimPrefix(r.Header.Get("Authorization"), "Bearer ")
	account, err := s.launcher.WardrobeSession(r.Context(), token)
	if err != nil {
		writeErr(w, 401, "玩家会话已过期，请重新登录")
		return
	}
	action := strings.TrimPrefix(r.URL.Path, "/api/launcher/wardrobe/")
	var out any
	if r.Method == http.MethodGet {
		switch action {
		case "init":
			cfg, e := s.launcher.WardrobeConfig(r.Context())
			if e != nil {
				err = e
				break
			}
			roles, e := s.store.AdminCharacters(r.Context(), account)
			if e != nil {
				err = e
				break
			}
			// Only return the player's own roster and public profession hints.
			characters := []map[string]any{}
			for _, c := range roles {
				var state struct {
					Advancement int `json:"advancement"`
					Level       int `json:"level"`
				}
				if e = json.Unmarshal(c.State, &state); e != nil {
					err = e
					break
				}
				characters = append(characters, map[string]any{"id": c.ID, "name": c.Name, "profession": c.Profession, "advancement": state.Advancement, "level": state.Level})
			}
			if err != nil {
				break
			}
			balance, e := s.store.AccountCera(r.Context(), account)
			err = e
			out = map[string]any{"config": cfg, "characters": characters, "balance": balance}
		case "showcase", "mine", "favorites":
			profession := -1
			if raw := r.URL.Query().Get("profession"); raw != "" {
				profession, err = strconv.Atoi(raw)
			}
			if err != nil {
				break
			}
			page := 1
			if raw := r.URL.Query().Get("page"); raw != "" {
				page, err = strconv.Atoi(raw)
			}
			if err != nil || page < 1 || page > 4000 {
				err = fmt.Errorf("页码无效")
				break
			}
			out, err = s.launcher.ListWardrobe(r.Context(), account, action, profession, (page-1)*24)
		case "orders":
			out, err = s.launcher.ListWardrobeOrders(r.Context(), account)
		case "equipped":
			characterID, e := strconv.ParseInt(r.URL.Query().Get("character"), 10, 64)
			if e != nil || characterID <= 0 {
				err = fmt.Errorf("角色参数无效")
				break
			}
			var roles []database.Character
			roles, e = s.store.AdminCharacters(r.Context(), account)
			if e != nil {
				err = e
				break
			}
			// 玩家会话只能读取本人账号名下的角色。
			owned := false
			for _, c := range roles {
				if c.ID == characterID {
					owned = true
					break
				}
			}
			if !owned {
				err = fmt.Errorf("该角色不属于当前账号")
				break
			}
			out, err = s.wardrobeBridge(r.Context(), "wardrobe.equipped", wardrobeBridgeInput{Account: account, Character: characterID})
		case "rankings":
			var ranks []database.WardrobeRank
			ranks, err = s.launcher.WardrobeRanks(r.Context(), false)
			// Public rankings need no account identifiers or payout internals.
			list := []map[string]any{}
			for _, v := range ranks {
				list = append(list, map[string]any{"cutoff": v.Cutoff, "board": v.Board, "rank": v.Rank, "share": v.ShareID, "title": v.Title, "votes": v.Votes, "reward": v.Reward})
			}
			out = list
		default:
			writeErr(w, 404, "未知工坊接口")
			return
		}
	} else if r.Method == http.MethodPost {
		var req wardrobeInput
		r.Body = http.MaxBytesReader(w, r.Body, 32<<10)
		dec := json.NewDecoder(r.Body)
		dec.DisallowUnknownFields()
		if e := dec.Decode(&req); e != nil {
			writeErr(w, 400, "请求格式错误")
			return
		}
		if e := dec.Decode(new(any)); e != io.EOF {
			writeErr(w, 400, "请求含多余内容")
			return
		}
		switch action {
		case "logout":
			err = s.launcher.RevokeWardrobeSession(r.Context(), token)
			out = map[string]bool{"ok": true}
		case "delete":
			err = s.launcher.DeleteWardrobeShare(r.Context(), account, req.Share, false)
			out = map[string]bool{"ok": true}
		case "favorite":
			err = s.launcher.FavoriteWardrobe(r.Context(), account, req.Share, req.Add)
			out = map[string]bool{"ok": true}
		case "publish", "purchase":
			out, err = s.submitWardrobe(r.Context(), account, action, req)
		case "retry":
			var order database.WardrobeOrder
			order, err = s.launcher.WardrobeOrder(r.Context(), account, req.ID)
			if err == nil {
				out, err = s.finishWardrobeOrder(r.Context(), account, order)
			}
		default:
			writeErr(w, 404, "未知工坊操作")
			return
		}
	} else {
		writeErr(w, 405, "仅支持 GET/POST")
		return
	}
	if err != nil {
		writeErr(w, 400, "%v", err)
		return
	}
	launcherJSON(w, 200, out)
}
// handlePlayerCharacter 提供玩家本人角色的穿戴栏与名望查询。
// 鉴权复用 wardrobe_token（登录后即可用），角色归属必须校验。
func (s *server) handlePlayerCharacter(w http.ResponseWriter, r *http.Request) {
	w.Header().Set("Cache-Control", "no-store")
	if r.Method != http.MethodGet {
		writeErr(w, 405, "仅支持 GET")
		return
	}
	token := strings.TrimPrefix(r.Header.Get("Authorization"), "Bearer ")
	account, err := s.launcher.WardrobeSession(r.Context(), token)
	if err != nil {
		writeErr(w, 401, "玩家会话已过期，请重新登录")
		return
	}
	characterID, err := strconv.ParseInt(r.URL.Query().Get("character"), 10, 64)
	if err != nil || characterID <= 0 {
		writeErr(w, 400, "角色参数无效")
		return
	}
	roles, err := s.store.AdminCharacters(r.Context(), account)
	if err != nil {
		writeErr(w, 500, "读取角色列表失败")
		return
	}
	owned := false
	for _, c := range roles {
		if c.ID == characterID {
			owned = true
			break
		}
	}
	if !owned {
		writeErr(w, 403, "该角色不属于当前账号")
		return
	}
	action := strings.TrimPrefix(r.URL.Path, "/api/launcher/character/")
	var method string
	switch action {
	case "equipped":
		method = "character.equipped"
	case "fame":
		method = "character.fame"
	default:
		writeErr(w, 404, "未知角色接口")
		return
	}
	out, err := s.wardrobeBridge(r.Context(), method, wardrobeBridgeInput{Account: account, Character: characterID})
	if err != nil {
		writeErr(w, 400, "%v", err)
		return
	}
	launcherJSON(w, 200, out)
}
func (s *server) submitWardrobe(ctx context.Context, account int64, action string, req wardrobeInput) (any, error) {
	if req.Character <= 0 || len(req.Items) < 1 || len(req.Items) > 11 {
		return nil, fmt.Errorf("请选择本人角色及 1～11 件时装")
	}
	sort.Slice(req.Items, func(i, j int) bool { return req.Items[i] < req.Items[j] })
	var request string
	var orderID string
	if action == "purchase" {
		key, err := hex.DecodeString(req.ID)
		if err != nil || len(key) != 16 {
			return nil, fmt.Errorf("购买订单号无效")
		}
		orderID = fmt.Sprintf("wardrobe:%d:%s", account, req.ID)
		// Irrelevant social fields never participate in an order's identity.
		raw, _ := json.Marshal(struct {
			Character int64
			Source    string
			Items     []uint32
			Price     int64
			Revision  int64
		}{req.Character, req.Source, req.Items, req.Price, req.Revision})
		request = string(raw)
		old, err := s.launcher.WardrobeOrder(ctx, account, orderID)
		if err == nil {
			old, err = s.launcher.ReserveWardrobeOrder(ctx, account, orderID, request, nil, req.Revision)
			if err != nil {
				return nil, err
			}
			return s.finishWardrobeOrder(ctx, account, old)
		}
		if !errors.Is(err, sql.ErrNoRows) {
			return nil, err
		}
	}
	cfg, err := s.launcher.WardrobeConfig(ctx)
	if err != nil {
		return nil, err
	}
	if req.Revision != cfg.Revision || (action == "purchase" && req.Price != cfg.Price) {
		return nil, fmt.Errorf("价格或规则已更新，请刷新工坊并重新确认")
	}
	bridge := wardrobeBridgeInput{ID: orderID, Account: account, Character: req.Character, Source: req.Source, Items: req.Items, Price: cfg.Price, Policy: cfg.Policy}
	raw, err := s.wardrobeBridge(ctx, "wardrobe.validate", bridge)
	if err != nil {
		return nil, err
	}
	var look database.WardrobeLook
	if err = json.Unmarshal(raw, &look); err != nil {
		return nil, err
	}
	if len(look.Items) != len(req.Items) || !cfg.Policy.Allows(look) {
		return nil, fmt.Errorf("当前搭配未通过服务器规则校验")
	}
	if action == "publish" {
		id, e := s.launcher.PublishWardrobe(ctx, account, req.Title, look, cfg.Revision)
		return map[string]any{"ok": e == nil, "id": id}, e
	}
	payload, _ := json.Marshal(bridge)
	order, err := s.launcher.ReserveWardrobeOrder(ctx, account, orderID, request, payload, cfg.Revision)
	if err != nil {
		return nil, err
	}
	return s.finishWardrobeOrder(ctx, account, order)
}
func (s *server) finishWardrobeOrder(ctx context.Context, account int64, order database.WardrobeOrder) (any, error) {
	if len(order.Receipt) > 0 {
		return map[string]any{"ok": true, "order": order.ID, "result": order.Receipt}, nil
	}
	var input wardrobeBridgeInput
	if err := json.Unmarshal(order.Payload, &input); err != nil {
		return nil, err
	}
	if input.Account != account || input.ID != order.ID {
		return nil, fmt.Errorf("订单归属不一致")
	}
	cfg, err := s.launcher.WardrobeConfig(ctx)
	if err != nil {
		return nil, err
	}
	input.Policy = cfg.Policy
	input.CheckOnly = cfg.Price != input.Price
	result, err := s.wardrobeBridge(ctx, "wardrobe.purchase", input)
	if err != nil {
		return nil, err
	}
	var status struct {
		NotPaid bool `json:"not_paid"`
	}
	if json.Unmarshal(result, &status) != nil {
		return nil, fmt.Errorf("订单回执格式错误")
	}
	if status.NotPaid {
		return nil, fmt.Errorf("该订单未支付，售价已变化，请清除本机重试记录后按新价格重新确认")
	}
	if err = s.launcher.CompleteWardrobeOrder(ctx, account, order.ID, result); err != nil {
		return nil, fmt.Errorf("邮件操作已提交，回执保存失败，请查询原订单重试")
	}
	return map[string]any{"ok": true, "order": order.ID, "result": result}, nil
}
func (s *server) handleAdminWardrobe(w http.ResponseWriter, r *http.Request) {
	w.Header().Set("Cache-Control", "no-store")
	action := strings.TrimPrefix(r.URL.Path, "/api/launcher/admin/wardrobe/")
	var out any
	var err error
	switch {
	case r.Method == http.MethodGet && action == "config":
		out, err = s.launcher.WardrobeConfig(r.Context())
	case r.Method == http.MethodPost && action == "config":
		var cfg database.WardrobeConfig
		if !dashboardRequest(w, r, http.MethodPost, &cfg) {
			return
		}
		out, err = s.launcher.SaveWardrobeConfig(r.Context(), cfg)
	case r.Method == http.MethodGet && action == "shares":
		page, _ := strconv.Atoi(r.URL.Query().Get("page"))
		if page < 1 {
			page = 1
		}
		out, err = s.launcher.ListWardrobe(r.Context(), 0, "admin", -1, (page-1)*24)
	case r.Method == http.MethodPost && action == "delete":
		var req struct {
			Share int64 `json:"share"`
		}
		if !dashboardRequest(w, r, http.MethodPost, &req) {
			return
		}
		err = s.launcher.DeleteWardrobeShare(r.Context(), 0, req.Share, true)
		out = map[string]bool{"ok": true}
	case r.Method == http.MethodGet && action == "rankings":
		out, err = s.launcher.WardrobeRanks(r.Context(), false)
	case r.Method == http.MethodGet && action == "pending":
		out, err = s.launcher.WardrobeRanks(r.Context(), true)
	default:
		writeErr(w, 404, "未知工坊管理接口")
		return
	}
	if err != nil {
		writeErr(w, 400, "%v", err)
		return
	}
	launcherJSON(w, 200, out)
}
func (s *server) runWardrobeSettlement() {
	for {
		ctx, cancel := context.WithTimeout(context.Background(), 50*time.Second)
		for n := 0; n < 31; n++ {
			done, err := s.launcher.SnapshotWardrobeDay(ctx, time.Now())
			if err != nil {
				log.Printf("时装榜单快照失败：%v", err)
				break
			}
			if !done {
				break
			}
		}
		ranks, err := s.launcher.WardrobeRanks(ctx, true)
		if err == nil && s.admin != nil {
			for _, rank := range ranks {
				_, _, payErr := s.admin.Apply(ctx, database.Grant{ID: rank.GrantID(), AccountID: rank.AccountID, Cera: rank.Reward, Reason: "时装工坊每日收藏榜奖励", Operator: "wardrobe-settlement"})
				if e := s.launcher.MarkWardrobeReward(ctx, rank, payErr); e != nil {
					log.Printf("时装榜单回执保存失败：%v", e)
				}
			}
		}
		cancel()
		time.Sleep(30 * time.Second)
	}
}
