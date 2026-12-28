/* DSTR 1179 only. Retain the game's formatter, buffer limits and item text.
 * x64 call-site evidence and expected bytes: README.md.
 * Loaded by client-host during startup; never inject into a running game.
 */
#define WIN32_LEAN_AND_MEAN
#define _CRT_SECURE_NO_WARNINGS
#include <windows.h>
#include <stdint.h>
#include <stdlib.h>
#include <stdio.h>
#include <stdarg.h>
#include <string.h>
#include <wchar.h>
#include <intrin.h>

#define DSTR_ITEM_OBTAINED 1179

typedef const wchar_t *(__cdecl *DstrLookup)(int);
typedef void *(__cdecl *ObjectFormat)(void *, const wchar_t *, ...);
typedef long (__cdecl *BufferFormat)(wchar_t *, size_t, const wchar_t *, ...);
static DstrLookup dstr_lookup;
static ObjectFormat object_format;
static BufferFormat buffer_format;
static const wchar_t format[] = L"\x83b7\x5f97[%s]%d\x4e2a";   /* 获得[%s]%d个 */
static HMODULE self;
static unsigned char *exe_base;
static FILE *log_file;
static wchar_t directory[MAX_PATH];
static volatile LONG started, hits, site_mask;

static void log_line(const char *fmt, ...) {
    va_list ap;
    if (!log_file) return;
    va_start(ap, fmt);
    vfprintf(log_file, fmt, ap);
    va_end(ap);
    fputc('\n', log_file);
    fflush(log_file);
}

typedef struct {
    DWORD rva;
    unsigned length, call_offset, object, guarded;
    unsigned char expected[64];
} Site;

#define RVA_LOOKUP 0x723C170
#define RVA_OBJECT 0x6E8CF20
#define RVA_BUFFER 0x14A9F0

static const unsigned char object_head[] = {0x4c,0x8b,0xdc,0x49,0x89,0x53,0x10,0x4d,0x89,0x43,0x18,0x4d,0x89,0x4b,0x20};
static const unsigned char buffer_head[] = {0x4c,0x89,0x44,0x24,0x18,0x4c,0x89,0x4c,0x24,0x20,0x53,0x55,0x56,0x48,0x83,0xec,0x40,0x48,0xd1,0xea};
static const unsigned char lookup_head[] = {0x48,0x8b,0xc4,0x57,0x48,0x81,0xec,0x70,0x02,0x00,0x00};

