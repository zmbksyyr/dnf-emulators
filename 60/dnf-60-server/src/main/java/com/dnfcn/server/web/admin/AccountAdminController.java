package com.dnfcn.server.web.admin;

import com.dnfcn.server.auth.AuthService;
import com.dnfcn.server.game.GameSession;
import com.dnfcn.server.game.SessionManager;
import com.dnfcn.server.script.ScriptRuntime;
import com.dnfcn.server.web.ApiSupport;
import com.dnfcn.server.web.RequireRole;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.jdbc.core.JdbcTemplate;
import tools.jackson.databind.JsonNode;
import tools.jackson.databind.json.JsonMapper;
import org.springframework.web.bind.annotation.DeleteMapping;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.PutMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RestController;

import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.TimeUnit;

/** 账号管理（GM 可查看/封禁/调点券；角色身份调整与删除仅超级管理员）。 */
@RestController
@RequestMapping("/api/admin/accounts")
@RequireRole(1)
public class AccountAdminController {

    private static final String ACCOUNT_DROP_RATES_KEY = "dropRates";

    private final JdbcTemplate jdbc;
    private final AuthService auth;
    private final SessionManager sessions;
    private final ScriptRuntime runtime;
    private final ApiSupport api;
    private final JsonMapper json;

    public AccountAdminController(JdbcTemplate jdbc, AuthService auth, SessionManager sessions, ScriptRuntime runtime, ApiSupport api, JsonMapper json) {
        this.jdbc = jdbc;
        this.auth = auth;
        this.sessions = sessions;
        this.runtime = runtime;
        this.api = api;
        this.json = json;
    }

    private static Double clampOptRate(Object raw, double min, double max) {
        if (raw == null) return null;
        if (raw instanceof String s && s.isBlank()) return null;
        double v;
        if (raw instanceof Number n) v = n.doubleValue();
        else {
            try { v = Double.parseDouble(String.valueOf(raw).trim()); }
            catch (NumberFormatException e) { throw new IllegalArgumentException("倍率必须是数字"); }
        }
        if (!Double.isFinite(v)) throw new IllegalArgumentException("倍率必须是有限数字");
        double clamped = Math.max(min, Math.min(max, v));
        return Math.round(clamped * 1000.0) / 1000.0;
    }

    private Map<String, Double> readAccountDropRates(long accountId) {
        List<String> rows = jdbc.queryForList(
                "SELECT v FROM account_kv WHERE account_id = ? AND k = ?", String.class, accountId, ACCOUNT_DROP_RATES_KEY);
        return parseDropRates(rows.isEmpty() ? null : rows.get(0));
    }

    private Map<String, Double> parseDropRates(String raw) {
        Map<String, Double> out = new LinkedHashMap<>();
        if (raw == null || raw.isBlank()) return out;
        try {
            JsonNode n = json.readTree(raw);
            if (n.hasNonNull("dropRate") && n.get("dropRate").isNumber()) {
                out.put("dropRate", clampOptRate(n.get("dropRate").asDouble(), 0.0, 1000.0));
            }
            if (n.hasNonNull("rarityRate") && n.get("rarityRate").isNumber()) {
                out.put("rarityRate", clampOptRate(n.get("rarityRate").asDouble(), 0.01, 1000.0));
            }
        } catch (Exception ignored) { /* 异常视为未设置 */ }
        return out;
    }

