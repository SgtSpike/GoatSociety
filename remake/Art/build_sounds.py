"""Synthesises every sound effect and the music. Usage: python Art/build_sounds.py <output folder>"""
import sys, os, wave
import numpy as np
SR = 32000; OUT = sys.argv[1]; os.makedirs(OUT, exist_ok=True); R = np.random.default_rng(7)

def t(d): return np.arange(int(SR*d))/SR
def save(name, x, peak=.8):
    x = np.asarray(x, float); x = x/max(1e-6, np.abs(x).max())*peak; n = min(200, len(x)//4); x[:n] *= np.linspace(0,1,n); x[-n:] *= np.linspace(1,0,n)
    with wave.open(os.path.join(OUT, name+".wav"), "wb") as w: w.setnchannels(1); w.setsampwidth(2); w.setframerate(SR); w.writeframes((x*32767).astype("<i2").tobytes())
def env(n, a, r, p=1.0): e = np.ones(n); A, B = int(a*SR), int(r*SR); e[:A] = np.linspace(0,1,A); e[-B:] *= np.linspace(1,0,B)**p; return e
def band(x, f, q):
    """Resonant band-pass done in the frequency domain."""
    X = np.fft.rfft(x); fr = np.fft.rfftfreq(len(x), 1/SR); return np.fft.irfft(X/(1+((fr-f)/(f/q))**2), len(x))
def low(x, f): X = np.fft.rfft(x); fr = np.fft.rfftfreq(len(x), 1/SR); return np.fft.irfft(X/(1+(fr/f)**4), len(x))
def noise(d): return R.normal(size=int(SR*d))
def voice(d, f0, formants, vib=0, rate=0, breath=.05, a=.03, r=.12):
    """Glottal buzz through vowel formants. f0 is a pitch curve given as evenly spaced points."""
    n = int(SR*d); f = np.interp(np.linspace(0,1,n), np.linspace(0,1,len(f0)), f0); wob = np.sin(2*np.pi*rate*t(d)[:n]); ph = np.cumsum(f*(1+vib*wob))/SR
    src = 2*(ph%1)-1 + breath*R.normal(size=n); src *= 1+vib*4*wob; y = sum(g*band(src, F, q) for F, q, g in formants); return y*env(n, a, r)

AH = [(780,6,1),(1250,8,.7),(2600,9,.35)]; OO = [(330,5,1),(640,7,.5),(2100,9,.08)]
for i, k in enumerate((1, 1.12, .92)):
    save(f"goats_{i}", voice(.62, [330*k,390*k,370*k,320*k], AH, .055, 11.5+i, .10)); save(f"sheep_{i}", voice(.72, [250*k,290*k,280*k,235*k], [(620,6,1),(1100,8,.6),(2400,9,.25)], .045, 8.5+i, .08))
    save(f"cows_{i}", voice(1.05, [128*k,168*k,172*k,150*k,118*k], OO, .008, 5, .04, .12, .3))
    g = [voice(.13, [160*k,240*k,150*k], [(500,4,1),(1400,5,.7)], .25, 38, .6, .01, .05), np.zeros(int(.05*SR)), voice(.17, [190*k,280*k,140*k], [(560,4,1),(1500,5,.7)], .25, 34, .6, .01, .06)]; save(f"pigs_{i}", np.concatenate(g))
    c = []
    for j in range(3+(i==1)): c += [voice(.06 if j < 2+(i==1) else .20, [620*k,900*k,540*k] if j < 2+(i==1) else [640*k,1150*k,900*k,600*k], [(1000,5,1),(1900,6,.7),(3100,8,.3)], .02, 20, .12, .006, .03), np.zeros(int(.055*SR))]
    save(f"chickens_{i}", np.concatenate(c))
def hit(d, f, k, br): n = noise(d); x = t(d); return band(n, br, 1.5)*np.exp(-x*k) + np.sin(2*np.pi*f*x*np.exp(-x*6))*np.exp(-x*k*.7)*n.std()*.4
for i in range(3):
    save(f"melee_{i}", hit(.16, 150+30*i, 34, 1400+500*i) + .22*sum(np.sin(2*np.pi*f*t(.16))*np.exp(-t(.16)*30) for f in (2310+90*i, 3480, 5120)), .6)
    save(f"chop_{i}", hit(.13, 210+25*i, 42, 750+120*i), .5); save(f"mine_{i}", sum(np.sin(2*np.pi*f*(1+.03*i)*t(.28))*np.exp(-t(.28)*k) for f, k in ((1850,20),(2930,26),(4410,34))) + .4*band(noise(.28),3000,1)*np.exp(-t(.28)*70), .38)
    save(f"shot_{i}", band(noise(.18), 2300+350*i, 1.6)*np.exp(-((t(.18)-.045)/.04)**2) + .5*np.sin(2*np.pi*190*t(.18))*np.exp(-t(.18)*45), .42); save(f"hit_{i}", hit(.10, 190+40*i, 55, 1100+200*i), .4)
    x = t(1.1); save(f"boom_{i}", low(noise(1.1), 620-90*i)*np.exp(-x*5) + 1.1*np.sin(2*np.pi*(62-6*i)*x*(1+.8*np.exp(-x*14)))*np.exp(-x*5.5)*.35, .85)
x = t(1.5); save("collapse", low(noise(1.5), 900)*np.exp(-x*2.6)*(1+.8*(R.random(len(x)) > .9992)) + low(R.normal(size=len(x))*(R.random(len(x)) > .996), 1600)*6*np.exp(-x*2), .8)
def bell(f, d, k=5): x = t(d); return sum(a*np.sin(2*np.pi*f*m*x)*np.exp(-x*k*(1+.6*j)) for j, (m, a) in enumerate(((1,1),(2.01,.5),(3.02,.25),(4.2,.12))))
def seq(notes, step, d, f=bell, k=5):
    out = np.zeros(int(SR*(step*len(notes)+d)))
    for i, n in enumerate(notes):
        for q in (n if isinstance(n, tuple) else (n,)): s = f(440*2**((q-69)/12), d, k); a = int(i*step*SR); out[a:a+len(s)] += s
    return out
save("click", hit(.045, 900, 120, 2600), .3); save("error", seq([52,49], .10, .16, lambda f,d,k: np.sign(np.sin(2*np.pi*f*t(d)))*.4*np.exp(-t(d)*12)), .3); save("trained", seq([72,79], .07, .35, k=9), .35); save("built", seq([67,71,74], .08, .6), .45); save("tech", seq([72,76,79,84], .08, .9), .45); save("coin", seq([88,93], .05, .22, k=14), .25); save("heal", seq([79,83,86], .06, .5, k=7), .3); save("camp", seq([60,67,72,(76,79)], .12, .9), .55)
def horn(f, d, k=0): x = t(d); f0 = f*(1+.004*np.sin(2*np.pi*5*x)); ph = np.cumsum(f0)/SR; return sum(np.sin(2*np.pi*ph*h)/h**1.25 for h in range(1,10))*env(len(x), .07, .22)
save("alert", seq([64,64,69], .16, .30, horn), .5); save("wave", seq([45,(45,52)], .55, 1.4, horn), .75); save("ability", band(noise(.55), 1300, 1.2)*np.linspace(0,1,int(.55*SR))**2*.8 + horn(233, .55)*.4, .55); save("victory", seq([60,64,67,72,67,(72,76,79)], .17, 1.3, horn), .7); save("defeat", seq([60,58,55,51,(48,55)], .30, 1.4, horn), .6); save("place", hit(.22, 95, 20, 420), .6)
# --- music: a two-minute pastoral loop on plucked strings, drone and soft percussion
def pluck(f, d, bright=.5):
    n = int(SR*d); p = max(2, int(SR/f)); buf = low(R.normal(size=p*4), 1800+3500*bright)[:p]; out = np.empty(n); prev = buf.copy()
    for i in range(0, n, p): out[i:i+p] = prev[:min(p, n-i)]; prev = .996*(.5*prev+.5*np.roll(prev, 1))
    return out*np.exp(-t(d)[:n]*1.1)
beat = 60/96; bars = 48; total = int(SR*beat*4*bars); mus = np.zeros(total+SR*4); chords = [(50,57,62,66),(43,55,59,62),(50,57,62,66),(45,57,61,64),(47,54,59,62),(43,55,59,62),(45,57,61,64),(50,57,62,66)]; scale = [62,64,66,69,71,74,76,78]; idx = 3; rr = np.random.default_rng(21); motif = []
def add(x, at, g): a = int(at*SR); mus[a:a+len(x)] += x*g
for b in range(bars):
    ch = chords[b%8]; sec = b//8; T0 = b*4*beat
    for i, s in enumerate((0,2,1,3,2,1,3,2) if sec % 3 else (0,2,3,2)): add(pluck(440*2**((ch[s]-69)/12), 1.8, .25), T0+i*(beat/2 if sec % 3 else beat), .32)
    if sec in (1,2,4,5):
        if b % 4 < 2 or not motif: pat = [(q, rr.integers(-2,3)) for q in ((0,1.5,2,3) if b%2 else (0,1,2,2.5,3))]; motif = pat if b % 4 == 0 else motif
        else: pat = motif
        for q, st in pat: idx = int(np.clip(idx+st, 0, 7)); add(pluck(440*2**((scale[idx]-69)/12), 2.2, .7), T0+q*beat, .42)
    if sec in (2,3,5):
        for q in (0,2): x = t(.30); add(np.sin(2*np.pi*78*x*np.exp(-x*3))*np.exp(-x*13), T0+q*beat, .50)
        for q in (1,3): add(band(noise(.09), 4200, 1.2)*np.exp(-t(.09)*40), T0+q*beat, .35)
    d = horn(440*2**((ch[0]-69)/12), 4*beat); add(low(d, 420), T0, .10)
mus[:SR*4] += mus[total:]; mus = mus[:total]; wet = mus.copy()
for dl, g in ((.031,.30),(.047,.26),(.079,.20),(.113,.15),(.191,.10)): wet += np.roll(mus, int(dl*SR))*g
wet = wet/np.abs(wet).max()*.75
with wave.open(os.path.join(OUT, "music.wav"), "wb") as w: w.setnchannels(1); w.setsampwidth(2); w.setframerate(SR); w.writeframes((wet*32767).astype("<i2").tobytes())
print(len(os.listdir(OUT)), "files")