static const Site sites[] = {
    {0x1AF4510,29,24,1,0,{0xb9,0x9b,0x04,0,0,0xe8,0x56,0x7c,0x74,0x05,0x4c,0x8b,0xcb,0x44,0x8b,0xc6,0x48,0x8b,0xd0,0x48,0x8d,0x4c,0x24,0x48,0xe8,0xf3,0x89,0x39,0x05}},
    {0x1AF45B5,29,24,1,0,{0xb9,0x9b,0x04,0,0,0xe8,0xb1,0x7b,0x74,0x05,0x4c,0x8b,0xcb,0x44,0x8b,0xc6,0x48,0x8b,0xd0,0x48,0x8d,0x4c,0x24,0x48,0xe8,0x4e,0x89,0x39,0x05}},
    {0x527484C,38,33,0,0,{0xb9,0x9b,0x04,0,0,0xe8,0x1a,0x79,0xfc,0x01,0x4c,0x89,0x64,0x24,0x20,0x44,0x8b,0xce,0x4c,0x8b,0xc0,0xba,0,0x01,0,0,0x48,0x8d,0x8d,0x80,0x04,0,0,0xe8,0x7e,0x61,0xed,0xfa}},
    {0x528CAAA,38,33,0,0,{0xb9,0x9b,0x04,0,0,0xe8,0xbc,0xf6,0xfa,0x01,0x4c,0x89,0x7c,0x24,0x20,0x44,0x8b,0xce,0x4c,0x8b,0xc0,0xba,0,0x01,0,0,0x48,0x8d,0x8d,0,0x04,0,0,0xe8,0x20,0xdf,0xeb,0xfa}},
    {0x529C149,38,33,0,0,{0xb9,0x9b,0x04,0,0,0xe8,0x1d,0,0xfa,0x01,0x48,0x89,0x7c,0x24,0x20,0x44,0x8b,0xcb,0x4c,0x8b,0xc0,0xba,0,0x01,0,0,0x48,0x8d,0x8d,0,0x01,0,0,0xe8,0x81,0xe8,0xea,0xfa}},
    {0x52E5A47,38,33,0,0,{0xb9,0x9b,0x04,0,0,0xe8,0x1f,0x67,0xf5,0x01,0x4c,0x89,0x7c,0x24,0x20,0x44,0x8b,0xcb,0x4c,0x8b,0xc0,0xba,0,0x01,0,0,0x48,0x8d,0x8d,0x40,0x02,0,0,0xe8,0x83,0x4f,0xe6,0xfa}},
    {0x5A2F16D,45,40,0,0,{0xb9,0x9b,0x04,0,0,0xe8,0xf9,0xcf,0x80,0x01,0x4c,0x8b,0xc0,0x48,0x8d,0x85,0x90,0x02,0,0,0x48,0x89,0x44,0x24,0x20,0x45,0x8b,0xcc,0xba,0,0x01,0,0,0x48,0x8d,0x8d,0x90,0,0,0,0xe8,0x56,0xb8,0x71,0xfa}},
    /* 527A4BC / 6840657 pick 1179 or 101036980 at run time (cmp against 0x9E1E1B),
     * so their wrapper checks which text the site actually resolved. */
    {0x527A4BC,52,47,0,1,{0xb9,0xb4,0xbb,0x05,0x06,0x81,0xfe,0x1b,0x1e,0x9e,0x00,0xb8,0x9b,0x04,0,0,0x0f,0x45,0xc8,0xe8,0x9c,0x1c,0xfc,0x01,0x48,0x89,0x7c,0x24,0x20,0x44,0x8b,0xcb,0x4c,0x8b,0xc0,0xba,0,0x01,0,0,0x48,0x8d,0x8d,0x70,0x01,0,0,0xe8,0x00,0x05,0xed,0xfa}},
    {0x6840657,53,48,0,1,{0xb9,0xb4,0xbb,0x05,0x06,0xb8,0x9b,0x04,0,0,0x81,0xff,0x1b,0x1e,0x9e,0x00,0x0f,0x45,0xc8,0xe8,0x01,0xbb,0x9f,0x00,0x48,0x89,0x5c,0x24,0x20,0x44,0x8b,0x4d,0x8c,0x4c,0x8b,0xc0,0xba,0,0x01,0,0,0x48,0x8d,0x8d,0x70,0x02,0,0,0xe8,0x64,0xa3,0x90,0xf9}}
};

static void status_file(int ready, const char *reason) {
    wchar_t path[MAX_PATH + 80];
    FILE *f;
    if (!directory[0]) return;
    _snwprintf_s(path, _countof(path), _TRUNCATE,
                L"%s\\item-obtain-text.status.json", directory);
    f = _wfopen(path, L"wb");
    if (!f) return;
    fprintf(f, "{\"version\":\"1.0.4\",\"ready\":%s,\"rejectReason\":\"%s\","
               "\"sites\":%u,\"hits\":%ld,\"siteMask\":\"%08lx\"}\n",
            ready ? "true" : "false", reason,
            ready ? (unsigned)_countof(sites) : 0u, hits,
            (unsigned long)InterlockedOr(&site_mask, 0));
    fclose(f);
}

static void hit(void) {
    if (InterlockedCompareExchange(&hits, 1, 0) == 0) {
        log_line("first DSTR 1179 format call: item first, count last");
        status_file(1, "");
    }
}

