# Protocol compatibility for the pinned 97,925,648-byte client.
# Shared by the normal launcher and the diagnostic launcher.
import pathlib,struct
from keystone import Ks,KS_ARCH_X86,KS_MODE_64
ks=Ks(KS_ARCH_X86,KS_MODE_64)
def asm(s): return bytes(ks.asm(s)[0]).hex().upper()
items={}
def plain_cipher(encode, map_name=True):
 s='''
push rbx
push rsi
push rdi
sub rsp,32
mov rbx,r8
mov esi,r9d
mov [rip+last_opcode],edx
mov [rip+last_length],esi
inc dword ptr [rip+count]
'''
 if encode:
  if map_name:
   s+='''
cmp word ptr [rbx-12],684
jne name_mapped
mov word ptr [rbx-12],692
name_mapped:
'''
  s+='''
cmp word ptr [rbx-12],16
jne encode_length_ready
cmp esi,25
jne encode_length_ready
cmp dword ptr [rbx+21],0
jne encode_length_ready
# 4F8A104 appends the newer client's optional selector value. Its zero
# value has no counterpart in the old server's 21-byte request.
mov esi,21
encode_length_ready:
lea eax,[rsi+13]
mov [rbx-10],eax
lea rcx,[rbx-2]
lea edx,[rsi+2]
mov rax,0x1111111111111111
call rax
mov [rbx-6],eax
'''
 s+='''
mov rax,[rsp+0x68]
mov [rax],esi
mov ecx,esi
mov rsi,rbx
mov rdi,[rsp+0x60]
rep movsb
mov eax,1
add rsp,32
pop rdi
pop rsi
pop rbx
ret
last_opcode:
.long 0
last_length:
.long 0
count:
.long 0
'''
 return asm(s)
