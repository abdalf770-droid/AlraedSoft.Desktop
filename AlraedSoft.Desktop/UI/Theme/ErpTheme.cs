using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows.Forms;
using AlraedSoft.Desktop.Services;

namespace AlraedSoft.Desktop.UI.Theme;

public static class ErpTheme
{
    public static readonly Color Navy = Color.FromArgb(27, 54, 93);          // #1b365d
    public static readonly Color NavyDark = Color.FromArgb(15, 36, 64);      // #0f2440
    public static readonly Color NavySoft = Color.FromArgb(36, 70, 117);     // #244675
    public static readonly Color NavyBorder = Color.FromArgb(54, 93, 145);   // #365d91
    public static readonly Color RoyalBlue = Color.FromArgb(30, 96, 166);    // #1e60a6
    public static readonly Color Emerald = Color.FromArgb(21, 128, 90);      // #15805a
    public static readonly Color EmeraldBg = Color.FromArgb(236, 253, 245);  // #ecfdf5
    public static readonly Color EmeraldBorder = Color.FromArgb(167, 243, 208);
    public static readonly Color Crimson = Color.FromArgb(192, 57, 43);      // #c0392b
    public static readonly Color DangerBg = Color.FromArgb(254, 242, 242);   // #fef2f2
    public static readonly Color DangerBorder = Color.FromArgb(254, 202, 202);
    public static readonly Color Amber = Color.FromArgb(180, 83, 9);         // #b45309
    public static readonly Color WarnBg = Color.FromArgb(255, 251, 235);     // #fffbeb
    public static readonly Color WarnBorder = Color.FromArgb(253, 230, 138);
    public static readonly Color Indigo = Color.FromArgb(55, 48, 163);       // #3730a3
    public static readonly Color IndigoBg = Color.FromArgb(238, 242, 255);   // #eef2ff
    public static readonly Color IndigoBorder = Color.FromArgb(199, 210, 254);

    public static readonly Color Canvas = Color.FromArgb(244, 246, 249);     // #f4f6f9
    public static readonly Color CardBg = Color.White;
    public static readonly Color SurfaceAlt = Color.FromArgb(248, 250, 252); // #f8fafc
    public static readonly Color LedgerHeader = Color.FromArgb(230, 237, 245); // #e6edf5
    public static readonly Color LedgerHeaderBorder = Color.FromArgb(142, 164, 192);
    public static readonly Color Border = Color.FromArgb(213, 220, 230);     // #d5dce6
    public static readonly Color BorderStrong = Color.FromArgb(203, 213, 225); // #cbd5e1
    public static readonly Color TextMain = Color.FromArgb(30, 41, 59);      // #1e293b
    public static readonly Color TextMuted = Color.FromArgb(71, 85, 105);    // #475569
    public static readonly Color TextSoft = Color.FromArgb(100, 116, 139);   // #64748b

    private static readonly string PrimaryFontName = PickBestFontFamily();

