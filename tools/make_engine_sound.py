"""Synthesises Resources/Raw/engine_start.wav (stereo): a muscle-car V8 start-up, fully procedural (no samples).

Sequence: starter solenoid click -> cranking (4 compression strokes per rev, starter whine bogging on each)
-> a couple of sputters -> catch + rev flare -> lumpy cross-plane idle -> key off: afterfire pops, the engine
spins down through its last compression strokes and rocks to a stop, garage reverb rings out.

Exhaust model: each firing is a pressure pulse sent down that cylinder's bank; each bank has its own pipe
(feedback comb = pipe resonance) and muffler (low-pass), then bass/body resonance, soft saturation and a short
room reverb. The cross-plane firing order (L R R L R L L R) gives each bank uneven pulses: the V8 burble.

KEEP IN SYNC with Controls/IntroView.cs: CATCH_AT and crank_rev_hz() drive the intro's lamp flicker.
Run: python3 tools/make_engine_sound.py"""
import math, random, struct, wave, pathlib, sys

SR = 44100
random.seed(11)
CLICK_AT = 0.0
CRANK_START = 0.06
CATCH_AT = 1.45          # = IntroView.CatchAt
KEY_OFF = 3.75
DUR = 5.0
N = int(SR * DUR)

def crank_rev_hz(t):     # crankshaft revolutions/s while cranking (= IntroView lamp rhythm)
    return 3.4 + 0.5 * t

def zeros(): return [0.0] * N

# ---------------- helpers ----------------
def biquad(x, kind, f, q=0.707, gain_db=0.0):
    w = 2 * math.pi * f / SR; cw, sw = math.cos(w), math.sin(w); alpha = sw / (2 * q)
    A = 10 ** (gain_db / 40)
    if kind == 'lp':
        b0, b1, b2 = (1 - cw) / 2, 1 - cw, (1 - cw) / 2; a0, a1, a2 = 1 + alpha, -2 * cw, 1 - alpha
    elif kind == 'hp':
        b0, b1, b2 = (1 + cw) / 2, -(1 + cw), (1 + cw) / 2; a0, a1, a2 = 1 + alpha, -2 * cw, 1 - alpha
    elif kind == 'peak':
        b0, b1, b2 = 1 + alpha * A, -2 * cw, 1 - alpha * A; a0, a1, a2 = 1 + alpha / A, -2 * cw, 1 - alpha / A
    b0, b1, b2, a1, a2 = b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0
    y = [0.0] * len(x); x1 = x2 = y1 = y2 = 0.0
    for i, v in enumerate(x):
        o = b0 * v + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2
        x2, x1, y2, y1 = x1, v, y1, o
        y[i] = o
    return y

def comb(x, delay_s, g):
    d = int(delay_s * SR); y = list(x)
    for i in range(d, len(y)):
        y[i] += g * y[i - d]
    return y

def add(buf, start, samples, gain=1.0):
    for k, v in enumerate(samples):
        j = start + k
        if 0 <= j < N: buf[j] += v * gain
        elif j >= N: break

def noise(): return random.random() * 2 - 1

# ---------------- 1. solenoid click + cranking ----------------
crank = zeros()
add(crank, int(CLICK_AT * SR), [(noise() * 0.9 + math.sin(2 * math.pi * 1800 * k / SR)) * math.exp(-k / SR / 0.006) for k in range(int(0.05 * SR))], 0.5)
add(crank, int(CLICK_AT * SR) + int(0.012 * SR), [math.sin(2 * math.pi * 95 * k / SR) * math.exp(-k / SR / 0.03) for k in range(int(0.15 * SR))], 0.35)

phase = 0.0; ph_whine = 0.0
crank_end = CATCH_AT + 0.12
for i in range(int(CRANK_START * SR), int(crank_end * SR)):
    t = i / SR
    phase += crank_rev_hz(t) / SR
    comp = 0.5 - 0.5 * math.cos(2 * math.pi * 4 * phase)        # 4 compression strokes per rev
    rev_mod = 0.75 + 0.25 * math.cos(2 * math.pi * phase)        # one stroke per rev is heavier
    load = comp * rev_mod
    f = 145 * (1 - 0.22 * load)                                  # starter bogs under compression
    ph_whine += f / SR
    whine = sum(math.sin(2 * math.pi * ph_whine * h) / h ** 1.6 for h in (1, 2, 3))
    env = min(1, (t - CRANK_START) / 0.05) * (1 if t < CATCH_AT else max(0, 1 - (t - CATCH_AT) / 0.12))
    crank[i] += env * (0.13 * whine * (0.55 + 0.45 * (1 - load)) + 0.07 * noise() * (0.4 + load))
    crank[i] += env * 0.75 * (math.sin(2 * math.pi * 34 * t) + 0.4 * math.sin(2 * math.pi * 68 * t)) * load ** 2   # engine heaving through compression
crank_l = biquad(biquad(biquad(crank, 'lp', 1400), 'lp', 1400), 'hp', 28)

# ---------------- 2. combustion events ----------------
ORDER = 'LRRLRLLR'                                   # cross-plane firing order 1-8-4-3-6-5-7-2 by bank
def rpm_at(t):
    if t < CATCH_AT: return 260
    x = t - CATCH_AT
    if x < 0.30: return 260 + 1900 * math.sin(x / 0.30 * math.pi / 2) ** 1.6   # flare
    idle = 780 + 1380 * math.exp(-(x - 0.30) / 0.30)
    return idle + 45 * math.sin(2 * math.pi * 1.3 * x) + 25 * math.sin(2 * math.pi * 0.55 * x + 2)

