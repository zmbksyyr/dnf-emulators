#include "behavior.h"
#include "behavior.generated.h"
#include <cassert>
#include <cmath>
#include <functional>
#include <string>
#include <vector>

using namespace fi115;
struct Fake final : Native {
    bool gate = true, cost = true, motion_ok = true, ended = false;
    int consumed = 0, states = 0, cleanups = 0, finishes = 0;
    bool finish_ok = true, animation_ok = true;
    bool complete_ok = true, recursive_complete = false, replace_complete = false;
    bool skip_phase = false;
    bool deferred = false, restart = false;
    bool phase_deferred() const override { return deferred; }
    bool restart_phase() override { const auto value = restart; restart = false; return value; }
    int end_destination = -3;
    bool transition_ok = true;
    int completions = 0;
    Engine* reentrant = nullptr;
    std::function<void(const char*)> callback;
    void notify(const char* stage) { if (callback) callback(stage); }
    std::vector<int> motions, attacks;
    std::vector<float> weights;
    std::vector<std::string> effects;
    bool can_cast(int) override { return gate; }
    bool consume(int) override { ++consumed; return cost; }
    bool enter_state(int, unsigned) override { ++states; return true; }
    bool motion(int n) override { motions.push_back(n); notify("motion"); return motion_ok; }
    void clear_attack() override { notify("clear"); }
    bool attack(int n, float weight, int selector) override {
        assert(selector == -1); attacks.push_back(n); weights.push_back(weight); notify("attack"); return true;
    }
    bool effect(std::string_view path, int, int) override { effects.emplace_back(path); notify("effect"); return true; }
    bool move(int, int) override { return true; }
    bool update() override { notify("update"); return true; }
    bool phase_request(bool& next) override { next = skip_phase; skip_phase = false; notify("phase_request"); return true; }
    bool phase_end(int& next) override {
        if (end_destination != -3) next = end_destination;
        notify("phase_end"); return transition_ok;
    }
    bool animation_ended(bool& out) override { out = ended; notify("ended"); return animation_ok; }
    bool complete() override {
        ++completions;
        if (recursive_complete) assert(reentrant && reentrant->proc());
        if (replace_complete) {
            static constexpr Field next[] = {{"phase0", "1,-1,0,0"}};
            static const Program replacement{17, 18, false, next, 1};
            assert(reentrant && reentrant->start(replacement, Form::Base));
        }
        return complete_ok;
    }
    bool finish() override {
        assert(!reentrant || !reentrant->active());
        ++finishes;
        if (reentrant) reentrant->stop();
        return finish_ok;
    }
    void cleanup() override { ++cleanups; }
    std::uint32_t now = 0;
    unsigned resets = 0;
    unsigned timer_divisor = 1;
    bool hit_interval(std::uint32_t base, std::uint32_t& scaled) override { scaled = base / timer_divisor; return scaled != 0; }
    bool clock(std::uint32_t& value) override { value = now; return true; }
    bool reset_hits() override { ++resets; notify("reset"); return true; }
};
const Program& find(int id) {
    for (const auto& p : generated::programs) if (p.id == id) return p;
    assert(false); return generated::programs[0];
}
int main() {
    {
        Fake native; Engine engine(native);
        native.deferred = true;
        assert(engine.start(find(294), Form::Base));
        assert(native.attacks.empty());
        assert(engine.event(engine.generation(), "create dust effect") && native.effects.empty());
        assert(engine.proc() && native.attacks.empty());
        native.deferred = false; native.restart = true;
        assert(engine.proc() && engine.current_phase() == 0 && native.attacks.size() == 1);
        assert(engine.event(engine.generation(), "create dust effect") && native.effects.size() == 1);
        engine.stop();
    }
    {
        Fake native; Engine engine(native);
        assert(engine.start(find(308), Form::Base));
        native.now = 1000; native.timer_divisor = 2;
        assert(engine.event(engine.generation(), "start attack"));
        native.now = 1149; assert(engine.proc() && native.resets == 0);
        native.now = 1150; assert(engine.proc() && native.resets == 1);
        native.now = 1224; assert(engine.proc() && native.resets == 1);
        native.now = 1225; assert(engine.proc() && native.resets == 2);
        for (int i = 0; i < 7; ++i) { native.now += 75; assert(engine.proc()); }
        assert(native.resets == 9); // Ten hits include the initial animation attack.
        native.now += 1000; assert(engine.proc() && native.resets == 9);
        engine.stop();
        assert(engine.start(find(313), Form::Base));
        native.timer_divisor = 1; native.now = 0;
        assert(engine.event(engine.generation(), "startMultiHit"));
        native.now = 90; assert(engine.proc() && native.resets == 10);
        assert(engine.event(engine.generation(), "finishHit1"));
        native.now = 900; assert(engine.proc() && native.resets == 10);
        // A new phase invalidates the old event window even if its end event
        // was absent (interruptions and jump-to-finish use this path).
        engine.stop();
        assert(engine.start(find(308), Form::Base));
        assert(engine.event(engine.generation(), "start attack"));
        native.skip_phase = true;
        assert(engine.proc());
        native.now += 150; assert(engine.proc() && native.resets == 10);
        engine.stop();
        assert(engine.start(find(308), Form::Base));
        assert(engine.event(engine.generation(), "start attack"));
        native.callback = [&](const char* stage) { if (std::string_view(stage) == "reset") engine.stop(); };
        native.now += 150;
        assert(engine.proc() && !engine.active() && native.resets == 11);
    }
    {
        Fake native; Engine engine(native);
        constexpr Field fields[] = {{"phase0", "1,-1,0,0"}, {"phase1", "2,-1,0,0"},
            {"phase2", "3,-1,0,0"}, {"phase3", "4,-1,0,0"}};
        const Program p{305, 158, false, fields, std::size(fields)};
        assert(engine.start(p, Form::Base, 1));
        native.ended = true; native.end_destination = -2;
        assert(engine.proc() && engine.current_phase() == 1 && native.motions.size() == 1);
        native.end_destination = 3;
        assert(engine.proc() && engine.current_phase() == 3 && native.motions.back() == 4);
        native.end_destination = -1;
        assert(engine.proc() && !engine.active() && native.finishes == 1);
        assert(engine.start(p, Form::Base));
        native.callback = [&](const char* stage) { if (std::string_view(stage) == "phase_end") engine.stop(); };
        native.end_destination = 2;
        assert(engine.proc() && !engine.active() && native.motions.back() == 1);
        native.callback = nullptr;
        assert(engine.start(p, Form::Base));
        native.end_destination = -4;
        assert(!engine.proc() && !engine.active());
    }
    {
        Fake native; Engine engine(native);
        constexpr Field fields[] = {{"phase0", "1,-1,0,0"}, {"phase1", "2,-1,0,0"}, {"phase2", "3,-1,0,0"}};
        const Program p{123, 124, false, fields, std::size(fields)};
        assert(engine.start(p, Form::Base));
        native.skip_phase = true;
        assert(engine.proc() && engine.current_phase() == 1 && native.motions.back() == 2 && !native.ended);
        assert(engine.proc() && engine.current_phase() == 1);
        // A native request can replace a cast; its stale phase must not run.
        native.callback = [&](const char* stage) { if (std::string_view(stage) == "phase_request") engine.stop(); };
        native.skip_phase = true;
        assert(engine.proc() && !engine.active() && native.motions.back() == 2);
    }
    for (unsigned vp = 0; vp < 3; ++vp) {
        Form form{};
        assert(select_form(vp, false, form) && static_cast<unsigned>(form) == 2 * vp);
        assert(select_form(vp, true, form) && static_cast<unsigned>(form) == 2 * vp + 1);
        assert(!select_form(3, true, form));
    }
    static_assert(sizeof(generated::programs) / sizeof(Program) == 36);
    Fake n; Engine e(n);
    n.gate = false;
    assert(!e.try_cast(find(286), Form::Base) && n.consumed == 0 && n.states == 0);
    n.gate = true; n.cost = false;
    assert(!e.try_cast(find(286), Form::Base) && n.consumed == 1 && n.states == 0);
    n.cost = true;
    assert(e.try_cast(find(286), Form::Base) && n.consumed == 2 && n.states == 1);
    assert(n.motions.empty()); // Only the native start callback starts a phase.
    assert(e.start(find(286), Form::Base));
    assert(n.motions.back() == 456); // Exact PVF map, never the old 414 index.
    auto old = e.generation();
    assert(e.event(old, "set first attack") && n.attacks.back() == 291);
    e.stop();
    auto count = n.attacks.size();
    assert(!e.event(old, "set second attack") && n.attacks.size() == count);
    assert(e.start(find(286), Form::Base));
    assert(!e.event(old, "set second attack")); // A delayed event from an old cast.
    e.stop();
    // VP2 changes skill 302 from three phases to a single phase.
    assert(phase_count(find(302), Form::Base) == 3);
    assert(phase_count(find(302), Form::VP2) == 1);
    assert(e.start(find(302), Form::VP2)); n.ended = true;
    n.reentrant = &e;
    count = n.motions.size(); assert(e.proc() && !e.active() && n.motions.size() == count && n.finishes == 1);
    assert(!e.proc() && n.finishes == 1);
    n.finish_ok = false;
    assert(e.start(find(302), Form::VP2));
    assert(!e.proc() && !e.active() && n.finishes == 2);
    n.finish_ok = true;
    // A selected VP event program does not inherit stray base events.
    assert(field(find(302), "on.set attack a", Form::VP2).empty());
    assert(!field(find(302), "on.set vp attack a", Form::VP2).empty());
    n.ended = false; n.motion_ok = false; count = n.attacks.size();
    assert(!e.start(find(287), Form::Base) && !e.active() && n.attacks.size() == count);
    n.motion_ok = true;
    assert(e.start(find(286), Form::Base));
    n.animation_ok = false;
    assert(!e.proc() && !e.active()); // Missing animation is a failed cast, not an endless wait.
    n.animation_ok = true;
    // All three training records survive generation, including v1.2's sign fix.
    const auto& passive = find(296); unsigned pstats = 0;
    for (std::size_t i = 0; i < passive.count; ++i)
        if (std::string_view(passive.fields[i].key) == "pstat") ++pstats;
    assert(pstats == 3 && !e.try_cast(passive, Form::Base));
    // Malformed event execution stops the current cast and runs cleanup.
    constexpr Field malformed[] = {{"phase0", "1,-1,0,0"}, {"on.bad", "attack:7:NaN"}};
    const Program invalid{1, 1, false, malformed, 2};
    assert(e.start(invalid, Form::Base)); old = e.generation();
    assert(!e.event(old, "bad") && !e.active());
    // Repeated multi-hit rules keep independent divisors. Event weights are
    // fractions of the native total, not static-data columns or raw damage.
    constexpr Field multi[] = {{"phase0", "1,-1,0,0"},
        {"mh", "7,3,50"}, {"mh", "8,5,80"},
        {"on.first", "attack:7:60"}, {"on.second", "attack:8:40"},
        {"on.single", "attack:9:100"}, {"vp.mh", "7,2,10"}};
    const Program multihit{1, 1, false, multi, 7};
    assert(e.start(multihit, Form::Base));
    assert(e.event(e.generation(), "first") && n.weights.back() == 20);
    assert(e.event(e.generation(), "second") && n.weights.back() == 8);
    assert(e.event(e.generation(), "single") && n.weights.back() == 100);
    assert(e.start(multihit, Form::VP1));
    assert(e.event(e.generation(), "first") && n.weights.back() == 30);
    // Completion belongs only to the final ended animation. Cancellation,
    // failed completion and synchronous callback reentry cannot double-apply
    // the buff or finish a replacement native state.
    constexpr Field stages[] = {{"phase0", "1,-1,0,0"}, {"phase1", "2,-1,0,0"}};
    const Program staged{10, 11, false, stages, 2};
    Fake lifecycle; Engine completed(lifecycle); lifecycle.reentrant = &completed;
    assert(completed.start(staged, Form::Base));
    assert(completed.proc() && lifecycle.completions == 0);
    completed.stop();
    assert(lifecycle.completions == 0 && lifecycle.finishes == 0);
    lifecycle.ended = true;
    assert(completed.start(staged, Form::Base));
    assert(completed.proc() && completed.current_phase() == 1 && lifecycle.completions == 0);
    lifecycle.recursive_complete = true;
    assert(completed.proc() && lifecycle.completions == 1 && lifecycle.finishes == 1);
    assert(!completed.active() && !completed.proc() && lifecycle.completions == 1);
    lifecycle.complete_ok = false;
    assert(completed.start(staged, Form::Base, 1));
    assert(!completed.proc() && !completed.active() && lifecycle.completions == 2 && lifecycle.finishes == 1);
    lifecycle.replace_complete = true;
    assert(completed.start(staged, Form::Base, 1));
    assert(completed.proc() && completed.active() && lifecycle.completions == 3 && lifecycle.finishes == 1);
    completed.stop();
    Fake repeated; Engine collision(repeated);
    assert(collision.start(multihit, Form::Base));
    assert(collision.event(collision.generation(), "first"));
    repeated.now = 200;
    assert(collision.proc() && repeated.resets == 0); // A miss never arms hits.
    const auto cast = collision.generation();
    assert(collision.hit(cast));
    repeated.now = 249; assert(collision.proc() && repeated.resets == 0);
    repeated.now = 250; assert(collision.proc() && repeated.resets == 1);
    assert(collision.hit(cast)); // Other targets/second hit cannot rearm.
    repeated.now = 300; assert(collision.proc() && repeated.resets == 2);
    repeated.now = 1000; assert(collision.proc() && repeated.resets == 2);
    assert(collision.event(cast, "second") && collision.hit(cast));
    repeated.now = 1080; assert(collision.proc() && repeated.resets == 3);
    assert(collision.event(cast, "single")); // Replacement attack cancels timer.
    repeated.now = 2000; assert(collision.proc() && repeated.resets == 3);
    assert(collision.event(cast, "first"));
    repeated.now = UINT32_MAX - 20; assert(collision.hit(cast));
    repeated.now = 28; assert(collision.proc() && repeated.resets == 3);
    repeated.now = 29; assert(collision.proc() && repeated.resets == 4);
    collision.stop();
    assert(!collision.hit(cast) && !collision.proc());
    // A native method can destroy or replace the skill synchronously. No
    // remaining event, phase or completion may run for that former cast.
    static constexpr Field replacement_fields[] = {{"phase0", "99,-1,0,0"}};
    static const Program replacement{17, 18, false, replacement_fields, 1};
    for (const auto stage : {"update", "ended", "reset"}) {
        for (const bool replace : {false, true}) {
            Fake tick_native; auto& probe = tick_native; Engine engine(probe); probe.reentrant = &engine;
            assert(engine.start(multihit, Form::Base));
            assert(engine.event(engine.generation(), "first") && engine.hit(engine.generation()));
            probe.now = 50; probe.ended = true;
            bool fired = false;
            probe.callback = [&](const char* at) {
                if (fired || std::string_view(at) != stage) return;
                fired = true;
                assert(engine.proc()); // No recursive update/reset/completion.
                if (replace) assert(engine.start(replacement, Form::Base));
                else engine.abandon();
            };
            assert(engine.proc() && fired && probe.completions == 0 && probe.finishes == 0);
            assert(engine.active() == replace);
            if (replace) assert(probe.motions.back() == 99);
        }
    }
    static constexpr Field sequence[] = {{"phase0", "1,7,100,0"},
        {"on.go", "effect:a|attack:8:100|effect:b"}};
    static const Program sequenced{1, 1, false, sequence, 2};
    for (const auto stage : {"clear", "motion", "attack", "effect"}) {
        Fake phase_native; Engine engine(phase_native);
        bool fired = false;
        phase_native.callback = [&](const char* at) {
            if (fired || std::string_view(at) != stage) return;
            fired = true;
            assert(engine.start(replacement, Form::Base));
        };
        assert(engine.start(sequenced, Form::Base));
        if (!fired) assert(engine.event(engine.generation(), "go"));
        assert(fired && engine.active() && phase_native.motions.back() == 99);
        assert(phase_native.effects.size() <= 1 && phase_native.attacks.size() <= 1);
    }
    return 0;
}
