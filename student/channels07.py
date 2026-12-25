"""Check the original gap before trusting a thinned mask. Also support pairs of broad openings."""
from optics07 import *
def check_gap(val,q):
    # Cutting out broad open areas can put a fictitious centre on empty background.
    a,b=np.array([q['p'],q['q']])
    d=math.dist(a,b)
    if d<4:return False,[]
    u=(b-a)/d
    n=np.array([-u[1],u[0]])
    w=q['width']
    z=np.linspace(a,b,max(5,round(d)+1))[:,None]+n[None,None,:]*w*np.array([-.14,0,.14])[None,:,None]
    x,y=np.rint(z).astype(int).transpose(2,0,1)
    if x.min()<0 or y.min()<0 or x.max()>=val.shape[1] or y.max()>=val.shape[0]:return False,[]
    f=np.median(val[y,x],1)
    cf=min(.23,len(f)**-1*w*.25)
    left=max(1,round(cf*len(f)))
    edge=min(np.median(f[:left]),np.median(f[-left:]))
    cut=max(150.,.80*edge)
    if edge<180 or np.median(f[len(f)//2-left+1:len(f)//2+left])<cut:return False,[]
    pieces=[]
    if d>3.3*w:
        starts,stops=np.nonzero(np.diff(np.r_[0,(f<cut).astype(int),0])==1)[0],np.nonzero(np.diff(np.r_[0,(f<cut).astype(int),0])==-1)[0]
        spans=[(i,j) for i,j in zip(starts,stops) if .49*w<j-i<3.7*w and i>0 and j<len(f)]
        if len(spans)==2 and spans[0][1]<len(f)/2<spans[1][0] and spans[1][0]-spans[0][1]>=.6*w:
            for i,j in spans:
                p=a+u*(i-.5);r=a+u*(j-.5)
                pieces.append(dict(p=p.round(3).tolist(),q=r.round(3).tolist(),center=((p+r)*.5).round(3).tolist(),
                    kind='split',width=w,angle=q['angle'],quality=.90))
    return True,pieces

def broad(low):
    # Pairs of distinct white openings separated by a short ligament. Use local minima,
    # not all parallel stretches of an opening boundary.
    h,w=low.shape
    size=min(h,w)
    threshold=int(np.clip(np.percentile(low[::3,::3],95)-8.,195,245))
    mask=cv2.medianBlur(np.uint8(low>=threshold),3)
    n,plane,st,_=cv2.connectedComponentsWithStats(mask)
    contours=[]
    for i,(x,y,b,c,area) in enumerate(st):
        if i==0 or area<max(50,.0012*h*w) or max(b,c)<.075*size:continue
        pts,_=cv2.findContours(np.uint8(plane[y:y+c,x:x+b]==i),cv2.RETR_LIST,cv2.CHAIN_APPROX_NONE)
        xy=np.vstack([v[:,0] for v in pts]) + [x,y]
        contours.append((x,y,x+b,y+c,xy,cKDTree(xy)))
    gap=min(48,max(16,.046*size))
    out=[]
    for i,(x,y,r,t,A,tree) in enumerate(contours):
        for u,v,m,n,B,tr in contours[i+1:]:
            if max(x-m,u-r,y-n,v-t)>gap:continue
            idx=(A[:,0]>=u-gap)&(A[:,0]<=m+gap)&(A[:,1]>=v-gap)&(A[:,1]<=n+gap)
            sub=A[idx]
            if not len(sub):continue
            ds,j=tr.query(sub,distance_upper_bound=gap)
            k=ds.argmin()
            d=ds[k]
            if d<2 or not np.isfinite(d):continue
            p,q=sub[k],B[j[k]]
            mid=(p+q)*.5
            angle=math.degrees(math.atan2(*(q-p)[::-1]))%180
            out.append(dict(p=p.tolist(),q=q.tolist(),center=mid.tolist(),angle=round(angle,3),
                            width=round(max(5.,min(14.,.016*size)),2),quality=.87,kind='broad'))
    return out

def corrections(im,rec):
    low=im.min(2)
    void=[];add=[]
    for i,q in enumerate(rec['plain']+rec['extra']):
        empty,sub=check_gap(low,q)
        if empty:
            void.append(i)
            add+=sub
    return dict(void=void,add=add+broad(low))

def enrich(rec,more):
    return dict(rec,void=more['void'],extra=rec['extra']+more['add'])

def observe(im):
    rec=evidence(im)
    return enrich(rec,corrections(im,rec))
