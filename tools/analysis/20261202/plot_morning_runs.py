"""12/02 早上 56 筆 DEP 短電漿,照圖 4(下午 DV 測試)的格式畫逐筆 A / B 段比值
(docs/production-20261202-n2-plasma-zh-TW.md 圖 6)。

需要 numpy / matplotlib —— 用 Windows 的 Python 跑:
    py -3.13 -X utf8 tools\\analysis\\20261202\\plot_morning_runs.py [錄檔資料夾] [圖輸出資料夾]
預設 C:\\DualOES\\202612\\02 與 docs\\images。

讀檔、分段、抽線全部借用同資料夾的 n2_runs.py(A 段 = 總亮度 > 0.85 × 最大,B 段 = 之後 0.28–0.45,
各去頭尾一幀),所以每筆的平均和報告 §3 的表一致。早上全部是 DV 0(沒有加漏),
以 07:58–08:56 那 50 筆的平均為 0 %;誤差棒是筆內逐幀的 SE,和圖 4 一樣。
"""
import contextlib, io, os, runpy, sys
import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt

D = sys.argv[1] if len(sys.argv) > 1 else r"C:\DualOES\202612\02"
OUT = sys.argv[2] if len(sys.argv) > 2 else os.path.join(os.path.dirname(__file__), "..", "..", "..", "docs", "images")
plt.rcParams["font.sans-serif"] = ["Microsoft JhengHei", "DejaVu Sans"]
plt.rcParams["axes.unicode_minus"] = False

argv, sys.argv = sys.argv, [os.path.join(os.path.dirname(__file__), "n2_runs.py"), D]
with contextlib.redirect_stdout(io.StringIO()):
    g = runpy.run_path(sys.argv[0], run_name="lib")
sys.argv = argv
load, phases, lines = g["load"], g["phases"], g["lines"]

PANELS = [("NO 247", "N2 405.9"), ("NO 247", None), ("OH", "N2 405.9")]


def runs():
    out = []
    for f in sorted(os.listdir(D)):
        if not (f.startswith("P_OES1_1202") and f.endswith(".csv")) or "summary" in f:
            continue
        name = f[7:17]
        if name >= "1202120000":
            continue
        wl, t, X = load(os.path.join(D, f))
        if len(t) > 40:
            continue
        r, off, a, b = phases(X)
        dark = X[off].mean(axis=0)
        o = {"name": name, "time": t[0][:5]}
        for ph, idx in (("A", a[1:-1]), ("B", b[1:-1] if len(b) > 2 else b)):
            o[ph] = [lines(wl, X[i] - dark) for i in idx]
        out.append(o)
    return out


def ratio(frames, n, d):
    return np.array([f[n] / (f[d] if d else 1.0) for f in frames])


def main():
    R = runs()
    early = [o for o in R if o["name"] < "1202090000"]
    late = [o for o in R if o["name"] > "1202100000"]
    base = {(n, d, ph): np.mean([ratio(o[ph], n, d).mean() for o in early]) for n, d in PANELS for ph in "AB"}
    print(f"早上短電漿 {len(R)} 筆(07:58–08:56 {len(early)} 筆,10:03 以後 {len(late)} 筆)")

    # x 軸:早段 0…49,中間空 4 格標 08:56–10:03,後段每筆隔 2 格(只有 6 筆,標籤才排得開)
    xs = list(range(len(early))) + [len(early) + 5 + 2 * i for i in range(len(late))]
    fig, axs = plt.subplots(2, 3, figsize=(14, 7.5), sharex=True)
    for col, (n, d) in enumerate(PANELS):
        for row, ph in enumerate("AB"):
            ax = axs[row, col]
            for x, o in zip(xs, early + late):
                v = ratio(o[ph], n, d)
                y = 100 * (v / base[(n, d, ph)] - 1)
                c = "#7f7f7f" if o in early else "#d62728"
                ax.errorbar(x, y.mean(), yerr=y.std() / np.sqrt(len(y)), fmt="o", color=c, ms=4, capsize=1.5, lw=0.8)
            ax.axhline(0, color="k", lw=0.6)
            ax.axvspan(len(early) + 0.5, len(early) + 3.5, color="#d89b1a", alpha=0.15)
            ax.grid(alpha=0.3)
            ax.set_title(f"{ph} 段  {n if d is None else n + ' / ' + d}", fontsize=10)
            if col == 0:
                ax.set_ylabel("相對 07:58–08:56 平均 (%)")
            m = np.array([ratio(o[ph], n, d).mean() for o in late]).mean() / base[(n, d, ph)] - 1
            print(f"  {ph} 段 {n if d is None else n + ' / ' + d:18s} 10:03 以後 {100 * m:+6.1f} %")
    ticks = [i for i in range(0, len(early), 5)] + xs[len(early):]
    labels = [early[i]["time"] for i in range(0, len(early), 5)] + [o["time"] for o in late]
    for ax in axs[1]:
        ax.set_xticks(ticks)
        ax.set_xticklabels(labels, fontsize=7, rotation=90)
    for ax in axs.flat:
        lo, hi = ax.get_ylim()
        ax.text(len(early) + 2, (lo + hi) / 2, "08:56–10:03  clean → undercoat → precoat", fontsize=7,
                rotation=90, ha="center", va="center", color="#8a6100")
    axs[0, 0].plot([], [], "o", color="#7f7f7f", label=f"07:58–08:56({len(early)} 筆)")
    axs[0, 0].plot([], [], "o", color="#d62728", label=f"10:03–10:09({len(late)} 筆)")
    axs[0, 0].legend(fontsize=7, loc="lower left")
    fig.suptitle("圖 6  12/02 早上 DEP(全部 DV 0,200 ms):每筆 A / B 段的比值(誤差棒 = 筆內逐幀 SE)")
    fig.tight_layout()
    fig.savefig(os.path.join(OUT, "production-20261202-morning-runs.png"), dpi=110)
    plt.close(fig)


if __name__ == "__main__":
    main()
