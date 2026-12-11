using System;

namespace FolderArchiver;

/// 控件级自测（需要 WinForms，所以放在 Gui 项目）：FolderArchiver.exe --cli numtest
public static class SelfTest
{
    public static int RunNumTest()
    {
        int fails = 0;
        void Check(string name, bool ok, string detail)
        {
            Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name + "  " + detail);
            if (!ok) fails++;
        }

        var nb = new NumberBox { Minimum = 5, Maximum = 512, Width = 70 };
        nb.Value = 8;
        nb.TypeChar('1'); nb.TypeChar('6');
        Check("手输 16", nb.Value == 16, "value=" + nb.Value);
        nb.TypeChar('0');
        Check("手输 160", nb.Value == 160, "value=" + nb.Value);
        nb.Backspace(); nb.Backspace();
        Check("退格到 1（低于下限不提交）", nb.Value == 16, "value=" + nb.Value);
        nb.TypeChar('2'); nb.TypeChar('0');
        Check("手输 120", nb.Value == 120, "value=" + nb.Value);

        var nb2 = new NumberBox { Minimum = 1, Maximum = 32 };
        nb2.TypeChar('9'); nb2.TypeChar('9');
        Check("输入中 99 不夹断", nb2.Value == 9, "value=" + nb2.Value);
        nb2.Commit();
        Check("提交时夹到上限 32", nb2.Value == 32, "value=" + nb2.Value);

        var nb3 = new NumberBox { Minimum = 5, Maximum = 512 };
        nb3.TypeChar('3');
        Check("输入 3（低于下限）不生效", nb3.Value == 0, "value=" + nb3.Value);
        nb3.Commit();
        Check("提交时夹到下限 5", nb3.Value == 5, "value=" + nb3.Value);

        return fails == 0 ? 0 : 2;
    }
}
