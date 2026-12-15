#define WIN32_LEAN_AND_MEAN
#define _WINSOCK_DEPRECATED_NO_WARNINGS
#include <winsock2.h>
#include <ws2tcpip.h>
#include <mswsock.h>
#include <windns.h>
#include <cstdlib>
#include <cstring>
#include <cwchar>
#include "network.h"
#include "logging.h"
#include <MinHook.h>

namespace {
IN_ADDR Own4{};
IN6_ADDR Own6{};
bool Has4 = false, Has6 = false, Configured = false;
decltype(&connect) RealConnect = nullptr;
decltype(&WSAConnect) RealWSAConnect = nullptr;
decltype(&sendto) RealSendTo = nullptr;
decltype(&WSASendTo) RealWSASendTo = nullptr;
decltype(&getaddrinfo) RealGetAddrInfo = nullptr;
decltype(&GetAddrInfoW) RealGetAddrInfoW = nullptr;
decltype(&GetAddrInfoExW) RealGetAddrInfoExW = nullptr;
decltype(&gethostbyname) RealGetHostByName = nullptr;
decltype(&getnameinfo) RealGetNameInfo = nullptr;
decltype(&GetNameInfoW) RealGetNameInfoW = nullptr;
decltype(&WSAIoctl) RealWSAIoctl = nullptr;
const GUID ConnectExGuid = WSAID_CONNECTEX;
const GUID SendMsgGuid = WSAID_WSASENDMSG;

bool Allowed4(const IN_ADDR& value) {
    return Has4 && !std::memcmp(&value, &Own4, sizeof(value));
}

bool Allowed6(const IN6_ADDR& value) {
    if (IN6_IS_ADDR_V4MAPPED(&value)) {
        IN_ADDR v4{};
        std::memcpy(&v4, reinterpret_cast<const unsigned char*>(&value) + 12, sizeof(v4));
        return Allowed4(v4);
    }
    return Has6 && !std::memcmp(&value, &Own6, sizeof(value));
}

bool Allowed(const sockaddr* value, int length) {
    // Let Winsock handle absent addresses, including connected datagram sends.
    if (!value) return true;
    if (length < static_cast<int>(sizeof(value->sa_family))) return false;
    if (value->sa_family == AF_UNSPEC) return true; // UDP disconnect, no new destination.
    if (value->sa_family == AF_INET && length >= static_cast<int>(sizeof(sockaddr_in)))
        return Allowed4(reinterpret_cast<const sockaddr_in*>(value)->sin_addr);
    if (value->sa_family == AF_INET6 && length >= static_cast<int>(sizeof(sockaddr_in6)))
        return Allowed6(reinterpret_cast<const sockaddr_in6*>(value)->sin6_addr);
    return false;
}

bool NumericAllowed(const char* value) {
    if (!value) return true;
    IN_ADDR v4{};
    IN6_ADDR v6{};
    return (InetPtonA(AF_INET, value, &v4) == 1 && Allowed4(v4)) ||
        (InetPtonA(AF_INET6, value, &v6) == 1 && Allowed6(v6));
}

bool NumericAllowed(const wchar_t* value) {
    if (!value) return true;
    IN_ADDR v4{};
    IN6_ADDR v6{};
    return (InetPtonW(AF_INET, value, &v4) == 1 && Allowed4(v4)) ||
        (InetPtonW(AF_INET6, value, &v6) == 1 && Allowed6(v6));
}

void Block(const wchar_t* api, const sockaddr* target, int length) {
    wchar_t ip[64] = L"<invalid-address>";
    unsigned port = 0;
    if (target && length >= static_cast<int>(sizeof(sockaddr_in)) && target->sa_family == AF_INET) {
        const auto* v4 = reinterpret_cast<const sockaddr_in*>(target);
        InetNtopW(AF_INET, const_cast<IN_ADDR*>(&v4->sin_addr), ip, _countof(ip));
        port = ntohs(v4->sin_port);
    } else if (target && length >= static_cast<int>(sizeof(sockaddr_in6)) && target->sa_family == AF_INET6) {
        const auto* v6 = reinterpret_cast<const sockaddr_in6*>(target);
        InetNtopW(AF_INET6, const_cast<IN6_ADDR*>(&v6->sin6_addr), ip, _countof(ip));
        port = ntohs(v6->sin6_port);
    }
    wchar_t message[160]{};
    swprintf_s(message, L"%ls denied destination=%ls port=%u", api, ip, port);
    LoggingHost(message);
    WSASetLastError(WSAEACCES);
}

void BlockName(const wchar_t* api, const wchar_t* host) {
    wchar_t message[320]{};
    _snwprintf_s(message, _countof(message), _TRUNCATE, L"%ls denied DNS host=%.240ls", api, host);
    LoggingHost(message);
    WSASetLastError(WSAHOST_NOT_FOUND);
}

void BlockName(const wchar_t* api, const char* host) {
    wchar_t text[256]{};
    for (size_t i = 0; i < _countof(text) - 1 && host[i]; ++i)
        text[i] = static_cast<unsigned char>(host[i]);
    BlockName(api, text);
}

int WSAAPI HookConnect(SOCKET socket, const sockaddr* target, int length) {
    if (!Allowed(target, length)) { Block(L"connect", target, length); return SOCKET_ERROR; }
    return RealConnect(socket, target, length);
}

int WSAAPI HookWSAConnect(SOCKET socket, const sockaddr* target, int length,
    LPWSABUF caller, LPWSABUF callee, LPQOS sendQos, LPQOS recvQos) {
    if (!Allowed(target, length)) { Block(L"WSAConnect", target, length); return SOCKET_ERROR; }
    return RealWSAConnect(socket, target, length, caller, callee, sendQos, recvQos);
}

int WSAAPI HookSendTo(SOCKET socket, const char* bytes, int count, int flags,
    const sockaddr* target, int length) {
    if (!Allowed(target, length)) { Block(L"sendto", target, length); return SOCKET_ERROR; }
    return RealSendTo(socket, bytes, count, flags, target, length);
}

int WSAAPI HookWSASendTo(SOCKET socket, LPWSABUF buffers, DWORD count, LPDWORD sent,
    DWORD flags, const sockaddr* target, int length, LPWSAOVERLAPPED overlapped,
    LPWSAOVERLAPPED_COMPLETION_ROUTINE completion) {
    if (!Allowed(target, length)) { Block(L"WSASendTo", target, length); return SOCKET_ERROR; }
    return RealWSASendTo(socket, buffers, count, sent, flags, target, length, overlapped, completion);
}

int WSAAPI HookGetAddrInfo(PCSTR host, PCSTR service, const ADDRINFOA* hints, PADDRINFOA* result) {
    if (!NumericAllowed(host)) {
        if (result) *result = nullptr;
        BlockName(L"getaddrinfo", host);
        return WSAHOST_NOT_FOUND;
    }
    return RealGetAddrInfo(host, service, hints, result);
}

int WSAAPI HookGetAddrInfoW(PCWSTR host, PCWSTR service, const ADDRINFOW* hints, PADDRINFOW* result) {
    if (!NumericAllowed(host)) {
        if (result) *result = nullptr;
        BlockName(L"GetAddrInfoW", host);
        return WSAHOST_NOT_FOUND;
    }
    return RealGetAddrInfoW(host, service, hints, result);
}

hostent* WSAAPI HookGetHostByName(const char* host) {
    if (!host) { BlockName(L"gethostbyname", L"<null>"); return nullptr; }
    if (!NumericAllowed(host)) { BlockName(L"gethostbyname", host); return nullptr; }
    return RealGetHostByName(host);
}

int WSAAPI HookGetAddrInfoExW(PCWSTR host, PCWSTR service, DWORD nameSpace, LPGUID provider,
    const ADDRINFOEXW* hints, PADDRINFOEXW* result, timeval* timeout, LPOVERLAPPED overlapped,
    LPLOOKUPSERVICE_COMPLETION_ROUTINE completion, LPHANDLE cancel) {
    if (!NumericAllowed(host)) {
        if (result) *result = nullptr;
        if (cancel) *cancel = nullptr;
        BlockName(L"GetAddrInfoExW", host);
        return WSAHOST_NOT_FOUND; // Synchronous failure; no completion is scheduled.
    }
    return RealGetAddrInfoExW(host, service, nameSpace, provider, hints, result, timeout, overlapped, completion, cancel);
}

hostent* WSAAPI HookGetHostByAddr(const char*, int, int) {
    BlockName(L"gethostbyaddr", L"<reverse lookup>");
    return nullptr;
}

int WSAAPI HookGetNameInfo(const sockaddr* target, socklen_t length, PCHAR host, DWORD hostSize,
    PCHAR service, DWORD serviceSize, INT flags) {
    if (flags & NI_NUMERICHOST)
        return RealGetNameInfo(target, length, host, hostSize, service, serviceSize, flags);
    if (host && hostSize) *host = 0;
    if (service && serviceSize) *service = 0;
    BlockName(L"getnameinfo", L"<reverse lookup>");
    return WSAHOST_NOT_FOUND;
}

int WSAAPI HookGetNameInfoW(const sockaddr* target, socklen_t length, PWCHAR host, DWORD hostSize,
    PWCHAR service, DWORD serviceSize, INT flags) {
    if (flags & NI_NUMERICHOST)
        return RealGetNameInfoW(target, length, host, hostSize, service, serviceSize, flags);
    if (host && hostSize) *host = 0;
    if (service && serviceSize) *service = 0;
    BlockName(L"GetNameInfoW", L"<reverse lookup>");
    return WSAHOST_NOT_FOUND;
}

DNS_STATUS WINAPI HookDnsQueryA(PCSTR host, WORD, DWORD, PVOID, PDNS_RECORD* result, PVOID* reserved) {
    if (result) *result = nullptr;
    if (reserved) *reserved = nullptr;
    BlockName(L"DnsQuery_A/UTF8", host ? host : "<null>");
    SetLastError(DNS_ERROR_RCODE_REFUSED);
    return DNS_ERROR_RCODE_REFUSED;
}

DNS_STATUS WINAPI HookDnsQueryW(PCWSTR host, WORD, DWORD, PVOID, PDNS_RECORD* result, PVOID* reserved) {
    if (result) *result = nullptr;
    if (reserved) *reserved = nullptr;
    BlockName(L"DnsQuery_W", host ? host : L"<null>");
    SetLastError(DNS_ERROR_RCODE_REFUSED);
    return DNS_ERROR_RCODE_REFUSED;
}

DNS_STATUS WINAPI HookDnsQueryEx(PDNS_QUERY_REQUEST request, PDNS_QUERY_RESULT result, PDNS_QUERY_CANCEL cancel) {
    if (result) {
        result->QueryStatus = DNS_ERROR_RCODE_REFUSED;
        result->pQueryRecords = nullptr;
    }
    if (cancel) std::memset(cancel, 0, sizeof(*cancel));
    BlockName(L"DnsQueryEx", request && request->QueryName ? request->QueryName : L"<null>");
    SetLastError(DNS_ERROR_RCODE_REFUSED);
    return DNS_ERROR_RCODE_REFUSED; // No query, event or callback is queued.
}

// Query the original provider for this socket, rather than sharing an extension
// pointer captured from a potentially different Winsock provider.
template<class T> T Extension(SOCKET socket, const GUID& id) {
    T function = nullptr;
    DWORD bytes = 0;
    if (RealWSAIoctl(socket, SIO_GET_EXTENSION_FUNCTION_POINTER, const_cast<GUID*>(&id), sizeof(id),
        &function, sizeof(function), &bytes, nullptr, nullptr) == SOCKET_ERROR) return nullptr;
    if (!function || bytes != sizeof(function)) {
        WSASetLastError(WSAEOPNOTSUPP);
        return nullptr;
    }
    return function;
}

BOOL PASCAL HookConnectEx(SOCKET socket, const sockaddr* target, int length,
    PVOID bytes, DWORD count, LPDWORD sent, LPOVERLAPPED overlapped) {
    if (!Allowed(target, length)) { Block(L"ConnectEx", target, length); return FALSE; }
    const auto function = Extension<LPFN_CONNECTEX>(socket, ConnectExGuid);
    return function ? function(socket, target, length, bytes, count, sent, overlapped) : FALSE;
}

INT WSAAPI HookWSASendMsg(SOCKET socket, LPWSAMSG message, DWORD flags, LPDWORD sent,
    LPWSAOVERLAPPED overlapped, LPWSAOVERLAPPED_COMPLETION_ROUTINE completion) {
    if (message && !Allowed(message->name, message->namelen)) {
        Block(L"WSASendMsg", message->name, message->namelen);
        return SOCKET_ERROR;
    }
    const auto function = Extension<LPFN_WSASENDMSG>(socket, SendMsgGuid);
    return function ? function(socket, message, flags, sent, overlapped, completion) : SOCKET_ERROR;
}

int WSAAPI HookWSAIoctl(SOCKET socket, DWORD code, LPVOID input, DWORD inputSize,
    LPVOID output, DWORD outputSize, LPDWORD returned, LPWSAOVERLAPPED overlapped,
    LPWSAOVERLAPPED_COMPLETION_ROUTINE completion) {
    // A pending query could publish the unwrapped function after this hook
    // returns. Reject asynchronous forms for the two destination extensions.
    GUID requested{};
    SIZE_T copied = 0;
    if (code == SIO_GET_EXTENSION_FUNCTION_POINTER && input && inputSize == sizeof(requested)
        && (overlapped || completion)
        && ReadProcessMemory(GetCurrentProcess(), input, &requested, sizeof(requested), &copied)
        && copied == sizeof(requested)
        && (!std::memcmp(&requested, &ConnectExGuid, sizeof(requested)) ||
            !std::memcmp(&requested, &SendMsgGuid, sizeof(requested)))) {
        LoggingHost(L"WSAIoctl denied asynchronous destination-extension query");
        WSASetLastError(WSAEACCES);
        return SOCKET_ERROR;
    }
    const int result = RealWSAIoctl(socket, code, input, inputSize, output, outputSize, returned, overlapped, completion);
    const int error = WSAGetLastError();
    if (result == 0 && code == SIO_GET_EXTENSION_FUNCTION_POINTER && input && inputSize == sizeof(GUID)
        && output && outputSize >= sizeof(void*)) {
        if (!std::memcmp(input, &ConnectExGuid, sizeof(GUID))) {
            const LPFN_CONNECTEX wrapper = HookConnectEx;
            std::memcpy(output, &wrapper, sizeof(wrapper));
        } else if (!std::memcmp(input, &SendMsgGuid, sizeof(GUID))) {
            const LPFN_WSASENDMSG wrapper = HookWSASendMsg;
            std::memcpy(output, &wrapper, sizeof(wrapper));
        }
    }
    WSASetLastError(error);
    return result;
}
}

