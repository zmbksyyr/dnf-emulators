#include "hud_renderer.h"
#include <algorithm>
#include <cmath>
#include <cwchar>
#include <string>

namespace fi115 {
bool HudRenderer::bind(const abi::Memory& memory, std::uintptr_t base, const HudGuard* guards,
    std::size_t count, std::uintptr_t release) {
    if (memory_ || !base || !release || !guards || count != functions_.size()) return false;
    std::array<std::uintptr_t, static_cast<unsigned>(HudEntry::Count)> values{};
    for (std::size_t i = 0; i < count; ++i) {
        const auto& g = guards[i];
        const auto index = static_cast<unsigned>(g.entry);
        std::array<unsigned char, 32> actual{};
        if (index >= values.size() || values[index] || !g.size || g.size > actual.size() ||
            base > UINTPTR_MAX - g.rva || !memory.read(base + g.rva, actual.data(), g.size) ||
            !std::equal(actual.begin(), actual.begin() + g.size, g.before.begin())) return false;
        values[index] = base + g.rva;
    }
    functions_ = values; memory_ = &memory; release_ = release;
    return true;
}
unsigned HudRenderer::frame(const BattleState& battle, std::uint32_t now) {
    const auto& state = battle.snapshot();
    if (!state.full) return static_cast<unsigned>(24LL * battle.percent() / 100);
    // The author's frames advance with elapsed time, capped at frame 51.
    const auto elapsed = state.engaged ? now - state.last_cast : 0;
    const auto duration = battle.idle_ms();
    return 28 + (duration ? std::min(23u, static_cast<unsigned>(24ULL * std::min(elapsed, duration) / duration)) : 0);
}
bool HudRenderer::icons(std::uintptr_t manager, std::uintptr_t owner, const std::array<bool, 6>& ready) {
    if (!memory_ || !manager) return false;
    // A replaced UI manager owns and destroys its old map. Do not dereference it.
    if (manager != icon_manager_) { icon_handles_.fill(INT32_MAX); icon_manager_ = manager; icon_owner_ = 0; }
    using Remove = void (__fastcall*)(std::uintptr_t, int);
    using Append = int (__fastcall*)(std::uintptr_t, const void*);
    static constexpr int ids[]{297, 300, 305, 309, 311, 312};
    for (unsigned i = 0; i < icon_handles_.size(); ++i) {
        auto& handle = icon_handles_[i];
        if (handle != INT32_MAX && (!ready[i] || owner != icon_owner_)) {
            const auto previous = handle; handle = INT32_MAX;
            reinterpret_cast<Remove>(functions_[static_cast<unsigned>(HudEntry::IconRemove)])(manager, previous);
        }
        if (!owner || !ready[i] || handle != INT32_MAX) continue;
        const auto path = std::u16string(u"Character/Priest/Effect/Animation/ATTension/UI/FIIconRed_") +
            static_cast<char16_t>(u'0' + i) + u".ani";
        struct Record { abi::WideString path; int skill, x, y; } record{};
        static_assert(offsetof(Record, skill) == 32 && offsetof(Record, y) == 40);
        // Append borrows the string and copies the loaded shared animation.
        record.path.storage.heap = reinterpret_cast<std::uintptr_t>(path.c_str());
        record.path.length = record.path.capacity = path.size();
        record.skill = ids[i];
        handle = reinterpret_cast<Append>(functions_[static_cast<unsigned>(HudEntry::IconAppend)])(manager, &record);
        if (handle == INT32_MAX) return false;
    }
    icon_owner_ = owner;
    return true;
}
bool HudRenderer::paint(unsigned frame, float x, float y) {
    if (frame >= frames_.size()) return false;
    auto& value = frames_[frame];
    if (!attempted_[frame]) {
        attempted_[frame] = true;
        wchar_t path[128]{};
        std::swprintf(path, sizeof(path) / sizeof(path[0]), L"Character/Priest/Effect/Animation/FI115Hud/frame%02u.ani", frame);
        using Load = abi::SharedObject* (__fastcall*)(abi::SharedObject*, const wchar_t*, unsigned char, unsigned char);
        const auto result = reinterpret_cast<Load>(functions_[static_cast<unsigned>(HudEntry::Load)])(&value, path, 1, 0);
        if (result != &value || !value.object || !value.control) {
            using Release = void (__fastcall*)(abi::SharedObject*);
            reinterpret_cast<Release>(release_)(&value); value = {};
            return false;
        }
    }
    std::uint32_t strong = 0;
    if (!value.object || !value.control || !memory_->read(value.control + 8, &strong, 4) || !strong) return false;
    using Tick = void (__fastcall*)(std::uintptr_t);
    using Draw = std::uintptr_t (__fastcall*)(std::uintptr_t, float, float, unsigned char, unsigned char, float, unsigned char);
    reinterpret_cast<Tick>(functions_[static_cast<unsigned>(HudEntry::Tick)])(value.object);
    // Native quick-slot renderer: X/Y are XMM1/XMM2, scale=-1, update=1.
    reinterpret_cast<Draw>(functions_[static_cast<unsigned>(HudEntry::Draw)])(value.object, x, y, 0, 1, -1.0f, 1);
    return true;
}
bool HudRenderer::draw(std::uintptr_t skill, unsigned frame, bool full) {
    if (!memory_ || !skill || frame >= frames_.size()) return false;
    if (busy_) return true;
    busy_ = true;
    struct Reset { bool& value; ~Reset() { value = false; } } reset{busy_};
    if (widget_ != skill) {
        // Anchor 5 adds viewportHeight-600. Keep the entire widget above the
        // two quick-slot rows; native widget input still permits dragging.
        const int size[] = {60, 33}, position[] = {266, 470};
        using Widget = std::uintptr_t (__fastcall*)(std::uintptr_t, const int*, const int*, unsigned);
        reinterpret_cast<Widget>(functions_[static_cast<unsigned>(HudEntry::Widget)])(skill, size, position, 5);
        widget_ = skill;
    }
    float position[2]{};
    using Position = float* (__fastcall*)(std::uintptr_t, float*, unsigned, unsigned char);
    if (reinterpret_cast<Position>(functions_[static_cast<unsigned>(HudEntry::Position)])(skill, position, UINT32_MAX, 1) != position ||
        !std::isfinite(position[0]) || !std::isfinite(position[1])) return false;
    return full ? paint(27, position[0] - 3, position[1] - 4) && paint(frame, position[0] - 3, position[1] - 4) :
        paint(frame, position[0], position[1] - 1);
}
}
