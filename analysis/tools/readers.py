"""Find every instruction that reads or writes one RAM address, e.g. a setting: python tools/readers.py 20007fce   (run in analysis/)
Settings start at 0x20007FCC. Follows constants through registers, also into code the decompiler gave up on. Copies of whole blocks
are not seen. Check "unreached stretches": the ones listed for this firmware are data and library code."""
# path-insensitive-but-flow-aware constant propagation over the app's Thumb code, using the existing disassembly listing
import re,struct,sys
from collections import defaultdict
d=open('../RT75PRO_official_251211.bin','rb').read(); B=0x8000000
ins={}
pat=re.compile(r'^ ([0-9a-f]+): ([0-9a-f]{4})(?: ([0-9a-f]{4}))?\s+\t(\S+)\s*(.*)$')
for l in open('rt75-firmware.asm'):
    m=pat.match(l.rstrip())
    if m: ins[int(m[1],16)]=(m[4],m[5].split(' @ ')[0].strip(),m[5],2 if not m[3] else 4,l.rstrip())
starts=[int(m[1],16) for m in re.finditer(r'^// ==== ([0-9a-f]{8})',open('rt75-firmware-decompiled.c').read(),re.M)]
target=int(sys.argv[1],16)
def lit(o): return struct.unpack_from('<I',d,o-B)[0] if 0<=o-B<len(d)-4 else None
hits=set()
REG=r'(r\d+|lr|sp|r1[0-2])'
def step(a,st):
    op,args,full,n,line=ins[a]; st=dict(st); nxt=[a+n]
    base=re.sub(r'\.w$','',op)
    m=re.search(r'@ 0x([0-9a-f]+)',full) or re.search(r'\b0x([0-9a-f]{7,8})\b',full)
    if base in('tbb','tbh'):
        r=[]; t=a+4
        # bound from preceding cmp
        cnt=None
        for k in range(a-2,a-14,-2):
            if k in ins and ins[k][0].startswith('cmp'):
                c=re.search(r'#(0x[0-9a-f]+)',ins[k][1])
                if c: cnt=int(c[1],16); break
        for i in range(cnt or 0):
            v=d[t-B+i] if base=='tbb' else struct.unpack_from('<H',d,t-B+2*i)[0]
            r.append(t+2*v)
        return r,st
    if re.match(r'b(\.w|\.n)?$',op): return [int(m[1],16)] if m else [],st
    if re.match(r'b(eq|ne|hs|lo|mi|pl|vs|vc|hi|ls|ge|lt|gt|le)(\.w)?$',op): return [int(m[1],16),a+n],st
    if base in('cbz','cbnz'): return [int(m[1],16),a+n],st
    if base.startswith('bl') :
        for r in('r0','r1','r2','r3','r12','lr'): st.pop(r,None)
        return nxt,st
    if base=='bx' or (base.startswith('pop') and 'pc' in args): return [],st
    ld=re.match(r'(ldr|str)',base)
    if ld and m and base.startswith('ldr') and '[pc' in args:
        r=args.split(',')[0]; v=lit(int(m[1],16))
        if base=='ldr': st[r]=v
        else: st.pop(r,None)
        return nxt,st
    if ld:
        y=re.match(r'(\w+)(?:, (\w+))?, \[(\w+)(?:, #(-?0x[0-9a-f]+))?\](!)?(?:, #(-?0x[0-9a-f]+))?$',args)
        if y and y[3] in st and st[y[3]] is not None:
            ad=st[y[3]]+int(y[4] or '0',16)
            sz=1 if 'b' in base[3:5] else 2 if 'h' in base[3:5] else 8 if base.startswith(('ldrd','strd')) else 4
            if ad<=target<ad+sz: hits.add(line)
            if y[5]: st[y[3]]=ad
            if y[6]: st[y[3]]+=int(y[6],16)
        if base.startswith('ldr'):
            st.pop(args.split(',')[0],None)
            if base.startswith('ldrd') and y and y[2]: st.pop(y[2],None)
        return nxt,st
    y=re.match(r'(\w+), (?:(\w+), )?#(-?0x[0-9a-f]+)$',args)
    if re.match(r'(add|sub)s?w?$',base) and y and (y[2] or y[1]) in st:
        v=st[y[2] or y[1]]
        st[y[1]]=v+(1 if base[0]=='a' else -1)*int(y[3],16) if v is not None else None
        if st[y[1]]==target: hits.add('address taken: '+line)
        return nxt,st
    y=re.match(r'(\w+), (\w+)$',args)
    if base in('mov','movs') and y and y[2] in st: st[y[1]]=st[y[2]]; return nxt,st
    if not base.startswith(('cmp','cmn','tst','teq','push','it','nop','str','stm','vstr')):
        r=re.match(r'(\w+)',args)
        if r: st.pop(r[1],None)
    return nxt,st
def join(x,y): return {k:v for k,v in x.items() if y.get(k)==v}
sys.setrecursionlimit(10000)
visited=set(); bad=set()
for s in starts:
    if s not in ins: continue
    # keep sets of states (bounded) instead of joining, so nothing is lost
    seen=defaultdict(set); work=[(s,{})]; c=0
    while work and c<400000:
        a,st=work.pop(); c+=1
        # only base registers within reach matter
        st={k:v for k,v in st.items() if v is not None and v<=target<=v+4200}
        key=frozenset(st.items())
        if a not in ins or key in seen[a]: continue
        seen[a].add(key); visited.add(a)
        op0=ins[a][0]; w=re.sub(r'\.w$','',op0); mm=re.match(r'^(ldrb|ldrh|ldrsb|ldrsh|ldrd|ldr|strb|strh|strd|str|mov|mvn|add|sub|pop|popn|bx|bl|blx|orr|and|bfi|ubfx|lsl|lsr|cmp|tst|rsb|eor|bic|uxtb)(eq|ne|hs|lo|mi|pl|vs|vc|hi|ls|ge|lt|gt|le)$',w)
        if mm and not re.match(r'b(ls|lt|le|lo)$',w):
            saved=ins[a]; ins[a]=(mm[1],)+saved[1:]
            n,st2=step(a,st); ins[a]=saved
            work.append((a+saved[3],st))
            for x in n: work.append((x,st2))
            continue
        try: n,st2=step(a,st)
        except TypeError: bad.add(a); continue
        for x in n: work.append((x,st2))
    if c>=400000: print('cut short',hex(s))
print('instructions reached',len(visited),'of',len(ins)); print('\n'.join(sorted(hits)))

print('not understood',[hex(x) for x in sorted(bad)][:20],len(bad))

gaps=[]; 
code=[a for a in sorted(ins) if 0x8005140<=a<0x8021800]
run=None
for a in code:
    if a not in visited:
        run=run or [a,0]; run[1]+=ins[a][3]
    else:
        if run and run[1]>=60: gaps.append((hex(run[0]),run[1]))
        run=None
print('unreached stretches:',gaps)
