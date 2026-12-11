using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FolderArchiver;

public static class Native
{
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);

    /// 关掉视觉样式 → 控件改用 BackColor 自绘（TabControl 的空白带就是靠这个变深）
    public static void UseClassicPaint(Control c)
    {
        if (c != null && c.IsHandleCreated) SetWindowTheme(c.Handle, "", "");
    }

    /// Win10+ 的深色滚动条（TextBox 的滚动条）
    public static void UseDarkScrollbars(Control c)
    {
        if (c != null && c.IsHandleCreated) SetWindowTheme(c.Handle, "DarkMode_Explorer", null);
    }

    public static void UseDefaultTheme(Control c)
    {
        if (c != null && c.IsHandleCreated) SetWindowTheme(c.Handle, "Explorer", null);
    }
}

/// 自绘下拉框：没有原生按钮，深色下不会留白
public sealed class PickerBox : Control
{
    readonly List<string> items = new();
    int selected = -1;
    bool hover;
    ToolStripDropDown? menu;

    public event EventHandler SelectedIndexChanged;

    public PickerBox()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Height = 26;
        Cursor = Cursors.Hand;
    }

    public IReadOnlyList<string> Items => items;
    public int SelectedIndex { get => selected; set { if (value == selected) return; selected = value; Invalidate(); SelectedIndexChanged?.Invoke(this, EventArgs.Empty); } }
    public string SelectedItem => selected >= 0 && selected < items.Count ? items[selected] : null;

    public void SetItems(IEnumerable<string> values, int index = 0)
    {
        items.Clear();
        items.AddRange(values);
        selected = items.Count == 0 ? -1 : Math.Max(0, Math.Min(index, items.Count - 1));
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        ShowMenu();
    }

    void ShowMenu()
    {
        if (items.Count == 0) return;
        menu?.Dispose();
        menu = new ToolStripDropDown { Padding = new Padding(1) };
        menu.BackColor = Theme.Surface;
        for (int i = 0; i < items.Count; i++)
        {
            int idx = i;
            var it = new ToolStripMenuItem(items[i]) { ForeColor = Theme.Text, BackColor = Theme.Surface, Checked = i == selected };
            it.Click += (s, e) => { SelectedIndex = idx; menu.Close(); };
            menu.Items.Add(it);
        }
        menu.Closed += (s, e) => Invalidate();
        var p = PointToScreen(new Point(0, Height));
        menu.Show(p);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var bg = !Enabled ? Theme.Back : (hover ? ControlPaint.Light(Theme.Surface, 0.15f) : Theme.Surface);
        using (var b = new SolidBrush(bg)) g.FillRectangle(b, ClientRectangle);
        using (var pen = new Pen(menu != null && menu.Visible ? Theme.Accent : (Theme.IsDark ? Color.FromArgb(90, 90, 90) : Color.FromArgb(190, 190, 195))))
            g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);

        // 右侧箭头
        int cx = Width - 12, cy = Height / 2;
        using (var pen = new Pen(Theme.Subtle, 1.6f))
        {
            g.DrawLine(pen, cx - 4, cy - 2, cx, cy + 2);
            g.DrawLine(pen, cx, cy + 2, cx + 4, cy - 2);
        }

        var text = SelectedItem ?? "";
        TextRenderer.DrawText(g, text, Font, new Rectangle(7, 0, Width - 26, Height), Enabled ? Theme.Text : Theme.Subtle,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) menu?.Dispose();
        base.Dispose(disposing);
    }
}

/// 自绘数字框：可手输（直接打字），也能按 ▲▼；不是只靠加减号
public sealed class NumberBox : Control
{
    int value;
    Rectangle rUp, rDown;
    int hotPart;
    string? buf;         // 正在输入的文本；null = 未编辑
    bool focused;

    public event EventHandler ValueChanged;
    public int Minimum { get; set; } = 0;
    public int Maximum { get; set; } = 64;

