#pragma once
// 自循环商店：直接打开客户端自己的 NPC 商店窗口，只把里面的商品换成服务端发来的货架。
// 图标、价格、材料、数量框、确认框全是原版的；点购买时把“第几号商品”发回服务端，价格由服务端决定。
// 标签和职业下拉也是原版的：只替换窗口问“有几个标签、叫什么、下拉有哪些”的那几处，切换和筛选由原版触发，我们按结果给商品。
// 商品对象是我们自己造的，改它的名字和价格不影响背包和别的 NPC 商店。
// 界面和发包只在游戏主线程做；地址按特征现场查找并互相核对，有一项不符就整个停用。

static const uint32_t SHOP_FILE = 101271, SHOP_NPC = 20367; // 借用的空商店：老活动 NPC，游戏里已经遇不到
static const uint32_t SHOP_OPEN = 0x314F4C53, SHOP_PICK = 0x314D4C53, SHOP_BUY = 0x31584C53, SHOP_SHELF = 0x31534C53; // SLO1 SLM1 SLX1 SLS1
static const uint32_t NOTICE_OPCODE = 488;
static const uint8_t SHELF_MODE = 0xE1;

struct ShopVec { void* proxy; void** begin; void** end; void** cap; };
struct ShopMaterial { uint32_t id, count; };
struct ShopItem { uint32_t id; uint8_t* object; wchar_t* own_name; wchar_t name[64]; ShopMaterial cost; bool used; uint32_t weight, weight_key, level; };
struct ShopRow { uint8_t manage, tag; uint16_t jobs; uint32_t key, version, item, gold, material, material_count; wchar_t name[64]; ShopItem* goods; };

static struct {
    int state;                 // 0 未查找 1 已定位 2 已接上 -1 停用
    uint8_t *grid, *confirm, *sender;
    uint32_t window;           // 商店窗口编号，随客户端版本变
    void** ui;                 // 界面管理器
    uint32_t shown;            // 窗口里最近装的是哪家商店
    uint8_t** cursor;          // 收包读指针
    uint8_t** keys;            // 游戏里混淆数值的密钥表
    void** notice;             // 488 的处理函数所在位置
    int64_t (__fastcall *open)(void*, uint32_t, void*, int);
    int64_t (__fastcall *close)(void*, uint32_t, int);
    bool (__fastcall *is_open)(void*, uint32_t);
    void* (__fastcall *find)(void*, uint32_t); // 没有这个窗口时会新建，先问 is_open
    uint8_t *build, *tabs, *grid_draw;               // 建窗口内容、建标签条、画商品格
    bool (__fastcall *changed)(void*, void*);        // 换了商店没有，换了才重建标签和下拉
    void (__fastcall *options)(void*);               // 填职业下拉
    void (__fastcall *option)(void*, const wchar_t*, int64_t, int64_t, int64_t, int64_t, int64_t, int64_t, int64_t, int64_t, int64_t, int64_t);
    void (__fastcall *draw)(void*);
    void (__fastcall *tidy)(void*);                  // 收起多余的格子
    int (__fastcall *tab_count)(void*, uint32_t);
    int64_t (__fastcall *tab_names)(void*, uint32_t, ShopVec*);
    int64_t (__fastcall *tab_select)(void*, uint32_t, int);
    void* (__fastcall *text)(void**, const wchar_t*);
    void (__fastcall *text_free)(void**);
    void (__fastcall *text_push)(ShopVec*, void*, void**);
    int64_t (__fastcall *fill)(void*, uint32_t, int, ShopVec*, int);
    void (__fastcall *push)(ShopVec*, void*, void**);
    void* (__fastcall *desc)(void*, int);
    void (__fastcall *desc_free)(void*);
    uint8_t* (__fastcall *create)(uint32_t, void*, uint8_t, uint8_t);
    uint8_t* (__fastcall *npc_find)(uint32_t);
    int64_t (__fastcall *confirm_original)(void**);
    void (__fastcall *sender_original)(uint32_t, uint32_t);
    int64_t (__fastcall *notice_original)(void*, void*, void*, void*);
} g_shop;
static volatile LONG g_shop_req, g_shop_result;  // 结果：1 已打开 2 未连接 3 出错
static SRWLOCK g_shelf_lock = SRWLOCK_INIT;
static std::vector<uint8_t> g_shelf_body;        // 收到还没显示的货架
static bool g_shelf_new, g_shop_opening, g_shop_rebuild;
static std::vector<ShopRow> g_shop_rows;
static std::vector<std::wstring> g_shop_tabs, g_shop_jobs; // “商店”后面的标签；下拉里“全部”后面的职业
static std::vector<ShopItem*> g_shop_items;      // 造过的商品留着重复用

