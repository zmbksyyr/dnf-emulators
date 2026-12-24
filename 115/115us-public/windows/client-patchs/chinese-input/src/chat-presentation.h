#ifndef CHAT_PRESENTATION_H
#define CHAT_PRESENTATION_H

/* Evidence: analysis/tasks/chinese-presentation-20261023.md.
 * These are local UI call sites, not packet or global codepage changes. */
static int g_chatHistory, g_chatFontCN;
static LONG g_chatHistoryHits, g_chatFontHits;
static int g_chatHistoryInstalled, g_chatFontInstalled;
static int g_chatFontFallback, g_chatFontFallbackInstalled;
static int g_eventTitleFieldInstalled;
static LONG g_eventTitleFieldHits;
static DWORD g_chatPresentationLastTry;
static int g_chatPresentationTried;

typedef unsigned char (__fastcall *ChatTabFilter)(void *, int, int);
typedef int (__fastcall *ChatCodepage)(void);
typedef void *(__fastcall *ChatStringAssign)(void *, const wchar_t *, size_t);

static void *__fastcall event_title_assign(void *destination, const wchar_t *text, size_t length) {
    static const wchar_t broken[] = L"σìâµ╡╖σñ⌐σåÆΘÖ⌐┬╖σÑçΦ┐╣σèáΘÇƒ";
    static const wchar_t correct[] = L"千海天冒险·奇迹加速";
    /* Exact UTF8-as-CP437 value observed on both icons. This one call copies
     * the title, before the separate description/other string copies. Native
     * assignment owns allocation and length; no cached std::wstring mutation. */
    if (length == (sizeof(broken) / sizeof(*broken)) - 1 &&
        range_readable(text, sizeof(broken)) && !memcmp(text, broken, sizeof(broken))) {
        text = correct;
        length = (sizeof(correct) / sizeof(*correct)) - 1;
        if (InterlockedIncrement(&g_eventTitleFieldHits) <= 8)
            logf_("event_title_field: repaired exact Boost title before native cache assignment");
    }
    return ((ChatStringAssign)((BYTE *)g_mainModule + 0x14c8d0))(destination, text, length);
}

static int event_title_patch(void) {
    /* 56990D6 crosses an 8-byte boundary; publish the surrounding aligned
     * 16 bytes in one CMPXCHG16B, preserving the adjacent instructions. */
    static BYTE *relay;
    static const BYTE expected[16] = {
        0x00,0x00,0x48,0x8d,0x4d,0xc0,0xe8,0xf5,0x37,0xab,0xfa,0x45,0x33,0xc0,0xba,0xff
    };
    BYTE *site = (BYTE *)g_mainModule + 0x56990d0;
    if (!IsProcessorFeaturePresent(PF_COMPARE_EXCHANGE128) ||
        !range_readable(site, 16) || memcmp(site, expected, 16)) return 0;
    if (!relay) {
        relay = alloc_near((HMODULE)site, 4096);
        if (!relay) return 0;
        write_stub(relay, (void *)event_title_assign);
        DWORD old;
        if (!VirtualProtect(relay, 4096, PAGE_EXECUTE_READ, &old)) {
            VirtualFree(relay, 0, MEM_RELEASE); relay = NULL; return 0;
        }
        FlushInstructionCache(GetCurrentProcess(), relay, 14);
    }
    intptr_t distance = (intptr_t)relay - (intptr_t)(site + 11);
    if (distance < (-2147483647LL - 1) || distance > 2147483647LL) return 0;
    __declspec(align(16)) LONG64 before[2], after[2];
    memcpy(before, expected, 16); memcpy(after, expected, 16);
    LONG rel = (LONG)distance;
    memcpy((BYTE *)after + 7, &rel, 4);
    DWORD old, ignored;
    if (!VirtualProtect(site, 16, PAGE_EXECUTE_READWRITE, &old)) return 0;
    unsigned char installed = (unsigned char)InterlockedCompareExchange128(
        (volatile LONG64 *)site, after[1], after[0], before);
    VirtualProtect(site, 16, old, &ignored);
    if (!installed) return 0;
    FlushInstructionCache(GetCurrentProcess(), site, 16);
    logf_("event_title_field: installed; exact title assignment call RVA=0x56990d6; independent of API stack capture");
    return 1;
}

