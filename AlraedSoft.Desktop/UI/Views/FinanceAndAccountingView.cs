using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using AlraedSoft.Desktop.Models;
using AlraedSoft.Desktop.Services;
using AlraedSoft.Desktop.UI.Theme;

namespace AlraedSoft.Desktop.UI.Views;

public sealed class FinanceAndAccountingView : UserControl
{
    private readonly SessionContext _session;
    private readonly AccountingService _accSvc;
    private readonly CustomersHrModulesService _hrSvc;
    private readonly InventorySupplyService _invSvc;

    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill, Font = ErpTheme.BoldFont };

    // Tab 1: Cash Flow & Recurring Expenses
    private DateRangeFilterBar _cfDateBar = null!;
    private readonly ComboBox _cmbCfType = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly DataGridView _cfGrid = ErpTheme.CreateGrid();
    private readonly DataGridView _recGrid = ErpTheme.CreateGrid();
    private Label _lblSafeBal = null!, _lblWalletBal = null!, _lblTodayDrawer = null!, _lblTodayWallet = null!, _lblRangeNet = null!;
    private List<CashFlowRowDto> _cfRows = new();
    private List<RecurringExpenseDto> _recRows = new();

    // Tab 2: Shifts
    private DateRangeFilterBar _shiftDateBar = null!;
    private readonly DataGridView _shiftGrid = ErpTheme.CreateGrid();
    private Label _lblActiveShiftBanner = null!, _lblShiftLiveCash = null!, _lblShiftLiveWallet = null!;
    private Button _btnOpenShift = null!, _btnCloseShift = null!;
    private ShiftsDashboardDto? _shiftsDto;

    // Tab 3: Vouchers
    private DateRangeFilterBar _vchDateBar = null!;
    private readonly ComboBox _cmbVchFilterType = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    private readonly DataGridView _vchGrid = ErpTheme.CreateGrid();
    private List<VoucherPrintData> _vchRows = new();

    // Tab 4: Accounting Hub (7 Sub-tabs)
    private readonly TabControl _accSubTabs = new() { Dock = DockStyle.Fill, Font = ErpTheme.BoldFont };
    private readonly DataGridView _accountsGrid = ErpTheme.CreateGrid();
    private readonly DataGridView _journalGrid = ErpTheme.CreateGrid();
    private DateRangeFilterBar _jeDateBar = null!;
    private readonly TextBox _txtJeSearch = new() { Width = 180, Font = ErpTheme.BodyFont, PlaceholderText = "بحث في القيود..." };
    private DateRangeFilterBar _tbDateBar = null!;
    private readonly DataGridView _tbGrid = ErpTheme.CreateGrid();
    private Label _lblTbStatus = null!;
    private DateRangeFilterBar _isDateBar = null!;
    private readonly DataGridView _isGrid = ErpTheme.CreateGrid();
    private Label _lblIsSummary = null!;
    private readonly DateTimePicker _bsAsOf = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Width = 115 };
    private readonly DataGridView _bsGrid = ErpTheme.CreateGrid();
    private Label _lblBsSummary = null!;
    private readonly ComboBox _cmbGlAccount = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 250 };
    private DateRangeFilterBar _glDateBar = null!;
    private readonly DataGridView _glGrid = ErpTheme.CreateGrid();
    private Label _lblGlSummary = null!;
    private readonly ComboBox _cmbAgingTab = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    private readonly DataGridView _agingGrid = ErpTheme.CreateGrid();
    private Label _lblAgingTotals = null!;

    public FinanceAndAccountingView(
        SessionContext session, AccountingService accSvc,
        CustomersHrModulesService hrSvc, InventorySupplyService invSvc)
    {
        _session = session;
        _accSvc = accSvc;
        _hrSvc = hrSvc;
        _invSvc = invSvc;
        Dock = DockStyle.Fill;
        BackColor = ErpTheme.Canvas;
        RightToLeft = RightToLeft.Yes;
        BuildUi();
    }

    private void BuildUi()
    {
        Padding = new Padding(16, 12, 16, 14);
        var btnCf = ErpTheme.CreateButton("💰 الصندوق", ErpTheme.Emerald);
        var btnSh = ErpTheme.CreateOutlineButton("🕒 الورديات", ErpTheme.Navy);
        var btnVch = ErpTheme.CreateOutlineButton("🧾 السندات", ErpTheme.RoyalBlue);
        var btnJe = ErpTheme.CreateOutlineButton("📒 القيود", ErpTheme.Navy);
        var btnTb = ErpTheme.CreateOutlineButton("⚖️ ميزان المراجعة", ErpTheme.Navy);
        var btnIs = ErpTheme.CreateOutlineButton("📑 قائمة الدخل", ErpTheme.RoyalBlue);

        btnCf.Click += (_, _) => SelectTab(0);
        btnSh.Click += (_, _) => SelectTab(1);
        btnVch.Click += (_, _) => SelectTab(2);
        btnJe.Click += (_, _) => SelectAccountingSubTab(1);
        btnTb.Click += (_, _) => SelectAccountingSubTab(2);
        btnIs.Click += (_, _) => SelectAccountingSubTab(3);

        var header = ErpTheme.CreatePageHeader(
            "الصندوق والخزينة والنظام المحاسبي",
            "إدارة الدرج النقدي والمحافظ الإلكترونية، الورديات، السندات، قيود اليومية، والقوائم المالية",
            "📒",
            btnCf, btnSh, btnVch, btnJe, btnTb, btnIs);

        var t1 = new TabPage("💰 الصندوق والمحافظ والمصروفات الدورية") { BackColor = ErpTheme.Canvas, Padding = new Padding(8) };
        BuildCashFlowTab(t1);

        var t2 = new TabPage("🕒 الورديات وإغلاق الدرج") { BackColor = ErpTheme.Canvas, Padding = new Padding(8) };
        BuildShiftsTab(t2);

        var t3 = new TabPage("🧾 سندات القبض والصرف") { BackColor = ErpTheme.Canvas, Padding = new Padding(8) };
        BuildVouchersTab(t3);

        var t4 = new TabPage("📒 المركز المحاسبي المتكامل") { BackColor = ErpTheme.Canvas, Padding = new Padding(8) };
        BuildAccountingHubTab(t4);

        _tabs.TabPages.AddRange(new[] { t1, t2, t3, t4 });
        Controls.Add(_tabs);
        Controls.Add(header);
    }

    public void SelectTab(int idx)
    {
        if (idx >= 0 && idx < _tabs.TabPages.Count) _tabs.SelectedIndex = idx;
    }

    public void SelectAccountingSubTab(int subIdx)
    {
        SelectTab(3);
        if (subIdx >= 0 && subIdx < _accSubTabs.TabPages.Count)
            _accSubTabs.SelectedIndex = subIdx;
    }

    // ==================== 1. Cash Flow & Recurring ====================

    private void BuildCashFlowTab(TabPage page)
    {
        var kpis = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 108,
            ColumnCount = 5,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 8),
        };
        for (int i = 0; i < 5; i++) kpis.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20f));
        kpis.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        kpis.Controls.Add(ErpTheme.CreateKpiCard("رصيد الدرج النقدي (1001)", out _lblSafeBal, ErpTheme.Navy, fill: true), 0, 0);
        kpis.Controls.Add(ErpTheme.CreateKpiCard("رصيد المحافظ والبنك (1002)", out _lblWalletBal, ErpTheme.Indigo, fill: true), 1, 0);
        kpis.Controls.Add(ErpTheme.CreateKpiCard("الدرج اليوم (وارد / منصرف)", out _lblTodayDrawer, ErpTheme.Emerald, fill: true), 2, 0);
        kpis.Controls.Add(ErpTheme.CreateKpiCard("المحفظة اليوم (وارد / منصرف)", out _lblTodayWallet, ErpTheme.RoyalBlue, fill: true), 3, 0);
        kpis.Controls.Add(ErpTheme.CreateKpiCard("صافي النطاق المحدد", out _lblRangeNet, ErpTheme.Amber, fill: true), 4, 0);

        var tools = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            BackColor = Color.White,
            Padding = new Padding(8),
        };
        _cfDateBar = new DateRangeFilterBar(defaultActive: false);
        _cfDateBar.FilterChanged += async () => await LoadCashFlowAsync();

        _cmbCfType.Items.AddRange(new object[] { "الكل", "وارد (IN)", "منصرف (OUT)" });
        _cmbCfType.SelectedIndex = 0;
        _cmbCfType.SelectedIndexChanged += async (_, _) => await LoadCashFlowAsync();

        var btnAddCf = ErpTheme.CreateButton("➕ تسجيل حركة صندوق/محفظة", ErpTheme.Emerald);
        var btnUndo = ErpTheme.CreateOutlineButton("↩️ تراجع وعكس القيد", ErpTheme.Crimson);
        btnAddCf.Click += async (_, _) => await OpenAddCashFlowDialogAsync();
        btnUndo.Click += async (_, _) => await UndoSelectedCashFlowAsync();

        var exportBar = ErpTheme.CreateExportToolbar(_cfGrid, "تقرير حركة الصندوق والمحافظ", () => _session.CurrentStore.StoreName);
        tools.Controls.AddRange(new Control[] { btnAddCf, btnUndo, _cmbCfType, _cfDateBar, exportBar });

        _cfGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "Id", HeaderText = "#", Width = 50, FillWeight = 32 },
            new DataGridViewTextBoxColumn { Name = "Date", HeaderText = "التاريخ", FillWeight = 95 },
            new DataGridViewTextBoxColumn { Name = "Type", HeaderText = "النوع", FillWeight = 55 },
            new DataGridViewTextBoxColumn { Name = "Cat", HeaderText = "التصنيف", FillWeight = 90 },
            new DataGridViewTextBoxColumn { Name = "Amt", HeaderText = "المبلغ", FillWeight = 80 },
            new DataGridViewTextBoxColumn { Name = "Method", HeaderText = "الحساب/المحفظة", FillWeight = 95 },
            new DataGridViewTextBoxColumn { Name = "Ref", HeaderText = "المرجع", FillWeight = 75 },
            new DataGridViewTextBoxColumn { Name = "Notes", HeaderText = "البيان والملاحظات", FillWeight = 140 },
            new DataGridViewTextBoxColumn { Name = "Undo", HeaderText = "عكس", FillWeight = 48 }
        );

        var split = ErpTheme.CreateSplitContainer(Orientation.Horizontal, 0.56);

        var topCard = ErpTheme.CreateStyledCard(padding: new Padding(8));
        topCard.Dock = DockStyle.Fill;
        topCard.Controls.Add(_cfGrid);
        split.Panel1.Controls.Add(topCard);

        // Recurring expenses bottom panel
        var recCard = ErpTheme.CreateStyledCard(padding: new Padding(8));
        recCard.Dock = DockStyle.Fill;
        var recBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(4) };
        var lblRecTitle = new Label { Text = "📅 المصروفات التشغيلية المتكررة (إيجار، كهرباء، اشتراكات)", Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Navy, AutoSize = true, Margin = new Padding(8, 7, 8, 0) };
        var btnAddRec = ErpTheme.CreateButton("➕ مصروف دوري", ErpTheme.RoyalBlue, 0, 30);
        var btnPayRec = ErpTheme.CreateButton("💳 سداد للشهر الحالي", ErpTheme.Emerald, 0, 30);
        var btnDelRec = ErpTheme.CreateOutlineButton("🗑️ حذف", ErpTheme.Crimson, 0, 30);

        btnAddRec.Click += async (_, _) => await OpenAddRecurringDialogAsync();
        btnPayRec.Click += async (_, _) => await PaySelectedRecurringAsync();
        btnDelRec.Click += async (_, _) => await DeleteSelectedRecurringAsync();

        recBar.Controls.AddRange(new Control[] { lblRecTitle, btnAddRec, btnPayRec, btnDelRec });

        _recGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "Id", HeaderText = "#", Width = 50, FillWeight = 32 },
            new DataGridViewTextBoxColumn { Name = "Title", HeaderText = "عنوان المصروف", FillWeight = 130 },
            new DataGridViewTextBoxColumn { Name = "Cat", HeaderText = "التصنيف", FillWeight = 90 },
            new DataGridViewTextBoxColumn { Name = "Amt", HeaderText = "القيمة الافتراضية", FillWeight = 85 },
            new DataGridViewTextBoxColumn { Name = "DueDay", HeaderText = "يوم الاستحقاق", FillWeight = 65 },
            new DataGridViewTextBoxColumn { Name = "LastPaid", HeaderText = "آخر شهر مسدد", FillWeight = 80 },
            new DataGridViewTextBoxColumn { Name = "Notes", HeaderText = "ملاحظات", FillWeight = 120 }
        );
        recCard.Controls.Add(_recGrid);
        recCard.Controls.Add(recBar);
        split.Panel2.Controls.Add(recCard);

        page.Controls.Add(split);
        page.Controls.Add(tools);
        page.Controls.Add(kpis);
    }

    // ==================== 2. Shifts ====================

    private void BuildShiftsTab(TabPage page)
    {
        var activeCard = ErpTheme.CreateStyledCard(rightAccent: ErpTheme.Emerald, padding: new Padding(14, 12, 18, 12));
        activeCard.Dock = DockStyle.Top;
        activeCard.AutoSize = true;
        activeCard.AutoSizeMode = AutoSizeMode.GrowOnly;
        activeCard.MinimumSize = new Size(0, 136);
        activeCard.Margin = new Padding(0, 0, 0, 8);
        _lblActiveShiftBanner = new Label { Dock = DockStyle.Top, AutoSize = true, Font = ErpTheme.HeadingFont, ForeColor = ErpTheme.Navy, Text = "حالة الوردية...", Margin = new Padding(0, 0, 0, 4) };
        _lblShiftLiveCash = new Label { Dock = DockStyle.Top, AutoSize = true, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Emerald, Margin = new Padding(0, 0, 0, 4) };
        _lblShiftLiveWallet = new Label { Dock = DockStyle.Top, AutoSize = true, Font = ErpTheme.BodyFont, ForeColor = ErpTheme.RoyalBlue, Margin = new Padding(0, 0, 0, 6) };

        var shiftBtns = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowOnly, WrapContents = true, FlowDirection = FlowDirection.RightToLeft };
        _btnOpenShift = ErpTheme.CreateButton("🔓 فتح وردية جديدة", ErpTheme.Emerald, 160, 32);
        _btnCloseShift = ErpTheme.CreateButton("🔒 إقفال الوردية وجرد الدرج", ErpTheme.Crimson, 200, 32);
        _btnOpenShift.Click += async (_, _) => await OpenShiftDialogAsync();
        _btnCloseShift.Click += async (_, _) => await CloseShiftDialogAsync();
        shiftBtns.Controls.AddRange(new Control[] { _btnOpenShift, _btnCloseShift });

        activeCard.Controls.AddRange(new Control[] { shiftBtns, _lblShiftLiveWallet, _lblShiftLiveCash, _lblActiveShiftBanner });

        var filterBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White, Padding = new Padding(6) };
        _shiftDateBar = new DateRangeFilterBar(defaultActive: false);
        _shiftDateBar.FilterChanged += async () => await LoadShiftsAsync();
        filterBar.Controls.Add(_shiftDateBar);
        filterBar.Controls.Add(ErpTheme.CreateExportToolbar(_shiftGrid, "سجل الورديات", () => _session.CurrentStore.StoreName));

        _shiftGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "Id", HeaderText = "#", Width = 50, FillWeight = 32 },
            new DataGridViewTextBoxColumn { Name = "Cashier", HeaderText = "الكاشير", FillWeight = 85 },
            new DataGridViewTextBoxColumn { Name = "Wh", HeaderText = "المخزن", FillWeight = 85 },
            new DataGridViewTextBoxColumn { Name = "Open", HeaderText = "الافتتاحي", FillWeight = 75 },
            new DataGridViewTextBoxColumn { Name = "Exp", HeaderText = "المتوقع بالدرج", FillWeight = 80 },
            new DataGridViewTextBoxColumn { Name = "Act", HeaderText = "الفعلي", FillWeight = 75 },
            new DataGridViewTextBoxColumn { Name = "Var", HeaderText = "الفرق", FillWeight = 70 },
            new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "الحالة", FillWeight = 60 },
            new DataGridViewTextBoxColumn { Name = "Opened", HeaderText = "وقت الفتح", FillWeight = 95 },
            new DataGridViewTextBoxColumn { Name = "Closed", HeaderText = "وقت الإقفال", FillWeight = 95 }
        );

        var gridCard = ErpTheme.CreateStyledCard(padding: new Padding(8));
        gridCard.Dock = DockStyle.Fill;
        gridCard.Controls.Add(_shiftGrid);

        page.Controls.Add(gridCard);
        page.Controls.Add(filterBar);
        page.Controls.Add(activeCard);
    }

    // ==================== 3. Vouchers ====================

    private void BuildVouchersTab(TabPage page)
    {
        var tools = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            BackColor = Color.White,
            Padding = new Padding(8),
        };
        _vchDateBar = new DateRangeFilterBar(defaultActive: false);
        _vchDateBar.FilterChanged += async () => await LoadVouchersAsync();

        _cmbVchFilterType.Items.AddRange(new object[] { "جميع السندات", "سند قبض (receipt)", "سند صرف (payment)" });
        _cmbVchFilterType.SelectedIndex = 0;
        _cmbVchFilterType.SelectedIndexChanged += async (_, _) => await LoadVouchersAsync();

        var btnNew = ErpTheme.CreateButton("➕ إصدار سند قبض / صرف", ErpTheme.Emerald);
        var btnPrint = ErpTheme.CreateButton("🖨️ طباعة السند المحدد", ErpTheme.Navy);
        btnNew.Click += async (_, _) => await OpenCreateVoucherDialogAsync();
        btnPrint.Click += (_, _) =>
        {
            if (_vchGrid.CurrentRow is null) { ErpTheme.ShowError("اختر سنداً للطباعة."); return; }
            int id = Convert.ToInt32(_vchGrid.CurrentRow.Cells["Id"].Value);
            var v = _vchRows.FirstOrDefault(x => x.Id == id);
            if (v is not null) PrintAndExportService.PreviewVoucher(v, _session.CurrentStore);
        };

        tools.Controls.AddRange(new Control[]
        {
            btnNew, btnPrint, _cmbVchFilterType, _vchDateBar,
            ErpTheme.CreateExportToolbar(_vchGrid, "سجل سندات القبض والصرف", () => _session.CurrentStore.StoreName)
        });

        _vchGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "Id", HeaderText = "#", Width = 50, FillWeight = 32 },
            new DataGridViewTextBoxColumn { Name = "Num", HeaderText = "رقم السند", FillWeight = 95 },
            new DataGridViewTextBoxColumn { Name = "Kind", HeaderText = "النوع", FillWeight = 70 },
            new DataGridViewTextBoxColumn { Name = "Party", HeaderText = "الطرف / الجهة", FillWeight = 120 },
            new DataGridViewTextBoxColumn { Name = "Amt", HeaderText = "المبلغ", FillWeight = 80 },
            new DataGridViewTextBoxColumn { Name = "Method", HeaderText = "طريقة الدفع", FillWeight = 95 },
            new DataGridViewTextBoxColumn { Name = "Date", HeaderText = "التاريخ", FillWeight = 90 },
            new DataGridViewTextBoxColumn { Name = "Notes", HeaderText = "البيان", FillWeight = 130 }
        );

        var card = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(6), BorderStyle = BorderStyle.FixedSingle };
        card.Controls.Add(_vchGrid);
        page.Controls.Add(card);
        page.Controls.Add(tools);
    }

    // ==================== 4. Accounting Hub ====================

    private void BuildAccountingHubTab(TabPage page)
    {
        // Sub-tab 1: Chart of Accounts
        var stAcc = new TabPage("شجرة الحسابات") { BackColor = ErpTheme.Canvas, Padding = new Padding(6) };
        var accTools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White, Padding = new Padding(6) };
        var btnRefreshAcc = ErpTheme.CreateButton("🔄 تحديث", ErpTheme.RoyalBlue);
        var btnAddAcc = ErpTheme.CreateButton("➕ إضافة حساب جديد", ErpTheme.Emerald);
        btnRefreshAcc.Click += async (_, _) => await LoadChartOfAccountsAsync();
        btnAddAcc.Click += async (_, _) => await OpenAddAccountDialogAsync();
        accTools.Controls.AddRange(new Control[] { btnRefreshAcc, btnAddAcc, ErpTheme.CreateExportToolbar(_accountsGrid, "شجرة الحسابات") });
        _accountsGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "الرمز", FillWeight = 60 },
            new DataGridViewTextBoxColumn { HeaderText = "اسم الحساب", FillWeight = 140 },
            new DataGridViewTextBoxColumn { HeaderText = "النوع", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "مدين", FillWeight = 80 },
            new DataGridViewTextBoxColumn { HeaderText = "دائن", FillWeight = 80 },
            new DataGridViewTextBoxColumn { HeaderText = "الرصيد الصافي", FillWeight = 85 }
        );
        stAcc.Controls.Add(_accountsGrid);
        stAcc.Controls.Add(accTools);

        // Sub-tab 2: Journal Entries
        var stJe = new TabPage("قيود اليومية") { BackColor = ErpTheme.Canvas, Padding = new Padding(6) };
        var jeTools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White, Padding = new Padding(6), WrapContents = true };
        _jeDateBar = new DateRangeFilterBar(defaultActive: false);
        _jeDateBar.FilterChanged += async () => await LoadJournalEntriesAsync();
        var btnJeSearch = ErpTheme.CreateButton("🔍 بحث", ErpTheme.RoyalBlue);
        var btnManualJe = ErpTheme.CreateButton("➕ قيد يومي يدوي", ErpTheme.Emerald);
        btnJeSearch.Click += async (_, _) => await LoadJournalEntriesAsync();
        btnManualJe.Click += async (_, _) => await OpenManualJournalDialogAsync();
        jeTools.Controls.AddRange(new Control[] { btnManualJe, _txtJeSearch, btnJeSearch, _jeDateBar, ErpTheme.CreateExportToolbar(_journalGrid, "قيود اليومية") });
        _journalGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "رقم القيد", FillWeight = 55 },
            new DataGridViewTextBoxColumn { HeaderText = "التاريخ", FillWeight = 90 },
            new DataGridViewTextBoxColumn { HeaderText = "البيان", FillWeight = 130 },
            new DataGridViewTextBoxColumn { HeaderText = "الحساب", FillWeight = 110 },
            new DataGridViewTextBoxColumn { HeaderText = "مدين", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "دائن", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "ملاحظة السطر", FillWeight = 110 }
        );
        stJe.Controls.Add(_journalGrid);
        stJe.Controls.Add(jeTools);

        // Sub-tab 3: Trial Balance
        var stTb = new TabPage("ميزان المراجعة") { BackColor = ErpTheme.Canvas, Padding = new Padding(6) };
        var tbTools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White, Padding = new Padding(6) };
        _tbDateBar = new DateRangeFilterBar(defaultActive: false);
        _tbDateBar.FilterChanged += async () => await LoadTrialBalanceAsync();
        _lblTbStatus = new Label { AutoSize = true, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Emerald, Margin = new Padding(10, 8, 10, 0) };
        tbTools.Controls.AddRange(new Control[] { _tbDateBar, _lblTbStatus, ErpTheme.CreateExportToolbar(_tbGrid, "ميزان المراجعة") });
        _tbGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "رمز الحساب", FillWeight = 65 },
            new DataGridViewTextBoxColumn { HeaderText = "اسم الحساب", FillWeight = 135 },
            new DataGridViewTextBoxColumn { HeaderText = "النوع", FillWeight = 70 },
            new DataGridViewTextBoxColumn { HeaderText = "حركة مدين", FillWeight = 80 },
            new DataGridViewTextBoxColumn { HeaderText = "حركة دائن", FillWeight = 80 },
            new DataGridViewTextBoxColumn { HeaderText = "رصيد مدين", FillWeight = 80 },
            new DataGridViewTextBoxColumn { HeaderText = "رصيد دائن", FillWeight = 80 }
        );
        stTb.Controls.Add(_tbGrid);
        stTb.Controls.Add(tbTools);

        // Sub-tab 4: Income Statement
        var stIs = new TabPage("قائمة الدخل (الأرباح والخسائر)") { BackColor = ErpTheme.Canvas, Padding = new Padding(6) };
        var isTools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White, Padding = new Padding(6) };
        _isDateBar = new DateRangeFilterBar(defaultActive: false);
        _isDateBar.FilterChanged += async () => await LoadIncomeStatementAsync();
        _lblIsSummary = new Label { AutoSize = true, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Navy, Margin = new Padding(10, 8, 10, 0) };
        isTools.Controls.AddRange(new Control[] { _isDateBar, _lblIsSummary, ErpTheme.CreateExportToolbar(_isGrid, "قائمة الدخل") });
        _isGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "التصنيف", FillWeight = 80 },
            new DataGridViewTextBoxColumn { HeaderText = "الرمز", FillWeight = 60 },
            new DataGridViewTextBoxColumn { HeaderText = "البند المحاسبي", FillWeight = 160 },
            new DataGridViewTextBoxColumn { HeaderText = "المبلغ", FillWeight = 90 }
        );
        stIs.Controls.Add(_isGrid);
        stIs.Controls.Add(isTools);

        // Sub-tab 5: Balance Sheet
        var stBs = new TabPage("الميزانية العمومية") { BackColor = ErpTheme.Canvas, Padding = new Padding(6) };
        var bsTools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White, Padding = new Padding(6) };
        var btnLoadBs = ErpTheme.CreateButton("تحديث الميزانية حتى تاريخ:", ErpTheme.RoyalBlue);
        btnLoadBs.Click += async (_, _) => await LoadBalanceSheetAsync();
        _lblBsSummary = new Label { AutoSize = true, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Navy, Margin = new Padding(10, 8, 10, 0) };
        bsTools.Controls.AddRange(new Control[] { btnLoadBs, _bsAsOf, _lblBsSummary, ErpTheme.CreateExportToolbar(_bsGrid, "الميزانية العمومية") });
        _bsGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "القسم", FillWeight = 95 },
            new DataGridViewTextBoxColumn { HeaderText = "الرمز", FillWeight = 60 },
            new DataGridViewTextBoxColumn { HeaderText = "الحساب", FillWeight = 160 },
            new DataGridViewTextBoxColumn { HeaderText = "الرصيد", FillWeight = 90 }
        );
        stBs.Controls.Add(_bsGrid);
        stBs.Controls.Add(bsTools);

        // Sub-tab 6: General Ledger
        var stGl = new TabPage("دفتر الأستاذ العام") { BackColor = ErpTheme.Canvas, Padding = new Padding(6) };
        var glTools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White, Padding = new Padding(6), WrapContents = true };
        _glDateBar = new DateRangeFilterBar(defaultActive: false);
        _glDateBar.FilterChanged += async () => await LoadGeneralLedgerAsync();
        _cmbGlAccount.SelectedIndexChanged += async (_, _) => await LoadGeneralLedgerAsync();
        _lblGlSummary = new Label { AutoSize = true, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Navy, Margin = new Padding(10, 8, 10, 0) };
        glTools.Controls.AddRange(new Control[] { _cmbGlAccount, _glDateBar, _lblGlSummary, ErpTheme.CreateExportToolbar(_glGrid, "دفتر الأستاذ العام") });
        _glGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "القيد", FillWeight = 55 },
            new DataGridViewTextBoxColumn { HeaderText = "التاريخ", FillWeight = 90 },
            new DataGridViewTextBoxColumn { HeaderText = "البيان", FillWeight = 135 },
            new DataGridViewTextBoxColumn { HeaderText = "مدين", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "دائن", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "الرصيد التراكمي", FillWeight = 90 }
        );
        stGl.Controls.Add(_glGrid);
        stGl.Controls.Add(glTools);

        // Sub-tab 7: Aging Report
        var stAg = new TabPage("أعمار الديون (العملاء والموردين)") { BackColor = ErpTheme.Canvas, Padding = new Padding(6) };
        var agTools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White, Padding = new Padding(6) };
        _cmbAgingTab.Items.AddRange(new object[] { "ذمم العملاء", "ذمم الموردين" });
        _cmbAgingTab.SelectedIndex = 0;
        _cmbAgingTab.SelectedIndexChanged += async (_, _) => await LoadAgingReportAsync();
        _lblAgingTotals = new Label { AutoSize = true, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Crimson, Margin = new Padding(10, 8, 10, 0) };
        agTools.Controls.AddRange(new Control[] { _cmbAgingTab, _lblAgingTotals, ErpTheme.CreateExportToolbar(_agingGrid, "تقرير أعمار الديون") });
        _agingGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "الاسم", FillWeight = 130 },
            new DataGridViewTextBoxColumn { HeaderText = "الهاتف", FillWeight = 85 },
            new DataGridViewTextBoxColumn { HeaderText = "0-30 يوم", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "31-60 يوم", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "61-90 يوم", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "+90 يوم", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "الإجمالي", FillWeight = 85 }
        );
        stAg.Controls.Add(_agingGrid);
        stAg.Controls.Add(agTools);

        _accSubTabs.TabPages.AddRange(new[] { stAcc, stJe, stTb, stIs, stBs, stGl, stAg });
        _accSubTabs.SelectedIndexChanged += async (_, _) => await LoadActiveAccountingSubTabAsync();
        page.Controls.Add(_accSubTabs);
    }

    // ==================== Loaders ====================

    public async Task LoadAllAsync()
    {
        await LoadCashFlowAsync();
        if (!_session.IsOfflineMode)
        {
            await LoadShiftsAsync();
            await LoadVouchersAsync();
            await LoadChartOfAccountsAsync();
        }
    }

    private async Task LoadActiveAccountingSubTabAsync()
    {
        if (_session.IsOfflineMode) return;
        switch (_accSubTabs.SelectedIndex)
        {
            case 0: await LoadChartOfAccountsAsync(); break;
            case 1: await LoadJournalEntriesAsync(); break;
            case 2: await LoadTrialBalanceAsync(); break;
            case 3: await LoadIncomeStatementAsync(); break;
            case 4: await LoadBalanceSheetAsync(); break;
            case 5: await LoadGeneralLedgerAsync(); break;
            case 6: await LoadAgingReportAsync(); break;
        }
    }

    private async Task LoadCashFlowAsync()
    {
        if (_session.IsOfflineMode) return;
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            string tp = _cmbCfType.SelectedIndex == 1 ? "IN" : _cmbCfType.SelectedIndex == 2 ? "OUT" : "";
            var dto = await _accSvc.GetCashFlowDashboardAsync(_cfDateBar.DateFrom, _cfDateBar.DateTo, "", tp);
            _cfRows = dto.Transactions;
            _recRows = dto.Recurring;

            _lblSafeBal.Text = $"{dto.SafeBalance:N2} {_session.CurrentStore.Currency}";
            _lblWalletBal.Text = $"{dto.WalletBalance:N2} {_session.CurrentStore.Currency}";
            _lblTodayDrawer.Text = $"+{dto.TodayDrawerIn:N0} / -{dto.TodayDrawerOut:N0}";
            _lblTodayWallet.Text = $"+{dto.TodayWalletIn:N0} / -{dto.TodayWalletOut:N0}";
            _lblRangeNet.Text = $"{dto.RangeNet:N2} ({dto.RangeIn:N0} - {dto.RangeOut:N0})";

            _cfGrid.Rows.Clear();
            foreach (var r in dto.Transactions)
            {
                string method = r.PaymentMethod == "wallet" ? $"محفظة ({r.WalletName})" : "نقدي بالدرج";
                _cfGrid.Rows.Add(r.Id, r.Date, r.Type == "IN" ? "وارد" : "منصرف", r.Category, $"{r.Amount:N2}", method, r.TransferRef, r.Notes, r.Undoable ? "متاح" : "-");
            }

            _recGrid.Rows.Clear();
            foreach (var rc in dto.Recurring)
                _recGrid.Rows.Add(rc.Id, rc.Title, rc.Category, $"{rc.DefaultAmount:N2}", $"يوم {rc.DueDay}", string.IsNullOrEmpty(rc.LastPaidMonth) ? "لم يسدد" : rc.LastPaidMonth, rc.Notes);
        });
    }

    private async Task LoadShiftsAsync()
    {
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            _shiftsDto = await _accSvc.GetShiftsDashboardAsync(_shiftDateBar.DateFrom, _shiftDateBar.DateTo);
            if (_shiftsDto.OpenShift is not null)
            {
                var os = _shiftsDto.OpenShift;
                _lblActiveShiftBanner.Text = $"✅ وردية مفتوحة #{os.Id} — الكاشير: {os.CashierUsername} | المخزن: {os.WarehouseName} | فتح: {os.OpenedAt}";
                _lblShiftLiveCash.Text = $"الرصيد الافتتاحي: {os.OpeningBalance:N2} | وارد نقدي: +{_shiftsDto.LiveCashIn:N2} | منصرف نقدي: -{_shiftsDto.LiveCashOut:N2} | المتوقع بالدرج الآن: {_shiftsDto.LiveExpectedCash:N2}";
                _lblShiftLiveWallet.Text = $"صافي تحصيل المحافظ خلال الوردية: {_shiftsDto.LiveWalletNet:N2} {_session.CurrentStore.Currency}";
                _btnOpenShift.Enabled = false;
                _btnCloseShift.Enabled = true;
            }
            else
            {
                _lblActiveShiftBanner.Text = "⚠️ لا توجد وردية مفتوحة حالياً — اضغط فتح وردية لبدء استلام الدرج.";
                _lblShiftLiveCash.Text = "";
                _lblShiftLiveWallet.Text = "";
                _btnOpenShift.Enabled = true;
                _btnCloseShift.Enabled = false;
            }

            _shiftGrid.Rows.Clear();
            foreach (var s in _shiftsDto.PastShifts)
            {
                _shiftGrid.Rows.Add(s.Id, s.CashierUsername, s.WarehouseName, $"{s.OpeningBalance:N2}", $"{s.ExpectedCash:N2}",
                    $"{s.ActualCash:N2}", $"{s.Variance:N2}", s.Status == "open" ? "مفتوحة" : "مغلقة", s.OpenedAt, s.ClosedAt);
            }
        });
    }

    private async Task LoadVouchersAsync()
    {
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            string vt = _cmbVchFilterType.SelectedIndex == 1 ? "receipt" : _cmbVchFilterType.SelectedIndex == 2 ? "payment" : "";
            _vchRows = await _accSvc.GetVouchersAsync(_vchDateBar.DateFrom, _vchDateBar.DateTo, vt);
            _vchGrid.Rows.Clear();
            foreach (var v in _vchRows)
            {
                string kind = v.VoucherType == "receipt" ? "سند قبض" : "سند صرف";
                string pm = string.IsNullOrWhiteSpace(v.WalletName) ? v.PaymentMethod : $"{v.PaymentMethod} ({v.WalletName})";
                _vchGrid.Rows.Add(v.Id, v.VoucherNumber, kind, v.PartyName, $"{v.Amount:N2}", pm, v.VoucherDate, v.Notes);
            }
        });
    }

    private async Task LoadChartOfAccountsAsync()
    {
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var accounts = await _accSvc.GetAccountsAsync();
            _accountsGrid.Rows.Clear();
            var prevCode = (_cmbGlAccount.SelectedItem as AccountItemWrap)?.Code;
            _cmbGlAccount.Items.Clear();

            foreach (var a in accounts)
            {
                _accountsGrid.Rows.Add(a.Code, a.Name, TranslateAccType(a.AccountType), $"{a.TotalDebit:N2}", $"{a.TotalCredit:N2}", $"{a.NetBalance:N2}");
                _cmbGlAccount.Items.Add(new AccountItemWrap(a.Code, a.Name));
            }
            if (_cmbGlAccount.Items.Count > 0)
            {
                int idx = 0;
                for (int i = 0; i < _cmbGlAccount.Items.Count; i++)
                {
                    if (((AccountItemWrap)_cmbGlAccount.Items[i]!).Code == (prevCode ?? "1001")) { idx = i; break; }
                }
                _cmbGlAccount.SelectedIndex = idx;
            }
        });
    }

    private static string TranslateAccType(string t) => t switch
    {
        "asset" => "أصول",
        "liability" => "خصوم / التزامات",
        "equity" => "حقوق ملكية",
        "revenue" => "إيرادات",
        _ => "مصروفات"
    };

    private async Task LoadJournalEntriesAsync()
    {
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var entries = await _accSvc.GetJournalEntriesAsync(_jeDateBar.DateFrom, _jeDateBar.DateTo, _txtJeSearch.Text.Trim());
            _journalGrid.Rows.Clear();
            foreach (var je in entries)
            {
                foreach (var ln in je.Lines)
                    _journalGrid.Rows.Add(je.Id, je.EntryDate, je.Description, $"{ln.AccountCode} - {ln.AccountName}", $"{ln.Debit:N2}", $"{ln.Credit:N2}", ln.Memo);
            }
        });
    }

    private async Task LoadTrialBalanceAsync()
    {
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var tb = await _accSvc.GetTrialBalanceAsync(_tbDateBar.DateFrom, _tbDateBar.DateTo);
            _tbGrid.Rows.Clear();
            foreach (var r in tb.Rows)
                _tbGrid.Rows.Add(r.Code, r.Name, TranslateAccType(r.AccountType), $"{r.MoveDebit:N2}", $"{r.MoveCredit:N2}", $"{r.CloseDebit:N2}", $"{r.CloseCredit:N2}");
            _tbGrid.Rows.Add("===", "الإجمالي العام", "", $"{tb.SumMoveDebit:N2}", $"{tb.SumMoveCredit:N2}", $"{tb.SumCloseDebit:N2}", $"{tb.SumCloseCredit:N2}");
            _lblTbStatus.Text = tb.IsBalanced ? "✅ الميزان متوازن تماماً" : "⚠️ يوجد فرق في التوازن";
            _lblTbStatus.ForeColor = tb.IsBalanced ? ErpTheme.Emerald : ErpTheme.Crimson;
        });
    }

    private async Task LoadIncomeStatementAsync()
    {
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var inc = await _accSvc.GetIncomeStatementAsync(_isDateBar.DateFrom, _isDateBar.DateTo);
            _isGrid.Rows.Clear();
            foreach (var r in inc.Revenues) _isGrid.Rows.Add("إيرادات", r.Code, r.Name, $"{r.Amount:N2}");
            _isGrid.Rows.Add("مجموع", "", "إجمالي الإيرادات", $"{inc.TotalRevenue:N2}");
            foreach (var e in inc.Expenses) _isGrid.Rows.Add("مصروفات وتكاليف", e.Code, e.Name, $"{e.Amount:N2}");
            _isGrid.Rows.Add("مجموع", "", "إجمالي المصروفات والتكاليف", $"{inc.TotalExpense:N2}");
            _isGrid.Rows.Add("النتيجة", "", "صافي الربح / الخسارة", $"{inc.NetProfit:N2}");
            _lblIsSummary.Text = $"الإيرادات: {inc.TotalRevenue:N2}  |  المصروفات: {inc.TotalExpense:N2}  |  الصافي: {inc.NetProfit:N2}";
            _lblIsSummary.ForeColor = inc.NetProfit >= 0 ? ErpTheme.Emerald : ErpTheme.Crimson;
        });
    }

    private async Task LoadBalanceSheetAsync()
    {
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var bs = await _accSvc.GetBalanceSheetAsync(_bsAsOf.Value.ToString("yyyy-MM-dd"));
            _bsGrid.Rows.Clear();
            foreach (var a in bs.Assets) _bsGrid.Rows.Add("الأصول", a.Code, a.Name, $"{a.Amount:N2}");
            _bsGrid.Rows.Add("مجموع الأصول", "", "إجمالي الأصول", $"{bs.TotalAssets:N2}");
            foreach (var l in bs.Liabilities) _bsGrid.Rows.Add("الالتزامات", l.Code, l.Name, $"{l.Amount:N2}");
            foreach (var eq in bs.Equity) _bsGrid.Rows.Add("حقوق الملكية", eq.Code, eq.Name, $"{eq.Amount:N2}");
            _bsGrid.Rows.Add("حقوق الملكية", "", "صافي ربح الفترة الحالية", $"{bs.CurrentNetProfit:N2}");
            _bsGrid.Rows.Add("مجموع الجانب الدائن", "", "إجمالي الالتزامات وحقوق الملكية", $"{bs.TotalLiabilitiesEquity:N2}");
            _lblBsSummary.Text = $"إجمالي الأصول: {bs.TotalAssets:N2}  |  الخصوم وحقوق الملكية: {bs.TotalLiabilitiesEquity:N2}";
        });
    }

    private async Task LoadGeneralLedgerAsync()
    {
        if (_cmbGlAccount.SelectedItem is not AccountItemWrap wrap) return;
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var gl = await _accSvc.GetGeneralLedgerAsync(wrap.Code, _glDateBar.DateFrom, _glDateBar.DateTo);
            _glGrid.Rows.Clear();
            _glGrid.Rows.Add("-", "-", $"رصيد افتتاحي لحساب {gl.SelectedName}", "0.00", "0.00", $"{gl.OpeningBalance:N2}");
            foreach (var ln in gl.Lines)
                _glGrid.Rows.Add(ln.EntryId, ln.EntryDate, $"{ln.Description} ({ln.Memo})", $"{ln.Debit:N2}", $"{ln.Credit:N2}", $"{ln.RunningBalance:N2}");
            _lblGlSummary.Text = $"الرصيد الافتتاحي: {gl.OpeningBalance:N2}  |  الرصيد الختامي: {gl.ClosingBalance:N2}";
        });
    }

    private async Task LoadAgingReportAsync()
    {
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            string tab = _cmbAgingTab.SelectedIndex == 1 ? "suppliers" : "customers";
            var ag = await _accSvc.GetAgingReportAsync(tab);
            _agingGrid.Rows.Clear();
            foreach (var r in ag.Rows)
                _agingGrid.Rows.Add(r.Name, r.Phone, $"{r.B0_30:N2}", $"{r.B31_60:N2}", $"{r.B61_90:N2}", $"{r.B90Plus:N2}", $"{r.Total:N2}");
            _lblAgingTotals.Text = $"الإجمالي الكلي: {ag.Total:N2}  |  0-30: {ag.Sum0_30:N0}  |  31-60: {ag.Sum31_60:N0}  |  61-90: {ag.Sum61_90:N0}  |  +90: {ag.Sum90Plus:N0}";
        });
    }

    // ==================== Dialog Actions ====================

    private async Task OpenAddCashFlowDialogAsync()
    {
        using var dlg = new Form
        {
            Text = "تسجيل حركة مالية جديدة (الصندوق / المحفظة)",
            Size = new Size(460, 360),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            BackColor = Color.White,
            Font = ErpTheme.BodyFont,
        };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(14) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));

        var cmbType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        cmbType.Items.AddRange(new object[] { "وارد (IN)", "منصرف (OUT)" });
        cmbType.SelectedIndex = 1;

        var cmbCat = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill };
        cmbCat.Items.AddRange(new object[] { "مصاريف تشغيل", "مسحوبات شخصية", "إيداع إضافي", "شراء بضاعة", "سداد ديون موردين", "أخرى" });
        cmbCat.Text = "مصاريف تشغيل";

        var txtAmt = new TextBox { Dock = DockStyle.Fill, Text = "0" };
        var cmbPm = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        cmbPm.Items.AddRange(new object[] { "نقدي بالدرج (1001)", "محفظة إلكترونية / حوالة (1002)" });
        cmbPm.SelectedIndex = 0;
        var txtWallet = new TextBox { Dock = DockStyle.Fill, Enabled = false };
        var txtRef = new TextBox { Dock = DockStyle.Fill, Enabled = false };
        var txtNotes = new TextBox { Dock = DockStyle.Fill };
        cmbPm.SelectedIndexChanged += (_, _) => { bool w = cmbPm.SelectedIndex == 1; txtWallet.Enabled = w; txtRef.Enabled = w; };

        void AddR(string l, Control c) { grid.Controls.Add(new Label { Text = l, AutoSize = true, Font = ErpTheme.BoldFont }); grid.Controls.Add(c); }
        AddR("نوع الحركة:", cmbType);
        AddR("التصنيف:", cmbCat);
        AddR("المبلغ:", txtAmt);
        AddR("الحساب المالي:", cmbPm);
        AddR("اسم المحفظة:", txtWallet);
        AddR("رقم المرجع:", txtRef);
        AddR("البيان / الملاحظات:", txtNotes);

        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(10) };
        var ok = ErpTheme.CreateButton("💾 تسجيل الحركة", ErpTheme.Emerald, 130);
        var cancel = ErpTheme.CreateOutlineButton("إلغاء", ErpTheme.TextMuted, 90);
        ok.DialogResult = DialogResult.OK; cancel.DialogResult = DialogResult.Cancel;
        btns.Controls.AddRange(new Control[] { cancel, ok });

        dlg.Controls.Add(grid);
        dlg.Controls.Add(btns);
        if (dlg.ShowDialog() != DialogResult.OK) return;
        if (!double.TryParse(txtAmt.Text, out double amt) || amt <= 0) { ErpTheme.ShowError("أدخل مبلغاً صحيحاً."); return; }

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _accSvc.AddCashFlowTransactionAsync(
                cmbType.SelectedIndex == 0 ? "IN" : "OUT",
                cmbCat.Text.Trim(), amt, txtNotes.Text,
                cmbPm.SelectedIndex == 1 ? "wallet" : "cash", txtWallet.Text, txtRef.Text);
            await LoadCashFlowAsync();
        }, "تم تسجيل الحركة المالية وترحيل قيدها المحاسبي.");
    }

    private async Task UndoSelectedCashFlowAsync()
    {
        if (_cfGrid.CurrentRow is null) { ErpTheme.ShowError("اختر حركة أولاً."); return; }
        int id = Convert.ToInt32(_cfGrid.CurrentRow.Cells["Id"].Value);
        var row = _cfRows.FirstOrDefault(r => r.Id == id);
        if (row is null || !row.Undoable)
        {
            ErpTheme.ShowError("هذه الحركة مرتبطة بفاتورة أو سند رسمي ولا يمكن عكسها مباشرة من هنا.");
            return;
        }
        if (!ErpTheme.Confirm($"هل تريد التراجع عن الحركة #{id} ({row.Category}: {row.Amount:N2}) وإنشاء قيد عكسي؟")) return;

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _accSvc.UndoCashFlowAsync(id);
            await LoadCashFlowAsync();
        }, "تم التراجع عن الحركة وإنشاء القيد العكسي بنجاح.");
    }

    private async Task OpenAddRecurringDialogAsync()
    {
        using var dlg = new Form
        {
            Text = "إضافة مصروف دوري متكرر",
            Size = new Size(420, 290),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            BackColor = Color.White,
            Font = ErpTheme.BodyFont,
        };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));

        var txtTitle = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "مثلاً: إيجار المحل" };
        var txtCat = new TextBox { Dock = DockStyle.Fill, Text = "مصاريف تشغيل" };
        var txtAmt = new TextBox { Dock = DockStyle.Fill, Text = "0" };
        var numDay = new NumericUpDown { Minimum = 1, Maximum = 31, Value = 1, Dock = DockStyle.Fill };
        var txtNotes = new TextBox { Dock = DockStyle.Fill };

        grid.Controls.Add(new Label { Text = "العنوان:", AutoSize = true }); grid.Controls.Add(txtTitle);
        grid.Controls.Add(new Label { Text = "التصنيف:", AutoSize = true }); grid.Controls.Add(txtCat);
        grid.Controls.Add(new Label { Text = "المبلغ الشهري:", AutoSize = true }); grid.Controls.Add(txtAmt);
        grid.Controls.Add(new Label { Text = "يوم الاستحقاق:", AutoSize = true }); grid.Controls.Add(numDay);
        grid.Controls.Add(new Label { Text = "ملاحظات:", AutoSize = true }); grid.Controls.Add(txtNotes);

        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(8) };
        var ok = ErpTheme.CreateButton("💾 حفظ", ErpTheme.Emerald, 100);
        var cancel = ErpTheme.CreateOutlineButton("إلغاء", ErpTheme.TextMuted, 90);
        ok.DialogResult = DialogResult.OK; cancel.DialogResult = DialogResult.Cancel;
        btns.Controls.AddRange(new Control[] { cancel, ok });

        dlg.Controls.Add(grid); dlg.Controls.Add(btns);
        if (dlg.ShowDialog() != DialogResult.OK) return;
        if (!double.TryParse(txtAmt.Text, out double amt) || amt <= 0) { ErpTheme.ShowError("أدخل مبلغاً صحيحاً."); return; }

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _accSvc.AddRecurringExpenseAsync(txtTitle.Text, txtCat.Text, amt, (int)numDay.Value, txtNotes.Text);
            await LoadCashFlowAsync();
        }, "تمت إضافة المصروف المتكرر.");
    }

    private async Task PaySelectedRecurringAsync()
    {
        if (_recGrid.CurrentRow is null) { ErpTheme.ShowError("اختر مصروفاً من القائمة أولاً."); return; }
        int id = Convert.ToInt32(_recGrid.CurrentRow.Cells["Id"].Value);
        var rec = _recRows.FirstOrDefault(r => r.Id == id);
        if (rec is null) return;
        if (!ErpTheme.Confirm($"سداد المصروف الدوري \"{rec.Title}\" بمبلغ {rec.DefaultAmount:N2} لشهر {DateTime.Now:yyyy-MM}؟")) return;

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _accSvc.PayRecurringExpenseAsync(id);
            await LoadCashFlowAsync();
        }, "تم السداد وترحيل المصروف والقيد المحاسبي.");
    }

    private async Task DeleteSelectedRecurringAsync()
    {
        if (_recGrid.CurrentRow is null) return;
        int id = Convert.ToInt32(_recGrid.CurrentRow.Cells["Id"].Value);
        if (!ErpTheme.Confirm("حذف هذا المصروف الدوري؟")) return;
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _accSvc.DeleteRecurringExpenseAsync(id);
            await LoadCashFlowAsync();
        });
    }

    private async Task OpenShiftDialogAsync()
    {
        var raw = ErpTheme.PromptInput("فتح وردية صندوق", "أدخل الرصيد النقدي الافتتاحي في الدرج:", "0");
        if (raw is null || !double.TryParse(raw, out double openBal) || openBal < 0) return;
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _accSvc.OpenShiftAsync(openBal, "فتح وردية من برنامج سطح المكتب");
            await LoadShiftsAsync();
        }, "تم فتح الوردية بنجاح.");
    }

    private async Task CloseShiftDialogAsync()
    {
        if (_shiftsDto?.OpenShift is null) return;
        var raw = ErpTheme.PromptInput(
            "إقفال وجرد الوردية",
            $"النقدية المتوقعة بالدرج: {_shiftsDto.LiveExpectedCash:N2}\nأدخل النقدية الفعلية المعدودة بالدرج:",
            _shiftsDto.LiveExpectedCash.ToString("0.00"));
        if (raw is null || !double.TryParse(raw, out double actCash) || actCash < 0) return;

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var (exp, varAmt) = await _accSvc.CloseShiftAsync(_shiftsDto.OpenShift.Id, actCash, "جرد إغلاق الوردية");
            await LoadShiftsAsync();
            ErpTheme.ShowSuccess($"تم إقفال الوردية.\nالمتوقع: {exp:N2}\nالفعلي: {actCash:N2}\nالفارق: {varAmt:N2}");
        });
    }

    private async Task OpenCreateVoucherDialogAsync()
    {
        List<CustomerRecord> custs = new();
        List<SupplierDto> sups = new();
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            custs = await _hrSvc.GetCustomersAsync();
            sups = await _invSvc.GetSuppliersAsync();
        });

        using var dlg = new Form
        {
            Text = "إصدار سند قبض / صرف مالي",
            Size = new Size(490, 420),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            BackColor = Color.White,
            Font = ErpTheme.BodyFont,
        };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(14) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));

        var cmbType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        cmbType.Items.AddRange(new object[] { "سند قبض (receipt)", "سند صرف (payment)" });
        cmbType.SelectedIndex = 0;

        var cmbPartyType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        cmbPartyType.Items.AddRange(new object[] { "عميل", "مورد", "جهة عامة" });
        cmbPartyType.SelectedIndex = 0;

        var cmbParty = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        var txtPartyManual = new TextBox { Dock = DockStyle.Fill, Enabled = false, PlaceholderText = "اسم المستلم / الدافع" };

        void RefreshPartyList()
        {
            cmbParty.Items.Clear();
            if (cmbPartyType.SelectedIndex == 0)
            {
                cmbParty.Enabled = true; txtPartyManual.Enabled = false;
                foreach (var c in custs) cmbParty.Items.Add(new IdNameItem(c.Id, $"{c.Name} (ذمة: {c.TotalDebt:N2})"));
            }
            else if (cmbPartyType.SelectedIndex == 1)
            {
                cmbParty.Enabled = true; txtPartyManual.Enabled = false;
                foreach (var s in sups) cmbParty.Items.Add(new IdNameItem(s.Id, $"{s.Name} (مستحق: {s.TotalDebt:N2})"));
            }
            else
            {
                cmbParty.Enabled = false; txtPartyManual.Enabled = true;
            }
            if (cmbParty.Items.Count > 0) cmbParty.SelectedIndex = 0;
        }
        cmbPartyType.SelectedIndexChanged += (_, _) => RefreshPartyList();
        RefreshPartyList();

        var txtAmt = new TextBox { Dock = DockStyle.Fill, Text = "0" };
        var cmbPm = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        cmbPm.Items.AddRange(new object[] { "نقدي (1001)", "محفظة إلكترونية / حوالة (1002)" });
        cmbPm.SelectedIndex = 0;
        var txtWallet = new TextBox { Dock = DockStyle.Fill, Enabled = false };
        var txtRef = new TextBox { Dock = DockStyle.Fill, Enabled = false };
        var txtNotes = new TextBox { Dock = DockStyle.Fill };
        cmbPm.SelectedIndexChanged += (_, _) => { bool w = cmbPm.SelectedIndex == 1; txtWallet.Enabled = w; txtRef.Enabled = w; };

        void AddR(string l, Control c) { grid.Controls.Add(new Label { Text = l, AutoSize = true, Font = ErpTheme.BoldFont }); grid.Controls.Add(c); }
        AddR("نوع السند:", cmbType);
        AddR("نوع الطرف:", cmbPartyType);
        AddR("اختر العميل/المورد:", cmbParty);
        AddR("أو اسم الجهة:", txtPartyManual);
        AddR("المبلغ:", txtAmt);
        AddR("طريقة الدفع:", cmbPm);
        AddR("اسم المحفظة:", txtWallet);
        AddR("رقم المرجع:", txtRef);
        AddR("البيان:", txtNotes);

        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(10) };
        var ok = ErpTheme.CreateButton("🧾 إصدار وطباعة", ErpTheme.Emerald, 140);
        var cancel = ErpTheme.CreateOutlineButton("إلغاء", ErpTheme.TextMuted, 90);
        ok.DialogResult = DialogResult.OK; cancel.DialogResult = DialogResult.Cancel;
        btns.Controls.AddRange(new Control[] { cancel, ok });

        dlg.Controls.Add(grid); dlg.Controls.Add(btns);
        if (dlg.ShowDialog() != DialogResult.OK) return;
        if (!double.TryParse(txtAmt.Text, out double amt) || amt <= 0) { ErpTheme.ShowError("أدخل مبلغاً صحيحاً."); return; }

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            string pType = cmbPartyType.SelectedIndex == 0 ? "customer" : cmbPartyType.SelectedIndex == 1 ? "supplier" : "general";
            int? pid = (cmbParty.SelectedItem as IdNameItem)?.Id;
            var created = await _accSvc.CreateVoucherAsync(
                cmbType.SelectedIndex == 1 ? "payment" : "receipt",
                pType, pid, txtPartyManual.Text, amt,
                cmbPm.SelectedIndex == 1 ? "wallet" : "cash", txtWallet.Text, txtRef.Text, txtNotes.Text);
            await LoadVouchersAsync();
            PrintAndExportService.PreviewVoucher(created, _session.CurrentStore);
        });
    }

    private async Task OpenAddAccountDialogAsync()
    {
        using var dlg = new Form
        {
            Text = "إضافة حساب محاسبي جديد",
            Size = new Size(400, 240),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            BackColor = Color.White,
            Font = ErpTheme.BodyFont,
        };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));

        var txtCode = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "مثلاً: 5109" };
        var txtName = new TextBox { Dock = DockStyle.Fill };
        var cmbType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        cmbType.Items.AddRange(new object[] { "asset - أصول", "liability - التزامات", "equity - حقوق ملكية", "revenue - إيرادات", "expense - مصروفات" });
        cmbType.SelectedIndex = 4;

        grid.Controls.Add(new Label { Text = "رمز الحساب:", AutoSize = true }); grid.Controls.Add(txtCode);
        grid.Controls.Add(new Label { Text = "اسم الحساب:", AutoSize = true }); grid.Controls.Add(txtName);
        grid.Controls.Add(new Label { Text = "التصنيف:", AutoSize = true }); grid.Controls.Add(cmbType);

        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(8) };
        var ok = ErpTheme.CreateButton("💾 حفظ", ErpTheme.Emerald, 100);
        var cancel = ErpTheme.CreateOutlineButton("إلغاء", ErpTheme.TextMuted, 90);
        ok.DialogResult = DialogResult.OK; cancel.DialogResult = DialogResult.Cancel;
        btns.Controls.AddRange(new Control[] { cancel, ok });

        dlg.Controls.Add(grid); dlg.Controls.Add(btns);
        if (dlg.ShowDialog() != DialogResult.OK) return;

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            string tCode = cmbType.Text.Split(' ')[0].Trim();
            await _accSvc.AddAccountAsync(txtCode.Text, txtName.Text, tCode);
            await LoadChartOfAccountsAsync();
        }, "تمت إضافة الحساب بنجاح.");
    }

    private async Task OpenManualJournalDialogAsync()
    {
        var accounts = await _accSvc.GetAccountsAsync();
        using var dlg = new Form
        {
            Text = "إنشاء قيد يومي يدوي مزدوج",
            Size = new Size(760, 480),
            StartPosition = FormStartPosition.CenterParent,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            BackColor = Color.White,
            Font = ErpTheme.BodyFont,
        };
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10) };
        var dtPicker = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Width = 115 };
        var txtDesc = new TextBox { Width = 380, PlaceholderText = "بيان القيد المحاسبي..." };
        top.Controls.AddRange(new Control[] { new Label { Text = "التاريخ:", AutoSize = true }, dtPicker, new Label { Text = "البيان:", AutoSize = true }, txtDesc });

        var entryGrid = new DataGridView
        {
            Dock = DockStyle.Fill,
            RightToLeft = RightToLeft.Yes,
            BackgroundColor = Color.White,
            AllowUserToAddRows = true,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            RowHeadersVisible = false,
        };
        var colAcc = new DataGridViewComboBoxColumn { HeaderText = "الحساب", FillWeight = 140 };
        foreach (var a in accounts) colAcc.Items.Add($"{a.Code} | {a.Name}");
        entryGrid.Columns.AddRange(
            colAcc,
            new DataGridViewTextBoxColumn { HeaderText = "مدين", FillWeight = 70 },
            new DataGridViewTextBoxColumn { HeaderText = "دائن", FillWeight = 70 },
            new DataGridViewTextBoxColumn { HeaderText = "ملاحظة", FillWeight = 110 }
        );
        entryGrid.Rows.Add(colAcc.Items.Count > 0 ? colAcc.Items[0] : "", "0", "0", "");
        entryGrid.Rows.Add(colAcc.Items.Count > 1 ? colAcc.Items[1] : "", "0", "0", "");

        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(10) };
        var ok = ErpTheme.CreateButton("💾 ترحيل القيد", ErpTheme.Emerald, 130);
        var cancel = ErpTheme.CreateOutlineButton("إلغاء", ErpTheme.TextMuted, 90);
        ok.DialogResult = DialogResult.OK; cancel.DialogResult = DialogResult.Cancel;
        btns.Controls.AddRange(new Control[] { cancel, ok });

        dlg.Controls.Add(entryGrid); dlg.Controls.Add(top); dlg.Controls.Add(btns);
        if (dlg.ShowDialog() != DialogResult.OK) return;

        var lines = new List<JournalLineInput>();
        foreach (DataGridViewRow row in entryGrid.Rows)
        {
            if (row.IsNewRow) continue;
            string rawAcc = Convert.ToString(row.Cells[0].Value) ?? "";
            string code = rawAcc.Split('|')[0].Trim();
            double.TryParse(Convert.ToString(row.Cells[1].Value), out double d);
            double.TryParse(Convert.ToString(row.Cells[2].Value), out double c);
            string memo = Convert.ToString(row.Cells[3].Value) ?? "";
            if (!string.IsNullOrEmpty(code) && (d > 0 || c > 0))
                lines.Add(new JournalLineInput { Code = code, Debit = d, Credit = c, Memo = memo });
        }

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _accSvc.AddManualJournalEntryAsync(dtPicker.Value.ToString("yyyy-MM-dd"), txtDesc.Text, lines);
            await LoadJournalEntriesAsync();
        }, "تم ترحيل القيد اليومي المزدوج بنجاح.");
    }

    private sealed record AccountItemWrap(string Code, string Name)
    {
        public override string ToString() => $"{Code} - {Name}";
    }

    private sealed record IdNameItem(int Id, string Label)
    {
        public override string ToString() => Label;
    }
}
