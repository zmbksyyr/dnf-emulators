/* Standalone process only: formatting ABI and transactional patch guards. */
#include "item-obtain-text.c"
#include <assert.h>
#include <limits.h>

static size_t received_bytes;
/* Both fake texts take (count, name), like every real 1179 and 101036980 caller. */
static const wchar_t dstr_1179[] = L"%d %s obtained";
static const wchar_t dstr_other[] = L"%d %s confirm";

static const wchar_t *__cdecl fake_lookup(int id) {
    return id == DSTR_ITEM_OBTAINED ? dstr_1179 : dstr_other;
}
static long __cdecl fake_buffer(wchar_t *out, size_t bytes, const wchar_t *fmt, ...) {
    va_list ap;
    int n;
    received_bytes = bytes;
    va_start(ap, fmt);
    n = _vsnwprintf_s(out, bytes / sizeof(wchar_t), _TRUNCATE, fmt, ap);
    va_end(ap);
    return n < 0 ? -1 : 0;
}
static void * __cdecl fake_object(void *out, const wchar_t *fmt, ...) {
    va_list ap;
    va_start(ap, fmt);
    _vsnwprintf_s((wchar_t *)out, 512, _TRUNCATE, fmt, ap);
    va_end(ap);
    return out;
}

static void commit_at(unsigned char *base, DWORD rva) {
    void *page = (void *)((uintptr_t)(base + rva) & ~(uintptr_t)0xfff);
    assert(VirtualAlloc(page, 0x1000, MEM_COMMIT, PAGE_READWRITE) == page);
}

