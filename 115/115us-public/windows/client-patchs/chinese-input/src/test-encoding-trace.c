/* Runs only this executable's wrappers; never loads/hooks the game. */
#include "chinese-input-probe.c"
#include <assert.h>

static int WINAPI fail_event_decode(UINT cp, DWORD flags, LPCCH text, int len, LPWSTR out, int cap) {
    (void)cp; (void)flags; (void)text; (void)len; (void)cap;
    out[0] = L'!'; /* Even a failing converter touching scratch cannot damage native output. */
    SetLastError(ERROR_NO_UNICODE_TRANSLATION);
    return 0;
}

static void check_event_title(void) {
    const char *title = "千海天冒险·奇迹加速";
    const wchar_t *expected = L"千海天冒险·奇迹加速";
    ULONG_PTR base = 0x180000000; /* Exercise relocation, not only the preferred base. */
    ULONG_PTR frames[] = {0x1234,base+0x6e90d5e,base+0x6d780ee,base+0x56990a9,0x5678};
    wchar_t out[8192], before[8192];
    memset(out, 0x55, sizeof(out));
    int native = MultiByteToWideChar(437, 0, title, -1, out, 8192);
    memcpy(before, out, sizeof(out));
    SetLastError(0x7654);
    int got = event_title_receive(MultiByteToWideChar, frames, 5, base, 437, 0, title, -1, out, 8192, native);
    assert(GetLastError() == 0x7654);
    assert(got == (int)wcslen(expected) + 1 && !wcscmp(out, expected));
    assert(!memcmp(out + got, before + got, sizeof(out) - got * sizeof(wchar_t)));
    assert(!chat_encoding_frames(frames, 5, base, 0));

    const ULONG_PTR otherFields[] = {0x56990ef,0x569912f,0x5699195,0x530b05b};
    for (unsigned i = 0; i < sizeof(otherFields)/sizeof(otherFields[0]); ++i) {
        frames[3] = base + otherFields[i];
        memcpy(out, before, sizeof(out));
        assert(event_title_receive(MultiByteToWideChar, frames, 5, base, 437, 0, title, -1, out, 8192, native) == native);
        assert(!memcmp(out, before, sizeof(out)));
    }
    frames[3] = base + 0x56990a9;
    assert(!event_title_frames(frames, 3, base));
    assert(!event_title_frames(frames, 5, base + 1));
    frames[2]++;
    assert(!event_title_frames(frames, 5, base));
    frames[2]--;

    const char *others[] = {"abc", "千海天冒险·奇迹加速!", "千海天冒险·奇迹减速",
                            "\xe5\x8d", "\xb2\xe2\xca\xd4", ""};
    for (unsigned i = 0; i < sizeof(others)/sizeof(others[0]); ++i) {
        int original = MultiByteToWideChar(437, 0, others[i], -1, out, 8192);
        wchar_t saved[8192];
        memcpy(saved, out, sizeof(out));
        assert(event_title_receive(MultiByteToWideChar, frames, 5, base, 437, 0, others[i], -1, out, 8192, original) == original);
        assert(!memcmp(saved, out, sizeof(out)));
    }
    memcpy(out, before, sizeof(out));
    assert(event_title_receive(MultiByteToWideChar, frames, 5, base, 437, 0, title, -1, out, 1, native) == native);
    assert(event_title_receive(MultiByteToWideChar, frames, 5, base, 437, 0, title, -1, out, 8192, 0) == 0);
    assert(event_title_receive(MultiByteToWideChar, frames, 5, base, CP_UTF8, 0, title, -1, out, 8192, native) == native);
    assert(event_title_receive(MultiByteToWideChar, frames, 5, base, 437, 1, title, -1, out, 8192, native) == native);
    assert(event_title_receive(MultiByteToWideChar, frames, 5, base, 437, 0, title, 32, out, 8192, native) == native);
    SetLastError(0x7654);
    assert(event_title_receive(fail_event_decode, frames, 5, base, 437, 0, title, -1, out, 8192, native) == native);
    assert(GetLastError() == 0x7654 && !memcmp(out, before, sizeof(out)));
    puts("PASS: Boost title UTF8 decoding; title/stack/parameter isolation; failure preserves native buffer and LastError");
}

static void check_chat_roundtrip(const wchar_t *input, const char *expected) {
    char wire[8192];
    wchar_t received[8192];
    int native = WideCharToMultiByte(437, 0, input, -1, wire, sizeof(wire), NULL, NULL);
    int n = chat_encoding_send(WideCharToMultiByte, input, -1, wire, sizeof(wire), native);
    assert(n == (int)strlen(expected) + 1 && !strcmp(wire, expected));
    /* Native writer sends strlen bytes; native reader appends the terminator. */
    assert((int)strlen(wire) == n - 1);
    int original = MultiByteToWideChar(437, 0, wire, -1, received, 8192);
    int units = chat_encoding_receive(MultiByteToWideChar, WideCharToMultiByte,
                                     wire, -1, received, 8192, original);
    assert(units == (int)wcslen(input) + 1 && !wcscmp(received, input));
}

