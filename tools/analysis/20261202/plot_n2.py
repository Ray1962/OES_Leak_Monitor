"""12/02 N2 電漿的圖(docs/production-20261202-n2-plasma-zh-TW.md 圖 1–3)。

需要 numpy / matplotlib —— 用 Windows 的 Python 跑:
    py -3.13 -X utf8 tools\\analysis\\20261202\\plot_n2.py [錄檔資料夾] [輸出資料夾]
預設 C:\\DualOES\\202612\\02 與 docs\\images。讀檔與抽線全部借用同資料夾的 n2_runs.py。
"""
import contextlib, io, os, runpy, sys
from datetime import datetime
import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import matplotlib.dates as mdates

D = sys.argv[1] if len(sys.argv) > 1 else r"C:\DualOES\202612\02"
OUT = sys.argv[2] if len(sys.argv) > 2 else os.path.join(os.path.dirname(__file__), "..", "..", "..", "docs", "images")
plt.rcParams["font.sans-serif"] = ["Microsoft JhengHei", "DejaVu Sans"]
plt.rcParams["axes.unicode_minus"] = False

argv, sys.argv = sys.argv, [os.path.join(os.path.dirname(__file__), "n2_runs.py"), D]
with contextlib.redirect_stdout(io.StringIO()):
    g = runpy.run_path(sys.argv[0], run_name="lib")
sys.argv = argv
load, phases, lines, ratio = g["load"], g["phases"], g["lines"], g["ratio"]

# ---------- 圖 1:範例錄檔 A / B 段平均譜 ----------
wl, t, X = load(os.path.join(D, g["EXAMPLE"]))
r, off, a, b = phases(X)
dark = X[off].mean(axis=0)
A = X[a[1:-1]].mean(axis=0) - dark
B = X[b[1:-1]].mean(axis=0) - dark
fig, axs = plt.subplots(2, 1, figsize=(13, 8.5))
for ax, (lo, hi) in zip(axs, [(215, 480), (560, 850)]):
    m = (wl >= lo) & (wl <= hi)
    ax.semilogy(wl[m], np.clip(A[m], 5, None), lw=0.9, color="#1f77b4", label=f"A 段(第 {a[1]}–{a[-2]} 幀)")
    ax.semilogy(wl[m], np.clip(B[m], 5, None), lw=0.9, color="#ff7f0e", label=f"B 段(第 {b[1]}–{b[-2]} 幀)")
    ax.axhline(60000, color="r", lw=0.6, ls=":")
    ax.set_xlim(lo, hi); ax.set_ylim(20, 1.2e5); ax.grid(alpha=0.3, which="both")
    ax.set_ylabel("counts(扣暗場)")
axs[0].text(217, 65000, "飽和 ~ 64 800", color="r", fontsize=8, va="bottom")
for x, s in [(225.9, "NO γ\n(0,0)"), (235.7, "(0,1)"), (246.3, "(0,2)"), (258.2, "(0,3)"), (270.1, "(0,4)")]:
    axs[0].annotate(s, (x, 300), ha="center", fontsize=8, color="#2ca02c")
axs[0].annotate("N2 第二正帶(296–470)", (380, 90000), ha="center", fontsize=9)
axs[0].annotate("OH 窗\n306–309.5", (307.7, 120), ha="center", fontsize=8, color="#9467bd")
axs[0].axvspan(306, 309.5, color="#9467bd", alpha=0.12)
axs[1].annotate("N2 第一正帶", (600, 9000), ha="center", fontsize=9)
axs[1].annotate("N2 第一正帶", (740, 20000), ha="center", fontsize=9)
for x, s in [(586.8, "He 587.6"), (655.0, "Hα 656.3"), (749.6, "Ar 750.4"), (776.0, "O 777.4"), (810.2, "Ar 811.5"), (843.4, "O 844.6")]:
    axs[1].axvline(x, color="grey", ls="--", lw=0.7)
    axs[1].text(x, 30, s + "\n(沒有)", rotation=90, fontsize=7, color="grey", ha="right", va="bottom")
