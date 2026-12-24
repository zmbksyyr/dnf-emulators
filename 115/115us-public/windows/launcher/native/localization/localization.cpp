// 115 客户端文本查询覆盖；不写磁盘 EXE/PVF，不接管玩法脚本。
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <array>
#include <atomic>
#include <cstdint>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <map>
#include <memory>
#include <mutex>
#include <stdexcept>
#include <string>
#include <vector>
static_assert(sizeof(void*) == 8 && sizeof(wchar_t) == 2, "汉化模块必须使用 Windows x64 编译");

namespace {
HMODULE module = nullptr;
std::mutex initialization;
bool installed = false;
using Lookup = const wchar_t* (__fastcall*)(void*, int, const wchar_t*, bool*);
Lookup originalLookup = nullptr;
using UILookup = const wchar_t* (__fastcall*)(unsigned int);
UILookup originalUILookup = nullptr;
struct Translation { std::wstring source, target; bool missing = false; };
using Key = std::pair<int, std::wstring>;
struct TranslationTables {
    std::map<Key, Translation> translations;
    std::map<unsigned int, Translation> uiTranslations;
    std::map<unsigned int, Translation> decodedUITranslations;
};
// 安装后 DLL 已固定至进程结束，客户端可能一直持有返回的文本指针。
// 词典同样保持到进程结束，由系统整体回收；不能在 DLL 退出时逐条释放百万级节点。
// 此指针不拥有析构器；初始化成功前仍由局部 unique_ptr 负责失败清理。
const TranslationTables* dictionaries = nullptr;
std::atomic_flag pvfHit = ATOMIC_FLAG_INIT;
std::atomic_flag uiHit = ATOMIC_FLAG_INIT;
std::atomic_flag missingHit = ATOMIC_FLAG_INIT;
std::filesystem::path moduleDirectory;

void log(const char* message) noexcept {
    // 日志路径只能来自本 DLL，不能依赖游戏当前目录。
    try {
        std::ofstream out(moduleDirectory / L"localization.log", std::ios::app);
        out << message << '\n';
    } catch (...) {}
}

std::filesystem::path modulePath(HMODULE handle) {
    std::vector<wchar_t> path(32768);
    DWORD n = GetModuleFileNameW(handle, path.data(), static_cast<DWORD>(path.size()));
    if (!n || n >= path.size()) throw std::runtime_error("无法确定模块路径");
    return std::wstring(path.data(), n);
}

uint32_t number(std::ifstream& in) {
    uint32_t value = 0;
    if (!in.read(reinterpret_cast<char*>(&value), sizeof(value)))
        throw std::runtime_error("汉化词典被截断");
    return value;
}

std::wstring text(std::ifstream& in) {
    auto n = number(in);
    if (n > (1 << 20)) throw std::runtime_error("汉化字段过长");
    std::wstring result(n, L'\0');
    if (!in.read(reinterpret_cast<char*>(result.data()), static_cast<std::streamsize>(n) * 2))
        throw std::runtime_error("汉化字段被截断");
    if (result.find(L'\0') != std::wstring::npos) throw std::runtime_error("汉化字段含空字符");
    for (size_t i = 0; i < result.size(); ++i) {
        unsigned c = result[i];
        if (c >= 0xd800 && c <= 0xdbff) {
            if (++i == result.size() || result[i] < 0xdc00 || result[i] > 0xdfff)
                throw std::runtime_error("汉化字段 UTF-16 无效");
        } else if (c >= 0xdc00 && c <= 0xdfff) throw std::runtime_error("汉化字段 UTF-16 无效");
    }
    return result;
}

void decodeNewlines(std::wstring& value) {
    size_t position = 0;
    while ((position = value.find(L"\\n", position)) != std::wstring::npos) {
        value.replace(position, 2, L"\n");
        ++position;
    }
}

void loadDictionary(TranslationTables& tables) {
    auto dictionaryPath = moduleDirectory / L"zh-CN.dloc";
    if (std::filesystem::file_size(dictionaryPath) > (1ull << 30)) throw std::runtime_error("汉化词典过大");
    std::ifstream in(dictionaryPath, std::ios::binary);
    std::array<char, 8> magic{};
    std::array<unsigned char, 32> sourceBinding{};
    in.read(magic.data(), magic.size());
    // 保留词典头部来源字段的读取位置，但不把它绑定到当前客户端 PVF。
    in.read(reinterpret_cast<char*>(sourceBinding.data()), sourceBinding.size());
    bool version2 = !std::memcmp(magic.data(), "DFOLOC02", 8);
    if (!in || (!version2 && std::memcmp(magic.data(), "DFOLOC01", 8))) throw std::runtime_error("汉化词典头无效");
    auto count = number(in);
    if (count > 4096) throw std::runtime_error("汉化域数量无效");
    std::map<uint32_t, std::wstring> domains;
    std::map<std::wstring, bool> paths;
    for (uint32_t i = 0; i < count; ++i) {
        auto id = number(in);
        auto path = text(in);
        if (id > INT32_MAX || path.compare(0, 7, L"string/") || path.size() < 7 ||
            path.compare(path.size() - 7, 7, L".uv.str") || path.find(L"..") != std::wstring::npos ||
            !domains.emplace(id, path).second || !paths.emplace(path, true).second)
            throw std::runtime_error("汉化域索引无效");
    }
    count = number(in);
    if (count > 5000000) throw std::runtime_error("汉化记录过多");
    auto& loaded = tables.translations;
    for (uint32_t i = 0; i < count; ++i) {
        auto id = number(in);
        if (!domains.count(id)) throw std::runtime_error("汉化记录引用未知域");
        auto key = text(in);
        auto flags = version2 ? number(in) : 0;
        auto source = text(in);
        auto target = text(in);
        // 147BFA240 的原生文本表解析只把反斜杠 n 转为换行，不处理其它转义。
        decodeNewlines(source);
        decodeNewlines(target);
        if (key.empty() || flags > 1 || !loaded.emplace(Key{static_cast<int>(id), std::move(key)},
                Translation{std::move(source), std::move(target), flags == 1}).second)
            throw std::runtime_error("汉化文本键无效或重复");
    }
    if (in.peek() != std::char_traits<char>::eof()) throw std::runtime_error("汉化词典尾部无效");
}

const wchar_t* __fastcall lookup(void* manager, int domain, const wchar_t* key, bool* found) {
    // 保留原生查找、缺失状态及诊断副作用，再验证原文；返回值由 DLL 永久持有。
    bool present = false;
    const wchar_t* source = originalLookup(manager, domain, key, &present);
    if (found) *found = present;
    if (!source || !key || !dictionaries) return source;
    try {
        const auto& translations = dictionaries->translations;
        auto it = translations.find(Key{domain, key});
        if (it == translations.end()) return source;
        if (present && !it->second.missing && it->second.source == source) {
            if (!pvfHit.test_and_set()) log("PVF 中文词典已实际命中");
            return it->second.target.c_str();
        }
        // 只补全显式登记的缺失键，且必须等原生文本域已加载完毕。
        if (!present && it->second.missing && manager && domain >= 0) {
            auto begin = *reinterpret_cast<const uintptr_t*>(static_cast<unsigned char*>(manager) + 0x80);
            auto end = *reinterpret_cast<const uintptr_t*>(static_cast<unsigned char*>(manager) + 0x88);
            if (begin && end > begin && static_cast<uintptr_t>(domain) < (end - begin) / 8) {
                if (found) *found = true;
                if (!missingHit.test_and_set()) log("缺失文本补充表已实际命中");
                return it->second.target.c_str();
            }
        }
    } catch (...) {
        // 查询路径不能将 C++ 异常传播到游戏。
    }
    return source;
}

void loadUI(TranslationTables& tables) {
    auto& uiTranslations = tables.uiTranslations;
    auto& decodedUITranslations = tables.decodedUITranslations;
    std::ifstream in(moduleDirectory / L"ui.dloc", std::ios::binary);
    std::array<char, 8> magic{};
    std::array<unsigned char, 32> resourceBinding{};
    in.read(magic.data(), magic.size());
    // 保留词典头部来源字段的读取位置，但不把它绑定到当前客户端 dstr.dat。
    in.read(reinterpret_cast<char*>(resourceBinding.data()), resourceBinding.size());
    if (!in || std::memcmp(magic.data(), "DFOUI001", 8))
        throw std::runtime_error("界面词典头无效");
    auto count = number(in);
    if (count > 100000) throw std::runtime_error("界面词典记录数无效");
    for (uint32_t i = 0; i < count; ++i) {
        auto id = number(in);
        auto source = text(in);
        auto target = text(in);
        // 界面来源存在不同消费路径：仅在原生返回值确实已解码时使用解码译文。
        if (source.find(L"\\n") != std::wstring::npos) {
            auto decodedSource = source, decodedTarget = target;
            decodeNewlines(decodedSource);
            decodeNewlines(decodedTarget);
            decodedUITranslations.emplace(id, Translation{std::move(decodedSource), std::move(decodedTarget)});
        }
        if (!uiTranslations.emplace(id, Translation{std::move(source), std::move(target)}).second)
            throw std::runtime_error("界面词典编号重复");
    }
    if (in.peek() != std::char_traits<char>::eof()) throw std::runtime_error("界面词典尾部无效");
}

const wchar_t* __fastcall lookupUI(unsigned int id) {
    const wchar_t* source = originalUILookup(id);
    if (!source || !dictionaries) return source;
    const auto& uiTranslations = dictionaries->uiTranslations;
    const auto& decodedUITranslations = dictionaries->decodedUITranslations;
    auto it = uiTranslations.find(id);
    if (it != uiTranslations.end() && it->second.source == source) {
        if (!uiHit.test_and_set()) log("界面中文词典已实际命中");
        return it->second.target.c_str();
    }
    auto decoded = decodedUITranslations.find(id);
    if (decoded != decodedUITranslations.end() && decoded->second.source == source) {
        if (!uiHit.test_and_set()) log("界面中文词典已实际命中");
        return decoded->second.target.c_str();
    }
    return source;
}

void absoluteJump(unsigned char* destination, const void* target) {
    destination[0] = 0xff; destination[1] = 0x25;
    std::memset(destination + 2, 0, 4);
    std::memcpy(destination + 6, &target, 8);
}

void localizeQuantity() {
    // 沿用已核实的同长度加密文本记录，但只改本进程内存。
    constexpr unsigned char before[] = {
        0x00,0x54,0x5d,0x2a,0xd1,0x4c,0x02,0x9a,0x19,0xf0,0x6d,
        0x4f,0x53,0x1c,0x0c,0x73,0xac,0xf1,0x50,0x7b,0x94,0x0c
    };
    constexpr unsigned char after[] = {
        0x00,0x54,0x5d,0x2a,0xd1,0x4c,0x02,0x9a,0x19,0xf0,0x6d,
        0x4f,0x53,0x1c,0x63,0x3d,0xc4,0xf1,0x5e,0xc9,0x7c,0x64
    };
    auto target = reinterpret_cast<unsigned char*>(GetModuleHandleW(nullptr)) + 0xa856af8;
    if (!std::memcmp(target, after, sizeof(after))) return;
    if (std::memcmp(target, before, sizeof(before))) throw std::runtime_error("数量文本版本不匹配");
    DWORD protection = 0, unused = 0;
    if (!VirtualProtect(target, sizeof(after), PAGE_READWRITE, &protection))
        throw std::runtime_error("无法写入内存数量文本");
    std::memcpy(target, after, sizeof(after));
    if (!VirtualProtect(target, sizeof(after), protection, &unused))
        throw std::runtime_error("无法恢复数量文本保护");
}

void* installHook(uintptr_t rva, const unsigned char* expected, size_t length, void* replacementFunction) {
    auto target = reinterpret_cast<unsigned char*>(GetModuleHandleW(nullptr)) + rva;
    if (std::memcmp(target, expected, length)) throw std::runtime_error("文本查询函数版本不匹配");
    auto trampoline = static_cast<unsigned char*>(VirtualAlloc(nullptr, length + 14,
        MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
    if (!trampoline) throw std::runtime_error("无法分配原生调用桥");
    std::memcpy(trampoline, expected, length);
    absoluteJump(trampoline + length, target + length);
    DWORD protection = 0;
    if (!VirtualProtect(trampoline, length + 14, PAGE_EXECUTE_READ, &protection)) {
        VirtualFree(trampoline, 0, MEM_RELEASE);
        throw std::runtime_error("无法保护原生调用桥");
    }
    FlushInstructionCache(GetCurrentProcess(), trampoline, length + 14);
    std::vector<unsigned char> replacement(length, 0x90);
    absoluteJump(replacement.data(), replacementFunction);
    if (!VirtualProtect(target, length, PAGE_EXECUTE_READWRITE, &protection)) {
        VirtualFree(trampoline, 0, MEM_RELEASE);
        throw std::runtime_error("无法写入内存文本入口");
    }
    std::memcpy(target, replacement.data(), replacement.size());
    DWORD unused = 0;
    if (!VirtualProtect(target, length, protection, &unused) ||
        !FlushInstructionCache(GetCurrentProcess(), target, length))
        throw std::runtime_error("文本入口保护或指令缓存刷新失败");
    return trampoline;
}

void install() {
    // 当前 EXE 147BF9290：RCX 管理器、EDX 域、R8 UTF-16 键、R9 可空 bool*。
    // 前 17 字节为完整指令，均无 RIP 相对访问或相对跳转。
    constexpr unsigned char expected[] = {
        0x48,0x89,0x5c,0x24,0x18,0x55,0x56,0x57,0x48,0x83,0xec,0x20,0x4c,0x89,0x74,0x24,0x40
    };
    originalLookup = reinterpret_cast<Lookup>(installHook(0x7bf9290, expected, sizeof(expected), reinterpret_cast<void*>(&lookup)));
    // 当前 14723C170 首 20 字节均为位置无关的完整指令。
    constexpr unsigned char uiExpected[] = {
        0x48,0x8b,0xc4,0x57,0x48,0x81,0xec,0x70,0x02,0x00,0x00,
        0x48,0xc7,0x44,0x24,0x38,0xfe,0xff,0xff,0xff
    };
    originalUILookup = reinterpret_cast<UILookup>(installHook(0x723c170, uiExpected, sizeof(uiExpected), reinterpret_cast<void*>(&lookupUI)));
}
}

// 只能由启动器在客户端主线程尚未恢复时调用；不得对已运行的游戏热安装。
// DllMain 内不加载文件、不等待线程、不安装挂钩。
extern "C" __declspec(dllexport) DWORD WINAPI InitializeLocalization(void*) {
    std::lock_guard<std::mutex> lock(initialization);
    if (installed) return 0;
    try {
        if (dictionaries) throw std::runtime_error("汉化入口安装未完成，不能重复初始化");
        moduleDirectory = modulePath(module).parent_path();
        auto loaded = std::make_unique<TranslationTables>();
        loadDictionary(*loaded);
        loadUI(*loaded);
        HMODULE pinned = nullptr;
        if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
            reinterpret_cast<LPCWSTR>(&InitializeLocalization), &pinned))
            throw std::runtime_error("无法固定汉化模块生命周期");
        localizeQuantity();
        // 发布后不再修改词典；即使后续只安装了一部分入口，也不能释放它引用的文本。
        dictionaries = loaded.release();
        install();
        installed = true;
        log("汉化文本查询已接入");
        return 0;
    } catch (const std::exception& error) {
        if (!moduleDirectory.empty()) log(error.what());
        return 1;
    } catch (...) {
        if (!moduleDirectory.empty()) log("汉化初始化异常");
        return 2;
    }
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        module = instance;
        // 静态 CRT 需要线程通知，不能调用 DisableThreadLibraryCalls。
    }
    return TRUE;
}
