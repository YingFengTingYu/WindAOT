import struct, pathlib, sys
x=pathlib.Path(sys.argv[1]).read_bytes(); out=pathlib.Path(sys.argv[2]); out.mkdir(exist_ok=True)
U16=lambda b,o:struct.unpack_from('<H',b,o)[0]; U32=lambda b,o:struct.unpack_from('<I',b,o)[0]
sb=x[1024:2048]; bs=1024<<U32(sb,24); ipg=U32(sb,40); iz=U16(sb,88); ds=max(32,U16(sb,254)); gd=(U32(sb,20)+1)*bs

def inode(n):
 group,idx=divmod(n-1,ipg); table=U32(x,gd+group*ds+8); start=table*bs+idx*iz; return x[start:start+iz]
def ext(b):
 assert U16(b,0)==0xf30a; entries=U16(b,2); depth=U16(b,6)
 for i in range(entries):
  e=b[12+12*i:24+12*i]
  if depth:
   idx=U32(e,4)|(U16(e,8)<<32);yield from ext(x[idx*bs:(idx+1)*bs])
  else:
   logical=U32(e,0); length=U16(e,4); physical=U32(e,8)|(U16(e,6)<<32); assert length>0 and length<=0x8000
   yield logical,length,physical

def content(b):
 size=U32(b,4)|(U32(b,108)<<32); data=bytearray(size)
 for logical,n,p in ext(b[40:100]):
  k=min(n*bs,size-logical*bs); assert k>=0 and p*bs+k<=len(x); data[logical*bs:logical*bs+k]=x[p*bs:p*bs+k]
 return data

def walk(n,path):
 b=inode(n); mode=U16(b,0); typ=mode>>12
 if typ==4:
  d=content(b); i=0
  while i<len(d):
   m,r,l,t=struct.unpack_from('<IHBB',d,i); assert r>0 and i+r<=len(d)
   name=d[i+8:i+8+l].decode(); i+=r
   if m and name not in ('.','..'):
    assert '/' not in name; walk(m,path/name)
 elif typ==8:
  print(path,U32(b,4))
  # extract just runtime components; no other content
  if str(path).startswith('bin/linker') or str(path) in ('lib64/bionic/libc.so','lib64/bionic/libm.so','lib64/bionic/libdl.so','lib64/bionic/libdl_android.so','lib64/libc++.so'):
   p=out/path; p.parent.mkdir(parents=True,exist_ok=True);p.write_bytes(content(b));p.chmod(0o755)
 else: print('other',typ,path)
walk(2,pathlib.Path('.'))
