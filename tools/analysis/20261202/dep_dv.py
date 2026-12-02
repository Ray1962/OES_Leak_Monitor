"""12/02 下午:DEP 製程的 DV 0→400 測試,以及 undercoat / idle / precoat 長電漿
(docs/production-20261202-n2-plasma-zh-TW.md §8–§9,圖 4–5)。

需要 numpy / matplotlib —— 用 Windows 的 Python 跑:
    py -3.13 -X utf8 tools\\analysis\\20261202\\dep_dv.py [錄檔資料夾] [圖輸出資料夾]
預設 C:\\DualOES\\202612\\02 與 docs\\images。

抽法與早上(n2_runs.py)相同:峰值 = 讀值 ±0.8 nm 內最大值,背景 = 兩側 0.8–3.5 nm 窗各自最小值裡較小的。
DEP 的分段:A 段 = 總亮度 > 0.85 × 最大(去頭尾各一幀),B 段 = A 段之後 0.2–0.35 × 最大(去頭尾各一幀)。
下午積分 70 ms(早上 200 ms),同一個比值的絕對值上下午不能直接比,只比同一天下午內的相對變化。
"""
import os, sys
import numpy as np

D = sys.argv[1] if len(sys.argv) > 1 else r"C:\DualOES\202612\02"
OUT = sys.argv[2] if len(sys.argv) > 2 else os.path.join(os.path.dirname(__file__), "..", "..", "..", "docs", "images")

# notes.txt 的 DV;163427、162137 是「DV open to pressice」(step 中途開閥)
DV = {"161022": 0, "161307": 0, "161553": 100, "161901": 100, "162137": 100, "162433": 200, "162616": 200,
      "162808": 200, "163024": 300, "163205": 300, "163427": 300, "163640": 400, "163831": 400, "164037": 400}
MIDSTEP = {"162137", "163427"}
AFTER_PRECOAT = "172055"   # precoat 之後同型的一筆,DV 0

# 客戶 ROR(mTorr/min,參數表)→ 空氣流量。V ≈ 60 L(11/26 由閥表推得 ~64 L,今天 DV300 對閥表 12 sccm 得 58 L)
ROR = {0: 0, 100: 1.3, 200: 6.5, 300: 156, 400: 550, 500: 3200}
V_L = 60.0
def ror_sccm(mt_per_min):
    return mt_per_min / 1000 * V_L / 0.760   # 1 sccm = 0.760 Torr·L/min
DEP_FLOW = 185 + 1400 + 14000 + 240      # step1:SiH4 + A-N2 + B-N2 + N2O(sccm)
N2O = 240

LINES = {"NO 247": 246.33, "NO 237": 235.73, "N2 405.9": 405.10, "N2 662.4": 660.93}
OH_WIN = (306.0, 309.5)
RATIOS = [("NO 247", "N2 405.9"), ("NO 237", "N2 662.4"), ("NO 247", None), ("N2 405.9", None),
          ("N2 662.4", "N2 405.9"), ("OH", "N2 405.9")]


def load(path):
    rows = [l.rstrip("\r\n").split(",") for l in open(path, encoding="utf-8-sig")]
    wl = np.array(rows[0][1:], float)
    return wl, [r[0] for r in rows[1:]], np.array([r[1:] for r in rows[1:]], float)


def feat(wl, s, c, hw=0.8, bw=3.5):
    m = (wl > c - hw) & (wl < c + hw)
    l = (wl > c - bw) & (wl < c - hw)
    r = (wl > c + hw) & (wl < c + bw)
    return s[m].max() - min(s[l].min(), s[r].min())


def lines(wl, s):
    v = {k: feat(wl, s, c) for k, c in LINES.items()}
    v["OH"] = s[(wl >= OH_WIN[0]) & (wl <= OH_WIN[1])].mean()
    return v


def run(key):
    wl, t, X = load(os.path.join(D, f"P_OES1_1202{key}.csv"))
    tot = X.sum(axis=1)
    r = tot / tot.max()
    dark = X[r < 0.05].mean(axis=0)
    a = np.where(r > 0.85)[0]
    b = np.array([i for i in range(a.max() + 2, len(r)) if 0.2 < r[i] < 0.35])
    out = {"time": t[0][:8], "wl": wl, "satA": int((X[a] > 60000).any(axis=0).sum())}
    for ph, idx in (("A", a[1:-1]), ("B", b[1:-1])):
        out[ph] = [lines(wl, X[i] - dark) for i in idx]
        out[ph + "spec"] = (X[idx] - dark).mean(axis=0)
    return out


def ratio(frames, n, d):
    return np.array([f[n] / (f[d] if d else 1.0) for f in frames])


def name(n, d):
    return n if d is None else f"{n} / {d}"


