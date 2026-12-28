#pragma once
#include <cstddef>
#include <cstdint>
#include <string_view>

namespace fi115 {
struct Field { const char* key; const char* value; };
struct Program {
    int id;
    int state;
    bool passive;
    const Field* fields;
    std::size_t count;
};
enum class Form : std::uint8_t { Base, Enhanced, VP1, VP1Enhanced, VP2, VP2Enhanced };
bool select_form(unsigned vp, bool enhanced, Form&);
struct Phase { int motion; int attack; float weight; int movement; };

// Motion/event programs are selected as a whole. Their phase counts can differ
// from the base form. Other fields default to the unprefixed author metadata.
std::string_view field(const Program&, std::string_view key, Form = Form::Base);
bool phase(const Program&, unsigned index, Form, Phase&);
unsigned phase_count(const Program&, Form);

// This boundary owns no native objects. The Windows adapter uses native cost,
// state, attack, effect and movement routines with verified 115 ABI signatures.
class Native {
public:
    virtual ~Native() = default;
    virtual bool can_cast(int skill) = 0;
    virtual bool consume(int skill) = 0;
    virtual bool enter_state(int state, unsigned phase) = 0;
    virtual bool motion(int index) = 0;
    virtual bool phase_motion(const Program&, Form, unsigned, const Phase& value) { return motion(value.motion); }
    virtual void clear_attack() = 0;
    virtual bool attack(int index, float weight, int damage_index) = 0;
    virtual bool effect(std::string_view path, int horizontal, int vertical) = 0;
    virtual bool move(int speed, int acceleration) = 0;
    virtual bool update() = 0;
    virtual bool phase_request(bool& next) { next = false; return true; }
    // A preparatory motion may defer the current phase's attack/actions.
    // Once ready, restart that same phase and apply its ordinary program.
    virtual bool phase_deferred() const { return false; }
    virtual bool restart_phase() { return false; }
    // Called only after animation end. -1 finishes, -2 waits for input;
    // a nonnegative result selects the next phase (default is sequential).
    virtual bool phase_end(int&) { return true; }
    virtual bool animation_ended(bool& ended) = 0;
    virtual bool finish() = 0;
    virtual bool complete() { return true; }
    virtual bool clock(std::uint32_t&) { return false; }
    virtual bool reset_hits() { return false; }
    virtual bool hit_interval(std::uint32_t base, std::uint32_t& scaled) { scaled = base; return true; }
    virtual void cleanup() = 0;
};

class Engine {
public:
    explicit Engine(Native& native) : native_(native) {}
    bool try_cast(const Program&, Form);
    bool start(const Program&, Form, unsigned phase = 0);
    bool event(std::uint64_t generation, std::string_view name);
    // Only a real native hit starts the remaining multi-hit windows.
    bool hit(std::uint64_t generation);
    bool proc();
    void stop();
    void abandon();
    std::uint64_t generation() const { return generation_; }
    unsigned current_phase() const { return phase_; }
    bool active() const { return program_ != nullptr; }
private:
    bool apply_phase(unsigned);
    bool attack(int index, float weight);
    bool actions(std::string_view);
    bool repeat_event(std::string_view);
    Native& native_;
    const Program* program_ = nullptr;
    Form form_ = Form::Base;
    unsigned phase_ = 0;
    std::uint64_t generation_ = 0;
    bool processing_ = false;
    unsigned repeat_hits_ = 0;
    std::uint32_t repeat_interval_ = 0, repeat_base_interval_ = 0, repeat_due_ = 0;
    bool first_hit_ = false, repeating_ = false;
    bool event_repeating_ = false, event_unlimited_ = false;
    unsigned event_remaining_ = 0;
    std::uint32_t event_interval_ = 0, event_due_ = 0;
};
}
