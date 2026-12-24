#ifndef EVENT_TITLE_ENCODING_H
#define EVENT_TITLE_ENCODING_H
#include "chat-encoding.h"

/* Compatibility allowlist for the observed Boost title, not an event/content table.
 * A renamed title deliberately falls back until its source has been verified. */
static const char event_title_utf8[] = "千海天冒险·奇迹加速";

static int event_title_frames(const ULONG_PTR *frames, unsigned n, ULONG_PTR base) {
    for (unsigned i = 0; frames && i + 2 < n; ++i)
        if (frames[i] == base + 0x6e90d5e && frames[i + 1] == base + 0x6d780ee &&
            frames[i + 2] == base + 0x56990a9) return 1;
    return 0;
}

static int event_title_receive(EncodingDecode decode, const ULONG_PTR *frames, unsigned n,
                               ULONG_PTR base, UINT cp, DWORD flags, LPCCH text, int length,
                               LPWSTR out, int capacity, int original) {
    /* CP437 consumes one byte per UTF16 unit. A successful original conversion
     * of this exact size makes the bounded comparison (including NUL) safe. */
    if (!decode || cp != 437 || flags || length != -1 || !text || !out || capacity != 8192 ||
        original != sizeof(event_title_utf8) || !event_title_frames(frames, n, base) ||
        memcmp(text, event_title_utf8, sizeof(event_title_utf8))) return original;
    wchar_t scratch[64];
    DWORD error = GetLastError();
    int units = decode(CP_UTF8, MB_ERR_INVALID_CHARS, text, -1, scratch, 64);
    if (units > 0 && units <= capacity && encoding_guard_has_cjk(scratch, units))
        memcpy(out, scratch, (size_t)units * sizeof(wchar_t));
    else units = original;
    SetLastError(error);
    return units;
}
#endif
