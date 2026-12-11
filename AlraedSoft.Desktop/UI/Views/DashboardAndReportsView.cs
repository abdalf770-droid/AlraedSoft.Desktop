using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using AlraedSoft.Desktop.Services;
using AlraedSoft.Desktop.UI.Theme;

namespace AlraedSoft.Desktop.UI.Views;

public sealed class DashboardView : UserControl
{
    private readonly SessionContext _session;
    private readonly PosSalesService _pos;
    private readonly InventorySupplyService _inv;
    private readonly CustomersHrModulesService _cust;

    private Label _lblInvCost = null!;
    private Label _lblInvSelling = null!;
    private Label _lblSalesToday = null!;
    private Label _lblExpectedProfit = null!;

    private Panel _criticalAlertBanner = null!;
    private Label _lblCriticalMsg = null!;
    private Panel _lowStockBanner = null!;
    private Label _lblLowStockMsg = null!;

    private Label _lblCloseTitle = null!;
    private Label _lblCloseSub = null!;
    private FlowLayoutPanel _closePillsFlow = null!;

    private Panel _searchCard = null!;
    private TextBox _txtGlobalSearch = null!;
    private DataGridView _gridSearch = null!;
    private DailyCloseSummaryDto? _lastSummary;

    public event Action<string>? NavigateRequested;

    private sealed record ModuleTileSpec(string Title, string Sub, string Icon, Color Accent, string Route);

    public DashboardView(SessionContext session, PosSalesService pos, InventorySupplyService inv, CustomersHrModulesService cust)
    {
        _session = session;
        _pos = pos;
        _inv = inv;
        _cust = cust;

        Dock = DockStyle.Fill;
        BackColor = ErpTheme.Canvas;
        Padding = new Padding(16, 12, 16, 16);
        AutoScroll = true;
        RightToLeft = RightToLeft.Yes;

        BuildLayout();
    }

    public void FocusQuickSearch()
    {
        ScrollControlIntoView(_searchCard);
        _txtGlobalSearch.Focus();
    }