static void check_chat_encoding(void) {
    check_chat_roundtrip(L"\x6d4b\x8bd5", "\xb2\xe2\xca\xd4");
    check_chat_roundtrip(L"\x5df2\x53d1\x9001", "\xd2\xd1\xb7\xa2\xcb\xcd");
    check_chat_roundtrip(L"abc\x6d4b\x8bd5\x6d4b\x8bd5", "abc\xb2\xe2\xca\xd4\xb2\xe2\xca\xd4");
    check_chat_roundtrip(L"abc", "abc");
    char out[2048], snapshot[2048];
    wchar_t wide[512], wideBefore[512];
    const wchar_t mixed[] = {0x6d4b, 0xd83d, 0xde00, 0};
    memset(out, 0x55, sizeof(out));
    int native = WideCharToMultiByte(437, 0, mixed, -1, out, sizeof(out), NULL, NULL);
    memcpy(snapshot, out, sizeof(out));
    assert(chat_encoding_send(WideCharToMultiByte, mixed, -1, out, sizeof(out), native) == native);
    assert(!memcmp(out, snapshot, sizeof(out)));
    native = WideCharToMultiByte(437, 0, L"\x6d4b\x8bd5", -1, out, 3, NULL, NULL);
    memcpy(snapshot, out, sizeof(out));
    assert(chat_encoding_send(WideCharToMultiByte, L"\x6d4b\x8bd5", -1, out, 3, native) == native);
    assert(!memcmp(out, snapshot, sizeof(out)));
    memset(wide, 0x55, sizeof(wide));
    native = MultiByteToWideChar(437, 0, "\x81", -1, wide, 512);
    memcpy(wideBefore, wide, sizeof(wide));
    assert(chat_encoding_receive(MultiByteToWideChar, WideCharToMultiByte, "\x81", -1, wide, 512, native) == native);
    assert(!memcmp(wide, wideBefore, sizeof(wide)));
    wchar_t boundary[130];
    for (int i = 0; i < 128; ++i) boundary[i] = 0x6d4b;
    boundary[128] = 0;
    native = WideCharToMultiByte(437, 0, boundary, -1, out, sizeof(out), NULL, NULL);
    memcpy(snapshot, out, sizeof(out));
    assert(chat_encoding_send(WideCharToMultiByte, boundary, -1, out, sizeof(out), native) == native);
    assert(!memcmp(out, snapshot, sizeof(out)));
    boundary[127] = L'a'; /* 255 payload bytes plus NUL exactly fits the reader. */
    assert(chat_encoding_send(WideCharToMultiByte, boundary, -1, out, sizeof(out), native) == 256);
    assert(strlen(out) == 255);
    ULONG_PTR base = 0x140000000, send[] = {base+0x6e907f4,base+0x6d7609a,base+0x601028f};
    ULONG_PTR receive[] = {base+0x6e90d5e,base+0x6d780ee,base+0x530b05b};
    assert(chat_encoding_frames(send, 3, base, 1));
    assert(chat_encoding_frames(receive, 3, base, 0));
    assert(!chat_encoding_frames(send, 2, base, 1));
    send[2] = base+0x60102be; /* target name, not message body */
    receive[2] = base+0x530b086; /* sender name, not message body */
    assert(!chat_encoding_frames(send, 3, base, 1));
    assert(!chat_encoding_frames(receive, 3, base, 0));
    send[1] = base+0x6fc1e1a;
    assert(!chat_encoding_frames(send, 3, base, 1));
    puts("PASS: chat GBK roundtrip, mixed ASCII/CJK, exact wire bytes, native byte limit, failed conversion preserves buffers, body-only stack scope");
}

static __declspec(noinline) void check_encode(UINT cp, DWORD flags, const wchar_t *text, int len, int cap) {
    char expected[64], actual[64];
    memset(expected, 0x55, sizeof(expected));
    memset(actual, 0x55, sizeof(actual));
    BOOL usedExpected = FALSE, usedActual = FALSE;
    SetLastError(0x7654);
    int n = WideCharToMultiByte(cp, flags, text, len, cap ? expected : NULL, cap, NULL, &usedExpected);
    DWORD error = GetLastError();
    SetLastError(0x7654);
    int got = h_encodingConvert(cp, flags, text, len, cap ? actual : NULL, cap, NULL, &usedActual);
    DWORD actualError = GetLastError();
    assert(n == got && error == actualError && usedExpected == usedActual);
    assert(!memcmp(expected, actual, sizeof(expected)));
}

