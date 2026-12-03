"""12/02 下午 DEP 的 DV 0 → 400 測試裡找漏進來的 O 的痕跡,照 11/28 的做法
(docs/production-20261128-o2-traces-zh-TW.md;本次結果在 docs/production-20261202-n2-plasma-zh-TW.md §8.6、圖 7)。

需要 numpy / matplotlib —— 用 Windows 的 Python 跑:
    py -3.13 -X utf8 tools\\analysis\\20261202\\o2_traces.py [錄檔資料夾] [圖輸出資料夾]

和 11/28 的差別:11/28 的 recipe 是 C₂H₂ / He / Ar,N₂ 只在漏氣與每步頭尾出現,所以拿頭幀的 N₂ 突波當「純 N₂ 模板」。
DEP 本身就是 N₂ 電漿(N₂ 15 400 sccm),而且進氣有 N₂O,所以這裡的模板是**兩筆 DV 0 的平均譜**:
它已經包含 N₂ 帶與 N₂O 造成的 NO / OH 背景。每一筆、每一段(A / B)在每個 O 系線窗附近,
用旁邊的 N₂ 窗定比例 k(最小平方:run ≈ k × 模板),扣掉 k × 模板以後剩下的面積,
除以模板在同一窗的面積 → 「比 N₂ 多出來的百分比」。沒有漏氣、電漿條件也沒變時應該是 0。
DV 依時間單調往上加,所以這個數字也帶著時間漂移;用 DV 0–200 八筆的筆間 SD 當 σ。

讀檔、分段、抽線借用同資料夾的 dep_dv.py(A 段 = 總亮度 > 0.85 × 最大,B 段 = 之後 0.2–0.35,各去頭尾一幀)。
波長都是光譜儀讀值(未校正):UV 約 −0.8 nm、紅光約 −1.4 nm(§1.3)。
"""
import contextlib, io, os, runpy, sys
import numpy as np

D = sys.argv[1] if len(sys.argv) > 1 else r"C:\DualOES\202612\02"
OUT = sys.argv[2] if len(sys.argv) > 2 else os.path.join(os.path.dirname(__file__), "..", "..", "..", "docs", "images")

argv, sys.argv = sys.argv, [os.path.join(os.path.dirname(__file__), "dep_dv.py"), D, OUT]
with contextlib.redirect_stdout(io.StringIO()):
    g = runpy.run_path(sys.argv[0], run_name="lib")
sys.argv = argv
DV, MIDSTEP, run = g["DV"], g["MIDSTEP"], g["run"]

# 名稱: (O 窗, N₂ 參考窗(定 k), 真值說明)。窗都是讀值 nm。
WINDOWS = {
    "OH 306–308":  ((305.4, 307.9), [(311.9, 313.0)], "OH (0,0) R 頭 306.4 → 讀值約 305.6;11/28 的建議窗"),
    "OII 407":     ((406.9, 408.1), [(404.4, 406.2)], "O⁺ 407.2 / 407.6;參考是 N₂ 405.9 帶頭"),
    "O 777":       ((775.5, 777.6), [(770.0, 774.5)], "O 777.2–777.5 → 讀值約 775.8–776.1;壓在 N₂ 1+ 775 帶頭的斜坡上"),
    "O 844":       ((842.6, 844.3), [(839.0, 842.3), (845.2, 848.0)], "O 844.6 → 讀值約 843.2;844.6–844.9 兩個像素是壞點,避開"),
    "Hα 656":      ((654.8, 656.6), [(651.9, 654.2)], "Hα 656.3 → 讀值約 654.9;H 來自 SiH₄(對照,不是 O)"),
    "NO γ 247":    ((245.6, 247.2), [(404.4, 406.2)], "NO γ (0,2);參考用 N₂ 405.9(附近沒有 N₂ 帶)"),
}


def mask(wl, lo, hi):
    return (wl >= lo) & (wl <= hi)


def residual(wl, s, t, win, refs):
    """回傳 (k, 扣掉 k×模板後 O 窗的面積 ÷ 模板 O 窗面積 ×100 %)。"""
    r = np.zeros_like(wl, bool)
    for lo, hi in refs:
        r |= mask(wl, lo, hi)
    k = float(np.dot(s[r], t[r]) / np.dot(t[r], t[r]))
    w = mask(wl, *win)
    return k, 100.0 * (s[w] - k * t[w]).sum() / t[w].sum()


