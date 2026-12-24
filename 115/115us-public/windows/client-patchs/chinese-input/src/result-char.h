#ifndef RESULT_CHAR_H
#define RESULT_CHAR_H
#include <wchar.h>
#include <string.h>
/* One transaction per UI thread/window. No posted messages or guessed wParam. */
typedef struct ResultChar {
    wchar_t text[257];
    unsigned length, native_count;
    int conflict;
} ResultChar;
static void result_char_reset(ResultChar *s) { memset(s, 0, sizeof(*s)); }
static int result_char_capture(ResultChar *s, const wchar_t *text, unsigned n) {
    if (!n || n > 256 || s->length) { s->conflict = 1; return 0; }
    for (unsigned i = 0; i < n; ++i)
        if (text[i] < 0x20 || text[i] == 0x7f) { s->conflict = 1; return 0; }
    memcpy(s->text, text, n * sizeof(*text));
    s->length = n;
    return 1;
}
static void result_char_native(ResultChar *s, wchar_t ch) {
    if (!s->length) return;
    if (s->native_count >= s->length || s->text[s->native_count] != ch)
        s->conflict = 1;
    else ++s->native_count;
}
/* Native output wins; partial/mismatched output fails closed. */
static unsigned result_char_take(ResultChar *s, wchar_t *out) {
    unsigned n = (!s->conflict && !s->native_count) ? s->length : 0;
    if (n) memcpy(out, s->text, n * sizeof(*out));
    result_char_reset(s);
    return n;
}
#endif
