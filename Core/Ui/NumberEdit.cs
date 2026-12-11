using System;

namespace FolderArchiver;

/// 数字框的输入状态机（纯逻辑，无 WinForms）：
///  - 手输时累积到缓冲区；**输入过程中不夹断**（打一半不该被改）
///  - 只有落在 [Minimum, Maximum] 的值才生效
///  - Commit 时把越界值夹到范围内（空输入按 0 处理）
/// GUI 的 NumberBox 只做转发；规则由此被单元测试钉住，不再需要 --cli numtest。
public sealed class NumberEdit
{
    public int Minimum { get; set; }
    public int Maximum { get; set; } = 64;
    public int Value { get; private set; }
    public bool Editing => buf != null;
    public string Display => buf ?? Value.ToString();

    string? buf;

    public bool Set(int v)
    {
        v = Math.Max(Minimum, Math.Min(Maximum, v));
        if (v == Value) return false;
        Value = v;
        return true;
    }

    public bool Step(int delta) => Set(Value + delta);

    public bool TypeChar(char c)
    {
        if (!char.IsDigit(c)) return false;
        buf ??= "";
        if (buf.Length >= 4) buf = buf[1..];
        buf += c;
        return int.TryParse(buf, out var v) && v >= Minimum && v <= Maximum && Set(v);
    }

    public bool Backspace()
    {
        if (buf != null && buf.Length > 0) buf = buf[..^1];
        if (string.IsNullOrEmpty(buf)) buf = "0";
        return int.TryParse(buf, out var v) && v >= Minimum && v <= Maximum && Set(v);
    }

    /// 提交编辑：越界夹到上下限；返回是否发生变化
    public bool Commit()
    {
        if (buf == null) return false;
        bool changed = int.TryParse(buf.Trim(), out var v) && Set(v);
        buf = null;
        return changed;
    }

    public void BeginEdit() => buf = Value.ToString();   // 进焦点：从当前值起
    public void CancelEdit() => buf = Value.ToString();  // Esc：回到当前值
}