    @GetMapping
    public Map<String, Object> list(@RequestParam(required = false) String q, @RequestParam(required = false) Integer role,
                                    @RequestParam(required = false) Integer status,
                                    @RequestParam(defaultValue = "1") int page, @RequestParam(defaultValue = "20") int size) {
        StringBuilder where = new StringBuilder(" WHERE 1=1");
        List<Object> args = new ArrayList<>();
        if (q != null && !q.isBlank()) {
            where.append(" AND (a.username LIKE ? OR a.id = ? OR a.last_login_ip LIKE ?)");
            args.add("%" + q.trim() + "%");
            args.add(q.trim().matches("\\d+") ? Long.parseLong(q.trim()) : -1);
            args.add("%" + q.trim() + "%");
        }
        if (role != null) { where.append(" AND a.role = ?"); args.add(role); }
        if (status != null) { where.append(" AND a.status = ?"); args.add(status); }
        int sz = Math.min(200, Math.max(1, size));
        Long total = jdbc.queryForObject("SELECT COUNT(*) FROM accounts a" + where, Long.class, args.toArray());
        List<Object> pageArgs = new ArrayList<>(args);
        pageArgs.add(sz);
        pageArgs.add((Math.max(1, page) - 1) * sz);
        List<Map<String, Object>> items = jdbc.queryForList(
                "SELECT a.id, a.username, a.role, a.status, a.ban_reason, a.cera, a.cera_point, a.max_slots, a.email, a.created_at, a.last_login_at, a.last_login_ip, "
                        + "(SELECT COUNT(*) FROM characters c WHERE c.account_id = a.id AND c.deleted = 0) AS character_count, "
                        + "(SELECT kv.v FROM account_kv kv WHERE kv.account_id = a.id AND kv.k = 'dropRates' LIMIT 1) AS drop_rates_raw "
                        + "FROM accounts a" + where + " ORDER BY a.id DESC LIMIT ? OFFSET ?", pageArgs.toArray());
        for (Map<String, Object> m : items) {
            m.put("online", !sessions.byAccount(((Number) m.get("id")).longValue()).isEmpty());
            Map<String, Double> dr = parseDropRates((String) m.remove("drop_rates_raw"));
            m.put("dropRate", dr.get("dropRate"));
            m.put("rarityRate", dr.get("rarityRate"));
        }
        return Map.of("total", total == null ? 0 : total, "items", items);
    }

    @GetMapping("/{id}")
    public Map<String, Object> get(@PathVariable long id) {
        Map<String, Object> m = new LinkedHashMap<>(jdbc.queryForMap(
                "SELECT id, username, role, status, ban_reason, cera, cera_point, max_slots, email, created_at, last_login_at, last_login_ip FROM accounts WHERE id = ?", id));
        m.put("characters", jdbc.queryForList("SELECT id, name, job, grow_type, level, gold, deleted, created_at, last_login_at FROM characters WHERE account_id = ? ORDER BY deleted, display_order, id", id));
        m.put("online", !sessions.byAccount(id).isEmpty());
        Map<String, Double> dr = readAccountDropRates(id);
        m.put("dropRate", dr.get("dropRate"));
        m.put("rarityRate", dr.get("rarityRate"));
        return m;
    }

    public record CreateReq(String username, String password, Integer role) {}

    @RequireRole(2)
    @PostMapping
    public Map<String, Object> create(@RequestBody CreateReq r, HttpServletRequest req) {
        long id = auth.register(r.username(), r.password(), r.role() == null ? 0 : Math.max(0, Math.min(2, r.role())));
        api.audit(req, "创建账号", r.username(), "role=" + r.role());
        return Map.of("ok", true, "id", id);
    }

