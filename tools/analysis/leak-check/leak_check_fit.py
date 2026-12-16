"""測漏標準製程(純 Ar 或純 N₂)的離線判定:衰減擬合 a·e^(−t/τ) + c·g(t)。

規範與判定方法:純 Ar 版 docs/leak-check-recipe-zh-TW.md,N₂ 版 docs/leak-check-recipe-n2-zh-TW.md(各自的 §6 是用法)。
只需要 numpy;要畫圖再裝 matplotlib。Windows(--gas 預設 ar):

    py -3.13 tools\\analysis\\leak-check\\leak_check_fit.py long  <錄檔.csv> --gas n2 --out baseline.json [--plot 圖.png]
    py -3.13 tools\\analysis\\leak-check\\leak_check_fit.py short <錄檔.csv> --gas n2 --baseline baseline.json [--calib calib.json]
    py -3.13 tools\\analysis\\leak-check\\leak_check_fit.py calib <計畫.csv> --gas n2 --out calib.json
    py -3.13 tools\\analysis\\leak-check\\leak_check_fit.py selftest --gas n2

模型(t = RF on 之後的秒數):
    y(t) = a·e^(−t/τ) + c·g(t),   g(t) = 1 − e^(−(t + t_stab)/τ_res)
    a·e^(−t/τ)   腔壁殘留:生產氣體留下的 N/O,隨電漿衰減
    c·g(t)       漏氣:固定的來源;節流閥關到設定壓力(RF on 前 t_stab 秒)之後以腔體換氣時間 τ_res 爬到穩態
    τ_res = P·V / Q,由製程參數算出來(1 Torr、60 L、300 sccm ≈ 15.8 s),不擬合。
長版擬合 τ、a、c(對 τ 做格點 + 黃金分割,a、c 是線性最小平方);短版把 τ 固定成當天長版的值,只擬合 a、c。

指標都除以參考線(Ar 版 Ar 750、N₂ 版 N₂ 297);峰值 = 中心 ±hw 內最大值,背景 = 兩側窗各自最小值裡較小的
(和 tools/analysis/20261202 相同)。基準檔與校正檔會記下 gas,和 --gas 不符時拒絕。
"""
import argparse, csv, json, math, os, sys, tempfile
from datetime import datetime

import numpy as np

# ---- 取線 -------------------------------------------------------------------------------------------
# 兩種測漏氣體各一組預設(--gas ar / n2)。LINES:名稱 → (中心 nm, 半寬 hw, 背景外緣 bw)。
GASES = {
    # 純 Ar 版(docs/leak-check-recipe-zh-TW.md):中心是真實波長,±hw 涵蓋 11/26 時 +0.1…+0.3 nm 的波長軸偏移
    "ar": {
        "lines": {
            "N2 337": (337.13, 0.8, 3.0),
            "N2 357": (357.69, 0.8, 3.0),
            "O 777": (777.40, 0.8, 3.0),
            "O 844": (844.64, 0.8, 3.0),
            "Ha 656": (656.28, 0.8, 3.0),
            "Ar 750": (750.39, 0.8, 2.0),
            "Ar 811": (811.53, 0.8, 2.0),
        },
        "oh": ((306.0, 309.5), (304.0, 305.5)),        # OH A–X (0,0) 帶積分,背景取帶頭左側
        "ref": "Ar 750", "alt_ref": "Ar 811", "primary": "N2 337", "partner": "N2 357",
        "indicators": ["N2 337", "N2 357", "O 777", "O 844", "OH 309", "Ha 656"],
    },
    # N₂ 版(docs/leak-check-recipe-n2-zh-TW.md):中心是 12/02、12/11 DEP 錄檔的光譜儀讀值(比真值低 0.8–1.4 nm),
    # 抽法同 tools/analysis/20261211/ror_dep.py。O 777 壓在 N₂ 1+ 775 帶頭的斜坡上(斜坡隨 N₂ 走,進 c₀);
    # O 844 讀值 844.6–844.9 有兩個壞點,背景窗收窄避開;OH 窗不扣背景(同 12/11 的 S)。
    "n2": {
        "lines": {
            "NO 247": (246.33, 0.8, 3.5),
            "NO 237": (235.73, 0.8, 3.5),
            "O 777": (776.00, 0.8, 3.0),
            "O 844": (843.20, 0.7, 1.3),
            "Ha 656": (654.90, 0.8, 3.0),
            "N2 297": (297.00, 0.8, 3.5),
            "N2 405.9": (405.10, 0.8, 3.5),
            "N2 337": (336.34, 0.8, 3.0),            # 只看飽和,不當指標
        },
        "oh": ((305.4, 307.9), None),
        "ref": "N2 297", "alt_ref": "N2 405.9", "primary": "NO 247", "partner": "NO 237",
        "indicators": ["NO 247", "NO 237", "O 777", "O 844", "OH 309", "Ha 656"],
    },
}
SATURATION = 60000.0
GAS = LINES = OH_BAND = OH_BG = REF = ALT_REF = PRIMARY = PARTNER = None
INDICATORS = []


