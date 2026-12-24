#ifndef CHAT_ENCODING_H
#define CHAT_ENCODING_H
#include "encoding-guard.h"
typedef int (WINAPI *EncodingDecode)(UINT,DWORD,LPCCH,int,LPWSTR,int);

static int chat_encoding_frames(const ULONG_PTR *frames, unsigned n, ULONG_PTR base, int sending) {
    ULONG_PTR api = base + (sending ? 0x6e907f4 : 0x6e90d5e);
    ULONG_PTR codec = base + (sending ? 0x6d7609a : 0x6d780ee);
    ULONG_PTR chat = base + (sending ? 0x601028f : 0x530b05b);
    for (unsigned i = 0; i + 2 < n; ++i)
        if (frames[i] == api && frames[i + 1] == codec && frames[i + 2] == chat) return 1;
    return 0;
}

/* Convert into scratch first: failure must preserve the native buffer. */
static int chat_encoding_send(EncodingConvert convert, LPCWCH text, int length,
                              LPSTR out, int capacity, int original) {
    if (!out || capacity <= 0 || original <= 0 || !encoding_guard_has_cjk(text, length)) return original;
    char scratch[2048];
    BOOL used = FALSE;
    int n = convert(936, WC_NO_BEST_FIT_CHARS, text, length, scratch, sizeof(scratch), NULL, &used);
    /* The observed chat reader accepts fewer than 256 payload bytes. */
    if (n <= 0 || used || n > capacity || (length == -1 && n > 256)) return original;
    memcpy(out, scratch, (size_t)n);
    return n;
}

static int chat_encoding_receive(EncodingDecode decode, EncodingConvert encode,
                                 LPCCH text, int length, LPWSTR out, int capacity, int original) {
    if (!text || !out || capacity <= 0 || original <= 0 || length == 0 || length < -1 || length > 512)
        return original;
    int bytes = length, high = 0;
    if (bytes == -1) {
        bytes = 0;
        while (bytes < 512 && text[bytes]) ++bytes;
        if (bytes == 512) return original;
        ++bytes;
    }
    for (int i = 0; i < bytes; ++i) if ((BYTE)text[i] >= 128) high = 1;
    if (!high) return original;
    wchar_t scratch[512];
    int n = decode(936, MB_ERR_INVALID_CHARS, text, length, scratch, 512);
    if (n <= 0 || n > capacity || !encoding_guard_has_cjk(scratch, n)) return original;
    char roundtrip[1024];
    BOOL used = FALSE;
    int back = encode(936, WC_NO_BEST_FIT_CHARS, scratch, n, roundtrip, sizeof(roundtrip), NULL, &used);
    if (used || back != bytes || memcmp(text, roundtrip, (size_t)bytes)) return original;
    memcpy(out, scratch, (size_t)n * sizeof(wchar_t));
    return n;
}
#endif
