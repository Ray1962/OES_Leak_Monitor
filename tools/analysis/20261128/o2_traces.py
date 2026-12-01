"""11/28 DV 測試裡找 O₂(空氣)進到電漿的痕跡:OII 407、OH 309、CO Ångström 451 / 483 / 662,
對照組 O 777 / 844、NO γ 237、N₂ 357(docs/production-20261128-o2-traces-zh-TW.md)。

用法: python3 -I o2_traces.py [錄檔資料夾]      預設 /mnt/c/DualOES/202611/28
讀法跟 dv_sim.py 一樣:旁邊有 P_<時間>.notes.txt 的 25 個 recipe step,加上 15:10:43 那筆(位置 0)。

N₂ 模板:每步頭兩幀的 N₂ 突波(平台的 30–50 倍)減掉 k × 該步平台平均(k 讓 Ar 750 歸零),
取 DV 0–200 的步平均 —— 這是「純 N₂、沒有製程氣體貢獻」的譜形。抽 O 系線時先用附近 N₂ 帶頭定比例 k_N₂、
扣掉 k_N₂ × 模板,再對剩下的做局部背景。N₂ 2+ 的 C 態 v′ ≤ 4(再上去預解離),Δv = +1 序列最短到 ~310 nm,
所以 OH 306–308 的部分 N₂ 補不出來。
"""
import csv, glob, os, statistics as st, sys
from datetime import datetime

D = sys.argv[1] if len(sys.argv) > 1 else "/mnt/c/DualOES/202611/28"
PLASMA, LO, HI = 3000, 15, 38          # 電漿幀門檻(p99)、平台 = 亮起後 15–38 s(同 dv_sim.py)


def load(p):
    with open(p, encoding="utf-8-sig") as f:
        wl = [float(x) for x in f.readline().strip().split(",")[1:]]
        tod, X = [], []
        for line in f:
            q = line.rstrip().split(",")
            if len(q) == len(wl) + 1:
                h, m, s = q[0].split(":")
                tod.append(int(h) * 3600 + int(m) * 60 + float(s))
                X.append([float(v) for v in q[1:]])
    return wl, tod, X


def p99(s):
    v = sorted(s)
    return v[int(0.99 * (len(v) - 1))]


# ---------- 讀檔 ----------
notes = {}
for p in glob.glob(os.path.join(D, "P_*.notes.txt")):
    txt = open(p, encoding="utf-8-sig").read()
    notes[os.path.basename(p)[2:12]] = txt.split("\n")[0].strip().replace(" ", "") + ("*" if "pressice" in txt else "")
notes.setdefault("1128151043", "(pre)")
steps, wl = [], None
for p in sorted(glob.glob(os.path.join(D, "P_OES1_*.csv"))):
    name = os.path.basename(p)[7:17]
    if p.endswith("summary.csv") or name not in notes:
        continue
    wl, tod, X = load(p)
    on = [i for i, s in enumerate(X) if p99(s) > PLASMA]
    t0 = tod[on[0]]
    steps.append(dict(name=name, dv=notes[name], X=X, tod=tod, on=on, t0=t0,
                      plat=[i for i in on if LO <= tod[i] - t0 <= HI]))
dx = wl[1] - wl[0]


def I(lo, hi):
    return [i for i, w in enumerate(wl) if lo <= w <= hi]


def mean_at(s, ii):
    return sum(s[i] for i in ii) / len(ii)


def vmean(rows):
    return [st.mean(c) for c in zip(*rows)]


AR = I(750.0, 751.2)
for s in steps:
    s["pm"] = vmean([s["X"][i] for i in s["plat"]])

# ---------- N₂ 模板 ----------
heads = []
for s in steps:
    if s["dv"] not in ("DV=0", "DV=100", "DV=200"):
        continue
    j = max(s["on"][:2], key=lambda i: mean_at(s["X"][i], I(336.0, 337.0)))
    k = mean_at(s["X"][j], AR) / mean_at(s["pm"], AR)
    heads.append([a - k * b for a, b in zip(s["X"][j], s["pm"])])
T = vmean(heads)


