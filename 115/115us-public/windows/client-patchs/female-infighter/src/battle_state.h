#pragma once
#include "behavior.h"
#include <cstdint>
#include <map>
#include <vector>

namespace fi115 {
class BattleSource {
public:
    virtual ~BattleSource() = default;
    virtual bool static_span(int skill, unsigned first, unsigned limit, std::vector<std::int32_t>&) const = 0;
};
struct BattleRules {
    std::int32_t capacity = 0;
    std::uint32_t idle_ms = 0;
    std::int32_t recharge_floor = 0, recharge_step = 0;
    std::map<int, int> gains, cancel_skills, rate_columns;
    // Native tension.skl static 8/10, three external static tables at
    // 100/200/300, incompletecombustion.skl static 0/1. No INI gain fallback.
    static bool read(const BattleSource&, BattleRules&);
};
class BattleState {
public:
    explicit BattleState(const BattleRules& rules) : rules_(rules) {}
    struct Snapshot {
        int value = 0;
        bool full = false, engaged = false;
        std::uint32_t last_cast = 0;
    };
    void clear();
    void tick(std::uint32_t now, bool recharge_learned);
    bool hit(int skill, int rate_percent, std::uint32_t now);
    bool preview(const Program&, unsigned vp, Form&) const;
    bool start(const Program&, unsigned vp, std::uint32_t now, Form&);
    int rate_column(int skill) const;
    const Snapshot& snapshot() const { return state_; }
    int percent() const { return rules_.capacity > 0 ? static_cast<int>(100LL * state_.value / rules_.capacity) : 0; }
    std::uint32_t idle_ms() const { return rules_.idle_ms; }
private:
    void enter(std::uint32_t now);
    const BattleRules rules_;
    Snapshot state_{};
    std::uint32_t last_recharge_ = 0;
    bool recharge_clock_ = false;
};
}
