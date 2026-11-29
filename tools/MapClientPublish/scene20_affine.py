"""Native SWF affine matrices; original texture pixels remain untouched."""
import math
import publish_import20 as sw

def matrix(tx,ty,values=None):
 a,b,c,d=values or [1,0,0,1]
 assert all(math.isfinite(v) for v in [a,b,c,d,tx,ty])
 assert abs(a*d-b*c)>1e-10,'Singular piece transform'
 a,b,c,d=[round(v*65536) for v in (a,b,c,d)]
 n=max(abs(a).bit_length(),abs(d).bit_length())+1
 out='1'+sw.bits(n,5)+sw.bits(a,n)+sw.bits(d,n)
 if b or c:
  n=max(abs(b).bit_length(),abs(c).bit_length())+1
  out+='1'+sw.bits(n,5)+sw.bits(b,n)+sw.bits(c,n)
 else:out+='0'
 n=max(abs(tx).bit_length(),abs(ty).bit_length(),1)+1
 return sw.pack(out+sw.bits(n,5)+sw.bits(tx,n)+sw.bits(ty,n))

def offset(piece):
 a,b,c,d=piece.get('transform',[1,0,0,1]);x=piece.get('renderAnchorX',0);y=piece.get('renderAnchorY',0)
 return a*x+c*y,b*x+d*y