bool NetworkAddressAllowed(const sockaddr* target, int length) { return Allowed(target, length); }

bool NetworkInitialize(const wchar_t* ownIp) {
    if (Configured || !ownIp || !*ownIp) { SetLastError(ERROR_INVALID_PARAMETER); return false; }
    Has4 = InetPtonW(AF_INET, ownIp, &Own4) == 1;
    Has6 = !Has4 && InetPtonW(AF_INET6, ownIp, &Own6) == 1;
    if (!Has4 && !Has6) { SetLastError(ERROR_INVALID_PARAMETER); return false; }
    if (Has6 && IN6_IS_ADDR_V4MAPPED(&Own6)) {
        std::memcpy(&Own4, reinterpret_cast<const unsigned char*>(&Own6) + 12, sizeof(Own4));
        Has4 = true;
    }
    // Keep dnsapi in this DLL/host's static dependencies without calling it.
    decltype(&DnsQuery_W) volatile dnsDependency = &DnsQuery_W;
    (void)dnsDependency;
    HMODULE winsock = GetModuleHandleW(L"ws2_32.dll");
    HMODULE dns = GetModuleHandleW(L"dnsapi.dll");
    if (!winsock || !dns) { SetLastError(ERROR_MOD_NOT_FOUND); return false; }
    struct Hook { const char* Name; LPVOID Entry; LPVOID* Original; HMODULE Module = nullptr; };
    const Hook hooks[]{
        {"connect", reinterpret_cast<LPVOID>(HookConnect), reinterpret_cast<LPVOID*>(&RealConnect)},
        {"WSAConnect", reinterpret_cast<LPVOID>(HookWSAConnect), reinterpret_cast<LPVOID*>(&RealWSAConnect)},
        {"sendto", reinterpret_cast<LPVOID>(HookSendTo), reinterpret_cast<LPVOID*>(&RealSendTo)},
        {"WSASendTo", reinterpret_cast<LPVOID>(HookWSASendTo), reinterpret_cast<LPVOID*>(&RealWSASendTo)},
        {"getaddrinfo", reinterpret_cast<LPVOID>(HookGetAddrInfo), reinterpret_cast<LPVOID*>(&RealGetAddrInfo)},
        {"GetAddrInfoW", reinterpret_cast<LPVOID>(HookGetAddrInfoW), reinterpret_cast<LPVOID*>(&RealGetAddrInfoW)},
        {"GetAddrInfoExW", reinterpret_cast<LPVOID>(HookGetAddrInfoExW), reinterpret_cast<LPVOID*>(&RealGetAddrInfoExW)},
        {"gethostbyname", reinterpret_cast<LPVOID>(HookGetHostByName), reinterpret_cast<LPVOID*>(&RealGetHostByName)},
        {"gethostbyaddr", reinterpret_cast<LPVOID>(HookGetHostByAddr), nullptr},
        {"getnameinfo", reinterpret_cast<LPVOID>(HookGetNameInfo), reinterpret_cast<LPVOID*>(&RealGetNameInfo)},
        {"GetNameInfoW", reinterpret_cast<LPVOID>(HookGetNameInfoW), reinterpret_cast<LPVOID*>(&RealGetNameInfoW)},
        {"WSAIoctl", reinterpret_cast<LPVOID>(HookWSAIoctl), reinterpret_cast<LPVOID*>(&RealWSAIoctl)},
        {"DnsQuery_A", reinterpret_cast<LPVOID>(HookDnsQueryA), nullptr, dns},
        {"DnsQuery_UTF8", reinterpret_cast<LPVOID>(HookDnsQueryA), nullptr, dns},
        {"DnsQuery_W", reinterpret_cast<LPVOID>(HookDnsQueryW), nullptr, dns},
        {"DnsQueryEx", reinterpret_cast<LPVOID>(HookDnsQueryEx), nullptr, dns},
    };
    LPVOID targets[_countof(hooks)]{};
    size_t installed = 0;
    for (const auto& hook : hooks) {
        const auto target = reinterpret_cast<LPVOID>(GetProcAddress(hook.Module ? hook.Module : winsock, hook.Name));
        if (!target || MH_CreateHook(target, hook.Entry, hook.Original) != MH_OK) break;
        targets[installed++] = target;
    }
    if (installed != _countof(hooks)) {
        while (installed) MH_RemoveHook(targets[--installed]);
        SetLastError(ERROR_FUNCTION_FAILED);
        return false;
    }
    Configured = true;
    return true;
}
bool NetworkInitializeFromCommandLine(const wchar_t* commandLine) {
    if (!commandLine) commandLine = GetCommandLineW();
    wchar_t ownIp[80]{};
    // '?' cannot occur in an executable filename. Quotes around the whole
    // argument do not affect these delimiters; quotes around the IP are invalid.
    const wchar_t* start = wcschr(commandLine, L'?');
    const wchar_t* end = start ? wcschr(++start, L'?') : nullptr;
    if (end && end > start && static_cast<size_t>(end - start) < _countof(ownIp))
        wmemcpy(ownIp, start, end - start);
    return NetworkInitialize(ownIp);
}
