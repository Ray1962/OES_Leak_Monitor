"""12/11 DEP 的漏氣測試(不用 DV,漏氣量以 ROR 表示),報告 docs/production-20261211-ror-leak-test-zh-TW.md。

需要 numpy / matplotlib,用 Windows 的 Python 跑:
    py -3.13 -X utf8 tools\\analysis\\20261211\\ror_dep.py [12/11 資料夾] [12/02 資料夾] [圖輸出資料夾]

分段:A 段 = 總亮度 > 0.85 × 最大,去頭尾各一幀(13–14 幀);B 段 = A 段之後 0.2–0.28,去頭尾各一幀。
峰值 = 讀值 ±0.8 nm 內最大 − 兩側 0.8–3.5 nm 窗最小值中較小者(同 20261202/dep_dv.py);OH = 305.4–307.9 窗平均。
波長都是光譜儀讀值(UV 約 −0.8 nm)。指標 S = (NO 247 + OH) / N2 297。
"""
import os, sys
import numpy as np

ARG = sys.argv[1:] + [None] * 3
D11 = ARG[0] or r"C:\DualOES\202612\11"
D02 = ARG[1] or r"C:\DualOES\202612\02"
OUT = ARG[2] or os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..", "docs", "images")

# 檔名時刻 → notes.txt 的 ROR(mTorr/min;擰鬆 B 管 VCR 接頭,保壓 1 分鐘量)
RUNS = [("155358", 0), ("155851", 0), ("161820", 6), ("162008", 6), ("162155", 6), ("163002", 200), ("163225", 200),
        ("164523", 550), ("164814", 550), ("165609", 170), ("165710", 170), ("170054", 0)]
PROD = ["132303", "132416"]                      # 當天生產中的 DEP,沒有 notes
DV02 = [("161022", 0), ("161307", 0), ("161553", 1.3), ("161901", 1.3), ("162137", 1.3), ("162433", 6.5),
        ("162616", 6.5), ("162808", 6.5), ("163024", 156), ("163205", 156), ("163427", 156), ("163640", 550),
        ("163831", 550), ("164037", 550), ("172055", 0)]          # 12/02:DV 換成當天量的 ROR
PEAKS = {"NO 247": 246.33, "NO 237": 235.73, "N2 297": 297.0, "N2 375": 374.7, "N2 405.9": 405.10, "N2 662.4": 660.93}
OH = (305.4, 307.9)


def load(path):
    rows = [l.rstrip("\r\n").split(",") for l in open(path, encoding="utf-8-sig")]
    rows = [r for r in rows if len(r) == len(rows[0])]
    return np.array(rows[0][1:], float), np.array([r[1:] for r in rows[1:]], float)


def feat(wl, s, c, hw=0.8, bw=3.5):
    m = (wl > c - hw) & (wl < c + hw)
    l = (wl > c - bw) & (wl < c - hw)
    r = (wl > c + hw) & (wl < c + bw)
    return s[m].max() - min(s[l].min(), s[r].min())


def lines(wl, s):
    v = {k: feat(wl, s, c) for k, c in PEAKS.items()}
    v["OH"] = s[(wl >= OH[0]) & (wl <= OH[1])].mean()
    v["NO/297"] = v["NO 247"] / v["N2 297"]
    v["OH/297"] = v["OH"] / v["N2 297"]
    v["S"] = v["NO/297"] + v["OH/297"]
    return v


def run(folder, day, key):
    wl, X = load(os.path.join(folder, f"P_OES1_{day}{key}.csv"))
    tot = X.sum(axis=1)
    r = tot / tot.max()
    dark = X[r < 0.04].mean(axis=0)
    a = np.where(r > 0.85)[0]
    a = a[1:-1]
    b = np.array([i for i in range(a[-1] + 3, len(r)) if 0.2 < r[i] < 0.28])[1:-1]
    o = {"wl": wl, "A": X[a].mean(axis=0) - dark, "B": X[b].mean(axis=0) - dark, "nA": len(a), "nB": len(b),
         "min": int(key[:2]) * 60 + int(key[2:4]) + int(key[4:]) / 60,
         "sat": int((X[a] > 60000).any(axis=0).sum())}
    o["fA"] = [lines(wl, X[i] - dark) for i in a]
    o["vA"], o["vB"] = lines(wl, o["A"]), lines(wl, o["B"])
    return o


def pct(x, ref):
    return 100 * (x / ref - 1)


