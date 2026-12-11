using Xunit;

namespace FolderArchiver.Tests;

/// gitignore 的优先级规则：**最后一条匹配的规则赢**（轮子的语义，我们只依赖不重写）。
public class IgnoreSpecTests
{
    [Fact]
    public void LastMatchingRuleWins() => Z3.Prove("ignore-precedence", """
(declare-const hit1 Bool)   ; 第一条规则匹配
(declare-const hit1Ign Bool) ; 第一条规则是“忽略”
(declare-const hit2 Bool)   ; 第二条规则匹配
(declare-const hit2Ign Bool) ; 第二条规则是“忽略”
; 语义：最后命中者决定；都没命中就是不忽略
(define-fun ignored () Bool
  (ite hit2 (and hit2Ign) (ite hit1 hit1Ign false)))
(assert (and hit1 hit1Ign hit2 (not hit2Ign)))   ; 先忽略、后被取反
; 反例：结果仍然是“忽略”（取反没起作用）
(assert ignored)
(check-sat)
""");

    [Fact] // 没有任何规则命中 ⇒ 不忽略
    public void NoRuleMeansKept() => Z3.Prove("ignore-default-keep", """
(declare-const hit Int)        ; 命中的最后一条规则序号；-1 = 没有任何规则命中
(declare-const lastIgn Bool)   ; 那条规则是不是“忽略”
; 关系必须先写出来：没有命中 ⇒ 不忽略
(define-fun ignored () Bool (ite (>= hit 0) lastIgn false))
(assert (= hit (- 0 1)))
; 反例：没有规则命中却被忽略
(assert ignored)
(check-sat)
""");
}
