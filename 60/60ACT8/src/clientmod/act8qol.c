/* act8qol.c - ACT8 内辅 OP·105度 v2 (2026-12-20)
 *
 * 仿「DNF帮手」风格的多页签大面板（960x660）：
 *   页签：装备图鉴 / 卡片图鉴 / 宠物图鉴 / 深渊燃魂 / 内辅功能
 *   ~ 键呼出 / 再按 ~ 收起；背景插图 qol_bg.bmp，深渊燃魂页插图 qol_abyss.bmp（DLL 同目录）。
 *   图鉴数据：qol_db.txt（phase12/gen_qol_db.py 生成，GBK）。
 *   深渊燃魂：TCP 127.0.0.1:27002 {"op":"abyss",...} 与 Citris60.Server 控制口交互。
 *
 * 已生效(通用层, 不依赖 ACT8 RVA)：
 *   - 常显 FPS 小字 (IDirect3DDevice8::Present vtable[15] hook)
 *   - 连发热键（每槽：热键 + 毫秒/击 + 启用；IDirectInputDevice8::GetDeviceState vtable[9] hook）
 *   - 自动拾取 (模拟 DIK_X 0x2D, 周期 160ms; 默认关)
 * 待接入(需 ACT8 内部地址定位, 面板置灰显示)：
 *   - 副本固定 3S / 一键分解出售 / 顺图 / 自动翻牌 / 成人模式
 *
 * 编译(gcc i686):
 *   i686-w64-mingw32-gcc -shared -O2 -finput-charset=UTF-8 -fexec-charset=GBK \
 *       -o act8qol.dll act8qol.c -luser32 -lgdi32 -lws2_32 -lmsimg32 -static-libgcc
 */
#define _WIN32_WINNT 0x0501
#define WIN32_LEAN_AND_MEAN
#include <winsock2.h>
#include <windows.h>
#include <windowsx.h>
#include <stdio.h>
#include <stdarg.h>
#include <string.h>
#include <stdlib.h>
#include <stdint.h>
#include <math.h>
#include <shellapi.h>

#define QOL_TITLE   "105度游戏管家"
#define WIN_W       960
#define WIN_H       660
#define TITLE_H     44
#define TAB_Y       50
#define TAB_H       36
#define TAB_X0      16
#define TAB_W       112
#define TAB_STEP    116
#define FOOT_Y      618

#define LIST_X      16
#define LIST_W      596
#define LIST_HDR_Y  134
#define LIST_HDR_H  26
#define LIST_Y0     (LIST_HDR_Y + LIST_HDR_H)
#define LIST_ROW_H  24
#define LIST_ROWS   18
#define LIST_H      (LIST_ROWS * LIST_ROW_H)
#define SB_X        (LIST_X + LIST_W - 14)
#define SB_W        14

#define FPS_W       88
#define FPS_H       18

#define ED_EQ_NAME  101
#define ED_EQ_LV0   102
#define ED_EQ_LV1   103
#define ED_CD_NAME  104
#define ED_PT_NAME  105
#define ED_RATE0    110

/* wbload(wb_tables.h) 记录的 ACT8 导入槽(绝对 VA, imagebase=0x400000) */
#define IAT_D3D8_CREATE8   0x00d776b4u
#define IAT_DINPUT8_CREATE 0x00d77058u

static HINSTANCE g_hinst;
static char g_dir[MAX_PATH];
static char g_ini[MAX_PATH];
static char g_logp[MAX_PATH];
static char g_account[64];      /* 启动参数里的登录账号（ANSI） */
static char g_acc_utf8[192];    /* 同一账号的 UTF-8 形态（拼 JSON 用） */
static char g_server_ip[64] = "127.0.0.1";   /* 启动参数 token1：服务器 IP（s260 活动一览接口用） */

static void qlog(const char *fmt, ...)
{
    FILE *f;
    va_list ap;
    if (!g_logp[0]) return;
    f = fopen(g_logp, "a");
    if (!f) return;
    fprintf(f, "[%lu] ", GetTickCount());
    va_start(ap, fmt);
    vfprintf(f, fmt, ap);
    va_end(ap);
    fprintf(f, "\n");
    fclose(f);
}

/* ---------------- 配置 (qol.ini, GBK ANSI) ---------------- */
/* s186：「快捷行囊」页 10 项全带复选框（勾选=开启）。g_adult 仅保留旧 ini 兼容，不再使用 */
static const char *g_grade6[6] = { "普通", "高级", "稀有", "神器", "史诗", "勇者" };   /* 品质清单（bit0..5 = rarity 0..5） */
static int  g_g3s = 0, g_creat = 0, g_pick = 0;
static int  g_card = 2, g_turbo = 0, g_adult = 0;
static int  g_disj_on = 1, g_sell_on = 1, g_froom_on = 0, g_card_on = 0, g_infweight = 0;
/* s186：第 2/3 行 = 热键分解 / 热键出售（各绑一个热键；只处理右侧「品质清单」里填写的品质，沿用游戏允许的分解/出售状态） */
static int  g_disj_vk = 0, g_sell_vk = 0;                 /* 热键分解 / 热键出售 VK，0=未设置 */
static char g_disj_name[16] = "未设置", g_sell_name[16] = "未设置";
static int  g_disj_key_prev = 0, g_sell_key_prev = 0;
static DWORD g_disj_last = 0, g_sell_last = 0;
/* s186：第 6 行「顺图」= 热键 + 方向键（原顺图与顺图强制合并，必定强制：有怪也换房） */
static int  g_fr_vk = VK_CONTROL;                         /* 顺图热键 VK，默认 Ctrl；按住 + 方向键 */
static char g_fr_name[16] = "Ctrl";
static DWORD g_fr_last = 0;
/* s190：热键分解 / 热键出售 分开两个独立「品质选取框」+ 各自「等级范围」（留空 = 默认 1~60 级全部）
 *   g_disj_mask / g_sell_mask：位图 bit0..5 = 普通/高级/稀有/神器/史诗/勇者（0=框内为空）
 *   g_disj_lv_min/max、g_sell_lv_min/max：0=未填（留空；服务端按 1 / 60 处理）
 *   EDIT 子窗 g_ed_lv[4]：501 分解下限 / 502 分解上限 / 503 出售下限 / 504 出售上限 */
static int  g_disj_mask = 0, g_sell_mask = 0;
static int  g_disj_lv_min = 0, g_disj_lv_max = 0, g_sell_lv_min = 0, g_sell_lv_max = 0;
static HWND g_ed_lv[4] = { NULL, NULL, NULL, NULL };
/* s186：热键捕获行号（2 热键分解 / 3 热键出售 / 5 一键拾取 / 6 顺图），-1=无（原 g_pick_capture 升级为通用） */
static int  g_hk_cap = -1;
/* 2026-12-21：一键拾取按下热键 → 服务端把本房间地上可拾取物品按正常 GET_ITEM 规则逐个拾取一次 */
static int  g_pick_vk = 0x58;            /* 一键拾取热键 VK，默认 X */
static char g_pick_name[16] = "X";
static int  g_pick_key_prev = 0;         /* 上一 tick 热键按下状态（边沿触发用） */
static DWORD g_pick_last = 0;            /* 上次触发 tick（去抖） */
static char g_tkeys[128] = "";
static int  g_toggle_vk = VK_OEM_3;      /* ~ 键 0xC0 */
static int  g_hover = -1;                /* 快捷行囊页：鼠标悬停的行（美化高亮） */

typedef struct { int vk; int dik; int ms; int on; char name[16]; } TurboSlot;
#define TURBO_SLOTS 12
static TurboSlot g_slot[TURBO_SLOTS];

/* ---------------- 上帝模式（page 5，2026-12-20 phase13） ----------------
 * ① 无限霸体（开关；s186 由「免疫伤害」改名——服务端效果不变：受到致命伤害不会死亡并瞬间回满 HP/MP）
 *   ② 角色面板属性赋能（s172 起 14 项，全部服务端属性块直写；
 *   物理攻击/魔法攻击 2 项已去除，回避率移到原物理攻击位置，左 7 右 7 对齐）
 * ③ 一键秒杀（热键：按下后服务端秒杀当前房间全部怪物）
 * 本页所有改动都先进入「编辑态」，点「保存设置」后才写入 qol.ini + 下发服务端生效（包括免疫伤害/热键）。
 * 2026-12-20 晚：客户端按装备公式本地计算的 14 项（物防/魔防/物暴/魔暴/攻速/施放/移速/命中/僵直度/
 *   火冰光暗属性强化/城镇移动速度）服务端属性块写入不生效，已从上帝模式移除；内部 30 槽位保留兼容旧存档，
 *   移除项保存时恒置 0。 */
#define GOD_N 30
#define GOD_SHOW_N 14
/* 页面实际展示的 14 项（原始 30 项下标，s172）：左列 7 项 = HP/MP/力量/智力/体力/精神/回避率
 * （回避率移到原物理攻击位置），右列 7 项 = HP恢复量/MP恢复量/硬直/火冰光暗属性抗性；物理攻击(6)/魔法攻击(7) 已去除 */
static const int g_god_show[GOD_SHOW_N] = { 0, 1, 2, 3, 4, 5, 16, 17, 18, 20, 25, 26, 27, 28 };
static const char *g_god_names[GOD_N] = {
    "HP", "MP", "力量", "智力", "体力", "精神", "物理攻击", "魔法攻击", "物理防御", "魔法防御",
    "物理暴击", "魔法暴击", "攻击速度", "施放速度", "移动速度", "命中率", "回避率", "HP恢复量", "MP恢复量", "僵直度",
    "硬直", "火属性强化", "冰属性强化", "光属性强化", "暗属性强化", "火属性抗性", "冰属性抗性", "光属性抗性", "暗属性抗性", "城镇移动速度"
};
static const unsigned char g_god_pct[GOD_N] = {
    0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    1, 1, 1, 1, 1, 1, 1, 0, 0, 0,
    0, 0, 0, 0, 0, 0, 0, 0, 0, 1
};
#define GOD_MAXVAL 999999
static int  g_god_immune = 0;                 /* 已保存（生效中）：免疫伤害 */
static int  g_god_key = 0;                    /* 已保存（生效中）：一键秒杀热键 VK，0=未设置 */
static char g_god_key_name[16] = "未设置";
static int  g_god_val[GOD_N];                 /* 已保存：调整数值（绝对值） */
static int  g_god_dir[GOD_N];                 /* 已保存：+1 增加 / -1 减少 */
static int  g_god_immune_edit = 0;            /* 编辑态（未保存） */
static int  g_god_key_edit = 0;
static char g_god_key_edit_name[16] = "未设置";
static int  g_god_val_edit[GOD_N];
static int  g_god_dir_edit[GOD_N];
static int  g_god_capture = 0;                /* 1=正在捕获一键秒杀热键 */
static int  g_god_dirty = 0;                  /* 下发失败待重试 */
static DWORD g_god_last_try = 0;
static int  g_god_locked = 0;                 /* s252：GM 活动67「天界的神力」开启中 → 管家上帝模式属性锁定（不生效且无法保存） */
/* 属性支持状态：0=可编辑（服务端属性块直写生效）；1=随力量/智力自动换算（旧版，s172 起已无此类展示项）；
 * 2=已从上帝模式移除（客户端按装备公式本地计算/已去除项，保存时恒置 0） */
static const unsigned char g_god_support[GOD_N] = {
    0, 0, 0, 0, 0, 0, 2, 2, 2, 2,
    2, 2, 2, 2, 2, 2, 0, 0, 0, 2,
    0, 2, 2, 2, 2, 0, 0, 0, 0, 2
};
/* 数值规则：0=结果不能为负（0..cap）；1=有符号调整量（-cap..+cap） */
static const unsigned char g_god_lkind[GOD_N] = {
    0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    1, 1, 1, 1, 1, 1, 1, 0, 0, 0,
    0, 0, 0, 0, 0, 1, 1, 1, 1, 1
};
static const int g_god_lcap[GOD_N] = {
    999999, 999999, 3276, 3276, 3276, 3276, 999999, 999999, 999999, 999999,
    1000, 1000, 1000, 1000, 1000, 1000, 327, 1966, 1966, 999999,
    3276, 999999, 999999, 999999, 999999, 3276, 3276, 3276, 3276, 1000
};
static int  g_god_base[GOD_N];                /* 面板单位原始基础值（来自服务端 god_status.base） */
static int  g_god_alert_n = 0;                /* >0 = 显示「数值超出阈值」弹窗 */
static char g_god_alert_lines[8][120];

/* ---------------- 巅峰模式（page 6，2026-12-22 s161；页签位于上帝模式旁） ---------------- */
#define PK_N 4
static int  g_pk_grow = 0;                     /* 模块2 选中的转职分支 1..4；0=未选 */
static int  g_pk_awk = 0;                      /* 模块2 选中的一次觉醒 1..4（与转职分支同号）；0=未选 */
static int  g_pk_q[6];                         /* 模块3 完成任务：0全部 1主线 2支线 3每日 4重复 5成就 */
static int  g_pk_enh = 100;                    /* 模块4 强化成功率 %（s212 刻度尺 0–100；s226：字面百分比 0=必败 100=必成） */
static int  g_pk_enh_on = 0;                   /* s226 模块4 启用：0=关闭（走原概率） 1=按 g_pk_enh 百分比强制生效 */
static int  g_pk_enh_saved = 0;                /* 服务端已保存的强化成功率 % */
static int  g_pk_enh_on_saved = 0;             /* 服务端已保存的模块4 启用状态（服务端 enhance_pct = -1 即关闭） */
static int  g_pk_cs = 100;                     /* s185 模块5 合成必中率 %（s212 刻度尺 0–100；s226：0=永不出稀有 100=必中） */
static int  g_pk_cs_on = 0;                    /* s226 模块5 启用：0=关闭（走原概率） 1=按 g_pk_cs 百分比强制生效 */
static int  g_pk_cs_saved = 0;                 /* 服务端已保存的合成必中率 % */
static int  g_pk_cs_on_saved = 0;              /* 服务端已保存的模块5 启用状态 */
/* s238 模块4/5「免金币免材料」：普通强化/装扮合成不扣金币、不扣材料（炉岩炭 / 装扮合成器） */
static int  g_pk_enh_free = 0;                 /* 模块4 免金币免材料（编辑态） */
static int  g_pk_enh_free_saved = 0;           /* 服务端已保存值（peak_status enhance_free） */
static int  g_pk_cs_free = 0;                  /* 模块5 免金币免材料（编辑态） */
static int  g_pk_cs_free_saved = 0;            /* 服务端已保存值（peak_status compose_free） */
static int  g_pk_enh_locked = 0, g_pk_cs_locked = 0;   /* s234 活动 60 / 59 开启中 → 管家模块4 / 模块5 锁定（免金币免材料同样不可改） */
static char g_pk_charname[48] = "";            /* s240 当前角色名（peak_status name，GBK） */
/* s187 模块6 副职业专职：1 附魔师 / 2 炼金术师 / 3 分解师 / 4 控偶师（对应 PVF character/expertjob.lst 的 id） */
static int  g_pk_ej = 0;                       /* 选中的副职业 0=不执行 */
static int  g_pk_el = 1;                       /* 目标等级（编辑态；- 框 + 符号调整，1–11） */
static int  g_pk_el_dirty = 0;                 /* 用户已改过等级框（刷新时不覆盖） */
static int  g_pk_ej_cur = 0, g_pk_el_cur = 0, g_pk_eml_cur = 0;   /* 服务端当前副职业 / 熟练度等级 / 分解机等级 */
static int  g_pk_ready = 0;                    /* 最近一次 peak_status 是否读到角色 */
static int  g_pk_level = 0, g_pk_job = 0, g_pk_srv_grow = 0, g_pk_srv_awk = 0;   /* 服务端当前角色状态（peak_status 返回） */
static char g_pk_base[32] = "鬼剑士";
static char g_pk_jobn[PK_N][32] = { "剑魂", "鬼泣", "狂战士", "阿修罗" };
static char g_pk_awkn[PK_N][32] = { "剑圣", "弑魂", "狱血魔神", "大暗黑天" };
static char g_pk_class[160] = "";
static int  g_pk_alert_n = 0;
static char g_pk_alert_lines[5][150];
static DWORD g_pk_refresh_at = 0;             /* 保存提交后延迟刷新角色状态的时刻 */
static HWND g_ed_pk[5];                        /* s185：0=目标等级框（ID 400）；s187：1=副职业等级框（ID 401）；s212：2=强化成功率%（ID 402）/ 3=合成必中率%（ID 403）；s235：4=宠物目标等级框（ID 404） */
static int  g_pk_hlv = 0;                      /* s185 模块1：输入框里的目标等级（编辑态，初始=当前等级） */
static int  g_pk_hlv_dirty = 0;                /* s185 模块1：用户已改过（拖动刻度尺或手输），刷新时不再覆盖输入框 */
static int  g_pk_sl_drag = 0;                  /* s212 刻度尺拖动：0=无 1=模块1角色等级 2=模块4强化成功率% 3=模块5合成必中率% 4=s235 宠物等级 */
/* s235 模块1 宠物等级（复刻角色等级：出战的 space3 slot19 宠物，范围 1..物种 [max level]） */
static int  g_pk_pet_has = 0;                  /* 是否穿戴出战宠物（peak_status pet_has） */
static int  g_pk_pet_level = 0;                /* 当前宠物等级（不动时显示） */
static int  g_pk_pet_max = 50;                 /* 物种 [max level] 上限（绝大多数 50；amy/bobo 20） */
static char g_pk_pet_name[48] = "";            /* 出战宠物名（GBK） */
static int  g_pk_hplv = 0;                     /* 宠物目标等级（编辑态，初始=当前宠物等级） */
static int  g_pk_hplv_dirty = 0;               /* 用户已改过宠物目标等级（刷新时不覆盖） */

/* 巅峰模式：UTF-8 → 本进程 ANSI(GBK) 显示转换（服务端 JSON 为 UTF-8 中文） */
static void pk_u8_to_gbk(const char *src, char *dst, int n)
{
    wchar_t wbuf[256];
    int wl;
    dst[0] = 0;
    if (!src || !*src || n <= 1) return;
    wl = MultiByteToWideChar(CP_UTF8, 0, src, -1, wbuf, 256);
    if (wl <= 0) { lstrcpynA(dst, src, n); return; }
    WideCharToMultiByte(CP_ACP, 0, wbuf, -1, dst, n, NULL, NULL);
    dst[n - 1] = 0;
}

static void save_config(void);
static void god_show_edits_text(void);
static void sync_edit_vis(void);
static int qol_row_at(int x, int y);
static void toast(const char *s);

static int parse_vk(const char *s)
{
    if (!s || !*s) return VK_OEM_3;
    if (s[0] == '~' || s[0] == '`') return VK_OEM_3;
    if ((s[0] == 'F' || s[0] == 'f') && s[1] >= '1' && s[1] <= '9') {
        int n = atoi(s + 1);
        if (n >= 1 && n <= 12) return VK_F1 + n - 1;
    }
    if (s[1] == 0) {
        char c = s[0];
        if (c >= 'a' && c <= 'z') c = (char)(c - 32);
        if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return c;
    }
    return VK_OEM_3;
}

static int dik_from_char(char ch)
{
    if (ch >= 'a' && ch <= 'z') ch = (char)(ch - 'a' + 'A');
    switch (ch) {
    case 'A': return 0x1E; case 'B': return 0x30; case 'C': return 0x2E; case 'D': return 0x20;
    case 'E': return 0x12; case 'F': return 0x21; case 'G': return 0x22; case 'H': return 0x23;
    case 'I': return 0x17; case 'J': return 0x24; case 'K': return 0x25; case 'L': return 0x26;
    case 'M': return 0x32; case 'N': return 0x31; case 'O': return 0x18; case 'P': return 0x19;
    case 'Q': return 0x10; case 'R': return 0x13; case 'S': return 0x1F; case 'T': return 0x14;
    case 'U': return 0x16; case 'V': return 0x2F; case 'W': return 0x11; case 'X': return 0x2D;
    case 'Y': return 0x15; case 'Z': return 0x2C;
    case '0': return 0x0B; case '1': return 0x02; case '2': return 0x03; case '3': return 0x04;
    case '4': return 0x05; case '5': return 0x06; case '6': return 0x07; case '7': return 0x08;
    case '8': return 0x09; case '9': return 0x0A;
    }
    return 0;
}

/* 2026-12-21：热键支持「键盘上存在的全部按键」。
 * vk_allowed：捕获时接受的 VK 范围（8..254，含 OEM 标点 ; ' , . / - = [ ] \ `、反引号、
 *   小键盘 0-9 及运算键、Insert/Del/Home/End/PgUp/PgDn、CapsLock/NumLock/ScrollLock、
 *   PrintScreen/Pause、Win/Apps/菜单键、退格/回车/空格、方向键、F1-F12、Esc 等全部键盘按键）。
 * is_toggle_vk：CapsLock/NumLock/ScrollLock 的 GetAsyncKeyState 高亮位表示「开锁状态」而不是
 *   「正按下」，捕获与触发都改用状态变化（翻转）作为按下沿。 */
static int vk_allowed(int vk)
{
    return vk >= 8 && vk <= 254;
}

static int is_toggle_vk(int vk)
{
    return vk == VK_CAPITAL || vk == VK_NUMLOCK || vk == VK_SCROLL;
}

static int vk_to_dik(int vk)
{
    if (vk >= 'A' && vk <= 'Z') return dik_from_char((char)vk);
    if (vk >= '0' && vk <= '9') return dik_from_char((char)vk);
    if (vk >= VK_F1 && vk <= VK_F10) return 0x3B + (vk - VK_F1);
    if (vk == VK_F11) return 0x57;
    if (vk == VK_F12) return 0x58;
    if (vk >= VK_NUMPAD0 && vk <= VK_NUMPAD9) {
        static const unsigned char np[10] = { 0x52, 0x4F, 0x50, 0x51, 0x4B, 0x4C, 0x4D, 0x47, 0x48, 0x49 };
        return np[vk - VK_NUMPAD0];
    }
    switch (vk) {
    case VK_SPACE:    return 0x39;
    case VK_LEFT:     return 0xCB;
    case VK_RIGHT:    return 0xCD;
    case VK_UP:       return 0xC8;
    case VK_DOWN:     return 0xD0;
    case VK_CONTROL:  return 0x1D;
    case VK_LCONTROL: return 0x1D;
    case VK_RCONTROL: return 0x9D;
    case VK_SHIFT:    return 0x2A;
    case VK_LSHIFT:   return 0x2A;
    case VK_RSHIFT:   return 0x36;
    case VK_MENU:     return 0x38;
    case VK_LMENU:    return 0x38;
    case VK_RMENU:    return 0xB8;
    case VK_TAB:      return 0x0F;
    case VK_HOME:     return 0xC7;
    case VK_END:      return 0xCF;
    case VK_DELETE:   return 0xD3;
    case VK_INSERT:   return 0xD2;
    case VK_PRIOR:    return 0xC9;
    case VK_NEXT:     return 0xD1;
    case VK_BACK:     return 0x0E;
    case VK_RETURN:   return 0x1C;
    case VK_ESCAPE:   return 0x01;
    case VK_CAPITAL:  return 0x3A;
    case VK_NUMLOCK:  return 0x45;
    case VK_SCROLL:   return 0x46;
    case VK_SNAPSHOT: return 0xB7;
    case VK_PAUSE:    return 0xC5;
    case VK_LWIN:     return 0xDB;
    case VK_RWIN:     return 0xDC;
    case VK_APPS:     return 0xDD;
    case VK_MULTIPLY: return 0x37;
    case VK_ADD:      return 0x4E;
    case VK_SUBTRACT: return 0x4A;
    case VK_DECIMAL:  return 0x53;
    case VK_DIVIDE:   return 0xB5;
    case VK_OEM_1:    return 0x27;   /* ; : */
    case VK_OEM_PLUS: return 0x0D;   /* = + */
    case VK_OEM_COMMA:return 0x33;   /* , < */
    case VK_OEM_MINUS:return 0x0C;   /* - _ */
    case VK_OEM_PERIOD:return 0x34;  /* . > */
    case VK_OEM_2:    return 0x35;   /* / ? */
    case VK_OEM_3:    return 0x29;   /* ` ~ */
    case VK_OEM_4:    return 0x1A;   /* [ { */
    case VK_OEM_5:    return 0x2B;   /* \ | （中文输入法下的「、」键） */
    case VK_OEM_6:    return 0x1B;   /* ] } */
    case VK_OEM_7:    return 0x28;   /* ' " */
    case VK_OEM_102:  return 0x56;   /* 额外 <> 键 */
    }
    return 0;
}

static void vk_name(int vk, char *out)
{
    if (vk >= 'A' && vk <= 'Z') { out[0] = (char)vk; out[1] = 0; return; }
    if (vk >= '0' && vk <= '9') { out[0] = (char)vk; out[1] = 0; return; }
    if (vk >= VK_F1 && vk <= VK_F12) { _snprintf(out, 16, "F%d", vk - VK_F1 + 1); out[15] = 0; return; }
    if (vk >= VK_NUMPAD0 && vk <= VK_NUMPAD9) { _snprintf(out, 16, "小键盘%d", vk - VK_NUMPAD0); out[15] = 0; return; }
    switch (vk) {
    case VK_SPACE:    lstrcpyA(out, "空格"); return;
    case VK_LEFT:     lstrcpyA(out, "←"); return;
    case VK_RIGHT:    lstrcpyA(out, "→"); return;
    case VK_UP:       lstrcpyA(out, "↑"); return;
    case VK_DOWN:     lstrcpyA(out, "↓"); return;
    case VK_CONTROL:  case VK_LCONTROL: lstrcpyA(out, "Ctrl"); return;
    case VK_RCONTROL: lstrcpyA(out, "右Ctrl"); return;
    case VK_SHIFT:    case VK_LSHIFT:   lstrcpyA(out, "Shift"); return;
    case VK_RSHIFT:   lstrcpyA(out, "右Shift"); return;
    case VK_MENU:     case VK_LMENU:    lstrcpyA(out, "Alt"); return;
    case VK_RMENU:    lstrcpyA(out, "右Alt"); return;
    case VK_TAB:      lstrcpyA(out, "Tab"); return;
    case VK_HOME:     lstrcpyA(out, "Home"); return;
    case VK_END:      lstrcpyA(out, "End"); return;
    case VK_DELETE:   lstrcpyA(out, "Del"); return;
    case VK_INSERT:   lstrcpyA(out, "Ins"); return;
    case VK_PRIOR:    lstrcpyA(out, "PgUp"); return;
    case VK_NEXT:     lstrcpyA(out, "PgDn"); return;
    case VK_BACK:     lstrcpyA(out, "退格"); return;
    case VK_RETURN:   lstrcpyA(out, "回车"); return;
    case VK_ESCAPE:   lstrcpyA(out, "Esc"); return;
    case VK_CAPITAL:  lstrcpyA(out, "Caps"); return;
    case VK_NUMLOCK:  lstrcpyA(out, "NumLock"); return;
    case VK_SCROLL:   lstrcpyA(out, "ScrLock"); return;
    case VK_SNAPSHOT: lstrcpyA(out, "截屏"); return;
    case VK_PAUSE:    lstrcpyA(out, "Pause"); return;
    case VK_LWIN:     lstrcpyA(out, "左Win"); return;
    case VK_RWIN:     lstrcpyA(out, "右Win"); return;
    case VK_APPS:     lstrcpyA(out, "菜单键"); return;
    case VK_MULTIPLY: lstrcpyA(out, "小键盘*"); return;
    case VK_ADD:      lstrcpyA(out, "小键盘+"); return;
    case VK_SUBTRACT: lstrcpyA(out, "小键盘-"); return;
    case VK_DIVIDE:   lstrcpyA(out, "小键盘/"); return;
    case VK_DECIMAL:  lstrcpyA(out, "小键盘."); return;
    case VK_OEM_1:    lstrcpyA(out, ";"); return;
    case VK_OEM_PLUS: lstrcpyA(out, "="); return;
    case VK_OEM_COMMA:lstrcpyA(out, ","); return;
    case VK_OEM_MINUS:lstrcpyA(out, "-"); return;
    case VK_OEM_PERIOD:lstrcpyA(out, "."); return;
    case VK_OEM_2:    lstrcpyA(out, "/"); return;
    case VK_OEM_3:    lstrcpyA(out, "`"); return;
    case VK_OEM_4:    lstrcpyA(out, "["); return;
    case VK_OEM_5:    lstrcpyA(out, "\\"); return;
    case VK_OEM_6:    lstrcpyA(out, "]"); return;
    case VK_OEM_7:    lstrcpyA(out, "'"); return;
    case VK_OEM_102:  lstrcpyA(out, "<"); return;
    }
    lstrcpyA(out, "未设置");
}

static int clamp_int(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }

/* ---------------- s186/s190 快捷行囊辅助：修饰键归一 / 按键按下 ---------------- */
static int norm_mod_vk(int vk)
{
    if (vk == VK_LCONTROL || vk == VK_RCONTROL) return VK_CONTROL;
    if (vk == VK_LSHIFT || vk == VK_RSHIFT) return VK_SHIFT;
    if (vk == VK_LMENU || vk == VK_RMENU) return VK_MENU;
    return vk;
}

static int vk_down(int vk)
{
    if (vk == VK_CONTROL)
        return (GetAsyncKeyState(VK_CONTROL) & 0x8000) || (GetAsyncKeyState(VK_LCONTROL) & 0x8000) || (GetAsyncKeyState(VK_RCONTROL) & 0x8000);
    if (vk == VK_MENU)
        return (GetAsyncKeyState(VK_MENU) & 0x8000) || (GetAsyncKeyState(VK_LMENU) & 0x8000) || (GetAsyncKeyState(VK_RMENU) & 0x8000);
    if (vk == VK_SHIFT)
        return (GetAsyncKeyState(VK_SHIFT) & 0x8000) || (GetAsyncKeyState(VK_LSHIFT) & 0x8000) || (GetAsyncKeyState(VK_RSHIFT) & 0x8000);
    return (GetAsyncKeyState(vk) & 0x8000) != 0;
}

/* 深渊燃魂 - UI 状态（服务端为准，[abyss] 仅做离线缓存） */
static const int g_rate_default[4] = { 0, 991, 2, 7 };   /* 0.1% 单位：普通/高级/神器/史诗 */
static int  g_arate[4] = { 0, 991, 2, 7 };
static int  g_ab_free = 0, g_ab_free_dirty = 0, g_ab_free_srv = 0;
static int  g_ab_unlocked = 0, g_ab_srv_ok = 0;
static int  g_ab_confirm = 0;
static DWORD g_ab_wait_until = 0, g_ab_last_try = 0;

static void load_config(void)
{
    char buf[256];
    int i;
    GetPrivateProfileStringA("overlay", "toggle_key", "~", buf, sizeof(buf), g_ini);
    g_toggle_vk = parse_vk(buf);
    g_g3s      = (int)GetPrivateProfileIntA("score", "grade_3s", 0, g_ini);
    /* s186：阈值(disjoint_grade/sell_grade) → 热键分解/热键出售 + 品质清单位图 */
    g_disj_vk = (int)GetPrivateProfileIntA("action", "disjoint_vk", 0, g_ini);
    if (!vk_allowed(g_disj_vk)) g_disj_vk = 0;
    g_disj_vk = norm_mod_vk(g_disj_vk);
    vk_name(g_disj_vk, g_disj_name);
    g_sell_vk = (int)GetPrivateProfileIntA("action", "sell_vk", 0, g_ini);
    if (!vk_allowed(g_sell_vk)) g_sell_vk = 0;
    g_sell_vk = norm_mod_vk(g_sell_vk);
    vk_name(g_sell_vk, g_sell_name);
    /* s190：热键分解 / 热键出售 分开两个品质选取框 + 各自等级范围（旧 ini 只有 grade_mask → 首次迁移两边都取旧值） */
    {
        char cb[32];
        int legacy = (int)GetPrivateProfileIntA("action", "grade_mask", 0, g_ini) & 63;
        GetPrivateProfileStringA("action", "disj_mask", "", cb, sizeof(cb), g_ini);
        g_disj_mask = cb[0] ? (atoi(cb) & 63) : legacy;
        GetPrivateProfileStringA("action", "sell_mask", "", cb, sizeof(cb), g_ini);
        g_sell_mask = cb[0] ? (atoi(cb) & 63) : legacy;
    }
    g_disj_lv_min = clamp_int((int)GetPrivateProfileIntA("action", "disj_lv_min", 0, g_ini), 0, 60);
    g_disj_lv_max = clamp_int((int)GetPrivateProfileIntA("action", "disj_lv_max", 0, g_ini), 0, 60);
    g_sell_lv_min = clamp_int((int)GetPrivateProfileIntA("action", "sell_lv_min", 0, g_ini), 0, 60);
    g_sell_lv_max = clamp_int((int)GetPrivateProfileIntA("action", "sell_lv_max", 0, g_ini), 0, 60);
    g_creat  = (int)GetPrivateProfileIntA("action", "include_creature", 0, g_ini);
    g_pick   = (int)GetPrivateProfileIntA("action", "auto_pick", 0, g_ini);
    g_pick_vk = (int)GetPrivateProfileIntA("action", "pick_key_vk", 0x58, g_ini);
    if (!vk_allowed(g_pick_vk)) g_pick_vk = 0x58;   /* 2026-12-21：全键盘任意键，不再要求 vk_to_dik 有映射 */
    vk_name(g_pick_vk, g_pick_name);
    /* s186：顺图热键（原 fast_room=1 Ctrl / 2 Alt → fast_room_vk；顺图必强制，fast_room_force 不再单独开关） */
    g_fr_vk = (int)GetPrivateProfileIntA("action", "fast_room_vk", 0, g_ini);
    if (!vk_allowed(g_fr_vk)) g_fr_vk = VK_CONTROL;
    g_fr_vk = norm_mod_vk(g_fr_vk);
    vk_name(g_fr_vk, g_fr_name);
    g_card   = (int)GetPrivateProfileIntA("action", "auto_card", 0, g_ini);
    g_turbo  = (int)GetPrivateProfileIntA("action", "turbo_enable", 0, g_ini);
    GetPrivateProfileStringA("action", "turbo_keys", "", g_tkeys, sizeof(g_tkeys), g_ini);
    g_adult  = (int)GetPrivateProfileIntA("display", "adult_mode", 0, g_ini);
    /* s186：「快捷行囊」页 10 项全部带复选框；旧 ini 没写 *_on 键时按旧值推导开关状态 */
    g_disj_on   = (int)GetPrivateProfileIntA("action", "disjoint_on", 1, g_ini) ? 1 : 0;
    g_sell_on   = (int)GetPrivateProfileIntA("action", "sell_on", 1, g_ini) ? 1 : 0;
    g_froom_on  = (int)GetPrivateProfileIntA("action", "fast_room_on", 0, g_ini) ? 1 : 0;
    g_card_on   = (int)GetPrivateProfileIntA("action", "auto_card_on", g_card > 0 ? 1 : 0, g_ini) ? 1 : 0;
    g_infweight = (int)GetPrivateProfileIntA("action", "inf_weight", 0, g_ini) ? 1 : 0;
    g_card  = (g_card < 1 || g_card > 4) ? 2 : g_card;   /* 自动翻牌：第 1..4 张，开关由复选框决定 */
    g_hk_cap = -1;

    for (i = 0; i < TURBO_SLOTS; i++) {
        char k[32];
        TurboSlot *s = &g_slot[i];
        _snprintf(k, sizeof(k), "slot%d_vk", i); k[sizeof(k) - 1] = 0;
        s->vk = (int)GetPrivateProfileIntA("turbo", k, 0, g_ini);
        _snprintf(k, sizeof(k), "slot%d_ms", i); k[sizeof(k) - 1] = 0;
        s->ms = clamp_int((int)GetPrivateProfileIntA("turbo", k, 100, g_ini), 1, 2000);
        _snprintf(k, sizeof(k), "slot%d_on", i); k[sizeof(k) - 1] = 0;
        s->on = (int)GetPrivateProfileIntA("turbo", k, 1, g_ini);
        s->dik = (s->vk > 0) ? vk_to_dik(s->vk) : 0;
        if (s->vk > 0 && !s->dik) s->dik = (int)MapVirtualKeyA((UINT)s->vk, 0);   /* 全键盘兜底：OEM/小键盘等直接取扫描码 */
        if (s->vk > 0 && !s->dik) s->dik = 0;
        vk_name(s->vk, s->name);
    }
    /* 旧版 [action] turbo_keys 迁移：没配槽位时按字符建槽（30ms） */
    {
        int any = 0;
        for (i = 0; i < TURBO_SLOTS; i++) if (g_slot[i].dik) any = 1;
        if (!any && g_tkeys[0] && g_turbo) {
            int n = 0;
            const char *p;
            for (p = g_tkeys; *p && n < TURBO_SLOTS; p++) {
                char uc = *p;
                int d, v;
                if (uc >= 'a' && uc <= 'z') uc = (char)(uc - 32);
                d = dik_from_char(uc);
                if (d <= 0) continue;
                for (v = 0; v < 256; v++) if (vk_to_dik(v) == d) break;
                if (v >= 256) continue;
                g_slot[n].vk = v; g_slot[n].dik = d; g_slot[n].ms = 30; g_slot[n].on = 1;
                vk_name(v, g_slot[n].name);
                n++;
            }
        }
    }
    for (i = 0; i < 4; i++) {
        char k[16];
        _snprintf(k, sizeof(k), "rate%d", i); k[sizeof(k) - 1] = 0;
        g_arate[i] = (int)GetPrivateProfileIntA("abyss", k, g_rate_default[i], g_ini);
    }
    /* 上帝模式（qol.ini [god] 只做本地面板缓存；权威状态在服务端 runtime\qol_god.json） */
    g_god_immune = (int)GetPrivateProfileIntA("god", "immune", 0, g_ini) ? 1 : 0;
    g_god_key = (int)GetPrivateProfileIntA("god", "key_vk", 0, g_ini);
    if (g_god_key < 0 || g_god_key > 254) g_god_key = 0;
    vk_name(g_god_key, g_god_key_name);
    for (i = 0; i < GOD_N; i++) {
        char k[24];
        _snprintf(k, sizeof(k), "dir%d", i); k[sizeof(k) - 1] = 0;
        g_god_dir[i] = (int)GetPrivateProfileIntA("god", k, 1, g_ini) < 0 ? -1 : 1;
        _snprintf(k, sizeof(k), "val%d", i); k[sizeof(k) - 1] = 0;
        g_god_val[i] = clamp_int((int)GetPrivateProfileIntA("god", k, 0, g_ini), 0, GOD_MAXVAL);
        g_god_dir_edit[i] = g_god_dir[i];
        g_god_val_edit[i] = g_god_val[i];
    }
    /* 自动换算项 / 已移除项：本地缓存一律清零，避免旧存档里的无效数值继续显示或下发 */
    for (i = 0; i < GOD_N; i++) {
        if (g_god_support[i] == 0) continue;
        g_god_val[i] = 0; g_god_dir[i] = 1; g_god_val_edit[i] = 0; g_god_dir_edit[i] = 1;
    }
    g_god_immune_edit = g_god_immune;
    g_god_key_edit = g_god_key;
    lstrcpynA(g_god_key_edit_name, g_god_key_name, sizeof(g_god_key_edit_name));
    qlog("config loaded: toggle_vk=%02x turbo=%d pick=%d pick_vk=%02x slots=%d god_immune=%d god_key=%02x disj_vk=%02x sell_vk=%02x fr_vk=%02x disj_mask=%d disj_lv=%d-%d sell_mask=%d sell_lv=%d-%d",
         g_toggle_vk, g_turbo, g_pick, g_pick_vk, TURBO_SLOTS, g_god_immune, g_god_key, g_disj_vk, g_sell_vk, g_fr_vk,
         g_disj_mask, g_disj_lv_min, g_disj_lv_max, g_sell_mask, g_sell_lv_min, g_sell_lv_max);
}

static void save_config(void)
{
    int i;
    WritePrivateProfileStringA("score", "grade_3s", g_g3s ? "1" : "0", g_ini);
    /* s190：热键分解 / 热键出售 分开的品质框位图 + 各自等级范围（0=留空；旧 grade_mask 不再写入，仅迁移时读取） */
    {
        char b[16];
        _snprintf(b, sizeof(b), "%d", g_disj_vk); b[sizeof(b) - 1] = 0;
        WritePrivateProfileStringA("action", "disjoint_vk", b, g_ini);
        _snprintf(b, sizeof(b), "%d", g_sell_vk); b[sizeof(b) - 1] = 0;
        WritePrivateProfileStringA("action", "sell_vk", b, g_ini);
        _snprintf(b, sizeof(b), "%d", g_disj_mask & 63); b[sizeof(b) - 1] = 0;
        WritePrivateProfileStringA("action", "disj_mask", b, g_ini);
        _snprintf(b, sizeof(b), "%d", g_sell_mask & 63); b[sizeof(b) - 1] = 0;
        WritePrivateProfileStringA("action", "sell_mask", b, g_ini);
        _snprintf(b, sizeof(b), "%d", g_disj_lv_min); b[sizeof(b) - 1] = 0;
        WritePrivateProfileStringA("action", "disj_lv_min", b, g_ini);
        _snprintf(b, sizeof(b), "%d", g_disj_lv_max); b[sizeof(b) - 1] = 0;
        WritePrivateProfileStringA("action", "disj_lv_max", b, g_ini);
        _snprintf(b, sizeof(b), "%d", g_sell_lv_min); b[sizeof(b) - 1] = 0;
        WritePrivateProfileStringA("action", "sell_lv_min", b, g_ini);
        _snprintf(b, sizeof(b), "%d", g_sell_lv_max); b[sizeof(b) - 1] = 0;
        WritePrivateProfileStringA("action", "sell_lv_max", b, g_ini);
    }
    WritePrivateProfileStringA("action", "include_creature", g_creat ? "1" : "0", g_ini);
    WritePrivateProfileStringA("action", "auto_pick", g_pick ? "1" : "0", g_ini);
    {
        char pb[16];
        _snprintf(pb, sizeof(pb), "%d", g_pick_vk); pb[sizeof(pb) - 1] = 0;
        WritePrivateProfileStringA("action", "pick_key_vk", pb, g_ini);
    }
    {
        char b[16];
        _snprintf(b, sizeof(b), "%d", g_fr_vk); b[sizeof(b) - 1] = 0;
        WritePrivateProfileStringA("action", "fast_room_vk", b, g_ini);
        _snprintf(b, sizeof(b), "%d", g_card); b[sizeof(b) - 1] = 0;
        WritePrivateProfileStringA("action", "auto_card", b, g_ini);
    }
    WritePrivateProfileStringA("action", "fast_room_force", "1", g_ini);   /* s186：顺图必强制 */
    WritePrivateProfileStringA("action", "turbo_enable", g_turbo ? "1" : "0", g_ini);
    WritePrivateProfileStringA("action", "disjoint_on", g_disj_on ? "1" : "0", g_ini);
    WritePrivateProfileStringA("action", "sell_on", g_sell_on ? "1" : "0", g_ini);
    WritePrivateProfileStringA("action", "fast_room_on", g_froom_on ? "1" : "0", g_ini);
    WritePrivateProfileStringA("action", "auto_card_on", g_card_on ? "1" : "0", g_ini);
    WritePrivateProfileStringA("action", "inf_weight", g_infweight ? "1" : "0", g_ini);
    WritePrivateProfileStringA("display", "adult_mode", g_adult ? "1" : "0", g_ini);

    for (i = 0; i < TURBO_SLOTS; i++) {
        char k[32], b[16];
        _snprintf(k, sizeof(k), "slot%d_vk", i); k[sizeof(k) - 1] = 0;
        _snprintf(b, sizeof(b), "%d", g_slot[i].vk); b[sizeof(b) - 1] = 0;
        WritePrivateProfileStringA("turbo", k, b, g_ini);
        _snprintf(k, sizeof(k), "slot%d_ms", i); k[sizeof(k) - 1] = 0;
        _snprintf(b, sizeof(b), "%d", g_slot[i].ms); b[sizeof(b) - 1] = 0;
        WritePrivateProfileStringA("turbo", k, b, g_ini);
    }
    for (i = 0; i < 4; i++) {
        char k[16], b[16];
        _snprintf(k, sizeof(k), "rate%d", i); k[sizeof(k) - 1] = 0;
        _snprintf(b, sizeof(b), "%d", g_arate[i]); b[sizeof(b) - 1] = 0;
        WritePrivateProfileStringA("abyss", k, b, g_ini);
    }
    /* 上帝模式（只写已保存/生效中的值，编辑态不落盘） */
    WritePrivateProfileStringA("god", "immune", g_god_immune ? "1" : "0", g_ini);
    {
        char b[16];
        _snprintf(b, sizeof(b), "%d", g_god_key); b[sizeof(b) - 1] = 0;
        WritePrivateProfileStringA("god", "key_vk", b, g_ini);
    }
    for (i = 0; i < GOD_N; i++) {
        char k[24], b[16];
        _snprintf(k, sizeof(k), "dir%d", i); k[sizeof(k) - 1] = 0;
        WritePrivateProfileStringA("god", k, g_god_dir[i] < 0 ? "-1" : "1", g_ini);
        _snprintf(k, sizeof(k), "val%d", i); k[sizeof(k) - 1] = 0;
        _snprintf(b, sizeof(b), "%d", g_god_val[i]); b[sizeof(b) - 1] = 0;
        WritePrivateProfileStringA("god", k, b, g_ini);
    }
}

/* ---------------- 快捷行囊行（s276：8 行；移除 FPS 小字与连发两个小模块） ---------------- */
#define QOL_ROWS 8
static const char *row_label(int r)
{
    switch (r) {
    case 0: return "副本固定 3S（评分200）";
    case 1: return "热键分解（按分解品质框）";
    case 2: return "热键出售（按出售品质框）";
    case 3: return "分解/出售含宠物装备";
    case 4: return "一键拾取（按热键收齐本房间）";
    case 5: return "顺图（热键+方向键，强制换房）";
    case 6: return "自动翻牌";
    case 7: return "无限负重";
    }
    return "";
}

/* 行右侧是否带「循环数值」选择器（只剩 自动翻牌 第 6 行） */
static int row_has_val(int r)
{
    return r == 6;
}

/* 行右侧是否带「热键」绑定按钮（1 热键分解 / 2 热键出售 / 4 一键拾取 / 5 顺图） */
static int row_has_hotkey(int r)
{
    return r == 1 || r == 2 || r == 4 || r == 5;
}

static const char *row_hotkey_name(int r)
{
    switch (r) {
    case 1: return g_disj_name;
    case 2: return g_sell_name;
    case 4: return g_pick_name;
    case 5: return g_fr_name;
    }
    return "";
}

static int row_on(int r)
{
    switch (r) {
    case 0: return g_g3s;
    case 1: return g_disj_on;
    case 2: return g_sell_on;
    case 3: return g_creat;
    case 4: return g_pick;
    case 5: return g_froom_on;
    case 6: return g_card_on;
    case 7: return g_infweight;
    }
    return 0;
}

static void row_val_text(int r, char *buf, int n)
{
    static const char *cd[4] = { "第1张", "第2张", "第3张", "第4张" };
    buf[0] = 0;
    switch (r) {
    case 6: _snprintf(buf, n, "%s", cd[(g_card - 1) & 3]); break;
    }
    buf[n - 1] = 0;
}

static void save_config(void);

static void qol_apply(void);
static void show_ms_edits_text(void);
static void show_qol_lv_edits_text(void);

/* 模式选择器步进（只有 自动翻牌 第 6 行有选择器） */
static void row_step(int r, int dir)
{
    switch (r) {
    case 6: g_card = ((g_card - 1 + dir + 4) % 4) + 1; break;
    default: return;
    }
    save_config();
    qol_apply();
    qlog("row %d step -> val=%d", r, g_card);
}

static void row_click(int r)
{
    switch (r) {
    case 0: g_g3s ^= 1; break;
    case 1: g_disj_on ^= 1; break;
    case 2: g_sell_on ^= 1; break;
    case 3: g_creat ^= 1; break;
    case 4: g_pick ^= 1; break;
    case 5: g_froom_on ^= 1; break;
    case 6: g_card_on ^= 1; break;
    case 7: g_infweight ^= 1; break;
    }
    save_config();
    qlog("row %d clicked (on=%d)", r, row_on(r));
    qol_apply();   /* 改动立即下发到服务端（3S / 自动翻牌 / 顺图 / 含宠物装备 / 无限负重） */
    if (r == 7) toast(g_infweight ? "无限负重已开启：重开背包(I)后重量条生效" : "无限负重已关闭");
}

/* ---------------- 图鉴数据 (qol_db.txt) ---------------- */
typedef struct {
    int id; char *name; char *part; int lv; int rarity; char *job; char *mat;
    int dura; int weight; int price; int grade; char *attrs;
} EqRow;
typedef struct { int id; char *name; int rarity; char *slots; char *attrs; } CollRow;

static EqRow   g_eq[4600];   static int g_eq_n;
static CollRow g_cards[128]; static int g_card_n;
static CollRow g_pets[128];  static int g_pet_n;
static char   *g_db_mem;
static int     g_db_ok = 0;

static int   g_eq_view[4600];  static int g_eq_vn;
static int   g_card_view[128]; static int g_card_vn;
static int   g_pet_view[128];  static int g_pet_vn;

static int g_scroll[5];
static int g_sel[5] = { -1, -1, -1, -1, -1 };

static const char *g_rar_names[7] = { "全部", "普通", "高级", "稀有", "神器", "史诗", "勇者" };
static const char *g_part_names[14] = { "全部", "武器", "上衣", "下装", "鞋", "护肩", "腰带", "戒指", "项链", "手镯", "称号", "异界·红", "异界·蓝", "异界·绿" };
#define MAX_MATS 48
static char g_mats[MAX_MATS][24];
static const char *g_mat_ptrs[MAX_MATS];
static int  g_mat_n = 0;

static int g_f_part = 0, g_f_rar = 0, g_f_mat = 0;

static char *nxt_field(char **pp)
{
    char *s = *pp, *p;
    if (!s) return NULL;
    p = s;
    while (*p && *p != '|') p++;
    if (*p == '|') { *p = 0; *pp = p + 1; } else *pp = p;
    return s;
}

static int tf_int(char **q)
{
    char *t = nxt_field(q);
    return t ? atoi(t) : 0;
}

static void build_mats(void)
{
    int i, j;
    g_mat_n = 0;
    lstrcpynA(g_mats[0], "全部", 24);
    g_mat_n = 1;
    for (i = 0; i < g_eq_n && g_mat_n < MAX_MATS; i++) {
        const char *m = g_eq[i].mat;
        int dup = 0;
        if (!m || !m[0]) continue;
        for (j = 0; j < g_mat_n; j++) if (lstrcmpA(g_mats[j], m) == 0) { dup = 1; break; }
        if (!dup) lstrcpynA(g_mats[g_mat_n++], m, 24);
    }
    for (i = 0; i < g_mat_n; i++) g_mat_ptrs[i] = g_mats[i];
}

static void load_db(void)
{
    FILE *f;
    long sz;
    char *buf, *p;
    char path[MAX_PATH];
    int sect = 0;

    _snprintf(path, MAX_PATH, "%sqol_db.txt", g_dir);
    path[MAX_PATH - 1] = 0;
    f = fopen(path, "rb");
    if (!f) { qlog("db: %s not found", path); return; }
    fseek(f, 0, SEEK_END);
    sz = ftell(f);
    fseek(f, 0, SEEK_SET);
    if (sz <= 0) { fclose(f); return; }
    buf = (char *)malloc((size_t)sz + 2);
    if (!buf) { fclose(f); return; }
    if (fread(buf, 1, (size_t)sz, f) != (size_t)sz) { fclose(f); free(buf); return; }
    fclose(f);
    buf[sz] = 0;
    g_db_mem = buf;

    p = buf;
    while (*p) {
        char *line = p;
        int L;
        while (*p && *p != '\n') p++;
        if (*p == '\n') { *p = 0; p++; }
        L = lstrlenA(line);
        while (L > 0 && line[L - 1] == '\r') line[--L] = 0;
        if (line[0] == '#') {
            if (!strncmp(line, "#EQ", 3)) sect = 1;
            else if (!strncmp(line, "#CARD", 5)) sect = 2;
            else if (!strncmp(line, "#PET", 4)) sect = 3;
            else sect = 0;
            continue;
        }
        if (!line[0]) continue;
        if (sect == 1 && g_eq_n < 4600) {
            char *q = line;
            EqRow *r = &g_eq[g_eq_n];
            r->id = tf_int(&q);
            r->name = nxt_field(&q);
            r->part = nxt_field(&q);
            r->lv = tf_int(&q);
            r->rarity = tf_int(&q);
            r->job = nxt_field(&q);
            r->mat = nxt_field(&q);
            r->dura = tf_int(&q);
            r->weight = tf_int(&q);
            r->price = tf_int(&q);
            r->grade = tf_int(&q);
            r->attrs = nxt_field(&q);
            if (r->name && r->attrs) g_eq_n++;
        } else if (sect == 2 && g_card_n < 128) {
            char *q = line;
            CollRow *r = &g_cards[g_card_n];
            r->id = tf_int(&q);
            r->name = nxt_field(&q);
            r->rarity = tf_int(&q);
            r->slots = nxt_field(&q);
            r->attrs = nxt_field(&q);
            if (r->name && r->attrs) g_card_n++;
        } else if (sect == 3 && g_pet_n < 128) {
            char *q = line;
            CollRow *r = &g_pets[g_pet_n];
            r->id = tf_int(&q);
            r->name = nxt_field(&q);
            r->rarity = tf_int(&q);
            r->slots = NULL;
            r->attrs = nxt_field(&q);
            if (r->name && r->attrs) g_pet_n++;
        }
    }
    g_db_ok = 1;
    build_mats();
    qlog("db loaded: eq=%d card=%d pet=%d mats=%d", g_eq_n, g_card_n, g_pet_n, g_mat_n);
}

static HWND g_ed_eq_name, g_ed_eq_lv0, g_ed_eq_lv1, g_ed_cd_name, g_ed_pt_name, g_ed_rate[4];
static int  g_edit_prog = 0;

static void read_edit(HWND e, char *buf, int n)
{
    buf[0] = 0;
    if (e) GetWindowTextA(e, buf, n);
    buf[n - 1] = 0;
}

static int edit_int(HWND e)
{
    char b[16];
    read_edit(e, b, sizeof(b));
    return atoi(b);
}

static void filter_eq(void)
{
    char nb[64];
    int lv0, lv1, i;
    read_edit(g_ed_eq_name, nb, sizeof(nb));
    lv0 = edit_int(g_ed_eq_lv0);
    lv1 = edit_int(g_ed_eq_lv1);
    g_eq_vn = 0;
    for (i = 0; i < g_eq_n; i++) {
        EqRow *r = &g_eq[i];
        if (nb[0] && !strstr(r->name, nb)) continue;
        if (g_f_part > 0 && lstrcmpA(r->part, g_part_names[g_f_part]) != 0) continue;
        if (g_f_rar > 0 && r->rarity != g_f_rar - 1) continue;
        if (g_f_mat > 0 && lstrcmpA(r->mat, g_mats[g_f_mat]) != 0) continue;
        if (lv0 > 0 && r->lv < lv0) continue;
        if (lv1 > 0 && r->lv > lv1) continue;
        g_eq_view[g_eq_vn++] = i;
    }
    g_scroll[0] = 0;
    g_sel[0] = g_eq_vn > 0 ? 0 : -1;
}

static int g_c_rar = 0, g_p_rar = 0;

static void filter_card2(void)
{
    char nb[64];
    int i;
    read_edit(g_ed_cd_name, nb, sizeof(nb));
    g_card_vn = 0;
    for (i = 0; i < g_card_n; i++) {
        CollRow *r = &g_cards[i];
        if (nb[0] && !strstr(r->name, nb)) continue;
        if (g_c_rar > 0 && r->rarity != g_c_rar - 1) continue;
        g_card_view[g_card_vn++] = i;
    }
    g_scroll[1] = 0;
    g_sel[1] = g_card_vn > 0 ? 0 : -1;
}

static void filter_pet(void)
{
    char nb[64];
    int i;
    read_edit(g_ed_pt_name, nb, sizeof(nb));
    g_pet_vn = 0;
    for (i = 0; i < g_pet_n; i++) {
        CollRow *r = &g_pets[i];
        if (nb[0] && !strstr(r->name, nb)) continue;
        if (g_p_rar > 0 && r->rarity != g_p_rar - 1) continue;
        g_pet_view[g_pet_vn++] = i;
    }
    g_scroll[2] = 0;
    g_sel[2] = g_pet_vn > 0 ? 0 : -1;
}

/* ---------------- GDI 基础 ---------------- */
static HFONT g_f_title, g_f_h2, g_f_bold, g_f_body, g_f_small, g_f_god;
static HFONT g_f_pk_node, g_f_pk_center, g_f_pk_awk;  /* s245 模块2 转职树：初次转职 18 / 基础职业 16 / 一次觉醒 24，全部 ACT8宋体原生字号 */
static HFONT g_f_pk_h2, g_f_pk_title, g_f_pk_bold, g_f_pk_body, g_f_pk_small;  /* s242/s243 巅峰模式页专用字体：客户端 ACT8宋体（正版字形，非合成粗体） */
static int g_pk_fonts_ready = 0, g_pk_font_res = 0;
static HBRUSH g_edit_brush;
static HBITMAP g_bg_bmp, g_ab_bmp;
static HDC g_bg_dc, g_ab_dc;
static int g_bg_w, g_bg_h, g_ab_w, g_ab_h;
static HDC g_abl_dc;
static void *g_abl_bits;
static int g_gdi_ready = 0;

#define C_TXT     RGB(226, 214, 194)
#define C_DIM     RGB(160, 146, 124)
#define C_GOLD    RGB(240, 196, 104)
#define C_GOLD2   RGB(214, 168, 90)
#define C_GREEN   RGB(120, 224, 140)
#define C_RED     RGB(255, 110, 96)
#define C_LINE    RGB(118, 90, 46)

static COLORREF rar_col(int r)
{
    switch (r) {
    case 0: return RGB(240, 240, 240);
    case 1: return RGB(84, 170, 255);
    case 2: return RGB(196, 112, 255);
    case 3: return RGB(255, 132, 200);
    case 4: return RGB(255, 200, 64);
    case 5: return RGB(255, 84, 72);
    }
    return RGB(200, 200, 200);
}

static HFONT mkfont(int h, int bold, const char *face)
{
    return CreateFontA(-h, 0, 0, 0, bold ? FW_BOLD : FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET,
                       OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, DEFAULT_QUALITY,
                       DEFAULT_PITCH | FF_SWISS, face);
}

static void ensure_fonts(void)
{
    if (g_f_title) return;
    g_f_title = mkfont(24, 1, "微软雅黑");
    g_f_h2    = mkfont(16, 1, "微软雅黑");
    g_f_bold  = mkfont(13, 1, "微软雅黑");
    g_f_body  = mkfont(13, 0, "微软雅黑");
    g_f_small = mkfont(12, 0, "微软雅黑");
    g_f_god   = mkfont(15, 0, "微软雅黑");
    g_f_pk_node   = mkfont(15, 1, "微软雅黑");
    g_f_pk_center = mkfont(18, 1, "微软雅黑");
}

/* s242 巅峰模式页字体：从客户端 fonts\act8simsun.ttc 加载「ACT8宋体」（与游戏内中文同款字库），
   全部用常规字重 + 合适字号建立层级，避免 GDI 对微软雅黑小字号合成粗体造成的“P上去”感。 */
static void ensure_peak_fonts(void)
{
    if (g_pk_fonts_ready) return;
    g_pk_fonts_ready = 1;
    {
        typedef int (WINAPI *PFNAddFontExA)(LPCSTR, DWORD, PVOID);
        HMODULE gm = GetModuleHandleA("gdi32.dll");
        PFNAddFontExA pAdd = gm ? (PFNAddFontExA)(void *)GetProcAddress(gm, "AddFontResourceExA") : 0;
        char fp[MAX_PATH];
        if (pAdd && GetModuleFileNameA(NULL, fp, sizeof(fp))) {
            char *bs = strrchr(fp, '\\');
            if (bs) {
                lstrcpynA(bs + 1, "fonts\\act8simsun.ttc", (int)(sizeof(fp) - (bs + 1 - fp)));
                g_pk_font_res = pAdd(fp, 0x10 /* FR_PRIVATE */, NULL);
            }
        }
    }
    /* 加载成功才用 ACT8宋体，失败回退系统宋体（同样是无粗体合成的正版点阵字形） */
    {
        const char *face = g_pk_font_res > 0 ? "ACT8宋体" : "宋体";
        /* s243 全页统一 ACT8宋体 + 原生偶数点阵字号（12/14/16/18/24），杜绝奇数尺寸缩放/合成字形 */
        g_f_pk_h2    = mkfont(18, 0, face);
        g_f_pk_title = mkfont(16, 0, face);
        g_f_pk_bold  = mkfont(14, 0, face);
        g_f_pk_body  = mkfont(14, 0, face);
        g_f_pk_small = mkfont(12, 0, face);
        if (g_f_pk_node) DeleteObject(g_f_pk_node);
        if (g_f_pk_center) DeleteObject(g_f_pk_center);
        if (g_f_pk_awk) DeleteObject(g_f_pk_awk);
        g_f_pk_node   = mkfont(18, 0, face);   /* 初次转职：比基础职业大一级 */
        g_f_pk_center = mkfont(16, 0, face);   /* 基础职业（鬼剑士）：最小 */
        g_f_pk_awk    = mkfont(24, 0, face);   /* 一次觉醒：最大 */
    }
}

static void init_abl(void)
{
    BITMAPINFO bi;
    void *bits = NULL;
    HBITMAP bm;
    if (g_abl_dc) return;
    memset(&bi, 0, sizeof(bi));
    bi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bi.bmiHeader.biWidth = 1;
    bi.bmiHeader.biHeight = 1;
    bi.bmiHeader.biPlanes = 1;
    bi.bmiHeader.biBitCount = 32;
    bi.bmiHeader.biCompression = BI_RGB;
    g_abl_dc = CreateCompatibleDC(NULL);
    bm = CreateDIBSection(g_abl_dc, &bi, DIB_RGB_COLORS, &bits, NULL, 0);
    if (bm && bits) { SelectObject(g_abl_dc, bm); g_abl_bits = bits; }
    else { DeleteDC(g_abl_dc); g_abl_dc = NULL; }
}

static void fill_box(HDC dc, int x, int y, int w, int h, COLORREF c)
{
    RECT r;
    HBRUSH b = CreateSolidBrush(c);
    r.left = x; r.top = y; r.right = x + w; r.bottom = y + h;
    FillRect(dc, &r, b);
    DeleteObject(b);
}

/* 半透明填充（AlphaBlend 1x1 常量 alpha） */
static void fill_a(HDC dc, int x, int y, int w, int h, COLORREF c, BYTE alpha)
{
    unsigned char *p;
    BLENDFUNCTION bf;
    if (!g_abl_dc || !g_abl_bits || w <= 0 || h <= 0) return;
    p = (unsigned char *)g_abl_bits;
    p[0] = GetBValue(c); p[1] = GetGValue(c); p[2] = GetRValue(c); p[3] = 255;
    GdiFlush();
    bf.BlendOp = AC_SRC_OVER;
    bf.BlendFlags = 0;
    bf.SourceConstantAlpha = alpha;
    bf.AlphaFormat = 0;
    AlphaBlend(dc, x, y, w, h, g_abl_dc, 0, 0, 1, 1, bf);
}

static void stroke_box(HDC dc, int x, int y, int w, int h, COLORREF c)
{
    HPEN p = CreatePen(PS_SOLID, 1, c);
    HPEN op = (HPEN)SelectObject(dc, p);
    HBRUSH ob = (HBRUSH)SelectObject(dc, GetStockObject(NULL_BRUSH));
    Rectangle(dc, x, y, x + w, y + h);
    SelectObject(dc, ob);
    SelectObject(dc, op);
    DeleteObject(p);
}

static void grad_h(HDC dc, int x, int y, int w, int h, COLORREF c0, COLORREF c1)
{
    int i;
    if (w <= 0 || h <= 0) return;
    if (w == 1) { fill_box(dc, x, y, 1, h, c0); return; }
    for (i = 0; i < w; i++) {
        int t = i * 1000 / (w - 1);
        int r = GetRValue(c0) + (GetRValue(c1) - GetRValue(c0)) * t / 1000;
        int g = GetGValue(c0) + (GetGValue(c1) - GetGValue(c0)) * t / 1000;
        int b = GetBValue(c0) + (GetBValue(c1) - GetBValue(c0)) * t / 1000;
        fill_box(dc, x + i, y, 1, h, RGB(r, g, b));
    }
}

static void text(HDC dc, int x, int y, int w, int h, const char *s, COLORREF c, HFONT f, UINT flags)
{
    HGDIOBJ of = SelectObject(dc, f);
    RECT r;
    r.left = x; r.top = y; r.right = x + w; r.bottom = y + h;
    SetBkMode(dc, TRANSPARENT);
    SetTextColor(dc, c);
    DrawTextA(dc, s, -1, &r, flags | DT_NOPREFIX);
    SelectObject(dc, of);
}

static int in_rect(int x, int y, int rx, int ry, int rw, int rh)
{
    return x >= rx && x < rx + rw && y >= ry && y < ry + rh;
}

static void panel_box(HDC dc, int x, int y, int w, int h)
{
    fill_a(dc, x, y, w, h, RGB(12, 9, 7), 156);
    stroke_box(dc, x, y, w - 1, h - 1, C_LINE);
    fill_box(dc, x, y, 4, 4, C_GOLD2); fill_box(dc, x + w - 4, y, 4, 4, C_GOLD2);
    fill_box(dc, x, y + h - 4, 4, 4, C_GOLD2); fill_box(dc, x + w - 4, y + h - 4, 4, 4, C_GOLD2);
}

static void draw_chip(HDC dc, int x, int y, const char *s, COLORREF c)
{
    fill_a(dc, x, y, 58, 20, c, 52);
    stroke_box(dc, x, y, 57, 19, c);
    text(dc, x, y, 57, 19, s, c, g_f_small, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
}

static void draw_button(HDC dc, int x, int y, int w, int h, const char *label, int style)
{
    COLORREF c0, c1, tc;
    if (style == 1) { c0 = RGB(172, 66, 22); c1 = RGB(98, 30, 10); tc = RGB(255, 238, 196); }
    else if (style == 2) { c0 = RGB(54, 46, 38); c1 = RGB(40, 34, 28); tc = RGB(146, 134, 118); }
    else { c0 = RGB(62, 48, 36); c1 = RGB(40, 30, 22); tc = RGB(240, 220, 176); }
    grad_h(dc, x, y, w, h, c0, c1);
    stroke_box(dc, x, y, w - 1, h - 1, style == 2 ? RGB(74, 62, 48) : RGB(176, 138, 76));
    if (style != 2) fill_box(dc, x + 1, y + 1, w - 2, 1, RGB(236, 190, 110));
    text(dc, x, y, w, h, label, tc, g_f_bold, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
}

static void draw_emblem(HDC dc, int x, int y, int s)
{
    POINT p[4], q[4];
    HPEN pen, op;
    HGDIOBJ ob;
    p[0].x = x + s / 2; p[0].y = y;
    p[1].x = x + s;     p[1].y = y + s / 2;
    p[2].x = x + s / 2; p[2].y = y + s;
    p[3].x = x;         p[3].y = y + s / 2;
    pen = CreatePen(PS_SOLID, 2, C_GOLD);
    op = (HPEN)SelectObject(dc, pen);
    ob = SelectObject(dc, GetStockObject(NULL_BRUSH));
    Polygon(dc, p, 4);
    q[0].x = x + s / 2; q[0].y = y + 7;
    q[1].x = x + s - 7; q[1].y = y + s / 2;
    q[2].x = x + s / 2; q[2].y = y + s - 7;
    q[3].x = x + 7;     q[3].y = y + s / 2;
    Polygon(dc, q, 4);
    SelectObject(dc, ob);
    SelectObject(dc, op);
    DeleteObject(pen);
    fill_box(dc, x + s / 2 - 3, y + s / 2 - 3, 6, 6, RGB(255, 224, 140));
}

/* ---------------- 2026-12-21 内辅功能页美化：控件绘制 ---------------- */
static void grad_v(HDC dc, int x, int y, int w, int h, COLORREF c0, COLORREF c1)
{
    int i;
    if (w <= 0 || h <= 0) return;
    if (h == 1) { fill_box(dc, x, y, w, 1, c0); return; }
    for (i = 0; i < h; i++) {
        int t = i * 1000 / (h - 1);
        int r = GetRValue(c0) + (GetRValue(c1) - GetRValue(c0)) * t / 1000;
        int g = GetGValue(c0) + (GetGValue(c1) - GetGValue(c0)) * t / 1000;
        int b = GetBValue(c0) + (GetBValue(c1) - GetBValue(c0)) * t / 1000;
        fill_box(dc, x, y + i, w, 1, RGB(r, g, b));
    }
}

/* 启用键（18x18，s172 全内辅统一）：开 = 外圈绿色方形 + 内嵌白色方块（与上帝模式「免疫伤害」同款）；
 * 关 = 暗金描边空框 */
static void draw_check(HDC dc, int x, int y, int s, int on, int hover)
{
    if (on) {
        int inset = s * 3 / 10;
        int inner;
        if (inset < 2) inset = 2;
        inner = s - inset * 2;
        if (inner < 2) inner = 2;
        fill_a(dc, x, y, s, s, RGB(58, 176, 98), 240);
        stroke_box(dc, x, y, s - 1, s - 1, RGB(150, 240, 170));
        fill_box(dc, x + inset, y + inset, inner, inner, RGB(255, 255, 255));
    } else {
        grad_v(dc, x, y, s, s, RGB(48, 37, 24), RGB(21, 16, 11));
        stroke_box(dc, x, y, s - 1, s - 1, hover ? RGB(184, 146, 86) : RGB(110, 90, 60));
        fill_box(dc, x + 1, y + 1, s - 2, 1, RGB(78, 62, 40));
    }
}

/* 小圆点状态灯（仅显示，不可点） */
static void draw_led(HDC dc, int cx, int cy, int on)
{
    HBRUSH br;
    HGDIOBJ ob, op;
    if (on) fill_a(dc, cx - 8, cy - 8, 16, 16, RGB(120, 224, 140), 46);
    br = CreateSolidBrush(on ? RGB(124, 226, 142) : RGB(76, 66, 52));
    ob = SelectObject(dc, br);
    op = SelectObject(dc, GetStockObject(NULL_PEN));
    Ellipse(dc, cx - 4, cy - 4, cx + 4, cy + 4);
    SelectObject(dc, op);
    SelectObject(dc, ob);
    DeleteObject(br);
}

/* 阈值 / 模式选择器（< 值 >）：高质感胶囊 */
static void draw_pill(HDC dc, int x, int y, int w, int h, const char *val, int enabled, int hover)
{
    COLORREF ac, tc, bc;
    if (enabled) {
        grad_v(dc, x, y, w, h, RGB(56, 41, 22), RGB(26, 18, 11));
        bc = hover ? RGB(222, 178, 98) : RGB(124, 96, 54);
        ac = RGB(244, 198, 104);
        tc = RGB(255, 230, 162);
    } else {
        grad_v(dc, x, y, w, h, RGB(26, 21, 15), RGB(17, 13, 9));
        bc = hover ? RGB(110, 92, 62) : RGB(64, 52, 36);
        ac = RGB(106, 94, 74);
        tc = RGB(132, 120, 100);
    }
    stroke_box(dc, x, y, w - 1, h - 1, bc);
    if (enabled) fill_box(dc, x + 1, y + 1, w - 2, 1, RGB(96, 72, 40));
    {
        POINT tri[3];
        int cy = y + h / 2, lx = x + 14, rx = x + w - 14;
        HBRUSH br = CreateSolidBrush(ac);
        HGDIOBJ ob = SelectObject(dc, br);
        HGDIOBJ op = SelectObject(dc, GetStockObject(NULL_PEN));
        tri[0].x = lx - 4; tri[0].y = cy; tri[1].x = lx + 4; tri[1].y = cy - 5; tri[2].x = lx + 4; tri[2].y = cy + 5;
        Polygon(dc, tri, 3);
        tri[0].x = rx + 4; tri[0].y = cy; tri[1].x = rx - 4; tri[1].y = cy - 5; tri[2].x = rx - 4; tri[2].y = cy + 5;
        Polygon(dc, tri, 3);
        SelectObject(dc, op);
        SelectObject(dc, ob);
        DeleteObject(br);
    }
    text(dc, x + 24, y, w - 48, h, val, tc, g_f_bold, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
}

/* 功能行卡片：开启=金色竖条 + 暖底渐变 + 高光；关闭=暗底细框 */
static void draw_qol_card(HDC dc, int x, int y, int w, int h, int on, int hover)
{
    if (on) {
        grad_h(dc, x, y, w, h, RGB(56, 41, 21), RGB(26, 18, 11));
        stroke_box(dc, x, y, w - 1, h - 1, hover ? RGB(212, 164, 86) : RGB(128, 98, 52));
        fill_box(dc, x, y, w, 1, RGB(230, 190, 112));
        grad_v(dc, x, y, 3, h, RGB(255, 220, 134), RGB(150, 104, 44));
    } else {
        fill_a(dc, x, y, w, h, hover ? RGB(36, 27, 16) : RGB(16, 12, 9), hover ? 150 : 110);
        stroke_box(dc, x, y, w - 1, h - 1, hover ? RGB(124, 98, 58) : RGB(56, 44, 30));
        fill_box(dc, x, y, w, 1, RGB(50, 40, 26));
        fill_box(dc, x, y, 3, h, RGB(58, 46, 30));
    }
}

/* ---------------- UI 状态 ---------------- */
static HWND g_hwnd_panel, g_hwnd_fps;
static HWND g_game_hwnd;
static int  g_visible = 0, g_moved = 0, g_drag = 0;
static int  g_win_w = WIN_W, g_win_h = WIN_H;   /* 实际窗口尺寸（逻辑坐标恒为 WIN_W x WIN_H） */
static LONG g_frames = 0;
static int  g_fps = 0;
static int  g_tab = 1;   /* s276c：图鉴词典移出管家后，默认首签=深渊燃魂（内部编号 1..4） */
static int  g_sub = 0;   /* s182 图鉴词典子页：0=装备 1=卡片 2=宠物 */
static int  g_dd_open = -1;
static int  g_capture = -1;
static int  g_sb_drag = 0, g_sb_grab = 0, g_sb_page = 0;
static char g_toast[160];
static DWORD g_toast_until = 0;

/* s194 无限霸体药水（stackable 7748）进副本自动使用：
 *   控制口 sub=infarmor_poll 轮询 {immune,in_dungeon,seq,used,has_item}
 *   检测到进本（seq 变化）且已保存「无限霸体」开 → 通过 hook_GetDeviceState 注入一次快捷栏1（DIK_1=0x02）
 *   不修改游戏客户端：DInput 注入点沿用连发（turbo）同一处 apply_input_mods。 */
static DWORD g_inf_poll_last = 0;
static int   g_inf_srv = 0;
static int   g_inf_immune = 0;
static int   g_inf_has_item = 0;
static int   g_inf_indungeon = 0;
static int   g_inf_seq = 0;
static int   g_inf_used = 0;
static int   g_inf_seen_seq = 0;   /* 已安排/已处理过的进本序号 */
static int   g_inf_attempts = 0;
static DWORD g_inf_next_try = 0;
static int   g_inf_fail_seq = 0;   /* 已提示失败的进本序号（避免重复 toast） */
static BYTE  g_inj_dik = 0;        /* 待注入的 DIK（0=无）；由 apply_input_mods 在 DInput 状态里按下 */
static DWORD g_inj_until = 0;

static void toast(const char *s)
{
    lstrcpynA(g_toast, s, sizeof(g_toast));
    g_toast_until = GetTickCount() + 3600;
    if (g_hwnd_panel) InvalidateRect(g_hwnd_panel, NULL, FALSE);
}


/* s260：旧的「+ 键 → Edge app 打开 activity.html」已按用户要求移除（改为游戏内 E活动 图标 → 原生活动一览窗，见下方模块）。 */

static void invalidate(void)
{
    if (g_hwnd_panel) InvalidateRect(g_hwnd_panel, NULL, FALSE);
}

/* ---------------- 网络：服务端 27002 控制口 ---------------- */
static int g_wsa_ok = 0;

static int net_req(const char *json, char *rep, int replen)
{
    SOCKET s;
    struct sockaddr_in a;
    DWORD tv = 900;
    int n, total = 0, tries;

    if (!g_wsa_ok || !rep || replen < 8) return 0;
    s = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (s == INVALID_SOCKET) return 0;
    setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, (const char *)&tv, sizeof(tv));
    setsockopt(s, SOL_SOCKET, SO_SNDTIMEO, (const char *)&tv, sizeof(tv));
    memset(&a, 0, sizeof(a));
    a.sin_family = AF_INET;
    a.sin_port = htons(27002);
    a.sin_addr.s_addr = inet_addr("127.0.0.1");
    if (connect(s, (struct sockaddr *)&a, sizeof(a)) != 0) { closesocket(s); return 0; }
    send(s, json, (int)strlen(json), 0);
    send(s, "\n", 1, 0);
    for (tries = 0; tries < 8 && total < replen - 1; tries++) {
        n = recv(s, rep + total, replen - 1 - total, 0);
        if (n <= 0) break;
        total += n;
        rep[total] = 0;
        if (strchr(rep, '\n')) break;
    }
    closesocket(s);
    if (total <= 0) return 0;
    rep[total] = 0;
    { char *nl = strchr(rep, '\n'); if (nl) *nl = 0; }
    return 1;
}

/* ================= s284b / s298：WebGM MOD 开关 → 客户端选图节点显隐 =================
 * 服务端只能拦入图（协议 27 / DungeonEntryHandler 门禁）；客户端选图界面仍按本地
 * Script.pvf 的 worldmap/*.wdm 把隐藏副本渲染成节点。做法：后台线程每秒问
 * 127.0.0.1:27002 的 mod_state_all（7 个开关一次拿），每 500ms 扫 DNF 堆里
 * 「WDM 节点数组」（stride 0x38，每项 = id 起头的 14 个 dword），按开关把关闭的
 * 节点 id 改写成数组内已存在的另一个 id（重复项会被选图 UI 折叠 → 节点消失）：
 *   - 亡者峡谷  world100 Towers.wdm        [11000,11001,11006]（pointer 变体；s284 已验证）
 *   - 阿法利亚  world5  UnderFoot.wdm      [31,32,35,1502]（flat 变体，[3..8]=0/[10]=0）
 *   - 异次元裂缝 world13 OuterWorld1.wdm   [62,63,64]（pointer 变体，[3]=2,[4..7]=evil 阈值）
 *   - GBL(world9) [110,111,112,100]：改这些数组对选图无效（s297 实测），客户端不隐藏，仅服务端拦截
 * 实测：world5 把 1502→31 选图 4→3 节点；world13 64→62 变 2 节点、[62,62,62] 变 1 节点；
 *       towers 11006→11000 变 2 节点。关闭 = 折到同数组存活项；全关时世界13 仍剩 1 个节点（无法 0 节点）。
 * ====================================================================== */
#define MODHIDE_NKEY 10
#define MODHIDE_ALTAR 0
#define MODHIDE_GOBLIN 1
#define MODHIDE_CASTLE 2
#define MODHIDE_DOGS 3
#define MODHIDE_NOIR 4
#define MODHIDE_HATCH 5
#define MODHIDE_SOUTH 6
#define MODHIDE_GRIM 7
#define MODHIDE_SKY 8       /* s310：old_skycastle 旧天空之城 6 图 105~109、113 */
#define MODHIDE_CAVE 9      /* s310：grim_cave 吞噬之穴 104 */

static const char *const g_mod_keys[MODHIDE_NKEY] = {
    "extreme_altar", "goblin_kingdom", "active_skycastle", "ranjerus_dogs",
    "noirpera", "gbl_hatchery", "southerndale", "grim_low",
    "old_skycastle", "grim_cave"
};
static volatile int g_mod_on[MODHIDE_NKEY] = { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 };
/* s319：是否还需要扫堆（0=全开且从未改写过节点 → 不扫）。
 * 500ms 全堆扫描（VirtualQuery 后直接解引用 w[0]/w[0x38/4]）会和 DNF 主线程 malloc/free 抢跑：
 * VirtualQuery 说页可读，主线程随即释放 → 读/写直接 AV → 客户端偶发闪退（s318 回城后 0.58s /
 * s319 进房后 0.6s / 静置 2min，三次都无任何异常包，属随机时刻）。
 * s333：已改为 ReadProcessMemory/WriteProcessMemory 分块扫描，不再直接解引用堆内存。 */
static volatile int g_mod_scan_dirty = 0;

static int modhide_ptr_ok(unsigned int v)
{
    return v != 0u && v != 0xffffffffu;
}

static int modhide_node_ok(const unsigned int *w)
{
    int i;
    if (w[0] != 11000u && w[0] != 11001u && w[0] != 11006u) return 0;
    if (w[1] != 0u || w[2] != 3u) return 0;
    for (i = 3; i <= 7; i++) if (w[i] != 0u) return 0;
    if (!modhide_ptr_ok(w[8])) return 0;
    if (w[9] != 0xffffffffu) return 0;
    if (!modhide_ptr_ok(w[10])) return 0;
    for (i = 11; i <= 13; i++) if (w[i] != 0u) return 0;
    return 1;
}

static int modhide_triple_ok(const unsigned int *w)
{
    return w[0] == 11000u && w[0x38 / 4] == 11001u &&
           modhide_node_ok(w) && modhide_node_ok(w + 0x38 / 4) &&
           modhide_node_ok(w + 0x70 / 4);
}

/* world5 UnderFoot flat 变体：[1]=0 [2]=3 [3..8]=0 [9]=ffffffff [10]=0 [11..13]=0 */
static int modhide_flat_ok(const unsigned int *w)
{
    int i;
    if (w[0] != 31u && w[0] != 32u && w[0] != 35u && w[0] != 1502u) return 0;
    if (w[1] != 0u || w[2] != 3u) return 0;
    for (i = 3; i <= 8; i++) if (w[i] != 0u) return 0;
    if (w[9] != 0xffffffffu) return 0;
    if (w[10] != 0u) return 0;
    for (i = 11; i <= 13; i++) if (w[i] != 0u) return 0;
    return 1;
}

/* world13 OuterWorld1 pointer 变体：[1]=0 [2]=3 [3]=2 [4..7]=0x50/82/b4/e6 [8]/[10] 指针 [9]=ffffffff */
static int modhide_outer_ok(const unsigned int *w)
{
    int i;
    if (w[0] < 62u || w[0] > 64u) return 0;
    if (w[1] != 0u || w[2] != 3u || w[3] != 2u) return 0;
    if (w[4] != 0x50u || w[5] != 0x82u || w[6] != 0xb4u || w[7] != 0xe6u) return 0;
    if (!modhide_ptr_ok(w[8]) || w[9] != 0xffffffffu || !modhide_ptr_ok(w[10])) return 0;
    for (i = 11; i <= 13; i++) if (w[i] != 0u) return 0;
    return 1;
}

/* s333：全堆扫描改为「ReadProcessMemory 分块拷贝到本地缓冲再匹配，WriteProcessMemory 写回」，
 * 不再直接解引用被扫描内存：VirtualQuery 之后 DNF 主线程 free 掉的页只会让 RPM 返回失败/短读，
 * 不会触发访问冲突（旧实现见 s318/s319 注释）。匹配偏移与旧版逐字节一致。
 * 单次匹配最远读到 p+0xd3（31 号模式里 slot=p+0xa8 的 flat_ok 读到 slot[10]），
 * 故要求 p+0xd4 <= 块尾；相邻块重叠 MODHIDE_OVER 字节，跨块模式不会漏。 */
#define MODHIDE_CHUNK   (1024 * 1024)
#define MODHIDE_FOOT    0xd4u
#define MODHIDE_OVER    0xd8u

static int modhide_rpm(uintptr_t addr, void *buf, size_t len, size_t *got)
{
    SIZE_T n = 0;
    if (!ReadProcessMemory(GetCurrentProcess(), (LPCVOID)addr, buf, (SIZE_T)len, &n)) return 0;
    *got = (size_t)n;
    return 1;
}

static int modhide_wpm(uintptr_t addr, const unsigned int *val)
{
    SIZE_T n = 0;
    if (!WriteProcessMemory(GetCurrentProcess(), (LPVOID)addr, val, sizeof(*val), &n)) return 0;
    return n == sizeof(*val);
}

static int modhide_scan_once(void)
{
    const uintptr_t lo = 0x00400000u, hi = 0x30000000u;
    uintptr_t a = lo;
    int changed = 0;
    int on_altar = g_mod_on[MODHIDE_ALTAR];
    int on_noir = g_mod_on[MODHIDE_NOIR];
    unsigned int des13[3];
    unsigned char *buf;
    {
        static const unsigned int orig[3] = { 62u, 63u, 64u };
        int want[3];
        unsigned int surv = 0;
        int i;
        want[0] = g_mod_on[MODHIDE_GOBLIN];
        want[1] = g_mod_on[MODHIDE_CASTLE];
        want[2] = g_mod_on[MODHIDE_DOGS];
        for (i = 0; i < 3; i++) if (want[i]) { surv = orig[i]; break; }
        if (!surv) surv = 62u;   /* 三个全关：折叠到 62 → 只剩 1 个节点（无法 0 节点） */
        for (i = 0; i < 3; i++) des13[i] = want[i] ? orig[i] : surv;
    }
    buf = (unsigned char *)malloc(MODHIDE_CHUNK);
    if (!buf) return 0;

    while (a < hi) {
        MEMORY_BASIC_INFORMATION mbi;
        uintptr_t base, end, scan, scan_end, pos;
        DWORD prot;

        if (VirtualQuery((LPCVOID)a, &mbi, sizeof(mbi)) == 0) { a += 0x1000; continue; }
        base = (uintptr_t)mbi.BaseAddress;
        end = base + (uintptr_t)mbi.RegionSize;
        if (end <= a) { a += 0x1000; continue; }
        scan = a > base ? a : base;
        scan_end = end < hi ? end : hi;
        prot = mbi.Protect;
        if (mbi.State == MEM_COMMIT &&
            ((prot & 0xff) == PAGE_READWRITE || (prot & 0xff) == PAGE_WRITECOPY ||
             (prot & 0xff) == PAGE_EXECUTE_READWRITE || (prot & 0xff) == PAGE_EXECUTE_WRITECOPY) &&
            !(prot & PAGE_GUARD) &&
            scan_end > scan + MODHIDE_FOOT) {
            pos = (scan + 3u) & ~(uintptr_t)3u;
            while (pos + MODHIDE_FOOT <= scan_end) {
                size_t want = (size_t)(scan_end - pos), got = 0, i;
                if (want > MODHIDE_CHUNK) want = MODHIDE_CHUNK;
                if (!modhide_rpm(pos, buf, want, &got) || got < MODHIDE_FOOT) {
                    pos += 0x1000;   /* 该段被释放/不可读：跳一页继续，不裸读 */
                    continue;
                }
                for (i = 0; i + MODHIDE_FOOT <= got; i += 4) {
                    const unsigned int *w = (const unsigned int *)(buf + i);
                    unsigned int v = w[0];
                    if (v == 11000u || v == 11001u) {
                        if (w[0] != 11000u || w[0x38 / 4] != 11001u) continue;
                        if (!on_altar) {
                            if (w[0x70 / 4] == 11006u && modhide_triple_ok(w)) {
                                unsigned int nv = 11000u;
                                if (modhide_wpm(pos + i + 0x70, &nv)) changed++;
                            }
                        } else {
                            if (w[0x70 / 4] == 11000u && modhide_triple_ok(w)) {
                                unsigned int nv = 11006u;
                                if (modhide_wpm(pos + i + 0x70, &nv)) changed++;
                            }
                        }
                    } else if (v == 31u) {
                        if (w[0x38 / 4] == 32u && w[0x70 / 4] == 35u &&
                            modhide_flat_ok(w) && modhide_flat_ok(w + 0x38 / 4) && modhide_flat_ok(w + 0x70 / 4)) {
                            const unsigned int *slot = (const unsigned int *)(buf + i + 0x38 * 3);
                            unsigned int cur = slot[0];
                            if ((cur == 1502u || cur == 31u) && modhide_flat_ok(slot)) {
                                unsigned int wantv = on_noir ? 1502u : 31u;
                                if (cur != wantv) {
                                    if (modhide_wpm(pos + i + 0x38 * 3, &wantv)) changed++;
                                }
                            }
                        }
                    } else if (v >= 62u && v <= 64u) {
                        if (modhide_outer_ok(w) && modhide_outer_ok(w + 0x38 / 4) && modhide_outer_ok(w + 0x70 / 4)) {
                            int k;
                            for (k = 0; k < 3; k++) {
                                unsigned int cur = *(const unsigned int *)(buf + i + 0x38 * k);
                                if (cur != des13[k]) {
                                    if (modhide_wpm(pos + i + 0x38 * k, &des13[k])) changed++;
                                }
                            }
                        }
                    }
                }
                if (got < want) {
                    pos += (uintptr_t)((got & ~(size_t)3) + 4u);   /* 短读：跳过已扫部分继续 */
                    continue;
                }
                if (pos + want >= scan_end) break;
                pos = (pos + want - MODHIDE_OVER) & ~(uintptr_t)3u;
            }
        }
        a = end;
    }
    free(buf);
    return changed;
}

/* s298：一次拿全 7 个 MOD 开关（服务端 mod_state_all → {"ok":true,"<key>":1|0,...}）；
 * 老服务端没有该 op 时兜底逐个问 mod_state。返回 1 = 至少拿到一份有效响应。 */
static int modhide_fetch_states(void)
{
    char rep[1024];
    int i, any = 0;
    if (net_req("{\"op\":\"mod_state_all\"}", rep, sizeof(rep)) && strstr(rep, "\"ok\":true") != NULL) {
        for (i = 0; i < MODHIDE_NKEY; i++) {
            char pat[64];
            snprintf(pat, sizeof(pat), "\"%s\":1", g_mod_keys[i]);
            g_mod_on[i] = strstr(rep, pat) ? 1 : 0;
        }
        return 1;
    }
    for (i = 0; i < MODHIDE_NKEY; i++) {
        char req[128];
        snprintf(req, sizeof(req), "{\"op\":\"mod_state\",\"key\":\"%s\"}", g_mod_keys[i]);
        if (net_req(req, rep, sizeof(rep))) {
            g_mod_on[i] = strstr(rep, "\"enabled\":true") ? 1 : 0;
            any = 1;
        }
    }
    return any;
}

static DWORD WINAPI modhide_thread(LPVOID p)
{
    DWORD last_q = 0;
    int known = 0, logged = 0;
    (void)p;
    qlog("modhide: thread start (10 mod keys)");
    for (;;) {
        DWORD now = GetTickCount();
        if (last_q == 0 || now - last_q >= 1000) {
            last_q = now;
            if (modhide_fetch_states()) {
                known = 1;
                if (!logged) {
                    logged = 1;
                    qlog("modhide: states altar=%d gob=%d cas=%d dogs=%d noir=%d hatch=%d south=%d grim=%d sky=%d cave=%d",
                         g_mod_on[0], g_mod_on[1], g_mod_on[2], g_mod_on[3],
                         g_mod_on[4], g_mod_on[5], g_mod_on[6], g_mod_on[7],
                         g_mod_on[8], g_mod_on[9]);
                }
            }
        }
        if (known) {
            int any_off = 0, i;
            for (i = 0; i < MODHIDE_NKEY; i++) if (!g_mod_on[i]) { any_off = 1; break; }
            /* s319：只有「有开关被关（要藏节点）」或「之前改写过还没还原」时才扫堆；
             * 全开且干净时每 500ms 的全堆扫描整段跳过（默认状态不再扫，闪退源消失）。 */
            if (any_off || g_mod_scan_dirty) {
                int n = modhide_scan_once();
                if (n > 0) {
                    g_mod_scan_dirty = 1;
                    qlog("modhide: rewrote %d node(s) altar=%d gob=%d cas=%d dogs=%d noir=%d",
                         n, g_mod_on[0], g_mod_on[1], g_mod_on[2], g_mod_on[3], g_mod_on[4]);
                } else if (!any_off) {
                    g_mod_scan_dirty = 0;
                    qlog("modhide: all-on & restored -> scan idle");
                }
            }
        }
        Sleep(500);
    }
    return 0;
}

/* ================= s260：E活动「GM 活动一览」玩家弹窗 =================
 * 入口：点击游戏底部 HUD 的绿色「E」图标（坐标随通知图标行动态变化，由 evt_icon_hit 扫屏定位绿色 E；
 *       右边橙色笑脸是心情栏，不能算）。
 *       在 game_alt_sub_proc（游戏窗口子类）里拦截该区域的 WM_LBUTTONDOWN 并吞掉，
 *       再 PostMessage(WM_EVT_OPEN) 给 qol_thread 弹出本面板 —— 所有加载内辅的玩家都能看见，
 *       不依赖管家权限，也不会弹出原生日志小窗。
 * 形态：横向加宽面板（960x580），左侧活动列表（进行中优先、可滚轮），右侧显示所选活动简介。
 * 数据：GET http://<server_ip>:6061/api/events-ui（WebGM s260 新增纯文本，UTF-8，0x1F 分列）
 *       EVT1\n{total}\x1F{active}\n{id}\x1F{state}\x1F{name}\x1F{desc}\n...
 * ====================================================================== */
#define WM_EVT_OPEN   (WM_APP + 42)
/* s261 60版本风格活动图鉴：横向宽面板 + 右侧活动插图 + 金色流光标题 + 玩家向简介 */
#define EVT_W         1120
#define EVT_H         660
#define EVT_TITLE_H   47
#define EVT_LX        16
#define EVT_LY        68
#define EVT_LW        366
#define EVT_RH        546
#define EVT_LHDR      30
#define EVT_ROW_H     32
#define EVT_ROWS      16
#define EVT_RX        396
#define EVT_RY        68
#define EVT_RW        708
#define EVT_ART_W     276
#define EVT_ART_H     155
#define EVT_ART_X     (EVT_RX + EVT_RW - EVT_ART_W - 16)
#define EVT_ART_Y     (EVT_RY + 14)
#define EVT_STEP_X    16
#define EVT_FOOT_Y    (EVT_H - 40)
#define EVT_BTN_W     76
#define EVT_BTN_H     28
#define EVT_BTN_REFRESH_X (EVT_W - 178)
#define EVT_BTN_CLOSE_X   (EVT_W - 94)
#define EVT_CLOSE_W   26
#define EVT_CLOSE_X   (EVT_W - 38)
#define EVT_CLOSE_Y   9
#define EVT_MAX       128
#define EVT_ART_MAX   33

typedef struct {
    int id;
    int state;        /* 2=进行中 1=已开启但不在生效时段 0=未开启 */
    char name[160];   /* GBK */
    char summary[1024]; /* GBK：玩家向活动简介（s261） */
    char desc[4096];  /* GBK：详细规则/当前配置 */
} EvtItem;

static EvtItem g_evt[EVT_MAX];
static EvtItem g_evt_tmp[EVT_MAX];
static int  g_evt_n = 0, g_evt_total = 0, g_evt_active = 0;
static int  g_evt_err = 0;        /* 0=正常 1=首次加载失败(无数据) 2=刷新失败(保留旧数据) */
static int  g_evt_sel = 0, g_evt_top = 0, g_evt_dscroll = 0, g_evt_dmax = 0;
static int  g_evt_hover = -1, g_evt_hover_btn = 0;   /* 按钮：1刷新 2关闭 3右上角X */
static HWND g_hwnd_evt = NULL;
static DWORD g_evt_click_time = 0;
static int  g_evt_swallow_up = 0;
static HBITMAP g_evt_art_bm[EVT_ART_MAX + 1];
static int     g_evt_art_tried[EVT_ART_MAX + 1];
static int   g_evt_hover_grim = 0;      /* s304：鼠标停在活动详情「进入副本」按钮上 */
static int   g_evt_hover_diff = -1;     /* s305：鼠标停在难度胶囊 0..3 上（-1 无） */
static int   g_grim_diff = 0;           /* s305：隐藏副本所选难度 0 普通 / 1 冒险 / 2 勇士 / 3 王者（活动页与第5页签共用） */
static char  g_evt_note[160];           /* s304：隐藏副本操作提示（正在进入… / MOD 未开启…） */
static DWORD g_evt_note_until = 0;
static DWORD g_evt_close_at = 0;        /* s304：进图成功后延时自动收起活动页 */

/* ================= s280：ACT8GM 灵树活动图鉴 =================
 * 参照 ACT8 GM「活动开关台」的 7 模块圆章灵树设计重做内辅玩家页：
 *   view=0 灵树总览（7 枚模块圆章 + 树心「全部展开」+ 枝脉流光）
 *   view=1 板块明细（顶部 8 页签 + 左活动列表 + 右插图/简介/详情）
 * 数据接口、读取格式完全不变；分类与 ACT8GM event_meta.js 一致（7 模块 51 项）。 */
#define EVT_VIEW_TREE  0
#define EVT_VIEW_SHEET 1
#define EVT_MODN       8
#define EVT_NODE_R     56
#define EVT_HEART_X    560
#define EVT_HEART_Y    478
#define EVT_HEART_R    46
#define EVT_SHEET_X    16
#define EVT_SHEET_Y    54
#define EVT_SHEET_W    1088
#define EVT_SHEET_H    558
#define EVT_TAB_Y      101
#define EVT_TAB_H      28
#define EVT_TAB_X0     26
#define EVT_TAB_W      114
#define EVT_TAB_GAP    3
#define EVT_LIST_X     28
#define EVT_LIST_Y     138
#define EVT_LIST_W     340
#define EVT_LIST_H     462
#define EVT_LIST_HDR   26
#define EVT_SROW_H     31
#define EVT_SROWS      13
#define EVT_DET_X      384
#define EVT_DET_Y      138
#define EVT_DET_W      708
#define EVT_DET_H      462
#define EVT_BACK_X     988
#define EVT_BACK_Y     62
#define EVT_BACK_W     96
#define EVT_BACK_H     26

/* s304：游戏活动页面（E活动）里的隐藏副本入口 —— 服务端 /api/events-ui 在列表末尾追加 3 条伪活动，
 *   id 9101..9103（= 9000 + 副本号 101..103），state 随 WebGM MOD 开关 grim_low 实时变化（2 进行中 / 0 未开启）。
 *   选中后活动详情区底部出现「进入副本」按钮 → 27002 qol enter_dungeon（同内辅第 5 页签的入口）。 */
#define EVT_GRIM_BTN_W 224
#define EVT_GRIM_BTN_H 38
#define EVT_GRIM_BTN_X (EVT_DET_X + 16 + (EVT_DET_W - 50 - EVT_GRIM_BTN_W) / 2)
#define EVT_GRIM_BTN_Y (EVT_DET_Y + 400)
/* s305：隐藏副本难度选择（0 普通 / 1 冒险 / 2 勇士 / 3 王者）—— 「进入副本」按钮正上方一排 4 枚胶囊 */
#define EVT_GRIM_DIFF_N    4
#define EVT_GRIM_DIFF_W    70
#define EVT_GRIM_DIFF_H    28
#define EVT_GRIM_DIFF_GAP  8
#define EVT_GRIM_DIFF_TOT  (EVT_GRIM_DIFF_N * EVT_GRIM_DIFF_W + (EVT_GRIM_DIFF_N - 1) * EVT_GRIM_DIFF_GAP)
#define EVT_GRIM_DIFF_X0   (EVT_GRIM_BTN_X + EVT_GRIM_BTN_W / 2 - EVT_GRIM_DIFF_TOT / 2)
#define EVT_GRIM_DIFF_Y    (EVT_GRIM_BTN_Y - 42)
static const char *g_grim_diff_names[4] = { "普通", "冒险", "勇士", "王者" };

typedef struct {
    const char *key;
    const char *name;
    const char *desc;
    int cx, cy;
    COLORREF col, col2;
} EvtModMeta;

static const EvtModMeta g_evt_mods[EVT_MODN] = {
    { "growth",  "成长经验", "等级经验与新手礼",   560, 144, RGB(240,196,108), RGB(255,236,182) },
    { "drop",    "掉落装备", "爆率品质与天空套",   392, 196, RGB(111,196,255), RGB(216,242,255) },
    { "cash",    "商城消费", "商城点券与抽奖",     728, 196, RGB(255,157,122), RGB(255,226,210) },
    { "social",  "社交组队", "组队师徒与公会",     256, 300, RGB(88,214,164),  RGB(214,255,238) },
    { "world",   "全服事件", "抽奖竞逐与赋能",     864, 300, RGB(176,140,255), RGB(233,220,255) },
    { "dungeon", "副本玩法", "疲劳深渊与副本",     392, 408, RGB(255,176,86),  RGB(255,233,196) },
    { "pvp",     "PVP 竞技", "决斗场胜点规则",     728, 408, RGB(255,111,134), RGB(255,216,224) },
    /* s304b：隐藏副本（暴戾搜捕团 101/102/103）独立成一枚模块圆章，摆在树心正上方中轴——入口一眼可见 */
    { "grim",    "隐藏副本", "13 处隐藏副本入口", 560, 300, RGB(232,116,96),  RGB(255,226,212) }
};

static int g_evt_view = EVT_VIEW_TREE;
static int g_evt_cat = -1;          /* -1=全部；0..6=g_evt_mods 下标 */
static int g_evt_hover_node = -1;
static int g_evt_hover_heart = 0;
static int g_evt_hover_tab = -1;    /* 0=全部；1..7=模块+1 */
static int g_evt_hover_back = 0;
static int g_evt_filt[EVT_MAX];
static int g_evt_nfilt = 0;
static int g_evt_fsel = 0;          /* 当前选中项在 g_evt_filt 中的位置 */
static HBITMAP g_evt_mod_bm[EVT_MODN];
static int     g_evt_mod_tried[EVT_MODN];

/* 金色流光文字缓存（32bpp DIB：文字灰度蒙版 + 渐变着色输出） */
typedef struct {
    HDC mdc, odc;
    HBITMAP mbm, obm;
    HGDIOBJ oldm, oldo;
    void *mbits, *obits;
    int w, h, fh;
    UINT flags;
    char key[300];
} EvtGoldCache;
static EvtGoldCache g_evt_gc_title, g_evt_gc_row;
static HFONT g_f_evt_hero = NULL;   /* s261b：30px 活动大标题专用字体 */

static COLORREF evt_state_col(int st)
{
    if (st == 2) return RGB(118, 224, 138);
    if (st == 1) return RGB(240, 190, 100);
    return RGB(140, 138, 138);
}

static const char *evt_state_str(int st)
{
    if (st == 2) return "进行中";
    if (st == 1) return "未生效";
    return "未开启";
}

/* s304：活动 id → 隐藏副本号（101/102/103；不是隐藏副本条目返回 0）
 * s310：扩展为 101..109、113（904?  → 9104 吞噬之穴 = 104；9105..9109 = 105..109；9113 = 113） */
static int evt_grim_dungeon_of(int id)
{
    if (id >= 9101 && id <= 9109) return id - 9000;
    if (id == 9113) return 113;
    if (id >= 9062 && id <= 9064) return id - 9000;   /* s329：异次元裂缝 62/63/64 也上活动页（9062/9063/9064） */
    return 0;
}

/* s310：隐藏副本号 → MOD 开关下标（g_mod_on / g_mod_keys） */
static int evt_grim_mod_idx(int d)
{
    if (d >= 101 && d <= 103) return MODHIDE_GRIM;
    if (d == 104) return MODHIDE_CAVE;
    if (d == 62) return MODHIDE_GOBLIN;    /* s329：异次元裂缝 3 图 */
    if (d == 63) return MODHIDE_CASTLE;
    if (d == 64) return MODHIDE_DOGS;
    return MODHIDE_SKY;
}

static const char *evt_grim_dungeon_name(int d)
{
    if (d == 101) return "暴戾搜捕团·外围营地";
    if (d == 102) return "暴戾搜捕团·地下通道";
    if (d == 103) return "暴戾搜捕团·秘密金库";
    if (d == 104) return "吞噬之穴";
    if (d == 105) return "旧天空之城·亚蒙下层";
    if (d == 106) return "旧天空之城·亚蒙上层";
    if (d == 107) return "旧天空之城·塞帕下层";
    if (d == 108) return "旧天空之城·塞帕上层";
    if (d == 109) return "旧天空之城·奥申下层";
    if (d == 113) return "旧天空之城·奥申上层";
    if (d == 62) return "哥布林王国";          /* s329：异次元裂缝 3 图（活动页入口） */
    if (d == 63) return "蠕动之城";
    if (d == 64) return "兰蒂卢斯的鹰犬";
    return "隐藏副本";
}

/* s304：条目实时状态 —— 隐藏副本条目以客户端每秒同步的 g_mod_on[自己那个 MOD 开关] 为准（打开/刷新时服务端 state 同源） */
static int evt_live_state(const EvtItem *e)
{
    int gd = evt_grim_dungeon_of(e->id);
    if (gd > 0) return g_mod_on[evt_grim_mod_idx(gd)] ? 2 : 0;
    return e->state;
}

/* s304：头部「进行中 N 项」实时统计（隐藏副本随 MOD 开关秒级变化，不等刷新） */
static int evt_live_active(void)
{
    int i, a = 0;
    for (i = 0; i < g_evt_n; i++)
        if (evt_live_state(&g_evt[i]) == 2) a++;
    return a;
}

/* s261：活动编号 → 插图编号（1..30，程序目录 evt_art\artNN.bmp）；同类活动共用一张主题插图 */
static int evt_art_index(int id)
{
    switch (id) {
    case 1: case 2: return 1;              /* 疲劳之力 */
    case 15: return 2;                     /* 燃烧疲劳 */
    case 3: case 102: return 3;            /* 经验光球 */
    case 4: return 4;                      /* 复活币 */
    case 5: return 5;                      /* 新手礼盒 */
    case 6: return 6;                      /* 引导频道之门 */
    case 7: case 74: case 77: return 7;    /* 黄金掉落 */
    case 8: case 32: case 42: return 8;    /* 决斗场 */
    case 10: case 65: return 9;            /* 深渊裂缝 */
    case 12: case 72: return 10;           /* 袖珍罐商店 */
    case 13: case 17: return 11;           /* 点券商城 */
    case 16: case 25: case 53: case 54: case 75: return 12; /* 组队伙伴 */
    case 19: case 69: return 13;           /* 黄金卡牌 */
    case 24: case 40: return 14;           /* 师徒情深 */
    case 29: return 15;                    /* 暗影诅咒 */
    case 30: case 43: return 16;           /* 成长升级 */
    case 33: case 38: return 17;           /* 公会大厅 */
    case 36: return 18;                    /* 黄金哥布林 */
    case 39: return 19;                    /* 死亡之塔 */
    case 41: case 70: return 20;           /* 四职业群像 */
    case 49: case 71: return 21;           /* 装扮狂欢 */
    case 52: return 22;                    /* 炽星魔盒 */
    case 56: case 60: return 23;           /* 装备强化 */
    case 57: return 24;                    /* 拍卖行 */
    case 58: case 64: return 25;           /* 秘宝宝库 */
    case 59: return 26;                    /* 天空套 */
    case 66: return 27;                    /* 骑士对决 */
    case 67: return 28;                    /* 天界神力 */
    case 73: return 29;                    /* 任务卷轴 */
    case 76: return 30;                    /* 赛丽亚 */
    case 9101: return 31;                  /* s304：隐藏副本 · 暴戾搜捕团外围营地 */
    case 9102: return 32;                  /* s304：隐藏副本 · 暴戾搜捕团地下通道 */
    case 9103: return 33;                  /* s304：隐藏副本 · 暴戾搜捕团秘密金库 */
    case 9104: return 32;                  /* s310：隐藏副本 · 吞噬之穴（复用地下通道插图） */
    case 9105: return 31;                  /* s310：旧天空之城 6 图（循环复用 31~33 隐藏副本插图） */
    case 9106: return 32;
    case 9107: return 33;
    case 9108: return 31;
    case 9109: return 32;
    case 9113: return 33;
    case 9062: return 31;                  /* s329：异次元裂缝 3 图（复用隐藏副本插图 31~33） */
    case 9063: return 32;
    case 9064: return 33;
    default: return 0;
    }
}

/* s280：活动编号 → 7 模块下标（与 ACT8GM webroot/event_meta.js 完全一致） */
static int evt_module_of(int id)
{
    switch (id) {
    case 2: case 3: case 4: case 5: case 6: case 15:
    case 30: case 40: case 41: case 43: case 73: case 102: return 0; /* 成长经验 */
    case 7: case 56: case 58: case 59: case 60: case 64: case 65: case 77: return 1; /* 掉落装备 */
    case 12: case 17: case 19: case 29: case 49: case 52: case 57: case 71: case 72: return 2; /* 商城消费 */
    case 16: case 24: case 25: case 33: case 38: case 53: case 54: case 75: return 3; /* 社交组队 */
    case 13: case 66: case 67: case 69: case 70: case 76: return 4; /* 全服事件 */
    case 1: case 10: case 36: case 39: case 74: return 5; /* 副本玩法 */
    case 9101: case 9102: case 9103: /* 隐藏副本（s304b，独立第 8 模块；服务端 /api/events-ui 追加的 3 条伪活动） */
    case 9104: case 9105: case 9106: case 9107: case 9108: case 9109: case 9113: /* s310：吞噬之穴 + 旧天空之城 6 图 */
    case 9062: case 9063: case 9064: /* s329：异次元裂缝 3 图（活动页入口） */
        return 7; /* 隐藏副本 */
    case 8: case 32: case 42: return 6; /* PVP 竞技 */
    default: return -1;
    }
}

/* s280：模块圆章插画（512x512 方图，evt_art\mod_<key>.bmp，由 ACT8GM ev2_img 转制） */
static HBITMAP evt_mod_art_get(int idx)
{
    char p[MAX_PATH];
    if (idx < 0 || idx >= EVT_MODN) return NULL;
    if (!g_evt_mod_tried[idx]) {
        g_evt_mod_tried[idx] = 1;
        _snprintf(p, sizeof(p) - 1, "%sevt_art\\mod_%s.bmp", g_dir, g_evt_mods[idx].key);
        p[sizeof(p) - 1] = 0;
        g_evt_mod_bm[idx] = (HBITMAP)LoadImageA(NULL, p, IMAGE_BITMAP, 0, 0, LR_LOADFROMFILE);
        if (!g_evt_mod_bm[idx]) qlog("evt mod art missing: %s", p);
    }
    return g_evt_mod_bm[idx];
}

static HBITMAP evt_art_get(int idx)
{
    char p[MAX_PATH];
    if (idx < 1 || idx > EVT_ART_MAX) return NULL;
    if (!g_evt_art_tried[idx]) {
        g_evt_art_tried[idx] = 1;
        _snprintf(p, sizeof(p) - 1, "%sevt_art\\art%02d.bmp", g_dir, idx);
        p[sizeof(p) - 1] = 0;
        g_evt_art_bm[idx] = (HBITMAP)LoadImageA(NULL, p, IMAGE_BITMAP, 0, 0, LR_LOADFROMFILE);
        if (!g_evt_art_bm[idx]) qlog("evt art missing: %s", p);
    }
    return g_evt_art_bm[idx];
}

static void evt_corners(HDC dc, int x, int y, int w, int h, COLORREF c)
{
    HPEN pen = CreatePen(PS_SOLID, 1, c);
    HGDIOBJ op = SelectObject(dc, pen);
    int L = 10;
    MoveToEx(dc, x, y + L, NULL); LineTo(dc, x, y); LineTo(dc, x + L, y);
    MoveToEx(dc, x + w - L, y, NULL); LineTo(dc, x + w, y); LineTo(dc, x + w, y + L);
    MoveToEx(dc, x, y + h - L, NULL); LineTo(dc, x, y + h); LineTo(dc, x + L, y + h);
    MoveToEx(dc, x + w - L, y + h, NULL); LineTo(dc, x + w, y + h); LineTo(dc, x + w, y + h - L);
    SelectObject(dc, op);
    DeleteObject(pen);
}

static void evt_diamond(HDC dc, int cx, int cy, int r, COLORREF c)
{
    POINT p[4];
    HBRUSH br = CreateSolidBrush(c);
    HGDIOBJ ob = SelectObject(dc, br);
    HGDIOBJ op = SelectObject(dc, GetStockObject(NULL_PEN));
    p[0].x = cx; p[0].y = cy - r;
    p[1].x = cx + r; p[1].y = cy;
    p[2].x = cx; p[2].y = cy + r;
    p[3].x = cx - r; p[3].y = cy;
    Polygon(dc, p, 4);
    SelectObject(dc, op); SelectObject(dc, ob);
    DeleteObject(br);
}

static void evt_sparkle(HDC dc, int cx, int cy, int r, DWORD now, int phase)
{
    int t = (int)((now / 7 + (DWORD)phase * 97) % 520);
    int w = t < 260 ? t : 520 - t;
    int rad = r * (34 + w * 66 / 260) / 100;
    POINT p[8];
    HBRUSH br; HPEN pn; HGDIOBJ ob, op;
    if (rad < 2) rad = 2;
    p[0].x = cx; p[0].y = cy - rad;
    p[1].x = cx + rad / 4; p[1].y = cy - rad / 4;
    p[2].x = cx + rad; p[2].y = cy;
    p[3].x = cx + rad / 4; p[3].y = cy + rad / 4;
    p[4].x = cx; p[4].y = cy + rad;
    p[5].x = cx - rad / 4; p[5].y = cy + rad / 4;
    p[6].x = cx - rad; p[6].y = cy;
    p[7].x = cx - rad / 4; p[7].y = cy - rad / 4;
    br = CreateSolidBrush(RGB(255, 247, 210));
    pn = CreatePen(PS_SOLID, 1, RGB(255, 214, 120));
    ob = SelectObject(dc, br); op = SelectObject(dc, pn);
    Polygon(dc, p, 8);
    SelectObject(dc, op); SelectObject(dc, ob);
    DeleteObject(br); DeleteObject(pn);
}

static void evt_gold_free(EvtGoldCache *c)
{
    if (c->mdc) {
        if (c->oldm) SelectObject(c->mdc, c->oldm);
        if (c->mbm) DeleteObject(c->mbm);
        DeleteDC(c->mdc);
    }
    if (c->odc) {
        if (c->oldo) SelectObject(c->odc, c->oldo);
        if (c->obm) DeleteObject(c->obm);
        DeleteDC(c->odc);
    }
    memset(c, 0, sizeof(*c));
}

static int evt_gold_prepare(EvtGoldCache *c, int w, int h, const char *str, HFONT f, UINT flags)
{
    char key[300];
    BITMAPINFO bi;
    RECT r;
    HGDIOBJ of;
    _snprintf(key, sizeof(key) - 1, "%d|%u|%d|%dx%d|%s", (int)(INT_PTR)f, flags, h, w, h, str);
    key[sizeof(key) - 1] = 0;
    if (c->mdc && strcmp(c->key, key) == 0) return 1;
    evt_gold_free(c);
    memset(&bi, 0, sizeof(bi));
    bi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bi.bmiHeader.biWidth = w;
    bi.bmiHeader.biHeight = -h;
    bi.bmiHeader.biPlanes = 1;
    bi.bmiHeader.biBitCount = 32;
    bi.bmiHeader.biCompression = BI_RGB;
    c->mdc = CreateCompatibleDC(NULL);
    c->mbm = CreateDIBSection(c->mdc, &bi, DIB_RGB_COLORS, &c->mbits, NULL, 0);
    c->odc = CreateCompatibleDC(NULL);
    c->obm = CreateDIBSection(c->odc, &bi, DIB_RGB_COLORS, &c->obits, NULL, 0);
    if (!c->mdc || !c->mbm || !c->mbits || !c->odc || !c->obm || !c->obits) {
        evt_gold_free(c);
        return 0;
    }
    c->oldm = SelectObject(c->mdc, c->mbm);
    c->oldo = SelectObject(c->odc, c->obm);
    memset(c->mbits, 0, (size_t)w * h * 4);
    SetBkMode(c->mdc, TRANSPARENT);
    SetTextColor(c->mdc, RGB(255, 255, 255));
    SetBkColor(c->mdc, RGB(0, 0, 0));
    of = SelectObject(c->mdc, f);
    r.left = 0; r.top = 0; r.right = w; r.bottom = h;
    DrawTextA(c->mdc, str, -1, &r, flags | DT_NOPREFIX);
    SelectObject(c->mdc, of);
    lstrcpynA(c->key, key, sizeof(c->key));
    c->w = w; c->h = h; c->fh = h; c->flags = flags;
    return 1;
}

/* s261b：活动名称四套主题色 —— 炽金·战斗 / 霜蓝·成长 / 绯焰·狂欢 / 翠玉·羁绊 */
static void evt_theme_colors(int theme, COLORREF *ct, COLORREF *cm, COLORREF *cb, COLORREF *ch, COLORREF *cs)
{
    switch (theme & 3) {
    case 1:
        *ct = RGB(248, 253, 255); *cm = RGB(184, 232, 255); *cb = RGB(98, 158, 246);
        *ch = RGB(255, 255, 255); *cs = RGB(12, 26, 54); break;
    case 2:
        *ct = RGB(255, 246, 232); *cm = RGB(255, 186, 126); *cb = RGB(236, 98, 64);
        *ch = RGB(255, 252, 240); *cs = RGB(58, 12, 6); break;
    case 3:
        *ct = RGB(250, 255, 234); *cm = RGB(204, 248, 164); *cb = RGB(104, 188, 114);
        *ch = RGB(255, 255, 242); *cs = RGB(12, 44, 24); break;
    default:
        *ct = RGB(255, 252, 226); *cm = RGB(255, 216, 118); *cb = RGB(224, 150, 54);
        *ch = RGB(255, 255, 246); *cs = RGB(62, 30, 8); break;
    }
}

static int evt_theme_of(int id)
{
    switch (id) {
    /* 霜蓝·成长福利 */
    case 2: case 3: case 4: case 5: case 6: case 13: case 16: case 25: case 29: case 30:
    case 40: case 41: case 43: case 73: case 74: case 75: case 76: case 102: return 1;
    /* 绯焰·商城狂欢 */
    case 11: case 12: case 17: case 24: case 49: case 57: case 71: case 72: return 2;
    /* 翠玉·羁绊冒险 */
    case 33: case 36: case 38: case 53: case 54: case 58: case 59: case 66: case 69: case 77: return 3;
    default: return 0; /* 炽金·战斗深渊 */
    }
}

static const char *evt_theme_tag(int theme)
{
    switch (theme & 3) {
    case 1: return "霜蓝 · 成长福利";
    case 2: return "绯焰 · 商城狂欢";
    case 3: return "翠玉 · 羁绊冒险";
    default: return "炽金 · 战斗深渊";
    }
}

static COLORREF evt_lerp_col(COLORREF a, COLORREF b, int t)
{
    int ar = GetRValue(a), ag = GetGValue(a), ab = GetBValue(a);
    int br = GetRValue(b), bg = GetGValue(b), bb = GetBValue(b);
    if (t < 0) t = 0;
    if (t > 1000) t = 1000;
    return RGB(ar + (br - ar) * t / 1000, ag + (bg - ag) * t / 1000, ab + (bb - ab) * t / 1000);
}

/* 纯 GDI 分带渐变文字（稳定、无彩边），比 32bpp 蒙版更亮更透 */
static void evt_grad_text(HDC dc, int x, int y, int w, int h, const char *str, HFONT f, UINT flags,
                          COLORREF ct, COLORREF cm, COLORREF cb)
{
    int band = 2, yy;
    HGDIOBJ of = SelectObject(dc, f);
    SetBkMode(dc, TRANSPARENT);
    for (yy = 0; yy < h; yy += band) {
        int t = h > 1 ? yy * 1000 / (h - 1) : 0;
        COLORREF c = t < 500 ? evt_lerp_col(ct, cm, t * 2) : evt_lerp_col(cm, cb, (t - 500) * 2);
        int sd = SaveDC(dc);
        RECT r;
        IntersectClipRect(dc, x - 8, y + yy, x + w + 8, y + yy + band + 1);
        SetBkMode(dc, TRANSPARENT);
        SetTextColor(dc, c);
        r.left = x; r.top = y; r.right = x + w; r.bottom = y + h;
        DrawTextA(dc, str, -1, &r, flags | DT_NOPREFIX);
        RestoreDC(dc, sd);
    }
    SelectObject(dc, of);
}

/* 主题流光文字：主题色描边阴影 + 垂直渐变 + 周期性斜向高光扫过 + 星芒 */
static void evt_gold_text(EvtGoldCache *c, HDC dc, int x, int y, int w, int h,
                          const char *str, HFONT f, UINT flags, DWORD now, int sparkle, int theme)
{
    COLORREF ct, cm, cb, ch, cs;
    HGDIOBJ of;
    RECT r;
    SIZE sz;
    int tw = 0;
    (void)c;
    if (!str || !*str) return;
    evt_theme_colors(theme, &ct, &cm, &cb, &ch, &cs);
    of = SelectObject(dc, f);
    SetBkMode(dc, TRANSPARENT);
    /* 投影 + 主题色暖边 */
    SetTextColor(dc, cs);
    r.left = x + 2; r.top = y + 2; r.right = x + w + 2; r.bottom = y + h + 2;
    DrawTextA(dc, str, -1, &r, flags | DT_NOPREFIX);
    SetTextColor(dc, evt_lerp_col(cs, cb, 420));
    r.left = x + 1; r.top = y + 1; r.right = x + w + 1; r.bottom = y + h + 1;
    DrawTextA(dc, str, -1, &r, flags | DT_NOPREFIX);
    SelectObject(dc, of);
    /* 渐变主体 */
    evt_grad_text(dc, x, y, w, h, str, f, flags, ct, cm, cb);
    /* 斜向流光带 */
    {
        int span = w + 180;
        int sx = x - 140 + (int)((now / 9) % span);
        POINT pts[4];
        HRGN rgn, band;
        pts[0].x = sx;        pts[0].y = y;
        pts[1].x = sx + 46;   pts[1].y = y;
        pts[2].x = sx + 18;   pts[2].y = y + h;
        pts[3].x = sx - 28;   pts[3].y = y + h;
        rgn = CreateRectRgn(x, y, x + w, y + h);
        band = CreatePolygonRgn(pts, 4, ALTERNATE);
        if (rgn && band) {
            CombineRgn(rgn, rgn, band, RGN_AND);
            if (1) {
                int sd = SaveDC(dc);
                ExtSelectClipRgn(dc, rgn, RGN_AND);
                SetBkMode(dc, TRANSPARENT);
                SetTextColor(dc, ch);
                SelectObject(dc, f);
                r.left = x; r.top = y; r.right = x + w; r.bottom = y + h;
                DrawTextA(dc, str, -1, &r, flags | DT_NOPREFIX);
                RestoreDC(dc, sd);
            }
        }
        if (rgn) DeleteObject(rgn);
        if (band) DeleteObject(band);
    }
    if (sparkle) {
        if (GetTextExtentPoint32A(dc, str, lstrlenA(str), &sz)) tw = sz.cx;
        if (tw > w - 24) tw = w - 24;
        if (tw < 20) tw = 20;
        evt_sparkle(dc, x + tw + 12, y + 15, 11, now, 1 + theme);
        evt_sparkle(dc, x + tw + 28, y + 33, 6, now, 2 + theme);
        evt_sparkle(dc, x + 10, y + h - 10, 5, now, 3 + theme);
        evt_sparkle(dc, x + w - 8, y + h - 8, 4, now, 4 + theme);
    }
}

static void evt_dot(HDC dc, int cx, int cy, int r, COLORREF c)
{
    HBRUSH br = CreateSolidBrush(c);
    HGDIOBJ ob = SelectObject(dc, br);
    HGDIOBJ op = SelectObject(dc, GetStockObject(NULL_PEN));
    Ellipse(dc, cx - r, cy - r, cx + r, cy + r);
    SelectObject(dc, op);
    SelectObject(dc, ob);
    DeleteObject(br);
}

static void evt_utf8_to_gbk(const char *src, char *dst, int dstsz)
{
    WCHAR w[4096];
    int wl, n;
    if (!dst || dstsz <= 0) return;
    dst[0] = 0;
    if (!src || !*src) return;
    wl = MultiByteToWideChar(CP_UTF8, 0, src, -1, w, 4096);
    if (wl <= 0) { lstrcpynA(dst, src, dstsz); return; }
    if (wl >= 4096) { w[4095] = 0; wl = 4096; }
    n = WideCharToMultiByte(CP_ACP, 0, w, wl, dst, dstsz - 1, NULL, NULL);
    if (n <= 0) { dst[0] = 0; return; }
    if (n > dstsz - 1) n = dstsz - 1;
    dst[n] = 0;
}

static void evt_get_host(char *out, int outsz)
{
    char tmp[64];
    lstrcpynA(out, g_server_ip[0] ? g_server_ip : "127.0.0.1", outsz);
    tmp[0] = 0;
    GetPrivateProfileStringA("overlay", "events_host", "", tmp, sizeof(tmp), g_ini);
    if (tmp[0]) lstrcpynA(out, tmp, outsz);
}

static int evt_http_get(const char *host, int port, char **body)
{
    static char buf[131072];
    SOCKET s;
    struct sockaddr_in a;
    DWORD tv = 1200;
    int total = 0, n, sent = 0, rl;
    char req[256];
    char *he;
    *body = NULL;
    if (!g_wsa_ok || !host || !*host) return 0;
    s = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (s == INVALID_SOCKET) return 0;
    setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, (const char *)&tv, sizeof(tv));
    setsockopt(s, SOL_SOCKET, SO_SNDTIMEO, (const char *)&tv, sizeof(tv));
    memset(&a, 0, sizeof(a));
    a.sin_family = AF_INET;
    a.sin_port = htons((unsigned short)port);
    a.sin_addr.s_addr = inet_addr(host);
    if (a.sin_addr.s_addr == INADDR_NONE) {
        struct hostent *h = gethostbyname(host);
        if (h && h->h_addr_list && h->h_addr_list[0])
            memcpy(&a.sin_addr, h->h_addr_list[0], 4);
        else { closesocket(s); return 0; }
    }
    if (connect(s, (struct sockaddr *)&a, sizeof(a)) != 0) { closesocket(s); return 0; }
    rl = _snprintf(req, sizeof(req),
        "GET /api/events-ui HTTP/1.1\r\nHost: %s:%d\r\nConnection: close\r\n\r\n", host, port);
    if (rl < 0 || rl >= (int)sizeof(req)) { closesocket(s); return 0; }
    while (sent < rl) {
        n = send(s, req + sent, rl - sent, 0);
        if (n <= 0) break;
        sent += n;
    }
    if (sent < rl) { closesocket(s); return 0; }
    for (;;) {
        if (total >= (int)sizeof(buf) - 1) break;
        n = recv(s, buf + total, (int)sizeof(buf) - 1 - total, 0);
        if (n <= 0) break;
        total += n;
    }
    closesocket(s);
    if (total <= 0) return 0;
    buf[total] = 0;
    if (strncmp(buf, "HTTP/1.1 200", 12) != 0 && strncmp(buf, "HTTP/1.0 200", 12) != 0) return 0;
    he = strstr(buf, "\r\n\r\n");
    if (!he) return 0;
    *body = he + 4;
    return 1;
}

static void evt_sort(EvtItem *arr, int n)
{
    int i, j;
    EvtItem key;
    for (i = 1; i < n; i++) {
        memcpy(&key, &arr[i], sizeof(key));
        j = i - 1;
        while (j >= 0 && arr[j].state < key.state) {
            memcpy(&arr[j + 1], &arr[j], sizeof(key));
            j--;
        }
        memcpy(&arr[j + 1], &key, sizeof(key));
    }
}

static int evt_load(void)
{
    char host[64];
    int port, n = 0, total = 0, active = 0, i;
    char *body = NULL;
    char *p, *nl;
    evt_get_host(host, sizeof(host));
    port = (int)GetPrivateProfileIntA("overlay", "events_port", 6061, g_ini);
    if (!evt_http_get(host, port, &body)) {
        qlog("evt load: http failed host=%s port=%d wsa=%d", host, port, g_wsa_ok);
        g_evt_err = g_evt_n > 0 ? 2 : 1;
        return 0;
    }
    if (!body || strncmp(body, "EVT1", 4) != 0) {
        qlog("evt load: bad body magic");
        g_evt_err = g_evt_n > 0 ? 2 : 1;
        return 0;
    }
    p = body;
    nl = strchr(p, '\n');
    if (!nl) { g_evt_err = g_evt_n > 0 ? 2 : 1; return 0; }
    p = nl + 1;
    nl = strchr(p, '\n');
    if (!nl) { g_evt_err = g_evt_n > 0 ? 2 : 1; return 0; }
    *nl = 0;
    {
        char *sep = strchr(p, '\x1f');
        if (sep) { *sep = 0; total = atoi(p); active = atoi(sep + 1); }
    }
    p = nl + 1;
    while (*p && n < EVT_MAX) {
        char *e = strchr(p, '\n');
        char *next = e ? e + 1 : NULL;
        int len;
        if (e) *e = 0;
        len = (int)strlen(p);
        if (len > 0 && p[len - 1] == '\r') p[len - 1] = 0;
        if (*p) {
            char *a = p, *b = NULL, *c = NULL, *d = NULL, *nm = NULL, *ds = NULL, *sum = NULL, *ds2 = NULL;
            b = strchr(a, '\x1f');
            if (b) { *b = 0; c = b + 1; d = strchr(c, '\x1f'); }
            if (d) { *d = 0; nm = d + 1; ds = strchr(nm, '\x1f'); }
            if (ds) {
                EvtItem *t = &g_evt_tmp[n];
                *ds = 0;
                sum = ds + 1;
                ds2 = strchr(sum, '\x1f');
                if (ds2) { *ds2 = 0; ds = ds2 + 1; } else { ds = sum; sum = ""; }
                memset(t, 0, sizeof(*t));
                t->id = atoi(a);
                t->state = atoi(c);
                evt_utf8_to_gbk(nm, t->name, sizeof(t->name));
                evt_utf8_to_gbk(sum, t->summary, sizeof(t->summary));
                evt_utf8_to_gbk(ds, t->desc, sizeof(t->desc));
                if (!t->name[0]) lstrcpynA(t->name, "未命名活动", sizeof(t->name));
                if (t->state < 0) t->state = 0;
                if (t->state > 2) t->state = 2;
                if (t->id > 0) n++;
            }
        }
        if (!next) break;
        p = next;
    }
    if (n <= 0) {
        qlog("evt load: parsed 0 items");
        g_evt_err = g_evt_n > 0 ? 2 : 1;
        return 0;
    }
    evt_sort(g_evt_tmp, n);
    memcpy(g_evt, g_evt_tmp, (size_t)n * sizeof(EvtItem));
    g_evt_n = n;
    g_evt_total = total > 0 ? total : n;
    g_evt_active = active;
    g_evt_err = 0;
    (void)i;
    return 1;
}

static void evt_clamp_top(void)
{
    int mx = g_evt_n - EVT_ROWS;
    if (mx < 0) mx = 0;
    if (g_evt_top > mx) g_evt_top = mx;
    if (g_evt_top < 0) g_evt_top = 0;
}

static void evt_clamp_top_f(void)
{
    int mx = g_evt_nfilt - EVT_SROWS;
    if (mx < 0) mx = 0;
    if (g_evt_top > mx) g_evt_top = mx;
    if (g_evt_top < 0) g_evt_top = 0;
}

/* s280：按当前模块分类（-1=全部）重建筛选表，保持 keep_id 选中 */
static void evt_rebuild_filter(int keep_id)
{
    int i, keep = -1;
    g_evt_nfilt = 0;
    for (i = 0; i < g_evt_n; i++) {
        if (g_evt_cat < 0 || evt_module_of(g_evt[i].id) == g_evt_cat) {
            if (g_evt[i].id == keep_id) keep = g_evt_nfilt;
            g_evt_filt[g_evt_nfilt++] = i;
        }
    }
    if (g_evt_nfilt <= 0) {
        g_evt_fsel = 0;
        g_evt_sel = -1;
        g_evt_top = 0;
        return;
    }
    if (keep < 0) keep = 0;
    g_evt_fsel = keep;
    g_evt_sel = g_evt_filt[keep];
    if (g_evt_fsel < g_evt_top) g_evt_top = g_evt_fsel;
    if (g_evt_fsel >= g_evt_top + EVT_SROWS) g_evt_top = g_evt_fsel - EVT_SROWS + 1;
    evt_clamp_top_f();
}

static void evt_select_fpos(int fpos)
{
    if (g_evt_nfilt <= 0) return;
    if (fpos < 0) fpos = 0;
    if (fpos > g_evt_nfilt - 1) fpos = g_evt_nfilt - 1;
    if (fpos != g_evt_fsel || g_evt_dscroll != 0) {
        g_evt_fsel = fpos;
        g_evt_sel = g_evt_filt[fpos];
        g_evt_dscroll = 0;
        if (g_evt_fsel < g_evt_top) g_evt_top = g_evt_fsel;
        if (g_evt_fsel >= g_evt_top + EVT_SROWS) g_evt_top = g_evt_fsel - EVT_SROWS + 1;
        evt_clamp_top_f();
        if (g_hwnd_evt) InvalidateRect(g_hwnd_evt, NULL, FALSE);
    }
}

static void evt_open_sheet(int cat)
{
    int oldid = -1;
    if (g_evt_sel >= 0 && g_evt_sel < g_evt_n) oldid = g_evt[g_evt_sel].id;
    g_evt_view = EVT_VIEW_SHEET;
    g_evt_cat = cat;
    g_evt_top = 0;
    g_evt_dscroll = 0;
    g_evt_hover = -1;
    g_evt_hover_grim = 0;
    g_evt_hover_diff = -1;
    g_evt_hover_tab = cat < 0 ? 0 : cat + 1;
    g_evt_hover_node = -1;
    g_evt_hover_heart = 0;
    evt_rebuild_filter(oldid);
    if (g_hwnd_evt) InvalidateRect(g_hwnd_evt, NULL, FALSE);
    qlog("evt open sheet cat=%d nfilt=%d", cat, g_evt_nfilt);
}

static void evt_close_sheet(void)
{
    g_evt_view = EVT_VIEW_TREE;
    g_evt_hover = -1;
    g_evt_hover_grim = 0;
    g_evt_hover_diff = -1;
    g_evt_hover_tab = -1;
    g_evt_hover_back = 0;
    if (g_hwnd_evt) InvalidateRect(g_hwnd_evt, NULL, FALSE);
}

static void evt_switch_tab(int tab)
{
    int oldid = -1, cat = tab - 1;
    if (cat == g_evt_cat) return;
    if (g_evt_sel >= 0 && g_evt_sel < g_evt_n) oldid = g_evt[g_evt_sel].id;
    g_evt_cat = cat;
    g_evt_top = 0;
    g_evt_dscroll = 0;
    evt_rebuild_filter(oldid);
    if (g_hwnd_evt) InvalidateRect(g_hwnd_evt, NULL, FALSE);
    qlog("evt tab cat=%d nfilt=%d", cat, g_evt_nfilt);
}

static void evt_refresh(void)
{
    int oldid = -1, ok, i, keep = -1;
    if (g_evt_sel >= 0 && g_evt_sel < g_evt_n) oldid = g_evt[g_evt_sel].id;
    ok = evt_load();
    if (ok) {
        if (oldid >= 0) {
            for (i = 0; i < g_evt_n; i++) if (g_evt[i].id == oldid) { keep = i; break; }
        }
        if (keep < 0) keep = 0;
        g_evt_sel = keep;
        g_evt_top = 0;
        g_evt_dscroll = 0;
        evt_rebuild_filter(oldid);
    } else if (g_evt_n > 0) {
        evt_rebuild_filter(oldid);
    } else {
        g_evt_nfilt = 0;
        g_evt_fsel = 0;
        g_evt_sel = -1;
    }
    if (g_hwnd_evt) InvalidateRect(g_hwnd_evt, NULL, FALSE);
    qlog("evt refresh ok=%d n=%d total=%d active=%d err=%d nfilt=%d", ok, g_evt_n, g_evt_total, g_evt_active, g_evt_err, g_evt_nfilt);
}

static void evt_close(void)
{
    g_evt_close_at = 0;
    g_evt_hover_grim = 0;
    g_evt_hover_diff = -1;
    if (g_hwnd_evt) ShowWindow(g_hwnd_evt, SW_HIDE);
    if (g_game_hwnd && IsWindow(g_game_hwnd) && !IsIconic(g_game_hwnd)) SetForegroundWindow(g_game_hwnd);
    qlog("evt panel closed");
}

static int evt_in(int x, int y, int rx, int ry, int rw, int rh)
{
    return x >= rx && x < rx + rw && y >= ry && y < ry + rh;
}

static int evt_row_y0(void)
{
    return EVT_LY + EVT_LHDR + 1;
}

/* s280：灵树圆章命中（圆面 + 铭牌） */
static int evt_node_at(int x, int y)
{
    int i;
    for (i = 0; i < EVT_MODN; i++) {
        int dx = x - g_evt_mods[i].cx, dy = y - g_evt_mods[i].cy;
        if (dx * dx + dy * dy <= (EVT_NODE_R + 4) * (EVT_NODE_R + 4)) return i;
        if (x >= g_evt_mods[i].cx - 62 && x <= g_evt_mods[i].cx + 62 &&
            y >= g_evt_mods[i].cy + 28 && y <= g_evt_mods[i].cy + 92) return i;
    }
    return -1;
}

static int evt_heart_at(int x, int y)
{
    int dx = x - EVT_HEART_X, dy = y - EVT_HEART_Y;
    return dx * dx + dy * dy <= (EVT_HEART_R + 8) * (EVT_HEART_R + 8);
}

static int evt_tab_at(int x, int y)
{
    int i;
    if (y < EVT_TAB_Y - 2 || y >= EVT_TAB_Y + EVT_TAB_H + 2) return -1;
    for (i = 0; i < EVT_MODN + 1; i++) {
        int tx = EVT_TAB_X0 + i * (EVT_TAB_W + EVT_TAB_GAP);
        if (x >= tx && x < tx + EVT_TAB_W) return i;
    }
    return -1;
}

static int evt_sheet_row_at(int x, int y)
{
    int ly0 = EVT_LIST_Y + EVT_LIST_HDR + 1;
    int row;
    if (!evt_in(x, y, EVT_LIST_X, ly0, EVT_LIST_W - 16, EVT_SROWS * EVT_SROW_H)) return -1;
    row = (y - ly0) / EVT_SROW_H;
    if (g_evt_top + row >= g_evt_nfilt) return -1;
    return g_evt_top + row;
}

/* s304：当前选中的活动条目若是隐藏副本（9101..9103），返回副本号 101..103，否则 0 */
static int evt_grim_sel(void)
{
    if (g_evt_view != EVT_VIEW_SHEET || g_evt_nfilt <= 0) return 0;
    if (g_evt_sel < 0 || g_evt_sel >= g_evt_n) return 0;
    return evt_grim_dungeon_of(g_evt[g_evt_sel].id);
}

/* s305：难度胶囊命中（「进入副本」按钮上方一排 4 枚），返回 0..3 或 -1 */
static int evt_grim_diff_at(int x, int y)
{
    int i;
    if (y < EVT_GRIM_DIFF_Y || y >= EVT_GRIM_DIFF_Y + EVT_GRIM_DIFF_H) return -1;
    for (i = 0; i < EVT_GRIM_DIFF_N; i++) {
        int bx = EVT_GRIM_DIFF_X0 + i * (EVT_GRIM_DIFF_W + EVT_GRIM_DIFF_GAP);
        if (x >= bx && x < bx + EVT_GRIM_DIFF_W) return i;
    }
    return -1;
}

/* s304：点活动详情「进入副本」→ 27002 op=qol sub=enter_dungeon（同内辅第 5 页签 grim_enter；
 *   对应 MOD 开关关闭时客户端先拦一道，服务端 Handle_SELECT_DUNGEON 仍会再拦）
 *   s310：按副本号取各自的 MOD 开关（101~103 grim_low / 104 grim_cave / 105..109,113 old_skycastle） */
static void evt_grim_enter(int dungeon)
{
    char req[320], rep[512];
    DWORD now = GetTickCount();
    int dgdiff = g_grim_diff;
    int midx = evt_grim_mod_idx(dungeon);
    if (dungeon <= 0) return;
    if (dgdiff < 0 || dgdiff > 3) dgdiff = 0;
    if (!g_mod_on[midx]) {
        _snprintf(g_evt_note, sizeof(g_evt_note) - 1, "MOD「%s」未开启：入口已收回，请等待 GM 重新开放", g_mod_keys[midx]);
        g_evt_note[sizeof(g_evt_note) - 1] = 0;
        g_evt_note_until = now + 4000;
        qlog("evt grim enter %d blocked: mod %s off", dungeon, g_mod_keys[midx]);
        if (g_hwnd_evt) InvalidateRect(g_hwnd_evt, NULL, FALSE);
        return;
    }
    _snprintf(req, sizeof(req),
        "{\"op\":\"qol\",\"sub\":\"enter_dungeon\",\"account_name\":\"%s\",\"dungeon\":%d,\"difficulty\":%d,\"mode\":0}",
        g_acc_utf8, dungeon, dgdiff);
    req[sizeof(req) - 1] = 0;
    rep[0] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) {
        lstrcpynA(g_evt_note, "进入失败：服务端无响应或角色不在线（副本内请先回城）", sizeof(g_evt_note));
        g_evt_note_until = now + 4000;
        qlog("evt grim enter %d diff=%d failed: %s", dungeon, dgdiff, rep);
        if (g_hwnd_evt) InvalidateRect(g_hwnd_evt, NULL, FALSE);
        return;
    }
    qlog("evt grim enter %d diff=%d -> %s", dungeon, dgdiff, rep);
    _snprintf(g_evt_note, sizeof(g_evt_note), "正在进入：%s（%s）…", evt_grim_dungeon_name(dungeon),
              g_grim_diff_names[dgdiff]);
    g_evt_note[sizeof(g_evt_note) - 1] = 0;
    g_evt_note_until = now + 4000;
    g_evt_close_at = now + 1200;      /* 进图加载后自动收起活动页，露出游戏画面 */
    if (g_hwnd_evt) InvalidateRect(g_hwnd_evt, NULL, FALSE);
}

static int evt_hit_clickable(int x, int y)
{
    if (evt_in(x, y, EVT_CLOSE_X - 2, EVT_CLOSE_Y - 2, EVT_CLOSE_W + 4, EVT_CLOSE_W + 4)) return 1;
    if (evt_in(x, y, EVT_BTN_REFRESH_X, EVT_FOOT_Y, EVT_BTN_W, EVT_BTN_H)) return 1;
    if (evt_in(x, y, EVT_BTN_CLOSE_X, EVT_FOOT_Y, EVT_BTN_W, EVT_BTN_H)) return 1;
    if (g_evt_view == EVT_VIEW_TREE) {
        if (evt_heart_at(x, y)) return 1;
        if (evt_node_at(x, y) >= 0) return 1;
        return 0;
    }
    if (evt_in(x, y, EVT_BACK_X, EVT_BACK_Y, EVT_BACK_W, EVT_BACK_H)) return 1;
    if (evt_tab_at(x, y) >= 0) return 1;
    if (evt_grim_sel() > 0 && evt_grim_diff_at(x, y) >= 0) return 1;
    if (evt_grim_sel() > 0 && evt_in(x, y, EVT_GRIM_BTN_X, EVT_GRIM_BTN_Y, EVT_GRIM_BTN_W, EVT_GRIM_BTN_H)) return 1;
    if (evt_sheet_row_at(x, y) >= 0) return 1;
    if (g_evt_nfilt > 0 && evt_in(x, y, EVT_DET_X, EVT_DET_Y, EVT_DET_W, EVT_DET_H)) return 1;
    return 0;
}

static void evt_scrollbar(HDC dc, int x, int y, int h, int total, int view, int top)
{
    int th, ty;
    if (total <= view || view <= 0) return;
    fill_box(dc, x, y, 6, h, RGB(22, 20, 18));
    th = h * view / total;
    if (th < 26) th = 26;
    if (th > h) th = h;
    ty = y + (h - th) * top / ((total - view) > 0 ? (total - view) : 1);
    grad_v(dc, x, ty, 6, th, RGB(196, 158, 88), RGB(120, 94, 52));
    stroke_box(dc, x, ty, 5, th - 1, RGB(240, 206, 138));
}

static void evt_button(HDC dc, int x, int y, int w, int h, const char *label, int hot)
{
    COLORREF c0 = hot ? RGB(108, 78, 38) : RGB(62, 48, 32);
    COLORREF c1 = hot ? RGB(58, 40, 20) : RGB(38, 29, 20);
    grad_h(dc, x, y, w, h, c0, c1);
    stroke_box(dc, x, y, w - 1, h - 1, hot ? RGB(238, 200, 122) : RGB(158, 124, 72));
    if (hot) fill_box(dc, x + 1, y + 1, w - 2, 1, RGB(255, 228, 164));
    text(dc, x, y, w, h, label, RGB(244, 228, 190), g_f_pk_body, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
}

static void evt_paint_legacy(HDC dc)
{
    int r, ly0, lh, saved, sel;
    EvtItem *it;
    ensure_peak_fonts();
    if (!g_f_pk_body) { ensure_fonts(); g_f_pk_body = g_f_body; g_f_pk_small = g_f_small; g_f_pk_h2 = g_f_h2; g_f_pk_title = g_f_h2; }
    grad_v(dc, 0, 0, EVT_W, EVT_H, RGB(17, 22, 36), RGB(9, 11, 18));
    stroke_box(dc, 0, 0, EVT_W - 1, EVT_H - 1, RGB(170, 132, 74));
    stroke_box(dc, 2, 2, EVT_W - 5, EVT_H - 5, RGB(76, 58, 36));

    /* 标题栏 */
    grad_h(dc, 1, 1, EVT_W - 2, EVT_TITLE_H - 1, RGB(40, 33, 24), RGB(19, 16, 13));
    fill_box(dc, 1, EVT_TITLE_H, EVT_W - 2, 1, RGB(160, 124, 66));
    draw_emblem(dc, 16, 11, 24);
    text(dc, 50, 5, 240, 24, "GM 活动一览", RGB(248, 212, 132), g_f_pk_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 50, 25, 430, 18, "全部玩家可见 · 点击左侧活动名称查看简介", RGB(168, 154, 130), g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    {
        char sum[128];
        if (g_evt_n > 0) _snprintf(sum, sizeof(sum), "共 %d 项活动  ·  进行中 %d 项", g_evt_total > 0 ? g_evt_total : g_evt_n, evt_live_active());
        else lstrcpyA(sum, "暂无活动数据");
        sum[sizeof(sum) - 1] = 0;
        text(dc, EVT_W - 340, 12, 280, 24, sum, RGB(208, 192, 162), g_f_pk_body, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    }
    {
        int hotx = g_evt_hover_btn == 3;
        HPEN pen;
        HGDIOBJ op;
        fill_a(dc, EVT_CLOSE_X, EVT_CLOSE_Y, EVT_CLOSE_W, EVT_CLOSE_W, hotx ? RGB(170, 66, 48) : RGB(58, 45, 32), hotx ? 190 : 120);
        stroke_box(dc, EVT_CLOSE_X, EVT_CLOSE_Y, EVT_CLOSE_W - 1, EVT_CLOSE_W - 1, hotx ? RGB(255, 200, 170) : RGB(150, 120, 76));
        pen = CreatePen(PS_SOLID, 2, hotx ? RGB(255, 236, 214) : RGB(222, 194, 146));
        op = SelectObject(dc, pen);
        MoveToEx(dc, EVT_CLOSE_X + 7, EVT_CLOSE_Y + 7, NULL);
        LineTo(dc, EVT_CLOSE_X + EVT_CLOSE_W - 7, EVT_CLOSE_Y + EVT_CLOSE_W - 7);
        MoveToEx(dc, EVT_CLOSE_X + EVT_CLOSE_W - 7, EVT_CLOSE_Y + 7, NULL);
        LineTo(dc, EVT_CLOSE_X + 7, EVT_CLOSE_Y + EVT_CLOSE_W - 7);
        SelectObject(dc, op);
        DeleteObject(pen);
    }

    /* 左侧：活动列表 */
    fill_a(dc, EVT_LX, EVT_LY, EVT_LW, EVT_RH, RGB(8, 10, 16), 160);
    stroke_box(dc, EVT_LX, EVT_LY, EVT_LW - 1, EVT_RH - 1, RGB(92, 74, 46));
    grad_h(dc, EVT_LX + 1, EVT_LY + 1, EVT_LW - 2, EVT_LHDR - 1, RGB(44, 36, 26), RGB(25, 21, 16));
    fill_box(dc, EVT_LX + 1, EVT_LY + EVT_LHDR, EVT_LW - 2, 1, RGB(110, 88, 52));
    text(dc, EVT_LX + 14, EVT_LY, 160, EVT_LHDR, "活动列表", RGB(236, 200, 122), g_f_pk_title, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, EVT_LX + EVT_LW - 150, EVT_LY, 136, EVT_LHDR, "进行中优先", RGB(146, 132, 110), g_f_pk_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    ly0 = evt_row_y0();
    lh = EVT_ROWS * EVT_ROW_H;
    saved = SaveDC(dc);
    IntersectClipRect(dc, EVT_LX + 1, ly0, EVT_LX + EVT_LW - 1, ly0 + lh);
    for (r = 0; r < EVT_ROWS; r++) {
        int idx = g_evt_top + r, ry, is_sel, is_hov;
        EvtItem *row;
        if (idx >= g_evt_n) break;
        row = &g_evt[idx];
        ry = ly0 + r * EVT_ROW_H;
        is_sel = (idx == g_evt_sel);
        is_hov = (idx == g_evt_hover);
        if (is_sel) {
            grad_h(dc, EVT_LX + 1, ry, EVT_LW - 2, EVT_ROW_H, RGB(92, 67, 32), RGB(42, 32, 18));
            fill_box(dc, EVT_LX + 1, ry, 3, EVT_ROW_H, RGB(240, 200, 110));
        } else if (is_hov) {
            fill_a(dc, EVT_LX + 1, ry, EVT_LW - 2, EVT_ROW_H, RGB(72, 98, 140), 48);
        }
        if (r > 0) fill_box(dc, EVT_LX + 12, ry, EVT_LW - 24, 1, RGB(34, 30, 25));
        evt_dot(dc, EVT_LX + 17, ry + EVT_ROW_H / 2, 4, evt_state_col(row->state));
        text(dc, EVT_LX + 28, ry, EVT_LW - 28 - 66, EVT_ROW_H, row->name,
             is_sel ? RGB(255, 236, 180) : (row->state == 0 ? RGB(172, 166, 156) : RGB(228, 220, 204)),
             g_f_pk_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
        text(dc, EVT_LX + EVT_LW - 66, ry, 54, EVT_ROW_H, evt_state_str(row->state), evt_state_col(row->state),
             g_f_pk_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    }
    RestoreDC(dc, saved);
    evt_scrollbar(dc, EVT_LX + EVT_LW - 11, ly0, lh, g_evt_n, EVT_ROWS, g_evt_top);

    /* 右侧：活动简介 */
    fill_a(dc, EVT_RX, EVT_RY, EVT_RW, EVT_RH, RGB(8, 10, 16), 160);
    stroke_box(dc, EVT_RX, EVT_RY, EVT_RW - 1, EVT_RH - 1, RGB(92, 74, 46));
    if (g_evt_n <= 0) {
        const char *m1 = "活动列表加载失败";
        const char *m2 = "请确认服务端 WebGM 正在运行，然后点击右下角「刷新」重试";
        text(dc, EVT_RX, EVT_RY + 180, EVT_RW, 32, m1, RGB(240, 196, 120), g_f_pk_h2, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        text(dc, EVT_RX, EVT_RY + 222, EVT_RW, 22, m2, RGB(168, 154, 130), g_f_pk_small, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    } else {
        int dx, dy, dw, dh, th = 0;
        const char *desc;
        HGDIOBJ of;
        RECT cr, dr;
        COLORREF sc;
        const char *stnote;
        sel = g_evt_sel;
        if (sel < 0 || sel >= g_evt_n) sel = 0;
        it = &g_evt[sel];
        text(dc, EVT_RX + 22, EVT_RY + 14, EVT_RW - 128, 30, it->name, RGB(255, 224, 150), g_f_pk_h2,
             DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
        {
            char idb[40];
            _snprintf(idb, sizeof(idb), "编号 #%d", it->id);
            idb[sizeof(idb) - 1] = 0;
            text(dc, EVT_RX + EVT_RW - 116, EVT_RY + 18, 96, 22, idb, RGB(140, 130, 114), g_f_pk_small,
                 DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
        }
        sc = evt_state_col(it->state);
        fill_a(dc, EVT_RX + 22, EVT_RY + 52, 84, 22, sc, 46);
        stroke_box(dc, EVT_RX + 22, EVT_RY + 52, 83, 21, sc);
        evt_dot(dc, EVT_RX + 36, EVT_RY + 63, 4, sc);
        text(dc, EVT_RX + 46, EVT_RY + 52, 56, 21, evt_state_str(it->state), sc, g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        stnote = it->state == 2 ? "该活动当前正在进行中" : (it->state == 1 ? "GM 已开启该活动，当前不在生效时段" : "GM 暂未开启该活动");
        text(dc, EVT_RX + 116, EVT_RY + 52, EVT_RW - 140, 22, stnote, RGB(168, 154, 130), g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        fill_box(dc, EVT_RX + 22, EVT_RY + 86, EVT_RW - 44, 1, RGB(84, 67, 43));
        text(dc, EVT_RX + 22, EVT_RY + 94, 200, 22, "活动内容", RGB(224, 186, 110), g_f_pk_title, DT_LEFT | DT_VCENTER | DT_SINGLELINE);

        dx = EVT_RX + 22;
        dy = EVT_RY + 122;
        dw = EVT_RW - 48;
        dh = EVT_RH - 122 - 16;
        desc = it->desc[0] ? it->desc : "（该活动暂无详细说明）";
        of = SelectObject(dc, g_f_pk_body);
        SetBkMode(dc, TRANSPARENT);
        cr.left = 0; cr.top = 0; cr.right = dw; cr.bottom = 0;
        DrawTextA(dc, desc, -1, &cr, DT_CALCRECT | DT_WORDBREAK | DT_NOPREFIX);
        th = cr.bottom - cr.top;
        SelectObject(dc, of);
        g_evt_dmax = th > dh ? th - dh : 0;
        if (g_evt_dscroll > g_evt_dmax) g_evt_dscroll = g_evt_dmax;
        if (g_evt_dscroll < 0) g_evt_dscroll = 0;
        saved = SaveDC(dc);
        IntersectClipRect(dc, dx, dy, dx + dw, dy + dh);
        of = SelectObject(dc, g_f_pk_body);
        SetBkMode(dc, TRANSPARENT);
        SetTextColor(dc, RGB(226, 220, 206));
        dr.left = dx; dr.top = dy - g_evt_dscroll; dr.right = dx + dw; dr.bottom = dr.top + th + 80;
        DrawTextA(dc, desc, -1, &dr, DT_WORDBREAK | DT_NOPREFIX);
        SelectObject(dc, of);
        RestoreDC(dc, saved);
        if (g_evt_dmax > 0)
            evt_scrollbar(dc, EVT_RX + EVT_RW - 13, dy, dh, dh + g_evt_dmax, dh, g_evt_dscroll);
        if (g_evt_err == 2)
            text(dc, dx, dy + dh - 16, dw, 16, "刷新失败，当前显示上次加载的数据", RGB(240, 170, 120), g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    }

    /* 底部提示与按钮 */
    text(dc, 18, EVT_FOOT_Y, 560, 28, "滚轮 / ↑↓ 选择活动  ·  ESC 或点右上角 X 关闭", RGB(146, 134, 114), g_f_pk_small,
         DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    evt_button(dc, EVT_BTN_REFRESH_X, EVT_FOOT_Y, EVT_BTN_W, EVT_BTN_H, "刷新", g_evt_hover_btn == 1);
    evt_button(dc, EVT_BTN_CLOSE_X, EVT_FOOT_Y, EVT_BTN_W, EVT_BTN_H, "关闭", (g_evt_hover_btn == 2 || g_evt_hover_btn == 3));
}

/* s261b：把活动插图作为右侧整块大背景（16:9 裁切铺满，再压暗做氛围底图） */
static void evt_draw_art_cover(HDC dc, int idx, int x, int y, int w, int h)
{
    HBITMAP bm = evt_art_get(idx);
    if (bm) {
        HDC mem = CreateCompatibleDC(dc);
        HGDIOBJ ob = SelectObject(mem, bm);
        int sw = 800, sh = 450;
        int cw = sh * w / h, ch = sw * h / w;
        int sx, sy, os;
        if (cw > sw) cw = sw;
        if (ch > sh) ch = sh;
        sx = (sw - cw) / 2; sy = (sh - ch) / 2;
        os = SetStretchBltMode(dc, HALFTONE);
        SetBrushOrgEx(dc, 0, 0, NULL);
        StretchBlt(dc, x, y, w, h, mem, sx, sy, cw, ch, SRCCOPY);
        SetStretchBltMode(dc, os);
        SelectObject(mem, ob);
        DeleteDC(mem);
    } else {
        grad_v(dc, x, y, w, h, RGB(48, 34, 22), RGB(10, 8, 8));
    }
    fill_a(dc, x, y, w, h, RGB(8, 6, 5), 138);
    fill_a(dc, x, y + h - 250, w, 250, RGB(6, 5, 5), 90);
}

static void evt_draw_art(HDC dc, int idx, int ax, int ay, COLORREF accent)
{
    HBITMAP bm = evt_art_get(idx);
    int aw = EVT_ART_W, ah = EVT_ART_H;
    fill_a(dc, ax + 5, ay + 6, aw, ah, RGB(0, 0, 0), 150);
    fill_box(dc, ax - 5, ay - 5, aw + 10, ah + 10, RGB(24, 18, 12));
    stroke_box(dc, ax - 5, ay - 5, aw + 9, ah + 9, RGB(182, 142, 78));
    stroke_box(dc, ax - 3, ay - 3, aw + 5, ah + 5, RGB(94, 72, 42));
    evt_corners(dc, ax - 5, ay - 5, aw + 9, ah + 9, accent);
    if (bm) {
        HDC mem = CreateCompatibleDC(dc);
        HGDIOBJ ob = SelectObject(mem, bm);
        int os = SetStretchBltMode(dc, HALFTONE);
        SetBrushOrgEx(dc, 0, 0, NULL);
        StretchBlt(dc, ax, ay, aw, ah, mem, 0, 0, 800, 450, SRCCOPY);
        SetStretchBltMode(dc, os);
        SelectObject(mem, ob);
        DeleteDC(mem);
    } else {
        grad_v(dc, ax, ay, aw, ah, RGB(56, 40, 24), RGB(20, 15, 12));
        evt_diamond(dc, ax + aw / 2, ay + ah / 2 - 8, 18, RGB(126, 94, 50));
        text(dc, ax, ay + ah / 2 + 16, aw, 20, "活动插图", RGB(180, 150, 100), g_f_pk_small, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    }
    fill_a(dc, ax, ay + ah - 22, aw, 22, RGB(0, 0, 0), 120);
    evt_diamond(dc, ax + 11, ay + ah - 11, 3, accent);
    text(dc, ax + 19, ay + ah - 21, 140, 20, "活动图鉴", RGB(238, 218, 176), g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
}

/* s261：60 版本活动图鉴 —— 左侧列表 + 右侧金色流光标题 / 活动插图 / 玩家简介 / 详细规则 */
static void evt_paint_s261_legacy(HDC dc)
{
    int r, ly0, lh, saved, sel, now;
    EvtItem *it;
    ensure_peak_fonts();
    if (!g_f_pk_body) {
        ensure_fonts();
        g_f_pk_body = g_f_body; g_f_pk_small = g_f_small; g_f_pk_h2 = g_f_h2;
        g_f_pk_title = g_f_h2; g_f_pk_awk = g_f_title;
    }
    now = (int)GetTickCount();
    if (!g_f_evt_hero) g_f_evt_hero = mkfont(30, 0, g_pk_font_res > 0 ? "ACT8宋体" : "宋体");

    /* 暖黑金 60 版本底 */
    grad_v(dc, 0, 0, EVT_W, EVT_H, RGB(32, 24, 17), RGB(9, 8, 8));
    stroke_box(dc, 0, 0, EVT_W - 1, EVT_H - 1, RGB(196, 156, 88));
    stroke_box(dc, 2, 2, EVT_W - 5, EVT_H - 5, RGB(76, 58, 36));
    evt_corners(dc, 6, 6, EVT_W - 12, EVT_H - 12, RGB(150, 116, 62));

    /* 标题栏 */
    grad_h(dc, 1, 1, EVT_W - 2, EVT_TITLE_H - 1, RGB(64, 48, 27), RGB(22, 18, 13));
    fill_box(dc, 1, EVT_TITLE_H, EVT_W - 2, 1, RGB(168, 130, 70));
    draw_emblem(dc, 16, 11, 24);
    evt_gold_text(NULL, dc, 50, 1, 270, 28, "GM 活动一览", g_f_pk_awk,
                  DT_LEFT | DT_VCENTER | DT_SINGLELINE, (DWORD)now, 0, 0);
    text(dc, 52, 30, 660, 15, "阿拉德 60 版本 · 活动图鉴 · 点击左侧活动名称查看简介与插图", RGB(186, 168, 140), g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    {
        char sum[128];
        if (g_evt_n > 0) _snprintf(sum, sizeof(sum), "共 %d 项活动  ·  进行中 %d 项", g_evt_total > 0 ? g_evt_total : g_evt_n, evt_live_active());
        else lstrcpyA(sum, "暂无活动数据");
        sum[sizeof(sum) - 1] = 0;
        evt_diamond(dc, EVT_W - 356, 23, 3, RGB(200, 164, 96));
        text(dc, EVT_W - 344, 12, 280, 24, sum, RGB(216, 200, 170), g_f_pk_body, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    }
    {
        int hotx = g_evt_hover_btn == 3;
        HPEN pen;
        HGDIOBJ op;
        fill_a(dc, EVT_CLOSE_X, EVT_CLOSE_Y, EVT_CLOSE_W, EVT_CLOSE_W, hotx ? RGB(170, 66, 48) : RGB(58, 45, 32), hotx ? 190 : 120);
        stroke_box(dc, EVT_CLOSE_X, EVT_CLOSE_Y, EVT_CLOSE_W - 1, EVT_CLOSE_W - 1, hotx ? RGB(255, 200, 170) : RGB(150, 120, 76));
        pen = CreatePen(PS_SOLID, 2, hotx ? RGB(255, 236, 214) : RGB(222, 194, 146));
        op = SelectObject(dc, pen);
        MoveToEx(dc, EVT_CLOSE_X + 7, EVT_CLOSE_Y + 7, NULL);
        LineTo(dc, EVT_CLOSE_X + EVT_CLOSE_W - 7, EVT_CLOSE_Y + EVT_CLOSE_W - 7);
        MoveToEx(dc, EVT_CLOSE_X + EVT_CLOSE_W - 7, EVT_CLOSE_Y + 7, NULL);
        LineTo(dc, EVT_CLOSE_X + 7, EVT_CLOSE_Y + EVT_CLOSE_W - 7);
        SelectObject(dc, op);
        DeleteObject(pen);
    }

    /* 左侧：活动列表 */
    fill_a(dc, EVT_LX, EVT_LY, EVT_LW, EVT_RH, RGB(10, 9, 8), 205);
    stroke_box(dc, EVT_LX, EVT_LY, EVT_LW - 1, EVT_RH - 1, RGB(102, 80, 48));
    evt_corners(dc, EVT_LX + 4, EVT_LY + 4, EVT_LW - 9, EVT_RH - 9, RGB(92, 72, 42));
    grad_h(dc, EVT_LX + 1, EVT_LY + 1, EVT_LW - 2, EVT_LHDR - 1, RGB(62, 46, 27), RGB(28, 22, 16));
    fill_box(dc, EVT_LX + 1, EVT_LY + EVT_LHDR, EVT_LW - 2, 1, RGB(124, 98, 56));
    evt_diamond(dc, EVT_LX + 19, EVT_LY + EVT_LHDR / 2, 4, RGB(228, 190, 112));
    text(dc, EVT_LX + 29, EVT_LY, 160, EVT_LHDR, "活动列表", RGB(244, 210, 132), g_f_pk_title, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, EVT_LX + EVT_LW - 150, EVT_LY, 136, EVT_LHDR, "进行中优先", RGB(154, 140, 118), g_f_pk_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    ly0 = evt_row_y0();
    lh = EVT_ROWS * EVT_ROW_H;
    saved = SaveDC(dc);
    IntersectClipRect(dc, EVT_LX + 1, ly0, EVT_LX + EVT_LW - 1, ly0 + lh);
    for (r = 0; r < EVT_ROWS; r++) {
        int idx = g_evt_top + r, ry, is_sel, is_hov;
        EvtItem *row;
        if (idx >= g_evt_n) break;
        row = &g_evt[idx];
        ry = ly0 + r * EVT_ROW_H;
        is_sel = (idx == g_evt_sel);
        is_hov = (idx == g_evt_hover);
        if (is_sel) {
            grad_h(dc, EVT_LX + 2, ry, EVT_LW - 4, EVT_ROW_H - 1, RGB(112, 78, 32), RGB(44, 32, 17));
            fill_box(dc, EVT_LX + 2, ry, 3, EVT_ROW_H - 1, RGB(248, 210, 118));
            fill_box(dc, EVT_LX + 2, ry, EVT_LW - 4, 1, RGB(196, 154, 86));
            fill_box(dc, EVT_LX + 2, ry + EVT_ROW_H - 2, EVT_LW - 4, 1, RGB(92, 68, 36));
        } else if (is_hov) {
            fill_a(dc, EVT_LX + 2, ry, EVT_LW - 4, EVT_ROW_H - 1, RGB(110, 142, 190), 28);
        } else if (r & 1) {
            fill_a(dc, EVT_LX + 2, ry, EVT_LW - 4, EVT_ROW_H - 1, RGB(255, 236, 200), 5);
        }
        if (r > 0) fill_box(dc, EVT_LX + 12, ry, EVT_LW - 24, 1, RGB(38, 32, 25));
        evt_dot(dc, EVT_LX + 18, ry + EVT_ROW_H / 2, 4, evt_state_col(row->state));
        {
            int nw = EVT_LW - 30 - 128;
            char idb[24];
            _snprintf(idb, sizeof(idb), "#%d", row->id);
            idb[sizeof(idb) - 1] = 0;
            if (is_sel) {
                evt_gold_text(&g_evt_gc_row, dc, EVT_LX + 30, ry, nw, EVT_ROW_H, row->name, g_f_pk_body,
                              DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS, (DWORD)now, 0, 0);
            } else {
                text(dc, EVT_LX + 30, ry, nw, EVT_ROW_H, row->name,
                     row->state == 0 ? RGB(172, 166, 156) : RGB(226, 210, 178),
                     g_f_pk_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
            }
            text(dc, EVT_LX + EVT_LW - 118, ry, 44, EVT_ROW_H, idb, is_sel ? RGB(226, 190, 118) : RGB(118, 98, 68),
                 g_f_pk_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
        }
        text(dc, EVT_LX + EVT_LW - 66, ry, 54, EVT_ROW_H, evt_state_str(row->state), evt_state_col(row->state),
             g_f_pk_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    }
    RestoreDC(dc, saved);
    evt_scrollbar(dc, EVT_LX + EVT_LW - 11, ly0, lh, g_evt_n, EVT_ROWS, g_evt_top);

    /* 右侧：60 版本活动图鉴（整块大背景用活动插图铺底 + 四套主题配色 + 大字流光标题） */
    sel = g_evt_sel;
    if (g_evt_n > 0 && (sel < 0 || sel >= g_evt_n)) sel = 0;
    it = g_evt_n > 0 ? &g_evt[sel] : NULL;
    if (it) {
        int hidx = evt_art_index(it->id);
        int htheme = evt_theme_of(it->id);
        COLORREF hct, hcm, hcb, hch, hcs;
        evt_theme_colors(htheme, &hct, &hcm, &hcb, &hch, &hcs);
        evt_draw_art_cover(dc, hidx, EVT_RX, EVT_RY, EVT_RW, EVT_RH);
        fill_a(dc, EVT_RX, EVT_RY, EVT_RW, EVT_RH, RGB(8, 6, 5), 74);
        stroke_box(dc, EVT_RX, EVT_RY, EVT_RW - 1, EVT_RH - 1, RGB(118, 94, 56));
        evt_corners(dc, EVT_RX + 4, EVT_RY + 4, EVT_RW - 9, EVT_RH - 9, hcm);
        grad_h(dc, EVT_RX + 1, EVT_RY + 1, EVT_RW - 2, 2, hcm, RGB(34, 26, 16));
    } else {
        fill_a(dc, EVT_RX, EVT_RY, EVT_RW, EVT_RH, RGB(12, 10, 9), 215);
        stroke_box(dc, EVT_RX, EVT_RY, EVT_RW - 1, EVT_RH - 1, RGB(102, 80, 48));
        evt_corners(dc, EVT_RX + 4, EVT_RY + 4, EVT_RW - 9, EVT_RH - 9, RGB(92, 72, 42));
    }
    if (g_evt_n <= 0) {
        evt_diamond(dc, EVT_RX + EVT_RW / 2, EVT_RY + 170, 18, RGB(120, 92, 50));
        text(dc, EVT_RX, EVT_RY + 196, EVT_RW, 32, "活动列表加载失败", RGB(240, 200, 132), g_f_pk_h2, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        text(dc, EVT_RX, EVT_RY + 236, EVT_RW, 22, "请确认服务端 WebGM 正在运行，然后点击右下角「刷新」重试", RGB(176, 160, 136), g_f_pk_small, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    } else {
        int tx, tw, ty, th, badge_y, by, bh, bx, bx2, by2, bw2, bh2;
        int dx, dy, dw, dh, dth = 0, hidx, htheme;
        const char *desc, *summ, *stnote;
        COLORREF sc, hct, hcm, hcb, hch, hcs, accent;
        HGDIOBJ of;
        RECT cr, dr;
        HFONT hf_title;
        SIZE tsz;
        hidx = evt_art_index(it->id);
        htheme = evt_theme_of(it->id);
        evt_theme_colors(htheme, &hct, &hcm, &hcb, &hch, &hcs);
        accent = hcm;

        tx = EVT_RX + 20;
        tw = EVT_ART_X - 16 - tx;
        ty = EVT_RY + 6;
        th = 52;
        badge_y = EVT_RY + 62;
        by = EVT_RY + 90;
        bh = 112;
        /* 活动名：按长度自适应 30px / 24px / 18px，避免长名挤压 */
        hf_title = g_f_evt_hero;
        if (hf_title) {
            HDC tdc = GetDC(NULL);
            HGDIOBJ of0 = SelectObject(tdc, hf_title);
            GetTextExtentPoint32A(tdc, it->name, lstrlenA(it->name), &tsz);
            SelectObject(tdc, of0);
            ReleaseDC(NULL, tdc);
            if (tsz.cx > tw - 8) hf_title = g_f_pk_awk;
            if (hf_title == g_f_pk_awk) {
                tdc = GetDC(NULL);
                of0 = SelectObject(tdc, hf_title);
                GetTextExtentPoint32A(tdc, it->name, lstrlenA(it->name), &tsz);
                SelectObject(tdc, of0);
                ReleaseDC(NULL, tdc);
                if (tsz.cx > tw - 8) hf_title = g_f_pk_h2;
            }
        }
        if (!hf_title) hf_title = g_f_pk_awk;
        evt_gold_text(&g_evt_gc_title, dc, tx, ty, tw, th, it->name, hf_title,
                      DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS, (DWORD)now, 1, htheme);

        /* 主题分类标签 + 状态徽章 + 编号 */
        {
            const char *tt = evt_theme_tag(htheme);
            SIZE tg;
            int tagw, sx0;
            HDC tdc = GetDC(NULL);
            HGDIOBJ of0 = SelectObject(tdc, g_f_pk_small);
            GetTextExtentPoint32A(tdc, tt, lstrlenA(tt), &tg);
            SelectObject(tdc, of0);
            ReleaseDC(NULL, tdc);
            tagw = tg.cx + 18;
            fill_a(dc, tx, badge_y, tagw, 22, accent, 42);
            stroke_box(dc, tx, badge_y, tagw - 1, 21, accent);
            evt_diamond(dc, tx + 9, badge_y + 11, 3, accent);
            text(dc, tx + 16, badge_y, tagw - 16, 22, tt, accent, g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
            sx0 = tx + tagw + 8;
            sc = evt_state_col(it->state);
            fill_a(dc, sx0, badge_y, 64, 22, sc, 40);
            stroke_box(dc, sx0, badge_y, 63, 21, sc);
            evt_dot(dc, sx0 + 11, badge_y + 11, 4, sc);
            text(dc, sx0 + 19, badge_y, 42, 21, evt_state_str(it->state), sc, g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
            stnote = it->state == 2 ? "正在生效中" : (it->state == 1 ? "不在生效时段" : "尚未开启");
            text(dc, sx0 + 70, badge_y, 108, 22, stnote, RGB(190, 174, 148), g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        }
        {
            char idb[40];
            _snprintf(idb, sizeof(idb), "编号 #%d", it->id);
            idb[sizeof(idb) - 1] = 0;
            text(dc, tx + tw - 92, badge_y, 92, 22, idb, RGB(182, 160, 120), g_f_pk_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
        }
        /* 活动简介框：主题色描边 + 引号装饰 */
        bx = tx;
        fill_a(dc, bx, by, tw, bh, RGB(6, 5, 6), 170);
        fill_box(dc, bx, by, 3, bh, accent);
        stroke_box(dc, bx, by, tw - 1, bh - 1, evt_lerp_col(RGB(70, 56, 38), accent, 260));
        evt_corners(dc, bx + 4, by + 4, tw - 9, bh - 9, accent);
        text(dc, bx + 12, by + 4, 80, 16, "活动简介", accent, g_f_pk_small, DT_LEFT | DT_TOP | DT_SINGLELINE);
        text(dc, bx + tw - 46, by + 1, 32, 22, "“", evt_lerp_col(accent, RGB(255, 255, 255), 300), g_f_pk_h2, DT_RIGHT | DT_TOP | DT_SINGLELINE);
        summ = it->summary[0] ? it->summary : "该活动暂无简介，请查看下方活动详情。";
        saved = SaveDC(dc);
        IntersectClipRect(dc, bx + 1, by + 20, bx + tw - 1, by + bh - 1);
        text(dc, bx + 12, by + 20, tw - 24, bh - 22, summ, it->summary[0] ? RGB(246, 238, 222) : RGB(160, 146, 124),
             g_f_pk_body, DT_LEFT | DT_TOP | DT_WORDBREAK);
        RestoreDC(dc, saved);

        /* 活动插图（16:9 主题金框） */
        evt_draw_art(dc, hidx, EVT_ART_X, EVT_ART_Y, accent);

        /* 活动详情 */
        fill_box(dc, EVT_RX + 20, EVT_RY + 210, EVT_RW - 40, 1, evt_lerp_col(RGB(92, 72, 44), accent, 300));
        evt_diamond(dc, EVT_RX + 26, EVT_RY + 223, 4, accent);
        text(dc, EVT_RX + 36, EVT_RY + 212, 200, 22, "活动详情", accent, g_f_pk_title, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        text(dc, EVT_RX + EVT_RW - 300, EVT_RY + 212, 280, 22, "当前生效规则与数值", RGB(172, 158, 134), g_f_pk_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
        bx2 = EVT_RX + 16;
        by2 = EVT_RY + 238;
        bw2 = EVT_RW - 32;
        bh2 = EVT_RH - 238 - 14;
        fill_a(dc, bx2, by2, bw2, bh2, RGB(6, 5, 6), 170);
        stroke_box(dc, bx2, by2, bw2 - 1, bh2 - 1, evt_lerp_col(RGB(70, 56, 36), accent, 220));
        evt_corners(dc, bx2 + 4, by2 + 4, bw2 - 9, bh2 - 9, evt_lerp_col(accent, RGB(30, 22, 14), 360));
        dx = bx2 + 14;
        dy = by2 + 12;
        dw = bw2 - 28 - 16;
        dh = bh2 - 24;
        desc = it->desc[0] ? it->desc : "（该活动暂无详细说明）";
        of = SelectObject(dc, g_f_pk_title);
        SetBkMode(dc, TRANSPARENT);
        cr.left = 0; cr.top = 0; cr.right = dw; cr.bottom = 0;
        DrawTextA(dc, desc, -1, &cr, DT_CALCRECT | DT_WORDBREAK | DT_NOPREFIX);
        dth = cr.bottom - cr.top;
        SelectObject(dc, of);
        g_evt_dmax = dth > dh ? dth - dh : 0;
        if (g_evt_dscroll > g_evt_dmax) g_evt_dscroll = g_evt_dmax;
        if (g_evt_dscroll < 0) g_evt_dscroll = 0;
        saved = SaveDC(dc);
        IntersectClipRect(dc, dx, dy, dx + dw, dy + dh);
        of = SelectObject(dc, g_f_pk_title);
        SetBkMode(dc, TRANSPARENT);
        SetTextColor(dc, RGB(236, 230, 216));
        dr.left = dx; dr.top = dy - g_evt_dscroll; dr.right = dx + dw; dr.bottom = dr.top + dth + 120;
        DrawTextA(dc, desc, -1, &dr, DT_WORDBREAK | DT_NOPREFIX);
        SelectObject(dc, of);
        RestoreDC(dc, saved);
        if (g_evt_dmax > 0)
            evt_scrollbar(dc, bx2 + bw2 - 13, dy, dh, dh + g_evt_dmax, dh, g_evt_dscroll);
        if (g_evt_err == 2) {
            fill_a(dc, dx, dy + dh - 20, 290, 20, RGB(20, 10, 6), 190);
            text(dc, dx + 4, dy + dh - 20, 280, 20, "刷新失败，当前显示上次加载的数据", RGB(240, 170, 120), g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        }
    }

    /* 底部提示与按钮 */
    fill_box(dc, 16, EVT_FOOT_Y - 7, EVT_W - 32, 1, RGB(64, 50, 32));
    text(dc, 18, EVT_FOOT_Y, 760, 28, "滚轮 / ↑↓ 选择活动  ·  点击左侧名称查看简介与插图  ·  ESC 或右上角 X 关闭",
         RGB(150, 138, 116), g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    evt_button(dc, EVT_BTN_REFRESH_X, EVT_FOOT_Y, EVT_BTN_W, EVT_BTN_H, "刷新", g_evt_hover_btn == 1);
    evt_button(dc, EVT_BTN_CLOSE_X, EVT_FOOT_Y, EVT_BTN_W, EVT_BTN_H, "关闭", (g_evt_hover_btn == 2 || g_evt_hover_btn == 3));
}

/* ================= s280：ACT8GM 灵树活动图鉴（绘制） ================= */
#define EVT_PI 3.14159265358979323846

static void evt_glow_ellipse(HDC dc, int cx, int cy, int rx, int ry, COLORREF col, BYTE alpha)
{
    HRGN rgn;
    int sd;
    if (rx <= 0 || ry <= 0) return;
    rgn = CreateEllipticRgn(cx - rx, cy - ry, cx + rx + 1, cy + ry + 1);
    if (!rgn) return;
    sd = SaveDC(dc);
    SelectClipRgn(dc, rgn);
    fill_a(dc, cx - rx, cy - ry, rx * 2 + 1, ry * 2 + 1, col, alpha);
    RestoreDC(dc, sd);
    DeleteObject(rgn);
}

static void evt_rr_fill(HDC dc, int x, int y, int w, int h, int r, COLORREF fill, COLORREF border)
{
    HBRUSH br = CreateSolidBrush(fill);
    HPEN pn = CreatePen(PS_SOLID, 1, border);
    HGDIOBJ ob = SelectObject(dc, br);
    HGDIOBJ op = SelectObject(dc, pn);
    RoundRect(dc, x, y, x + w, y + h, r, r);
    SelectObject(dc, ob);
    SelectObject(dc, op);
    DeleteObject(br);
    DeleteObject(pn);
}

static void evt_circle_img(HDC dc, HBITMAP bm, int cx, int cy, int r)
{
    int sd = SaveDC(dc);
    HRGN rgn = CreateEllipticRgn(cx - r, cy - r, cx + r + 1, cy + r + 1);
    if (rgn) SelectClipRgn(dc, rgn);
    if (bm) {
        HDC mem = CreateCompatibleDC(dc);
        HGDIOBJ ob = SelectObject(mem, bm);
        int os = SetStretchBltMode(dc, HALFTONE);
        SetBrushOrgEx(dc, 0, 0, NULL);
        StretchBlt(dc, cx - r, cy - r, r * 2, r * 2, mem, 0, 0, 512, 512, SRCCOPY);
        SetStretchBltMode(dc, os);
        SelectObject(mem, ob);
        DeleteDC(mem);
    } else {
        evt_dot(dc, cx, cy, r, RGB(28, 34, 54));
        evt_diamond(dc, cx, cy, 12, RGB(110, 92, 56));
    }
    /* 下缘暗角，让圆章更有体积感 */
    fill_a(dc, cx - r, cy + r - r / 3, r * 2, r / 3, RGB(2, 4, 10), 86);
    RestoreDC(dc, sd);
    if (rgn) DeleteObject(rgn);
}

static void evt_node_counts(int idx, int *act, int *tot)
{
    int i, a = 0, t = 0;
    for (i = 0; i < g_evt_n; i++) {
        if (evt_module_of(g_evt[i].id) == idx) {
            t++;
            if (evt_live_state(&g_evt[i]) == 2) a++;
        }
    }
    *act = a;
    *tot = t;
}

static void evt_progress_ring(HDC dc, int cx, int cy, int r, int act, int tot, COLORREF col)
{
    HPEN pn, op;
    HGDIOBJ ob;
    pn = CreatePen(PS_SOLID, 2, RGB(38, 46, 68));
    op = (HPEN)SelectObject(dc, pn);
    ob = SelectObject(dc, GetStockObject(NULL_BRUSH));
    Ellipse(dc, cx - r, cy - r, cx + r, cy + r);
    SelectObject(dc, ob);
    SelectObject(dc, op);
    DeleteObject(pn);
    if (tot <= 0 || act <= 0) return;
    pn = CreatePen(PS_SOLID, 2, col);
    op = (HPEN)SelectObject(dc, pn);
    ob = SelectObject(dc, GetStockObject(NULL_BRUSH));
    if (act >= tot) {
        Ellipse(dc, cx - r, cy - r, cx + r, cy + r);
    } else {
        double ang = -EVT_PI / 2.0 + 2.0 * EVT_PI * act / tot;
        int xe = cx + (int)(cos(ang) * r + 0.5);
        int ye = cy + (int)(sin(ang) * r + 0.5);
        SetArcDirection(dc, AD_CLOCKWISE);
        Arc(dc, cx - r, cy - r, cx + r, cy + r, cx, cy - r, xe, ye);
        SetArcDirection(dc, AD_COUNTERCLOCKWISE);
    }
    SelectObject(dc, ob);
    SelectObject(dc, op);
    DeleteObject(pn);
}

static void evt_tree_node(HDC dc, int idx, int now, int hover)
{
    const EvtModMeta *m = &g_evt_mods[idx];
    int cx = m->cx, cy = m->cy, r = EVT_NODE_R;
    int act = 0, tot = 0, k;
    char badge[40];
    (void)now;
    evt_node_counts(idx, &act, &tot);
    if (hover) evt_glow_ellipse(dc, cx, cy, r + 30, r + 30, m->col, 96);
    evt_dot(dc, cx, cy, r + 8, evt_lerp_col(RGB(8, 12, 26), m->col, 180));
    evt_dot(dc, cx, cy, r + 4, evt_lerp_col(RGB(10, 14, 30), m->col, 380));
    evt_dot(dc, cx, cy, r + 1, RGB(12, 16, 30));
    evt_dot(dc, cx, cy, r - 1, hover ? evt_lerp_col(m->col, RGB(255, 255, 255), 160) : m->col);
    evt_dot(dc, cx, cy, r - 4, RGB(8, 11, 24));
    evt_circle_img(dc, evt_mod_art_get(idx), cx, cy, r - 6);
    /* 外圈星轨小点 */
    for (k = 0; k < 10; k++) {
        double ang = k * EVT_PI * 2.0 / 10.0 + (now / 2600.0);
        int sx = cx + (int)(cos(ang) * (r + 9));
        int sy = cy + (int)(sin(ang) * (r + 9));
        evt_dot(dc, sx, sy, (k % 3 == 0) ? 2 : 1, evt_lerp_col(m->col, RGB(255, 255, 255), (k % 3 == 0) ? 400 : 160));
    }
    evt_progress_ring(dc, cx, cy, r + 3, act, tot, m->col);
    /* 右上角 x/y 生效徽章 */
    _snprintf(badge, sizeof(badge) - 1, "%d/%d 生效", act, tot);
    badge[sizeof(badge) - 1] = 0;
    evt_rr_fill(dc, cx + 16, cy - 63, 70, 19, 9, RGB(8, 11, 24), m->col);
    text(dc, cx + 16, cy - 63, 70, 18, badge, m->col2, g_f_pk_small, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    /* 圆底铭牌：名称 + 一句话 */
    evt_rr_fill(dc, cx - 62, cy + 28, 124, 46, 10, RGB(8, 11, 24),
                hover ? m->col : evt_lerp_col(RGB(76, 64, 42), m->col, 300));
    if (hover) fill_box(dc, cx - 58, cy + 31, 116, 1, evt_lerp_col(m->col, RGB(255, 255, 255), 250));
    text(dc, cx - 58, cy + 32, 116, 22, m->name, hover ? RGB(255, 247, 216) : RGB(246, 226, 178),
         g_f_pk_title, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    text(dc, cx - 58, cy + 53, 116, 18, m->desc, RGB(174, 168, 154),
         g_f_pk_small, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
}

static void evt_tree_heart(HDC dc, int now, int hover)
{
    int cx = EVT_HEART_X, cy = EVT_HEART_Y, r = EVT_HEART_R, k;
    char sub[40];
    int total = g_evt_total > 0 ? g_evt_total : g_evt_n;
    if (hover) evt_glow_ellipse(dc, cx, cy, r + 34, r + 34, RGB(255, 208, 108), 115);
    evt_glow_ellipse(dc, cx, cy, r + 22, r + 22, RGB(255, 186, 74), 78);
    evt_dot(dc, cx, cy, r + 4, RGB(124, 88, 34));
    for (k = 0; k < r; k++) {
        int t = k * 1000 / (r - 1);
        COLORREF c;
        if (t < 450) c = evt_lerp_col(RGB(150, 106, 44), RGB(232, 184, 92), t * 1000 / 450);
        else c = evt_lerp_col(RGB(232, 184, 92), RGB(255, 245, 206), (t - 450) * 1000 / 550);
        evt_dot(dc, cx, cy, r - k, c);
    }
    {
        HPEN pn = CreatePen(PS_SOLID, 2, RGB(255, 232, 164));
        HGDIOBJ op = (HPEN)SelectObject(dc, pn);
        HGDIOBJ ob = SelectObject(dc, GetStockObject(NULL_BRUSH));
        Ellipse(dc, cx - r + 3, cy - r + 3, cx + r - 3, cy + r - 3);
        SelectObject(dc, ob);
        SelectObject(dc, op);
        DeleteObject(pn);
    }
    /* 环绕星芒 */
    for (k = 0; k < 6; k++) {
        double ang = -EVT_PI / 2.0 + k * EVT_PI / 3.0 + now / 2300.0;
        int sx = cx + (int)(cos(ang) * (r + 15));
        int sy = cy + (int)(sin(ang) * (r + 15));
        evt_sparkle(dc, sx, sy, 5, (DWORD)now, k);
    }
    text(dc, cx - 42, cy - 19, 84, 24, "全部展开", RGB(60, 36, 10), g_f_pk_h2, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    _snprintf(sub, sizeof(sub) - 1, "8 模块 · %d 项", total);
    sub[sizeof(sub) - 1] = 0;
    text(dc, cx - 44, cy + 5, 88, 18, sub, RGB(86, 54, 16), g_f_pk_small, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
}

static void evt_bezier_line(HDC dc, int x0, int y0, int c1x, int c1y, int c2x, int c2y, int x1, int y1, int width, COLORREF col)
{
    POINT p[4];
    HPEN pn = CreatePen(PS_SOLID, width, col);
    HGDIOBJ op = SelectObject(dc, pn);
    p[0].x = x0; p[0].y = y0;
    p[1].x = c1x; p[1].y = c1y;
    p[2].x = c2x; p[2].y = c2y;
    p[3].x = x1; p[3].y = y1;
    PolyBezier(dc, p, 4);
    SelectObject(dc, op);
    DeleteObject(pn);
}

static void evt_cubic_pt(double t, int x0, int y0, int c1x, int c1y, int c2x, int c2y, int x1, int y1, int *ox, int *oy)
{
    double u = 1.0 - t;
    double x = u * u * u * x0 + 3.0 * u * u * t * c1x + 3.0 * u * t * t * c2x + t * t * t * x1;
    double y = u * u * u * y0 + 3.0 * u * u * t * c1y + 3.0 * u * t * t * c2y + t * t * t * y1;
    *ox = (int)x;
    *oy = (int)y;
}

static void evt_tree_grass(HDC dc, int now)
{
    static const COLORREF pal[6] = {
        RGB(92, 214, 160), RGB(62, 180, 128), RGB(44, 150, 106),
        RGB(122, 224, 178), RGB(72, 194, 144), RGB(108, 206, 150)
    };
    unsigned int seed = 0x51a7c3u;
    int i, baseY = EVT_H - 48;
    for (i = 0; i < 104; i++) {
        int x, h, bend, sway;
        POINT pts[3];
        HPEN pn, op;
        HGDIOBJ ob;
        seed = seed * 1664525u + 1013904223u;
        x = 130 + (int)((seed >> 9) % 860);
        seed = seed * 1664525u + 1013904223u;
        h = 8 + (int)((seed >> 10) % 18);
        seed = seed * 1664525u + 1013904223u;
        bend = (int)((seed >> 11) % 13) - 6;
        sway = (int)(sin(now * 0.0016 + i * 0.73) * 1.6);
        pts[0].x = x; pts[0].y = baseY;
        pts[1].x = x + bend / 2 + sway / 2; pts[1].y = baseY - h / 2;
        pts[2].x = x + bend + sway; pts[2].y = baseY - h;
        pn = CreatePen(PS_SOLID, (i % 5 == 0) ? 2 : 1, pal[i % 6]);
        op = (HPEN)SelectObject(dc, pn);
        ob = SelectObject(dc, GetStockObject(NULL_BRUSH));
        Polyline(dc, pts, 3);
        SelectObject(dc, ob);
        SelectObject(dc, op);
        DeleteObject(pn);
        if (i % 6 == 0) evt_dot(dc, pts[2].x, pts[2].y, 1, RGB(190, 246, 224));
    }
}

static void evt_paint_tree_area(HDC dc, int now)
{
    int i, k;
    unsigned int seed = 0x9e3779b9u;
    /* 深空底 + 星云氛围 */
    grad_v(dc, 1, EVT_TITLE_H + 1, EVT_W - 2, EVT_FOOT_Y - EVT_TITLE_H - 8, RGB(13, 18, 42), RGB(5, 8, 19));
    evt_glow_ellipse(dc, 560, 328, 430, 240, RGB(28, 40, 94), 78);
    evt_glow_ellipse(dc, 560, 470, 270, 160, RGB(96, 70, 26), 58);
    evt_glow_ellipse(dc, 244, 276, 200, 148, RGB(28, 54, 94), 36);
    evt_glow_ellipse(dc, 878, 276, 200, 148, RGB(60, 36, 86), 38);
    /* 星点 */
    for (i = 0; i < 116; i++) {
        int sx, sy, tw;
        seed = seed * 1664525u + 1013904223u;
        sx = 12 + (int)((seed >> 9) % (EVT_W - 24));
        seed = seed * 1664525u + 1013904223u;
        sy = EVT_TITLE_H + 8 + (int)((seed >> 9) % 536);
        tw = (int)((now / 170 + i * 37) % 60);
        if (tw > 30) tw = 60 - tw;
        evt_dot(dc, sx, sy, (i % 17 == 0) ? 2 : 1,
                evt_lerp_col(RGB(42, 52, 88), RGB(198, 214, 255), tw * 20));
    }
    /* 树根 / 树干（树心下方） */
    evt_bezier_line(dc, 560, 520, 560, 552, 560, 568, 560, 592, 9, evt_lerp_col(RGB(10, 14, 26), RGB(120, 90, 40), 260));
    evt_bezier_line(dc, 560, 520, 556, 552, 548, 570, 540, 592, 5, RGB(102, 80, 44));
    evt_bezier_line(dc, 560, 520, 560, 552, 560, 572, 560, 592, 3, RGB(198, 158, 92));
    evt_bezier_line(dc, 548, 536, 520, 556, 486, 568, 452, 590, 6, evt_lerp_col(RGB(10, 14, 26), RGB(112, 84, 38), 280));
    evt_bezier_line(dc, 548, 536, 520, 556, 486, 568, 452, 590, 2, RGB(160, 126, 70));
    evt_bezier_line(dc, 572, 536, 600, 556, 634, 568, 668, 590, 6, evt_lerp_col(RGB(10, 14, 26), RGB(112, 84, 38), 280));
    evt_bezier_line(dc, 572, 536, 600, 556, 634, 568, 668, 590, 2, RGB(160, 126, 70));
    evt_bezier_line(dc, 554, 542, 538, 566, 522, 578, 505, 593, 3, RGB(120, 94, 52));
    evt_bezier_line(dc, 566, 542, 582, 566, 598, 578, 615, 593, 3, RGB(120, 94, 52));
    /* 7 条枝脉 + 流光 */
    for (i = 0; i < EVT_MODN; i++) {
        const EvtModMeta *m = &g_evt_mods[i];
        int sx = EVT_HEART_X, sy = 432;
        double vx = sx - m->cx, vy = sy - m->cy;
        double len = sqrt(vx * vx + vy * vy);
        int ex, ey, c1x, c1y, c2x, c2y;
        POINT p[4];
        double t, fx, fy;
        int ox, oy;
        if (len < 1.0) len = 1.0;
        ex = m->cx + (int)(vx / len * (EVT_NODE_R + 7));
        ey = m->cy + (int)(vy / len * (EVT_NODE_R + 7));
        c1x = sx; c1y = sy - (sy - ey) * 58 / 100;
        c2x = ex; c2y = ey + (sy - ey) * 42 / 100;
        p[0].x = sx; p[0].y = sy; p[1].x = c1x; p[1].y = c1y;
        p[2].x = c2x; p[2].y = c2y; p[3].x = ex; p[3].y = ey;
        {
            HPEN pn;
            HGDIOBJ op;
            pn = CreatePen(PS_SOLID, 8, evt_lerp_col(RGB(8, 12, 26), m->col, 240));
            op = (HPEN)SelectObject(dc, pn); PolyBezier(dc, p, 4); SelectObject(dc, op); DeleteObject(pn);
            pn = CreatePen(PS_SOLID, 4, RGB(72, 60, 38));
            op = (HPEN)SelectObject(dc, pn); PolyBezier(dc, p, 4); SelectObject(dc, op); DeleteObject(pn);
            pn = CreatePen(PS_SOLID, 1, evt_lerp_col(RGB(128, 102, 54), m->col, 620));
            op = (HPEN)SelectObject(dc, pn); PolyBezier(dc, p, 4); SelectObject(dc, op); DeleteObject(pn);
        }
        evt_dot(dc, ex, ey, 4, evt_lerp_col(m->col, RGB(255, 255, 255), 200));
        t = fmod(now * 0.00024 + i * 0.137, 1.0);
        evt_cubic_pt(t, sx, sy, c1x, c1y, c2x, c2y, ex, ey, &ox, &oy);
        evt_dot(dc, ox, oy, 4, evt_lerp_col(RGB(10, 14, 28), m->col, 520));
        evt_dot(dc, ox, oy, 2, evt_lerp_col(m->col, RGB(255, 255, 255), 380));
    }
    /* 树心光晕 + 圆章（悬停的放最后） */
    evt_glow_ellipse(dc, EVT_HEART_X, EVT_HEART_Y, 112, 92, RGB(255, 206, 106), 78);
    for (i = 0; i < EVT_MODN; i++) if (i != g_evt_hover_node) evt_tree_node(dc, i, now, 0);
    if (g_evt_hover_node >= 0 && g_evt_hover_node < EVT_MODN)
        evt_tree_node(dc, g_evt_hover_node, now, 1);
    evt_tree_heart(dc, now, g_evt_hover_heart);
    /* 草地（盖住树根底端） */
    evt_tree_grass(dc, now);
    (void)k;
}

static void evt_draw_art_box(HDC dc, int idx, int ax, int ay, int aw, int ah, COLORREF accent)
{
    HBITMAP bm = evt_art_get(idx);
    fill_a(dc, ax + 4, ay + 5, aw, ah, RGB(0, 0, 0), 140);
    fill_box(dc, ax - 4, ay - 4, aw + 8, ah + 8, RGB(12, 16, 28));
    stroke_box(dc, ax - 4, ay - 4, aw + 7, ah + 7, accent);
    stroke_box(dc, ax - 2, ay - 2, aw + 3, ah + 3, RGB(74, 64, 44));
    evt_corners(dc, ax - 4, ay - 4, aw + 7, ah + 7, accent);
    if (bm) {
        HDC mem = CreateCompatibleDC(dc);
        HGDIOBJ ob = SelectObject(mem, bm);
        int os = SetStretchBltMode(dc, HALFTONE);
        SetBrushOrgEx(dc, 0, 0, NULL);
        StretchBlt(dc, ax, ay, aw, ah, mem, 0, 0, 800, 450, SRCCOPY);
        SetStretchBltMode(dc, os);
        SelectObject(mem, ob);
        DeleteDC(mem);
    } else {
        grad_v(dc, ax, ay, aw, ah, RGB(46, 38, 30), RGB(16, 16, 26));
        evt_diamond(dc, ax + aw / 2, ay + ah / 2 - 6, 14, evt_lerp_col(accent, RGB(30, 30, 40), 360));
        text(dc, ax, ay + ah / 2 + 14, aw, 18, "活动插图", RGB(188, 172, 142), g_f_pk_small, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    }
    fill_a(dc, ax, ay + ah - 20, aw, 20, RGB(0, 0, 0), 120);
    evt_diamond(dc, ax + 10, ay + ah - 10, 3, accent);
    text(dc, ax + 18, ay + ah - 20, 130, 20, "活动图鉴", RGB(238, 224, 192), g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
}

static void evt_paint_sheet_area(HDC dc, int now)
{
    int i, r, ly0, lh, saved;
    int px = EVT_SHEET_X, py = EVT_SHEET_Y, pw = EVT_SHEET_W, ph = EVT_SHEET_H;
    const EvtModMeta *catm = g_evt_cat >= 0 ? &g_evt_mods[g_evt_cat] : NULL;
    COLORREF maincol = catm ? catm->col : RGB(240, 196, 108);
    int theme = 0;

    /* 覆盖在灵树上的深色遮罩 + 面板 */
    fill_a(dc, 1, EVT_TITLE_H + 1, EVT_W - 2, EVT_FOOT_Y - EVT_TITLE_H - 8, RGB(2, 4, 10), 188);
    grad_v(dc, px, py, pw, ph, RGB(14, 19, 40), RGB(6, 9, 20));
    stroke_box(dc, px, py, pw - 1, ph - 1, RGB(176, 138, 76));
    stroke_box(dc, px + 2, py + 2, pw - 5, ph - 5, RGB(64, 56, 44));
    evt_corners(dc, px + 5, py + 5, pw - 11, ph - 11, RGB(154, 122, 70));
    /* 面板头：圆章 + 标题 + 描述（与标题同行右侧，避免压到页签）+ 进度 + 返回 */
    if (catm) {
        evt_dot(dc, px + 30, py + 24, 18, evt_lerp_col(RGB(8, 12, 26), maincol, 300));
        evt_circle_img(dc, evt_mod_art_get(g_evt_cat), px + 30, py + 24, 14);
        evt_progress_ring(dc, px + 30, py + 24, 19, 0, 1, maincol);
        theme = g_evt_cat == 0 ? 0 : (g_evt_cat == 1 ? 1 : (g_evt_cat == 2 ? 2 : (g_evt_cat == 3 ? 3 : 0)));
        evt_gold_text(NULL, dc, px + 56, py + 4, 200, 30, catm->name, g_f_pk_awk,
                      DT_LEFT | DT_VCENTER | DT_SINGLELINE, (DWORD)now, 1, theme);
        text(dc, px + 204, py + 9, 380, 22, catm->desc, RGB(184, 176, 158), g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    } else {
        evt_dot(dc, px + 30, py + 24, 18, RGB(120, 90, 40));
        evt_dot(dc, px + 30, py + 24, 15, RGB(232, 184, 92));
        evt_diamond(dc, px + 30, py + 24, 7, RGB(70, 42, 12));
        evt_gold_text(NULL, dc, px + 56, py + 4, 200, 30, "全部活动", g_f_pk_awk,
                      DT_LEFT | DT_VCENTER | DT_SINGLELINE, (DWORD)now, 1, 0);
        text(dc, px + 204, py + 9, 400, 22, "8 个模块全部活动汇总 · 点击页签切换板块", RGB(184, 176, 158), g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    }
    {
        char sb[64];
        if (catm) {
            int act = 0, tot = 0;
            evt_node_counts(g_evt_cat, &act, &tot);
            _snprintf(sb, sizeof(sb) - 1, "%d/%d 生效  ·  共 %d 项", act, tot, tot);
        } else {
            int total = g_evt_total > 0 ? g_evt_total : g_evt_n;
            _snprintf(sb, sizeof(sb) - 1, "共 %d 项活动  ·  进行中 %d 项", total, evt_live_active());
        }
        sb[sizeof(sb) - 1] = 0;
        text(dc, px + pw - 360, py + 9, 214, 24, sb, RGB(214, 202, 176), g_f_pk_body, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    }
    evt_button(dc, EVT_BACK_X, EVT_BACK_Y, EVT_BACK_W, EVT_BACK_H, "返回灵树", g_evt_hover_back);

    /* 页签：全部 + 8 模块 */
    for (i = 0; i < EVT_MODN + 1; i++) {
        int tx = EVT_TAB_X0 + i * (EVT_TAB_W + EVT_TAB_GAP);
        int actflag = (i == 0 && g_evt_cat < 0) || (i > 0 && g_evt_cat == i - 1);
        int hovflag = (g_evt_hover_tab == i);
        COLORREF tc = i == 0 ? RGB(240, 196, 108) : g_evt_mods[i - 1].col;
        COLORREF fillc = actflag ? evt_lerp_col(RGB(12, 16, 30), tc, 300) : RGB(10, 14, 28);
        char label[64];
        if (i == 0) {
            int total = g_evt_total > 0 ? g_evt_total : g_evt_n;
            _snprintf(label, sizeof(label) - 1, "全部 %d", total);
        } else {
            int act = 0, tot = 0;
            evt_node_counts(i - 1, &act, &tot);
            _snprintf(label, sizeof(label) - 1, "%s %d", g_evt_mods[i - 1].name, tot);
        }
        label[sizeof(label) - 1] = 0;
        evt_rr_fill(dc, tx, EVT_TAB_Y, EVT_TAB_W, EVT_TAB_H, 8, fillc,
                    actflag ? tc : (hovflag ? evt_lerp_col(RGB(58, 52, 44), tc, 420) : RGB(58, 52, 46)));
        if (actflag) fill_box(dc, tx + 8, EVT_TAB_Y + EVT_TAB_H - 3, EVT_TAB_W - 16, 2, tc);
        text(dc, tx, EVT_TAB_Y, EVT_TAB_W, EVT_TAB_H - 1, label,
             actflag ? RGB(255, 244, 214) : (hovflag ? tc : RGB(186, 178, 160)),
             g_f_pk_small, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    }

    /* 左侧活动列表 */
    fill_a(dc, EVT_LIST_X, EVT_LIST_Y, EVT_LIST_W, EVT_LIST_H, RGB(7, 9, 20), 218);
    stroke_box(dc, EVT_LIST_X, EVT_LIST_Y, EVT_LIST_W - 1, EVT_LIST_H - 1, RGB(94, 78, 52));
    evt_corners(dc, EVT_LIST_X + 4, EVT_LIST_Y + 4, EVT_LIST_W - 9, EVT_LIST_H - 9, RGB(92, 74, 46));
    grad_h(dc, EVT_LIST_X + 1, EVT_LIST_Y + 1, EVT_LIST_W - 2, EVT_LIST_HDR - 1, RGB(46, 40, 34), RGB(24, 22, 24));
    fill_box(dc, EVT_LIST_X + 1, EVT_LIST_Y + EVT_LIST_HDR, EVT_LIST_W - 2, 1, RGB(118, 96, 58));
    evt_diamond(dc, EVT_LIST_X + 17, EVT_LIST_Y + EVT_LIST_HDR / 2, 4, maincol);
    text(dc, EVT_LIST_X + 27, EVT_LIST_Y, 150, EVT_LIST_HDR, "活动列表", RGB(244, 214, 144), g_f_pk_title, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    {
        char nbuf[40];
        _snprintf(nbuf, sizeof(nbuf) - 1, "共 %d 项", g_evt_nfilt);
        nbuf[sizeof(nbuf) - 1] = 0;
        text(dc, EVT_LIST_X + EVT_LIST_W - 104, EVT_LIST_Y, 90, EVT_LIST_HDR, nbuf, RGB(158, 148, 130), g_f_pk_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    }
    ly0 = EVT_LIST_Y + EVT_LIST_HDR + 1;
    lh = EVT_SROWS * EVT_SROW_H;
    saved = SaveDC(dc);
    IntersectClipRect(dc, EVT_LIST_X + 1, ly0, EVT_LIST_X + EVT_LIST_W - 1, ly0 + lh);
    for (r = 0; r < EVT_SROWS; r++) {
        int fpos = g_evt_top + r, ry, is_sel, is_hov, rst, gdr;
        EvtItem *row;
        if (fpos >= g_evt_nfilt) break;
        row = &g_evt[g_evt_filt[fpos]];
        rst = evt_live_state(row);   /* s304：隐藏副本条目状态随 grim_low 实时变化 */
        gdr = evt_grim_dungeon_of(row->id);
        ry = ly0 + r * EVT_SROW_H;
        is_sel = (fpos == g_evt_fsel);
        is_hov = (fpos == g_evt_hover);
        if (is_sel) {
            grad_h(dc, EVT_LIST_X + 2, ry, EVT_LIST_W - 4, EVT_SROW_H - 1, evt_lerp_col(RGB(34, 30, 24), maincol, 310), RGB(24, 22, 20));
            fill_box(dc, EVT_LIST_X + 2, ry, 3, EVT_SROW_H - 1, maincol);
            fill_box(dc, EVT_LIST_X + 2, ry, EVT_LIST_W - 4, 1, evt_lerp_col(RGB(70, 58, 40), maincol, 240));
        } else if (is_hov) {
            fill_a(dc, EVT_LIST_X + 2, ry, EVT_LIST_W - 4, EVT_SROW_H - 1, maincol, 42);
        } else if (r & 1) {
            fill_a(dc, EVT_LIST_X + 2, ry, EVT_LIST_W - 4, EVT_SROW_H - 1, RGB(255, 236, 200), 5);
        }
        if (r > 0) fill_box(dc, EVT_LIST_X + 10, ry, EVT_LIST_W - 20, 1, RGB(32, 30, 28));
        evt_dot(dc, EVT_LIST_X + 15, ry + EVT_SROW_H / 2, 4, evt_state_col(rst));
        {
            char idb[24];
            if (gdr > 0) _snprintf(idb, sizeof(idb) - 1, "副%d", gdr);
            else _snprintf(idb, sizeof(idb) - 1, "#%d", row->id);
            idb[sizeof(idb) - 1] = 0;
            text(dc, EVT_LIST_X + 24, ry, 38, EVT_SROW_H, idb,
                 is_sel ? evt_lerp_col(maincol, RGB(255, 255, 255), 180) : RGB(126, 110, 84),
                 g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        }
        text(dc, EVT_LIST_X + 62, ry, EVT_LIST_W - 62 - 62, EVT_SROW_H, row->name,
             is_sel ? RGB(255, 242, 202) : (rst == 0 ? RGB(166, 162, 154) : RGB(226, 216, 198)),
             g_f_pk_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
        text(dc, EVT_LIST_X + EVT_LIST_W - 62, ry, 46, EVT_SROW_H, evt_state_str(rst), evt_state_col(rst),
             g_f_pk_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    }
    RestoreDC(dc, saved);
    evt_scrollbar(dc, EVT_LIST_X + EVT_LIST_W - 10, ly0, lh, g_evt_nfilt, EVT_SROWS, g_evt_top);

    /* 右侧：活动详情 */
    fill_a(dc, EVT_DET_X, EVT_DET_Y, EVT_DET_W, EVT_DET_H, RGB(6, 8, 19), 224);
    stroke_box(dc, EVT_DET_X, EVT_DET_Y, EVT_DET_W - 1, EVT_DET_H - 1, RGB(104, 86, 56));
    evt_corners(dc, EVT_DET_X + 4, EVT_DET_Y + 4, EVT_DET_W - 9, EVT_DET_H - 9, maincol);
    if (g_evt_nfilt <= 0 || g_evt_sel < 0 || g_evt_sel >= g_evt_n) {
        const char *m1 = g_evt_n <= 0 ? "活动列表加载失败" : "该板块暂无活动";
        const char *m2 = g_evt_n <= 0 ? "请确认服务端 WebGM 正在运行，然后点击右下角「刷新」重试" : "请切换其他页签查看";
        evt_diamond(dc, EVT_DET_X + EVT_DET_W / 2, EVT_DET_Y + 174, 18, RGB(120, 92, 50));
        text(dc, EVT_DET_X, EVT_DET_Y + 200, EVT_DET_W, 32, m1, RGB(240, 200, 132), g_f_pk_h2, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        text(dc, EVT_DET_X, EVT_DET_Y + 240, EVT_DET_W, 22, m2, RGB(176, 160, 136), g_f_pk_small, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    } else {
        EvtItem *it = &g_evt[g_evt_sel];
        int dx0 = EVT_DET_X + 16, ax = EVT_DET_X + EVT_DET_W - 16 - 216, ay = EVT_DET_Y + 72;
        int tw = ax - 14 - dx0;
        int dx, dy, dw, dh, dth = 0, hidx, htheme;
        int mi = evt_module_of(it->id);
        int gd = evt_grim_dungeon_of(it->id);     /* s304：隐藏副本条目（101/102/103），否则 0 */
        int lst = evt_live_state(it);             /* s304：state 实时（隐藏副本随 grim_low） */
        int note_on = g_evt_note[0] && (int)((DWORD)now - g_evt_note_until) < 0;
        COLORREF accent = mi >= 0 ? g_evt_mods[mi].col : maincol;
        COLORREF sc = evt_state_col(lst);
        const char *desc, *summ, *stnote, *ctag = gd > 0 ? "隐藏副本" : (mi >= 0 ? g_evt_mods[mi].name : "活动");
        char idb[40];
        HGDIOBJ of;
        HFONT hf_title;
        RECT cr, dr;
        SIZE tsz;
        hidx = evt_art_index(it->id);
        htheme = evt_theme_of(it->id);
        evt_glow_ellipse(dc, dx0 + tw / 2, EVT_DET_Y + 24, 190, 50, accent, 28);

        hf_title = g_f_pk_awk;
        {
            HDC tdc = GetDC(NULL);
            HGDIOBJ of0 = SelectObject(tdc, hf_title);
            GetTextExtentPoint32A(tdc, it->name, lstrlenA(it->name), &tsz);
            SelectObject(tdc, of0);
            ReleaseDC(NULL, tdc);
            if (tsz.cx > tw - 4) hf_title = g_f_pk_h2;
        }
        evt_gold_text(NULL, dc, dx0, EVT_DET_Y + 8, tw, 34, it->name, hf_title,
                      DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS, (DWORD)now, 1, htheme);
        /* 分类 + 状态 + 编号 */
        {
            SIZE tg;
            int tagw, sx0;
            HDC tdc = GetDC(NULL);
            HGDIOBJ of0 = SelectObject(tdc, g_f_pk_small);
            GetTextExtentPoint32A(tdc, ctag, lstrlenA(ctag), &tg);
            SelectObject(tdc, of0);
            ReleaseDC(NULL, tdc);
            tagw = tg.cx + 18;
            fill_a(dc, dx0, EVT_DET_Y + 46, tagw, 22, accent, 42);
            stroke_box(dc, dx0, EVT_DET_Y + 46, tagw - 1, 21, accent);
            evt_diamond(dc, dx0 + 9, EVT_DET_Y + 57, 3, accent);
            text(dc, dx0 + 16, EVT_DET_Y + 46, tagw - 16, 22, ctag, evt_lerp_col(accent, RGB(255, 255, 255), 120), g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
            sx0 = dx0 + tagw + 8;
            fill_a(dc, sx0, EVT_DET_Y + 46, 64, 22, sc, 40);
            stroke_box(dc, sx0, EVT_DET_Y + 46, 63, 21, sc);
            evt_dot(dc, sx0 + 11, EVT_DET_Y + 57, 4, sc);
            text(dc, sx0 + 19, EVT_DET_Y + 46, 42, 21, evt_state_str(lst), sc, g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
            stnote = lst == 2 ? "正在生效中" : (lst == 1 ? "不在生效时段" : "尚未开启");
            text(dc, sx0 + 68, EVT_DET_Y + 46, 104, 22, stnote, RGB(190, 176, 152), g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
            if (gd > 0) _snprintf(idb, sizeof(idb) - 1, "副本 %d", gd);
            else _snprintf(idb, sizeof(idb) - 1, "编号 #%d", it->id);
            idb[sizeof(idb) - 1] = 0;
            text(dc, dx0 + tw - 90, EVT_DET_Y + 46, 90, 22, idb, RGB(182, 164, 132), g_f_pk_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
        }
        /* 简介框（与插图同高） */
        fill_a(dc, dx0, ay, tw, 121, RGB(6, 8, 18), 190);
        fill_box(dc, dx0, ay, 3, 121, accent);
        stroke_box(dc, dx0, ay, tw - 1, 120, evt_lerp_col(RGB(72, 62, 44), accent, 260));
        evt_corners(dc, dx0 + 4, ay + 4, tw - 9, 113, accent);
        text(dc, dx0 + 12, ay + 4, 100, 16, "活动简介", accent, g_f_pk_small, DT_LEFT | DT_TOP | DT_SINGLELINE);
        text(dc, dx0 + tw - 40, ay + 1, 28, 22, "“", evt_lerp_col(accent, RGB(255, 255, 255), 300), g_f_pk_title, DT_RIGHT | DT_TOP | DT_SINGLELINE);
        summ = it->summary[0] ? it->summary : "该活动暂无简介，请查看下方活动详情。";
        saved = SaveDC(dc);
        IntersectClipRect(dc, dx0 + 1, ay + 21, dx0 + tw - 1, ay + 120);
        text(dc, dx0 + 12, ay + 22, tw - 24, 96, summ, it->summary[0] ? RGB(246, 240, 228) : RGB(160, 150, 132),
             g_f_pk_body, DT_LEFT | DT_TOP | DT_WORDBREAK | DT_END_ELLIPSIS);
        RestoreDC(dc, saved);
        /* 活动插图 */
        evt_draw_art_box(dc, hidx, ax, ay, 216, 121, accent);
        /* 活动详情 */
        fill_box(dc, dx0, EVT_DET_Y + 202, EVT_DET_W - 32, 1, evt_lerp_col(RGB(92, 78, 54), accent, 280));
        evt_diamond(dc, dx0 + 6, EVT_DET_Y + 214, 4, accent);
        text(dc, dx0 + 16, EVT_DET_Y + 203, 200, 22, "活动详情", evt_lerp_col(accent, RGB(255, 255, 255), 100), g_f_pk_title, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        if (gd > 0) {
            /* s304：隐藏副本条目的右侧提示 —— MOD 实时状态 / 操作反馈；s310：按各自 MOD 开关显示 */
            char rb[128];
            const char *rr;
            int gmidx = evt_grim_mod_idx(gd);
            COLORREF rcol = RGB(174, 162, 142);
            _snprintf(rb, sizeof(rb) - 1, "MOD 开关 %s：%s", g_mod_keys[gmidx],
                      g_mod_on[gmidx] ? "开启（可进入）" : "关闭（入口收回）");
            rb[sizeof(rb) - 1] = 0;
            if (note_on) { rr = g_evt_note; rcol = RGB(255, 204, 128); }
            else if (g_mod_on[gmidx]) { rr = rb; rcol = RGB(128, 226, 150); }
            else { rr = rb; rcol = RGB(255, 150, 104); }
            text(dc, EVT_DET_X + EVT_DET_W - 392, EVT_DET_Y + 203, 360, 22, rr, rcol, g_f_pk_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
        } else {
            text(dc, dx0 + tw - 96, EVT_DET_Y + 203, 310, 22, "当前生效规则与数值", RGB(174, 162, 142), g_f_pk_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
        }
        dx = dx0;
        dy = EVT_DET_Y + 229;
        dw = EVT_DET_W - 32 - 18;
        dh = EVT_DET_H - 229 - 12;
        fill_a(dc, dx, dy, dw + 16, dh, RGB(5, 7, 17), 190);
        stroke_box(dc, dx, dy, dw + 15, dh - 1, evt_lerp_col(RGB(70, 60, 44), accent, 200));
        evt_corners(dc, dx + 4, dy + 4, dw + 8, dh - 9, evt_lerp_col(accent, RGB(30, 24, 18), 360));
        dx += 12; dy += 10; dw -= 22; dh -= 18;
        {
            /* s304：隐藏副本条目在详情区底部留出「进入副本」按钮与难度选择的位置（不滚动） */
            int vh = gd > 0 ? (EVT_GRIM_DIFF_Y - 10 - dy) : dh;
            desc = it->desc[0] ? it->desc : "（该活动暂无详细说明）";
            of = SelectObject(dc, g_f_pk_body);
            SetBkMode(dc, TRANSPARENT);
            cr.left = 0; cr.top = 0; cr.right = dw; cr.bottom = 0;
            DrawTextA(dc, desc, -1, &cr, DT_CALCRECT | DT_WORDBREAK | DT_NOPREFIX);
            dth = cr.bottom - cr.top;
            SelectObject(dc, of);
            g_evt_dmax = gd > 0 ? 0 : (dth > vh ? dth - vh : 0);
            if (g_evt_dscroll > g_evt_dmax) g_evt_dscroll = g_evt_dmax;
            if (g_evt_dscroll < 0) g_evt_dscroll = 0;
            saved = SaveDC(dc);
            IntersectClipRect(dc, dx, dy, dx + dw, dy + vh);
            of = SelectObject(dc, g_f_pk_body);
            SetBkMode(dc, TRANSPARENT);
            SetTextColor(dc, RGB(234, 228, 214));
            dr.left = dx; dr.top = dy - g_evt_dscroll; dr.right = dx + dw; dr.bottom = dr.top + dth + 100;
            DrawTextA(dc, desc, -1, &dr, DT_WORDBREAK | DT_NOPREFIX);
            SelectObject(dc, of);
            RestoreDC(dc, saved);
            if (g_evt_dmax > 0)
                evt_scrollbar(dc, dx + dw + 5, dy, dh, dh + g_evt_dmax, dh, g_evt_dscroll);
        }
        if (gd > 0) {
            /* s305：难度选择（普通/冒险/勇士/王者）—— 点胶囊切换 g_grim_diff，进图时随 difficulty 下发；s310：按各自 MOD 开关判断可用 */
            int di, don = g_mod_on[evt_grim_mod_idx(gd)];
            text(dc, EVT_GRIM_DIFF_X0 - 48, EVT_GRIM_DIFF_Y, 40, EVT_GRIM_DIFF_H, "难度",
                 RGB(190, 174, 146), g_f_pk_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
            for (di = 0; di < EVT_GRIM_DIFF_N; di++) {
                int bx = EVT_GRIM_DIFF_X0 + di * (EVT_GRIM_DIFF_W + EVT_GRIM_DIFF_GAP);
                int sel = (di == g_grim_diff), hov = (di == g_evt_hover_diff) && don;
                COLORREF fc, bc, tc;
                if (sel) {
                    fc = don ? RGB(118, 82, 34) : RGB(64, 56, 48);
                    bc = don ? RGB(246, 208, 128) : RGB(120, 108, 92);
                    tc = don ? RGB(255, 246, 218) : RGB(178, 166, 150);
                } else if (!don) {
                    fc = RGB(28, 26, 28); bc = RGB(82, 74, 64); tc = RGB(140, 132, 122);
                } else {
                    fc = hov ? RGB(62, 52, 40) : RGB(24, 24, 32);
                    bc = hov ? RGB(214, 176, 106) : RGB(104, 90, 66);
                    tc = hov ? RGB(244, 230, 198) : RGB(198, 186, 164);
                }
                evt_rr_fill(dc, bx, EVT_GRIM_DIFF_Y, EVT_GRIM_DIFF_W, EVT_GRIM_DIFF_H, 12, fc, bc);
                if (sel && don) fill_box(dc, bx + 12, EVT_GRIM_DIFF_Y + EVT_GRIM_DIFF_H - 4, EVT_GRIM_DIFF_W - 24, 2, RGB(246, 208, 128));
                text(dc, bx, EVT_GRIM_DIFF_Y, EVT_GRIM_DIFF_W, EVT_GRIM_DIFF_H, g_grim_diff_names[di], tc,
                     g_f_pk_body, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
            }
            /* s304：隐藏副本「进入副本」按钮（MOD grim_low 关闭时置灰，点击只提示不发送） */
            if (don) {
                evt_button(dc, EVT_GRIM_BTN_X, EVT_GRIM_BTN_Y, EVT_GRIM_BTN_W, EVT_GRIM_BTN_H,
                           "进入副本", g_evt_hover_grim);
            } else {
                grad_h(dc, EVT_GRIM_BTN_X, EVT_GRIM_BTN_Y, EVT_GRIM_BTN_W, EVT_GRIM_BTN_H, RGB(46, 40, 36), RGB(30, 26, 24));
                stroke_box(dc, EVT_GRIM_BTN_X, EVT_GRIM_BTN_Y, EVT_GRIM_BTN_W - 1, EVT_GRIM_BTN_H - 1, RGB(98, 86, 72));
                text(dc, EVT_GRIM_BTN_X, EVT_GRIM_BTN_Y, EVT_GRIM_BTN_W, EVT_GRIM_BTN_H, "MOD 未开启 · 入口已收回",
                     RGB(172, 160, 144), g_f_pk_body, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
            }
        }
        if (g_evt_err == 2) {
            fill_a(dc, dx, dy + dh - 18, 260, 18, RGB(20, 12, 8), 190);
            text(dc, dx + 4, dy + dh - 18, 250, 18, "刷新失败，当前显示上次加载的数据", RGB(240, 170, 120), g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        }
    }
}

static void evt_draw_chrome(HDC dc, int now)
{
    int hotx;
    HPEN pen;
    HGDIOBJ op;
    char sum[128];
    /* 深空底（面板外框内） */
    grad_v(dc, 0, 0, EVT_W, EVT_H, RGB(12, 16, 34), RGB(5, 7, 16));
    stroke_box(dc, 0, 0, EVT_W - 1, EVT_H - 1, RGB(196, 156, 88));
    stroke_box(dc, 2, 2, EVT_W - 5, EVT_H - 5, RGB(76, 62, 42));
    evt_corners(dc, 6, 6, EVT_W - 12, EVT_H - 12, RGB(150, 118, 66));
    /* 标题栏 */
    grad_h(dc, 1, 1, EVT_W - 2, EVT_TITLE_H - 1, RGB(34, 30, 36), RGB(12, 13, 22));
    fill_box(dc, 1, EVT_TITLE_H, EVT_W - 2, 1, RGB(168, 130, 70));
    draw_emblem(dc, 16, 11, 24);
    evt_gold_text(NULL, dc, 50, 1, 270, 28, "GM 活动一览", g_f_pk_awk,
                  DT_LEFT | DT_VCENTER | DT_SINGLELINE, (DWORD)now, 0, 0);
    {
        char sub[128];
        int total = g_evt_total > 0 ? g_evt_total : g_evt_n;
        if (g_evt_n > 0) _snprintf(sub, sizeof(sub) - 1, "阿拉德 60 版本 · 活动图鉴 · 8 模块 · %d 项活动", total);
        else lstrcpyA(sub, "阿拉德 60 版本 · 活动图鉴 · 8 模块 · 54 项活动");
        sub[sizeof(sub) - 1] = 0;
        text(dc, 52, 30, 660, 15, sub, RGB(186, 170, 146), g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    }
    if (g_evt_n > 0) _snprintf(sum, sizeof(sum) - 1, "共 %d 项活动  ·  进行中 %d 项", g_evt_total > 0 ? g_evt_total : g_evt_n, evt_live_active());
    else lstrcpyA(sum, "暂无活动数据");
    sum[sizeof(sum) - 1] = 0;
    evt_diamond(dc, EVT_W - 356, 23, 3, RGB(200, 164, 96));
    text(dc, EVT_W - 344, 12, 280, 24, sum, RGB(216, 202, 176), g_f_pk_body, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    /* 右上角关闭 */
    hotx = g_evt_hover_btn == 3;
    fill_a(dc, EVT_CLOSE_X, EVT_CLOSE_Y, EVT_CLOSE_W, EVT_CLOSE_W, hotx ? RGB(170, 66, 48) : RGB(42, 36, 34), hotx ? 190 : 130);
    stroke_box(dc, EVT_CLOSE_X, EVT_CLOSE_Y, EVT_CLOSE_W - 1, EVT_CLOSE_W - 1, hotx ? RGB(255, 200, 170) : RGB(150, 120, 76));
    pen = CreatePen(PS_SOLID, 2, hotx ? RGB(255, 236, 214) : RGB(222, 194, 146));
    op = SelectObject(dc, pen);
    MoveToEx(dc, EVT_CLOSE_X + 7, EVT_CLOSE_Y + 7, NULL);
    LineTo(dc, EVT_CLOSE_X + EVT_CLOSE_W - 7, EVT_CLOSE_Y + EVT_CLOSE_W - 7);
    MoveToEx(dc, EVT_CLOSE_X + EVT_CLOSE_W - 7, EVT_CLOSE_Y + 7, NULL);
    LineTo(dc, EVT_CLOSE_X + 7, EVT_CLOSE_Y + EVT_CLOSE_W - 7);
    SelectObject(dc, op);
    DeleteObject(pen);
    /* 底部提示与按钮 */
    fill_box(dc, 16, EVT_FOOT_Y - 7, EVT_W - 32, 1, RGB(64, 52, 36));
    if (g_evt_view == EVT_VIEW_TREE)
        text(dc, 18, EVT_FOOT_Y, 780, 28, "点击模块圆章进入板块明细  ·  点击树心查看全部活动  ·  ESC 或右上角 X 关闭",
             RGB(160, 148, 128), g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    else
        text(dc, 18, EVT_FOOT_Y, 780, 28, "滚轮 / ↑↓ 选择活动  ·  ←→ 切换页签  ·  点击详情上下翻页  ·  ESC 返回灵树",
             RGB(160, 148, 128), g_f_pk_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    evt_button(dc, EVT_BTN_REFRESH_X, EVT_FOOT_Y, EVT_BTN_W, EVT_BTN_H, "刷新", g_evt_hover_btn == 1);
    evt_button(dc, EVT_BTN_CLOSE_X, EVT_FOOT_Y, EVT_BTN_W, EVT_BTN_H, "关闭", (g_evt_hover_btn == 2 || g_evt_hover_btn == 3));
}

/* s280 新绘制入口：灵树总览 / 板块明细 */
static void evt_paint(HDC dc)
{
    int now;
    ensure_peak_fonts();
    if (!g_f_pk_body) {
        ensure_fonts();
        g_f_pk_body = g_f_body; g_f_pk_small = g_f_small; g_f_pk_h2 = g_f_h2;
        g_f_pk_title = g_f_h2; g_f_pk_awk = g_f_title;
    }
    now = (int)GetTickCount();
    evt_draw_chrome(dc, now);
    if (g_evt_view == EVT_VIEW_SHEET) {
        evt_paint_tree_area(dc, now);
        evt_paint_sheet_area(dc, now);
    } else {
        evt_paint_tree_area(dc, now);
    }
}

static void open_activity_panel(void)
{
    RECT gr;
    int sw, sh, x, y;
    if (!g_hwnd_evt) return;
    g_evt_view = EVT_VIEW_TREE;
    g_evt_cat = -1;
    g_evt_hover_node = -1;
    g_evt_hover_heart = 0;
    g_evt_hover_tab = -1;
    g_evt_hover_back = 0;
    g_evt_hover_grim = 0;
    g_evt_hover_diff = -1;
    g_evt_note[0] = 0;
    g_evt_close_at = 0;
    evt_refresh();
    sw = GetSystemMetrics(SM_CXSCREEN);
    sh = GetSystemMetrics(SM_CYSCREEN);
    x = (sw - EVT_W) / 2;
    y = (sh - EVT_H) / 2;
    if (g_game_hwnd && IsWindow(g_game_hwnd) && !IsIconic(g_game_hwnd) && GetWindowRect(g_game_hwnd, &gr)) {
        x = (gr.left + gr.right) / 2 - EVT_W / 2;
        y = (gr.top + gr.bottom) / 2 - EVT_H / 2;
    }
    if (x < 0) x = 0;
    if (y < 0) y = 0;
    if (x + EVT_W > sw - 12) x = sw - EVT_W - 12;
    if (y + EVT_H > sh - 12) y = sh - EVT_H - 12;
    if (x < 0) x = 0;
    if (y < 0) y = 0;
    SetWindowPos(g_hwnd_evt, HWND_TOPMOST, x, y, EVT_W, EVT_H, SWP_SHOWWINDOW);
    ShowWindow(g_hwnd_evt, SW_SHOW);
    SetForegroundWindow(g_hwnd_evt);
    SetFocus(g_hwnd_evt);
    InvalidateRect(g_hwnd_evt, NULL, FALSE);
    qlog("evt panel open: n=%d err=%d sel=%d @%d,%d", g_evt_n, g_evt_err, g_evt_sel, x, y);
}

/* s274b：动态识别游戏底部 HUD 的绿色 E 活动图标（不再写死坐标）。
 * 实测（640x480）：底部通知图标行从左向右依次是 邮件（有未读邮件时出现）、技能提示星光、
 * 绿色 E（活动）、橙色笑脸（心情）；有邮件时整行右移约 20px，所以 E 绿底会在 x314..327
 * 与 x294..307 之间变化。固定命中框会在某种状态盖住右侧橙色笑脸（心情）或左侧星光，
 * 因此改为直接扫屏上实际像素：E 的绿底（约 0,170,51），按窗口客户区比例圈定底部条带，
 * 窗口缩放/图标移位都能定位。橙色笑脸保持游戏原生功能，不从活动页接管。 */
static int evt_px_match(const unsigned char *p)
{
    int b = p[0], g = p[1], r = p[2];   /* DIB 32bpp: B,G,R,X */
    return g >= 100 && g >= r + 50 && g >= b + 15 && r <= 120 && b <= 140;
}

/* 返回 1 成功，输出绿色 E 在客户区坐标下的 bbox */
static int evt_hud_scan(HWND g, int *ox0, int *oy0, int *ox1, int *oy1)
{
    RECT rc;
    POINT o;
    int rx0, rx1, ry0, ry1, w, h, x, y;
    HDC sdc = NULL, mdc = NULL;
    HBITMAP bmp = NULL, obm;
    BITMAPINFO bi;
    unsigned char *bits = NULL, *mask = NULL;
    int *q = NULL;
    int best_cnt = 0, bx0 = 0, by0 = 0, bx1 = 0, by1 = 0, ok = 0;
    if (!g || !IsWindow(g) || !GetClientRect(g, &rc)) return 0;
    if (rc.right < 320 || rc.bottom < 240) return 0;
    /* s285b：只扫底部通知图标行所在条带（左 34%..右 58%）。旧版扫到 68%，把右侧技能栏的
     * Lv.7 / Lv.13 绿色等级字也扫进来；鼠标停在 E 上时白色手型光标会遮住 E 绿底（最大连通块
     * 46→31 像素），旧逻辑按「最大绿块」就会选中技能等级字，E 命中失败，点击落回游戏原生
     * 44003 公告（表现为「点 E 只弹 GM 活动一览公告、活动列表打不开」）。 */
    rx0 = rc.right * 34 / 100;
    rx1 = rc.right * 58 / 100;
    ry0 = rc.bottom - rc.bottom * 88 / 480;
    ry1 = rc.bottom - rc.bottom * 32 / 480;
    w = rx1 - rx0;
    h = ry1 - ry0;
    if (w < 60 || h < 20 || w > 400 || h > 140) return 0;
    o.x = 0; o.y = 0;
    ClientToScreen(g, &o);
    sdc = GetDC(NULL);
    if (!sdc) return 0;
    mdc = CreateCompatibleDC(sdc);
    if (!mdc) { ReleaseDC(NULL, sdc); return 0; }
    memset(&bi, 0, sizeof(bi));
    bi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bi.bmiHeader.biWidth = w;
    bi.bmiHeader.biHeight = -h;
    bi.bmiHeader.biPlanes = 1;
    bi.bmiHeader.biBitCount = 32;
    bi.bmiHeader.biCompression = BI_RGB;
    bmp = CreateDIBSection(sdc, &bi, DIB_RGB_COLORS, (void **)&bits, NULL, 0);
    if (!bmp || !bits) goto done;
    obm = (HBITMAP)SelectObject(mdc, bmp);
    if (!BitBlt(mdc, 0, 0, w, h, sdc, o.x + rx0, o.y + ry0, SRCCOPY)) {
        SelectObject(mdc, obm);
        goto done;
    }
    SelectObject(mdc, obm);
    mask = (unsigned char *)malloc((size_t)w * h);
    q = (int *)malloc((size_t)w * h * sizeof(int));
    if (!mask || !q) goto done;
    memset(mask, 0, (size_t)w * h);
    for (y = 0; y < h; y++) {
        for (x = 0; x < w; x++) {
            int head = 0, tail = 0, cnt = 0, m0x, m1x, m0y, m1y, v0;
            if (mask[y * w + x] || !evt_px_match(bits + ((size_t)y * w + x) * 4)) continue;
            v0 = y * w + x;
            q[tail++] = v0;
            mask[v0] = 1;
            m0x = m1x = x;
            m0y = m1y = y;
            while (head < tail) {
                int v = q[head++], vx = v % w, vy = v / w, dx, dy;
                cnt++;
                if (vx < m0x) m0x = vx;
                if (vx > m1x) m1x = vx;
                if (vy < m0y) m0y = vy;
                if (vy > m1y) m1y = vy;
                for (dy = -1; dy <= 1; dy++) {
                    for (dx = -1; dx <= 1; dx++) {
                        int nx = vx + dx, ny = vy + dy, nv;
                        if ((dx == 0 && dy == 0) || nx < 0 || nx >= w || ny < 0 || ny >= h) continue;
                        nv = ny * w + nx;
                        if (mask[nv] || !evt_px_match(bits + (size_t)nv * 4)) continue;
                        mask[nv] = 1;
                        q[tail++] = nv;
                    }
                }
            }
            if (cnt > best_cnt) {
                int cw = m1x - m0x + 1, ch = m1y - m0y + 1;
                /* 只收小块近方形绿块（E 绿底/被手型光标切开后的碎块）；背景树林等大块绿不参与 */
                if (cw >= 4 && ch >= 4 && cw <= 20 && ch <= 20 && cw <= ch * 2 + 2 && ch <= cw * 2 + 2) {
                    best_cnt = cnt;
                    bx0 = m0x; bx1 = m1x; by0 = m0y; by1 = m1y;
                }
            }
        }
    }
    if (best_cnt < 12) goto done;
    /* E 的绿底被深色字母分成 4 小块，最大块是最下面一横；外扩 7px 把整块绿底并回来 */
    {
        int ax0 = bx0 - 7, ax1 = bx1 + 7, ay0 = by0 - 7, ay1 = by1 + 7;
        if (ax0 < 0) ax0 = 0;
        if (ay0 < 0) ay0 = 0;
        if (ax1 >= w) ax1 = w - 1;
        if (ay1 >= h) ay1 = h - 1;
        for (y = ay0; y <= ay1; y++) {
            for (x = ax0; x <= ax1; x++) {
                if (!evt_px_match(bits + ((size_t)y * w + x) * 4)) continue;
                if (x < bx0) bx0 = x;
                if (x > bx1) bx1 = x;
                if (y < by0) by0 = y;
                if (y > by1) by1 = y;
            }
        }
    }
    /* 尺寸校验：E 绿底约 14x13；排除误认的背景/聊天文字 */
    if ((bx1 - bx0 + 1) < 6 || (bx1 - bx0 + 1) > 26) goto done;
    if ((by1 - by0 + 1) < 6 || (by1 - by0 + 1) > 26) goto done;
    if (ox0) *ox0 = rx0 + bx0;
    if (oy0) *oy0 = ry0 + by0;
    if (ox1) *ox1 = rx0 + bx1;
    if (oy1) *oy1 = ry0 + by1;
    ok = 1;
done:
    if (q) free(q);
    if (mask) free(mask);
    if (bmp) DeleteObject(bmp);
    if (mdc) DeleteDC(mdc);
    ReleaseDC(NULL, sdc);
    return ok;
}

static LRESULT CALLBACK EvtProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp)
{
    switch (msg) {
    case WM_ERASEBKGND:
        return 1;
    case WM_PAINT: {
        PAINTSTRUCT ps;
        HDC dc = BeginPaint(hwnd, &ps);
        HDC mem = CreateCompatibleDC(dc);
        HBITMAP bm = CreateCompatibleBitmap(dc, EVT_W, EVT_H);
        HBITMAP ob = (HBITMAP)SelectObject(mem, bm);
        evt_paint(mem);
        BitBlt(dc, 0, 0, EVT_W, EVT_H, mem, 0, 0, SRCCOPY);
        SelectObject(mem, ob);
        DeleteObject(bm);
        DeleteDC(mem);
        EndPaint(hwnd, &ps);
        return 0;
    }
    case WM_MOUSEWHEEL: {
        POINT pt;
        int delta = GET_WHEEL_DELTA_WPARAM(wp);
        int steps = delta / WHEEL_DELTA;
        int ly0 = EVT_LIST_Y + EVT_LIST_HDR + 1, lh = EVT_SROWS * EVT_SROW_H;
        if (!steps) steps = delta > 0 ? 1 : -1;
        pt.x = GET_X_LPARAM(lp); pt.y = GET_Y_LPARAM(lp);
        ScreenToClient(hwnd, &pt);
        if (g_evt_view != EVT_VIEW_SHEET) return 0;
        if (evt_in(pt.x, pt.y, EVT_LIST_X, ly0, EVT_LIST_W, lh)) {
            if (g_evt_nfilt > EVT_SROWS) {
                g_evt_top -= steps * 3;
                evt_clamp_top_f();
                InvalidateRect(hwnd, NULL, FALSE);
            }
            return 0;
        }
        if (evt_in(pt.x, pt.y, EVT_DET_X, EVT_DET_Y, EVT_DET_W, EVT_DET_H)) {
            g_evt_dscroll -= steps * 56;
            if (g_evt_dscroll > g_evt_dmax) g_evt_dscroll = g_evt_dmax;
            if (g_evt_dscroll < 0) g_evt_dscroll = 0;
            InvalidateRect(hwnd, NULL, FALSE);
            return 0;
        }
        return 0;
    }
    case WM_MOUSEMOVE: {
        int x = GET_X_LPARAM(lp), y = GET_Y_LPARAM(lp);
        int hov = -1, hb = 0, hnode = -1, hheart = 0, htab = -1, hback = 0, hgrim = 0, hdiff = -1;
        TRACKMOUSEEVENT tme;
        if (g_evt_view == EVT_VIEW_TREE) {
            hnode = evt_node_at(x, y);
            hheart = evt_heart_at(x, y);
        } else {
            htab = evt_tab_at(x, y);
            if (evt_in(x, y, EVT_BACK_X, EVT_BACK_Y, EVT_BACK_W, EVT_BACK_H)) hback = 1;
            hov = evt_sheet_row_at(x, y);
            /* s304：隐藏副本条目的「进入副本」按钮悬停；s305：难度胶囊悬停 */
            if (evt_grim_sel() > 0 && evt_in(x, y, EVT_GRIM_BTN_X, EVT_GRIM_BTN_Y, EVT_GRIM_BTN_W, EVT_GRIM_BTN_H)) hgrim = 1;
            if (evt_grim_sel() > 0) hdiff = evt_grim_diff_at(x, y);
        }
        if (evt_in(x, y, EVT_CLOSE_X - 2, EVT_CLOSE_Y - 2, EVT_CLOSE_W + 4, EVT_CLOSE_W + 4)) hb = 3;
        else if (evt_in(x, y, EVT_BTN_CLOSE_X, EVT_FOOT_Y, EVT_BTN_W, EVT_BTN_H)) hb = 2;
        else if (evt_in(x, y, EVT_BTN_REFRESH_X, EVT_FOOT_Y, EVT_BTN_W, EVT_BTN_H)) hb = 1;
        if (hov != g_evt_hover || hb != g_evt_hover_btn || hnode != g_evt_hover_node ||
            hheart != g_evt_hover_heart || htab != g_evt_hover_tab || hback != g_evt_hover_back ||
            hgrim != g_evt_hover_grim || hdiff != g_evt_hover_diff) {
            g_evt_hover = hov;
            g_evt_hover_btn = hb;
            g_evt_hover_node = hnode;
            g_evt_hover_heart = hheart;
            g_evt_hover_tab = htab;
            g_evt_hover_back = hback;
            g_evt_hover_grim = hgrim;
            g_evt_hover_diff = hdiff;
            InvalidateRect(hwnd, NULL, FALSE);
        }
        tme.cbSize = sizeof(tme);
        tme.dwFlags = TME_LEAVE;
        tme.hwndTrack = hwnd;
        tme.dwHoverTime = 0;
        TrackMouseEvent(&tme);
        return 0;
    }
    case WM_MOUSELEAVE:
        if (g_evt_hover != -1 || g_evt_hover_btn != 0 || g_evt_hover_node != -1 ||
            g_evt_hover_heart != 0 || g_evt_hover_tab != -1 || g_evt_hover_back != 0 || g_evt_hover_grim != 0 ||
            g_evt_hover_diff != -1) {
            g_evt_hover = -1;
            g_evt_hover_btn = 0;
            g_evt_hover_node = -1;
            g_evt_hover_heart = 0;
            g_evt_hover_tab = -1;
            g_evt_hover_back = 0;
            g_evt_hover_grim = 0;
            g_evt_hover_diff = -1;
            InvalidateRect(hwnd, NULL, FALSE);
        }
        return 0;
    case WM_SETCURSOR:
        if (LOWORD(lp) == HTCLIENT) {
            POINT pt;
            GetCursorPos(&pt);
            ScreenToClient(hwnd, &pt);
            if (evt_hit_clickable(pt.x, pt.y)) {
                SetCursor(LoadCursorA(NULL, IDC_HAND));
                return TRUE;
            }
        }
        return DefWindowProcA(hwnd, msg, wp, lp);
    case WM_NCHITTEST: {
        POINT pt;
        int lx, ly, w = EVT_W, h = EVT_H;
        pt.x = GET_X_LPARAM(lp); pt.y = GET_Y_LPARAM(lp);
        ScreenToClient(hwnd, &pt);
        lx = pt.x; ly = pt.y;
        if (lx >= 0 && lx < w && ly >= 0 && ly < h) {
            if (ly < EVT_TITLE_H) {
                if (lx >= EVT_CLOSE_X - 2 && lx < EVT_CLOSE_X + EVT_CLOSE_W + 2) return HTCLIENT;
                return HTCAPTION;
            }
            return HTCLIENT;
        }
        return HTCLIENT;
    }
    case WM_LBUTTONDOWN: {
        int x = GET_X_LPARAM(lp), y = GET_Y_LPARAM(lp);
        if (evt_in(x, y, EVT_CLOSE_X - 2, EVT_CLOSE_Y - 2, EVT_CLOSE_W + 4, EVT_CLOSE_W + 4) ||
            evt_in(x, y, EVT_BTN_CLOSE_X, EVT_FOOT_Y, EVT_BTN_W, EVT_BTN_H)) {
            evt_close();
            return 0;
        }
        if (evt_in(x, y, EVT_BTN_REFRESH_X, EVT_FOOT_Y, EVT_BTN_W, EVT_BTN_H)) {
            evt_refresh();
            return 0;
        }
        if (g_evt_view == EVT_VIEW_TREE) {
            if (evt_heart_at(x, y)) {
                evt_open_sheet(-1);
                return 0;
            }
            {
                int node = evt_node_at(x, y);
                if (node >= 0) evt_open_sheet(node);
            }
            return 0;
        }
        /* 板块明细视图 */
        if (evt_in(x, y, EVT_BACK_X, EVT_BACK_Y, EVT_BACK_W, EVT_BACK_H)) {
            evt_close_sheet();
            return 0;
        }
        {
            int tab = evt_tab_at(x, y);
            if (tab >= 0) {
                evt_switch_tab(tab);
                return 0;
            }
        }
        /* s305：隐藏副本难度胶囊 —— 点选 g_grim_diff（0 普通 / 1 冒险 / 2 勇士 / 3 王者），进图时随 difficulty 下发 */
        if (evt_grim_sel() > 0) {
            int dsel = evt_grim_diff_at(x, y);
            if (dsel >= 0) {
                g_grim_diff = dsel;
                qlog("evt grim diff -> %d", dsel);
                InvalidateRect(hwnd, NULL, FALSE);
                return 0;
            }
        }
        /* s304：隐藏副本条目 —— 点「进入副本」按钮 → 27002 qol enter_dungeon（MOD grim_low 关时 evt_grim_enter 内拦截并提示） */
        if (evt_grim_sel() > 0 && evt_in(x, y, EVT_GRIM_BTN_X, EVT_GRIM_BTN_Y, EVT_GRIM_BTN_W, EVT_GRIM_BTN_H)) {
            evt_grim_enter(evt_grim_sel());
            return 0;
        }
        {
            int ly0 = EVT_LIST_Y + EVT_LIST_HDR + 1, lh = EVT_SROWS * EVT_SROW_H;
            if (evt_in(x, y, EVT_LIST_X, ly0, EVT_LIST_W, lh)) {
                if (x >= EVT_LIST_X + EVT_LIST_W - 18) {
                    g_evt_top += (y < ly0 + lh / 2) ? -EVT_SROWS : EVT_SROWS;
                    evt_clamp_top_f();
                    InvalidateRect(hwnd, NULL, FALSE);
                    return 0;
                }
                {
                    int fpos = evt_sheet_row_at(x, y);
                    if (fpos >= 0) evt_select_fpos(fpos);
                }
                return 0;
            }
        }
        if (g_evt_nfilt > 0 && evt_in(x, y, EVT_DET_X, EVT_DET_Y, EVT_DET_W, EVT_DET_H)) {
            if (g_evt_dmax > 0) {
                g_evt_dscroll += (y < EVT_DET_Y + EVT_DET_H / 2) ? -200 : 200;
                if (g_evt_dscroll > g_evt_dmax) g_evt_dscroll = g_evt_dmax;
                if (g_evt_dscroll < 0) g_evt_dscroll = 0;
                InvalidateRect(hwnd, NULL, FALSE);
            }
            return 0;
        }
        return 0;
    }
    case WM_KEYDOWN:
        if (g_evt_view == EVT_VIEW_TREE) {
            if (wp >= '1' && wp <= '0' + EVT_MODN) { evt_open_sheet((int)wp - '1'); return 0; }
            if (wp == '0' || wp == VK_RETURN || wp == VK_SPACE) { evt_open_sheet(-1); return 0; }
            if (wp == VK_ESCAPE) { evt_close(); return 0; }
            return 0;
        }
        switch (wp) {
        case VK_ESCAPE: evt_close_sheet(); return 0;
        case VK_BACK: evt_close_sheet(); return 0;
        case VK_UP: evt_select_fpos(g_evt_fsel - 1); return 0;
        case VK_DOWN: evt_select_fpos(g_evt_fsel + 1); return 0;
        case VK_PRIOR: evt_select_fpos(g_evt_fsel - EVT_SROWS); return 0;
        case VK_NEXT: evt_select_fpos(g_evt_fsel + EVT_SROWS); return 0;
        case VK_HOME: evt_select_fpos(0); return 0;
        case VK_END: evt_select_fpos(g_evt_nfilt - 1); return 0;
        case VK_LEFT:
            if (g_evt_cat > -1) evt_switch_tab(g_evt_cat);
            return 0;
        case VK_RIGHT:
            if (g_evt_cat < EVT_MODN - 1) evt_switch_tab(g_evt_cat + 2);
            return 0;
        }
        return 0;
    case WM_CLOSE:
        evt_close();
        return 0;
    }
    return DefWindowProcA(hwnd, msg, wp, lp);
}

/* 游戏客户区坐标是否位于底部 HUD「E活动」绿色图标上。
 * s274b：不再用固定框——底部通知图标行会随未读邮件等前置图标整体左右移动（实测 640x480 下
 * E 绿底 x314..327 与 x294..307 两种位置都出现过），固定框会在某种状态盖住右侧橙色笑脸（心情）
 * 或左侧星光。这里扫屏定位 E 的实际绿底，再按灰白外框放宽 3px（右缘与笑脸至少还隔 2px）。 */
static int evt_icon_hit(HWND g, int cx, int cy)
{
    RECT rc;
    int x0, y0, x1, y1;
    if (!g || !IsWindow(g) || !GetClientRect(g, &rc)) return 0;
    if (rc.right < 320 || rc.bottom < 240) return 0;
    /* 粗筛：只处理底部 HUD 通知图标条带内的点击（同 evt_hud_scan 的扫描区） */
    if (cx < rc.right * 34 / 100 || cx > rc.right * 68 / 100) return 0;
    if (cy < rc.bottom - rc.bottom * 88 / 480 || cy > rc.bottom - rc.bottom * 32 / 480) return 0;
    if (!evt_hud_scan(g, &x0, &y0, &x1, &y1)) return 0;
    x0 -= 3; x1 += 3; y0 -= 4; y1 += 4;
    return cx >= x0 && cx <= x1 && cy >= y0 && cy <= y1;
}

/* 在游戏窗口子类里调用：命中 E活动 图标时吞掉鼠标按下并通知 qol_thread 弹面板 */
static int evt_game_mouse(HWND g, UINT m, LPARAM lp)
{
    int x, y;
    if (!g || !g_hwnd_panel) return 0;
    if (m == WM_LBUTTONDOWN) {
        x = GET_X_LPARAM(lp);
        y = GET_Y_LPARAM(lp);
        if (evt_icon_hit(g, x, y)) {
            DWORD now = GetTickCount();
            if (g_evt_click_time == 0 || now - g_evt_click_time > 200) {
                g_evt_click_time = now;
                PostMessageA(g_hwnd_panel, WM_EVT_OPEN, 0, 0);
                qlog("evt icon click at %d,%d -> open panel", x, y);
            }
            g_evt_swallow_up = 1;
            return 1;
        }
        g_evt_swallow_up = 0;
    } else if (m == WM_LBUTTONUP && g_evt_swallow_up) {
        g_evt_swallow_up = 0;
        return 1;
    }
    return 0;
}

/* ---------------- OP·105度游戏管家：服务端 qol 控制口（gate 门禁 / apply 参数下发 / 指令） ---------------- */
static int   g_gate_on = 0;         /* GM 网页「账号与角色」里该角色的管家开关（服务端 qol_guard.json 热读） */
static int   g_gate_srv = 0;        /* 最近一次 gate 查询是否拿到了服务端应答 */
static DWORD g_gate_last = 0;
static int   g_apply_dirty = 0;     /* 有未下发成功的参数，定时重试 */
static DWORD g_apply_last = 0;
static DWORD g_fps_msg_until = 0;   /* FPS 小窗临时提示（如「管家未开启」） */
static char  g_fps_msg[48];

static void qol_gate_refresh(void)
{
    char req[320], rep[512];
    if (!g_acc_utf8[0]) return;
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"gate\",\"account_name\":\"%s\"}", g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep))) { qlog("qol gate: no reply"); return; }
    g_gate_srv = 1;
    {
        int was = g_gate_on;
        g_gate_on = strstr(rep, "\"enabled\":true") != NULL;
        if (was != g_gate_on) qlog("qol gate -> %d (%s)", g_gate_on, rep);
    }
}

static void qol_apply(void)
{
    char req[768], rep[512];
    int card = g_card_on ? g_card : 0;
    if (!g_acc_utf8[0]) return;
    /* s186：fast_room_force 恒 true（顺图必强制）；s190：热键分解/出售 各自品质框（disj_mask/sell_mask）+ 各自等级范围（0=留空→服务端按 1/60） */
    _snprintf(req, sizeof(req),
        "{\"op\":\"qol\",\"sub\":\"apply\",\"account_name\":\"%s\",\"settings\":{\"score3s\":%s,\"auto_card\":%d,\"fast_room\":%d,\"fast_room_force\":true,"
        "\"disj_mask\":%d,\"sell_mask\":%d,\"disj_lv_min\":%d,\"disj_lv_max\":%d,\"sell_lv_min\":%d,\"sell_lv_max\":%d,"
        "\"include_creature\":%s,\"inf_weight\":%s}}",
        g_acc_utf8, g_g3s ? "true" : "false", card, g_froom_on ? 1 : 0,
        g_disj_mask & 63, g_sell_mask & 63, g_disj_lv_min, g_disj_lv_max, g_sell_lv_min, g_sell_lv_max,
        g_creat ? "true" : "false", g_infweight ? "true" : "false");
    req[sizeof(req) - 1] = 0;
    if (net_req(req, rep, sizeof(rep)) && strstr(rep, "\"ok\":true")) {
        g_apply_dirty = 0;
        qlog("qol apply ok: %s", rep);
    } else {
        g_apply_dirty = 1;
        qlog("qol apply failed (will retry)");
    }
}

static void qol_action(const char *sub, const char *arg)
{
    char req[384], rep[512];
    if (!g_acc_utf8[0]) return;
    if (arg && *arg)
        _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"%s\",\"arg\":\"%s\",\"account_name\":\"%s\"}", sub, arg, g_acc_utf8);
    else
        _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"%s\",\"account_name\":\"%s\"}", sub, g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) {
        toast("指令发送失败：服务端无响应或角色不在线");
        qlog("qol action %s %s failed: %s", sub, arg ? arg : "", rep);
        return;
    }
    qlog("qol action %s %s -> %s", sub, arg ? arg : "", rep);
}

/* s194 无限霸体药水（7748）：查询本进本序号 / 药水是否已用 / 背包是否持药 / 服务端已保存的无限霸体开关 */
static void infarmor_poll(void)
{
    char req[320], rep[512];
    const char *p;
    if (!g_acc_utf8[0]) return;
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"infarmor_poll\",\"account_name\":\"%s\"}", g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) return;
    g_inf_srv = 1;
    g_inf_immune = strstr(rep, "\"immune\":true") != NULL;
    g_inf_has_item = strstr(rep, "\"has_item\":true") != NULL;
    g_inf_indungeon = strstr(rep, "\"in_dungeon\":true") != NULL;
    p = strstr(rep, "\"seq\":");
    g_inf_seq = p ? atoi(p + 6) : 0;
    p = strstr(rep, "\"used\":");
    g_inf_used = p ? atoi(p + 7) : 0;
    if (g_inf_seq > 0 && g_inf_seq != g_inf_seen_seq && g_inf_immune && g_inf_indungeon) {
        if (g_inf_used >= g_inf_seq) {
            g_inf_seen_seq = g_inf_seq;   /* 本进本已经用过（例如手动喝过） */
            qlog("infarmor: seq=%d already used", g_inf_seq);
        } else {
            g_inf_seen_seq = g_inf_seq;
            g_inf_attempts = 0;
            g_inf_next_try = GetTickCount() + 500;
            g_inf_fail_seq = 0;
            qlog("infarmor: new dungeon seq=%d used=%d has_item=%d immune=%d -> schedule auto-use",
                 g_inf_seq, g_inf_used, g_inf_has_item, g_inf_immune);
        }
    }
}

static void rate_fmt(int v, char *b, int n)
{
    _snprintf(b, n, "%d.%d", v / 10, v % 10);
    b[n - 1] = 0;
}

static int rate_parse(const char *s)
{
    double d = s ? atof(s) : 0;
    int v;
    if (d < 0) d = 0;
    if (d > 100) d = 100;
    v = (int)(d * 10.0 + 0.5);
    return clamp_int(v, 0, 1000);
}

static void set_rate_edits(void)
{
    int i;
    g_edit_prog = 1;
    for (i = 0; i < 4; i++) {
        char b[16];
        if (!g_ed_rate[i]) continue;
        rate_fmt(g_arate[i], b, sizeof(b));
        SetWindowTextA(g_ed_rate[i], b);
    }
    g_edit_prog = 0;
}

static void abyss_refresh(void)
{
    char req[320], rep[1024];
    _snprintf(req, sizeof(req), "{\"op\":\"abyss\",\"sub\":\"status\",\"account_name\":\"%s\"}", g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep))) {
        g_ab_srv_ok = 0;
        qlog("abyss status: no reply");
        invalidate();
        return;
    }
    g_ab_srv_ok = 1;
    g_ab_free_srv = strstr(rep, "\"free_ticket\":true") != NULL;
    if (!g_ab_free_dirty) g_ab_free = g_ab_free_srv;
    g_ab_unlocked = strstr(rep, "\"unlocked\":true") != NULL;
    {
        char *rp = strstr(rep, "\"rates\":[");
        if (rp) {
            int a = 0, b = 0, c = 0, d = 0;
            if (sscanf(rp, "\"rates\":[%d,%d,%d,%d]", &a, &b, &c, &d) == 4) {
                g_arate[0] = a; g_arate[1] = b; g_arate[2] = c; g_arate[3] = d;
                set_rate_edits();
            }
        }
    }
    qlog("abyss status: free=%d unlocked=%d rates=%d,%d,%d,%d",
         g_ab_free_srv, g_ab_unlocked, g_arate[0], g_arate[1], g_arate[2], g_arate[3]);
    invalidate();
}

static void abyss_do_global_on(void)
{
    char req[320], rep[1024];
    _snprintf(req, sizeof(req), "{\"op\":\"abyss\",\"sub\":\"global_on\",\"account_name\":\"%s\"}", g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep))) { toast("开启失败：服务端控制口(27002)无响应"); return; }
    if (strstr(rep, "\"ok\":true")) {
        if (strstr(rep, "\"already\":true")) { g_ab_unlocked = 1; toast("本角色深渊模式已开启（永久 · 不可撤销）"); }
        else {
            g_ab_wait_until = GetTickCount() + 4500;
            g_ab_last_try = 0;
            toast("已提交：正在完成深渊任务并开启深渊模式…");
        }
    } else {
        toast("开启失败：角色需在线进入城镇后再试");
    }
    qlog("abyss global_on reply: %s", rep);
    invalidate();
}

static void abyss_save(void)
{
    char req[320], rep[1024];
    int total = g_arate[0] + g_arate[1] + g_arate[2] + g_arate[3];
    int is_def = 1, i;
    if (total != 1000) { toast("四档爆率合计须为 100.0%，请调整后再保存"); return; }
    for (i = 0; i < 4; i++) if (g_arate[i] != g_rate_default[i]) is_def = 0;
    if (is_def) {
        _snprintf(req, sizeof(req), "{\"op\":\"abyss\",\"sub\":\"reset_rates\",\"account_name\":\"%s\"}", g_acc_utf8);
    } else {
        _snprintf(req, sizeof(req), "{\"op\":\"abyss\",\"sub\":\"set_rates\",\"rates\":[%d,%d,%d,%d],\"account_name\":\"%s\"}",
                  g_arate[0], g_arate[1], g_arate[2], g_arate[3], g_acc_utf8);
    }
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) {
        toast("保存失败：服务端未响应或爆率被拒绝");
        return;
    }
    _snprintf(req, sizeof(req), "{\"op\":\"abyss\",\"sub\":\"set_free_ticket\",\"enabled\":%s,\"account_name\":\"%s\"}",
              g_ab_free ? "true" : "false", g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    net_req(req, rep, sizeof(rep));
    g_ab_free_dirty = 0;
    g_ab_free_srv = g_ab_free;
    qlog("abyss save: rates=%d,%d,%d,%d free=%d", g_arate[0], g_arate[1], g_arate[2], g_arate[3], g_ab_free);
    abyss_refresh();
    toast("深渊燃魂设置已保存并生效");
}

static void abyss_default(void)
{
    char req[320], rep[1024];
    int i;
    for (i = 0; i < 4; i++) g_arate[i] = g_rate_default[i];
    g_ab_free = 0;
    g_ab_free_dirty = 0;
    set_rate_edits();
    _snprintf(req, sizeof(req), "{\"op\":\"abyss\",\"sub\":\"reset_rates\",\"account_name\":\"%s\"}", g_acc_utf8);
    net_req(req, rep, sizeof(rep));
    _snprintf(req, sizeof(req), "{\"op\":\"abyss\",\"sub\":\"set_free_ticket\",\"enabled\":false,\"account_name\":\"%s\"}", g_acc_utf8);
    net_req(req, rep, sizeof(rep));
    g_ab_free_srv = 0;
    save_config();
    qlog("abyss default restored");
    toast("已恢复默认设置：爆率=游戏默认，免门票=关");
    invalidate();
}

static void qol_lv_normalize(void)
{
    /* s190：等级范围归一 —— 越界钳到 1..60（0=留空不动）；上下限都填且下限>上限时互换 */
    g_disj_lv_min = clamp_int(g_disj_lv_min, 0, 60);
    g_disj_lv_max = clamp_int(g_disj_lv_max, 0, 60);
    g_sell_lv_min = clamp_int(g_sell_lv_min, 0, 60);
    g_sell_lv_max = clamp_int(g_sell_lv_max, 0, 60);
    if (g_disj_lv_min > 0 && g_disj_lv_max > 0 && g_disj_lv_min > g_disj_lv_max) { int t = g_disj_lv_min; g_disj_lv_min = g_disj_lv_max; g_disj_lv_max = t; }
    if (g_sell_lv_min > 0 && g_sell_lv_max > 0 && g_sell_lv_min > g_sell_lv_max) { int t = g_sell_lv_min; g_sell_lv_min = g_sell_lv_max; g_sell_lv_max = t; }
}

static void qol_save(void)
{
    qol_lv_normalize();
    show_qol_lv_edits_text();   /* 把归一后的结果写回 4 个输入框（如 99→60、上下限互换） */
    save_config();
    qol_apply();
    qlog("qol save clicked disj_mask=%d disj_lv=%d-%d sell_mask=%d sell_lv=%d-%d",
         g_disj_mask, g_disj_lv_min, g_disj_lv_max, g_sell_mask, g_sell_lv_min, g_sell_lv_max);
    toast("快捷行囊设置已保存并同步到服务端");
}

static void qol_default(void)
{
    int i;
    g_g3s = 0; g_creat = 0; g_pick = 0;
    g_pick_vk = 0x58; vk_name(g_pick_vk, g_pick_name);
    g_disj_vk = 0; vk_name(g_disj_vk, g_disj_name);
    g_sell_vk = 0; vk_name(g_sell_vk, g_sell_name);
    g_fr_vk = VK_CONTROL; vk_name(g_fr_vk, g_fr_name);
    g_disj_mask = 0; g_sell_mask = 0;
    g_disj_lv_min = 0; g_disj_lv_max = 0; g_sell_lv_min = 0; g_sell_lv_max = 0;
    g_hk_cap = -1;
    g_card = 2; g_card_on = 0; g_turbo = 0; g_adult = 0;
    g_froom_on = 0; g_disj_on = 1; g_sell_on = 1; g_infweight = 0;
    for (i = 0; i < TURBO_SLOTS; i++) {
        g_slot[i].vk = 0; g_slot[i].dik = 0; g_slot[i].ms = 100; g_slot[i].on = 1;
        vk_name(0, g_slot[i].name);
    }
    show_qol_lv_edits_text();
    save_config();
    qol_apply();
    show_ms_edits_text();
    qlog("qol default restored");
    toast("快捷行囊已恢复默认设置");
    invalidate();
}

/* ---------------- 上帝模式：状态同步 / 保存 / 恢复默认 ---------------- */
static HWND g_ed_god[GOD_N];

static void god_copy_saved_to_edit(void)
{
    int i;
    g_god_immune_edit = g_god_immune;
    g_god_key_edit = g_god_key;
    lstrcpynA(g_god_key_edit_name, g_god_key_name, sizeof(g_god_key_edit_name));
    for (i = 0; i < GOD_N; i++) { g_god_val_edit[i] = g_god_val[i]; g_god_dir_edit[i] = g_god_dir[i]; }
}

static void god_show_edits_text(void)
{
    int i;
    g_edit_prog = 1;
    for (i = 0; i < GOD_N; i++) {
        char b[16];
        if (!g_ed_god[i]) continue;
        _snprintf(b, sizeof(b), "%d", g_god_val_edit[i]);
        b[sizeof(b) - 1] = 0;
        SetWindowTextA(g_ed_god[i], b);
    }
    g_edit_prog = 0;
}

/* 从服务端读取该角色持久化的上帝模式状态（免疫 + 属性调整量），覆盖编辑态与已保存态 */
static void god_refresh(void)
{
    char req[320], rep[2048];
    if (!g_acc_utf8[0]) return;
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"god_status\",\"account_name\":\"%s\"}", g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) {
        qlog("god status failed: %s", rep);
        return;
    }
    g_god_immune = strstr(rep, "\"immune\":true") ? 1 : 0;
    g_god_locked = strstr(rep, "\"god_locked\":true") ? 1 : 0;
    {
        char *sp = strstr(rep, "\"stats\":[");
        if (sp) {
            int i;
            sp += 9;
            for (i = 0; i < GOD_N; i++) {
                int v = 0, sign = 1;
                while (*sp == ' ') sp++;
                if (*sp == '-') { sign = -1; sp++; }
                while (*sp >= '0' && *sp <= '9') { v = v * 10 + (*sp - '0'); if (v > GOD_MAXVAL) v = GOD_MAXVAL; sp++; }
                v *= sign;
                g_god_val[i] = v < 0 ? -v : v;
                g_god_dir[i] = v < 0 ? -1 : 1;
                while (*sp && *sp != ',' && *sp != ']') sp++;
                if (*sp == ',') sp++;
            }
        }
    }
    {
        int i;
        for (i = 0; i < GOD_N; i++) if (g_god_support[i] != 0) { g_god_val[i] = 0; g_god_dir[i] = 1; }
    }
    {
        char *bp = strstr(rep, "\"base\":[");
        if (bp) {
            int i;
            bp += 8;
            for (i = 0; i < GOD_N; i++) {
                int v = 0, sign = 1;
                while (*bp == ' ') bp++;
                if (*bp == '-') { sign = -1; bp++; }
                while (*bp >= '0' && *bp <= '9') { v = v * 10 + (*bp - '0'); if (v > 100000000) v = 100000000; bp++; }
                g_god_base[i] = v * sign;
                while (*bp && *bp != ',' && *bp != ']') bp++;
                if (*bp == ',') bp++;
            }
        }
    }
    god_copy_saved_to_edit();
    god_show_edits_text();
    g_god_alert_n = 0;
    sync_edit_vis();
    qlog("god status: locked=%d immune=%d base[2]=%d base[3]=%d base[16]=%d base[20]=%d", g_god_locked, g_god_immune, g_god_base[2], g_god_base[3], g_god_base[16], g_god_base[20]);
    invalidate();
}

/* 游戏数值合法性校验：把不合法项写入 g_god_alert_lines；返回不合法项数 */
static int god_validate(char *first, int firstn)
{
    int i, n = 0;
    if (first && firstn > 0) first[0] = 0;
    for (i = 0; i < GOD_N; i++) {
        int v = g_god_val_edit[i], d = g_god_dir_edit[i];
        int b = d < 0 ? -v : v;
        char msg[120];
        if (g_god_support[i] != 0) continue;   /* 自动换算项 / 已移除项不参与校验 */
        if (g_god_lkind[i] == 0) {
            int base = g_god_base[i] > 0 ? g_god_base[i] : 0;
            int cap = g_god_lcap[i];
            int lo = base < cap ? base : cap;
            int hi = cap > base ? cap - base : 0;
            if (b < -lo)
                _snprintf(msg, sizeof(msg), "%s：减少 %d 无法修改 —— %s不能为负数（当前基础 %d，最多可减少 %d）", g_god_names[i], v, g_god_names[i], base, lo);
            else if (b > hi)
                _snprintf(msg, sizeof(msg), "%s：增加 %d 无法修改 —— 超出游戏数值上限 %d（当前基础 %d，最多可增加 %d）", g_god_names[i], v, cap, base, hi);
            else continue;
        } else {
            int cap = g_god_lcap[i];
            if (b < -cap || b > cap)
                _snprintf(msg, sizeof(msg), "%s：%s %d 无法修改 —— 超出游戏数值范围（该属性允许 -%d ~ +%d）", g_god_names[i], d < 0 ? "减少" : "增加", v, cap, cap);
            else continue;
        }
        msg[sizeof(msg) - 1] = 0;
        if (n < 8) lstrcpynA(g_god_alert_lines[n], msg, 120);
        if (n == 0 && first) lstrcpynA(first, msg, firstn);
        n++;
    }
    return n;
}

/* 下发已保存的上帝模式状态到服务端（免疫 + 30 槽位带符号调整量，已移除/自动换算项恒为 0）；成功后服务端立即重发角色属性 */
static int god_apply_send(void)
{
    char req[1536], rep[1024];
    int i, n = 0;
    if (!g_acc_utf8[0]) return 0;
    n += _snprintf(req + n, sizeof(req) - n, "{\"op\":\"qol\",\"sub\":\"god_apply\",\"account_name\":\"%s\",\"immune\":%s,\"stats\":[",
                   g_acc_utf8, g_god_immune ? "true" : "false");
    for (i = 0; i < GOD_N && n < (int)sizeof(req) - 24; i++) {
        int v = g_god_dir[i] < 0 ? -g_god_val[i] : g_god_val[i];
        n += _snprintf(req + n, sizeof(req) - n, "%s%d", i ? "," : "", v);
    }
    _snprintf(req + n, sizeof(req) - n, "]}");
    req[sizeof(req) - 1] = 0;
    if (net_req(req, rep, sizeof(rep)) && strstr(rep, "\"ok\":true")) {
        g_god_dirty = 0;
        qlog("god apply ok: immune=%d key=%02x stats=[%s]", g_god_immune, g_god_key, rep);
        return 1;
    }
    if (strstr(rep, "\"ok\":false") && strstr(rep, "\"locked\":true")) {
        /* s252：活动67「天界的神力」开启中，服务端拒绝保存（管家上帝模式属性锁定）→ 以服务端全 0 状态为准 */
        g_god_dirty = 0;
        g_god_locked = 1;
        qlog("god apply locked by event67: %s", rep);
        toast("活动67「天界的神力」开启中，属性已锁定");
        god_refresh();
        invalidate();
        return 0;
    }
    if (strstr(rep, "\"ok\":false")) {
        /* 服务端阈值校验拒绝：不再重试，弹窗提示 */
        g_god_dirty = 0;
        lstrcpynA(g_god_alert_lines[0], "服务端拒绝了本次保存：数值不符合游戏数值规则，请修改后重试。", 120);
        g_god_alert_n = 1;
        sync_edit_vis();
        qlog("god apply rejected by server: %s", rep);
        toast("服务端拒绝保存：数值不符合游戏数值规则");
        invalidate();
        return 0;
    }
    g_god_dirty = 1;
    qlog("god apply failed (will retry)");
    return 0;
}

static void god_save(void)
{
    int i, n;
    char first[128];
    if (g_god_locked) {
        toast("活动67「天界的神力」开启中，属性已锁定");
        qlog("god save blocked: locked by event67");
        invalidate();
        return;
    }
    n = god_validate(first, sizeof(first));
    if (n > 0) {
        if (n > 8) {
            _snprintf(g_god_alert_lines[7], 120, "…… 共 %d 项不符合游戏数值规则，请修改后再保存", n);
            g_god_alert_lines[7][119] = 0;
        }
        g_god_alert_n = n > 8 ? 8 : n;
        sync_edit_vis();
        qlog("god save blocked: %d item(s) out of range, first: %s", n, first);
        toast("保存失败：有数值不符合游戏数值规则");
        invalidate();
        return;
    }
    g_god_immune = g_god_immune_edit ? 1 : 0;
    g_god_key = g_god_key_edit;
    vk_name(g_god_key, g_god_key_name);
    for (i = 0; i < GOD_N; i++) {
        if (g_god_support[i] != 0) { g_god_val[i] = 0; g_god_dir[i] = 1; g_god_val_edit[i] = 0; g_god_dir_edit[i] = 1; continue; }
        g_god_val[i] = clamp_int(g_god_val_edit[i], 0, GOD_MAXVAL); g_god_dir[i] = g_god_dir_edit[i] < 0 ? -1 : 1;
    }
    save_config();
    if (god_apply_send()) {
        qlog("god save: immune=%d key=%02x val2=%d*%d", g_god_immune, g_god_key, g_god_dir[2], g_god_val[2]);
        toast("上帝模式设置已保存并生效");
    } else if (g_god_locked) {
        /* 活动67 锁定：god_apply_send 已提示并刷新为服务端状态 */
    } else if (g_god_alert_n == 0) {
        qlog("god save: sent failed, queued retry");
        toast("已保存到本机，服务端暂未响应，稍后自动重试下发");
    }
    invalidate();
}

static void god_default(void)
{
    int i;
    if (g_god_locked) {
        toast("活动67「天界的神力」开启中，属性已锁定");
        qlog("god default blocked: locked by event67");
        invalidate();
        return;
    }
    g_god_immune = 0; g_god_key = 0;
    g_god_immune_edit = 0; g_god_key_edit = 0;
    lstrcpynA(g_god_key_name, "未设置", sizeof(g_god_key_name));
    lstrcpynA(g_god_key_edit_name, "未设置", sizeof(g_god_key_edit_name));
    for (i = 0; i < GOD_N; i++) { g_god_val[i] = 0; g_god_dir[i] = 1; g_god_val_edit[i] = 0; g_god_dir_edit[i] = 1; }
    g_god_capture = 0;
    god_show_edits_text();
    save_config();
    god_apply_send();
    qlog("god default restored");
    toast("上帝模式已恢复默认：无限霸体=关，14 项属性调整=0");
    invalidate();
}

/* ---------------- 巅峰模式（page 6，2026-12-22 s161）：状态同步 / 校验 / 保存 / 恢复默认 ---------------- */
static void pk_alert_add(const char *fmt, ...)
{
    char buf[150];
    va_list ap;
    if (g_pk_alert_n >= 5) return;
    va_start(ap, fmt);
    _vsnprintf(buf, sizeof(buf) - 1, fmt, ap);
    va_end(ap);
    buf[sizeof(buf) - 1] = 0;
    lstrcpynA(g_pk_alert_lines[g_pk_alert_n], buf, 150);
    g_pk_alert_n++;
}

static void pk_show_alert(const char *fmt, ...)
{
    char buf[150];
    va_list ap;
    g_pk_alert_n = 0;
    va_start(ap, fmt);
    _vsnprintf(buf, sizeof(buf) - 1, fmt, ap);
    va_end(ap);
    buf[sizeof(buf) - 1] = 0;
    lstrcpynA(g_pk_alert_lines[0], buf, 150);
    g_pk_alert_n = 1;
    sync_edit_vis();
    qlog("peak alert: %s", buf);
    invalidate();
}

static void pk_show_edits_text(void)
{
    char b[16];
    g_edit_prog = 1;
    if (g_ed_pk[0]) { _snprintf(b, sizeof(b), "%d", g_pk_hlv); b[sizeof(b) - 1] = 0; SetWindowTextA(g_ed_pk[0], b); }
    if (g_ed_pk[1]) { _snprintf(b, sizeof(b), "%d", g_pk_el); b[sizeof(b) - 1] = 0; SetWindowTextA(g_ed_pk[1], b); }
    if (g_ed_pk[2]) { _snprintf(b, sizeof(b), "%d", g_pk_enh); b[sizeof(b) - 1] = 0; SetWindowTextA(g_ed_pk[2], b); }   /* s212 模块4 强化成功率% */
    if (g_ed_pk[3]) { _snprintf(b, sizeof(b), "%d", g_pk_cs); b[sizeof(b) - 1] = 0; SetWindowTextA(g_ed_pk[3], b); }    /* s212 模块5 合成必中率% */
    if (g_ed_pk[4]) { _snprintf(b, sizeof(b), "%d", g_pk_hplv); b[sizeof(b) - 1] = 0; SetWindowTextA(g_ed_pk[4], b); }  /* s235 模块1 宠物目标等级 */
    g_edit_prog = 0;
}

static int pk_edit_n(int which)
{
    char b[16];
    if (!g_ed_pk[which]) return which == 0 ? g_pk_hlv : (which == 1 ? g_pk_el : (which == 2 ? g_pk_enh : (which == 3 ? g_pk_cs : (which == 4 ? g_pk_hplv : 0))));
    read_edit(g_ed_pk[which], b, sizeof(b));
    if (!b[0]) return 0;
    return atoi(b);
}

/* s187 模块6：副职业 id（PVF character/expertjob.lst）→ 名称；0 = 未专职 */
static const char *pk_ej_name(int ej)
{
    switch (ej) {
    case 1: return "附魔师";
    case 2: return "炼金术师";
    case 3: return "分解师";
    case 4: return "控偶师";
    }
    return "未专职";
}

/* 从 JSON 文本取 "key":"值"（UTF-8），转 GBK 输出；找不到返回 0 */
static int pk_json_str(const char *rep, const char *key, char *out, int n)
{
    char pat[64], *p, *q;
    out[0] = 0;
    _snprintf(pat, sizeof(pat), "\"%s\":\"", key);
    pat[sizeof(pat) - 1] = 0;
    p = strstr((char *)rep, pat);
    if (!p) return 0;
    p += strlen(pat);
    q = strchr(p, '"');
    if (!q) return 0;
    {
        char u8[300];
        int len = (int)(q - p);
        if (len > (int)sizeof(u8) - 1) len = (int)sizeof(u8) - 1;
        memcpy(u8, p, len); u8[len] = 0;
        pk_u8_to_gbk(u8, out, n);
    }
    return 1;
}

/* 取 "key":["a","b","c","d"] 的 4 个字符串（UTF-8→GBK） */
static int pk_json_arr4(const char *rep, const char *key, char dst[PK_N][32])
{
    char pat[64], *p;
    int i;
    _snprintf(pat, sizeof(pat), "\"%s\":[", key);
    pat[sizeof(pat) - 1] = 0;
    p = strstr((char *)rep, pat);
    if (!p) return 0;
    p += strlen(pat);
    for (i = 0; i < PK_N; i++) {
        char u8[96];
        char *q;
        int len;
        dst[i][0] = 0;
        while (*p == ' ' || *p == ',') p++;
        if (*p != '"') break;
        p++;
        q = strchr(p, '"');
        if (!q) break;
        len = (int)(q - p);
        if (len > (int)sizeof(u8) - 1) len = (int)sizeof(u8) - 1;
        memcpy(u8, p, len); u8[len] = 0;
        pk_u8_to_gbk(u8, dst[i], 32);
        p = q + 1;
    }
    return 1;
}

static int pk_json_int(const char *rep, const char *key, int dflt)
{
    char pat[64], *p;
    _snprintf(pat, sizeof(pat), "\"%s\":", key);
    pat[sizeof(pat) - 1] = 0;
    p = strstr((char *)rep, pat);
    if (!p) return dflt;
    p += strlen(pat);
    if (*p == '-') return -atoi(p + 1);
    return atoi(p);
}

/* 从服务端读取当前角色等级/职业/巅峰可选项（peak_status） */
static void peak_refresh(void)
{
    char req[320], rep[2048];
    int i;
    if (!g_acc_utf8[0]) return;
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"peak_status\",\"account_name\":\"%s\"}", g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) {
        qlog("peak status failed: %s", rep);
        g_pk_ready = 0;
        invalidate();
        return;
    }
    g_pk_ready = strstr(rep, "\"ready\":true") ? 1 : 0;
    pk_json_str(rep, "name", g_pk_charname, sizeof(g_pk_charname));   /* s240 角色名（标题行「当前等级 Lv52 上限60（WBTest）」） */
    g_pk_level = pk_json_int(rep, "level", 0);
    g_pk_job = pk_json_int(rep, "job", 0);
    g_pk_srv_grow = pk_json_int(rep, "grow", 0);
    g_pk_srv_awk = pk_json_int(rep, "awakening", 0);
    pk_json_str(rep, "base_name", g_pk_base, sizeof(g_pk_base));
    pk_json_str(rep, "class_name", g_pk_class, sizeof(g_pk_class));
    pk_json_arr4(rep, "job_names", g_pk_jobn);
    pk_json_arr4(rep, "awaken_names", g_pk_awkn);
    for (i = 0; i < PK_N; i++) {
        if (!g_pk_jobn[i][0]) { _snprintf(g_pk_jobn[i], 32, "分支%d", i + 1); g_pk_jobn[i][31] = 0; }
    }
    if (!g_pk_base[0]) lstrcpynA(g_pk_base, "未知职业", sizeof(g_pk_base));
    if (!g_pk_class[0]) lstrcpynA(g_pk_class, g_pk_base, sizeof(g_pk_class));
    /* s226：服务端 enhance_pct / compose_pct = -1 关闭（不干预）；0..100 字面百分比（0=必败/不出稀有） */
    {
        int ep = pk_json_int(rep, "enhance_pct", -100);
        if (ep == -100) ep = strstr(rep, "\"enhance_sure\":true") ? 100 : -1;   /* 旧服务端兼容 */
        if (ep < 0) g_pk_enh_on_saved = 0;
        else { g_pk_enh_on_saved = 1; g_pk_enh_saved = clamp_int(ep, 0, 100); g_pk_enh = g_pk_enh_saved; }
        g_pk_enh_on = g_pk_enh_on_saved;
        int cp = pk_json_int(rep, "compose_pct", -100);
        if (cp == -100) cp = strstr(rep, "\"compose_sure\":true") ? 100 : -1;   /* 旧服务端兼容 */
        if (cp < 0) g_pk_cs_on_saved = 0;
        else { g_pk_cs_on_saved = 1; g_pk_cs_saved = clamp_int(cp, 0, 100); g_pk_cs = g_pk_cs_saved; }
        g_pk_cs_on = g_pk_cs_on_saved;
        /* s238/234：免金币免材料 + 活动 60/59 锁定状态（锁定期间服务端下发 enhance_free/compose_free=false） */
        g_pk_enh_locked = strstr(rep, "\"enhance_locked\":true") ? 1 : 0;
        g_pk_cs_locked = strstr(rep, "\"compose_locked\":true") ? 1 : 0;
        g_pk_enh_free_saved = strstr(rep, "\"enhance_free\":true") ? 1 : 0;
        g_pk_cs_free_saved = strstr(rep, "\"compose_free\":true") ? 1 : 0;
        g_pk_enh_free = g_pk_enh_free_saved;
        g_pk_cs_free = g_pk_cs_free_saved;
    }
    /* s187 模块6：当前副职业（ej 1..4 / 0 未专职）、熟练度等级 el、分解机等级 eml */
    g_pk_ej_cur = pk_json_int(rep, "ej", 0);
    g_pk_el_cur = pk_json_int(rep, "el", 0);
    g_pk_eml_cur = pk_json_int(rep, "eml", 0);
    /* s235 模块1 宠物等级：出战的宠物（space3 slot19）等级 / 物种上限 / 名称 */
    g_pk_pet_has = strstr(rep, "\"pet_has\":true") ? 1 : 0;
    g_pk_pet_level = pk_json_int(rep, "pet_level", 0);
    g_pk_pet_max = pk_json_int(rep, "pet_max_level", 50);
    if (g_pk_pet_max < 2 || g_pk_pet_max > 99) g_pk_pet_max = 50;
    if (!g_pk_pet_has) { g_pk_pet_level = 0; g_pk_pet_max = 50; g_pk_pet_name[0] = 0; g_pk_hplv_dirty = 0; }
    if (g_pk_pet_level > g_pk_pet_max) g_pk_pet_level = g_pk_pet_max;
    pk_json_str(rep, "pet_name", g_pk_pet_name, sizeof(g_pk_pet_name));
    if (g_pk_ready && g_pk_pet_has && !g_pk_hplv_dirty) g_pk_hplv = g_pk_pet_level;
    if (!g_pk_pet_has) g_pk_hplv = 0;
    if (g_pk_ready && !g_pk_hlv_dirty) { g_pk_hlv = g_pk_level; pk_show_edits_text(); }
    if (g_pk_ready && !g_pk_el_dirty) { g_pk_el = g_pk_el_cur >= 1 ? g_pk_el_cur : 1; if (g_ed_pk[1]) pk_show_edits_text(); }
    if (g_pk_ready && g_pk_pet_has && !g_pk_hplv_dirty && g_ed_pk[4]) pk_show_edits_text();
    qlog("peak status: ready=%d lv=%d job=%d grow=%d awk=%d enh=%d(%d) cs=%d(%d) ej=%d el=%d eml=%d pet=%d lv=%d/%d name=%s base=%s class=%s free=%d/%d locked=%d/%d char=%s",
         g_pk_ready, g_pk_level, g_pk_job, g_pk_srv_grow, g_pk_srv_awk, g_pk_enh_saved, g_pk_enh_on_saved, g_pk_cs_saved, g_pk_cs_on_saved, g_pk_ej_cur, g_pk_el_cur, g_pk_eml_cur,
         g_pk_pet_has, g_pk_pet_level, g_pk_pet_max, g_pk_pet_name, g_pk_base, g_pk_class,
         g_pk_enh_free_saved, g_pk_cs_free_saved, g_pk_enh_locked, g_pk_cs_locked, g_pk_charname);
    sync_edit_vis();
    invalidate();
}

/* s212 模块1/4/5 刻度尺：鼠标 x → 值（clamp 到 [vmin, vmax]） */
static int pk_sl_val_from_x(int mx, int x, int w, int vmin, int vmax)
{
    int v;
    if (w <= 0 || vmax <= vmin) return vmin;
    v = vmin + (int)((long long)(mx - x) * (vmax - vmin) / w);
    if (v < vmin) v = vmin;
    if (v > vmax) v = vmax;
    return v;
}

/* s212 刻度尺：值 → 滑块中心 x */
static int pk_sl_knob_x(int x, int w, int vmin, int vmax, int val)
{
    if (val < vmin) val = vmin;
    if (val > vmax) val = vmax;
    if (vmax <= vmin) return x;
    return x + (int)((long long)(val - vmin) * w / (vmax - vmin));
}

/* s212 刻度尺：拖动/点击写入编辑态并同步输入框（不直接保存，点「保存设置」才提交服务端）
 *   which: 1=模块1 目标等级(1–60) 2=模块4 强化成功率%(0–100) 3=模块5 合成必中率%(0–100) */
static void pk_sl_set(int which, int v)
{
    if (which == 1) {
        g_pk_hlv = clamp_int(v, 1, 60);
        g_pk_hlv_dirty = 1;
    } else if (which == 2) {
        g_pk_enh = clamp_int(v, 0, 100);
        g_pk_enh_on = 1;   /* s226：拖刻度尺 = 自动勾选「启用」 */
    } else if (which == 3) {
        g_pk_cs = clamp_int(v, 0, 100);
        g_pk_cs_on = 1;    /* s226 */
    } else if (which == 4) {
        /* s235 宠物等级刻度尺：范围 1..物种上限 */
        if (g_pk_pet_has) {
            g_pk_hplv = clamp_int(v, 1, g_pk_pet_max >= 2 ? g_pk_pet_max : 50);
            g_pk_hplv_dirty = 1;
        }
    }
    pk_show_edits_text();
}

/* s187 模块6：副职业等级 [-] [+] 步进（1–11，每次 1 级） */
static void pk_el_step(int d)
{
    int n = pk_edit_n(1);
    if (n < 1 || n > 11) n = (g_pk_el >= 1 && g_pk_el <= 11) ? g_pk_el : 1;
    n += d;
    if (n > 11) n = 11;
    if (n < 1) n = 1;
    g_pk_el = n;
    g_pk_el_dirty = 1;
    pk_show_edits_text();
    qlog("peak expert lv step=%+d -> %d", d, n);
    invalidate();
}

/* 保存前校验（与服务端口径一致）：返回错误条数；输出 lv_target(0=不改等级) / job 开关 / 目标转职 / 是否觉醒 / 模块6 副职业+等级 */
static int pk_validate(int *out_lv, int *out_job, int *out_grow, int *out_awk, int *out_ej, int *out_el, int *out_pet_lv)
{
    char tb[16];
    int n, lv_target = 0, eff_lv;
    g_pk_alert_n = 0;
    *out_lv = 0; *out_job = 0; *out_grow = 0; *out_awk = 0; *out_ej = 0; *out_el = 0; *out_pet_lv = 0;

    /* s185 模块1：输入框里的数字即目标等级（初始=当前等级；未改=不改等级） */
    tb[0] = 0;
    if (g_ed_pk[0]) read_edit(g_ed_pk[0], tb, sizeof(tb));
    n = tb[0] ? atoi(tb) : 0;
    if (!tb[0])
        pk_alert_add("无效：目标等级为空，请填入 1–60 的等级（或拖动刻度尺调整）");
    else if (n < 1 || n > 60)
        pk_alert_add("无效：目标等级「%d」无效（需在 1–60 级之间）", n);
    else if (n != g_pk_level)
        lv_target = n;
    eff_lv = lv_target > 0 ? lv_target : g_pk_level;

    /* s235 模块1 宠物等级：读框内原文校验（1..pet_max）；未穿戴宠物时忽略（输入框已隐藏） */
    if (g_pk_pet_has) {
        tb[0] = 0;
        if (g_ed_pk[4]) read_edit(g_ed_pk[4], tb, sizeof(tb));
        n = tb[0] ? atoi(tb) : 0;
        if (!tb[0])
            pk_alert_add("无效：宠物目标等级为空，请填入 1–%d 的等级（或拖动刻度尺调整）", g_pk_pet_max);
        else if (n < 1 || n > g_pk_pet_max)
            pk_alert_add("无效：宠物目标等级「%d」无效（需在 1–%d 级之间，上限取物种脚本）", n, g_pk_pet_max);
        else if (n != g_pk_pet_level)
            *out_pet_lv = n;
    }

    /* s212 模块4/5：刻度尺百分比输入框（0–100，%）；读框内原文校验，超界弹窗拦截 */
    {
        char pb[16];
        int pv;
        pb[0] = 0;
        if (g_ed_pk[2]) read_edit(g_ed_pk[2], pb, sizeof(pb));
        pv = pb[0] ? atoi(pb) : -1;
        if (pv < 0 || pv > 100)
            pk_alert_add("无效：强化成功率「%s」需为 0–100 的整数（%%）", pb[0] ? pb : "空");
        else
            g_pk_enh = pv;
        pb[0] = 0;
        if (g_ed_pk[3]) read_edit(g_ed_pk[3], pb, sizeof(pb));
        pv = pb[0] ? atoi(pb) : -1;
        if (pv < 0 || pv > 100)
            pk_alert_add("无效：合成必中率「%s」需为 0–100 的整数（%%）", pb[0] ? pb : "空");
        else
            g_pk_cs = pv;
    }

    /* s185 模块2 瞬间专职·极速觉醒：勾选转职/觉醒即生效（选觉醒自动补勾同行转职）
     * s277 平行转职全开放：同一基础职业的 4 条转职/觉醒分支可任意互转（剑魂↔鬼泣、剑圣→大暗黑天 等）；
     * 觉醒节点自带分支号（g_pk_awk=i 时 g_pk_grow 同步为 i），这里只校验等级，不再拦截跨分支。 */
    if (g_pk_grow || g_pk_awk) {
        int lv18 = (eff_lv < 18);   /* s168：瞬间专职需角色 ≥18 级 */
        int want_grow = g_pk_awk ? g_pk_awk : g_pk_grow;   /* s277：觉醒节点决定目标分支 */
        if (lv18) pk_alert_add("瞬间专职失败：角色需达到 18 级（当前等级或目标等级 %d 级）", eff_lv);
        if (g_pk_awk) {
            if (eff_lv < 48)
                pk_alert_add("一次觉醒失败：角色需达到 48 级（当前等级或目标等级 %d 级）", eff_lv);
            else if (!lv18) { *out_job = 1; *out_grow = want_grow; *out_awk = 1; }
        } else if (!lv18) {
            *out_job = 1; *out_grow = want_grow; *out_awk = 0;
        }
    }
    /* s187 模块6 副职业专职：选了副职业即执行；需角色 ≥60 级（模块1 若同次调级，按生效等级）；等级 1–11 */
    if (g_pk_ej) {
        int el = pk_edit_n(1);
        if (eff_lv < 60)
            pk_alert_add("副职业专职失败：角色需达到 60 级（当前或目标等级 %d 级）", eff_lv);
        else if (el < 1 || el > 11)
            pk_alert_add("副职业等级无效：「%d」需在 1–11 级之间", el);
        else { *out_ej = g_pk_ej; *out_el = el; }
    }
    *out_lv = lv_target;
    return g_pk_alert_n;
}

static void peak_save(void)
{
    char req[1024], rep[1024];
    int lv_target = 0, send_job = 0, send_grow = 0, send_awk = 0, send_ej = 0, send_el = 0, pet_lv_target = 0;
    int i, nq = 0, n = 0;
    static const char *qmode[6] = { "all", "main", "sub", "daily", "repeat", "achieve" };
    if (!g_acc_utf8[0]) { toast("未获取到账号名，无法保存"); return; }
    if (pk_validate(&lv_target, &send_job, &send_grow, &send_awk, &send_ej, &send_el, &pet_lv_target) > 0) {
        sync_edit_vis();
        qlog("peak save blocked: %s", g_pk_alert_lines[0]);
        toast("保存被拦截：详情见弹窗");
        invalidate();
        return;
    }
    for (i = 0; i < 6; i++) if (g_pk_q[i]) nq++;
    if (lv_target == 0 && pet_lv_target == 0 && !send_job && nq == 0 && !send_ej
        && g_pk_enh_on == g_pk_enh_on_saved && g_pk_cs_on == g_pk_cs_on_saved
        && (!g_pk_enh_on || g_pk_enh == g_pk_enh_saved) && (!g_pk_cs_on || g_pk_cs == g_pk_cs_saved)
        && g_pk_enh_free == g_pk_enh_free_saved && g_pk_cs_free == g_pk_cs_free_saved) {
        toast("未选择任何需要执行的模块");
        return;
    }
    n += _snprintf(req + n, sizeof(req) - n,
                   "{\"op\":\"qol\",\"sub\":\"peak_apply\",\"account_name\":\"%s\",\"level\":%d,\"job_switch\":%s,\"grow\":%d,\"awaken\":%d,\"quests\":[",
                   g_acc_utf8, lv_target, send_job ? "true" : "false", send_grow, send_awk);
    if (g_pk_q[0]) n += _snprintf(req + n, sizeof(req) - n, "\"all\"");
    else {
        int first = 1;
        for (i = 1; i < 6; i++) if (g_pk_q[i]) {
            n += _snprintf(req + n, sizeof(req) - n, "%s\"%s\"", first ? "" : ",", qmode[i]);
            first = 0;
        }
    }
    n += _snprintf(req + n, sizeof(req) - n, "],\"enhance_pct\":%d,\"compose_pct\":%d,\"expert_job\":%d,\"expert_lv\":%d,\"pet_lv\":%d",
              g_pk_enh_on ? g_pk_enh : -1, g_pk_cs_on ? g_pk_cs : -1, send_ej, send_el, pet_lv_target);
    /* s238：免金币免材料只在勾选状态相对已保存值有变化时才提交（服务端按活动 59/60 锁定规则处理） */
    if (g_pk_enh_free != g_pk_enh_free_saved)
        n += _snprintf(req + n, sizeof(req) - n, ",\"enhance_free\":%s", g_pk_enh_free ? "true" : "false");
    if (g_pk_cs_free != g_pk_cs_free_saved)
        n += _snprintf(req + n, sizeof(req) - n, ",\"compose_free\":%s", g_pk_cs_free ? "true" : "false");
    n += _snprintf(req + n, sizeof(req) - n, "}");
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) {
        qlog("peak apply failed: %s", rep);
        toast("提交失败：服务端未响应或角色不在线");
        return;
    }
    qlog("peak apply ok: lv=%d pet_lv=%d job=%d grow=%d awk=%d q=%d/%d/%d/%d/%d/%d enh_pct=%d(on=%d) cs_pct=%d(on=%d) ej=%d el=%d ef=%d cf=%d",
         lv_target, pet_lv_target, send_job, send_grow, send_awk, g_pk_q[0], g_pk_q[1], g_pk_q[2], g_pk_q[3], g_pk_q[4], g_pk_q[5],
         g_pk_enh_on ? g_pk_enh : -1, g_pk_enh_on, g_pk_cs_on ? g_pk_cs : -1, g_pk_cs_on, send_ej, send_el, g_pk_enh_free, g_pk_cs_free);
    /* 提交成功后清空一次性选择（避免重复保存重复执行）；模块4/5 保留（=服务端标记状态）；模块6 选完也清空 */
    g_pk_grow = 0; g_pk_awk = 0; g_pk_ej = 0;
    for (i = 0; i < 6; i++) g_pk_q[i] = 0;
    g_pk_hlv_dirty = 0;
    if (lv_target > 0) g_pk_hlv = lv_target;
    g_pk_hplv_dirty = 0;
    if (pet_lv_target > 0) g_pk_hplv = pet_lv_target;
    pk_show_edits_text();
    g_pk_refresh_at = GetTickCount() + 900;
    toast("已提交：巅峰模式已执行，结果见游戏内聊天栏");
    invalidate();
}

static void peak_default(void)
{
    char req[320], rep[1024];
    int i;
    g_pk_grow = 0; g_pk_awk = 0; g_pk_ej = 0;
    for (i = 0; i < 6; i++) g_pk_q[i] = 0;
    g_pk_enh = 0;
    g_pk_enh_on = 0;
    g_pk_cs = 0;
    g_pk_cs_on = 0;
    g_pk_enh_free = 0;
    g_pk_cs_free = 0;
    g_pk_hlv_dirty = 0;
    g_pk_hlv = g_pk_level;
    g_pk_hplv_dirty = 0;                                  /* s235 宠物等级恢复为当前 */
    g_pk_hplv = g_pk_pet_has ? g_pk_pet_level : 0;
    g_pk_el_dirty = 0;
    g_pk_el = g_pk_el_cur >= 1 ? g_pk_el_cur : 1;
    pk_show_edits_text();
    if (g_acc_utf8[0]) {
        /* s226：-1 = 关闭（0 现在是 0% 必定失败，不能再当「关」用） */
        _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"peak_apply\",\"account_name\":\"%s\",\"enhance_pct\":-1,\"compose_pct\":-1,\"enhance_free\":false,\"compose_free\":false}", g_acc_utf8);
        req[sizeof(req) - 1] = 0;
        net_req(req, rep, sizeof(rep));
    }
    g_pk_refresh_at = GetTickCount() + 900;
    qlog("peak default restored");
    toast("巅峰模式已恢复默认：全部模块=未选择，强化成功率=关，合成必中率=关");
    invalidate();
}

/* ---------------- 下拉框 ---------------- */
typedef struct { int x, y, w, h; } R4;
static R4 dd_rect(int which)
{
    R4 r;
    switch (which) {
    case 0: r.x = 176; r.y = 101; r.w = 68; r.h = 24; break;
    case 1: r.x = 388; r.y = 101; r.w = 66; r.h = 24; break;
    case 2: r.x = 490; r.y = 101; r.w = 74; r.h = 24; break;
    case 3: r.x = 236; r.y = 101; r.w = 66; r.h = 24; break;
    default: r.x = 236; r.y = 101; r.w = 66; r.h = 24; break;
    }
    return r;
}

static int dd_count_sel(int which, const char ***items, int **sel)
{
    switch (which) {
    case 0: *items = g_part_names; *sel = &g_f_part; return 14;
    case 1: *items = g_rar_names; *sel = &g_f_rar; return 7;
    case 2: *items = g_mat_ptrs; *sel = &g_f_mat; return g_mat_n;
    case 3: *items = g_rar_names; *sel = &g_c_rar; return 7;
    default: *items = g_rar_names; *sel = &g_p_rar; return 7;
    }
}

static void dd_popup_geom(int which, int *px, int *py, int *cols, int *iw, int *ih)
{
    const char **items = NULL;
    int *sel = NULL;
    int n = dd_count_sel(which, &items, &sel);
    R4 b = dd_rect(which);
    int rows;
    *cols = (n > 16) ? 3 : 1;
    *iw = (*cols == 1) ? (b.w < 72 ? 72 : b.w) : 84;
    rows = (n + *cols - 1) / *cols;
    *px = b.x;
    *py = b.y + b.h + 2;
    if (*px + *cols * (*iw) > WIN_W - 8) *px = WIN_W - 8 - *cols * (*iw);
    *ih = rows * 24 + 4;
    if (*py + *ih > WIN_H - 8) *py = WIN_H - 8 - *ih;
    if (*py < 0) *py = 0;
}

static void dd_apply_filter(int which)
{
    if (which <= 2) { filter_eq(); }
    else if (which == 3) { filter_card2(); }
    else { filter_pet(); }
}

/* ---------------- 滚动条 ---------------- */
static int sb_thumb(int page, int *thOut)
{
    int total, h = LIST_H, y = LIST_Y0, visible = LIST_ROWS, th, ty;
    if (page == 0) total = g_eq_vn; else if (page == 1) total = g_card_vn; else total = g_pet_vn;
    if (total <= visible) { if (thOut) *thOut = h - 4; return y + 2; }
    th = h * visible / total;
    if (th < 28) th = 28;
    ty = y + (h - th) * g_scroll[page] / (total - visible);
    if (ty < y) ty = y;
    if (ty > y + h - th) ty = y + h - th;
    if (thOut) *thOut = th;
    return ty;
}

static void paint_scrollbar(HDC dc, int page)
{
    int total = page == 0 ? g_eq_vn : (page == 1 ? g_card_vn : g_pet_vn);
    int th, ty;
    fill_a(dc, SB_X, LIST_Y0, SB_W, LIST_H, RGB(8, 6, 4), 130);
    stroke_box(dc, SB_X, LIST_Y0, SB_W - 1, LIST_H - 1, RGB(74, 58, 36));
    if (total <= LIST_ROWS) return;
    ty = sb_thumb(page, &th);
    fill_box(dc, SB_X + 2, ty, 10, th, RGB(176, 130, 62));
    fill_box(dc, SB_X + 2, ty, 10, 2, RGB(255, 220, 140));
    fill_box(dc, SB_X + 2, ty + th - 2, 10, 2, RGB(104, 72, 30));
}

static void sb_clamp(int page)
{
    int total = page == 0 ? g_eq_vn : (page == 1 ? g_card_vn : g_pet_vn);
    int mx = total - LIST_ROWS;
    if (mx < 0) mx = 0;
    if (g_scroll[page] > mx) g_scroll[page] = mx;
    if (g_scroll[page] < 0) g_scroll[page] = 0;
}

/* ---------------- 绘图：图鉴页 ---------------- */
static void draw_dd_box(HDC dc, int which)
{
    const char **items = NULL;
    int *sel = NULL;
    int n = dd_count_sel(which, &items, &sel);
    R4 b = dd_rect(which);
    const char *txt = (*sel >= 0 && *sel < n) ? items[*sel] : "";
    fill_a(dc, b.x, b.y, b.w, b.h, RGB(26, 19, 14), 235);
    stroke_box(dc, b.x, b.y, b.w - 1, b.h - 1, which == g_dd_open ? C_GOLD : RGB(128, 100, 56));
    text(dc, b.x + 6, b.y, b.w - 22, b.h, txt, RGB(238, 226, 204), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
    {
        int cx = b.x + b.w - 14, cy = b.y + b.h / 2;
        POINT p[3];
        p[0].x = cx; p[0].y = cy - 2;
        p[1].x = cx + 8; p[1].y = cy - 2;
        p[2].x = cx + 4; p[2].y = cy + 3;
        {
            HBRUSH br = CreateSolidBrush(C_GOLD2);
            HGDIOBJ ob = SelectObject(dc, br);
            HGDIOBJ op = SelectObject(dc, GetStockObject(NULL_PEN));
            Polygon(dc, p, 3);
            SelectObject(dc, op);
            SelectObject(dc, ob);
            DeleteObject(br);
        }
    }
}

static void paint_dd_popup(HDC dc)
{
    const char **items = NULL;
    int *sel = NULL;
    int n, cols, iw, ih, px, py, k;
    if (g_dd_open < 0) return;
    n = dd_count_sel(g_dd_open, &items, &sel);
    dd_popup_geom(g_dd_open, &px, &py, &cols, &iw, &ih);
    fill_a(dc, px, py, cols * iw, ih, RGB(18, 12, 9), 244);
    stroke_box(dc, px, py, cols * iw - 1, ih - 1, C_GOLD2);
    for (k = 0; k < n; k++) {
        int row = k / cols, col = k % cols;
        int x = px + col * iw, y = py + 2 + row * 24;
        if (k == *sel) fill_a(dc, x, y, iw, 24, RGB(160, 100, 30), 150);
        text(dc, x + 6, y, iw - 8, 24, items[k], k == *sel ? RGB(255, 232, 170) : RGB(226, 212, 190),
             g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
    }
}

static void paint_header_cell(HDC dc, int x, int w, const char *s)
{
    text(dc, x, LIST_HDR_Y, w, LIST_HDR_H, s, RGB(226, 190, 120), g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
}

static void paint_detail(HDC dc, int x, int y, int w, int h, const char *name, int rarity, const char *attrs,
                         const char *l1, const char *l2, const char *attr_title)
{
    panel_box(dc, x, y, w, h);
    text(dc, x + 14, y + 10, w - 28, 48, name ? name : "", rar_col(rarity), g_f_h2, DT_LEFT | DT_TOP | DT_WORDBREAK | DT_END_ELLIPSIS);
    draw_chip(dc, x + 14, y + 60, g_rar_names[rarity + 1], rar_col(rarity));
    if (l1) text(dc, x + 80, y + 60, w - 92, 20, l1, RGB(214, 198, 168), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
    if (l2) text(dc, x + 14, y + 86, w - 28, 20, l2, RGB(170, 154, 130), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
    grad_h(dc, x + 14, y + 112, w - 28, 1, RGB(150, 112, 56), RGB(60, 44, 24));
    text(dc, x + 14, y + 118, w - 28, 22, attr_title, RGB(240, 204, 124), g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);

    /* 属性列表 */
    {
        const char *p = attrs ? attrs : "";
        int cy = y + 146, lines = 0;
        char seg[220];
        int bottom = y + h - 10;
        if (!*p) {
            text(dc, x + 16, cy, w - 32, 24, "（无附加属性）", C_DIM, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        }
        while (*p && lines < 48) {
            const char *e = strchr(p, ';');
            int n = e ? (int)(e - p) : (int)strlen(p);
            if (n > 200) n = 200;
            memcpy(seg, p, n);
            seg[n] = 0;
            while (n > 0 && (seg[n - 1] == ' ' || seg[n - 1] == '\r')) seg[--n] = 0;
            if (seg[0]) {
                RECT rc;
                int hh;
                rc.left = x + 28; rc.top = cy; rc.right = x + w - 14; rc.bottom = cy + 400;
                SelectObject(dc, g_f_body);
                SetBkMode(dc, TRANSPARENT);
                DrawTextA(dc, seg, -1, &rc, DT_LEFT | DT_TOP | DT_WORDBREAK | DT_NOPREFIX | DT_CALCRECT);
                hh = rc.bottom - rc.top;
                if (hh < 16) hh = 16;
                if (cy + hh > bottom) break;
                fill_box(dc, x + 15, cy + 6, 5, 5, RGB(236, 190, 96));
                SetTextColor(dc, RGB(228, 218, 200));
                rc.top = cy; rc.bottom = cy + hh;
                DrawTextA(dc, seg, -1, &rc, DT_LEFT | DT_TOP | DT_WORDBREAK | DT_NOPREFIX);
                cy += hh + 4;
            }
            if (!e) break;
            p = e + 1;
            lines++;
        }
    }
    /* 右下角暗纹徽记 */
    {
        int cx = x + w - 46, cy = y + h - 46;
        stroke_box(dc, cx, cy, 32, 32, RGB(70, 52, 28));
        draw_emblem(dc, cx + 4, cy + 4, 24);
    }
}

static void paint_eq_page(HDC dc)
{
    int i, n = g_eq_vn, top = g_scroll[0];
    static const int cx[6] = { 22, 202, 260, 304, 358, 446 };
    static const int cw[6] = { 178, 56, 42, 52, 86, 150 };
    static const char *hdr[6] = { "名称", "部位", "等级", "品级", "材质", "职业" };

    /* 筛选行 */
    fill_a(dc, 14, 98, 618, 32, RGB(8, 6, 4), 175);
    text(dc, 16, 101, 28, 24, "名称", C_GOLD, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 146, 101, 28, 24, "部位", C_GOLD2, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 250, 101, 28, 24, "等级", C_GOLD2, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 311, 101, 10, 24, "-", C_GOLD2, g_f_body, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    text(dc, 358, 101, 28, 24, "品级", C_GOLD2, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 460, 101, 28, 24, "材质", C_GOLD2, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    draw_dd_box(dc, 0);
    draw_dd_box(dc, 1);
    draw_dd_box(dc, 2);
    draw_button(dc, 570, 101, 52, 24, "重置", 0);

    /* 列表 */
    panel_box(dc, LIST_X, LIST_HDR_Y, LIST_W, 26 + LIST_H + 4);
    for (i = 0; i < 6; i++) paint_header_cell(dc, cx[i], cw[i], hdr[i]);
    grad_h(dc, LIST_X + 4, LIST_Y0 - 1, LIST_W - 8, 1, RGB(140, 106, 52), RGB(60, 44, 24));
    if (!g_db_ok) {
        text(dc, LIST_X, LIST_Y0 + 120, LIST_W, 30, "未找到 qol_db.txt（应与 DNF.exe 同目录）", C_RED, g_f_body, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    } else if (n == 0) {
        text(dc, LIST_X, LIST_Y0 + 120, LIST_W, 30, "没有符合条件的装备", C_DIM, g_f_body, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    }
    for (i = 0; i < LIST_ROWS; i++) {
        int idx = top + i;
        EqRow *r;
        int y = LIST_Y0 + i * LIST_ROW_H;
        char lb[16];
        if (idx >= n) break;
        r = &g_eq[g_eq_view[idx]];
        if (idx == g_sel[0]) { fill_a(dc, LIST_X + 1, y, LIST_W - 16, LIST_ROW_H, RGB(150, 96, 30), 120); fill_box(dc, LIST_X + 1, y, 3, LIST_ROW_H, RGB(255, 206, 110)); }
        else if (i & 1) fill_a(dc, LIST_X + 1, y, LIST_W - 16, LIST_ROW_H, RGB(8, 6, 4), 64);
        text(dc, cx[0], y, cw[0], LIST_ROW_H, r->name, rar_col(r->rarity), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
        text(dc, cx[1], y, cw[1], LIST_ROW_H, r->part, C_TXT, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
        if (r->lv > 0) { _snprintf(lb, sizeof(lb), "%d", r->lv); lb[sizeof(lb) - 1] = 0; } else lstrcpyA(lb, "—");
        text(dc, cx[2], y, cw[2], LIST_ROW_H, lb, C_TXT, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        text(dc, cx[3], y, cw[3], LIST_ROW_H, g_rar_names[r->rarity + 1], rar_col(r->rarity), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        text(dc, cx[4], y, cw[4], LIST_ROW_H, r->mat, C_TXT, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
        text(dc, cx[5], y, cw[5], LIST_ROW_H, r->job, C_TXT, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
    }
    paint_scrollbar(dc, 0);

    /* 属性详情 */
    if (g_sel[0] >= 0 && g_sel[0] < n) {
        EqRow *r = &g_eq[g_eq_view[g_sel[0]]];
        char l1[128], l2[160];
        if (r->lv > 0) _snprintf(l1, sizeof(l1), "ID %d · 部位 %s · 等级 %d", r->id, r->part, r->lv);
        else _snprintf(l1, sizeof(l1), "ID %d · 部位 %s · 等级 —", r->id, r->part);
        l1[sizeof(l1) - 1] = 0;
        {
            char wb[24];
            _snprintf(wb, sizeof(wb), "%d.%dkg", r->weight / 1000, (r->weight % 1000) / 100);
            wb[sizeof(wb) - 1] = 0;
            _snprintf(l2, sizeof(l2), "职业 %s · 耐久 %d · 重量 %s · 售价 %d", r->job, r->dura, wb, r->price);
        }
        l2[sizeof(l2) - 1] = 0;
        paint_detail(dc, 634, 100, 310, 512, r->name, r->rarity, r->attrs, l1, l2, "装备属性（品级基准值）");
    } else {
        panel_box(dc, 634, 100, 310, 512);
        text(dc, 634, 330, 310, 30, "请在左侧选择一件装备", C_DIM, g_f_body, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    }
}

static void paint_coll_page(HDC dc, int page)
{
    CollRow *rows = (page == 1) ? g_cards : g_pets;
    int *view = (page == 1) ? g_card_view : g_pet_view;
    int n = (page == 1) ? g_card_vn : g_pet_vn;
    int total = (page == 1) ? g_card_n : g_pet_n;
    int top = g_scroll[page];
    const char *title = (page == 1) ? "卡片" : "宠物";
    static const int cx[3] = { 22, 300, 366 };
    static const int cw[3] = { 272, 60, 224 };
    int i;

    fill_a(dc, 14, 98, 618, 32, RGB(8, 6, 4), 175);
    text(dc, 16, 101, 28, 24, "名称", C_GOLD, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 206, 101, 28, 24, "品级", C_GOLD2, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    draw_dd_box(dc, page == 1 ? 3 : 4);
    draw_button(dc, 308, 101, 52, 24, "重置", 0);

    panel_box(dc, LIST_X, LIST_HDR_Y, LIST_W, 26 + LIST_H + 4);
    (void)total;
    text(dc, cx[0], LIST_HDR_Y, cw[0], LIST_HDR_H, "名称", RGB(226, 190, 120), g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, cx[1], LIST_HDR_Y, cw[1], LIST_HDR_H, "品级", RGB(226, 190, 120), g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, cx[2], LIST_HDR_Y, cw[2], LIST_HDR_H, "属性预览", RGB(226, 190, 120), g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    grad_h(dc, LIST_X + 4, LIST_Y0 - 1, LIST_W - 8, 1, RGB(140, 106, 52), RGB(60, 44, 24));
    if (n == 0) {
        char eb[64];
        _snprintf(eb, sizeof(eb), "没有符合条件的%s", title);
        eb[sizeof(eb) - 1] = 0;
        text(dc, LIST_X, LIST_Y0 + 120, LIST_W, 30, eb, C_DIM, g_f_body, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    }
    for (i = 0; i < LIST_ROWS; i++) {
        int idx = top + i;
        CollRow *r;
        int y = LIST_Y0 + i * LIST_ROW_H;
        if (idx >= n) break;
        r = &rows[view[idx]];
        if (idx == g_sel[page]) { fill_a(dc, LIST_X + 1, y, LIST_W - 16, LIST_ROW_H, RGB(150, 96, 30), 120); fill_box(dc, LIST_X + 1, y, 3, LIST_ROW_H, RGB(255, 206, 110)); }
        else if (i & 1) fill_a(dc, LIST_X + 1, y, LIST_W - 16, LIST_ROW_H, RGB(8, 6, 4), 64);
        text(dc, cx[0], y, cw[0], LIST_ROW_H, r->name, rar_col(r->rarity), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
        text(dc, cx[1], y, cw[1], LIST_ROW_H, g_rar_names[r->rarity + 1], rar_col(r->rarity), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        text(dc, cx[2], y, cw[2], LIST_ROW_H, r->attrs, RGB(200, 190, 172), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
    }
    paint_scrollbar(dc, page);

    if (g_sel[page] >= 0 && g_sel[page] < n) {
        CollRow *r = &rows[view[g_sel[page]]];
        char l1[96], l2[96];
        _snprintf(l1, sizeof(l1), "ID %d", r->id);
        l1[sizeof(l1) - 1] = 0;
        if (page == 1 && r->slots && r->slots[0]) {
            _snprintf(l2, sizeof(l2), "可附魔部位 %s", r->slots);
            l2[sizeof(l2) - 1] = 0;
        } else l2[0] = 0;
        paint_detail(dc, 634, 100, 310, 512, r->name, r->rarity, r->attrs, l1, l2[0] ? l2 : NULL,
                     page == 1 ? "卡片附魔属性" : "宠物属性");
    } else {
        panel_box(dc, 634, 100, 310, 512);
        text(dc, 634, 330, 310, 30, page == 1 ? "请在左侧选择一张卡片" : "请在左侧选择一只宠物", C_DIM, g_f_body, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    }
}

/* ---------------- 绘图：深渊燃魂页 ---------------- */
static void paint_abyss_page(HDC dc)
{
    int i;
    int total = g_arate[0] + g_arate[1] + g_arate[2] + g_arate[3];
    static const char *rn[4] = { "普通", "高级", "神器", "史诗" };
    static const int rc[4] = { 0, 1, 3, 4 };
    static const int rowy[4] = { 236, 270, 304, 338 };

    /* ① 全局开关 */
    panel_box(dc, 16, 100, 588, 92);
    text(dc, 30, 104, 300, 24, "① 深渊模式 · 全局开关", C_GOLD, g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 30, 128, 340, 22, "一键完成全部深渊任务，永久获得各地图深渊模式准入资格。", RGB(206, 192, 168), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    if (g_ab_unlocked)
        text(dc, 30, 152, 330, 24, "本角色状态：已开启（永久 · 不可撤销）", C_GREEN, g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    else
        text(dc, 30, 152, 330, 24, g_ab_srv_ok ? "本角色状态：未开启" : "本角色状态：未开启（服务端未连接）", RGB(255, 188, 96), g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);

    if (g_ab_unlocked) draw_button(dc, 392, 126, 200, 40, "已开启 · 不可撤销", 2);
    else draw_button(dc, 392, 126, 200, 40, "一键开启深渊模式", 1);

    /* ② 爆率 */
    panel_box(dc, 16, 198, 588, 206);
    text(dc, 30, 202, 500, 24, "② 深渊装备爆率调整（四档合计 100.0%）", C_GOLD, g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    for (i = 0; i < 4; i++) {
        int y = rowy[i];
        char db[48];
        fill_box(dc, 40, y + 9, 11, 11, rar_col(rc[i]));
        stroke_box(dc, 40, y + 9, 11, 11, RGB(20, 14, 10));
        text(dc, 58, y, 80, 24, rn[i], rar_col(rc[i]), g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        draw_button(dc, 150, y + 2, 26, 22, "-", 0);
        /* 输入框：g_ed_rate[i] 子窗口（182, y+2, 70, 22） */
        stroke_box(dc, 181, y + 1, 72, 24, RGB(150, 118, 64));
        text(dc, 258, y, 18, 24, "%", C_GOLD2, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        draw_button(dc, 276, y + 2, 26, 22, "+", 0);
        {
            char tmp[16];
            rate_fmt(g_rate_default[i], tmp, sizeof(tmp));
            _snprintf(db, sizeof(db), "默认 %s%%", tmp);
            db[sizeof(db) - 1] = 0;
            text(dc, 318, y, 150, 24, db, C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        }
    }
    grad_h(dc, 30, 374, 560, 1, RGB(120, 92, 48), RGB(50, 36, 20));
    {
        char tb[64];
        rate_fmt(total, tb, sizeof(tb));
        text(dc, 30, 378, 100, 22, "当前合计", C_TXT, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        {
            char pb[32];
            _snprintf(pb, sizeof(pb), "%s%%", tb);
            pb[sizeof(pb) - 1] = 0;
            text(dc, 104, 378, 140, 22, pb, total == 1000 ? C_GREEN : C_RED, g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        }
        text(dc, 250, 378, 330, 22, total == 1000 ? "四档爆率合计 100.0%，可保存" : "四档爆率合计须等于 100.0%（100%）", C_DIM, g_f_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    }

    /* ③ 免门票 */
    panel_box(dc, 16, 410, 588, 72);
    text(dc, 30, 414, 300, 24, "③ 免门票模式", C_GOLD, g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    /* s172：改用统一启用键样式（内白方 + 外绿圈），替代原绿色对勾框 */
    draw_check(dc, 40, 446, 20, g_ab_free, 0);
    text(dc, 70, 444, 460, 24, "开启后进入各地图深渊无需深渊门票（不再检查 / 扣除门票）", RGB(228, 216, 196), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    {
        const char *ftxt = !g_ab_free ? "当前：关闭"
                         : (g_ab_free_dirty ? "当前：开启（未保存）" : "当前：开启");
        text(dc, 416, 414, 174, 24, ftxt, g_ab_free ? RGB(255, 200, 120) : C_DIM, g_f_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    }

    /* 右侧插图 + 标语 */
    if (g_ab_dc) StretchBlt(dc, 612, 100, 332, 510, g_ab_dc, 0, 0, g_ab_w, g_ab_h, SRCCOPY);
    else fill_box(dc, 612, 100, 332, 510, RGB(30, 18, 26));
    stroke_box(dc, 612, 100, 331, 509, C_GOLD2);
    fill_a(dc, 613, 542, 330, 67, RGB(8, 5, 4), 170);
    text(dc, 624, 544, 300, 28, "深渊燃魂", RGB(255, 214, 130), g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 624, 570, 310, 18, "开启深渊 · 定制爆率 · 免票畅刷", RGB(226, 200, 160), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 624, 586, 310, 18, "深渊深处，史诗自现", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
}

/* ---------------- 绘图：内辅功能页 ---------------- */
/* s182：7 页签——装备/卡片/宠物三张图鉴合并为「图鉴词典」（页内三个子页 装备/卡片/宠物），新增第 7 页「宠物转化」 */
/* s276c：图鉴词典已移植到 ACT8 一键登录器，管家再移除该模块；剩 4 个页签（内部编号沿用 1..4） */
static const char *g_tab_names[5] = { "", "深渊燃魂", "快捷行囊", "上帝模式", "巅峰模式" };

/* ---------------- 绘图：快捷行囊页（s191：左列收窄到 x≈484 给右列让宽；右侧 连发设置 + 热键分解/出售 各自独立的品质选取框与等级范围） ---------------- */
#define QOL_LX      14                    /* 左列外框 x */
#define QOL_LW      470                   /* 左列外框宽（14..484；s191：630→470，左侧排版左移到红线处，右列留宽） */
#define QOL_HDR_Y   100                   /* 左列标题条 y */
#define QOL_Y0      127                   /* 第 0 行卡片 y */
#define QOL_RH      48                    /* 行距（s276：8 行铺满左栏） */
#define QOL_CH      36                    /* 卡片高 */
#define QOL_CX      (QOL_LX + 4)          /* 卡片 x = 18 */
#define QOL_CW      (QOL_LW - 8)          /* 卡片宽 = 462（18..480） */
#define QOL_PILL_W  144
#define QOL_PILL_L  (QOL_CX + 362)        /* （旧阈值选择器 x，保留宏） */
#define QOL_BTN_X   (QOL_CX + QOL_CW - 104) /* 热键按钮 x = 376（右缘 474） */
#define QOL_BTN_W   98
#define QOL_PILL_R  (QOL_CX + QOL_CW - 150) /* 行 7 自动翻牌 选择器 x = 330（右缘 474） */
#define QOL_TX      494                   /* 右列 x（s191：654→494） */
#define QOL_TW      452                   /* 右列宽（494..946；s191：292→452） */
#define QOL_TY0     150                   /* 连发槽起始 y（s190：46/40 → 40/34，给下方品质框腾位置） */
#define QOL_TS      40                    /* 连发槽行距 */
#define QOL_TH      34                    /* 连发槽卡片高 */
/* s275：连发 12 键（左 1–6 / 右 7–12，两列各 212 宽；行高沿用 40/34，下方品质框位置不动） */
#define QOL_SLOT_COLS    2
#define QOL_SLOT_ROWS    6
#define QOL_SLOT_CW      212
#define QOL_SLOT_GAP     8
#define QOL_SLOT_NUM_W   18
#define QOL_SLOT_KEY_DX  24
#define QOL_KEY_W        82
#define QOL_MS_DX        110
#define QOL_MS_W         48
#define QOL_LED_DX       198
static void qol_slot_rect(int i, int *x, int *y)
{
    int col = i / QOL_SLOT_ROWS, row = i % QOL_SLOT_ROWS;
    *x = QOL_TX + 10 + col * (QOL_SLOT_CW + QOL_SLOT_GAP);
    *y = QOL_TY0 + row * QOL_TS;
}
/* s190：右列下方「热键分解 / 热键出售」各自独立的 品质选取框 + 等级范围（x 506..934，宽 428） */
#define QOL_QX      (QOL_TX + 12)         /* 506 品质块左边界 */
#define QOL_QW      (QOL_TW - 24)         /* 428 品质块宽 */
#define QOL_C1_Y    152                   /* 热键分解块 y（152..241；s276 连发块移走后上移） */
#define QOL_C2_Y    253                   /* 热键出售块 y（253..342） */
#define QOL_POOL_OFS 17                   /* 可选品质行相对块顶偏移（高 20） */
#define QOL_BOX_OFS  39                   /* 选择框相对块顶偏移（高 26） */
#define QOL_BOX_H    26
#define QOL_LV_OFS   67                   /* 等级行相对块顶偏移（高 22） */
#define QOL_CHIP_W   40
#define QOL_CHIP_H   20
#define QOL_POOL_PITCH 77                 /* s191：6 品质位均布 pitch（506 + 5*77 + 40 = 931 <= 934），框内已选同列对齐 */
#define QOL_CHIP_X   QOL_QX               /* 506 池内首个品质 chip x */
#define QOL_LV_ED_W  40
#define QOL_LV_ED1_X (QOL_QX + 34)        /* 540：下限输入框（EDIT 子窗 ID 501 分解 / 503 出售） */
#define QOL_LV_TILDE_X (QOL_LV_ED1_X + QOL_LV_ED_W + 2)      /* 582：~ */
#define QOL_LV_ED2_X (QOL_LV_TILDE_X + 14)                   /* 596：上限输入框（EDIT 子窗 ID 502 分解 / 504 出售） */
#define QOL_LV_UNIT_X (QOL_LV_ED2_X + QOL_LV_ED_W + 2)       /* 638：lv */
#define QOL_LV_HINT_X (QOL_LV_UNIT_X + 18)                   /* 656..934：生效范围提示 */

/* s190：品质 chip 配色（普通白 / 高级蓝 / 稀有紫 / 神器粉 / 史诗金 / 勇者橙） */
static const COLORREF g_grade_col[6] = {
    RGB(238, 234, 226), RGB(118, 176, 255), RGB(198, 138, 255),
    RGB(255, 130, 200), RGB(255, 206, 96), RGB(255, 150, 70)
};

static int qol_pool_chip_x(int gi) { return QOL_CHIP_X + gi * QOL_POOL_PITCH; }
static int qol_box_chip_x(int k)   { return QOL_QX + k * QOL_POOL_PITCH; }   /* s191：框内已选与上方 6 位同列对齐 */

/* 命中：上方可选品质区（6 个固定位）→ 品质下标 0..5；未命中 -1 */
static int qol_pool_chip_at(int x, int y, int y0)
{
    int py = y0 + QOL_POOL_OFS, i;
    if (y < py || y >= py + QOL_CHIP_H) return -1;
    for (i = 0; i < 6; i++) {
        int cx = qol_pool_chip_x(i);
        if (x >= cx && x < cx + QOL_CHIP_W) return i;
    }
    return -1;
}

/* 命中：框内已入框的品质 chip → 品质下标 0..5；未命中 -1 */
static int qol_box_chip_at(int x, int y, int y0, int mask)
{
    int by = y0 + QOL_BOX_OFS + (QOL_BOX_H - QOL_CHIP_H) / 2, i, k = 0;
    if (y < by || y >= by + QOL_CHIP_H) return -1;
    for (i = 0; i < 6; i++) {
        int cx;
        if (!(mask & (1 << i))) continue;
        cx = qol_box_chip_x(k++);
        if (x >= cx && x < cx + QOL_CHIP_W) return i;
    }
    return -1;
}

/* 画品质 chip：state 0=可选（池内未选） 1=池内已入框（变暗） 2=框内（高亮，可点移除） */
static void draw_qol_grade_chip(HDC dc, int x, int y, int gi, int state)
{
    COLORREF gc = g_grade_col[gi];
    if (state == 2) {
        fill_a(dc, x, y, QOL_CHIP_W, QOL_CHIP_H, gc, 70);
        stroke_box(dc, x, y, QOL_CHIP_W - 1, QOL_CHIP_H - 1, gc);
        fill_box(dc, x + 1, y + 1, QOL_CHIP_W - 2, 1, RGB(250, 232, 198));
        text(dc, x, y, QOL_CHIP_W, QOL_CHIP_H, g_grade6[gi], RGB(255, 250, 240), g_f_bold, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    } else if (state == 0) {
        COLORREF bc = RGB(GetRValue(gc) * 6 / 10 + 20, GetGValue(gc) * 6 / 10 + 16, GetBValue(gc) * 6 / 10 + 10);
        fill_box(dc, x, y, QOL_CHIP_W, QOL_CHIP_H, RGB(24, 18, 12));
        stroke_box(dc, x, y, QOL_CHIP_W - 1, QOL_CHIP_H - 1, bc);
        text(dc, x, y, QOL_CHIP_W, QOL_CHIP_H, g_grade6[gi], gc, g_f_body, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    } else {
        fill_box(dc, x, y, QOL_CHIP_W, QOL_CHIP_H, RGB(18, 14, 10));
        stroke_box(dc, x, y, QOL_CHIP_W - 1, QOL_CHIP_H - 1, RGB(66, 56, 42));
        text(dc, x, y, QOL_CHIP_W, QOL_CHIP_H, g_grade6[gi], RGB(100, 90, 76), g_f_body, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    }
}

/* s190：一组「品质选取框 + 等级范围」（热键分解 / 热键出售 各一套）
 *   y0 块顶；title 标题；mask 品质位图；lvmin/lvmax 0=未填（生效范围按 1 / 60 显示） */
static void paint_qol_quality_block(HDC dc, int y0, const char *title, int mask, int lvmin, int lvmax)
{
    int i, k = 0, lo, hi;
    char hint[40];
    /* 标题行（s191：去掉原右侧灰字提示「点品质入框 · 点框内品质移除」——窄面板时被遮挡） */
    text(dc, QOL_QX, y0, QOL_QW, 16, title, C_GOLD, g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    /* 可选品质（6 个固定位；已入框的变暗） */
    for (i = 0; i < 6; i++)
        draw_qol_grade_chip(dc, qol_pool_chip_x(i), y0 + QOL_POOL_OFS, i, (mask & (1 << i)) ? 1 : 0);
    /* 选择框：已入框的品质（可点移除）；空时给占位提示 */
    fill_box(dc, QOL_QX, y0 + QOL_BOX_OFS, QOL_QW, QOL_BOX_H, RGB(14, 10, 7));
    stroke_box(dc, QOL_QX, y0 + QOL_BOX_OFS, QOL_QW - 1, QOL_BOX_H - 1, RGB(150, 118, 64));
    if (mask == 0) {
        text(dc, QOL_QX, y0 + QOL_BOX_OFS, QOL_QW, QOL_BOX_H, "（框内为空 · 点上方品质放入）", RGB(120, 106, 84), g_f_small, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    } else {
        for (i = 0; i < 6; i++) {
            if (!(mask & (1 << i))) continue;
            draw_qol_grade_chip(dc, qol_box_chip_x(k), y0 + QOL_BOX_OFS + (QOL_BOX_H - QOL_CHIP_H) / 2, i, 2);
            k++;
        }
    }
    /* 等级范围：等级 [min] ~ [max] lv（EDIT 子窗覆盖在框上，见 create_edits）；留空 = 1~60 级全部 */
    text(dc, QOL_QX, y0 + QOL_LV_OFS, 34, 22, "等级", C_GOLD2, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    stroke_box(dc, QOL_LV_ED1_X - 1, y0 + QOL_LV_OFS - 1, QOL_LV_ED_W + 2, 24, RGB(150, 118, 64));
    text(dc, QOL_LV_TILDE_X, y0 + QOL_LV_OFS, 14, 22, "~", C_GOLD2, g_f_body, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    stroke_box(dc, QOL_LV_ED2_X - 1, y0 + QOL_LV_OFS - 1, QOL_LV_ED_W + 2, 24, RGB(150, 118, 64));
    text(dc, QOL_LV_UNIT_X, y0 + QOL_LV_OFS, 16, 22, "lv", C_GOLD2, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    lo = lvmin <= 0 ? 1 : lvmin;
    hi = lvmax <= 0 ? 60 : lvmax;
    if (lo > hi) { int t = lo; lo = hi; hi = t; }
    _snprintf(hint, sizeof(hint), "生效 %d~%d 级", lo, hi);
    hint[sizeof(hint) - 1] = 0;
    text(dc, QOL_LV_HINT_X, y0 + QOL_LV_OFS, QOL_QX + QOL_QW - QOL_LV_HINT_X, 22, hint, RGB(170, 156, 132), g_f_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
}

static void paint_qol_page(HDC dc)
{
    int r, i;

    /* ===== 左列：功能模块（8 张卡片，每张都带复选框） ===== */
    text(dc, QOL_LX + 6, QOL_HDR_Y, 120, 24, "快捷行囊", C_GOLD, g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, QOL_LX + 112, QOL_HDR_Y + 2, QOL_LW - 118, 22, "勾选即开启 · 改动自动保存并同步 · 无限负重需重开背包(I)生效", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    grad_h(dc, QOL_LX + 6, QOL_HDR_Y + 25, QOL_LW - 12, 1, RGB(176, 132, 64), RGB(44, 32, 18));

    for (r = 0; r < QOL_ROWS; r++) {
        int cy = QOL_Y0 + r * QOL_RH;
        int on = row_on(r);
        int hov = (g_hover == r);
        char val[32];
        draw_qol_card(dc, QOL_CX, cy, QOL_CW, QOL_CH, on, hov);
        draw_check(dc, QOL_CX + 14, cy + (QOL_CH - 18) / 2, 18, on, hov);
        text(dc, QOL_CX + 44, cy, QOL_BTN_X - 44 - (QOL_CX + 44), QOL_CH, row_label(r),
             on ? RGB(252, 236, 202) : RGB(176, 162, 140), on ? g_f_bold : g_f_body,
             DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        if (row_has_val(r)) {
            row_val_text(r, val, sizeof(val));
            draw_pill(dc, QOL_PILL_R, cy + 5, QOL_PILL_W, 26, val, on, hov);
            /* 两端 ± 热区（见 click_qol：左 28px 上一项 / 右 28px 下一项） */
        } else if (row_has_hotkey(r)) {
            /* 热键绑定按钮（点击后按任意键重绑；再点按钮或点别处取消；绑定即保存） */
            const char *kn = row_hotkey_name(r);
            text(dc, QOL_BTN_X - 44, cy, 38, QOL_CH, "热键", C_DIM, g_f_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
            if (g_hk_cap == r) draw_button(dc, QOL_BTN_X, cy + 5, QOL_BTN_W, 26, "按键…", 1);
            else draw_button(dc, QOL_BTN_X, cy + 5, QOL_BTN_W, 26, (kn && kn[0]) ? kn : "未设置", on ? 0 : 2);
        } else if (r == 7) {
            text(dc, QOL_CX + QOL_CW - 74, cy, 56, QOL_CH, "∞",
                 on ? RGB(255, 226, 150) : RGB(96, 84, 66), g_f_title, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
        }
    }
    /* 左列底部说明（3 行；s191b：文案缩短到 448 宽内完整显示，行距 19 避免粘连） */
    text(dc, QOL_LX + 8, QOL_Y0 + QOL_ROWS * QOL_RH + 3, QOL_LW - 22, 18, "· 热键分解 / 出售：按右侧品质框 + 等级范围，处理背包装备（遵循游戏规则）", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, QOL_LX + 8, QOL_Y0 + QOL_ROWS * QOL_RH + 22, QOL_LW - 22, 18, "· 点上方品质入框，点框内品质移除；等级 = 需求等级，留空 = 1~60 级全部", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, QOL_LX + 8, QOL_Y0 + QOL_ROWS * QOL_RH + 41, QOL_LW - 22, 18, "· 顺图 = 按住热键 + 方向键（1–4），必强制换房（无视有怪）", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);

    /* ===== 右列：热键分解 / 热键出售 各自独立的品质选取框与等级范围（s276：连发设置已移至一键登录器） ===== */
    panel_box(dc, QOL_TX, 100, QOL_TW, 252);
    text(dc, QOL_TX + 12, 104, QOL_TW - 24, 26, "热键分解 / 热键出售 · 品质与等级", C_GOLD, g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, QOL_TX + 12, 130, QOL_TW - 24, 18, "点上方品质入框 · 点框内品质移除 · 等级留空 = 1~60 级", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    paint_qol_quality_block(dc, QOL_C1_Y, "热键分解 · 品质", g_disj_mask & 63, g_disj_lv_min, g_disj_lv_max);
    paint_qol_quality_block(dc, QOL_C2_Y, "热键出售 · 品质", g_sell_mask & 63, g_sell_lv_min, g_sell_lv_max);
    text(dc, QOL_TX + 12, 366, QOL_TW - 24, 18, "· 连发设置（12 键）已移至「ACT8 一键登录器 → 管家功能 → 连发设置」", RGB(206, 192, 168), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, QOL_TX + 12, 386, QOL_TW - 24, 18, "· FPS 计数板已移至「ACT8 一键登录器 → 管家功能 → FPS计数板」", RGB(206, 192, 168), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
}

/* ---------------- 绘图：上帝模式页（page 5） ---------------- */
#define GOD_COL0_X    40
#define GOD_COL1_X    336
#define GOD_ROW_Y0    174
#define GOD_ROW_H     48
#define GOD_ROWS      7
#define GOD_BTN_UP_DX 100
#define GOD_BTN_DN_DX 140
#define GOD_BTN_W     36
#define GOD_BTN_H     30
#define GOD_EDIT_DX   184
#define GOD_EDIT_W    70
#define GOD_EDIT_H    30
#define GOD_UNIT_DX   258
#define GOD_IMM_X     668
#define GOD_IMM_Y     140
#define GOD_IMM_SIZE  28
#define GOD_KEY_X     718
#define GOD_KEY_Y     300
#define GOD_KEY_W     160
#define GOD_KEY_H     44

static int god_edit_dirty(void)
{
    int i;
    if ((g_god_immune_edit ? 1 : 0) != g_god_immune) return 1;
    if (g_god_key_edit != g_god_key) return 1;
    for (i = 0; i < GOD_N; i++)
        if (g_god_val_edit[i] != g_god_val[i] || g_god_dir_edit[i] != g_god_dir[i]) return 1;
    return 0;
}

static void paint_god_page(HDC dc)
{
    int p, i, r, col, x0, y, nz_saved = 0;

    /* ② 角色面板属性赋能（左列 624x512） */
    panel_box(dc, 16, 100, 624, 512);
    text(dc, 30, 104, 420, 24, "② 角色面板属性赋能（14 项）", C_GOLD, g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    if (g_god_locked)
        text(dc, 30, 128, 600, 18, "活动67「天界的神力」开启中：管家上帝模式属性已锁定（修改无法保存且不生效）", RGB(255, 150, 104), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    else
        text(dc, 30, 128, 600, 18, "选择 增加/减少 并填数值（带 % 按 1% 计）→ 点「保存设置」实时写入当前角色并永久生效", RGB(206, 192, 168), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    for (col = 0; col < 2; col++) {
        x0 = col == 0 ? GOD_COL0_X : GOD_COL1_X;
        text(dc, x0, 150, 96, 20, "属性", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        text(dc, x0 + GOD_BTN_UP_DX, 150, GOD_BTN_W * 2 + 4, 20, "增减", C_DIM, g_f_small, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        text(dc, x0 + GOD_EDIT_DX, 150, GOD_EDIT_W, 20, "数值", C_DIM, g_f_small, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        text(dc, x0 + GOD_UNIT_DX, 150, 30, 20, "单位", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    }
    for (p = 0; p < GOD_SHOW_N; p++) {
        int v, d, nz, sup;
        i = g_god_show[p];
        v = g_god_val_edit[i]; d = g_god_dir_edit[i]; nz = v != 0;
        sup = g_god_support[i];
        col = p / GOD_ROWS; r = p % GOD_ROWS;
        x0 = col == 0 ? GOD_COL0_X : GOD_COL1_X;
        y = GOD_ROW_Y0 + r * GOD_ROW_H;
        if (r & 1) fill_a(dc, x0 - 6, y, 292, GOD_ROW_H, RGB(8, 6, 4), 70);
        if (sup == 1) {
            /* 随 力量/智力 自动换算：不单独填写 */
            text(dc, x0, y, 96, GOD_ROW_H, g_god_names[i], RGB(170, 156, 132), g_f_god, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
            draw_button(dc, x0 + GOD_BTN_UP_DX, y + 7, GOD_BTN_W, GOD_BTN_H, "增", 2);
            draw_button(dc, x0 + GOD_BTN_DN_DX, y + 7, GOD_BTN_W, GOD_BTN_H, "减", 2);
            stroke_box(dc, x0 + GOD_EDIT_DX - 1, y + 6, GOD_EDIT_W + 2, GOD_EDIT_H + 2, RGB(80, 70, 58));
            text(dc, x0 + GOD_EDIT_DX, y, GOD_EDIT_W, GOD_ROW_H, "自动", RGB(150, 138, 118), g_f_body, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        } else {
            text(dc, x0, y, 96, GOD_ROW_H, g_god_names[i], nz ? RGB(255, 224, 150) : C_TXT, g_f_god, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
            draw_button(dc, x0 + GOD_BTN_UP_DX, y + 7, GOD_BTN_W, GOD_BTN_H, "增", (d > 0 && nz) ? 1 : 0);
            draw_button(dc, x0 + GOD_BTN_DN_DX, y + 7, GOD_BTN_W, GOD_BTN_H, "减", (d < 0) ? 1 : 0);
            /* 数值输入框：g_ed_god[i] 子窗口 (x0+GOD_EDIT_DX, y+7, 70, 30) */
            stroke_box(dc, x0 + GOD_EDIT_DX - 1, y + 6, GOD_EDIT_W + 2, GOD_EDIT_H + 2, nz ? RGB(196, 150, 80) : RGB(110, 88, 54));
            if (g_god_pct[i]) text(dc, x0 + GOD_UNIT_DX, y, 30, GOD_ROW_H, "%", C_GOLD2, g_f_god, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        }
    }
    grad_h(dc, 30, 520, 596, 1, RGB(120, 92, 48), RGB(50, 36, 20));
    text(dc, 30, 524, 600, 18, "· 面板值 = 原始基础 + 装备 + 调整量；改数值重新保存即覆盖，不会叠加；带 % 按 1% 计", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 30, 544, 600, 18, "· 力量/智力/HP 等不能减成负数，抗性可为负；不符合规则时保存会被拦截并弹窗说明原因", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 30, 564, 600, 18, "· 物理攻击 / 魔法攻击 已去除（随 力量 / 智力 自动换算，不单独填数值）", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 30, 584, 600, 18, "· 客户端本地计算项（攻速/移速/暴击/防御/命中/僵直/属强/城镇移速）不提供调整", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);

    /* ① 无限霸体（s186：由「免疫伤害」改名；服务端效果不变） */
    panel_box(dc, 652, 100, 292, 132);
    text(dc, 664, 104, 270, 24, "① 无限霸体", C_GOLD, g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    {
        int on = g_god_immune_edit;
        /* s172：启用键统一为「内白方 + 外绿圈」样式（与各页复选框同款） */
        fill_a(dc, GOD_IMM_X, GOD_IMM_Y, GOD_IMM_SIZE, GOD_IMM_SIZE, on ? RGB(58, 176, 98) : RGB(28, 22, 16), 240);
        stroke_box(dc, GOD_IMM_X, GOD_IMM_Y, GOD_IMM_SIZE - 1, GOD_IMM_SIZE - 1, on ? RGB(150, 240, 170) : RGB(126, 108, 78));
        if (on) fill_box(dc, GOD_IMM_X + 8, GOD_IMM_Y + 8, 12, 12, RGB(255, 255, 255));
        text(dc, GOD_IMM_X + 38, GOD_IMM_Y - 2, 96, 32, "无限霸体", C_TXT, g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        {
            int dirty = (on ? 1 : 0) != g_god_immune;
            const char *st = on ? (dirty ? "开启（未保存）" : "开启") : (dirty ? "关闭（未保存）" : "关闭");
            text(dc, 800, GOD_IMM_Y - 2, 132, 32, st, on ? RGB(255, 200, 120) : (dirty ? RGB(255, 170, 110) : C_DIM), g_f_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
        }
    }
    text(dc, 664, 176, 274, 18, "进副本自动喝「无限霸体药水」：", RGB(206, 192, 168), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 664, 194, 274, 18, "获得 999 分钟霸体（药水放快捷栏1）；", RGB(206, 192, 168), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 664, 212, 274, 18, "且致命伤不死亡并瞬间回满 HP / MP", RGB(206, 192, 168), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);

    /* ③ 一键秒杀 */
    panel_box(dc, 652, 242, 292, 370);
    text(dc, 664, 246, 270, 24, "③ 一键秒杀 · 热键", C_GOLD, g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 664, 270, 270, 18, "点热键→按任意键绑定，Esc 取消", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    if (g_god_capture) draw_button(dc, GOD_KEY_X, GOD_KEY_Y, GOD_KEY_W, GOD_KEY_H, "按键…", 1);
    else draw_button(dc, GOD_KEY_X, GOD_KEY_Y, GOD_KEY_W, GOD_KEY_H, g_god_key_edit ? g_god_key_edit_name : "未设置", g_god_key_edit ? 0 : 2);
    {
        char sb[96];
        if (g_god_key_edit) {
            int saved = (g_god_key_edit == g_god_key);
            _snprintf(sb, sizeof(sb), "当前：%s%s", g_god_key_edit_name, saved ? "（已保存）" : "（未保存）");
        } else lstrcpynA(sb, "当前：未设置（未生效）", sizeof(sb));
        sb[sizeof(sb) - 1] = 0;
        text(dc, 664, 350, 272, 20, sb, g_god_key_edit ? (g_god_key_edit == g_god_key ? C_GREEN : RGB(255, 200, 120)) : C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    }
    grad_h(dc, 664, 378, 268, 1, RGB(120, 92, 48), RGB(50, 36, 20));
    text(dc, 664, 384, 272, 18, "说明：", C_GOLD, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 664, 408, 272, 18, "· 按下热键 → 秒杀当前房间所有怪物（含领主）", RGB(206, 192, 168), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 664, 432, 272, 18, "· 仅在副本战斗房间内有效，城镇/过图无效", RGB(206, 192, 168), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 664, 456, 272, 18, "· 热键与开关需点「保存设置」后才生效", RGB(206, 192, 168), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 664, 480, 272, 18, "· 属性调整永久保存，重登/重启后仍然生效", RGB(206, 192, 168), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 664, 504, 272, 18, "· 带 % 的属性以 1% 为单位（填 5 = +5%）", RGB(206, 192, 168), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, 664, 528, 272, 18, "· 「恢复默认设置」：无限霸体=关，14 项调整=0", RGB(206, 192, 168), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    grad_h(dc, 664, 556, 268, 1, RGB(120, 92, 48), RGB(50, 36, 20));
    for (p = 0; p < GOD_SHOW_N; p++) {
        i = g_god_show[p];
        if (g_god_support[i] == 0 && g_god_val[i] != 0) nz_saved++;
    }
    {
        char sb2[96];
        if (g_god_locked) {
            text(dc, 664, 562, 272, 20, "活动67「天界的神力」开启中", RGB(255, 190, 110), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
            text(dc, 664, 584, 272, 20, "管家属性已锁定：无法保存且不生效", RGB(255, 140, 100), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        } else {
            _snprintf(sb2, sizeof(sb2), "已保存生效：无限霸体 %s · 属性调整 %d 项", g_god_immune ? "开" : "关", nz_saved);
            sb2[sizeof(sb2) - 1] = 0;
            text(dc, 664, 562, 272, 20, sb2, (g_god_immune || nz_saved) ? C_GREEN : C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
            if (god_edit_dirty())
                text(dc, 664, 584, 272, 20, "有未保存的修改 —— 点左下「保存设置」生效", RGB(255, 176, 96), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
            else
                text(dc, 664, 584, 272, 20, "当前界面与服务端已保存状态一致", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        }
    }
}

/* 阈值超限弹窗（保存被拦截 / 服务端拒绝时显示；点任意处或「知道了」关闭） */
static void paint_god_alert(HDC dc)
{
    int i, bx = 150, by = 150, bw = 660, bh = 310;
    fill_a(dc, 0, 0, WIN_W, WIN_H, RGB(0, 0, 0), 160);
    fill_box(dc, bx, by, bw, bh, RGB(28, 14, 10));   /* 不透明底：盖住面板内容（EDIT 子窗在弹窗期间隐藏） */
    stroke_box(dc, bx, by, bw - 1, bh - 1, RGB(255, 176, 96));
    stroke_box(dc, bx + 2, by + 2, bw - 5, bh - 5, RGB(140, 84, 40));
    text(dc, bx + 24, by + 12, bw - 48, 30, "以下数值不符合游戏数值规则，无法保存", RGB(255, 200, 130), g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    grad_h(dc, bx + 24, by + 46, bw - 48, 1, RGB(180, 130, 70), RGB(70, 46, 24));
    for (i = 0; i < g_god_alert_n && i < 8; i++)
        text(dc, bx + 26, by + 54 + i * 24, bw - 48, 22, g_god_alert_lines[i], RGB(255, 226, 196), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, bx + 26, by + bh - 76, bw - 48, 20, "请按提示修改对应数值（或切换 增加/减少）后重新点「保存设置」", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    draw_button(dc, bx + bw - 168, by + bh - 48, 140, 32, "知道了", 1);
}

/* ---------------- 绘图：巅峰模式页（page 6，2026-12-22 s161；页签位于上帝模式旁） ---------------- */
#define PK_LX      14
#define PK_LW      630
#define PK_RX      650
#define PK_RW      296
/* ---- s212 刻度尺控件（模块1 角色等级 1–60 / s235 宠物等级 1..pet_max；模块4/5 0–100%） ---- */
#define PK_LV_MAX  60                       /* s240 角色等级上限（模块1 角色刻度尺 1–60） */
#define PK_SL_H    40                       /* 刻度尺总高：轨道+滑块+刻度线+数字 */
#define PK_SL1_X   (PK_LX + 30)             /* 模块1 刻度尺 x=44 */
#define PK_SL1_W   572                      /* 模块1 刻度尺宽（角色 1–60 级；宠物 1..max） */
#define PK_SL1_Y   182                      /* s240 模块1 角色等级刻度尺顶部 y（182..222） */
#define PK_PET_HD_Y 224                     /* s240 宠物信息行 y（224..244；s241 与「宠物升级」同行，左对齐首字与角色等级对齐） */
#define PK_M1_INFO_X 444                    /* s241 模块1 角色/宠物信息行共用左起点：与「角色升级」「宠物升级」同行，两条信息首字对齐（距「级（1–60）」约 18px） */
#define PK_PET_HD_H 20
#define PK_PET_ED_Y 246                     /* s240 宠物目标等级框 y（246..272） */
#define PK_PET_SL_Y 274                     /* s240 宠物等级刻度尺顶部 y（274..314） */
#define PK_M1_FOOT_Y 315                    /* s240 模块1 底部提示行 y（315..331；s243 起该说明行不再绘制） */
#define PK_M2_DIV_Y  318                    /* s243 模块1/2 分隔线 y（模块1 说明行已移除，模块2 上移并放大） */
#define PK_M2_TITLE_Y 322                   /* s243 模块2 标题/当前职业行 y（322..346） */
#define PK_SL2_X   (PK_RX + 22)             /* 模块4/5 刻度尺 x=672 */
#define PK_SL2_W   252                      /* 模块4/5 刻度尺宽（0–100%，每 10% 一档） */
/* s212/s235 模块1：顶部数值框（刻度尺正上方居中；滑块中心 44+286=330 → 框 294..366） + 下方刻度尺 */
#define PK_LV_ED_X 294
#define PK_LV_ED_Y 154
#define PK_LV_ED_W 72
#define PK_LV_ED_H 26
/* s212 模块4/5：数值框（% 框，刻度尺正上方居中；滑块中心 672+126=798 → 框 766..830） */
#define PK_MQ_ED_W 64
#define PK_MQ_ED_H 24
#define PK_M4_ED_X (PK_RX + 116)
#define PK_M4_ED_Y (PK_M4_Y + 30)
#define PK_M5_ED_X PK_M4_ED_X
#define PK_M5_ED_Y (PK_M5_Y + 30)
/* s246 模块2：瞬间专职 · 极速觉醒 —— 方案F「开屏拱门 · 扇形展开」（按左列面板 630×250 协调）
 *   底部中心 = 未转职基础职业（小框 98×30，字 16）；
 *   四条职业线自底部中心向两翼扇形展开：外侧转职（剑魂/阿修罗）低于内侧转职（鬼泣/狂战士），
 *   各转职再沿同一条斜向上外展线连接自己的觉醒（剑圣/弑魂/狱血魔神/大暗黑天），整体左右镜像对称。
 *   红道沿 鬼剑士→转职→觉醒 整段铺满；未选中一律白字金框，选中转职=神器粉，选中觉醒=史诗金。 */
#define PK_TREE_CX     329                  /* 左列面板水平中心：14 + 630/2 = 329 */
#define PK_TREE_BASE_Y 582                  /* 基础职业中心 y（567..597；下方留 15px） */
#define PK_TREE_OUT_Y  506                  /* 外侧初次转职中心 y（剑魂 / 阿修罗） */
#define PK_TREE_IN_Y   458                  /* 内侧初次转职中心 y（鬼泣 / 狂战士） */
#define PK_TREE_OUTA_Y 424                  /* 外侧一次觉醒中心 y（剑圣 / 大暗黑天） */
#define PK_TREE_INA_Y  370                  /* 内侧一次觉醒中心 y（弑魂 / 狱血魔神；上沿 351） */
#define PK_TREE_OUT_DX 172                  /* 外侧转职距中轴水平偏移 → x=157 / 501 */
#define PK_TREE_IN_DX  62                   /* 内侧转职距中轴水平偏移 → x=267 / 391 */
#define PK_TREE_OUTA_DX 242                 /* 外侧觉醒距中轴水平偏移 → x=87 / 571 */
#define PK_TREE_INA_DX 122                  /* 内侧觉醒距中轴水平偏移 → x=207 / 451 */
#define PK_TA_W        130                  /* 一次觉醒节点宽（最大） */
#define PK_TA_H        38                   /* 一次觉醒节点高 */
#define PK_TJ_W        114                  /* 初次转职节点宽（中转） */
#define PK_TJ_H        34                   /* 初次转职节点高 */
#define PK_TN_CW       98                   /* 基础职业中心节点宽（最小） */
#define PK_TN_CH       30                   /* 基础职业中心节点高 */
/* 右列：模块3 完成任务 / 模块4 强化必成 / 模块5 合成必中 / 模块6 副职业专职（s212 重排 y 坐标：98..612） */
#define PK_M3_Y    98
#define PK_M3_H    120      /* 98..218 */
#define PK_M4_Y    224
#define PK_M4_H    120      /* 224..344 */
#define PK_M5_Y    348
#define PK_M5_H    120      /* 348..468 */
#define PK_M6_Y    472
#define PK_M6_H    140      /* 472..612 */
#define PK_M4_SL_Y (PK_M4_Y + 58)           /* 282..322 */
#define PK_M5_SL_Y (PK_M5_Y + 58)           /* 406..446 */
#define PK_Q_Y0    125
#define PK_Q_DY    25
#define PK_Q_CX    142          /* s187：任务 6 项改左3右3两列 */
/* s187 模块6 副职业专职：2x2 选框 + [-] [等级框] [+]（s212 上移压缩） */
#define PK_EJ_Y0   502
#define PK_EJ_DY   22
#define PK_EJ_CX   142
#define PK_EJ_LV_Y 548
#define PK_EJ_MN_X (PK_RX + 14)
#define PK_EJ_ED_X (PK_RX + 46)
#define PK_EJ_ED_Y (PK_EJ_LV_Y + 1)
#define PK_EJ_ED_W 54
#define PK_EJ_ED_H 24
#define PK_EJ_PL_X (PK_EJ_ED_X + PK_EJ_ED_W + 8)
#define PK_EJ_STEP_W 28
#define PK_EJ_STEP_H 26

/* s246 转职树（方案F 扇形展开）：节点中心坐标（i=1..4；leaf=0 转职 / leaf=1 一次觉醒）
 *   i=1 剑魂/剑圣（外左），i=2 鬼泣/弑魂（内左），i=3 狂战士/狱血魔神（内右），i=4 阿修罗/大暗黑天（外右） */
static void pk_tree_node_c(int i, int leaf, int *cx, int *cy)
{
    int dx, y;
    if (i == 1)      { dx = -PK_TREE_OUTA_DX; y = leaf ? PK_TREE_OUTA_Y : PK_TREE_OUT_Y; }
    else if (i == 2) { dx = -PK_TREE_INA_DX;  y = leaf ? PK_TREE_INA_Y  : PK_TREE_IN_Y; }
    else if (i == 3) { dx =  PK_TREE_INA_DX;  y = leaf ? PK_TREE_INA_Y  : PK_TREE_IN_Y; }
    else             { dx =  PK_TREE_OUTA_DX; y = leaf ? PK_TREE_OUTA_Y : PK_TREE_OUT_Y; }
    /* 转职节点用较近的水平偏移（外 172 / 内 62），觉醒节点用更外展的水平偏移（外 242 / 内 122） */
    if (!leaf) dx = (i == 1) ? -PK_TREE_OUT_DX : (i == 2) ? -PK_TREE_IN_DX : (i == 3) ? PK_TREE_IN_DX : PK_TREE_OUT_DX;
    *cx = PK_TREE_CX + dx;
    *cy = y;
}

/* s236 圆角胶囊填充（RoundRect；r=圆角直径） */
static void pk_rr_fill(HDC dc, int x, int y, int w, int h, int r, COLORREF c)
{
    HBRUSH br = CreateSolidBrush(c);
    HGDIOBJ ob = SelectObject(dc, br);
    HGDIOBJ op = SelectObject(dc, GetStockObject(NULL_PEN));
    RoundRect(dc, x, y, x + w, y + h, r, r);
    SelectObject(dc, op);
    SelectObject(dc, ob);
    DeleteObject(br);
}

/* s236 圆角描边（width=线宽） */
static void pk_rr_stroke(HDC dc, int x, int y, int w, int h, int r, COLORREF c, int width)
{
    HPEN p = CreatePen(PS_SOLID, width, c);
    HGDIOBJ op = SelectObject(dc, p);
    HGDIOBJ ob = SelectObject(dc, GetStockObject(NULL_BRUSH));
    RoundRect(dc, x, y, x + w, y + h, r, r);
    SelectObject(dc, ob);
    SelectObject(dc, op);
    DeleteObject(p);
}

/* s243 圆角区域竖向渐变填充（先裁剪成圆角胶囊，再作竖向渐变，避免矩形外溢） */
static void pk_rr_grad_v(HDC dc, int x, int y, int w, int h, int r, COLORREF c0, COLORREF c1)
{
    HRGN rgn;
    int os;
    if (w <= 0 || h <= 0) return;
    rgn = CreateRoundRectRgn(x, y, x + w + 1, y + h + 1, r, r);
    os = SaveDC(dc);
    SelectClipRgn(dc, rgn);
    grad_v(dc, x, y, w, h, c0, c1);
    RestoreDC(dc, os);
    DeleteObject(rgn);
}

/* s243 统一节点绘制（中心基础职业 / 4 初次转职 / 4 一次觉醒共用同一套框体与字型）：
 *   state=0 未选中/基础职业：纯白字 + 亮金双线框（与中心「鬼剑士」完全同款）
 *   state=1 已选初次转职：神器粉字 + 粉框 + 粉色光晕
 *   state=2 已选一次觉醒：史诗金字 + 金框 + 金色光晕 */
static void pk_badge(HDC dc, int cx, int cy, int w, int h, int state, const char *label, HFONT font)
{
    int x = cx - w / 2, y = cy - h / 2, r = h;
    COLORREF frame, tc, glow, top, bot, inner;
    if (state == 1) {
        frame = RGB(255, 130, 200); tc = RGB(255, 130, 200);
        glow = RGB(104, 36, 72); top = RGB(94, 30, 62); bot = RGB(38, 12, 28); inner = RGB(136, 62, 106);
    } else if (state == 2) {
        frame = RGB(255, 206, 96); tc = RGB(255, 206, 96);
        glow = RGB(112, 80, 26); top = RGB(90, 64, 20); bot = RGB(38, 26, 8); inner = RGB(146, 108, 44);
    } else {
        frame = RGB(236, 198, 120); tc = RGB(255, 255, 255);
        glow = RGB(44, 32, 18); top = RGB(60, 45, 26); bot = RGB(22, 16, 10); inner = RGB(104, 80, 44);
    }
    if (state) {
        /* s246 方案F 红晕：选中节点外圈铺三层红焰光晕（与红道同款高亮），内框仍按神器粉 / 史诗金区分 */
        pk_rr_fill(dc, x - 7, y - 7, w + 14, h + 14, r + 14, RGB(70, 13, 9));
        pk_rr_stroke(dc, x - 5, y - 5, w + 10, h + 10, r + 10, RGB(132, 22, 16), 5);
        pk_rr_stroke(dc, x - 3, y - 3, w + 6, h + 6, r + 6, RGB(219, 40, 28), 3);
        pk_rr_stroke(dc, x - 1, y - 1, w + 2, h + 2, r + 2, RGB(255, 108, 78), 2);
        pk_rr_fill(dc, x - 2, y - 2, w + 4, h + 4, r + 4, RGB(44, 10, 8));
    } else {
        pk_rr_fill(dc, x - 4, y - 4, w + 8, h + 8, r + 8, glow);
    }
    pk_rr_grad_v(dc, x, y, w, h, r, top, bot);
    pk_rr_stroke(dc, x, y, w - 1, h - 1, r, frame, 2);
    pk_rr_stroke(dc, x + 4, y + 4, w - 9, h - 9, r - 8, inner, 1);
    text(dc, x, y, w, h, label, tc, font, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
}

/* s243 金框胶囊标签（划线处统一改成「圈住的金闪闪」样式：亮金双线圆角框 + 亮金文字，与转职树框体同款） */
static void pk_gold_pill(HDC dc, int x, int y, int w, int h, const char *label, HFONT font)
{
    int r = h;
    pk_rr_fill(dc, x - 2, y - 2, w + 4, h + 4, r + 4, RGB(54, 39, 20));
    pk_rr_grad_v(dc, x, y, w, h, r, RGB(64, 47, 27), RGB(25, 18, 11));
    pk_rr_stroke(dc, x, y, w - 1, h - 1, r, RGB(240, 200, 116), 2);
    pk_rr_stroke(dc, x + 3, y + 3, w - 7, h - 7, r - 6, RGB(118, 90, 48), 1);
    text(dc, x, y, w, h, label, RGB(255, 228, 152), font, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
}

/* s236 转职树连线：粗线段（HPEN 宽度） */
static void pk_line_w(HDC dc, int x1, int y1, int x2, int y2, COLORREF c, int width)
{
    HPEN p = CreatePen(PS_SOLID, width, c);
    HGDIOBJ op = SelectObject(dc, p);
    MoveToEx(dc, x1, y1, NULL);
    LineTo(dc, x2, y2);
    SelectObject(dc, op);
    DeleteObject(p);
}

/* s236 转职树连线（双色分层）：底槽暗金 + 中线亮金；active=1 时红道铺满（外焰暗红 + 亮红芯 + 高光） */
static void pk_tree_link(HDC dc, int x1, int y1, int x2, int y2, int active)
{
    if (active) {
        pk_line_w(dc, x1, y1, x2, y2, RGB(74, 13, 10), 10);
        pk_line_w(dc, x1, y1, x2, y2, RGB(156, 24, 18), 7);
        pk_line_w(dc, x1, y1, x2, y2, RGB(255, 78, 56), 4);
        pk_line_w(dc, x1, y1, x2, y2, RGB(255, 190, 156), 2);
        pk_line_w(dc, x1, y1, x2, y2, RGB(255, 238, 214), 1);
    } else {
        pk_line_w(dc, x1, y1, x2, y2, RGB(18, 13, 9), 6);
        pk_line_w(dc, x1, y1, x2, y2, RGB(72, 57, 38), 4);
        pk_line_w(dc, x1, y1, x2, y2, RGB(142, 116, 76), 1);
    }
}

/* s212 刻度尺绘制：x..x+w 为轨道范围；y 为刻度尺顶部（总高 PK_SL_H）
 *   y+0..+20 轨道与滑块；y+15..+25 刻度线；y+24..+40 刻度数字
 *   vmin..vmax 值域；tick 小刻度步长；lbl_step 数字标注步长（vmin/vmax 始终标注） */
static void pk_draw_slider(HDC dc, int x, int y, int w, int vmin, int vmax, int val, int tick, int lbl_step)
{
    int kx, v, cy = y + 10;
    char b[8];
    if (val < vmin) val = vmin;
    if (val > vmax) val = vmax;
    kx = pk_sl_knob_x(x, w, vmin, vmax, val);
    /* 轨道底槽 */
    fill_box(dc, x, cy - 4, w + 1, 9, RGB(24, 18, 12));
    stroke_box(dc, x, cy - 4, w, 8, RGB(104, 82, 52));
    /* 已选区（左→滑块）：金色渐变 */
    if (kx > x + 1) grad_h(dc, x + 1, cy - 3, kx - x - 1, 7, RGB(118, 82, 34), RGB(228, 170, 80));
    /* 刻度线 + 数字 */
    for (v = vmin; v <= vmax; v++) {
        int tx, big;
        if (v != vmin && v != vmax && (v % tick) != 0) continue;
        tx = pk_sl_knob_x(x, w, vmin, vmax, v);
        big = (v == vmin || v == vmax || (v % lbl_step) == 0);
        fill_box(dc, tx, cy + 5, 1, big ? 10 : 6, big ? RGB(206, 178, 112) : RGB(126, 102, 66));
        if (big) {
            _snprintf(b, sizeof(b), "%d", v); b[sizeof(b) - 1] = 0;
            text(dc, tx - 16, cy + 14, 33, 16, b, RGB(214, 190, 140), g_f_small, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        }
    }
    /* 滑块：亮金方块 + 描边 + 顶部高光 */
    grad_v(dc, kx - 6, cy - 10, 13, 20, RGB(255, 236, 184), RGB(198, 138, 54));
    stroke_box(dc, kx - 6, cy - 10, 12, 19, RGB(112, 80, 36));
    fill_box(dc, kx - 4, cy - 8, 9, 2, RGB(255, 248, 214));
}

static int pk_dirty(void)
{
    int i, n;
    if (g_pk_grow || g_pk_awk || g_pk_ej) return 1;
    for (i = 0; i < 6; i++) if (g_pk_q[i]) return 1;
    if (g_pk_enh_on != g_pk_enh_on_saved || g_pk_cs_on != g_pk_cs_on_saved) return 1;
    if (g_pk_enh_free != g_pk_enh_free_saved || g_pk_cs_free != g_pk_cs_free_saved) return 1;   /* s238 免金币免材料 */
    if (g_pk_enh_on && g_pk_enh != g_pk_enh_saved) return 1;
    if (g_pk_cs_on && g_pk_cs != g_pk_cs_saved) return 1;
    n = pk_edit_n(0);
    if (g_pk_hlv_dirty && n != g_pk_level) return 1;
    if (g_pk_pet_has && g_pk_hplv_dirty && pk_edit_n(4) != g_pk_pet_level) return 1;   /* s235 宠物等级 */
    if (g_pk_el_dirty && pk_edit_n(1) != (g_pk_el_cur >= 1 ? g_pk_el_cur : 1)) return 1;
    return 0;
}

/* 保存摘要（左列底部「保存后将执行」第 1 行：等级 ｜ 宠物等级 ｜ 职业 ｜ 任务；s235 加宠物） */
static void pk_summary_text(char *out, int n)
{
    char lv[40], pet[48], career[64], quest[48];
    int lvn = pk_edit_n(0), nq = 0, i;
    if (lvn >= 1 && lvn <= 60 && lvn != g_pk_level) _snprintf(lv, sizeof(lv), "等级 %d→%d", g_pk_level, lvn);
    else if (lvn < 1 || lvn > 60) _snprintf(lv, sizeof(lv), "等级：输入无效");
    else _snprintf(lv, sizeof(lv), "等级不变");
    if (g_pk_pet_has) {
        int pn = pk_edit_n(4);
        if (pn >= 1 && pn <= g_pk_pet_max && pn != g_pk_pet_level) _snprintf(pet, sizeof(pet), "宠物 %d→%d", g_pk_pet_level, pn);
        else if (pn < 1 || pn > g_pk_pet_max) _snprintf(pet, sizeof(pet), "宠物：输入无效");
        else _snprintf(pet, sizeof(pet), "宠物不变");
    } else _snprintf(pet, sizeof(pet), "宠物：未穿戴");
    if (g_pk_grow && g_pk_awk) _snprintf(career, sizeof(career), "%s → %s", g_pk_jobn[g_pk_grow - 1], g_pk_awkn[g_pk_awk - 1]);
    else if (g_pk_grow) _snprintf(career, sizeof(career), "转职 → %s", g_pk_jobn[g_pk_grow - 1]);
    else if (g_pk_awk) _snprintf(career, sizeof(career), "觉醒 → %s", g_pk_awkn[g_pk_awk - 1]);
    else _snprintf(career, sizeof(career), "职业不变");
    for (i = 1; i < 6; i++) if (g_pk_q[i]) nq++;
    if (g_pk_q[0]) _snprintf(quest, sizeof(quest), "任务：全部");
    else if (nq > 0) _snprintf(quest, sizeof(quest), "任务：%d 项", nq);
    else _snprintf(quest, sizeof(quest), "任务：不执行");
    lv[sizeof(lv) - 1] = 0; pet[sizeof(pet) - 1] = 0; career[sizeof(career) - 1] = 0; quest[sizeof(quest) - 1] = 0;
    _snprintf(out, n, "%s ｜ %s ｜ %s ｜ %s", lv, pet, career, quest);
    out[n - 1] = 0;
}

/* 保存摘要第 2 行：强化成功率 ｜ 合成必中率 ｜ 副职业（s187 模块6；s212 改百分比） */
static void pk_summary_text2(char *out, int n)
{
    char enh[48], cs[48], ex[48];
    if (g_pk_enh_on) _snprintf(enh, sizeof(enh), "强化成功率：%d%%%s", g_pk_enh, g_pk_enh_free ? "（免金币材料）" : "");
    else _snprintf(enh, sizeof(enh), "强化成功率：关%s", g_pk_enh_free ? "（免金币材料）" : "");
    if (g_pk_cs_on) _snprintf(cs, sizeof(cs), "合成必中率：%d%%%s", g_pk_cs, g_pk_cs_free ? "（免金币材料）" : "");
    else _snprintf(cs, sizeof(cs), "合成必中率：关%s", g_pk_cs_free ? "（免金币材料）" : "");
    if (g_pk_ej) _snprintf(ex, sizeof(ex), "副职业：%s Lv%d", pk_ej_name(g_pk_ej), pk_edit_n(1));
    else _snprintf(ex, sizeof(ex), "副职业不变");
    enh[sizeof(enh) - 1] = 0; cs[sizeof(cs) - 1] = 0; ex[sizeof(ex) - 1] = 0;
    _snprintf(out, n, "%s ｜ %s ｜ %s", enh, cs, ex);
    out[n - 1] = 0;
}

static void paint_peak_page(HDC dc)
{
    int i, x, y;
    char buf[260];
    /* s242 本页临时换用 ACT8宋体（正版字库）：离开本函数前恢复其它页签的微软雅黑 */
    HGDIOBJ sv_h2 = g_f_h2, sv_bold = g_f_bold, sv_body = g_f_body, sv_small = g_f_small;
    ensure_peak_fonts();
    g_f_h2 = g_f_pk_h2; g_f_bold = g_f_pk_bold; g_f_body = g_f_pk_body; g_f_small = g_f_pk_small;

    /* ===== 左列：模块1 快速练级 / 模块2 瞬间专职 · 极速觉醒 ===== */
    panel_box(dc, PK_LX, 98, PK_LW, 514);
    text(dc, PK_LX + 14, 100, 220, 26, "巅峰模式", C_GOLD, g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    grad_h(dc, PK_LX + 14, 126, PK_LW - 28, 1, RGB(176, 132, 64), RGB(44, 32, 18));

    /* ---- 模块1 快速练级（s243：统一 16px 模块标题；角色升级/宠物升级改金框胶囊标签；移除底部说明行） ---- */
    text(dc, PK_LX + 16, 130, 260, 24, "模块1 · 快速练级", C_GOLD, g_f_pk_title, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    /* s235/s243 角色升级：金框胶囊标签 + 数值框 + 刻度尺 1–60；右侧信息行与标签同行 */
    {
        int n = pk_edit_n(0), bad = (n < 1 || n > 60);
        pk_gold_pill(dc, PK_LX + 14, PK_LV_ED_Y, 78, PK_LV_ED_H, "角色升级", g_f_bold);
        if (g_pk_charname[0])
            _snprintf(buf, sizeof(buf), "角色等级 Lv%d 上限%d（%s）", g_pk_level, PK_LV_MAX, g_pk_charname);
        else
            _snprintf(buf, sizeof(buf), "角色等级 Lv%d 上限%d", g_pk_level, PK_LV_MAX);
        buf[sizeof(buf) - 1] = 0;
        text(dc, PK_M1_INFO_X, PK_LV_ED_Y, PK_LX + PK_LW - 14 - PK_M1_INFO_X, PK_LV_ED_H, buf, RGB(255, 226, 150), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        stroke_box(dc, PK_LV_ED_X - 1, PK_LV_ED_Y - 1, PK_LV_ED_W + 2, PK_LV_ED_H + 2, bad ? RGB(220, 110, 90) : RGB(196, 150, 80));
        text(dc, PK_LV_ED_X + PK_LV_ED_W + 6, PK_LV_ED_Y, 82, PK_LV_ED_H, "级 1–60", C_TXT, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        if (bad) _snprintf(buf, sizeof(buf), "需 1–60");
        else if (n == g_pk_level) _snprintf(buf, sizeof(buf), "当前等级");
        else _snprintf(buf, sizeof(buf), "→ Lv%d", n);
        buf[sizeof(buf) - 1] = 0;
        text(dc, PK_LX + 104, PK_LV_ED_Y, 172, PK_LV_ED_H, buf, bad ? RGB(255, 130, 110) : (n == g_pk_level ? C_DIM : RGB(160, 220, 150)), g_f_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
        pk_draw_slider(dc, PK_SL1_X, PK_SL1_Y, PK_SL1_W, 1, 60, n, 10, 10);
    }
    /* s235/s240/s241/s243 宠物升级：金框胶囊标签 + 信息行 + 数值框 ID404 + 刻度尺 1..pet_max */
    {
        pk_gold_pill(dc, PK_LX + 14, PK_PET_HD_Y - 2, 78, 24, "宠物升级", g_f_bold);
        if (g_pk_pet_has) {
            _snprintf(buf, sizeof(buf), "宠物等级 Lv%d 上限%d（%s）", g_pk_pet_level, g_pk_pet_max, g_pk_pet_name[0] ? g_pk_pet_name : "出战宠物");
            buf[sizeof(buf) - 1] = 0;
            text(dc, PK_M1_INFO_X, PK_PET_HD_Y, PK_LX + PK_LW - 14 - PK_M1_INFO_X, PK_PET_HD_H, buf, RGB(255, 226, 150), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        } else {
            text(dc, PK_M1_INFO_X, PK_PET_HD_Y, PK_LX + PK_LW - 14 - PK_M1_INFO_X, PK_PET_HD_H, "宠物等级：未穿戴", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        }
        if (!g_pk_pet_has) {
            text(dc, PK_LX + 92, PK_PET_ED_Y, 528, PK_LV_ED_H, "未穿戴出战宠物 —— 穿戴宠物后可调整宠物等级（1–50 级，上限随物种）", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        } else {
            int pn = pk_edit_n(4), pbad = (pn < 1 || pn > g_pk_pet_max);
            stroke_box(dc, PK_LV_ED_X - 1, PK_PET_ED_Y - 1, PK_LV_ED_W + 2, PK_LV_ED_H + 2, pbad ? RGB(220, 110, 90) : RGB(196, 150, 80));
            _snprintf(buf, sizeof(buf), "级 1–%d", g_pk_pet_max); buf[sizeof(buf) - 1] = 0;
            text(dc, PK_LV_ED_X + PK_LV_ED_W + 6, PK_PET_ED_Y, 82, PK_LV_ED_H, buf, C_TXT, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
            if (pbad) _snprintf(buf, sizeof(buf), "需 1–%d", g_pk_pet_max);
            else if (pn == g_pk_pet_level) _snprintf(buf, sizeof(buf), "当前等级");
            else _snprintf(buf, sizeof(buf), "→ Lv%d", pn);
            buf[sizeof(buf) - 1] = 0;
            text(dc, PK_LX + 104, PK_PET_ED_Y, 172, PK_LV_ED_H, buf, pbad ? RGB(255, 130, 110) : (pn == g_pk_pet_level ? C_DIM : RGB(160, 220, 150)), g_f_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
            pk_draw_slider(dc, PK_SL1_X, PK_PET_SL_Y, PK_SL1_W, 1, g_pk_pet_max, pn, 5, 10);
        }
    }

    grad_h(dc, PK_LX + 14, PK_M2_DIV_Y, PK_LW - 28, 1, RGB(176, 132, 64), RGB(44, 32, 18));

    /* ---- 模块2 瞬间专职 · 极速觉醒（s246：方案F 开屏拱门·扇形展开；左右镜像对称，红道沿整条分支铺满） ---- */
    text(dc, PK_LX + 16, PK_M2_TITLE_Y, 420, 24, "模块2 · 瞬间专职 · 极速觉醒", C_GOLD, g_f_pk_title, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    _snprintf(buf, sizeof(buf), "当前：%s", g_pk_class[0] ? g_pk_class : g_pk_base); buf[sizeof(buf) - 1] = 0;
    /* s247：去掉窄金框胶囊（会把「鬼剑士 → 阿修罗 → 大暗黑天」两端裁掉），改为无框右对齐整行显示 */
    text(dc, PK_LX + 220, PK_M2_TITLE_Y, PK_LW - 234, 24, buf, RGB(255, 226, 150), g_f_pk_body, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    {
        int gx, gy, ax, ay;
        /* s247：模块2 只按角色【当前职业】点亮（服务端 peak_status），不再跟随未保存的点击预览：
         *   鬼剑士（grow=0）→ 全不亮；初次转职 → 该转职亮红晕/粉框；已觉醒（awakening=1）→ 同分支转职 + 觉醒一起亮，红道铺满整条分支。 */
        int showG = (g_pk_srv_grow >= 1 && g_pk_srv_grow <= PK_N) ? g_pk_srv_grow : 0;
        int showA = (showG && g_pk_srv_awk) ? showG : 0;
        /* 底槽：鬼剑士→4 个转职（斜线扇形展开）+ 各转职→其一次觉醒（同方向继续外展） */
        for (i = 1; i <= PK_N; i++) {
            pk_tree_node_c(i, 0, &gx, &gy);
            pk_tree_link(dc, PK_TREE_CX, PK_TREE_BASE_Y, gx, gy, 0);
            pk_tree_node_c(i, 1, &ax, &ay);
            pk_tree_link(dc, gx, gy, ax, ay, 0);
        }
        /* 红道铺满：鬼剑士→所选转职；选了觉醒则继续沿转职→觉醒铺满 */
        if (showG >= 1 && showG <= PK_N) {
            pk_tree_node_c(showG, 0, &gx, &gy);
            pk_tree_link(dc, PK_TREE_CX, PK_TREE_BASE_Y, gx, gy, 1);
            if (showA == showG) {
                pk_tree_node_c(showG, 1, &ax, &ay);
                pk_tree_link(dc, gx, gy, ax, ay, 1);
            }
        }
        /* 中心节点：未转职基础职业（白字 16 + 亮金双线框，尺寸最小） */
        pk_badge(dc, PK_TREE_CX, PK_TREE_BASE_Y, PK_TN_CW, PK_TN_CH, 0, g_pk_base, g_f_pk_center);
        /* 4 个初次转职（114×34，字 18）+ 4 个一次觉醒（130×38，字 24）：
         * 未选中一律与中心「鬼剑士」同款白字金框；选中转职=神器粉，选中觉醒=史诗金，外圈红晕 */
        for (i = 1; i <= PK_N; i++) {
            int onG = (showG == i), onA = (showA == i && showG == i);
            pk_tree_node_c(i, 0, &gx, &gy);
            pk_badge(dc, gx, gy, PK_TJ_W, PK_TJ_H, onG ? 1 : 0, g_pk_jobn[i - 1], g_f_pk_node);
            pk_tree_node_c(i, 1, &ax, &ay);
            pk_badge(dc, ax, ay, PK_TA_W, PK_TA_H, onA ? 2 : 0, g_pk_awkn[i - 1][0] ? g_pk_awkn[i - 1] : "（无）", g_f_pk_awk);
        }
    }

    /* s243：模块2 下方摘要/保存提示区（原划线打叉内容）整体移除，让位给放大后的转职树 */

    /* ===== 右列：模块3 完成任务 / 模块4 强化必成 / 模块5 合成必中 / 模块6 副职业专职（s187） ===== */
    panel_box(dc, PK_RX, PK_M3_Y, PK_RW, PK_M3_H);
    text(dc, PK_RX + 12, PK_M3_Y + 4, 260, 24, "模块3 · 完成任务", C_GOLD, g_f_pk_title, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    {
        static const char *qnames[6] = { "全部任务", "主线任务", "支线任务", "每日任务", "重复任务", "成就任务" };
        for (i = 0; i < 6; i++) {
            int col = i / 3, row = i % 3;           /* s187：左3右3 两列 */
            x = PK_RX + 14 + col * PK_Q_CX;
            y = PK_Q_Y0 + row * PK_Q_DY;
            draw_check(dc, x, y, 18, g_pk_q[i], 0);
            text(dc, x + 24, y - 3, 112, 24, qnames[i], g_pk_q[i] ? RGB(255, 232, 170) : C_TXT, g_pk_q[i] ? g_f_bold : g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        }
    }
    /* s243：模块3 底部说明行移除 */

    /* ---- 模块4 强化必成（s212：刻度尺 0–100% + 正上方数值框；s226：启用复选框；s243：去说明仅保留活动锁定状态） ---- */
    panel_box(dc, PK_RX, PK_M4_Y, PK_RW, PK_M4_H);
    text(dc, PK_RX + 12, PK_M4_Y + 4, 190, 24, "模块4 · 强化必成", C_GOLD, g_f_pk_title, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    draw_check(dc, PK_RX + 212, PK_M4_Y + 6, 18, g_pk_enh_on, 0);
    text(dc, PK_RX + 236, PK_M4_Y + 4, 56, 24, "启用", g_pk_enh_on ? RGB(255, 232, 170) : C_TXT, g_pk_enh_on ? g_f_bold : g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    stroke_box(dc, PK_M4_ED_X - 1, PK_M4_ED_Y - 1, PK_MQ_ED_W + 2, PK_MQ_ED_H + 2, RGB(196, 150, 80));
    text(dc, PK_RX + 18, PK_M4_ED_Y, 96, PK_MQ_ED_H, "成功率", g_pk_enh_on ? RGB(255, 232, 170) : C_TXT, g_pk_enh_on ? g_f_bold : g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, PK_M4_ED_X + PK_MQ_ED_W + 4, PK_M4_ED_Y, 30, PK_MQ_ED_H, "%", RGB(255, 226, 150), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    pk_draw_slider(dc, PK_SL2_X, PK_M4_SL_Y, PK_SL2_W, 0, 100, g_pk_enh, 5, 10);
    /* s238/s243 底部行：免金币免材料复选框（活动 60 开启中锁定不可改）；未锁定不再显示说明 */
    {
        int fchk = (!g_pk_enh_locked && g_pk_enh_free) ? 1 : 0;
        draw_check(dc, PK_RX + 12, PK_M4_Y + 101, 16, fchk, 0);
        text(dc, PK_RX + 32, PK_M4_Y + 100, 90, 18, "免金币免材料", g_pk_enh_locked ? RGB(120, 106, 84) : (fchk ? RGB(255, 232, 170) : C_TXT), fchk ? g_f_bold : g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        if (g_pk_enh_locked)
            text(dc, PK_RX + 118, PK_M4_Y + 100, 166, 18, "· 活动60开启中·锁定", C_DIM, g_f_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    }

    /* ---- 模块5 合成必中（s212：刻度尺 0–100% + 正上方数值框；s226：启用复选框；s243：去说明仅保留活动锁定状态） ---- */
    panel_box(dc, PK_RX, PK_M5_Y, PK_RW, PK_M5_H);
    text(dc, PK_RX + 12, PK_M5_Y + 4, 190, 24, "模块5 · 合成必中", C_GOLD, g_f_pk_title, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    draw_check(dc, PK_RX + 212, PK_M5_Y + 6, 18, g_pk_cs_on, 0);
    text(dc, PK_RX + 236, PK_M5_Y + 4, 56, 24, "启用", g_pk_cs_on ? RGB(255, 232, 170) : C_TXT, g_pk_cs_on ? g_f_bold : g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    stroke_box(dc, PK_M5_ED_X - 1, PK_M5_ED_Y - 1, PK_MQ_ED_W + 2, PK_MQ_ED_H + 2, RGB(196, 150, 80));
    text(dc, PK_RX + 18, PK_M5_ED_Y, 96, PK_MQ_ED_H, "必中率", g_pk_cs_on ? RGB(255, 232, 170) : C_TXT, g_pk_cs_on ? g_f_bold : g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, PK_M5_ED_X + PK_MQ_ED_W + 4, PK_M5_ED_Y, 30, PK_MQ_ED_H, "%", RGB(255, 226, 150), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    pk_draw_slider(dc, PK_SL2_X, PK_M5_SL_Y, PK_SL2_W, 0, 100, g_pk_cs, 5, 10);
    /* s238/s243 底部行：免金币免材料复选框（活动 59 开启中锁定不可改）；未锁定不再显示说明 */
    {
        int fchk = (!g_pk_cs_locked && g_pk_cs_free) ? 1 : 0;
        draw_check(dc, PK_RX + 12, PK_M5_Y + 101, 16, fchk, 0);
        text(dc, PK_RX + 32, PK_M5_Y + 100, 90, 18, "免金币免材料", g_pk_cs_locked ? RGB(120, 106, 84) : (fchk ? RGB(255, 232, 170) : C_TXT), fchk ? g_f_bold : g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        if (g_pk_cs_locked)
            text(dc, PK_RX + 118, PK_M5_Y + 100, 166, 18, "· 活动59开启中·锁定", C_DIM, g_f_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    }

    /* ---- 模块6 副职业专职（s187）：附魔师 / 炼金术师 / 分解师 / 控偶师 四选一 + [-] [等级框] [+] ---- */
    panel_box(dc, PK_RX, PK_M6_Y, PK_RW, PK_M6_H);
    text(dc, PK_RX + 12, PK_M6_Y + 4, 180, 24, "模块6 · 副职业专职", C_GOLD, g_f_pk_title, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    if (g_pk_ej_cur >= 1)
        _snprintf(buf, sizeof(buf), "当前：%s Lv%d", pk_ej_name(g_pk_ej_cur), g_pk_ej_cur == 3 ? g_pk_eml_cur : g_pk_el_cur);
    else
        _snprintf(buf, sizeof(buf), "当前：未专职");
    buf[sizeof(buf) - 1] = 0;
    pk_gold_pill(dc, PK_RX + PK_RW - 12 - 112, PK_M6_Y + 3, 112, 24, buf, g_f_small);
    {
        for (i = 1; i <= 4; i++) {
            int col = (i - 1) % 2, row = (i - 1) / 2;
            int ej = (i == 1) ? 1 : (i == 2) ? 2 : (i == 3) ? 3 : 4;   /* 行序：附魔师 / 炼金术师 / 分解师 / 控偶师 */
            int on = (g_pk_ej == ej);
            x = PK_RX + 16 + col * PK_EJ_CX;
            y = PK_EJ_Y0 + row * PK_EJ_DY;
            draw_check(dc, x, y, 18, on, 0);
            text(dc, x + 24, y - 3, 100, 24, pk_ej_name(ej), on ? RGB(255, 232, 170) : C_TXT, on ? g_f_bold : g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        }
    }
    {
        int el = pk_edit_n(1);
        int bad = (el < 1 || el > 11);
        draw_button(dc, PK_EJ_MN_X, PK_EJ_LV_Y, PK_EJ_STEP_W, PK_EJ_STEP_H, "-", 0);
        stroke_box(dc, PK_EJ_ED_X - 1, PK_EJ_ED_Y - 1, PK_EJ_ED_W + 2, PK_EJ_ED_H + 2, bad ? RGB(220, 110, 90) : RGB(196, 150, 80));
        draw_button(dc, PK_EJ_PL_X, PK_EJ_LV_Y, PK_EJ_STEP_W, PK_EJ_STEP_H, "+", 0);
        text(dc, PK_EJ_PL_X + PK_EJ_STEP_W + 6, PK_EJ_LV_Y, 90, PK_EJ_STEP_H, "级（1–11）", C_TXT, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        if (g_pk_ready && g_pk_level < 60 && !bad)
            text(dc, PK_RX + 180, PK_EJ_LV_Y, 110, PK_EJ_STEP_H, "需角色≥60级", RGB(255, 130, 110), g_f_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
        else if (bad)
            text(dc, PK_RX + 180, PK_EJ_LV_Y, 110, PK_EJ_STEP_H, "等级 1–11", RGB(255, 130, 110), g_f_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    }
    /* s243：模块6 底部两行说明移除 */
    g_f_h2 = sv_h2; g_f_bold = sv_bold; g_f_body = sv_body; g_f_small = sv_small;   /* s242 恢复其它页签字体 */
}

/* 巅峰模式弹窗（无效等级 / 职业不符 / 觉醒等级不足）：点任意处或「知道了」关闭 */
static void paint_peak_alert(HDC dc)
{
    int i, bx = 170, by = 170, bw = 620, bh = 250;
    /* s242 弹窗同样换用 ACT8宋体，保证与巅峰页一致 */
    HGDIOBJ sv_h2 = g_f_h2, sv_bold = g_f_bold, sv_body = g_f_body, sv_small = g_f_small;
    ensure_peak_fonts();
    g_f_h2 = g_f_pk_h2; g_f_bold = g_f_pk_bold; g_f_body = g_f_pk_body; g_f_small = g_f_pk_small;
    fill_a(dc, 0, 0, WIN_W, WIN_H, RGB(0, 0, 0), 160);
    fill_box(dc, bx, by, bw, bh, RGB(20, 12, 24));
    stroke_box(dc, bx, by, bw - 1, bh - 1, RGB(220, 150, 255));
    stroke_box(dc, bx + 2, by + 2, bw - 5, bh - 5, RGB(110, 64, 140));
    text(dc, bx + 24, by + 12, bw - 48, 30, "巅峰模式 · 操作被拦截（无法生效）", RGB(236, 196, 255), g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    grad_h(dc, bx + 24, by + 46, bw - 48, 1, RGB(180, 130, 220), RGB(70, 36, 90));
    for (i = 0; i < g_pk_alert_n && i < 5; i++)
        text(dc, bx + 26, by + 58 + i * 26, bw - 48, 24, g_pk_alert_lines[i], RGB(255, 226, 246), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, bx + 26, by + bh - 62, bw - 48, 20, "请按提示修改后重试（点任意处关闭）", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    draw_button(dc, bx + bw - 168, by + bh - 44, 140, 30, "知道了", 1);
    g_f_h2 = sv_h2; g_f_bold = sv_bold; g_f_body = sv_body; g_f_small = sv_small;
}

/* ================= s162 稀有装扮兑换券 · 自选兑换窗 =================
 * 右键背包里的稀有装扮兑换券(2681594) → 服务端 CMD47 只把角色置为 rarePending（不扣券）→
 * 本内辅每 1.2s 调 rare_peek，pending=true 时自动弹出本窗：
 *   选套装（按角色职业检索 ACT8 实有稀有装扮：鬼剑士 4 套 / 其他职业稀有克隆）→ 选部位（8 部位）→
 *   选属性（equ [avatar select ability] 列表）→「确认兑换」发 rare_apply → 服务端 /gm qol rare idx=N;opt=M
 *   扣 1 张券并发放（属性序号写入 Durability，无期限）。「取消」发 rare_cancel（不扣券）。 */
#define RV_MAXSET  4
#define RV_MAXI    40
#define RV_MAXO    80
#define RV_VIEW    8
#define RV_BX      120
#define RV_BY      72
#define RV_BW      720
#define RV_BH      530
#define RV_TABY    (RV_BY + 50)
#define RV_TABH    30
#define RV_LIST_X  (RV_BX + 24)
#define RV_LIST_Y  (RV_BY + 104)
#define RV_LIST_W  356
#define RV_ROW_H   30
#define RV_OPT_X   (RV_BX + 392)
#define RV_OPT_W   304
#define RV_OPT_Y   (RV_LIST_Y + 32)
#define RV_OPT_H   288
#define RV_PREV_Y  (RV_LIST_Y + 294)
#define RV_BTN_Y   (RV_BY + RV_BH - 52)
static int   g_rv_open = 0;
static int   g_rv_have = 0;
static int   g_rv_setn = 0;
static int   g_rv_pps = 8;
static int   g_rv_n = 0;
static char  g_rv_sets[RV_MAXSET][64];
static char  g_rv_name[RV_MAXI][64];
static char  g_rv_optxt[RV_MAXI][RV_MAXO][40];
static int   g_rv_optn[RV_MAXI];
static int   g_rv_set = 0;
static int   g_rv_idx = 0;
static int   g_rv_opt = 0;
static int   g_rv_oscroll = 0;
static DWORD g_rv_poll_last = 0;
static DWORD g_rv_busy_until = 0;
static DWORD g_rv_opened_at = 0;
static char  g_rv_base[32] = "";
static char  g_rv_u8[16384];
static char  g_rv_tmp1[8192], g_rv_tmp2[8192], g_rv_tmp3[8192];

static int rv_u8_to_gbk(const char *src, char *dst, int n)
{
    static wchar_t wbuf[4096];
    int wl;
    dst[0] = 0;
    if (!src || !*src || n <= 1) return 0;
    wl = MultiByteToWideChar(CP_UTF8, 0, src, -1, wbuf, 4096);
    if (wl <= 0) { lstrcpynA(dst, src, n); return 0; }
    WideCharToMultiByte(CP_ACP, 0, wbuf, -1, dst, n, NULL, NULL);
    dst[n - 1] = 0;
    return 1;
}

/* 取 JSON 字符串值原文（UTF-8，不转义；用于长字段 set_names/item_names/item_opts） */
static int rv_json_raw(const char *rep, const char *key, char *out, int n)
{
    char pat[48], *p, *q;
    int len;
    out[0] = 0;
    _snprintf(pat, sizeof(pat), "\"%s\":\"", key);
    pat[sizeof(pat) - 1] = 0;
    p = strstr((char *)rep, pat);
    if (!p) return 0;
    p += strlen(pat);
    q = strchr(p, '"');
    if (!q) return 0;
    len = (int)(q - p);
    if (len > n - 1) len = n - 1;
    memcpy(out, p, len); out[len] = 0;
    return 1;
}

/* 按分隔符原地切分，写入 out[][64]；返回段数 */
static int rv_split_into(char *s, char sep, char (*out)[64], int maxn)
{
    int n = 0;
    char *p = s;
    while (p && *p && n < maxn) {
        char *q = strchr(p, sep);
        if (q) *q = 0;
        lstrcpynA(out[n], p, 64);
        n++;
        p = q ? q + 1 : NULL;
    }
    return n;
}

static int rv_fetch_status(void)
{
    char req[320], rep[16384];
    int i;
    if (!g_acc_utf8[0]) return 0;
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"rare_status\",\"account_name\":\"%s\"}", g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) {
        qlog("rare status failed: %s", rep);
        return 0;
    }
    g_rv_have = pk_json_int(rep, "have", g_rv_have);
    pk_json_str(rep, "base_name", g_rv_base, sizeof(g_rv_base));
    g_rv_setn = 0; g_rv_n = 0;
    for (i = 0; i < RV_MAXI; i++) g_rv_optn[i] = 0;
    if (rv_json_raw(rep, "set_names", g_rv_u8, sizeof(g_rv_u8))) {
        rv_u8_to_gbk(g_rv_u8, g_rv_tmp1, sizeof(g_rv_tmp1));
        g_rv_setn = rv_split_into(g_rv_tmp1, '~', g_rv_sets, RV_MAXSET);
    }
    if (rv_json_raw(rep, "item_names", g_rv_u8, sizeof(g_rv_u8))) {
        rv_u8_to_gbk(g_rv_u8, g_rv_tmp2, sizeof(g_rv_tmp2));
        g_rv_n = rv_split_into(g_rv_tmp2, ';', g_rv_name, RV_MAXI);
    }
    if (rv_json_raw(rep, "item_opts", g_rv_u8, sizeof(g_rv_u8))) {
        char *p;
        rv_u8_to_gbk(g_rv_u8, g_rv_tmp3, sizeof(g_rv_tmp3));
        p = g_rv_tmp3;
        for (i = 0; i < g_rv_n && p && *p; i++) {
            char *semi = strchr(p, ';');
            int k = 0;
            char *q = p;
            if (semi) *semi = 0;
            while (q && *q && k < RV_MAXO) {
                char *t = strchr(q, '~');
                if (t) *t = 0;
                lstrcpynA(g_rv_optxt[i][k], q, 40);
                k++;
                q = t ? t + 1 : NULL;
            }
            g_rv_optn[i] = k;
            p = semi ? semi + 1 : NULL;
        }
    }
    g_rv_pps = (g_rv_setn > 0 && g_rv_n > 0) ? (g_rv_n / g_rv_setn) : 8;
    if (g_rv_pps <= 0) g_rv_pps = 8;
    return g_rv_n > 0;
}

static void rv_open_dialog(void)
{
    if (!rv_fetch_status()) { qlog("rare open failed: catalog empty"); return; }
    g_rv_open = 1;
    g_rv_set = 0; g_rv_idx = 0; g_rv_opt = 0; g_rv_oscroll = 0;
    g_rv_opened_at = GetTickCount();
    qlog("rare dialog open: sets=%d n=%d pps=%d have=%d base=%s first=%s",
         g_rv_setn, g_rv_n, g_rv_pps, g_rv_have, g_rv_base, g_rv_n > 0 ? g_rv_name[0] : "");
    sync_edit_vis();
    invalidate();
}

/* 轻量轮询：pending=true 且窗口未开 → 自动呼出管家并弹出兑换窗 */
static void rare_peek(void)
{
    char req[320], rep[512];
    int pending;
    DWORD now = GetTickCount();
    if (!g_acc_utf8[0]) return;
    if (g_rv_busy_until && (int)(now - g_rv_busy_until) < 0) return;   /* 刚确认/取消：等队列指令执行完再查 */
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"rare_peek\",\"account_name\":\"%s\"}", g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) return;
    pending = strstr(rep, "\"pending\":true") != NULL;
    g_rv_have = pk_json_int(rep, "have", g_rv_have);
    if (pending && !g_rv_open) {
        if (!g_visible) {
            g_visible = 1;
            qlog("rare popup: auto show panel");
        }
        rv_open_dialog();
    } else if (!pending && g_rv_open && (DWORD)(now - g_rv_opened_at) > 4000) {
        qlog("rare dialog auto close: pending cleared");
        g_rv_open = 0;
        sync_edit_vis();
        invalidate();
    }
}

static void rv_confirm(void)
{
    char req[384], rep[512];
    if (g_rv_n <= 0 || g_rv_idx < 0 || g_rv_idx >= g_rv_n) { toast("未选择要兑换的装扮"); return; }
    if (g_rv_have <= 0) { toast("背包里没有稀有装扮兑换券"); return; }
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"rare_apply\",\"account_name\":\"%s\",\"idx\":%d,\"opt\":%d}",
              g_acc_utf8, g_rv_idx, g_rv_opt);
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) {
        qlog("rare apply failed: %s", rep);
        toast("提交失败：服务端未响应或角色不在线");
        return;
    }
    qlog("rare apply ok: idx=%d set=%d opt=%d name=%s", g_rv_idx, g_rv_set, g_rv_opt, g_rv_name[g_rv_idx]);
    g_rv_open = 0;
    g_rv_busy_until = GetTickCount() + 2500;
    sync_edit_vis();
    toast("已提交兑换：结果见游戏内聊天栏");
    invalidate();
}

static void rv_cancel(void)
{
    char req[320], rep[256];
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"rare_cancel\",\"account_name\":\"%s\"}", g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    net_req(req, rep, sizeof(rep));
    qlog("rare cancel");
    g_rv_open = 0;
    g_rv_busy_until = GetTickCount() + 1500;
    sync_edit_vis();
    toast("已取消兑换（未消耗兑换券）");
    invalidate();
}

static void rv_click(int x, int y)
{
    int i, bw;
    bw = g_rv_setn > 0 ? (RV_BW - 48 - (g_rv_setn - 1) * 8) / g_rv_setn : 160;
    /* 套装按钮 */
    if (y >= RV_TABY && y < RV_TABY + RV_TABH) {
        for (i = 0; i < g_rv_setn; i++) {
            int bx = RV_BX + 24 + i * (bw + 8);
            if (x >= bx && x < bx + bw) {
                if (g_rv_set != i) {
                    g_rv_set = i;
                    g_rv_idx = i * g_rv_pps;
                    g_rv_opt = 0;
                    g_rv_oscroll = 0;
                    qlog("rare set -> %d (%s)", i, g_rv_sets[i]);
                    invalidate();
                }
                return;
            }
        }
    }
    /* 部位行 */
    if (x >= RV_LIST_X && x < RV_LIST_X + RV_LIST_W && y >= RV_LIST_Y && y < RV_LIST_Y + g_rv_pps * RV_ROW_H + 4) {
        int row = (y - RV_LIST_Y - 4) / RV_ROW_H;
        int idx = g_rv_set * g_rv_pps + row;
        if (row >= 0 && row < g_rv_pps && idx >= 0 && idx < g_rv_n) {
            g_rv_idx = idx; g_rv_opt = 0; g_rv_oscroll = 0;
            qlog("rare part -> %d (%s)", row, g_rv_name[idx]);
            invalidate();
        }
        return;
    }
    /* 属性区：▲▼ 翻页按钮（上衣 39 个技能选项）+ 8 行可视列表 */
    if (x >= RV_OPT_X && x < RV_OPT_X + RV_OPT_W && y >= RV_LIST_Y && y < RV_LIST_Y + RV_OPT_H) {
        int nopt = (g_rv_idx >= 0 && g_rv_idx < g_rv_n) ? g_rv_optn[g_rv_idx] : 0;
        int maxscroll = nopt > RV_VIEW ? nopt - RV_VIEW : 0;
        if (nopt > RV_VIEW && y >= RV_LIST_Y + 4 && y < RV_LIST_Y + 28) {
            if (x >= RV_OPT_X + RV_OPT_W - 58 && x < RV_OPT_X + RV_OPT_W - 34) {
                if (g_rv_oscroll > 0) { g_rv_oscroll -= RV_VIEW; if (g_rv_oscroll < 0) g_rv_oscroll = 0; invalidate(); }
                return;
            }
            if (x >= RV_OPT_X + RV_OPT_W - 30 && x < RV_OPT_X + RV_OPT_W - 6) {
                if (g_rv_oscroll < maxscroll) { g_rv_oscroll += RV_VIEW; if (g_rv_oscroll > maxscroll) g_rv_oscroll = maxscroll; invalidate(); }
                return;
            }
        }
        if (y >= RV_OPT_Y && y < RV_OPT_Y + RV_VIEW * RV_ROW_H) {
            int row = (y - RV_OPT_Y) / RV_ROW_H;
            int oi = g_rv_oscroll + row;
            if (row >= 0 && row < RV_VIEW && oi >= 0 && oi < nopt) {
                g_rv_opt = oi;
                qlog("rare opt -> %d (%s)", oi, g_rv_optxt[g_rv_idx][oi]);
                invalidate();
            }
        }
        return;
    }
    /* 按钮：确认兑换 / 取消 */
    if (y >= RV_BTN_Y && y < RV_BTN_Y + 36) {
        if (x >= RV_BX + 24 && x < RV_BX + 24 + 200) { rv_confirm(); return; }
        if (x >= RV_BX + 240 && x < RV_BX + 240 + 140) { rv_cancel(); return; }
    }
}

static void paint_rare_dialog(HDC dc)
{
    int i, j, bw, x, y, cur_optn;
    char buf[260];
    fill_a(dc, 0, 0, WIN_W, WIN_H, RGB(0, 0, 0), 170);
    fill_box(dc, RV_BX, RV_BY, RV_BW, RV_BH, RGB(20, 13, 10));
    stroke_box(dc, RV_BX, RV_BY, RV_BW - 1, RV_BH - 1, C_GOLD);
    stroke_box(dc, RV_BX + 2, RV_BY + 2, RV_BW - 5, RV_BH - 5, RGB(120, 88, 40));
    text(dc, RV_BX + 24, RV_BY + 10, 420, 30, "稀有装扮兑换券 · 自选兑换", RGB(255, 220, 130), g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    _snprintf(buf, sizeof(buf), "可用兑换券：%d 张 · 消耗 1 张/件", g_rv_have); buf[sizeof(buf) - 1] = 0;
    text(dc, RV_BX + RV_BW - 320, RV_BY + 12, 296, 28, buf, g_rv_have > 0 ? RGB(160, 224, 150) : RGB(255, 130, 110), g_f_body, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    grad_h(dc, RV_BX + 24, RV_BY + 42, RV_BW - 48, 1, RGB(220, 170, 90), RGB(70, 48, 22));

    /* 套装按钮（按角色职业检索出的 ACT8 实有稀有装扮） */
    bw = g_rv_setn > 0 ? (RV_BW - 48 - (g_rv_setn - 1) * 8) / g_rv_setn : 160;
    for (i = 0; i < g_rv_setn; i++) {
        x = RV_BX + 24 + i * (bw + 8);
        draw_button(dc, x, RV_TABY, bw, RV_TABH, g_rv_sets[i], i == g_rv_set ? 1 : 0);
    }
    _snprintf(buf, sizeof(buf), "当前职业：%s · 选套装 → 选部位 → 选属性 → 点「确认兑换」", g_rv_base[0] ? g_rv_base : "未知");
    buf[sizeof(buf) - 1] = 0;
    text(dc, RV_BX + 24, RV_BY + 82, RV_BW - 48, 20, buf, C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);

    /* 左：当前套装的部位列表 */
    fill_a(dc, RV_LIST_X, RV_LIST_Y, RV_LIST_W, g_rv_pps * RV_ROW_H + 8, RGB(12, 9, 7), 200);
    stroke_box(dc, RV_LIST_X, RV_LIST_Y, RV_LIST_W - 1, g_rv_pps * RV_ROW_H + 7, RGB(96, 74, 44));
    for (i = 0; i < g_rv_pps; i++) {
        int idx = g_rv_set * g_rv_pps + i;
        if (idx < 0 || idx >= g_rv_n) break;
        x = RV_LIST_X + 8; y = RV_LIST_Y + 4 + i * RV_ROW_H;
        if (idx == g_rv_idx) {
            fill_a(dc, RV_LIST_X + 2, y, RV_LIST_W - 4, RV_ROW_H - 2, RGB(150, 96, 30), 160);
            stroke_box(dc, RV_LIST_X + 2, y, RV_LIST_W - 5, RV_ROW_H - 3, RGB(206, 160, 88));
        }
        draw_check(dc, x, y + 5, 18, idx == g_rv_idx, 0);
        text(dc, x + 28, y - 1, RV_LIST_W - 44, RV_ROW_H, g_rv_name[idx], idx == g_rv_idx ? RGB(255, 236, 180) : C_TXT,
             idx == g_rv_idx ? g_f_bold : g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    }

    /* 右：属性选择（equ [avatar select ability]，上衣是 39 个技能选项 → 8 行一页，▲▼ 翻页） */
    fill_a(dc, RV_OPT_X, RV_LIST_Y, RV_OPT_W, RV_OPT_H, RGB(12, 9, 7), 200);
    stroke_box(dc, RV_OPT_X, RV_LIST_Y, RV_OPT_W - 1, RV_OPT_H - 1, RGB(96, 74, 44));
    cur_optn = (g_rv_idx >= 0 && g_rv_idx < g_rv_n) ? g_rv_optn[g_rv_idx] : 0;
    {
        int maxsc = cur_optn > RV_VIEW ? cur_optn - RV_VIEW : 0;
        if (g_rv_oscroll > maxsc) g_rv_oscroll = maxsc;
        if (g_rv_oscroll < 0) g_rv_oscroll = 0;
    }
    _snprintf(buf, sizeof(buf), "选择属性（共 %d 项 · 单选）", cur_optn); buf[sizeof(buf) - 1] = 0;
    text(dc, RV_OPT_X + 12, RV_LIST_Y + 4, 170, 24, buf, C_GOLD2, g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    if (cur_optn > RV_VIEW) {
        int p1 = g_rv_oscroll + 1, p2 = g_rv_oscroll + RV_VIEW;
        if (p2 > cur_optn) p2 = cur_optn;
        _snprintf(buf, sizeof(buf), "%d-%d/%d", p1, p2, cur_optn); buf[sizeof(buf) - 1] = 0;
        text(dc, RV_OPT_X + RV_OPT_W - 148, RV_LIST_Y + 4, 84, 24, buf, C_DIM, g_f_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
        draw_button(dc, RV_OPT_X + RV_OPT_W - 58, RV_LIST_Y + 5, 24, 20, "▲", 0);
        draw_button(dc, RV_OPT_X + RV_OPT_W - 30, RV_LIST_Y + 5, 24, 20, "▼", 0);
    }
    grad_h(dc, RV_OPT_X + 12, RV_LIST_Y + 30, RV_OPT_W - 24, 1, RGB(150, 112, 56), RGB(50, 38, 20));
    if (cur_optn <= 0)
        text(dc, RV_OPT_X + 14, RV_OPT_Y, RV_OPT_W - 28, 30, "（该装扮无属性可选）", C_DIM, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    for (j = 0; j < RV_VIEW; j++) {
        int oi = g_rv_oscroll + j;
        if (oi < 0 || oi >= cur_optn) break;
        y = RV_OPT_Y + j * RV_ROW_H;
        if (oi == g_rv_opt) {
            fill_a(dc, RV_OPT_X + 4, y, RV_OPT_W - 8, RV_ROW_H - 2, RGB(60, 42, 22), 190);
            stroke_box(dc, RV_OPT_X + 4, y, RV_OPT_W - 9, RV_ROW_H - 3, RGB(176, 132, 66));
        }
        draw_check(dc, RV_OPT_X + 14, y + 5, 18, oi == g_rv_opt, 0);
        text(dc, RV_OPT_X + 42, y - 1, RV_OPT_W - 56, RV_ROW_H, g_rv_optxt[g_rv_idx][oi], oi == g_rv_opt ? RGB(255, 232, 170) : C_TXT,
             oi == g_rv_opt ? g_f_bold : g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
    }

    /* 底部预览 + 提示 */
    if (g_rv_idx >= 0 && g_rv_idx < g_rv_n) {
        const char *ot = (cur_optn > 0 && g_rv_opt >= 0 && g_rv_opt < cur_optn) ? g_rv_optxt[g_rv_idx][g_rv_opt] : "无";
        _snprintf(buf, sizeof(buf), "将获得：「%s」 · 属性：%s（无期限）", g_rv_name[g_rv_idx], ot); buf[sizeof(buf) - 1] = 0;
        text(dc, RV_BX + 24, RV_PREV_Y, RV_BW - 48, 24, buf, RGB(255, 226, 150), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
    }
    text(dc, RV_BX + 24, RV_PREV_Y + 26, RV_BW - 48, 20, "· 兑换成功立即扣除 1 张稀有装扮兑换券，获得所选装扮（放入装扮栏）", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, RV_BX + 24, RV_PREV_Y + 46, RV_BW - 48, 20, "· 属性以本次所选为准（写入该装扮属性）；点「取消」不消耗兑换券", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);

    draw_button(dc, RV_BX + 24, RV_BTN_Y, 200, 36, "确认兑换", g_rv_have > 0 ? 1 : 0);
    draw_button(dc, RV_BX + 240, RV_BTN_Y, 140, 36, "取消", 0);
}

/* ================= s205 宇宙之眼的源助力自选礼盒 · 自选一件窗 =================
 * 右键背包里的宇宙之眼的源助力自选礼盒(7750) → 服务端 CMD47 只把角色置为 cosmoPending（不扣盒）→
 * 本内辅每 1.2s 调 cosmo_peek，pending=true 时自动弹出本窗（cosmo_status 拉 288 件奖池）：
 *   列表顺序 = 服务端 QolCosmoBoxRules.Pool（稀有度降序→等级升序→id 升序），每页 12 行，▲▼ 翻页 / 滚轮；
 *   选中 1 行 →「确认兑换」发 cosmo_apply {idx} → 服务端 /gm qol cosmo idx=N 扣 1 个礼盒并把所选物品放进背包。
 *   「取消」发 cosmo_cancel（不扣盒）。 */
#define CV_MAX     320
#define CV_VIEW    12
#define CV_ROW_H   30
#define CV_BX      120
#define CV_BY      44
#define CV_BW      720
#define CV_BH      560
#define CV_LIST_X  (CV_BX + 24)
#define CV_LIST_Y  (CV_BY + 68)
#define CV_LIST_W  (CV_BW - 48)
#define CV_PAGER_Y (CV_LIST_Y + CV_VIEW * CV_ROW_H + 6)
#define CV_BTN_Y   (CV_BY + CV_BH - 48)
static int   g_cv_open = 0;
static int   g_cv_have = 0;
static int   g_cv_n = 0;
static int   g_cv_id[CV_MAX];
static char  g_cv_name[CV_MAX][64];
static int   g_cv_rar[CV_MAX];
static int   g_cv_lv[CV_MAX];
static int   g_cv_kind[CV_MAX];
static int   g_cv_sel = 0;
static int   g_cv_scroll = 0;
static DWORD g_cv_poll_last = 0;
static DWORD g_cv_busy_until = 0;
static DWORD g_cv_opened_at = 0;
static char  g_cv_u8[16384];
static char  g_cv_gbk[16384];

static int cv_split_ints(char *s, int *out, int maxn)
{
    int n = 0;
    char *p = s;
    while (p && *p && n < maxn) {
        char *q = strchr(p, ';');
        if (q) *q = 0;
        out[n++] = atoi(p);
        p = q ? q + 1 : NULL;
    }
    return n;
}

static int cv_fetch_status(void)
{
    static char rep[32768];
    char req[320];
    if (!g_acc_utf8[0]) return 0;
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"cosmo_status\",\"account_name\":\"%s\"}", g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) {
        qlog("cosmo status failed");
        return 0;
    }
    g_cv_have = pk_json_int(rep, "have", g_cv_have);
    g_cv_n = 0;
    if (rv_json_raw(rep, "item_names", g_cv_u8, sizeof(g_cv_u8))) {
        rv_u8_to_gbk(g_cv_u8, g_cv_gbk, sizeof(g_cv_gbk));
        g_cv_n = rv_split_into(g_cv_gbk, ';', g_cv_name, CV_MAX);
    }
    if (g_cv_n <= 0) return 0;
    if (rv_json_raw(rep, "item_ids", g_cv_u8, sizeof(g_cv_u8)))
        cv_split_ints(g_cv_u8, g_cv_id, g_cv_n);
    if (rv_json_raw(rep, "item_rar", g_cv_u8, sizeof(g_cv_u8)))
        cv_split_ints(g_cv_u8, g_cv_rar, g_cv_n);
    if (rv_json_raw(rep, "item_lv", g_cv_u8, sizeof(g_cv_u8)))
        cv_split_ints(g_cv_u8, g_cv_lv, g_cv_n);
    if (rv_json_raw(rep, "item_kind", g_cv_u8, sizeof(g_cv_u8)))
        cv_split_ints(g_cv_u8, g_cv_kind, g_cv_n);
    if (g_cv_sel < 0) g_cv_sel = 0;
    if (g_cv_sel >= g_cv_n) g_cv_sel = g_cv_n - 1;
    if (g_cv_scroll < 0) g_cv_scroll = 0;
    if (g_cv_scroll > g_cv_n - CV_VIEW) g_cv_scroll = (g_cv_n - CV_VIEW > 0) ? (g_cv_n - CV_VIEW) : 0;
    return 1;
}

static void cv_open_dialog(void)
{
    if (!cv_fetch_status()) { qlog("cosmo open failed: pool empty"); return; }
    g_cv_open = 1;
    g_cv_sel = 0; g_cv_scroll = 0;
    g_cv_opened_at = GetTickCount();
    qlog("cosmo dialog open: n=%d have=%d first=%s", g_cv_n, g_cv_have, g_cv_n > 0 ? g_cv_name[0] : "");
    sync_edit_vis();
    invalidate();
}

/* 轻量轮询：pending=true 且窗口未开 → 自动呼出管家并弹出礼盒自选窗 */
static void cv_peek(void)
{
    char req[320], rep[512];
    int pending;
    DWORD now = GetTickCount();
    if (!g_acc_utf8[0]) return;
    if (g_cv_busy_until && (int)(now - g_cv_busy_until) < 0) return;   /* 刚确认/取消：等队列指令执行完再查 */
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"cosmo_peek\",\"account_name\":\"%s\"}", g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) return;
    pending = strstr(rep, "\"pending\":true") != NULL;
    g_cv_have = pk_json_int(rep, "have", g_cv_have);
    if (pending && !g_cv_open) {
        if (!g_visible) {
            g_visible = 1;
            qlog("cosmo popup: auto show panel");
        }
        cv_open_dialog();
    } else if (!pending && g_cv_open && (DWORD)(now - g_cv_opened_at) > 4000) {
        qlog("cosmo dialog auto close: pending cleared");
        g_cv_open = 0;
        sync_edit_vis();
        invalidate();
    }
}

static void cv_scroll_by(int d)
{
    int maxs = g_cv_n - CV_VIEW;
    if (maxs < 0) maxs = 0;
    g_cv_scroll += d;
    if (g_cv_scroll < 0) g_cv_scroll = 0;
    if (g_cv_scroll > maxs) g_cv_scroll = maxs;
    invalidate();
}

static void cv_confirm(void)
{
    char req[384], rep[512];
    if (g_cv_n <= 0 || g_cv_sel < 0 || g_cv_sel >= g_cv_n) { toast("未选择要获得的物品"); return; }
    if (g_cv_have <= 0) { toast("背包里没有宇宙之眼的源助力自选礼盒"); return; }
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"cosmo_apply\",\"account_name\":\"%s\",\"idx\":%d}", g_acc_utf8, g_cv_sel);
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) {
        qlog("cosmo apply failed: %s", rep);
        toast("提交失败：服务端未响应或角色不在线");
        return;
    }
    qlog("cosmo apply ok: idx=%d name=%s", g_cv_sel, g_cv_name[g_cv_sel]);
    g_cv_open = 0;
    g_cv_busy_until = GetTickCount() + 2500;
    sync_edit_vis();
    toast("已提交兑换：结果见游戏内聊天栏");
    invalidate();
}

static void cv_cancel(void)
{
    char req[320], rep[256];
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"cosmo_cancel\",\"account_name\":\"%s\"}", g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    net_req(req, rep, sizeof(rep));
    qlog("cosmo cancel");
    g_cv_open = 0;
    g_cv_busy_until = GetTickCount() + 1500;
    sync_edit_vis();
    toast("已取消（未消耗礼盒）");
    invalidate();
}

static void cv_click(int x, int y)
{
    /* 列表行：选中 */
    if (x >= CV_LIST_X && x < CV_LIST_X + CV_LIST_W && y >= CV_LIST_Y && y < CV_LIST_Y + CV_VIEW * CV_ROW_H) {
        int row = (y - CV_LIST_Y - 2) / CV_ROW_H;
        int idx = g_cv_scroll + row;
        if (row >= 0 && row < CV_VIEW && idx >= 0 && idx < g_cv_n) {
            g_cv_sel = idx;
            qlog("cosmo sel -> %d (%s)", idx, g_cv_name[idx]);
            invalidate();
        }
        return;
    }
    /* ▲▼ 翻页 */
    if (y >= CV_PAGER_Y && y < CV_PAGER_Y + 26) {
        if (x >= CV_LIST_X && x < CV_LIST_X + 96) { cv_scroll_by(-CV_VIEW); return; }
        if (x >= CV_LIST_X + 102 && x < CV_LIST_X + 198) { cv_scroll_by(CV_VIEW); return; }
    }
    /* 按钮：确认兑换 / 取消 */
    if (y >= CV_BTN_Y && y < CV_BTN_Y + 36) {
        if (x >= CV_BX + 24 && x < CV_BX + 24 + 220) { cv_confirm(); return; }
        if (x >= CV_BX + 260 && x < CV_BX + 260 + 140) { cv_cancel(); return; }
    }
}

static void paint_cosmo_dialog(HDC dc)
{
    int i;
    char buf[400];
    fill_a(dc, 0, 0, WIN_W, WIN_H, RGB(0, 0, 0), 170);
    fill_box(dc, CV_BX, CV_BY, CV_BW, CV_BH, RGB(20, 13, 10));
    stroke_box(dc, CV_BX, CV_BY, CV_BW - 1, CV_BH - 1, C_GOLD);
    stroke_box(dc, CV_BX + 2, CV_BY + 2, CV_BW - 5, CV_BH - 5, RGB(120, 88, 40));
    text(dc, CV_BX + 24, CV_BY + 8, 480, 30, "宇宙之眼的源助力自选礼盒 · 自选一件", RGB(255, 220, 130), g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    _snprintf(buf, sizeof(buf), "可用礼盒：%d 个 · 消耗 1 个/件", g_cv_have); buf[sizeof(buf) - 1] = 0;
    text(dc, CV_BX + CV_BW - 320, CV_BY + 10, 296, 28, buf, g_cv_have > 0 ? RGB(160, 224, 150) : RGB(255, 130, 110), g_f_body, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    grad_h(dc, CV_BX + 24, CV_BY + 40, CV_BW - 48, 1, RGB(220, 170, 90), RGB(70, 48, 22));
    _snprintf(buf, sizeof(buf), "奖池：1~60 级 无法从常规途径获得的 稀有/神器/史诗 装备与称号（共 %d 件，左键选中 1 件 → 点「确认兑换」）", g_cv_n);
    buf[sizeof(buf) - 1] = 0;
    text(dc, CV_BX + 24, CV_BY + 44, CV_BW - 48, 20, buf, C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);

    /* 奖池列表（12 行/页） */
    fill_a(dc, CV_LIST_X, CV_LIST_Y, CV_LIST_W, CV_VIEW * CV_ROW_H + 4, RGB(12, 9, 7), 200);
    stroke_box(dc, CV_LIST_X, CV_LIST_Y, CV_LIST_W - 1, CV_VIEW * CV_ROW_H + 3, RGB(96, 74, 44));
    for (i = 0; i < CV_VIEW; i++) {
        int idx = g_cv_scroll + i;
        int y, rcol;
        const char *rt;
        if (idx < 0 || idx >= g_cv_n) break;
        y = CV_LIST_Y + 2 + i * CV_ROW_H;
        if (idx == g_cv_sel) {
            fill_a(dc, CV_LIST_X + 2, y, CV_LIST_W - 4, CV_ROW_H - 2, RGB(150, 96, 30), 160);
            stroke_box(dc, CV_LIST_X + 2, y, CV_LIST_W - 5, CV_ROW_H - 3, RGB(206, 160, 88));
        }
        draw_check(dc, CV_LIST_X + 10, y + 5, 18, idx == g_cv_sel, 0);
        rcol = g_cv_rar[idx] == 4 ? RGB(255, 190, 80) : g_cv_rar[idx] == 3 ? RGB(255, 150, 200) : RGB(180, 140, 255);
        rt = g_cv_rar[idx] == 4 ? "史诗" : g_cv_rar[idx] == 3 ? "神器" : "稀有";
        text(dc, CV_LIST_X + 36, y - 1, 44, CV_ROW_H, rt, rcol, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        text(dc, CV_LIST_X + 86, y - 1, CV_LIST_W - 86 - 132, CV_ROW_H, g_cv_name[idx],
             idx == g_cv_sel ? RGB(255, 236, 180) : C_TXT, idx == g_cv_sel ? g_f_bold : g_f_body,
             DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
        if (g_cv_kind[idx] == 1)
            text(dc, CV_LIST_X + CV_LIST_W - 130, y - 1, 40, CV_ROW_H, "称号", RGB(150, 200, 255), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        _snprintf(buf, sizeof(buf), "Lv.%d", g_cv_lv[idx]); buf[sizeof(buf) - 1] = 0;
        text(dc, CV_LIST_X + CV_LIST_W - 86, y - 1, 78, CV_ROW_H, buf, C_DIM, g_f_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    }

    /* 翻页 + 页码 */
    {
        int pages = (g_cv_n + CV_VIEW - 1) / CV_VIEW;
        int p1 = g_cv_scroll + 1, p2 = g_cv_scroll + CV_VIEW;
        if (pages < 1) pages = 1;
        if (p2 > g_cv_n) p2 = g_cv_n;
        draw_button(dc, CV_LIST_X, CV_PAGER_Y, 96, 26, "▲ 上页", g_cv_scroll > 0 ? 0 : 2);
        draw_button(dc, CV_LIST_X + 102, CV_PAGER_Y, 96, 26, "▼ 下页", g_cv_scroll + CV_VIEW < g_cv_n ? 0 : 2);
        _snprintf(buf, sizeof(buf), "第 %d/%d 页 · %d-%d / 共 %d 件", g_cv_scroll / CV_VIEW + 1, pages, p1, p2, g_cv_n);
        buf[sizeof(buf) - 1] = 0;
        text(dc, CV_LIST_X + 210, CV_PAGER_Y, 360, 26, buf, C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    }

    /* 底部预览 + 提示 */
    if (g_cv_sel >= 0 && g_cv_sel < g_cv_n) {
        _snprintf(buf, sizeof(buf), "将获得：「%s」（%s%s · Lv.%d）",
                  g_cv_name[g_cv_sel],
                  g_cv_rar[g_cv_sel] == 4 ? "史诗" : g_cv_rar[g_cv_sel] == 3 ? "神器" : "稀有",
                  g_cv_kind[g_cv_sel] == 1 ? "称号" : "装备", g_cv_lv[g_cv_sel]);
        buf[sizeof(buf) - 1] = 0;
        text(dc, CV_BX + 24, CV_PAGER_Y + 30, CV_BW - 48, 24, buf, RGB(255, 226, 150), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
    }
    text(dc, CV_BX + 24, CV_PAGER_Y + 54, CV_BW - 48, 20, "· 确认后扣 1 个礼盒并立即把所选物品放入背包（每个礼盒自选 1 件，不是随机）；点「取消」不消耗礼盒", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);

    draw_button(dc, CV_BX + 24, CV_BTN_Y, 220, 36, "确认兑换", (g_cv_have > 0 && g_cv_n > 0) ? 1 : 2);
    draw_button(dc, CV_BX + 260, CV_BTN_Y, 140, 36, "取消", 0);
}

/* ================= s181 时装分解页（page 7，第 8 页签） =================
 * 数据：服务端 27002 qol/avatar_list → 只列未锁定 / 可分解的装扮（space=1；s192c 起限时稀有也可分解）；
 * 选中后点「分解选中装扮」→ 弹窗二次确认 → qol/avatar_disjoint {slot,key} → /gm qol avdisj
 * 奖励（服务端 AvatarDisjointRules 掷点）：
 *   稀有装扮 80% 20~30眼+3魂 / 15% 30~40眼+4魂 / 5% 40~50眼+4魂
 *   其他装扮 80% 10~20眼+1魂 / 15% 20~25眼+2魂 / 5% 25~30眼+3魂 */
#define AD_MAX      128
#define AD_VIEW     13
#define AD_LX       16
#define AD_LY       100
#define AD_LW       596
#define AD_LH       506
#define AD_HDR_Y    132
#define AD_ROW_Y    158
#define AD_ROW_H    30
#define AD_PAGER_Y  556
#define AD_RX       624
#define AD_RY       100
#define AD_RW       320
#define AD_RH       506
#define AD_BTN_X    644
#define AD_BTN_Y    438
#define AD_BTN_W    280
#define AD_BTN_H    34
/* s192：右栏三枚一键按钮（分解稀有 / 分解高级 / 分解普通） */
#define AD_BULK1_Y  478
#define AD_BULK2_Y  512
#define AD_BULK3_Y  546
#define AD_BULK_H   30

static int   g_ad_n = 0, g_ad_sel = -1, g_ad_scroll = 0, g_ad_skipped = 0;
static int   g_ad_eyes = 0, g_ad_souls = 0;
static int   g_ad_rare_n = 0, g_ad_high_n = 0, g_ad_low_n = 0;   /* s192：一键分解可处理数量（服务端 avatar_list 下发） */
static int   g_ad_bulk = 0;                                       /* s192：0 无 / 1 一键分解稀有 / 2 一键分解高级 / 3 一键分解普通 */
static int   g_ad_slot[AD_MAX];
static unsigned int g_ad_key[AD_MAX];
static int   g_ad_rare[AD_MAX];
static char  g_ad_name[AD_MAX][40];
static int   g_ad_confirm = 0;
static DWORD g_ad_busy_until = 0;
static DWORD g_ad_refresh_at = 0;
static char  g_ad_u8[16384];
static char  g_ad_tmp[16384];
static char  g_ad_rep[65536];

static int ad_u8_to_gbk(const char *src, char *dst, int n)
{
    static wchar_t wbuf[8192];
    int wl;
    dst[0] = 0;
    if (!src || !*src || n <= 1) return 0;
    wl = MultiByteToWideChar(CP_UTF8, 0, src, -1, wbuf, 8192);
    if (wl <= 0) { lstrcpynA(dst, src, n); return 0; }
    WideCharToMultiByte(CP_ACP, 0, wbuf, -1, dst, n, NULL, NULL);
    dst[n - 1] = 0;
    return 1;
}

static void ad_refresh(void)
{
    char req[320];
    int i, keep = 0;
    unsigned int old_key = 0;
    char *p;
    if (!g_acc_utf8[0]) return;
    if (g_ad_sel >= 0 && g_ad_sel < g_ad_n) { old_key = g_ad_key[g_ad_sel]; keep = 1; }
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"avatar_list\",\"account_name\":\"%s\"}", g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    g_ad_rep[0] = 0;
    if (!net_req(req, g_ad_rep, sizeof(g_ad_rep)) || !strstr(g_ad_rep, "\"ok\":true")) {
        qlog("avatar list failed: %s", g_ad_rep[0] ? g_ad_rep : "(no reply)");
        return;
    }
    g_ad_n = 0;
    g_ad_skipped = pk_json_int(g_ad_rep, "skipped", 0);
    g_ad_eyes = pk_json_int(g_ad_rep, "eyes", 0);
    g_ad_souls = pk_json_int(g_ad_rep, "souls", 0);
    g_ad_rare_n = pk_json_int(g_ad_rep, "disj_rare", 0);
    g_ad_high_n = pk_json_int(g_ad_rep, "disj_high", 0);
    g_ad_low_n = pk_json_int(g_ad_rep, "disj_low", 0);
    if (rv_json_raw(g_ad_rep, "avatars", g_ad_u8, sizeof(g_ad_u8))) {
        ad_u8_to_gbk(g_ad_u8, g_ad_tmp, sizeof(g_ad_tmp));
        p = g_ad_tmp;
        while (p && *p && g_ad_n < AD_MAX) {
            char *semi = strchr(p, ';');
            char *f1 = p, *f2 = NULL, *f3 = NULL, *f4 = NULL;
            if (semi) *semi = 0;
            f2 = strchr(f1, '|');
            if (f2) { *f2++ = 0; f3 = strchr(f2, '|'); }
            if (f3) { *f3++ = 0; f4 = strchr(f3, '|'); }
            if (f2 && f3 && f4) {
                *f4++ = 0;
                g_ad_slot[g_ad_n] = atoi(f1);
                g_ad_key[g_ad_n] = (unsigned int)strtoul(f2, NULL, 10);
                g_ad_rare[g_ad_n] = atoi(f3);
                lstrcpynA(g_ad_name[g_ad_n], f4, sizeof(g_ad_name[0]));
                g_ad_n++;
            }
            p = semi ? semi + 1 : NULL;
        }
    }
    g_ad_sel = -1;
    if (keep) {
        for (i = 0; i < g_ad_n; i++) if (g_ad_key[i] == old_key) { g_ad_sel = i; break; }
    }
    if (g_ad_scroll > g_ad_n - AD_VIEW) g_ad_scroll = g_ad_n - AD_VIEW;
    if (g_ad_scroll < 0) g_ad_scroll = 0;
    if (g_ad_sel >= 0) {
        if (g_ad_sel < g_ad_scroll) g_ad_scroll = g_ad_sel;
        if (g_ad_sel >= g_ad_scroll + AD_VIEW) g_ad_scroll = g_ad_sel - AD_VIEW + 1;
    }
    qlog("avatar list ok: n=%d skipped=%d eyes=%d souls=%d", g_ad_n, g_ad_skipped, g_ad_eyes, g_ad_souls);
    invalidate();
}

static void ad_scroll_by(int d)
{
    int maxs = g_ad_n - AD_VIEW;
    if (maxs < 0) maxs = 0;
    g_ad_scroll += d;
    if (g_ad_scroll < 0) g_ad_scroll = 0;
    if (g_ad_scroll > maxs) g_ad_scroll = maxs;
    invalidate();
}

static void ad_do_disjoint(void)
{
    char req[384], rep[512];
    if (g_ad_sel < 0 || g_ad_sel >= g_ad_n) { toast("请先选择要分解的装扮"); g_ad_confirm = 0; return; }
    if (g_ad_busy_until && (int)(GetTickCount() - g_ad_busy_until) < 0) { toast("分解处理中，请稍候"); g_ad_confirm = 0; return; }
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"avatar_disjoint\",\"account_name\":\"%s\",\"slot\":%d,\"key\":%u}",
              g_acc_utf8, g_ad_slot[g_ad_sel], g_ad_key[g_ad_sel]);
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) {
        qlog("avatar disjoint submit failed: %s", rep);
        toast("提交失败：服务端未响应或角色不在线");
        g_ad_confirm = 0;
        invalidate();
        return;
    }
    qlog("avatar disjoint submit ok: slot=%d key=%u rare=%d name=%s",
         g_ad_slot[g_ad_sel], g_ad_key[g_ad_sel], g_ad_rare[g_ad_sel], g_ad_name[g_ad_sel]);
    g_ad_confirm = 0;
    g_ad_busy_until = GetTickCount() + 1800;
    g_ad_refresh_at = GetTickCount() + 1600;
    toast("已提交分解，奖励结果见游戏聊天栏");
    invalidate();
}

/* s192：一键批量 —— g_ad_bulk 1=一键分解稀有装扮 2=一键分解高级装扮 3=一键分解普通装扮 */
static void ad_do_bulk(void)
{
    static const char *bn[4] = {"", "disj_rare", "disj_high", "disj_normal"};
    char req[384], rep[512];
    int mode = g_ad_bulk;
    if (mode < 1 || mode > 3) { g_ad_bulk = 0; return; }
    if (g_ad_busy_until && (int)(GetTickCount() - g_ad_busy_until) < 0) { toast("处理中，请稍候"); g_ad_bulk = 0; return; }
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"avatar_bulk\",\"account_name\":\"%s\",\"mode\":\"%s\"}", g_acc_utf8, bn[mode]);
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) {
        qlog("avatar bulk submit failed: %s", rep);
        toast("提交失败：服务端未响应或角色不在线");
        g_ad_bulk = 0;
        invalidate();
        return;
    }
    qlog("avatar bulk submit ok: mode=%s rare_n=%d high_n=%d low_n=%d", bn[mode], g_ad_rare_n, g_ad_high_n, g_ad_low_n);
    g_ad_bulk = 0;
    g_ad_busy_until = GetTickCount() + 1800;
    g_ad_refresh_at = GetTickCount() + 1600;
    toast("已提交一键处理，结果见游戏聊天栏");
    invalidate();
}

static void ad_click(int x, int y)
{
    if (in_rect(x, y, AD_LX + AD_LW - 92, AD_LY + 4, 80, 24)) { ad_refresh(); toast("列表已刷新"); return; }
    if (in_rect(x, y, AD_LX + 16, AD_PAGER_Y, 96, 26)) { ad_scroll_by(-AD_VIEW); return; }
    if (in_rect(x, y, AD_LX + 118, AD_PAGER_Y, 96, 26)) { ad_scroll_by(AD_VIEW); return; }
    if (x >= AD_LX && x < AD_LX + AD_LW && y >= AD_ROW_Y && y < AD_ROW_Y + AD_VIEW * AD_ROW_H) {
        int row = (y - AD_ROW_Y) / AD_ROW_H;
        int idx = g_ad_scroll + row;
        if (idx >= 0 && idx < g_ad_n) {
            g_ad_sel = idx;
            qlog("avatar select idx=%d slot=%d key=%u rare=%d name=%s", idx, g_ad_slot[idx], g_ad_key[idx], g_ad_rare[idx], g_ad_name[idx]);
            invalidate();
        }
        return;
    }
    if (in_rect(x, y, AD_BTN_X, AD_BTN_Y, AD_BTN_W, AD_BTN_H)) {
        if (g_ad_sel < 0 || g_ad_sel >= g_ad_n) { toast("请先在左侧选择要分解的装扮"); return; }
        if (g_ad_busy_until && (int)(GetTickCount() - g_ad_busy_until) < 0) { toast("分解处理中，请稍候"); return; }
        g_ad_confirm = 1;
        invalidate();
        return;
    }
    /* s192：一键按钮 */
    if (in_rect(x, y, AD_BTN_X, AD_BULK1_Y, AD_BTN_W, AD_BULK_H) ||
        in_rect(x, y, AD_BTN_X, AD_BULK2_Y, AD_BTN_W, AD_BULK_H) ||
        in_rect(x, y, AD_BTN_X, AD_BULK3_Y, AD_BTN_W, AD_BULK_H)) {
        int mode = (y < AD_BULK2_Y - 2) ? 1 : (y < AD_BULK3_Y - 2 ? 2 : 3);
        int cnt = (mode == 1) ? g_ad_rare_n : (mode == 2 ? g_ad_high_n : g_ad_low_n);
        if (g_ad_busy_until && (int)(GetTickCount() - g_ad_busy_until) < 0) { toast("处理中，请稍候"); return; }
        if (cnt <= 0) {
            toast(mode == 1 ? "没有可分解的稀有装扮（锁定/不可分解已过滤）"
                            : (mode == 2 ? "没有可分解的高级装扮（限时/锁定/不可分解已过滤）"
                                         : "没有可分解的普通装扮（限时/锁定/不可分解已过滤）"));
            return;
        }
        g_ad_bulk = mode;
        qlog("avatar bulk pick mode=%d cnt=%d", mode, cnt);
        invalidate();
        return;
    }
}

static void paint_ad_page(HDC dc)
{
    int i;
    char buf[192];
    panel_box(dc, AD_LX, AD_LY, AD_LW, AD_LH);
    text(dc, AD_LX + 12, AD_LY + 4, 180, 26, "装扮栏 · 可分解", C_GOLD, g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, AD_LX + 176, AD_LY + 6, 330, 24, "未锁定 / 可分解的装扮才列出（限时稀有可分解）", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    draw_button(dc, AD_LX + AD_LW - 92, AD_LY + 4, 80, 24, "刷新", 0);
    grad_h(dc, AD_LX + 12, AD_LY + 30, AD_LW - 24, 1, RGB(120, 92, 48), RGB(50, 36, 20));
    text(dc, AD_LX + 20, AD_HDR_Y, 40, 24, "位置", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, AD_LX + 66, AD_HDR_Y, 74, 24, "类型", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, AD_LX + 146, AD_HDR_Y, 420, 24, "装扮名称", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    if (g_ad_n == 0) {
        text(dc, AD_LX + 14, AD_ROW_Y + 130, AD_LW - 28, 30, "暂无可分解的装扮（已锁定 / 不可分解的装扮已自动过滤）",
             C_DIM, g_f_body, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    }
    for (i = 0; i < AD_VIEW; i++) {
        int idx = g_ad_scroll + i;
        int ry = AD_ROW_Y + i * AD_ROW_H;
        int sel;
        if (idx >= g_ad_n) break;
        sel = (idx == g_ad_sel);
        grad_v(dc, AD_LX + 10, ry, AD_LW - 20, AD_ROW_H - 2, sel ? RGB(86, 34, 20) : RGB(32, 23, 14), sel ? RGB(58, 22, 14) : RGB(18, 13, 9));
        stroke_box(dc, AD_LX + 10, ry, AD_LW - 21, AD_ROW_H - 3, sel ? RGB(232, 170, 96) : RGB(62, 48, 32));
        if (sel) fill_box(dc, AD_LX + 10, ry, 3, AD_ROW_H - 2, RGB(230, 150, 70));
        _snprintf(buf, sizeof(buf), "%02d", g_ad_slot[idx]);
        buf[sizeof(buf) - 1] = 0;
        text(dc, AD_LX + 20, ry, 40, AD_ROW_H - 2, buf, sel ? RGB(255, 236, 200) : RGB(190, 176, 152), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        text(dc, AD_LX + 66, ry, 74, AD_ROW_H - 2, g_ad_rare[idx] ? "稀有装扮" : "普通装扮",
             g_ad_rare[idx] ? RGB(255, 176, 224) : RGB(168, 206, 255), g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        text(dc, AD_LX + 146, ry, AD_LW - 160, AD_ROW_H - 2, g_ad_name[idx],
             sel ? RGB(255, 240, 214) : (g_ad_rare[idx] ? RGB(255, 214, 240) : RGB(232, 222, 200)), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    }
    {
        int pages = (g_ad_n + AD_VIEW - 1) / AD_VIEW; if (pages < 1) pages = 1;
        int cur = g_ad_scroll / AD_VIEW + 1;
        draw_button(dc, AD_LX + 16, AD_PAGER_Y, 96, 26, "▲ 上页", g_ad_scroll > 0 ? 0 : 2);
        draw_button(dc, AD_LX + 118, AD_PAGER_Y, 96, 26, "▼ 下页", g_ad_scroll + AD_VIEW < g_ad_n ? 0 : 2);
        _snprintf(buf, sizeof(buf), "第 %d / %d 页 · 可分解 %d 件 · 已过滤 %d 件", cur, pages, g_ad_n, g_ad_skipped);
        buf[sizeof(buf) - 1] = 0;
        text(dc, AD_LX + 224, AD_PAGER_Y, AD_LW - 238, 26, buf, RGB(214, 186, 130), g_f_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    }

    panel_box(dc, AD_RX, AD_RY, AD_RW, AD_RH);
    text(dc, AD_RX + 12, AD_RY + 4, 260, 28, "时装分解 · 奖励规则", C_GOLD, g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    grad_h(dc, AD_RX + 12, AD_RY + 34, AD_RW - 24, 1, RGB(120, 92, 48), RGB(50, 36, 20));
    text(dc, AD_RX + 14, AD_RY + 40, 290, 22, "【稀有装扮】", RGB(255, 176, 224), g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, AD_RX + 14, AD_RY + 62, 292, 20, "80%：20~30 宇宙之眼 + 3 灿烂灵魂", RGB(232, 220, 200), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, AD_RX + 14, AD_RY + 82, 292, 20, "15%：30~40 宇宙之眼 + 4 灿烂灵魂", RGB(232, 220, 200), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, AD_RX + 14, AD_RY + 102, 292, 20, "5%： 40~50 宇宙之眼 + 4 灿烂灵魂", RGB(232, 220, 200), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, AD_RX + 14, AD_RY + 128, 290, 22, "【其他装扮】", RGB(168, 206, 255), g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, AD_RX + 14, AD_RY + 150, 292, 20, "80%：10~20 宇宙之眼 + 1 灿烂灵魂", RGB(232, 220, 200), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, AD_RX + 14, AD_RY + 170, 292, 20, "15%：20~25 宇宙之眼 + 2 灿烂灵魂", RGB(232, 220, 200), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, AD_RX + 14, AD_RY + 190, 292, 20, "5%： 25~30 宇宙之眼 + 3 灿烂灵魂", RGB(232, 220, 200), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    grad_h(dc, AD_RX + 12, AD_RY + 218, AD_RW - 24, 1, RGB(110, 84, 44), RGB(50, 36, 20));
    _snprintf(buf, sizeof(buf), "当前拥有：宇宙之眼 ×%d", g_ad_eyes);
    buf[sizeof(buf) - 1] = 0;
    text(dc, AD_RX + 14, AD_RY + 226, 292, 22, buf, RGB(255, 226, 150), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    _snprintf(buf, sizeof(buf), "　　　　　灿烂的宇宙灵魂 ×%d", g_ad_souls);
    buf[sizeof(buf) - 1] = 0;
    text(dc, AD_RX + 14, AD_RY + 248, 292, 22, buf, RGB(255, 226, 150), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    grad_h(dc, AD_RX + 12, AD_RY + 278, AD_RW - 24, 1, RGB(110, 84, 44), RGB(50, 36, 20));
    if (g_ad_sel >= 0 && g_ad_sel < g_ad_n) {
        _snprintf(buf, sizeof(buf), "已选：[%02d] %s", g_ad_slot[g_ad_sel], g_ad_name[g_ad_sel]);
        buf[sizeof(buf) - 1] = 0;
        text(dc, AD_RX + 14, AD_RY + 286, 292, 22, buf, RGB(255, 236, 200), g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        _snprintf(buf, sizeof(buf), "类型：%s", g_ad_rare[g_ad_sel] ? "稀有装扮" : "其他装扮");
        buf[sizeof(buf) - 1] = 0;
        text(dc, AD_RX + 14, AD_RY + 308, 292, 22, buf, g_ad_rare[g_ad_sel] ? RGB(255, 176, 224) : RGB(168, 206, 255), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    } else {
        text(dc, AD_RX + 14, AD_RY + 286, 292, 22, "已选：请在左侧点选一件装扮", C_DIM, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    }
    draw_button(dc, AD_BTN_X, AD_BTN_Y, AD_BTN_W, AD_BTN_H, "分解选中装扮", (g_ad_sel >= 0 && g_ad_sel < g_ad_n) ? 1 : 2);
    /* s192：三枚一键按钮（数量随服务端 avatar_list 实时下发） */
    _snprintf(buf, sizeof(buf), "一键分解稀有装扮（%d 件）", g_ad_rare_n);
    buf[sizeof(buf) - 1] = 0;
    draw_button(dc, AD_BTN_X, AD_BULK1_Y, AD_BTN_W, AD_BULK_H, buf, g_ad_rare_n > 0 ? 0 : 2);
    _snprintf(buf, sizeof(buf), "一键分解高级装扮（%d 件）", g_ad_high_n);
    buf[sizeof(buf) - 1] = 0;
    draw_button(dc, AD_BTN_X, AD_BULK2_Y, AD_BTN_W, AD_BULK_H, buf, g_ad_high_n > 0 ? 0 : 2);
    _snprintf(buf, sizeof(buf), "一键分解普通装扮（%d 件）", g_ad_low_n);
    buf[sizeof(buf) - 1] = 0;
    draw_button(dc, AD_BTN_X, AD_BULK3_Y, AD_BTN_W, AD_BULK_H, buf, g_ad_low_n > 0 ? 0 : 2);
    text(dc, AD_RX + 14, AD_BULK3_Y + 34, 292, 20, "· 一键操作均需弹窗确认；结果见聊天栏", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
}

static void paint_ad_confirm(HDC dc)
{
    int bx = 230, by = 215, bw = 500, bh = 232;
    char line[160];
    fill_a(dc, 0, 0, WIN_W, WIN_H, RGB(0, 0, 0), 150);
    fill_a(dc, bx, by, bw, bh, RGB(22, 14, 9), 246);
    stroke_box(dc, bx, by, bw - 1, bh - 1, C_GOLD);
    stroke_box(dc, bx + 2, by + 2, bw - 5, bh - 5, RGB(120, 88, 40));
    text(dc, bx + 24, by + 16, bw - 48, 30, "确认分解该装扮？", RGB(255, 220, 130), g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    if (g_ad_sel >= 0 && g_ad_sel < g_ad_n) {
        _snprintf(line, sizeof(line), "· 分解对象：[%02d] %s", g_ad_slot[g_ad_sel], g_ad_name[g_ad_sel]);
        line[sizeof(line) - 1] = 0;
        text(dc, bx + 26, by + 54, bw - 40, 22, line, RGB(232, 220, 200), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        text(dc, bx + 26, by + 80, bw - 40, 22, g_ad_rare[g_ad_sel] ? "· 稀有装扮：20~50 宇宙之眼 + 3~4 灿烂的宇宙灵魂"
                                                               : "· 其他装扮：10~30 宇宙之眼 + 1~3 灿烂的宇宙灵魂",
             RGB(232, 220, 200), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    }
    text(dc, bx + 26, by + 106, bw - 40, 22, "· 分解后该装扮将被消耗，不可撤销", RGB(255, 160, 110), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    draw_button(dc, 262, 366, 210, 40, "确认分解", 1);
    draw_button(dc, 486, 366, 150, 40, "取消", 0);
}

/* s192：一键批量二次确认弹窗（复用 paint_ad_confirm 的框体与按钮坐标） */
static void paint_ad_bulk_confirm(HDC dc)
{
    int bx = 230, by = 215, bw = 500, bh = 232;
    char line[200];
    const char *title, *oktxt;
    int n;
    if (g_ad_bulk == 1) { title = "确认一键分解稀有装扮？"; oktxt = "确认分解"; n = g_ad_rare_n; }
    else if (g_ad_bulk == 2) { title = "确认一键分解高级装扮？"; oktxt = "确认分解"; n = g_ad_high_n; }
    else { title = "确认一键分解普通装扮？"; oktxt = "确认分解"; n = g_ad_low_n; }
    fill_a(dc, 0, 0, WIN_W, WIN_H, RGB(0, 0, 0), 150);
    fill_a(dc, bx, by, bw, bh, RGB(22, 14, 9), 246);
    stroke_box(dc, bx, by, bw - 1, bh - 1, C_GOLD);
    stroke_box(dc, bx + 2, by + 2, bw - 5, bh - 5, RGB(120, 88, 40));
    text(dc, bx + 24, by + 16, bw - 48, 30, title, RGB(255, 220, 130), g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    if (g_ad_bulk == 1)
        _snprintf(line, sizeof(line), "· 对象：装扮栏中全部 %d 件可分解的稀有装扮", n);
    else if (g_ad_bulk == 2)
        _snprintf(line, sizeof(line), "· 对象：装扮栏中全部 %d 件可分解的高级装扮", n);
    else
        _snprintf(line, sizeof(line), "· 对象：装扮栏中全部 %d 件可分解的普通装扮", n);
    line[sizeof(line) - 1] = 0;
    text(dc, bx + 26, by + 54, bw - 40, 22, line, RGB(232, 220, 200), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    if (g_ad_bulk == 1)
        text(dc, bx + 26, by + 80, bw - 40, 22, "· 每件：20~50 宇宙之眼 + 3~4 灿烂的宇宙灵魂（80/15/5 档）", RGB(232, 220, 200), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    else
        text(dc, bx + 26, by + 80, bw - 40, 22, "· 每件：10~30 宇宙之眼 + 1~3 灿烂的宇宙灵魂（80/15/5 档）", RGB(232, 220, 200), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, bx + 26, by + 106, bw - 40, 22, "· 处理后这些装扮直接消失，不可撤销", RGB(255, 160, 110), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    draw_button(dc, 262, 366, 210, 40, oktxt, 1);
    draw_button(dc, 486, 366, 150, 40, "取消", 0);
}

/* 连发间隔输入框（6 个 EDIT，ID 200..205） */
static HWND g_ed_ms[TURBO_SLOTS];

/* ============================================================================
 * s182 宠物转化（第 7 页签；照 AD 时装分解页模板）
 *   列表：qol/pet_list → 宠物栏(space=7, slot 0..139)可转化宠物/宠物蛋 + 当前灿烂的宇宙灵魂数
 *   选中后点「转化选中宠物」→ 弹窗二次确认 → qol/pet_convert {slot,key} → /gm qol petconv slot=N;key=K
 *   奖励（服务端 PetConvertRules 掷点，80% 低档 / 20% 高档，均为灿烂的宇宙灵魂 3260）：
 *     s185 文案与 PVF 品级对齐（稀有就写稀有、高级就写高级；奖励档位沿用 s184，逻辑不变）：
 *     rarity>=2 = 稀有：宠物蛋 10~12 / 13~15；宠物 8~10 / 11~13（名称不含「宠物蛋」= 蛋档 -2）
 *     rarity 1  = 高级：宠物蛋 5~7 / 8~10；  宠物 3~5 / 6~8
 * ============================================================================ */
#define PC_MAX      128
#define PC_VIEW     13
#define PC_LX       16
#define PC_LY       100
#define PC_LW       596
#define PC_LH       506
#define PC_HDR_Y    132
#define PC_ROW_Y    158
#define PC_ROW_H    30
#define PC_PAGER_Y  556
#define PC_RX       624
#define PC_RY       100
#define PC_RW       320
#define PC_RH       506
#define PC_BTN_X    644
#define PC_BTN_Y    454
#define PC_BTN_W    280
#define PC_BTN_H    32
/* s192：右栏两枚一键按钮（转化稀有宠物 / 转化高级宠物） */
#define PC_BULK1_Y  492
#define PC_BULK2_Y  528
#define PC_BULK_H   32

static int   g_pc_n = 0, g_pc_sel = -1, g_pc_scroll = 0, g_pc_skipped = 0, g_pc_souls = 0;
static int   g_pc_rare_n = 0, g_pc_high_n = 0;   /* s192：一键可转化数量（服务端 pet_list 下发） */
static int   g_pc_bulk = 0;                      /* s192：0 无 / 1 一键转化稀有宠物 / 2 一键转化高级宠物 */
static int   g_pc_slot[PC_MAX];
static unsigned int g_pc_key[PC_MAX];
static int   g_pc_rarity[PC_MAX];
static int   g_pc_egg[PC_MAX];
static int   g_pc_hatched[PC_MAX];
static char  g_pc_name[PC_MAX][56];
static int   g_pc_confirm = 0;
static DWORD g_pc_busy_until = 0;
static DWORD g_pc_refresh_at = 0;
static char  g_pc_u8[16384];
static char  g_pc_tmp[16384];
static char  g_pc_rep[65536];

/* s185：rarity>=2 = 稀有（PVF 63xxx 宠物最高 rarity=2，与 tooltip 紫色同口径）；rarity 1 = 高级；仅用于取奖励档位 */
static int pc_is_rare_grade(int idx) { return g_pc_rarity[idx] >= 2; }

/* 类型文案：品级 · 宠物蛋/宠物（s185 对齐 PVF：稀有就稀有、高级就高级） */
static const char *pc_kind_text(int idx)
{
    if (pc_is_rare_grade(idx)) return g_pc_egg[idx] ? "稀有·宠物蛋" : "稀有·宠物";
    if (g_pc_egg[idx]) return "高级·宠物蛋";
    return "高级·宠物";
}

/* 区间文案（低档~高档），用于确认弹窗 */
static const char *pc_range_text(int idx)
{
    int epic = pc_is_rare_grade(idx), egg = g_pc_egg[idx];
    if (epic && egg) return "10~15 灿烂的宇宙灵魂（80% 10~12 / 20% 13~15）";
    if (epic) return "8~13 灿烂的宇宙灵魂（80% 8~10 / 20% 11~13）";
    if (egg) return "5~10 灿烂的宇宙灵魂（80% 5~7 / 20% 8~10）";
    return "3~8 灿烂的宇宙灵魂（80% 3~5 / 20% 6~8）";
}

/* 区间短文案，用于右侧面板 */
static const char *pc_range_short(int idx)
{
    int epic = pc_is_rare_grade(idx), egg = g_pc_egg[idx];
    if (epic && egg) return "80% 10~12 / 20% 13~15";
    if (epic) return "80% 8~10 / 20% 11~13";
    if (egg) return "80% 5~7 / 20% 8~10";
    return "80% 3~5 / 20% 6~8";
}

static void pc_refresh(void)
{
    char req[320];
    int i, keep = 0;
    int old_slot = -1;
    unsigned int old_key = 0;
    char *t;
    if (!g_acc_utf8[0]) return;
    if (g_pc_sel >= 0 && g_pc_sel < g_pc_n) { old_slot = g_pc_slot[g_pc_sel]; old_key = g_pc_key[g_pc_sel]; keep = 1; }
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"pet_list\",\"account_name\":\"%s\"}", g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    g_pc_rep[0] = 0;
    if (!net_req(req, g_pc_rep, sizeof(g_pc_rep)) || !strstr(g_pc_rep, "\"ok\":true")) {
        qlog("pet list failed: %s", g_pc_rep[0] ? g_pc_rep : "(no reply)");
        return;
    }
    g_pc_n = 0;
    g_pc_skipped = pk_json_int(g_pc_rep, "skipped", 0);
    g_pc_souls = pk_json_int(g_pc_rep, "souls", 0);
    g_pc_rare_n = pk_json_int(g_pc_rep, "rare_n", 0);
    g_pc_high_n = pk_json_int(g_pc_rep, "high_n", 0);
    if (rv_json_raw(g_pc_rep, "pets", g_pc_u8, sizeof(g_pc_u8))) {
        ad_u8_to_gbk(g_pc_u8, g_pc_tmp, sizeof(g_pc_tmp));
        for (t = g_pc_tmp; *t; t++) if (*t == ';') *t = '|';
        t = g_pc_tmp;
        while (t && *t && g_pc_n < PC_MAX) {
            char *f[6];
            int k, ok = 1;
            for (k = 0; k < 6; k++) {
                char *bar;
                f[k] = t;
                bar = strchr(t, '|');
                if (k < 5) {
                    if (!bar) { ok = 0; break; }
                    *bar = 0;
                    t = bar + 1;
                } else {
                    if (bar) { *bar = 0; t = bar + 1; } else t = NULL;
                }
            }
            if (!ok) break;
            g_pc_slot[g_pc_n] = atoi(f[0]);
            g_pc_key[g_pc_n] = (unsigned int)strtoul(f[1], NULL, 10);
            g_pc_rarity[g_pc_n] = atoi(f[2]);
            g_pc_egg[g_pc_n] = atoi(f[3]);
            g_pc_hatched[g_pc_n] = atoi(f[4]);
            lstrcpynA(g_pc_name[g_pc_n], f[5], sizeof(g_pc_name[0]));
            g_pc_n++;
        }
    }
    g_pc_sel = -1;
    if (keep) {
        for (i = 0; i < g_pc_n; i++) if (g_pc_slot[i] == old_slot && g_pc_key[i] == old_key) { g_pc_sel = i; break; }
    }
    if (g_pc_scroll > g_pc_n - PC_VIEW) g_pc_scroll = g_pc_n - PC_VIEW;
    if (g_pc_scroll < 0) g_pc_scroll = 0;
    if (g_pc_sel >= 0) {
        if (g_pc_sel < g_pc_scroll) g_pc_scroll = g_pc_sel;
        if (g_pc_sel >= g_pc_scroll + PC_VIEW) g_pc_scroll = g_pc_sel - PC_VIEW + 1;
    }
    qlog("pet list ok: n=%d skipped=%d souls=%d", g_pc_n, g_pc_skipped, g_pc_souls);
    invalidate();
}

static void pc_scroll_by(int d)
{
    int maxs = g_pc_n - PC_VIEW;
    if (maxs < 0) maxs = 0;
    g_pc_scroll += d;
    if (g_pc_scroll < 0) g_pc_scroll = 0;
    if (g_pc_scroll > maxs) g_pc_scroll = maxs;
    invalidate();
}

static void pc_do_convert(void)
{
    char req[384], rep[512];
    if (g_pc_sel < 0 || g_pc_sel >= g_pc_n) { toast("请先选择要转化的宠物"); g_pc_confirm = 0; return; }
    if (g_pc_busy_until && (int)(GetTickCount() - g_pc_busy_until) < 0) { toast("转化处理中，请稍候"); g_pc_confirm = 0; return; }
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"pet_convert\",\"account_name\":\"%s\",\"slot\":%d,\"key\":%u}",
              g_acc_utf8, g_pc_slot[g_pc_sel], g_pc_key[g_pc_sel]);
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) {
        qlog("pet convert submit failed: %s", rep);
        toast("提交失败：服务端未响应或角色不在线");
        g_pc_confirm = 0;
        invalidate();
        return;
    }
    qlog("pet convert submit ok: slot=%d key=%u rarity=%d egg=%d hatched=%d name=%s",
         g_pc_slot[g_pc_sel], g_pc_key[g_pc_sel], g_pc_rarity[g_pc_sel], g_pc_egg[g_pc_sel], g_pc_hatched[g_pc_sel], g_pc_name[g_pc_sel]);
    g_pc_confirm = 0;
    g_pc_busy_until = GetTickCount() + 1800;
    g_pc_refresh_at = GetTickCount() + 1600;
    toast("已提交转化，奖励结果见游戏聊天栏");
    invalidate();
}

/* s192：一键批量 —— g_pc_bulk 1=一键转化稀有宠物 2=一键转化高级宠物 */
static void pc_do_bulk(void)
{
    static const char *bm[3] = {"", "rare", "high"};
    char req[384], rep[512];
    int mode = g_pc_bulk;
    if (mode < 1 || mode > 2) { g_pc_bulk = 0; return; }
    if (g_pc_busy_until && (int)(GetTickCount() - g_pc_busy_until) < 0) { toast("处理中，请稍候"); g_pc_bulk = 0; return; }
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"pet_bulk\",\"account_name\":\"%s\",\"mode\":\"%s\"}", g_acc_utf8, bm[mode]);
    req[sizeof(req) - 1] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) {
        qlog("pet bulk submit failed: %s", rep);
        toast("提交失败：服务端未响应或角色不在线");
        g_pc_bulk = 0;
        invalidate();
        return;
    }
    qlog("pet bulk submit ok: mode=%s rare_n=%d high_n=%d", bm[mode], g_pc_rare_n, g_pc_high_n);
    g_pc_bulk = 0;
    g_pc_busy_until = GetTickCount() + 1800;
    g_pc_refresh_at = GetTickCount() + 1600;
    toast("已提交一键转化，结果见游戏聊天栏");
    invalidate();
}

static void pc_click(int x, int y)
{
    if (in_rect(x, y, PC_LX + PC_LW - 92, PC_LY + 4, 80, 24)) { pc_refresh(); toast("列表已刷新"); return; }
    if (in_rect(x, y, PC_LX + 16, PC_PAGER_Y, 96, 26)) { pc_scroll_by(-PC_VIEW); return; }
    if (in_rect(x, y, PC_LX + 118, PC_PAGER_Y, 96, 26)) { pc_scroll_by(PC_VIEW); return; }
    if (x >= PC_LX && x < PC_LX + PC_LW && y >= PC_ROW_Y && y < PC_ROW_Y + PC_VIEW * PC_ROW_H) {
        int row = (y - PC_ROW_Y) / PC_ROW_H;
        int idx = g_pc_scroll + row;
        if (idx >= 0 && idx < g_pc_n) {
            g_pc_sel = idx;
            qlog("pet select idx=%d slot=%d key=%u rarity=%d egg=%d hatched=%d name=%s",
                 idx, g_pc_slot[idx], g_pc_key[idx], g_pc_rarity[idx], g_pc_egg[idx], g_pc_hatched[idx], g_pc_name[idx]);
            invalidate();
        }
        return;
    }
    if (in_rect(x, y, PC_BTN_X, PC_BTN_Y, PC_BTN_W, PC_BTN_H)) {
        if (g_pc_sel < 0 || g_pc_sel >= g_pc_n) { toast("请先在左侧选择要转化的宠物"); return; }
        if (g_pc_busy_until && (int)(GetTickCount() - g_pc_busy_until) < 0) { toast("转化处理中，请稍候"); return; }
        g_pc_confirm = 1;
        invalidate();
        return;
    }
    /* s192：一键按钮 */
    if (in_rect(x, y, PC_BTN_X, PC_BULK1_Y, PC_BTN_W, PC_BULK_H) ||
        in_rect(x, y, PC_BTN_X, PC_BULK2_Y, PC_BTN_W, PC_BULK_H)) {
        int mode = (y < PC_BULK2_Y) ? 1 : 2;
        int cnt = (mode == 1) ? g_pc_rare_n : g_pc_high_n;
        if (g_pc_busy_until && (int)(GetTickCount() - g_pc_busy_until) < 0) { toast("处理中，请稍候"); return; }
        if (cnt <= 0) {
            toast(mode == 1 ? "没有可转化的稀有宠物（限时/胶囊/锁定已过滤）"
                            : "没有可转化的高级宠物（限时/胶囊/锁定已过滤）");
            return;
        }
        g_pc_bulk = mode;
        qlog("pet bulk pick mode=%d cnt=%d", mode, cnt);
        invalidate();
        return;
    }
}

static void paint_pc_page(HDC dc)
{
    int i;
    char buf[192];
    panel_box(dc, PC_LX, PC_LY, PC_LW, PC_LH);
    text(dc, PC_LX + 12, PC_LY + 4, 180, 26, "宠物栏 · 可转化", C_GOLD, g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, PC_LX + 176, PC_LY + 6, 330, 24, "宠物 / 宠物蛋（限时·胶囊·已锁定自动过滤）", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    draw_button(dc, PC_LX + PC_LW - 92, PC_LY + 4, 80, 24, "刷新", 0);
    grad_h(dc, PC_LX + 12, PC_LY + 30, PC_LW - 24, 1, RGB(120, 92, 48), RGB(50, 36, 20));
    text(dc, PC_LX + 20, PC_HDR_Y, 40, 24, "位置", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, PC_LX + 66, PC_HDR_Y, 104, 24, "类型", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, PC_LX + 176, PC_HDR_Y, 400, 24, "宠物名称", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    if (g_pc_n == 0) {
        text(dc, PC_LX + 14, PC_ROW_Y + 130, PC_LW - 28, 30, "暂无可转化的宠物（限时 / 胶囊 / 已锁定 / 无法识别的宠物已自动过滤）",
             C_DIM, g_f_body, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    }
    for (i = 0; i < PC_VIEW; i++) {
        int idx = g_pc_scroll + i;
        int ry = PC_ROW_Y + i * PC_ROW_H;
        int sel;
        COLORREF kc;
        if (idx >= g_pc_n) break;
        sel = (idx == g_pc_sel);
        kc = rar_col(g_pc_rarity[idx]);
        grad_v(dc, PC_LX + 10, ry, PC_LW - 20, PC_ROW_H - 2, sel ? RGB(86, 34, 20) : RGB(32, 23, 14), sel ? RGB(58, 22, 14) : RGB(18, 13, 9));
        stroke_box(dc, PC_LX + 10, ry, PC_LW - 21, PC_ROW_H - 3, sel ? RGB(232, 170, 96) : RGB(62, 48, 32));
        if (sel) fill_box(dc, PC_LX + 10, ry, 3, PC_ROW_H - 2, RGB(230, 150, 70));
        _snprintf(buf, sizeof(buf), "%02d", g_pc_slot[idx]);
        buf[sizeof(buf) - 1] = 0;
        text(dc, PC_LX + 20, ry, 40, PC_ROW_H - 2, buf, sel ? RGB(255, 236, 200) : RGB(190, 176, 152), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        text(dc, PC_LX + 66, ry, 104, PC_ROW_H - 2, pc_kind_text(idx), kc, g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        text(dc, PC_LX + 176, ry, PC_LW - 190, PC_ROW_H - 2, g_pc_name[idx],
             sel ? RGB(255, 240, 214) : kc, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    }
    {
        int pages = (g_pc_n + PC_VIEW - 1) / PC_VIEW; if (pages < 1) pages = 1;
        int cur = g_pc_scroll / PC_VIEW + 1;
        draw_button(dc, PC_LX + 16, PC_PAGER_Y, 96, 26, "▲ 上页", g_pc_scroll > 0 ? 0 : 2);
        draw_button(dc, PC_LX + 118, PC_PAGER_Y, 96, 26, "▼ 下页", g_pc_scroll + PC_VIEW < g_pc_n ? 0 : 2);
        _snprintf(buf, sizeof(buf), "第 %d / %d 页 · 可转化 %d 件 · 已过滤 %d 件", cur, pages, g_pc_n, g_pc_skipped);
        buf[sizeof(buf) - 1] = 0;
        text(dc, PC_LX + 224, PC_PAGER_Y, PC_LW - 238, 26, buf, RGB(214, 186, 130), g_f_small, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    }

    panel_box(dc, PC_RX, PC_RY, PC_RW, PC_RH);
    text(dc, PC_RX + 12, PC_RY + 4, 260, 28, "宠物转化 · 奖励规则", C_GOLD, g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    grad_h(dc, PC_RX + 12, PC_RY + 34, PC_RW - 24, 1, RGB(120, 92, 48), RGB(50, 36, 20));
    /* s192：稀有标题改紫色（与列表/提示框稀有宠物紫色一致） */
    text(dc, PC_RX + 14, PC_RY + 40, 290, 22, "【稀有宠物蛋】", rar_col(2), g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, PC_RX + 14, PC_RY + 61, 292, 20, "80%：10~12　/　20%：13~15 灿烂灵魂", RGB(232, 220, 200), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, PC_RX + 14, PC_RY + 84, 290, 22, "【稀有宠物】", rar_col(2), g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, PC_RX + 14, PC_RY + 105, 292, 20, "80%：8~10　/　20%：11~13 灿烂灵魂", RGB(232, 220, 200), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, PC_RX + 14, PC_RY + 128, 290, 22, "【高级宠物蛋】", RGB(168, 206, 255), g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, PC_RX + 14, PC_RY + 149, 292, 20, "80%：5~7　/　20%：8~10 灿烂灵魂", RGB(232, 220, 200), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, PC_RX + 14, PC_RY + 172, 290, 22, "【高级宠物】", RGB(168, 206, 255), g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, PC_RX + 14, PC_RY + 193, 292, 20, "80%：3~5　/　20%：6~8 灿烂灵魂", RGB(232, 220, 200), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, PC_RX + 14, PC_RY + 216, 292, 20, "※ 名称不含「宠物蛋」按宠物档（蛋档 -2）", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    grad_h(dc, PC_RX + 12, PC_RY + 240, PC_RW - 24, 1, RGB(110, 84, 44), RGB(50, 36, 20));
    _snprintf(buf, sizeof(buf), "当前拥有：灿烂的宇宙灵魂 ×%d", g_pc_souls);
    buf[sizeof(buf) - 1] = 0;
    text(dc, PC_RX + 14, PC_RY + 248, 292, 22, buf, RGB(255, 226, 150), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    grad_h(dc, PC_RX + 12, PC_RY + 278, PC_RW - 24, 1, RGB(110, 84, 44), RGB(50, 36, 20));
    if (g_pc_sel >= 0 && g_pc_sel < g_pc_n) {
        _snprintf(buf, sizeof(buf), "已选：[%02d] %s", g_pc_slot[g_pc_sel], g_pc_name[g_pc_sel]);
        buf[sizeof(buf) - 1] = 0;
        text(dc, PC_RX + 14, PC_RY + 286, 292, 22, buf, RGB(255, 236, 200), g_f_bold, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        _snprintf(buf, sizeof(buf), "类型：%s", pc_kind_text(g_pc_sel));
        buf[sizeof(buf) - 1] = 0;
        text(dc, PC_RX + 14, PC_RY + 308, 292, 22, buf, rar_col(g_pc_rarity[g_pc_sel]), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        _snprintf(buf, sizeof(buf), "奖励：%s（灿烂的宇宙灵魂）", pc_range_short(g_pc_sel));
        buf[sizeof(buf) - 1] = 0;
        text(dc, PC_RX + 14, PC_RY + 330, 292, 20, buf, RGB(255, 226, 150), g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    } else {
        text(dc, PC_RX + 14, PC_RY + 286, 292, 22, "已选：请在左侧点选一只宠物", C_DIM, g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    }
    draw_button(dc, PC_BTN_X, PC_BTN_Y, PC_BTN_W, PC_BTN_H, "转化选中宠物", (g_pc_sel >= 0 && g_pc_sel < g_pc_n) ? 1 : 2);
    /* s192：两枚一键按钮（数量随服务端 pet_list 实时下发） */
    _snprintf(buf, sizeof(buf), "一键转化稀有宠物（%d 只）", g_pc_rare_n);
    buf[sizeof(buf) - 1] = 0;
    draw_button(dc, PC_BTN_X, PC_BULK1_Y, PC_BTN_W, PC_BULK_H, buf, g_pc_rare_n > 0 ? 0 : 2);
    _snprintf(buf, sizeof(buf), "一键转化高级宠物（%d 只）", g_pc_high_n);
    buf[sizeof(buf) - 1] = 0;
    draw_button(dc, PC_BTN_X, PC_BULK2_Y, PC_BTN_W, PC_BULK_H, buf, g_pc_high_n > 0 ? 0 : 2);
    text(dc, PC_RX + 14, PC_BULK2_Y + 36, 292, 20, "· 一键操作均需弹窗确认；结果见聊天栏", C_DIM, g_f_small, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
}

static void paint_pc_confirm(HDC dc)
{
    int bx = 230, by = 215, bw = 500, bh = 232;
    char line[160];
    fill_a(dc, 0, 0, WIN_W, WIN_H, RGB(0, 0, 0), 150);
    fill_a(dc, bx, by, bw, bh, RGB(22, 14, 9), 246);
    stroke_box(dc, bx, by, bw - 1, bh - 1, C_GOLD);
    stroke_box(dc, bx + 2, by + 2, bw - 5, bh - 5, RGB(120, 88, 40));
    text(dc, bx + 24, by + 16, bw - 48, 30, "确认转化该宠物？", RGB(255, 220, 130), g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    if (g_pc_sel >= 0 && g_pc_sel < g_pc_n) {
        _snprintf(line, sizeof(line), "· 转化对象：[%02d] %s（%s）", g_pc_slot[g_pc_sel], g_pc_name[g_pc_sel], pc_kind_text(g_pc_sel));
        line[sizeof(line) - 1] = 0;
        text(dc, bx + 26, by + 54, bw - 40, 22, line, RGB(232, 220, 200), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
        _snprintf(line, sizeof(line), "· 奖励：%s", pc_range_text(g_pc_sel));
        line[sizeof(line) - 1] = 0;
        text(dc, bx + 26, by + 80, bw - 40, 22, line, RGB(232, 220, 200), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    }
    text(dc, bx + 26, by + 106, bw - 40, 22, "· 转化后该宠物将被消耗，不可撤销", RGB(255, 160, 110), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    draw_button(dc, 262, 366, 210, 40, "确认转化", 1);
    draw_button(dc, 486, 366, 150, 40, "取消", 0);
}

/* s192：一键批量二次确认弹窗（复用 paint_pc_confirm 的框体与按钮坐标） */
static void paint_pc_bulk_confirm(HDC dc)
{
    int bx = 230, by = 215, bw = 500, bh = 232;
    char line[200];
    const char *title;
    int n;
    if (g_pc_bulk == 1) { title = "确认一键转化稀有宠物？"; n = g_pc_rare_n; }
    else { title = "确认一键转化高级宠物？"; n = g_pc_high_n; }
    fill_a(dc, 0, 0, WIN_W, WIN_H, RGB(0, 0, 0), 150);
    fill_a(dc, bx, by, bw, bh, RGB(22, 14, 9), 246);
    stroke_box(dc, bx, by, bw - 1, bh - 1, C_GOLD);
    stroke_box(dc, bx + 2, by + 2, bw - 5, bh - 5, RGB(120, 88, 40));
    text(dc, bx + 24, by + 16, bw - 48, 30, title, RGB(255, 220, 130), g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    _snprintf(line, sizeof(line), "· 对象：宠物栏中全部 %d 只可转化的%s（含宠物蛋/已孵化）", n, g_pc_bulk == 1 ? "稀有宠物" : "高级宠物");
    line[sizeof(line) - 1] = 0;
    text(dc, bx + 26, by + 54, bw - 40, 22, line, RGB(232, 220, 200), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, bx + 26, by + 80, bw - 40, 22,
         g_pc_bulk == 1 ? "· 每只：宠物蛋 10~15 / 宠物 8~13 灿烂的宇宙灵魂（80%/20% 档）"
                        : "· 每只：宠物蛋 5~10 / 宠物 3~8 灿烂的宇宙灵魂（80%/20% 档）",
         RGB(232, 220, 200), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, bx + 26, by + 106, bw - 40, 22, "· 转化后这些宠物直接消失，不可撤销", RGB(255, 160, 110), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    draw_button(dc, 262, 366, 210, 40, "确认转化", 1);
    draw_button(dc, 486, 366, 150, 40, "取消", 0);
}

/* ---------------- 绘图：总入口 ---------------- */
/* s331：内辅「决斗场」按钮常量（右下角，放在页脚，4 个页签都可见） */
#define PVP_LEAVE_W 88
#define PVP_LEAVE_X (WIN_W - 16 - PVP_LEAVE_W)
#define PVP_BTN_W   150
#define PVP_BTN_X   (PVP_LEAVE_X - 8 - PVP_BTN_W)

static void pvp_enter_click(void);
static void pvp_leave_click(void);

static void paint_footer(HDC dc)
{
    grad_h(dc, 16, FOOT_Y - 6, WIN_W - 32, 1, RGB(120, 92, 48), RGB(50, 36, 20));
    /* 保存/默认按钮页：1=深渊燃魂 2=快捷行囊 3=上帝模式 4=巅峰模式 */
    draw_button(dc, 16, FOOT_Y, 150, 30, "保存设置", 1);
    draw_button(dc, 176, FOOT_Y, 150, 30, "恢复默认设置", 0);
    /* s331：决斗场一键入口（s282 已真机打通的 PVP 全链路）：两人各点一次「决斗场」即可开局 */
    draw_button(dc, PVP_BTN_X, FOOT_Y, PVP_BTN_W, 30, "决斗场", 1);
    draw_button(dc, PVP_LEAVE_X, FOOT_Y, PVP_LEAVE_W, 30, "离房", 0);
    if (g_toast[0]) text(dc, 338, FOOT_Y, PVP_BTN_X - 344, 30, g_toast, RGB(255, 220, 130), g_f_body, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
}

static void paint_confirm(HDC dc)
{
    int bx = 230, by = 215, bw = 500, bh = 232;
    fill_a(dc, 0, 0, WIN_W, WIN_H, RGB(0, 0, 0), 150);
    fill_a(dc, bx, by, bw, bh, RGB(22, 14, 9), 246);
    stroke_box(dc, bx, by, bw - 1, bh - 1, C_GOLD);
    stroke_box(dc, bx + 2, by + 2, bw - 5, bh - 5, RGB(120, 88, 40));
    text(dc, bx + 24, by + 16, bw - 48, 30, "确认开启深渊模式？", RGB(255, 220, 130), g_f_h2, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, bx + 26, by + 56, bw - 40, 22, "· 立即完成本角色全部深渊任务", RGB(232, 220, 200), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, bx + 26, by + 82, bw - 40, 22, "· 永久获得各地图深渊模式准入资格", RGB(232, 220, 200), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, bx + 26, by + 108, bw - 40, 22, "· 开启后不可撤销（不可关闭）", RGB(255, 160, 110), g_f_body, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    draw_button(dc, 262, 366, 210, 40, "确认开启", 1);
    draw_button(dc, 486, 366, 150, 40, "取消", 0);
}

static void paint_main(HDC dc)
{
    int i;
    ensure_fonts();
    if (g_bg_dc) StretchBlt(dc, 0, 0, WIN_W, WIN_H, g_bg_dc, 0, 0, g_bg_w, g_bg_h, SRCCOPY);
    else fill_box(dc, 0, 0, WIN_W, WIN_H, RGB(22, 16, 12));

    /* 标题栏 */
    fill_a(dc, 0, 0, WIN_W, TITLE_H, RGB(8, 5, 4), 175);
    grad_h(dc, 0, TITLE_H - 2, WIN_W, 2, RGB(226, 178, 88), RGB(120, 72, 26));
    draw_emblem(dc, 14, 7, 30);
    text(dc, 54, 2, 330, 40, QOL_TITLE, RGB(255, 222, 140), g_f_title, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
    text(dc, WIN_W - 268, 8, 192, 28, "按 ~ 键呼出或关闭", RGB(220, 196, 154), g_f_body, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
    {
        int cx = WIN_W - 44, cy = 11;
        fill_a(dc, cx, cy, 28, 24, RGB(64, 22, 10), 190);
        stroke_box(dc, cx, cy, 27, 23, RGB(176, 132, 74));
        {
            HPEN pen = CreatePen(PS_SOLID, 2, RGB(244, 214, 154));
            HPEN op = (HPEN)SelectObject(dc, pen);
            MoveToEx(dc, cx + 8, cy + 6, NULL); LineTo(dc, cx + 20, cy + 18);
            MoveToEx(dc, cx + 20, cy + 6, NULL); LineTo(dc, cx + 8, cy + 18);
            SelectObject(dc, op);
            DeleteObject(pen);
        }
    }

    /* 页签（s276c 起 4 个；s328：第 5 个「隐藏副本」页签已移除——隐藏副本入口只在 GM MOD / 活动页，内辅不再给页签） */
    for (i = 1; i <= 4; i++) {
        int tx = TAB_X0 + (i - 1) * TAB_STEP, ty = TAB_Y;
        int is_god = (i == 3);
        if (i == g_tab) {
            if (is_god) grad_h(dc, tx, ty, TAB_W, TAB_H, RGB(150, 44, 34), RGB(78, 16, 12));
            else grad_h(dc, tx, ty, TAB_W, TAB_H, RGB(158, 70, 26), RGB(86, 30, 10));
            fill_box(dc, tx, ty, TAB_W, 2, is_god ? RGB(255, 170, 130) : RGB(255, 214, 130));
            stroke_box(dc, tx, ty, TAB_W - 1, TAB_H - 1, is_god ? RGB(240, 150, 110) : C_GOLD2);
            text(dc, tx, ty, TAB_W, TAB_H, g_tab_names[i], is_god ? RGB(255, 226, 200) : RGB(255, 232, 170), g_f_bold, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        } else {
            fill_a(dc, tx, ty, TAB_W, TAB_H, RGB(30, 10, 8), 190);
            stroke_box(dc, tx, ty, TAB_W - 1, TAB_H - 1, RGB(150, 74, 54));
            text(dc, tx, ty, TAB_W, TAB_H, g_tab_names[i], RGB(246, 190, 156), g_f_bold, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        }
    }

    /* 页面内容 */
    switch (g_tab) {
    case 1: paint_abyss_page(dc); break;
    case 2: paint_qol_page(dc); break;
    case 3: paint_god_page(dc); break;
    case 4: paint_peak_page(dc); break;
    }
    paint_footer(dc);

    paint_dd_popup(dc);
    if (g_ab_confirm) paint_confirm(dc);
    if (g_god_alert_n > 0) paint_god_alert(dc);
    if (g_pk_alert_n > 0) paint_peak_alert(dc);
    if (0 && g_rv_open) paint_rare_dialog(dc);   /* s164: s162 内辅自选兑换窗停用（改用商城原生兑换，禁止内辅做券功能） */
    if (0 && g_cv_open) paint_cosmo_dialog(dc);   /* s207b: s205 礼盒自选窗停用（7750 改随机抽取袖珍罐，无自选窗） */
}

/* ---------------- 页面切换 / 输入框 ---------------- */
static void sync_edit_vis(void);

static void god_refresh(void);

static void set_tab(int t)
{
    if (t < 1 || t > 4) return;
    g_tab = t;
    g_dd_open = -1;
    g_hover = -1;
    g_capture = -1;
    g_god_capture = 0;
    g_hk_cap = -1;
    g_ab_confirm = 0;
    g_ad_confirm = 0;
    g_ad_bulk = 0;
    g_pc_confirm = 0;
    g_pc_bulk = 0;
    g_god_alert_n = 0;
    g_pk_alert_n = 0;
    g_pk_sl_drag = 0;   /* s212：切页时取消刻度尺拖动 */
    if (t == 1) abyss_refresh();
    if (t == 3) god_refresh();
    if (t == 4) peak_refresh();
    sync_edit_vis();
    qlog("tab -> %d", t);
    invalidate();
}

/* s182 图鉴词典子页切换：0=装备 1=卡片 2=宠物 */
static void set_sub(int s)
{
    if (s < 0 || s > 2) return;
    g_sub = s;
    g_dd_open = -1;
    g_hover = -1;
    sync_edit_vis();
    qlog("sub -> %d", s);
    invalidate();
}

static void show_rate_edits_text(void);
static void show_ms_edits_text(void);

static void on_edit_change(int id)
{
    if (g_edit_prog) return;
    if (id == ED_EQ_NAME || id == ED_EQ_LV0 || id == ED_EQ_LV1) { filter_eq(); }
    else if (id == ED_CD_NAME) { filter_card2(); }
    else if (id == ED_PT_NAME) { filter_pet(); }
    else if (id >= ED_RATE0 && id < ED_RATE0 + 4) {
        int i = id - ED_RATE0;
        char t[32];
        read_edit(g_ed_rate[i], t, sizeof(t));
        g_arate[i] = rate_parse(t);
    } else if (id >= 200 && id < 200 + TURBO_SLOTS) {
        int i = id - 200;
        char t[16];
        read_edit(g_ed_ms[i], t, sizeof(t));
        g_slot[i].ms = clamp_int(atoi(t), 1, 2000);
    } else if (id >= 300 && id < 300 + GOD_N) {
        int i = id - 300;
        char t[16];
        read_edit(g_ed_god[i], t, sizeof(t));
        g_god_val_edit[i] = clamp_int(atoi(t), 0, GOD_MAXVAL);
    } else if (id == 400) {
        char t[16];
        read_edit(g_ed_pk[0], t, sizeof(t));
        g_pk_hlv = t[0] ? atoi(t) : 0;   /* s185：框内数字 = 目标等级；空 = 0（保存时按无效/不改处理，见 pk_validate） */
        g_pk_hlv_dirty = 1;
    } else if (id == 401) {
        /* s187 模块6：副职业目标等级框（1–11） */
        char t[16];
        read_edit(g_ed_pk[1], t, sizeof(t));
        g_pk_el = t[0] ? atoi(t) : 0;
        g_pk_el_dirty = 1;
    } else if (id == 402) {
        /* s212 模块4：强化成功率 % 框（0–100）；s226：改数值即自动勾选「启用」 */
        char t[16];
        read_edit(g_ed_pk[2], t, sizeof(t));
        g_pk_enh = clamp_int(t[0] ? atoi(t) : 0, 0, 100);
        g_pk_enh_on = 1;
    } else if (id == 403) {
        /* s212 模块5：合成必中率 % 框（0–100）；s226：改数值即自动勾选「启用」 */
        char t[16];
        read_edit(g_ed_pk[3], t, sizeof(t));
        g_pk_cs = clamp_int(t[0] ? atoi(t) : 0, 0, 100);
        g_pk_cs_on = 1;
    } else if (id == 404) {
        /* s235 模块1 宠物目标等级框（1..pet_max；空 = 0 → 保存按无效处理） */
        char t[16];
        read_edit(g_ed_pk[4], t, sizeof(t));
        g_pk_hplv = t[0] ? atoi(t) : 0;
        g_pk_hplv_dirty = 1;
    } else if (id >= 501 && id <= 504) {
        /* s190：热键分解/出售 各自等级范围（501 分解下限 / 502 分解上限 / 503 出售下限 / 504 出售上限）
         * 留空 = 0（默认 1 / 60）；非数字按 0；越界（>60）钳到 60 */
        char t[8];
        int v;
        read_edit(g_ed_lv[id - 501], t, sizeof(t));
        v = t[0] ? atoi(t) : 0;
        v = clamp_int(v, 0, 60);
        switch (id) {
        case 501: g_disj_lv_min = v; break;
        case 502: g_disj_lv_max = v; break;
        case 503: g_sell_lv_min = v; break;
        case 504: g_sell_lv_max = v; break;
        }
    }
    invalidate();
}

static void show_rate_edits_text(void)
{
    int i;
    g_edit_prog = 1;
    for (i = 0; i < 4; i++) {
        char b[16];
        if (!g_ed_rate[i]) continue;
        rate_fmt(g_arate[i], b, sizeof(b));
        SetWindowTextA(g_ed_rate[i], b);
    }
    g_edit_prog = 0;
}

static void show_ms_edits_text(void)
{
    int i;
    g_edit_prog = 1;
    for (i = 0; i < TURBO_SLOTS; i++) {
        char b[16];
        if (!g_ed_ms[i]) continue;
        _snprintf(b, sizeof(b), "%d", g_slot[i].ms);
        b[sizeof(b) - 1] = 0;
        SetWindowTextA(g_ed_ms[i], b);
    }
    g_edit_prog = 0;
}

/* s190：4 个等级输入框（0=留空 → 显示为空；否则显示数字） */
static void show_qol_lv_edits_text(void)
{
    int i, vals[4];
    vals[0] = g_disj_lv_min; vals[1] = g_disj_lv_max; vals[2] = g_sell_lv_min; vals[3] = g_sell_lv_max;
    g_edit_prog = 1;
    for (i = 0; i < 4; i++) {
        char b[8];
        if (!g_ed_lv[i]) continue;
        if (vals[i] <= 0) b[0] = 0;
        else { _snprintf(b, sizeof(b), "%d", vals[i]); b[sizeof(b) - 1] = 0; }
        SetWindowTextA(g_ed_lv[i], b);
    }
    g_edit_prog = 0;
}

static void sync_edit_vis(void)
{
    /* s182 重编号：图鉴词典(0，子页 g_sub 0/1/2 决定显示哪张图的编辑框) 深渊燃魂(1) 内辅功能(2) 上帝模式(3) 巅峰模式(4) */
    int show0 = (g_tab == 0 && g_sub == 0), show1 = (g_tab == 0 && g_sub == 1), show2 = (g_tab == 0 && g_sub == 2), show3 = (g_tab == 1), show4 = (g_tab == 2), show5 = (g_tab == 3 && g_god_alert_n == 0);
    int show6 = (g_tab == 4 && g_pk_alert_n == 0 && g_ab_confirm == 0);
    if (0 && g_rv_open) { show0 = show1 = show2 = show3 = show4 = show5 = show6 = 0; }   /* s164: s162 自选兑换窗停用 */
    if (0 && g_cv_open) { show0 = show1 = show2 = show3 = show4 = show5 = show6 = 0; }   /* s207b: s205 礼盒自选窗停用 */
    if (g_ed_eq_name) ShowWindow(g_ed_eq_name, show0 ? SW_SHOWNA : SW_HIDE);
    if (g_ed_eq_lv0) ShowWindow(g_ed_eq_lv0, show0 ? SW_SHOWNA : SW_HIDE);
    if (g_ed_eq_lv1) ShowWindow(g_ed_eq_lv1, show0 ? SW_SHOWNA : SW_HIDE);
    if (g_ed_cd_name) ShowWindow(g_ed_cd_name, show1 ? SW_SHOWNA : SW_HIDE);
    if (g_ed_pt_name) ShowWindow(g_ed_pt_name, show2 ? SW_SHOWNA : SW_HIDE);
    {
        int i;
        for (i = 0; i < 4; i++) if (g_ed_rate[i]) ShowWindow(g_ed_rate[i], show3 ? SW_SHOWNA : SW_HIDE);
        for (i = 0; i < GOD_N; i++) if (g_ed_god[i]) ShowWindow(g_ed_god[i], show5 ? SW_SHOWNA : SW_HIDE);
        for (i = 0; i < 4; i++) if (g_ed_pk[i]) ShowWindow(g_ed_pk[i], show6 ? SW_SHOWNA : SW_HIDE);   /* s212：4 个框（400 等级 / 401 副职业等级 / 402 强化成功率% / 403 合成必中率%） */
        /* s235：404 宠物目标等级框 —— 仅巅峰页且已穿戴出战宠物时显示（未穿戴时隐藏，区域画灰字提示） */
        if (g_ed_pk[4]) ShowWindow(g_ed_pk[4], (show6 && g_pk_pet_has) ? SW_SHOWNA : SW_HIDE);
        for (i = 0; i < 4; i++) if (g_ed_lv[i]) ShowWindow(g_ed_lv[i], show4 ? SW_SHOWNA : SW_HIDE);   /* s190：快捷行囊页 4 个等级范围输入框 */
    }
}

typedef struct { HWND hwnd; int x, y, w, h; } EdPos;
static EdPos g_edpos[64];
static int   g_edpos_n = 0;

static void l2p(int lx, int ly, int lw, int lh, int *px, int *py, int *pw, int *ph)
{
    *px = lx * g_win_w / WIN_W;
    *py = ly * g_win_h / WIN_H;
    *pw = lw * g_win_w / WIN_W;
    *ph = lh * g_win_h / WIN_H;
    if (*pw < 10) *pw = 10;
    if (*ph < 10) *ph = 10;
}

static void layout_edits(void)
{
    int i, px, py, pw, ph;
    for (i = 0; i < g_edpos_n; i++) {
        if (!g_edpos[i].hwnd) continue;
        l2p(g_edpos[i].x, g_edpos[i].y, g_edpos[i].w, g_edpos[i].h, &px, &py, &pw, &ph);
        SetWindowPos(g_edpos[i].hwnd, NULL, px, py, pw, ph, SWP_NOZORDER | SWP_NOACTIVATE);
    }
}

static HWND mk_edit_style(int id, int x, int y, int w, int h, int maxlen, DWORD style)
{
    int px, py, pw, ph;
    HWND e;
    /* s187：Win32 单行 EDIT 文本贴顶，不垂直居中 → 把控件高度收到 22 并把 y 下移 (h-22)/2 实现垂直居中；
     * 多行框（ES_MULTILINE，品质清单）保持原坐标与高度 */
    if (!(style & ES_MULTILINE)) {
        int eh = h < 22 ? h : 22;
        y += (h - eh) / 2;
        h = eh;
    }
    l2p(x, y, w, h, &px, &py, &pw, &ph);
    e = CreateWindowExA(0, "EDIT", "", WS_CHILD | style,
                        px, py, pw, ph, g_hwnd_panel, (HMENU)(INT_PTR)id, g_hinst, NULL);
    if (e) {
        SendMessageA(e, WM_SETFONT, (WPARAM)g_f_body, TRUE);
        SendMessageA(e, EM_SETLIMITTEXT, (WPARAM)maxlen, 0);
    }
    if (g_edpos_n < 64) {
        g_edpos[g_edpos_n].hwnd = e;
        g_edpos[g_edpos_n].x = x; g_edpos[g_edpos_n].y = y;
        g_edpos[g_edpos_n].w = w; g_edpos[g_edpos_n].h = h;
        g_edpos_n++;
    }
    return e;
}

static HWND mk_edit(int id, int x, int y, int w, int h, int maxlen)
{
    return mk_edit_style(id, x, y, w, h, maxlen, ES_CENTER | ES_AUTOHSCROLL);   /* s185：管家全部板块带框的输入数据一律居中对齐 */
}

static void create_edits(void)
{
    int i;
    g_ed_eq_name = mk_edit(ED_EQ_NAME, 46, 102, 94, 22, 24);
    g_ed_eq_lv0  = mk_edit(ED_EQ_LV0, 280, 102, 30, 22, 3);
    g_ed_eq_lv1  = mk_edit(ED_EQ_LV1, 322, 102, 30, 22, 3);
    g_ed_cd_name = mk_edit(ED_CD_NAME, 46, 102, 150, 22, 24);
    g_ed_pt_name = mk_edit(ED_PT_NAME, 46, 102, 150, 22, 24);
    for (i = 0; i < 4; i++) g_ed_rate[i] = mk_edit(ED_RATE0 + i, 182, 238 + i * 34, 70, 22, 6);
    /* s276：连发设置已移至一键登录器，管家不再创建连发间隔输入框（原 200+i 残留 EDIT 会叠在右栏品质块上显示 100） */
    /* 上帝模式：14 项全部为可直写项，创建数值输入框（ID 300+原下标，纯数字）；s172 起无「自动」项 */
    for (i = 0; i < GOD_SHOW_N; i++) {
        int gi = g_god_show[i], col, r, x0;
        if (g_god_support[gi] != 0) continue;
        col = i / GOD_ROWS; r = i % GOD_ROWS;
        x0 = col == 0 ? GOD_COL0_X : GOD_COL1_X;
        g_ed_god[gi] = mk_edit_style(300 + gi, x0 + GOD_EDIT_DX, GOD_ROW_Y0 + r * GOD_ROW_H + 7, GOD_EDIT_W, GOD_EDIT_H, 6, ES_CENTER | ES_AUTOHSCROLL | ES_NUMBER);
        if (g_ed_god[gi]) SendMessageA(g_ed_god[gi], WM_SETFONT, (WPARAM)g_f_god, TRUE);
    }
    show_rate_edits_text();
    show_ms_edits_text();
    god_show_edits_text();
    /* 巅峰模式（s212）：模块1 目标等级框（ID 400，刻度尺正上方居中，纯数字、居中）+ 模块4 强化成功率%（ID 402）+ 模块5 合成必中率%（ID 403） */
    g_ed_pk[0] = mk_edit_style(400, PK_LV_ED_X, PK_LV_ED_Y, PK_LV_ED_W, PK_LV_ED_H, 2, ES_CENTER | ES_AUTOHSCROLL | ES_NUMBER);
    if (g_ed_pk[0]) SendMessageA(g_ed_pk[0], WM_SETFONT, (WPARAM)g_f_god, TRUE);
    /* s187 模块6 副职业专职：目标等级框（ID 401，纯数字、居中；- / + 步进与保存共用） */
    g_ed_pk[1] = mk_edit_style(401, PK_EJ_ED_X, PK_EJ_ED_Y, PK_EJ_ED_W, PK_EJ_ED_H, 2, ES_CENTER | ES_AUTOHSCROLL | ES_NUMBER);
    if (g_ed_pk[1]) SendMessageA(g_ed_pk[1], WM_SETFONT, (WPARAM)g_f_god, TRUE);
    /* s212 模块4/5：刻度尺正上方数值框（0–100，纯数字居中） */
    g_ed_pk[2] = mk_edit_style(402, PK_M4_ED_X, PK_M4_ED_Y, PK_MQ_ED_W, PK_MQ_ED_H, 3, ES_CENTER | ES_AUTOHSCROLL | ES_NUMBER);
    if (g_ed_pk[2]) SendMessageA(g_ed_pk[2], WM_SETFONT, (WPARAM)g_f_god, TRUE);
    g_ed_pk[3] = mk_edit_style(403, PK_M5_ED_X, PK_M5_ED_Y, PK_MQ_ED_W, PK_MQ_ED_H, 3, ES_CENTER | ES_AUTOHSCROLL | ES_NUMBER);
    if (g_ed_pk[3]) SendMessageA(g_ed_pk[3], WM_SETFONT, (WPARAM)g_f_god, TRUE);
    /* s235 模块1 宠物目标等级框（ID 404，外框 y 与角色升级框一致；未穿戴宠物时由 sync_edit_vis 隐藏） */
    g_ed_pk[4] = mk_edit_style(404, PK_LV_ED_X, PK_PET_ED_Y, PK_LV_ED_W, PK_LV_ED_H, 2, ES_CENTER | ES_AUTOHSCROLL | ES_NUMBER);
    if (g_ed_pk[4]) SendMessageA(g_ed_pk[4], WM_SETFONT, (WPARAM)g_f_god, TRUE);
    pk_show_edits_text();
    /* s190 快捷行囊：热键分解 / 热键出售 各自等级范围 4 个输入框（ID 501..504；纯数字居中；留空=未填）
     *   [0]=501 分解下限  [1]=502 分解上限  [2]=503 出售下限  [3]=504 出售上限 */
    for (i = 0; i < 4; i++) {
        int ex = (i % 2 == 0) ? QOL_LV_ED1_X : QOL_LV_ED2_X;
        int ey = (i < 2 ? QOL_C1_Y : QOL_C2_Y) + QOL_LV_OFS;
        g_ed_lv[i] = mk_edit_style(501 + i, ex, ey, QOL_LV_ED_W, 22, 2, ES_CENTER | ES_AUTOHSCROLL | ES_NUMBER);
    }
    show_qol_lv_edits_text();
    sync_edit_vis();
}

/* ---------------- 点击处理 ---------------- */
static void hide_panel(void);

static void sb_click(int page, int y)
{
    int th, ty = sb_thumb(page, &th);
    int total = page == 0 ? g_eq_vn : (page == 1 ? g_card_vn : g_pet_vn);
    if (total <= LIST_ROWS) return;
    if (y >= ty && y < ty + th) {
        g_sb_drag = 1;
        g_sb_page = page;
        g_sb_grab = y - ty;
        SetCapture(g_hwnd_panel);
    } else if (y < ty) {
        g_scroll[page] -= LIST_ROWS;
        sb_clamp(page);
    } else {
        g_scroll[page] += LIST_ROWS;
        sb_clamp(page);
    }
    invalidate();
}

static void on_mouse_move(int x, int y)
{
    /* s212 巅峰模式 模块1/4/5 刻度尺拖动：按住滑块/轨道移动即改值（同步上方数值框） */
    if (g_pk_sl_drag) {
        if (g_pk_sl_drag == 1) pk_sl_set(1, pk_sl_val_from_x(x, PK_SL1_X, PK_SL1_W, 1, 60));
        else if (g_pk_sl_drag == 2) pk_sl_set(2, pk_sl_val_from_x(x, PK_SL2_X, PK_SL2_W, 0, 100));
        else if (g_pk_sl_drag == 3) pk_sl_set(3, pk_sl_val_from_x(x, PK_SL2_X, PK_SL2_W, 0, 100));
        else if (g_pk_sl_drag == 4) pk_sl_set(4, pk_sl_val_from_x(x, PK_SL1_X, PK_SL1_W, 1, g_pk_pet_max >= 2 ? g_pk_pet_max : 50));   /* s235 宠物等级 */
        invalidate();
        return;
    }
    if (g_sb_drag) {
        int th, page = g_sb_page;
        int total = page == 0 ? g_eq_vn : (page == 1 ? g_card_vn : g_pet_vn);
        int mx = total - LIST_ROWS;
        sb_thumb(page, &th);
        if (mx > 0) {
            int span = LIST_H - th;
            int off = y - g_sb_grab - LIST_Y0;
            if (off < 0) off = 0;
            if (off > span) off = span;
            if (span > 0) g_scroll[page] = off * mx / span;
            else g_scroll[page] = 0;
            sb_clamp(page);
            invalidate();
        }
    }
    if (!g_sb_drag && g_tab == 2) {
        int nh = qol_row_at(x, y);
        if (nh != g_hover) { g_hover = nh; invalidate(); }
    }
}

static void on_mouse_up(void)
{
    if (g_pk_sl_drag) {
        qlog("peak slider drag end which=%d lv=%d psv=%d enh=%d cs=%d", g_pk_sl_drag, g_pk_hlv, g_pk_hplv, g_pk_enh, g_pk_cs);
        g_pk_sl_drag = 0;
        ReleaseCapture();
        invalidate();
    }
    if (g_sb_drag) {
        g_sb_drag = 0;
        ReleaseCapture();
    }
}

static void click_eq(int x, int y)
{
    if (in_rect(x, y, 176, 101, 68, 24)) { g_dd_open = 0; invalidate(); return; }
    if (in_rect(x, y, 388, 101, 66, 24)) { g_dd_open = 1; invalidate(); return; }
    if (in_rect(x, y, 490, 101, 74, 24)) { g_dd_open = 2; invalidate(); return; }
    if (in_rect(x, y, 570, 101, 52, 24)) {
        g_f_part = 0; g_f_rar = 0; g_f_mat = 0;
        g_edit_prog = 1;
        if (g_ed_eq_name) SetWindowTextA(g_ed_eq_name, "");
        if (g_ed_eq_lv0) SetWindowTextA(g_ed_eq_lv0, "");
        if (g_ed_eq_lv1) SetWindowTextA(g_ed_eq_lv1, "");
        g_edit_prog = 0;
        filter_eq();
        invalidate();
        return;
    }
    if (y >= LIST_HDR_Y && y < LIST_HDR_Y + 26 + LIST_H) {
        if (x >= SB_X && x < SB_X + SB_W) { sb_click(0, y); return; }
        if (x >= LIST_X && x < SB_X - 1 && y >= LIST_Y0) {
            int i = (y - LIST_Y0) / LIST_ROW_H, idx = g_scroll[0] + i;
            if (idx < g_eq_vn) { g_sel[0] = idx; invalidate(); }
        }
    }
}

static void click_coll(int x, int y, int page)
{
    int which = (page == 1) ? 3 : 4;
    if (in_rect(x, y, 236, 101, 66, 24)) { g_dd_open = which; invalidate(); return; }
    if (in_rect(x, y, 308, 101, 52, 24)) {
        g_edit_prog = 1;
        if (page == 1) { g_c_rar = 0; if (g_ed_cd_name) SetWindowTextA(g_ed_cd_name, ""); filter_card2(); }
        else { g_p_rar = 0; if (g_ed_pt_name) SetWindowTextA(g_ed_pt_name, ""); filter_pet(); }
        g_edit_prog = 0;
        invalidate();
        return;
    }
    if (y >= LIST_HDR_Y && y < LIST_HDR_Y + 26 + LIST_H) {
        int total = page == 1 ? g_card_vn : g_pet_vn;
        if (x >= SB_X && x < SB_X + SB_W) { sb_click(page, y); return; }
        if (x >= LIST_X && x < SB_X - 1 && y >= LIST_Y0) {
            int i = (y - LIST_Y0) / LIST_ROW_H, idx = g_scroll[page] + i;
            if (idx < total) { g_sel[page] = idx; invalidate(); }
        }
    }
}

static void click_abyss(int x, int y)
{
    int i;
    if (g_ab_unlocked) { /* 已开启：按钮不可用 */ }
    else if (in_rect(x, y, 392, 126, 200, 40)) { g_ab_confirm = 1; invalidate(); return; }

    for (i = 0; i < 4; i++) {
        int y0 = 236 + i * 34;
        if (in_rect(x, y, 150, y0 + 2, 26, 22)) {
            g_arate[i] = clamp_int(g_arate[i] - 5, 0, 1000);
            show_rate_edits_text();
            invalidate();
            return;
        }
        if (in_rect(x, y, 276, y0 + 2, 26, 22)) {
            g_arate[i] = clamp_int(g_arate[i] + 5, 0, 1000);
            show_rate_edits_text();
            invalidate();
            return;
        }
    }
    if (in_rect(x, y, 38, 442, 320, 28)) {
        g_ab_free ^= 1;
        g_ab_free_dirty = (g_ab_free != g_ab_free_srv);
        invalidate();
        return;
    }
}

static int qol_row_at(int x, int y)
{
    if (y >= QOL_Y0 && y < QOL_Y0 + QOL_ROWS * QOL_RH && x >= QOL_LX && x < QOL_LX + QOL_LW)
        return (y - QOL_Y0) / QOL_RH;
    return -1;
}

static void click_qol(int x, int y)
{
    int r, i;
    /* s186：热键捕获中 → 只认「再点同行的热键按钮 = 取消捕获」，其它点击一律忽略（任意键均可绑定，Esc 也可绑） */
    if (g_hk_cap >= 0) {
        int cyc = QOL_Y0 + g_hk_cap * QOL_RH;
        if (!in_rect(x, y, QOL_BTN_X, cyc + 4, QOL_BTN_W, 28)) return;
        qlog("hk capture cancelled row=%d", g_hk_cap);
        g_hk_cap = -1;
        invalidate();
        return;
    }
    r = qol_row_at(x, y);
    if (r >= 0) {
        int cy = QOL_Y0 + r * QOL_RH;
        if (row_has_hotkey(r)) {
            if (in_rect(x, y, QOL_BTN_X - 44, cy + 4, 40, 28)) return;   /* 「热键」字样：不切换开关 */
            if (in_rect(x, y, QOL_BTN_X, cy + 4, QOL_BTN_W, 28)) {
                g_hk_cap = r;
                g_capture = -1;   /* 与连发热键捕获互斥 */
                qlog("hk capture row=%d", r);
                invalidate();
                return;
            }
        } else if (r == 6) {
            /* 自动翻牌 第几张：选择器两端 ± */
            if (in_rect(x, y, QOL_PILL_R, cy + 4, 28, 28)) { row_step(r, -1); invalidate(); return; }
            if (in_rect(x, y, QOL_PILL_R + QOL_PILL_W - 28, cy + 4, 28, 28)) { row_step(r, +1); invalidate(); return; }
            if (in_rect(x, y, QOL_PILL_R, cy + 4, QOL_PILL_W, 28)) return;   /* 选择器中部：不切换开关 */
        }
        row_click(r);
        invalidate();
        return;
    }
    /* s190：热键分解 / 热键出售 各自独立的品质选取框（点上方池内品质 → 入框；点框内品质 → 移除） */
    {
        int b;
        for (b = 0; b < 2; b++) {
            int y0 = b == 0 ? QOL_C1_Y : QOL_C2_Y;
            int *pm = b == 0 ? &g_disj_mask : &g_sell_mask;
            int gi;
            if (y < y0 || y >= y0 + 89) continue;
            gi = qol_box_chip_at(x, y, y0, *pm & 63);
            if (gi >= 0) {
                *pm &= ~(1 << gi);
                qlog("qol %s box remove grade=%d mask=%d", b == 0 ? "disj" : "sell", gi, *pm & 63);
                save_config();
                qol_apply();
                invalidate();
                return;
            }
            gi = qol_pool_chip_at(x, y, y0);
            if (gi >= 0) {
                /* 池内品质：点一下放入框内（已在框内的再点不重复放；移除请点框内该项） */
                if (!(*pm & (1 << gi))) {
                    *pm |= (1 << gi);
                    qlog("qol %s pool add grade=%d mask=%d", b == 0 ? "disj" : "sell", gi, *pm & 63);
                    save_config();
                    qol_apply();
                    invalidate();
                }
                return;
            }
        }
    }
}

static void click_god(int x, int y)
{
    int p, i, col, r, x0, y0;
    /* 捕获热键中：只认「再点一次热键按钮 = 取消捕获」，其它点击一律忽略（全键盘任意键均可绑定，Esc 也可绑） */
    if (g_god_capture) {
        if (in_rect(x, y, GOD_KEY_X, GOD_KEY_Y, GOD_KEY_W, GOD_KEY_H)) {
            g_god_capture = 0;
            qlog("god key capture cancelled by click");
            invalidate();
        }
        return;
    }
    /* ① 免疫伤害（整行可点） */
    if (in_rect(x, y, 660, GOD_IMM_Y - 6, 280, GOD_IMM_SIZE + 12)) {
        g_god_immune_edit = g_god_immune_edit ? 0 : 1;
        qlog("god immune edit -> %d", g_god_immune_edit);
        invalidate();
        return;
    }
    /* ② 14 项属性（s172 左 7 右 7）：增/减 方向按钮（仅直写生效项可点） */
    for (p = 0; p < GOD_SHOW_N; p++) {
        i = g_god_show[p];
        if (g_god_support[i] != 0) continue;
        col = p / GOD_ROWS; r = p % GOD_ROWS;
        x0 = col == 0 ? GOD_COL0_X : GOD_COL1_X;
        y0 = GOD_ROW_Y0 + r * GOD_ROW_H;
        if (in_rect(x, y, x0 + GOD_BTN_UP_DX, y0 + 7, GOD_BTN_W, GOD_BTN_H)) {
            g_god_dir_edit[i] = 1;
            qlog("god dir[%d] -> +1", i);
            invalidate();
            return;
        }
        if (in_rect(x, y, x0 + GOD_BTN_DN_DX, y0 + 7, GOD_BTN_W, GOD_BTN_H)) {
            g_god_dir_edit[i] = -1;
            qlog("god dir[%d] -> -1", i);
            invalidate();
            return;
        }
    }
    /* ③ 一键秒杀热键捕获按钮 */
    if (in_rect(x, y, GOD_KEY_X, GOD_KEY_Y, GOD_KEY_W, GOD_KEY_H)) {
        g_god_capture = g_god_capture ? 0 : 1;
        g_capture = -1;
        qlog("god key capture=%d", g_god_capture);
        invalidate();
        return;
    }
}

/* 模块1 同次保存后的生效等级（s185：以输入框内的目标等级为准，clamp 到 1–60 底线，供模块2 点击时等级检索用） */
static int pk_eff_lv(void)
{
    int lv = pk_edit_n(0);
    if (lv < 1 || lv > 60) lv = g_pk_level;
    if (lv > 60) lv = 60;
    if (lv < 1) lv = 1;
    return lv;
}

static void click_peak(int x, int y)
{
    int i, y0;
    /* s226 模块4/5「启用」复选框（标题行右侧）：勾选=按所设百分比强制生效（0%=必败 / 不出稀有），不勾=关闭（走原概率） */
    if (in_rect(x, y, PK_RX + 204, PK_M4_Y + 2, 90, 28)) {
        g_pk_enh_on ^= 1;
        qlog("peak enh enable=%d val=%d", g_pk_enh_on, g_pk_enh);
        invalidate();
        return;
    }
    if (in_rect(x, y, PK_RX + 204, PK_M5_Y + 2, 90, 28)) {
        g_pk_cs_on ^= 1;
        qlog("peak cs enable=%d val=%d", g_pk_cs_on, g_pk_cs);
        invalidate();
        return;
    }
    /* s238 模块4/5「免金币免材料」复选框（底部行；活动 60 / 59 开启中锁定不可改） */
    if (in_rect(x, y, PK_RX + 8, PK_M4_Y + 94, 130, 32)) {
        if (g_pk_enh_locked) { toast("活动60「装备强化乐翻天」开启中，管家模块4已锁定（活动关闭后才可设置）"); return; }
        g_pk_enh_free ^= 1;
        qlog("peak enh free=%d", g_pk_enh_free);
        invalidate();
        return;
    }
    if (in_rect(x, y, PK_RX + 8, PK_M5_Y + 94, 130, 32)) {
        if (g_pk_cs_locked) { toast("活动59「天空套的合同旅途」开启中，管家模块5已锁定（活动关闭后才可设置）"); return; }
        g_pk_cs_free ^= 1;
        qlog("peak cs free=%d", g_pk_cs_free);
        invalidate();
        return;
    }
    /* s212 模块1：刻度尺 1–60 级（点轨道任意处/滑块即跳到该值并进入拖动；上方数值框同步） */
    if (in_rect(x, y, PK_SL1_X - 8, PK_SL1_Y - 4, PK_SL1_W + 16, PK_SL_H)) {
        g_pk_sl_drag = 1;
        SetCapture(g_hwnd_panel);
        pk_sl_set(1, pk_sl_val_from_x(x, PK_SL1_X, PK_SL1_W, 1, 60));
        qlog("peak slider drag start which=1 lv=%d", g_pk_hlv);
        invalidate();
        return;
    }
    /* s235 模块1：宠物等级刻度尺 1..pet_max（未穿戴出战宠物时不可调，弹窗提示） */
    if (in_rect(x, y, PK_SL1_X - 8, PK_PET_SL_Y - 4, PK_SL1_W + 16, PK_SL_H)) {
        if (!g_pk_pet_has) { pk_show_alert("未穿戴宠物：请先穿戴出战宠物，再调整宠物等级"); return; }
        g_pk_sl_drag = 4;
        SetCapture(g_hwnd_panel);
        pk_sl_set(4, pk_sl_val_from_x(x, PK_SL1_X, PK_SL1_W, 1, g_pk_pet_max >= 2 ? g_pk_pet_max : 50));
        qlog("peak slider drag start which=4 pet_lv=%d/%d", g_pk_hplv, g_pk_pet_max);
        invalidate();
        return;
    }
    /* s212 模块4：刻度尺 0–100%（强化成功率） */
    if (in_rect(x, y, PK_SL2_X - 8, PK_M4_SL_Y - 4, PK_SL2_W + 16, PK_SL_H)) {
        g_pk_sl_drag = 2;
        SetCapture(g_hwnd_panel);
        pk_sl_set(2, pk_sl_val_from_x(x, PK_SL2_X, PK_SL2_W, 0, 100));
        qlog("peak slider drag start which=2 enh=%d", g_pk_enh);
        invalidate();
        return;
    }
    /* s212 模块5：刻度尺 0–100%（合成必中率） */
    if (in_rect(x, y, PK_SL2_X - 8, PK_M5_SL_Y - 4, PK_SL2_W + 16, PK_SL_H)) {
        g_pk_sl_drag = 3;
        SetCapture(g_hwnd_panel);
        pk_sl_set(3, pk_sl_val_from_x(x, PK_SL2_X, PK_SL2_W, 0, 100));
        qlog("peak slider drag start which=3 cs=%d", g_pk_cs);
        invalidate();
        return;
    }

    /* s246 模块2：方案F 扇形转职树节点点击（4 个转职节点 + 4 个一次觉醒节点；≥18 / ≥48 弹窗拦截沿用 s185 规则）
     * s277 平行转职全开放：任意转职/觉醒节点都可直接选（跨分支也可，如剑圣→大暗黑天），选觉醒自动把目标转职切到同分支 */
    for (i = 1; i <= PK_N; i++) {
        int gx, gy, ax, ay;
        pk_tree_node_c(i, 0, &gx, &gy);
        /* 转职节点（左→右：剑魂/鬼泣/狂战士/阿修罗 → g_pk_jobn[i-1]） */
        if (in_rect(x, y, gx - PK_TJ_W / 2 - 4, gy - PK_TJ_H / 2 - 2, PK_TJ_W + 8, PK_TJ_H + 4)) {
            int eff_lv = pk_eff_lv();
            if (g_pk_grow != i && eff_lv < 18) {
                pk_show_alert("瞬间专职失败：角色需达到 18 级（当前生效等级 %d 级）", eff_lv);
                return;
            }
            if (g_pk_grow == i) g_pk_grow = 0; else g_pk_grow = i;
            if (g_pk_awk && g_pk_awk != g_pk_grow) g_pk_awk = 0;
            qlog("peak grow=%d awk=%d", g_pk_grow, g_pk_awk);
            invalidate();
            return;
        }
        pk_tree_node_c(i, 1, &ax, &ay);
        /* 一次觉醒节点（同一列正上方，与转职节点共用竖柱） */
        if (in_rect(x, y, ax - PK_TA_W / 2 - 4, ay - PK_TA_H / 2 - 2, PK_TA_W + 8, PK_TA_H + 4)) {
            int eff_lv;
            if (g_pk_awk == i) { g_pk_awk = 0; invalidate(); return; }
            eff_lv = pk_eff_lv();
            if (eff_lv < 48) { pk_show_alert("一次觉醒失败：角色需达到 48 级（当前生效等级 %d 级）", eff_lv); return; }
            if (g_pk_awkn[i - 1][0] == 0) { pk_show_alert("职业不符：%s 在 ACT8 数据中没有可用的一次觉醒，无法生效", g_pk_jobn[i - 1]); return; }
            g_pk_awk = i;
            g_pk_grow = i;   /* s277：选任意觉醒即把目标转职切到同分支（如剑圣→大暗黑天） */
            qlog("peak awk=%d auto grow=%d", g_pk_awk, g_pk_grow);
            invalidate();
            return;
        }
    }

    /* 模块3 完成任务（s187：左3右3 两列）：6 个复选（全部任务 = 全选/全不选） */
    for (i = 0; i < 6; i++) {
        int qcol = i / 3, qrow = i % 3;
        y0 = PK_Q_Y0 + qrow * PK_Q_DY;
        if (in_rect(x, y, PK_RX + 8 + qcol * PK_Q_CX, y0 - 6, 136, 26)) {
            if (i == 0) {
                int v = g_pk_q[0] ? 0 : 1;
                int k;
                for (k = 0; k < 6; k++) g_pk_q[k] = v;
            } else {
                g_pk_q[i] ^= 1;
                g_pk_q[0] = 0;
            }
            invalidate();
            return;
        }
    }
    /* s212 模块4/5：已改刻度尺（见函数首部），原复选框点击已移除 */
    /* s187 模块6 副职业专职：2x2 选框（四选一，再点取消） */
    for (i = 1; i <= 4; i++) {
        int ecol = (i - 1) % 2, erow = (i - 1) / 2;
        int ej = (i == 1) ? 1 : (i == 2) ? 2 : (i == 3) ? 3 : 4;
        y0 = PK_EJ_Y0 + erow * PK_EJ_DY;
        if (in_rect(x, y, PK_RX + 8 + ecol * PK_EJ_CX, y0 - 5, 132, 26)) {
            g_pk_ej = (g_pk_ej == ej) ? 0 : ej;
            qlog("peak expert job=%d lv=%d", g_pk_ej, pk_edit_n(1));
            invalidate();
            return;
        }
    }
    /* 模块6 等级 [-] [+]（1–11，每次 1 级） */
    if (in_rect(x, y, PK_EJ_MN_X, PK_EJ_LV_Y, PK_EJ_STEP_W, PK_EJ_STEP_H)) { pk_el_step(-1); return; }
    if (in_rect(x, y, PK_EJ_PL_X, PK_EJ_LV_Y, PK_EJ_STEP_W, PK_EJ_STEP_H)) { pk_el_step(+1); return; }
}

/* s331：内辅「决斗场」按钮 —— 27002 op=qol sub=pvp（服务端排队 /gm qol pvp：QuickJoin + Ready，房主自动等对手开局）；
 *       「离房」→ sub=pvp_leave（/gm qol pvpleave：Leave + 回城）。复用 s282 已真机跑通的决斗场全链路。 */
static void pvp_enter_click(void)
{
    char req[200], rep[512];
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"pvp\",\"account_name\":\"%s\"}", g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    rep[0] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) {
        toast("决斗场：服务端无响应或角色不在线（需先进入城镇）");
        qlog("pvp enter failed: %s", rep);
        return;
    }
    qlog("pvp enter queued -> %s", rep);
    toast("决斗场：已请求进入（两人各点一次即可开局）");
}

static void pvp_leave_click(void)
{
    char req[200], rep[512];
    _snprintf(req, sizeof(req), "{\"op\":\"qol\",\"sub\":\"pvp_leave\",\"account_name\":\"%s\"}", g_acc_utf8);
    req[sizeof(req) - 1] = 0;
    rep[0] = 0;
    if (!net_req(req, rep, sizeof(rep)) || !strstr(rep, "\"ok\":true")) {
        toast("离房：服务端无响应或角色不在线");
        qlog("pvp leave failed: %s", rep);
        return;
    }
    qlog("pvp leave queued -> %s", rep);
    toast("已离开决斗场，回到城镇");
}

static void on_click(int x, int y)
{
    if (0 && g_cv_open) { cv_click(x, y); return; }   /* s207b: s205 礼盒自选窗停用 */
    if (0 && g_rv_open) { rv_click(x, y); return; }   /* s164: s162 自选兑换窗停用 */
    if (g_pk_alert_n > 0) { g_pk_alert_n = 0; sync_edit_vis(); invalidate(); return; }
    if (g_god_alert_n > 0) { g_god_alert_n = 0; sync_edit_vis(); invalidate(); return; }
    if (g_ab_confirm) {
        if (in_rect(x, y, 262, 366, 210, 40)) { g_ab_confirm = 0; abyss_do_global_on(); return; }
        if (in_rect(x, y, 486, 366, 150, 40)) { g_ab_confirm = 0; invalidate(); return; }
        return;
    }
    if (g_ad_bulk) {
        if (in_rect(x, y, 262, 366, 210, 40)) { ad_do_bulk(); return; }
        if (in_rect(x, y, 486, 366, 150, 40)) { g_ad_bulk = 0; invalidate(); return; }
        return;
    }
    if (g_ad_confirm) {
        if (in_rect(x, y, 262, 366, 210, 40)) { ad_do_disjoint(); return; }
        if (in_rect(x, y, 486, 366, 150, 40)) { g_ad_confirm = 0; invalidate(); return; }
        return;
    }
    if (g_pc_bulk) {
        if (in_rect(x, y, 262, 366, 210, 40)) { pc_do_bulk(); return; }
        if (in_rect(x, y, 486, 366, 150, 40)) { g_pc_bulk = 0; invalidate(); return; }
        return;
    }
    if (g_pc_confirm) {
        if (in_rect(x, y, 262, 366, 210, 40)) { pc_do_convert(); return; }
        if (in_rect(x, y, 486, 366, 150, 40)) { g_pc_confirm = 0; invalidate(); return; }
        return;
    }
    if (g_dd_open >= 0) {
        int px, py, cols, iw, ih, n;
        const char **items = NULL;
        int *sel = NULL;
        n = dd_count_sel(g_dd_open, &items, &sel);
        dd_popup_geom(g_dd_open, &px, &py, &cols, &iw, &ih);
        if (x >= px && x < px + cols * iw && y >= py && y < py + ih) {
            int col = (x - px) / iw, row = (y - py - 2) / 24, idx = row * cols + col;
            if (y >= py + 2 && idx >= 0 && idx < n) {
                *sel = idx;
                dd_apply_filter(g_dd_open);
            }
        }
        g_dd_open = -1;
        invalidate();
        return;
    }
    if (y < TITLE_H) {
        if (x >= WIN_W - 48) hide_panel();
        return;
    }
    if (y >= TAB_Y && y < TAB_Y + TAB_H && x >= TAB_X0) {
        int i = (x - TAB_X0) / TAB_STEP;
        if (i >= 0 && i < 4 && (x - TAB_X0) % TAB_STEP < TAB_W) { set_tab(i + 1); return; }
    }
    if (y >= FOOT_Y && y < FOOT_Y + 30) {
        /* s331：决斗场 / 离房（页脚右下，4 个页签共用） */
        if (in_rect(x, y, PVP_BTN_X, FOOT_Y, PVP_BTN_W, 30)) { pvp_enter_click(); return; }
        if (in_rect(x, y, PVP_LEAVE_X, FOOT_Y, PVP_LEAVE_W, 30)) { pvp_leave_click(); return; }
        if (in_rect(x, y, 16, FOOT_Y, 150, 30)) {
            if (g_tab == 1) abyss_save(); else if (g_tab == 3) god_save(); else if (g_tab == 4) peak_save(); else qol_save();
            return;
        }
        if (in_rect(x, y, 176, FOOT_Y, 150, 30)) {
            if (g_tab == 1) abyss_default(); else if (g_tab == 3) god_default(); else if (g_tab == 4) peak_default(); else qol_default();
            return;
        }
        return;
    }
    switch (g_tab) {
    case 1: click_abyss(x, y); break;
    case 2: click_qol(x, y); break;
    case 3: click_god(x, y); break;
    case 4: click_peak(x, y); break;
    }
}

/* ---------------- 运行态 ---------------- */
static int game_is_foreground(HWND g)
{
    HWND fg;
    DWORD pid;
    if (!g || !IsWindow(g) || IsIconic(g)) return 0;
    fg = GetForegroundWindow();
    if (!fg) return 0;
    GetWindowThreadProcessId(fg, &pid);
    return pid == GetCurrentProcessId();
}

static BOOL CALLBACK enum_find_game(HWND h, LPARAM lp)
{
    DWORD pid;
    char cls[64];
    RECT r;
    GetWindowThreadProcessId(h, &pid);
    if (pid != GetCurrentProcessId()) return TRUE;
    if (!IsWindowVisible(h)) return TRUE;
    GetClassNameA(h, cls, 64);
    if (lstrcmpA(cls, "Act8QolPanel") == 0 || lstrcmpA(cls, "Act8QolFps") == 0 || lstrcmpA(cls, "Act8EvtPanel") == 0) return TRUE;
    GetWindowRect(h, &r);
    if (r.right - r.left < 300 || r.bottom - r.top < 200) return TRUE;
    *(HWND *)lp = h;
    return FALSE;
}

/* ---------- 屏蔽 Alt 触发的 Win32 菜单模态循环（2026-12-21）
 * 游戏窗口（类名「地下城与勇士」）带 WS_SYSMENU 但没有菜单栏：按 Alt 后 DefWindowProc 收到
 * WM_SYSKEYUP(VK_MENU) → WM_SYSCOMMAND/SC_KEYMENU → 进入系统菜单模态循环，游戏主循环被挂住
 * （画面定住不动），要点一下鼠标/再按一次键才退出。内辅把「一键秒杀」热键设成 Alt、或顺图用
 * Alt+方向 时必然踩到。
 * 修复：子类化游戏窗口 WndProc，只吞掉 Alt 的 WM_SYSKEYDOWN/WM_SYSKEYUP（wParam=VK_MENU/LMENU/RMENU），
 * 其余消息原样转给原 WndProc（游戏自己的输入/Alt+F4 等不受影响）。 */
static WNDPROC g_game_old_proc = NULL;
static HWND    g_game_sub_hwnd = NULL;
static int     g_alt_fix_log = 0;

static LRESULT CALLBACK game_alt_sub_proc(HWND h, UINT m, WPARAM w, LPARAM l)
{
    if ((m == WM_SYSKEYDOWN || m == WM_SYSKEYUP) &&
        (w == VK_MENU || w == VK_LMENU || w == VK_RMENU))
        return 0;
    /* s260：底部 HUD「E活动」图标点击 → 打开 GM 活动一览（吞掉点击，不弹原生公告窗） */
    if ((m == WM_LBUTTONDOWN || m == WM_LBUTTONUP) && evt_game_mouse(h, m, l))
        return 0;
    if (g_game_old_proc)
        return CallWindowProcW(g_game_old_proc, h, m, w, l);
    return DefWindowProcW(h, m, w, l);
}

static void ensure_alt_menu_fix(HWND g)
{
    int want;
    LONG cur;
    WNDPROC old;
    if (!g || !IsWindow(g)) return;
    /* s260：恒子类化游戏窗口 —— Alt 菜单修复 + 拦截 E活动 图标点击都需要 */
    want = 1;
    if (!want) return;
    cur = GetWindowLongW(g, GWL_WNDPROC);
    if (g_game_sub_hwnd == g && cur == (LONG)(LONG_PTR)game_alt_sub_proc) return;
    old = (WNDPROC)SetWindowLongW(g, GWL_WNDPROC, (LONG)(LONG_PTR)game_alt_sub_proc);
    if (old && old != game_alt_sub_proc) {
        g_game_old_proc = old;
        g_game_sub_hwnd = g;
        if (g_alt_fix_log < 4) {
            g_alt_fix_log++;
            qlog("wndproc-hook: subclass game wndproc ok (alt fix + E activity icon) god_key=%d fr_vk=%d", g_god_key, g_fr_vk);
        }
    }
}

/* ---------- 手动拖拽缩放（6px 边缘/四角） ---------- */
static int   g_rs_hit = 0;
static POINT g_rs_start;
static RECT  g_rs_rc0;

static int rs_is_edge(int ht)
{
    return ht == HTLEFT || ht == HTRIGHT || ht == HTTOP || ht == HTBOTTOM ||
           ht == HTTOPLEFT || ht == HTTOPRIGHT || ht == HTBOTTOMLEFT || ht == HTBOTTOMRIGHT;
}

static void resize_begin(int ht)
{
    POINT pt;
    GetCursorPos(&pt);
    g_rs_hit = ht;
    g_rs_start = pt;
    GetWindowRect(g_hwnd_panel, &g_rs_rc0);
    g_drag = 1;
    SetCapture(g_hwnd_panel);
    qlog("resize begin ht=%d rect=%ld,%ld %ldx%ld", ht, g_rs_rc0.left, g_rs_rc0.top,
         g_rs_rc0.right - g_rs_rc0.left, g_rs_rc0.bottom - g_rs_rc0.top);
}

static void resize_motion(void)
{
    POINT pt;
    RECT r = g_rs_rc0;
    int dx, dy, sw, sh, w, h;
    if (!g_rs_hit) return;
    GetCursorPos(&pt);
    dx = pt.x - g_rs_start.x;
    dy = pt.y - g_rs_start.y;
    if (g_rs_hit == HTLEFT || g_rs_hit == HTTOPLEFT || g_rs_hit == HTBOTTOMLEFT) r.left += dx;
    if (g_rs_hit == HTRIGHT || g_rs_hit == HTTOPRIGHT || g_rs_hit == HTBOTTOMRIGHT) r.right += dx;
    if (g_rs_hit == HTTOP || g_rs_hit == HTTOPLEFT || g_rs_hit == HTTOPRIGHT) r.top += dy;
    if (g_rs_hit == HTBOTTOM || g_rs_hit == HTBOTTOMLEFT || g_rs_hit == HTBOTTOMRIGHT) r.bottom += dy;
    /* 最小 640x440 */
    if (r.right - r.left < 640) {
        if (g_rs_hit == HTLEFT || g_rs_hit == HTTOPLEFT || g_rs_hit == HTBOTTOMLEFT) r.left = r.right - 640;
        else r.right = r.left + 640;
    }
    if (r.bottom - r.top < 440) {
        if (g_rs_hit == HTTOP || g_rs_hit == HTTOPLEFT || g_rs_hit == HTTOPRIGHT) r.top = r.bottom - 440;
        else r.bottom = r.top + 440;
    }
    sw = GetSystemMetrics(SM_CXSCREEN);
    sh = GetSystemMetrics(SM_CYSCREEN);
    if (r.left < 0) r.left = 0;
    if (r.top < 0) r.top = 0;
    if (r.right > sw) r.right = sw;
    if (r.bottom > sh) r.bottom = sh;
    if (r.right - r.left < 640) r.left = r.right - 640;
    if (r.bottom - r.top < 440) r.top = r.bottom - 440;
    w = r.right - r.left;
    h = r.bottom - r.top;
    if (w == g_win_w && h == g_win_h) {
        RECT cr;
        GetWindowRect(g_hwnd_panel, &cr);
        if (cr.left == r.left && cr.top == r.top) return;
    }
    SetWindowPos(g_hwnd_panel, NULL, r.left, r.top, w, h, SWP_NOZORDER | SWP_NOACTIVATE);
}

static void resize_end(void)
{
    RECT wr;
    char b1[16], b2[16];
    if (!g_rs_hit) return;
    g_rs_hit = 0;
    g_drag = 0;
    g_moved = 1;
    ReleaseCapture();
    if (g_hwnd_panel && GetWindowRect(g_hwnd_panel, &wr)) {
        _snprintf(b1, sizeof(b1), "%d", (int)(wr.right - wr.left)); b1[sizeof(b1) - 1] = 0;
        _snprintf(b2, sizeof(b2), "%d", (int)(wr.bottom - wr.top)); b2[sizeof(b2) - 1] = 0;
        WritePrivateProfileStringA("overlay", "win_w", b1, g_ini);
        WritePrivateProfileStringA("overlay", "win_h", b2, g_ini);
        qlog("resize end: %dx%d @ %ld,%ld", (int)(wr.right - wr.left), (int)(wr.bottom - wr.top), wr.left, wr.top);
    }
}

static void hide_panel(void)
{
    g_visible = 0;
    g_capture = -1;
    g_god_capture = 0;
    g_hk_cap = -1;
    g_dd_open = -1;
    if (g_hwnd_panel) ShowWindow(g_hwnd_panel, SW_HIDE);
    if (g_game_hwnd && IsWindow(g_game_hwnd)) SetForegroundWindow(g_game_hwnd);
    qlog("toggle -> 0");
}

/* ---------- 热键捕获：低级键盘钩子（2026-12-21） ----------
 * 轮询 GetAsyncKeyState 每 50ms 才看一次，快速点按（<50ms）会漏；功能键 F5/F6 这类瞬发键也容易漏。
 * 捕获态挂 WH_KEYBOARD_LL（只在本线程消息循环回调，不注入别的进程），每个 WM_KEYDOWN /
 * WM_SYSKEYDOWN 都记下 vkCode，on_timer 优先消费它（轮询仍保留作兜底）。 */
static HHOOK g_kb_hook = NULL;
static int   g_kb_hook_vk = 0;
static int   g_kb_hook_n = 0;

static LRESULT CALLBACK kb_ll_proc(int code, WPARAM wp, LPARAM lp)
{
    if (code == HC_ACTION && (wp == WM_KEYDOWN || wp == WM_SYSKEYDOWN)) {
        const KBDLLHOOKSTRUCT *k = (const KBDLLHOOKSTRUCT *)lp;
        if (k && vk_allowed((int)k->vkCode) && (g_capture >= 0 || g_god_capture || g_hk_cap >= 0)) {
            g_kb_hook_vk = (int)k->vkCode;
            g_kb_hook_n++;
        }
    }
    return CallNextHookEx(g_kb_hook, code, wp, lp);
}

static void kb_hook_sync(void)
{
    int want = (g_capture >= 0 || g_god_capture || g_hk_cap >= 0);
    if (want && !g_kb_hook) {
        g_kb_hook_vk = 0;
        g_kb_hook = SetWindowsHookExA(WH_KEYBOARD_LL, kb_ll_proc, g_hinst, 0);
        qlog("kb hook install %s err=%lu", g_kb_hook ? "ok" : "FAIL", g_kb_hook ? 0UL : GetLastError());
    } else if (!want && g_kb_hook) {
        UnhookWindowsHookEx(g_kb_hook);
        g_kb_hook = NULL;
        g_kb_hook_vk = 0;
        qlog("kb hook removed (seen=%d)", g_kb_hook_n);
    }
}

static void on_timer(void)
{
    DWORD now = GetTickCount();
    static DWORD t_last = 0;
    static LONG f_last = 0;
    static int prev_down = 0, fps_shown = 0, panel_shown = 0;
    static unsigned char kprev[256];
    HWND g;
    int fg, down, show_fps, show_panel;

    if (!t_last) { t_last = now; f_last = g_frames; }
    /* s302 隐藏副本页：modhide_thread 每秒刷新 g_mod_on[7]（grim_low），开关变化时重绘面板 */
    {
        static int last_grim_mod = -1;
        int gm = g_mod_on[MODHIDE_GRIM];
        if (gm != last_grim_mod) {
            last_grim_mod = gm;
            if (g_hwnd_evt && IsWindowVisible(g_hwnd_evt)) InvalidateRect(g_hwnd_evt, NULL, FALSE);   /* s304：活动页隐藏副本条目状态同步刷新 */
        }
    }
    /* s304：活动页隐藏副本 —— 进图成功后延时自动收起活动页；操作提示到期清空 */
    if (g_evt_close_at && (int)(now - g_evt_close_at) >= 0) {
        g_evt_close_at = 0;
        if (g_hwnd_evt && IsWindowVisible(g_hwnd_evt)) evt_close();
    }
    if (g_evt_note[0] && (int)(now - g_evt_note_until) >= 0) {
        g_evt_note[0] = 0;
        if (g_hwnd_evt && IsWindowVisible(g_hwnd_evt)) InvalidateRect(g_hwnd_evt, NULL, FALSE);
    }
    /* 巅峰模式：保存提交后延迟 0.9s 刷新角色状态（等级/职业/已保存标记），让队列指令先执行完 */
    if (g_pk_refresh_at && (int)(now - g_pk_refresh_at) >= 0) {
        g_pk_refresh_at = 0;
        if (g_tab == 4) peak_refresh();
    }
    if (now - t_last >= 1000) {
        LONG cur = g_frames;
        DWORD dt = now - t_last;
        int fps = 0;
        if (dt > 0 && dt < 2000) fps = (int)((LONGLONG)(cur - f_last) * 1000 / dt);
        if (fps != g_fps) {
            static int flog = 0;
            g_fps = fps;
            if (flog < 5) { flog++; qlog("fps=%d frames=%ld dt=%lu", fps, cur, (unsigned long)dt); }
            InvalidateRect(g_hwnd_fps, NULL, FALSE);
        }
        t_last = now;
        f_last = cur;
        {
            char fpath[MAX_PATH], line[64];
            FILE *fp;
            if (g_dir[0]) {
                _snprintf(fpath, sizeof(fpath), "%sqol_fps.txt", g_dir);
                fpath[sizeof(fpath) - 1] = 0;
                fp = fopen(fpath, "wb");
                if (fp) {
                    _snprintf(line, sizeof(line), "%lu %d\n", (unsigned long)now, g_fps);
                    fwrite(line, 1, strlen(line), fp);
                    fclose(fp);
                }
            }
        }
    }

    g = g_game_hwnd;
    if (!g || !IsWindow(g)) {
        HWND f = 0;
        EnumWindows(enum_find_game, (LPARAM)&f);
        if (f) { g_game_hwnd = f; g = f; }
    }
    if (g) ensure_alt_menu_fix(g);   /* Alt 热键：子类化游戏窗口，防止进入 Win32 菜单模态循环卡住游戏 */

    kb_hook_sync();

    /* 热键捕获（连发槽位）：优先消费低级钩子记下的键；否则 50ms 轮询兜底。接受全部键盘按键 */
    if (g_capture >= 0) {
        int vk = 0;
        if (g_kb_hook_vk) { vk = g_kb_hook_vk; g_kb_hook_vk = 0; }
        else {
            for (vk = 8; vk < 255; vk++) {
                int dn = (GetAsyncKeyState(vk) & 0x8000) != 0;
                int hit = is_toggle_vk(vk) ? (dn != (kprev[vk] != 0)) : (dn && !kprev[vk]);
                if (hit) break;
            }
            if (vk >= 255) vk = 0;
        }
        if (vk && vk_allowed(vk)) {
            int d = vk_to_dik(vk);
            TurboSlot *s = &g_slot[g_capture];
            if (!d) d = (int)MapVirtualKeyA((UINT)vk, 0);
            s->vk = vk; s->dik = d; s->on = 1;
            if (!g_turbo) g_turbo = 1;   /* 2026-12-21：绑定热键即自动勾选「连发」，保存后生效（取消每槽启用框） */
            vk_name(vk, s->name);
            qlog("turbo slot %d bound vk=%02x dik=%02x ms=%d turbo=%d", g_capture, vk, d, s->ms, g_turbo);
            g_capture = -1;
            invalidate();
            toast("热键已绑定：点「保存设置」后生效");
        }
    }
    /* 热键捕获（上帝模式：一键秒杀，编辑态，保存后生效）——全键盘任意键（含 ' ; 、 F5 F6 等） */
    if (g_god_capture) {
        int vk = 0;
        if (g_kb_hook_vk) { vk = g_kb_hook_vk; g_kb_hook_vk = 0; }
        else {
            for (vk = 8; vk < 255; vk++) {
                int dn = (GetAsyncKeyState(vk) & 0x8000) != 0;
                int hit = is_toggle_vk(vk) ? (dn != (kprev[vk] != 0)) : (dn && !kprev[vk]);
                if (hit) break;
            }
            if (vk >= 255) vk = 0;
        }
        if (vk && vk_allowed(vk)) {
            g_god_key_edit = vk;
            vk_name(vk, g_god_key_edit_name);
            g_god_capture = 0;
            qlog("god key bound vk=%02x (edit, not saved)", vk);
            invalidate();
        }
    }
    /* 热键捕获（s276 快捷行囊：1 热键分解 / 2 热键出售 / 4 一键拾取 / 5 顺图）——全键盘任意键，绑定即保存生效 */
    if (g_hk_cap >= 0) {
        int vk = 0;
        if (g_kb_hook_vk) { vk = g_kb_hook_vk; g_kb_hook_vk = 0; }
        else {
            for (vk = 8; vk < 255; vk++) {
                int dn = (GetAsyncKeyState(vk) & 0x8000) != 0;
                int hit = is_toggle_vk(vk) ? (dn != (kprev[vk] != 0)) : (dn && !kprev[vk]);
                if (hit) break;
            }
            if (vk >= 255) vk = 0;
        }
        if (vk && vk_allowed(vk)) {
            int nvk = norm_mod_vk(vk);
            switch (g_hk_cap) {
            case 1:
                g_disj_vk = nvk; vk_name(nvk, g_disj_name); g_disj_on = 1; g_disj_key_prev = 1;
                qlog("disjoint key bound vk=%02x saved", nvk);
                toast("热键分解已绑定并保存");
                break;
            case 2:
                g_sell_vk = nvk; vk_name(nvk, g_sell_name); g_sell_on = 1; g_sell_key_prev = 1;
                qlog("sell key bound vk=%02x saved", nvk);
                toast("热键出售已绑定并保存");
                break;
            case 4:
                g_pick_vk = nvk; vk_name(nvk, g_pick_name); g_pick_key_prev = 1;
                qlog("pick key bound vk=%02x saved", nvk);
                toast("一键拾取热键已绑定并保存");
                break;
            case 5:
                g_fr_vk = nvk; vk_name(nvk, g_fr_name); g_froom_on = 1;
                qlog("fast-room key bound vk=%02x saved", nvk);
                toast("顺图热键已绑定并保存");
                break;
            }
            g_hk_cap = -1;
            save_config();
            invalidate();
        }
    }
    { int vk; for (vk = 8; vk < 255; vk++) kprev[vk] = (unsigned char)((GetAsyncKeyState(vk) & 0x8000) != 0); }

    /* 管家门禁轮询（GM 网页「账号与角色」开关热读，2 秒一次）+ 未下发成功的参数重试 */
    if ((int)(now - g_gate_last) >= 0 && now - g_gate_last >= 2000) {
        g_gate_last = now;
        qol_gate_refresh();
        if (g_gate_srv && !g_gate_on && g_visible) {
            g_visible = 0;
            g_capture = -1;
            g_god_capture = 0;
            g_hk_cap = -1;
            g_dd_open = -1;
            qlog("toggle -> 0 (guard revoked)");
        }
        if (g_gate_on && g_apply_dirty && now - g_apply_last >= 2000) {
            g_apply_last = now;
            qol_apply();
        }
        if (g_gate_on && g_god_dirty && now - g_god_last_try >= 2000) {
            g_god_last_try = now;
            god_apply_send();
        }
    }

    /* ~ 开关（仅 GM 已开启本角色「OP·105度游戏管家」时可呼出） */
    down = (GetAsyncKeyState(g_toggle_vk) & 0x8000) != 0;
    if (down && !prev_down && game_is_foreground(g)) {
        int allow = 1;
        if (!g_visible) {
            qol_gate_refresh();
            allow = g_gate_on;
            if (!allow) {
                lstrcpynA(g_fps_msg, "管家未开启", sizeof(g_fps_msg));
                g_fps_msg_until = now + 3200;
                qlog("toggle denied: guard off (srv=%d)", g_gate_srv);
                InvalidateRect(g_hwnd_fps, NULL, FALSE);
            }
        }
        if (allow) {
            g_visible = !g_visible;
            qlog("toggle -> %d", g_visible);
            if (g_visible) {
                if (g_tab == 1) abyss_refresh();
                if (g_tab == 3) god_refresh();
                if (g_tab == 4) peak_refresh();
                qol_apply();
                sync_edit_vis();
            } else {
                g_capture = -1;
                g_god_capture = 0;
                g_hk_cap = -1;
                g_dd_open = -1;
                if (g_game_hwnd && IsWindow(g_game_hwnd)) SetForegroundWindow(g_game_hwnd);
            }
        }
    }
    prev_down = down;

    /* s186 顺图：副本内 按住「顺图热键」+方向键 → 让服务端切到相邻房间（必强制换房） */
    fg = game_is_foreground(g);
    /* s260：原「+ 键打开 Edge 活动中心」已移除；GM 活动一览入口改为底部 E活动 图标（见 evt_game_mouse） */
    if (g_froom_on && g_gate_on && fg) {
        static unsigned char aprev[4];
        static DWORD room_last = 0;
        static const int dirvk[4] = { VK_UP, VK_DOWN, VK_LEFT, VK_RIGHT };
        static const char *dirnm[4] = { "up", "down", "left", "right" };
        int mod_down, k;
        mod_down = g_fr_vk > 0 ? vk_down(g_fr_vk) : 0;
        for (k = 0; k < 4; k++) {
            int kd = (GetAsyncKeyState(dirvk[k]) & 0x8000) != 0;
            if (kd && !aprev[k] && mod_down && now - room_last >= 300) {
                room_last = now;
                qlog("fast-room key %s", dirnm[k]);
                qol_action("room", dirnm[k]);
            }
            aprev[k] = (unsigned char)kd;
        }
    }

    /* 上帝模式 · 一键秒杀热键（仅「保存设置」后生效：g_god_key；需管家开启 + 游戏前台）
     * 全键盘任意键均可：普通键用按下沿；CapsLock/NumLock/ScrollLock 用开锁状态翻转（首 tick 只做基线不触发） */
    {
        static int god_key_prev = 0, god_key_init = 0;
        int kd = (g_god_key > 0) ? ((GetAsyncKeyState(g_god_key) & 0x8000) != 0) : 0;
        int fire;
        if (!god_key_init) { god_key_init = 1; god_key_prev = kd; }
        fire = (g_god_key > 0) && (is_toggle_vk(g_god_key) ? (kd != god_key_prev) : (kd && !god_key_prev));
        if (fire && g_gate_on && fg && !g_god_capture) {
            qlog("god kill hotkey vk=%02x", g_god_key);
            qol_action("kill", NULL);
            toast("已发送：一键秒杀（当前房间全部怪物与可破坏建筑）");
        }
        god_key_prev = kd;
    }

    /* 一键拾取热键（勾选「一键拾取」+ 管家开启 + 游戏前台 + 非捕获态；按下沿触发一次，300ms 去抖） */
    {
        static int pick_key_init = 0;
        int kd = (g_pick && g_pick_vk > 0) ? ((GetAsyncKeyState(g_pick_vk) & 0x8000) != 0) : 0;
        int fire;
        if (!pick_key_init) { pick_key_init = 1; g_pick_key_prev = kd; }
        fire = (g_pick && g_pick_vk > 0) && (is_toggle_vk(g_pick_vk) ? (kd != g_pick_key_prev) : (kd && !g_pick_key_prev));
        if (fire && g_gate_on && fg && g_hk_cap < 0 && now - g_pick_last >= 300) {
            g_pick_last = now;
            qlog("pickall hotkey vk=%02x", g_pick_vk);
            qol_action("pickall", NULL);
            toast("已发送：一键拾取（本房间可拾取物品）");
        }
        g_pick_key_prev = kd;
    }

    /* s190 热键分解 / 热键出售（各自独立的品质框 g_disj_mask / g_sell_mask + 各自等级范围 lv_min/lv_max，
     *   0=未填按 1/60；沿用游戏分解/出售规则；600ms 去抖） */
    {
        static int disj_key_init = 0, sell_key_init = 0;
        int kd, fire;
        kd = (g_disj_on && g_disj_vk > 0) ? ((GetAsyncKeyState(g_disj_vk) & 0x8000) != 0) : 0;
        if (!disj_key_init) { disj_key_init = 1; g_disj_key_prev = kd; }
        fire = (g_disj_on && g_disj_vk > 0) && (is_toggle_vk(g_disj_vk) ? (kd != g_disj_key_prev) : (kd && !g_disj_key_prev));
        if (fire && g_gate_on && fg && g_hk_cap < 0 && now - g_disj_last >= 600) {
            g_disj_last = now;
            if ((g_disj_mask & 63) == 0) {
                toast("热键分解：右侧「热键分解 · 品质」框为空，未执行");
            } else {
                qlog("disjoint hotkey vk=%02x mask=%d lv=%d-%d", g_disj_vk, g_disj_mask & 63, g_disj_lv_min, g_disj_lv_max);
                qol_action("disjoint", NULL);
                toast("已发送：热键分解（按分解品质框 + 等级范围）");
            }
        }
        g_disj_key_prev = kd;

        kd = (g_sell_on && g_sell_vk > 0) ? ((GetAsyncKeyState(g_sell_vk) & 0x8000) != 0) : 0;
        if (!sell_key_init) { sell_key_init = 1; g_sell_key_prev = kd; }
        fire = (g_sell_on && g_sell_vk > 0) && (is_toggle_vk(g_sell_vk) ? (kd != g_sell_key_prev) : (kd && !g_sell_key_prev));
        if (fire && g_gate_on && fg && g_hk_cap < 0 && now - g_sell_last >= 600) {
            g_sell_last = now;
            if ((g_sell_mask & 63) == 0) {
                toast("热键出售：右侧「热键出售 · 品质」框为空，未执行");
            } else {
                qlog("sell hotkey vk=%02x mask=%d lv=%d-%d", g_sell_vk, g_sell_mask & 63, g_sell_lv_min, g_sell_lv_max);
                qol_action("sell", NULL);
                toast("已发送：热键出售（按出售品质框 + 等级范围）");
            }
        }
        g_sell_key_prev = kd;
    }

    /* s194 无限霸体药水（7748）：每 900ms 轮询服务端进本状态；开启已保存「无限霸体」时，进本后自动注入一次快捷栏1 */
    if (g_gate_on && g_acc_utf8[0] && (int)(now - g_inf_poll_last) >= 0 && now - g_inf_poll_last >= 900) {
        g_inf_poll_last = now;
        infarmor_poll();
    }
    if (g_inf_srv && g_inf_immune && g_inf_seq > 0 && g_inf_seen_seq == g_inf_seq && g_inf_used < g_inf_seq &&
        g_inf_indungeon && g_inf_fail_seq != g_inf_seq) {
        if (!g_inf_has_item) {
            g_inf_fail_seq = g_inf_seq;
            toast("无限霸体：背包缺少「无限霸体药水」，未自动使用");
            qlog("infarmor: seq=%d no potion in bag", g_inf_seq);
        } else if (fg && g_hk_cap < 0 && (int)(now - g_inf_next_try) >= 0) {
            if (g_inf_attempts >= 12) {
                g_inf_fail_seq = g_inf_seq;
                toast("无限霸体：自动使用未生效——请把「无限霸体药水」放到快捷栏1");
                qlog("infarmor: seq=%d auto-use failed after %d attempts", g_inf_seq, g_inf_attempts);
            } else {
                g_inf_attempts++;
                g_inj_dik = 0x02;              /* DIK_1 = 快捷栏1（数字键1） */
                g_inj_until = now + 70;
                g_inf_next_try = now + 500;
                qlog("infarmor: seq=%d inject DIK_1 attempt=%d", g_inf_seq, g_inf_attempts);
            }
        }
    } else if (g_inf_srv && g_inf_seq > 0 && g_inf_used >= g_inf_seq && g_inf_seen_seq == g_inf_seq && g_inf_attempts > 0) {
        qlog("infarmor: seq=%d auto-use ok (attempts=%d)", g_inf_seq, g_inf_attempts);
        toast("无限霸体：已自动使用药水（999 分钟霸体）");
        g_inf_attempts = 0;
    }

    /* 深渊解锁异步回包轮询 */
    if (g_visible && g_ab_wait_until) {
        if ((int)(now - g_ab_wait_until) >= 0) { g_ab_wait_until = 0; abyss_refresh(); }
        else if (now - g_ab_last_try > 700) { g_ab_last_try = now; abyss_refresh(); if (g_ab_unlocked) g_ab_wait_until = 0; }
    }
    /* 稀有装扮兑换券（s162）：右键兑换券 → 服务端置 rarePending；每 1.2s 轻量问一次，pending 时自动弹出自选兑换窗 */
    if (0 && g_gate_on && g_acc_utf8[0] && (int)(now - g_rv_poll_last) >= 0 && now - g_rv_poll_last >= 1200) {
        g_rv_poll_last = now;
        rare_peek();
    }
    /* s207b: s205 宇宙之眼的源助力自选礼盒自选窗已停用（7750 改随机抽取袖珍罐）——不再轮询 cosmo_peek */
    if (0 && g_gate_on && g_acc_utf8[0] && (int)(now - g_cv_poll_last) >= 0 && now - g_cv_poll_last >= 1200) {
        g_cv_poll_last = now;
        cv_peek();
    }
    /* s292 testwalk：后台自动化注入（不抢焦点、不碰真实键鼠）。轮询 %g_dir%qol_walk.txt，
     * 内容 "DIK(hex) MS"（如 "CD 600" = 按住右方向键 600ms），读后删除；走 DInput 状态注入（同无限霸体 DIK_1 通道） */
    {
        static DWORD g_tw_last = 0;
        if (now - g_tw_last >= 100) {
            char twpath[MAX_PATH], twbuf[64];
            FILE *twf;
            g_tw_last = now;
            _snprintf(twpath, MAX_PATH - 1, "%sqol_walk.txt", g_dir);
            twpath[MAX_PATH - 1] = 0;
            twf = fopen(twpath, "rb");
            if (twf) {
                size_t twn = fread(twbuf, 1, sizeof(twbuf) - 1, twf);
                unsigned int twd = 0, twms = 0;
                fclose(twf);
                DeleteFileA(twpath);
                twbuf[twn] = 0;
                if (sscanf(twbuf, "%x %u", &twd, &twms) == 2 && twd > 0 && twd < 256 && twms > 0) {
                    if (twms > 5000) twms = 5000;
                    g_inj_dik = (BYTE)twd;
                    g_inj_until = now + twms;
                    qlog("testwalk: inject DIK_%02X hold=%ums gate=%d", twd, twms, g_gate_on);
                }
            }
        }
    }
    /* toast 到期 */
    if (g_toast[0] && (int)(now - g_toast_until) >= 0) { g_toast[0] = 0; invalidate(); }

    fg = game_is_foreground(g);
    {
        int msg_active = (int)(now - g_fps_msg_until) < 0 && g_fps_msg[0];
        int evt_open = g_hwnd_evt && IsWindowVisible(g_hwnd_evt);   /* s260：活动一览打开时让位，FPS/主面板都不盖在它上面 */
        static int msg_vis = 0;
        if (msg_active != msg_vis) { msg_vis = msg_active; InvalidateRect(g_hwnd_fps, NULL, FALSE); }
        show_fps = fg && !evt_open && msg_active;
        show_panel = fg && !evt_open && g_visible;
    }

    if (show_fps != fps_shown) { fps_shown = show_fps; ShowWindow(g_hwnd_fps, show_fps ? SW_SHOWNOACTIVATE : SW_HIDE); }
    if (show_panel != panel_shown) { panel_shown = show_panel; ShowWindow(g_hwnd_panel, show_panel ? SW_SHOWNOACTIVATE : SW_HIDE); }
    /* s261：活动图鉴打开时驱动金色流光与星芒动画（约 10fps） */
    if (g_hwnd_evt && IsWindowVisible(g_hwnd_evt)) {
        static DWORD last_evt_anim = 0;
        if (now - last_evt_anim >= 100) { last_evt_anim = now; InvalidateRect(g_hwnd_evt, NULL, FALSE); }
    }

    if (g && fg) {
        POINT pt;
        RECT cr;
        pt.x = 0; pt.y = 0;
        ClientToScreen(g, &pt);
        cr.left = 0; cr.top = 0; cr.right = 640; cr.bottom = 480;
        GetClientRect(g, &cr);
        if (show_fps)
            /* s165: FPS 窗挪到游戏右上角（紧贴「ch22.天帷巨兽」频道名那一行下方，避免遮挡左上的频道/聊天信息） */
            SetWindowPos(g_hwnd_fps, HWND_TOPMOST,
                         pt.x + (cr.right - cr.left) - FPS_W - 4, pt.y + 20, 0, 0,
                         SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        if (show_panel && !g_moved && !g_drag) {
            RECT gr;
            int px, py, sw, sh;
            GetWindowRect(g, &gr);
            sw = GetSystemMetrics(SM_CXSCREEN);
            sh = GetSystemMetrics(SM_CYSCREEN);
            px = gr.left + ((gr.right - gr.left) - g_win_w) / 2;
            py = gr.top + ((gr.bottom - gr.top) - g_win_h) / 2;
            if (px < 0) px = 0;
            if (py < 0) py = 0;
            if (px + g_win_w > sw) px = sw - g_win_w;
            if (py + g_win_h > sh) py = sh - g_win_h;
            SetWindowPos(g_hwnd_panel, HWND_TOPMOST, px, py, 0, 0,
                         SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
    }
}

/* ---------------- 窗口过程 ---------------- */
static LRESULT CALLBACK PanelProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp)
{
    switch (msg) {
    case WM_ERASEBKGND:
        return 1;
    case WM_PAINT: {
        PAINTSTRUCT ps;
        HDC dc = BeginPaint(hwnd, &ps);
        HDC mem = CreateCompatibleDC(dc);
        HBITMAP bm = CreateCompatibleBitmap(dc, WIN_W, WIN_H);
        HBITMAP ob = (HBITMAP)SelectObject(mem, bm);
        paint_main(mem);
        if (g_win_w == WIN_W && g_win_h == WIN_H) {
            BitBlt(dc, 0, 0, WIN_W, WIN_H, mem, 0, 0, SRCCOPY);
        } else {
            SetStretchBltMode(dc, HALFTONE);
            SetBrushOrgEx(dc, 0, 0, NULL);
            StretchBlt(dc, 0, 0, g_win_w, g_win_h, mem, 0, 0, WIN_W, WIN_H, SRCCOPY);
        }
        SelectObject(mem, ob);
        DeleteObject(bm);
        DeleteDC(mem);
        EndPaint(hwnd, &ps);
        return 0;
    }
    case WM_SIZE: {
        int nw = LOWORD(lp), nh = HIWORD(lp);
        if (nw > 0 && nh > 0) {
            if (nw != g_win_w || nh != g_win_h) {
                g_win_w = nw; g_win_h = nh;
                layout_edits();
                invalidate();
            }
        }
        return 0;
    }
    case WM_GETMINMAXINFO: {
        MINMAXINFO *mm = (MINMAXINFO *)lp;
        mm->ptMinTrackSize.x = 640;
        mm->ptMinTrackSize.y = 440;
        mm->ptMaxTrackSize.x = GetSystemMetrics(SM_CXSCREEN);
        mm->ptMaxTrackSize.y = GetSystemMetrics(SM_CYSCREEN);
        return 0;
    }
    case WM_CTLCOLOREDIT: {
        HDC dc = (HDC)wp;
        SetTextColor(dc, RGB(244, 234, 214));
        SetBkColor(dc, RGB(26, 19, 14));
        if (!g_edit_brush) g_edit_brush = CreateSolidBrush(RGB(26, 19, 14));
        return (LRESULT)g_edit_brush;
    }
    case WM_CTLCOLORSTATIC: {
        /* 只读 EDIT（上帝模式置灰项）走 WM_CTLCOLORSTATIC：灰字 + 同底色 */
        HDC dc = (HDC)wp;
        SetTextColor(dc, RGB(124, 114, 102));
        SetBkColor(dc, RGB(26, 19, 14));
        if (!g_edit_brush) g_edit_brush = CreateSolidBrush(RGB(26, 19, 14));
        return (LRESULT)g_edit_brush;
    }
    case WM_COMMAND: {
        int id = LOWORD(wp), code = HIWORD(wp);
        if (code == EN_CHANGE) on_edit_change(id);
        return 0;
    }
    case WM_LBUTTONDOWN: {
        int x = GET_X_LPARAM(lp) * WIN_W / g_win_w, y = GET_Y_LPARAM(lp) * WIN_H / g_win_h;
        SetForegroundWindow(hwnd);
        on_click(x, y);
        return 0;
    }
    case WM_NCLBUTTONDOWN: {
        int ht = (int)wp;
        if (rs_is_edge(ht)) { resize_begin(ht); return 0; }
        return DefWindowProcA(hwnd, msg, wp, lp);   /* HTCAPTION 等交给系统拖动 */
    }
    case WM_NCLBUTTONDBLCLK: {
        int ht = (int)wp;
        if (rs_is_edge(ht)) { resize_begin(ht); return 0; }
        return DefWindowProcA(hwnd, msg, wp, lp);
    }
    case WM_MOUSEMOVE: {
        TRACKMOUSEEVENT tme;
        if (g_rs_hit) { resize_motion(); return 0; }
        tme.cbSize = sizeof(tme);
        tme.dwFlags = TME_LEAVE;
        tme.hwndTrack = hwnd;
        tme.dwHoverTime = 0;
        TrackMouseEvent(&tme);
        on_mouse_move(GET_X_LPARAM(lp) * WIN_W / g_win_w, GET_Y_LPARAM(lp) * WIN_H / g_win_h);
        return 0;
    }
    case WM_MOUSELEAVE:
        if (g_hover >= 0) { g_hover = -1; invalidate(); }
        return 0;
    case WM_LBUTTONUP:
        if (g_rs_hit) { resize_end(); return 0; }
        on_mouse_up();
        return 0;
    case WM_CAPTURECHANGED:
        if (g_rs_hit) { g_rs_hit = 0; g_drag = 0; }
        g_pk_sl_drag = 0;   /* s212：刻度尺拖动中失去鼠标捕获 → 结束拖动 */
        return 0;
    case WM_MOUSEWHEEL: {
        if (0 && g_cv_open) {
            POINT pt;
            int d = GET_WHEEL_DELTA_WPARAM(wp);
            pt.x = GET_X_LPARAM(lp); pt.y = GET_Y_LPARAM(lp);
            ScreenToClient(hwnd, &pt);
            pt.x = pt.x * WIN_W / g_win_w; pt.y = pt.y * WIN_H / g_win_h;
            if (pt.x >= CV_LIST_X && pt.x < CV_LIST_X + CV_LIST_W && pt.y >= CV_LIST_Y && pt.y < CV_LIST_Y + CV_VIEW * CV_ROW_H)
                cv_scroll_by(d > 0 ? -3 : 3);
            return 0;
        }
        return 0;
    }
    case WM_NCHITTEST: {
        POINT pt;
        int w = g_win_w, h = g_win_h, b = 6;
        pt.x = GET_X_LPARAM(lp); pt.y = GET_Y_LPARAM(lp);
        ScreenToClient(hwnd, &pt);
        /* 6px 边缘/四角：可拖动缩放 */
        if (pt.x < b && pt.y < b) return HTTOPLEFT;
        if (pt.x >= w - b && pt.y < b) return HTTOPRIGHT;
        if (pt.x < b && pt.y >= h - b) return HTBOTTOMLEFT;
        if (pt.x >= w - b && pt.y >= h - b) return HTBOTTOMRIGHT;
        if (pt.x < b) return HTLEFT;
        if (pt.x >= w - b) return HTRIGHT;
        if (pt.y < b) return HTTOP;
        if (pt.y >= h - b) return HTBOTTOM;
        {
            int lx = pt.x * WIN_W / w, ly = pt.y * WIN_H / h;
            if (ly < TITLE_H) {
                if (lx >= WIN_W - 48) return HTCLIENT;   /* 关闭按钮 */
                return HTCAPTION;                        /* 标题栏可拖动 */
            }
        }
        return HTCLIENT;
    }
    case WM_ENTERSIZEMOVE:
        g_drag = 1;
        return 0;
    case WM_EXITSIZEMOVE: {
        RECT wr;
        char b1[16], b2[16];
        g_drag = 0;
        g_moved = 1;
        if (GetWindowRect(hwnd, &wr)) {
            _snprintf(b1, sizeof(b1), "%d", wr.right - wr.left); b1[sizeof(b1) - 1] = 0;
            _snprintf(b2, sizeof(b2), "%d", wr.bottom - wr.top); b2[sizeof(b2) - 1] = 0;
            WritePrivateProfileStringA("overlay", "win_w", b1, g_ini);
            WritePrivateProfileStringA("overlay", "win_h", b2, g_ini);
        }
        qlog("size/move done: %dx%d", g_win_w, g_win_h);
        return 0;
    }
    case WM_EVT_OPEN:   /* s260：游戏窗口 WndProc 拦截到 E活动 图标点击后 PostMessage 过来 */
        open_activity_panel();
        return 0;
    case WM_TIMER:
        on_timer();
        return 0;
    case WM_DESTROY:
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcA(hwnd, msg, wp, lp);
}

static LRESULT CALLBACK FpsProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp)
{
    (void)wp; (void)lp;
    switch (msg) {
    case WM_ERASEBKGND:
        return 1;
    case WM_PAINT: {
        PAINTSTRUCT ps;
        HDC dc = BeginPaint(hwnd, &ps);
        RECT rc;
        char b[32];
        ensure_fonts();
        fill_box(dc, 0, 0, FPS_W, FPS_H, RGB(16, 20, 28));
        stroke_box(dc, 0, 0, FPS_W - 1, FPS_H - 1, RGB(70, 110, 150));
        if (g_fps > 0) _snprintf(b, sizeof(b), "FPS %d", g_fps); else lstrcpyA(b, "FPS --");
        if ((int)(GetTickCount() - g_fps_msg_until) < 0 && g_fps_msg[0]) lstrcpynA(b, g_fps_msg, sizeof(b));
        rc.left = 0; rc.top = 0; rc.right = FPS_W; rc.bottom = FPS_H;
        SelectObject(dc, g_f_body);
        SetBkMode(dc, TRANSPARENT);
        SetTextColor(dc, RGB(255, 224, 120));
        DrawTextA(dc, b, -1, &rc, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        EndPaint(hwnd, &ps);
        return 0;
    }
    case WM_NCHITTEST:
        return HTTRANSPARENT;
    }
    return DefWindowProcA(hwnd, msg, wp, lp);
}

/* ---------------- D3D8 / DInput8 hook ---------------- */
typedef void *(WINAPI *PFN_D3D8CREATE)(UINT ver);
static PFN_D3D8CREATE g_real_d3d8create;
static int  g_d3d_hooked = 0, g_present_hooked = 0;

typedef HRESULT (WINAPI *PFN_CREATEDEVICE8)(void *self, void *adapter, DWORD devtype, HWND hfocus,
                                           DWORD flags, void *pp, void **ppDev);
static PFN_CREATEDEVICE8 g_real_createdevice;

typedef HRESULT (WINAPI *PFN_PRESENT8)(void *self, const void *src, const void *dst, HWND hwnd, const void *dirty);
static PFN_PRESENT8 g_real_present;

static HRESULT WINAPI hook_Present(void *self, const void *src, const void *dst, HWND hwnd, const void *dirty)
{
    InterlockedIncrement(&g_frames);
    return g_real_present(self, src, dst, hwnd, dirty);
}

static HRESULT WINAPI hook_CreateDevice(void *self, void *adapter, DWORD devtype, HWND hfocus,
                                        DWORD flags, void *pp, void **ppDev)
{
    HRESULT hr;
    qlog("CreateDevice in: self=%p adapter=%p type=%lu hwnd=%p flags=%08x pp=%p ppDev=%p",
         self, adapter, (unsigned long)devtype, hfocus, (unsigned long)flags, pp, ppDev);
    hr = g_real_createdevice(self, adapter, devtype, hfocus, flags, pp, ppDev);
    qlog("CreateDevice out hr=%08x *ppDev=%p", (unsigned)hr, (ppDev ? *ppDev : 0));
    if (SUCCEEDED(hr) && ppDev && *ppDev) {
        void **vt = *(void ***)(*ppDev);
        if (hfocus) g_game_hwnd = hfocus;
        if (vt && !g_present_hooked) {
            DWORD prot = 0;
            g_real_present = (PFN_PRESENT8)vt[15];   /* d3d8.h: 14=Reset 15=Present 16=GetBackBuffer 17=GetRasterStatus */
            qlog("CreateDevice vt=%p vt[15]=%08x", vt, (DWORD)g_real_present);
            if (g_real_present && VirtualProtect(&vt[15], 4, PAGE_EXECUTE_READWRITE, &prot)) {
                vt[15] = (void *)&hook_Present;
                VirtualProtect(&vt[15], 4, prot, &prot);
                g_present_hooked = 1;
                qlog("hook: Present vt[15] real=%08x -> %08x hwnd=%p",
                     (DWORD)g_real_present, (DWORD)&hook_Present, hfocus);
            } else {
                qlog("CreateDevice: VirtualProtect(vt[15]) failed err=%lu", GetLastError());
            }
        }
    }
    return hr;
}

static void *WINAPI hook_D3D8Create(UINT ver)
{
    void *di = g_real_d3d8create(ver);
    if (di && !g_d3d_hooked) {
        void **vt = *(void ***)di;
        DWORD prot = 0;
        if (vt && vt[15]) {
            g_real_createdevice = (PFN_CREATEDEVICE8)vt[15];
            if (VirtualProtect(&vt[15], 4, PAGE_EXECUTE_READWRITE, &prot)) {
                vt[15] = (void *)&hook_CreateDevice;
                VirtualProtect(&vt[15], 4, prot, &prot);
                g_d3d_hooked = 1;
                qlog("hook: IDirect3D8 vt[15] -> hook_CreateDevice (real=%08x)", (DWORD)g_real_createdevice);
            }
        }
    }
    return di;
}

typedef HRESULT (WINAPI *PFN_DI8CREATE)(HINSTANCE hinst, DWORD ver, const GUID *riid, void **ppv, void *outer);
static PFN_DI8CREATE g_real_di8create;
static int g_di_hooked = 0;

typedef HRESULT (WINAPI *PFN_DI_CREATEDEVICE)(void *self, const GUID *rguid, void **ppDev, void *outer);
static PFN_DI_CREATEDEVICE g_real_di_createdevice;

typedef HRESULT (WINAPI *PFN_DI_GETDEVSTATE)(void *self, DWORD cb, void *data);

static PFN_DI_GETDEVSTATE g_real_di_getdevstate;
static int g_di_dev_hooked = 0;
/* s292：所有 CreateDevice 出来的设备都挂钩（键盘/鼠标各自 vtable），逐个记录真实 GetDeviceState 以便转发 */
#define MAX_HOOK_DEVS 8
static void *g_hdev[MAX_HOOK_DEVS];
static PFN_DI_GETDEVSTATE g_hreal[MAX_HOOK_DEVS];
static int g_nhdev = 0;

static void apply_input_mods(BYTE *buf, DWORD cb)
{
    DWORD now;
    int i;
    if (cb < 256) return;
    now = GetTickCount();
    if (!g_gate_on) return;   /* 未由 GM 开启「OP·105度游戏管家」的角色：连发 / 一键拾取都不生效 */
    if (g_turbo) {
        static DWORD last[TURBO_SLOTS];
        static BYTE ph[TURBO_SLOTS];
        for (i = 0; i < TURBO_SLOTS; i++) {
            BYTE d = (BYTE)g_slot[i].dik;
            BYTE *k;
            int half;
            if (!d) { ph[i] = 0; continue; }   /* 2026-12-21：去掉每槽「启用」框，绑了热键且勾选「连发」即生效 */
            k = buf + d;
            if (*k & 0x80) {
                half = g_slot[i].ms / 2;
                if (half < 1) half = 1;
                if (now - last[i] >= (DWORD)half) { last[i] = now; ph[i] ^= 1; }
                if (ph[i]) *k = 0;   /* 松开相位：清掉按键位，形成连续点按 */
            } else {
                ph[i] = 0;
            }
        }
    }
    /* 2026-12-21：旧的「自动拾取（160ms 相位模拟 DIK_X）」已移除 —— 改为「一键拾取」：热键经控制口发 qol pickall，
     * 由服务端按正常 GET_ITEM 规则把本房间可拾取物品逐个拾取一次（见 on_timer 热键段），不再伪造 X 键输入 */
    /* s194 无限霸体药水：把快捷栏1（DIK_1）在 DInput 状态里按下 ~70ms，形成一次真实点按（客户端按正常右键/快捷栏流程发 USE_STACKABLE） */
    if (g_inj_dik > 0 && (int)(now - g_inj_until) < 0)
        buf[g_inj_dik] |= 0x80;
}

static HRESULT WINAPI hook_GetDeviceState(void *self, DWORD cb, void *data)
{
    HRESULT hr;
    PFN_DI_GETDEVSTATE real = NULL;
    int hi;
    for (hi = 0; hi < g_nhdev; hi++) if (g_hdev[hi] == self) { real = g_hreal[hi]; break; }
    if (!real) real = g_real_di_getdevstate;
    if (!real) return E_FAIL;
    hr = real(self, cb, data);
    if (SUCCEEDED(hr) && data) {
        static DWORD last_cb = 0; static int nlog = 0;
        if (cb != last_cb && nlog < 12) { last_cb = cb; nlog++; qlog("hook_GetDeviceState dev=%p cb=%lu", self, cb); }
        apply_input_mods((BYTE *)data, cb);
    } else if (data && cb >= 256) {
        /* s293：游戏窗口非前台时 DirectInput（前台协作级）会让 GetDeviceState 失败，
         * 之前注入的键就永远上不去。这里清零缓冲 + 应用注入并返回 S_OK，让注入键在非前台也生效 */
        static DWORD last_diag = 0; static int nfail = 0;
        DWORD now2 = GetTickCount();
        nfail++;
        if (now2 - last_diag >= 1000) { last_diag = now2; qlog("s293 gds fail hr=%08x cb=%lu dev=%p n=%d -> inject S_OK", (unsigned)hr, cb, self, nfail); }
        memset(data, 0, cb);
        apply_input_mods((BYTE *)data, cb);
        hr = S_OK;
    }
    return hr;
}

static HRESULT WINAPI hook_DI_CreateDevice(void *self, const GUID *rguid, void **ppDev, void *outer)
{
    HRESULT hr = g_real_di_createdevice(self, rguid, ppDev, outer);
    if (SUCCEEDED(hr) && ppDev && *ppDev) {
        void **vt = *(void ***)(*ppDev);
        DWORD prot = 0;
        if (vt && vt[9] && vt[9] != (void *)&hook_GetDeviceState && g_nhdev < MAX_HOOK_DEVS &&
            VirtualProtect(&vt[9], 4, PAGE_EXECUTE_READWRITE, &prot)) {
            g_hdev[g_nhdev] = *ppDev;
            g_hreal[g_nhdev] = (PFN_DI_GETDEVSTATE)vt[9];
            g_real_di_getdevstate = (PFN_DI_GETDEVSTATE)vt[9];
            vt[9] = (void *)&hook_GetDeviceState;
            VirtualProtect(&vt[9], 4, prot, &prot);
            g_nhdev++;
            g_di_dev_hooked = 1;
            qlog("hook: dinput device #%d %p vt[9] in-place -> hook_GetDeviceState real=%08x",
                 g_nhdev, *ppDev, (DWORD)g_real_di_getdevstate);
        } else {
            qlog("hook_DI_CreateDevice dev=%p (not hooked, vt9=%08x)", *ppDev, (DWORD)(vt ? vt[9] : 0));
        }
    }
    return hr;
}

static HRESULT WINAPI hook_DI8Create(HINSTANCE hinst, DWORD ver, const GUID *riid, void **ppv, void *outer)
{
    HRESULT hr = g_real_di8create(hinst, ver, riid, ppv, outer);
    if (SUCCEEDED(hr) && ppv && *ppv && !g_di_hooked) {
        void **vt = *(void ***)(*ppv);
        DWORD prot = 0;
        if (vt && vt[3]) {
            g_real_di_createdevice = (PFN_DI_CREATEDEVICE)vt[3];
            if (VirtualProtect(&vt[3], 4, PAGE_EXECUTE_READWRITE, &prot)) {
                vt[3] = (void *)&hook_DI_CreateDevice;
                VirtualProtect(&vt[3], 4, prot, &prot);
                g_di_hooked = 1;
                qlog("hook: IDirectInput8 vt[3] -> hook_DI_CreateDevice (real=%08x)", (DWORD)g_real_di_createdevice);
            }
        }
    }
    return hr;
}

static DWORD WINAPI hook_thread(LPVOID p)
{
    int i, ok1 = 0, ok2 = 0;
    int hm = (int)GetPrivateProfileIntA("overlay", "hook_mode", 3, g_ini);
    (void)p;
    qlog("hook_thread: hook_mode=%d", hm);
    if (!(hm & 1)) { ok1 = 1; qlog("hook_thread: d3d hook skipped"); }
    if (!(hm & 2)) { ok2 = 1; qlog("hook_thread: dinput hook skipped"); }
    for (i = 0; i < 900; i++) {
        DWORD a = *(volatile DWORD *)IAT_D3D8_CREATE8;
        DWORD b = *(volatile DWORD *)IAT_DINPUT8_CREATE;
        HMODULE hd3 = GetModuleHandleA("d3d8.dll");
        HMODULE hdi = GetModuleHandleA("dinput8.dll");
        if (!ok1 && hd3 && a >= (DWORD)hd3 && a < (DWORD)hd3 + 0x400000) {
            DWORD prot = 0;
            if (VirtualProtect((void *)IAT_D3D8_CREATE8, 4, PAGE_READWRITE, &prot)) {
                g_real_d3d8create = (PFN_D3D8CREATE)a;
                *(DWORD *)IAT_D3D8_CREATE8 = (DWORD)&hook_D3D8Create;
                VirtualProtect((void *)IAT_D3D8_CREATE8, 4, prot, &prot);
                ok1 = 1;
                qlog("hook: Direct3DCreate8 IAT %08x -> %08x (real %08x)",
                     IAT_D3D8_CREATE8, (DWORD)&hook_D3D8Create, a);
            }
        }
        if (!ok2 && hdi && b >= (DWORD)hdi && b < (DWORD)hdi + 0x400000) {
            DWORD prot = 0;
            if (VirtualProtect((void *)IAT_DINPUT8_CREATE, 4, PAGE_READWRITE, &prot)) {
                g_real_di8create = (PFN_DI8CREATE)b;
                *(DWORD *)IAT_DINPUT8_CREATE = (DWORD)&hook_DI8Create;
                VirtualProtect((void *)IAT_DINPUT8_CREATE, 4, prot, &prot);
                ok2 = 1;
                qlog("hook: DirectInput8Create IAT %08x -> %08x (real %08x)",
                     IAT_DINPUT8_CREATE, (DWORD)&hook_DI8Create, b);
            }
        }
        if (ok1 && ok2) break;
        Sleep(100);
    }
    qlog("hook thread done ok1=%d ok2=%d", ok1, ok2);
    return 0;
}

/* ---------------- 启动参数 / 图片 ---------------- */
static void parse_cmdline_account(void)
{
    char *p = GetCommandLineA();
    int tok = 0;
    if (!p) return;
    if (*p == '"') { p++; while (*p && *p != '"') p++; if (*p) p++; }
    else { while (*p && *p != ' ') p++; }
    while (*p && tok < 4) {
        char *s;
        int n;
        while (*p == ' ' || *p == '\t') p++;
        if (!*p) break;
        s = p;
        while (*p && *p != '?' && *p != ' ' && *p != '\t') p++;
        if (tok == 1) {   /* s260：token1 = 服务器 IP，用于拉取 /api/events-ui */
            n = (int)(p - s);
            if (n > 63) n = 63;
            memcpy(g_server_ip, s, n);
            g_server_ip[n] = 0;
            if (!g_server_ip[0]) lstrcpyA(g_server_ip, "127.0.0.1");
        }
        if (tok == 3) {
            n = (int)(p - s);
            if (n > 63) n = 63;
            memcpy(g_account, s, n);
            g_account[n] = 0;
            break;
        }
        tok++;
        if (*p == '?') p++;
    }
    /* ANSI -> UTF-8（JSON 里用） */
    if (g_account[0]) {
        int wl = MultiByteToWideChar(CP_ACP, 0, g_account, -1, NULL, 0);
        if (wl > 0) {
            wchar_t wbuf[96];
            if (wl < 96) {
                MultiByteToWideChar(CP_ACP, 0, g_account, -1, wbuf, 96);
                WideCharToMultiByte(CP_UTF8, 0, wbuf, -1, g_acc_utf8, sizeof(g_acc_utf8), NULL, NULL);
            }
        }
    }
    if (!g_acc_utf8[0]) lstrcpyA(g_acc_utf8, "");
    qlog("cmdline account='%s' server_ip='%s'", g_account, g_server_ip);
}

static void load_images(void)
{
    char p[MAX_PATH];
    BITMAP bm;
    _snprintf(p, MAX_PATH, "%sqol_bg.bmp", g_dir);
    p[MAX_PATH - 1] = 0;
    g_bg_bmp = (HBITMAP)LoadImageA(NULL, p, IMAGE_BITMAP, 0, 0, LR_LOADFROMFILE | LR_CREATEDIBSECTION);
    if (g_bg_bmp) {
        if (GetObjectA(g_bg_bmp, sizeof(bm), &bm)) { g_bg_w = bm.bmWidth; g_bg_h = bm.bmHeight; }
        g_bg_dc = CreateCompatibleDC(NULL);
        SelectObject(g_bg_dc, g_bg_bmp);
        qlog("bg image loaded %dx%d", g_bg_w, g_bg_h);
    } else qlog("bg image NOT found: %s", p);

    _snprintf(p, MAX_PATH, "%sqol_abyss.bmp", g_dir);
    p[MAX_PATH - 1] = 0;
    g_ab_bmp = (HBITMAP)LoadImageA(NULL, p, IMAGE_BITMAP, 0, 0, LR_LOADFROMFILE | LR_CREATEDIBSECTION);
    if (g_ab_bmp) {
        if (GetObjectA(g_ab_bmp, sizeof(bm), &bm)) { g_ab_w = bm.bmWidth; g_ab_h = bm.bmHeight; }
        g_ab_dc = CreateCompatibleDC(NULL);
        SelectObject(g_ab_dc, g_ab_bmp);
        qlog("abyss image loaded %dx%d", g_ab_w, g_ab_h);
    } else qlog("abyss image NOT found: %s", p);
}

/* ================= #125 BUG-027 / BUG-038：ACT8 客户端 dnf.str 缺串补丁 =================
 * 现象：ACT8 国服客户端 dnf.str 里 44000–44003、19111–19115 共 9 条记录的文本是占位符
 *       "dnf.str_XXXXX"（客户端照原样显示：疲劳值上方绿 E 框的公告窗 → dnf.str_44003；
 *       活动 32「武侠剧·实战格斗家的规则活动」开始/结束横幅 → dnf.str_19114 / 19115）。
 * 做法：dnf.str 在内存里是 32 字节/条 的记录数组（[+8]=id(u32 LE)，[+16]=text 指针 → UTF-16LE 宽串）。
 *       本线程等 dnf.str 装好后扫一遍本进程的私有可写内存，按 id 找到这 9 条记录（带相邻记录 id 校验），
 *       只把 [+16] 的 text 指针改指本 DLL 内的静态宽串；[0][1] 两个 hash、[5..7] 内联小串缓存原样不动。
 *       文案取台服 Citris60 官方简体词条 dnf_lang3_zh_cn.raw（id 一一对应），不 hook 客户端代码、不改文件。
 *       2026-12-21 10:2x 已用同逻辑的 Python 内存热改在 pid 5760 真机验证：活动 32 上/下架横幅
 *       与 3 条说明行全部显示正常中文（见 phase8\s125_ev_on.png / s125_ev_off.png）。
 * 触发：qol_thread 里起 dnfstr_thread（可用 qol.ini [overlay] strfix_enable=0 关掉）。
 * ================================================================================ */
static const struct { unsigned short id; const char *txt; } g_dnfstr_fix[] = {
    { 44000, "活动 - 角色日活动正在进行中。" },
    { 44001, "活动 - 角色日活动已结束。" },
    { 44002, "角色日活动" },
    { 44003, "<GM 活动一览>\n\n点击下方 HUD 的「E活动」图标，即可查看全部活动与活动简介。" },
    { 19111, "DNF武侠剧 - 实战格斗家的规则活动已开始。" },
    { 19112, "DNF武侠剧 - 实战格斗家的规则活动已结束。" },
    { 19113, "街头争霸费用优惠100%，且因街头争霸产生的无法指数惩罚消失。" },
    { 19114, "在街头争霸中战败时不会变成幽灵。" },
    { 19115, "来吧~！分出谁才是真正的高手！" },
};
#define DNFSTR_FIX_N ((int)(sizeof(g_dnfstr_fix) / sizeof(g_dnfstr_fix[0])))
static WCHAR g_dnfstr_w[DNFSTR_FIX_N][512];
static int   g_dnfstr_w_ready = 0;
static int   g_dnfstr_done[DNFSTR_FIX_N];
static int   g_dnfstr_n_done = 0;

static int dnfstr_wide_ready(void)
{
    int i;
    if (g_dnfstr_w_ready) return 1;
    for (i = 0; i < DNFSTR_FIX_N; i++) {
        if (MultiByteToWideChar(CP_ACP, 0, g_dnfstr_fix[i].txt, -1, g_dnfstr_w[i], 512) <= 0) return 0;
    }
    g_dnfstr_w_ready = 1;
    return 1;
}

/* 扫一遍本进程内存：命中目标 id 且相邻记录 id 连号 → 换 text 指针。返回已换条数。 */
static int dnfstr_patch_scan(void)
{
    SYSTEM_INFO si;
    MEMORY_BASIC_INFORMATION mbi;
    unsigned char *addr, *limit;
    if (!dnfstr_wide_ready()) return 0;
    if (g_dnfstr_n_done >= DNFSTR_FIX_N) return g_dnfstr_n_done;
    GetSystemInfo(&si);
    addr  = (unsigned char *)si.lpMinimumApplicationAddress;
    limit = (unsigned char *)si.lpMaximumApplicationAddress;
    while (addr < limit) {
        if (!VirtualQuery(addr, &mbi, sizeof(mbi))) break;
        if (mbi.State == MEM_COMMIT && mbi.Type != MEM_IMAGE &&
            (mbi.Protect & (PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY)) &&
            !(mbi.Protect & (PAGE_GUARD | PAGE_NOACCESS))) {
            unsigned char *p = (unsigned char *)mbi.BaseAddress;
            SIZE_T n = mbi.RegionSize, off;
            for (off = 0; off + 64 <= n; off += 4) {
                DWORD id = *(DWORD *)(p + off + 8);
                int k = -1;
                if (id >= 44000 && id <= 44003) {
                    /* 组 44000..44003：44003 校验前一条=44002，其余校验下一条=id+1 */
                    if (id == 44003 ? (off >= 24 && *(DWORD *)(p + off - 24) == 44002)
                                    : (*(DWORD *)(p + off + 40) == id + 1))
                        k = (int)(id - 44000);
                } else if (id >= 19111 && id <= 19115) {
                    /* 组 19111..19115：19115 校验前一条=19114，其余校验下一条=id+1 */
                    if (id == 19115 ? (off >= 24 && *(DWORD *)(p + off - 24) == 19114)
                                    : (*(DWORD *)(p + off + 40) == id + 1))
                        k = 4 + (int)(id - 19111);
                }
                if (k >= 0 && !g_dnfstr_done[k]) {
                    DWORD *pp = (DWORD *)(p + off + 16);
                    DWORD old = *pp;
                    *pp = (DWORD)(uintptr_t)g_dnfstr_w[k];
                    g_dnfstr_done[k] = 1;
                    g_dnfstr_n_done++;
                    qlog("dnf.str patch id=%u rec=%08lX text %08lX -> %08lX (%d/%d)",
                         (unsigned)id, (unsigned long)(uintptr_t)(p + off), (unsigned long)old,
                         (unsigned long)(uintptr_t)g_dnfstr_w[k], g_dnfstr_n_done, DNFSTR_FIX_N);
                }
            }
        }
        addr = (unsigned char *)mbi.BaseAddress + mbi.RegionSize;
    }
    return g_dnfstr_n_done;
}

static DWORD WINAPI dnfstr_thread(LPVOID p)
{
    int tries;
    (void)p;
    Sleep(800);
    for (tries = 0; tries < 120; tries++) {
        if (dnfstr_patch_scan() >= DNFSTR_FIX_N) {
            qlog("dnf.str patch: all %d done (try=%d)", DNFSTR_FIX_N, tries + 1);
            return 0;
        }
        Sleep(1500);
    }
    qlog("dnf.str patch: give up, patched=%d/%d", g_dnfstr_n_done, DNFSTR_FIX_N);
    return 0;
}

/* ---------------- 主线程 ---------------- */
static DWORD WINAPI qol_thread(LPVOID p)
{
    WNDCLASSEXA wc;
    MSG msg;
    HANDLE th;
    char tmp[MAX_PATH];
    DWORD n;
    WSADATA wsa;
    (void)p;

    n = GetModuleFileNameA(NULL, tmp, MAX_PATH);
    if (n > 0 && n < MAX_PATH) {
        char *s = strrchr(tmp, '\\');
        if (s) {
            *(s + 1) = 0;
            lstrcpynA(g_dir, tmp, MAX_PATH);
            _snprintf(g_ini, MAX_PATH - 1, "%sqol.ini", g_dir);
            _snprintf(g_logp, MAX_PATH - 1, "%sqol.log", g_dir);
            g_ini[MAX_PATH - 1] = 0;
            g_logp[MAX_PATH - 1] = 0;
        }
    }
    qlog("==== act8qol v2 (%s) loaded pid=%lu ====", QOL_TITLE, GetCurrentProcessId());
    parse_cmdline_account();
    load_config();
    if (WSAStartup(MAKEWORD(2, 2), &wsa) == 0) g_wsa_ok = 1;
    th = CreateThread(NULL, 0, modhide_thread, NULL, 0, NULL);   /* s284b：按 WebGM MOD 开关隐藏/恢复极限祭坛选图节点 */
    if (th) CloseHandle(th);
    if (GetPrivateProfileIntA("overlay", "strfix_enable", 1, g_ini)) {
        th = CreateThread(NULL, 0, dnfstr_thread, NULL, 0, NULL);   /* #125 dnf.str 缺串补丁（后台扫内存换 text 指针） */
        if (th) CloseHandle(th);
    }
    qol_gate_refresh();   /* 启动即取一次「OP·105度游戏管家」门禁（服务端未起/未选角时后续由定时器重试） */
    qol_apply();

    /* 时序(2026-12-20 实测): 钩子要尽早装(游戏 1~3s 内 CreateDevice);
     * 但顶层窗口不能早建 —— 启动早期在本进程 CreateWindowEx 会触发游戏 VM 校验失败路径
     * (0x4f0dd0 -> 0xb9f470 读空全局 0x110450c, 崩 c0000005@0xb9f478)。
     * 所以: hook 线程立即起, UI 等 ui_delay_ms(默认 6000ms) 后再建窗。 */
    if (GetPrivateProfileIntA("overlay", "hook_enable", 1, g_ini)) {
        th = CreateThread(NULL, 0, hook_thread, NULL, 0, NULL);
        if (th) CloseHandle(th);
    } else {
        qlog("hooks disabled by qol.ini [overlay] hook_enable=0");
    }

    if (!GetPrivateProfileIntA("overlay", "ui_enable", 1, g_ini)) {
        qlog("ui disabled by qol.ini [overlay] ui_enable=0 (debug mode)");
        while (GetMessageA(&msg, NULL, 0, 0) > 0) {
            TranslateMessage(&msg);
            DispatchMessageA(&msg);
        }
        return 0;
    }
    if (GetPrivateProfileIntA("overlay", "ui_mode", 1, g_ini) == 0) {
        qlog("ui_mode=0: skip everything");
        return 0;
    }
    {
        int dly = (int)GetPrivateProfileIntA("overlay", "ui_delay_ms", 6000, g_ini);
        if (dly > 0) {
            qlog("ui_delay_ms=%d: sleeping before window creation", dly);
            Sleep((DWORD)dly);
            qlog("ui_delay done");
        }
    }

    ensure_fonts();
    init_abl();
    load_images();
    load_db();
    filter_eq();
    filter_card2();
    filter_pet();

    memset(&wc, 0, sizeof(wc));
    wc.cbSize = sizeof(wc);
    wc.lpfnWndProc = PanelProc;
    wc.hInstance = g_hinst;
    wc.lpszClassName = "Act8QolPanel";
    wc.hCursor = LoadCursorA(NULL, IDC_ARROW);
    RegisterClassExA(&wc);

    memset(&wc, 0, sizeof(wc));
    wc.cbSize = sizeof(wc);
    wc.lpfnWndProc = FpsProc;
    wc.hInstance = g_hinst;
    wc.lpszClassName = "Act8QolFps";
    RegisterClassExA(&wc);

    memset(&wc, 0, sizeof(wc));
    wc.cbSize = sizeof(wc);
    wc.lpfnWndProc = EvtProc;
    wc.hInstance = g_hinst;
    wc.lpszClassName = "Act8EvtPanel";
    wc.hCursor = LoadCursorA(NULL, IDC_ARROW);
    RegisterClassExA(&wc);

    if (GetPrivateProfileIntA("overlay", "ui_mode", 1, g_ini) == 2) {
        qlog("ui_mode=2: classes registered only");
        return 0;
    }
    if (GetPrivateProfileIntA("overlay", "ui_mode", 1, g_ini) == 3) {
        g_hwnd_panel = CreateWindowExA(0, "Act8QolPanel", QOL_TITLE, WS_POPUP,
                                       100, 100, WIN_W, WIN_H, NULL, NULL, g_hinst, NULL);
        qlog("ui_mode=3: plain single window %p", g_hwnd_panel);
        create_edits();
        while (GetMessageA(&msg, NULL, 0, 0) > 0) {
            TranslateMessage(&msg);
            DispatchMessageA(&msg);
        }
        return 0;
    }

    {
        int sw = GetSystemMetrics(SM_CXSCREEN), sh = GetSystemMetrics(SM_CYSCREEN);
        int ww = (int)GetPrivateProfileIntA("overlay", "win_w", WIN_W, g_ini);
        int wh = (int)GetPrivateProfileIntA("overlay", "win_h", WIN_H, g_ini);
        g_win_w = clamp_int(ww, 640, sw);
        g_win_h = clamp_int(wh, 440, sh);
        qlog("panel size from ini: %dx%d", g_win_w, g_win_h);
    }
    g_hwnd_panel = CreateWindowExA(WS_EX_TOPMOST | WS_EX_TOOLWINDOW,
                                   "Act8QolPanel", QOL_TITLE, WS_POPUP | WS_CLIPCHILDREN,
                                   100, 100, g_win_w, g_win_h, NULL, NULL, g_hinst, NULL);
    g_hwnd_fps = CreateWindowExA(WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOACTIVATE,
                                 "Act8QolFps", "FPS", WS_POPUP,
                                 100, 30, FPS_W, FPS_H, NULL, NULL, g_hinst, NULL);
    if (g_hwnd_fps) SetLayeredWindowAttributes(g_hwnd_fps, 0, 228, LWA_ALPHA);
    g_hwnd_evt = CreateWindowExA(WS_EX_TOPMOST | WS_EX_TOOLWINDOW, "Act8EvtPanel", "GM 活动一览",
                                 WS_POPUP, 100, 100, EVT_W, EVT_H, NULL, NULL, g_hinst, NULL);
    if (g_hwnd_panel) create_edits();
    qlog("windows: panel=%p fps=%p evt=%p", g_hwnd_panel, g_hwnd_fps, g_hwnd_evt);

    if (g_hwnd_panel && GetPrivateProfileIntA("overlay", "timer_enable", 1, g_ini)) SetTimer(g_hwnd_panel, 1, 50, NULL);

    while (GetMessageA(&msg, NULL, 0, 0) > 0) {
        TranslateMessage(&msg);
        DispatchMessageA(&msg);
    }
    return 0;
}

BOOL WINAPI DllMain(HINSTANCE hinst, DWORD reason, LPVOID reserved)
{
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        HANDLE th;
        g_hinst = hinst;
        DisableThreadLibraryCalls(hinst);
        th = CreateThread(NULL, 0, qol_thread, NULL, 0, NULL);
        if (th) CloseHandle(th);
    }
    return TRUE;
}