axs[0].legend(loc="lower right"); axs[1].set_xlabel("光譜儀讀值 (nm,未做波長修正)")
fig.suptitle("圖 1  P_OES1_1202075837:A / B 段平均譜(log)")
fig.tight_layout(); fig.savefig(os.path.join(OUT, "production-20261202-spectra.png"), dpi=110); plt.close(fig)

# ---------- 圖 2:逐筆 A 段比值 ----------
R = g["short_runs"]()
early = [o for o in R if o["name"] < "1202090000"]
def ts(o): return datetime.strptime("2026-12-02 " + o["time"][:8], "%Y-%m-%d %H:%M:%S")
SERIES = [("NO 237", "N2 662.4", "NO 237 / N2 662.4", "#d62728"),
          ("NO 247", "N2 405.9", "NO 247 / N2 405.9", "#ff7f0e"),
          ("OH", "N2 405.9", "OH 窗 / N2 405.9", "#9467bd"),
          ("N2 662.4", "N2 405.9", "N2 662.4 / N2 405.9(對照)", "#7f7f7f")]
fig, axs = plt.subplots(1, 2, figsize=(13, 5), sharey=True, gridspec_kw={"width_ratios": [5, 1.2]})
for num, den, lab, c in SERIES:
    ref = np.mean([ratio(o["A"], num, den) for o in early])
    for ax in axs:
        ax.plot([ts(o) for o in R], [(ratio(o["A"], num, den) / ref - 1) * 100 for o in R], "o-", ms=3, lw=0.8, color=c, label=lab)
axs[0].set_xlim(datetime(2026, 12, 2, 7, 56), datetime(2026, 12, 2, 9, 0))
axs[1].set_xlim(datetime(2026, 12, 2, 10, 1), datetime(2026, 12, 2, 10, 12))
for ax in axs:
    ax.xaxis.set_major_formatter(mdates.DateFormatter("%H:%M")); ax.grid(alpha=0.3); ax.axhline(0, color="k", lw=0.6)
axs[1].xaxis.set_major_locator(mdates.MinuteLocator(byminute=[3, 6, 9]))
axs[0].set_ylabel("相對 07:58–08:56 平均 (%)"); axs[0].legend(loc="upper left", fontsize=9)
axs[0].set_title("07:58–08:56(50 筆)"); axs[1].set_title("10:03 以後(6 筆)")
fig.suptitle("圖 2  每筆短電漿 A 段(去頭尾各一幀)的比值;中間 08:56–10:03 沒有短電漿(09:51、09:57 兩筆長電漿見圖 3)")
fig.tight_layout(); fig.savefig(os.path.join(OUT, "production-20261202-run-trend.png"), dpi=110); plt.close(fig)

# ---------- 圖 3:兩筆長電漿 ----------
fig, axs = plt.subplots(1, 2, figsize=(13, 5), sharey=True)
for ax, name in zip(axs, ("P_OES1_1202095124.csv", "P_OES1_1202095742.csv")):
    tt, tot, on, V = g["long_run"](name)
    s = on[1:-1]
    sec = [(datetime.strptime(tt[i][:8], "%H:%M:%S") - datetime.strptime(tt[s[0]][:8], "%H:%M:%S")).total_seconds() for i in s]
    for k, c in [("NO 247", "#d62728"), ("OH", "#9467bd"), ("N2 297.7", "#2ca02c"), ("N2 405.9", "#1f77b4"), ("N2 662.4", "#7f7f7f")]:
        x = np.array([V[i][k] for i in s])
        ax.plot(sec, x / x[:5].mean(), lw=1, color=c, label=k.replace("N2", "N2") + ("(窗)" if k == "OH" else ""))
    ax.set_title(f"{tt[0][:8]} 起({name[7:17]})"); ax.grid(alpha=0.3); ax.set_xlabel("亮起後秒數")
axs[0].set_ylabel("相對開頭 5 幀"); axs[0].legend(fontsize=9)
fig.suptitle("圖 3  兩筆約 5 分鐘的長電漿:左邊條件近 B 段、右邊近 A 段")
fig.tight_layout(); fig.savefig(os.path.join(OUT, "production-20261202-long-runs.png"), dpi=110); plt.close(fig)
print("ok")
