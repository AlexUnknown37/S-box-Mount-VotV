from pathlib import Path
import struct, sys
sys.path.insert(0, str(Path(__file__).parent/'vendor'))
import pefile, capstone
p=Path(r'D:\_Games\Voices_of_the_Void\WindowsNoEditor\VotV\Binaries\Win64\VotV-Win64-Shipping.exe')
pe=pefile.PE(str(p),fast_load=True)
data=pe.__data__
base=pe.OPTIONAL_HEADER.ImageBase
md=capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_64)
def show(rva, count):
 for i in md.disasm(pe.get_data(rva,count),base+rva):
  print(f'{i.address-base:08x} {i.mnemonic:8} {i.op_str}')
def refs(needle):
 start=0
 while (at:=data.find(needle,start))>=0:
  start=at+1
  yield at
if len(sys.argv)>1:
 for arg in sys.argv[1:]:show(int(arg,16),300)
else:
 for name in ('weightedRandomV2','weightedRandom','bpCodeLib'):
  for enc in ('ascii','utf-16le'):
   for pos in refs((name+'\0').encode(enc)):
    rva=pe.get_rva_from_offset(pos)
    print(name,enc,hex(rva))
    for ref in refs(struct.pack('<Q',base+rva)):
     near=pe.get_rva_from_offset(ref)
     print('  ptr',hex(near),[hex(v-base) for v in struct.unpack('<5Q',data[ref-16:ref+24])])
