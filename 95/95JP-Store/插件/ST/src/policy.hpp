#pragma once
#include <cstdint>
namespace st {
// Pure input policy. Each chord requires a release before another attempt.
struct Keys { bool alt, ctrl, shift; unsigned arrows; };
struct Policy {
    bool latched = false;
    std::uint64_t last = 0;
    bool attempted = false;
    int poll(Keys k, bool foreground, std::uint64_t now, unsigned cooldown) {
        unsigned a = k.arrows & 15u;
        bool chord = foreground && k.alt && !k.ctrl && !k.shift && a;
        if (!chord) { latched = false; return -1; }
        if (latched) return -1;
        latched = true;
        if ((a & (a - 1u)) != 0) return -1;
        if (attempted && now - last < cooldown) return -1;
        attempted = true; last = now;
        for (int d=0; d<4; ++d) if (a == (1u << d)) return d;
        return -1;
    }
};
constexpr unsigned mask_for(int d) { return d==0?4u:d==1?1u:d==2?2u:d==3?8u:0u; }
constexpr bool eligible(int dir, int state, bool pending, unsigned exits,
                        bool canPass, bool hasGate, bool active, bool gatePass) {
    return dir>=0 && dir<4 && (state==4 || state==7) && !pending &&
           (exits & mask_for(dir)) && canPass && hasGate && active && gatePass;
}
}