def use_gas(name, wl_shift=0.0):
    """切換指標組;wl_shift(nm)加到所有中心與 OH 窗上,用來對齊當天的波長軸。"""
    global GAS, LINES, OH_BAND, OH_BG, REF, ALT_REF, PRIMARY, PARTNER, INDICATORS
    g = GASES[name]
    GAS = name
    LINES = {k: (c + wl_shift, hw, bw) for k, (c, hw, bw) in g["lines"].items()}
    band, bg = g["oh"]
    OH_BAND = (band[0] + wl_shift, band[1] + wl_shift)
    OH_BG = (bg[0] + wl_shift, bg[1] + wl_shift) if bg else None
    REF, ALT_REF, PRIMARY, PARTNER = g["ref"], g["alt_ref"], g["primary"], g["partner"]
    INDICATORS = list(g["indicators"])


use_gas("ar")


def load(path):
    """P_OES1_*.csv:第一列 WaveLength,λ…;之後每列 時間,強度…(時間可為 HH:MM:SS.fff 或含日期)。"""
    with open(path, encoding="utf-8-sig") as f:
        rows = [r for r in csv.reader(f) if r]
    wl = np.array(rows[0][1:], float)
    t, X = [], []
    for r in rows[1:]:
        if len(r) != len(wl) + 1:
            continue
        t.append(_seconds(r[0]))
        X.append([float(v) for v in r[1:]])
    t = np.array(t)
    t = np.where(np.diff(t, prepend=t[0]) < -43200, t + 86400, t)   # 跨午夜
    t = np.maximum.accumulate(t)
    return wl, t, np.array(X)


def _seconds(s):
    s = s.strip()
    for fmt in ("%Y-%m-%d %H:%M:%S.%f", "%Y/%m/%d %H:%M:%S.%f", "%H:%M:%S.%f", "%H:%M:%S"):
        try:
            d = datetime.strptime(s, fmt)
            return d.hour * 3600 + d.minute * 60 + d.second + d.microsecond / 1e6
        except ValueError:
            pass
    raise ValueError(f"看不懂的時間欄位:{s!r}")


def peak(wl, s, c, hw, bw):
    m = (wl > c - hw) & (wl < c + hw)
    l = (wl > c - bw) & (wl <= c - hw)
    r = (wl >= c + hw) & (wl < c + bw)
    return s[m].max() - min(s[l].min(), s[r].min())


def extract(wl, s):
    v = {k: peak(wl, s, *p) for k, p in LINES.items()}
    band = (wl >= OH_BAND[0]) & (wl <= OH_BAND[1])
    bgv = s[(wl >= OH_BG[0]) & (wl <= OH_BG[1])].mean() if OH_BG else 0.0
    v["OH 309"] = (s[band].mean() - bgv) * (OH_BAND[1] - OH_BAND[0])
    return v


# ---- 一筆錄檔 → 指標時間序列 ---------------------------------------------------------------------------
def series(path, point_s=2.0, skip=2.0, on_frac=0.5):
    """回傳 dict:t(RF on 之後秒數,每 point_s 秒的幀平均成一點)、各指標 / 參考線、參考線本身、飽和檢查。"""
    wl, t, X = load(path)
    frame_s = float(np.median(np.diff(t)))
    avg = max(1, int(round(point_s / frame_s)))
    tot = X.sum(axis=1)
    on = np.where(tot > on_frac * tot.max())[0]
    if len(on) < 3 * avg + 3:
        raise ValueError(f"{os.path.basename(path)}:電漿幀太少({len(on)})")
    off = tot < 0.05 * tot.max()
    pre = off & (np.arange(len(tot)) < on[0])
    dark = X[pre].mean(axis=0) if pre.sum() >= 3 else np.zeros(X.shape[1])
    t_on = t[on[0]]
    keep = [i for i in range(on[0], on[-1]) if t[i] - t_on >= skip and tot[i] > on_frac * tot.max()]
    keep = np.array(keep)

    sat = {}
    for k, (c, hw, _) in LINES.items():
        m = (wl > c - hw) & (wl < c + hw)
        n = int((X[keep][:, m] >= SATURATION).any(axis=1).sum())
        if n:
            sat[k] = n

    ts, vals = [], []
    for j in range(0, len(keep) - avg + 1, avg):
        idx = keep[j:j + avg]
        s = X[idx].mean(axis=0) - dark
        ts.append(t[idx].mean() - t_on)
        vals.append(extract(wl, s))
    out = {"file": os.path.basename(path), "t": np.array(ts), "frame_s": frame_s, "avg": avg,
           "rf_s": float(t[on[-1]] - t_on), "saturated": sat, "ref": np.array([v[REF] for v in vals])}
    for k in INDICATORS:
        out[k] = np.array([v[k] / v[REF] for v in vals])
    return out


