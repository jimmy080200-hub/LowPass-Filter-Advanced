using System.Diagnostics;
using System.IO.Compression;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using System.Windows.Forms;
using LowPassFilter;

namespace LowPassStudio;

/// <summary>
/// 主視窗：左側為「① 濾網類別 → ② 濾網 → ③ 參數」，右側為「④ 計算結果」的多分頁檢視。
/// 所選的濾網決定圖表與分析的對象。影像運算在背景執行緒進行，UI 只負責顯示。
/// </summary>
public sealed class MainForm : Form
{
    // 影像長邊超過此值時會先縮小。補零後的 FFT 尺寸約為 2×長邊，記憶體與時間都會隨之增加。
    private const int MaxSide = 1024;

    private static readonly FilterFamily[] Families = { FilterFamily.Frequency, FilterFamily.Spatial, FilterFamily.Advanced };
    private static readonly string[] FamilyNames = { "頻域線性濾網", "空間域濾網", "進階濾網（非線性）" };

    // 依 FilterType 的列舉順序配色（圖表與報告共用）
    private static readonly Color[] Palette =
    {
        Color.FromArgb(192, 57, 43),    // Ideal
        Color.FromArgb(43, 123, 186),   // Butterworth
        Color.FromArgb(230, 126, 34),   // Gaussian
        Color.FromArgb(142, 68, 173),   // ChebyshevI
        Color.FromArgb(22, 160, 133),   // ChebyshevII
        Color.FromArgb(183, 149, 11),   // Bessel
        Color.FromArgb(93, 109, 126),   // BoxMean
        Color.FromArgb(120, 40, 31),    // Median
        Color.FromArgb(39, 174, 96),    // Bilateral
        Color.FromArgb(233, 30, 99),    // Guided
        Color.FromArgb(52, 73, 94),     // TotalVariation
        Color.FromArgb(255, 127, 80),   // HaarWavelet
    };

    internal static Color ColorOf(FilterType t) => Palette[(int)t];

    private static readonly FilterType[] DefaultCompare = { FilterType.Ideal, FilterType.Butterworth, FilterType.Gaussian };

    // ---- 目前的影像來源（灰階與彩色二擇一） ----
    private GrayImage? _gray;
    private ColorImage? _color;
    private string _sourceName = "";
    private string _sourceDesc = "";
    private int _sourceId;               // 每次換影像就遞增

    // ---- 最近一次計算的結果 ----
    private Computed? _last;
    private FilterSettings? _lastSettings;

    private int _version;                // 每次計算遞增，用來丟棄過期的背景結果
    private bool _syncing;               // 防止 D0 的數值框與滑桿互相觸發
    private bool _loadingFilter;         // 重建濾網清單時忽略選取變更事件

    // ---- 三種濾網比較 ----
    private FilterType[] _compareTypes = (FilterType[])DefaultCompare.Clone();
    private int _compareVer;
    private string? _compareKey;         // 最近一次完成的比較所用的設定
    private string? _pendingKey;         // 計算中的比較設定

