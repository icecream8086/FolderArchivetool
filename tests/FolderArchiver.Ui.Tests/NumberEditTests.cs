using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// 数字框的输入规则（原来是 Gui\SelfTest.cs 里的 --cli numtest，靠 WinForms 控件跑）：
/// 规则本身与绘制无关，抽成 Core 的 NumberEdit 后就能直接用单元测试钉住。
public class NumberEditTests
{
    static NumberEdit Box(int min, int max, int value = 0)
    {
        var e = new NumberEdit { Minimum = min, Maximum = max };
        e.Set(value);
        return e;
    }

    [Fact]
    public void TypingAccumulatesAndCommits()
    {
        var e = Box(5, 512, 8);
        e.TypeChar('1'); e.TypeChar('6');
        Assert.Equal(16, e.Value);
        e.TypeChar('0');
        Assert.Equal(160, e.Value);
    }

    [Fact]
    public void BackspaceBelowMinimum_DoesNotCommit()
    {
        var e = Box(5, 512, 8);
        e.TypeChar('1'); e.TypeChar('6'); e.TypeChar('0');
        e.Backspace();                       // → 16
        Assert.Equal(16, e.Value);
        e.Backspace();                       // → 1，低于下限，不生效
        Assert.Equal(16, e.Value);
        e.TypeChar('2'); e.TypeChar('0');    // → 120
        Assert.Equal(120, e.Value);
    }

    [Fact]
    public void TypingOverMaximum_IsNotAppliedUntilCommit()
    {
        var e = Box(1, 32);
        e.TypeChar('9'); e.TypeChar('9');    // 99 越界：输入过程中不夹断，也不生效
        Assert.Equal(9, e.Value);
        e.Commit();
        Assert.Equal(32, e.Value);           // 提交时夹到上限
    }

    [Fact]
    public void TypingBelowMinimum_IsNotAppliedUntilCommit()
    {
        var e = new NumberEdit { Minimum = 5, Maximum = 512 };   // 初值就是 0（不经过 Set，避免被夹到下限）
        e.TypeChar('3');
        Assert.Equal(0, e.Value);
        e.Commit();
        Assert.Equal(5, e.Value);            // 提交时夹到下限
    }

    [Fact]
    public void SteppingAndClamping()
    {
        var e = Box(1, 32, 32);
        Assert.False(e.Step(+1));            // 已在上限，不变
        Assert.Equal(32, e.Value);
        var a = Box(0, 64);
        Assert.False(a.Step(-1));            // 0-1 夹回 0：没有变化
        Assert.Equal(0, a.Value);
    }

    [Fact]
    public void BufferKeepsAtMostFourDigits()
    {
        var e = Box(0, 9999);
        foreach (var c in "12345") e.TypeChar(c);
        Assert.Equal(2345, e.Value);         // 超出 4 位时丢弃最高位
    }
}