# ---- 擬合 -----------------------------------------------------------------------------------------
def leak_shape(t, t_stab, tau_res):
    if tau_res <= 0:
        return np.ones_like(t)
    return 1.0 - np.exp(-(t + t_stab) / tau_res)


def _ls(t, y, tau, g):
    A = np.column_stack([np.exp(-t / tau), g])
    coef, *_ = np.linalg.lstsq(A, y, rcond=None)
    r = y - A @ coef
    return coef, float(r @ r), A, r


def _cov(A, sse, n, p, r):
    s2 = sse / max(n - p, 1)
    r1 = float(np.corrcoef(r[:-1], r[1:])[0, 1]) if n > 4 and r.std() > 0 else 0.0
    infl = (1 + r1) / (1 - r1) if 0 < r1 < 0.95 else (39.0 if r1 >= 0.95 else 1.0)   # 殘差自相關 → 有效點數變少
    return s2 * infl * np.linalg.inv(A.T @ A), r1, s2


def fit_long(t, y, t_stab, tau_res, tau_lo=2.0, tau_hi=600.0):
    """τ 自由。回傳 τ、a、c、σ_c(條件 σ 與 τ 剖面 Δχ²=1 範圍取大)、殘差自相關、τ 是否卡在邊界。"""
    g = leak_shape(t, t_stab, tau_res)
    grid = np.geomspace(tau_lo, tau_hi, 400)
    sse = np.array([_ls(t, y, tau, g)[1] for tau in grid])
    i = int(sse.argmin())
    lo, hi = math.log(grid[max(i - 1, 0)]), math.log(grid[min(i + 1, len(grid) - 1)])
    phi = (math.sqrt(5) - 1) / 2
    for _ in range(60):                                       # 黃金分割(log τ)
        x1, x2 = hi - phi * (hi - lo), lo + phi * (hi - lo)
        if _ls(t, y, math.exp(x1), g)[1] < _ls(t, y, math.exp(x2), g)[1]:
            hi = x2
        else:
            lo = x1
    tau = math.exp((lo + hi) / 2)
    (a, c), sse_min, A, r = _ls(t, y, tau, g)
    cov, r1, s2 = _cov(A, sse_min, len(t), 3, r)
    sig_cond = math.sqrt(cov[1, 1])
    infl = cov[1, 1] / (s2 * np.linalg.inv(A.T @ A)[1, 1]) if s2 > 0 else 1.0
    ok = sse <= sse_min + s2 * infl                           # τ 剖面:Δχ² ≤ 1(σ² 已含自相關放大)
    cs = [_ls(t, y, tau_k, g)[0][1] for tau_k in grid[ok]] or [c]
    sig_prof = (max(cs) - min(cs)) / 2
    return {"tau": tau, "a": float(a), "c": float(c), "sigma_c": float(max(sig_cond, sig_prof)),
            "sigma_c_cond": sig_cond, "sigma_c_profile": float(sig_prof), "r1": r1, "n": len(t),
            "rms": math.sqrt(s2), "tau_at_edge": bool(i in (0, len(grid) - 1))}


def fit_short(t, y, tau, t_stab, tau_res):
    g = leak_shape(t, t_stab, tau_res)
    (a, c), sse, A, r = _ls(t, y, tau, g)
    cov, r1, s2 = _cov(A, sse, len(t), 2, r)
    return {"tau": tau, "a": float(a), "c": float(c), "sigma_c": float(math.sqrt(cov[1, 1])), "r1": r1,
            "n": len(t), "rms": math.sqrt(s2), "tau_at_edge": False}


def tau_res_of(args):
    if args.tau_res is not None:
        return args.tau_res
    return args.pressure * args.volume / (args.flow * 0.760) * 60.0     # 1 sccm = 0.760 Torr·L/min


