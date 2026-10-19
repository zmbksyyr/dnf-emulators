"""Use naturally available local actor vitals in the network party HUD branch."""
import hashlib
from pathlib import Path
from build_music_absolute_path_stub import assemble

SOURCE = """
push rsi
push r12
push r14
sub rsp,0x28
mov r14,0x1111111111111111
mov rsi,[r15+0x6D0]
test rsi,rsi
jz fallback
cmp rsi,[r14+0xA4E3D10]
je local_actor
cmp rsi,[r14+0xA4E3CC0]
jne fallback
local_actor:
mov rax,[rsi]
test rax,rax
jz fallback
lea rdx,[r14+0x3C762C0]
cmp [rax+0xA20],rdx
jne fallback
lea rdx,[r14+0x3C76390]
cmp [rax+0xA28],rdx
jne fallback
lea rdx,[r14+0x3C778E0]
cmp [rax+0xA30],rdx
jne fallback
lea rdx,[r14+0x3C77970]
cmp [rax+0xA38],rdx
jne fallback
mov rcx,rsi
call qword ptr [rax+0xA28]
mov r12,rax
mov rcx,rsi
mov rax,[rsi]
call qword ptr [rax+0xA20]
mov r8,rax
mov r9,r12
mov edx,100
xor ecx,ecx
lea rax,[r14+0x5079770]
call rax
mov ebx,eax
mov rcx,rsi
mov rax,[rsi]
call qword ptr [rax+0xA38]
mov r12d,eax
mov rcx,rsi
mov rax,[rsi]
call qword ptr [rax+0xA30]
mov r8d,eax
mov r9d,r12d
mov edx,100
xor ecx,ecx
lea rax,[r14+0x5079720]
call rax
mov edi,eax
jmp done
fallback:
mov rcx,r15
lea rax,[r14+0x3F83DB0]
call rax
mov ebx,[rax+0x43C]
mov edi,ebx
done:
add rsp,0x28
pop r14
pop r12
pop rsi
.byte 0xFF,0x25,0,0,0,0
.quad 0x2222222222222222
"""

if __name__ == '__main__':
    code = assemble(SOURCE)
    assert len(code) < 4096
    Path(__file__).with_name('PartyVitalsStub.cs').write_text(
        '// Generated assembly SHA256: ' + hashlib.sha256(SOURCE.encode()).hexdigest().upper()
        + '\ninternal static class PartyVitalsStub\n{\n    internal const string Code="'
        + code.hex().upper() + '";\n}\n', encoding='utf-8')
    print(f'Generated party vitals bridge: {len(code)} bytes')
