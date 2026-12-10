"""11/28 O₂ 痕跡的圖(docs/production-20261128-o2-traces-zh-TW.md 圖 1–3)。

需要 numpy / matplotlib —— 用 Windows 的 Python 跑:
    py -3.13 tools\\analysis\\20261128\\plot_o2.py [錄檔資料夾] [輸出資料夾]
預設 C:\\DualOES\\202611\\28 與 docs\\images。計算(讀檔、N₂ 模板、各線抽法)全部借用同資料夾的 o2_traces.py。
"""
import contextlib, io, os, runpy, sys
import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt

D = sys.argv[1] if len(sys.argv) > 1 else r"C:\DualOES\202611\28"
OUT = sys.argv[2] if len(sys.argv) > 2 else os.path.join(os.path.dirname(__file__), "..", "..", "..", "docs", "images")
plt.rcParams["font.sans-serif"] = ["Microsoft JhengHei", "DejaVu Sans"]
plt.rcParams["axes.unicode_minus"] = False

argv, sys.argv = sys.argv, [os.path.join(os.path.dirname(__file__), "o2_traces.py"), D]
with contextlib.redirect_stdout(io.StringIO()):
    g = runpy.run_path(sys.argv[0], run_name="lib")
sys.argv = argv
steps, wl, T, line = g["steps"], np.array(g["wl"]), np.array(g["T"]), g["line"]

GROUPS = [("DV 0(位置 25)", lambda s: s["dv"] == "DV=0" and s["name"] == "1128162312", "#7f7f7f"),
          ("DV 100–400", lambda s: s["dv"] in ("DV=100", "DV=200", "DV=300", "DV=400"), "#4292c6"),
          ("DV 500", lambda s: s["dv"] == "DV=500", "#d62728")]
spec = {n: np.vstack([np.array(s["X"])[s["plat"]] for s in steps if f(s)]).mean(axis=0) for n, f, _ in GROUPS}
nst = {n: sum(1 for s in steps if f(s)) for n, f, _ in GROUPS}
# DV 500 平均譜裡的 N₂:用 OH 抽法同一個 k_N₂(315 帶頭)
k500 = line(list(spec["DV 500"]), *g["LINES"]["OH 309"])[1]
kmid = line(list(spec["DV 100–400"]), *g["LINES"]["OH 309"])[1]

# 圖 1:八個窗的平均穩態譜
PANELS = [(300, 318, "OH A–X (0,0) 306–310", [306.4, 308.9]),
          (402, 411, "OII 407.2 / 407.6", [407.22, 407.59]),
          (445, 456, "CO Ångström 451.1 / Ar I 451.07", [451.09]),
          (478, 488, "CO Ångström 483.5", [483.5]),
          (652, 672, "CO Ångström 662.0 / N2 1+", [662.03]),
          (771, 782, "O I 777.4", [777.4]),
          (840, 849, "O I 844.6", [844.6]),
          (230, 262, "NO γ 237 / 247 / 259", [236.3, 247.1, 258.8])]
fig, axs = plt.subplots(2, 4, figsize=(17, 7.6))
for ax, (lo, hi, title, marks) in zip(axs.flat, PANELS):
    m = (wl >= lo) & (wl <= hi)
    for n, _, c in GROUPS:
        ax.plot(wl[m], spec[n][m], color=c, lw=1.6 if n == "DV 500" else 1.1, label=f"{n}({nst[n]} 步)")
    base = spec["DV 100–400"][m]
    ax.plot(wl[m], base + (k500 - kmid) * T[m], color="#2ca02c", ls="--", lw=1.1,
            label="DV 100–400 + N2 模板 ×Δk(只有 N2 時 DV 500 該長這樣)")
    for w in marks:
        ax.axvline(w, color="k", ls=":", lw=0.8)
    ax.set_title(title, fontsize=10); ax.grid(alpha=0.3); ax.tick_params(labelsize=8)
axs[1, 1].set_ylim(0, 400); axs[1, 2].set_ylim(0, 400)   # 777 / 844 旁邊是 Ar 772 / 842 強線,放大看底部
h, l = axs[0, 0].get_legend_handles_labels()
fig.legend(h, l, loc="upper center", ncol=4, fontsize=9, bbox_to_anchor=(0.5, 0.955))
for ax in axs[:, 0]:
    ax.set_ylabel("counts(平台幀平均)")
for ax in axs[1]:
    ax.set_xlabel("波長讀數 (nm,未校正)")
fig.suptitle("圖 1  11/28 各 O 系線的平均穩態譜。點線 = 文獻波長;UV 讀數約 -0.8 nm、400–450 約 +0.3 nm。"
             "只有 OH 306–310 在 DV 500 高出綠虛線(N2 能解釋的部分)", fontsize=11)
fig.tight_layout(rect=(0, 0, 1, 0.93)); fig.savefig(os.path.join(OUT, "production-20261128-o2-lines.png"), dpi=105); plt.close(fig)


