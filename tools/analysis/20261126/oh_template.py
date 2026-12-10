"""11/26 DV 測試的 OH 306–310 nm,用 11/28 的同一套 N₂ 模板扣法(20261128/o2_traces.py)重算。

用法: python3 -I oh_template.py [錄檔資料夾]      預設 /mnt/c/DualOES/202611/26
讀檔、N₂ 模板(頭幀 N₂ 突波,DV 0–200)、OH 抽法、平台 15–38 s 全部借用 o2_traces.py。
另外列 305.6–308.0 窗(建議窗;左 302.5–304.6、右 316.7–317.6)/ Ar,這段 N₂ 2+ 沒有貢獻。
"""
import contextlib, io, os, runpy, statistics as st, sys

D = sys.argv[1] if len(sys.argv) > 1 else "/mnt/c/DualOES/202611/26"
argv, sys.argv = sys.argv, [os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "20261128", "o2_traces.py"), D]
with contextlib.redirect_stdout(io.StringIO()):
    g = runpy.run_path(sys.argv[0], run_name="lib")
sys.argv = argv
steps, line = g["steps"], g["line"]


def win(s):
    return [line(s["X"][i], (305.6, 308.0), (302.5, 304.6), (316.7, 317.6))[0] / s["F"][i]["ar"] * 1e3 for i in s["plat"]]


def m(xs):
    return st.mean(xs), st.stdev(xs)


print("== 每步平台(亮起後 15–38 s);OH = 扣 N₂ 模板後 305.3–309.6 面積;建議窗 = 305.6–308.0 / Ar ×1e3")
print(f"{'#':>2} {'錄檔':10s} {'DV':7s} {'幀':>3s} {'OH':>7s} {'σ':>5s} {'OH/Ar':>7s} {'窗/Ar':>7s} {'σ':>5s} {'N357/Ar':>8s} {'k_N2':>7s} {'尾幀OH':>7s}")
rows = []
for k, s in enumerate(steps, 1):
    oh, ohs = m(s["P"]["OH 309"])
    w, ws = m(win(s))
    n = st.mean(a / b for a, b in zip(s["P"]["n357"], s["P"]["ar"]))
    oa = st.mean(a / b for a, b in zip(s["P"]["OH 309"], s["P"]["ar"]))
    tail = s["F"][s["on"][-1]]["OH 309"]
    rows.append(dict(dv=s["dv"], oh=oh, ohs=ohs, w=w, ws=ws, n=n))
    print(f"{k:2d} {s['name']} {s['dv']:7s} {len(s['plat']):3d} {oh:7.1f} {ohs:5.1f} {1e3 * oa:7.3f} {w:7.3f} {ws:5.3f} "
          f"{1e3 * n:8.2f} {st.mean(s['P']['kN2']):7.4f} {tail:7.0f}")

print("\n== DV 500 各步對最後一個 DV 400 步(位置 12);σ = 基準步幀間標準差")
b = rows[11]
for k in range(12, len(rows)):
    r = rows[k]
    print(f"位置 {k + 1:2d} {r['dv']}: OH ×{r['oh'] / b['oh']:.2f} {(r['oh'] - b['oh']) / b['ohs']:+.1f}σ   "
          f"建議窗 {(r['w'] - b['w']) / b['ws']:+.1f}σ   N357/Ar ×{r['n'] / b['n']:.2f}")
print("\n== DV 400 對 DV 300、DV 300 對 DV 200(各取組平均,σ = 前一組各步幀間 σ 的平均)")
for hi, lo in (("DV=400", "DV=300"), ("DV=300", "DV=200"), ("DV=200", "DV=0")):
    H = [r for r in rows if r["dv"] == hi]; L = [r for r in rows if r["dv"] == lo]
    dh, dl = st.mean(r["oh"] for r in H), st.mean(r["oh"] for r in L)
    print(f"{hi} vs {lo}: OH {dh:6.1f} vs {dl:6.1f}  {(dh - dl) / st.mean(r['ohs'] for r in L):+.1f}σ   "
          f"建議窗 {(st.mean(r['w'] for r in H) - st.mean(r['w'] for r in L)) / st.mean(r['ws'] for r in L):+.1f}σ")
