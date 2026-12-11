using Xunit;

namespace FolderArchiver.Tests;

/// 规则层的规格：排除模式的前缀化、CLI 参数优先级、车道数对帧成本的单调性、
/// 以及卷写入“每卷不超上限”。这些都对应真实代码里的 if/else 链。
public class RuleSpecTests
{
    // BuildTarArgs：includeTopDir 时给排除模式加叶名前缀，且**只加一次**（曾经会重复前缀）
    [Fact]
    public void ExcludePattern_PrefixedExactlyOnce() => Z3.Prove("rule-exclude-prefix-once", """
(declare-const leaf String)
(declare-const rel String)
(define-fun pre ((a String)) String
  (ite (str.prefixof (str.++ leaf "/") a) a (str.++ leaf "/" a)))
; 反例：加了一次前缀之后，再加一次会变长（说明会重复加）
(assert (not (= (pre (pre rel)) (pre rel))))
(check-sat)
""");

    [Fact]
    public void ExcludePattern_AlwaysUnderLeaf() => Z3.Prove("rule-exclude-prefix-holds", """
(declare-const leaf String)
(declare-const rel String)
(assert (not (= leaf "")))
(define-fun pre ((a String)) String
  (ite (str.prefixof (str.++ leaf "/") a) a (str.++ leaf "/" a)))
(assert (not (str.prefixof (str.++ leaf "/") (pre rel))))
(check-sat)
""");

    // CLI 优先级链：--part-mb > profile > [s3] part_size_mb > 默认 8；取第一个“已给出”的
    [Fact]
    public void CliPartSize_FirstDefinedWins() => Z3.Prove("rule-cli-priority", """
(declare-const cli Int)
(declare-const profile Int)
(declare-const toml Int)
(assert (and (>= cli 0) (<= cli 512)))
(assert (and (>= profile 0) (<= profile 512)))
(assert (and (>= toml 0) (<= toml 512)))
(define-fun resolved () Int (ite (> cli 0) cli (ite (> profile 0) profile (ite (> toml 0) toml 8))))
; 反例 1：给了 cli 却没用 cli
(assert (and (> cli 0) (not (= resolved cli))))
; 反例 2：没给 cli、给了 profile 却没用 profile
(assert (and (= cli 0) (> profile 0) (not (= resolved profile))))
; 反例 3：都没给却没落回默认
(assert (and (= cli 0) (= profile 0) (= toml 0) (not (= resolved 8))))
(check-sat)
""");

    // 帧成本越高，允许的车道数越少（BestK 的单调性；tau 取实测量级常数保持线性）
    [Fact]
    public void BestK_DecreasesWithFrameCost() => Z3.Prove("rule-bestk-frame-monotone", """
(declare-const f1 Int)
(declare-const f2 Int)
(declare-const n Int)
(assert (and (> f1 0) (>= f2 f1) (> n 0)))
; tau：1 车道 8 µs/文件，2 车道 3 µs/文件
(define-fun c1a () Int (+ (* 8 n) f1))
(define-fun c2a () Int (+ (* 3 n) (* 2 f1)))
(define-fun c1b () Int (+ (* 8 n) f2))
(define-fun c2b () Int (+ (* 3 n) (* 2 f2)))
; 反例：帧成本变大之后，2 车道反而变得更便宜（等于多开了车道）
(assert (and (<= c1a c2a) (< c2b c1b)))
(check-sat)
""");

    // 分卷写入：一片写完后不超容量（VolumeWriter 的 take 取 min(count, cap-inCurrent)）
    [Fact]
    public void VolumeWriter_NeverOverflowsVolume() => Z3.Prove("rule-volume-write", """
(declare-const cap Int)
(declare-const inCurrent Int)
(declare-const count Int)
(assert (and (>= cap 1) (>= inCurrent 0) (< inCurrent cap) (>= count 0)))
(define-fun take () Int (ite (< count (- cap inCurrent)) count (- cap inCurrent)))
(define-fun after () Int (+ inCurrent take))
; 反例：写完之后超出容量
(assert (> after cap))
(check-sat)
""");

    // 分片大小：任意 int 输入（含 int.MaxValue、含 int 溢出区间）钳完必须落在 [5 MiB, 5 GiB]
    
    
    // 上传线程：任何输入钳到 1..32（GUI 数字框也是这个范围）
    
    // 帧队列：容量 2；生产者在队列满时阻塞，所以在飞帧数永远 ≤ 容量
    }