    private static string PickBestFontFamily()
    {
        try
        {
            using var fc = new InstalledFontCollection();
            var names = new HashSet<string>(fc.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
            if (names.Contains("Cairo")) return "Cairo";
            if (names.Contains("Segoe UI")) return "Segoe UI";
        }
        catch { /* fallback */ }
        return "Tahoma";
    }

    public static readonly Font TitleFont = new(PrimaryFontName, 13.5f, FontStyle.Bold);
    public static readonly Font HeadingFont = new(PrimaryFontName, 11f, FontStyle.Bold);
    public static readonly Font BodyFont = new(PrimaryFontName, 9.5f, FontStyle.Regular);
    public static readonly Font BoldFont = new(PrimaryFontName, 9.5f, FontStyle.Bold);
    public static readonly Font SmallFont = new(PrimaryFontName, 8.5f, FontStyle.Regular);
    public static readonly Font KpiNumberFont = new(PrimaryFontName, 16f, FontStyle.Bold);

    public static Icon? LoadAppIcon()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(path)) return new Icon(path);
        }
        catch { /* ignore */ }
        return null;
    }

    public static Image? LoadAssetImage(string fileName)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", fileName);
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read);
            using var img = Image.FromStream(fs);
            return new Bitmap(img);
        }
        catch { return null; }
    }

    public static async Task<Image?> LoadBackgroundFromSourceAsync(string src)
    {
        if (string.IsNullOrWhiteSpace(src)) return null;
        try
        {
            src = src.Trim();
            if (src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                int comma = src.IndexOf(',');
                if (comma > 0)
                {
                    var bytes = Convert.FromBase64String(src[(comma + 1)..]);
                    using var ms = new MemoryStream(bytes);
                    using var img = Image.FromStream(ms);
                    return new Bitmap(img);
                }
            }
            if (src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                var bytes = await http.GetByteArrayAsync(src);
                using var ms = new MemoryStream(bytes);
                using var img = Image.FromStream(ms);
                return new Bitmap(img);
            }
            if (File.Exists(src))
            {
                using var fs = new FileStream(src, FileMode.Open, FileAccess.Read);
                using var img = Image.FromStream(fs);
                return new Bitmap(img);
            }
        }
        catch { /* ignore bad image */ }
        return null;
    }

    public static Button CreateButton(string text, Color bg, int minWidth = 0, int height = 34)
    {
        var btn = new Button
        {
            Text = text,
            BackColor = bg,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = BoldFont,
            Height = height,
            Cursor = Cursors.Hand,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(Math.Max(0, minWidth), height),
            Padding = new Padding(12, 4, 12, 4),
            Margin = new Padding(4, 2, 4, 2),
        };
        btn.FlatAppearance.BorderSize = 0;
        btn.FlatAppearance.MouseOverBackColor = ControlPaint.Dark(bg, 0.08f);
        return btn;
    }

    public static Button CreateOutlineButton(string text, Color borderColor, int minWidth = 0, int height = 34)
    {
        var btn = new Button
        {
            Text = text,
            BackColor = Color.White,
            ForeColor = borderColor,
            FlatStyle = FlatStyle.Flat,
            Font = BoldFont,
            Height = height,
            Cursor = Cursors.Hand,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(Math.Max(0, minWidth), height),
            Padding = new Padding(12, 4, 12, 4),
            Margin = new Padding(4, 2, 4, 2),
        };
        btn.FlatAppearance.BorderColor = borderColor;
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(241, 245, 249);
        return btn;
    }

    public static DataGridView CreateGrid()
    {
        var g = new DataGridView
        {
            Dock = DockStyle.Fill,
            BackgroundColor = Color.White,
            BorderStyle = BorderStyle.None,
            CellBorderStyle = DataGridViewCellBorderStyle.Single,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single,
            EnableHeadersVisualStyles = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            ReadOnly = true,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            RightToLeft = RightToLeft.Yes,
            Font = BodyFont,
            GridColor = BorderStrong,
        };
        g.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = LedgerHeader,
            ForeColor = Navy,
            Font = BoldFont,
            Alignment = DataGridViewContentAlignment.MiddleCenter,
            Padding = new Padding(6, 6, 6, 6),
        };
        g.ColumnHeadersHeight = 36;
        g.RowTemplate.Height = 33;
        g.AlternatingRowsDefaultCellStyle.BackColor = SurfaceAlt;
        g.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(226, 239, 252);
        g.DefaultCellStyle.SelectionForeColor = Navy;
        g.DefaultCellStyle.Padding = new Padding(6, 3, 6, 3);
        return g;
    }

    public static CardPanel CreateCard(Padding? padding = null) => new CardPanel
    {
        BackColor = CardBg,
        Padding = padding ?? new Padding(14),
    };

    public static CardPanel CreateStyledCard(Color? topAccent = null, Color? rightAccent = null, Padding? padding = null) => new CardPanel
    {
        BackColor = CardBg,
        TopAccent = topAccent,
        RightAccent = rightAccent,
        Padding = padding ?? new Padding(14),
    };

    /// <summary>
    /// Builds the unified Web-identical white page header bar with right-aligned icon+title+subtitle
    /// and left-aligned non-overlapping action buttons.
    /// </summary>
    public static Panel CreatePageHeader(string title, string subtitle, string iconGlyph, params Control[] leftActions)
    {
        var card = new CardPanel
        {
            Dock = DockStyle.Top,
            BackColor = Color.White,
            Padding = new Padding(14, 10, 14, 10),
            Margin = new Padding(0, 0, 0, 12),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowOnly,
            MinimumSize = new Size(0, 66),
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowOnly,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Right title block (Col 0 in RTL)
        var titleWrap = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowOnly,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
        };
        titleWrap.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 46));
        titleWrap.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var iconBox = new Label
        {
            Text = iconGlyph,
            Size = new Size(38, 38),
            BackColor = Navy,
            ForeColor = Color.White,
            Font = new Font(PrimaryFontName, 14f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = new Padding(4, 2, 4, 2),
        };

        var textPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowOnly,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent,
        };
        textPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        textPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        textPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        textPanel.Controls.Add(new Label
        {
            Text = title,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoEllipsis = true,
            Font = TitleFont,
            ForeColor = Navy,
            Margin = new Padding(0, 0, 0, 2),
        }, 0, 0);
        textPanel.Controls.Add(new Label
        {
            Text = subtitle,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoEllipsis = true,
            Font = SmallFont,
            ForeColor = TextSoft,
            Margin = new Padding(0),
        }, 0, 1);

        titleWrap.Controls.Add(iconBox, 0, 0);
        titleWrap.Controls.Add(textPanel, 1, 0);

        // Left action toolbar (Col 1 in RTL)
        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowOnly,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 4, 0, 0),
        };
        foreach (var act in leftActions)
            toolbar.Controls.Add(act);

        layout.Controls.Add(titleWrap, 0, 0);
        layout.Controls.Add(toolbar, 1, 0);
        card.Controls.Add(layout);
        return card;
    }

    public static SplitContainer CreateSplitContainer(Orientation orientation, double ratio = 0.5, int minPanelSize = 70)
    {
        var sc = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = orientation,
            Panel1MinSize = 0,
            Panel2MinSize = 0,
        };
        bool initialized = false;
        void ApplyRatio()
        {
            if (initialized || sc.IsDisposed) return;
            int total = orientation == Orientation.Horizontal ? sc.ClientSize.Height : sc.ClientSize.Width;
            if (total <= sc.SplitterWidth + 20) return;
            initialized = true;
            try
            {
                int safeMin = Math.Min(minPanelSize, Math.Max(20, (total - sc.SplitterWidth) / 3));
                sc.Panel1MinSize = safeMin;
                sc.Panel2MinSize = safeMin;
                int target = (int)Math.Round(total * Math.Clamp(ratio, 0.2, 0.8));
                int maxDist = Math.Max(safeMin, total - safeMin - sc.SplitterWidth);
                sc.SplitterDistance = Math.Clamp(target, safeMin, maxDist);
            }
            catch
            {
                // Keep safe defaults if container is transiently too small
            }
        }
        sc.HandleCreated += (_, _) => sc.BeginInvoke(ApplyRatio);
        sc.SizeChanged += (_, _) => ApplyRatio();
        return sc;
    }

    public static Panel CreateKpiCard(string title, out Label valueLabel, Color accent, string subtitle = "", bool fill = false)
    {
        var p = new CardPanel
        {
            BackColor = Color.White,
            TopAccent = accent,
            Dock = fill ? DockStyle.Fill : DockStyle.None,
            Size = new Size(215, 96),
            MinimumSize = new Size(fill ? 105 : 175, 92),
            Margin = new Padding(4),
            Padding = new Padding(12, 10, 12, 8),
        };

        var lblTitle = new Label
        {
            Text = title,
            Dock = DockStyle.Top,
            Height = 22,
            AutoEllipsis = true,
            Font = SmallFont,
            ForeColor = TextMuted,
            TextAlign = ContentAlignment.MiddleRight,
        };
        valueLabel = new Label
        {
            Text = "0.00",
            Dock = DockStyle.Top,
            Height = 36,
            AutoEllipsis = true,
            Font = KpiNumberFont,
            ForeColor = Navy,
            TextAlign = ContentAlignment.MiddleRight,
        };
        var lblSub = new Label
        {
            Text = subtitle,
            Dock = DockStyle.Fill,
            AutoEllipsis = true,
            Font = SmallFont,
            ForeColor = TextSoft,
            TextAlign = ContentAlignment.MiddleRight,
        };

        p.Controls.Add(lblSub);
        p.Controls.Add(valueLabel);
        p.Controls.Add(lblTitle);
        return p;
    }

    public static Panel CreateExportToolbar(DataGridView grid, string reportTitle, Func<string>? subtitleProvider = null)
    {
        var bar = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            BackColor = Color.Transparent,
        };
        var btnPrint = CreateButton("🖨️ طباعة", Navy);
        var btnPdf = CreateButton("📄 PDF", Crimson);
        var btnExcel = CreateButton("📊 Excel", Emerald);
        var btnCsv = CreateOutlineButton("📑 CSV", RoyalBlue);

        btnPrint.Click += (_, _) =>
        {
            var dt = PrintAndExportService.DataGridViewToDataTable(grid);
            PrintAndExportService.PreviewDataTable(reportTitle, subtitleProvider?.Invoke() ?? DateTime.Now.ToString("yyyy-MM-dd HH:mm"), dt);
        };
        btnPdf.Click += (_, _) =>
        {
            using var sfd = new SaveFileDialog { Filter = "PDF Document|*.pdf", FileName = $"{SanitizeFileName(reportTitle)}_{DateTime.Now:yyyyMMdd}.pdf" };
            if (sfd.ShowDialog() == DialogResult.OK)
            {
                var dt = PrintAndExportService.DataGridViewToDataTable(grid);
                PrintAndExportService.PreviewDataTable(reportTitle, subtitleProvider?.Invoke() ?? DateTime.Now.ToString("yyyy-MM-dd HH:mm"), dt, sfd.FileName);
                ShowSuccess($"تم حفظ ملف PDF بنجاح:\n{sfd.FileName}");
            }
        };
        btnExcel.Click += (_, _) =>
        {
            using var sfd = new SaveFileDialog { Filter = "Excel Workbook|*.xlsx", FileName = $"{SanitizeFileName(reportTitle)}_{DateTime.Now:yyyyMMdd}.xlsx" };
            if (sfd.ShowDialog() == DialogResult.OK)
            {
                var dt = PrintAndExportService.DataGridViewToDataTable(grid);
                PrintAndExportService.ExportDataTableToExcel(dt, reportTitle, sfd.FileName);
                ShowSuccess($"تم تصدير ملف Excel بنجاح:\n{sfd.FileName}");
            }
        };
        btnCsv.Click += (_, _) =>
        {
            using var sfd = new SaveFileDialog { Filter = "CSV File|*.csv", FileName = $"{SanitizeFileName(reportTitle)}_{DateTime.Now:yyyyMMdd}.csv" };
            if (sfd.ShowDialog() == DialogResult.OK)
            {
                var dt = PrintAndExportService.DataGridViewToDataTable(grid);
                PrintAndExportService.ExportDataTableToCsv(dt, sfd.FileName);
                ShowSuccess($"تم تصدير CSV بنجاح:\n{sfd.FileName}");
            }
        };

        bar.Controls.AddRange(new Control[] { btnPrint, btnPdf, btnExcel, btnCsv });
        return bar;
    }

    private static string SanitizeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return string.IsNullOrWhiteSpace(name) ? "report" : name.Replace(' ', '_');
    }

    public static void ShowError(string message, string title = "تنبيه")
        => MessageBox.Show(message, title, MessageBoxButtons.OK, MessageBoxIcon.Error, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

    public static void ShowSuccess(string message, string title = "نجاح")
        => MessageBox.Show(message, title, MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

    public static bool Confirm(string message, string title = "تأكيد العملية")
        => MessageBox.Show(message, title, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) == DialogResult.Yes;

    public static string? PromptInput(string title, string prompt, string defaultVal = "", bool isPassword = false)
    {
        using var dlg = new Form
        {
            Text = title,
            Size = new Size(440, 195),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            BackColor = Color.White,
            Font = BodyFont,
        };
        var lbl = new Label { Text = prompt, Dock = DockStyle.Top, Height = 36, Padding = new Padding(12, 10, 12, 0), TextAlign = ContentAlignment.MiddleRight };
        var txt = new TextBox { Text = defaultVal, UseSystemPasswordChar = isPassword, Dock = DockStyle.Top, Margin = new Padding(12), Font = BodyFont };
        var pnl = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14) };
        pnl.Controls.Add(txt);
        var btnPanel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(12, 4, 12, 8) };
        var ok = CreateButton("موافق", RoyalBlue, 100);
        var cancel = CreateOutlineButton("إلغاء", TextMuted, 90);
        ok.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        btnPanel.Controls.Add(cancel);
        btnPanel.Controls.Add(ok);
        dlg.AcceptButton = ok;
        dlg.CancelButton = cancel;
        dlg.Controls.Add(pnl);
        dlg.Controls.Add(lbl);
        dlg.Controls.Add(btnPanel);
        return dlg.ShowDialog() == DialogResult.OK ? txt.Text : null;
    }

    public static async Task RunSafeAsync(Control host, Func<Task> action, string? successToast = null)
    {
        try
        {
            host.Cursor = Cursors.WaitCursor;
            await action();
            if (!string.IsNullOrWhiteSpace(successToast))
                ShowSuccess(successToast);
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            if (!host.IsDisposed) host.Cursor = Cursors.Default;
        }
    }
}

