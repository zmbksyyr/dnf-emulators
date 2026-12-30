#pragma once
#include <windows.h>
#include <bcrypt.h>
#include <array>
#include <cstring>
#include <string>

namespace mo90 {
struct File {
  HANDLE h;
  explicit File(const std::wstring& name) : h(CreateFileW(name.c_str(), GENERIC_READ, FILE_SHARE_READ,
      nullptr, OPEN_EXISTING, FILE_FLAG_SEQUENTIAL_SCAN | FILE_FLAG_OPEN_REPARSE_POINT, nullptr)) {}
  ~File() { if (h != INVALID_HANDLE_VALUE) CloseHandle(h); }
};
struct Algorithm {
  BCRYPT_ALG_HANDLE h = nullptr;
  explicit Algorithm(LPCWSTR kind) { if (BCryptOpenAlgorithmProvider(&h, kind, nullptr, 0) < 0) h = nullptr; }
  ~Algorithm() { if (h) BCryptCloseAlgorithmProvider(h,0); }
};
inline bool checkFile(BCRYPT_ALG_HANDLE alg, const std::wstring& name, const BYTE* digest) {
  File file(name);
  BCRYPT_HASH_HANDLE hash = nullptr;
  if (file.h == INVALID_HANDLE_VALUE || BCryptCreateHash(alg,&hash,nullptr,0,nullptr,0,0)<0) return false;
  BYTE chunk[65536], sum[32];
  DWORD n = 0;
  bool ok = false;
  while (ReadFile(file.h,chunk,sizeof(chunk),&n,nullptr)) {
    if (!n) { ok = BCryptFinishHash(hash,sum,32,0)>=0 && std::memcmp(sum,digest,32)==0; break; }
    if (BCryptHashData(hash,chunk,n,0)<0) break;
  }
  BCryptDestroyHash(hash);
  return ok;
}
inline bool checkRelease(const std::wstring& root) {
  HRSRC resource = FindResourceW(nullptr, MAKEINTRESOURCEW(52), RT_RCDATA);
  if (!resource || SizeofResource(nullptr, resource)!=96) return false;
  auto pinned = static_cast<const BYTE*>(LockResource(LoadResource(nullptr,resource)));
  File stamp(root+L"\\app\\mo90.release");
  LARGE_INTEGER size{};
  constexpr ULONG signedLength = 32 * (2 + 12); // marker, edition, eight launcher/game files and four helper files
  BYTE data[signedLength + 64], digest[32];
  DWORD n = 0;
  if (!pinned || stamp.h == INVALID_HANDLE_VALUE || !GetFileSizeEx(stamp.h,&size) || size.QuadPart!=sizeof(data) ||
      !ReadFile(stamp.h,data,sizeof(data),&n,nullptr) || n!=sizeof(data) || std::memcmp(pinned+64,data,32)!=0) return false;
  Algorithm sha(BCRYPT_SHA256_ALGORITHM), ecdsa(BCRYPT_ECDSA_P256_ALGORITHM);
  if (!sha.h || !ecdsa.h || BCryptHash(sha.h,nullptr,0,data,signedLength,digest,32)<0) return false;
  struct { BCRYPT_ECCKEY_BLOB hdr; BYTE xy[64]; } pub{{BCRYPT_ECDSA_PUBLIC_P256_MAGIC,32},{}};
  std::memcpy(pub.xy,pinned,sizeof(pub.xy));
  BCRYPT_KEY_HANDLE key = nullptr;
  if (BCryptImportKeyPair(ecdsa.h,nullptr,BCRYPT_ECCPUBLIC_BLOB,&key,reinterpret_cast<BYTE*>(&pub),sizeof(pub),0)<0) return false;
  const auto status = BCryptVerifySignature(key,nullptr,digest,32,data+signedLength,64,0);
  BCryptDestroyKey(key);
  if (status<0) return false;
  // The managed core also checks the selected game directory immediately before login.
  constexpr const wchar_t* files[] = {L"墨客登录器.exe", L"app\\DNF90.exe", L"app\\DNF90.Core.exe", L"app\\data\\app.so",
    L"app\\K7P4.dll", L"app\\V2N8.dll", L"app\\Q6R3.dll"};
  for (size_t i=0; i<sizeof(files)/sizeof(files[0]); ++i)
    if (!checkFile(sha.h,root+L"\\"+files[i],data+64+32*i)) return false;
  return true;
}
}