    public NumberBox()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        Height = 26;
        Width = 70;
        TabStop = true;
        Cursor = Cursors.IBeam;
    }

    public int Value
    {
        get => value;
        set
        {
            var v = Math.Max(Minimum, Math.Min(Maximum, value));
            if (v == this.value) return;
            this.value = v;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    void LayoutRects()
    {
        int bw = 18;
        rUp = new Rectangle(Width - bw, 1, bw - 1, Height / 2 - 1);
        rDown = new Rectangle(Width - bw, Height / 2, bw - 1, Height / 2 - 1);
    }

    /// 提交编辑：越界就夹到上下限（输入过程中不夹，避免打一半就被改）
    public void Commit()
    {
        if (buf == null) return;
        if (int.TryParse(buf.Trim(), out var v)) Value = Math.Max(Minimum, Math.Min(Maximum, v));
        buf = null;
        Invalidate();
    }

    protected override void OnEnter(EventArgs e) { focused = true; buf = value.ToString(); SelectAll(); Invalidate(); base.OnEnter(e); }
    protected override void OnLeave(EventArgs e) { Commit(); focused = false; Invalidate(); base.OnLeave(e); }

    void SelectAll() { /* 全选效果：直接把缓冲区清空，输入即替换 */ }

    protected override bool IsInputKey(Keys keyData)
        => keyData == Keys.Up || keyData == Keys.Down || base.IsInputKey(keyData);

    /// 手输一个字符（供键盘事件与自测复用）
    public void TypeChar(char c)
    {
        if (!char.IsDigit(c)) return;
        if (buf == null) buf = "";
        if (buf.Length >= 4) buf = buf[1..];
        buf += c;
        if (int.TryParse(buf, out var v) && v >= Minimum && v <= Maximum) { value = v; ValueChanged?.Invoke(this, EventArgs.Empty); }
        Invalidate();
    }

    public void Backspace()
    {
        if (buf != null && buf.Length > 0) buf = buf[..^1];
        if (string.IsNullOrEmpty(buf)) buf = "0";
        if (int.TryParse(buf, out var v2) && v2 >= Minimum && v2 <= Maximum) { value = v2; ValueChanged?.Invoke(this, EventArgs.Empty); }
        Invalidate();
    }

    public bool Editing => buf != null;

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (char.IsControl(e.KeyChar)) { base.OnKeyPress(e); return; }
        if (!char.IsDigit(e.KeyChar)) { e.Handled = true; return; }
        TypeChar(e.KeyChar);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Up: Value++; buf = null; e.Handled = true; break;
            case Keys.Down: Value--; buf = null; e.Handled = true; break;
            case Keys.Back:
                Backspace();
                e.Handled = true;
                break;
            case Keys.Enter:
                Commit();
                e.Handled = true;
                break;
            case Keys.Escape:
                buf = value.ToString();
                Invalidate();
                e.Handled = true;
                break;
        }
        base.OnKeyDown(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        LayoutRects();
        Focus();
        if (rUp.Contains(e.Location)) { Value++; buf = null; }
        else if (rDown.Contains(e.Location)) { Value--; buf = null; }
        else if (!focused) { buf = value.ToString(); }
        Invalidate();
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        LayoutRects();
        int part = rUp.Contains(e.Location) ? 1 : rDown.Contains(e.Location) ? 2 : 0;
        if (part != hotPart) { hotPart = part; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { hotPart = 0; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (focused) { Value += e.Delta > 0 ? 1 : -1; buf = null; }
        base.OnMouseWheel(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        LayoutRects();
        var bg = Enabled ? Theme.Surface : Theme.Back;
        var fg = Enabled ? Theme.Text : Theme.Subtle;
        using (var b = new SolidBrush(bg)) g.FillRectangle(b, ClientRectangle);

        var border = !Enabled ? Theme.P.Border : (focused ? Theme.Accent : (Theme.IsDark ? Color.FromArgb(90, 90, 90) : Color.FromArgb(190, 190, 195)));
        using (var pen = new Pen(border)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);

        var text = buf ?? value.ToString();
        var textRect = new Rectangle(6, 0, Width - 26, Height);
        TextRenderer.DrawText(g, text, Font, textRect, fg, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        if (focused && Enabled)
        {
            var sz = TextRenderer.MeasureText(text, Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            int cx = Math.Min(textRect.Right - 2, 6 + sz.Width + 1);
            using var caret = new Pen(Theme.Accent);
            g.DrawLine(caret, cx, 5, cx, Height - 6);
        }

        var arrowBg = !Enabled ? Theme.Back : (Theme.IsDark ? Color.FromArgb(70, 70, 72) : Color.FromArgb(232, 232, 236));
        using var up = new SolidBrush(hotPart == 1 && Enabled ? Theme.Accent : arrowBg);
        using var dn = new SolidBrush(hotPart == 2 && Enabled ? Theme.Accent : arrowBg);
        g.FillRectangle(up, rUp);
        g.FillRectangle(dn, rDown);

        using var tri = new SolidBrush(Enabled ? Theme.Text : Theme.Subtle);
        int c1x = rUp.Left + rUp.Width / 2, c1y = rUp.Top + rUp.Height / 2;
        g.FillPolygon(tri, new[] { new Point(c1x - 4, c1y + 2), new Point(c1x + 4, c1y + 2), new Point(c1x, c1y - 3) });
        int c2x = rDown.Left + rDown.Width / 2, c2y = rDown.Top + rDown.Height / 2;
        g.FillPolygon(tri, new[] { new Point(c2x - 4, c2y - 2), new Point(c2x + 4, c2y - 2), new Point(c2x, c2y + 3) });
    }
}

/// 自绘标签条：没有原生控件，深色下不会出现白色填充带
public sealed class TabStrip : Control
{
    readonly List<string> titles = new();
    int selected;
    int hot = -1;
    readonly List<Rectangle> rects = new();

    public event EventHandler SelectedIndexChanged;

    public TabStrip()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Height = 32;
        Cursor = Cursors.Hand;
    }

    public int SelectedIndex
    {
        get => selected;
        set
        {
            var v = Math.Max(0, Math.Min(titles.Count - 1, value));
            if (v == selected) return;
            selected = v;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void SetTitles(IEnumerable<string> names)
    {
        titles.Clear();
        titles.AddRange(names);
        selected = 0;
        Invalidate();
    }

    public void RefreshTitles() => Invalidate();

    void LayoutRects()
    {
        rects.Clear();
        int x = 0;
        foreach (var t in titles)
        {
            int w = TextRenderer.MeasureText(t, Font).Width + 30;
            rects.Add(new Rectangle(x, 0, w, Height));
            x += w;
        }
    }

    protected override void OnResize(EventArgs e) { LayoutRects(); base.OnResize(e); }
    protected override void OnFontChanged(EventArgs e) { LayoutRects(); base.OnFontChanged(e); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        LayoutRects();
        int h = -1;
        for (int i = 0; i < rects.Count; i++) if (rects[i].Contains(e.Location)) { h = i; break; }
        if (h != hot) { hot = h; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        LayoutRects();
        for (int i = 0; i < rects.Count; i++)
            if (rects[i].Contains(e.Location)) { SelectedIndex = i; break; }
        base.OnMouseDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        LayoutRects();

        using (var bg = new SolidBrush(Theme.Back)) g.FillRectangle(bg, ClientRectangle);

        for (int i = 0; i < rects.Count; i++)
        {
            var r = rects[i];
            bool sel = i == selected;
            var fill = sel ? Theme.Surface : (i == hot ? ControlPaint.Light(Theme.Back, 0.08f) : Theme.Back);
            using (var b = new SolidBrush(fill)) g.FillRectangle(b, r);

            if (sel)
            {
                using var pen = new Pen(Theme.Accent, 2);
                g.DrawLine(pen, r.Left + 4, r.Bottom - 2, r.Right - 4, r.Bottom - 2);
            }

            var rectText = new Rectangle(r.Left, 0, r.Width, r.Height - 3);
            TextRenderer.DrawText(g, titles[i], Font, rectText, sel ? Theme.Text : Theme.Subtle,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        using var line = new Pen(Theme.IsDark ? Color.FromArgb(60, 60, 60) : Color.FromArgb(215, 215, 220));
        g.DrawLine(line, 0, Height - 1, Width, Height - 1);
    }
}