def main():
    keys = list(DV) + ["172055"]
    R = {k: run(k) for k in keys}
    wl = R["161022"]["wl"]
    T = {ph: np.mean([R[k][ph + "spec"] for k in DV if DV[k] == 0], axis=0) for ph in "AB"}
    res = {ph: {k: {n: residual(wl, R[k][ph + "spec"], T[ph], *WINDOWS[n][:2]) for n in WINDOWS} for k in keys} for ph in "AB"}

    print("窗(讀值 nm)與 N₂ 參考窗:")
    for n, (win, refs, note) in WINDOWS.items():
        print(f"  {n:11s} {win[0]}–{win[1]}  參考 {', '.join(f'{a}–{b}' for a, b in refs)}  —— {note}")
    print("  模板窗面積(A 段 counts·像素):" + "  ".join(f"{n} {T['A'][mask(wl, *w[0])].sum():.0f}" for n, w in WINDOWS.items()))

    summary = {}
    for ph in "AB":
        print(f"\n== {ph} 段:扣掉 k × DV 0 模板後,O 窗多出來的 %(逐筆)")
        print("run      DV   " + "  ".join(f"{n:>11s}" for n in WINDOWS))
        for k in keys:
            tag = "*" if k in MIDSTEP else " "
            dv = DV.get(k, "post")
            print(f"{k}{tag} {str(dv):>4s}  " + "  ".join(f"{res[ph][k][n][1]:+10.2f}%" for n in WINDOWS))
        base = [k for k in DV if DV[k] <= 200]
        print(f"   σ(DV 0–200 八筆) " + "  ".join(f"{np.std([res[ph][k][n][1] for k in base], ddof=1):10.2f}%" for n in WINDOWS))
        print("   依 DV 分組(平均,z = 平均 ÷ σ)")
        for dv in sorted(set(DV.values())):
            ks = [k for k in DV if DV[k] == dv]
            cells = []
            for n in WINDOWS:
                m = np.mean([res[ph][k][n][1] for k in ks])
                s = np.std([res[ph][k][n][1] for k in base], ddof=1)
                cells.append(f"{m:+6.2f}% {m / s:+5.1f}σ")
                summary[(ph, dv, n)] = (m, s)
            print(f"   DV {dv:3d} ({len(ks)} 筆) " + "  ".join(f"{c:>15s}" for c in cells))

    # NO γ 247 對不同參考:N₂ 2+(C 態)整組相對 N₂ 1+(B 態)在漂,選哪條當參考,結論就不同
    print("\n== A 段 NO γ 247 換參考(DV 0–200 八筆的 σ;依 DV 分組)")
    for name, refs in [("N2 405.9 (2+)", [(404.4, 406.2)]), ("N2 380.5 (2+)", [(378.6, 380.4)]),
                       ("N2 434.4 (2+)", [(432.8, 434.4)]), ("N2 662.4 (1+)", [(659.8, 661.6)]), ("絕對值", None)]:
        v = {}
        for k in DV:
            sk = R[k]["Aspec"]
            if refs is None:
                w = mask(wl, 245.6, 247.2)
                v[k] = 100 * (sk[w].sum() / T["A"][w].sum() - 1)
            else:
                v[k] = residual(wl, sk, T["A"], (245.6, 247.2), refs)[1]
        sd = np.std([v[k] for k in DV if DV[k] <= 200], ddof=1)
        print(f"  {name:14s} σ {sd:4.2f}%  " + "  ".join(
            f"DV{dv} {np.mean([v[k] for k in DV if DV[k] == dv]):+5.2f}%({np.mean([v[k] for k in DV if DV[k] == dv]) / sd:+4.1f}σ)"
            for dv in sorted(set(DV.values()))))

    positive_control()
    plot(wl, R, T, res, keys)
    oh_detail()


