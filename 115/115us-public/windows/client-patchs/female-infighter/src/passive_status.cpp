#include "passive_status.h"
#include <charconv>
#include <cmath>

namespace fi115 {
namespace {
template<class T> bool number(std::string_view text, T& result) {
    const auto parsed = std::from_chars(text.data(), text.data() + text.size(), result);
    return !text.empty() && parsed.ec == std::errc() && parsed.ptr == text.data() + text.size();
}
}
PassiveStatus::PassiveStatus(const abi::Memory& m, const abi::Bindings& b, std::uintptr_t skill, const Program& p)
    : memory_(m), bindings_(b), skill_(skill), key_(0x4649311500000000ull | static_cast<unsigned>(p.id)), calls_(m, b, skill) {
    for (std::size_t i = 0; i < p.count; ++i) {
        if (std::string_view(p.fields[i].key) != "native.pstat") continue;
        std::string_view parts[4]{};
        std::string_view text = p.fields[i].value;
        bool complete = true;
        for (unsigned j = 0; j < 4; ++j) {
            const auto split = text.find(',');
            parts[j] = text.substr(0, split);
            if ((j == 3) != (split == text.npos)) { complete = false; break; }
            if (split != text.npos) text.remove_prefix(split + 1);
        }
        Rule rule{};
        unsigned percent = 0;
        if (!p.passive || !complete || !number(parts[0], rule.type) || rule.type < 0 ||
            !number(parts[1], rule.column) || rule.column > INT32_MAX ||
            !number(parts[2], rule.factor) || !std::isfinite(rule.factor) ||
            !number(parts[3], percent) || percent > 1 || rules_.size() >= 64) { valid_ = false; break; }
        rule.percent = percent != 0;
        rules_.push_back(rule);
    }
}
bool PassiveStatus::clear() {
    if (busy_) { cancel_ = true; return true; }
    if (status_) {
        busy_ = true;
        bool removed = false;
        try { removed = status_->remove(); }
        catch (...) { busy_ = false; throw; }
        busy_ = cancel_ = false;
        if (!removed) return false;
        status_.reset();
    }
    values_.clear();
    definition_ = 0;
    return true;
}
bool PassiveStatus::refresh() {
    if (busy_) return true;
    if (!valid_) return false;
    if (rules_.empty()) return true;
    busy_ = true;
    struct Guard { bool& flag; ~Guard() { flag = false; } } guard{busy_};
    std::uintptr_t definition = 0;
    std::int32_t level = 0;
    std::vector<abi::StatusValue> values;
    const auto remove = [&]() {
        if (status_ && !status_->remove()) return false;
        status_.reset(); values_.clear(); definition_ = 0;
        return true;
    };
    const auto identity = calls_.effect_definition(definition) && calls_.level(level);
    if (!identity || level <= 0) { cancel_ = false; return remove(); }
    for (const auto& rule : rules_) {
        float value = 0;
        if (!calls_.level_column(rule.column, value) || !std::isfinite(value *= rule.factor)) { remove(); return false; }
        values.push_back({rule.type, rule.percent, value});
    }
    bool equal = definition == definition_ && values.size() == values_.size();
    for (std::size_t i = 0; equal && i < values.size(); ++i)
        equal = values[i].value == values_[i].value;
    if (cancel_) { cancel_ = false; return remove(); }
    if (equal && status_ && status_->attached()) return true;
    if (!remove()) return false;
    if (cancel_) { cancel_ = false; return true; }
    auto replacement = abi::StatusObject::create(memory_, bindings_, skill_, key_, values);
    if (!replacement) return false;
    std::uintptr_t current = 0;
    std::int32_t current_level = 0;
    if (cancel_ || !calls_.effect_definition(current) || current != definition ||
        !calls_.level(current_level) || current_level != level) { cancel_ = false; return replacement->remove(); }
    status_ = std::move(replacement);
    values_ = std::move(values);
    definition_ = definition;
    return true;
}
}