# ---- 判定 -----------------------------------------------------------------------------------------
def judge(fits, base, calib=None, mode="short"):
    """每個指標的 Δ = c − c₀、z、(有校正時)換算漏率;再依 主判 / O / OH / Hα 的組合標註類型。"""
    rows, z = {}, {}
    for k in INDICATORS:
        f, b = fits[k], base["indicators"][k]
        d = f["c"] - b["c0"]
        cal = (calib or {}).get("indicators", {}).get(k, {}).get(mode)
        sd = cal["sigma_run"] if cal and cal.get("sigma_run") else math.hypot(f["sigma_c"], b["sigma_c0"])
        z[k] = d / sd if sd > 0 else 0.0
        significant = cal and cal.get("k") and cal.get("k_se") and cal["k"] / cal["k_se"] >= 3   # 校正斜率 ≥ 3σ 才換算
        rows[k] = {"delta": d, "rel": d / b["c0"] if b["c0"] else float("nan"), "z": z[k], "sigma": sd,
                   "leak_mtorr_min": d / cal["k"] if significant else None}
    p = rows[PRIMARY]
    spec = (calib or {}).get("spec_mtorr_min", 1.0)
    leak = p["leak_mtorr_min"]
    if leak is not None and leak >= spec:
        verdict = "ALARM"
    elif z[PRIMARY] >= 5 or (leak is not None and leak >= 0.5 * spec):
        verdict = "WARNING"
    else:
        verdict = "PASS"
    up = verdict != "PASS"
    o_up = max(z["O 777"], z["O 844"]) >= 3
    w_up = max(z["OH 309"], z["Ha 656"]) >= 5
    # O 沒動要算數,得先證明「照校正,這個漏率下 O 應該要 ≥ 3σ」;否則只是 O 不夠靈敏
    o_should_show = False
    for o in ("O 777", "O 844"):
        oc = (calib or {}).get("indicators", {}).get(o, {}).get(mode, {})
        if leak and oc.get("k") and oc.get("k_se") and oc.get("sigma_run") and oc["k"] / oc["k_se"] >= 3:
            o_should_show |= oc["k"] * leak / oc["sigma_run"] >= 3
    return {"verdict": verdict, "kind": kind_of(up, o_up, w_up, o_should_show), "rows": rows, "spec": spec}


def kind_of(up, o_up, w_up, o_should_show):
    """o_should_show:依 O 自己的校正 k,主判推得的漏率會讓 O 上升 ≥ 3σ_run。"""
    if GAS == "ar":
        if up and o_up:
            return "大氣漏氣(N₂ 與 O 一起上升)"
        if up:
            return ("N₂ 上升但 O 沒動,而依校正這個漏率下 O 應該看得到 → 不像大氣:查 N₂ 管路 / purge"
                    if o_should_show else "N₂ 上升、O 沒動(O 未校正,或這個漏率下 O 本來就看不到)")
    else:   # n2:NO 只說明「多了 O」,來源要排查(文件 §3.6)
        if up and o_up:
            return "大氣漏氣(NO 與 O 一起上升)"
        if up and w_up:
            return "NO 與 OH / Hα 一起上升、O 沒動 → 可能是水氣(H₂O 也會產生 NO);PM 開腔後先當釋氣,重跑一次再判"
        if up:
            return ("NO 上升但 O 沒動,而依校正這個漏率下 O 應該看得到 → 不像大氣:先查 N₂O 閥內漏、N₂ 氣源(§3.6)"
                    if o_should_show else "多出來的 O 進到腔體(大氣、N₂O 閥內漏或 N₂ 氣源雜質):照 §3.6 排查")
    if w_up:
        return "只有 OH / Hα 上升 → 水氣釋出(PM 開腔後常見),不是漏"
    return "無漏"


# ---- 輸出 -----------------------------------------------------------------------------------------
def fit_all(S, args, tau_from=None):
    tr = tau_res_of(args)
    out = {}
    for k in INDICATORS:
        if tau_from is None:
            out[k] = fit_long(S["t"], S[k], args.t_stab, tr)
        else:
            out[k] = fit_short(S["t"], S[k], tau_from["indicators"][k]["tau"], args.t_stab, tr)
    return out


def print_fits(S, fits, args):
    print(f"\n{S['file']}:RF {S['rf_s']:.0f} s、幀間隔 {S['frame_s']:.2f} s、每 {S['avg']} 幀一點 → {len(S['t'])} 點;"
          f"τ_res = {tau_res_of(args):.1f} s、t_stab = {args.t_stab:.0f} s;{REF} 平均 {S['ref'].mean():.0f}")
    if S["saturated"]:
        print("  !! 飽和(有 ≥ 60000 的像素的點數):" + "、".join(f"{k} {n}" for k, n in S["saturated"].items())
              + f" → 縮短積分時間或改用 {ALT_REF} 當參考")
    print(f"  {'指標 / ' + REF:14s} {'τ (s)':>8s} {'a(殘留)':>11s} {'c(漏氣底)':>11s} {'σ_c':>10s} {'a/c':>7s} {'r1':>5s}")
    for k in INDICATORS:
        f = fits[k]
        edge = " τ卡邊界" if f["tau_at_edge"] else ""
        ac = f["a"] / f["c"] if f["c"] else float("nan")
        print(f"  {k:14s} {f['tau']:8.1f} {f['a']:11.4g} {f['c']:11.4g} {f['sigma_c']:10.3g} {ac:7.2f} {f['r1']:5.2f}{edge}")