def positive_control():
    """同一套扣法套到早上:模板 = 08:56 以前最後 10 筆 DEP 的 A 段,看 10:03 以後 6 筆(clean / undercoat / precoat 之後,
    腔體裡的氧確實變了)。這是「O 變多時哪些窗會動」的正對照。早上是 200 ms,模板也是早上的,所以可以比。"""
    with contextlib.redirect_stdout(io.StringIO()):
        n2 = runpy.run_path(os.path.join(os.path.dirname(__file__), "n2_runs.py"), run_name="lib")
    load, phases = n2["load"], n2["phases"]
    specs = {}
    for f in sorted(os.listdir(D)):
        if not (f.startswith("P_OES1_1202") and f.endswith(".csv")) or "summary" in f or f[7:17] >= "1202120000":
            continue
        wl, t, X = load(os.path.join(D, f))
        if len(t) > 40:
            continue
        r, off, a, b = phases(X)
        specs[f[7:17]] = X[a[1:-1]].mean(axis=0) - X[off].mean(axis=0)
    early = [k for k in specs if k < "1202090000"][-10:]
    late = [k for k in specs if k > "1202100000"]
    T = np.mean([specs[k] for k in early], axis=0)
    print(f"\n== 正對照:早上 10:03 以後 {len(late)} 筆,對 08:56 以前最後 {len(early)} 筆(A 段,200 ms)")
    for n, (win, refs, _) in WINDOWS.items():
        e = [residual(wl, specs[k], T, win, refs)[1] for k in early]
        l = [residual(wl, specs[k], T, win, refs)[1] for k in late]
        sd = np.std(e, ddof=1)
        print(f"  {n:11s} σ {sd:5.2f}%   10:03 以後 {np.mean(l):+7.2f}%({np.mean(l) / sd:+6.1f}σ)")


def plot(wl, R, T, res, keys):
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    plt.rcParams["font.sans-serif"] = ["Microsoft JhengHei", "DejaVu Sans"]
    plt.rcParams["axes.unicode_minus"] = False
    plt.rcParams["font.sans-serif"] = ["Microsoft JhengHei", "Segoe UI Symbol", "DejaVu Sans"]

    show = ["OH 306–308", "OII 407", "O 777", "O 844", "Hα 656"]
    d4 = [k for k in DV if DV[k] == 400]
    fig, axs = plt.subplots(2, len(show), figsize=(16, 7.2))
    for j, n in enumerate(show):
        win, refs, _ = WINDOWS[n]
        lo = min([win[0]] + [a for a, b in refs]) - 1.0
        hi = max([win[1]] + [b for a, b in refs]) + 1.0
        m = mask(wl, lo, hi)
        ax = axs[0, j]
        s4 = np.mean([R[k]["Aspec"] for k in d4], axis=0)
        kk = residual(wl, s4, T["A"], win, refs)[0]
        ax.plot(wl[m], T["A"][m] * kk, color="#7f7f7f", lw=1.2, label="DV 0 模板 × k")
        ax.plot(wl[m], s4[m], color="#d62728", lw=1.0, ls="--", label="DV 400(3 筆平均)")
        ax2 = ax.twinx()
        ax2.plot(wl[m], (s4 - kk * T["A"])[m], color="#2ca02c", lw=1.0, label="DV 400 - k × 模板")
        ax2.axhline(0, color="#2ca02c", lw=0.5, ls=":")
        ax2.tick_params(axis="y", colors="#2ca02c", labelsize=7)
        ax.axvspan(*win, color="#d89b1a", alpha=0.2)
        for a, b in refs:
            ax.axvspan(a, b, color="#1f77b4", alpha=0.08)
        ax.set_title(f"A 段  {n}", fontsize=10)
        ax.tick_params(labelsize=7)
        ax.set_xlabel("讀值 (nm)", fontsize=8)
        if j == 0:
            ax.set_ylabel("counts(扣暗場)")
            h1, l1 = ax.get_legend_handles_labels()
            h2, l2 = ax2.get_legend_handles_labels()
            ax.legend(h1 + h2, l1 + l2, fontsize=7, loc="upper left")
        # 下排:逐筆 A / B 段多出來的 %
        ax = axs[1, j]
        colors = {0: "#7f7f7f", 100: "#1f77b4", 200: "#2ca02c", 300: "#ff7f0e", 400: "#d62728"}
        for ph, off, mk in (("A", -0.15, "o"), ("B", 0.15, "^")):
            for i, k in enumerate(list(DV)):
                ax.plot(i + off, res[ph][k][n][1], mk, color=colors[DV[k]], ms=5,
                        mfc=colors[DV[k]] if ph == "A" else "none")
        ax.axhline(0, color="k", lw=0.6)
        ax.grid(alpha=0.3)
        ax.set_xticks(range(len(DV)))
        ax.set_xticklabels([f"DV{DV[k]}" for k in DV], rotation=90, fontsize=6.5)
        if j == 0:
            ax.set_ylabel("比 N2 多出來的 %")
            ax.plot([], [], "o", color="k", label="A 段")
            ax.plot([], [], "^", color="k", mfc="none", label="B 段")
            ax.legend(fontsize=7, loc="upper left")
    fig.suptitle("圖 7  12/02 DEP:各 O 系線窗扣掉「DV 0 模板 × k」以後剩下的部分。上:A 段 DV 400 與模板(黃 = O 窗、藍 = 定 k 的 N2 窗、綠 = 差,右軸);下:逐筆多出來的 %")
    fig.tight_layout()
    fig.savefig(os.path.join(OUT, "production-20261202-o2-traces.png"), dpi=105)
    plt.close(fig)



