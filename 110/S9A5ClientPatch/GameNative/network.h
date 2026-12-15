#pragma once

struct sockaddr;

// The caller initializes MinHook first and enables all created hooks after
// every component has initialized. ownIp is a fixed numeric command-line server IP.
// Initialize before any target socket is connected. Connected send/WSASend are
// covered by the earlier destination check; they are not independently hooked.
// ws2_32/dnsapi are static dependencies; this function never loads a DLL.
bool NetworkInitialize(const wchar_t* ownIp);
bool NetworkAddressAllowed(const sockaddr* address, int length);

// Exact address only (any port). No implicit loopback, private-range or DNS allowance.
// The first two '?' delimiters enclose the numeric IP; no 16-token validation.
// Missing/invalid IP fails initialization.
// commandLine is optional for isolated parser tests; production uses GetCommandLineW().
bool NetworkInitializeFromCommandLine(const wchar_t* commandLine = nullptr);