route='''
push rbx
sub rsp,32
mov eax,1
lock xadd dword ptr [rip+sequence],eax
mov r11d,eax
and eax,63
shl eax,5
lea rbx,[rip+buffer]
add rbx,rax
mov [rbx],r11d
mov [rbx+4],edx
mov dword ptr [rbx+12],0
mov rax,[rcx+24]
mov rax,[rax]
mov rax,[rax+0x80]
mov [rbx+16],rax
mov rax,0x1111111111111111
call rax
mov [rbx+8],eax
# This launcher is bound to the loopback offline server. TerSafe's opcode
# blacklist includes the normal town/dungeon lifecycle (24/27/28/29/36),
# so local protocol delivery must follow the game's own dispatch table.
mov eax,1
mov [rbx+24],eax
mov dword ptr [rbx+12],1
add rsp,32
pop rbx
ret
sequence:
.long 1
buffer:
.zero 2048
'''
from gm_apc_stub import SOURCE as gm_apc_source
name_response=gm_apc_source+'''
# All three transport callers pass the complete frame length in r9d.
# The pinned receiver uses a 16-byte header (3A41CAC..3A41CB0).
cmp r9d,16
jb original
cmp byte ptr [r8],1
jne notices
cmp word ptr [r8+1],692
jne blacklist
mov word ptr [r8+1],684
jmp original
blacklist:
cmp word ptr [r8+1],120
jne original
cmp r9d,18
jne original
cmp word ptr [r8+16],0
jne original
mov byte ptr [r8+16],1
jmp original
notices:
cmp byte ptr [r8],0
jne original
cmp word ptr [r8+1],27
jne legacy_notices
# The server's empty selector context has 37 bytes. This client reads
# 47 bytes: an added dword, two empty lists, a wider scalar and a final list.
# Translate only the verified all-zero context, using a private stack copy.
cmp r9d,53
jne original
mov rax,[r8+16]
or rax,[r8+24]
or rax,[r8+32]
or rax,[r8+40]
jnz original
cmp dword ptr [r8+48],0
jne original
cmp byte ptr [r8+52],0
jne original
sub rsp,104
movups xmm0,[r8]
movups [rsp+32],xmm0
mov dword ptr [rsp+35],63
xorps xmm0,xmm0
movups [rsp+48],xmm0
movups [rsp+64],xmm0
movups [rsp+80],xmm0
lea r8,[rsp+32]
mov r9d,63
mov rax,0x1111111111111111
call rax
add rsp,104
ret
legacy_notices:
cmp word ptr [r8+1],356
jne overseer
mov word ptr [r8+1],342
jmp original
overseer:
cmp word ptr [r8+1],358
jne quests
mov word ptr [r8+1],344
jmp original
quests:
cmp word ptr [r8+1],359
jne action_table
mov word ptr [r8+1],345
jmp original
action_table:
cmp word ptr [r8+1],376
jne story_digest
# Only the legacy three-byte scene index uses native362. The native
# skill command configuration also uses376, with a 516-byte body.
cmp r9d,19
jne original
cmp dword ptr [r8+3],19
jne original
mov word ptr [r8+1],362
jmp original
story_digest:
cmp word ptr [r8+1],1378
jne original
mov word ptr [r8+1],1370
original:
# Common class1 failure envelope: legacy Fail sends result:u8 + error:u8,
# but 3A4201E calls the pinned U16 reader 5079800. Without widening, it
# reads the next buffer byte as the high error byte and exhausts the body.
# Translate every exact legacy failure, after opcode/blacklist adaptation.
# Keep the input allocation unchanged and dispatch a private 19-byte frame.
cmp r9d,18
jne dispatch
cmp dword ptr [r8+3],18
jne dispatch
cmp byte ptr [r8],1
jne dispatch
cmp byte ptr [r8+16],0
jne dispatch
sub rsp,56
movups xmm0,[r8]
movups [rsp+32],xmm0
mov dword ptr [rsp+35],19
movzx eax,word ptr [r8+16]
mov word ptr [rsp+48],ax
mov byte ptr [rsp+50],0
lea r8,[rsp+32]
mov r9d,19
mov rax,0x1111111111111111
call rax
add rsp,56
ret
dispatch:
mov rax,0x1111111111111111
jmp rax
'''
town_byte=asm('mov dword ptr [rcx],0; mov edx,1; mov rax,0x1111111111111111; jmp rax')
items['SceneRaw71']=asm('mov edx,0x47; mov rax,0x1111111111111111; jmp rax')
items['ActorRaw16']=asm('mov edx,16; mov rax,0x1111111111111111; jmp rax')
items['Experience32']=asm('mov qword ptr [rcx],0; mov rax,0x1111111111111111; jmp rax')
items['Absent8']=asm('mov byte ptr [rcx],0; mov eax,1; ret')
# Native034083D0 reads an extension absent from the paired wire. The following
# store overwrites party+92: retain an already decoded Oculus type6 instead of
# clearing it. Other party types retain the previous legacy-zero behavior.
# RBX is the current party throughout034083C5..034083E1; RCX is the output byte.
items['OculusPartyType']=asm('''xor eax,eax; cmp byte ptr [rbx+0x92],6;
jne party_type_ready; mov al,6;
party_type_ready: mov byte ptr [rcx],al; mov eax,1; ret''')
# N1770 overwrites all sixty cells and cannot encode native defaults1/3.
# Preserve the original security-cookie call, then rebuild those defaults only
# in the active, loaded Oculus scene of a running guide/single challenge. The
# original CF950(DL0) leaves nonoverlapping special/stair/rescue cells intact.
items['OculusRoomDefaults']=asm('''
sub rsp,0x28
mov [rsp+0x20],rax
mov r11,0x1111111111111111
call r11
mov r11,0x1111111111111111
sub r11,0x62eb1a0
mov rax,[r11+0xa236bf0]
test rax,rax
jz room_defaults_done
lea r10,[r11+0x7a3c458]
cmp [rax],r10
jne room_defaults_done
lea rcx,[r11+0xa20ac30]
cmp dword ptr [rcx+0x3b4],2
jne room_defaults_done
mov eax,[rcx+0x3b0]
cmp eax,2
je room_defaults_ready
cmp eax,6
jne room_defaults_done
room_defaults_ready:
xor edx,edx
lea rax,[r11+0x25cf950]
call rax
room_defaults_done:
mov rax,[rsp+0x20]
add rsp,0x28
ret
''')
# Run after the common card-window event has finished its native UI policy.
# ACK71 ownership is retained in F70, remapped to the clicked visual slot.
# Restore only the existing solo Oculus exit, with no packet or reward work.
items['OculusClaimReturn']=asm('''
sub rsp,0x58
mov rax,0x1111111111111111
call rax
mov [rsp+0x20],rax
movdqu [rsp+0x30],xmm0
mov r11,0x1111111111111111
sub r11,0x62eb1a0
mov rax,[r11+0xa236bf0]
test rax,rax
jz claim_return_done
lea r10,[r11+0x7a3c458]
cmp [rax],r10
jne claim_return_done
lea r10,[r11+0xa20ac30]
cmp dword ptr [r10+0x3b4],3
jne claim_return_done
mov eax,[r10+0x3b0]
cmp eax,2
je claim_return_ready
cmp eax,6
jne claim_return_done
claim_return_ready:
cmp dword ptr [r14+0xc],10
jne claim_return_done
lea rcx,[r14+0xf70]
mov r8d,8
claim_return_owner:
cmp dword ptr [rcx],0
je claim_return_owned
add rcx,4
dec r8d
jnz claim_return_owner
jmp claim_return_done
claim_return_owned:
mov dword ptr [rsp+0x40],0
claim_return_control:
mov eax,[rsp+0x40]
shl eax,4
mov rcx,[r14+rax+0x1208]
test rcx,rcx
jz claim_return_next
mov [rsp+0x28],rcx
mov edx,[rsp+0x40]
and edx,1
xor edx,1
cmp [rcx+0x88],dl
je claim_return_visibility_done
mov rax,[rcx]
call qword ptr [rax+0x10]
claim_return_visibility_done:
test dword ptr [rsp+0x40],1
jnz claim_return_next
mov rcx,[rsp+0x28]
mov edx,[rsp+0x40]
shr edx,1
cmp [rcx+0x89],dl
je claim_return_position
mov rax,[rcx]
call qword ptr [rax+0x18]
claim_return_position:
mov rcx,[rsp+0x28]
mov r8d,[rsp+0x40]
imul r8d,r8d,15
add r8d,0x4c
cmp dword ptr [rcx+0x8c],0x21c
jne claim_return_place
cmp [rcx+0x90],r8d
je claim_return_next
claim_return_place:
mov edx,0x21c
mov rax,0x1111111111111111
sub rax,0x62eb1a0
add rax,0x507eb10
call rax
claim_return_next:
inc dword ptr [rsp+0x40]
cmp dword ptr [rsp+0x40],4
jl claim_return_control
mov rcx,[r14+0x1228]
test rcx,rcx
jz claim_return_done
mov rcx,[r14+0x1398]
test rcx,rcx
jz claim_return_done
mov [rsp+0x28],rcx
cmp byte ptr [rcx+0x88],0
je claim_return_picker_hidden
xor edx,edx
mov rax,[rcx]
call qword ptr [rax+0x10]
claim_return_picker_hidden:
mov rcx,[rsp+0x28]
cmp byte ptr [rcx+0x89],0
je claim_return_done
xor edx,edx
mov rax,[rcx]
call qword ptr [rax+0x18]
claim_return_done:
movdqu xmm0,[rsp+0x30]
mov rax,[rsp+0x20]
add rsp,0x58
ret
''')
# The common result guard rejects dungeon type 0x60 before checking input.
# Keep that guard everywhere except these two claimed solo Oculus call sites;
# the original button handler/sender and server settlement checks still run.
items['OculusClaimInput']=asm('''
push rbx
push rsi
sub rsp,0x48
mov rbx,rcx
mov rax,0x1111111111111111
call rax
mov [rsp+0x20],rax
movdqu [rsp+0x30],xmm0
test al,al
jz claim_input_done
mov rsi,0x1111111111111111
sub rsi,0x4d40430
mov rax,[rsi+0xa236bf0]
test rax,rax
jz claim_input_done
lea rdx,[rsi+0x7a3c458]
cmp [rax],rdx
jne claim_input_done
lea rdx,[rsi+0xa20ac30]
cmp dword ptr [rdx+0x3b4],3
jne claim_input_done
mov eax,[rdx+0x3b0]
cmp eax,2
je claim_input_ready
cmp eax,6
jne claim_input_done
claim_input_ready:
cmp dword ptr [rbx+0xc],10
jne claim_input_done
lea rdx,[rbx+0xf70]
mov r8d,8
claim_input_owner:
cmp dword ptr [rdx],0
je claim_input_owned
add rdx,4
dec r8d
jnz claim_input_owner
jmp claim_input_done
claim_input_owned:
mov rcx,[rsi+0xa236b48]
test rcx,rcx
jz claim_input_done
lea rax,[rsi+0x3a4be40]
call rax
test rax,rax
jz claim_input_done
cmp dword ptr [rax+0xb84],0x60
jne claim_input_done
mov byte ptr [rsp+0x20],0
claim_input_done:
movdqu xmm0,[rsp+0x30]
mov rax,[rsp+0x20]
add rsp,0x48
pop rsi
pop rbx
ret
''')
# The N1770 reader has already converted the proven rescued Kaiju cell into
# internal state8 and recorded its flag/quadrant before this original setter.
# Retain all five setter arguments, then refresh only that current loaded cell.
# Native NPC creation keeps its own template-specific duplicate guard.
items['OculusRescueCell']=asm('''
push rbx
push rsi
push rdi
push r12
sub rsp,0x38
mov rbx,rcx
mov esi,edx
mov edi,r8d
mov r12d,r9d
mov eax,[rsp+0x80]
mov [rsp+0x20],eax
mov rax,0x1111111111111111
call rax
mov [rsp+0x28],rax
cmp r12d,8
jne rescue_cell_done
mov r12,0x1111111111111111
sub r12,0x25d24c0
lea rax,[r12+0xa20ac30]
cmp rbx,rax
jne rescue_cell_done
mov rax,[r12+0xa236bf0]
test rax,rax
jz rescue_cell_done
lea r10,[r12+0x7a3c458]
cmp [rax],r10
jne rescue_cell_done
cmp dword ptr [rbx+0x3b4],2
jne rescue_cell_done
mov eax,[rbx+0x3b0]
cmp eax,2
je rescue_cell_current
cmp eax,6
jne rescue_cell_done
rescue_cell_current:
lea rax,[r12+0x33795f0]
call rax
test rax,rax
jz rescue_cell_done
mov rcx,rax
lea rax,[r12+0x3a4c000]
call rax
test rax,rax
jz rescue_cell_done
mov [rsp+0x30],rax
mov rcx,rax
lea rax,[r12+0x3f1aca0]
call rax
cmp eax,esi
jne rescue_cell_done
mov rcx,[rsp+0x30]
lea rax,[r12+0x3f1acb0]
call rax
cmp eax,edi
jne rescue_cell_done
mov rcx,rbx
xor edx,edx
xor r8d,r8d
lea rax,[r12+0x25d4020]
call rax
rescue_cell_done:
mov rax,[rsp+0x28]
add rsp,0x38
pop r12
pop rdi
pop rsi
pop rbx
ret
''')
items['Absent16']=asm('mov word ptr [rcx],0; mov eax,1; ret')
items['Absent32']=asm('mov dword ptr [rcx],0; mov eax,1; ret')
items['ItemRaw119']=asm('mov edx,0x77; mov rax,0x1111111111111111; jmp rax')
items['ActorPanelRaw8']=asm('mov edx,8; mov rax,0x1111111111111111; jmp rax')
items['AbsentFlagOne']=asm('mov byte ptr [rcx],1; mov eax,1; ret')
items['AbsentFlag255']=asm('mov byte ptr [rcx],255; mov eax,1; ret')
for count in (1,4):
 items[f'Skip{count}']=asm(f'''mov r10,0x3333333333333333; add qword ptr [r10],{count}; mov r10,0x2222222222222222; sub dword ptr [r10],{count}; mov rax,0x1111111111111111; jmp rax''')