# ---------------------------------------------------------------- OH 306–310 細看(§8.7、圖 8)
OH_WIN = (305.4, 307.9)          # 11/28 建議窗 305.6–308.0 的讀值像素
REF_2P = [(311.9, 313.0)]        # N₂ 2+ 313.6 帶頭(C 態)
REF_1P = [(659.8, 661.6)]        # N₂ 1+ 662.4 帶頭(B 態)


def frames_of(key):
    """一筆 DEP 的逐幀譜(扣暗場),A / B 段去頭尾各一幀;同 dep_dv.run 的分段。"""
    wl, t, X = g["load"](os.path.join(D, f"P_OES1_1202{key}.csv"))
    tot = X.sum(axis=1)
    r = tot / tot.max()
    dark = X[r < 0.05].mean(axis=0)
    a = np.where(r > 0.85)[0]
    b = np.array([i for i in range(a.max() + 2, len(r)) if 0.2 < r[i] < 0.35])
    return wl, {"A": X[a[1:-1]] - dark, "B": X[b[1:-1]] - dark}


def oh_area(wl, s, t, refs):
    """扣掉 k × 模板後 OH 窗剩下的面積(counts·nm)與 k。"""
    k = residual(wl, s, t, OH_WIN, refs)[0]
    w = mask(wl, *OH_WIN)
    return float((s[w] - k * t[w]).sum() * (wl[1] - wl[0])), k


def oh_detail():
    F = {k: frames_of(k) for k in list(DV) + ["172055"]}
    wl = F["161022"][0]
    T = {ph: np.mean([F[k][1][ph].mean(axis=0) for k in DV if DV[k] == 0], axis=0) for ph in "AB"}
    w = mask(wl, *OH_WIN)
    dx = wl[1] - wl[0]
    print("\n== OH 305.4–307.9(讀值)逐筆:模板窗面積 A %.0f、B %.0f counts·nm" % (T["A"][w].sum() * dx, T["B"][w].sum() * dx))
    print("run      DV   A:OH 剩餘(2+ 定 k) 逐幀 σ    (1+ 定 k)   k(2+)   |  B:剩餘(2+)  逐幀 σ")
    rows = {}
    for key in list(DV) + ["172055"]:
        wl_, fr = F[key]
        out = {}
        for ph in "AB":
            v2 = [oh_area(wl, f, T[ph], REF_2P)[0] for f in fr[ph]]
            v1 = [oh_area(wl, f, T[ph], REF_1P)[0] for f in fr[ph]]
            out[ph] = (np.mean(v2), np.std(v2, ddof=1), np.mean(v1), oh_area(wl, fr[ph].mean(axis=0), T[ph], REF_2P)[1])
        rows[key] = out
        tag = "*" if key in MIDSTEP else " "
        a, b = out["A"], out["B"]
        print(f"{key}{tag} {str(DV.get(key, 'post')):>4s}   {a[0]:+8.1f}       {a[1]:6.1f}   {a[2]:+8.1f}   {a[3]:.4f}  |  {b[0]:+8.1f}    {b[1]:6.1f}")
    for ph, col in (("A", 0), ("A", 2), ("B", 0)):
        lab = {("A", 0): "A 段 2+ 定 k", ("A", 2): "A 段 1+ 定 k", ("B", 0): "B 段 2+ 定 k"}[(ph, col)]
        base = [rows[k][ph][col] for k in DV if DV[k] <= 200]
        sd = np.std(base, ddof=1)
        prev = None
        cells = []
        for dv in sorted(set(DV.values())):
            m = np.mean([rows[k][ph][col] for k in DV if DV[k] == dv])
            step = "" if prev is None else f",對前一級 {m - prev:+.1f}({(m - prev) / sd:+.1f}σ)"
            cells.append(f"DV{dv} {m:+6.1f}({m / sd:+.1f}σ{step})")
            prev = m
        print(f"  {lab}:筆間 σ {sd:.1f} counts·nm;" + "  ".join(cells))
    plot_oh(F, T, rows)