    private void BuildLayout()
    {
        var user = _session.CurrentUser;
        var st = _session.CurrentStore;
        string bt = st.BusinessType;

        var stack = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0),
        };

        void TrackWidth(Control c)
        {
            SizeChanged += (_, _) =>
            {
                int w = Math.Max(760, ClientSize.Width - Padding.Horizontal - 22);
                c.Width = w;
            };
        }

        // 1. Unified White Page Header Card (matching dashboard.html)
        var headerActions = new List<Control>();
        if (user?.HasPermission("can_view_reports") != false)
        {
            var actJournal = ErpTheme.CreateOutlineButton("القيود اليومية", ErpTheme.Navy);
            actJournal.Click += (_, _) => NavigateRequested?.Invoke("journal");
            headerActions.Add(actJournal);
        }
        if (user?.HasPermission("can_manage_inventory") != false)
        {
            var actAddItem = ErpTheme.CreateButton("إضافة صنف جديد", ErpTheme.RoyalBlue);
            actAddItem.Click += (_, _) => NavigateRequested?.Invoke("add_item");
            headerActions.Add(actAddItem);
        }
        if (user?.HasPermission("can_sell") != false)
        {
            var actOpenPos = ErpTheme.CreateButton("فتح نقطة البيع (F1)", ErpTheme.Emerald);
            actOpenPos.Click += (_, _) => NavigateRequested?.Invoke("pos");
            headerActions.Add(actOpenPos);
        }

        var header = ErpTheme.CreatePageHeader(
            $"لوحة التحكم المحاسبية — {st.StoreName}",
            $"المستخدم: {user?.Username ?? "-"} | النشاط: {st.BusinessTypeLabel}",
            "⊞",
            headerActions.ToArray());
        TrackWidth(header);
        stack.Controls.Add(header);

        // 2. Red Critical Stock Alert Banner
        _criticalAlertBanner = CreateAlertBanner(
            ErpTheme.DangerBg, ErpTheme.DangerBorder, Color.FromArgb(153, 27, 27),
            out _lblCriticalMsg, "عرض النواقص وطلب الشراء", ErpTheme.Amber, () => NavigateRequested?.Invoke("shortages"));
        _criticalAlertBanner.Visible = false;
        TrackWidth(_criticalAlertBanner);
        stack.Controls.Add(_criticalAlertBanner);

        // 3. Amber Low Stock Alert Banner
        _lowStockBanner = CreateAlertBanner(
            ErpTheme.WarnBg, ErpTheme.WarnBorder, Color.FromArgb(146, 64, 14),
            out _lblLowStockMsg, "مراجعة التنبيهات", ErpTheme.Amber, () => NavigateRequested?.Invoke("low_stock"));
        _lowStockBanner.Visible = false;
        TrackWidth(_lowStockBanner);
        stack.Controls.Add(_lowStockBanner);

        // 4. 4-Column Crisp KPI Strip (Exact Web Order)
        var kpiGrid = new TableLayoutPanel
        {
            AutoSize = false,
            Height = 112,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 2, 0, 10),
        };
        for (int i = 0; i < 4; i++) kpiGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        kpiGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        kpiGrid.Controls.Add(ErpTheme.CreateKpiCard("قيمة المخزون (التكلفة)", out _lblInvCost, ErpTheme.Navy, st.Currency, fill: true), 0, 0);
        kpiGrid.Controls.Add(ErpTheme.CreateKpiCard("قيمة المخزون (البيع)", out _lblInvSelling, ErpTheme.RoyalBlue, st.Currency, fill: true), 1, 0);
        kpiGrid.Controls.Add(ErpTheme.CreateKpiCard("مبيعات اليوم", out _lblSalesToday, ErpTheme.Emerald, st.Currency, fill: true), 2, 0);
        kpiGrid.Controls.Add(ErpTheme.CreateKpiCard("الأرباح المتوقعة بالمخزون", out _lblExpectedProfit, ErpTheme.Emerald, st.Currency, fill: true), 3, 0);

        TrackWidth(kpiGrid);
        stack.Controls.Add(kpiGrid);

        // 5. Daily Closing Strip Card (Web exact border-right green card)
        var closeCard = ErpTheme.CreateStyledCard(rightAccent: Color.FromArgb(5, 150, 105), padding: new Padding(14, 12, 16, 12));
        closeCard.AutoSize = true;
        closeCard.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        closeCard.Margin = new Padding(0, 0, 0, 12);

        var closeTop = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
        };
        closeTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62f));
        closeTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38f));

        var closeTitles = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true };
        _lblCloseTitle = new Label { Text = $"ملخص الإقفال اليومي — {DateTime.Now:yyyy-MM-dd}", AutoSize = true, Font = ErpTheme.HeadingFont, ForeColor = ErpTheme.Navy };
        _lblCloseSub = new Label { Text = $"بنود مباعة: 0 | إجمالي المبيعات: 0.00 {st.Currency}", AutoSize = true, Font = ErpTheme.SmallFont, ForeColor = ErpTheme.TextMuted };
        closeTitles.Controls.Add(_lblCloseTitle);
        closeTitles.Controls.Add(_lblCloseSub);

        var closeActions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = true };
        var btnWa = ErpTheme.CreateButton("إرسال عبر واتساب", ErpTheme.Emerald, height: 30);
        var btnCopy = ErpTheme.CreateOutlineButton("نسخ ملخص اليوم", ErpTheme.Navy, height: 30);
        btnCopy.Click += (_, _) =>
        {
            if (_lastSummary is null) return;
            Clipboard.SetText(_lastSummary.WhatsappText);
            ErpTheme.ShowSuccess("تم نسخ تقرير الإقفال اليومي بنجاح.");
        };
        btnWa.Click += (_, _) =>
        {
            if (_lastSummary is null) return;
            try
            {
                string url = "https://wa.me/?text=" + Uri.EscapeDataString(_lastSummary.WhatsappText);
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
                Clipboard.SetText(_lastSummary.WhatsappText);
                ErpTheme.ShowSuccess("تم نسخ النص لفتحه في واتساب.");
            }
        };
        closeActions.Controls.AddRange(new Control[] { btnWa, btnCopy });
        closeTop.Controls.Add(closeTitles, 0, 0);
        closeTop.Controls.Add(closeActions, 1, 0);

        _closePillsFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            Padding = new Padding(0, 10, 0, 2),
        };

        closeCard.Controls.Add(_closePillsFlow);
        closeCard.Controls.Add(closeTop);
        TrackWidth(closeCard);
        stack.Controls.Add(closeCard);

        // 6. Full 3-Section Web-Identical Modules Card (6 Columns matching dashboard.html!)
        var modulesCard = ErpTheme.CreateStyledCard(padding: new Padding(16, 14, 16, 16));
        modulesCard.AutoSize = true;
        modulesCard.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        modulesCard.Margin = new Padding(0, 0, 0, 12);

        var modStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Color.Transparent,
        };

        void SyncModWidth(Control c)
        {
            modulesCard.SizeChanged += (_, _) => c.Width = Math.Max(700, modulesCard.ClientSize.Width - modulesCard.Padding.Horizontal - 4);
        }

        // --- Section 1 Header ---
        var opsHeader = new TableLayoutPanel { Height = 34, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 8) };
        opsHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 70f));
        opsHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30f));
        opsHeader.Controls.Add(new Label { Text = "العمليات اليومية ونقطة البيع", Dock = DockStyle.Fill, Font = ErpTheme.HeadingFont, ForeColor = ErpTheme.Navy, TextAlign = ContentAlignment.MiddleRight }, 0, 0);
        var badgeQuick = new Label { Text = "وصول سريع للشاشات", AutoSize = true, BackColor = ErpTheme.SurfaceAlt, BorderStyle = BorderStyle.FixedSingle, ForeColor = ErpTheme.TextMuted, Font = ErpTheme.SmallFont, Padding = new Padding(8, 3, 8, 3), Dock = DockStyle.Left };
        opsHeader.Controls.Add(badgeQuick, 1, 0);
        SyncModWidth(opsHeader);
        modStack.Controls.Add(opsHeader);

        // --- Section 1 Tiles ---
        var sec1Tiles = new List<ModuleTileSpec>();
        bool canSell = user?.HasPermission("can_sell") != false;
        bool canInv = user?.HasPermission("can_manage_inventory") != false;
        bool canDebtors = user?.HasPermission("can_view_debtors") != false;
        bool canReturns = user?.HasPermission("can_manage_returns") != false;
        bool canCash = user?.HasPermission("can_view_cash_flow") != false;
        bool canReports = user?.HasPermission("can_view_reports") != false;
        bool isAdmin = user?.IsStoreAdmin ?? true;
        bool isSuper = user?.IsSuperAdmin ?? false;

        if (canSell)
        {
            sec1Tiles.Add(new("نقطة البيع والفوترة", "نقدي، محفظة، آجل، سحب موظف (F1)", "💳", ErpTheme.Emerald, "pos"));
            sec1Tiles.Add(new("سجل المبيعات والفواتير", "مراجعة وتعديل وطباعة الفواتير", "🧾", ErpTheme.RoyalBlue, "sales_history"));
        }
        if (bt == "clinic" && (canSell || canDebtors || isAdmin))
            sec1Tiles.Add(new("المواعيد والجلسات", "جدول الحجوزات وخطط العلاج", "📅", ErpTheme.RoyalBlue, "clinic"));
        if (bt == "hotel" && (canSell || canDebtors || isAdmin))
            sec1Tiles.Add(new("الغرف والنزلاء", "تسكين ومغادرة وحساب الليالي", "🏨", ErpTheme.RoyalBlue, "hotel"));

        if (canDebtors)
        {
            string cLbl = bt == "clinic" ? "ملفات المرضى والمدفوعات" : bt == "hotel" ? "النزلاء والمديونين" : "العملاء والمديونون";
            sec1Tiles.Add(new(cLbl, "الذمم ونقاط الولاء وتحصيل الديون (F3)", "👥", ErpTheme.RoyalBlue, "customers"));
        }
        if (canSell || canInv)
            sec1Tiles.Add(new("البحث السريع عن الأصناف", "استعلام لحظي عن السعر والرصيد", "🔍", ErpTheme.Navy, "search"));
        if (canReturns)
            sec1Tiles.Add(new("تقرير المرتجعات", "سجل مرتجعات المبيعات والأسباب", "↩️", ErpTheme.Amber, "returns"));
        if (canSell || canCash)
            sec1Tiles.Add(new("إدارة الورديات (Z-Report)", "فتح وإغلاق الصندوق ومطابقة الجرد", "🕒", ErpTheme.Emerald, "shifts"));

        if (sec1Tiles.Count > 0)
        {
            var g1 = BuildModuleTileGrid(sec1Tiles, 6);
            SyncModWidth(g1);
            modStack.Controls.Add(g1);
        }

        // --- Section 2: Inventory & Procurement ---
        if (canInv)
        {
            var s2Title = CreateSectionDivider("إدارة المخزون والمشتريات");
            SyncModWidth(s2Title);
            modStack.Controls.Add(s2Title);

            var sec2Tiles = new List<ModuleTileSpec>
            {
                new("المخزون والأصناف", "جرد الأصناف والتسعير والصلاحية (F2)", "📦", ErpTheme.Navy, "inventory"),
                new("إضافة صنف جديد", "تعريف بطاقة صنف وتسعيرة", "➕", ErpTheme.RoyalBlue, "add_item"),
                new("توريد وتحديث الكميات", "فواتير شراء وتزويد المخزن", "📥", ErpTheme.Emerald, "restock"),
                new("المستودعات والتحويل", "أرصدة المستودعات والتحويل الداخلي", "🏭", ErpTheme.Navy, "warehouses"),
                new("الموردون والمشتريات", "ذمم الموردين وسندات السداد", "🚚", ErpTheme.Navy, "suppliers"),
                new("النواقص وطلبات الشراء", "إدارة الاحتياج ومشاركة الموردين", "⚠️", ErpTheme.Amber, "shortages"),
                new("تنبيهات المخزون", "الأصناف الحرجة والمنخفضة", "🔔", ErpTheme.Amber, "low_stock"),
                new("ملصقات الباركود", "طباعة ستيكرات الأرفف والأسعار", "🏷️", ErpTheme.Navy, "barcodes"),
                new("التالف والصلاحية (FEFO)", "تتبع الدفعات وإتلاف المنتهي", "🗑️", ErpTheme.Crimson, "spoilage"),
            };
            if (canReports)
                sec2Tiles.Add(new("المخزون الراكد والتصفية", "تصريف البضاعة البطيئة بخصم سريع", "⏳", ErpTheme.Amber, "stagnant"));

            var g2 = BuildModuleTileGrid(sec2Tiles, 6);
            SyncModWidth(g2);
            modStack.Controls.Add(g2);
        }

        // --- Section 3: Finance, Accounting & Admin ---
        if (canCash || canReports || isAdmin)
        {
            var s3Title = CreateSectionDivider("المالية والمحاسبة والإدارة");
            SyncModWidth(s3Title);
            modStack.Controls.Add(s3Title);

            var sec3Tiles = new List<ModuleTileSpec>();
            if (canCash)
                sec3Tiles.Add(new("الصندوق والخزينة والمحافظ", "الدرج النقدي والمحافظ الإلكترونية", "💵", ErpTheme.Emerald, "finance"));
            if (canReports)
            {
                sec3Tiles.Add(new("النظام المحاسبي والقيود", "دفتر اليومية والأستاذ العام", "📒", ErpTheme.Navy, "journal"));
                sec3Tiles.Add(new("قائمة الدخل والميزانية", "الأرباح والخسائر والمركز المالي", "📑", ErpTheme.Navy, "income_statement"));
                sec3Tiles.Add(new("التقارير المالية", "ملخص المبيعات والأرباح والفترات", "📊", ErpTheme.RoyalBlue, "reports"));
                sec3Tiles.Add(new("إحصائيات متقدمة", "رسوم بيانية وأداء المبيعات", "📈", ErpTheme.RoyalBlue, "stats"));
            }
            if (canCash)
                sec3Tiles.Add(new("سندات القبض والصرف", "تحرير وطباعة السندات المالية", "🧾", ErpTheme.Emerald, "vouchers"));
            if (canReports)
            {
                sec3Tiles.Add(new("ميزان المراجعة", "توازن المدين والدائن والأرصدة", "⚖️", ErpTheme.Navy, "trial_balance"));
                sec3Tiles.Add(new("أعمار الديون", "تصنيف الذمم (30 / 60 / +90 يوم)", "🗓️", ErpTheme.Amber, "aging"));
            }
            if (isAdmin)
            {
                sec3Tiles.Add(new("إدارة الموظفين", "الحسابات والصلاحيات والعمولات", "👔", ErpTheme.Navy, "employees"));
                sec3Tiles.Add(new("الرواتب والسلف والعمولات", "السلف والعمولات وصرف المرتبات", "💳", ErpTheme.Navy, "payroll"));
                sec3Tiles.Add(new("سجل الرقابة والتدقيق", "متابعة كل تعديلات وحركات الموظفين", "🛡️", ErpTheme.RoyalBlue, "audit_logs"));
                sec3Tiles.Add(new("إعدادات المتجر", "البيانات والخلفية والولاء وكلمة المرور", "⚙️", ErpTheme.Navy, "settings"));
                sec3Tiles.Add(new("النسخة الاحتياطية", "تصدير واستعادة قاعدة البيانات", "💾", ErpTheme.Navy, "backups"));
            }
            if (isSuper)
                sec3Tiles.Add(new("لوحة مالك المنصة", "إدارة المتاجر والاشتراكات", "👑", ErpTheme.RoyalBlue, "super_admin"));

            if (sec3Tiles.Count > 0)
            {
                var g3 = BuildModuleTileGrid(sec3Tiles, 6);
                SyncModWidth(g3);
                modStack.Controls.Add(g3);
            }
        }

        modulesCard.Controls.Add(modStack);
        TrackWidth(modulesCard);
        stack.Controls.Add(modulesCard);

        // 7. Quick Global Search Card (Web-styled bottom panel)
        _searchCard = ErpTheme.CreateStyledCard(padding: new Padding(14, 12, 14, 14));
        _searchCard.Height = 290;
        _searchCard.Margin = new Padding(0, 0, 0, 10);

        var searchTop = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            Padding = new Padding(0, 0, 0, 8),
        };
        searchTop.Controls.Add(new Label { Text = "🔍 البحث الشامل الفوري (أصناف / عملاء / فواتير):", AutoSize = true, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Navy, Margin = new Padding(6, 7, 4, 0) });
        _txtGlobalSearch = new TextBox { Width = 310, Font = ErpTheme.BodyFont, PlaceholderText = "اكتب اسم صنف، رقم هاتف عميل، أو رقم فاتورة..." };
        var btnSearch = ErpTheme.CreateButton("بحث", ErpTheme.RoyalBlue, 75, 30);
        var btnRefresh = ErpTheme.CreateOutlineButton("🔄 تحديث اللوحة", ErpTheme.Navy, height: 30);
        btnSearch.Click += async (_, _) => await RunGlobalSearchAsync();
        btnRefresh.Click += async (_, _) => await RefreshDataAsync();
        _txtGlobalSearch.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await RunGlobalSearchAsync(); } };
        searchTop.Controls.AddRange(new Control[] { _txtGlobalSearch, btnSearch, btnRefresh });

        _gridSearch = ErpTheme.CreateGrid();
        _searchCard.Controls.Add(_gridSearch);
        _searchCard.Controls.Add(searchTop);
        TrackWidth(_searchCard);
        stack.Controls.Add(_searchCard);

        Controls.Add(stack);
        int initW = Math.Max(780, ClientSize.Width - Padding.Horizontal - 22);
        foreach (Control c in stack.Controls) c.Width = initW;
        int initModW = Math.Max(740, initW - modulesCard.Padding.Horizontal - 4);
        foreach (Control c in modStack.Controls) c.Width = initModW;
    }

    private Control CreateSectionDivider(string title)
    {
        var row = new TableLayoutPanel
        {
            Height = 32,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 14, 0, 6),
            BackColor = Color.Transparent,
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 8));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var bar = new Panel
        {
            Size = new Size(4, 18),
            BackColor = ErpTheme.RoyalBlue,
            Margin = new Padding(0, 7, 2, 0),
        };
        var lbl = new Label
        {
            Text = title,
            Dock = DockStyle.Fill,
            Font = ErpTheme.HeadingFont,
            ForeColor = ErpTheme.Navy,
            TextAlign = ContentAlignment.MiddleRight,
        };
        row.Controls.Add(bar, 0, 0);
        row.Controls.Add(lbl, 1, 0);
        return row;
    }

    private TableLayoutPanel BuildModuleTileGrid(List<ModuleTileSpec> specs, int cols)
    {
        int rows = Math.Max(1, (int)Math.Ceiling(specs.Count / (double)cols));
        var grid = new TableLayoutPanel
        {
            AutoSize = false,
            Height = rows * 92,
            ColumnCount = cols,
            RowCount = rows,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 4),
        };
        for (int c = 0; c < cols; c++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / cols));
        for (int r = 0; r < rows; r++) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 92f));

        for (int i = 0; i < specs.Count; i++)
        {
            int r = i / cols;
            int c = i % cols;
            var spec = specs[i];
            grid.Controls.Add(CreateModuleTile(spec), c, r);
        }
        return grid;
    }

    private Control CreateModuleTile(ModuleTileSpec spec)
    {
        var tile = new CardPanel
        {
            Dock = DockStyle.Fill,
            RightAccent = spec.Accent,
            BackColor = Color.White,
            Margin = new Padding(5),
            Padding = new Padding(8, 9, 12, 8),
            Cursor = Cursors.Hand,
        };

        var tbl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Color.Transparent };
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42));
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var ico = new Label
        {
            Text = spec.Icon,
            Size = new Size(34, 34),
            BackColor = ErpTheme.SurfaceAlt,
            BorderStyle = BorderStyle.FixedSingle,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font(ErpTheme.BoldFont.FontFamily, 11.5f),
            ForeColor = spec.Accent,
            Margin = new Padding(2, 12, 4, 0),
            Cursor = Cursors.Hand,
        };

        var txtTbl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Color.Transparent };
        txtTbl.RowStyles.Add(new RowStyle(SizeType.Percent, 52f));
        txtTbl.RowStyles.Add(new RowStyle(SizeType.Percent, 48f));

        var lblTitle = new Label
        {
            Text = spec.Title,
            Dock = DockStyle.Fill,
            Font = ErpTheme.BoldFont,
            ForeColor = ErpTheme.Navy,
            TextAlign = ContentAlignment.BottomRight,
            Cursor = Cursors.Hand,
        };
        var lblSub = new Label
        {
            Text = spec.Sub,
            Dock = DockStyle.Fill,
            Font = ErpTheme.SmallFont,
            ForeColor = ErpTheme.TextSoft,
            TextAlign = ContentAlignment.TopRight,
            Cursor = Cursors.Hand,
        };

        txtTbl.Controls.Add(lblTitle, 0, 0);
        txtTbl.Controls.Add(lblSub, 0, 1);

        tbl.Controls.Add(ico, 0, 0);
        tbl.Controls.Add(txtTbl, 1, 0);
        tile.Controls.Add(tbl);

        void BindRecursive(Control ctrl)
        {
            ctrl.MouseEnter += (_, _) => tile.BackColor = Color.FromArgb(238, 245, 252);
            ctrl.MouseLeave += (_, _) => tile.BackColor = Color.White;
            ctrl.Click += (_, _) => NavigateRequested?.Invoke(spec.Route);
            foreach (Control ch in ctrl.Controls) BindRecursive(ch);
        }
        BindRecursive(tile);
        return tile;
    }

    private Panel CreateAlertBanner(Color bg, Color border, Color fg, out Label msgLabel, string btnText, Color btnColor, Action onClick)
    {
        var p = new CardPanel
        {
            BackColor = bg,
            BorderColor = border,
            Height = 46,
            Margin = new Padding(0, 0, 0, 8),
            Padding = new Padding(12, 6, 12, 6),
        };
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Color.Transparent };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 75f));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

        msgLabel = new Label
        {
            Dock = DockStyle.Fill,
            Font = ErpTheme.BoldFont,
            ForeColor = fg,
            TextAlign = ContentAlignment.MiddleRight,
        };
        var btn = ErpTheme.CreateOutlineButton(btnText, btnColor, height: 28);
        btn.BackColor = Color.White;
        btn.Dock = DockStyle.Left;
        btn.Click += (_, _) => onClick();

        t.Controls.Add(msgLabel, 0, 0);
        t.Controls.Add(btn, 1, 0);
        p.Controls.Add(t);
        return p;
    }

    private void RebuildClosePills(DailyCloseSummaryDto s)
    {
        _closePillsFlow.Controls.Clear();

        void AddPill(string title, string val, Color bg, Color border, Color valColor)
        {
            var pill = new Panel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = bg,
                BorderStyle = BorderStyle.FixedSingle,
                Padding = new Padding(10, 5, 10, 5),
                Margin = new Padding(4, 3, 4, 3),
            };
            var lbl = new Label
            {
                AutoSize = true,
                Text = $"{title}: {val}",
                Font = ErpTheme.SmallFont,
                ForeColor = valColor,
            };
            pill.Controls.Add(lbl);
            _closePillsFlow.Controls.Add(pill);
        }

        AddPill("نقدي (الدرج)", $"{s.CashSales:N2}", ErpTheme.SurfaceAlt, ErpTheme.BorderStrong, ErpTheme.Emerald);
        AddPill("محافظ/حوالات", $"{s.WalletSales:N2}", ErpTheme.IndigoBg, ErpTheme.IndigoBorder, ErpTheme.Indigo);
        AddPill("آجل", $"{s.CreditSales:N2}", ErpTheme.SurfaceAlt, ErpTheme.BorderStrong, ErpTheme.TextMain);
        if (s.AdvanceSales > 0)
            AddPill("سحب موظفين", $"{s.AdvanceSales:N2}", ErpTheme.WarnBg, ErpTheme.WarnBorder, ErpTheme.Amber);
        AddPill("تحصيل نقدي", $"{s.CashDebtCollected:N2}", ErpTheme.SurfaceAlt, ErpTheme.BorderStrong, ErpTheme.TextMain);
        AddPill("تحصيل محفظة", $"{s.WalletDebtCollected:N2}", ErpTheme.SurfaceAlt, ErpTheme.BorderStrong, ErpTheme.TextMain);
        AddPill("مصروفات (نقد/محفظة)", $"{s.CashExpenses:N2} / {s.WalletExpenses:N2}", ErpTheme.SurfaceAlt, ErpTheme.BorderStrong, ErpTheme.Crimson);
        AddPill("صافي الدرج النقدي", $"{s.DrawerNet:N2}", ErpTheme.EmeraldBg, ErpTheme.EmeraldBorder, ErpTheme.Emerald);
        AddPill("صافي المحافظ", $"{s.WalletNet:N2}", ErpTheme.IndigoBg, ErpTheme.IndigoBorder, ErpTheme.Indigo);
    }

    public async Task RefreshDataAsync()
    {
        if (_session.IsOfflineMode || !_session.Db.IsConfigured)
        {
            _lblCloseSub.Text = "الوضع المحلي (Offline) — سيتم تحديث المؤشرات بمجرد استعادة الاتصال.";
            return;
        }
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var s = await _pos.GetDailyCloseSummaryAsync();
            _lastSummary = s;

            _lblInvCost.Text = $"{s.TotalInventoryCost:N2}";
            _lblInvSelling.Text = $"{s.TotalInventorySelling:N2}";
            _lblSalesToday.Text = $"{s.TotalSales:N2}";
            _lblExpectedProfit.Text = $"{s.ExpectedInventoryProfit:N2}";

            _criticalAlertBanner.Visible = s.CriticalStockCount > 0;
            _lblCriticalMsg.Text = $"تنبيه مخزون مخلص / حرج: يوجد {s.CriticalStockCount} صنف نفد من المخزون أو المتبقي منه قطعة واحدة فقط.";

            _lowStockBanner.Visible = s.LowStockCount > 0;
            _lblLowStockMsg.Text = $"تنبيه نقص مخزون: يوجد {s.LowStockCount} صنف متبقٍ منها أقل من 5 وحدات.";

            _lblCloseTitle.Text = $"ملخص الإقفال اليومي — {s.Date}";
            _lblCloseSub.Text = $"بنود مباعة: {s.InvoicesCount} | إجمالي المبيعات: {s.TotalSales:N2} {s.Currency}";
            RebuildClosePills(s);
            await RunGlobalSearchAsync();
        });
    }

    private async Task RunGlobalSearchAsync()
    {
        string q = _txtGlobalSearch.Text.Trim();
        var dt = new DataTable();
        dt.Columns.Add("القسم");
        dt.Columns.Add("الاسم / المرجع");
        dt.Columns.Add("التفاصيل");
        dt.Columns.Add("القيمة / الرصيد");

        var items = await _inv.GetInventoryAsync(q);
        foreach (var it in items.Take(20))
            dt.Rows.Add("صنف", it.Name, $"المتوفر: {it.Quantity:0.##} {it.UnitName}", $"{it.CurrentPrice:N2}");

        var custs = await _cust.GetCustomersAsync(q);
        foreach (var c in custs.Take(15))
            dt.Rows.Add("عميل", c.Name, c.Phone, $"مديونية: {c.TotalDebt:N2}");

        if (!string.IsNullOrWhiteSpace(q))
        {
            var sales = await _pos.GetSalesListAsync("", "", "", q);
            foreach (var s in sales.Take(15))
                dt.Rows.Add("فاتورة", s.ReceiptNumber, $"{s.ItemName} ({s.CustomerName})", $"{s.NetTotal:N2}");
        }
        _gridSearch.DataSource = dt;
    }
}

