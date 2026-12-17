using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace FolderArchiver;

/// 调色板：所有颜色/字体从这里派生，规则只有一条——文字与背景对比（互为反色）
public sealed class Palette
{
    public bool Dark;
    public Color Accent;
    public Color Window;      // 窗体/面板底色
    public Color Surface;     // 输入框、日志背景
    public Color Button;      // 按钮底色
    public Color Border;
    public Color Text;        // 主文字（= 背景的反色）
    public Color Muted;       // 次要文字
    public float Scale = 1f;

    public Font UI => new Font("Microsoft YaHei UI", 9f * Scale, GraphicsUnit.Point);
    public Font Tab => new Font("Microsoft YaHei UI", 8.75f * Scale, GraphicsUnit.Point);
    public Font Mono => new Font("Consolas", 9f * Scale, GraphicsUnit.Point);
}

public static class Theme
{
    static Palette p = Build(false, 1f, Color.FromArgb(0, 120, 212));

    public static Palette P => p;
    public static bool IsDark => p.Dark;
    public static Color Back => p.Window;
    public static Color Surface => p.Surface;
    public static Color Text => p.Text;
    public static Color Subtle => p.Muted;
    public static Color Accent => p.Accent;
    public static float Scale => p.Scale;

    static Color Luma(Color c) => Color.FromArgb(
        (int)(0.299 * c.R + 0.587 * c.G + 0.114 * c.B),
        (int)(0.299 * c.R + 0.587 * c.G + 0.114 * c.B),
        (int)(0.299 * c.R + 0.587 * c.G + 0.114 * c.B));

    /// 与背景亮度相反的那个文字色（浅底黑字 / 深底白字）
    static Color InverseOf(Color bg) => bg.GetBrightness() < 0.5f
        ? Color.FromArgb(238, 238, 238)
        : Color.FromArgb(24, 24, 24);

    static Palette Build(bool dark, float scale, Color accent)
    {
        var pal = new Palette { Dark = dark, Scale = scale, Accent = accent };
        if (dark)
        {
            pal.Window = Color.FromArgb(32, 32, 34);
            pal.Surface = Color.FromArgb(46, 46, 49);
            pal.Button = Color.FromArgb(56, 56, 60);
        }
        else
        {
            pal.Window = Color.FromArgb(248, 248, 250);
            pal.Surface = Color.White;
            pal.Button = Color.FromArgb(238, 238, 242);
        }
        pal.Text = InverseOf(pal.Window);
        pal.Muted = dark ? Color.FromArgb(160, 160, 165) : Color.FromArgb(110, 110, 116);
        pal.Border = dark ? Color.FromArgb(92, 92, 96) : Color.FromArgb(200, 200, 206);
        return pal;
    }

    public static void Load(string mode, float scale = 1f)
    {
        bool dark = false;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            dark = k?.GetValue("AppsUseLightTheme") is int i && i == 0;
        }
        catch { }

        if (string.Equals(mode, "dark", StringComparison.OrdinalIgnoreCase)) dark = true;
        else if (string.Equals(mode, "light", StringComparison.OrdinalIgnoreCase)) dark = false;

        var accent = Color.FromArgb(0, 120, 212);
        try
        {
            using var k2 = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (k2?.GetValue("AccentColor") is int ac)
                accent = Color.FromArgb(ac & 0xFF, (ac >> 8) & 0xFF, (ac >> 16) & 0xFF);
        }
        catch { }
        if (accent.GetBrightness() < 0.25f) accent = ControlPaint.Light(accent, 0.45f);

        p = Build(dark, scale <= 0 ? 1f : scale, accent);
    }

    /// 递归上色 + 统一字体：每个控件都显式给底色与反色文字，绝不依赖“透明”
    public static void Apply(Form form)
    {
        form.BackColor = p.Window;
        form.ForeColor = p.Text;
        form.Font = p.UI;
        Walk(form);
    }

    static void Walk(Control parent)
    {
        foreach (Control c in parent.Controls)
        {
            switch (c)
            {
                case TextBox tb:
                    tb.BackColor = p.Surface;
                    tb.ForeColor = p.Text;
                    tb.BorderStyle = BorderStyle.FixedSingle;
                    if (tb.Multiline) tb.Font = p.Mono;
                    else tb.Font = p.UI;
                    break;
                case TabStrip ts:
                    ts.BackColor = p.Window;
                    ts.ForeColor = p.Text;
                    ts.Font = p.Tab;
                    break;
                case PickerBox pk:
                    pk.BackColor = p.Surface;
                    pk.ForeColor = p.Text;
                    pk.Font = p.UI;
                    break;
                case NumberBox nb:
                    nb.BackColor = p.Surface;
                    nb.ForeColor = p.Text;
                    nb.Font = p.UI;
                    break;
                case ProgressBarEx pb:
                    pb.BackColor = p.Window;
                    pb.ForeColor = p.Accent;
                    break;
                case Button btn:
                    btn.FlatStyle = FlatStyle.Flat;
                    btn.BackColor = p.Button;
                    btn.ForeColor = p.Text;
                    btn.Font = p.UI;
                    btn.FlatAppearance.BorderColor = p.Border;
                    btn.FlatAppearance.MouseOverBackColor = ControlPaint.Light(p.Button, 0.18f);
                    btn.UseVisualStyleBackColor = false;
                    break;
                case Label lb:
                    lb.BackColor = p.Window;
                    lb.ForeColor = (lb.Tag as string) == "hint" ? p.Muted : p.Text;
                    lb.Font = p.UI;
                    break;
                case CheckBox ck:
                    ck.BackColor = p.Window;
                    ck.ForeColor = p.Text;
                    ck.Font = p.UI;
                    break;
                case TableLayoutPanel tl:
                    tl.BackColor = p.Window;
                    tl.ForeColor = p.Text;
                    break;
                case FlowLayoutPanel fl:
                    fl.BackColor = p.Window;
                    fl.ForeColor = p.Text;
                    break;
                case UserControl uc:
                    uc.BackColor = p.Window;
                    uc.ForeColor = p.Text;
                    break;
                case Panel pnl:
                    pnl.BackColor = p.Window;
                    pnl.ForeColor = p.Text;
                    break;
            }
            if (c.HasChildren) Walk(c);
        }
    }
}