struct ShopPattern { const char* hex; uint32_t hint; };
static const ShopPattern SHOP_GRID = { "40555356574154415541564157488DAC2448FFFFFF4881ECB801000048C7442478FEFFFFFF488B05????????4833C4488985A00000004D8BF1418BD88BFA4C8BE9488BB520010000", 0x2FD2420 };
static const ShopPattern SHOP_WINDOW = { "488BC45741544155415641574883EC6048C74098FEFFFFFF4889580848896818488970204D8BE84C8BF2488BF94533C9BDFFFFFFFF448BC5", 0x2FEE740 };
static const ShopPattern SHOP_CONFIRM = { "488BC448895818555657415441554883EC50488B314533ED488B79084C8BE14C8970084C8968B0488970A84C89781049", 0x4ABB720 };
static const ShopPattern SHOP_SENDER = { "48895C2418574883EC30448B05????????8BDA8BF94585C0740C4183E80174064183F8027516833D????????FF750D80", 0x4ABB210 };
static const ShopPattern SHOP_CREATE = { "41564883EC5048C7442430FEFFFFFF48895C246048896C2468488974247048897C2478450FB6F1410FB6E8488BFA8BD9", 0x40C07F0 };
static const ShopPattern SHOP_USE = { "BA01000000488D4C24??E8????????9041B101450FB6C1488BD08BCFE8????????", 0x46B7FD };
static const ShopPattern SHOP_BUILD = { "40574883EC5048C7442420FEFFFFFF48895C24604889742470418BD8488BF2488BF94885D27542B979330000", 0x2FE6860 };
static const ShopPattern SHOP_TAB = { "405556574883EC6048C7442420FEFFFFFF48899C2490000000488B05????????4833C448894424508BFA488BE9488B8188050000", 0x2FEE560 };
static const ShopPattern SHOP_NPC_FIND = { "4057B880310000E8????????482BE048C7442428FEFFFFFF48899C24983100004889AC24A03100004889B424A8310000", 0x3F56D60 };
static const ShopPattern SHOP_READ8 = { "488B15????????0FB60248FFC28801B901000000488915????????E9", 0x5097F00 };
static const ShopPattern SHOP_NUMBER = { "40534883EC208B01488BD9448BC8440FB7D0488B05????????49C1E9104E8B4CC838478B9C911C210000410FB7C3448BC841C1E110440BC844330A418BC1458908C1E810664103C1664133C341C1EB1066443BD8", 0x508F350 };
static const uint8_t NOTICE_HEAD[15] = { 0x40,0x55,0x48,0x8D,0xAC,0x24,0x00,0xE7,0xFF,0xFF,0xB8,0x00,0x1A,0x00,0x00 };
static const uint8_t TABLE_HEAD[13] = { 0x48,0x83,0xEC,0x38,0x48,0xC7,0x44,0x24,0x20,0xFE,0xFF,0xFF,0xFF };
static const char TABLE_USER[] = "40534883EC20488BD9E8????????488BCBE8????????488BCB4883C4205BE9";
static const uint32_t TABLE_HINT = 0x3A63B50;