static __declspec(noinline) void check_decode(UINT cp, DWORD flags, const char *text, int len, int cap) {
    wchar_t expected[64], actual[64];
    memset(expected, 0x55, sizeof(expected));
    memset(actual, 0x55, sizeof(actual));
    SetLastError(0x7654);
    int n = MultiByteToWideChar(cp, flags, text, len, cap ? expected : NULL, cap);
    DWORD error = GetLastError();
    SetLastError(0x7654);
    int got = h_encodingDecode(cp, flags, text, len, cap ? actual : NULL, cap);
    DWORD actualError = GetLastError();
    assert(n == got && error == actualError);
    assert(!memcmp(expected, actual, sizeof(expected)));
}

static void check_encoding_startup(void) {
    /* Private sparse image: no game, IME messages, injection or system hooks. */
    const SIZE_T imageSize = 0x9187000;
    BYTE *base = VirtualAlloc(NULL, imageSize, MEM_RESERVE, PAGE_NOACCESS);
    assert(base);
    static const struct { SIZE_T rva, size; BYTE bytes[18]; } sites[] = {
        {0x6efd2a0,17,{0xff,0x15,0xf2,0x96,0x28,0x02,0x83,0x7c,0x24,0x78,0,0x0f,0x85,0x8d,0,0,0}},
        {0x6e907ee,10,{0xff,0x15,0xa4,0x61,0x2f,0x02,0x45,0x8b,0x04,0x3e}},
        {0x6d76095,8,{0xe8,0xe6,0xa6,0x11,0,0x48,0x85,0xc0}},
        {0x601028a,9,{0xe8,0xf1,0x5d,0xd6,0,0x8b,0x4c,0x24,0x68}},
        {0x6e90d58,10,{0xff,0x15,0x32,0x5c,0x2f,0x02,0x45,0x8b,0x04,0x3e}},
        {0x6d780e9,8,{0xe8,0x02,0x8c,0x11,0,0x48,0x8b,0xd7}},
        {0x530b056,8,{0xe8,0x15,0xd0,0xa6,0x01,0x0f,0x57,0xc0}},
        {0x56990a4,12,{0xe8,0xc7,0xef,0x6d,0x01,0x48,0x8d,0x85,0xd0,0x02,0,0}}
    };
    for (unsigned i = 0; i < sizeof(sites)/sizeof(sites[0]); ++i) {
        assert(VirtualAlloc(base + (sites[i].rva & ~(SIZE_T)4095), 4096, MEM_COMMIT, PAGE_READWRITE));
        memcpy(base + sites[i].rva, sites[i].bytes, sites[i].size);
    }
    assert(VirtualAlloc(base + 0x9186000, 4096, MEM_COMMIT, PAGE_READWRITE));
    void **encodeSlot = (void **)(base + 0x9186998);
    void **decodeSlot = (void **)(base + 0x9186990);
    *encodeSlot = (void *)WideCharToMultiByte;
    *decodeSlot = (void *)1;
    g_mainModule = (HMODULE)base;
    g_exeImageSize = (unsigned)imageSize;
    g_chatEncoding = 1;
    g_encodingGuard = 0;
    install_encoding_guard();
    assert(!g_encodingEncodeInstalled && *encodeSlot == (void *)WideCharToMultiByte);
    g_encodingGuard = 1;
    AcquireSRWLockExclusive(&g_encodingInstallLock);
    install_encoding_guard(); /* UI fallback must not wait on startup. */
    ReleaseSRWLockExclusive(&g_encodingInstallLock);
    assert(!g_encodingEncodeInstalled);
    install_encoding_guard();
    assert(g_encodingEncodeInstalled && !g_encodingDecodeInstalled && *decodeSlot == (void *)1);
    *decodeSlot = (void *)MultiByteToWideChar;
    base[0x56990a4] = 0;
    g_encodingInstallTried = 0;
    install_encoding_guard();
    assert(g_encodingDecodeInstalled && g_chatEncodingReady && !g_eventTitleReady);
    base[0x56990a4] = 0xe8;
    g_encodingInstallTried = 0;
    install_encoding_guard();
    assert(g_eventTitleReady && *decodeSlot == (void *)h_encodingDecode);
    install_encoding_guard();
    assert(*encodeSlot == (void *)h_encodingConvert && *decodeSlot == (void *)h_encodingDecode);
    assert(r_encodingConvert == WideCharToMultiByte && r_encodingDecode == MultiByteToWideChar);
    g_mainModule = NULL;
    g_exeImageSize = 0;
    g_encodingGuard = g_chatEncoding = 0;
    g_chatEncodingReady = g_eventTitleReady = 0;
    g_encodingEncodeInstalled = g_encodingDecodeInstalled = g_encodingInstallTried = 0;
    assert(VirtualFree(base, 0, MEM_RELEASE));
}