/* Preserve original ABI: count precedes item on entry, reverse only for the
 * new format passed to the native formatter. Never reinterpret count as a pointer.
 */
static void tag_site(void *return_address);

static void * __cdecl object_hook(void *out, const wchar_t *old, int count,
                                  const wchar_t *item) {
    (void)old;
    tag_site(_ReturnAddress());
    hit();
    return object_format(out, format, item, count);
}

static long __cdecl buffer_hook(wchar_t *out, size_t bytes, const wchar_t *old,
                                int count, const wchar_t *item) {
    (void)old;
    tag_site(_ReturnAddress());
    hit();
    /* Native 0x14A9F0 takes BYTES, not wchar_t count. Forward unchanged. */
    return buffer_format(out, bytes, format, item, count);
}

/* Conditional sites can hand us another string instead of 1179. Reorder only the
 * 1179 text; forward everything else untouched. The lookup runs here, never at
 * install time, so the client keeps its own string-table init order.
 */
static long __cdecl buffer_hook_guarded(wchar_t *out, size_t bytes, const wchar_t *old,
                                        int count, const wchar_t *item) {
    const wchar_t *want = dstr_lookup ? dstr_lookup(DSTR_ITEM_OBTAINED) : NULL;
    tag_site(_ReturnAddress());
    if (want && old == want) {
        hit();
        return buffer_format(out, bytes, format, item, count);
    }
    return buffer_format(out, bytes, old, count, item);
}

/* Which channel called us: the return address is the patched format call + 5. */
static void tag_site(void *return_address) {
    unsigned i;
    for (i = 0; i < _countof(sites); ++i) {
        LONG bit;
        if ((uintptr_t)return_address != (uintptr_t)exe_base + sites[i].rva
                                          + sites[i].call_offset + 5) continue;
        bit = (LONG)(1u << i);
        if (!(InterlockedOr(&site_mask, bit) & bit)) {
            log_line("site %u RVA %08lx hit", i, sites[i].rva);
            status_file(1, "");
        }
        return;
    }
}

static int readable(const void *p, size_t n) {
    MEMORY_BASIC_INFORMATION m;
    if (!VirtualQuery(p, &m, sizeof(m)) || m.State != MEM_COMMIT ||
        (m.Protect & (PAGE_GUARD | PAGE_NOACCESS))) return 0;
    return (uintptr_t)p >= (uintptr_t)m.BaseAddress &&
           n <= m.RegionSize - ((uintptr_t)p - (uintptr_t)m.BaseAddress);
}

static int match(const unsigned char *base, DWORD rva, const void *expect, size_t n) {
    return readable(base + rva, n) && memcmp(base + rva, expect, n) == 0;
}

static void hex_dump(const unsigned char *p, size_t n, char *out, size_t outn) {
    size_t i;
    out[0] = 0;
    for (i = 0; i < n && (i * 3) + 2 < outn; ++i)
        sprintf_s(out + i * 3, 4, "%02x ", p[i]);
}

/* auto-confirm's 免打字 hook detours the same localization lookup, so a pristine
 * prologue is not the only legal live state. Walk rel32/abs-jump hops and accept
 * the chain only where the validated prologue actually sits; an unknown shape at
 * any hop stays a rejection.
 */
/* Observed 2026-11-15: AutoConfirmDelete E3774539... owns the final target.
 * Its hook is a normal function, not another jump to the original prologue.
 * Validate its exact build, entry and saved trampoline/back-edge as a unit.
 * Do not call the bypass trampoline: guarded formatting must use the live lookup.
 */