static int shop_parse(const char* hex, uint8_t* bytes, uint8_t* mask) {
    int n = 0, half = 0;
    for (; *hex; ++hex) {
        if (*hex == ' ') continue;
        int v = *hex >= '0' && *hex <= '9' ? *hex - '0' : *hex >= 'A' && *hex <= 'F' ? *hex - 'A' + 10 : 0;
        if (!half) { bytes[n] = (uint8_t)(v << 4); mask[n] = *hex == '?' ? 0 : 0xFF; half = 1; }
        else { bytes[n++] |= (uint8_t)v; half = 0; }
    }
    return n;
}
static bool shop_match(const uint8_t* p, const uint8_t* bytes, const uint8_t* mask, int n) {
    __try { for (int i = 0; i < n; ++i) if ((p[i] ^ bytes[i]) & mask[i]) return false; return true; } __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
}
// 从 from 往后找下一处命中，没有返回空。
static uint8_t* shop_scan(uint8_t* from, const uint8_t* bytes, const uint8_t* mask, int n) {
    MEMORY_BASIC_INFORMATION m;
    for (uint8_t* p = from; p < (uint8_t*)(uintptr_t)g_image_end && VirtualQuery(p, &m, sizeof(m)); p = (uint8_t*)m.BaseAddress + m.RegionSize) {
        const DWORD readable = PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY;
        if (m.State != MEM_COMMIT || !(m.Protect & readable) || (m.Protect & PAGE_GUARD)) continue;
        uint8_t* end = (uint8_t*)m.BaseAddress + m.RegionSize;
        __try {
            for (uint8_t* q = p; q + n <= end; ++q) {
                q = (uint8_t*)memchr(q, bytes[0], end - q - n + 1);
                if (!q) break;
                int i = 1; while (i < n && !((q[i] ^ bytes[i]) & mask[i])) ++i;
                if (i == n) return q;
            }
        } __except (EXCEPTION_EXECUTE_HANDLER) { return nullptr; }
    }
    return nullptr;
}
static uint8_t* shop_unique(const ShopPattern& s, const char* what) {
    uint8_t bytes[96], mask[96]; int n = shop_parse(s.hex, bytes, mask);
    uint8_t* hit = g_base + s.hint;
    if (shop_match(hit, bytes, mask, n)) return hit;
    hit = shop_scan(g_base + 0x1000, bytes, mask, n);
    if (hit && !shop_scan(hit + 1, bytes, mask, n)) return hit;
    log_line("shop window disabled: %s %s", what, hit ? "is ambiguous" : "not found");
    return nullptr;
}
static uint8_t* shop_call(uint8_t* at) { // E8/E9 rel32 的目标
    __try {
        if (*at != 0xE8 && *at != 0xE9) return nullptr;
        uint8_t* to = at + 5 + *(int32_t*)(at + 1);
        return to > g_base && to < (uint8_t*)(uintptr_t)g_image_end ? to : nullptr;
    } __except (EXCEPTION_EXECUTE_HANDLER) { return nullptr; }
}
static uint8_t* shop_rip(uint8_t* at, int prefix) { return at + prefix + 4 + *(int32_t*)(at + prefix); }

