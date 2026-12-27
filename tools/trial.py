"""What each fast path saves, from a self-test run with [SelfTest] Trial on.
Usage: trial.py run1-frames.tsv [names]   (names: Trial.Names in Trial.cs, comma-separated)
Least-squares fit of frame and update time on the on/off flags; frames beyond the 95th percentile are left out."""
import random
import sys

rows = [line.split('\t') for line in open(sys.argv[1])][5:]
names = (sys.argv[2] if len(sys.argv) > 2 else 'lightning,builtblocks,latheunits,plasmadecay').split(',')


def solve(a, b):
    n = len(b)
    m = [r[:] + [v] for r, v in zip(a, b)]
    for i in range(n):
        p = max(range(i, n), key=lambda k: abs(m[k][i]))
        m[i], m[p] = m[p], m[i]
        for k in range(n):
            if k != i:
                f = m[k][i] / m[i][i]
                m[k] = [x - f * y for x, y in zip(m[k], m[i])]
    return [m[i][n] / m[i][i] for i in range(n)]


def fit(data):
    # intercept, slow drift over the run, one term per flag
    xs = [[1.0, t] + [float(mask >> i & 1) for i in range(len(names))] for t, mask, _ in data]
    ys = [y for _, _, y in data]
    n = len(xs[0])
    return solve([[sum(x[i] * x[j] for x in xs) for j in range(n)] for i in range(n)], [sum(x[i] * y for x, y in zip(xs, ys)) for i in range(n)])


for title, column in (('game update', 1), ('whole frame', 0)):
    data = [(i / len(rows), int(r[3]), float(r[column])) for i, r in enumerate(rows)]
    cut = sorted(y for *_, y in data)[len(data) * 95 // 100]
    data = [d for d in data if d[2] <= cut]
    est = fit(data)
    boot = [fit(random.choices(data, k=len(data))) for _ in range(200)]
    print(f'{title}: {len(data)} frames, mean {sum(d[2] for d in data) / len(data):.1f} ms')
    for i, name in enumerate(names):
        b = sorted(x[i + 2] for x in boot)
        print(f'  {name:12s} {est[i + 2]:+6.2f} ms when on   (95%: {b[5]:+.2f} .. {b[194]:+.2f})')
