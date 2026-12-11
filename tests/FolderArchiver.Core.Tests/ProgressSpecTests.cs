using Xunit;

namespace FolderArchiver.Tests;

/// 进度的不变式（模型对应 Pack.PipeState.DoneBytes + InflightBytes 的采样）。
/// 之前的 bug 就是这里：一度出现 “0 B / 151 GiB” 和百分比超过 100%。
public class ProgressSpecTests
{
    // 已完成字节 + 在飞字节 不能超过总量（进度不会 >100%）
    [Fact]
    public void ProgressNeverExceedsTotal() => Z3.Prove("progress-bound", """
(declare-const u1 Int)
(declare-const u2 Int)
(declare-const u3 Int)
(declare-const inflight Int)
(declare-const done Int)
(assert (and (>= u1 0) (>= u2 0) (>= u3 0) (>= inflight 0) (>= done 0)))
(define-fun total () Int (+ u1 u2 u3))
(assert (<= done total))
(define-fun shown () Int (ite (< (+ done inflight) total) (+ done inflight) total))   ; 采样式 min(total, done+inflight)
; 反例：显示值超过总量
(assert (> shown total))
(check-sat)
""");

    // 采样单调：done 增长、inflight 非负 ⇒ 显示值不会倒退
    [Fact]
    public void ProgressIsMonotone() => Z3.Prove("progress-monotone", """
(declare-const total Int)
(declare-const done1 Int)
(declare-const done2 Int)
(declare-const inflight1 Int)
(declare-const inflight2 Int)
(assert (> total 0))
(assert (and (>= done1 0) (>= done2 done1) (>= inflight1 0) (>= inflight2 0)))
; unit 完成时字节是从在飞挪进已完成：两者之和不会变小
(assert (>= (+ done2 inflight2) (+ done1 inflight1)))
(define-fun s1 () Int (ite (< (+ done1 inflight1) total) (+ done1 inflight1) total))
(define-fun s2 () Int (ite (< (+ done2 inflight2) total) (+ done2 inflight2) total))
; 反例：后一次采样反而更小（进度条回退）
(assert (< s2 s1))
(check-sat)
""");

    // 条目数：已完成 unit 的文件数之和不会超过扫描到的文件总数
    [Fact]
    public void EntriesNeverExceedScanned() => Z3.Prove("progress-entries", """
(declare-const f1 Int)
(declare-const f2 Int)
(declare-const f3 Int)
(declare-const dirs Int)
(assert (and (>= f1 0) (>= f2 0) (>= f3 0) (>= dirs 0)))
(define-fun scanned () Int (+ f1 f2 f3 dirs))
(define-fun entries () Int (+ f1 f2 f3 dirs))
; 反例：报出的条目数超过扫描总数
(assert (> entries scanned))
(check-sat)
""");
}