def main():
    R = {k: run(D11, "1211", k) for k, _ in RUNS}
    P = {k: run(D11, "1211", k) for k in PROD}
    Q = {k: run(D02, "1202", k) for k, _ in DV02}
    ror = dict(RUNS)
    last = R["170054"]["vA"]

    print("== A 段各線絕對值,相對最後一筆 ROR 0(17:00)的 %")
    cols = list(PEAKS) + ["OH"]
    print("              " + " ".join(f"{c:>9s}" for c in cols) + "   飽和px")
    for k in PROD + [k for k, _ in RUNS]:
        o = P.get(k) or R[k]
        print(f"{k} {str(ror.get(k, '生產')):>4s}  " + " ".join(f"{pct(o['vA'][c], last[c]):+9.1f}" for c in cols) + f"  {o['sat']}")

    metrics = ["NO/297", "OH/297", "S"]
    ks0 = [k for k, v in RUNS if v <= 6]
    for ph in "AB":
        print(f"\n== {ph} 段:對 N2 297 的比值;基準 = ROR ≤ 6 的 {len(ks0)} 筆")
        stat = {m: (np.mean([R[k]["v" + ph][m] for k in ks0]), np.std([R[k]["v" + ph][m] for k in ks0], ddof=1)) for m in metrics}
        for m in metrics:
            print(f"  {m}: 基準 {stat[m][0]:.4f},筆間 SD {100 * stat[m][1] / stat[m][0]:.2f} %")
        for k in PROD + [k for k, _ in RUNS]:
            v = (P.get(k) or R[k])["v" + ph]
            print(f"  {k} {str(ror.get(k, '生產')):>4s}  " + "   ".join(
                f"{m} {v[m]:.4f} {pct(v[m], stat[m][0]):+5.1f}% {(v[m] - stat[m][0]) / stat[m][1]:+5.1f}σ" for m in metrics))
        if ph == "A":
            base = stat
    print("\n== 12/02 同一套抽法(70 ms,A 段),% 對 12/11 的基準")
    for k, v in DV02:
        print(f"  {k} ROR {v:>5}  " + "   ".join(f"{m} {Q[k]['vA'][m]:.4f} {pct(Q[k]['vA'][m], base[m][0]):+5.1f}%" for m in metrics))
    allS = [Q[k]["vA"]["S"] for k, _ in DV02]
    print(f"  12/02 全部 15 筆 S:平均 {np.mean(allS):.4f}、SD {100 * np.std(allS, ddof=1) / np.mean(allS):.2f} %")

    print("\n== S 對 ROR 過原點的斜率")
    for lab, use in (("550 + 170", (550, 170)), ("550 + 200 + 170", (550, 200, 170))):
        x = np.array([v for k, v in RUNS if v in use], float)
        y = np.array([pct(R[k]["vA"]["S"], base["S"][0]) for k, v in RUNS if v in use])
        s = (x @ y) / (x @ x)
        print(f"  {lab}: {100 * s:.2f} % /(100 mTorr/min),3σ 換算 {3 * 100 * base['S'][1] / base['S'][0] / s:.0f} mTorr/min")

    print("\n== 筆內走勢:S 前 3 幀、後 3 幀相對基準(同一幀位)")
    nf = min(len(R[k]["fA"]) for k, _ in RUNS)
    prof = {k: np.array([f["S"] for f in R[k]["fA"][:nf]]) for k, _ in RUNS}
    p0 = np.mean([prof[k] for k in ks0], axis=0)
    for k, v in RUNS:
        e = pct(prof[k], p0)
        print(f"  {k} {v:>4}  前 3 幀 {e[:3].mean():+5.1f}%  後 3 幀 {e[-3:].mean():+5.1f}%")
    sdf = np.median([np.std(prof[k] / p0, ddof=1) for k, _ in RUNS])
    print(f"  單幀雜訊 SD(對基準走勢)中位數 {100 * sdf:.2f} %")

    # 差譜:用 N2 297 定比例,扣掉前後鄰近無反應的譜(16:32 的 ROR 200 與 17:00 的 ROR 0)
    wl = R["170054"]["wl"]
    tmpl = (R["163225"]["A"] / R["163225"]["vA"]["N2 297"] + R["170054"]["A"] / R["170054"]["vA"]["N2 297"]) / 2
    diff = {}
    for r in (550, 170):
        s = np.mean([R[k]["A"] / R[k]["vA"]["N2 297"] for k, v in RUNS if v == r], axis=0)
        diff[r] = (s - tmpl) * last["N2 297"]
    s02 = np.mean([Q[k]["A"] / Q[k]["vA"]["N2 297"] for k, v in DV02 if v == 550], axis=0)
    t02 = np.mean([Q[k]["A"] / Q[k]["vA"]["N2 297"] for k, v in DV02 if v == 0 and k != "172055"], axis=0)
    diff["02"] = (s02 - t02) * last["N2 297"]
    print("\n== 差譜在各窗的峰(counts,已換成 17:00 的亮度;550 / 170 / 12/02 ROR 550)")
    for n, lo, hi in (("NO 226", 225, 227), ("NO 237", 235, 237), ("NO 247", 245.5, 247.5), ("NO 259", 257.5, 259.5),
                      ("OH 309", 307, 310), ("SiH 414", 411, 415), ("Ha 656", 654, 656.5), ("O 777", 775.3, 777), ("O 844", 842.6, 844.2)):
        w = (wl >= lo) & (wl <= hi)
        print(f"  {n:8s} " + "  ".join(f"{diff[r][w].mean():+7.0f}" for r in (550, 170, "02")) + f"   模板 {(tmpl * last['N2 297'])[w].mean():.0f}")
    plot(R, P, Q, base, diff, wl)


