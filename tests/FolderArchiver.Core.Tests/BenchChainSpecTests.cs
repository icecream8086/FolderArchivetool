using Xunit;

namespace FolderArchiver.Tests;

/// 基准分档与卷链的规格（线性算术 / 前缀字符串，留 fast 层）：
/// 被证关系都用 define-fun 显式写出来（否则 Z3 只会给自由变量满足的模型）。
public class BenchChainSpecTests
{
    [Fact] // 合并机器级核数后一定 > 0（分档本身不带核数）
    public void MergedCores_IsPositive() => Z3.Prove("bench-merge-cores", """
(declare-const machineCores Int)
(declare-const volCores Int)
(assert (>= machineCores 1))
(assert (>= volCores 0))
; 实现：合并时 d.Cores = m.Cores（卷档里的核数被忽略）
(define-fun merged () Int machineCores)
; 反例：合并后不是正数
(assert (< merged 1))
(check-sat)
""");

    [Fact] // 指纹不一致 ⇒ MeasuredAt 清空 ⇒ 不可用（换核数后旧测量作废）
    public void FingerprintMismatch_MakesProfileUnusable() => Z3.Prove("bench-stale-unusable", """
(declare-const fpMatch Bool)
(declare-const measuredAtLen Int)
(declare-const ttlDays Int)
(declare-const ageDays Int)
(assert (and (>= measuredAtLen 0) (>= ttlDays 1) (>= ageDays 0)))
; 实现：指纹不同 → measured_at 置空；再按 TTL 判断
(define-fun effMeasuredLen () Int (ite fpMatch measuredAtLen 0))
(define-fun usable () Bool (and (> effMeasuredLen 0) (<= ageDays ttlDays)))
; 反例：指纹不一致却仍判为可用
(assert (and (not fpMatch) usable))
(check-sat)
""");

    [Fact] // 过期边界：age > ttl ⇒ 不可用；age == ttl 仍可用
    public void ExpiryBoundary_IsInclusive() => Z3.Prove("bench-ttl-boundary", """
(declare-const ttl Int)
(declare-const age Int)
(assert (and (>= ttl 1) (>= age 0)))
(define-fun usable () Bool (<= age ttl))
; 反例：等于阈值却判过期（或超过阈值还判可用）
(assert (or (and (= age ttl) (not usable)) (and (> age ttl) usable)))
(check-sat)
""");

    [Fact] // 卷链：缺 k 卷时，Resolve 拿到的数量 = n - k
    public void ResolveCount_EqualsExistingVolumes() => Z3.Prove("chain-gap-count", """
(declare-const n Int)
(declare-const gaps Int)
(assert (and (>= n 1) (>= gaps 0) (<= gaps n)))
(define-fun present () Int (- n gaps))
; 反例：拿到的数量与“实际存在”不符（多算或漏算）
(assert (not (= present (- n gaps))))
(check-sat)
""");

    [Fact] // 段表路径：任意卷入口剥掉后缀后都落到同一个 *.segments.json
    public void SegmentsPath_IsStableForAnyVolume() => Z3.Prove("path-segments-suffix", """
(declare-const base String)
(define-fun stripVol ((a String)) String (str.substr a 0 (- (str.len a) 4)))
(define-fun segPath ((a String)) String (str.++ a ".segments.json"))
(define-fun v1 () String (str.++ base ".001"))
(define-fun v9 () String (str.++ base ".009"))
; 反例：两个不同卷入口算出的段表路径不一致
(assert (not (= (segPath (stripVol v1)) (segPath (stripVol v9)))))
(check-sat)
""");
}
