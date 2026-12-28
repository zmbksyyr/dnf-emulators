#pragma once
#include "native_abi.h"
#include <string>

namespace fi115 {
// Actor-owned visuals survive individual casts. The durations and paths below
// are presentation timings from v1.2 tension_enter/tension_fx/on_try.
class BattleVisuals {
public:
    bool clear(const abi::Calls& calls, bool abandon = false) {
        ++revision_;
        full_ = aura_clock_ = bottom_clock_ = false;
        auto previous = std::move(effects_);
        effects_.clear();
        bool result = true;
        if (!abandon) for (const auto& item : previous)
            if (!calls.end_visual(*item.object)) result = false;
        return result;
    }
    bool refresh(const abi::Calls& calls, bool full, std::uint32_t now, bool skill_use = false) {
        if (busy_) return true;
        busy_ = true;
        struct Guard { bool& flag; ~Guard() { flag = false; } } guard{busy_};
        const auto revision = revision_;
        std::uintptr_t scene = 0;
        if (!calls.visual_scene(scene)) return false;
        if (scene != scene_) {
            // VisualObject verifies its creation scene before any native write.
            // Scene teardown only releases weak references to old objects.
            effects_.clear();
            full_ = aura_clock_ = bottom_clock_ = false;
            scene_ = scene;
        }
        if (!scene) return true;
        int x = 0, y = 0, z = 0, direction = 0;
        if (!calls.position(x, y, z, direction)) return false;
        for (std::size_t index = 0; index < effects_.size();) {
            const auto item = effects_[index];
            if (now - item.start >= item.duration) {
                effects_.erase(effects_.begin() + index);
                if (!calls.end_visual(*item.object)) return false;
            } else {
                const auto fy = static_cast<std::int64_t>(y) + item.y_offset;
                if (fy < INT32_MIN || fy > INT32_MAX ||
                    !calls.move_visual(*item.object, x, static_cast<int>(fy), z)) return false;
                ++index;
            }
            if (revision != revision_) return true;
        }
        const bool entered = full && !full_;
        full_ = full;
        if (!full) { aura_clock_ = bottom_clock_ = false; return true; }
        const auto spawn = [&](std::u16string_view name, std::uint32_t duration, int offset = 0) {
            if (revision != revision_) return true;
            const auto fy = static_cast<std::int64_t>(y) + offset;
            if (fy < INT32_MIN || fy > INT32_MAX || effects_.size() >= 16) return false;
            std::u16string path(u"Character/Priest/Effect/Animation/ATTension/");
            path.append(name); path.append(u".ani");
            std::shared_ptr<abi::VisualObject> visual;
            const auto layer = name.find(u"Bottom") == name.npos ? 1 : 2;
            if (!calls.effect(path, x, static_cast<int>(fy), z, direction, layer, &visual)) {
                clear(calls);
                return false;
            }
            if (revision != revision_) return calls.end_visual(*visual);
            effects_.push_back({std::move(visual), now, duration, offset});
            return true;
        };
        if (skill_use && !spawn(u"ATTensionSkillUseFront_03", 950)) return false;
        if (entered &&
            (!spawn(u"ATTensionFullChargeFront_08", 900) ||
             !spawn(u"ATTensionFullChargeBack_00", 1020, -1) ||
             !spawn(u"ATTensionFullChargeBottom_00", 1140))) return false;
        if (revision != revision_) return true;
        if (!aura_clock_ || now - aura_start_ >= 1200) {
            aura_clock_ = true; aura_start_ = now;
            if (!spawn(u"ATTensionAuraBFront_00", 1200) ||
                !spawn(u"ATTensionAuraBBack_00", 1200, -1)) return false;
        }
        if (revision != revision_) return true;
        if (!bottom_clock_ || now - bottom_start_ >= 720) {
            bottom_clock_ = true; bottom_start_ = now;
            if (!spawn(u"ATTensionAuraBBottom_00", 720)) return false;
        }
        return true;
    }
private:
    struct Effect {
        std::shared_ptr<abi::VisualObject> object;
        std::uint32_t start, duration;
        int y_offset;
    };
    std::vector<Effect> effects_;
    std::uint64_t revision_ = 0;
    std::uintptr_t scene_ = 0;
    std::uint32_t aura_start_ = 0, bottom_start_ = 0;
    bool full_ = false, aura_clock_ = false, bottom_clock_ = false, busy_ = false;
};
}