public sealed class ReportsAndStatsView : UserControl
{
    private readonly SessionContext _session;
    private readonly PosSalesService _pos;
    private readonly DateRangeFilterBar _dateBar;
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill, Font = ErpTheme.BoldFont };
    private Label _lblSales = null!, _lblCogs = null!, _lblGross = null!, _lblExp = null!, _lblNet = null!;
    private DataGridView _gridTopItems = null!, _gridDaily = null!, _gridReturns = null!;
    private Panel _chartCanvas = null!;
    private List<(string Day, double Revenue, double Profit)> _chartSeries = new();

    public ReportsAndStatsView(SessionContext session, PosSalesService pos)
    {
        _session = session;
        _pos = pos;
        Dock = DockStyle.Fill;
        BackColor = ErpTheme.Canvas;
        Padding = new Padding(16, 12, 16, 14);
        RightToLeft = RightToLeft.Yes;

        _dateBar = new DateRangeFilterBar(defaultActive: true, defaultDaysBack: 30);
        _dateBar.FilterChanged += async () => await RefreshDataAsync();

        var header = ErpTheme.CreatePageHeader(
            "التقارير المالية والإحصائيات والمرتجعات",
            "تحليل المبيعات، تكلفة البضاعة، المصاريف التشغيلية، وصافي الأرباح خلال الفترة المحددة",
            "📊",
            _dateBar);

        var kpis = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 108,
            ColumnCount = 5,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 10),
        };
        for (int i = 0; i < 5; i++) kpis.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20f));
        kpis.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        kpis.Controls.Add(ErpTheme.CreateKpiCard("إجمالي المبيعات", out _lblSales, ErpTheme.RoyalBlue, fill: true), 0, 0);
        kpis.Controls.Add(ErpTheme.CreateKpiCard("تكلفة البضاعة", out _lblCogs, ErpTheme.Amber, fill: true), 1, 0);
        kpis.Controls.Add(ErpTheme.CreateKpiCard("مجمل الربح", out _lblGross, ErpTheme.Navy, fill: true), 2, 0);
        kpis.Controls.Add(ErpTheme.CreateKpiCard("المصاريف التشغيلية", out _lblExp, ErpTheme.Crimson, fill: true), 3, 0);
        kpis.Controls.Add(ErpTheme.CreateKpiCard("صافي الربح النهائي", out _lblNet, ErpTheme.Emerald, fill: true), 4, 0);

        var t1 = new TabPage("التقرير المالي اليومي") { BackColor = Color.White, Padding = new Padding(8) };
        _gridDaily = ErpTheme.CreateGrid();
        var expDaily = ErpTheme.CreateExportToolbar(_gridDaily, "التقرير المالي اليومي");
        expDaily.Dock = DockStyle.Top;
        t1.Controls.Add(_gridDaily);
        t1.Controls.Add(expDaily);

        var t2 = new TabPage("الرسوم البيانية والأصناف الأكثر مبيعاً") { BackColor = Color.White, Padding = new Padding(8) };
        var splitStats = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 240 };
        _chartCanvas = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        _chartCanvas.Paint += PaintStatsChart;
        _gridTopItems = ErpTheme.CreateGrid();
        var expTop = ErpTheme.CreateExportToolbar(_gridTopItems, "الأصناف الأكثر مبيعاً");
        expTop.Dock = DockStyle.Top;
        splitStats.Panel1.Controls.Add(_chartCanvas);
        splitStats.Panel2.Controls.Add(_gridTopItems);
        splitStats.Panel2.Controls.Add(expTop);
        t2.Controls.Add(splitStats);

        var t3 = new TabPage("تقرير المرتجعات") { BackColor = Color.White, Padding = new Padding(8) };
        _gridReturns = ErpTheme.CreateGrid();
        var expRet = ErpTheme.CreateExportToolbar(_gridReturns, "تقرير مرتجعات المبيعات");
        expRet.Dock = DockStyle.Top;
        t3.Controls.Add(_gridReturns);
        t3.Controls.Add(expRet);

        _tabs.TabPages.AddRange(new[] { t1, t2, t3 });
        Controls.Add(_tabs);
        Controls.Add(kpis);
        Controls.Add(header);
    }

    public void SelectTab(int idx)
    {
        if (idx >= 0 && idx < _tabs.TabPages.Count) _tabs.SelectedIndex = idx;
    }

    public async Task RefreshDataAsync()
    {
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var data = await _pos.GetFinancialReportsAsync(_dateBar.DateFrom, _dateBar.DateTo);
            string cur = _session.CurrentStore.Currency;
            _lblSales.Text = $"{data.TotalSales:N2} {cur}";
            _lblCogs.Text = $"{data.TotalCogs:N2} {cur}";
            _lblGross.Text = $"{data.GrossProfit:N2} {cur}";
            _lblExp.Text = $"{data.OperatingExpenses:N2} {cur}";
            _lblNet.Text = $"{data.NetProfit:N2} {cur}";

            var dailyDt = new DataTable();
            dailyDt.Columns.Add("التاريخ");
            dailyDt.Columns.Add("إيرادات المبيعات");
            dailyDt.Columns.Add("الربح التقديري");
            foreach (var d in data.DailySeries)
                dailyDt.Rows.Add(d.Day, d.Revenue.ToString("N2"), d.Profit.ToString("N2"));
            _gridDaily.DataSource = dailyDt;

            var topDt = new DataTable();
            topDt.Columns.Add("اسم الصنف");
            topDt.Columns.Add("الكمية المباعة");
            topDt.Columns.Add("الإيرادات");
            topDt.Columns.Add("الربح التقديري");
            foreach (var it in data.TopItems)
                topDt.Rows.Add(it.ItemName, it.Qty.ToString("0.##"), it.Revenue.ToString("N2"), it.EstProfit.ToString("N2"));
            _gridTopItems.DataSource = topDt;

            _chartSeries = data.DailySeries;
            _chartCanvas.Invalidate();

            var rets = await _pos.GetReturnsReportAsync(_dateBar.DateFrom, _dateBar.DateTo);
            var retDt = new DataTable();
            retDt.Columns.Add("رقم");
            retDt.Columns.Add("رقم الفاتورة");
            retDt.Columns.Add("الصنف");
            retDt.Columns.Add("الكمية المرتجعة");
            retDt.Columns.Add("المبلغ المسترد");
            retDt.Columns.Add("السبب");
            retDt.Columns.Add("تاريخ الإرجاع");
            foreach (var r in rets)
                retDt.Rows.Add(r.Id, r.SaleId, r.ItemName, r.ReturnQty.ToString("0.##"), r.ReturnAmount.ToString("N2"), r.Reason, r.ReturnDate);
            _gridReturns.DataSource = retDt;
        });
    }

    private void PaintStatsChart(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var rect = _chartCanvas.ClientRectangle;
        if (_chartSeries.Count == 0)
        {
            g.DrawString("لا توجد بيانات مبيعات لعرضها في الفترة المحددة.", ErpTheme.BoldFont, Brushes.Gray, rect, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
            return;
        }

        float padL = 55, padR = 25, padT = 36, padB = 34;
        float w = rect.Width - padL - padR;
        float h = rect.Height - padT - padB;
        if (w <= 40 || h <= 40) return;

        g.DrawString("أداء المبيعات (أزرق) وصافي الربح (أخضر) اليومي", ErpTheme.BoldFont, new SolidBrush(ErpTheme.Navy), padL, 8);
        double maxVal = Math.Max(1.0, _chartSeries.Max(x => Math.Max(x.Revenue, x.Profit)));
        float slotW = w / Math.Max(1, _chartSeries.Count);
        float barW = Math.Max(4, Math.Min(18, slotW * 0.36f));

        using var revB = new SolidBrush(ErpTheme.RoyalBlue);
        using var profB = new SolidBrush(ErpTheme.Emerald);
        using var axisPen = new Pen(ErpTheme.Border, 1f);
        g.DrawLine(axisPen, padL, padT + h, padL + w, padT + h);

        for (int i = 0; i < _chartSeries.Count; i++)
        {
            var pt = _chartSeries[i];
            float cx = padL + i * slotW + slotW / 2f;
            float revH = (float)(Math.Max(0, pt.Revenue) / maxVal * h);
            float profH = (float)(Math.Max(0, pt.Profit) / maxVal * h);
            g.FillRectangle(revB, cx - barW, padT + h - revH, barW, revH);
            g.FillRectangle(profB, cx + 1, padT + h - profH, barW, profH);
            if (_chartSeries.Count <= 14 || i % 2 == 0)
            {
                string shortDay = pt.Day.Length >= 10 ? pt.Day[5..10] : pt.Day;
                g.DrawString(shortDay, ErpTheme.SmallFont, Brushes.DimGray, cx - 18, padT + h + 4);
            }
        }
    }
}
