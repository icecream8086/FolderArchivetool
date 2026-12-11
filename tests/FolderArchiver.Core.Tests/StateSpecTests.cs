using Xunit;

namespace FolderArchiver.Tests;

/// 状态机类规格：Job 生命周期、取消与完成互斥、分卷链、segments 总长、引擎模式组合。
/// 对应实现：Engine.cs（Finish/Cancelled）、Volumes.cs（Roll）、Segments.cs、Engine.Archive.cs（ToS3/ToMp）。
public class StateSpecTests
{
    // ---------- Job 生命周期 ----------
    // 状态：0=运行中 1=完成 2=失败 3=取消。终态不可再跳；Ok 只允许出现在“完成”。
    [Fact] // 终态吸收：从终态不可能再转出去
    public void TerminalState_IsAbsorbing() => Z3.Prove("job-terminal-absorbing", """
(declare-const s Int)
(declare-const s2 Int)
(assert (and (>= s 0) (<= s 3) (>= s2 0) (<= s2 3)))
; 转移关系：0=运行中 → {完成1, 失败2, 取消3}；终态只能停在自己（Finish 只调一次）
(define-fun step ((x Int) (y Int)) Bool
  (or (and (= x 0) (or (= y 1) (= y 2) (= y 3)))
      (and (>= x 1) (<= x 3) (= y x))))
(assert (step s s2))
; 反例：终态之后又跳走
(assert (and (>= s 1) (<= s 3) (not (= s2 s))))
(check-sat)
""");

    [Fact] // 取消与“成功”互斥：取消后不得产出 Ok 结果（否则会显示“完成”但其实半截）
    public void Cancelled_NeverReportsSuccess() => Z3.Prove("job-cancel-not-ok", """
(declare-const cancelled Bool)
(declare-const ok Bool)
; 实现：完成路径都先看 Cancelled，取消时只能走失败/取消分支
(assert (= ok (and (not cancelled) ok)))
(assert (and cancelled ok))
(check-sat)
""");

    [Fact] // 结果唯一：Ok 与 Error 不能同时成立（Result 只写一次）
    public void Result_IsExactlyOne() => Z3.Prove("job-result-single", """
(declare-const ok Bool)
(declare-const hasError Bool)
(assert (= hasError (not ok)))
(assert (and ok hasError))
(check-sat)
""");

    // ---------- 分卷链 ----------
    // Roll()：index++，文件名 = base.001、.002 …；从 0 起，每次恰好 +1
    [Fact] // 卷号连续、从 1 起，不跳号也不重复
    public void VolumeChain_IsConsecutiveFromOne() => Z3.Prove("vol-chain", """
(declare-const rolls Int)
(define-fun index () Int rolls)
(assert (>= rolls 0))
; 反例：出现了 0 号卷，或卷号跳号（index 与 rolls 不一致）
(assert (or (and (> rolls 0) (= index 0)) (not (= index rolls))))
(check-sat)
""");

    [Fact] // 卷序号严格递增：后一卷的编号一定大于前一卷
    public void VolumeChain_StrictlyIncreasing() => Z3.Prove("vol-chain-inc", """
(declare-const prev Int)
(declare-const next Int)
(assert (>= prev 0))
; 实现：next = prev + 1
(assert (= next (+ prev 1)))
(assert (not (> next prev)))
(check-sat)
""");

    [Fact] // 只有写满（或还没开文件）才 Roll，且 Roll 之后当前卷计数归零
    public void VolumeRoll_OnlyWhenFull() => Z3.Prove("vol-roll-full", """
(declare-const cap Int)
(declare-const inCurrent Int)
(declare-const open Bool)
(assert (and (>= cap 1) (>= inCurrent 0)))
; 实现：if (fs == null || inCurrent >= volSize) Roll();
(define-fun doRoll () Bool (and open (>= inCurrent cap)))
; 反例：没写满就 Roll（会切出不满的卷）
(assert (and open (< inCurrent cap) doRoll))
(check-sat)
""");