banks = {'L': zeros(), 'R': zeros()}
def fire(t, gain, bank):
    tp = 0.0042
    n = int(0.045 * SR)
    pulse = []
    for k in range(n):
        tt = k / SR
        p = math.sin(math.pi * tt / tp) if tt < tp else -0.35 * math.sin(math.pi * (tt - tp) / (2 * tp)) * math.exp(-(tt - tp) / 0.006)
        pulse.append(gain * (p + 0.22 * noise() * math.exp(-tt / 0.007)))
    add(banks[bank], int(t * SR), pulse)

# sputters while still cranking
for ts, g in ((CATCH_AT - 0.28, 0.45), (CATCH_AT - 0.12, 0.7)):
    fire(ts, g, 'L' if g < 0.6 else 'R')

t = CATCH_AT; n_fire = 0
while t < KEY_OFF:
    rpm = rpm_at(t)
    gain = random.uniform(0.82, 1.12) * (1 + 0.5 * max(0, rpm - 900) / 1300)   # throttle on the flare
    if n_fire < 4: gain *= 1.5                      # first hard catches
    if rpm < 1000 and random.random() < 0.05: gain *= 0.5   # big-cam lumpy idle
    fire(t, gain, ORDER[n_fire % 8])
    t += 60.0 / rpm / 4 * random.uniform(0.985, 1.015)
    n_fire += 1

# afterfire pops just after key off
for dt, g, b in ((0.07, 0.55, 'R'), (0.19, 0.35, 'L')):
    fire(KEY_OFF + dt, g, b)

# exhaust: per-bank pipe resonance + tailpipe + muffler
def exhaust(x, pipe_s):
    y = comb(x, pipe_s, -0.55)
    y = comb(y, 0.0052, 0.28)
    y = biquad(y, 'lp', 520, 0.9)
    y = biquad(y, 'lp', 1400)
    return y
ex_l = exhaust(banks['L'], 0.0172)
ex_r = exhaust(banks['R'], 0.0191)

# ---------------- 3. spin-down after key off ----------------
spin = zeros()
t, rpm = KEY_OFF, rpm_at(KEY_OFF)
while rpm > 70:
    thud = [math.sin(2 * math.pi * 42 * k / SR) * math.exp(-k / SR / 0.05) + 0.25 * noise() * math.exp(-k / SR / 0.01)
            for k in range(int(0.2 * SR))]
    add(spin, int(t * SR), thud, 0.13 * min(1, rpm / 600 + 0.3))
    t += 60.0 / rpm / 4
    rpm *= math.exp(-(60.0 / rpm / 4) / 0.22)
stop_at = t
add(spin, int(stop_at * SR), [math.sin(2 * math.pi * 30 * k / SR) * math.exp(-k / SR / 0.09) for k in range(int(0.35 * SR))], 0.22)  # rocks back
spin = biquad(spin, 'lp', 600)

# ---------------- 4. mix, bass, saturation, room ----------------
L = [0.8 * crank_l[i] + 1.6 * (0.85 * ex_l[i] + 0.45 * ex_r[i]) + spin[i] for i in range(N)]
R = [0.8 * crank_l[i] + 1.6 * (0.85 * ex_r[i] + 0.45 * ex_l[i]) + spin[i] for i in range(N)]

def tone(x):
    x = biquad(x, 'hp', 22)
    sub = biquad(biquad(x, 'lp', 110), 'lp', 110)
    x = [a + 1.6 * b for a, b in zip(x, sub)]                    # bass boost
    x = biquad(x, 'peak', 90, 1.6, 5)                            # muscle-car body resonance
    return x
L, R = tone(L), tone(R)
peak = max(max(abs(v) for v in L), max(abs(v) for v in R)) or 1
L = [math.tanh(1.6 * v / peak) for v in L]
R = [math.tanh(1.6 * v / peak) for v in R]

def reverb(x, delays, mix=0.16):
    combs = []
    for d in delays:
        n = int(d * SR); y = [0.0] * len(x); g = 0.72
        lp = 0.0
        for i in range(len(x)):
            fb = y[i - n] if i >= n else 0.0
            lp = 0.6 * fb + 0.4 * lp                             # damp highs in the tail
            y[i] = x[i] + g * lp
        combs.append(y)
    wet = [sum(c[i] for c in combs) / len(combs) for i in range(len(x))]
    for d, g in ((0.005, 0.6), (0.0017, 0.6)):                  # diffusion all-passes
        n = int(d * SR); y = [0.0] * len(wet)
        for i in range(len(wet)):
            xd = wet[i - n] if i >= n else 0.0; yd = y[i - n] if i >= n else 0.0
            y[i] = -g * wet[i] + xd + g * yd
        wet = y
    return [a + mix * b for a, b in zip(x, wet)]
L = reverb(L, (0.0297, 0.0371, 0.0411, 0.0437))
R = reverb(R, (0.0311, 0.0353, 0.0423, 0.0451))

peak = max(max(abs(v) for v in L), max(abs(v) for v in R)) or 1
g = 0.89 / peak
fade_from = DUR - 0.08                                            # click-free last few ms only
frames = bytearray()
for i in range(N):
    f = 1.0 if i / SR < fade_from else max(0.0, (DUR - i / SR) / 0.08)
    frames += struct.pack('<hh', int(L[i] * g * f * 32767), int(R[i] * g * f * 32767))

out = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else pathlib.Path(__file__).parent.parent / 'DpfMonitor/Resources/Raw/engine_start.wav')
with wave.open(str(out), 'wb') as w:
    w.setnchannels(2); w.setsampwidth(2); w.setframerate(SR); w.writeframes(bytes(frames))
print(f'wrote {out} ({DUR}s stereo); engine stops at {stop_at:.2f}s')
