#include <assert.h>
#include <stdio.h>
#include <windows.h>
#include "result-char.h"
#include "encoding-guard.h"
int main(void) {
    ResultChar s = {0};
    wchar_t out[257] = {0};
    const wchar_t word[] = {0x6d4b, 0x8bd5};
    assert(result_char_capture(&s, word, 2));
    assert(result_char_take(&s, out) == 2 && !memcmp(word, out, sizeof(word)));
    assert(result_char_take(&s, out) == 0); /* duplicate END */
    assert(result_char_capture(&s, word, 2));
    result_char_native(&s, word[0]); result_char_native(&s, word[1]);
    assert(result_char_take(&s, out) == 0); /* native output wins */
    assert(result_char_capture(&s, word, 2));
    result_char_native(&s, word[0]);
    assert(result_char_take(&s, out) == 0); /* partial: don't duplicate prefix */
    assert(result_char_capture(&s, word, 2));
    result_char_native(&s, L'x');
    assert(result_char_take(&s, out) == 0);
    assert(result_char_capture(&s, word, 2));
    result_char_reset(&s); /* focus loss / new composition */
    assert(result_char_take(&s, out) == 0);
    assert(result_char_capture(&s, word, 2));
    assert(!result_char_capture(&s, word, 2));
    assert(result_char_take(&s, out) == 0); /* ambiguous multiple commits */
    assert(!result_char_capture(&s, L"\r", 1));
    assert(result_char_take(&s, out) == 0); /* never synthesize hotkeys */
    assert(!result_char_capture(&s, word, 257));
    assert(result_char_take(&s, out) == 0);
    wchar_t longword[256];
    for (unsigned i = 0; i < 256; ++i) longword[i] = 0x6d4b;
    assert(result_char_capture(&s, longword, 256));
    assert(result_char_take(&s, out) == 256);
    BOOL used = FALSE;
    int bytes = WideCharToMultiByte(437, 0, L"\x6d4b\x8bd5", -1, NULL, 0, NULL, &used);
    assert(bytes > 0 && used);
    bytes = encoding_guard_retry(WideCharToMultiByte, L"\x6d4b\x8bd5", -1, &used, bytes);
    assert(bytes == 5 && !used);
    used = FALSE;
    bytes = WideCharToMultiByte(437, 0, L"abc", -1, NULL, 0, NULL, &used);
    assert(encoding_guard_retry(WideCharToMultiByte, L"abc", -1, &used, bytes) == 4 && !used);
    const wchar_t mixed[] = {0x6d4b, 0xd83d, 0xde00, 0};
    used = FALSE;
    bytes = WideCharToMultiByte(437, 0, mixed, -1, NULL, 0, NULL, &used);
    assert(used);
    assert(encoding_guard_retry(WideCharToMultiByte, mixed, -1, &used, bytes) == bytes && used);
    assert(!encoding_guard_has_cjk(L"abc", -1));
    puts("PASS: native CP437 rejects Chinese; bounded CP936 fallback accepts it; ASCII unchanged; unsupported mixed text still rejected");
    puts("PASS: commit, native output, duplicate END, focus loss, ambiguity, controls, bounds");
    return 0;
}
