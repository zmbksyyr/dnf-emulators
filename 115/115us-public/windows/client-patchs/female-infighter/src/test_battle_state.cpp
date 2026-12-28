#include "battle_state.h"
#include <cassert>
#include <tuple>

using namespace fi115;
namespace {
struct Source : BattleSource {
    std::map<std::pair<int, unsigned>, std::vector<std::int32_t>> rows{
        {{285, 0}, {100, 0, 120, 150, 100, 1, 100, 1, 5000, 10, 10000, 0, 1, 0, 1}},
        {{310, 0}, {3000, 200}},
        {{285, 100}, {286, 94, 308, 58, 312, 238}},
        {{285, 200}, {297, 0, 311, 0}},
        {{285, 300}, {308, 8, 312, 11}}
    };
    bool static_span(int id, unsigned first, unsigned limit, std::vector<std::int32_t>& out) const override {
        const auto row = rows.find({id, first});
        if (row == rows.end() || row->second.size() > limit) return false;
        out = row->second;
        return true;
    }
};
constexpr Field normal_fields[] = {{"phase0", "1,-1,0,0"}, {"aggr.phase0", "2,-1,0,0"}};
constexpr Program normal{286, 141, false, normal_fields, 2};
constexpr Program vp_free{311, 161, false, normal_fields, 2};
constexpr Program awakening{315, 165, false, normal_fields, 2};
constexpr Program utility{288, 143, false, normal_fields, 1};
}
int main() {
    Source source;
    BattleRules rules;
    assert(BattleRules::read(source, rules));
    assert(rules.capacity == 10000 && rules.idle_ms == 5000 && rules.rate_columns.at(312) == 11);
    const auto old = rules;
    source.rows[{285, 100}].push_back(5);
    assert(!BattleRules::read(source, rules) && rules.gains == old.gains);
    source.rows[{285, 100}].pop_back();
    source.rows[{285, 100}].insert(source.rows[{285, 100}].end(), {286, 99});
    assert(!BattleRules::read(source, rules) && rules.capacity == 10000);
    source.rows[{285, 100}].resize(6);
    const auto complete_gains = source.rows[{285, 100}];
    source.rows[{285, 100}].clear();
    for (int id = 1; id <= 50; ++id) source.rows[{285, 100}].insert(source.rows[{285, 100}].end(), {id, 1});
    assert(!BattleRules::read(source, rules)); // No silent acceptance of a full bounded read.
    source.rows[{285, 100}] = complete_gains;
    source.rows[{285, 0}][10] = 0;
    assert(!BattleRules::read(source, rules));
    source.rows[{285, 0}][10] = 10000;
    BattleState state(rules);
    Form form = Form::Enhanced;
    assert(state.preview(normal, 0, form) && form == Form::Base);
    assert(!state.hit(999, 100, 0));
    assert(state.hit(286, 100, 0) && state.snapshot().value == 94);
    assert(state.hit(308, 150, 0) && state.snapshot().value == 181);
    assert(state.hit(308, 0, 0) && state.snapshot().value == 239);
    state.tick(10, false);
    assert(state.snapshot().value == 239);
    state.tick(10, true);
    assert(state.snapshot().value == 3200);
    state.tick(10, true);
    state.tick(109, true);
    assert(state.snapshot().value == 3200);
    state.tick(110, true);
    assert(state.snapshot().value == 3400);
    // A stalled callback contributes once, and never a burst of missed ticks.
    state.tick(100000, true);
    assert(state.snapshot().value == 3600);
    assert(state.hit(286, INT32_MAX, 100000) && state.snapshot().full && state.snapshot().value == 10000);
    state.tick(200000, false);
    assert(state.snapshot().full && !state.snapshot().engaged);
    assert(state.preview(normal, 2, form) && form == Form::VP2Enhanced);
    assert(state.start(utility, 0, 200000, form) && form == Form::Base && !state.snapshot().engaged);
    assert(state.start(vp_free, 2, 200001, form) && form == Form::VP2Enhanced && !state.snapshot().engaged);
    state.tick(300000, false);
    assert(state.snapshot().full);
    assert(state.start(normal, 0, 300000, form) && form == Form::Enhanced && state.snapshot().engaged);
    state.tick(305000, false);
    assert(state.snapshot().full);
    // Another cast refreshes the idle clock, including a utility cast.
    assert(state.start(utility, 0, 305000, form));
    state.tick(310000, false);
    assert(state.snapshot().full);
    state.tick(310001, false);
    assert(!state.snapshot().full && state.snapshot().value == 0);
    assert(!state.start(awakening, 3, 0, form) && !state.snapshot().full);
    assert(state.start(awakening, 0, UINT32_MAX - 9, form) && state.snapshot().full);
    state.tick(4990, false); // unsigned elapsed = 5000
    assert(state.snapshot().full);
    state.tick(4991, false);
    assert(!state.snapshot().full);
    state.clear();
    assert(state.snapshot().value == 0 && !state.snapshot().engaged);
    // Prove that the executor follows changed PVF values, not old constants.
    source.rows[{285, 0}][8] = 13;
    source.rows[{285, 0}][10] = 150;
    source.rows[{310, 0}] = {20, 70};
    source.rows[{285, 100}][1] = 11;
    assert(BattleRules::read(source, rules));
    BattleState altered(rules);
    assert(altered.hit(286, 100, 0) && altered.snapshot().value == 11);
    altered.tick(0, true);
    assert(altered.snapshot().value == 90);
    altered.tick(100, true);
    assert(altered.snapshot().full && altered.snapshot().value == 150);
    assert(altered.start(normal, 0, 100, form));
    altered.tick(113, false);
    assert(altered.snapshot().full);
    altered.tick(114, false);
    assert(!altered.snapshot().full);
}
