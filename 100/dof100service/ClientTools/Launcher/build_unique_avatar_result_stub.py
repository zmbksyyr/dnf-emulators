"""Generate the matched Win64 ACK1787 UAV1 adapter. Requires keystone-engine."""
from keystone import Ks,KS_ARCH_X86,KS_MODE_64
from pathlib import Path
import re
assembly = r"""
push rbx
push rsi
push rdi
sub rsp, 0x40
mov rbx, rcx
mov rsi, rdx
mov rdi, r8
mov dword ptr [rsp+0x30], r9d
mov eax, dword ptr [rsp+0x80]
mov dword ptr [rsp+0x20], eax
mov dword ptr [rsp+0x38], -1
test dl, dl
jnz native
cmp r8b, 1
jne native
mov r10, 0x2222222222222222
cmp dword ptr [r10], 6
jne native
mov r11, 0x3333333333333333
mov rax, qword ptr [r11]
test rax, rax
jz native
cmp dword ptr [rax], 0x31564155
jne native
movzx edx, word ptr [rax+4]
cmp edx, 255
jae native
mov dword ptr [rsp+0x38], edx
add rax, 6
mov qword ptr [r11], rax
mov dword ptr [r10], 0
native:
mov rcx, rbx
mov rdx, rsi
mov r8, rdi
mov r9d, dword ptr [rsp+0x30]
mov rax, 0x1111111111111111
call rax
mov qword ptr [rsp+0x28], rax
cmp dword ptr [rsp+0x38], -1
je done
test rbx, rbx
jz done
mov rax, qword ptr [rbx+0x3d0]
test rax, rax
jz done
mov rax, qword ptr [rax+0x478]
test rax, rax
jz done
mov rax, qword ptr [rax+0x20]
test rax, rax
jz done
mov eax, dword ptr [rax+0x464]
cmp eax, 0
je tab0
cmp eax, 1
je tab1
cmp eax, 2
jne done
mov rcx, qword ptr [rbx+0x620]
jmp result
tab0:
mov rcx, qword ptr [rbx+0x4e0]
jmp result
tab1:
mov rcx, qword ptr [rbx+0x590]
result:
test rcx, rcx
jz done
mov edx, dword ptr [rsp+0x30]
cmp dword ptr [rcx+0x450], edx
jne done
mov rcx, qword ptr [rcx+0x468]
test rcx, rcx
jz done
mov rax, qword ptr [rcx]
test rax, rax
jz done
mov rdx, 0x4444444444444444
cmp qword ptr [rax+0x60], rdx
jne done
mov r10, qword ptr [rax+0x3d0]
mov rdx, 0x6666666666666666
cmp r10, rdx
je refresh_valid
mov rdx, 0x7777777777777777
cmp r10, rdx
jne done
refresh_valid:
mov rdx, 0x9999999999999999
cmp qword ptr [rax+0x340], rdx
jne done
mov rdx, 0xAAAAAAAAAAAAAAAA
cmp qword ptr [rax+0x328], rdx
jne done
mov rsi, r10
mov rbx, rcx
mov rax, qword ptr [rbx]
call qword ptr [rax+0x328]
lea rcx, [rax+0x518]
lea rdx, [rsp+0x38]
lea r8, [rcx+4]
mov rax, 0x8888888888888888
mov r9, rcx
and r9d, 15
test r9d, r9d
jz write_aligned0_slot
cmp r9d, 4
je write_aligned4_slot
cmp r9d, 8
je write_aligned8_slot
cmp r9d, 12
jne write_choice_slot
add rax, 0x280
jmp write_choice_slot
write_aligned0_slot:
add rax, 0xa0
jmp write_choice_slot
write_aligned4_slot:
add rax, 0x140
jmp write_choice_slot
write_aligned8_slot:
add rax, 0x1e0
write_choice_slot:
call rax
mov rcx, rbx
mov rax, qword ptr [rbx]
call qword ptr [rax+0x340]
lea rcx, [rax+0x28]
lea rdx, [rsp+0x38]
lea r8, [rcx+4]
mov rax, 0x8888888888888888
mov r9, rcx
and r9d, 15
test r9d, r9d
jz write_aligned0
cmp r9d, 4
je write_aligned4
cmp r9d, 8
je write_aligned8
cmp r9d, 12
jne write_choice
add rax, 0x280
jmp write_choice
write_aligned0:
add rax, 0xa0
jmp write_choice
write_aligned4:
add rax, 0x140
jmp write_choice
write_aligned8:
add rax, 0x1e0
write_choice:
call rax
mov rcx, rbx
mov edx, dword ptr [rsp+0x38]
mov rax, 0x5555555555555555
call rax
mov rcx, rbx
mov edx, dword ptr [rsp+0x38]
mov r8d, dword ptr [rbx+0x16b4]
mov r9d, 1
call rsi
done:
mov rax, qword ptr [rsp+0x28]
add rsp, 0x40
pop rdi
pop rsi
pop rbx
ret
"""
code=bytes(Ks(KS_ARCH_X86,KS_MODE_64).asm(assembly)[0]).hex().upper()
p=Path(__file__).with_name("UniqueAvatarResultDisplay.cs")
s=p.read_text(encoding="utf-8-sig")
s=re.sub(r'UniqueAvatarResultAbilityCode="[A-F0-9]+"',f'UniqueAvatarResultAbilityCode="{code}"',s)
p.write_text(s,encoding="utf-8")
print(f"Generated {len(code)//2} bytes")
