"""Width adjustment used across the student experiments."""
import torch
from student import Student, DesignedBank, conv, Residual, nn

class Scaled(Student):
    def __init__(self,factor):
        nn.Module.__init__(self)
        a,b,c,d,e=[int(x*factor) for x in (32,48,80,64,24)]
        self.bank=DesignedBank()
        self.fine=nn.Sequential(conv(10,a,2),conv(a,b,2),Residual(b))
        self.coarse=nn.Sequential(conv(b,c,2),Residual(c),Residual(c),conv(c,d,k=1))
        self.fuse=nn.Sequential(conv(b+d,d),Residual(d))
        self.adapter=nn.Sequential(nn.Conv2d(d,e,1),nn.SiLU(),nn.Conv2d(e,d,1))
        self.head=nn.Conv2d(d,3,1)
        nn.init.zeros_(self.adapter[-1].weight)
        nn.init.zeros_(self.adapter[-1].bias)
        with torch.no_grad(): self.head.bias[:]=torch.tensor([-3.8,0.,0.])
