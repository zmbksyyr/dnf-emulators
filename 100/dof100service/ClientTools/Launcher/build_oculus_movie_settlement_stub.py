"""Defer the argument-free native N31 handler until its Oculus movie finishes.

One pending bit belongs to the native UI thread, scene, UI manager and controller.
No packet buffer, timer, remote call, video replacement or reward mutation.
"""
import hashlib
from pathlib import Path
from build_music_absolute_path_stub import assemble

SAVE = "pushfq\npush rax\npush rcx\npush rdx\npush r8\npush r9\npush r10\npush r11\n"
RESTORE = "pop r11\npop r10\npop r9\npop r8\npop rdx\npop rcx\npop rax\npopfq\n"
# Context returns RAX=scene, RDX=UI manager, RCX=mode and R8=controller.
CONTEXT = """
mov r10,0x1111111111111111
mov rax,[r10+0xA236BF0]
test rax,rax
jz invalid
lea r9,[r10+0x7A3C458]
cmp [rax],r9
jne invalid
lea r9,[r10+0xA20AC30]
cmp dword ptr [r9+0x3B4],3
jne invalid
mov ecx,[r9+0x3B0]
cmp ecx,2
je mode_ok
cmp ecx,6
jne invalid
mode_ok:
mov rdx,[r10+0xA236FE8]
test rdx,rdx
jz invalid
mov r8,[rdx+0x21308]
test r8,r8
jz invalid
ret
invalid:
xor eax,eax
ret
"""

SOURCE = """
settle:
""" + SAVE + """
sub rsp,0x28
call context
mov r11,0x2222222222222222
test rax,rax
jz immediate
cmp dword ptr [r8+0x478],1
je movie_active
cmp dword ptr [r8+0x478],2
jne immediate
movie_active:
cmp qword ptr [r8+0x498],35
jne immediate
cmp qword ptr [r8+0x4A0],35
jb immediate
mov r9,[r8+0x488]
test r9,r9
jz immediate
lea r10,[rip+filename]
push rcx

compare_name:
movzx ecx,word ptr [r9]
cmp cx,word ptr [r10]
jne wrong_name
lea r9,[r9+2]
lea r10,[r10+2]
cmp word ptr [r10-2],0
jne compare_name
pop rcx
mov [r11+4],ecx
mov [r11+8],rax
mov [r11+16],rdx
mov [r11+24],r8
mov r9,0x48
mov r9,qword ptr gs:[r9]
mov [r11+48],r9
mov dword ptr [r11],1
inc dword ptr [r11+32]
lea rsp,[rsp+0x28]
""" + RESTORE + """
ret
wrong_name:
pop rcx
immediate:
cmp dword ptr [r11],0
je immediate_clean
mov dword ptr [r11],0
inc dword ptr [r11+40]
immediate_clean:
lea rsp,[rsp+0x28]
""" + RESTORE + """
jmp native_settle
.byte 0xCC,0x55,0x50,0x44,0x41,0x54,0x45,0xCC
update:
push rbx
sub rsp,0x30
mov rbx,rcx
call native_update
""" + SAVE + """
sub rsp,0x80
movdqu [rsp+0x20],xmm0
movdqu [rsp+0x30],xmm1
movdqu [rsp+0x40],xmm2
movdqu [rsp+0x50],xmm3
movdqu [rsp+0x60],xmm4
movdqu [rsp+0x70],xmm5
mov r11,0x2222222222222222
cmp dword ptr [r11],0
je update_done
mov r9,0x48
mov r9,qword ptr gs:[r9]
cmp [r11+48],r9
jne update_done
call context
mov r11,0x2222222222222222
test rax,rax
jz cancel
cmp [r11+8],rax
jne cancel
cmp [r11+16],rdx
jne cancel
cmp [r11+24],r8
jne cancel
cmp [r11+4],ecx
jne cancel
cmp rbx,r8
jne update_done
cmp dword ptr [r8+0x478],0
jne update_done
mov dword ptr [r11],0
inc dword ptr [r11+36]
call native_settle
jmp update_done
cancel:
mov dword ptr [r11],0
inc dword ptr [r11+40]
update_done:
movdqu xmm0,[rsp+0x20]
movdqu xmm1,[rsp+0x30]
movdqu xmm2,[rsp+0x40]
movdqu xmm3,[rsp+0x50]
movdqu xmm4,[rsp+0x60]
movdqu xmm5,[rsp+0x70]
lea rsp,[rsp+0x80]
""" + RESTORE + """
lea rsp,[rsp+0x30]
pop rbx
ret
context:
""" + CONTEXT + """
.byte 0xCC,0x53,0x45,0x54,0x54,0x4C,0x45,0xCC
native_settle:
.byte 0x48,0x8B,0xC4,0x57,0x48,0x81,0xEC,0,1,0,0
jmp qword ptr [rip+settle_return]
settle_return:
.quad 0x3333333333333333
.byte 0xCC,0x4E,0x41,0x54,0x55,0x50,0x44,0xCC
native_update:
.byte 0x40,0x53,0x48,0x83,0xEC,0x20
jmp qword ptr [rip+update_return]
update_return:
.quad 0x4444444444444444
filename:
""" + '.byte ' + ','.join(str(b) for b in ('Video/movie/Return/TheOculus_02.avi\0').encode('utf-16-le')) + '\n'


def main():
    assert len('Video/movie/Return/TheOculus_02.avi') == 35
    code = assemble(SOURCE)
    assert len(code) < 4096
    markers = dict(Update=bytes.fromhex('CC555044415445CC'), NativeSettle=bytes.fromhex('CC534554544C45CC'), NativeUpdate=bytes.fromhex('CC4E4154555044CC'))
    text = '// Generated assembly SHA256: ' + hashlib.sha256(SOURCE.encode()).hexdigest().upper() + '\n'
    text += 'static class OculusMovieSettlementStub\n{\n'
    for name, marker in markers.items():
        assert code.count(marker) == 1
        text += f'    public const int {name} = {code.index(marker)+8};\n'
    text += '    public const string Code="' + code.hex().upper() + '";\n}\n'
    Path(__file__).with_name('OculusMovieSettlementStub.cs').write_text(text, encoding='utf-8')
    print(f'Generated Oculus movie settlement bridge: {len(code)} bytes')


if __name__ == '__main__':
    main()