def print_judge(J):
    print(f"\n  判定:{J['verdict']}   類型:{J['kind']}   (規格 {J['spec']} mTorr/min)")
    print(f"  {'指標':10s} {'Δ = c − c₀':>12s} {'相對':>8s} {'z':>7s} {'換算漏率':>12s}")
    for k, r in J["rows"].items():
        lk = f"{r['leak_mtorr_min']:.2f} mT/min" if r["leak_mtorr_min"] is not None else "—"
        print(f"  {k:10s} {r['delta']:12.4g} {100 * r['rel']:+7.1f}% {r['z']:7.1f} {lk:>12s}")


def plot(S, fits, args, png, title=""):
    try:
        import matplotlib
        matplotlib.use("Agg")
        import matplotlib.pyplot as plt
    except ImportError:
        print("  (沒有 matplotlib,略過圖)")
        return
    plt.rcParams["font.sans-serif"] = ["Microsoft JhengHei", "Noto Sans CJK TC", "DejaVu Sans"]
    plt.rcParams["axes.unicode_minus"] = False
    fig, axes = plt.subplots(2, 3, figsize=(13, 7), sharex=True)
    tt = np.linspace(0, S["t"].max(), 300)
    g = leak_shape(tt, args.t_stab, tau_res_of(args))
    for ax, k in zip(axes.flat, INDICATORS):
        f = fits[k]
        ax.plot(S["t"], S[k], "o", ms=3, color="#4a6fa5", label="實測")
        ax.plot(tt, f["a"] * np.exp(-tt / f["tau"]) + f["c"] * g, color="#c0392b", label="擬合")
        ax.plot(tt, f["c"] * g, "--", color="#7f8c8d", label="漏氣項 c·g(t)")
        ax.set_title(f"{k} / {REF}   τ = {f['tau']:.0f} s")
        ax.grid(alpha=0.3)
    for ax in axes[1]:
        ax.set_xlabel("RF on 之後(s)")
    axes[0, 0].legend(fontsize=8)
    fig.suptitle(title or S["file"])
    fig.tight_layout()
    fig.savefig(png, dpi=120)
    print(f"  圖:{png}")


# ---- 子命令 ---------------------------------------------------------------------------------------
def _read_for_gas(p, what):
    d = _read(p)
    g = d.get("gas", "ar")
    if g != GAS:
        sys.exit(f"{what} {p} 是 --gas {g} 做的,這次是 --gas {GAS}:不能混用")
    return d


def cmd_long(args):
    S = series(args.csv, args.point_s, args.skip)
    fits = fit_all(S, args)
    print_fits(S, fits, args)
    if args.baseline:
        J = judge(fits, _read_for_gas(args.baseline, "基準"),
                  _read_for_gas(args.calib, "校正") if args.calib else None, "long")
        print_judge(J)
    if args.out:
        base = {"gas": GAS, "source": S["file"], "made": datetime.now().isoformat(timespec="seconds"),
                "params": {"t_stab": args.t_stab, "tau_res": tau_res_of(args), "point_s": args.point_s, "skip": args.skip,
                           "pressure_torr": args.pressure, "volume_l": args.volume, "flow_sccm": args.flow,
                           "wl_shift_nm": args.wl_shift},
                "indicators": {k: {"tau": f["tau"], "a": f["a"], "c0": f["c"], "sigma_c0": f["sigma_c"]}
                               for k, f in fits.items()}}
        with open(args.out, "w", encoding="utf-8") as fo:
            json.dump(base, fo, ensure_ascii=False, indent=2)
        print(f"  基準:{args.out}")
    if args.plot:
        plot(S, fits, args, args.plot, f"長版 {S['file']}")


def cmd_short(args):
    base = _read_for_gas(args.baseline, "基準")
    S = series(args.csv, args.point_s, args.skip)
    fits = fit_all(S, args, tau_from=base)
    print_fits(S, fits, args)
    print(f"  基準:{base['source']}({base['made']})")
    J = judge(fits, base, _read_for_gas(args.calib, "校正") if args.calib else None, "short")
    print_judge(J)
    if args.plot:
        plot(S, fits, args, args.plot, f"短版 {S['file']}")