static int confirm_bridge_ready(const unsigned char *base, const unsigned char *bridge,
                                const unsigned char *module) {
    static const unsigned char hook_head[] = {
        0x48,0x89,0x5c,0x24,0x18,0x48,0x89,0x6c,0x24,0x20,0x56,
        0x48,0x81,0xec,0xa0,0x01,0x00,0x00
    };
    const IMAGE_DOS_HEADER *dos;
    const IMAGE_NT_HEADERS64 *nt;
    const unsigned char *saved, *target, *back;
    int32_t delta;
    if (!module || !readable(module, sizeof(*dos))) return 0;
    dos = (const IMAGE_DOS_HEADER *)module;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE || dos->e_lfanew < 0 || dos->e_lfanew > 0x1000) return 0;
    nt = (const IMAGE_NT_HEADERS64 *)(module + dos->e_lfanew);
    if (!readable(nt, sizeof(*nt)) || nt->Signature != IMAGE_NT_SIGNATURE ||
        nt->FileHeader.Machine != IMAGE_FILE_MACHINE_AMD64 ||
        nt->FileHeader.TimeDateStamp != 0x6AD6A973 ||
        nt->OptionalHeader.SizeOfImage != 0x35000) return 0;
    if ((uintptr_t)bridge < 0x40 || !readable(bridge, 14) ||
        memcmp(bridge, "\xff\x25\0\0\0\0", 6)) return 0;
    memcpy(&target, bridge + 6, sizeof(target));
    if (target != module + 0x16a0 || !readable(target, sizeof(hook_head)) ||
        memcmp(target, hook_head, sizeof(hook_head))) return 0;
    saved = bridge - 0x40;
    if (!readable(saved, sizeof(lookup_head) + 5) ||
        memcmp(saved, lookup_head, sizeof(lookup_head)) || saved[sizeof(lookup_head)] != 0xe9) return 0;
    memcpy(&delta, saved + sizeof(lookup_head) + 1, sizeof(delta));
    back = saved + sizeof(lookup_head) + 5 + delta;
    return back == base + RVA_LOOKUP + sizeof(lookup_head);
}

static int lookup_ready(const unsigned char *base, char *why, size_t whyn) {
    const unsigned char *p = base + RVA_LOOKUP;
    unsigned hop;
    char hex[3 * 16 + 1];
    for (hop = 0; hop < 4; ++hop) {
        if (!readable(p, sizeof(lookup_head))) {
            sprintf_s(why, whyn, "lookup_unreadable_after_%u_hop", hop);
            return 0;
        }
        if (memcmp(p, lookup_head, sizeof(lookup_head)) == 0) {
            if (hop) log_line("lookup reached through %u detour hop(s): %p", hop, p);
            return 1;
        }
        hex_dump(p, 11, hex, sizeof(hex));
        if (confirm_bridge_ready(base, p,
                (const unsigned char *)GetModuleHandleW(L"AutoConfirmDelete.dll"))) {
            log_line("lookup uses validated AutoConfirmDelete build 6ad6a973 bridge");
            return 1;
        }
        if (p[0] == 0xE9 && readable(p, 5)) {
            p = p + 5 + *(const int *)(p + 1);
            continue;
        }
        if (p[0] == 0xFF && p[1] == 0x25 && readable(p, 6)) {
            const unsigned char *slot;
            int32_t displacement;
            memcpy(&displacement, p + 2, sizeof(displacement));
            slot = p + 6 + displacement;
            if (!readable(slot, sizeof(p))) {
                sprintf_s(why, whyn, "lookup_jump_slot_unreadable_at_hop_%u", hop);
                return 0;
            }
            memcpy((void *)&p, slot, sizeof(p));
            continue;
        }
        log_line("lookup head %s", hex);
        sprintf_s(why, whyn, "lookup_shape_unknown_at_hop_%u", hop);
        return 0;
    }
    sprintf_s(why, whyn, "lookup_chain_too_deep");
    return 0;
}

