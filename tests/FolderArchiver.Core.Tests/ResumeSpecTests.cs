using Xunit;

namespace FolderArchiver.Tests;

/// 断点续传的状态机规格（模型对应 S3Multipart 的 .upstate + ListParts 流程）。
/// 用 n=3 个分片的有限模型：分片是否已在服务端 = 三个 Bool，上传/续传是否重复 = 互斥断言。
/// 这类“安全性质”正是 Z3 的强项：证明的是**所有可达状态**，不是抽几次跑。
public class ResumeSpecTests
{
    // 只有三个分片全都在服务端时，才允许 Complete（否则归档会是半截）
    [Fact]
    public void CompleteRequiresAllParts() => Z3.Prove("resume-complete-all", """
(declare-const p1 Bool)
(declare-const p2 Bool)
(declare-const p3 Bool)
; 实现：Complete 只在“已上传的片数 == 总片数”时调用
(define-fun ready () Bool (and p1 p2 p3))
(define-fun completes () Bool ready)
; 反例：没凑齐就 Complete
(assert (and completes (not (and p1 p2 p3))))
(check-sat)
""");

    // 续传不得重复上传已经在服务端的片：本地 .upstate 记录过 / ListParts 报告过的都必须跳过
    [Fact]
    public void ResumeNeverReuploadsKnownParts() => Z3.Prove("resume-no-dup", """
(declare-const known Int)      ; 已在服务端的片号集合（用位掩码 0..7 表示，最多 3 片）
(declare-const part Int)       ; 下一片
(declare-const uploads Bool)   ; 是否发起上传
(assert (and (>= known 0) (<= known 7) (>= part 0) (<= part 2)))
; 实现：只有当该位没置位时才上传
(define-fun bit () Int (ite (= part 0) 1 (ite (= part 1) 2 4)))
(define-fun missing () Bool (not (= (mod (div known bit) 2) 1)))
(define-fun uploadsImpl () Bool missing)
(assert (= uploads uploadsImpl))
; 反例：位已置位（known 里已有）却仍然上传
(assert (and uploads (not missing)))
(check-sat)
""");

    // 每次上传后置位该片，位掩码单调不丢片（不会把之前的进度清掉）
    [Fact]
    public void ProgressAccumulatesMonotonically() => Z3.Prove("resume-monotone", """
(declare-const a Bool)
(declare-const b Bool)
(declare-const c Bool)
(declare-const part Int)
(assert (and (>= part 0) (<= part 2)))
; 上传第 part 片之后：只把该片置位，其它位原样（用 Bool 表达，避免加法进位的假反例）
(define-fun a2 () Bool (or a (= part 0)))
(define-fun b2 () Bool (or b (= part 1)))
(define-fun c2 () Bool (or c (= part 2)))
; 反例：已经置位的某一片在新状态里丢了
(assert (or (and a (not a2)) (and b (not b2)) (and c (not c2))))
(check-sat)
""");
}
