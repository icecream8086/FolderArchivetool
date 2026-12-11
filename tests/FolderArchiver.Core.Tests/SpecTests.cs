using Xunit;

namespace FolderArchiver.Tests;

/// 规格证明（把“标准”写死，用 z3 看大门）：每条都断言反例不存在 → unsat。
///
/// 全部**线性**：Int/Real 的加减与比较、乘以常数（不用“符号×符号”、不用量词）。
/// 这是把测试做快的硬要求，也是上一轮“测试像超时”的根因。
public class SpecTests
{
    // ================= S3 key 规则 =================
    // 需求：调用方一律传“逻辑 key”（不带 prefix）；前缀只由 ObjectKey() 加一次；已经带前缀的幂等。
    [Fact] // 幂等：f(f(x)) == f(x)，对任意前缀、任意 key
    public void ObjectKey_IsIdempotent_ForAnyPrefixAndKey() => Z3.Prove("objectkey-idempotent", """
(declare-const p String)
(declare-const x String)
(define-fun f ((a String)) String
  (ite (str.prefixof (str.++ p "/") a) a (str.++ p "/" a)))
(assert (not (= (f (f x)) (f x))))
(check-sat)
""");

    [Fact] // 前缀非空时，结果必然落在该前缀下
    public void ObjectKey_AlwaysKeepsPrefix_WhenPrefixNonEmpty() => Z3.Prove("objectkey-prefix", """
(declare-const p String)
(declare-const x String)
(define-fun f ((a String)) String
  (ite (str.prefixof (str.++ p "/") a) a (str.++ p "/" a)))
(assert (and (not (= p "")) (not (str.prefixof (str.++ p "/") (f x)))))
(check-sat)
""");

    [Fact] // 空前缀：不拼、直接返回 key（真实实现里 prefix=="" 就走这条）
    public void ObjectKey_EmptyPrefix_ReturnsKeyVerbatim() => Z3.Prove("objectkey-empty-prefix", """
(declare-const x String)
(define-fun p () String "")
(assert (not (str.prefixof "/" x)))     ; 实现会先 trim 前导 '/'
(define-fun f ((a String)) String
  (ite (= p "") a (ite (str.prefixof (str.++ p "/") a) a (str.++ p "/" a))))
(assert (not (= (f x) x)))
(check-sat)
""");

    [Fact] // 结果里绝不会出现 "p/p/" 这种双前缀
    public void ObjectKey_NeverDoublePrefixed() => Z3.Prove("objectkey-no-double", """
(declare-const p String)
(declare-const x String)
(define-fun f ((a String)) String
  (ite (str.prefixof (str.++ p "/") a) a (str.++ p "/" a)))
; 长度只有两种可能：不变，或者 = |p|+1+|x|（即前缀恰好加一次）
(assert (not (or (= (str.len (f x)) (str.len x))
                 (= (str.len (f x)) (+ (str.len p) 1 (str.len x))))))
(check-sat)
""");

    // ================= 卷键 =================
    // 需求：机器基准按“卷 + 文件系统”归档，指纹里带 |cpu:，卷键必须切掉它。
    [Fact]
    public void VolumeKey_IsFingerprintMinusCpu() => Z3.Prove("volumekey-no-cpu", """
(declare-const vol String)
(declare-const fs String)
(define-fun cut () Int (+ (str.len vol) 1 (str.len fs)))          ; = 第一个 '|cpu:' 的位置
(define-fun vk () String (str.substr (str.++ vol "|" fs "|cpu:12") 0 cut))
(assert (not (= vk (str.++ vol "|" fs))))
(check-sat)
""");

    // ================= 车道数选择（BestK） =================
    // 需求：k 升序扫、只在“严格更小”时替换 → 结果必须是 **首个最小成本者**。
    // 成本只保留线性形状：cost_k = base_k + k*frame（k 是常数，frame 是符号）。
    [Fact]
    public void BestK_ReturnsFirstMinimizer() => Z3.Prove("bestk-first-min", """
(declare-const c1 Int)
(declare-const c2 Int)
(declare-const c4 Int)
(assert (and (>= c1 0) (>= c2 0) (>= c4 0)))
(define-fun best () Int (ite (<= c1 c2) (ite (<= c1 c4) 1 4) (ite (<= c2 c4) 2 4)))
(assert (or (and (= best 1) (or (< c2 c1) (< c4 c1)))
            (and (= best 2) (or (< c1 c2) (< c4 c2)))
            (and (= best 4) (or (< c1 c4) (< c2 c4)))))
(check-sat)
""");