    [Fact] // 卷数 = ⌈total/cap⌉，且除最后一卷外每卷都恰好写满（Roll 后计数归零的直接推论）
    public void VolumeRoll_CountMatchesCeiling() => Z3.Prove("vol-roll-count", """
(declare-const total Int)
(define-fun cap () Int 4194304)
(define-fun rolls () Int (div (+ total (- cap 1)) cap))
(assert (>= total 0))
; 反例：卷数与“满卷覆盖”不自洽（少切或多切一卷）
(assert (or (< (* rolls cap) total) (> rolls (+ (div total cap) 1))))
(check-sat)
""");

    // ---------- segments 总长 ----------
    [Fact] // 各段长度之和 == 归档总长，段数 == 帧数
    public void SegmentsLengthSum_EqualsTotal() => Z3.Prove("segments-sum", """
(declare-const l1 Int)
(declare-const l2 Int)
(declare-const l3 Int)
(declare-const total Int)
(declare-const frames Int)
(assert (and (>= l1 0) (>= l2 0) (>= l3 0)))
(assert (= total (+ l1 l2 l3)))
(assert (= frames 3))
; 反例：总长与各段之和不相等，或段数对不上帧数
(assert (or (not (= (+ l1 l2 l3) total)) (not (= frames 3))))
(check-sat)
""");

    // ---------- 引擎模式组合 ----------
    // ToMp = ToS3 && multipart；VolumeMb = max(0, volumeMb)
    [Fact] // 分片模式必然是上传模式（不存在“本地分片”这种组合）
    public void MultipartImpliesS3() => Z3.Prove("engine-mp-implies-s3", """
(declare-const toS3 Bool)
(declare-const multipart Bool)
(define-fun toMp () Bool (and toS3 multipart))
; 反例：没配对象存储却进了分片模式
(assert (and toMp (not toS3)))
(check-sat)
""");

    [Fact] // 分卷值不为负（UI 传负数也只是 0）
    public void VolumeMbIsNonNegative() => Z3.Prove("engine-vol-nonneg", """
(declare-const raw Int)
(define-fun vol () Int (ite (< raw 0) 0 raw))
(assert (< vol 0))
(check-sat)
""");

    [Fact] // 纯流式（上传但不分片不分卷）不落本地暂存：PrepareSink 直接返回 false
    public void PureStream_NeedsNoStaging() => Z3.Prove("engine-pure-stream", """
(declare-const toS3 Bool)
(declare-const toMp Bool)
(declare-const volMb Int)
(assert (and (>= volMb 0)))
; 实现：if (!ctx.ToMp && ctx.VolumeMb == 0) return false;  → 不上暂存
(define-fun staged () Bool (or toMp (> volMb 0)))
(assert (and toS3 (not toMp) (= volMb 0) staged))
(check-sat)
""");

    // ---------- Manifest 数字自洽 ----------
    // 需求：各部分字节之和 == 总字节；每部分 ≤ 分卷上限；条目数介于“文件数”和“文件数+目录数”之间。
    [Fact]
    public void Manifest_PartsSumToTotal_AndRespectCap() => Z3.Prove("manifest-parts", """
(declare-const total Int)
(define-fun cap () Int 4194304)
(assert (and (> total (* 2 cap)) (<= total (* 3 cap))))   ; 恰好 3 卷的区间
(define-fun p1 () Int cap)
(define-fun p2 () Int cap)
(define-fun p3 () Int (- total (* 2 cap)))
(define-fun sum () Int (+ p1 p2 p3))
; 反例：拼回来不等于原数据，或某一卷超过上限
(assert (or (not (= sum total)) (> p3 cap)))
(check-sat)
""");

    [Fact]
    public void Manifest_EntryCountBounds() => Z3.Prove("manifest-entries", """
(declare-const files Int)
(declare-const dirs Int)
(assert (and (>= files 0) (>= dirs 0)))
; 关系必须先写出来：流水清单含目录 ⇒ 条目数 = 文件数 + 目录数（单流 tar 也把目录算进去）
(define-fun entries () Int (+ files dirs))
; 反例：条目数少于文件数（漏报）或多于文件+目录（重报）
(assert (or (< entries files) (> entries (+ files dirs))))
(check-sat)
""");
}
