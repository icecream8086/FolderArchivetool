using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace FolderArchiver;

public sealed partial class MainForm : Form
{
    TabStrip tabs = null!;
    Panel pageHost = null!;
    Panel tpArchive = null!, tpExtract = null!, tpBackup = null!, tpRestore = null!;

    TextBox txtSrc = null!, txtDest = null!, txtExclude = null!, txtExcludeUp = null!, txtArc = null!, txtOut = null!, txtUpSrc = null!, txtUpPrefix = null!, txtUpKey = null!, txtDownKey = null!, txtDownOut = null!, txtName = null!;
    Button btnSrc = null!, btnDest = null!, btnArc = null!, btnOut = null!, btnUpSrc = null!, btnDownOut = null!, btnStart = null!, btnCancel = null!, btnOpenDest = null!, btnBench = null!;

    /// 两个页面的「tar 调度方式」互相同步时置位：避免程序写入触发对方事件（曾导致选中被规则回弹）
    bool packSync;
    PickerBox cmbLevel = null!, cmbProfileUp = null!, cmbProfileDown = null!, cmbUpMode = null!, cmbMfFmt = null!, cmbMfFmtUp = null!, cmbPack = null!, cmbPackUp = null!, cmbExtract = null!;
    NumberBox numThreads = null!, numPart = null!, numUpThreads = null!, numVol = null!, numVolUp = null!;
    CheckBox chkVerify = null!, chkSubdir = null!, chkVerifyX = null!, chkSubdir2 = null!, chkOpen = null!, chkManifest = null!, chkManifestUp = null!, chkTopDir = null!;
    Label lblSource = null!, lblDest = null!, lblLevel = null!, lblThreads = null!, lblHint = null!, lblExclude = null!, lblArchive = null!, lblOut = null!, lblStorageUp = null!, lblPrefix = null!, lblStorageDown = null!, lblKeyDown = null!, lblRestoreTo = null!, lblUpEndpoint = null!, lblDownEndpoint = null!, lblStatus = null!, lblHintBackup = null!, lblHintRestore = null!, lblUpSource = null!, lblMode = null!, lblPart = null!, lblUpThreads = null!, lblName = null!, lblVol = null!, lblHintVol = null!, lblHintExtract = null!, lblVolUp = null!, lblExcludeUp = null!, lblPack = null!, lblPackUp = null!, lblExtract = null!, lblNamePreview = null!;

    ProgressBarEx bar = null!;
    TextBox txtLog = null!;
    Button btnLang = null!, btnTheme = null!, btnFont = null!;

    System.Windows.Forms.Timer timer = null!;
    ToolTip? tipBench;
    Job? job;
    readonly EngineRuntime runtime;
    readonly Func<S3Config, IObjectStore> createStore;
    UiSettings ui = Settings.LoadUi();