def long_runs():
    """undercoat / idle / precoat 等 5 分鐘級長電漿:開頭、+5 幀、中間、結尾的 NO 247 / N2 405.9。"""
    out = []
    for key, label in [("095124", "早上 09:51(200 ms)"), ("095742", "早上 09:57(200 ms)"),
                       ("155054", "Uncoat 15:50(150 ms)"), ("160023", "idle 16:00(150 ms)"),
                       ("170553", "undercoat 17:05(70 ms)"), ("171339", "precoat 17:13(70 ms)")]:
        wl, t, X = load(os.path.join(D, f"P_OES1_1202{key}.csv"))
        p = np.percentile(X, 99, axis=1)
        dark = X[p < 300].mean(axis=0)
        on = np.where(p > 0.8 * p.max())[0]
        series = []
        for i in on:
            s = X[max(i - 2, on[0]):min(i + 3, on[-1] + 1)].mean(axis=0) - dark
            series.append((i - on[0], feat(wl, s, 246.33), feat(wl, s, 405.10), feat(wl, s, 660.93)))
        out.append((key, label, t, on, np.array(series), int((X[on] > 60000).any(axis=0).sum())))
    return out


def main():
    R = {k: run(k) for k in list(DV) + [AFTER_PRECOAT]}
    base = {}
    for n, d in RATIOS:
        base[(n, d)] = {ph: np.mean([ratio(R[k][ph], n, d).mean() for k in DV if DV[k] == 0]) for ph in "AB"}

    print("== ROR → 空氣流量(V = %.0f L),DEP 總流量 %d sccm" % (V_L, DEP_FLOW))
    for dv, mt in ROR.items():
        q = ror_sccm(mt)
        print(f"  DV {dv:3d}: ROR {mt:6.1f} mTorr/min → {q:6.1f} sccm 空氣,佔進氣 {100 * q / (DEP_FLOW + q):5.2f} %,"
              f"O 原子 / N2O 的 O = {100 * 2 * 0.21 * q / N2O:5.1f} %")

    for ph in "AB":
        print(f"\n== {ph} 段:各筆平均(相對 DV 0 兩筆的平均)")
        print("run     時間      DV  幀  " + "  ".join(f"{name(n, d):>20s}" for n, d in RATIOS))
        for k in list(DV) + [AFTER_PRECOAT]:
            o = R[k]
            dv = DV.get(k, "post")
            cells = []
            for n, d in RATIOS:
                v = ratio(o[ph], n, d)
                cells.append(f"{v.mean():9.4g} {100 * (v.mean() / base[(n, d)][ph] - 1):+5.1f}%")
            tag = "*" if k in MIDSTEP else " "
            print(f"{k}{tag} {o['time']} {str(dv):>4s} {len(o[ph]):2d}  " + "  ".join(f"{c:>20s}" for c in cells))

        print(f"\n   {ph} 段依 DV 分組(筆平均的平均 ± 筆間 SD,相對 DV 0)")
        for dv in sorted(set(DV.values())):
            ks = [k for k in DV if DV[k] == dv]
            cells = []
            for n, d in RATIOS:
                m = np.array([ratio(R[k][ph], n, d).mean() for k in ks]) / base[(n, d)][ph] - 1
                cells.append(f"{100 * m.mean():+5.1f} ± {100 * m.std(ddof=1) if len(m) > 1 else 0:3.1f} %")
            print(f"   DV {dv:3d} ({len(ks)} 筆) " + "  ".join(f"{c:>20s}" for c in cells))

    # 筆間雜訊:DV 0–200 八筆、NO 247 / N2 405.9(A 段),去線性時間趨勢後的殘差
    ks = [k for k in DV if DV[k] <= 200]
    y = np.array([ratio(R[k]["A"], "NO 247", "N2 405.9").mean() for k in ks])
    x = np.arange(len(y))
    res = y - np.polyval(np.polyfit(x, y, 1), x)
    print(f"\nA 段 NO 247 / N2 405.9 筆間殘差 SD(DV 0–200,去線性趨勢):{100 * res.std(ddof=2) / y.mean():.2f} %")
    print("A 段逐幀 CV(各筆中位數):NO 247 / N2 405.9 %.1f %%" %
          (100 * np.median([ratio(R[k]["A"], "NO 247", "N2 405.9").std() / ratio(R[k]["A"], "NO 247", "N2 405.9").mean() for k in DV])))
    print("A 段飽和像素:", sorted({R[k]["satA"] for k in DV}))

    # 全譜掃描:DV 400 三筆 vs DV 0 兩筆,以 N2 405.9 歸一,找 > 100 counts 且未飽和的像素裡變最多的
    wl = R["161022"]["wl"]
    for ph in "AB":
        s0 = np.mean([R[k][ph + "spec"] for k in DV if DV[k] == 0], axis=0)
        s4 = np.mean([R[k][ph + "spec"] for k in DV if DV[k] == 400], axis=0)
        rat = (s4 / feat(wl, s4, 405.10)) / (np.maximum(s0, 30) / feat(wl, s0, 405.10))
        m = (s0 > 100) & (s0 < 60000)
        hi, lo = np.argmax(np.where(m, rat, 0)), np.argmin(np.where(m, rat, 9))
        print(f"{ph} 段全譜 DV400/DV0(對 N2 405.9):最大 {wl[hi]:.1f} nm ×{rat[hi]:.3f},最小 {wl[lo]:.1f} nm ×{rat[lo]:.3f}")

    print("\n== 長電漿 NO 247 / N2 405.9(開頭 → +5 幀 → 中間 → 結尾)")
    L = long_runs()
    for key, label, t, on, s, sat in L:
        idx = [1, 5, len(s) // 2, len(s) - 2]
        print(f"  {label:24s} {len(on):3d} 幀 飽和 {sat:2d} px  " +
              "  ".join(f"{s[i, 1] / s[i, 2]:.3f}" for i in idx) +
              f"   NO 247 {s[1, 1]:.0f} → {s[-2, 1]:.0f}({100 * (s[-2, 1] / s[1, 1] - 1):+.0f} %)")

    plot(R, base, L)


def plot(R, base, L):
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    plt.rcParams["font.sans-serif"] = ["Microsoft JhengHei", "DejaVu Sans"]
    plt.rcParams["axes.unicode_minus"] = False
    colors = {0: "#7f7f7f", 100: "#1f77b4", 200: "#2ca02c", 300: "#ff7f0e", 400: "#d62728"}

    # 圖 4:DEP 每筆的 A / B 段比值,依 DV 上色
    keys = list(DV)
    fig, axs = plt.subplots(2, 3, figsize=(14, 7.5), sharex=True)
    for col, (n, d) in enumerate([("NO 247", "N2 405.9"), ("NO 247", None), ("OH", "N2 405.9")]):
        for row, ph in enumerate("AB"):
            ax = axs[row, col]
            for i, k in enumerate(keys):
                v = ratio(R[k][ph], n, d)
                y = 100 * (v / base[(n, d)][ph] - 1)
                ax.errorbar(i, y.mean(), yerr=y.std() / np.sqrt(len(y)), fmt="s" if k in MIDSTEP else "o",
                            color=colors[DV[k]], ms=6, capsize=2)
            ax.axhline(0, color="k", lw=0.6)
            ax.grid(alpha=0.3)
            ax.set_title(f"{ph} 段  {name(n, d)}", fontsize=10)
            if col == 0:
                ax.set_ylabel("相對 DV 0 (%)")
    for ax in axs[1]:
        ax.set_xticks(range(len(keys)))
        ax.set_xticklabels([f"{R[k]['time'][:5]}\nDV{DV[k]}" for k in keys], fontsize=7, rotation=90)
    for dv, c in colors.items():
        axs[0, 0].plot([], [], "o", color=c, label=f"DV {dv}({ror_sccm(ROR[dv]):.1f} sccm)")
    axs[0, 0].plot([], [], "s", color="k", label="中途開閥")
    axs[0, 0].legend(fontsize=7, loc="upper left")
    fig.suptitle("圖 4  12/02 下午 DEP 測試:每筆 A / B 段的比值(誤差棒 = 筆內逐幀 SE)")
    fig.tight_layout()
    fig.savefig(os.path.join(OUT, "production-20261202-dep-dv.png"), dpi=110)
    plt.close(fig)

    # 圖 5:長電漿的 NO 247 / N2 405.9 走勢,早上兩筆對下午同型
    fig, axs = plt.subplots(1, 2, figsize=(13, 4.8), sharey=True)
    style = {"095124": ("#1f77b4", "-"), "155054": ("#1f77b4", "--"), "170553": ("#1f77b4", ":"),
             "095742": ("#d62728", "-"), "160023": ("#d62728", "--"), "171339": ("#d62728", ":")}
    for key, label, t, on, s, sat in L:
        ax = axs[0] if key in ("095124", "155054", "170553") else axs[1]
        frame_s = {"095124": 1.1, "095742": 1.1, "155054": 0.85, "160023": 0.85}.get(key, 0.455)
        c, ls = style[key]
        ax.plot(s[:, 0] * frame_s, s[:, 1] / s[:, 2], color=c, ls=ls, lw=1.3, label=label)
    axs[0].set_title("undercoat 型(N2O 20 000 sccm)")
    axs[1].set_title("idle / precoat 型(N2 為主)")
    for ax in axs:
        ax.set_xlabel("亮起後秒數")
        ax.grid(alpha=0.3)
        ax.legend(fontsize=8)
    axs[0].set_ylabel("NO 247 / N2 405.9")
    fig.suptitle("圖 5  5 分鐘級長電漿:早上 09:51 / 09:57 和下午同型錄檔的 NO 247 / N2 405.9")
    fig.tight_layout()
    fig.savefig(os.path.join(OUT, "production-20261202-long-compare.png"), dpi=110)
    plt.close(fig)


if __name__ == "__main__":
    main()
