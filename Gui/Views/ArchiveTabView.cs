using System;
using System.Drawing;
using System.Windows.Forms;
using static FolderArchiver.ViewHelpers;

namespace FolderArchiver;

/// 归档页 View：只负责搭建控件，不持有作业/设置状态；事件由 MainForm 绑定。
public sealed class ArchiveTabView : UserControl
{
    public TextBox txtSrc = null!, txtDest = null!, txtExclude = null!, txtName = null!;
    public Button btnSrc = null!, btnDest = null!, btnBench = null!;
    public PickerBox cmbLevel = null!, cmbPack = null!;
    public NumberBox numThreads = null!, numVol = null!;
    public CheckBox chkVerify = null!, chkTopDir = null!, chkManifest = null!;
    public PickerBox cmbMfFmt = null!;
    public Label lblSource = null!, lblDest = null!, lblLevel = null!, lblThreads = null!, lblHint = null!, lblExclude = null!, lblName = null!, lblVol = null!, lblHintVol = null!, lblPack = null!;
    public ToolTip tipBench = new();

    public ArchiveTabView()
    {
        Dock = DockStyle.Fill;
        BackColor = Theme.Back;
        var t = Grid(6);
        t.Padding = new Padding(10, 12, 10, 8);
        t.RowStyles.Clear();
        for (int i = 0; i < 6; i++) t.RowStyles.Add(new RowStyle(SizeType.Absolute, i == 5 ? 30 : 32));
        txtSrc = Txt(); btnSrc = new Button { Width = 80 };
        Row(t, 0, lblSource = Lbl(), txtSrc, btnSrc);
        txtDest = Txt(); btnDest = new Button { Width = 80 };
        Row(t, 1, lblDest = Lbl(), txtDest, btnDest);

        cmbLevel = new PickerBox { Width = 220 };
        cmbLevel.SetItems(UiOptions.LevelTexts(), 2);
        numThreads = new NumberBox { Width = 70, Minimum = 0, Maximum = 64 };
        lblThreads = new Label { AutoSize = true, Padding = new Padding(14, 6, 4, 0) };
        lblPack = new Label { AutoSize = true, Padding = new Padding(14, 6, 4, 0) };
        cmbPack = new PickerBox { Width = 120 };
        cmbPack.SetItems(UiOptions.PackTexts(), 0);
        lblHint = new Label { AutoSize = true, Padding = new Padding(6, 6, 0, 0), Tag = "hint" };

        var nameRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0) };
        txtName = Txt();
        txtName.Width = 330;
        lblVol = new Label { AutoSize = true, Padding = new Padding(14, 6, 6, 0) };
        numVol = new NumberBox { Width = 70, Minimum = 0, Maximum = 4096, Value = 0 };
        nameRow.Controls.Add(txtName);
        nameRow.Controls.Add(lblVol);
        nameRow.Controls.Add(numVol);
        nameRow.Controls.Add(new Label { Text = "MiB", AutoSize = true, Padding = new Padding(6, 6, 0, 0), Tag = "hint" });
        nameRow.Controls.Add(new Label { Text = I18n.T("hint.noVolumes"), AutoSize = true, Padding = new Padding(10, 6, 0, 0), Tag = "hint", Name = "volHint" });
        Row(t, 2, lblName = Lbl(), nameRow);

        txtExclude = Txt();
        Row(t, 3, lblExclude = Lbl(), txtExclude);

        var lvl2 = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0) };
        lvl2.Controls.Add(cmbLevel);
        lvl2.Controls.Add(lblThreads);
        lvl2.Controls.Add(numThreads);
        lvl2.Controls.Add(lblPack);
        lvl2.Controls.Add(cmbPack);
        btnBench = new Button { AutoSize = true, Padding = new Padding(6, 0, 0, 0) };
        btnBench.Text = I18n.T("bench.btn");
        tipBench.SetToolTip(btnBench, I18n.T("bench.tip"));
        lvl2.Controls.Add(btnBench);
        lvl2.Controls.Add(lblHint);
        Row(t, 4, lblLevel = Lbl(), lvl2);

        var verifyRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0) };
        chkVerify = new CheckBox { Checked = true, AutoSize = true };
        verifyRow.Controls.Add(chkVerify);
        chkTopDir = new CheckBox { AutoSize = true, Checked = false, Padding = new Padding(16, 0, 0, 0) };
        verifyRow.Controls.Add(chkTopDir);
        chkManifest = new CheckBox { AutoSize = true, Padding = new Padding(16, 0, 0, 0) };
        cmbMfFmt = new PickerBox { Width = 130, Enabled = false };
        verifyRow.Controls.Add(chkManifest);
        verifyRow.Controls.Add(cmbMfFmt);
        lblHintVol = new Label { AutoSize = false, Width = 0, Visible = false };
        t.Controls.Add(verifyRow, 1, 5);
        Controls.Add(t);
    }
}