    private Surface3DForm? _surface;     // 獨立的 3D 視窗（可為 null）

    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 180 };

    // ---- 參數面板 ----
    private readonly ComboBox _cmbFamily = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
    private readonly ComboBox _cmbFilter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
    private readonly Label _lblDesc = new() { AutoSize = false, Width = 240, Height = 150 };
    private readonly Dictionary<string, NumericUpDown> _num = new();
    private readonly Dictionary<string, FlowLayoutPanel> _rows = new();
    private readonly Dictionary<string, Label> _labels = new();
    private readonly TrackBar _trkD0 = new() { Minimum = 1, Maximum = 200, Value = 30, TickFrequency = 20, Width = 240 };
    private readonly CheckBox _chkAuto = new() { Text = "參數改變時自動更新", Checked = true, AutoSize = true };
    private readonly Label _lblCutoff = new() { AutoSize = false, Width = 240, Height = 52 };
    private readonly Label _lblInfo = new() { Dock = DockStyle.Fill, AutoSize = false };
    private IReadOnlyList<FilterInfo> _familyItems = Array.Empty<FilterInfo>();

    // ---- 結果分頁 ----
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private TabPage _pageCompare = null!;

    private readonly ZoomImageBox _zIn = new();
    private readonly ZoomImageBox _zOut = new();
    private readonly ZoomImageBox[] _zCmp = { new(), new(), new(), new() };
    private GroupBox[] _cellCmp = null!;
    private TableLayoutPanel _cmpTable = null!;
    private readonly CheckBox[] _chkCmp = { Chk("輸入"), Chk("對比 1"), Chk("對比 2"), Chk("對比 3") };
    private readonly Button _btnChoose = new() { Text = "選擇比較的三種濾網…", AutoSize = true, Margin = new Padding(12, 2, 0, 0) };

    // 能量分佈（3D）
    private readonly SurfaceView _surfIn = new() { Dock = DockStyle.Fill };
    private readonly SurfaceView _surfH = new() { Dock = DockStyle.Fill };
    private readonly SurfaceView _surfOut = new() { Dock = DockStyle.Fill };
    private SurfaceView[] _energyViews = Array.Empty<SurfaceView>();
    private GroupBox _cellInSpec = null!, _cellH = null!, _cellOutSpec = null!;
    private TableLayoutPanel _energyTable = null!;
    private readonly Button _btn3D = new() { Text = "開啟 3D 能量曲面（獨立視窗）…", AutoSize = true, Margin = new Padding(12, 2, 0, 0) };
    private readonly RadioButton _rb3D = new() { Text = "3D 立體", Checked = true, AutoSize = true, Margin = new Padding(12, 6, 0, 0) };
    private readonly RadioButton _rb2D = new() { Text = "2D 平面", AutoSize = true, Margin = new Padding(4, 6, 0, 0) };
    private bool _flat;                  // 能量分佈目前是否為 2D 平面
    private readonly CheckBox _chkFocus = Chk("聚焦截止區（自動調整橫軸範圍）");
    private (double X0, double X1)? _curveFocus;   // 濾網曲線建議的橫軸範圍

    // 頻率分析
    private readonly PlotControl _plotRadial = new();
    private readonly PlotControl _plotCumul = new();
    private readonly TextBox _txtFreq = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill,
        Font = new Font("Microsoft JhengHei UI", 10f)
    };
    private IReadOnlyList<PlotControl.Series> _radialAll = Array.Empty<PlotControl.Series>();
    private IReadOnlyList<PlotControl.Series> _cumAll = Array.Empty<PlotControl.Series>();

    // 濾網曲線（只顯示目前選定的濾網）
    private readonly PlotControl _plotCurve = new();
    private IReadOnlyList<PlotControl.Series> _curveAll = Array.Empty<PlotControl.Series>();

    private readonly TextBox _txtReport = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Both,
        Dock = DockStyle.Fill,
        WordWrap = false,
        Font = new Font("Consolas", 10f)
    };

    // 圖表顯示開關（勾選框）
    private readonly CheckBox[] _chkEnergy = { Chk("輸入能量 |F|²"), Chk("濾網 H(u,v)"), Chk("輸出能量 |G|²") };
    private readonly CheckBox[] _chkFreq = { Chk("輸入"), Chk("輸出") };

    // ---- 狀態列 ----
    private readonly StatusStrip _status = new();
    private readonly ToolStripStatusLabel _lblStatus = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft, Text = "就緒" };
    private readonly ToolStripStatusLabel _lblTime = new();

    private readonly ToolStrip _toolbar = new();

    public MainForm()
    {
        Text = "頻域低通濾波工作室 — LowPassStudio";
        Font = new Font("Microsoft JhengHei UI", 9f);
        ClientSize = new Size(1280, 820);
        MinimumSize = new Size(1000, 700);
        StartPosition = FormStartPosition.CenterScreen;

        _cmbFamily.Items.AddRange(FamilyNames);
        _cmbFamily.SelectedIndex = 0;

        // 注意加入順序：WinForms 的停靠順序與加入順序有關，先加入的 Fill 最後排版
        BuildParamRows();
        BuildTabs();
        BuildLeftPanel();
        BuildStatusBar();
        BuildToolbar();

        FillFilterList(FilterType.Butterworth);   // 預設 Butterworth
        SetCompareLabels();

        _cmbFamily.SelectedIndexChanged += (_, _) => { FillFilterList(null); Schedule(); };
        _cmbFilter.SelectedIndexChanged += (_, _) =>
        {
            if (_loadingFilter) return;
            UpdateParamVisibility();
            Schedule();
        };

        _trkD0.Scroll += (_, _) =>
        {
            _syncing = true;
            _num["D0"].Value = _trkD0.Value;
            _syncing = false;
            Schedule();
        };
        _num["D0"].ValueChanged += (_, _) =>
        {
            if (_syncing) return;
            _syncing = true;
            _trkD0.Value = (int)Math.Clamp(_num["D0"].Value, _trkD0.Minimum, _trkD0.Maximum);
            _syncing = false;
            Schedule();
        };
        foreach (var kv in _num)
            if (kv.Key != "D0") kv.Value.ValueChanged += (_, _) => Schedule();

        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            if (_chkAuto.Checked) _ = RunAsync();
        };
        _tabs.SelectedIndexChanged += (_, _) => EnsureCompare();

        Shown += (_, _) => LoadSynthetic();
    }

    // =====================================================================
    // 版面建構
    // =====================================================================

    private void BuildTabs()
    {
        _tabs.TabPages.Add(Page("輸入", Cell("原始影像（滾輪縮放、拖曳移動、雙擊還原）", _zIn)));
        _tabs.TabPages.Add(Page("輸出", Cell("濾波後影像（滾輪縮放、拖曳移動、雙擊還原）", _zOut)));

        // ---- 能量分佈（3D）----
        _energyViews = new[] { _surfIn, _surfH, _surfOut };
        _cellInSpec = Cell("輸入能量 |F|²（高度 = 能量）", _surfIn);
        _cellH = Cell("濾網 H(u,v)（高度 = 保留比例）", _surfH);
        _cellOutSpec = Cell("輸出能量 |G|²（高度 = 能量）", _surfOut);
        _energyTable = Grid();
        foreach (var c in _chkEnergy) c.CheckedChanged += (_, _) => RelayoutEnergy();
        foreach (var v in _energyViews) v.ViewChanged += (_, _) => SyncViews(v);
        _btn3D.Click += (_, _) => Open3D();
        _rb3D.CheckedChanged += (_, _) => { if (_rb3D.Checked) SetFlat(false); };
        _rb2D.CheckedChanged += (_, _) => { if (_rb2D.Checked) SetFlat(true); };
        var energyTop = Bar(_chkEnergy[0], _chkEnergy[1], _chkEnergy[2],
            new Label { Text = "顯示方式：", AutoSize = true, Margin = new Padding(12, 8, 0, 0) },
            _rb3D, _rb2D, _btn3D,
            Note("3D：拖曳旋轉、三張同步；2D：從正上方看，顏色深淺 = 能量。x、y = 頻率（cycles/pixel），白色圈 = 截止頻率（非頻域濾網為參考圈）。"));
        _tabs.TabPages.Add(Page("能量分佈（3D）", Stack(energyTop, _energyTable)));
        RelayoutEnergy();

        // ---- 頻率分析 ----
        foreach (var c in _chkFreq) c.CheckedChanged += (_, _) => ApplyFreqSeries(true);
        var freqTop = Bar(_chkFreq[0], _chkFreq[1],
            Note("頻率 = 亮暗變化快慢（cycles/pixel）；能量 = 該頻率成分的強度。低通濾波 = 砍掉高頻能量。"));

        var freqPlots = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        freqPlots.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        freqPlots.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        freqPlots.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        freqPlots.Controls.Add(Cell("頻譜能量（依頻率）", _plotRadial), 0, 0);
        freqPlots.Controls.Add(Cell("累積能量（頻率 ≤ f 的比例）", _plotCumul), 1, 0);

        var freqBody = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        freqBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        freqBody.RowStyles.Add(new RowStyle(SizeType.Percent, 60f));
        freqBody.RowStyles.Add(new RowStyle(SizeType.Percent, 40f));
        freqBody.Controls.Add(freqPlots, 0, 0);
        freqBody.Controls.Add(Cell("頻率分析摘要", _txtFreq), 0, 1);
        _tabs.TabPages.Add(Page("頻率分析", Stack(freqTop, freqBody)));

        // ---- 濾網曲線 ----
        _chkFocus.CheckedChanged += (_, _) => ApplyCurveFocus();
        var curveTop = Bar(_chkFocus,
            Note("橫軸 = 頻率（cycles/pixel）。只顯示目前選定的濾網。雙擊圖面可還原範圍。"));
        _tabs.TabPages.Add(Page("濾網曲線", Stack(curveTop, _plotCurve)));

        _tabs.TabPages.Add(Page("分析報告", _txtReport));

        // ---- 三種濾網比較 ----
        _cellCmp = new[]
        {
            Cell("輸入", _zCmp[0]),
            Cell("對比 1", _zCmp[1]),
            Cell("對比 2", _zCmp[2]),
            Cell("對比 3", _zCmp[3]),
        };
        _cmpTable = Grid();
        foreach (var c in _chkCmp) c.CheckedChanged += (_, _) => RelayoutCompare();
        _btnChoose.Click += (_, _) => ShowCompare();
        var cmpTop = Bar(_chkCmp[0], _chkCmp[1], _chkCmp[2], _chkCmp[3], _btnChoose,
            Note("三種濾網使用左側目前的參數。切到此分頁會依目前參數自動計算。"));
        _pageCompare = Page("三種濾網比較", Stack(cmpTop, _cmpTable));
        _tabs.TabPages.Add(_pageCompare);
        RelayoutCompare();

        Controls.Add(_tabs);
    }

    /// <summary>建立參數面板的每一列（所有參數都建立，依濾網決定顯示哪些）。</summary>
    private void BuildParamRows()
    {
        foreach (var p in FilterCatalog.ParamDefs)
        {
            var num = new NumericUpDown
            {
                Minimum = (decimal)p.Min,
                Maximum = (decimal)p.Max,
                DecimalPlaces = p.Decimals,
                Increment = (decimal)p.Step,
                Value = (decimal)p.Default,
                Width = 110
            };
            var lbl = new Label { Text = p.Label, AutoSize = true, Margin = new Padding(0, 8, 0, 2) };
            var row = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                Width = 240,
                Margin = new Padding(0)
            };
            row.Controls.Add(lbl);
            if (p.Key == "D0") row.Controls.Add(_trkD0);
            row.Controls.Add(num);

            _num[p.Key] = num;
            _rows[p.Key] = row;
            _labels[p.Key] = lbl;
        }
    }

    private void BuildLeftPanel()
    {
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            Width = 282,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(12, 8, 8, 8)
        };

        panel.Controls.Add(Caption("① 濾網類別"));
        panel.Controls.Add(_cmbFamily);

        panel.Controls.Add(Caption("② 濾網"));
        panel.Controls.Add(_cmbFilter);
        panel.Controls.Add(_lblDesc);

        panel.Controls.Add(Caption("③ 參數（只顯示此濾網用到的）"));
        foreach (var p in FilterCatalog.ParamDefs)
            panel.Controls.Add(_rows[p.Key]);
        panel.Controls.Add(_lblCutoff);

        panel.Controls.Add(_chkAuto);

        var btnRun = new Button { Text = "重新計算", Width = 240, Height = 32, Margin = new Padding(0, 8, 0, 4) };
        btnRun.Click += (_, _) => _ = RunAsync();
        panel.Controls.Add(btnRun);

        panel.Controls.Add(Caption("④ 計算結果（見右側分頁）"));
        var infoBox = new GroupBox { Text = "影像資訊與目前設定", Width = 240, Height = 210, Margin = new Padding(0, 4, 0, 0) };
        infoBox.Controls.Add(_lblInfo);
        panel.Controls.Add(infoBox);

        Controls.Add(panel);
    }

    private void BuildStatusBar()
    {
        _status.Items.Add(_lblStatus);
        _status.Items.Add(_lblTime);
        Controls.Add(_status);
    }

    private void BuildToolbar()
    {
        _toolbar.Items.Add(Btn("開啟影像…", (_, _) => OpenImage()));
        _toolbar.Items.Add(Btn("合成測試影像", (_, _) => LoadSynthetic(),
            "灰階的合成測試影像（256 × 256），含雜訊與條紋，用來練習。"));
        _toolbar.Items.Add(Btn("彩色測試圖", (_, _) => LoadColorDemo(),
            "產生一張彩色測試影像：同一張合成影像的 R、G、B 亮度分別乘上 1.0、0.8、0.6，用來示範三個通道分別濾波。不是真實照片。"));
        _toolbar.Items.Add(new ToolStripSeparator());
        _toolbar.Items.Add(Btn("三種濾網比較", (_, _) => ShowCompare(),
            "先選擇要比較的三種濾網，再產生對比圖。"));
        _toolbar.Items.Add(new ToolStripSeparator());
        _toolbar.Items.Add(Btn("儲存結果…", (_, _) => SaveOutput()));
        _toolbar.Items.Add(Btn("匯出完整報告…", (_, _) => _ = ExportReportAsync(),
            "產生完整報告並打包成一個 ZIP 壓縮檔（內含 report.html、figures/、csv/），由你選擇儲存位置。報告涵蓋「三種濾網比較」所選的三種濾網。"));
        Controls.Add(_toolbar);
    }

    private static ToolStripButton Btn(string text, EventHandler onClick, string? tip = null)
    {
        var b = new ToolStripButton(text) { ToolTipText = tip ?? "" };
        b.Click += onClick;
        return b;
    }

    private static TabPage Page(string title, Control content)
    {
        content.Dock = DockStyle.Fill;
        var p = new TabPage(title);
        p.Controls.Add(content);
        return p;
    }

    private static GroupBox Cell(string caption, Control inner)
    {
        inner.Dock = DockStyle.Fill;
        var gb = new GroupBox { Text = caption, Dock = DockStyle.Fill, Padding = new Padding(4) };
        gb.Controls.Add(inner);
        return gb;
    }

    /// <summary>上方一列控制項（勾選框等），下方為主要內容並自動填滿剩餘空間。</summary>
    private static TableLayoutPanel Stack(Control top, Control body)
    {
        var t = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 2,
            ColumnCount = 1,
            Padding = new Padding(6)
        };
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        t.Controls.Add(top, 0, 0);
        body.Dock = DockStyle.Fill;
        t.Controls.Add(body, 0, 1);
        return t;
    }

    /// <summary>一列自動換行的控制項容器（用於放勾選框與按鈕）。</summary>
    private static FlowLayoutPanel Bar(params Control[] items)
    {
        var f = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Padding = new Padding(2, 4, 2, 6)
        };
        f.Controls.AddRange(items);
        return f;
    }

    private static Label Note(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = Color.FromArgb(31, 78, 121),
        Margin = new Padding(14, 7, 0, 0)
    };

    private static CheckBox Chk(string text) => new()
    {
        Text = text,
        Checked = true,
        AutoSize = true,
        Margin = new Padding(0, 6, 14, 0)
    };

    private static Label Caption(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Margin = new Padding(0, 10, 0, 2)
    };

    private static TableLayoutPanel Grid() => new()
    {
        Dock = DockStyle.Fill,
        Padding = new Padding(6)
    };

    /// <summary>
    /// 依勾選狀態重新排列圖表：只排入勾選的項目，最多 maxCols 欄，
    /// 所以關掉一張後，剩下的會自動放大填滿。
    /// </summary>
    private static void Arrange(TableLayoutPanel t, IEnumerable<(Control Cell, bool Show)> items, int maxCols)
    {
        var visible = items.Where(i => i.Show).Select(i => i.Cell).ToList();

        t.SuspendLayout();
        t.Controls.Clear();
        t.ColumnStyles.Clear();
        t.RowStyles.Clear();

        if (visible.Count == 0)
        {
            t.ColumnCount = 1;
            t.RowCount = 1;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            t.Controls.Add(new Label
            {
                Text = "（已關閉所有圖表，請勾選上方的項目）",
                AutoSize = true,
                Anchor = AnchorStyles.None
            }, 0, 0);
        }
        else
        {
            int cols = Math.Max(1, Math.Min(maxCols, visible.Count));
            int rows = (int)Math.Ceiling(visible.Count / (double)cols);
            t.ColumnCount = cols;
            t.RowCount = rows;
            for (int c = 0; c < cols; c++)
                t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / cols));
            for (int r = 0; r < rows; r++)
                t.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / rows));
            for (int i = 0; i < visible.Count; i++)
                t.Controls.Add(visible[i], i % cols, i / cols);
        }
        t.ResumeLayout(true);
    }

    private void RelayoutEnergy()
    {
        Arrange(_energyTable, new (Control, bool)[]
        {
            (_cellInSpec, _chkEnergy[0].Checked),
            (_cellH, _chkEnergy[1].Checked),
            (_cellOutSpec, _chkEnergy[2].Checked),
        }, 3);
    }

    private void RelayoutCompare()
    {
        var items = new (Control, bool)[_cellCmp.Length];
        for (int i = 0; i < _cellCmp.Length; i++)
            items[i] = (_cellCmp[i], _chkCmp[i].Checked);
        Arrange(_cmpTable, items, 2);
    }

    /// <summary>三個 3D 視圖同步旋轉：任一個被拖曳，其他兩個跟著動。</summary>
    private void SyncViews(SurfaceView src)
    {
        foreach (var v in _energyViews)
            if (!ReferenceEquals(v, src)) v.CopyViewFrom(src);
    }

    private void ApplyFreqSeries(bool keepView)
    {
        _plotRadial.SetSeries(_radialAll.Where((s, i) => _chkFreq[i].Checked), keepView);
        _plotCumul.SetSeries(_cumAll.Where((s, i) => _chkFreq[i].Checked), keepView);
    }

    /// <summary>切換能量分佈的 3D／2D（同時套用到三張圖與已開啟的獨立 3D 視窗）。</summary>
    private void SetFlat(bool flat)
    {
        _flat = flat;
        foreach (var v in _energyViews) v.Flat = flat;
        if (_surface is { IsDisposed: false }) _surface.SetFlat(flat);
    }

    /// <summary>勾選「聚焦截止區」時使用自動算出的橫軸範圍，否則顯示完整頻率範圍。</summary>
    private void ApplyCurveFocus()
    {
        _plotCurve.PreferredXRange = _chkFocus.Checked ? _curveFocus : null;
        _plotCurve.ResetView();
    }

    private void ApplyCurveSeries(bool keepView) => _plotCurve.SetSeries(_curveAll, keepView);

    /// <summary>
    /// 截止圈（3D 曲面用）與主要頻率的標記。非頻域濾網的圈只是參考圈，標籤會不同。
    /// </summary>
    internal static SurfaceMarks MarksOf(FrequencyStats.Result fs, LowPassSpec spec, int pw, int ph, string ringLabel)
    {
        double rx = spec.CutoffD0 / (pw / 2.0);
        double ry = spec.CutoffD0 / (ph / 2.0);
        if (!fs.HasPeak)
            return new SurfaceMarks(rx, ry, false, 0, 0, "", ringLabel);

        double pu = fs.PeakFu / (pw / 2.0);
        double pv = fs.PeakFv / (ph / 2.0);
        string label = $"主要頻率 ({fs.PeakFx:0.000}, {fs.PeakFy:0.000})";
        return new SurfaceMarks(rx, ry, true, pu, pv, label, ringLabel);
    }

    internal static string RingLabelFor(FilterSettings s) =>
        s.IsFrequency ? "截止圈（圈內保留）" : "參考圈 D0（非截止）";

    private void Open3D()
    {
        if (_last is null || _lastSettings is null)
        {
            SetStatus("請先計算結果。");
            return;
        }

        int pw = _last.PW, ph = _last.PH;
        var marks = MarksOf(_last.Freq, _lastSettings.AnalysisSpec, pw, ph, RingLabelFor(_lastSettings));
        if (_surface is null || _surface.IsDisposed)
            _surface = new Surface3DForm(_sourceName, _last.InSpec, _last.OutSpec, _last.H, pw, ph, marks);
        else
            _surface.UpdateData(_last.InSpec, _last.OutSpec, _last.H, pw, ph, marks);

        _surface.SetFlat(_flat);
        _surface.Show(this);
        _surface.BringToFront();
    }

    // =====================================================================
    // 濾網選單與參數
    // =====================================================================

    /// <summary>依目前的類別重建濾網清單；select 為 null 時選第一項。</summary>
    private void FillFilterList(FilterType? select)
    {
        var fam = Families[Math.Max(0, _cmbFamily.SelectedIndex)];
        _familyItems = FilterCatalog.InFamily(fam).ToArray();

        _loadingFilter = true;
        _cmbFilter.Items.Clear();
        foreach (var i in _familyItems) _cmbFilter.Items.Add(i.Name);
        int idx = select is null ? 0 : Array.FindIndex(_familyItems.ToArray(), i => i.Type == select);
        _cmbFilter.SelectedIndex = Math.Max(0, idx);
        _loadingFilter = false;

        UpdateParamVisibility();
    }

    private FilterType CurrentType => _familyItems[Math.Max(0, _cmbFilter.SelectedIndex)].Type;

    /// <summary>
    /// 只顯示此濾網用到的參數。D0 一律顯示：頻域濾網是截止頻率，
    /// 非頻域濾網則是頻率分析用的參考圈（標籤會改寫以免誤解）。
    /// </summary>
    private void UpdateParamVisibility()
    {
        var info = FilterCatalog.Get(CurrentType);
        foreach (var p in FilterCatalog.ParamDefs)
            _rows[p.Key].Visible = p.Key == "D0" || info.Params.Contains(p.Key);

        _labels["D0"].Text = info.Family == FilterFamily.Frequency
            ? "截止頻率 D0（格點）"
            : "參考圈 D0（格點，僅供頻率分析對照，非截止）";
        _lblDesc.Text = info.Name + "\r\n" + info.Description;
        _lblCutoff.Visible = true;
    }

    /// <summary>目前介面上的所有設定（組成一組 FilterSettings）。</summary>
    private FilterSettings CurrentSettings()
    {
        decimal V(string k) => _num[k].Value;
        return new FilterSettings(
            Type: CurrentType,
            D0: (double)V("D0"),
            Order: (int)V("Order"),
            RippleDb: (double)V("Ripple"),
            StopbandDb: (double)V("Stopband"),
            Radius: (int)V("Radius"),
            SigmaS: (double)V("SigmaS"),
            SigmaR: (double)V("SigmaR"),
            Eps: (double)V("Eps"),
            Lambda: (double)V("Lambda"),
            Iterations: (int)V("Iter"),
            Levels: (int)V("Levels"));
    }

    /// <summary>參數的白話摘要（顯示在影像資訊與報告中）。</summary>
    internal static string ParamText(FilterSettings s)
    {
        var parts = new List<string> { $"D0={s.D0:0.##}" };
        foreach (var key in FilterCatalog.Get(s.Type).Params)
        {
            string t = key switch
            {
                "Order" => $"n={s.Order}",
                "Ripple" => $"紋波={s.RippleDb:0.##} dB",
                "Stopband" => $"阻帶衰減={s.StopbandDb:0.#} dB",
                "Radius" => $"r={s.Radius}",
                "SigmaS" => $"σs={s.SigmaS:0.#}",
                "SigmaR" => $"σr={s.SigmaR:0}",
                "Eps" => $"ε={s.Eps:0.####}",
                "Lambda" => $"λ={s.Lambda:0.##}",
                "Iter" => $"迭代={s.Iterations}",
                "Levels" => $"層數={s.Levels}",
                _ => ""
            };
            if (t.Length > 0) parts.Add(t);
        }
        return string.Join(", ", parts);
    }

    /// <summary>參數改變時重新啟動計時器；若使用者連續調整，只會在停止調整後計算一次。</summary>
    private void Schedule()
    {
        _debounce.Stop();
        _debounce.Start();
    }

    private async Task RunAsync()
    {
        if (_gray is null && _color is null)
        {
            SetStatus("請先開啟影像，或按「合成測試影像」。");
            return;
        }

        int ver = ++_version;
        var settings = CurrentSettings();
        var gray = _gray;
        var color = _color;

        SetStatus($"計算中（{settings.Name}）…");
        Cursor = Cursors.WaitCursor;
        try
        {
            var sw = Stopwatch.StartNew();
            Computed computed = await Task.Run(() => Compute(gray, color, settings));
            sw.Stop();

            if (ver != _version) return;   // 已有更新的計算，丟棄這次結果

            ShowResult(computed, settings);
            _lblTime.Text = $"計算耗時 {sw.ElapsedMilliseconds} ms";
            SetStatus("完成");
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }

    /// <summary>在背景執行緒做運算（不碰任何 UI 物件）。頻域濾網與空間域濾網走同一套分析流程。</summary>
    internal static Computed Compute(GrayImage? gray, ColorImage? color, FilterSettings s)
    {
        var spec = s.AnalysisSpec;
        bool analytic = s.IsFrequency;

        if (color is not null)
        {
            var cr = FilterEngine.ApplyColor(color, s);

            var sb = new StringBuilder();
            sb.AppendLine("（彩色影像：三個通道各自濾波，以下依序為 R、G、B 的分析）");
            sb.AppendLine();
            sb.AppendLine("--- R 通道 ---");
            sb.Append(FrequencyAnalysis.Report(color.R, cr.R, spec, s.Name, analytic));
            sb.AppendLine();
            sb.AppendLine("--- G 通道 ---");
            sb.Append(FrequencyAnalysis.Report(color.G, cr.G, spec, s.Name, analytic));
            sb.AppendLine();
            sb.AppendLine("--- B 通道 ---");
            sb.Append(FrequencyAnalysis.Report(color.B, cr.B, spec, s.Name, analytic));

            var (inS, outS, h) = Heatmap.Spectra(cr.R);
            return new Computed(
                IsColor: true,
                Results: new[] { cr.R, cr.G, cr.B },
                OutGray: null,
                OutColor: cr.Output,
                InSpec: inS, OutSpec: outS, H: h,
                PW: cr.R.PaddedWidth, PH: cr.R.PaddedHeight,
                Freq: FrequencyStats.Compute(cr.R),
                Report: sb.ToString());
        }

        var r = FilterEngine.Apply(gray!, s);
        var (a, b, c) = Heatmap.Spectra(r);
        return new Computed(
            IsColor: false,
            Results: new[] { r },
            OutGray: r.Output,
            OutColor: null,
            InSpec: a, OutSpec: b, H: c,
            PW: r.PaddedWidth, PH: r.PaddedHeight,
            Freq: FrequencyStats.Compute(r),
            Report: FrequencyAnalysis.Report(gray!, r, spec, s.Name, analytic));
    }

    /// <summary>只產生濾波後的影像（三種濾網比較用，不做分析）。</summary>
    private static (GrayImage? G, ColorImage? C) FilterOnly(GrayImage? gray, ColorImage? color, FilterSettings s)
    {
        if (color is not null)
            return (null, FilterEngine.ApplyColor(color, s).Output);
        return (FilterEngine.Apply(gray!, s).Output, null);
    }

    /// <summary>把計算結果顯示到各個分頁（只能在 UI 執行緒呼叫）。</summary>
    private void ShowResult(Computed c, FilterSettings s)
    {
        _last = c;
        _lastSettings = s;

        var spec = s.AnalysisSpec;
        bool analytic = s.IsFrequency;
        var color = ColorOf(s.Type);
        int pw = c.PW, ph = c.PH;
        var marks = MarksOf(c.Freq, spec, pw, ph, RingLabelFor(s));
        double d0f = spec.CutoffD0 / pw;

        // ---- 輸出影像（ZoomImageBox 會接管並釋放舊的點陣圖）----
        _zOut.Image = c.IsColor ? ImageConvert.ToBitmap(c.OutColor!) : ImageConvert.ToBitmap(c.OutGray!);

        // ---- 3D 能量曲面 ----
        string hName = analytic ? "濾網 H(u,v)" : "有效響應 H(u,v)（實測）";
        var (nx, ny) = SurfaceView.GridSize(pw, ph);
        _surfIn.SetData(SurfaceView.Downsample(c.InSpec, pw, ph, nx, ny), nx, ny, "輸入能量 |F|²", false, marks);
        _surfOut.SetData(SurfaceView.Downsample(c.OutSpec, pw, ph, nx, ny), nx, ny, "輸出能量 |G|²", false, marks);
        _surfH.SetData(SurfaceView.Downsample(c.H, pw, ph, nx, ny), nx, ny, hName, true, marks);

        _lblCutoff.Text = analytic
            ? $"換算：{d0f:F5} cycles/pixel（水平，補零 P = {pw}）"
            : $"參考圈換算：{d0f:F5} cycles/pixel。此濾網為非線性或空間域，H 為實測值，沒有截止頻率。";
        _lblInfo.Text = $"來源：{_sourceName}\r\n{_sourceDesc}\r\n補零後 FFT：{pw} × {ph}\r\n"
                      + $"目前濾網：{s.Name}\r\n參數：{ParamText(s)}";

        // ---- 頻率分析：橫軸一律用 cycles/pixel ----
        var fs = c.Freq;
        var color0 = color;
        _radialAll = new[]
        {
            new PlotControl.Series("輸入", fs.Freq, fs.InFrac, Color.FromArgb(51, 51, 51)),
            new PlotControl.Series("輸出", fs.Freq, fs.OutFrac, color0)
        };
        _cumAll = new[]
        {
            new PlotControl.Series("輸入", fs.Freq, fs.InCum, Color.FromArgb(51, 51, 51)),
            new PlotControl.Series("輸出", fs.Freq, fs.OutCum, color0)
        };
        _plotRadial.Title = c.IsColor ? $"頻譜能量（依頻率，R 通道）" : "頻譜能量（依頻率）";
        _plotRadial.XLabel = "頻率（cycles/pixel）";
        _plotRadial.YLabel = "能量比例（對數）";
        _plotRadial.LogY = true;
        _plotRadial.MarkerX = d0f;

        _plotCumul.Title = "累積能量";
        _plotCumul.XLabel = "頻率（cycles/pixel）";
        _plotCumul.YLabel = "累積比例（0~1）";
        _plotCumul.LogY = false;
        _plotCumul.MarkerX = d0f;
        // 頻率圖與濾網曲線共用同一個聚焦範圍，避免大片空白
        double xEnd = FrequencyStats.FocusEnd(spec.CutoffD0, spec.Order, pw);
        _plotRadial.PreferredXRange = (0.0, xEnd);
        _plotCumul.PreferredXRange = (0.0, xEnd);
        ApplyFreqSeries(false);

        string? note = analytic
            ? null
            : "注意：此濾網為非線性或空間域濾網，沒有固定的轉移函數。下列「保留」為輸出能量與輸入能量的比值（實測），圈為參考圈 D0，不是截止頻率。";
        _txtFreq.Text = FrequencyStats.Summary(fs, spec, pw, note);

        // ---- 濾網曲線：只顯示目前選定的濾網 ----
        if (analytic)
        {
            int maxR = (int)Math.Ceiling(Math.Sqrt(Math.Pow(pw / 2.0, 2) + Math.Pow(ph / 2.0, 2)));
            var ds = Enumerable.Range(0, maxR * 2 + 1).Select(i => i * 0.5).ToArray();
            var fx = ds.Select(d => d / pw).ToArray();
            var sp = s.ToSpec();
            var hs = ds.Select(d => sp.Response(d)).ToArray();
            _curveAll = new[] { new PlotControl.Series(s.Name, fx, hs, color) };
            _curveFocus = (0.0, xEnd);
            _plotCurve.Title = $"濾網 H(f) 曲線：{s.Name}";
        }
        else
        {
            var (fq, hm) = FilterEngine.RadialTransfer(c.Results[0]);
            _curveAll = new[] { new PlotControl.Series($"{s.Name}（實測）", fq, hm, color) };
            _curveFocus = (0.0, 0.5);
            _plotCurve.Title = $"有效響應 H(f) 曲線（實測）：{s.Name}";
        }
        _plotCurve.XLabel = "頻率（cycles/pixel）";
        _plotCurve.YLabel = "H";
        _plotCurve.LogY = false;
        _plotCurve.MarkerX = d0f;
        _plotCurve.PreferredXRange = _chkFocus.Checked ? _curveFocus : null;
        ApplyCurveSeries(false);

        // ---- 報告 ----
        _txtReport.Text = c.Report.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);

        // ---- 已開啟的獨立 3D 視窗同步更新 ----
        if (_surface is { IsDisposed: false })
            _surface.UpdateData(c.InSpec, c.OutSpec, c.H, pw, ph, marks);

        // 若目前正停在比較分頁，參數變了就要重新比較
        EnsureCompare();
    }

    // =====================================================================
    // 三種濾網比較
    // =====================================================================

    private void SetCompareLabels()
    {
        for (int i = 0; i < 3; i++)
        {
            string nm = FilterCatalog.Get(_compareTypes[i]).Name;
            _cellCmp[i + 1].Text = $"對比 {i + 1}：{nm}";
            _chkCmp[i + 1].Text = nm;
        }
    }

    private string CompareKeyFor(int src, FilterSettings baseSettings) =>
        $"{src}|{string.Join(",", _compareTypes)}|{baseSettings}";

    /// <summary>工具列按鈕與比較分頁按鈕：先讓使用者選三種濾網，再切到比較分頁計算。</summary>
    private void ShowCompare()
    {
        using var dlg = new CompareDialog(_compareTypes);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        _compareTypes = dlg.Selected;
        SetCompareLabels();
        _tabs.SelectedTab = _pageCompare;   // 會觸發 SelectedIndexChanged → EnsureCompare
        EnsureCompare();
    }

    /// <summary>切到比較分頁、或參數／影像改變時，若比較結果已過期才重新計算。</summary>
    private void EnsureCompare()
    {
        if (_tabs.SelectedTab != _pageCompare) return;
        if (_gray is null && _color is null) return;

        string key = CompareKeyFor(_sourceId, CurrentSettings());
        if (key == _compareKey || key == _pendingKey) return;
        _ = CompareAsync();
    }

    private async Task CompareAsync()
    {
        var gray = _gray;
        var color = _color;
        var baseS = CurrentSettings();
        int src = _sourceId;
        string key = CompareKeyFor(src, baseS);
        var settings = _compareTypes.Select(t => baseS with { Type = t }).ToArray();

        int ver = ++_compareVer;
        _pendingKey = key;

        SetStatus("三種濾網比較計算中…");
        Cursor = Cursors.WaitCursor;
        try
        {
            var outs = await Task.Run(() => settings.Select(s => FilterOnly(gray, color, s)).ToArray());

            if (ver != _compareVer) return;   // 已有更新的比較要求，丟棄這次結果

            _zCmp[0].Image = gray is not null ? ImageConvert.ToBitmap(gray) : ImageConvert.ToBitmap(color!);
            for (int i = 0; i < outs.Length; i++)
            {
                var (g, c) = outs[i];
                _zCmp[i + 1].Image = g is not null ? ImageConvert.ToBitmap(g) : ImageConvert.ToBitmap(c!);
            }

            _compareKey = key;
            SetStatus($"三種濾網比較完成：{string.Join("、", settings.Select(s => s.Name))}（{ParamText(baseS)}）");
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            if (ver == _compareVer)
            {
                _pendingKey = null;
                Cursor = Cursors.Default;
            }
        }
    }

    // =====================================================================
    // 載入影像
    // =====================================================================

    private void OpenImage()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "開啟影像",
            Filter = "影像檔|*.png;*.jpg;*.jpeg;*.bmp;*.pgm|所有檔案|*.*"
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            LoadFile(dlg.FileName);
    }

    private void LoadFile(string path)
    {
        try
        {
            string name = Path.GetFileName(path);

            if (Path.GetExtension(path).Equals(".pgm", StringComparison.OrdinalIgnoreCase))
            {
                var g = PgmIO.Read(path);
                SetSource(g, null, name, $"灰階 PGM {g.Width} × {g.Height}");
                return;
            }

            using var raw = new Bitmap(path);
            using var fitted = ImageConvert.Fit(raw, MaxSide);
            var c = ImageConvert.ToColorImage(fitted);

            string size = $"{raw.Width} × {raw.Height}";
            string note = (raw.Width != fitted.Width || raw.Height != fitted.Height)
                ? $"（原始 {size}，已縮小至 {fitted.Width} × {fitted.Height} 以加快處理）"
                : "";

            if (ImageConvert.IsGrayscale(c))
                SetSource(c.R, null, name, $"灰階 {fitted.Width} × {fitted.Height} {note}");
            else
                SetSource(null, c, name, $"彩色 {fitted.Width} × {fitted.Height} {note}");
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void LoadSynthetic()
    {
        SetSource(SyntheticImage.Create(256, 256), null, "合成測試影像", "灰階 256 × 256");
    }

    private void LoadColorDemo()
    {
        var baseImg = SyntheticImage.Create(256, 256);
        var color = ColorFilter.FromGrayWithGains(baseImg, 1.0, 0.8, 0.6);
        SetSource(null, color, "彩色測試圖", "彩色測試圖 256 × 256（R、G、B 亮度分別乘 1.0、0.8、0.6）");
    }

    private void SetSource(GrayImage? gray, ColorImage? color, string name, string desc)
    {
        _gray = gray;
        _color = color;
        _sourceName = name;
        _sourceDesc = desc;
        _sourceId++;

        Bitmap bmp = gray is not null ? ImageConvert.ToBitmap(gray) : ImageConvert.ToBitmap(color!);
        _zIn.Image = bmp;
        _lblInfo.Text = $"來源：{name}\r\n{desc}";

        _ = RunAsync();
    }

    // =====================================================================
    // 儲存與匯出
    // =====================================================================

    private void SaveOutput()
    {
        if (_last is null)
        {
            SetStatus("請先計算結果。");
            return;
        }

        using var dlg = new SaveFileDialog
        {
            Title = "儲存濾波後的影像",
            Filter = "PNG|*.png|JPEG|*.jpg|BMP|*.bmp|PGM（僅灰階）|*.pgm",
            FileName = "output.png"
        };
        if (dlg.ShowDialog(this) != DialogResult.OK)
            return;

        try
        {
            string ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
            if (ext == ".pgm")
            {
                if (_last.OutGray is null)
                {
                    MessageBox.Show(this, "彩色影像無法存成 PGM（僅支援灰階），請改用 PNG 或 JPG。",
                        "格式不支援", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                PgmIO.Write(dlg.FileName, _last.OutGray);
            }
            else
            {
                using var bmp = _last.IsColor ? ImageConvert.ToBitmap(_last.OutColor!) : ImageConvert.ToBitmap(_last.OutGray!);
                bmp.Save(dlg.FileName, ImageConvert.FormatOf(ext));
            }
            SetStatus($"已儲存：{dlg.FileName}");
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    /// <summary>
    /// 完整報告：以「三種濾網比較」所選的三種濾網（套用目前參數）計算，輸出單一 ZIP 壓縮檔
    /// （內含 report.html、figures/、csv/）。先在暫存資料夾產生內容，再打包成 ZIP，最後刪除暫存資料夾。
    /// </summary>
    private async Task ExportReportAsync()
    {
        if (_gray is null && _color is null)
        {
            SetStatus("請先開啟影像，或按「合成測試影像」。");
            return;
        }

        string zipPath;
        using (var dlg = new SaveFileDialog
        {
            Title = "儲存完整報告（ZIP）",
            Filter = "ZIP 壓縮檔|*.zip",
            FileName = $"濾波報告_{DateTime.Now:yyyyMMdd_HHmm}.zip"
        })
        {
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            zipPath = dlg.FileName;
        }

        var gray = _gray;
        var color = _color;
        var baseS = CurrentSettings();
        var group = _compareTypes.Select(t => baseS with { Type = t }).ToArray();
        string name = _sourceName, desc = _sourceDesc;
        string staging = Path.Combine(Path.GetTempPath(), "LowPassReport_" + Guid.NewGuid().ToString("N"));

        Cursor = Cursors.WaitCursor;
        try
        {
            SetStatus("正在計算三種濾網（報告用）…");
            var data = await Task.Run(() => ReportExporter.Analyze(gray, color, name, desc, group));

            SetStatus("正在繪製圖表…");
            ReportExporter.Write(data, staging);

            SetStatus("正在打包成 ZIP…");
            await Task.Run(() =>
            {
                if (File.Exists(zipPath)) File.Delete(zipPath);
                ZipFile.CreateFromDirectory(staging, zipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
            });

            SetStatus($"報告已打包：{zipPath}");
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { /* 暫存資料夾清理失敗可忽略 */ }
            Cursor = Cursors.Default;
        }
    }

    // =====================================================================
    // 小工具
    // =====================================================================

    private void SetStatus(string message) => _lblStatus.Text = message;

    private void ShowError(Exception ex)
    {
        SetStatus("發生錯誤");
        MessageBox.Show(this, ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _debounce.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>計算結果（背景執行緒產生，UI 執行緒顯示）。</summary>
    internal sealed record Computed(
        bool IsColor,
        FilterResult[] Results,
        GrayImage? OutGray,
        ColorImage? OutColor,
        double[] InSpec,
        double[] OutSpec,
        double[] H,
        int PW,
        int PH,
        FrequencyStats.Result Freq,
        string Report);
}