    public MainForm(EngineRuntime runtime, Func<S3Config, IObjectStore> createStore)
    {
        this.runtime = runtime;
        this.createStore = createStore;
        I18n.SetLanguage(ui.Language);
        Theme.Load(ui.Theme, ui.FontScale);

        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(960, 680);
        MinimumSize = new Size(820, 600);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96F, 96F);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12), BackColor = Theme.Back };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 272));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        Controls.Add(root);

        var tabArea = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Theme.Back };
        tabArea.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        tabArea.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var tabRow = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Back };
        btnLang = new Button { Width = 56, Dock = DockStyle.Right, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleCenter };
        btnTheme = new Button { Width = 56, Dock = DockStyle.Right, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleCenter };
        btnFont = new Button { Width = 56, Dock = DockStyle.Right, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleCenter };
        btnLang.FlatAppearance.BorderSize = 0;
        btnTheme.FlatAppearance.BorderSize = 0;
        btnLang.Click += (s, e) => ShowLangMenu(btnLang);
        btnTheme.Click += (s, e) => ShowThemeMenu(btnTheme);
        btnFont.Click += (s, e) => ShowFontMenu(btnFont);
        btnFont.FlatAppearance.BorderSize = 0;

        tabs = new TabStrip { Dock = DockStyle.Fill, Font = new Font("Microsoft YaHei UI", 8.75F) };
        pageHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Back, Padding = new Padding(0, 6, 0, 0) };

        tpArchive = BuildArchiveTab();
        tpExtract = BuildExtractTab();
        tpBackup = BuildBackupTab();
        tpRestore = BuildRestoreTab();
        foreach (var pg in new[] { tpArchive, tpExtract, tpBackup, tpRestore })
        {
            pg.Dock = DockStyle.Fill;
            pg.Visible = false;
            pageHost.Controls.Add(pg);
        }
        tabs.SetTitles(new[] { "A", "B", "C", "D" });
        tabs.SelectedIndexChanged += (s, e) =>
        {
            ShowPage(tabs.SelectedIndex);
            btnStart.Text = TabButtonText();
        };
        tabRow.Controls.Add(tabs);
        tabRow.Controls.Add(btnFont);
        tabRow.Controls.Add(btnTheme);
        tabRow.Controls.Add(btnLang);
        tabs.Padding = new Padding(6, 0, 0, 0);
        tabArea.Controls.Add(tabRow, 0, 0);
        tabArea.Controls.Add(pageHost, 0, 1);
        root.Controls.Add(tabArea, 0, 0);

        var mid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Theme.Back };
        mid.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        mid.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        bar = new ProgressBarEx { Dock = DockStyle.Fill, Maximum = 100, Height = 18, Style = ProgressBarEx.Styles.Continuous };
        lblStatus = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        mid.Controls.Add(bar, 0, 0);
        mid.Controls.Add(lblStatus, 0, 1);
        root.Controls.Add(mid, 0, 1);

        txtLog = new TextBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.FixedSingle,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Font = new Font("Consolas", 9F),
        };
        root.Controls.Add(txtLog, 0, 2);

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, BackColor = Theme.Back };
        btnOpenDest = new Button { Width = 130, Height = 30 };
        btnCancel = new Button { Width = 90, Height = 30, Enabled = false };
        btnStart = new Button { Width = 120, Height = 30 };
        chkOpen = new CheckBox { AutoSize = true, Padding = new Padding(8, 6, 0, 0) };
        bottom.Controls.Add(btnOpenDest);
        bottom.Controls.Add(btnCancel);
        bottom.Controls.Add(btnStart);
        bottom.Controls.Add(chkOpen);
        root.Controls.Add(bottom, 0, 3);

        btnStart.Click += (s, e) => StartByMode();
        btnCancel.Click += (s, e) => { if (job != null) { job.RequestCancel(); Log(I18n.T("log.cancel"), Color.DarkOrange); } };
        btnOpenDest.Click += (s, e) => OpenTarget();


        AppLog.Ui = UiLog;           // 算法状态 / 测机器进度都进日志框
        LoadProfiles();
        ApplyTexts();
        ApplyUiRules();

        // 名称预览：输入变化即时刷新，时间戳每秒走一格
        txtSrc.TextChanged += (s, e) => RefreshNamePreview();
        txtDest.TextChanged += (s, e) => RefreshNamePreview();
        txtName.TextChanged += (s, e) => RefreshNamePreview();
        var namePreviewTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        namePreviewTimer.Tick += (s, e) => RefreshNamePreview();
        namePreviewTimer.Start();
        RefreshNamePreview();
        ApplyThemeNow();

        // 自测钩子：模拟用户在下拉里选一项（0 单线程 / 1 公平并行 / 2 自动），验证不被规则回弹。
        // 只跑一次；绝不能放进 ApplyUiRules（那里会被控件事件重入）
        var setPack = Environment.GetEnvironmentVariable("FA_SET_PACK");
        if (!string.IsNullOrEmpty(setPack) && cmbPack != null && int.TryParse(setPack, out var spIdx) && spIdx >= 0 && spIdx <= 2)
            cmbPack.SelectedIndex = spIdx;

        // 调试用：预填源/目标，便于自动化跑一次
        var faSrc = Environment.GetEnvironmentVariable("FA_SRC");
        var faDst = Environment.GetEnvironmentVariable("FA_DST");
        if (!string.IsNullOrEmpty(faSrc)) { txtSrc.Text = faSrc; txtDest.Text = faDst ?? Path.GetDirectoryName(faSrc.TrimEnd('\\')); }

        // 调试：模拟把 .gitignore 拖进排除框
        var faDrop = Environment.GetEnvironmentVariable("FA_DROP_IGNORE");
        if (!string.IsNullOrEmpty(faDrop) && File.Exists(faDrop))
        {
            var res = GitIgnoreSupport.Load(faDrop);
            txtExclude.Text = faDrop;
            Log(I18n.T("log.excludeFrom", Path.GetFileName(faDrop), res.Rules));
        }

        if (int.TryParse(Environment.GetEnvironmentVariable("FA_BAR"), out var faBar))
        {
            bar.Value = faBar;
            if (faBar >= 100) bar.BarColor = Color.FromArgb(70, 180, 110);
            AppLog.Info($"FA_BAR={faBar} → bar.Value={bar.Value} max={bar.Maximum} color={bar.BarColor}");
        }

        if (Environment.GetEnvironmentVariable("FA_MANIFEST") == "1" && chkManifest != null)
            chkManifest.Checked = true;

        if (Environment.GetEnvironmentVariable("FA_UP_MODE") == "1" && cmbUpMode != null)
            cmbUpMode.SelectedIndex = 1;

        // 调试/截图用：FA_START_TAB=0..3 指定初始页（要在 ApplyTexts 之后，否则被 SetTitles 复位）
        if (int.TryParse(Environment.GetEnvironmentVariable("FA_START_TAB"), out var startTab) && startTab >= 0 && startTab <= 3)
        {
            tabs.SelectedIndex = startTab;
            ShowPage(startTab);
            btnStart.Text = TabButtonText();
        }
        lblStatus.Text = I18n.T("status.ready");
        Log(I18n.T("log.engine") + "OpenDAL + zstd");
    }

    // ---------------- 语言 / 主题（两个小按钮 + 下拉） ----------------
    void ShowLangMenu(Control anchor)
    {
        var m = new ContextMenuStrip { BackColor = Theme.Surface, ForeColor = Theme.Text, ShowImageMargin = false };
        void Add(string text, string value)
        {
            var it = new ToolStripMenuItem(text) { Checked = ui.Language == value, ForeColor = Theme.Text, BackColor = Theme.Surface };
            it.Click += (s, e) => { ui.Language = value; I18n.SetLanguage(value); ApplyTexts(); ApplyThemeNow(); };
            m.Items.Add(it);
        }
        Add(I18n.T("menu.auto"), "auto");
        Add(I18n.T("menu.zh"), "zh");
        Add(I18n.T("menu.en"), "en");
        m.Show(anchor, new Point(0, anchor.Height));
    }

    void ShowFontMenu(Control anchor)
    {
        var m = new ContextMenuStrip { BackColor = Theme.Surface, ForeColor = Theme.Text, ShowImageMargin = false, Font = Theme.P.UI };
        void Add(string text, float scale)
        {
            var it = new ToolStripMenuItem(text) { Checked = Math.Abs(ui.FontScale - scale) < 0.01f, ForeColor = Theme.Text, BackColor = Theme.Surface };
            it.Click += (s, e) =>
            {
                ui.FontScale = scale;
                Theme.Load(ui.Theme, ui.FontScale);
                ApplyThemeNow();
            };
            m.Items.Add(it);
        }
        Add(I18n.T("menu.fontSmall"), 0.9f);
        Add(I18n.T("menu.fontNormal"), 1.0f);
        Add(I18n.T("menu.fontLarge"), 1.15f);
        m.Show(anchor, new Point(0, anchor.Height));
    }

    void ShowThemeMenu(Control anchor)
    {
        var m = new ContextMenuStrip { BackColor = Theme.Surface, ForeColor = Theme.Text, ShowImageMargin = false };
        void Add(string text, string value)
        {
            var it = new ToolStripMenuItem(text) { Checked = ui.Theme == value, ForeColor = Theme.Text, BackColor = Theme.Surface };
            it.Click += (s, e) => { ui.Theme = value; Theme.Load(value); ApplyThemeNow(); };
            m.Items.Add(it);
        }
        Add(I18n.T("menu.auto"), "auto");
        Add(I18n.T("menu.light"), "light");
        Add(I18n.T("menu.dark"), "dark");
        m.Show(anchor, new Point(0, anchor.Height));
    }

    void ApplyThemeNow()
    {
        Theme.Apply(this);
        BackColor = Theme.Back;
        txtLog.BackColor = Theme.Surface;
        txtLog.ForeColor = Theme.Text;
        foreach (var b in new[] { btnLang, btnTheme, btnFont })
        {
            if (b == null) continue;
            b.BackColor = Theme.Back;
            b.ForeColor = Theme.Subtle;
            b.FlatAppearance.MouseOverBackColor = Theme.Surface;
        }
        bar.ForeColor = Theme.Accent;
        if (bar != null && bar.Value == 0) bar.BarColor = Theme.Accent;
        if (Theme.IsDark)
        {
            Native.UseClassicPaint(tabs);
            Native.UseDarkScrollbars(txtLog);
        }
        else
        {
            Native.UseDefaultTheme(tabs);
            Native.UseDefaultTheme(txtLog);
        }
        tabs.BackColor = Theme.Back;
        // Theme.Apply 会把所有按钮前景色重置成主题色，基准标记要在这之后再刷一次
        MarkBenchNeed(txtSrc != null ? txtSrc.Text : "");
    }

    void ApplyTexts()
    {
        Text = I18n.T("app.title");
        var keep = Math.Max(0, tabs.SelectedIndex);
        tabs.SetTitles(new[] { I18n.T("tab.archive"), I18n.T("tab.extract"), I18n.T("tab.backup"), I18n.T("tab.restore") });
        tabs.SelectedIndex = keep;
        ShowPage(keep);

        lblSource.Text = I18n.T("lbl.source");
        lblDest.Text = I18n.T("lbl.dest");
        lblLevel.Text = I18n.T("lbl.level");
        lblThreads.Text = I18n.T("lbl.threads");
        lblHint.Text = I18n.T("lbl.threadsHint");
        lblExclude.Text = I18n.T("lbl.exclude");
        lblArchive.Text = I18n.T("lbl.archive");
        lblOut.Text = I18n.T("lbl.out");
        lblUpSource.Text = I18n.T("lbl.source");
        lblStorageUp.Text = I18n.T("lbl.storage");
        lblPrefix.Text = I18n.T("lbl.prefix");
        lblStorageDown.Text = I18n.T("lbl.storage");
        lblKeyDown.Text = I18n.T("lbl.key");
        lblRestoreTo.Text = I18n.T("lbl.restoreTo");
        lblMode.Text = I18n.T("lbl.mode");
        lblPart.Text = I18n.T("lbl.part");
        var modeIdx = cmbUpMode != null ? Math.Max(0, cmbUpMode.SelectedIndex) : 0;
        cmbUpMode?.SetItems(new[] { I18n.T("mode.stream"), I18n.T("mode.multipart") }, modeIdx);
        if (numPart != null) numPart.Enabled = modeIdx == 1;
        UpdateZstdHint();
        lblUpThreads.Text = I18n.T("lbl.upThreads");
        lblHintRestore.Text = I18n.T("hint.restore");
        lblVolUp.Text = I18n.T("lbl.vol");
        lblPack.Text = I18n.T("lbl.pack");
        if (lblPackUp != null) lblPackUp.Text = I18n.T("lbl.pack");
        if (lblExtract != null) lblExtract.Text = I18n.T("lbl.extract");
        cmbExtract?.SetItems(ExtractTexts(), Math.Max(0, cmbExtract.SelectedIndex));
        cmbLevel?.SetItems(LevelTexts(), Math.Max(0, cmbLevel.SelectedIndex));
        cmbPack?.SetItems(PackTexts(), Math.Max(0, cmbPack.SelectedIndex));
        cmbPackUp?.SetItems(PackTexts(), Math.Max(0, cmbPackUp.SelectedIndex));
        if (lblHintExtract != null) lblHintExtract.Text = I18n.T("hint.extractVolumes");

        foreach (var b in new[] { btnSrc, btnDest, btnArc, btnOut, btnUpSrc, btnDownOut }) b.Text = I18n.T("btn.browse");
        chkVerify.Text = I18n.T("chk.verify");
        chkVerifyX.Text = I18n.T("chk.verify");
        chkSubdir.Text = I18n.T("chk.subdir");
        chkSubdir2.Text = I18n.T("chk.subdir");
        chkOpen.Text = I18n.T("chk.openAfter");
        cmbLevel.SelectedIndexChanged += (s2, e2) => UpdateZstdHint();
        numThreads.ValueChanged += (s2, e2) => UpdateZstdHint();
        chkTopDir.Text = I18n.T("chk.topDir");
        lblExcludeUp.Text = I18n.T("lbl.excludeUp");
        txtExcludeUp.PlaceholderText = I18n.T("ph.exclude");
        chkManifest.Text = I18n.T("chk.manifest");
        var mfTexts = new[] { I18n.T("mf.txt"), I18n.T("mf.json"), I18n.T("mf.both") };
        cmbMfFmt?.SetItems(mfTexts, MfIndex(ui.ManifestFormat));
        cmbMfFmtUp?.SetItems(mfTexts, MfIndex(ui.ManifestFormat));
        chkManifestUp.Text = I18n.T("chk.manifestUp");
        btnCancel.Text = I18n.T("btn.cancel");
        btnOpenDest.Text = I18n.T("btn.openTarget");
        btnStart.Text = TabButtonText();

        lblName.Text = I18n.T("lbl.name");
        lblVol.Text = I18n.T("lbl.vol");
        txtName.PlaceholderText = I18n.T("ph.name");
        var tip = new ToolTip();
        tip.SetToolTip(numVol, I18n.T("hint.volumes"));
        tip.SetToolTip(chkManifest, I18n.T("tip.manifest"));
        tip.SetToolTip(numVolUp, I18n.T("hint.volumes"));
        // 归档页/解包页的分卷提示
        var volHint = tpArchive.Controls.Find("volHint", true).FirstOrDefault();
        if (volHint != null) volHint.Text = I18n.T("hint.noVolumes");
        txtExclude.PlaceholderText = I18n.T("ph.exclude");
        txtDownKey.PlaceholderText = I18n.T("ph.key");
        txtUpKey.PlaceholderText = I18n.T("ph.keyAuto");
        txtUpPrefix.PlaceholderText = I18n.T("ph.prefix");
        if (btnLang != null) btnLang.Text = I18n.T("menu.language");
        if (btnTheme != null) btnTheme.Text = I18n.T("menu.theme");
        if (btnFont != null) btnFont.Text = I18n.T("menu.font");
    }

    /// 把 .gitignore 文件拖到排除框：解析后把规则写进输入框（可继续手改）
    void DropIgnoreFile(TextBox box)
    {
        box.AllowDrop = true;
        box.DragEnter += (s, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
        };
        box.DragDrop += (s, e) =>
        {
            var paths = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (paths == null || paths.Length == 0) return;
            var file = paths[0];
            var res = GitIgnoreSupport.Load(file);
            if (res.Rules == 0)
            {
                Log(I18n.T("log.warn") + I18n.T("log.noRules", Path.GetFileName(file), string.Join("; ", res.Warnings.Take(2))), Color.DarkOrange);
                return;
            }
            box.Text = file;
            Log(I18n.T("log.excludeFrom", Path.GetFileName(file), res.Rules));
            foreach (var w in res.Warnings.Take(3)) Log(I18n.T("log.warn") + w, Color.DarkOrange);
        };
    }

    static string MfValue(int idx) => idx switch { 1 => "json", 2 => "both", _ => "txt" };

    static int MfIndex(string v) => v switch { "json" => 1, "both" => 2, _ => 0 };

    void ShowPage(int idx)
    {
        var pages = new[] { tpArchive, tpExtract, tpBackup, tpRestore };
        for (int i = 0; i < pages.Length; i++) if (pages[i] != null) pages[i].Visible = i == idx;
    }

    string TabButtonText() => Math.Max(0, tabs.SelectedIndex) switch
    {
        0 => I18n.T("btn.start.archive"),
        1 => I18n.T("btn.start.extract"),
        2 => I18n.T("btn.start.backup"),
        _ => I18n.T("btn.start.restore"),
    };

    // ---------------- 页面 ----------------
    static TableLayoutPanel Grid(int rows)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = rows, Padding = new Padding(8) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int i = 0; i < rows; i++) t.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        return t;
    }

    static void Row(TableLayoutPanel t, int r, Label label, Control c, Control side = null)
    {
        label.Dock = DockStyle.Fill;
        label.TextAlign = ContentAlignment.MiddleLeft;
        t.Controls.Add(label, 0, r);
        c.Dock = DockStyle.Fill;
        c.Margin = new Padding(0, 3, 4, 3);
        t.Controls.Add(c, 1, r);
        if (side != null)
        {
            side.Dock = DockStyle.Fill;
            side.Margin = new Padding(4, 3, 0, 3);
            t.Controls.Add(side, 2, r);
        }
    }

    static TextBox Txt() => new TextBox { AllowDrop = true };
    static Label Lbl() => new Label { AutoSize = true };
    static Label Hint() => new Label { AutoSize = true, Padding = new Padding(0, 10, 0, 0), Tag = "hint" };

    void DropFolder(TextBox box)
    {
        box.AllowDrop = true;
        box.DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
        box.DragDrop += (s, e) =>
        {
            var paths = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (paths == null || paths.Length == 0) return;
            box.Text = Directory.Exists(paths[0]) ? paths[0] : Path.GetDirectoryName(paths[0]);
        };
    }

    static string PickFolder(string initial)
    {
        using var d = new FolderBrowserDialog { ShowNewFolderButton = true };
        if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial)) d.SelectedPath = initial;
        return d.ShowDialog() == DialogResult.OK ? d.SelectedPath : null;
    }

    void LoadProfiles()
    {
        List<string> names;
        string active;
        try { names = Settings.Profiles(out active); } catch { names = new List<string>(); active = ""; }
        if (names.Count == 0) names.Add("(none)");
        var idx = names.FindIndex(x => string.Equals(x, active, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) idx = 0;
        cmbProfileUp.SetItems(names, idx);
        cmbProfileDown.SetItems(names, idx);
        cmbProfileUp.SelectedIndexChanged += (s, e) => UpdateHints();
        cmbProfileDown.SelectedIndexChanged += (s, e) => UpdateHints();
        UpdateHints();
    }

    void UpdateHints()
    {
        foreach (var (cb, lbl, pfx) in new[] { (cmbProfileUp, lblUpEndpoint, txtUpPrefix), (cmbProfileDown, lblDownEndpoint, (TextBox)null) })
        {
            if (lbl == null) continue;
            var name = cb.SelectedItem?.ToString();
            if (string.IsNullOrEmpty(name) || name == "(none)") { lbl.Text = I18n.T("status.notConfigured"); continue; }
            try
            {
                var cfg = Settings.Load(name);
                lbl.Text = $"{cfg.Endpoint} · bucket={cfg.Bucket}";
                if (pfx != null)
                {
                    // 切 profile 时虚拟目录跟着换（用户手改过也以 profile 为准，避免“看着 A、实际传 B”）
                    pfx.Text = cfg.Prefix;
                    if (numPart != null) numPart.Value = cfg.PartSizeMb;
                }
            }
            catch (Exception ex) { lbl.Text = ex.Message; }
        }
    }

    /// 源卷没有机器基准时，把「测机器」按钮标成橙色（只改颜色 + tooltip，不动文字，
    /// 免得按钮宽度变化让布局跳；输入过程中的半截路径、不存在的路径一律保持中性）
    void MarkBenchNeed(string src)
    {
        try
        {
            if (btnBench == null) return;
            string path = (src ?? "").Trim();
            bool known = path.Length > 0 && (Directory.Exists(path) || File.Exists(path));
            bool covered = !known || Bench.CoversSource(path);      // 路径还不成立时别乱标
            btnBench.ForeColor = covered ? Theme.Text : Color.FromArgb(214, 154, 60);
            tipBench.SetToolTip(btnBench, covered
                ? I18n.T("bench.tip")
                : I18n.T("bench.needForVolume", VolumeOf(path)));
        }
        catch { }
    }

    /// 开跑时再提醒一次（日志框里，颜色偏橙；不影响流程）
    void WarnIfNoBench(string src)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(src)) return;
            if (Bench.CoversSource(src)) return;
            Log(I18n.T("bench.needForVolume", VolumeOf(src)), Color.FromArgb(214, 154, 60));
        }
        catch { }
    }

    static string VolumeOf(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\", System.StringComparison.Ordinal)) return full.Split('\\').Skip(2).FirstOrDefault() ?? "UNC";
            return Path.GetPathRoot(full)?.TrimEnd('\\') ?? full;
        }
        catch { return path ?? ""; }
    }

    /// 引擎/探针推过来的“用户该看见”的一行（可能在工作线程，封送回 UI 线程）
    void UiLog(string text)
    {
        if (!IsHandleCreated) return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                try { Log(text, Color.Gainsboro); } catch { }
            }));
        }
        catch { }
    }

    void Log(string text, Color? color = null)
    {
        txtLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {text}{Environment.NewLine}");
        if (color.HasValue) lblStatus.ForeColor = color.Value;
        try
        {
            if (color == Color.Firebrick) AppLog.Error(text);
            else if (color == Color.DarkOrange) AppLog.Warn(text);
            else AppLog.Info(text);
        }
        catch { }
    }

    void SetStatus(string text, Color? color = null)
    {
        lblStatus.Text = text;
        lblStatus.ForeColor = color ?? Theme.Text;
    }

    void SetRunning(bool running)
    {
        btnStart.Enabled = !running;
        btnCancel.Enabled = running;
        tabs.Enabled = !running; pageHost.Enabled = !running;
    }

    void OpenTarget()
    {
        string d = tabs.SelectedIndex switch
        {
            0 => txtDest.Text,
            1 => txtOut.Text,
            2 => txtUpSrc.Text,
            _ => txtDownOut.Text,
        };
        if (!string.IsNullOrWhiteSpace(d) && Directory.Exists(d)) System.Diagnostics.Process.Start("explorer.exe", d);
    }

    void StartByMode()
    {
        if (job != null) return;
        txtLog.Clear();
        bar.Style = ProgressBarEx.Styles.Marquee;

        try
        {
            switch (tabs.SelectedIndex)
            {
                case 0:
                {
                    var src = txtSrc.Text.Trim();
                    var dst = txtDest.Text.Trim();
                    if (string.IsNullOrEmpty(dst) && !string.IsNullOrEmpty(src)) { dst = Path.GetDirectoryName(src.TrimEnd('\\')); txtDest.Text = dst; }
                    WarnIfNoBench(src);
                    job = Engine.StartArchive(new ArchiveRequest
                    {
                        Runtime = runtime,
                        Source = src,
                        DestDir = dst,
                        Level = Level(),
                        Threads = (int)numThreads.Value,
                        GitIgnorePath = txtExclude.Text,
                        OutFileName = txtName.Text,
                        VolumeMb = (int)numVol.Value,
                        Manifest = chkManifest.Checked,
                        ManifestFormat = ui.ManifestFormat,
                        IncludeTopDir = chkTopDir.Checked,
                        Pack = PackMode(),
                    }, new Progress<JobState>(OnProgress));
                    break;
                }
                case 1:
                {
                    var arc = txtArc.Text.Trim();
                    var outDir = txtOut.Text.Trim();
                    if (string.IsNullOrEmpty(outDir) && !string.IsNullOrEmpty(arc)) { outDir = Path.GetDirectoryName(arc); txtOut.Text = outDir; }
                    bool strip = false;
                    if (chkSubdir.Checked)
                    {
                        strip = Engine.HasTopLevel(runtime.Tools, arc);
                        if (strip) Log(I18n.T("log.stripOn"));
                        else Log(I18n.T("log.stripOff"));
                    }
                    job = Engine.StartExtract(new ExtractRequest
                    {
                        Runtime = runtime,
                        ArchivePath = arc,
                        OutDir = outDir,
                        Subdir = chkSubdir.Checked,
                        StripTop = strip,
                        ExtractMode = ExtractValue(cmbExtract.SelectedIndex),
                    }, new Progress<JobState>(OnProgress));
                    break;
                }
                case 2:
                {
                    var cfg = Settings.Load(cmbProfileUp.SelectedItem?.ToString());
                    if (string.IsNullOrEmpty(cfg.Endpoint)) throw new InvalidOperationException(I18n.T("status.notConfigured"));
                    var src = txtUpSrc.Text.Trim();
                    var key = txtUpKey.Text.Trim().TrimStart('/');
                    if (string.IsNullOrEmpty(key))
                    {
                        var leaf = Path.GetFileName(src.TrimEnd('\\'));
                        var pfx = txtUpPrefix.Text.Trim().Trim('/', '\\');
                        key = (pfx.Length > 0 ? pfx + "/" : "") + leaf + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".tar.zst";
                        txtUpKey.Text = key;
                    }
                    bool multipart = cmbUpMode.SelectedIndex == 1;
                    int partMb = multipart ? (int)numPart.Value : 0;
                    int upThreads = multipart ? (int)numUpThreads.Value : 1;
                    // 分片大小是全局成本参数（A 操作 = PUT 次数），改了就直接写回 archiver.toml
                    if (partMb > 0) { Settings.Patch("s3", "part_size_mb", partMb.ToString()); cfg.PartSizeMb = partMb; }
                    WarnIfNoBench(src);
                    job = Engine.StartArchive(new ArchiveRequest
                    {
                        Runtime = runtime,
                        Source = src,
                        Level = Level(),
                        Threads = (int)numThreads.Value,
                        GitIgnorePath = txtExcludeUp.Text,
                        Storage = createStore(cfg),
                        Key = key,
                        PartMb = partMb,
                        Multipart = multipart,
                        UpThreads = upThreads,
                        Manifest = chkManifestUp.Checked,
                        ManifestFormat = ui.ManifestFormat,
                        VolumeMb = (int)numVolUp.Value,
                        Pack = PackValue(cmbPackUp.SelectedIndex),
                    }, new Progress<JobState>(OnProgress));
                    Log(ZstdSummary() + I18n.T("log.fromArchive"));
                    Log("s3://" + cfg.Bucket + "/" + key + "  (" + cfg.Endpoint + ")" +
                        (multipart
                            ? I18n.T("log.partMode", partMb, upThreads)
                            : I18n.T("log.streamMode", cfg.PartSizeMb)));
                    break;
                }
                default:
                {
                    var cfg = Settings.Load(cmbProfileDown.SelectedItem?.ToString());
                    if (string.IsNullOrEmpty(cfg.Endpoint)) throw new InvalidOperationException(I18n.T("status.notConfigured"));
                    var key = txtDownKey.Text.Trim().TrimStart('/');
                    if (string.IsNullOrEmpty(key)) throw new InvalidOperationException(I18n.T("lbl.key"));
                    var outDir = txtDownOut.Text.Trim();
                    if (string.IsNullOrEmpty(outDir)) throw new InvalidOperationException(I18n.T("lbl.restoreTo"));
                    job = Engine.StartExtract(new ExtractRequest
                    {
                        Runtime = runtime,
                        OutDir = outDir,
                        Subdir = chkSubdir2.Checked,
                        StripTop = chkSubdir2.Checked,
                        Storage = createStore(cfg),
                        Key = key,
                        ExtractMode = ExtractValue(cmbExtract.SelectedIndex),
                    }, new Progress<JobState>(OnProgress));
                    Log("s3://" + cfg.Bucket + "/" + key + "  →  " + outDir);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            Log(I18n.T("log.cantStart") + ex.Message, Color.Firebrick);
            SetStatus(I18n.T("log.cantStart") + ex.Message, Color.Firebrick);
            bar.Style = ProgressBarEx.Styles.Blocks;
            job = null;
            return;
        }

        SetRunning(true);
        bar.Style = ProgressBarEx.Styles.Continuous;
        bar.BarColor = Theme.Accent;
        bar.Value = 0;
        SetStatus(I18n.T("status.running"));
        _ = RunJobAsync(job);
    }

    int Level() => cmbLevel.SelectedIndex switch { 0 => -1, 1 => 1, 2 => 3, 3 => 9, 4 => 15, _ => 19 };

    static string[] LevelTexts() => new[] { I18n.T("lvl.auto"), I18n.T("lvl.1"), I18n.T("lvl.3"), I18n.T("lvl.9"), I18n.T("lvl.15"), I18n.T("lvl.19") };

    static string[] PackTexts() => new[] { I18n.T("pack.single"), I18n.T("pack.fair"), I18n.T("pack.auto") };
    static string[] ExtractTexts() => new[] { I18n.T("ex.single"), I18n.T("ex.parallel"), I18n.T("ex.auto") };
    static int ExtractIndex(string v) => v switch { "single" => 0, "parallel" => 1, _ => 2 };
    static string ExtractValue(int idx) => idx switch { 0 => "single", 1 => "parallel", _ => "auto" };
    static int PackIndex(string v) => v switch { "fair" => 1, "auto" => 2, _ => 0 };
    static string PackValue(int idx) => idx switch { 1 => "fair", 2 => "auto", _ => "single" };

    string PackMode() => PackValue(cmbPack.SelectedIndex);

    /// 备份页没有独立的 zstd 控件：级别/线程沿用归档页，这里显示出来免得误会
    string ZstdSummary()
    {
        int lv = Level();
        string levelText = lv < 0 ? "auto" : lv.ToString();
        string th = numThreads.Value == 0 ? I18n.T("unit.allCores") : ((int)numThreads.Value).ToString();
        return I18n.T("summary.zstd", levelText, th);
    }

    /// 「测机器」：探源卷的每文件成本曲线、顺序带宽、进程启动成本与 zstd 各档能力，写入 bench.toml
    void RunBench()
    {
        // 源空/路径不存在时只提示，不要抛（Directory.GetParent("") 会直接 ArgumentException）
        var root2 = (txtSrc.Text ?? "").Trim();
        try
        {
            if (root2.Length == 0 || !Directory.Exists(root2))
            {
                var up = root2.Length > 0 ? Directory.GetParent(root2)?.FullName : null;
                root2 = !string.IsNullOrEmpty(up) && Directory.Exists(up) ? up : "";
            }
        }
        catch { root2 = ""; }
        if (root2.Length == 0 || !Directory.Exists(root2))
        {
            // 没选源就先让用户选一个（测完顺便填进源，别让按钮看着像没作用）
            var pick = PickFolder(txtSrc.Text);
            if (pick == null)
            {
                lblHint.Text = I18n.T("bench.noSrc");
                return;
            }
            txtSrc.Text = pick;
            root2 = pick;
        }
        btnBench.Enabled = false;
        var oldHint = lblHint.Text;
        lblHint.Text = I18n.T("bench.running", I18n.T("bench.full"));
        Log(I18n.T("bench.running", I18n.T("bench.full")), Color.DarkOrange);
        var th = new Thread(() =>
        {
            try
            {
                // 每一行都进日志框：测机器要几十秒，光看着不动会以为卡了
                var d = Bench.Probe(root2!, true, w => UiLog(I18n.T("ui.benchStep", w)));
                if (d.Error.Length > 0)
                {
                    AppLog.Warn(d.Error);
                    if (IsHandleCreated)
                        BeginInvoke(new Action(() =>
                        {
                            lblHint.Text = oldHint;
                            btnBench.Enabled = true;
                            MessageBox.Show(this, d.Error + Environment.NewLine + Environment.NewLine +
                                                  I18n.T("bench.notSaved", Bench.FilePath),
                                            I18n.T("bench.btn"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }));
                    return;
                }
                Bench.Save(d);
                if (IsHandleCreated) BeginInvoke(new Action(() => MarkBenchNeed(txtSrc.Text)));
                double min = d.Tau.Count > 0 ? Math.Round(d.Tau.Values.Min(), 1) : 0;   // 失败已在上面拦掉，这里必然有值
                string summary = I18n.T("bench.summary", min, d.Knee, d.RSeqMbS, d.SpawnTarMs, d.SpawnZstdMs);
                if (IsHandleCreated)
                    BeginInvoke(new Action(() =>
                    {
                        lblHint.Text = summary;
                        btnBench.Enabled = true;
                        MessageBox.Show(this, summary + Environment.NewLine + Environment.NewLine +
                                              I18n.T("bench.written", Bench.FilePath),
                                        I18n.T("bench.btn"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }));
            }
            catch (Exception ex)
            {
                AppLog.Warn(I18n.T("bench.fail", ex.Message));
                if (IsHandleCreated)
                    BeginInvoke(new Action(() =>
                    {
                        lblHint.Text = string.IsNullOrWhiteSpace(oldHint) ? I18n.T("bench.fail", ex.Message) : oldHint;
                        btnBench.Enabled = true;
                    }));
            }
        }) { IsBackground = true };
        th.Start();
    }

    /// 统一的 UI 互斥规则：流式不分卷、不并行打包；分卷不写分段；S3 恢复恒串行
    /// 输出名实时预览：源/名字一变就刷新，另外每秒走一格（时间戳会走，别让用户以为还是上次那个）
    void RefreshNamePreview()
    {
        if (lblNamePreview == null || txtName == null || txtSrc == null) return;
        var src = txtSrc.Text.Trim();
        if (src.Length == 0) { lblNamePreview.Text = ""; return; }

        var leaf = Path.GetFileName(src.TrimEnd('\\'));
        if (!Directory.Exists(src)) { lblNamePreview.Text = ""; return; }

        var dest = txtDest.Text.Trim();
        Func<string, bool>? exists = dest.Length == 0 ? null : n => File.Exists(Path.Combine(dest, n));
        var peek = OutputName.Peek(txtName.Text, leaf, DateTime.Now, exists);
        lblNamePreview.Text = I18n.T("hint.willWrite", peek.FileName) + (peek.Renamed ? "  " + I18n.T("hint.nameTaken") : "");
    }

    void ApplyUiRules()
    {
        if (cmbUpMode == null || numPart == null) return;
        // 构造期间事件会早于其它控件创建，逐个判空
        bool ready = numVolUp != null && cmbPackUp != null && lblHintBackup != null;
        bool mp = cmbUpMode.SelectedIndex == 1;

        // 规则本身抽到 UploadUiPolicy（纯函数，可单测、可用 Z3 证明互斥性）
        var state = UploadUiPolicy.Normalize(mp, (int)numVolUp.Value, cmbPackUp.SelectedIndex);

        // 分片大小 / 上传线程只在分片模式可用
        numPart.Enabled = UploadUiPolicy.PartEnabled(state);
        if (numUpThreads != null) numUpThreads.Enabled = UploadUiPolicy.ThreadsEnabled(state);

        if (!ready) return;

        // 流式：不分卷、不并行打包（两者都需要先落盘）
        if (!state.Multipart)
        {
            if (numVolUp.Value != 0) { numVolUp.Value = 0; }
            numVolUp.Enabled = false;
            if (cmbPackUp.SelectedIndex != 0)
            {
                // 只约束备份页本身：绝不能顺着同步把归档页的「自动/公平并行」也按回去
                packSync = true;
                try { cmbPackUp.SelectedIndex = 0; } finally { packSync = false; }
            }
            cmbPackUp.Enabled = false;
        }
        else
        {
            numVolUp.Enabled = UploadUiPolicy.VolumeEnabled(state);
            cmbPackUp.Enabled = UploadUiPolicy.PackEnabled(state);
        }

        // 标签也跟着变色，禁用状态一眼能看出来
        if (lblPart != null) lblPart.ForeColor = mp ? Theme.Text : Theme.Subtle;
        if (lblUpThreads != null) lblUpThreads.ForeColor = mp ? Theme.Text : Theme.Subtle;
        if (lblVolUp != null) lblVolUp.ForeColor = mp ? Theme.Text : Theme.Subtle;
        if (lblPackUp != null) lblPackUp.ForeColor = mp ? Theme.Text : Theme.Subtle;

        // 提示保持一行（长说明放 tooltip，避免被面板裁掉）
        string hint = mp ? I18n.T("hint.multipart") : I18n.T("hint.backup");
        lblHintBackup.Text = hint + "  ｜  " + ZstdSummary();

        var tips = new ToolTip();
        if (!mp)
        {
            tips.SetToolTip(numVolUp, I18n.T("hint.streamLock"));
            tips.SetToolTip(cmbPackUp, I18n.T("hint.streamLock"));
            tips.SetToolTip(numPart, I18n.T("hint.streamLock"));
            tips.SetToolTip(numUpThreads, I18n.T("hint.streamLock"));
        }
        else
        {
            tips.SetToolTip(numVolUp, I18n.T("hint.volNoSeg"));
            tips.SetToolTip(cmbPackUp, I18n.T("hint.volNoSeg"));
            tips.SetToolTip(numPart, I18n.T("hint.multipart"));
            tips.SetToolTip(numUpThreads, I18n.T("hint.multipart"));
        }

        if (Environment.GetEnvironmentVariable("FA_DUMP_UI") == "1")
            AppLog.Info($"UI规则 mp={mp} vol={numVolUp.Value}/{numVolUp.Enabled} pack={cmbPackUp.SelectedIndex}/{cmbPackUp.Enabled} part={numPart.Enabled} up={numUpThreads.Enabled}"
                + $" · 归档包索引={cmbPack?.SelectedIndex} 备份包索引={cmbPackUp?.SelectedIndex} 基准可用={Bench.Usable()} 用户选过={ui.PackUser}"
                + $" · ui.Pack={ui.Pack} toml={Settings.TomlPath}({File.Exists(Settings.TomlPath)})");

        // 恢复页：S3 恒串行
        if (lblHintRestore != null)
        {
            bool parallel = cmbExtract != null && cmbExtract.SelectedIndex != 0;
            lblHintRestore.Text = I18n.T("hint.restore") + (parallel ? "  ｜  " + I18n.T("hint.s3Serial") : "");
            if (cmbExtract != null) new ToolTip().SetToolTip(cmbExtract, I18n.T("hint.s3Serial"));
        }
    }

    void UpdateZstdHint()
    {
        if (lblHintBackup == null) return;
        bool mp = cmbUpMode != null && cmbUpMode.SelectedIndex == 1;
        lblHintBackup.Text = (mp ? I18n.T("hint.multipart") : I18n.T("hint.backup")) + "  ｜  " + ZstdSummary() + I18n.T("log.fromArchive");
    }

    /// 进度回调（Engine 侧线程 → UI 线程）
    void OnProgress(JobState st)
    {
        double pct = st.TotalBytes > 0 ? Math.Min(100.0, 100.0 * st.SrcBytes / st.TotalBytes) : 0;
        if (st.TotalBytes > 0) { bar.Style = ProgressBarEx.Styles.Continuous; bar.Value = (int)pct; }

        string phase = job?.Kind switch
        {
            "archive" => $"{Fmt.Human(st.SrcBytes)} / {Fmt.Human(st.TotalBytes)} ({pct:N1}%) · {Fmt.Human(st.OutBytes)}",
            "archiveS3" or "archiveS3Mp" => $"{Fmt.Human(st.SrcBytes)} / {Fmt.Human(st.TotalBytes)} ({pct:N1}%) · {Fmt.Human(st.OutBytes)} ↑",
            _ => $"{Fmt.Human(st.SrcBytes)} / {Fmt.Human(st.TotalBytes)} ({pct:N1}%)",
        };
        SetStatus($"{phase} · {I18n.T("unit.entries")} {st.Entries} · {Fmt.Human((long)st.Speed)}/s · {st.Elapsed:N1}s");
    }

    /// 异步等作业结束（不再 300 ms 轮询）
    async Task RunJobAsync(Job started)
    {
        JobResult r;
        try { r = await started.Completion; }
        catch (Exception ex)
        {
            var failure = ex is JobException je ? je.Failure : new JobError(JobErrorKind.Internal, ex.Message);
            r = new JobResult { Ok = false, Failure = failure };
        }

        var finished = started;
        job = null;
        finished.Dispose();
        SetRunning(false);

        if (r == null || !r.Ok) { OnJobFailed(r); return; }
        await OnJobDone(finished, r);
    }

    /// 失败/空结果：红条 + 状态行 + 日志，一处管完
    void OnJobFailed(JobResult? r)
    {
        string err = r == null ? I18n.T("status.failed") : I18n.T("status.failed") + r.Error;
        bar.BarColor = Color.FromArgb(220, 70, 70);
        bar.Value = 0;
        SetStatus(err, Color.Firebrick);
        Log(err, Color.Firebrick);
    }

    /// 成功：绿条 + 摘要 + 可选校验 + 可选打开目标
    async Task OnJobDone(Job finished, JobResult r)
    {
        bar.Style = ProgressBarEx.Styles.Continuous;
        bar.BarColor = Color.FromArgb(70, 180, 110);
        bar.Value = 100;
        SetStatus(I18n.T("status.done") + r.Final, Color.SeaGreen);
        Log(I18n.T("status.done") + r.Final, Color.SeaGreen);

        string extra = r.Parts > 0 ? $" · {r.Parts} parts" : "";
        Log($"       {Fmt.Human(r.Bytes)} · {I18n.T("unit.entries")} {r.Entries} · {r.Seconds}s{extra}", Color.SeaGreen);
        foreach (var w in r.Warnings.Take(3)) Log(I18n.T("log.warn") + w, Color.DarkOrange);
        if (!string.IsNullOrEmpty(r.Manifest)) Log(I18n.T("log.manifest") + r.Manifest, Color.SeaGreen);

        if (finished.Kind == "archive" && chkVerify.Checked)
        {
            Log(I18n.T("log.verifying"));
            bool ok = await Task.Run(() => Engine.Verify(runtime.Tools, r.Volumes.Count > 0 ? r.Volumes[0] : r.Final, r.Volumes));
            Log(ok ? I18n.T("log.verifyOk") : I18n.T("log.verifyFail"), ok ? Color.SeaGreen : Color.Firebrick);
            SetStatus((ok ? I18n.T("status.verifyOk") : I18n.T("status.verifyFail")) + r.Final, ok ? Color.SeaGreen : Color.Firebrick);
        }

        MarkBenchNeed(txtSrc.Text);          // 作业可能刚回写过自学习数据
        if (chkOpen.Checked) OpenResult(finished, r);
    }

    static void OpenResult(Job finished, JobResult r)
    {
        if (finished.Kind == "archive") System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + r.Final + "\"");
        else if (finished.Kind.StartsWith("extract", StringComparison.Ordinal) && Directory.Exists(r.Final))
            System.Diagnostics.Process.Start("explorer.exe", "\"" + r.Final + "\"");
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (Environment.GetEnvironmentVariable("FA_AUTOSTART") == "1") StartByMode();
        // 句柄已创建，这时设 uxtheme 才生效
        ApplyThemeNow();
        if (Theme.IsDark)
        {
            Native.UseClassicPaint(tabs);
            Native.UseDarkScrollbars(txtLog);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        job?.RequestCancel();
        base.OnFormClosing(e);
    }
}