static int preflight(const unsigned char *base, char *why, size_t whyn) {
    unsigned i;
    char hex[3 * 24 + 1];
    why[0] = 0;
    if (!match(base, RVA_OBJECT, object_head, sizeof(object_head))) {
        hex_dump(base + RVA_OBJECT, 15, hex, sizeof(hex));
        log_line("object head %s", hex);
        sprintf_s(why, whyn, "object_formatter_head_differs");
        return 0;
    }
    if (!match(base, RVA_BUFFER, buffer_head, sizeof(buffer_head))) {
        hex_dump(base + RVA_BUFFER, 20, hex, sizeof(hex));
        log_line("buffer head %s", hex);
        sprintf_s(why, whyn, "buffer_formatter_head_differs");
        return 0;
    }
    if (!lookup_ready(base, why, whyn)) return 0;
    for (i = 0; i < _countof(sites); ++i) {
        if (!match(base, sites[i].rva, sites[i].expected, sites[i].length)) {
            log_line("reject: site %u RVA %08lx differs", i, sites[i].rva);
            sprintf_s(why, whyn, "site_%u_bytes_differ", i);
            return 0;
        }
    }
    return 1;
}

static unsigned char *near_page(unsigned char *base) {
    uintptr_t delta;
    for (delta = 0x10000; delta < 0x70000000; delta += 0x10000) {
        void *p = VirtualAlloc(base + delta, 0x1000, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE);
        if (p) return p;
    }
    return NULL;
}

static void abs_jump(unsigned char *p, void *fn) {
    p[0] = 0xff; p[1] = 0x25;
    memset(p + 2, 0, 4);
    memcpy(p + 6, &fn, sizeof(fn));
}

static int install(unsigned char *base, char *why, size_t whyn) {
    unsigned char *bridge;
    unsigned char *pages[_countof(sites)];
    DWORD protections[_countof(sites)], ignored;
    unsigned n = 0, acquired = 0, i, j;
    int32_t displacements[_countof(sites)];
    int ok = 0;
    if (!preflight(base, why, whyn)) return 0;
    bridge = near_page(base);
    if (!bridge) { sprintf_s(why, whyn, "bridge_page_alloc_failed"); return 0; }
    abs_jump(bridge, (void *)buffer_hook);
    abs_jump(bridge + 32, (void *)object_hook);
    abs_jump(bridge + 64, (void *)buffer_hook_guarded);
    if (!VirtualProtect(bridge, 0x1000, PAGE_EXECUTE_READ, &ignored)) {
        sprintf_s(why, whyn, "bridge_protection_failed");
        goto done;
    }
    FlushInstructionCache(GetCurrentProcess(), bridge, 96);
    for (i = 0; i < _countof(sites); ++i) {
        unsigned char *call = base + sites[i].rva + sites[i].call_offset;
        unsigned char *page = (unsigned char *)((uintptr_t)call & ~(uintptr_t)0xfff);
        unsigned slot = sites[i].object ? 32 : (sites[i].guarded ? 64 : 0);
        intptr_t distance = (bridge + slot) - (call + 5);
        if (distance < INT32_MIN || distance > INT32_MAX ||
            ((uintptr_t)call & 0xfff) > 0xffb) {
            sprintf_s(why, whyn, "site_%u_call_near_page_end_or_far", i);
            goto done;
        }
        displacements[i] = (int32_t)distance;
        for (j = 0; j < n && pages[j] != page; ++j) {}
        if (j == n) pages[n++] = page;
    }
    /* Acquire every page before writing anything; failure leaves all sites intact. */
    for (i = 0; i < n; ++i) {
        if (!VirtualProtect(pages[i], 0x1000, PAGE_EXECUTE_READWRITE, &protections[i])) {
            sprintf_s(why, whyn, "page_protection_failed_index_%u", i);
            goto done;
        }
        ++acquired;
    }
    if (!preflight(base, why, whyn)) goto done;
    dstr_lookup = (DstrLookup)(base + RVA_LOOKUP);
    object_format = (ObjectFormat)(base + RVA_OBJECT);
    buffer_format = (BufferFormat)(base + RVA_BUFFER);
    exe_base = base;
    for (i = 0; i < _countof(sites); ++i) {
        unsigned char *call = base + sites[i].rva + sites[i].call_offset;
        memcpy(call + 1, &displacements[i], 4);
        FlushInstructionCache(GetCurrentProcess(), call, 5);
    }
    ok = 1;
done:
    for (i = 0; i < acquired; ++i) {
        if (!VirtualProtect(pages[i], 0x1000, protections[i], &ignored))
            log_line("warning: could not restore page protection: %lu", GetLastError());
    }
    if (!ok) VirtualFree(bridge, 0, MEM_RELEASE);
    return ok;
}

