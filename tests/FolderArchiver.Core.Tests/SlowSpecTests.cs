using Xunit;

namespace FolderArchiver.Tests;

/// 慢层：**非线性**规格（符号×符号 / 符号除数），走 Z3 的 QF_NRA（nlsat，可判定）。
/// 这些是“更贴近原始数学”的版本：成本是真正的 files×tau + k×frame，卷数是 ⌈total/cap⌉ 且 cap 也是符号。
///
/// 平时不跑（fast 层用线性引理覆盖同样的结论方向）：
///   dotnet test --filter Category!=slow     ← 日常
///   dotnet test --filter Category=slow      ← tag / nightly / 手动
///
/// 注意：QF_NRA 里没有 Int，所以数值用 Real 表达（判等时写 1 / 4 也按 Real 比较）。
[Trait("Category", "slow")]
public class SlowSpecTests
{
    const int SoftMs = 60000, HardSec = 90;

    [Fact] // 非线性 argmin：任意 files/frame/tau，选中的车道必须是“首个最便宜”
    public void BestK_NonlinearCost_ReturnsFirstMinimizer() =>
        Z3.Prove("slow-bestk-nonlinear", """
(set-logic QF_NRA)
(declare-const files Real)
(declare-const frame Real)
(declare-const t1 Real)
(declare-const t2 Real)
(declare-const t4 Real)
(assert (and (> files 0) (> frame 0) (>= t1 t2) (>= t2 t4) (> t4 0)))
(define-fun c1 () Real (+ (* files t1) frame))
(define-fun c2 () Real (+ (* files t2) (* 2 frame)))
(define-fun c4 () Real (+ (* files t4) (* 4 frame)))
(define-fun best () Real (ite (<= c1 c2) (ite (<= c1 c4) 1 4) (ite (<= c2 c4) 2 4)))
(assert (or (and (= best 1) (or (< c2 c1) (< c4 c1)))
            (and (= best 2) (or (< c1 c2) (< c4 c2)))
            (and (= best 4) (or (< c1 c4) (< c2 c4)))))
(check-sat)
""", SoftMs, HardSec);

    [Fact] // 卷数定义在 cap 也是符号时依然自洽：不会同时满足“覆盖得住”和“覆盖不住”
    public void VolumeCount_WithSymbolicCap_IsConsistent() =>
        Z3.Prove("slow-volume-count", """
(set-logic QF_NRA)
(declare-const total Real)
(declare-const cap Real)
(declare-const n Real)
(assert (and (>= total 0) (> cap 0) (>= n 0)))
(assert (and (<= total (* n cap)) (> total (* (- n 1) cap))))
(assert (or (> total (* n cap)) (<= total (* (- n 1) cap))))
(check-sat)
""", SoftMs, HardSec);

    [Fact] // 成本差 (cost2-cost1) 随文件数单调下降：文件越多，双车道越占优（不会反转）
    public void CostAdvantage_OfMoreLanes_IsMonotoneInFiles() =>
        Z3.Prove("slow-cost-crossing", """
(set-logic QF_NRA)
(declare-const f1 Real)
(declare-const f2 Real)
(declare-const frame Real)
(declare-const t1 Real)
(declare-const t2 Real)
(assert (and (> f2 f1) (> f1 0) (> frame 0) (> t1 t2) (> t2 0)))
(define-fun d1 () Real (+ (* f1 (- t2 t1)) frame))   ; f1 时 cost2-cost1
(define-fun d2 () Real (+ (* f2 (- t2 t1)) frame))   ; f2 > f1 ⇒ 应该更小
(assert (and (< d1 0) (>= d2 0)))
(check-sat)
""", SoftMs, HardSec);
}
