#include "behavior.h"
#include <charconv>
#include <string>

namespace fi115 {
namespace {
std::string_view exact(const Program& p, std::string_view key) {
    for (std::size_t i = 0; i < p.count; ++i)
        if (key == p.fields[i].key) return p.fields[i].value;
    return {};
}
bool integer(std::string_view s, int& value) {
    if (s.empty()) return false;
    const auto result = std::from_chars(s.data(), s.data() + s.size(), value);
    return result.ec == std::errc() && result.ptr == s.data() + s.size();
}
bool numbers(std::string_view s, char separator, int* values, std::size_t count) {
    for (std::size_t i = 0; i < count; ++i) {
        const auto end = s.find(separator);
        if (!integer(s.substr(0, end), values[i])) return false;
        if (i + 1 == count) return end == std::string_view::npos;
        if (end == std::string_view::npos) return false;
        s.remove_prefix(end + 1);
    }
    return false;
}
}
bool select_form(unsigned vp, bool enhanced, Form& result) {
    if (vp > 2) return false;
    result = static_cast<Form>(vp * 2 + (enhanced ? 1 : 0));
    return true;
}
std::string_view field(const Program& p, std::string_view key, Form form) {
    constexpr const char* prefixes[] = {"", "aggr.", "vp.", "vpaggr.", "vp2.", "vp2aggr."};
    const auto f = static_cast<unsigned>(form);
    if (f >= 6) return {};
    const bool program_field = key.substr(0, 5) == "phase" || key.substr(0, 3) == "on.";
    unsigned selected = f;
    if (program_field) {
        if (exact(p, std::string(prefixes[selected]) + "phase0").empty()) selected = f & 1;
        if (exact(p, std::string(prefixes[selected]) + "phase0").empty()) selected = 0;
        return exact(p, std::string(prefixes[selected]) + std::string(key));
    }
    auto value = exact(p, std::string(prefixes[f]) + std::string(key));
    return value.empty() ? exact(p, key) : value;
}
bool phase(const Program& p, unsigned index, Form form, Phase& out) {
    if (index >= 7) return false;
    auto value = field(p, "phase" + std::to_string(index), form);
    int values[2]{};
    for (unsigned i = 0; i < 2; ++i) {
        const auto end = value.find(',');
        if (end == std::string_view::npos || !integer(value.substr(0, end), values[i])) return false;
        value.remove_prefix(end + 1);
    }
    const auto end = value.find(',');
    if (end == std::string_view::npos || values[0] < 0 || values[1] < -1) return false;
    float weight = 0;
    const auto result = std::from_chars(value.data(), value.data() + end, weight);
    int movement = 0;
    if (result.ec != std::errc() || result.ptr != value.data() + end || !(weight >= 0 && weight <= 10000) ||
        !integer(value.substr(end + 1), movement)) return false;
    out = {values[0], values[1], weight, movement};
    return true;
}
unsigned phase_count(const Program& p, Form form) {
    Phase ignored{};
    unsigned count = 0;
    while (count < 7 && phase(p, count, form, ignored)) ++count;
    return count;
}
bool Engine::try_cast(const Program& p, Form form) {
    Phase first{};
    const auto cast = generation_;
    if (p.passive || !phase(p, 0, form, first)) return false;
    const auto allowed = native_.can_cast(p.id);
    if (generation_ != cast) return true;
    if (!allowed) return false;
    const auto consumed = native_.consume(p.id);
    if (generation_ != cast) return true;
    if (!consumed) return false;
    // enter_state invokes the native skill's start callback. Do not also start
    // here: doing both duplicates animation events and attack setup.
    return native_.enter_state(p.state, 0);
}
bool Engine::start(const Program& p, Form form, unsigned index) {
    Phase first{};
    if (p.passive || !phase(p, index, form, first)) return false;
    const auto after_stop = generation_ + (program_ ? 1 : 0);
    stop();
    if (generation_ != after_stop) return true;
    ++generation_;
    program_ = &p;
    form_ = form;
    const auto cast = generation_;
    if (!apply_phase(index)) { if (generation_ == cast) stop(); return false; }
    return true;
}
bool Engine::apply_phase(unsigned index) {
    Phase value{};
    if (!program_ || !phase(*program_, index, form_, value)) return false;
    phase_ = index;
    const auto cast = generation_;
    repeat_hits_ = 0;
    first_hit_ = repeating_ = false;
    event_repeating_ = false;
    native_.clear_attack();
    if (generation_ != cast) return true;
    const auto moved = native_.phase_motion(*program_, form_, index, value);
    if (generation_ != cast) return true;
    if (!moved) return false;
    if (native_.phase_deferred()) return true;
    if (value.attack >= 0) {
        const auto attacked = attack(value.attack, value.weight);
        if (generation_ != cast) return true;
        if (!attacked) return false;
    }
    return actions(field(*program_, "on.@phase" + std::to_string(index), form_));
}
bool Engine::attack(int index, float weight) {
    if (!program_) return false;
    constexpr const char* prefixes[] = {"", "aggr.", "vp.", "vpaggr.", "vp2.", "vp2aggr."};
    const auto form = static_cast<unsigned>(form_);
    if (form >= 6) return false;
    std::string key = std::string(prefixes[form]) + "mh";
    if (exact(*program_, key).empty()) key = "mh";
    int hits = 1, interval = 0;
    bool matched = false;
    // mh is repeatable (Pugnus has two entries). Do not silently use only
    // the first row or apply one attack's divisor to every attack.
    for (std::size_t i = 0; i < program_->count; ++i) {
        if (key != program_->fields[i].key) continue;
        std::string_view groups = program_->fields[i].value;
        while (!groups.empty()) {
            const auto end = groups.find('|');
            int row[3]{};
            if (!numbers(groups.substr(0, end), ',', row, 3) || row[0] < 0 || row[1] < 1 ||
                row[2] < 0 || (row[1] > 1 && !row[2])) return false;
            if (row[0] == index) {
                if (matched) return false;
                hits = row[1];
                interval = row[2];
                matched = true;
            }
            if (end == groups.npos) break;
            groups.remove_prefix(end + 1);
        }
    }
    // Empty name/index -1 requests the native group's total. The author's
    // phase/event fraction divides it into animation hits; native VP and
    // strengthening alter the total through [damage info].
    const auto cast = generation_;
    std::uint32_t scaled_interval = static_cast<std::uint32_t>(interval);
    if (hits > 1) {
        const auto read = native_.hit_interval(scaled_interval, scaled_interval);
        if (generation_ != cast) return true;
        if (!read || !scaled_interval || scaled_interval > INT32_MAX) return false;
    }
    repeat_hits_ = static_cast<unsigned>(hits - 1);
    repeat_interval_ = scaled_interval;
    repeat_base_interval_ = static_cast<std::uint32_t>(interval);
    first_hit_ = repeat_hits_ != 0;
    repeating_ = false;
    return native_.attack(index, weight / static_cast<float>(hits), -1);
}
bool Engine::actions(std::string_view value) {
    const auto cast = generation_;
    while (!value.empty()) {
        const auto end = value.find('|');
        const auto action = value.substr(0, end);
        const auto colon = action.find(':');
        if (colon == std::string_view::npos) return false;
        const auto type = action.substr(0, colon);
        const auto args = action.substr(colon + 1);
        int pair[2]{};
        if (type == "effect") {
            auto path = args;
            const auto at = args.find('@');
            if (at != std::string_view::npos) {
                path = args.substr(0, at);
                const auto offset = args.substr(at + 1);
                if (offset.find(':') == std::string_view::npos) {
                    if (!integer(offset, pair[0])) return false;
                } else if (!numbers(offset, ':', pair, 2)) return false;
            }
            if (path.empty()) return false;
            const auto result = native_.effect(path, pair[0], pair[1]);
            if (generation_ != cast) return true;
            if (!result) return false;
        } else if (type == "move") {
            if (!numbers(args, ':', pair, 2)) return false;
            const auto result = native_.move(pair[0], pair[1]);
            if (generation_ != cast) return true;
            if (!result) return false;
        } else if (type == "attack") {
            const auto split = args.find(':');
            if (split == std::string_view::npos || !integer(args.substr(0, split), pair[0]) || pair[0] < 0) return false;
            const auto fraction = args.substr(split + 1);
            float weight = 0;
            const auto parsed = std::from_chars(fraction.data(), fraction.data() + fraction.size(), weight);
            if (parsed.ec != std::errc() || parsed.ptr != fraction.data() + fraction.size() ||
                !(weight >= 0 && weight <= 10000)) return false;
            const auto result = attack(pair[0], weight);
            if (generation_ != cast) return true;
            if (!result) return false;
        } else return false;
        if (end == std::string_view::npos) break;
        value.remove_prefix(end + 1);
    }
    return true;
}
bool Engine::event(std::uint64_t generation, std::string_view name) {
    if (!program_ || generation != generation_ || name.empty()) return false;
    if (native_.phase_deferred()) return true;
    // The author's timer bookkeeping precedes event actions; an attack in
    // the action list must not erase or reinitialize this independent timer.
    const auto timer = repeat_event(name);
    if (generation != generation_) return true;
    const auto result = timer && actions(field(*program_, "on." + std::string(name), form_));
    if (!result && generation_ == generation) stop();
    return result;
}
bool Engine::repeat_event(std::string_view name) {
    const auto rule = field(*program_, "multi", form_);
    if (rule.empty()) return true;
    const auto first = rule.find(','), last = rule.rfind(',');
    int interval = 0;
    if (first == rule.npos || last == first || !first || last + 1 == rule.size() ||
        !integer(rule.substr(first + 1, last - first - 1), interval) || interval <= 0) return false;
    if (name == rule.substr(0, first)) {
        int count = 0;
        const auto count_rule = field(*program_, "multi_count", form_);
        if (!count_rule.empty() && (!integer(count_rule, count) || count < 0)) return false;
        const auto cast = generation_;
        std::uint32_t now = 0;
        const auto read = native_.clock(now);
        if (generation_ != cast) return true;
        if (!read) return false;
        event_unlimited_ = count == 0;
        event_remaining_ = count > 0 ? static_cast<unsigned>(count - 1) : 0;
        event_repeating_ = event_unlimited_ || event_remaining_;
        event_interval_ = static_cast<std::uint32_t>(interval);
        // First deadline is unscaled in the original on_event; subsequent
        // resets divide the interval by the current mash multiplier.
        event_due_ = now + event_interval_;
    } else if (name == rule.substr(last + 1)) event_repeating_ = false;
    return true;
}
bool Engine::hit(std::uint64_t generation) {
    if (!program_ || generation != generation_) return false;
    if (!first_hit_) return true;
    std::uint32_t now = 0;
    const auto available = native_.clock(now);
    if (generation_ != generation) return true;
    if (!available) { stop(); return false; }
    first_hit_ = false;
    repeating_ = true;
    repeat_due_ = now + repeat_interval_;
    return true;
}
bool Engine::proc() {
    if (!program_) return false;
    // Every native dispatch can reenter, including movement and hit resets.
    // Suppress nested ticks and check ownership before touching cast state.
    if (processing_) return true;
    struct Guard { bool& flag; ~Guard() { flag = false; } } guard{processing_};
    processing_ = true;
    const auto cast = generation_;
    const auto updated = native_.update();
    if (generation_ != cast) return true;
    if (!updated) { stop(); return false; }
    if (native_.restart_phase()) {
        if (!apply_phase(phase_)) { if (generation_ == cast) stop(); return false; }
        return true;
    }
    bool next = false;
    const auto requested = native_.phase_request(next);
    if (generation_ != cast) return true;
    if (!requested) { stop(); return false; }
    if (next && phase_ + 1 < phase_count(*program_, form_)) {
        if (!apply_phase(phase_ + 1)) { if (generation_ == cast) stop(); return false; }
        return true;
    }
    if (event_repeating_) {
        std::uint32_t now = 0;
        const auto read = native_.clock(now);
        if (generation_ != cast) return true;
        if (!read) { stop(); return false; }
        if (static_cast<std::int32_t>(now - event_due_) >= 0) {
            std::uint32_t interval = 0;
            const auto scaled = native_.hit_interval(event_interval_, interval);
            if (generation_ != cast) return true;
            if (!scaled || !interval || interval > INT32_MAX) { stop(); return false; }
            if (!event_unlimited_) --event_remaining_;
            event_repeating_ = event_unlimited_ || event_remaining_;
            event_due_ += interval;
            const auto reset = native_.reset_hits();
            if (generation_ != cast) return true;
            if (!reset) { stop(); return false; }
        }
    }
    if (repeating_) {
        std::uint32_t now = 0;
        const auto available = native_.clock(now);
        if (generation_ != cast) return true;
        if (!available) { stop(); return false; }
        if (static_cast<std::int32_t>(now - repeat_due_) >= 0) {
            // Match native frame cadence: never burst several collision
            // resets into one frame after a long scheduling pause.
            --repeat_hits_;
            repeating_ = repeat_hits_ != 0;
            const auto scaled = native_.hit_interval(repeat_base_interval_, repeat_interval_);
            if (generation_ != cast) return true;
            if (!scaled || !repeat_interval_ || repeat_interval_ > INT32_MAX) { stop(); return false; }
            repeat_due_ += repeat_interval_;
            const auto reset = native_.reset_hits();
            if (generation_ != cast) return true;
            if (!reset) { stop(); return false; }
        }
    }
    bool ended = false;
    const auto read = native_.animation_ended(ended);
    if (generation_ != cast) return true;
    if (!read) { stop(); return false; }
    if (!ended) return true;
    const auto count = phase_count(*program_, form_);
    if (count < 1) { stop(); return false; }
    int next_phase = static_cast<int>(phase_ + 1);
    const auto transitioned = native_.phase_end(next_phase);
    if (generation_ != cast) return true;
    if (!transitioned || next_phase < -2 || next_phase == static_cast<int>(phase_)) { stop(); return false; }
    if (next_phase == -2) return true;
    if (next_phase == -1 || static_cast<unsigned>(next_phase) >= count) {
        const auto completed = native_.complete();
        // Completion may have replaced this state. Do not stop or return to
        // stand on behalf of a different cast, including on failure.
        if (!program_ || generation_ != cast) return true;
        if (!completed) { stop(); return false; }
        // Returning to stand synchronously invokes the native exit callback.
        // Invalidate this cast first so reentrant cleanup cannot finish twice.
        const auto after_stop = cast + 1;
        stop();
        if (generation_ != after_stop) return true;
        return native_.finish();
    }
    if (!apply_phase(static_cast<unsigned>(next_phase))) { if (generation_ == cast) stop(); return false; }
    return true;
}
void Engine::stop() {
    if (program_) {
        program_ = nullptr;
        repeat_hits_ = 0;
        first_hit_ = repeating_ = false;
        event_repeating_ = false;
        ++generation_;
        const auto stopped = generation_;
        native_.clear_attack();
        if (generation_ == stopped) native_.cleanup();
    }
}
void Engine::abandon() {
    if (program_) {
        program_ = nullptr;
        repeat_hits_ = 0;
        first_hit_ = repeating_ = false;
        event_repeating_ = false;
        ++generation_;
    }
}
}