def plot_oh(F, T, rows):
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    plt.rcParams["font.sans-serif"] = ["Microsoft JhengHei", "Segoe UI Symbol", "DejaVu Sans"]
    plt.rcParams["axes.unicode_minus"] = False
    wl = F["161022"][0]
    m = mask(wl, 299.0, 314.0)
    fig, axs = plt.subplots(1, 3, figsize=(16, 4.8), gridspec_kw={"width_ratios": [1, 1, 1.3]})

    # 左、中:A / B 段 DV 400 減 k × 模板(兩種 k)
    d4 = [k for k in DV if DV[k] == 400]
    for ax, ph in zip(axs[:2], "AB"):
        s4 = np.mean([F[k][1][ph].mean(axis=0) for k in d4], axis=0)
        for refs, col, lab in ((REF_2P, "#d62728", "k 由 N2 2+ 313.6 定"), (REF_1P, "#1f77b4", "k 由 N2 1+ 662.4 定")):
            k = residual(wl, s4, T[ph], OH_WIN, refs)[0]
            ax.plot(wl[m], (s4 - k * T[ph])[m], color=col, lw=1.1, label=lab)
        ax.axhline(0, color="k", lw=0.5)
        ax.axvspan(*OH_WIN, color="#d89b1a", alpha=0.2)
        ax.axvspan(*REF_2P[0], color="#d62728", alpha=0.08)
        ax.set_title(f"{ph} 段:DV 400 三筆平均 - k × DV 0 模板", fontsize=10)
        ax.set_xlabel("讀值 (nm)")
        ax.grid(alpha=0.3)
        ax.legend(fontsize=7, loc="upper left")
    axs[0].set_ylabel("counts(扣暗場)")

    # 右:逐筆 OH 剩餘(counts·nm)
    ax = axs[2]
    colors = {0: "#7f7f7f", 100: "#1f77b4", 200: "#2ca02c", 300: "#ff7f0e", 400: "#d62728"}
    ks = list(DV)
    for i, k in enumerate(ks):
        c = colors[DV[k]]
        a = rows[k]["A"]
        ax.errorbar(i - 0.15, a[0], yerr=a[1] / np.sqrt(12), fmt="s" if k in MIDSTEP else "o", color=c, ms=5, capsize=1.5)
        ax.plot(i + 0.15, a[2], "D", color=c, mfc="none", ms=5)
        ax.plot(i, rows[k]["B"][0], "^", color=c, mfc="none", ms=5)
    ax.axhline(0, color="k", lw=0.6)
    ax.set_xticks(range(len(ks)))
    ax.set_xticklabels([f"{k[:2]}:{k[2:4]}\nDV{DV[k]}" for k in ks], fontsize=6.5, rotation=90)
    ax.set_ylabel("OH 剩餘 (counts·nm)")
    ax.grid(alpha=0.3)
    ax.plot([], [], "o", color="k", label="A 段(2+ 定 k,誤差棒 = 逐幀 SE)")
    ax.plot([], [], "D", color="k", mfc="none", label="A 段(1+ 定 k)")
    ax.plot([], [], "^", color="k", mfc="none", label="B 段(2+ 定 k)")
    ax.legend(fontsize=7, loc="lower left")
    ax.set_title("逐筆 OH 305.4–307.9 剩餘(顏色 = DV,方塊 = 中途開閥)", fontsize=10)
    fig.suptitle("圖 8  12/02 DEP 的 OH:扣掉 k × DV 0 模板後 300–314 nm 剩下的部分(黃 = OH 窗,紅底 = N2 2+ 定 k 窗)")
    fig.tight_layout()
    fig.savefig(os.path.join(OUT, "production-20261202-oh.png"), dpi=105)
    plt.close(fig)


if __name__ == "__main__":
    main()
