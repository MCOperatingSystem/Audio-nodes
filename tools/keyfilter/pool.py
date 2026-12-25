# Makes pool/speech.npy, keys.npy and bg.npy (16-bit, 48 kHz) for train.py. Needs, in the current folder:
#   sd/   the clean_train and noise_train folders of github.com/microsoft/MS-SNSD
#   bs/   github.com/zevv/bucklespring        wc/   github.com/dusklinux/wayclick_soundpacks
#   mic/  your own recordings (.wav) of typing and clicking without talking: the closer to real use, the better
import numpy as np, soundfile as sf, glob, io, subprocess
from scipy.signal import resample_poly, lfilter, fftconvolve
from multiprocessing import Pool
from math import gcd
R=48000
def rd(p):
    try: x,r=sf.read(p,always_2d=True)
    except Exception:
        b=subprocess.run(['ffmpeg','-v','error','-i',p,'-f','wav','-'],capture_output=True).stdout; x,r=sf.read(io.BytesIO(b),always_2d=True)
    x=x.mean(1)
    if r!=R: g=gcd(R,r); x=resample_poly(x,R//g,r//g)
    return x.astype(np.float32)
def norm(p): x=rd(p); return (x/(np.abs(x).max()+1e-9)*30000).astype(np.int16)
packs={'brown':'wc/cherry_mx_brown_pbt/*.ogg','blk':'wc/cherry_mx_black_abs/*.ogg','red':'wc/cherry_mx_red_abs/*.ogg','redp':'wc/cherry_mx_red_pbt/*.ogg','box':'wc/kailh_box_white/*.mp3','apex':'wc/steelseries_apex_pro_v2/*.wav','modelM':'bs/wav/*.wav','tick':'wc/minimal_tick/*.*','panda':'wc/glorious_panda/*.*','crystal':'wc/eg_crystal_purple/*.*'}   # nk_cream and tealios_v2 are kept for testing
def keys(g):
    ks=[]
    for p in sorted(glob.glob(g))[:70]:
        if p.endswith('json'): continue
        try: k=rd(p)[:int(.35*R)]
        except Exception: continue
        if len(k)>500 and np.abs(k).max()>1e-3: ks.append(k/np.abs(k).max())
    return ks
def track(a):
    ks,seed,sec=a; g=np.random.default_rng(seed); n=sec*R; y=np.zeros(n+R,np.float32); t=int(g.uniform(0,.5)*R); rate=g.uniform(1.5,12); sp=g.uniform(.7,1.3); short=g.random()<.25
    while t<n:
        k=ks[g.integers(len(ks))]; 
        if short: k=k[:3000]*np.linspace(1,0,min(3000,len(k)))
        k=np.interp(np.arange(0,len(k)-1,sp),np.arange(len(k)),k).astype(np.float32)*10**(g.uniform(-14,3)/20); y[t:t+len(k)]+=k[:len(y)-t]; t+=int(R*(g.gamma(2,.5/rate)+.02))
        if g.random()<.05: t+=int(R*g.uniform(.3,2))
    z=y*g.uniform(.0,1)
    if g.random()<.75:       # the desk/stand/mic ringing after every hit
        for _ in range(g.integers(1,5)):
            f=np.exp(g.uniform(np.log(70),np.log(1200))); tau=g.uniform(.006,.05); q=np.exp(-1/(tau*R)); w=2*np.pi*f/R
            r=lfilter([1-q],[1,-2*q*np.cos(w),q*q],y); z=z+r/(np.abs(r).max()+1e-9)*g.uniform(.2,2)
    else: z=y
    if g.random()<.6: m=int(.15*R); ir=g.standard_normal(m)*np.exp(-np.arange(m)/(R*g.uniform(.01,.04)))*g.uniform(.005,.04); ir[0]=1; z=fftconvolve(z,ir)
    z=z[:n]; return (z/np.percentile(np.abs(z),99.95)*16000).clip(-32767,32767).astype(np.int16)
if __name__=='__main__':
    import os; os.makedirs('pool',exist_ok=True)
    save=lambda n,l: (np.save(f'pool/{n}.npy',np.concatenate(l)),print(n,round(sum(map(len,l))/R/3600,2),'hours'))
    K=[k for k in map(keys,packs.values()) if k]
    with Pool(4) as P:
        save('speech',P.map(norm,sorted(glob.glob('sd/clean_train/*.wav')),chunksize=50))
        t=P.map(track,[(K[i%len(K)],i,20) for i in range(240)],chunksize=4)
    for p in glob.glob('mic/*.wav')*3+glob.glob('sd/noise_train/Typing*'):
        x=rd(p)
        for sp in (.75,.85,1,1,1,1,1.15,1.3):   # slower and faster: other keyboards, other desks
            y=np.interp(np.arange(0,len(x)-1,sp),np.arange(len(x)),x); t.append((y/np.percentile(np.abs(y),99.95)*16000).clip(-32767,32767).astype(np.int16))
    save('keys',t)
    save('bg',[norm(p) for p in glob.glob('sd/noise_train/*.wav') if any(z in p for z in('AirCond','Copy','Vacuum','Washer','Traffic','Car_','Hallway'))])