def _source(r):
    """計畫檔的 source 欄:none(沒有刻意的漏:DV 關、接頭鎖緊)、dv(洩漏閥)、vcr(擰鬆進氣側接頭)。
    沒有這一欄時 dv = 0 當 none、其他當 dv(和 Ar 版的計畫檔相容)。"""
    s = (r.get("source") or "").strip().lower()
    if s:
        if s not in ("none", "dv", "vcr"):
            raise ValueError(f"{r['file']}:source 只能是 none / dv / vcr,不是 {s!r}")
        return s
    return "none" if float(r.get("dv") or 0) == 0 else "dv"


def cmd_calib(args):
    """計畫檔欄位:file,mode,source,dv,ror_mtorr_min(mode = long / short;source 見 _source,可省略)。
    基準 = 第一列 mode=long、source=none。每個指標、每個 mode、每個漏源:k = Δc / ΔROR(過原點最小平方,
    ΔROR = ROR − source=none 各列 ROR 的平均);σ_run = source=none 各筆 c 的 SD。
    判定用的 k 取各漏源裡最小的(最保守);偵測下限 3σ_run / k。"""
    folder = os.path.dirname(os.path.abspath(args.csv))
    with open(args.csv, encoding="utf-8-sig") as f:
        plan = [r for r in csv.DictReader(f)]
    for r in plan:
        r["_src"] = _source(r)
    first = next(r for r in plan if r["mode"].strip() == "long" and r["_src"] == "none")
    path = lambda r: r["file"] if os.path.isabs(r["file"]) else os.path.join(folder, r["file"])
    base_fits = fit_all(series(path(first), args.point_s, args.skip), args)
    base = {"source": first["file"], "made": "", "indicators": {
        k: {"tau": f["tau"], "c0": f["c"], "sigma_c0": f["sigma_c"]} for k, f in base_fits.items()}}
    ror0 = np.mean([float(r["ror_mtorr_min"]) for r in plan if r["_src"] == "none" and r["ror_mtorr_min"].strip()])

    res = []
    for r in plan:
        m = r["mode"].strip()
        S = series(path(r), args.point_s, args.skip)
        fits = fit_all(S, args, tau_from=None if m == "long" else base)
        res.append((r, m, fits))
        print(f"{r['file']:>28s} {m:5s} {r['_src']:4s} DV {float(r.get('dv') or 0):5.0f} ROR {r['ror_mtorr_min']:>7s}  "
              + "  ".join(f"{k} {fits[k]['c']:.4g}" for k in INDICATORS[:3]))

    out = {"gas": GAS, "spec_mtorr_min": args.spec, "ror_none": float(ror0), "baseline": first["file"], "indicators": {}}
    print(f"\n無漏(source=none)的 ROR(腔體本身,含釋氣)= {ror0:.2f} mTorr/min;k 用 ΔROR = ROR − {ror0:.2f}")
    for k in INDICATORS:
        out["indicators"][k] = {}
        for m in ("long", "short"):
            rows = [(r["_src"], float(r["ror_mtorr_min"]) - ror0, f[k]["c"] - base["indicators"][k]["c0"])
                    for r, mm, f in res if mm == m and r["ror_mtorr_min"].strip()]
            zero = [d for src, x, d in rows if src == "none"]
            if len(zero) < 2:
                continue
            sr = float(np.std(zero, ddof=1))
            by = {}
            for src in ("dv", "vcr"):
                pos = [(x, d) for s_, x, d in rows if s_ == src and x > 0]
                if len(pos) < 2:
                    continue
                x, d = np.array(pos).T
                kk = float((x @ d) / (x @ x))
                k_se = float(math.sqrt(((d - kk * x) @ (d - kk * x)) / max(len(x) - 1, 1) / (x @ x)))
                by[src] = {"k": kk, "k_se": k_se, "n": len(x), "lod_mtorr_min": 3 * sr / kk if kk > 0 else None}
            if not by:
                continue
            use = min((s_ for s_ in by if by[s_]["k"] > 0), key=lambda s_: by[s_]["k"], default=next(iter(by)))
            out["indicators"][k][m] = {"k": by[use]["k"], "k_se": by[use]["k_se"], "k_source": use,
                                       "sigma_run": sr, "n0": len(zero), "lod_mtorr_min": by[use]["lod_mtorr_min"],
                                       "by_source": by}
            for src, b in by.items():
                lod = f"{b['lod_mtorr_min']:.2f}" if b["lod_mtorr_min"] is not None else "—"
                mark = " ← 判定用" if src == use else ""
                print(f"  {k:8s} {m:5s} {src:3s} k = {b['k']:.4g} ± {b['k_se']:.2g} /(mTorr/min)  σ_run {sr:.3g} "
                      f"(n={len(zero)})  偵測下限 3σ = {lod} mTorr/min{mark}")
            if len(by) == 2 and by["dv"]["k"] > 0:
                print(f"  {'':8s} {m:5s} k_vcr / k_dv = {by['vcr']['k'] / by['dv']['k']:.2f}(漏點位置效應)")
    if args.out:
        with open(args.out, "w", encoding="utf-8") as fo:
            json.dump(out, fo, ensure_ascii=False, indent=2)
        print(f"校正:{args.out}")


