"""12/17 Ar/N2 測漏電漿(Ar 1500 + N2 1000 sccm、2 Torr、LF 500 W)的 DV 與 B 管漏氣測試,
報告 docs/production-20261217-arn2-leak-test-zh-TW.md。

需要 numpy / matplotlib,用 Windows 的 Python 跑:
    py -3.13 -X utf8 tools\\analysis\\20261217\\arn2_leak.py [12/17 資料夾] [圖輸出資料夾]

分析窗:點燃後 10 s 起到熄滅前一幀。暗背景取同一檔點燃前/熄滅後的幀。
NO = NO γ 三個帶(讀值 234.4–237、244.8–247.6、256.8–260)扣局部線性底後平均的和;OH = 305.4–309.5 窗扣底平均。
電漿有兩個亮度狀態,N2 337 / Ar 750(q)約 7.1 和 7.9,亮的狀態 NO 高約 1.6 倍,所以每幀再乘 exp(−b·ln(q/7.15)),
b 由全部錄檔的筆內變化合併擬合。波長都是光譜儀讀值(UV 約 −0.8 nm,Ar 750 約 +0.5 nm)。
"""
import os, sys
import numpy as np

ARG = sys.argv[1:] + [None] * 2
DIR = ARG[0] or r"C:\DualOES\202612\17"
OUT = ARG[1] or os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..", "docs", "images")

# 檔名時刻, 漏點, DV 開度或 B 管 ROR(mTorr/min);來自各檔 notes.txt
RUNS = [("161831", "DV", 0), ("162253", "DV", 0), ("162535", "DV", 0), ("162758", "DV", 0), ("163118", "DV", 0),
        ("163820", "DV", 50), ("164117", "DV", 50), ("164531", "DV", 100), ("164909", "DV", 100), ("165211", "DV", 100),
        ("165446", "DV", 100), ("165857", "DV", 150), ("170146", "DV", 150), ("170442", "DV", 200), ("170817", "DV", 200),
        ("171108", "DV", 200), ("171348", "DV", 300), ("171624", "DV", 300), ("173258", "B", 2.7), ("173624", "B", 2.7),
        ("173832", "B", 2.7), ("174501", "B", 7), ("174733", "B", 7), ("175012", "B", 7), ("180631", "B", 40),
        ("180939", "B", 40), ("181117", "B", 40)]
DV_ROR = {0: 0, 100: 1.3, 200: 6.5, 300: 156}          # 12/02 量的,12/17 沒有重量
KS = [r[0] for r in RUNS]
NO = [(234.4, 237, [(230, 233), (239, 243)]), (244.8, 247.6, [(239, 243), (250.5, 255)]), (256.8, 260, [(250.5, 255), (262, 266)])]
OTHER = {"OH": (305.4, 309.5, [(300, 303), (320, 324)]), "N2 297": (295.5, 298, [(290, 293), (300, 303)]),
         "N2 337": (335, 337.5, [(320, 326), (342, 346)]), "Ar 750": (749.5, 752.5, [(741, 744), (754.5, 757)]),
         "N2 662": (659.5, 662.5, [(612, 618), (690, 694)]), "O 777": (775.5, 778, [(766.5, 769), (779.5, 783)]),
         "O 844": (841.5, 846, [(830, 836), (848, 850)]), "Ha 656": (655, 657.5, [(649, 650.5), (672, 673)])}
Q0 = 7.15


def load(path):
    rows = [l.rstrip("\r\n").split(",") for l in open(path, encoding="utf-8-sig")]
    rows = [r for r in rows if len(r) == len(rows[0])]
    t = np.array([int(r[0][:2]) * 3600 + int(r[0][3:5]) * 60 + float(r[0][6:]) for r in rows[1:]])
    return np.array(rows[0][1:], float), t, np.array([r[1:] for r in rows[1:]], float)


def band(wl, X, lo, hi, sides):
    m = (wl >= lo) & (wl <= hi)
    b = np.concatenate([np.where((wl >= a) & (wl <= c))[0] for a, c in sides])
    p = np.polyfit(wl[b], X[:, b].T, 1)
    return (X[:, m] - (np.outer(p[0], wl[m]) + p[1][:, None])).mean(axis=1)


