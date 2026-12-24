#include "verified_image.h"
#include "bindings.generated.h"
#include <iterator>

namespace fi115::abi {
static_assert(std::size(generated::guards) == static_cast<std::size_t>(Entry::Count));
static_assert(std::size(generated::vtable_entries) == primary_vtable_entries + 1);
bool VerifiedImage::bind(const Memory& memory, std::uintptr_t base) {
    ready_ = false;
    registrar_slot_ = 0;
    calls_ = Bindings{};
    vtable_ = Vtable{};
    if (!base || base > UINTPTR_MAX - generated::vtable_rva || base > UINTPTR_MAX - generated::registrar_slot_rva) return false;
    Bindings calls;
    Vtable vtable;
    if (!calls.bind(memory, base, generated::guards, std::size(generated::guards)) ||
        !vtable.bind(memory, base, base + generated::vtable_rva,
            generated::vtable_entries, std::size(generated::vtable_entries))) return false;
    const auto slot = base + generated::registrar_slot_rva;
    std::uintptr_t target = 0;
    if (!memory.read(slot, &target, sizeof(target)) || target != calls.get(Entry::Registrar)) return false;
    registrar_slot_ = slot;
    calls_ = calls;
    vtable_ = vtable;
    ready_ = true;
    return true;
}
}
