using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace FolderArchiver;

/// 自绘进度条：Windows 原生 ProgressBar 在深色下总是白底，这里彻底接管
public sealed class ProgressBarEx : Control
{
    public enum Styles { Blocks, Continuous, Marquee }

    int value;
    public Color BarColor = Theme.Accent;
    Styles style = Styles.Blocks;
    int marqueePos;
    readonly System.Windows.Forms.Timer timer;

    public ProgressBarEx()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Height = 16;
        timer = new System.Windows.Forms.Timer { Interval = 40 };
        timer.Tick += (s, e) =>
        {
            marqueePos = (marqueePos + 6) % Math.Max(1, Width + 120);
            Invalidate();
        };
    }

    public int Value
    {
        get => this.value;
        // 注意：setter 里的 value 是参数，必须用 this.value 才是字段（这里曾写成 value = … 导致进度条永远 0）
        set { this.value = Math.Max(0, Math.Min(Maximum, value)); Invalidate(); }
    }

    public int Maximum { get; set; } = 100;

    public Styles Style
    {
        get => style;
        set
        {
            style = value;
            if (style == Styles.Marquee) timer.Start(); else timer.Stop();
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var track = Theme.IsDark ? Color.FromArgb(58, 58, 60) : Color.FromArgb(230, 230, 234);
        using (var b = new SolidBrush(track)) g.FillRectangle(b, ClientRectangle);

        var accent = BarColor;
        if (style == Styles.Marquee)
        {
            int w = Math.Max(60, Width / 5);
            int x = marqueePos - w;
            using var b2 = new SolidBrush(Color.FromArgb(180, accent));
            g.FillRectangle(b2, new Rectangle(x, 0, w, Height));
        }
        else if (Maximum > 0 && value > 0)
        {
            int w = (int)(Width * (value / (double)Maximum));
            using var b3 = new SolidBrush(accent);
            g.FillRectangle(b3, new Rectangle(0, 0, Math.Max(4, w), Height));
        }

        using var pen = new Pen(Theme.IsDark ? Color.FromArgb(80, 80, 80) : Color.FromArgb(200, 200, 205));
        g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }
}