#include "../src/version_signatures.hpp"
#include <cassert>
#include <cstdio>
#include <vector>
int main() {
 unsigned checks=0;
 for(const auto& p:kProfiles) {
  assert(select_profile(kProfiles,2,p.imageSize,p.timestamp,p.sha256)==&p);++checks;
  assert(!select_profile(kProfiles,2,p.imageSize+1,p.timestamp,p.sha256));++checks;
  assert(!select_profile(kProfiles,2,p.imageSize,p.timestamp+1,p.sha256));++checks;
  assert(!select_profile(kProfiles,2,p.imageSize,p.timestamp,"unknown"));++checks;
  for(std::size_t j=0;j<p.signatureCount;++j) {
   const auto& sig=p.signatures[j];std::vector<unsigned char> bytes(sig.data,sig.data+sig.size);
   assert(match_signature(sig,bytes.data(),bytes.size(),0));++checks;
   assert(!match_signature(sig,bytes.data(),bytes.size()-1,0));++checks;
   for(std::size_t i=0;i<bytes.size();++i) {bytes[i]^=1;assert(!match_signature(sig,bytes.data(),bytes.size(),0));++checks;bytes[i]^=1;}
  }
 }
 const unsigned char original[]={0xaa,0x00,0x10,0x40,0x00,0xbb};
 Signature relocated{"test",0,original,6,{1},1};
 unsigned char memory[]={0xaa,0x00,0x10,0x50,0x00,0xbb};
 assert(match_signature(relocated,memory,6,0x100000));++checks;
 assert(!match_signature(relocated,memory,6,0));++checks;
 memory[2]^=1;assert(!match_signature(relocated,memory,6,0x100000));++checks;
 relocated.reloc[0]=5;assert(!match_signature(relocated,memory,6,0x100000));++checks;
 std::printf("PASS %u version/signature checks including every code-byte mutation, both profiles, relocated values and truncation\n",checks);
}
