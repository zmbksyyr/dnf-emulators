#pragma once
#include <cstddef>
#include <cstdint>
#include <cstring>
struct Signature { const char* name; std::uint32_t rva; const unsigned char* data; std::size_t size; std::uint32_t reloc[256]; std::size_t relocCount; };
struct VersionProfile { const char* name; std::uint32_t imageSize, timestamp, imageBase; const char* sha256; const Signature* signatures; std::size_t signatureCount; };
inline const VersionProfile* select_profile(const VersionProfile* profiles, std::size_t count, std::uint32_t image, std::uint32_t stamp, const char* hash) {
 for(std::size_t i=0;i<count;++i) if(profiles[i].imageSize==image && profiles[i].timestamp==stamp && std::strcmp(profiles[i].sha256,hash)==0) return &profiles[i];
 return nullptr;
}
inline bool match_signature(const Signature& s,const unsigned char* memory,std::size_t size,std::uint32_t delta) {
 if(size!=s.size || s.relocCount>256)return false;
 std::size_t at=0;
 for(std::size_t i=0;i<s.relocCount;++i) {
  const std::size_t off=s.reloc[i];if(off<at || off+4>size)return false;
  if(std::memcmp(memory+at,s.data+at,off-at)!=0)return false;
  std::uint32_t expected=0,actual=0;std::memcpy(&expected,s.data+off,4);std::memcpy(&actual,memory+off,4);
  if(actual!=expected+delta)return false;
  at=off+4;
 }
 return std::memcmp(memory+at,s.data+at,size-at)==0;
}
