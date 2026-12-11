using Xunit;

namespace FolderArchiver.Tests;

/// UI 规则的规格证明：把 `UploadUiPolicy.Normalize` 的规则写成 SMT，证明互斥/收回/幂等性质。
/// 白盒（UiPolicyTests）负责“C# 与模型在枚举域上一致”，这里负责“模型对所有输入成立”。
public class UiSpecTests
{
    [Fact] // 流式：分卷必须为 0、打包必须为单线程（否则会带着旧选择去跑流式）
    public void StreamMode_ClearsVolumeAndPack() => Z3.Prove("ui-stream-clears", """
(declare-const vol Int)
(declare-const pack Int)
(assert (and (>= vol 0) (<= vol 100000)))
(assert (and (>= pack 0) (<= pack 2)))
(define-fun mp () Bool false)
(define-fun volAfter () Int (ite mp vol 0))
(define-fun packAfter () Int (ite mp pack 0))
(assert (or (not (= volAfter 0)) (not (= packAfter 0))))
(check-sat)
""");

    [Fact] // 分片：用户选择原样保留（不许被“规范化”悄悄改掉）
    public void MultipartMode_KeepsUserChoices() => Z3.Prove("ui-mp-keeps", """
(declare-const vol Int)
(declare-const pack Int)
(assert (and (>= vol 0) (<= vol 100000)))
(assert (and (>= pack 0) (<= pack 2)))
(define-fun mp () Bool true)
(define-fun mp () Bool true)
(define-fun volAfter () Int (ite mp vol 0))
(define-fun packAfter () Int (ite mp pack 0))
(assert (or (not (= volAfter vol)) (not (= packAfter pack))))
(check-sat)
""");

    [Fact] // 四个控件的可用性同源：不存在“分片模式却点不了”或“流式却能点”
    public void Controls_AreAllSameSource() => Z3.Prove("ui-controls-same", """
(declare-const mp Bool)
(define-fun part () Bool mp)
(define-fun threads () Bool mp)
(define-fun volume () Bool mp)
(define-fun pack () Bool mp)
(assert (or (not (= part threads)) (not (= part volume)) (not (= part pack))))
(check-sat)
""");

    [Fact] // Normalize 幂等：再规范一次结果不变（UI 可能被重复调用）
    public void Normalize_IsIdempotent() => Z3.Prove("ui-normalize-idempotent", """
(declare-const mp Bool)
(declare-const vol Int)
(declare-const pack Int)
(assert (and (>= vol 0) (<= vol 100000)))
(assert (and (>= pack 0) (<= pack 2)))
(define-fun vol1 () Int (ite mp vol 0))
(define-fun pack1 () Int (ite mp pack 0))
(define-fun vol2 () Int (ite mp vol1 0))
(define-fun pack2 () Int (ite mp pack1 0))
(assert (or (not (= vol2 vol1)) (not (= pack2 pack1))))
(check-sat)
""");

    [Fact] // packSync 守卫：程序写入期间用户事件不得写回（否则两个下拉互相回弹 → 死循环）
    public void PackSyncGuard_BlocksWriteBack() => Z3.Prove("ui-packsync-guard", """
(declare-const packSync Bool)
(declare-const userChanged Bool)
(declare-const peerWrite Bool)
(assert (= peerWrite (and userChanged (not packSync))))
(assert (and packSync peerWrite))
(check-sat)
""");

    [Fact] // 两侧同步后必然一致（守只防重入，不改变收敛结果）
    public void PackSync_Converges() => Z3.Prove("ui-packsync-converge", """
(declare-const a0 Int)
(declare-const b0 Int)
(declare-const v Int)
(assert (and (= a0 b0) (>= v 0) (<= v 2)))
(define-fun a1 () Int (ite (= v a0) a0 v))
(define-fun b1 () Int (ite (= v b0) b0 v))
(assert (not (= a1 b1)))
(check-sat)
""");
}
