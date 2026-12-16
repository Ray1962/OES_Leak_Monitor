"""N₂ 版測漏製程的事前證據:用既有錄檔看純 N₂ 電漿裡 NO 247 / N₂ 297 的底(docs/leak-check-recipe-n2-zh-TW.md §1.3)。

需要 numpy / matplotlib,用 Windows 的 Python 跑:
    py -3.13 tools\\analysis\\leak-check\\n2_existing_data.py [C:\\DualOES\\202612] [圖輸出資料夾]

1. 四筆錄檔(12/02 idle 純 N₂、12/11 DEP ROR 0 / 550、12/02 undercoat)在亮段(總亮度 > 0.85 × 最大、去頭尾各一幀)
   的 NO 247 / N₂ 297 與 OH 窗 / N₂ 297,抽法和 leak_check_fit.py --gas n2 相同。
2. 圖 1:以 N₂ 297 歸一後的 215–275 nm(NO γ)與 280–320 nm(OH 窗)譜形。
3. 圖 2:12/02 16:00 idle 純 N₂ 電漿套長版模型(--flow 5000 --pressure 2 --t-stab 0)的 NO 247 / N₂ 297。
"""
import os, sys
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import leak_check_fit as L                                     # noqa: E402

ARG = sys.argv[1:] + [None] * 2
D = ARG[0] or r"C:\DualOES\202612"
OUT = ARG[1] or os.path.join(HERE, "..", "..", "..", "docs", "images")
RUNS = [("02/P_OES1_1202160023.csv", "12/02 16:00 idle(純 N₂ 5 slm)"),
        ("11/P_OES1_1211155358.csv", "12/11 DEP ROR 0(N₂O 240 sccm)"),
        ("11/P_OES1_1211164523.csv", "12/11 DEP ROR 550"),
        ("02/P_OES1_1202095124.csv", "12/02 09:51 undercoat(N₂O 20 slm)")]


def bright(path):
    wl, t, X = L.load(path)
    tot = X.sum(1)
    idx = np.where(tot > 0.85 * tot.max())[0][1:-1]
    s = X[idx].mean(0)
    return wl, s, L.extract(wl, s)


def _t(x):
    """JhengHei 沒有下標 ₂ 與 ≈,圖上的字改成 N2、~。"""
    return x.replace("₂", "2").replace("≈", "~")


def main():
    L.utf8_console()
    L.use_gas("n2")
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    plt.rcParams["font.sans-serif"] = ["Microsoft JhengHei", "Noto Sans CJK TC", "DejaVu Sans"]
    plt.rcParams["axes.unicode_minus"] = False

    print(f"{'錄檔':34s} {'NO 247/N2 297':>14s} {'OH 窗/N2 297':>13s} {'N2 297':>8s}")
    fig, ax = plt.subplots(1, 2, figsize=(13, 4.6), gridspec_kw={"width_ratios": [1.6, 1]})
    for f, lab in RUNS:
        wl, s, v = bright(os.path.join(D, f))
        print(f"{lab:34s} {v['NO 247'] / v['N2 297']:14.3f} {v['OH 309'] / v['N2 297']:13.3f} {v['N2 297']:8.0f}")
        if "550" in lab:
            continue
        y = s / v["N2 297"]
        for a, (lo, hi) in zip(ax, ((215, 275), (285, 320))):
            m = (wl > lo) & (wl < hi)
            a.plot(wl[m], y[m] - np.percentile(y[m], 5), label=_t(lab))
    for x in (225.9, 235.7, 246.3, 258.2):
        ax[0].axvline(x, color="#7f7f7f", lw=0.6, ls=":")
    ax[0].set_title("NO γ(0,v″)帶頭,讀值 225.9 / 235.7 / 246.3 / 258.2 nm", fontsize=10)
    ax[1].axvspan(*L.OH_BAND, color="#f2c14e", alpha=0.25, label="OH 窗")
    ax[1].set_title(_t("OH 窗只有 N₂ 2+ 315 的翼;idle 在 150 ms 時 315 已飽和(平頂)"), fontsize=10)
    for a in ax:
        a.set_xlabel("光譜儀讀值(nm)")
        a.grid(alpha=0.3)
        a.legend(fontsize=8)
    ax[0].set_ylabel(_t("÷ N₂ 297(扣 5 百分位)"))
    fig.suptitle(_t("圖 1  以 N₂ 297 歸一的譜形:純 N₂ idle 的 NO γ 和 DEP 幾乎一樣強"))
    fig.tight_layout()
    p1 = os.path.join(OUT, "leak-check-n2-uv-shape.png")
    fig.savefig(p1, dpi=120)

    class A:                                                   # 長版擬合的製程參數(idle:5 slm、2 Torr、RF 前沒有穩壓段)
        t_stab, pressure, volume, flow, tau_res = 0.0, 2.0, 60.0, 5000.0, None
    S = L.series(os.path.join(D, RUNS[0][0]), point_s=4.0, skip=2.0)
    fits = L.fit_all(S, A)
    f = fits["NO 247"]
    tail = S["NO 247"][S["t"] > 20]
    print(f"\nidle 長版擬合 NO 247 / N2 297:τ = {f['tau']:.1f} s、a = {f['a']:.3f}、c = {f['c']:.3f} ± {f['sigma_c']:.4f}、r1 {f['r1']:.2f};"
          f"20 s 之後 {tail[0]:.3f} → {tail[-1]:.3f}({100 * (tail[-1] / tail[0] - 1):+.1f} %)")
    fig, ax = plt.subplots(1, 2, figsize=(13, 4.2))
    tt = np.linspace(0, S["t"].max(), 300)
    g = L.leak_shape(tt, A.t_stab, L.tau_res_of(A))
    ax[0].plot(S["t"], S["NO 247"], "o", ms=3, color="#4a6fa5", label="實測")
    ax[0].plot(tt, f["a"] * np.exp(-tt / f["tau"]) + f["c"] * g, color="#c0392b", label=f"擬合 τ = {f['tau']:.0f} s")
    ax[0].set_ylim(0, 0.27)
    ax[0].set_title(_t(f"NO 247 / N₂ 297:前 10 s 小突波,之後在 c ≈ {f['c']:.2f} 附近慢慢往下"), fontsize=10)
    ax[1].plot(S["t"], S["ref"] / S["ref"][1], "s", ms=3, color="#7f7f7f", label=_t("N₂ 297(相對第 2 點)"))
    ax[1].plot(S["t"], S["O 777"] / S["O 777"][1], "^", ms=3, color="#2e8b57", label=_t("O 777 / N₂ 297(相對第 2 點)"))
    ax[1].set_title(_t("分母 N₂ 297 自己在掉,O 777 / N₂ 297 的「爬升」來自分母"), fontsize=10)
    for a in ax:
        a.set_xlabel("RF on 之後(s)")
        a.grid(alpha=0.3)
        a.legend(fontsize=8)
    fig.suptitle(_t("圖 2  12/02 16:00 idle 純 N₂ 電漿(A-N₂ 5 000 sccm,約 4 分鐘)"))
    fig.tight_layout()
    p2 = os.path.join(OUT, "leak-check-n2-idle-fit.png")
    fig.savefig(p2, dpi=120)
    print(f"\n圖:{os.path.abspath(p1)}\n    {os.path.abspath(p2)}")


if __name__ == "__main__":
    main()
