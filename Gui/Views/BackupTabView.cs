using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static FolderArchiver.ViewHelpers;

namespace FolderArchiver;

public sealed class BackupTabView : UserControl
{
    public TextBox txtUpSrc = null!, txtUpPrefix = null!, txtUpKey = null!, txtExcludeUp = null!;
    public Button btnUpSrc = null!;
    public PickerBox cmbProfileUp = null!, cmbUpMode = null!, cmbPackUp = null!, cmbMfFmtUp = null!;
    public NumberBox numPart = null!, numUpThreads = null!, numVolUp = null!;
    public CheckBox chkManifestUp = null!;
    public Label lblUpSource = null!, lblUpEndpoint = null!, lblStorageUp = null!, lblPrefix = null!, lblMode = null!, lblPart = null!, lblUpThreads = null!, lblVolUp = null!, lblExcludeUp = null!, lblPackUp = null!, lblHintBackup = null!;

    public BackupTabView()
    {
        Dock = DockStyle.Fill; BackColor = Theme.Back;
        var t = Grid(6);
        t.Padding = new Padding(10, 10, 10, 6);
        t.RowStyles.Clear();
        for (int i = 0; i < 6; i++) t.RowStyles.Add(new RowStyle(SizeType.Absolute, i == 5 ? 24 : 32));
        txtUpSrc = Txt(); btnUpSrc = new Button { Width = 78 };
        Row(t, 0, lblUpSource = Lbl(), txtUpSrc, btnUpSrc);
        var storRow = Grid2(230);
        cmbProfileUp = new PickerBox { Dock = DockStyle.Fill };
        lblUpEndpoint = new Label { AutoSize = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(10, 0, 0, 0), Tag = "hint" };
        storRow.Controls.Add(cmbProfileUp, 0, 0); storRow.Controls.Add(lblUpEndpoint, 1, 0);
        Row(t, 1, lblStorageUp = Lbl(), storRow);
        var keyRow = Grid2(230);
        txtUpPrefix = Txt(); txtUpPrefix.Dock = DockStyle.Fill;
        txtUpKey = Txt(); txtUpKey.Dock = DockStyle.Fill;
        keyRow.Controls.Add(txtUpPrefix, 0, 0); keyRow.Controls.Add(txtUpKey, 1, 0);
        Row(t, 2, lblPrefix = Lbl(), keyRow);
        var numRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 10, RowCount = 1, Margin = new Padding(0) };
        int[] widths = { 230, 44, 60, 46, 78, 60, 46, 60, 46, 0 };
        foreach (var w in widths.Take(9)) numRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, w));
        numRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        cmbUpMode = new PickerBox { Dock = DockStyle.Fill };
        cmbUpMode.SetItems(new[] { I18n.T("mode.stream"), I18n.T("mode.multipart") }, 0);
        numPart = new NumberBox { Dock = DockStyle.Fill, Minimum = 5, Maximum = 512, Value = 8, Enabled = false };
        lblPart = GroupLabel();
        numUpThreads = new NumberBox { Dock = DockStyle.Fill, Minimum = 1, Maximum = 32, Value = 4, Enabled = false };
        lblUpThreads = GroupLabel();
        lblVolUp = GroupLabel();
        numVolUp = new NumberBox { Dock = DockStyle.Fill, Minimum = 0, Maximum = 4096, Value = 0 };
        var mib1 = UnitLabel(); var mib2 = UnitLabel();
        int col = 0;
        numRow.Controls.Add(cmbUpMode, col++, 0);
        numRow.Controls.Add(lblPart, col++, 0);
        numRow.Controls.Add(numPart, col++, 0);
        numRow.Controls.Add(mib1, col++, 0);
        numRow.Controls.Add(lblUpThreads, col++, 0);
        numRow.Controls.Add(numUpThreads, col++, 0);
        numRow.Controls.Add(lblVolUp, col++, 0);
        numRow.Controls.Add(numVolUp, col++, 0);
        numRow.Controls.Add(mib2, col, 0);
        Row(t, 3, lblMode = Lbl(), numRow);
        txtExcludeUp = Txt();
        Row(t, 4, lblExcludeUp = Lbl(), txtExcludeUp);
        var mpRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Margin = new Padding(0) };
        mpRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        mpRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        mpRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        mpRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
        mpRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        lblPackUp = new Label { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        cmbPackUp = new PickerBox { Dock = DockStyle.Fill };
        cmbPackUp.SetItems(UiOptions.PackTexts(), 0);
        chkManifestUp = new CheckBox { AutoSize = true, Dock = DockStyle.Left, Padding = new Padding(0, 5, 0, 0) };
        cmbMfFmtUp = new PickerBox { Dock = DockStyle.Fill, Enabled = false };
        mpRow.Controls.Add(lblPackUp, 0, 0); mpRow.Controls.Add(cmbPackUp, 1, 0);
        mpRow.Controls.Add(chkManifestUp, 2, 0); mpRow.Controls.Add(cmbMfFmtUp, 3, 0);
        t.Controls.Add(mpRow, 1, 5);
        lblHintBackup = Hint();
        t.Controls.Add(lblHintBackup, 1, 6);
        Controls.Add(t);
    }
}
