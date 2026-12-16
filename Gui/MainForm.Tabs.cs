using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace FolderArchiver;
public sealed partial class MainForm
{
    Panel BuildArchiveTab()
    {
        var page = new Panel { BackColor = Theme.Back };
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
        cmbLevel.SelectedIndexChanged += (s2, e2) => UpdateZstdHint();
        numThreads.ValueChanged += (s2, e2) => UpdateZstdHint();
        lblThreads = new Label { AutoSize = true, Padding = new Padding(14, 6, 4, 0) };
        lblPack = new Label { AutoSize = true, Padding = new Padding(14, 6, 4, 0) };
        cmbPack = new PickerBox { Width = 120 };
        // 有可用的机器基准时，默认把调度方式放到「自动」——否则基准测了也用不上
        // （用户手动改过就记 pack_user，之后不再覆盖）
        if (Bench.Usable() && !ui.PackUser) ui.Pack = "auto";
        cmbPack.SetItems(UiOptions.PackTexts(), UiOptions.PackIndex(ui.Pack));
        cmbPack.SelectedIndexChanged += (s2, e2) =>
        {
            if (packSync) return;                       // 程序同步来的，不回写、不再反弹
            ui.Pack = UiOptions.PackValue(cmbPack.SelectedIndex);
            Settings.Patch("ui", "pack", "\"" + ui.Pack + "\"");
            Settings.Patch("ui", "pack_user", "true");   // 用户明确选过，启动时不再被基准覆盖
            if (cmbPackUp != null && cmbPackUp.SelectedIndex != cmbPack.SelectedIndex)
            {
                packSync = true;
                try { cmbPackUp.SelectedIndex = cmbPack.SelectedIndex; } finally { packSync = false; }
            }
        };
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
        DropIgnoreFile(txtExclude);

        var lvl2 = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0) };
        lvl2.Controls.Add(cmbLevel);
        lvl2.Controls.Add(lblThreads);
        lvl2.Controls.Add(numThreads);
        lvl2.Controls.Add(lblPack);
        lvl2.Controls.Add(cmbPack);
        btnBench = new Button { AutoSize = true, Padding = new Padding(6, 0, 0, 0) };
        btnBench.Text = I18n.T("bench.btn");
        tipBench = new ToolTip();
        tipBench.SetToolTip(btnBench, I18n.T("bench.tip"));
        btnBench.Click += (s, e) => RunBench();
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
        chkManifest.CheckedChanged += (s, e) => { if (cmbMfFmt != null) cmbMfFmt.Enabled = chkManifest.Checked; };
        cmbMfFmt.SelectedIndexChanged += (s, e) => { ui.ManifestFormat = UiOptions.MfValue(cmbMfFmt.SelectedIndex); Settings.Patch("ui", "manifest_format", "\"" + ui.ManifestFormat + "\""); };
        lblHintVol = new Label { AutoSize = false, Width = 0, Visible = false };
        t.Controls.Add(verifyRow, 1, 5);

        btnSrc.Click += (s, e) => { var p = PickFolder(txtSrc.Text); if (p != null) { txtSrc.Text = p; if (string.IsNullOrWhiteSpace(txtDest.Text)) txtDest.Text = Path.GetDirectoryName(p); } };
        btnDest.Click += (s, e) => { var p = PickFolder(txtDest.Text); if (p != null) txtDest.Text = p; };
        DropFolder(txtSrc); DropFolder(txtDest);
        // 源卷没有机器基准时给「测机器」按钮做标记（不动布局，只改前景色与文字后缀）
        btnBench.ForeColor = Theme.Text;
        txtSrc.TextChanged += (s, e) => { btnBench.ForeColor = Theme.Text; MarkBenchNeed(txtSrc.Text); };
        page.Controls.Add(t);
        return page;
    }

    Panel BuildExtractTab()
    {
        var page = new Panel { BackColor = Theme.Back };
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
        cmbExtract.SetItems(UiOptions.ExtractTexts(), UiOptions.ExtractIndex(ui.Extract));
        cmbExtract.SelectedIndexChanged += (s2, e2) =>
        {
            ui.Extract = UiOptions.ExtractValue(cmbExtract.SelectedIndex);
            Settings.Patch("ui", "extract", "\"" + ui.Extract + "\"");
            ApplyUiRules();
        };
        p.Controls.Add(chkSubdir);
        p.Controls.Add(chkVerifyX);
        p.Controls.Add(lblExtract);
        p.Controls.Add(cmbExtract);
        t.Controls.Add(p, 1, 2);



        btnArc.Click += (s, e) =>
        {
            using var d = new OpenFileDialog
            {
                Filter = I18n.T("dlg.filter")
            };
            if (d.ShowDialog() == DialogResult.OK) { txtArc.Text = d.FileName; if (string.IsNullOrWhiteSpace(txtOut.Text)) txtOut.Text = Path.GetDirectoryName(d.FileName); }
        };
        lblHintExtract = new Label { AutoSize = true, Padding = new Padding(0, 4, 0, 0), Tag = "hint" };
        t.Controls.Add(lblHintExtract, 1, 3);

        btnOut.Click += (s, e) => { var p2 = PickFolder(txtOut.Text); if (p2 != null) txtOut.Text = p2; };
        DropFolder(txtOut);
        txtArc.AllowDrop = true;
        txtArc.DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
        txtArc.DragDrop += (s, e) => { var ps = (string[])e.Data.GetData(DataFormats.FileDrop); if (ps?.Length > 0) txtArc.Text = ps[0]; };
        page.Controls.Add(t);
        return page;
    }

    Panel BuildBackupTab()
    {
        var page = new Panel { BackColor = Theme.Back };
        var t = Grid(6);
        t.Padding = new Padding(10, 10, 10, 6);
        t.RowStyles.Clear();
        for (int i = 0; i < 6; i++) t.RowStyles.Add(new RowStyle(SizeType.Absolute, i == 5 ? 24 : 32));

        txtUpSrc = Txt(); btnUpSrc = new Button { Width = 78 };
        Row(t, 0, lblUpSource = Lbl(), txtUpSrc, btnUpSrc);

        // 对象存储：下拉与下面「虚拟目录」的输入框同宽同起点
        var storRow = Grid2(230);
        cmbProfileUp = new PickerBox { Dock = DockStyle.Fill };
        lblUpEndpoint = new Label { AutoSize = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(10, 0, 0, 0), Tag = "hint" };
        storRow.Controls.Add(cmbProfileUp, 0, 0);
        storRow.Controls.Add(lblUpEndpoint, 1, 0);
        Row(t, 1, lblStorageUp = Lbl(), storRow);

        // 虚拟目录 + key
        var keyRow = Grid2(230);
        txtUpPrefix = Txt();
        txtUpPrefix.Dock = DockStyle.Fill;
        txtUpKey = Txt();
        txtUpKey.Dock = DockStyle.Fill;
        keyRow.Controls.Add(txtUpPrefix, 0, 0);
        keyRow.Controls.Add(txtUpKey, 1, 0);
        Row(t, 2, lblPrefix = Lbl(), keyRow);

        // 方式 / 分片 / 上传线程 / 分卷：固定列宽，数字框与单位全部对齐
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
        var mib1 = UnitLabel();
        var mib2 = UnitLabel();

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
        DropIgnoreFile(txtExcludeUp);

        var mpRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Margin = new Padding(0) };
        mpRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        mpRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        mpRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        mpRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
        mpRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        lblPackUp = new Label { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        cmbPackUp = new PickerBox { Dock = DockStyle.Fill };
        cmbPackUp.SetItems(UiOptions.PackTexts(), UiOptions.PackIndex(ui.Pack));
        cmbPackUp.SelectedIndexChanged += (s2, e2) =>
        {
            if (packSync) return;
            ui.Pack = UiOptions.PackValue(cmbPackUp.SelectedIndex);
            Settings.Patch("ui", "pack", "\"" + ui.Pack + "\"");
            Settings.Patch("ui", "pack_user", "true");
            if (cmbPack != null && cmbPack.SelectedIndex != cmbPackUp.SelectedIndex)
            {
                packSync = true;
                try { cmbPack.SelectedIndex = cmbPackUp.SelectedIndex; } finally { packSync = false; }
            }
        };
        chkManifestUp = new CheckBox { AutoSize = true, Dock = DockStyle.Left, Padding = new Padding(0, 5, 0, 0) };
        cmbMfFmtUp = new PickerBox { Dock = DockStyle.Fill, Enabled = false };
        mpRow.Controls.Add(lblPackUp, 0, 0);
        mpRow.Controls.Add(cmbPackUp, 1, 0);
        mpRow.Controls.Add(chkManifestUp, 2, 0);
        mpRow.Controls.Add(cmbMfFmtUp, 3, 0);
        chkManifestUp.CheckedChanged += (s2, e2) => { if (cmbMfFmtUp != null) cmbMfFmtUp.Enabled = chkManifestUp.Checked; };
        // 互斥规则：这些控件都已创建，安全订阅
        cmbUpMode.SelectedIndexChanged += (s2, e2) => ApplyUiRules();
        numVolUp.ValueChanged += (s2, e2) => ApplyUiRules();
        // 注意：不要在 cmbPackUp 上再挂 ApplyUiRules —— 规则里会程序化改它的索引，
        // 挂上就变成「规则 → 改控件 → 再次进规则」的自我重入（曾把 packSync 卡在 true，选中被吞）
        cmbMfFmtUp.SelectedIndexChanged += (s2, e2) => { ui.ManifestFormat = UiOptions.MfValue(cmbMfFmtUp.SelectedIndex); Settings.Patch("ui", "manifest_format", "\"" + ui.ManifestFormat + "\""); };
        t.Controls.Add(mpRow, 1, 5);

        lblHintBackup = Hint();
        t.Controls.Add(lblHintBackup, 1, 6);

        btnUpSrc.Click += (s2, e2) => { var p = PickFolder(txtUpSrc.Text); if (p != null) txtUpSrc.Text = p; };
        DropFolder(txtUpSrc);
        txtUpSrc.TextChanged += (s, e) => { btnBench.ForeColor = Theme.Text; MarkBenchNeed(txtUpSrc.Text); };
        page.Controls.Add(t);
        return page;
    }

    static TableLayoutPanel Grid2(int fixedFirst)
    {
        var g = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        g.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, fixedFirst));
        g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return g;
    }

    static Label GroupLabel() => new Label { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, Padding = new Padding(0, 0, 6, 0) };
    static Label UnitLabel() => new Label { AutoSize = false, Dock = DockStyle.Fill, Text = "MiB", TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0), Tag = "hint" };

    Panel BuildRestoreTab()
    {
        var page = new Panel { BackColor = Theme.Back };
        var t = Grid(4);
        t.Padding = new Padding(10, 12, 10, 8);
        t.RowStyles.Clear();
        for (int i = 0; i < 4; i++) t.RowStyles.Add(new RowStyle(SizeType.Absolute, i == 3 ? 34 : 34));

        var prof = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0) };
        cmbProfileDown = new PickerBox { Width = 190 };
        lblDownEndpoint = new Label { AutoSize = true, Padding = new Padding(10, 6, 0, 0), Tag = "hint" };
        prof.Controls.Add(cmbProfileDown);
        prof.Controls.Add(lblDownEndpoint);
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

        btnDownOut.Click += (s, e) => { var p2 = PickFolder(txtDownOut.Text); if (p2 != null) txtDownOut.Text = p2; };
        DropFolder(txtDownOut);
        page.Controls.Add(t);
        return page;
    }

}