// 收包登记表是一条链表，找到 488 那一项；处理函数的开头必须对得上。
static void** shop_notice(uint8_t* getter) {
    __try {
        if (memcmp(getter, TABLE_HEAD, sizeof(TABLE_HEAD)) || getter[0x30] != 0x48 || getter[0x31] != 0x8B || getter[0x32] != 0x05) return nullptr;
        uint8_t* table = *(uint8_t**)shop_rip(getter + 0x30, 3);
        if (!table) return nullptr;
        uint8_t* head = *(uint8_t**)(table + 16);
        int n = 0;
        for (uint8_t* node = *(uint8_t**)head; node != head && n < 5000; node = *(uint8_t**)node, ++n)
            if (*(uint32_t*)(node + 16) == NOTICE_OPCODE) {
                void** value = *(void***)(node + 24);
                return !memcmp(*value, NOTICE_HEAD, sizeof(NOTICE_HEAD)) ? value : nullptr;
            }
    } __except (EXCEPTION_EXECUTE_HANDLER) {}
    return nullptr;
}
static bool shop_locate(void) {
    if (g_shop.state) return g_shop.state > 0;
    if (!link_locate()) return false;
    g_shop.state = -1;
    uint8_t *grid, *window, *use, *read;
    if (!(grid = shop_unique(SHOP_GRID, "grid")) || !(window = shop_unique(SHOP_WINDOW, "window")) || !(g_shop.confirm = shop_unique(SHOP_CONFIRM, "confirm"))
        || !(g_shop.sender = shop_unique(SHOP_SENDER, "sender")) || !(use = shop_unique(SHOP_USE, "item use"))
        || !(read = shop_unique(SHOP_READ8, "reader"))) return false;
    uint8_t* create = shop_unique(SHOP_CREATE, "create"), *build = shop_unique(SHOP_BUILD, "build"), *tab = shop_unique(SHOP_TAB, "tab"), *npc = shop_unique(SHOP_NPC_FIND, "npc"), *number = shop_unique(SHOP_NUMBER, "number");
    if (!create || !build || !tab || !npc || !number) return false;
    g_shop.keys = (uint8_t**)shop_rip(number + 0x12, 3);
    g_shop.grid = grid;
    *(uint8_t**)&g_shop.fill = shop_call(grid + 0x57); *(uint8_t**)&g_shop.push = shop_call(grid + 0x12A);
    *(uint8_t**)&g_shop.open = shop_call(window + 0x249); *(uint8_t**)&g_shop.find = shop_call(g_shop.confirm + 0xD3);
    *(uint8_t**)&g_shop.close = shop_call(window + 0x44); *(uint8_t**)&g_shop.is_open = shop_call(window + 0x219);
    *(uint8_t**)&g_shop.desc = shop_call(use + 0x0A); *(uint8_t**)&g_shop.desc_free = shop_call(use + 0x49);
    *(uint8_t**)&g_shop.create = create; *(uint8_t**)&g_shop.npc_find = npc;
    g_shop.build = build;
    uint8_t* options = shop_call(build + 0x190);
    *(uint8_t**)&g_shop.changed = shop_call(build + 0xC3); *(uint8_t**)&g_shop.options = options; g_shop.tabs = shop_call(build + 0x198);
    *(uint8_t**)&g_shop.draw = g_shop.grid_draw = shop_call(build + 0x1A0); *(uint8_t**)&g_shop.tidy = shop_call(build + 0x1B8);
    *(uint8_t**)&g_shop.tab_select = shop_call(tab + 0x81);
    if (!g_shop.changed || !options || !g_shop.tabs || !g_shop.draw || !g_shop.tidy || !g_shop.tab_select) { log_line("shop window disabled: tab calls not found"); return false; }
    uint8_t* names = shop_call(g_shop.tabs + 0x5B1);
    *(uint8_t**)&g_shop.tab_count = shop_call(g_shop.tabs + 0x510); *(uint8_t**)&g_shop.tab_names = names;
    *(uint8_t**)&g_shop.text = shop_call(g_shop.tabs + 0xDDA); *(uint8_t**)&g_shop.text_free = shop_call(g_shop.tabs + 0xF9F);
    *(uint8_t**)&g_shop.option = shop_call(options + 0x269);
    if (!names || !g_shop.tab_count || !g_shop.text || !g_shop.text_free || !g_shop.option) { log_line("shop window disabled: tab functions not found"); return false; }
    *(uint8_t**)&g_shop.text_push = shop_call(names + 0x242);
    // 同一个函数从不同地方引用必须得到同一个地址。
    bool same = g_shop.fill && g_shop.push && g_shop.open && g_shop.find && g_shop.close && g_shop.is_open && g_shop.desc && g_shop.desc_free
        && shop_call(use + 0x1C) == create && shop_call(g_shop.grid_draw + 0xA1A) == grid && g_shop.text_push
        && shop_call(options + 0x3E5) == (uint8_t*)g_shop.option && shop_call(g_shop.tabs + 0xCA5) == (uint8_t*)g_shop.text_free
        && shop_call(g_shop.confirm + 0x6A9) == (uint8_t*)g_shop.is_open && shop_call(grid + 0x262) == (uint8_t*)g_shop.push
        && window[0x3D] == 0x48 && window[0x3E] == 0x8B && window[0x3F] == 0x0D && g_shop.confirm[0xCA] == 0xBA;
    if (!same) { log_line("shop window disabled: cross check failed"); return false; }
    g_shop.window = *(uint32_t*)(g_shop.confirm + 0xCB);
    g_shop.ui = (void**)shop_rip(window + 0x3D, 3);
    g_shop.cursor = (uint8_t**)shop_rip(read, 3);
    if (g_shop.window < 100 || g_shop.window > 1000) { log_line("shop window disabled: window id %u", g_shop.window); return false; }
    if (!(g_shop.notice = shop_notice(g_base + TABLE_HINT))) {
        uint8_t bytes[64], mask[64]; int n = shop_parse(TABLE_USER, bytes, mask);
        for (uint8_t* p = g_base + 0x1000; !g_shop.notice && (p = shop_scan(p, bytes, mask, n)); ++p) g_shop.notice = shop_notice(p - 0x90);
    }
    if (!g_shop.notice) { log_line("shop window disabled: notice handler not found"); return false; }
    g_shop.state = 1;
    log_line("shop window ready: id=%u grid=+0x%llX open=+0x%llX create=+0x%llX", g_shop.window, (unsigned long long)(grid - g_base),
        (unsigned long long)((uint8_t*)g_shop.open - g_base), (unsigned long long)(create - g_base));
    return true;
}

