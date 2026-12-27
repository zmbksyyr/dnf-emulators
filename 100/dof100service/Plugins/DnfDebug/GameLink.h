#pragma once
// 借客户端自己的发包函数，通过游戏连接给服务端发包（加密、序号、校验都由客户端完成）。
// 地址不写死：按函数特征现场查找，再用函数之间的固定距离互相核对，有一项不符就停用。
// 只能在游戏主线程调用：客户端用同一个缓冲区拼包，别的线程插进来会弄坏正在拼的包。

static const uint16_t LINK_OPCODE = 0x7F44;      // 与服务端 LocalSelfLoopPackets 一致
static struct {
    int state;                                   // 0 未查找 1 可用 -1 停用
    void* (__fastcall *manager)(void);
    int64_t (__fastcall *begin)(void*, uint32_t opcode);
    int64_t (__fastcall *u32)(void*, uint32_t value);
    int64_t (__fastcall *send)(void);
} g_link;

static const uint8_t LINK_BYTES[16] = { 0x80,0x79,0x10,0x00,0x75,0x06,0xB8,0x54,0x00,0x00,0x80,0xC3,0x48,0x85,0xD2,0x75 };
static const uint8_t LINK_U32[16] = { 0x89,0x54,0x24,0x10,0x48,0x83,0xEC,0x28,0x80,0x79,0x10,0x00,0x75,0x0A,0xB8,0x54 };
static const uint8_t LINK_SEND[16] = { 0x40,0x55,0x41,0x54,0x41,0x55,0x41,0x56,0x41,0x57,0x48,0x8D,0xAC,0x24,0x10,0x00 };
static const uint8_t LINK_BEGIN[16] = { 0x48,0x8B,0xC4,0x56,0x57,0x41,0x56,0x48,0x83,0xEC,0x60,0x48,0xC7,0x40,0xB8,0xFE };

// 在 [from, to) 的可执行内存里找特征，返回个数（到 2 为止），at 是第一个。
static int link_find(uint8_t* from, uint8_t* to, const uint8_t* sig, uint8_t** at) {
    int n = 0;
    MEMORY_BASIC_INFORMATION m;
    for (uint8_t* p = from; p < to && VirtualQuery(p, &m, sizeof(m));) {
        uint8_t* end = (uint8_t*)m.BaseAddress + m.RegionSize; if (end > to) end = to;
        const DWORD readable = PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY;
        if (m.State == MEM_COMMIT && (m.Protect & readable) && !(m.Protect & PAGE_GUARD)) {
            __try {
                for (uint8_t* q = p; q + 16 <= end; ++q) {
                    q = (uint8_t*)memchr(q, sig[0], end - q - 15);
                    if (!q) break;
                    if (!memcmp(q, sig, 16)) { if (!n) *at = q; if (++n == 2) return n; }
                }
            } __except (EXCEPTION_EXECUTE_HANDLER) { return 0; }
        }
        p = end;
    }
    return n;
}
static bool link_match(const uint8_t* p, const uint8_t* sig) {
    __try { return !memcmp(p, sig, 16); } __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
}
static bool link_manager_ok(const uint8_t* p) { // mov rax,[rip+x]; ret
    __try { return p[0] == 0x48 && p[1] == 0x8B && p[2] == 0x05 && p[7] == 0xC3; } __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
}
static bool link_locate(void) {
    if (g_link.state) return g_link.state > 0;
    uint8_t *bytes = nullptr, *begin = nullptr;
    int n = link_find(g_base + 0x1000, (uint8_t*)(uintptr_t)g_image_end, LINK_BYTES, &bytes), b = 0;
    bool near_ok = n == 1 && link_match(bytes + 0x110, LINK_U32) && link_match(bytes - 0x9B0, LINK_SEND);
    if (near_ok) b = link_find(bytes - 0x4000, bytes - 0x9B0, LINK_BEGIN, &begin);
    if (!near_ok || b != 1 || !link_manager_ok(begin - 0xD0)) {
        log_line("game link disabled: signature mismatch (anchor=%d near=%d begin=%d)", n, (int)near_ok, b);
        g_link.state = -1; return false;
    }
    g_link.manager = (decltype(g_link.manager))(begin - 0xD0);
    g_link.begin = (decltype(g_link.begin))begin;
    g_link.u32 = (decltype(g_link.u32))(bytes + 0x110);
    g_link.send = (decltype(g_link.send))(bytes - 0x9B0);
    g_link.state = 1;
    log_line("game link ready: manager=+0x%llX begin=+0x%llX u32=+0x%llX send=+0x%llX", (unsigned long long)(begin - 0xD0 - g_base),
        (unsigned long long)(begin - g_base), (unsigned long long)(bytes + 0x110 - g_base), (unsigned long long)(bytes - 0x9B0 - g_base));
    return true;
}