# 4FB1D9F optionally wraps selected game commands (including quest accept 31)
# into opaque opcode 1929 before the normal codec. Serve100's loopback profile
# uses the game's native command body and the plaintext codec above. Returning
# false selects that existing native path for every command; no quest outcome
# or gameplay eligibility is changed here.
items['LocalOutgoingRoute']=asm('xor eax,eax; ret')
items.update(CipherDecode=plain_cipher(False),CipherEncode=plain_cipher(True),LegacyCipherEncode=plain_cipher(True,False),NameResponse=asm(name_response),TownByte=town_byte,RouteResult=asm(route))
compat=[
 (0x374F7DB,'Skip1',0x374A160), # removed old mode0 byte immediately before equipment
 (0x374A24F,'Absent8',0x5078B10),(0x374A25D,'Absent8',0x5078B10),(0x374A2D6,'Absent32',0x5078CA0), # equipment additions
 (0x374F867,'Absent32',0x5078CA0),(0x374F8CB,'Absent32',0x5078CA0),(0x374FA0A,'Absent32',0x5078CA0),
 (0x374AA1E,'Absent16',0x5079800), # new organization field after name/chaos
 (0x374FC04,'Absent32',0x5078CA0),(0x374FC33,'Skip4',0x5078CA0), # removed old helper before honor EXP
 (0x3750B8D,'Absent8',0x5078B10),
 (0x37517D0,'Absent8',0x5078B10),(0x37517FD,'Absent8',0x5078B10),(0x375182A,'Absent8',0x5078B10),
 (0x37518F5,'Absent8',0x5078B10),(0x375191F,'Absent8',0x5078B10),(0x375193E,'Absent8',0x5078B10),
 (0x3751964,'Absent32',0x5078CA0),(0x375198D,'Absent8',0x5078B10),
 (0x33EEB4A,'Absent8',0x5078B10),(0x33EEE0F,'Absent8',0x5078B10), # new equipment extension lists
 (0x374DD62,'Absent32',0x5078CA0),(0x374DDC6,'Absent32',0x5078CA0), # actor detail additions
 (0x3749843,'Absent8',0x5078B10), # new final actor collection
 (0x338D3CB,'Absent8',0x5078B10), # select ACK extension absent in old wire
 (0x3426C13,'Absent32',0x5078CA0), # new enter-world state dword absent in old empty notice
 (0x33D940B,'Absent16',0x5079800), # op28 added final word after both legacy tail words
 # Native 33E32E7 initializes this signed parent selector to FF (-1).
 # Zero binds every ordinary monster to passive-object group 0 instead.
 (0x33E3355,'AbsentFlag255',0x5078B10), # op29 absent parent selector keeps the native default
 (0x33E9385,'ItemRaw119',0x5078CC0), # op38 ground-drop item row uses the legacy 0x77-byte record
 (0x33EDD82,'Absent8',0x5078B10),(0x33EDD91,'Absent8',0x5078B10),(0x33EDDBC,'Absent32',0x5078CA0), # equipment row additions
 (0x33EE1D7,'Absent8',0x4FB40B0),(0x33EE1E1,'Absent8',0x4FB40B0),(0x33EE1EB,'Absent8',0x4FB40B0), # new length-prefixed byte states
 (0x33EE1F8,'Absent32',0x5078CA0),(0x33EE201,'Absent32',0x4FB40B0),(0x33EE20A,'Absent32',0x4FB40B0), # new equipment tail states
 (0x34022A7,'ItemRaw119',0x5078CC0), # old item record ends at 0x77; keep new constructor defaults
 (0x3418486,'ItemRaw119',0x5078CC0), # op14 incremental inventory has the same row, native default reads 0x99
 (0xB79B86,'ItemRaw119',0x5078CC0), # item detail path also receives the legacy row
 (0x34071BD,'Absent8',0x5078B10),(0x34071CD,'Absent8',0x5078B10), # op9 added two flags after actor kind
 (0x34075A8,'Absent8',0x5078B10),(0x34075C7,'Absent8',0x5078B10),(0x34075E6,'Absent8',0x5078B10),
 (0x3407605,'Absent8',0x5078B10),(0x3407627,'Absent32',0x5078CA0),(0x3407648,'Absent8',0x5078B10),
 (0x340766A,'Absent8',0x5078B10),(0x340768C,'Absent8',0x5078B10),(0x34076AE,'Absent8',0x5078B10),(0x34076D0,'Absent8',0x5078B10),
 (0x3408354,'Absent8',0x5078B10),(0x3408373,'Absent8',0x5078B10),(0x3408392,'Absent8',0x5078B10),
 (0x34083B1,'Absent8',0x5078B10),(0x34083D0,'OculusPartyType',0x5078B10),(0x34083F6,'Absent8',0x5078B10),(0x3408418,'Absent8',0x5078B10), # op9 new party display extension
 (0x34080F6,'Absent8',0x5078B10), # new observer list: old 1D657DF proceeds directly to leader data
 (0x34088B0,'Absent32',0x5078CA0), # new per-member list: old 1D65CB8 proceeds directly to final mode byte
 (0x34218E7,'TownByte',0x5078CA0), # op24 legacy town:u8, modern town:u32
 (0x342230C,'AbsentFlagOne',0x5078B10), # added row flag keeps the native default 1
 (0x375209B,'ActorPanelRaw8',0x5078CC0), # mode3 raw8 precedes actor key; modern raw13
 (0x37523A3,'Absent32',0x5078CA0),(0x3752407,'Absent32',0x5078CA0), # mode3 additions, like mode1
 (0x33FB3EB,'Experience32',0x4FB40F0), # op37 cumulative EXP widened to u64 in modern reader
 (0x25CAD46,'OculusRescueCell',0x25D24C0), # N1770 original five-argument setter, then current-cell rescued NPC refresh
 (0x25CAD76,'OculusRoomDefaults',0x62EB1A0), # N1770 complete snapshot: retain cookie check and repair loaded solo defaults
 (0x4D3302A,'OculusClaimReturn',0x62EB1A0), # card event tail: retain cookie check, then restore a claimed solo Oculus exit
 (0x4D32DE1,'OculusClaimInput',0x4D40430), # claimed solo Oculus event: retain native guard outside this result
 (0x4D41FC3,'OculusClaimInput',0x4D40430), # the native button handler repeats the same guard
]

def write_scene_sites(path):
 rows=[]
 for rva,stub,target in compat:
  expected=(b'\xe8'+struct.pack('<i',target-rva-5)).hex().upper()
  bound_target={'TownByte':0x5078B10,'Experience32':0x5078CA0}.get(stub,target)
  rows.append(f'(0x{rva:X},"{expected}",Stubs.{stub},0x{bound_target:X})')
 pathlib.Path(path).write_text('static class SceneCompatSites { public static readonly (int Rva,string Expected,string Stub,int Target)[] Values={'+','.join(rows)+'};}\n')
