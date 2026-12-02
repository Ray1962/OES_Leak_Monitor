"""12/02 N₂ 電漿:逐筆抽線、A/B 兩段的比值重現性、兩筆長電漿的時間序列
(docs/production-20261202-n2-plasma-zh-TW.md §2–§5)。

需要 numpy —— 用 Windows 的 Python 跑:
    py -3.13 tools\\analysis\\20261202\\n2_runs.py [錄檔資料夾]
預設 C:\\DualOES\\202612\\02。

離線 peak-height 抽法(不是引擎的 LineIntensityExtractor):峰值 = 讀值 ±0.8 nm 內最大值,
背景 = 兩側 0.8–3.5 nm 窗各自最小值裡較小的那個。OH 是 306.0–309.5 nm 的平均(扣暗場後)。
所有波長都是光譜儀讀值(未做波長修正,比真值低 0.8–1.4 nm,§1.3)。
"""
import glob, os, sys
import numpy as np

D = sys.argv[1] if len(sys.argv) > 1 else r"C:\DualOES\202612\02"
EXAMPLE = "P_OES1_1202075837.csv"

# 名稱 → 讀值中心(nm)。真值見報告 §1.2。
LINES = {
    "NO 226": 225.88, "NO 237": 235.73, "NO 247": 246.33, "NO 259": 258.2,
    "N2 297.7": 296.76, "N2 405.9": 405.10, "N2 434.4": 433.65,
    "N2 380.5": 379.5, "N2 337.1": 336.34, "N2 662.4": 660.93,
}
OH_WIN = (306.0, 309.5)
RATIOS = [("NO 237", "N2 662.4"), ("NO 247", "N2 662.4"), ("NO 247", "N2 405.9"),
          ("NO 247", "N2 297.7"), ("NO 247", "N2 434.4"), ("NO 237", "N2 405.9"),
          ("OH", "N2 297.7"), ("OH", "N2 405.9"), ("NO 247", None), ("NO 237", None)]


def load(path):
    rows = [l.rstrip("\r\n").split(",") for l in open(path, encoding="utf-8-sig")]
    wl = np.array(rows[0][1:], float)
    t = [r[0] for r in rows[1:]]
    X = np.array([r[1:] for r in rows[1:]], float)
    return wl, t, X


def feat(wl, s, c, hw=0.8, bw=3.5):
    m = (wl > c - hw) & (wl < c + hw)
    l = (wl > c - bw) & (wl < c - hw)
    r = (wl > c + hw) & (wl < c + bw)
    return s[m].max() - min(s[l].min(), s[r].min())


def oh(wl, s):
    m = (wl >= OH_WIN[0]) & (wl <= OH_WIN[1])
    return s[m].mean()


def lines(wl, s):
    v = {k: feat(wl, s, c) for k, c in LINES.items()}
    v["OH"] = oh(wl, s)
    return v


def phases(X):
    """A 段 = 總亮度 > 0.85 × 最大;B 段 = A 段之後 0.28–0.45 × 最大。暗場 = < 0.05 × 最大。"""
    tot = X.sum(axis=1)
    r = tot / tot.max()
    a = np.where(r > 0.85)[0]
    b = np.array([i for i in range(a.max() + 1, len(r)) if 0.28 < r[i] < 0.45])
    return r, r < 0.05, a, b


def short_runs():
    out = []
    for f in sorted(glob.glob(os.path.join(D, "P_OES1_*.csv"))):
        if "summary" in f:
            continue
        # 只取早上的短電漿:下午(12:00 以後)的 DEP 測試另由 dep_dv.py 分析,
        # 16:04–16:05 那幾筆是邊調積分邊錄的 idle 電漿,沒有暗場,不能用這裡的分段
        if os.path.basename(f)[7:17] >= "1202120000":
            continue
        wl, t, X = load(f)
        if len(t) > 40:
            continue
        r, off, a, b = phases(X)
        dark = X[off].mean(axis=0)
        o = {"name": os.path.basename(f)[7:17], "time": t[0], "nA": len(a), "nB": len(b),
             "satA": int((X[a].max(axis=0) > 60000).sum()), "satB": int((X[b].max(axis=0) > 60000).sum())}
        # 頭尾各去一幀:A 段頭是爬升、尾是轉 B 段;B 段尾是熄滅
        for ph, idx in (("A", a[1:-1]), ("B", b[1:-1] if len(b) > 2 else b)):
            o[ph] = lines(wl, X[idx].mean(axis=0) - dark)
        out.append(o)
    return out