def _read(p):
    with open(p, encoding="utf-8") as f:
        return json.load(f)


# ---- 自我測試:合成光譜 → 寫成錄檔格式 → 跑 long / short / calib -------------------------------------------------
def _synth(path, leak, resid, tau, rf_s, args, seed, frame_s=0.46, pre_s=5.0):
    """合成一筆錄檔。主判 / 參考 = resid·e^(−t/τ) + leak·g(t);其他指標按固定比例跟著走。"""
    rng = np.random.default_rng(seed)
    wl = np.arange(179.80, 880.0, 0.3823)
    tr = tau_res_of(args)
    n = int((pre_s + rf_s + 3) / frame_s)
    ref0 = 30000.0
    with open(path, "w", encoding="utf-8-sig", newline="") as f:
        w = csv.writer(f)
        w.writerow(["WaveLength"] + [f"{x:.4f}" for x in wl])
        for i in range(n):
            ts = i * frame_s
            t = ts - pre_s
            s = 50 + rng.normal(0, 3, wl.size)
            if 0 <= t <= rf_s:
                ref = ref0 * (1 + 0.01 * rng.normal())
                g = 1 - math.exp(-(t + args.t_stab) / tr)
                y = resid * math.exp(-t / tau) + leak * g            # 主判 / 參考
                o = leak * g + 0.3 * resid * math.exp(-t / tau)
                amp = {REF: ref, ALT_REF: 0.8 * ref, PRIMARY: y * ref, PARTNER: 0.6 * y * ref,
                       "O 777": 0.25 * o * ref, "O 844": 0.15 * o * ref, "Ha 656": 0.002 * ref}
                if GAS == "n2":
                    amp["N2 337"] = 1.5 * ref
                for k, a in amp.items():
                    c = LINES[k][0] + 0.1
                    s += a * np.exp(-0.5 * ((wl - c) / 0.25) ** 2) * (1 + 0.01 * rng.normal())
                oh = 0.003 * ref
                s += oh * ((wl > OH_BAND[0] + 0.3) & (wl < OH_BAND[1] - 0.3)) * (1 + 0.02 * rng.normal())
                s += 2000 + rng.normal(0, 15, wl.size)                # 連續背景 + 散粒雜訊
            hh, rem = divmod(36000 + ts, 3600)
            mm, ss = divmod(rem, 60)
            w.writerow([f"{int(hh):02d}:{int(mm):02d}:{ss:06.3f}"] + [f"{x:.4f}" for x in s])