    /** 修改账号：status/banReason/cera/ceraPoint/maxSlots/email；role 仅超级管理员可改。 */
    @PutMapping("/{id}")
    public Map<String, Object> update(@PathVariable long id, @RequestBody Map<String, Object> body, HttpServletRequest req) throws Exception {
        AuthService.Token op = ApiSupport.require(req);
        Map<String, Object> cols = new LinkedHashMap<>();
        if (body.containsKey("role")) {
            if (op.role() < 2) throw new IllegalArgumentException("只有超级管理员可以调整账号身份");
            if (op.accountId() == id) throw new IllegalArgumentException("不能修改自己的身份");
            cols.put("role", Math.max(0, Math.min(2, ((Number) body.get("role")).intValue())));
        }
        if (body.containsKey("status")) cols.put("status", ((Number) body.get("status")).intValue() != 0 ? 1 : 0);
        if (body.containsKey("banReason")) cols.put("ban_reason", body.get("banReason"));
        if (body.containsKey("cera")) cols.put("cera", Math.max(0, ((Number) body.get("cera")).longValue()));
        if (body.containsKey("ceraPoint")) cols.put("cera_point", Math.max(0, ((Number) body.get("ceraPoint")).longValue()));
        if (body.containsKey("maxSlots")) cols.put("max_slots", Math.max(1, Math.min(32, ((Number) body.get("maxSlots")).intValue())));
        if (body.containsKey("email")) cols.put("email", body.get("email"));
        boolean touchRates = body.containsKey("dropRate") || body.containsKey("rarityRate");
        if (cols.isEmpty() && !touchRates) return Map.of("ok", true);

        List<GameSession> online = sessions.byAccount(id);
        Map<String, Double> nextRates = null;
        if (touchRates) {
            nextRates = new LinkedHashMap<>(readAccountDropRates(id));
            if (body.containsKey("dropRate")) {
                Double dr = clampOptRate(body.get("dropRate"), 0.0, 1000.0);
                if (dr == null) nextRates.remove("dropRate");
                else nextRates.put("dropRate", dr);
            }
            if (body.containsKey("rarityRate")) {
                Double rr = clampOptRate(body.get("rarityRate"), 0.01, 1000.0);
                if (rr == null) nextRates.remove("rarityRate");
                else nextRates.put("rarityRate", rr);
            }
        }
        String rawRates = nextRates == null ? null : (nextRates.isEmpty() ? null : json.writeValueAsString(nextRates));

        if (!online.isEmpty()) {
            // 在线：在会话线程里修改内存存档并落库，再调用 gm.syncAccount 推送给客户端（如点券）
            for (GameSession s : online) {
                s.lane().submit(() -> {
                    if (s.account() != null) {
                        for (Map.Entry<String, Object> e : cols.entrySet()) s.account().row().set(e.getKey(), e.getValue());
                        if (touchRates) {
                            if (rawRates == null) s.account().kv().remove(ACCOUNT_DROP_RATES_KEY);
                            else s.account().kv().setRaw(ACCOUNT_DROP_RATES_KEY, rawRates);
                        }
                    }
                    runtime.flush(s);
                    return null;
                }).get(5, TimeUnit.SECONDS);
                if (!cols.isEmpty()) {
                    try {
                        runtime.callLibrary(s, "gm", "syncAccount").get(5, TimeUnit.SECONDS);
                    } catch (Exception ignored) {
                        // gm 库不存在或未实现时忽略：数据已落库
                    }
                }
            }
        } else {
            if (!cols.isEmpty()) {
                List<Object> args = new ArrayList<>();
                StringBuilder set = new StringBuilder();
                for (Map.Entry<String, Object> e : cols.entrySet()) {
                    if (!set.isEmpty()) set.append(',');
                    set.append('`').append(e.getKey()).append("`=?");
                    args.add(e.getValue());
                }
                args.add(id);
                jdbc.update("UPDATE accounts SET " + set + " WHERE id = ?", args.toArray());
            }
            if (touchRates) {
                if (rawRates == null) jdbc.update("DELETE FROM account_kv WHERE account_id = ? AND k = ?", id, ACCOUNT_DROP_RATES_KEY);
                else jdbc.update("INSERT INTO account_kv (account_id, k, v) VALUES (?, ?, ?) ON DUPLICATE KEY UPDATE v = VALUES(v)",
                        id, ACCOUNT_DROP_RATES_KEY, rawRates);
            }
        }
        if (cols.containsKey("role") || Integer.valueOf(1).equals(cols.get("status"))) {
            auth.revokeAll(id);
            if (Integer.valueOf(1).equals(cols.get("status"))) for (GameSession s : online) s.close("账号被封禁");
        }
        String auditDetail = cols + (touchRates ? " dropRates=" + (nextRates.isEmpty() ? "global" : nextRates) : "");
        api.audit(req, "修改账号", String.valueOf(id), auditDetail);
        return Map.of("ok", true);
    }

    public record PasswordReq(String password) {}

    @PostMapping("/{id}/password")
    public Map<String, Object> password(@PathVariable long id, @RequestBody PasswordReq r, HttpServletRequest req) {
        AuthService.Token op = ApiSupport.require(req);
        AuthService.Account target = auth.find(id);
        if (target == null) throw new IllegalArgumentException("账号不存在");
        if (target.role() >= op.role() && op.accountId() != id) throw new IllegalArgumentException("不能重置同级或更高身份账号的密码");
        auth.setPassword(id, r.password());
        auth.revokeAll(id);
        api.audit(req, "重置密码", target.username(), null);
        return Map.of("ok", true);
    }

    @PostMapping("/{id}/kick")
    public Map<String, Object> kick(@PathVariable long id, HttpServletRequest req) {
        for (GameSession s : sessions.byAccount(id)) s.close("GM 踢下线");
        api.audit(req, "踢下线账号", String.valueOf(id), null);
        return Map.of("ok", true);
    }

    @RequireRole(2)
    @DeleteMapping("/{id}")
    public Map<String, Object> delete(@PathVariable long id, HttpServletRequest req) {
        AuthService.Token op = ApiSupport.require(req);
        if (op.accountId() == id) throw new IllegalArgumentException("不能删除自己");
        for (GameSession s : sessions.byAccount(id)) s.close("账号已删除");
        AuthService.Account a = auth.find(id);
        jdbc.update("DELETE FROM accounts WHERE id = ?", id);
        auth.revokeAll(id);
        api.audit(req, "删除账号", a == null ? String.valueOf(id) : a.username(), null);
        return Map.of("ok", true);
    }
}