# 圖 2:扣掉 N₂ 模板後 300–318 nm 剩下的
def resid(sel):
    R = []
    for s in steps:
        if not sel(s):
            continue
        for i in s["plat"]:
            x = np.array(s["X"][i])
            k = line(list(x), *g["LINES"]["OH 309"])[1]
            r = x - k * T
            R.append(r - r[(wl >= 302.5) & (wl <= 304.6)].mean())
    return np.vstack(R).mean(axis=0)


r500 = resid(lambda s: s["dv"] == "DV=500")
r2 = resid(lambda s: s["dv"] in ("DV=200", "DV=300") and s["name"] >= "1128160000")
m = (wl >= 300) & (wl <= 318)
fig, ax = plt.subplots(figsize=(10, 4.6))
ax.plot(wl[m], r500[m], color="#d62728", lw=1.6, label="DV 500(位置 12、13、23、24)扣 N2 後")
ax.plot(wl[m], r2[m], color="#4292c6", lw=1.2, label="DV 200–300 第二輪(位置 17–20)扣 N2 後")
ax.plot(wl[m], (r500 - r2)[m], color="k", lw=1.0, ls="--", label="兩者相減")
ax.plot(wl[m], k500 * T[m], color="#2ca02c", lw=1.0, ls=":", label=f"被扣掉的 N2 2+(DV 500,k = {k500:.3f})")
for w, t in ((305.6, "OH R 頭 306.4\n(讀數 ~305.6)"), (308.2, "OH Q 309.0\n(讀數 ~308.2)")):
    ax.axvline(w, color="k", ls=":", lw=0.8); ax.text(w, ax.get_ylim()[1] * 0.92, t, fontsize=8, ha="center")
ax.axhline(0, color="k", lw=0.5)
ax.set_xlabel("波長讀數 (nm,未校正;此段約 -0.8 nm)"); ax.set_ylabel("counts")
ax.set_title("圖 2  扣掉 N2 第二正帶後,DV 500 在 305.5–311 nm 多出一個帶 —— 形狀像 OH A–X (0,0)")
ax.legend(fontsize=8); ax.grid(alpha=0.3)
fig.tight_layout(); fig.savefig(os.path.join(OUT, "production-20261128-o2-oh-residual.png"), dpi=110); plt.close(fig)

# 圖 3:逐步平台 + 位置 14 逐幀
fig, (a1, a2) = plt.subplots(1, 2, figsize=(15, 4.8), gridspec_kw=dict(width_ratios=[1.5, 1]))
x = np.arange(len(steps))
oh = np.array([np.mean(s["P"]["OH 309"]) for s in steps])
n3 = np.array([np.mean(s["P"]["n357"]) for s in steps])
col = ["#d62728" if s["dv"].startswith("DV=500") else "#4292c6" for s in steps]
a1.bar(x - 0.2, oh, 0.4, color=col, label="OH 309(扣 N2,counts·nm)")
a1b = a1.twinx()
a1b.plot(x + 0.2, n3, "o", color="k", ms=4, label="N2 357 Integral(右軸)")
a1.set_xticks(x)
a1.set_xticklabels([s["dv"].replace("DV=", "") if s["dv"] != "(pre)" else "pre" for s in steps], fontsize=8)
a1.set_xlabel("step(依時間;數字 = DV,* = 中途開閥)"); a1.set_ylabel("OH 309 平台(柱,紅 = DV 500)")
a1b.set_ylabel("N2 357 平台(點)"); a1b.set_ylim(0, 2000)
a1.set_title("OH:precoat 後記憶效應一路衰減,DV 500 五步都跳 ×2.7–5.5", fontsize=10)
s = steps[14]
t = np.array([s["tod"][i] - s["t0"] for i in s["on"]])
o = np.array([s["F"][i]["OH 309"] for i in s["on"]]); n = np.array([s["F"][i]["n357"] for i in s["on"]])
k = (t >= 3) & (t <= 40)
a2.plot(t[k], o[k], "o-", color="#d62728", ms=3, label="OH 309(扣 N2)")
a2b = a2.twinx()
a2b.plot(t[k], n[k], "s-", color="k", ms=3, label="N2 357 Integral(右軸)")
a2.axvspan(13.5, 16.5, color="#ffd54f", alpha=0.4)
a2.text(15, a2.get_ylim()[0] + 10, "開閥", ha="center", fontsize=9)
a2.set_xlabel("電漿亮起後 (s)"); a2.set_ylabel("OH 309"); a2b.set_ylabel("N2 357")
a2.set_title("位置 14(DV 500 中途開閥):OH 與 N2 同一幀起跳", fontsize=10)
fig.suptitle("圖 3  11/28 OH 309 的劑量反應與時間同步", fontsize=11)
fig.tight_layout(); fig.savefig(os.path.join(OUT, "production-20261128-o2-oh-trend.png"), dpi=105)
print("ok")