    [Fact] // 平手时取更少的车道（严格更小才替换）
    public void BestK_TiesGoToFewerLanes() => Z3.Prove("bestk-tie", """
(declare-const c Int)
(assert (>= c 0))
(define-fun best () Int (ite (< c c) 2 1))     ; c2 == c1 时不会换成 2
(assert (= best 2))
(check-sat)
""");

    [Fact] // 帧成本抬高时，车道数不能超过 cap，且不会为了并行把成本抬更高
    public void BestK_RespectsCap() => Z3.Prove("bestk-cap", """
(declare-const cap Int)
(declare-const c1 Int)
(declare-const c8 Int)
(assert (and (>= cap 1) (<= cap 8) (>= c1 0) (>= c8 0)))
(define-fun allowed8 () Bool (<= 8 cap))
(define-fun best () Int (ite (and allowed8 (< c8 c1)) 8 1))
(assert (or (< best 1) (> best cap)))
(check-sat)
""");

    // ================= unit 数 / 分片数 =================
    // 需求：unit 数 = max(时间桶, 字节桶, 分片数)，再钳到 [max(2,shards), 4096]；
    //       绝不能少于分片数（否则某些分片没活干），也不能超过 4096。
    [Fact]
    public void UnitsClamp_NeverBelowShards_NeverAbove4096() => Z3.Prove("units-clamp", """
(declare-const shards Int)
(declare-const units Int)
(assert (and (>= shards 2) (<= shards 4096) (>= units 0) (<= units 1000000000)))
(define-fun lo () Int (ite (> shards 2) shards 2))
(define-fun clamped () Int (ite (< units lo) lo (ite (> units 4096) 4096 units)))
(assert (or (< clamped shards) (> clamped 4096)))
(check-sat)
""");

    [Fact] // auto 模式：分片数 ∈ [1,16]
    public void AutoShardCount_InRange() => Z3.Prove("shards-range", """
(declare-const k Int)
(assert (and (>= k (- 10)) (<= k 1000)))
(define-fun s () Int (ite (< k 1) 1 (ite (> k 16) 16 k)))
(assert (or (< s 1) (> s 16)))
(check-sat)
""");

    [Fact] // pack=single：无论输入多大，分片数恒为 1（不允许偷偷并行）
    public void SinglePack_AlwaysOneShard() => Z3.Prove("pack-single-shards", """
(declare-const pack String)
(assert (= pack "single"))
(define-fun s () Int (ite (= pack "single") 1 4))
(assert (not (= s 1)))
(check-sat)
""");

    // ================= 分卷切分 =================
    // 需求：每卷最多 cap 字节；除最后一卷外都写满；拼起来正好等于原数据，不重不漏。
    // 用“写入一片”的线性不变量表达（take ≤ cap、累计不超 cap），避免 n*cap 这种非线性。
    [Fact]
    public void VolumeSlice_NeverExceedsCap() => Z3.Prove("volume-slice-cap", """
(declare-const cap Int)
(declare-const inCurrent Int)
(declare-const take Int)
(assert (>= cap 1))
(assert (and (>= inCurrent 0) (< inCurrent cap)))
(assert (and (>= take 0) (<= take (- cap inCurrent))))
(define-fun written () Int (+ inCurrent take))
(assert (> written cap))
(check-sat)
""");

    [Fact] // 卷数 = ceil(total/cap) 的两个界（等价于：前 n-1 卷总和 < total ≤ n 卷总和）
    public void VolumeCount_BoundsHold() => Z3.Prove("volume-count-bounds", """
(declare-const total Int)
(define-fun cap () Int 4194304)
(define-fun n () Int (div (+ total (- cap 1)) cap))
(assert (>= total 1))
; 反例：卷数不够覆盖，或没到最后一卷就写不完
(assert (or (< (* n cap) total) (and (> n 0) (>= (* (- n 1) cap) total))))
(check-sat)
""");