int main(void) {
    wchar_t out[512], expected[512], long_name[300];
    const wchar_t *names[] = {L"\x5f7c\x6b64\x661f\x75d5\x77f3", L"<color>100% item</color>", L"", L"Item %s %d"};
    int counts[] = {1,2,0,INT_MAX};
    unsigned i, j;
    unsigned char *base;
    char why[96];
    DWORD old;
    hits = 1; /* No files in standalone tests. */
    object_format = fake_object;
    buffer_format = fake_buffer;
    dstr_lookup = fake_lookup;
    for (i = 0; i < _countof(names); ++i) {
        for (j = 0; j < _countof(counts); ++j) {
            _snwprintf_s(expected, _countof(expected), _TRUNCATE,
                         L"\x83b7\x5f97[%s]%d\x4e2a", names[i], counts[j]);
            assert(object_hook(out, L"ignored", counts[j], names[i]) == out);
            assert(wcscmp(out, expected) == 0);
            assert(buffer_hook(out, sizeof(out), L"ignored", counts[j], names[i]) == 0);
            assert(received_bytes == sizeof(out));
            assert(wcscmp(out, expected) == 0);
        }
    }
    wmemset(long_name, L'A', 299); long_name[299] = 0;
    wmemset(out, L'Z', _countof(out));
    assert(buffer_hook(out, 256, L"ignored", 2, long_name) == -1);
    assert(out[127] == 0 && out[128] == L'Z' && received_bytes == 256);
    assert(object_hook(out, L"ignored", 2, long_name) == out);
    assert(wcslen(out) == 305);

    /* Conditional sites: reorder only the text they resolved as 1179. */
    _snwprintf_s(expected, _countof(expected), _TRUNCATE,
                 L"\x83b7\x5f97[%s]%d\x4e2a", names[0], 3);
    assert(buffer_hook_guarded(out, sizeof(out), dstr_1179, 3, names[0]) == 0);
    assert(wcscmp(out, expected) == 0 && received_bytes == sizeof(out));
    _snwprintf_s(expected, _countof(expected), _TRUNCATE, dstr_other, 5, names[1]);
    assert(buffer_hook_guarded(out, sizeof(out), dstr_other, 5, names[1]) == 0);
    assert(wcscmp(out, expected) == 0);
    dstr_lookup = NULL;
    _snwprintf_s(expected, _countof(expected), _TRUNCATE, dstr_1179, 5, names[1]);
    assert(buffer_hook_guarded(out, sizeof(out), dstr_1179, 5, names[1]) == 0);
    assert(wcscmp(out, expected) == 0); /* Unresolved table leaves the text alone. */
    dstr_lookup = fake_lookup;

    base = VirtualAlloc(NULL, 0xF89F000, MEM_RESERVE, PAGE_NOACCESS);
    assert(base);
    for (i = 0; i < _countof(sites); ++i) {
        commit_at(base, sites[i].rva);
        memcpy(base + sites[i].rva, sites[i].expected, sites[i].length);
    }
    commit_at(base, 0x6E8CF20); commit_at(base, 0x14A9F0); commit_at(base, 0x723C170);
    memcpy(base + 0x6E8CF20, "\x4c\x8b\xdc\x49\x89\x53\x10\x4d\x89\x43\x18\x4d\x89\x4b\x20", 15);
    memcpy(base + 0x14A9F0, "\x4c\x89\x44\x24\x18\x4c\x89\x4c\x24\x20\x53\x55\x56\x48\x83\xec\x40\x48\xd1\xea", 20);
    memcpy(base + 0x723C170, "\x48\x8b\xc4\x57\x48\x81\xec\x70\x02\x00\x00", 11);
    assert(preflight(base, why, sizeof(why)) && why[0] == 0);
    assert(_countof(sites) == 9);

    /* auto-confirm detours the same lookup; a chained head must still validate. */
    commit_at(base, 0x7240000);
    memcpy(base + 0x7240000, "\x48\x8b\xc4\x57\x48\x81\xec\x70\x02\x00\x00", 11);
    base[0x723C170] = 0xE9;
    *(int *)(base + 0x723C171) = (int)((ptrdiff_t)(base + 0x7240000) -
                                       (ptrdiff_t)(base + 0x723C175));
    memset(base + 0x723C175, 0x90, 6);
    assert(preflight(base, why, sizeof(why)) && why[0] == 0);
    base[0x723C170] = 0xFF; base[0x723C171] = 0x25;
    memset(base + 0x723C172, 0, 4);
    *(const unsigned char **)(base + 0x723C176) = base + 0x7240000;
    assert(preflight(base, why, sizeof(why)) && why[0] == 0);
    /* RIP-indirect jumps can place their pointer away from the instruction. */
    *(int32_t *)(base + 0x723C172) = 0x40;
    *(const unsigned char **)(base + 0x723C1B6) = base + 0x7240000;
    assert(preflight(base, why, sizeof(why)) && why[0] == 0);
    {
        unsigned char *module = VirtualAlloc(NULL, 0x35000, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE);
        unsigned char *bridge = base + 0x7240140;
        IMAGE_DOS_HEADER *dos = (IMAGE_DOS_HEADER *)module;
        IMAGE_NT_HEADERS64 *nt;
        const unsigned char signature[] = {0x48,0x89,0x5c,0x24,0x18,0x48,0x89,0x6c,0x24,0x20,0x56,0x48,0x81,0xec,0xa0,0x01,0,0};
        assert(module);
        dos->e_magic = IMAGE_DOS_SIGNATURE; dos->e_lfanew = 0x80;
        nt = (IMAGE_NT_HEADERS64 *)(module + 0x80);
        nt->Signature = IMAGE_NT_SIGNATURE;
        nt->FileHeader.Machine = IMAGE_FILE_MACHINE_AMD64;
        nt->FileHeader.TimeDateStamp = 0x6AD6A973;
        nt->OptionalHeader.SizeOfImage = 0x35000;
        memcpy(module + 0x16a0, signature, sizeof(signature));
        memcpy(bridge - 0x40, lookup_head, sizeof(lookup_head));
        (bridge - 0x40)[sizeof(lookup_head)] = 0xe9;
        *(int32_t *)(bridge - 0x40 + sizeof(lookup_head) + 1) =
            (int32_t)((base + RVA_LOOKUP + sizeof(lookup_head)) - (bridge - 0x40 + sizeof(lookup_head) + 5));
        abs_jump(bridge, module + 0x16a0);
        assert(confirm_bridge_ready(base, bridge, module));
        assert(!confirm_bridge_ready(base, bridge, NULL));
        nt->FileHeader.TimeDateStamp ^= 1;
        assert(!confirm_bridge_ready(base, bridge, module));
        nt->FileHeader.TimeDateStamp ^= 1;
        module[0x16a0] ^= 1;
        assert(!confirm_bridge_ready(base, bridge, module));
        module[0x16a0] ^= 1;
        bridge[-0x40] ^= 1;
        assert(!confirm_bridge_ready(base, bridge, module));
        bridge[-0x40] ^= 1;
        (bridge - 0x40)[sizeof(lookup_head) + 1] ^= 1;
        assert(!confirm_bridge_ready(base, bridge, module));
        VirtualFree(module, 0, MEM_RELEASE);
    }
    base[0x723C170] = 0xCC;
    assert(!preflight(base, why, sizeof(why)));
    assert(strcmp(why, "lookup_shape_unknown_at_hop_0") == 0);
    base[0x723C170] = 0xE9;
    *(int *)(base + 0x723C171) = (int)((ptrdiff_t)(base + 0x7240020) -
                                       (ptrdiff_t)(base + 0x723C175));
    memset(base + 0x7240020, 0xCC, 11);
    assert(!preflight(base, why, sizeof(why)));
    assert(strcmp(why, "lookup_shape_unknown_at_hop_1") == 0);
    memcpy(base + 0x723C170, "\x48\x8b\xc4\x57\x48\x81\xec\x70\x02\x00\x00", 11);
    assert(preflight(base, why, sizeof(why)) && why[0] == 0);

    base[sites[8].rva] ^= 1;
    assert(!install(base, why, sizeof(why)));
    assert(strcmp(why, "site_8_bytes_differ") == 0);
    for (i = 0; i < 8; ++i)
        assert(memcmp(base + sites[i].rva, sites[i].expected, sites[i].length) == 0);
    base[sites[8].rva] ^= 1;
    assert(VirtualProtect((void *)((uintptr_t)(base + sites[8].rva) & ~(uintptr_t)0xfff),
                          0x1000, PAGE_NOACCESS, &old));
    assert(!install(base, why, sizeof(why)));
    assert(strcmp(why, "site_8_bytes_differ") == 0);
    assert(VirtualProtect((void *)((uintptr_t)(base + sites[8].rva) & ~(uintptr_t)0xfff),
                          0x1000, old, &old));
    assert(install(base, why, sizeof(why)));
    for (i = 0; i < _countof(sites); ++i) {
        unsigned char *p = base + sites[i].rva;
        unsigned char *call = p + sites[i].call_offset;
        unsigned char *stub;
        void *target;
        int32_t delta;
        assert(memcmp(p, sites[i].expected, sites[i].call_offset + 1) == 0);
        memcpy(&delta, call + 1, sizeof(delta));
        stub = call + 5 + delta;
        assert(stub[0] == 0xff && stub[1] == 0x25);
        memcpy(&target, stub + 6, sizeof(target));
        assert(target == (sites[i].object ? (void *)object_hook
                       : sites[i].guarded ? (void *)buffer_hook_guarded
                                          : (void *)buffer_hook));
    }
    /* Every site must be identifiable from its own return address. */
    assert(exe_base == base && site_mask == 0);
    for (i = 0; i < _countof(sites); ++i)
        tag_site(base + sites[i].rva + sites[i].call_offset + 5);
    tag_site((void *)0x12345678u);
    assert(site_mask == (LONG)((1u << _countof(sites)) - 1u));
    assert(!install(base, why, sizeof(why))); /* Conflict/double installation cannot overwrite. */
    assert(strcmp(why, "site_0_bytes_differ") == 0);
    VirtualFree(base, 0, MEM_RELEASE);
    puts("PASS: 32 formatting cases; capacity/truncation; guarded 1179-only reorder; byte-for-byte 9 sites; rel32 targets; mismatch/unreadable/double-install rejection; lookup detour chain accepted (E9 + FF25), unknown shape and dead chain rejected");
    return 0;
}