def ratio(v, num, den):
    return v[num] / (v[den] if den else 1.0)


def long_run(name):
    wl, t, X = load(os.path.join(D, name))
    tot = X.sum(axis=1)
    dark = X[tot < tot.max() * 0.02].mean(axis=0)
    on = np.where(tot > tot.max() * 0.5)[0]
    return t, tot, on, [lines(wl, X[i] - dark) for i in range(len(t))]


def main():
    wl, t, X = load(os.path.join(D, EXAMPLE))
    r, off, a, b = phases(X)
    print(f"== {EXAMPLE}: {len(t)} 幀, A 段 {a.tolist()}, B 段 {b.tolist()}")
    for i in range(len(t)):
        print(f"  {i:2d} {t[i]}  總亮度/最大 {r[i]:.2f}  最大值 {X[i].max():7.0f}  >60000 像素 {int((X[i] > 60000).sum())}")
    dark = X[off].mean(axis=0)
    for ph, idx in (("A", a[1:-1]), ("B", b[1:-1])):
        v = lines(wl, X[idx].mean(axis=0) - dark)
        print(f"  {ph} 段: " + "  ".join(f"{k}={x:.0f}" for k, x in v.items()))

    R = short_runs()
    early = [o for o in R if o["name"] < "1202090000"]
    late = [o for o in R if o["name"] > "1202100000"]
    print(f"\n== 短電漿 {len(R)} 筆(07:58–08:56 {len(early)} 筆,10:03 以後 {len(late)} 筆)")
    print("   A 段幀數", sorted({o['nA'] for o in R}), "B 段幀數", sorted({o['nB'] for o in R}),
          "A 段飽和像素", sorted({o['satA'] for o in R}), "B 段", sorted({o['satB'] for o in R}))
    for ph in "AB":
        print(f"-- {ph} 段  比值 | 早段平均 | 筆間 CV | 短期 σ(相鄰差/√2) | 一小時漂移 | 10:03 後 | 差幾個短期 σ")
        for num, den in RATIOS:
            v = np.array([ratio(o[ph], num, den) for o in early])
            w = np.array([ratio(o[ph], num, den) for o in late])
            st = np.std(np.diff(v)) / np.sqrt(2)
            slope = np.polyfit(np.arange(len(v)), v, 1)[0] * len(v)   # 早段約 1 小時
            print(f"  {num + ' / ' + (den or '(絕對)'):22s} {v.mean():9.4g}  {v.std() / v.mean() * 100:5.2f}%  "
                  f"{st / v.mean() * 100:5.2f}%  {slope / v.mean() * 100:+6.1f}%  "
                  f"{w.mean() / v.mean() * 100 - 100:+6.1f}%  {(w.mean() - v.mean()) / st:6.1f}")
    print("\n-- 逐筆 A 段")
    for o in R:
        print(f"  {o['name']} {o['time']}  NO237/N2_662={ratio(o['A'], 'NO 237', 'N2 662.4'):.4f}  "
              f"NO247/N2_405.9={ratio(o['A'], 'NO 247', 'N2 405.9'):.4f}  OH/N2_405.9={ratio(o['A'], 'OH', 'N2 405.9'):.4f}")

    for name in ("P_OES1_1202095124.csv", "P_OES1_1202095742.csv"):
        t, tot, on, V = long_run(name)
        s = on[1:-1]
        print(f"\n== 長電漿 {name}: {t[0]}–{t[-1]}, 亮 {len(on)} 幀")
        for k in ("NO 247", "OH", "N2 405.9", "N2 297.7", "N2 662.4"):
            x = np.array([V[i][k] for i in s])
            print(f"  {k:9s} 開頭 {x[:5].mean():7.0f}  結尾 {x[-5:].mean():7.0f}  變化 {x[-5:].mean() / x[:5].mean() * 100 - 100:+6.1f}%")
        x = np.array([V[i]["NO 247"] / V[i]["N2 405.9"] for i in s])
        print(f"  NO247/N2_405.9 開頭 {x[:5].mean():.3f} 結尾 {x[-5:].mean():.3f}")


if __name__ == "__main__":
    main()