def line(s, win, bgl, bgr=None, ref=None):
    """win 內的面積(counts·nm)。ref 給了就先扣 k_N₂ × 模板(k 由 ref 帶頭對左背景定);
    背景:bgl、bgr 兩窗連直線,只給 bgl 就當常數。回傳 (面積, k_N₂)。"""
    W, L = I(*win), I(*bgl)
    k = 0.0
    if ref:
        R = I(*ref)
        k = (mean_at(s, R) - mean_at(s, L)) / (mean_at(T, R) - mean_at(T, L))
    r = [a - k * b for a, b in zip(s, T)] if k else s
    yl, xl = mean_at(r, L), st.mean(wl[i] for i in L)
    if bgr:
        Rr = I(*bgr)
        yr, xr = mean_at(r, Rr), st.mean(wl[i] for i in Rr)
        bg = lambda w: yl + (yr - yl) * (w - xl) / (xr - xl)
    else:
        bg = lambda w: yl
    return sum((r[i] - bg(wl[i])) * dx for i in W), k


def integral(s, c, hw, gl, wdl, gr=None, wdr=None):          # 同 dv_sim.integral
    gr = gl if gr is None else gr
    wdr = wdl if wdr is None else wdr
    return line(s, (c - hw, c + hw), (c - hw - gl - wdl, c - hw - gl), (c + hw + gr, c + hw + gr + wdr))[0]


# 讀數是光譜儀原始波長(無校正);UV 段約 −0.8 nm(N₂ 315.9 帶頭讀 315.1、337.1 讀 336.3),400–450 段約 +0.3(He 447.15 讀 447.5)
LINES = {  # 名稱: (win, bgl, bgr, ref)
    "OH 309":   ((305.3, 309.6), (302.5, 304.6), None, (314.3, 315.5)),
    "OII 407":  ((406.6, 408.0), (406.0, 406.4), (408.5, 409.2), None),
    "CO 451":   ((450.0, 452.0), (449.1, 449.7), (452.3, 453.0), None),
    "CO 483":   ((482.8, 483.6), (481.6, 482.7), None, None),
    "CO 662":   ((660.5, 662.8), (656.2, 656.6), None, (652.3, 654.0)),
    "O 777":    ((776.9, 777.8), (779.0, 781.0), None, (773.2, 774.9)),
    "O 844":    ((844.2, 845.2), (845.8, 847.2), None, None),
    "NO 237":   ((235.5, 237.6), (233.0, 234.6), (238.5, 240.0), None),
}


def frame(s):
    d = {n: line(s, *a)[0] for n, a in LINES.items()}
    d["kN2"] = line(s, *LINES["OH 309"])[1]
    d["ar"] = integral(s, 750.8, 1.0, 1.2, 1.8)
    d["n357"] = integral(s, 356.4, 1.4, 2.0, 1.5, 1.5, 1.5)
    return d


KEYS = list(LINES) + ["n357"]
for s in steps:
    s["F"] = {i: frame(s["X"][i]) for i in s["on"]}
    s["P"] = {k: [s["F"][i][k] for i in s["plat"]] for k in KEYS + ["ar", "kN2"]}


def m(s, k, norm=False):
    xs = s["P"][k] if not norm else [a / b for a, b in zip(s["P"][k], s["P"]["ar"])]
    return st.mean(xs)


def sd(s, k):
    return st.stdev(s["P"][k])


def group(sel):
    return [s for s in steps if sel(s["dv"])]


G = {"DV0 (位置 1、25)": group(lambda d: d == "DV=0"),
     "DV100–400": group(lambda d: d in ("DV=100", "DV=200", "DV=300", "DV=400")),
     "DV500": group(lambda d: d == "DV=500")}