def run(key):
    wl, t, X = load(os.path.join(DIR, f"P_OES1_1217{key}.csv"))
    tot = X.sum(axis=1)
    on = np.where(tot > 0.5 * np.median(np.sort(tot)[-40:]))[0]
    off = np.ones(len(t), bool)
    off[max(0, on[0] - 1):on[-1] + 2] = False
    X = X - X[off].mean(axis=0)
    t = t - t[on[0]]
    a = np.arange(on[0] + 1, on[-1])
    a = a[t[a] >= 10]
    d = {n: band(wl, X[a], *c) for n, c in OTHER.items()}
    d["NO"] = sum(band(wl, X[a], *c) for c in NO)
    d["q"] = d["N2 337"] / d["Ar 750"]
    return dict(d, wl=wl, S=X[a].mean(axis=0), n=len(a))


def mode_slope(R, y):
    num = den = 0.0
    for k in KS:
        x, v = np.log(R[k]["q"] / Q0), R[k][y] / R[k][y].mean()
        num += ((x - x.mean()) * v).sum()
        den += ((x - x.mean()) ** 2).sum()
    return num / den


def main():
    R = {k: run(k) for k in KS}
    tm = np.array([int(k[:2]) * 60 + int(k[2:4]) + int(k[4:]) / 60 for k in KS])
    b = {y: mode_slope(R, y) for y in ("NO", "OH")}
    V = {y: np.array([(R[k][y] * np.exp(-b[y] * np.log(R[k]["q"] / Q0))).mean() for k in KS]) for y in b}
    no, oh = V["NO"], V["OH"]
    z = np.array([i for i in range(1, 5)])                # DV 0,不含第一筆(開機後還在衰減)
    print(f"狀態修正的斜率:NO {b['NO']:.1f}、OH {b['OH']:.1f};DV 0(第 2–5 筆)NO {no[z].mean():.1f}±{no[z].std(ddof=1):.1f}、OH {oh[z].mean():.1f}±{oh[z].std(ddof=1):.1f}")
    print("筆      漏點        幀  亮態%    NO   ×DV0     OH    原始: " + " ".join(f"{n:>7s}" for n in OTHER))
    for i, (k, p, v) in enumerate(RUNS):
        print(f"{k} {p:>2s} {v:<5} {R[k]['n']:4d} {100 * (R[k]['q'] > 7.5).mean():5.0f}  {no[i]:6.1f} {no[i] / no[z].mean():6.2f} {oh[i]:6.1f}          "
              + " ".join(f"{R[k][n].mean():7.1f}" for n in OTHER))

    i = np.arange(1, 16)                                   # DV 0–200
    T = tm[i] - tm[1]
    lev = np.array([RUNS[j][2] for j in i])
    L = np.array([[a == c for c in (0, 50, 100, 150, 200)] for a in lev], float)
    print("\n== DV 0–200:只有時間漂移 vs 每級各有平均值")
    for name, A in (("時間一次", np.vander(T, 2)), ("時間二次", np.vander(T, 3)), ("各級平均", L), ("各級 + 時間一次", np.c_[L, T])):
        for y in ("NO", "OH"):
            c, *_ = np.linalg.lstsq(A, V[y][i], rcond=None)
            r = ((V[y][i] - A @ c) ** 2).sum()
            n, p = len(i), A.shape[1]
            print(f"  {y} {name:10s} 殘差 SD {np.sqrt(r / (n - p)):5.2f}  AICc {n * np.log(r / n) + 2 * (p + 1) + 2 * (p + 1) * (p + 2) / (n - p - 2):6.1f}  係數 {np.round(c, 2)}")
    drift = np.polyfit(tm[i] - tm[1], no[i], 2)
    print(f"  時間二次外推到 DV 300 兩筆:{np.polyval(drift, tm[16:18] - tm[1]).round(0)},實測 {no[16:18].round(0)}")

    B = {v: np.array([j for j, r in enumerate(RUNS) if r[1] == "B" and r[2] == v]) for v in (2.7, 7, 40)}
    print("\n== B 管")
    for y in ("NO", "OH"):
        m = {2.7: V[y][B[2.7][-1]], 7: V[y][B[7]].mean(), 40: V[y][B[40]].mean()}
        sd = V[y][B[7]].std(ddof=1)
        s1, s2 = (m[7] - m[2.7]) / 4.3, (m[40] - m[7]) / 33
        pre = np.mean(V[y][13:16])
        print(f"  {y}: 2.7 最後一筆 {m[2.7]:.1f}、7 {m[7]:.1f}(SD {sd:.2f})、40 {m[40]:.1f};斜率 2.7→7 {s1:.2f}、7→40 {s2:.2f} /(mTorr/min);外推 ROR 0 = {m[7] - 7 * s2:.0f}")
        print(f"      DV 300 增量(對 DV 200 平均){V[y][16:18].mean() - pre:.1f} → {(V[y][16:18].mean() - pre) / 156:.2f} /(mTorr/min);3σ(7 的筆間 SD)/ 7→40 斜率 = {3 * sd / s2:.1f} mTorr/min")
    plot(R, tm, no, oh, z, drift, B)


