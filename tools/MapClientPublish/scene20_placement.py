"""Canonical Scene20 streaming-root pose, applied after native loader initialization."""
from pathlib import Path
import struct, hashlib

def placement_action(x,y):
 raw=Path(__file__).with_name('scene20_placement.bin').read_bytes()
 assert hashlib.sha256(raw).hexdigest()=='b217bec0ab8ba6b8da8000109b5aff5a764cc2a1921006c7d78d1f7240cdcdec'
 def variable(name,value):
  payload=b'\x00'+name.encode()+b'\0'+b'\x07'+struct.pack('<i',round(value*20))+b'\x07'+struct.pack('<i',20)
  return b'\x96'+struct.pack('<H',len(payload))+payload+b'\x0d\x1d'
 return variable('s20OriginX',x)+variable('s20OriginY',y)+raw
