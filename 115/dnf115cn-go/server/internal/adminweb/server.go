package adminweb

import (
	"context"
	"crypto/subtle"
	"database/sql"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	_ "embed"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"strconv"
	"strings"
	"time"
)

//go:embed index.html
var page []byte

type Item struct {
	ID                      uint32
	Name, Kind, Source, SHA string
	Stackable               bool
	StackLimit, Durability  uint32
	Expires, MailReason     string
	MaxCount                uint32
}
type Server struct {
	Store       *characters.Store
	Index       *sql.DB
	Token, Host string
}

func (s *Server) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	w.Header().Set("Cache-Control", "no-store")
	w.Header().Set("X-Content-Type-Options", "nosniff")
	w.Header().Set("Referrer-Policy", "no-referrer")
	w.Header().Set("X-Frame-Options", "DENY")
	if r.Host != s.Host {
		http.Error(w, "invalid host", 403)
		return
	}
	if origin := r.Header.Get("Origin"); origin != "" && origin != "http://"+s.Host {
		http.Error(w, "invalid origin", 403)
		return
	}
	if r.URL.Path == "/" && r.Method == "GET" {
		w.Header().Set("Content-Type", "text/html; charset=utf-8")
		w.Header().Set("Content-Security-Policy", "default-src 'self'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'")
		w.Write(page)
		return
	}
	token := strings.TrimPrefix(r.Header.Get("Authorization"), "Bearer ")
	if len(token) != len(s.Token) || subtle.ConstantTimeCompare([]byte(token), []byte(s.Token)) != 1 {
		http.Error(w, "管理授权无效，请通过启动器提供的链接打开", 401)
		return
	}
	ctx, cancel := context.WithTimeout(r.Context(), 5*time.Second)
	defer cancel()
	r = r.WithContext(ctx)
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	var value any
	var err error
	switch {
	case r.Method == "GET" && r.URL.Path == "/api/roles":
		value, err = s.Store.AdminRoles(ctx)
	case r.Method == "GET" && r.URL.Path == "/api/history":
		value, err = s.Store.AdminHistory(ctx)
	case r.Method == "GET" && r.URL.Path == "/api/meta":
		var counts, hash string
		err = s.Index.QueryRowContext(ctx, `SELECT value FROM meta WHERE key='counts'`).Scan(&counts)
		if err == nil {
			err = s.Index.QueryRowContext(ctx, `SELECT value FROM meta WHERE key='source'`).Scan(&hash)
		}
		value = map[string]any{"counts": json.RawMessage(counts), "source": hash, "notice": "本地测试管理；非真实支付。邮件待领取。未迁移账号显示旧角色钱包，充值不会自动合并历史余额。"}
	case r.Method == "GET" && r.URL.Path == "/api/items":
		value, err = s.search(ctx, r)
	case r.Method == "POST" && r.URL.Path == "/api/recharge":
		var req struct {
			Key      string
			Role     int64
			Currency string
			Amount   uint32
		}
		err = decode(w, r, &req)
		if err == nil {
			var result string
			result, err = s.Store.AdminRecharge(ctx, req.Key, req.Role, req.Currency, req.Amount)
			value = json.RawMessage(result)
		}
	case r.Method == "POST" && r.URL.Path == "/api/mail":
		var req struct {
			Key               string
			Role              int64
			Body              string
			Gold, Item, Count uint32
		}
		err = decode(w, r, &req)
		if err == nil {
			assets := characters.MailAssets{Gold: req.Gold}
			if req.Item != 0 {
				var item Item
				item, err = s.item(ctx, req.Item)
				if err == nil && item.MailReason != "" {
					err = fmt.Errorf("%s", item.MailReason)
				}
				if err == nil && (req.Count == 0 || req.Count > maxMailCount(item)) {
					err = fmt.Errorf("数量须在1与PVF堆叠上限之间")
				}
				if err == nil {
					assets.Items = []characters.MailAttachment{{Template: item.ID, Count: req.Count, StackLimit: item.StackLimit, Kind: item.Kind, Equipment: !item.Stackable, Avatar: !item.Stackable && strings.Contains(item.Kind, "avatar"), Durability: uint16(item.Durability)}}
				}
			}
			if err == nil {
				_, err = gamewire.MailTextList([]characters.Mail{{ID: 1, SenderID: req.Role, Sender: "测试管理员", Body: req.Body, State: 1, Created: uint32(time.Now().Unix()), Assets: assets}})
			}
			if err == nil {
				var result string
				result, err = s.Store.AdminSendMail(ctx, req.Key, req.Role, req.Body, assets)
				value = json.RawMessage(result)
			}
		}
	default:
		http.Error(w, "not found", 404)
		return
	}
	if err != nil {
		w.WriteHeader(http.StatusBadRequest)
		json.NewEncoder(w).Encode(map[string]string{"error": err.Error()})
		return
	}
	json.NewEncoder(w).Encode(value)
}
func decode(w http.ResponseWriter, r *http.Request, v any) error {
	if !strings.HasPrefix(r.Header.Get("Content-Type"), "application/json") {
		return fmt.Errorf("JSON required")
	}
	d := json.NewDecoder(http.MaxBytesReader(w, r.Body, 4096))
	d.DisallowUnknownFields()
	if e := d.Decode(v); e != nil {
		return e
	}
	if d.Decode(new(any)) != io.EOF {
		return fmt.Errorf("extra JSON body")
	}
	return nil
}
func (s *Server) item(ctx context.Context, id uint32) (Item, error) {
	var v Item
	e := s.Index.QueryRowContext(ctx, `SELECT * FROM items WHERE id=?`, id).Scan(&v.ID, &v.Name, &v.Kind, &v.Source, &v.SHA, &v.Stackable, &v.StackLimit, &v.Durability, &v.Expires, &v.MailReason)
	mailEligibility(&v)
	v.MaxCount = maxMailCount(v)
	return v, e
}
func (s *Server) search(ctx context.Context, r *http.Request) (any, error) {
	q := strings.TrimSpace(r.URL.Query().Get("q"))
	if len(q) > 120 {
		return nil, fmt.Errorf("搜索过长")
	}
	after, e := strconv.ParseUint(r.URL.Query().Get("after"), 10, 32)
	if e != nil && r.URL.Query().Get("after") != "" {
		return nil, e
	}
	mode := r.URL.Query().Get("mode")
	condition := ""
	switch mode {
	case "":
	case "mail":
		condition = " AND expires='' AND mail_reason NOT LIKE '限时%'"
	case "equipment":
		condition = " AND stackable=0"
	case "stackable":
		condition = " AND stackable=1"
	default:
		return nil, fmt.Errorf("invalid filter")
	}
	args := []any{after}
	if q != "" {
		if id, err := strconv.ParseUint(q, 10, 32); err == nil {
			condition += " AND id=?"
			args = append(args, id)
		} else {
			condition += " AND (instr(lower(name),lower(?))>0 OR instr(lower(kind),lower(?))>0)"
			args = append(args, q, q)
		}
	}
	rows, e := s.Index.QueryContext(ctx, `SELECT * FROM items WHERE id>?`+condition+` ORDER BY id LIMIT 51`, args...)
	if e != nil {
		return nil, e
	}
	defer rows.Close()
	out := []Item{}
	for rows.Next() {
		var v Item
		if e = rows.Scan(&v.ID, &v.Name, &v.Kind, &v.Source, &v.SHA, &v.Stackable, &v.StackLimit, &v.Durability, &v.Expires, &v.MailReason); e != nil {
			return nil, e
		}
		mailEligibility(&v)
		v.MaxCount = maxMailCount(v)
		out = append(out, v)
	}
	if e = rows.Err(); e != nil {
		return nil, e
	}
	more := len(out) > 50
	if more {
		out = out[:50]
	}
	var next uint32
	if len(out) > 0 {
		next = out[len(out)-1].ID
	}
	return map[string]any{"items": out, "more": more, "next": next}, nil
}