int main(void) {
    check_encoding_startup();
    check_chat_encoding();
    check_event_title();
    EncodingTraceBudget budget = {0};
    int uiSamples = 0;
    for (int i = 0; i < 10000; ++i) uiSamples += encoding_trace_admit(&budget, 0x6e907f4, 0x6fc1e1a);
    assert(uiSamples == 2);
    assert(encoding_trace_admit(&budget, 0x6e907f4, 0x6d7609a));
    assert(encoding_trace_admit(&budget, 0x6e907f4, 0x6d7609a));
    assert(!encoding_trace_admit(&budget, 0x6e907f4, 0x6d7609a));
    for (ULONG_PTR i = 1; i <= 62; ++i) assert(encoding_trace_admit(&budget, i, i));
    assert(!encoding_trace_admit(&budget, 0x100, 0x100));
    InitializeCriticalSection(&g_lock);
    g_log = tmpfile();
    assert(g_log);
    r_encodingConvert = WideCharToMultiByte;
    r_encodingDecode = MultiByteToWideChar;
    g_mainModule = GetModuleHandleW(NULL);
    g_encodingTrace = 1;
    g_encodingTraceTick = (LONG)GetTickCount();
    g_encodingTraceArmed = 1;
    for (int i = 0; i < 70; ++i) {
        check_encode(437, 0, L"\x6d4b\x8bd5", -1, 64);
        check_decode(437, 0, "??", -1, 64);
    }
    assert(g_encodingTraceWrites == 2 && g_encodingTraceReads == 2);
    check_encode(437, 0, L"\x6d4b\x8bd5", 2, 1);
    check_encode(437, 0, L"\x6d4b\x8bd5", 2, 0);
    check_encode(437, 0x80000000, L"\x6d4b\x8bd5", 2, 64);
    check_encode(936, 0, L"abc\x6d4b\x8bd5", -1, 64);
    check_encode(437, 0, L"abc", 3, 64);
    check_decode(437, 0, "??", 2, 1);
    check_decode(437, 0, "??", 2, 0);
    check_decode(437, 0x80000000, "??", 2, 64);
    check_decode(936, 0, "\xb2\xe2\xca\xd4", 4, 64);
    check_decode(437, 0, "abc", -1, 64);
    g_encodingTraceArmed = 0;
    g_chatEncodingReady = g_eventTitleReady = 1;
    check_decode(437, 0, "千海天冒险·奇迹加速", -1, 64);
    /* Exact capacity/title but a real outside-game stack must still pass through. */
    wchar_t nativeTitle[8192], wrappedTitle[8192];
    memset(nativeTitle, 0x55, sizeof(nativeTitle));
    memset(wrappedTitle, 0x55, sizeof(wrappedTitle));
    SetLastError(0x7654);
    int nativeUnits = MultiByteToWideChar(437, 0, "千海天冒险·奇迹加速", -1, nativeTitle, 8192);
    DWORD nativeError = GetLastError();
    SetLastError(0x7654);
    assert(h_encodingDecode(437, 0, "千海天冒险·奇迹加速", -1, wrappedTitle, 8192) == nativeUnits);
    assert(GetLastError() == nativeError && !memcmp(nativeTitle, wrappedTitle, sizeof(nativeTitle)));
    assert(g_eventTitleReceives == 0);
    check_encode(437, 0, L"\x6d4b\x8bd5", -1, 64);
    check_decode(437, 0, "??", -1, 64);
    assert(g_encodingTraceWrites == 2 && g_encodingTraceReads == 2);
    long logSize = ftell(g_log);
    assert(logSize > 0);
    char *logs = (char *)malloc((size_t)logSize + 1);
    assert(logs);
    rewind(g_log);
    size_t gotLog = fread(logs, 1, (size_t)logSize, g_log);
    logs[gotLog] = 0;
    int encodeLines = 0, decodeLines = 0;
    for (char *p = logs; (p = strstr(p, "encoding_trace: encode")) != NULL; ++p) ++encodeLines;
    for (char *p = logs; (p = strstr(p, "encoding_trace: decode")) != NULL; ++p) ++decodeLines;
    assert(encodeLines == 2 && decodeLines == 2);
    free(logs);
    fclose(g_log);
    g_log = NULL;
    DeleteCriticalSection(&g_lock);
    puts("PASS: API outputs/errors preserved; 10000 repeated UI conversions do not exhaust new chat origins; per-origin limits verified; no game hooks installed");
    return 0;
}