// ---- 货架内容 ----
static bool shop_active(void) { return g_shop.state == 2 && g_shop.shown == SHOP_FILE && g_shop.is_open(*g_shop.ui, g_shop.window); }
static uint8_t* shop_create(uint32_t id) {
    __try {
        alignas(16) uint8_t desc[0x800] = {};
        void* d = g_shop.desc(desc, 1);
        uint8_t* object = g_shop.create(id, d, 0, 0);
        g_shop.desc_free(desc);
        return object;
    } __except (EXCEPTION_EXECUTE_HANDLER) { return nullptr; }
}
// 重量是混淆存的：对象里放“表项编号 + 密文”，密钥和校验在表里，每个对象各用一项。
static uint32_t* shop_weight_key(uint8_t* info) {
    uint32_t at = *(uint32_t*)(info + 0xEC);
    return *(uint32_t**)(*g_shop.keys + (at >> 16) * 8 + 0x38) + (at & 0xFFFF) + 0x211C / 4;
}
static bool shop_gear(const uint8_t* object) { return *(const uint32_t*)(object + 8) == 2; }
static ShopItem* shop_item(uint32_t id) {
    for (ShopItem* item : g_shop_items) if (item->id == id && !item->used) { item->used = true; return item; }
    uint8_t* object = shop_create(id);
    if (!object) return nullptr;
    ShopItem* item = new ShopItem{};
    item->id = id; item->object = object; item->own_name = *(wchar_t**)(object + 0x38); item->used = true;
    item->weight = *(uint32_t*)(object + 0x10 + 0xF0); item->weight_key = *shop_weight_key(object + 0x10);
    if (shop_gear(object)) item->level = *(uint32_t*)(object + 0x948 + 0x5AC);
    g_shop_items.push_back(item);
    return item;
}
static void shop_dress(ShopRow& row) { // 物品资料从对象 +0x10 开始
    ShopItem* item = row.goods; uint8_t* info = item->object + 0x10;
    *(uint32_t*)(info + 0x9C) = row.gold;
    for (int other : { 0xA0, 0xA8, 0xB0, 0x39C, 0x3A4, 0x3A8 }) *(uint32_t*)(info + other) = 0; // 其它货币
    *(int32_t*)(info + 0x124) = -1; *(uint32_t*)(info + 0x128) = 0;                              // 决斗段位限制
    // 回收和管理格里的物品不会进背包，原版的负重和等级限制不该拦。密文和密钥都是 0 就是重量 0。
    bool shown = row.manage || row.key >> 31;
    *(uint32_t*)(info + 0xF0) = shown ? 0 : item->weight; *shop_weight_key(info) = shown ? 0 : item->weight_key;
    if (shop_gear(item->object)) *(uint32_t*)(item->object + 0x948 + 0x5AC) = shown ? 0 : item->level;
    item->cost = { row.material, row.material_count };
    ShopVec* material = (ShopVec*)(info + 0x348); // 只读的一小段，指到我们自己的内存
    material->begin = (void**)&item->cost; material->end = material->cap = (void**)(&item->cost + (row.material_count ? 1 : 0));
    ShopVec* choice = (ShopVec*)(info + 0x368); choice->end = choice->begin; // 另一种付款方式
    wcscpy_s(item->name, row.name);
    *(const wchar_t**)(item->object + 0x38) = row.name[0] ? item->name : item->own_name;
}
static bool shop_read(const std::vector<uint8_t>& body, std::vector<ShopRow>& rows, wchar_t (&title)[8], std::vector<std::wstring>& tabs, std::vector<std::wstring>& jobs) {
    size_t at = 0; bool good = true;
    auto num = [&](int size) { uint32_t v = 0; if (at + size > body.size()) { good = false; return v; } memcpy(&v, body.data() + at, size); at += size; return v; };
    auto text = [&](wchar_t* to, uint32_t room) { uint32_t n = num(1); for (uint32_t i = 0; good && i < n; ++i) { wchar_t c = (wchar_t)num(2); if (i < room) to[i] = c; } };
    text(title, 7);
    uint32_t count = num(2);
    for (uint32_t i = 0; good && i < count; ++i) {
        ShopRow row{};
        row.manage = (uint8_t)num(1); row.key = num(4); row.version = num(4); row.item = num(4); row.gold = num(4); row.material = num(4); row.material_count = num(4);
        text(row.name, 63);
        rows.push_back(row);
    }
    for (auto* names : { &tabs, &jobs }) for (uint32_t n = num(1); good && n; --n) { wchar_t name[16] = {}; text(name, 15); names->push_back(name); }
    for (ShopRow& row : rows) { row.tag = (uint8_t)num(1); row.jobs = (uint16_t)num(2); }
    return good;
}
// ---- 标签和职业下拉 ----
static const int SHOP_WIN_DATA = 0x3A0, SHOP_WIN_FILE = 0x3B4, SHOP_WIN_JOBS = 0x4F0;
static bool __fastcall shop_changed(void* window, void* shop) {
    if (!g_shop_rebuild) return g_shop.changed(window, shop);
    g_shop_rebuild = false;
    g_shop.tab_select(*(void**)((uint8_t*)window + SHOP_WIN_DATA), SHOP_FILE, 0);
    return true;
}
static int __fastcall shop_tab_count(void* data, uint32_t file) { return file == SHOP_FILE ? 1 + (int)g_shop_tabs.size() : g_shop.tab_count(data, file); }
static int64_t __fastcall shop_tab_names(void* data, uint32_t file, ShopVec* out) {
    int64_t r = g_shop.tab_names(data, file, out); // 第一个标签“商店”是原版的
    if (file == SHOP_FILE) for (const std::wstring& name : g_shop_tabs) {
        void* text = nullptr;
        g_shop.text(&text, name.c_str());
        if (out->end == out->cap) { g_shop.text_push(out, out->end, &text); g_shop.text_free(&text); } else *out->end++ = text;
    }
    return r;
}
static void __fastcall shop_options(void* window) {
    g_shop.options(window); // “全部”是原版填的，值是 -10
    uint8_t* w = (uint8_t*)window;
    if (*(uint32_t*)(w + SHOP_WIN_FILE) != SHOP_FILE) return;
    for (size_t job = 0; job < g_shop_jobs.size(); ++job)
        g_shop.option(*(void**)(w + SHOP_WIN_JOBS), g_shop_jobs[job].c_str(), (int64_t)job, -1, 0, -13011309, -10764844, -10764844, -9868951, 0, 0, 1);
}
// 窗口标题来自 NPC 名字，改成商店名。标题最多 7 个字，正好放进字符串自带的位置。
static void shop_title(const wchar_t* title) {
    uint8_t* npc = g_shop.npc_find(SHOP_NPC);
    if (!npc || *(uint32_t*)npc != SHOP_NPC) return;
    wchar_t* name = (wchar_t*)(npc + 16); size_t n = wcslen(title);
    memset(name, 0, 16); memcpy(name, title, n * 2);
    *(uint64_t*)(npc + 32) = n; *(uint64_t*)(npc + 40) = 7;
}
static LONG shop_show(bool open) {
    __try {
        if (!open) { // 只换内容；玩家已经关掉就不再弹出来
            if (shop_active()) { void* window = g_shop.find(*g_shop.ui, g_shop.window); g_shop.draw(window); g_shop.tidy(window); }
            return 1;
        }
        if (g_shop.is_open(*g_shop.ui, g_shop.window)) g_shop.close(*g_shop.ui, g_shop.window, -1); // 正开着别的商店，或者在商店和回收之间切换，重开才会换标题
        static uint32_t arg[2];
        arg[0] = SHOP_FILE; arg[1] = 2;
        g_shop_rebuild = true; // 标签和职业可能刚被 GM 改过
        g_shop.open(*g_shop.ui, g_shop.window, arg, 0);
        return 1;
    } __except (EXCEPTION_EXECUTE_HANDLER) { return 3; }
}
static void shop_apply(const std::vector<uint8_t>& body) {
    std::vector<ShopRow> rows; wchar_t title[8] = {}; std::vector<std::wstring> tabs, jobs;
    if (!shop_read(body, rows, title, tabs, jobs)) { log_line("shop shelf malformed (%u bytes)", (unsigned)body.size()); InterlockedExchange(&g_shop_result, 3); return; }
    for (ShopItem* item : g_shop_items) item->used = false;
    std::vector<ShopRow> ready;
    for (ShopRow& row : rows) {
        row.goods = shop_item(row.item);
        if (!row.goods) { log_line("shop item %u is not in this client; hidden", row.item); continue; }
        shop_dress(row); ready.push_back(row);
    }
    g_shop_rows.swap(ready);
    bool open = g_shop_opening || (shop_active() && (tabs != g_shop_tabs || jobs != g_shop_jobs)); g_shop_opening = false;
    g_shop_tabs.swap(tabs); g_shop_jobs.swap(jobs);
    if (open) shop_title(title);
    LONG r = shop_show(open);
    log_line("shop shelf rows=%u tabs=%u jobs=%u open=%d result=%ld", (unsigned)g_shop_rows.size(), (unsigned)g_shop_tabs.size(), (unsigned)g_shop_jobs.size(), (int)open, r);
    if (r == 3) g_shop.state = -1;
    InterlockedExchange(&g_shop_result, r);
}

