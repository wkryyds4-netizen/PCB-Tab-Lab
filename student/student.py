"""Fully convolutional point detector; no candidate list, drawing or machine control."""
import math
import numpy as np
import cv2
import torch
from torch import nn
from torch.nn import functional as F
from teacher import STEP


class DesignedBank(nn.Module):
    """Explicit fixed contrast, directional derivative and ridge filters."""
    def __init__(self):
        super().__init__()
        sx = torch.tensor([[-1.,0,1],[-2,0,2],[-1,0,1]])/4
        h = torch.tensor([[-1.,-1,-1],[2,2,2],[-1,-1,-1]])/6
        self.register_buffer("bank",torch.stack((sx,sx.T,h,h.T)).unsqueeze(1).repeat(2,1,1,1))

    def forward(self,x):
        # OpenCV BGR, NCHW. The model never receives pixel coordinates or truth.
        b,g,r = x.float().div(255).unbind(1)
        gray = .114*b+.587*g+.299*r
        chroma = torch.maximum(r,torch.maximum(b,g))-torch.minimum(r,torch.minimum(g,b))
        y = torch.stack([gray,chroma],1)
        edges = F.conv2d(F.pad(y,(1,1,1,1),mode="replicate"),self.bank,groups=2)
        return torch.cat([y*2-1,edges*2],1)


def conv(a,b,stride=1,k=3):
    return nn.Sequential(nn.Conv2d(a,b,k,stride,k//2,bias=False),nn.BatchNorm2d(b),nn.SiLU())


class Residual(nn.Module):
    def __init__(self,n):
        super().__init__()
        self.body = nn.Sequential(conv(n,n),nn.Conv2d(n,n,3,1,1,bias=False),nn.BatchNorm2d(n))

    def forward(self,x):
        return F.silu(x+self.body(x))


class Student(nn.Module):
    def __init__(self):
        super().__init__()
        self.bank=DesignedBank()
        self.fine=nn.Sequential(conv(10,32,2),conv(32,48,2),Residual(48))
        self.coarse=nn.Sequential(conv(48,80,2),Residual(80),Residual(80),conv(80,64,k=1))
        self.fuse=nn.Sequential(conv(112,64),Residual(64))
        self.adapter=nn.Sequential(nn.Conv2d(64,24,1),nn.SiLU(),nn.Conv2d(24,64,1))
        self.head=nn.Conv2d(64,3,1)
        nn.init.zeros_(self.adapter[-1].weight)
        nn.init.zeros_(self.adapter[-1].bias)
        with torch.no_grad():
            self.head.bias[:] = torch.tensor([-3.8,0.,0.])

    def features(self,x):
        a=self.fine(self.bank(x))
        b=F.interpolate(self.coarse(a),size=a.shape[2:],mode="bilinear",align_corners=False)
        return self.fuse(torch.cat([a,b],1))

    def read(self,z):
        return self.head(z+self.adapter(z))

    def forward(self,x):
        return self.read(self.features(x))

    def phase(self,stage):
        if stage not in ("offline","online","eval"):
            raise ValueError(stage)
        self.train(stage=="offline")
        for name,p in self.named_parameters():
            p.requires_grad_((stage=="online" and name.startswith("adapter.")) or
                             (stage=="offline" and not name.startswith("adapter.")))
            p.grad=None
        return [p for p in self.parameters() if p.requires_grad]


def teach(output,target):
    # Reweight the sparse centre pixels. Unlabelled regions have exactly zero gradient.
    y=target[:,0]
    logits=output[:,0]
    valid=target[:,3]
    score=logits.sigmoid()
    cost=F.binary_cross_entropy_with_logits(logits,y,reduction="none")
    point=cost*((score-y).abs()+.05).square()*(1+5*y)
    tangent=(output[:,1:]-target[:,1:3]).square().sum(1)
    return ((point+.10*y.square()*tangent)*valid).sum()/(y.mul(valid).sum()+len(y))


def tensor(pictures,device):
    return torch.from_numpy(np.stack(pictures)).permute(0,3,1,2).to(device)


def peaks(output,threshold=.2):
    p=output[:,0].sigmoid()
    top=(F.max_pool2d(p,5,stride=1,padding=2)==p)&(p>=threshold)
    b,j,i=top.nonzero(as_tuple=True)
    rows=torch.stack([b,i*STEP,j*STEP,p[b,j,i],output[b,1,j,i],output[b,2,j,i]],1)
    result=[[] for _ in output]
    for batch,x,y,score,c,s in rows.detach().cpu().tolist():
        result[int(batch)].append(dict(center=[x,y],score=round(score,6),
                                       angle=round(math.degrees(math.atan2(s,c))*.5%180,3)))
    return result


@torch.inference_mode()
def locate(net,im,threshold,device):
    """Full-frame inference with a predetermined pyramid and duplicate removal."""
    net.eval()
    h,w=im.shape[:2]
    found=[]
    limit=1664/max(h,w)
    scales=sorted({min(scale,limit) for scale in (.60,1.,1.55,2.4,3.3)})
    for r in scales:
        nw,nh=max(16,round(w*r)),max(16,round(h*r))
        v=cv2.resize(im,(nw,nh),interpolation=cv2.INTER_AREA if r<1 else cv2.INTER_LINEAR)
        out=net(tensor([v],device))
        one=peaks(out,threshold)[0]
        for p in one:
            x,y=p["center"]
            p["center"]=[round((x+.5)*w/nw-.5,2),round((y+.5)*h/nh-.5,2)]
            p["scale"]=round(r,4)
            if x>=5 and y>=5 and x<nw-5 and y<nh-5:
                found.append(p)
    keep=[]
    for p in sorted(found,key=lambda z:-z["score"]):
        if all(math.dist(p["center"],old["center"])>max(10.,14/max(p["scale"],old["scale"]))
               for old in keep):
            keep.append(p)
    return keep