def plot(R, tm, no, oh, z, drift, B):
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    plt.rcParams.update({"font.sans-serif": ["Microsoft JhengHei", "DejaVu Sans"], "axes.unicode_minus": False, "font.size": 10,
                         "axes.spines.top": False, "axes.spines.right": False, "axes.edgecolor": "#898781", "text.color": "#0b0b0b",
                         "axes.labelcolor": "#52514e", "xtick.color": "#52514e", "ytick.color": "#52514e", "grid.color": "#e1e0d9"})
    blue, orange = "#257de0", "#f47230"
    clock = lambda m: f"{int(m) // 60}:{int(m) % 60:02d}"
    nb = 18

    fig, axs = plt.subplots(1, 2, figsize=(14, 5.2), gridspec_kw={"width_ratios": [1.35, 1]})
    ax = axs[0]
    ax.semilogy(tm[:nb], no[:nb], "o", color=blue, ms=8, mec="white", label="DV 洩漏閥(腔體下方)")
    ax.semilogy(tm[nb:], no[nb:], "s", color=orange, ms=8, mec="white", label="B 管 VCR 擰鬆(進氣側)")
    for p, v in dict.fromkeys((r[1], r[2]) for r in RUNS):
        j = [n for n, r in enumerate(RUNS) if r[1:] == (p, v)]
        ax.annotate(f"DV {v}" if p == "DV" else f"ROR {v}", (tm[j].mean(), no[j].max()), xytext=(0, 9), textcoords="offset points", ha="center", fontsize=9)
    ax.set_ylim(25, 1000)
    ax.set_yticks([30, 100, 300, 1000], ["30", "100", "300", "1000"])
    ax.minorticks_off()
    ax.set_ylabel("NO γ(counts,對數軸)")
    ax.set_title("DV 300 和 B 管各級都比開頭高很多,但回不到原來的低點")
    ax.legend(frameon=False, loc="upper left")
    ax = axs[1]
    i = np.arange(1, 16)
    xx = np.linspace(tm[1], tm[15], 100)
    ax.plot(xx, np.polyval(drift, xx - tm[1]), color="#898781", lw=2, label="只用時間的二次曲線(不含 DV)")
    ax.plot(tm[i], no[i], "o", color=blue, ms=8, mec="white", label="實測(不含第一筆)")
    for v in (0, 50, 100, 150, 200):
        j = [n for n in i if RUNS[n][2] == v]
        ax.annotate(f"DV {v}", (tm[j].mean(), no[j].max()), xytext=(-4, 12), textcoords="offset points", ha="center", fontsize=9)
    ax.set_ylim(0, 120)
    ax.set_ylabel("NO γ(counts)")
    ax.set_title("DV 0–200:一條時間曲線就能解釋大部分")
    ax.legend(frameon=False, loc="upper left")
    for ax, st in ((axs[0], 20), (axs[1], 10)):
        tk = np.arange(16 * 60 + 20, 18 * 60 + 21, st)
        tk = tk[(tk <= tm[-1] + 10) if st == 20 else (tk <= tm[15] + 2)]
        ax.set_xticks(tk, [clock(m) for m in tk])
        ax.grid(axis="y")
        ax.set_axisbelow(True)
        ax.set_xlabel("時刻")
    fig.suptitle("圖 1  NO γ 逐筆(點燃 10 s 後)")
    fig.tight_layout()
    fig.savefig(os.path.join(OUT, "production-20261217-no-trend.png"), dpi=105)
    plt.close(fig)

    wl = R[KS[0]]["wl"]
    sp = lambda j: np.mean([R[KS[n]]["S"] / R[KS[n]]["N2 337"].mean() for n in j], axis=0) * R[KS[1]]["N2 337"].mean()
    ref = sp(z)
    m = (wl > 220) & (wl < 313)
    fig, axs = plt.subplots(2, 2, figsize=(14, 6.6), sharex=True)
    for ax, j, t in zip(axs.flat, ([13, 14, 15], [16, 17], B[7], B[40]), ("DV 200", "DV 300", "B 管 ROR 7", "B 管 ROR 40")):
        d = sp(j) - ref
        ax.axhline(0, color="#898781", lw=0.8)
        ax.plot(wl[m], d[m], color=blue, lw=1.5)
        ax.set_title(t)
        ax.grid(axis="y")
        ax.set_ylabel("差(counts)")
        ax.set_ylim(min(-25, d[m].min() * 1.1), d[m].max() * 1.22)
        for x0, n in ((225.7, "NO"), (235.6, "NO"), (246.3, "NO"), (258.2, "NO"), (271, "NO"), (308.2, "OH")):
            if n == "OH" and t == "DV 200":
                continue                                   # 這裡只有 N2 315 的翼,不是 OH
            w = (wl > x0 - 1.5) & (wl < x0 + 1.5)
            ax.annotate(n, (x0, d[w].max()), xytext=(0, 4), textcoords="offset points", ha="center", fontsize=9)
    for ax in axs[1]:
        ax.set_xlabel("讀值 (nm)")
    fig.suptitle("圖 2  以 N2 337 歸一後,扣掉 DV 0(第 2–5 筆)的差譜;各格縱軸不同")
    fig.tight_layout()
    fig.savefig(os.path.join(OUT, "production-20261217-diff-spectra.png"), dpi=105)
    plt.close(fig)

    fig, axs = plt.subplots(1, 2, figsize=(14, 5))
    for ax, v, n in ((axs[0], no, "NO γ"), (axs[1], oh, "OH 309")):
        x = np.array([r[2] for r in RUNS], float)
        b = np.arange(nb, len(RUNS))
        s = (v[B[40]].mean() - v[B[7]].mean()) / 33
        xx = np.array([0, 42])
        ax.plot(xx, v[B[7]].mean() + s * (xx - 7), "--", color="#898781", lw=1.5, label="通過 ROR 7 和 40 的直線")
        ax.plot(x[b], v[b], "s", color=orange, ms=8, mec="white", label="B 管")
        jj = [j for j, r in enumerate(RUNS) if r[1] == "DV" and r[2] in (0, 100, 200) and j > 0]
        ax.plot([DV_ROR[RUNS[j][2]] for j in jj], v[jj], "o", color=blue, ms=8, mec="white", label="DV 0 / 100 / 200(ROR 為 12/02 的值)")
        ax.annotate("DV 測試前的低點", (0, v[z].mean()), xytext=(60, -4), textcoords="offset points", fontsize=9, arrowprops=dict(arrowstyle="-", color="#898781"))
        ax.set_ylim(0, None)
        ax.set_xlabel("ROR (mTorr/min)")
        ax.set_ylabel(f"{n}(counts)")
        ax.set_title(f"{n}:B 管每 1 mTorr/min 增加 {s:.1f} counts")
        ax.grid(axis="y")
        ax.legend(frameon=False, loc="upper left")
    fig.suptitle("圖 3  B 管的反應接近線性;NO 外推到 ROR 0 回不到低點,OH 幾乎回得去(DV 300 = ROR 156 不在圖內)")
    fig.tight_layout()
    fig.savefig(os.path.join(OUT, "production-20261217-ror-response.png"), dpi=105)
    plt.close(fig)


if __name__ == "__main__":
    main()
