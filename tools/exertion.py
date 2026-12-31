"""Rasterize the original resting figure mask. Only the game supplies tint."""
from pathlib import Path
import math
import struct
import sys
import zlib

# 128-unit outlines: slumped back, bent legs, near arm, far arm and breath.
SHAPES = [
    [(24,73),(29,55),(36,40),(46,31),(54,29),(64,30),(72,36),
     (69,47),(57,50),(49,58),(43,71),(39,78),(31,79)],
    [(25,70),(40,69),(61,75),(66,80),(63,105),(53,106),(52,87),(31,84),(25,80)],
    [(27,78),(39,80),(35,98),(25,91)],
    [(62,37),(70,42),(70,61),(82,78),(76,85),(60,67),(56,48)],
    [(48,49),(55,47),(54,62),(68,70),(66,76),(45,68)],
    [(87,55),(102,59),(101,64),(86,61)],
    [(84,65),(96,73),(93,78),(81,70)]
]

def rows(size=128, samples=4):
    # Even-odd scanline fill with union coverage. Serialize only straight alpha.
    for y in range(size):
        row = [0]*size
        for sy in range(samples):
            v = y + (sy + 0.5)/samples
            spans = []
            for shape in SHAPES:
                xs = sorted(x1+(v-y1)*(x2-x1)/(y2-y1)
                            for (x1,y1),(x2,y2) in zip(shape, shape[1:]+shape[:1])
                            if (y1<=v<y2) or (y2<=v<y1))
                spans.extend(zip(xs[::2], xs[1::2]))
            if abs(v-39)<12:
                dx = math.sqrt(144-(v-39)**2)
                spans.append((85-dx,85+dx))
            if abs(v-64)<61:
                outer = math.sqrt(61**2-(v-64)**2)
                inner = math.sqrt(max(0,55**2-(v-64)**2))
                spans += [(64-outer,64-inner),(64+inner,64+outer)]
            end = 0
            for lo,hi in sorted(spans):
                start = max(end,math.ceil(lo*samples-.5))
                end = max(end,math.ceil(hi*samples-.5))
                for i in range(start,end):
                    row[i//samples] += 1
        yield b'\0' + b''.join(bytes([255,255,255,round(v*255/samples**2)]) for v in row)

def chunk(tag, data):
    return struct.pack('>I',len(data))+tag+data+struct.pack('>I',zlib.crc32(tag+data))

def render(path):
    header = struct.pack('>IIBBBBB',128,128,8,6,0,0,0)
    png = (b'\x89PNG\r\n\x1a\n'+chunk(b'IHDR',header)
           +chunk(b'IDAT',zlib.compress(b''.join(rows()),9))+chunk(b'IEND',b''))
    path.write_bytes(png)

if __name__ == '__main__':
    render(Path(sys.argv[1]))
