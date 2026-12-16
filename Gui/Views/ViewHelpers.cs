using System;
using System.Drawing;
using System.Windows.Forms;

namespace FolderArchiver;

/// Tab UserControl 共用的布局小工具（不持有状态）。
public static class ViewHelpers
{
    public static TableLayoutPanel Grid(int rows)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = rows, Padding = new Padding(8) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int i = 0; i < rows; i++) t.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        return t;
    }
    public static void Row(TableLayoutPanel t, int r, Label label, Control c, Control? side = null)
    {
        label.Dock = DockStyle.Fill; label.TextAlign = ContentAlignment.MiddleLeft;
        t.Controls.Add(label, 0, r);
        c.Dock = DockStyle.Fill; c.Margin = new Padding(0, 3, 4, 3);
        t.Controls.Add(c, 1, r);
        if (side != null) { side.Dock = DockStyle.Fill; side.Margin = new Padding(4, 3, 0, 3); t.Controls.Add(side, 2, r); }
    }
    public static TextBox Txt() => new TextBox { AllowDrop = true };
    public static Label Lbl() => new Label { AutoSize = true };
    public static Label Hint() => new Label { AutoSize = true, Padding = new Padding(0, 10, 0, 0), Tag = "hint" };
    public static TableLayoutPanel Grid2(int fixedFirst)
    {
        var g = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        g.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, fixedFirst));
        g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return g;
    }
    public static Label GroupLabel() => new Label { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, Padding = new Padding(0, 0, 6, 0) };
    public static Label UnitLabel() => new Label { AutoSize = false, Dock = DockStyle.Fill, Text = "MiB", TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0), Tag = "hint" };
}