def cmd_selftest(args):
    d = tempfile.mkdtemp(prefix=f"leakcheck_{GAS}_")
    tau, resid, leak0, k = 45.0, 0.08, 0.010, 0.004            # 每 mTorr/min(完全混合的漏)讓主判 / 參考 +0.004
    eff_dv = 0.5 if GAS == "n2" else 1.0                       # N₂ 版:DV 在泵附近,同樣的 ΔROR 只有一半混進電漿(§4)
    print(f"[{GAS}] 合成條件:{PRIMARY} / {REF}:殘留 a = {resid}、τ = {tau} s、無漏底 c₀ = {leak0}、"
          f"k = {k}/(mTorr/min)(VCR,完全混合)、DV 效率 {eff_dv}、τ_res = {tau_res_of(args):.1f} s")
    plan = [("long_none.csv", "long", "none", 0, 0.5, 0.0, 1)]
    rows = [("none", 0, 0.5)] * 3 + [("dv", 50, 0.52), ("dv", 100, 1.5), ("dv", 150, 3.0), ("dv", 200, 6.5)]
    if GAS == "n2":
        rows += [("vcr", 0, 1.5), ("vcr", 0, 3.0), ("vcr", 0, 6.5)]
    for i, (src, dv, ror) in enumerate(rows):
        plan.append((f"short_{i}_{src}{dv}.csv", "short", src, dv, ror, ror - 0.5, 10 + i))
    for name, m, src, dv, ror, dror, seed in plan:
        eff = eff_dv if src == "dv" else 1.0
        _synth(os.path.join(d, name), leak0 + k * eff * dror, resid * (0.7 + 0.1 * (seed % 5)), tau,
               120 if m == "long" else 30, args, seed)
    with open(os.path.join(d, "plan.csv"), "w", encoding="utf-8", newline="") as f:
        w = csv.writer(f)
        w.writerow(["file", "mode", "source", "dv", "ror_mtorr_min"])
        for name, m, src, dv, ror, *_ in plan:
            w.writerow([name, m, src, dv, ror])

    S = series(os.path.join(d, "long_none.csv"), args.point_s, args.skip)
    fits = fit_all(S, args)
    print_fits(S, fits, args)
    f = fits[PRIMARY]
    assert abs(f["tau"] - tau) / tau < 0.25, f"長版 τ {f['tau']:.1f} 偏離 {tau}"
    assert abs(f["c"] - leak0) < max(3 * f["sigma_c"], 0.1 * leak0), f"長版 c {f['c']:.4g} 偏離 {leak0}"

    args.csv, args.out = os.path.join(d, "plan.csv"), os.path.join(d, "calib.json")
    cmd_calib(args)
    cal = _read(args.out)["indicators"][PRIMARY]["short"]
    assert abs(cal["by_source"]["dv"]["k"] - k * eff_dv) / (k * eff_dv) < 0.15, f"短版 k_dv {cal['by_source']['dv']['k']:.4g}"
    if GAS == "n2":
        assert abs(cal["by_source"]["vcr"]["k"] - k) / k < 0.15, f"短版 k_vcr {cal['by_source']['vcr']['k']:.4g} 偏離 {k}"
        assert cal["k_source"] == "dv", f"判定用的 k 應取較小的 dv,實際 {cal['k_source']}"

    base = {"gas": GAS, "source": "long_none.csv", "made": "selftest", "indicators": {
        kk: {"tau": ff["tau"], "a": ff["a"], "c0": ff["c"], "sigma_c0": ff["sigma_c"]} for kk, ff in fits.items()}}
    for dror, want in ((0.0, "PASS"), (1.5, "ALARM")):           # 以 DV 的效率漏 1.5 mTorr/min
        p = os.path.join(d, f"check_{dror}.csv")
        _synth(p, leak0 + k * eff_dv * dror, resid, tau, 30, args, 99)
        S2 = series(p, args.point_s, args.skip)
        J = judge(fit_all(S2, args, tau_from=base), base, _read(args.out), "short")
        print_judge(J)
        assert J["verdict"] == want, f"ΔROR {dror}:判 {J['verdict']},應為 {want}"
    print(f"\nselftest [{GAS}] 通過(暫存 {d})")


def utf8_console():
    """Windows 中文版的主控台、管線與重導預設 cp950,印不出 ₀、τ、≈ 這些字元,print 到一半就中斷。
    一律改用 UTF-8 輸出;真正的主控台視窗本來就走 Unicode API,不受影響。"""
    for stream in (sys.stdout, sys.stderr):
        if (stream.encoding or "").lower().replace("-", "") != "utf8":
            stream.reconfigure(encoding="utf-8", errors="replace")


def main():
    utf8_console()
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)
    for name in ("long", "short", "calib", "selftest"):
        p = sub.add_parser(name)
        if name != "selftest":
            p.add_argument("csv")
        p.add_argument("--point-s", type=float, default=2.0, help="每點平均幾秒的幀(預設 2 s;依實際幀間隔換成幀數)")
        p.add_argument("--skip", type=float, default=2.0, help="RF on 後丟掉的秒數(起輝暫態,預設 2)")
        p.add_argument("--t-stab", type=float, default=20.0, help="節流閥到設定壓力 → RF on 的秒數(預設 20)")
        p.add_argument("--pressure", type=float, default=1.0, help="Torr(預設 1)")
        p.add_argument("--volume", type=float, default=60.0, help="腔體容積 L(預設 60,由 ROR 推得)")
        p.add_argument("--gas", choices=sorted(GASES), default="ar", help="測漏氣體:ar(純 Ar 版)或 n2(N₂ 版),決定參考線與指標")
        p.add_argument("--wl-shift", type=float, default=0.0, help="加到所有取線中心的 nm(對齊當天的波長軸,預設 0)")
        p.add_argument("--flow", type=float, default=300.0, help="製程氣體 sccm(預設 300)")
        p.add_argument("--tau-res", type=float, default=None, help="直接指定 τ_res(秒),覆蓋 P·V/Q")
        p.add_argument("--plot", default=None)
        p.add_argument("--out", default=None)
        p.add_argument("--baseline", default=None)
        p.add_argument("--calib", default=None)
        p.add_argument("--spec", type=float, default=1.0, help="漏率規格 mTorr/min(預設 1)")
    args = ap.parse_args()
    use_gas(args.gas, args.wl_shift)
    if args.cmd == "short" and not args.baseline:
        ap.error("short 需要 --baseline(當天長版的 baseline.json)")
    {"long": cmd_long, "short": cmd_short, "calib": cmd_calib, "selftest": cmd_selftest}[args.cmd](args)


if __name__ == "__main__":
    main()
