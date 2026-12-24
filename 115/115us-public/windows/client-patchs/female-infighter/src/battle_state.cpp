#include "battle_state.h"
#include <algorithm>
#include <limits>

namespace fi115 {
namespace {
bool pairs(const std::vector<std::int32_t>& values, std::map<int, int>& out, bool zero) {
    if (values.empty() || values.size() % 2) return false;
    for (std::size_t i = 0; i < values.size(); i += 2) {
        if (values[i] <= 0 || values[i + 1] < (zero ? 0 : 1) || !out.emplace(values[i], values[i + 1]).second) return false;
    }
    return true;
}
bool enhanced_program(const Program& program) {
    // Whole enhanced programs are explicit; the ordinary phase fallback
    // cannot establish that this skill actually has a frenzy form.
    for (std::size_t i = 0; i < program.count; ++i)
        if (std::string_view(program.fields[i].key) == "aggr.phase0" && *program.fields[i].value) return true;
    return false;
}
}
bool BattleRules::read(const BattleSource& source, BattleRules& out) {
    BattleRules candidate;
    std::vector<std::int32_t> base, charge, gains, cancel, rates;
    if (!source.static_span(285, 0, 15, base) || base.size() != 15 ||
        !source.static_span(310, 0, 2, charge) || charge.size() != 2 ||
        !source.static_span(285, 100, 100, gains) ||
        !source.static_span(285, 200, 100, cancel) ||
        !source.static_span(285, 300, 100, rates) ||
        gains.size() >= 100 || cancel.size() >= 100 || rates.size() >= 100 ||
        !pairs(gains, candidate.gains, false) || !pairs(cancel, candidate.cancel_skills, true) ||
        !pairs(rates, candidate.rate_columns, true)) return false;
    if (base[10] <= 0 || base[8] <= 0 || charge[0] < 0 || charge[0] > base[10] || charge[1] <= 0) return false;
    candidate.capacity = base[10];
    candidate.idle_ms = static_cast<std::uint32_t>(base[8]);
    candidate.recharge_floor = charge[0];
    candidate.recharge_step = charge[1];
    for (const auto& rate : candidate.rate_columns)
        if (!candidate.gains.count(rate.first)) return false;
    out = std::move(candidate);
    return true;
}
void BattleState::clear() {
    state_ = {};
    last_recharge_ = 0;
    recharge_clock_ = false;
}
void BattleState::enter(std::uint32_t now) {
    state_.value = rules_.capacity;
    state_.full = true;
    state_.engaged = false;
    state_.last_cast = now;
}
void BattleState::tick(std::uint32_t now, bool learned) {
    // v1.2 on_try clears only after a frenzy cast, strictly after idle_ms.
    if (state_.full && state_.engaged && now - state_.last_cast > rules_.idle_ms) state_ = {};
    if (!learned) { recharge_clock_ = false; return; }
    // 100 ms is the author's callback throttle, not a second gameplay table.
    // Do not replay missed ticks after a stalled frame or room transition.
    if (recharge_clock_ && now - last_recharge_ < 100) return;
    recharge_clock_ = true;
    last_recharge_ = now;
    if (state_.full) return;
    const auto value = static_cast<std::int64_t>(std::max(state_.value, rules_.recharge_floor)) + rules_.recharge_step;
    if (value >= rules_.capacity) enter(now);
    else state_.value = static_cast<int>(value);
}
bool BattleState::hit(int skill, int rate_percent, std::uint32_t now) {
    const auto gain = rules_.gains.find(skill);
    if (state_.full || gain == rules_.gains.end()) return false;
    // v1.2 uses 100 when the native rate column is nonpositive.
    if (rate_percent <= 0) rate_percent = 100;
    const auto value = static_cast<std::int64_t>(state_.value) +
        static_cast<std::int64_t>(gain->second) * rate_percent / 100;
    if (value >= rules_.capacity) enter(now);
    else state_.value = static_cast<int>(value);
    return true;
}
int BattleState::rate_column(int skill) const {
    const auto column = rules_.rate_columns.find(skill);
    return column == rules_.rate_columns.end() ? -1 : column->second;
}
bool BattleState::preview(const Program& p, unsigned vp, Form& out) const {
    return !p.passive && select_form(vp, state_.full && enhanced_program(p), out);
}
bool BattleState::start(const Program& p, unsigned vp, std::uint32_t now, Form& out) {
    if (p.passive || vp > 2) return false;
    // v1.2 AccelDrive fills tension before choosing the cast's form.
    if (p.id == 315 && !state_.full) enter(now);
    if (!preview(p, vp, out)) return false;
    state_.last_cast = now;
    const bool enhanced = static_cast<unsigned>(out) % 2 != 0;
    // First BrutalCombination VP2 frenzy cast leaves the unused charge
    // untouched. Once engaged, subsequent casts cannot undo engagement.
    if (enhanced && !(p.id == 311 && vp == 2 && !state_.engaged)) state_.engaged = true;
    return true;
}
}