// ---- 接管点 ----
// tab 从 0 开始，0 是“商店”，显示全部；job 小于 0 是下拉里的“全部”。
static int64_t __fastcall shop_fill(void* shop, uint32_t file, int tab, ShopVec* out, int job) {
    g_shop.shown = file;
    if (file != SHOP_FILE || g_shop.state != 2) return g_shop.fill(shop, file, tab, out, job);
    out->end = out->begin;
    for (ShopRow& row : g_shop_rows) {
        if ((tab > 0 && row.tag != tab) || (job >= 0 && !(row.jobs >> job & 1))) continue;
        void* object = row.goods->object;
        if (out->end == out->cap) g_shop.push(out, out->end, &object); else *out->end++ = object;
    }
    return 0;
}
#pragma comment(lib, "advapi32.lib")
extern "C" BOOLEAN NTAPI SystemFunction036(PVOID, ULONG); // RtlGenRandom
static LONG shop_send(const ShopRow& row, uint32_t times) {
    uint32_t id[4];
    if (!row.manage && !SystemFunction036(id, sizeof(id))) return 3; // 没有唯一编号就不兑换
    __try {
        void* m = g_link.manager();
        if (!m || g_link.begin(m, LINK_OPCODE) != 1) return 2;
        g_link.u32(m, row.manage ? SHOP_PICK : SHOP_BUY);
        g_link.u32(m, row.key); g_link.u32(m, row.version); g_link.u32(m, times);
        if (!row.manage) for (uint32_t part : id) g_link.u32(m, part);
        g_link.send();
        return 1;
    } __except (EXCEPTION_EXECUTE_HANDLER) { return 3; }
}
static void shop_buy(const ShopRow& row, uint32_t times) {
    LONG r = shop_send(row, times ? times : 1);
    log_line("shop buy key=%u version=%u times=%u manage=%d result=%ld", row.key, row.version, times, row.manage, r);
}
// 确认框点了“确定”：里面是“商品对象 + 数量”，正好能分清是哪一格。
static int64_t __fastcall shop_confirm(void** cart) {
    struct Entry { void* object; uint32_t count, pad; } *first = (Entry*)cart[1], *last = (Entry*)cart[2];
    if (g_shop.state == 2 && first && first < last)
        for (const ShopRow& row : g_shop_rows) if (row.goods->object == first->object) {
            // 不能叠加的物品没有数量框，原版也固定按 1 件算。
            void** type = *(void***)first->object;
            bool stack = ((uint8_t (__fastcall*)(void*, int))type[13])(first->object, 1) != 0;
            ShopRow copy = row; shop_buy(copy, stack ? first->count : 1); return 0;
        }
    return g_shop.confirm_original(cart);
}
// 不经过确认框的直接购买只带物品编号，同一物品有几个价格时认不出是哪一格，不发。
static void __fastcall shop_sender(uint32_t item, uint32_t count) {
    if (shop_active()) {
        const ShopRow* hit = nullptr; int n = 0;
        for (const ShopRow& row : g_shop_rows) if (row.item == item) { hit = &row; ++n; }
        if (n == 1) { ShopRow copy = *hit; shop_buy(copy, 1); return; }
        if (n) { show_tip(L"这件商品有几种价格，请点“购买”按钮再确认。", true); return; }
    }
    g_shop.sender_original(item, count);
}
// 服务端借 488 送货架，类型是原版不认识的 0xE1。只抄下来，换到主线程再显示。
static bool shop_take(void) {
    std::vector<uint8_t> body;
    const uint8_t* p = *g_shop.cursor;
    if (!p || p[0] != SHELF_MODE || memcmp(p + 1, &SHOP_SHELF, 4)) return false;
    uint32_t size; memcpy(&size, p + 5, 4);
    if (size > 0x20000) return false;
    body.assign(p + 9, p + 9 + size);
    AcquireSRWLockExclusive(&g_shelf_lock); g_shelf_body.swap(body); g_shelf_new = true; ReleaseSRWLockExclusive(&g_shelf_lock);
    return true;
}
static void request_game_tick(void);
static int64_t __fastcall shop_notice_hook(void* a, void* b, void* c, void* d) {
    if (shop_take()) { request_game_tick(); return 0; }
    return g_shop.notice_original(a, b, c, d);
}