public sealed class CardPanel : Panel
{
    public Color? TopAccent { get; set; }
    public Color? RightAccent { get; set; }
    public Color BorderColor { get; set; } = ErpTheme.BorderStrong;

    public CardPanel()
    {
        DoubleBuffered = true;
        BorderStyle = BorderStyle.None;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 2 || Height < 2) return;
        var g = e.Graphics;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var pen = new Pen(BorderColor, 1f);
        g.DrawRectangle(pen, rect);

        if (TopAccent.HasValue)
        {
            using var b = new SolidBrush(TopAccent.Value);
            g.FillRectangle(b, 0, 0, Width, 3);
        }
        if (RightAccent.HasValue)
        {
            using var b = new SolidBrush(RightAccent.Value);
            g.FillRectangle(b, Width - 4, 0, 4, Height);
        }
    }
}

public sealed class DateRangeFilterBar : FlowLayoutPanel
{
    public DateTimePicker FromPicker { get; }
    public DateTimePicker ToPicker { get; }
    public CheckBox EnableFilterCheck { get; }
    public Button ApplyButton { get; }

    public string DateFrom => EnableFilterCheck.Checked ? FromPicker.Value.ToString("yyyy-MM-dd") : "";
    public string DateTo => EnableFilterCheck.Checked ? ToPicker.Value.ToString("yyyy-MM-dd") : "";

