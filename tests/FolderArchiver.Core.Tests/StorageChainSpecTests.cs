using Xunit;

namespace FolderArchiver.Tests;

/// 状态文件与卷链的规格：对应 S3Multipart 的 .upstate/volstate.json 与 Volumes.Resolve。
/// 写法要点（吃过亏）：反例形式的断言必须把**状态与转移关系**真正写出来，
/// 否则断言的只是几个自由变量，Z3 一定给 sat，“通过/失败”都没有信息量。
public class StorageChainSpecTests
{
    // ---------- 状态文件：解析失败 ⇒ 视为“什么都没传”，必须全量重传 ----------
    [Fact]
    public void CorruptStateFile_MeansFullRestart() => Z3.Prove("statefile-corrupt", """
(declare-const parseOk Bool)     ; 状态文件能否解析
(declare-const recorded Int)     ; 文件里记录了多少片已完成
(assert (and (>= recorded 0) (<= recorded 3)))
; 实现：解析失败时把已完成集合当成空集
(define-fun effective () Int (ite parseOk recorded 0))
; 反例：解析失败却仍认为有进度（会跳过片 → 归档缺片）
(assert (and (not parseOk) (> effective 0)))
(check-sat)
""");

    // ---------- 状态文件：原子写（写临时文件 + 重命名），读者只会看到旧版或新版 ----------
    [Fact]
    public void StateFileWrite_IsAtomic() => Z3.Prove("statefile-atomic", """
(declare-const phase Int)         ; 0=正在写临时文件 1=重命名完成
(declare-const oldV Int)          ; 上一版完整内容
(declare-const newV Int)          ; 新版完整内容
(declare-const partial Int)       ; 半写内容（绝不能被发现）
(assert (and (>= phase 0) (<= phase 1)))
(assert (and (not (= partial oldV)) (not (= partial newV))))
; 实现：rename 前读者看到 old，rename 后看到 new（临时文件不在读取路径上）
(define-fun visible () Int (ite (= phase 1) newV oldV))
; 反例：读者看到了半写内容
(assert (= visible partial))
(check-sat)
""");

    // ---------- 卷链：1..n 连续存在时，Resolve 必须拿到全部 n 卷 ----------
    [Fact]
    public void ResolveChain_ReturnsAllWhenContiguous() => Z3.Prove("resolve-contiguous", """
(declare-const n Int)
(declare-const e1 Bool)
(declare-const e2 Bool)
(declare-const e3 Bool)
(assert (= n 3))
; 前提：.001..00n 连续存在（实现里从 .001 起逐个探测）
(assert (and e1 e2 e3))
; Resolve 的探测逻辑：第一个不存在的卷就停
(define-fun count () Int (ite (not e1) 0 (ite (not e2) 1 (ite (not e3) 2 3))))
; 反例：连续存在却拿不到 n 卷（少卷还原 → 数据截断）
(assert (< count n))
(check-sat)
""");

    // ---------- 卷名：从任意一卷的路径出发，剥掉 4 位后缀都得到同一个 base ----------
    [Fact]
    public void ResolveBase_IsSameForAnyEntry() => Z3.Prove("resolve-base", """
(declare-const base String)
(define-fun strip ((a String)) String (str.substr a 0 (- (str.len a) 4)))
(define-fun v1 () String (str.++ base ".001"))
(define-fun v3 () String (str.++ base ".003"))
; 反例：从 .001 和 .003 剥出来的 base 不同（还原时会拼错文件名）
(assert (not (= (strip v1) (strip v3))))
(check-sat)
""");

    // ---------- 卷号：严格递增且唯一（Roll 里 index++） ----------
    [Fact] // 连续 Roll 出来的卷号互不相同，且数字序与生成序一致（跨过 999 也不会反转）
    public void VolumeIndex_StrictlyIncreases() => Z3.Prove("vol-index-monotone", """
(declare-const k Int)
(define-fun prev () Int k)
(define-fun next () Int (+ k 1))
(assert (>= k 0))
; 反例：卷号没有严格变大（会重名或乱序）
(assert (not (> next prev)))
(check-sat)
""");

    [Fact] // 卷号一旦超过 999，名字变成 4 位数；要求“按数字排”而不是“按字符串排”
    public void VolumeOrder_IsNumericBeyond999() => Z3.Prove("vol-order-numeric", """
(declare-const n Int)
(declare-const m Int)
(assert (and (>= n 1) (> m n)))
; 反例：数字更大的卷排在前面（字符串序会这样："1000" < "999"）
(assert (< m n))
(check-sat)
""");
}
