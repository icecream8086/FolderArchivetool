using System;
using System.Drawing;
using System.Windows.Forms;
using static FolderArchiver.ViewHelpers;

namespace FolderArchiver;

public sealed class ExtractTabView : UserControl
{
    public TextBox txtArc = null!, txtOut = null!;
    public Button btnArc = null!, btnOut = null!;
    public CheckBox chkSubdir = null!, chkVerifyX = null!;
    public PickerBox cmbExtract = null!;
    public Label lblArchive = null!, lblOut = null!, lblExtract = null!, lblHintExtract = null!;

    public ExtractTabView()
    {
        Dock = DockStyle.Fill; BackColor = Theme.Back;
        var t = Grid(4);
        t.Padding = new Padding(10, 12, 10, 8);
        t.RowStyles.Clear();
        for (int i = 0; i < 4; i++) t.RowStyles.Add(new RowStyle(SizeType.Absolute, i is 2 or 3 ? 30 : 34));
        txtArc = Txt(); btnArc = new Button { Width = 80 };
        Row(t, 0, lblArchive = Lbl(), txtArc, btnArc);
        txtOut = Txt(); btnOut = new Button { Width = 80 };
        Row(t, 1, lblOut = Lbl(), txtOut, btnOut);
        var p = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0) };
        chkSubdir = new CheckBox { Checked = true, AutoSize = true };
        chkVerifyX = new CheckBox { AutoSize = true, Padding = new Padding(14, 0, 0, 0) };
        lblExtract = new Label { AutoSize = true, Padding = new Padding(14, 6, 4, 0) };
        cmbExtract = new PickerBox { Width = 120 };
        cmbExtract.SetItems(UiOptions.ExtractTexts(), 2);
        p.Controls.Add(chkSubdir); p.Controls.Add(chkVerifyX); p.Controls.Add(lblExtract); p.Controls.Add(cmbExtract);
        t.Controls.Add(p, 1, 2);
        lblHintExtract = new Label { AutoSize = true, Padding = new Padding(0, 4, 0, 0), Tag = "hint" };
        t.Controls.Add(lblHintExtract, 1, 3);
        Controls.Add(t);
    }
}