    public event Action? FilterChanged;

    public DateRangeFilterBar(bool defaultActive = false, int defaultDaysBack = 30)
    {
        AutoSize = true;
        FlowDirection = FlowDirection.RightToLeft;
        WrapContents = true;
        BackColor = Color.White;
        Padding = new Padding(8, 4, 8, 4);

        EnableFilterCheck = new CheckBox { Text = "تصفية بالتاريخ", Checked = defaultActive, AutoSize = true, Font = ErpTheme.BoldFont, Margin = new Padding(6, 7, 6, 0) };
        FromPicker = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Width = 115, Value = DateTime.Today.AddDays(-defaultDaysBack) };
        ToPicker = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Width = 115, Value = DateTime.Today };
        ApplyButton = ErpTheme.CreateButton("تطبيق", ErpTheme.RoyalBlue, 75, 28);

        Button PresetBtn(string lbl, int daysBack)
        {
            var b = ErpTheme.CreateOutlineButton(lbl, ErpTheme.Navy, 0, 28);
            b.Click += (_, _) =>
            {
                if (daysBack < 0)
                {
                    EnableFilterCheck.Checked = false;
                }
                else
                {
                    EnableFilterCheck.Checked = true;
                    FromPicker.Value = daysBack == 999
                        ? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)
                        : DateTime.Today.AddDays(-daysBack);
                    ToPicker.Value = DateTime.Today;
                }
                FilterChanged?.Invoke();
            };
            return b;
        }

        ApplyButton.Click += (_, _) => FilterChanged?.Invoke();

        Controls.AddRange(new Control[]
        {
            EnableFilterCheck,
            new Label { Text = "من:", AutoSize = true, Margin = new Padding(4, 8, 2, 0) },
            FromPicker,
            new Label { Text = "إلى:", AutoSize = true, Margin = new Padding(4, 8, 2, 0) },
            ToPicker,
            ApplyButton,
            PresetBtn("اليوم", 0),
            PresetBtn("أسبوع", 7),
            PresetBtn("الشهر", 999),
            PresetBtn("30 يوم", 30),
            PresetBtn("الكل", -1),
        });
    }
}
