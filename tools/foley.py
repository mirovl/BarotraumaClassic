"""Original mechanical foley from Classic. No bank or network input."""
import array, math, random, struct, subprocess, sys
from pathlib import Path
d = Path(sys.argv[1])
d.mkdir(exist_ok=True,parents=True)
# Original mono motor harmonics, closing ratchet and torque-limiter bursts.
for kind,length in [('drum',2),('brake',.32),('clutch',.72)]:
 freq=44100
 noise=random.Random(3248)
 samples=array.array('h')
 last=0
 for n in range(round(length*freq)):
  t=n/freq
  def tone(hz):return math.sin(2*math.pi*hz*t)
  last=last*.8+noise.uniform(-1,1)*.2
  if kind=='drum':
   v=(.23*tone(82)+.12*tone(164)+.07*tone(409)+.09*tone(730)+.16*last)*(.76+.22*tone(18))
  else:
   x=t%(.094 if kind=='clutch' else .137)
   v=(.41*tone(127)+.19*tone(469)+last*.7)*math.exp(-38*x)+.12*tone(852)*math.exp(-12*x)
   v*=min(1,(length-t)*8)*min(1,x*850)
  samples.append(int(28200*max(-1,min(1,v))))
 subprocess.run(['ffmpeg','-loglevel','error','-y','-f','s16le','-ac','1','-ar',str(freq),'-i','pipe:0','-c:a','libvorbis','-q:a','5','-bitexact',str(d/(kind+'.ogg'))],input=samples.tobytes(),check=True)
for index,sfx in enumerate(['inflate','bleed']):
 rng=random.Random(67+index);buf=bytearray();low=slow=0
 for j in range(16800):
    t=j/48000;v=rng.uniform(-1,1);low+=([.22,.55][index])*(v-low);slow+=.04*(v-slow)
    env=min(1,t*120,(.35-t)*15)
    out=(low-slow)*.48+.034*math.sin(6.283*t*((440+t*350) if index==0 else (910-t*660)))+.22*math.sin(2300*t)*math.exp(-125*t)
    buf+=struct.pack('<h',int(27000*out*env))
 subprocess.run(['ffmpeg','-loglevel','error','-y','-f','s16le','-ar','48000','-ac','1','-i','-','-c:a','libvorbis','-q:a','5','-bitexact',str(d/(sfx+'.ogg'))],input=buf,check=True)
