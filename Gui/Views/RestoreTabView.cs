using System;
using System.Drawing;
using System.Windows.Forms;
using static FolderArchiver.ViewHelpers;

namespace FolderArchiver;

public sealed class RestoreTabView : UserControl
{
    public PickerBox cmbProfileDown = null!;
    public TextBox txtDownKey = null!, txtDownOut = null!;
    public Button btnDownOut = null!;
    public CheckBox chkSubdir2 = null!;
    public Label lblStorageDown = null!, lblDownEndpoint = null!, lblKeyDown = null!, lblRestoreTo = null!, lblHintRestore = null!;

    public RestoreTabView()
    {
        Dock = DockStyle.Fill; BackColor = Theme.Back;
        var t = Grid(4);
        t.Padding = new Padding(10, 12, 10, 8);
        t.RowStyles.Clear();
        for (int i = 0; i < 4; i++) t.RowStyles.Add(new RowStyle(SizeType.Absolute, i == 3 ? 34 : 34));
        var prof = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0) };
        cmbProfileDown = new PickerBox { Width = 190 };
        lblDownEndpoint = new Label { AutoSize = true, Padding = new Padding(10, 6, 0, 0), Tag = "hint" };
        prof.Controls.Add(cmbProfileDown); prof.Controls.Add(lblDownEndpoint);
        Row(t, 0, lblStorageDown = Lbl(), prof);
        txtDownKey = Txt();
        Row(t, 1, lblKeyDown = Lbl(), txtDownKey);
        txtDownOut = Txt(); btnDownOut = new Button { Width = 80 };
        Row(t, 2, lblRestoreTo = Lbl(), txtDownOut, btnDownOut);
        var p = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0) };
        chkSubdir2 = new CheckBox { Checked = true, AutoSize = true };
        p.Controls.Add(chkSubdir2);
        lblHintRestore = new Label { AutoSize = true, Padding = new Padding(14, 4, 0, 0), Tag = "hint" };
        p.Controls.Add(lblHintRestore);
        t.Controls.Add(p, 1, 3);
        Controls.Add(t);
    }
}