static unsigned char __fastcall chat_tab_visible(void *ui, int tab, int type) {
    ChatTabFilter native = (ChatTabFilter)((BYTE *)g_mainModule + 0x5fe8f10);
    unsigned char result = native(ui, tab, type);
    if (result || tab != 1 || type != 3 || !ui) return result;
    /* Only recover the observed "no tab accepts ordinary speech" state.
     * Do not mutate saved filters or redirect a type already assigned a tab.
     * Global ignore/block checks still run before this call. */
    BYTE masks[9 * 0x54];
    SIZE_T got = 0;
    if (!ReadProcessMemory(GetCurrentProcess(), (BYTE *)ui + 0x4c8,
                           masks, sizeof(masks), &got) || got != sizeof(masks)) return result;
    for (unsigned i = 0; i < sizeof(masks); ++i)
        if (masks[i] > 1) return result;
    for (int i = 0; i < 9; ++i)
        if (masks[i * 0x54 + 3]) return result;
    if (!masks[0x54] && !masks[0x54 + 2]) return result;
    if (InterlockedIncrement(&g_chatHistoryHits) <= 8)
        logf_("chat_history: type=3 -> general tab=1; all nine native type-3 filters disabled; saved settings untouched");
    return 1;
}

static int __fastcall chat_layout_codepage(void) {
    int cp = ((ChatCodepage)((BYTE *)g_mainModule + 0x6e90550))();
    /* The second locale query inside 145FE4B40 controls only chat typography.
     * Use its existing CP936 size/line-gap/scale table, preserving the selected
     * size index. Native send/receive codepages are unaffected. */
    if (cp == 437) {
        if (InterlockedIncrement(&g_chatFontHits) <= 8)
            logf_("chat_font_cn: native Chinese chat layout selected (local CP437 -> CP936; same size index)");
        return 936;
    }
    return cp;
}

/* Both E8 calls fit completely inside one naturally aligned 8-byte word.
 * Publish with one compare/exchange so a running UI thread cannot observe
 * a partly written displacement. The untouched adjacent bytes are checked too. */
static int chat_patch_call(ULONG_PTR alignedRva, unsigned offset, const BYTE expected[8],
                           void *hook, BYTE **relay, const char *name) {
    BYTE *base = (BYTE *)g_mainModule;
    BYTE *site = base + alignedRva;
    if (offset > 3 || !range_readable(site, 8) || memcmp(site, expected, 8)) return 0;
    if (!*relay) {
        *relay = alloc_near((HMODULE)site, 4096);
        if (!*relay) return 0;
        write_stub(*relay, hook);
        DWORD old;
        if (!VirtualProtect(*relay, 4096, PAGE_EXECUTE_READ, &old)) {
            VirtualFree(*relay, 0, MEM_RELEASE); *relay = NULL; return 0;
        }
        FlushInstructionCache(GetCurrentProcess(), *relay, 14);
    }
    intptr_t distance = (intptr_t)*relay - (intptr_t)(site + offset + 5);
    if (distance < (-2147483647LL - 1) || distance > 2147483647LL) return 0;
    BYTE replacement[8];
    memcpy(replacement, expected, 8);
    LONG rel = (LONG)distance;
    memcpy(replacement + offset + 1, &rel, 4);
    LONG64 before, after;
    memcpy(&before, expected, 8); memcpy(&after, replacement, 8);
    DWORD old, ignored;
    if (!VirtualProtect(site, 8, PAGE_EXECUTE_READWRITE, &old)) return 0;
    LONG64 found = InterlockedCompareExchange64((volatile LONG64 *)site, after, before);
    VirtualProtect(site, 8, old, &ignored);
    if (found != before) return 0;
    FlushInstructionCache(GetCurrentProcess(), site, 8);
    logf_("%s: installed; atomic checked call at RVA=%#llx", name,
          (unsigned long long)(alignedRva + offset));
    return 1;
}

/* 145FE4B40 selects the chat size table from the same cell that B-1 pins to
 * 65001. 949/936/932/437 each own a full eight-entry table; any other value
 * reaches 145FE4DCF, whose entries jump into the middle of the size stubs and
 * never store a size, so all eight indices keep the function-entry default 11
 * and the picker collapses to "11点" for every row. Dropping the divert makes
 * the US table the fallback for unrecognised codepages; the three CJK branches
 * return before this point, and 437 already matched here. */