static bool shop_write(uint8_t* site, const uint8_t* bytes, int n) {
    DWORD old = 0, ignored = 0;
    if (!VirtualProtect(site, n, PAGE_EXECUTE_READWRITE, &old)) return false;
    memcpy(site, bytes, n);
    FlushInstructionCache(GetCurrentProcess(), site, n);
    VirtualProtect(site, n, old, &ignored);
    return true;
}
// 这几个函数都只在游戏主线程运行，安装也在主线程，不会改到正在执行的指令。
static bool shop_attach(void) {
    if (g_shop.state != 1) return g_shop.state == 2;
    if (GetCurrentThreadId() != g_game_thread) return false;
    g_shop.state = -1;
    uint8_t* page = dmg_alloc_near(g_shop.grid), *confirm_page = dmg_alloc_near(g_shop.confirm);
    if (!page || !confirm_page) { log_line("shop window disabled: no near page"); return false; }
    dmg_write_abs_jmp(page, (void*)&shop_fill);
    void* const tab_hooks[] = { (void*)&shop_changed, (void*)&shop_options, (void*)&shop_tab_count, (void*)&shop_tab_names };
    uint8_t* const tab_sites[] = { g_shop.build + 0xC3, g_shop.build + 0x190, g_shop.tabs + 0x510, g_shop.tabs + 0x5B1 };
    for (int i = 0; i < 4; ++i) dmg_write_abs_jmp(page + 0x20 * (i + 1), tab_hooks[i]);
    dmg_write_abs_jmp(confirm_page, (void*)&shop_confirm); dmg_write_abs_jmp(confirm_page + 0x20, (void*)&shop_sender);
    const int confirm_head = 7, sender_head = 5; // mov rax,rsp; mov [rax+18h],rbx / mov [rsp+18h],rbx
    memcpy(confirm_page + 0x40, g_shop.confirm, confirm_head); dmg_write_abs_jmp(confirm_page + 0x40 + confirm_head, g_shop.confirm + confirm_head);
    memcpy(confirm_page + 0x80, g_shop.sender, sender_head); dmg_write_abs_jmp(confirm_page + 0x80 + sender_head, g_shop.sender + sender_head);
    *(uint8_t**)&g_shop.confirm_original = confirm_page + 0x40; *(uint8_t**)&g_shop.sender_original = confirm_page + 0x80;
    DWORD old = 0;
    if (!VirtualProtect(page, 0x1000, PAGE_EXECUTE_READ, &old) || !VirtualProtect(confirm_page, 0x1000, PAGE_EXECUTE_READ, &old)) return false;
    auto rel = [](uint8_t* from, uint8_t* to, uint8_t* out) { int64_t d = to - (from + 5); int32_t v = (int32_t)d; memcpy(out, &v, 4); return d == v; };
    uint8_t grid[4], confirm[7] = { 0xE9, 0, 0, 0, 0, 0x90, 0x90 }, sender[5] = { 0xE9 };
    if (!rel(g_shop.grid + 0x57, page, grid) || !rel(g_shop.confirm, confirm_page, confirm + 1) || !rel(g_shop.sender, confirm_page + 0x20, sender + 1)) return false;
    uint8_t tab_calls[4][4];
    for (int i = 0; i < 4; ++i) if (!rel(tab_sites[i], page + 0x20 * (i + 1), tab_calls[i])) return false;
    // 先拦购买，再换货架：任何一步失败都不会用原版价格买到东西。
    if (!shop_write(g_shop.sender, sender, 5) || !shop_write(g_shop.confirm, confirm, 7) || !shop_write(g_shop.grid + 0x58, grid, 4)
        || !shop_write(tab_sites[0] + 1, tab_calls[0], 4) || !shop_write(tab_sites[1] + 1, tab_calls[1], 4) || !shop_write(tab_sites[2] + 1, tab_calls[2], 4) || !shop_write(tab_sites[3] + 1, tab_calls[3], 4)) { log_line("shop window disabled: patch failed err=%lu", GetLastError()); return false; }
    g_shop.notice_original = (decltype(g_shop.notice_original))*g_shop.notice;
    *g_shop.notice = (void*)&shop_notice_hook;
    g_shop.state = 2;
    log_line("shop window attached");
    return true;
}
static LONG shop_request(LONG page) { // 1 商店 2 回收
    __try {
        void* m = g_link.manager();
        if (!m || g_link.begin(m, LINK_OPCODE) != 1) return 2;
        g_link.u32(m, SHOP_OPEN); g_link.u32(m, (uint32_t)page - 1);
        g_link.send();
        return 1;
    } __except (EXCEPTION_EXECUTE_HANDLER) { return 3; }
}
static void shop_game_tick(void) {
    if (g_shop.state <= 0 || GetCurrentThreadId() != g_game_thread) return;
    if (LONG page = InterlockedExchange(&g_shop_req, 0)) {
        LONG r = shop_attach() ? shop_request(page) : 3;
        if (r == 1) g_shop_opening = true; else InterlockedExchange(&g_shop_result, r);
        log_line("shop open request result=%ld", r);
    }
    std::vector<uint8_t> body; bool ready;
    AcquireSRWLockExclusive(&g_shelf_lock); ready = g_shelf_new; g_shelf_new = false; body.swap(g_shelf_body); ReleaseSRWLockExclusive(&g_shelf_lock);
    if (ready) shop_apply(body);
}
