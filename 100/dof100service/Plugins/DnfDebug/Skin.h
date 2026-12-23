#pragma once
// 直接读取玩家客户端 ImagePacks2 里的原版界面图（只读，不修改、不随插件分发），供面板拼窗口用。
// 只在界面线程启动时解一次；读不到时返回空图，面板改用纯色块，功能不受影响。
#include <objidl.h>
#include <gdiplus.h>
#include <vector>
#pragma comment(lib, "gdiplus.lib")
#pragma comment(lib, "msimg32.lib")

namespace skin {
struct Sprite { int w = 0, h = 0; std::vector<uint32_t> bits; Gdiplus::Bitmap* image = nullptr; };
enum { MACHINE = 1000 }; // 分解机贴图编号从这里起，其余是通用窗口图编号
static std::vector<std::pair<int, Sprite>> sprites;

// 标准 zlib 解压，输出长度必须与预期一致。
struct Inflate {
    const uint8_t* p; const uint8_t* end; uint32_t acc = 0; int cnt = 0; bool bad = false;
    struct Tree { uint16_t count[16], sym[288]; };
    int bits(int n) {
        while (cnt < n) { if (p >= end) { bad = true; return 0; } acc |= (uint32_t)*p++ << cnt; cnt += 8; }
        int v = (int)(acc & ((1u << n) - 1)); acc >>= n; cnt -= n; return v;
    }
    static void build(Tree& t, const uint8_t* len, int n) {
        memset(t.count, 0, sizeof(t.count)); for (int i = 0; i < n; ++i) ++t.count[len[i]];
        t.count[0] = 0; uint16_t off[16] = {}; for (int i = 1; i < 16; ++i) off[i] = (uint16_t)(off[i - 1] + t.count[i - 1]);
        for (int i = 0; i < n; ++i) if (len[i]) t.sym[off[len[i]]++] = (uint16_t)i;
    }
    int symbol(const Tree& t) {
        int code = 0, first = 0, index = 0;
        for (int l = 1; l < 16; ++l) { code |= bits(1); if (bad) return -1; int c = t.count[l]; if (code - c < first) return t.sym[index + code - first]; index += c; first = (first + c) << 1; code <<= 1; }
        bad = true; return -1;
    }
    bool run(std::vector<uint8_t>& out, size_t want) {
        static const uint16_t lb[29] = { 3,4,5,6,7,8,9,10,11,13,15,17,19,23,27,31,35,43,51,59,67,83,99,115,131,163,195,227,258 }, db[30] = { 1,2,3,4,5,7,9,13,17,25,33,49,65,97,129,193,257,385,513,769,1025,1537,2049,3073,4097,6145,8193,12289,16385,24577 };
        static const uint8_t le[29] = { 0,0,0,0,0,0,0,0,1,1,1,1,2,2,2,2,3,3,3,3,4,4,4,4,5,5,5,5,0 }, order[19] = { 16,17,18,0,8,7,9,6,10,5,11,4,12,3,13,2,14,1,15 };
        if (end - p < 6 || (p[0] & 15) != 8 || ((p[0] << 8 | p[1]) % 31) || (p[1] & 32)) return false;
        p += 2; out.clear(); out.reserve(want);
        for (int last = 0; !last && !bad;) {
            last = bits(1); int type = bits(2);
            if (type == 0) {
                acc = 0; cnt = 0; if (end - p < 4) return false;
                size_t n = p[0] | p[1] << 8; p += 4; if ((size_t)(end - p) < n || out.size() + n > want) return false;
                out.insert(out.end(), p, p + n); p += n; continue;
            }
            if (type == 3) return false;
            uint8_t len[320] = {}; int nl = 288, nd = 30; Tree a, b;
            if (type == 1) { for (int i = 0; i < 288; ++i) len[i] = i < 144 ? 8 : i < 256 ? 9 : i < 280 ? 7 : 8; for (int i = 0; i < 30; ++i) len[288 + i] = 5; }
            else {
                nl = bits(5) + 257; nd = bits(5) + 1; int nc = bits(4) + 4; if (bad || nl > 286 || nd > 30) return false;
                uint8_t cl[19] = {}; for (int i = 0; i < nc; ++i) cl[order[i]] = (uint8_t)bits(3); build(a, cl, 19);
                for (int i = 0; i < nl + nd;) {
                    int s = symbol(a); if (bad) return false;
                    if (s < 16) { len[i++] = (uint8_t)s; continue; }
                    int v = 0, r; if (s == 16) { if (!i) return false; v = len[i - 1]; r = 3 + bits(2); } else r = s == 17 ? 3 + bits(3) : 11 + bits(7);
                    if (i + r > nl + nd) return false; while (r--) len[i++] = (uint8_t)v;
                }
            }
            build(a, len, nl); build(b, len + nl, nd);
            for (;;) {
                int s = symbol(a); if (bad) return false;
                if (s == 256) break;
                if (s < 256) { if (out.size() >= want) return false; out.push_back((uint8_t)s); continue; }
                s -= 257; if (s >= 29) return false; int n = lb[s] + bits(le[s]);
                int d = symbol(b); if (bad || d >= 30) return false; size_t dist = db[d] + bits(d < 4 ? 0 : d / 2 - 1);
                if (bad || dist > out.size() || out.size() + n > want) return false;
                while (n--) out.push_back(out[out.size() - dist]);
            }
        }
        return !bad && out.size() == want;
    }
};
static uint32_t u32(const std::vector<uint8_t>& b, size_t at) { uint32_t v = 0; if (at + 4 <= b.size()) memcpy(&v, &b[at], 4); return v; }
static bool read_at(HANDLE h, uint32_t off, void* to, uint32_t n) {
    LARGE_INTEGER pos; pos.QuadPart = off; DWORD got = 0;
    return SetFilePointerEx(h, pos, nullptr, FILE_BEGIN) && ReadFile(h, to, n, &got, nullptr) && got == n;
}
static bool load_img(HANDLE h, uint32_t off, uint32_t size, int base, const std::vector<int>& want) {
    if (size < 32 || size > 32u << 20) return false;
    std::vector<uint8_t> b(size); if (!read_at(h, off, b.data(), size) || memcmp(b.data(), "Neople Img File", 15) || u32(b, 24) != 2) return false;
    uint32_t n = u32(b, 28); if (n > 5000) return false;
    struct Head { uint32_t type, comp, w, h, size; }; std::vector<Head> heads; size_t at = 32;
    for (uint32_t i = 0; i < n; ++i) {
        Head x = { u32(b, at) }; if (x.type == 17) at += 8; else { x.comp = u32(b, at + 4); x.w = u32(b, at + 8); x.h = u32(b, at + 12); x.size = u32(b, at + 16); at += 36; }
        heads.push_back(x);
    }
    for (uint32_t i = 0; i < n; ++i) {
        const Head& x = heads[i]; if (x.type == 17) continue;
        if ((x.type != 14 && x.type != 16) || !x.w || !x.h || x.w > 2048 || x.h > 2048) return false;
        size_t raw = (size_t)x.w * x.h * (x.type == 16 ? 4 : 2), len = x.comp == 5 ? raw : x.size;
        if (at > b.size() || len > b.size() - at) return false;
        if (std::find(want.begin(), want.end(), (int)i) != want.end()) {
            std::vector<uint8_t> d; Sprite s; s.w = (int)x.w; s.h = (int)x.h;
            if (x.comp == 5) d.assign(b.begin() + at, b.begin() + at + len);
            else { Inflate z{ &b[at], b.data() + at + len }; if (x.comp != 6 || !z.run(d, raw)) return false; }
            s.bits.resize((size_t)x.w * x.h);
            if (x.type == 16) memcpy(s.bits.data(), d.data(), raw);
            else for (size_t k = 0; k < s.bits.size(); ++k) {
                uint32_t v = d[k * 2] | d[k * 2 + 1] << 8, r = v >> 10 & 31, g = v >> 5 & 31, c = v & 31;
                s.bits[k] = (v >> 15 ? 0xFF000000u : 0) | (r << 3 | r >> 2) << 16 | (g << 3 | g >> 2) << 8 | (c << 3 | c >> 2);
            }
            sprites.push_back({ base + (int)i, std::move(s) });
        }
        at += len;
    }
    return true;
}
static bool load(const std::wstring& client) {
    ULONG_PTR token; Gdiplus::GdiplusStartupInput in; if (Gdiplus::GdiplusStartup(&token, &in, nullptr) != Gdiplus::Ok) return false;
    HANDLE h = CreateFileW((client + L"\\ImagePacks2\\sprite_interface.NPK").c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;
    uint8_t key[256]; memset(key, 0, 256); const char* head = "puchikon@neople dungeon and fighter "; size_t hn = strlen(head);
    for (size_t i = 0; i < 255; ++i) key[i] = i < hn ? head[i] : "DNF"[(i - hn) % 3];
    char magic[16]; uint32_t n = 0; int found = 0;
    if (read_at(h, 0, magic, 16) && !memcmp(magic, "NeoplePack_Bill", 15) && read_at(h, 16, &n, 4) && n < 100000) {
        std::vector<uint8_t> t((size_t)n * 264);
        if (n && read_at(h, 20, t.data(), n * 264)) for (uint32_t i = 0; i < n; ++i) {
            char name[257] = {}; for (int k = 0; k < 256; ++k) name[k] = (char)(t[i * 264 + 8 + k] ^ key[k]);
            if (!strcmp(name, "sprite/interface/windowcommon.img")) found += load_img(h, u32(t, i * 264), u32(t, i * 264 + 4), 0, { 12, 13, 14, 29, 30, 31, 42, 43, 46, 47, 191, 192, 358, 359, 360, 374, 375, 451 });
            else if (!strcmp(name, "sprite/interface/disjointshopwindow.img")) found += load_img(h, u32(t, i * 264), u32(t, i * 264 + 4), MACHINE, { 1, 2, 3, 5 });
        }
    }
    CloseHandle(h);
    for (auto& s : sprites) s.second.image = new Gdiplus::Bitmap(s.second.w, s.second.h, s.second.w * 4, PixelFormat32bppARGB, (BYTE*)s.second.bits.data());
    return found == 2;
}
struct Cut { int l, t, r, b; };
// 每种图按用到的尺寸只缩放一次，之后直接贴图，重画才不会卡。只有界面线程使用。
struct Cached { int id, w, h, scale; HBITMAP bmp; };
static std::vector<Cached> cache;
static void clear_cache(void) { for (auto& c : cache) DeleteObject(c.bmp); cache.clear(); }
static HBITMAP render(Sprite& s, int w, int h, const Cut& cut, int scale, const Cut& crop) {
    BITMAPINFO bi{}; bi.bmiHeader = { sizeof(BITMAPINFOHEADER), w, -h, 1, 32, BI_RGB }; void* bits = nullptr;
    HBITMAP bmp = CreateDIBSection(nullptr, &bi, DIB_RGB_COLORS, &bits, nullptr, 0); if (!bmp) return nullptr;
    memset(bits, 0, (size_t)w * h * 4);
    Gdiplus::Bitmap target(w, h, w * 4, PixelFormat32bppPARGB, (BYTE*)bits); Gdiplus::Graphics g(&target);
    g.SetInterpolationMode(Gdiplus::InterpolationModeHighQualityBilinear); g.SetPixelOffsetMode(Gdiplus::PixelOffsetModeHalf);
    Gdiplus::ImageAttributes attr; attr.SetWrapMode(Gdiplus::WrapModeTileFlipXY);
    auto z = [&](int v) { return MulDiv(v, scale, 96); };
    int sx[4] = { crop.l, crop.l + cut.l, s.w - crop.r - cut.r, s.w - crop.r }, sy[4] = { crop.t, crop.t + cut.t, s.h - crop.b - cut.b, s.h - crop.b };
    int dx[4] = { 0, z(cut.l), w - z(cut.r), w }, dy[4] = { 0, z(cut.t), h - z(cut.b), h };
    for (int y = 0; y < 3; ++y) for (int x = 0; x < 3; ++x) if (sx[x + 1] > sx[x] && sy[y + 1] > sy[y] && dx[x + 1] > dx[x] && dy[y + 1] > dy[y])
        g.DrawImage(s.image, Gdiplus::Rect(dx[x], dy[y], dx[x + 1] - dx[x], dy[y + 1] - dy[y]), sx[x], sy[y], sx[x + 1] - sx[x], sy[y + 1] - sy[y], Gdiplus::UnitPixel, &attr);
    g.Flush(Gdiplus::FlushIntentionSync); return bmp;
}
// 九宫格绘制：四角按界面倍率缩放，中间拉伸。crop 用来去掉窗口框外的阴影。
static bool draw(HDC dc, int id, const RECT& to, const Cut& cut = {}, int scale = 96, const Cut& crop = {}) {
    int w = to.right - to.left, h = to.bottom - to.top; HBITMAP bmp = nullptr; if (w <= 0 || h <= 0) return false;
    for (auto& c : cache) if (c.id == id && c.w == w && c.h == h && c.scale == scale) { bmp = c.bmp; break; }
    if (!bmp) {
        for (auto& e : sprites) if (e.first == id && e.second.image) bmp = render(e.second, w, h, cut, scale, crop);
        if (!bmp) return false;
        if (cache.size() >= 200) clear_cache();
        cache.push_back({ id, w, h, scale, bmp });
    }
    HDC from = CreateCompatibleDC(dc); HGDIOBJ old = SelectObject(from, bmp);
    BLENDFUNCTION bf = { AC_SRC_OVER, 0, 255, AC_SRC_ALPHA }; AlphaBlend(dc, to.left, to.top, w, h, from, 0, 0, w, h, bf);
    SelectObject(from, old); DeleteDC(from); return true;
}
} // namespace skin