__declspec(dllexport) const char *WINAPI ModName(void) { return "qol.item-obtain-text"; }
__declspec(dllexport) DWORD WINAPI ModStart(void) {
    wchar_t path[MAX_PATH + 80], *slash;
    unsigned char *base;
    IMAGE_DOS_HEADER *dos;
    IMAGE_NT_HEADERS64 *nt;
    HMODULE pinned;
    char why[96] = "unknown";
    char hex[3 * 16 + 1];
    DWORD count;
    if (InterlockedCompareExchange(&started, 1, 0)) return 0;
    count = GetModuleFileNameW(self, directory, _countof(directory));
    if (!count || count >= _countof(directory)) return 1;
    slash = wcsrchr(directory, L'\\');
    if (!slash) return 1;
    *slash = 0;
    _snwprintf_s(path, _countof(path), _TRUNCATE, L"%s\\item-obtain-text.log", directory);
    log_file = _wfopen(path, L"ab");
    log_line("ItemObtainText 1.0.4: startup validation");
    base = (unsigned char *)GetModuleHandleW(NULL);
    dos = (IMAGE_DOS_HEADER *)base;
    if (!readable(dos, sizeof(*dos)) || dos->e_magic != IMAGE_DOS_SIGNATURE ||
        dos->e_lfanew < 0 || dos->e_lfanew > 0x100000) {
        strcpy_s(why, sizeof(why), "dos_header_unreadable");
        goto reject;
    }
    nt = (IMAGE_NT_HEADERS64 *)(base + dos->e_lfanew);
    if (!readable(nt, sizeof(*nt)) || nt->Signature != IMAGE_NT_SIGNATURE ||
        nt->FileHeader.Machine != IMAGE_FILE_MACHINE_AMD64 ||
        nt->OptionalHeader.Magic != IMAGE_NT_OPTIONAL_HDR64_MAGIC ||
        nt->OptionalHeader.SizeOfImage != 0xF89F000 ||
        nt->FileHeader.TimeDateStamp != 0x6A969118) {
        if (readable(nt, sizeof(*nt)))
            log_line("client identity: SizeOfImage=%I64x TimeDateStamp=%lx",
                     (unsigned long long)nt->OptionalHeader.SizeOfImage,
                     (unsigned long)nt->FileHeader.TimeDateStamp);
        strcpy_s(why, sizeof(why), "client_identity_mismatch");
        goto reject;
    }
    if (!readable(base + RVA_LOOKUP, sizeof(lookup_head))) {
        strcpy_s(why, sizeof(why), "lookup_unreadable");
        goto reject;
    }
    hex_dump(base + RVA_LOOKUP, 11, hex, sizeof(hex));
    log_line("lookup head at startup: %s", hex);
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                           (LPCWSTR)(uintptr_t)&ModStart, &pinned)) {
        strcpy_s(why, sizeof(why), "module_pin_failed");
        goto reject;
    }
    if (!install(base, why, sizeof(why))) goto reject;
    log_line("ready: patched %u DSTR 1179 format calls (memory only)",
             (unsigned)_countof(sites));
    status_file(1, "");
    return 0;
reject:
    if (!why[0]) strcpy_s(why, sizeof(why), "unknown");
    log_line("disabled: %s; no call sites changed", why);
    status_file(0, why);
    return 2;
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID reserved) {
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        self = instance;
        DisableThreadLibraryCalls(instance);
    }
    return TRUE;
}