static int chat_font_fallback_patch(void) {
    static const BYTE expected[8] = {0x0f,0x85,0xc9,0x00,0x00,0x00,0x8b,0x8c};
    static const BYTE replacement[8] = {0x90,0x90,0x90,0x90,0x90,0x90,0x8b,0x8c};
    BYTE *site = (BYTE *)g_mainModule + 0x5fe4d00;
    if (!range_readable(site, 8) || memcmp(site, expected, 8)) return 0;
    LONG64 before, after;
    memcpy(&before, expected, 8); memcpy(&after, replacement, 8);
    DWORD old, ignored;
    if (!VirtualProtect(site, 8, PAGE_EXECUTE_READWRITE, &old)) return 0;
    LONG64 found = InterlockedCompareExchange64((volatile LONG64 *)site, after, before);
    VirtualProtect(site, 8, old, &ignored);
    if (found != before) return 0;
    FlushInstructionCache(GetCurrentProcess(), site, 8);
    logf_("chat_font_fallback: installed; RVA=0x5fe4d00 未知码页回退到 US 字号表"
           "（11/13/15/16/22/30/40/50），949/936/932 分支与线路码页均未改动");
    return 1;
}

static void install_chat_presentation(void) {
    static BYTE *historyRelay, *fontRelay;
    static const BYTE historyCall[8] = {0x8b,0xcd,0xe8,0x31,0xb9,0xff,0xff,0x84};
    static const BYTE fontCall[8] = {0x01,0x00,0x00,0xe8,0x68,0xb9,0xea,0x00};
    static const BYTE filterHead[] = {0x40,0x57,0x48,0x83,0xec,0x40};
    static const BYTE fontBranch[] = {0x3d,0xa8,0x03,0x00,0x00,0x75,0x79};
    BYTE *base = (BYTE *)g_mainModule;
    if (!base || g_exeImageSize < 0x6e90560 ||
        ((!g_chatHistory || g_chatHistoryInstalled) && (!g_chatFontCN || g_chatFontInstalled) &&
         (!g_chatFontFallback || g_chatFontFallbackInstalled) &&
         (!g_chatEncoding || g_eventTitleFieldInstalled))) return;
    DWORD now = GetTickCount();
    if (g_chatPresentationTried && now - g_chatPresentationLastTry < 1000) return;
    g_chatPresentationTried = 1; g_chatPresentationLastTry = now;
    if (g_chatEncoding && !g_eventTitleFieldInstalled)
        g_eventTitleFieldInstalled = event_title_patch();
    if (g_chatHistory && !g_chatHistoryInstalled &&
        range_readable(base + 0x5fe8f10, sizeof(filterHead)) &&
        !memcmp(base + 0x5fe8f10, filterHead, sizeof(filterHead)))
        g_chatHistoryInstalled = chat_patch_call(0x5fed5d8, 2, historyCall,
                                                  (void *)chat_tab_visible, &historyRelay, "chat_history");
    if (g_chatFontCN && !g_chatFontInstalled &&
        range_readable(base + 0x5fe4be8, sizeof(fontBranch)) &&
        !memcmp(base + 0x5fe4be8, fontBranch, sizeof(fontBranch)))
        g_chatFontInstalled = chat_patch_call(0x5fe4be0, 3, fontCall,
                                               (void *)chat_layout_codepage, &fontRelay, "chat_font_cn");
    if (g_chatFontFallback && !g_chatFontFallbackInstalled)
        g_chatFontFallbackInstalled = chat_font_fallback_patch();
    if ((g_chatHistory && !g_chatHistoryInstalled) || (g_chatFontCN && !g_chatFontInstalled) ||
        (g_chatFontFallback && !g_chatFontFallbackInstalled) ||
        (g_chatEncoding && !g_eventTitleFieldInstalled))
        logf_("chat_presentation: waiting/rejected signature or protection; history=%d font=%d "
              "fallback=%d title=%d",
              g_chatHistoryInstalled, g_chatFontInstalled, g_chatFontFallbackInstalled,
              g_eventTitleFieldInstalled);
}
#endif
