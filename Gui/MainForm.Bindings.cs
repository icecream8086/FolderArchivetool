using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace FolderArchiver;

public sealed partial class MainForm
{
    /// 把四个 UserControl 的控件引用接到 MainForm，并绑定 View 事件（事件逻辑留在交互层）。
    void BindViews()
    {
        var av = new ArchiveTabView();
        txtSrc = av.txtSrc; btnSrc = av.btnSrc; txtDest = av.txtDest; btnDest = av.btnDest;
        cmbLevel = av.cmbLevel; numThreads = av.numThreads; lblThreads = av.lblThreads; lblPack = av.lblPack; cmbPack = av.cmbPack;
        lblHint = av.lblHint; txtName = av.txtName; lblVol = av.lblVol; numVol = av.numVol; txtExclude = av.txtExclude;
        lblExclude = av.lblExclude; lblName = av.lblName; btnBench = av.btnBench; tipBench = av.tipBench;
        chkVerify = av.chkVerify; chkTopDir = av.chkTopDir; chkManifest = av.chkManifest; cmbMfFmt = av.cmbMfFmt;
        lblHintVol = av.lblHintVol; lblLevel = av.lblLevel; lblSource = av.lblSource; lblDest = av.lblDest;
        tpArchive = av;

        var ev = new ExtractTabView();
        txtArc = ev.txtArc; btnArc = ev.btnArc; txtOut = ev.txtOut; btnOut = ev.btnOut;
        chkSubdir = ev.chkSubdir; chkVerifyX = ev.chkVerifyX; cmbExtract = ev.cmbExtract;
        lblArchive = ev.lblArchive; lblOut = ev.lblOut; lblExtract = ev.lblExtract; lblHintExtract = ev.lblHintExtract;
        tpExtract = ev;

        var bv = new BackupTabView();
        txtUpSrc = bv.txtUpSrc; btnUpSrc = bv.btnUpSrc; lblUpSource = bv.lblUpSource; cmbProfileUp = bv.cmbProfileUp;
        lblUpEndpoint = bv.lblUpEndpoint; lblStorageUp = bv.lblStorageUp; txtUpPrefix = bv.txtUpPrefix; txtUpKey = bv.txtUpKey;
        lblPrefix = bv.lblPrefix; cmbUpMode = bv.cmbUpMode; numPart = bv.numPart; lblPart = bv.lblPart;
        numUpThreads = bv.numUpThreads; lblUpThreads = bv.lblUpThreads; lblVolUp = bv.lblVolUp; numVolUp = bv.numVolUp;
        lblMode = bv.lblMode; txtExcludeUp = bv.txtExcludeUp; lblExcludeUp = bv.lblExcludeUp; lblPackUp = bv.lblPackUp;
        cmbPackUp = bv.cmbPackUp; chkManifestUp = bv.chkManifestUp; cmbMfFmtUp = bv.cmbMfFmtUp; lblHintBackup = bv.lblHintBackup;
        tpBackup = bv;

        var rv = new RestoreTabView();
        cmbProfileDown = rv.cmbProfileDown; lblDownEndpoint = rv.lblDownEndpoint; lblStorageDown = rv.lblStorageDown;
        txtDownKey = rv.txtDownKey; lblKeyDown = rv.lblKeyDown; txtDownOut = rv.txtDownOut; btnDownOut = rv.btnDownOut;
        lblRestoreTo = rv.lblRestoreTo; chkSubdir2 = rv.chkSubdir2; lblHintRestore = rv.lblHintRestore;
        tpRestore = rv;

        if (Bench.Usable() && !ui.PackUser) ui.Pack = "auto";
        cmbPack.SetItems(UiOptions.PackTexts(), UiOptions.PackIndex(ui.Pack));
        cmbPackUp.SetItems(UiOptions.PackTexts(), UiOptions.PackIndex(ui.Pack));
        cmbMfFmt.SetItems(UiOptions.MfTexts(), UiOptions.MfIndex(ui.ManifestFormat));
        cmbMfFmtUp.SetItems(UiOptions.MfTexts(), UiOptions.MfIndex(ui.ManifestFormat));
        cmbExtract.SetItems(UiOptions.ExtractTexts(), UiOptions.ExtractIndex(ui.Extract));

        cmbLevel.SelectedIndexChanged += (s, e) => UpdateZstdHint();
        numThreads.ValueChanged += (s, e) => UpdateZstdHint();
        cmbPack.SelectedIndexChanged += (s, e) =>
        {
            if (packSync) return;
            ui.Pack = UiOptions.PackValue(cmbPack.SelectedIndex);
            Settings.Patch("ui", "pack", "\"" + ui.Pack + "\"");
            Settings.Patch("ui", "pack_user", "true");
            if (cmbPackUp != null && cmbPackUp.SelectedIndex != cmbPack.SelectedIndex)
            {
                packSync = true;
                try { cmbPackUp.SelectedIndex = cmbPack.SelectedIndex; } finally { packSync = false; }
            }
        };
        chkManifest.CheckedChanged += (s, e) => cmbMfFmt.Enabled = chkManifest.Checked;
        cmbMfFmt.SelectedIndexChanged += (s, e) => { ui.ManifestFormat = UiOptions.MfValue(cmbMfFmt.SelectedIndex); Settings.Patch("ui", "manifest_format", "\"" + ui.ManifestFormat + "\""); };
        btnSrc.Click += (s, e) => { var p = PickFolder(txtSrc.Text); if (p != null) { txtSrc.Text = p; if (string.IsNullOrWhiteSpace(txtDest.Text)) txtDest.Text = Path.GetDirectoryName(p); } };
        btnDest.Click += (s, e) => { var p = PickFolder(txtDest.Text); if (p != null) txtDest.Text = p; };
        DropFolder(txtSrc); DropFolder(txtDest); DropIgnoreFile(txtExclude);
        btnBench.Click += (s, e) => RunBench();
        btnBench.ForeColor = Theme.Text;
        txtSrc.TextChanged += (s, e) => { btnBench.ForeColor = Theme.Text; MarkBenchNeed(txtSrc.Text); };

        cmbExtract.SelectedIndexChanged += (s, e) =>
        {
            ui.Extract = UiOptions.ExtractValue(cmbExtract.SelectedIndex);
            Settings.Patch("ui", "extract", "\"" + ui.Extract + "\"");
            ApplyUiRules();
        };
        btnArc.Click += (s, e) =>
        {
            using var d = new OpenFileDialog { Filter = I18n.T("dlg.filter") };
            if (d.ShowDialog() == DialogResult.OK) { txtArc.Text = d.FileName; if (string.IsNullOrWhiteSpace(txtOut.Text)) txtOut.Text = Path.GetDirectoryName(d.FileName); }
        };
        btnOut.Click += (s, e) => { var p = PickFolder(txtOut.Text); if (p != null) txtOut.Text = p; };
        DropFolder(txtOut);
        txtArc.AllowDrop = true;
        txtArc.DragEnter += (s, e) => { if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy; };
        txtArc.DragDrop += (s, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] ps && ps.Length > 0) txtArc.Text = ps[0]; };

        cmbPackUp.SelectedIndexChanged += (s, e) =>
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
        chkManifestUp.CheckedChanged += (s, e) => cmbMfFmtUp.Enabled = chkManifestUp.Checked;
        cmbUpMode.SelectedIndexChanged += (s, e) => ApplyUiRules();
        numVolUp.ValueChanged += (s, e) => ApplyUiRules();
        cmbMfFmtUp.SelectedIndexChanged += (s, e) => { ui.ManifestFormat = UiOptions.MfValue(cmbMfFmtUp.SelectedIndex); Settings.Patch("ui", "manifest_format", "\"" + ui.ManifestFormat + "\""); };
        DropIgnoreFile(txtExcludeUp);
        btnUpSrc.Click += (s, e) => { var p = PickFolder(txtUpSrc.Text); if (p != null) txtUpSrc.Text = p; };
        DropFolder(txtUpSrc);
        txtUpSrc.TextChanged += (s, e) => { btnBench.ForeColor = Theme.Text; MarkBenchNeed(txtUpSrc.Text); };

        btnDownOut.Click += (s, e) => { var p = PickFolder(txtDownOut.Text); if (p != null) txtDownOut.Text = p; };
        DropFolder(txtDownOut);
    }
}