def plot(R, P, Q, base, diff, wl):
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    plt.rcParams["font.sans-serif"] = ["Microsoft JhengHei", "Segoe UI Symbol", "DejaVu Sans"]
    plt.rcParams["axes.unicode_minus"] = False
    col = {0: "#7f7f7f", 6: "#1f77b4", 200: "#2ca02c", 170: "#ff7f0e", 550: "#d62728"}
    last = R["170054"]["vA"]

    fig, axs = plt.subplots(1, 2, figsize=(14, 5))
    x = np.arange(len(RUNS))
    for n, mk, c in (("N2 297", "s", "#7f7f7f"), ("NO 247", "o", "#d62728"), ("OH", "^", "#1f77b4")):
        axs[0].plot(x, [pct(R[k]["vA"][n], last[n]) for k, _ in RUNS], mk + "-", color=c, ms=6, lw=1, label=n)
    axs[0].set_ylabel("相對 17:00(ROR 0)的 %")
    axs[0].set_title("絕對強度:precoat 之後一路往下漂,ROR 550 把 NO、OH 抬起來", fontsize=10)
    axs[0].legend(fontsize=9)
    for i, (k, r) in enumerate(RUNS):
        axs[1].plot(i, pct(R[k]["vA"]["S"], base["S"][0]), "o", color=col[r], ms=8)
    sd = 100 * base["S"][1] / base["S"][0]
    axs[1].axhspan(-3 * sd, 3 * sd, color="#7f7f7f", alpha=0.15, label=f"±3σ(σ = {sd:.2f} %)")
    axs[1].set_ylabel("相對 ROR 0–6 平均的 %")
    axs[1].set_title("(NO 247 + OH) / N2 297:漂移抵掉以後", fontsize=10)
    axs[1].legend(fontsize=9)
    for ax in axs:
        ax.set_xticks(x)
        ax.set_xticklabels([f"{k[:2]}:{k[2:4]}\nROR {r}" for k, r in RUNS], fontsize=8)
        ax.axhline(0, color="k", lw=0.6)
        ax.grid(alpha=0.3)
    fig.suptitle("圖 1  12/11 DEP,A 段逐筆")
    fig.tight_layout()
    fig.savefig(os.path.join(OUT, "production-20261211-ror-runs.png"), dpi=105)
    plt.close(fig)

    fig, axs = plt.subplots(1, 2, figsize=(14, 5), gridspec_kw={"width_ratios": [1.5, 1]})
    m = (wl > 215) & (wl < 313)
    for r, c, lab in ((550, "#d62728", "12/11 ROR 550"), (170, "#ff7f0e", "12/11 ROR 170"), ("02", "#1f77b4", "12/02 DV 400(ROR 550)")):
        axs[0].plot(wl[m], diff[r][m], color=c, lw=1.2, label=lab)
    for x0, t in ((225.7, "NO γ"), (235.6, "NO γ"), (246.3, "NO γ"), (258.2, "NO γ"), (308.5, "OH")):
        axs[0].axvline(x0, color="k", lw=0.5, ls=":")
        axs[0].text(x0, axs[0].get_ylim()[1] * 0.97, t, fontsize=8, ha="right", va="top", rotation=90)
    axs[0].axhline(0, color="k", lw=0.5)
    axs[0].set_xlabel("讀值 (nm)")
    axs[0].set_ylabel("差譜(counts)")
    axs[0].set_title("以 N2 297 歸一後,扣掉無漏的譜", fontsize=10)
    axs[0].legend(fontsize=9, loc="center", bbox_to_anchor=(0.62, 0.6))
    axs[0].grid(alpha=0.3)
    axs[1].plot([v for _, v in DV02], [pct(Q[k]["vA"]["S"], base["S"][0]) for k, _ in DV02], "s", color="#1f77b4", mfc="none", label="12/02(DV 洩漏閥)")
    axs[1].plot([v for _, v in RUNS], [pct(R[k]["vA"]["S"], base["S"][0]) for k, _ in RUNS], "o", color="#d62728", label="12/11(B 管 VCR 擰鬆)")
    axs[1].set_xlabel("ROR (mTorr/min)")
    axs[1].set_ylabel("(NO 247 + OH) / N2 297,對 12/11 基準的 %")
    axs[1].set_title("同樣的 ROR,兩天的反應不同", fontsize=10)
    axs[1].axhline(0, color="k", lw=0.5)
    axs[1].grid(alpha=0.3)
    axs[1].legend(fontsize=9, loc="upper left")
    fig.suptitle("圖 2  漏氣的光譜形狀,以及和 12/02 的比較")
    fig.tight_layout()
    fig.savefig(os.path.join(OUT, "production-20261211-ror-response.png"), dpi=105)
    plt.close(fig)


if __name__ == "__main__":
    main()
