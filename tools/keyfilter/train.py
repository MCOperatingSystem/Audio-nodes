# Trains the click removal network: train.py MINUTES OUT.pt [START.pt], with pool/ made by pool.py. See README.md.
import torch,numpy as np,time,sys,torch.nn as nn
R=48000;FL=2048;N=1024;H=512;LA=2;F=171
c=list(range(23))+[24,26,28,31,34,37,41,45,49,54,59,65,71,78,86,95,105,116,128,141,155,170]; NB=len(c)
W=np.zeros((NB,F),np.float32)
for j in range(NB-1):
    for b in range(c[j],c[j+1]+1): f=(b-c[j])/(c[j+1]-c[j]); W[j,b]=1-f; W[j+1,b]=f
W=torch.tensor(W); Wn=W/W.sum(1,keepdim=True); win=torch.sqrt(torch.hann_window(N))
class Net(nn.Module):
    def __init__(s,h=128):
        super().__init__(); s.i=nn.Linear(2*NB,96); s.g1=nn.GRU(96,h,batch_first=True); s.g2=nn.GRU(h,h,batch_first=True); s.o=nn.Linear(2*h,NB)
    def forward(s,f,h=None):   # f: B,T,NB log energies
        d=torch.cat([f[:,:1]*0,f[:,1:]-f[:,:-1]],1); x=torch.tanh(s.i(torch.cat([f,d],-1))); a,_=s.g1(x); b,_=s.g2(a); return torch.sigmoid(s.o(torch.cat([a,b],-1)))
def feat(P): return (torch.log10(P@Wn.T+1e-9)+3)/2      # P: |X/N*..|^2 with full scale 1
def st(x): return torch.stft(x,N,H,window=win,center=False,return_complex=True).transpose(1,2)/256
def main(mins,out,init=None):
    g=np.random.default_rng(int(time.time())); S,K,B=[np.load(f'pool/{n}.npy',mmap_mode='r') for n in('speech','keys','bg')]
    NS=np.random.default_rng(3).standard_normal(R*60,dtype=np.float32); net=Net()
    if init: net.load_state_dict(torch.load(init))
    print(sum(p.numel() for p in net.parameters())); opt=torch.optim.AdamW(net.parameters(),2e-3 if not init else 1e-3,weight_decay=1e-4); L=N+H*220; bs=32
    db=lambda a:np.float32(10**(a/20)); crop=lambda A:A[(i:=g.integers(len(A)-L)):i+L].astype(np.float32)/32768
    def one():
        s=crop(S); k=crop(K); b=crop(B)
        r=np.sqrt((s**2).mean())+np.float32(1e-4); s=s/r*.1
        if g.random()<.7:   # a far or badly placed microphone: a random tone curve and a little room
            f=np.fft.rfftfreq(FL,1/R)[1:]; c=np.interp(np.log2(f),np.linspace(5,15,8),g.uniform(-12,12,8)*g.uniform(.2,1)); H_=np.r_[0,10**(c/20)]*np.exp(-2j*np.pi*g.uniform(0,.0005)*np.r_[0,f])
            ir=np.fft.irfft(H_).astype(np.float32); m=int(.08*R); t=NS[:m]*np.exp(-np.arange(m,dtype=np.float32)/(R*g.uniform(.005,.03)))*g.uniform(0,.03); t[0]+=1; ir=np.roll(ir,64)[:512]
            n=2**17; s=np.fft.irfft(np.fft.rfft(s,n)*np.fft.rfft(ir,n)*np.fft.rfft(t,n),n)[:L].astype(np.float32); s=s/(np.sqrt((s**2).mean())+1e-4)*.1
        if g.random()<.3: a,e=sorted(g.integers(0,L,2)); s[a:e]=0
        u=g.random()
        if u<.12: s*=0
        kl=db(g.uniform(-14,28)) if u<.88 else 0
        k=k*2*kl*.3; b=b/(np.sqrt((b**2).mean())+1e-4)*.1*db(g.uniform(-60,-12)); b=b+NS[(j:=g.integers(R*60-L)):j+L]*.1*db(g.uniform(-70,-22))
        x=s+k+b; q=db(g.uniform(-45,0))/(np.abs(x).max()+1e-6); 
        if g.random()<.25: q=db(g.uniform(0,10))/np.abs(x).max()
        return [np.float32(a) for a in ((s+b)*q,k*q,s*q)]
    from concurrent.futures import ThreadPoolExecutor
    def batch(_=0):
     with torch.no_grad():
        z=[one() for _ in range(bs)]; T,K_,S_=[torch.tensor(np.stack(a)) for a in zip(*z)]
        X=(T+K_).clamp(-1,1); return [st(a)[...,:F].abs() for a in(T,X,S_)]
    ex=ThreadPoolExecutor(1); nx=ex.submit(batch); t0=time.time(); it=0; av=0
    while (el:=(time.time()-t0)/60)<mins:
        for q in opt.param_groups: q['lr']=(2e-3 if not init else 1e-3)*(.02+.98*np.cos(el/mins*np.pi/2)**2)
        T,X,Sp=nx.result(); nx=ex.submit(batch)
        G=net(feat(X**2)); gb=(G[:,LA:]@W); T=T[:,:-LA];X=X[:,:-LA];Sp=Sp[:,:-LA]
        nrm=torch.maximum(Sp.pow(2).mean((1,2),keepdim=True).sqrt()*3,X.pow(2).mean((1,2),keepdim=True).sqrt()*.1)+1e-7
        a=(gb*X/nrm+1e-5).pow(.3); t=(T/nrm+1e-5).pow(.3); d=t-a
        w=1+3*(d>0)*(Sp/nrm>.02)
        l=(w*d*d).mean()*20+ (w*d*d)[...,4:80].mean()*20
        opt.zero_grad(); l.backward(); nn.utils.clip_grad_norm_(net.parameters(),1.); opt.step(); it+=1; av+=(l.item()-av)*max(.01,1/it)
        if it%50==0: print(it,round(el,1),round(av,4),flush=True); torch.save(net.state_dict(),out)
    torch.save(net.state_dict(),out)
if __name__=='__main__': torch.set_num_threads(3); main(float(sys.argv[1]),sys.argv[2],sys.argv[3] if len(sys.argv)>3 else None)
