#include "damage_buff.h"

namespace fi115 {
DamageBuff::~DamageBuff() { try { clear(); } catch (...) {} }
bool DamageBuff::clear() {
    // Defer a reentrant teardown until native enable has returned. Calling
    // disable from inside enable would leave its native contribution order
    // dependent on the precise reentry point.
    if (busy_) { cancel_ = true; return true; }
    if (!definition_) return true;
    std::uintptr_t current = 0;
    // Never call through an old definition after native actor teardown or
    // definition replacement. The actor owns that definition and its rules.
    if (!calls_.effect_definition(current) || current != definition_) {
        definition_ = 0;
        level_ = 0;
        return true;
    }
    // Busy suppresses reentry. Keep ownership until the call succeeds so a
    // rejected native dispatch can be retried during the next refresh.
    busy_ = true;
    bool result = false;
    try { result = calls_.skill_damage(false); }
    catch (...) { busy_ = cancel_ = false; throw; }
    busy_ = cancel_ = false;
    if (result) { definition_ = 0; level_ = 0; }
    return result;
}
bool DamageBuff::complete() {
    if (busy_) return false;
    bool automatic = true;
    std::uintptr_t definition = 0;
    std::int32_t level = 0;
    if (!refresh() || !calls_.damage_auto_start(automatic)) return false;
    if (automatic) return true;
    if (!calls_.effect_definition(definition) || !calls_.level(level) || level <= 0) return false;
    // A recast at the same level is idempotent. Native appendage/column
    // management remains responsible for applying the actual multiplier.
    if (definition_ == definition && level_ == level) return true;
    return enable(definition, level);
}
bool DamageBuff::refresh() {
    if (busy_) return false;
    if (!definition_) return true;
    std::uintptr_t definition = 0;
    std::int32_t level = 0;
    if (!calls_.effect_definition(definition) || definition != definition_) return clear();
    if (!calls_.level(level)) { clear(); return false; }
    if (level <= 0) return clear();
    bool automatic = true;
    if (!calls_.damage_auto_start(automatic)) { clear(); return false; }
    if (automatic) return clear();
    if (level == level_) return true;
    // Native disable removes this definition's contribution before its new
    // learned level is evaluated. Ordinary unbuffed passives are untouched.
    if (!clear()) return false;
    return enable(definition, level);
}
bool DamageBuff::enable(std::uintptr_t definition, std::int32_t level) {
    definition_ = definition;
    level_ = level;
    busy_ = true;
    bool result = false;
    try { result = calls_.skill_damage(true); }
    catch (...) { busy_ = false; clear(); throw; }
    busy_ = false;
    if (cancel_ || !result) {
        cancel_ = false;
        clear();
        return false;
    }
    return true;
}
}
