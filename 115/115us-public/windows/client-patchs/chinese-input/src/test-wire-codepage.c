/*
 * test-wire-codepage.c —— B-1 的 ABI 前置断言（只在自测进程里跑，不碰游戏内存）。
 *
 * B-1 把线路文本码页全局钉成 65001，依赖四条 Windows 转换语义。任何一条变了，
 * 补丁点位就得重做，所以把它们写成可执行断言而不只是文档：
 *   A. CP437 表示不了 CJK ⇒ 置 lpUsedDefaultChar（这正是 0x1402232F0 返回 1 的分支）；
 *   B. CP_UTF8 + 非 NULL lpUsedDefaultChar ⇒ 不失败、且该标志保持 0；
 *   C. UTF-8 汉字的窄字节全部落在审查门 P2 的禁止区间 0x81..0xFE ⇒ P2 是必关项；
 *   D. MultiByteToWideChar(CP_UTF8, 0, 非法字节, -1) 不失败，按 U+FFFD 出 ⇒ 收包侧安全；
 *   E. UTF-8 不含 0x00 ⇒ 转换器用 cchWideChar/cchMultiByte = -1 的定长语义仍然成立。
 */
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <string.h>

static int failures;

static void check(int ok, const char *what) {
    if (!ok) {
        printf("FAIL: %s (LastError=%lu)\n", what, (unsigned long)GetLastError());
        failures++;
    }
}

/* 0x1402232F0 里 P2 的谓词：lea eax,[rdx+0x7f]; cmp al,0x7d; jbe reject */
static int p2_rejects(unsigned char b) {
    unsigned char shifted = (unsigned char)(b + 0x7F);
    return shifted <= 0x7D;
}

int main(void) {
    const wchar_t *name = L"哥布林弓箭手"; /* 用户截图里的角色名：6 个 CJK，UTF-8 = 18 字节 */
    const int units = (int)lstrlenW(name);
    const int cjkBytes = units * 3;

    /* A. CP437：塌成 ? 且置 used 标志 */
    char narrow[64];
    memset(narrow, 0, sizeof(narrow));
    BOOL used437 = FALSE;
    int n437 = WideCharToMultiByte(437, 0, name, -1, narrow, (int)sizeof(narrow) - 1, NULL, &used437);
    check(n437 == units + 1, "CP437 writes one byte per unit plus terminator");
    check(used437 == TRUE, "CP437 sets lpUsedDefaultChar for CJK");
    check(narrow[0] == '?' && narrow[units - 1] == '?', "CP437 replaces every CJK with '?'");

    /* B. CP_UTF8：成功、used 标志不动、字节是真正的 UTF-8 */
    char utf8[64];
    memset(utf8, 0, sizeof(utf8));
    BOOL usedUtf8 = FALSE;
    SetLastError(0);
    int nUtf = WideCharToMultiByte(CP_UTF8, 0, name, -1, utf8, (int)sizeof(utf8) - 1, NULL, &usedUtf8);
    check(nUtf == cjkBytes + 1, "CP_UTF8 writes three bytes per CJK plus terminator");
    check(usedUtf8 == FALSE, "CP_UTF8 leaves lpUsedDefaultChar untouched");
    check((utf8[0] & 0xF0) == 0xE0 && (utf8[1] & 0xC0) == 0x80, "CP_UTF8 emits 3-byte lead + continuation");
    check(memchr(utf8, 0, (size_t)cjkBytes) == NULL, "UTF-8 payload contains no NUL (length -1 is safe)");

    /* C. P2 必须关：UTF-8 汉字的每个窄字节都落在 0x81..0xFE */
    int rejected = 0;
    for (int i = 0; i < cjkBytes; i++)
        if (p2_rejects((unsigned char)utf8[i])) rejected++;
    check(rejected == cjkBytes, "every UTF-8 CJK byte trips the 0x81..0xFE rule");
    check(!p2_rejects('A') && !p2_rejects('0') && !p2_rejects(' '), "ASCII passes the same rule");
    check(p2_rejects(0x81) && p2_rejects(0xBF) && p2_rejects(0xE9) && !p2_rejects(0x80) &&
              !p2_rejects(0xFF), "the rule covers exactly 0x81..0xFE");

    /* D. 收包侧：非法字节不失败，出 U+FFFD */
    const char bad[] = "\xFF\xFE\x80" "abc";
    WCHAR wide[32];
    memset(wide, 0, sizeof(wide));
    SetLastError(0);
    int nWide = MultiByteToWideChar(CP_UTF8, 0, bad, -1, wide, 32);
    check(nWide > 0, "CP_UTF8 decode of invalid bytes does not fail when flags=0");
    check(wide[0] == 0xFFFD && wide[1] == 0xFFFD && wide[2] == 0xFFFD, "invalid bytes become U+FFFD");
    check(wide[3] == L'a' && wide[4] == L'b' && wide[5] == L'c', "ASCII survives the same decode");

    /* E. 反向：U+FFFD 是合法 UTF-8，服务端必须显式拒绝，否则问号名会静默入库 */
    char round[16];
    memset(round, 0, sizeof(round));
    const wchar_t replacement[] = {0xFFFD, 0};
    int nRep = WideCharToMultiByte(CP_UTF8, 0, replacement, -1, round, (int)sizeof(round) - 1, NULL, NULL);
    check(nRep == 4, "U+FFFD encodes to 3 bytes plus terminator");
    check(round[0] == '\xEF' && round[1] == '\xBF' && round[2] == '\xBD', "U+FFFD is valid UTF-8");

    if (failures) {
        printf("test-wire-codepage: %d assertion(s) failed\n", failures);
        return 1;
    }
    printf("PASS: CP437 rejects CJK while CP_UTF8 succeeds without the default-char flag; "
           "the 0x81..0xFE rule must be neutralized for UTF-8 names; invalid bytes decode to "
           "U+FFFD instead of failing; U+FFFD is valid UTF-8 so the server must reject it\n");
    return 0;
}
