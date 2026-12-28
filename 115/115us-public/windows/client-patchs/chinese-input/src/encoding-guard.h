#ifndef ENCODING_GUARD_H
#define ENCODING_GUARD_H
/* Only the verified edit-insert length query may use this fallback. */
static int encoding_guard_has_cjk(const wchar_t *text, int length) {
    if (!text || length == 0 || length < -1 || length > 1024) return 0;
    int cjk = 0;
    for (int i = 0; i < (length == -1 ? 1024 : length); ++i) {
        unsigned ch = text[i];
        if (!ch) return cjk;
        if ((ch >= 0x3400 && ch <= 0x9fff) || (ch >= 0xf900 && ch <= 0xfaff)) cjk = 1;
    }
    return length == -1 ? 0 : cjk;
}
typedef int (WINAPI *EncodingConvert)(UINT,DWORD,LPCWCH,int,LPSTR,int,LPCCH,LPBOOL);
static int encoding_guard_retry(EncodingConvert convert, LPCWCH text, int length,
                                LPBOOL used, int original) {
    if (original <= 0 || !used || !*used || !encoding_guard_has_cjk(text, length)) return original;
    BOOL replacement = FALSE;
    int result = convert(936, 0, text, length, NULL, 0, NULL, &replacement);
    if (result > 0 && !replacement) {
        *used = FALSE;
        return result;
    }
    return original;
}
#endif
