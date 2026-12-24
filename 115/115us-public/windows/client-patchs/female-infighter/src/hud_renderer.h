#pragma once
#include "native_abi.h"
#include "battle_state.h"
#include <array>

namespace fi115 {
enum class HudEntry : unsigned { Original, Load, Tick, Draw, Position, Widget, IconAppend, IconRemove, Count };
struct HudGuard { HudEntry entry; std::uint32_t rva; std::array<unsigned char, 32> before; unsigned size; };
class HudRenderer {
public:
    bool bind(const abi::Memory&, std::uintptr_t base, const HudGuard*, std::size_t, std::uintptr_t release);
    bool draw(std::uintptr_t skill, unsigned frame, bool full);
    bool icons(std::uintptr_t manager, std::uintptr_t owner, const std::array<bool, 6>& ready);
    std::uintptr_t original() const { return functions_[0]; }
    void reset_widget() { widget_ = 0; }
    static unsigned frame(const BattleState&, std::uint32_t now);
private:
    std::array<std::uintptr_t, static_cast<unsigned>(HudEntry::Count)> functions_{};
    std::array<abi::SharedObject, 52> frames_{};
    std::array<bool, 52> attempted_{};
    const abi::Memory* memory_ = nullptr;
    std::uintptr_t release_ = 0, widget_ = 0;
    bool busy_ = false;
    std::uintptr_t icon_manager_ = 0, icon_owner_ = 0;
    std::array<int, 6> icon_handles_{{INT32_MAX, INT32_MAX, INT32_MAX, INT32_MAX, INT32_MAX, INT32_MAX}};
    bool paint(unsigned frame, float x, float y);
};
}