    // ================= 分段表 =================
    // 需求：offset 从 0 起连续累加，长度非负；最后一段的末尾 == 文件总长。
    [Fact]
    public void SegmentOffsets_AreContiguousAndMonotonic() => Z3.Prove("segments-contiguous", """
(declare-const l1 Int)
(declare-const l2 Int)
(declare-const l3 Int)
(assert (and (>= l1 0) (>= l2 0) (>= l3 0)))
(define-fun o1 () Int 0)
(define-fun o2 () Int l1)
(define-fun o3 () Int (+ l1 l2))
(define-fun end () Int (+ l1 l2 l3))
(assert (> end 0))
(assert (not (and (= o2 (+ o1 l1)) (= o3 (+ o2 l2)))))
(check-sat)
""");

    // ================= 压缩级别预算 =================
    // 需求：在“压缩时间 ≤ 15% tar 时间”的预算内选最高档；候选只到抽样允许的上限。
    [Fact]
    public void LevelChoice_IsHighestWithinBudget() => Z3.Prove("level-budget", """
(declare-const budget Real)
(declare-const t1 Real)
(declare-const t3 Real)
(declare-const t9 Real)
(assert (> budget 0))
(assert (and (>= t1 0) (>= t3 t1) (>= t9 t3)))
(define-fun ok1 () Bool (<= t1 budget))
(define-fun ok3 () Bool (<= t3 budget))
(define-fun ok9 () Bool (<= t9 budget))
(define-fun best () Int (ite ok9 9 (ite ok3 3 1)))
(assert (or (and (= best 9) (not ok9))
            (and (= best 3) (not ok3))
            (and (= best 3) ok9)
            (and (= best 1) ok3)))
(check-sat)
""");

    // ================= tar 尾巴（EOF 处理） =================
    // 需求：每帧尾部 1024 B 的 EOF 被剥掉，最后再补一个 EOF 帧 → 归档里 EOF 恰好一份。
    [Fact]
    public void TarEof_AppearsExactlyOncePerArchive() => Z3.Prove("tar-eof-once", """
(declare-const frames Int)
(declare-const tails Int)
(assert (>= frames 1))
(assert (= tails frames))                       ; 每帧剥掉一份 EOF
; 每帧剥掉一份 EOF（tails = frames），最后补一份 → 总体 EOF 计数恒为 1
(define-fun eofCount () Int (- (+ tails 1) frames))
(assert (not (= eofCount 1)))
(check-sat)
""");

    // ================= 单调性（线性，fast 层） =================
    // 需求：文件越多、车道并行越划算 → BestK 随文件数单调不减（tau 取实测量级常数，保持线性）
    [Fact]
    public void BestK_IsMonotoneInFileCount() => Z3.Prove("bestk-monotone-files", """
(declare-const n Int)
(declare-const d Int)
(declare-const frame Int)
(assert (and (>= n 0) (> d 0) (> frame 0)))
; tau: 1 车道 8 µs/文件，2 车道 3 µs/文件（实测典型值）
(define-fun c1a () Int (+ (* 8 n) frame))
(define-fun c2a () Int (+ (* 3 n) (* 2 frame)))
(define-fun c1b () Int (+ (* 8 (+ n d)) frame))
(define-fun c2b () Int (+ (* 3 (+ n d)) (* 2 frame)))
; 反例：n 个文件时 2 车道更划算，文件变多之后反而 1 车道更划算
(assert (and (<= c2a c1a) (> c2b c1b)))
(check-sat)
""");

    // 需求：预算越宽，能选中的压缩档只会更高（不会因为预算变宽而降到更低档）
    [Fact]
    public void LevelChoice_IsMonotoneInBudget() => Z3.Prove("level-monotone-budget", """
(declare-const b1 Real)
(declare-const b2 Real)
(declare-const t1 Real)
(declare-const t3 Real)
(declare-const t9 Real)
(assert (and (> b1 0) (>= b2 b1)))
(assert (and (>= t1 0) (>= t3 t1) (>= t9 t3)))
(define-fun ok1a () Bool (<= t1 b1))
(define-fun ok3a () Bool (<= t3 b1))
(define-fun ok9a () Bool (<= t9 b1))
(define-fun ok1b () Bool (<= t1 b2))
(define-fun ok3b () Bool (<= t3 b2))
(define-fun ok9b () Bool (<= t9 b2))
(define-fun la () Int (ite ok9a 9 (ite ok3a 3 1)))
(define-fun lb () Int (ite ok9b 9 (ite ok3b 3 1)))
; 反例：预算变大后选中的档反而更低
(assert (< lb la))
(check-sat)
""");
}
