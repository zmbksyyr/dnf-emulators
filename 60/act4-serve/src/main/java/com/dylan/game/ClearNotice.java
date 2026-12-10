package com.dylan.game;

import com.dylan.store.AuditStore;
import com.dylan.store.GameStore;

import java.time.LocalDateTime;
import java.time.format.DateTimeFormatter;
import java.util.ArrayList;

/**
 * 通关全服播报：玩家通关时把通关时间、副本、伤害、无色小晶块用量发给全服在线玩家，大家一起监督。
 *
 * <p>开关和要播报的副本由外部管理工具写进 s1a5_gateway.config（{@code clear_notice_enabled}、
 * {@code clear_notice_dungeons}），这里每 10 秒最多重读一次。副本列表为空 = 所有副本都播。
 * 伤害取本局打死的怪受到的伤害：总伤害 = 每只怪的伤害相加，单怪最高 = 伤害最多的那一只。
 */
public final class ClearNotice {

    private static final DateTimeFormatter TIME_FMT = DateTimeFormatter.ofPattern("yyyy年MM月dd日 HH:mm:ss");
    private static final long CONFIG_TTL_MS = 10_000L;
    private static final String[] DIFFICULTY = {"普通级", "冒险级", "勇士级", "王者级"};

    private static volatile AuditStore.ClearNoticeConfig cached;
    private static volatile long cachedAtMs;

    private ClearNotice() {
    }

    private static AuditStore.ClearNoticeConfig config(GameStore store) {
        long now = System.currentTimeMillis();
        AuditStore.ClearNoticeConfig c = cached;
        if (c != null && now - cachedAtMs < CONFIG_TTL_MS) {
            return c;
        }
        try {
            c = store.audit().readClearNoticeConfig();
        } catch (RuntimeException e) {
            System.err.println("[通关播报] 读取设置失败：" + e.getMessage());
            c = new AuditStore.ClearNoticeConfig(false, java.util.Set.of());
        }
        cached = c;
        cachedAtMs = now;
        return c;
    }

    /** 通关结算时调用（每个队员各播一条，用各自的数据）。 */
    public static void onClear(GameSession s, int dungeonId, int difficulty) {
        if (s == null || s.store() == null) {
            return;
        }
        if (!config(s.store()).covers(dungeonId)) {
            return;
        }
        DungeonRunSummary summary = s.runSummary();
        if (summary == null) {
            return;
        }
        String dungeonName = summary.dungeonName();
        if ((dungeonName == null || dungeonName.isBlank()) && s.scripts() != null) {
            dungeonName = s.scripts().dungeonName(dungeonId);
        }
        if (dungeonName == null || dungeonName.isBlank()) {
            dungeonName = "副本#" + dungeonId;
        }
        String player = s.characName() == null || s.characName().isBlank()
                ? "角色#" + s.characNo() : s.characName();
        String diff = difficulty >= 0 && difficulty < DIFFICULTY.length ? DIFFICULTY[difficulty] : "难度" + difficulty;
        long seconds = Math.max(0, summary.elapsedMillis() / 1000);

        String text = "【通关播报】" + LocalDateTime.now().format(TIME_FMT)
                + " 玩家[" + player + "] 通关 [" + dungeonName + "·" + diff + "]"
                + " 总伤害 " + summary.totalDamage()
                + "，单怪最高 " + summary.maxDamage()
                + "，使用无色 " + summary.clearCubesUsed() + " 个"
                + "，用时 " + (seconds / 60) + "分" + (seconds % 60) + "秒";
        System.out.println("[通关播报] " + text);
        for (GameSession other : new ArrayList<>(SessionRegistry.playing())) {
            try {
                other.run(() -> {
                    ChatService.system(other, text);
                    other.flush();
                });
            } catch (RuntimeException ignored) {
                // 个别会话已断开，不影响其他人
            }
        }
    }
}