if __name__ == "__main__":
    print("== 1. 各線平台平均(counts·nm,扣 N₂ 模板後的局部面積)/ 步間標準差;* 中途開閥的步不算")
    print(f"{'':16s}" + "".join(f"{k:>14s}" for k in KEYS))
    for g, ss in G.items():
        print(f"{g:16s}" + "".join(f"{st.mean(m(s, k) for s in ss):8.1f}±{st.stdev(m(s, k) for s in ss):5.1f}" for k in KEYS))
    print("   /Ar ×1e3:")
    for g, ss in G.items():
        print(f"{g:16s}" + "".join(f"{1e3 * st.mean(m(s, k, True) for s in ss):14.3f}" for k in KEYS))

    print("\n== 2. 每步平台:OH 309 / N₂ 357(counts·nm)、幀間 σ、/Ar ×1e3;k_N₂ = 平台 N₂ 對模板的比例")
    print(f"{'#':>2} {'錄檔':10s} {'DV':8s} {'OH':>7s} {'σ':>5s} {'OH/Ar':>7s} {'N357':>7s} {'σ':>5s} {'N357/Ar':>8s} {'k_N2':>7s} {'尾幀OH':>7s}")
    for k, s in enumerate(steps):
        tail = s["F"][s["on"][-1]]["OH 309"]
        print(f"{k:2d} {s['name']} {s['dv']:8s} {m(s, 'OH 309'):7.1f} {sd(s, 'OH 309'):5.1f} {1e3 * m(s, 'OH 309', True):7.3f} "
              f"{m(s, 'n357'):7.0f} {sd(s, 'n357'):5.1f} {1e3 * m(s, 'n357', True):8.2f} {m(s, 'kN2'):7.4f} {tail:7.0f}")

    print("\n== 3. DV 500 對前一個 DV 400 步(兩種基準都列;σ = 基準步的幀間標準差)")
    idx = {s["name"]: k for k, s in enumerate(steps)}
    for pos in (12, 13, 23, 24):
        s = steps[pos]
        for bname, b in (("前一 DV400", steps[11 if pos < 20 else 22]), ("位置 25 DV0", steps[25])):
            print(f"位置 {pos:2d} vs {bname:9s}: " + "  ".join(
                f"{k} ×{m(s, k) / m(b, k):4.2f} {(m(s, k) - m(b, k)) / sd(b, k):+5.1f}σ" for k in ("OH 309", "n357")))

    print("\n== 4. 位置 14(DV 500 中途開閥)逐幀")
    s = steps[14]
    for j, i in enumerate(s["on"]):
        f = s["F"][i]
        print(f"{j:3d} t={s['tod'][i] - s['t0']:5.1f}s  OH {f['OH 309']:7.0f}  N357 {f['n357']:7.0f}  Ar {f['ar']:7.0f}")
    pre = [s["F"][i] for i in s["on"] if 8 <= s["tod"][i] - s["t0"] <= 13]
    post = [s["F"][i] for i in s["on"] if 20 <= s["tod"][i] - s["t0"] <= 38]
    for k in ("OH 309", "n357"):
        a, b = [f[k] for f in pre], [f[k] for f in post]
        print(f"{k}: 開閥前 8–13 s {st.mean(a):7.1f}±{st.stdev(a):5.1f}  開閥後 20–38 s {st.mean(b):7.1f}±{st.stdev(b):5.1f}"
              f"  ×{st.mean(b) / st.mean(a):.2f}  {(st.mean(b) - st.mean(a)) / st.stdev(a):+.1f}σ")

    print("\n== 5. 引擎 OH 309 / Ar(R_0c991e70,PeakHeight 308.9 ±1.5,TrendOnly)的 pctBaseline,平台平均")
    rows = []
    for p in sorted(glob.glob(os.path.join(D, "P_Ratio_*.csv"))):
        with open(p, encoding="utf-8-sig") as f:
            r = csv.reader(f)
            h = next(r)
            c = h.index("OH 309 / Ar 750 [R_0c991e70]_pctBaseline")
            for q in r:
                if len(q) > c and q[c]:
                    t = datetime.strptime(q[0], "%Y-%m-%d %H:%M:%S.%f")
                    rows.append((t.hour * 3600 + t.minute * 60 + t.second + t.microsecond / 1e6, float(q[c])))
    for k, s in enumerate(steps):
        xs = [v for t, v in rows if s["t0"] + LO <= t <= s["t0"] + HI]
        print(f"{k:2d} {s['dv']:8s} " + (f"{st.mean(xs):+7.1f} %  (n={len(xs)})" if xs else "—"))
