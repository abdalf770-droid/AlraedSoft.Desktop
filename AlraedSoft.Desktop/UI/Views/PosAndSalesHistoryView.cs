using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using AlraedSoft.Desktop.Data;
using AlraedSoft.Desktop.Models;
using AlraedSoft.Desktop.Services;
using AlraedSoft.Desktop.UI.Theme;

namespace AlraedSoft.Desktop.UI.Views;

public sealed class PosSalesView : UserControl
{
    private readonly SessionContext _session;
    private readonly PosSalesService _pos;

    private List<ItemRecord> _items = new();
    private List<CustomerRecord> _customers = new();
    private List<(int Id, string Name)> _employees = new();
    private readonly List<CartRow> _cart = new();
    private ItemRecord? _selectedItem;

    // Header actions
    private Button _btnParked = null!;

    // Right Column (Item Search + Digital Pricing Console)
    private TextBox _txtItemSearch = null!;
    private CheckBox _chkQuickScan = null!;
    private CheckBox _chkWholesale = null!;
    private DataGridView _gridCatalog = null!;

    private Label _lblDigiName = null!;
    private Label _lblDigiQty = null!;
    private Label _lblDigiCost = null!;
    private Label _lblDigiMin = null!;
    private Label _lblDigiAvg = null!;
    private Label _lblDigiMax = null!;
    private Button _btnWholesalePill = null!;
    private NumericUpDown _numQty = null!;
    private NumericUpDown _numPrice = null!;
    private Button _btnSubUnit = null!;
    private TextBox _txtSerialInput = null!;
    private Panel _pnlSerialInput = null!;
    private Label _lblPriceWarning = null!;

    // Left Column (Cart + Dark Summary Box + Checkout)
    private Label _lblCartCountBadge = null!;
    private DataGridView _gridCart = null!;
    private Label _lblGrossTotal = null!;
    private NumericUpDown _numDiscount = null!;
    private Label _lblTaxRow = null!;
    private Label _lblNetTotal = null!;
    private Label _lblSecondaryTotal = null!;
    private NumericUpDown _numTendered = null!;
    private Label _lblChangeDue = null!;

    private ComboBox _cmbWarehouseInline = null!;
    private ComboBox _cmbPayment = null!;
    private TextBox _txtWalletName = null!, _txtTransferRef = null!;
    private ComboBox _cmbCustomer = null!, _cmbEmployee = null!;
    private TextBox _txtNewCustName = null!, _txtNewCustPhone = null!;
    private Panel _pnlWallet = null!, _pnlEmployee = null!, _pnlNewCust = null!, _pnlLoyalty = null!;
    private NumericUpDown _numRedeemPts = null!;
    private Label _lblCustLoyalty = null!;
    private Button _btnSubmit = null!;
    private string _lastReceiptNumber = "";
    private bool _suppressWarehouseChange;

    public event Action<string>? NavigateRequested;

    private static string HeldInvoicesPath => Path.Combine(DbConfig.LocalDataFolder, "held_invoices.json");

    private sealed class CartRow
    {
        public int ItemId { get; set; }
        public string Name { get; set; } = "";
        public double Qty { get; set; }
        public double Price { get; set; }
        public string Serial { get; set; } = "";
        public string Unit { get; set; } = "";
        public double LineTotal => Math.Round(Qty * Price, 2);
    }

    public PosSalesView(SessionContext session, PosSalesService pos)
    {
        _session = session;
        _pos = pos;
        Dock = DockStyle.Fill;
        BackColor = ErpTheme.Canvas;
        Padding = new Padding(14, 10, 14, 10);
        RightToLeft = RightToLeft.Yes;
        BuildUi();
    }

    public void FocusSearchBox()
    {
        _txtItemSearch.Focus();
        _txtItemSearch.SelectAll();
    }

    private void BuildUi()
    {
        var st = _session.CurrentStore;

        // 1. Web-Identical Page Header Bar
        _btnParked = ErpTheme.CreateButton("الفواتير المعلقة ( 0 )", ErpTheme.Amber);
        var btnShift = ErpTheme.CreateOutlineButton("الوردية", ErpTheme.Navy);
        var btnHistory = ErpTheme.CreateOutlineButton("سجل المبيعات", ErpTheme.Navy);
        var btnDash = ErpTheme.CreateButton("الرئيسية", ErpTheme.Navy);

        _btnParked.Click += (_, _) => OpenParkedInvoicesModal();
        btnShift.Click += (_, _) => NavigateRequested?.Invoke("shifts");
        btnHistory.Click += (_, _) => NavigateRequested?.Invoke("sales_history");
        btnDash.Click += (_, _) => NavigateRequested?.Invoke("dashboard");

        var header = ErpTheme.CreatePageHeader(
            "نقطة البيع والفوترة الرقمية",
            $"نظام إدارة المتجر — {st.StoreName} ({st.BusinessTypeLabel})",
            "💳",
            btnDash, btnHistory, btnShift, _btnParked);

        // 2. Balanced 2-Column Workspace (52% Right Item/Console, 48% Left Cart/Summary)
        var mainGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
        };
        mainGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52f));
        mainGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));
        mainGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var rightCard = BuildRightItemConsoleCard();
        var leftCard = BuildLeftInvoiceCartCard();

        mainGrid.Controls.Add(rightCard, 0, 0);
        mainGrid.Controls.Add(leftCard, 1, 0);

        Controls.Add(mainGrid);
        Controls.Add(header);
    }

    private Panel BuildRightItemConsoleCard()
    {
        var st = _session.CurrentStore;
        var card = ErpTheme.CreateStyledCard(padding: new Padding(14));
        card.Dock = DockStyle.Fill;
        card.Margin = new Padding(0, 0, 6, 0);
        card.AutoScroll = true;

        // Header Row
        var hdr = new TableLayoutPanel { Dock = DockStyle.Top, Height = 34, ColumnCount = 2, RowCount = 1 };
        hdr.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 75f));
        hdr.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        hdr.Controls.Add(new Label { Text = "اختيار الصنف والتسعير", Dock = DockStyle.Fill, Font = ErpTheme.HeadingFont, ForeColor = ErpTheme.Navy, TextAlign = ContentAlignment.MiddleRight }, 0, 0);
        var curBadge = new Label
        {
            Text = st.Currency,
            AutoSize = true,
            BackColor = ErpTheme.SurfaceAlt,
            BorderStyle = BorderStyle.FixedSingle,
            ForeColor = ErpTheme.TextMuted,
            Font = ErpTheme.SmallFont,
            Padding = new Padding(8, 3, 8, 3),
            Dock = DockStyle.Left,
        };
        hdr.Controls.Add(curBadge, 1, 0);

        // Search Label + Toggles Row
        var searchLabelRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = false, Height = 30, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 6, 0, 2) };
        searchLabelRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52f));
        searchLabelRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));
        searchLabelRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        searchLabelRow.Controls.Add(new Label { Text = "بحث عن الصنف أو مسح الباركود (F2):", Dock = DockStyle.Fill, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Navy, TextAlign = ContentAlignment.MiddleRight }, 0, 0);

        var optsFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = false, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        _chkQuickScan = new CheckBox { Text = "إضافة فورية بالباركود", AutoSize = true, Font = ErpTheme.SmallFont, ForeColor = ErpTheme.TextMuted, Margin = new Padding(6, 4, 0, 0) };
        _chkWholesale = new CheckBox { Text = "سعر الجملة", AutoSize = true, Font = ErpTheme.SmallFont, ForeColor = ErpTheme.RoyalBlue, Margin = new Padding(6, 4, 0, 0) };
        _chkWholesale.CheckedChanged += (_, _) => { if (_selectedItem is not null) LoadItemIntoConsole(_selectedItem); };
        optsFlow.Controls.AddRange(new Control[] { _chkQuickScan, _chkWholesale });
        searchLabelRow.Controls.Add(optsFlow, 1, 0);

        // Highlighted Blue Search Box
        var searchBoxWrap = new Panel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(2), BackColor = ErpTheme.RoyalBlue, Margin = new Padding(0, 0, 0, 6) };
        _txtItemSearch = new TextBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = ErpTheme.SurfaceAlt,
            ForeColor = ErpTheme.Navy,
            Font = new Font(ErpTheme.BoldFont.FontFamily, 11.5f, FontStyle.Bold),
            PlaceholderText = "ابحث بالاسم أو الموديل أو رقم القطعة أو السيريال...",
        };
        _txtItemSearch.TextChanged += (_, _) => BindCatalogGrid();
        _txtItemSearch.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                HandleSearchEnter();
            }
        };
        searchBoxWrap.Controls.Add(_txtItemSearch);

        // Compact Interactive Item Match List
        var catalogWrap = new Panel { Dock = DockStyle.Top, Height = 152, Margin = new Padding(0, 0, 0, 8), BorderStyle = BorderStyle.FixedSingle };
        _gridCatalog = ErpTheme.CreateGrid();
        _gridCatalog.ColumnHeadersHeight = 28;
        _gridCatalog.RowTemplate.Height = 27;
        _gridCatalog.SelectionChanged += (_, _) => LoadSelectedGridRowIntoConsole();
        _gridCatalog.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
            {
                LoadSelectedGridRowIntoConsole();
                AddCurrentConsoleItemToCart();
            }
        };
        catalogWrap.Controls.Add(_gridCatalog);

        // Digital Console (#eef3f9 with #1b365d 3px top accent)
        var console = ErpTheme.CreateStyledCard(topAccent: ErpTheme.Navy, padding: new Padding(10));
        console.BackColor = Color.FromArgb(238, 243, 249);
        console.BorderColor = Color.FromArgb(182, 196, 214);
        console.Dock = DockStyle.Top;
        console.AutoSize = true;
        console.AutoSizeMode = AutoSizeMode.GrowOnly;
        console.Margin = new Padding(0, 0, 0, 8);

        var conHdr = new TableLayoutPanel { Dock = DockStyle.Top, Height = 28, ColumnCount = 2, RowCount = 1 };
        conHdr.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62f));
        conHdr.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38f));
        _lblDigiName = new Label { Text = "في انتظار اختيار صنف...", Dock = DockStyle.Fill, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Navy, TextAlign = ContentAlignment.MiddleRight };
        var hintTag = new Label
        {
            Text = "اضغط على أي سعر لاعتماده",
            AutoSize = true,
            BackColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            ForeColor = ErpTheme.TextMuted,
            Font = ErpTheme.SmallFont,
            Padding = new Padding(6, 2, 6, 2),
            Dock = DockStyle.Left,
        };
        conHdr.Controls.Add(_lblDigiName, 0, 0);
        conHdr.Controls.Add(hintTag, 1, 0);

        bool canViewCost = _session.CurrentUser?.IsStoreAdmin == true || _session.CurrentUser?.HasPermission("can_view_reports") == true;
        int colCount = canViewCost ? 5 : 4;
        var digiRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 76,
            ColumnCount = colCount,
            RowCount = 1,
            Margin = new Padding(0, 6, 0, 4),
        };
        for (int i = 0; i < colCount; i++) digiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / colCount));

        int cIdx = 0;
        digiRow.Controls.Add(MakeDigiBox("الكمية المتوفرة", "بالمخزن", ErpTheme.Emerald, out _lblDigiQty, null), cIdx++, 0);
        if (canViewCost)
            digiRow.Controls.Add(MakeDigiBox("سعر الشراء", "التكلفة", ErpTheme.TextMuted, out _lblDigiCost, null), cIdx++, 0);
        else
            _lblDigiCost = new Label();

        digiRow.Controls.Add(MakeDigiBox("أقل بيع", "انقر للاختيار", ErpTheme.Amber, out _lblDigiMin, () => ApplyConsolePrice(_selectedItem?.MinSellingPrice ?? 0)), cIdx++, 0);
        digiRow.Controls.Add(MakeDigiBox("متوسط بيع", "انقر للاختيار", ErpTheme.RoyalBlue, out _lblDigiAvg, () => ApplyConsolePrice(_selectedItem?.AvgSellingPrice ?? 0)), cIdx++, 0);
        digiRow.Controls.Add(MakeDigiBox("أعلى بيع", "انقر للاختيار", ErpTheme.Emerald, out _lblDigiMax, () => ApplyConsolePrice(_selectedItem?.MaxSellingPrice ?? _selectedItem?.CurrentPrice ?? 0)), cIdx++, 0);

        _btnWholesalePill = ErpTheme.CreateOutlineButton("سعر الجملة لهذا الصنف: 0.00 — انقر لاعتماده", ErpTheme.RoyalBlue, height: 26);
        _btnWholesalePill.Dock = DockStyle.Top;
        _btnWholesalePill.BackColor = Color.FromArgb(230, 239, 250);
        _btnWholesalePill.Visible = false;
        _btnWholesalePill.Click += (_, _) => { if (_selectedItem is not null && _selectedItem.WholesalePrice > 0) ApplyConsolePrice(_selectedItem.WholesalePrice); };

        console.Controls.Add(_btnWholesalePill);
        console.Controls.Add(digiRow);
        console.Controls.Add(conHdr);

        // Quantity & Approved Price Inputs Grid
        var inputsGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 60,
            ColumnCount = 2,
            RowCount = 2,
            Margin = new Padding(0, 4, 0, 6),
        };
        inputsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46f));
        inputsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54f));
        inputsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        inputsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));

        inputsGrid.Controls.Add(new Label { Text = "الكمية:", Dock = DockStyle.Fill, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Navy, TextAlign = ContentAlignment.MiddleRight }, 0, 0);
        inputsGrid.Controls.Add(new Label { Text = $"سعر البيع المعتمد ({st.Currency}):", Dock = DockStyle.Fill, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Navy, TextAlign = ContentAlignment.MiddleRight }, 1, 0);

        var qtyWrap = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = false, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        _numQty = new NumericUpDown
        {
            Width = 105,
            Minimum = st.EnableFractions ? 0.01m : 1m,
            Maximum = 999999m,
            DecimalPlaces = st.EnableFractions ? 2 : 0,
            Value = 1m,
            Font = new Font(ErpTheme.BoldFont.FontFamily, 11f, FontStyle.Bold),
        };
        _btnSubUnit = ErpTheme.CreateOutlineButton("💊 تجزئة", ErpTheme.Emerald, height: 28);
        _btnSubUnit.Visible = false;
        _btnSubUnit.Click += (_, _) => AddCurrentConsoleItemToCart(subUnit: true);
        qtyWrap.Controls.AddRange(new Control[] { _numQty, _btnSubUnit });

        _numPrice = new NumericUpDown
        {
            Dock = DockStyle.Top,
            Minimum = 0m,
            Maximum = 99999999m,
            DecimalPlaces = 2,
            Value = 0m,
            Font = new Font(ErpTheme.BoldFont.FontFamily, 11f, FontStyle.Bold),
        };
        _numPrice.ValueChanged += (_, _) => CheckPriceWarning();

        inputsGrid.Controls.Add(qtyWrap, 0, 1);
        inputsGrid.Controls.Add(_numPrice, 1, 1);

        _lblPriceWarning = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Visible = false,
            Font = ErpTheme.SmallFont,
            ForeColor = ErpTheme.Crimson,
            Padding = new Padding(4, 2, 4, 4),
        };

        _pnlSerialInput = new Panel { Dock = DockStyle.Top, Height = 54, Visible = st.EnableSerial };
        _pnlSerialInput.Controls.Add(_txtSerialInput = new TextBox { Dock = DockStyle.Top, Font = ErpTheme.BodyFont, PlaceholderText = "أدخل السيريال أو مدة الضمان (اختياري)" });
        _pnlSerialInput.Controls.Add(new Label { Text = "الرقم التسلسلي / الضمان:", Dock = DockStyle.Top, Height = 22, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Navy });

        // Primary Add-to-Invoice Button
        var btnAddCart = ErpTheme.CreateButton("إضافة الصنف إلى الفاتورة (Enter)", ErpTheme.RoyalBlue, height: 42);
        btnAddCart.Dock = DockStyle.Top;
        btnAddCart.Click += (_, _) => AddCurrentConsoleItemToCart();

        // Dock=Top controls MUST be added in reverse bottom-to-top order in WinForms
        card.Controls.Add(btnAddCart);
        card.Controls.Add(_pnlSerialInput);
        card.Controls.Add(_lblPriceWarning);
        card.Controls.Add(inputsGrid);
        card.Controls.Add(console);
        card.Controls.Add(catalogWrap);
        card.Controls.Add(searchBoxWrap);
        card.Controls.Add(searchLabelRow);
        card.Controls.Add(hdr);

        return card;
    }

    private Panel BuildLeftInvoiceCartCard()
    {
        var st = _session.CurrentStore;
        var card = ErpTheme.CreateStyledCard(padding: new Padding(14));
        card.Dock = DockStyle.Fill;
        card.Margin = new Padding(6, 0, 0, 0);
        card.AutoScroll = true;

        // Header Row (Zero Overlap: fixed height TableLayoutPanel)
        var hdr = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = false, Height = 36, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 6) };
        hdr.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52f));
        hdr.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));
        hdr.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        hdr.Controls.Add(new Label { Text = "تفاصيل الفاتورة الحالية", Dock = DockStyle.Fill, Font = ErpTheme.HeadingFont, ForeColor = ErpTheme.Navy, TextAlign = ContentAlignment.MiddleRight }, 0, 0);

        var hdrLeft = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = false, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        var btnClear = ErpTheme.CreateOutlineButton("تفريغ", ErpTheme.Crimson, height: 27);
        btnClear.Click += (_, _) => { _cart.Clear(); RefreshCartDisplay(); };
        _lblCartCountBadge = new Label
        {
            Text = "0 أصناف",
            AutoSize = true,
            BackColor = Color.FromArgb(239, 246, 255),
            BorderStyle = BorderStyle.FixedSingle,
            ForeColor = ErpTheme.RoyalBlue,
            Font = ErpTheme.SmallFont,
            Padding = new Padding(8, 4, 8, 4),
            Margin = new Padding(4, 2, 4, 0),
        };
        hdrLeft.Controls.AddRange(new Control[] { btnClear, _lblCartCountBadge });
        hdr.Controls.Add(hdrLeft, 1, 0);

        // Cart Grid
        var cartWrap = new Panel { Dock = DockStyle.Top, Height = 165, Margin = new Padding(0, 0, 0, 10), BorderStyle = BorderStyle.FixedSingle };
        _gridCart = ErpTheme.CreateGrid();
        _gridCart.ReadOnly = false;
        _gridCart.ColumnHeadersHeight = 30;
        _gridCart.RowTemplate.Height = 28;
        _gridCart.CellEndEdit += (_, e) => OnCartCellEdited(e.RowIndex, e.ColumnIndex);
        _gridCart.CellContentClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _gridCart.Columns[e.ColumnIndex].Name == "colDel")
            {
                _cart.RemoveAt(e.RowIndex);
                RefreshCartDisplay();
            }
        };
        cartWrap.Controls.Add(_gridCart);

        // Dark Navy Summary Box (Exact Web #1b365d twin)
        var summaryBox = new Panel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowOnly,
            BackColor = ErpTheme.Navy,
            Padding = new Padding(14, 12, 14, 12),
            Margin = new Padding(0, 0, 0, 10),
        };

        var sumTable = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            BackColor = Color.Transparent,
        };
        sumTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54f));
        sumTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46f));

        // Row 0: Gross Total
        sumTable.Controls.Add(new Label { Text = "إجمالي الأصناف قبل الخصم:", AutoSize = true, ForeColor = Color.FromArgb(226, 232, 240), Font = ErpTheme.BodyFont, Margin = new Padding(0, 3, 0, 6) }, 0, 0);
        _lblGrossTotal = new Label { Text = $"0.00 {st.Currency}", Dock = DockStyle.Fill, ForeColor = Color.White, Font = ErpTheme.BoldFont, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 3, 0, 6) };
        sumTable.Controls.Add(_lblGrossTotal, 1, 0);

        // Row 1: Discount
        sumTable.Controls.Add(new Label { Text = $"الخصم ({st.Currency}):", AutoSize = true, ForeColor = Color.FromArgb(251, 191, 36), Font = ErpTheme.BoldFont, Margin = new Padding(0, 4, 0, 6) }, 0, 1);
        _numDiscount = new NumericUpDown
        {
            Dock = DockStyle.Left,
            Width = 125,
            Maximum = 99999999m,
            DecimalPlaces = 2,
            BackColor = ErpTheme.NavySoft,
            ForeColor = Color.FromArgb(253, 230, 138),
            Font = ErpTheme.BoldFont,
        };
        _numDiscount.ValueChanged += (_, _) => UpdateTotalsSummary();
        sumTable.Controls.Add(_numDiscount, 1, 1);

        // Row 2: Tax
        sumTable.Controls.Add(new Label { Text = st.TaxEnabled ? $"ضريبة القيمة المضافة ({st.TaxRate:0.##}%):" : "الضريبة:", AutoSize = true, ForeColor = Color.FromArgb(147, 197, 253), Font = ErpTheme.SmallFont, Margin = new Padding(0, 2, 0, 6) }, 0, 2);
        _lblTaxRow = new Label { Text = st.TaxEnabled ? $"0.00 {st.Currency}" : "معفاة", Dock = DockStyle.Fill, ForeColor = Color.FromArgb(147, 197, 253), Font = ErpTheme.SmallFont, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 2, 0, 6) };
        sumTable.Controls.Add(_lblTaxRow, 1, 2);

        // Row 3: Big Net Total
        sumTable.Controls.Add(new Label { Text = "الصافي المطلوب:", AutoSize = true, ForeColor = Color.FromArgb(167, 243, 208), Font = ErpTheme.HeadingFont, Margin = new Padding(0, 8, 0, 4) }, 0, 3);
        _lblNetTotal = new Label { Text = $"0.00 {st.Currency}", Dock = DockStyle.Fill, ForeColor = Color.FromArgb(167, 243, 208), Font = new Font(ErpTheme.BoldFont.FontFamily, 16f, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 4, 0, 4) };
        sumTable.Controls.Add(_lblNetTotal, 1, 3);

        // Row 4: Secondary Currency
        _lblSecondaryTotal = new Label { Text = "", AutoSize = true, ForeColor = Color.FromArgb(148, 163, 184), Font = ErpTheme.SmallFont, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        sumTable.Controls.Add(new Label { Text = "", AutoSize = true }, 0, 4);
        sumTable.Controls.Add(_lblSecondaryTotal, 1, 4);

        // Row 5: Cash Tendered
        sumTable.Controls.Add(new Label { Text = "المبلغ المستلم من العميل:", AutoSize = true, ForeColor = Color.FromArgb(203, 213, 225), Font = ErpTheme.SmallFont, Margin = new Padding(0, 8, 0, 4) }, 0, 5);
        _numTendered = new NumericUpDown
        {
            Dock = DockStyle.Left,
            Width = 125,
            Maximum = 999999999m,
            DecimalPlaces = 2,
            BackColor = ErpTheme.NavySoft,
            ForeColor = Color.White,
            Font = ErpTheme.BoldFont,
        };
        _numTendered.ValueChanged += (_, _) => UpdateTotalsSummary();
        sumTable.Controls.Add(_numTendered, 1, 5);

        // Row 6: Change Due
        sumTable.Controls.Add(new Label { Text = "الباقي للعميل:", AutoSize = true, ForeColor = Color.FromArgb(226, 232, 240), Font = ErpTheme.SmallFont, Margin = new Padding(0, 4, 0, 2) }, 0, 6);
        _lblChangeDue = new Label { Text = $"0.00 {st.Currency}", Dock = DockStyle.Fill, ForeColor = Color.FromArgb(52, 211, 153), Font = ErpTheme.BoldFont, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 4, 0, 2) };
        sumTable.Controls.Add(_lblChangeDue, 1, 6);

        summaryBox.Controls.Add(sumTable);

        // 2-Column Selectors: Warehouse + Payment Method
        var selGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, 8),
        };
        selGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));
        selGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52f));

        selGrid.Controls.Add(new Label { Text = "الصرف من مستودع:", AutoSize = true, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Navy, Margin = new Padding(2, 0, 2, 3) }, 0, 0);
        selGrid.Controls.Add(new Label { Text = "طريقة السداد:", AutoSize = true, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Navy, Margin = new Padding(2, 0, 2, 3) }, 1, 0);

        _cmbWarehouseInline = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, Font = ErpTheme.BodyFont };
        _cmbWarehouseInline.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressWarehouseChange) return;
            if (_cmbWarehouseInline.SelectedItem is Opt o && int.TryParse(o.Key, out int wid))
                _session.SetActiveWarehouse(wid);
        };

        _cmbPayment = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, Font = ErpTheme.BodyFont };
        _cmbPayment.Items.AddRange(new object[]
        {
            new Opt("cash", "نقد (كاش — الدرج)"),
            new Opt("wallet", "محفظة إلكترونية / حوالة"),
            new Opt("credit", "دين / آجل على العميل"),
            new Opt("employee_advance", "سحب بضاعة على حساب موظف"),
        });
        _cmbPayment.SelectedIndex = 0;
        _cmbPayment.SelectedIndexChanged += (_, _) => TogglePaymentPanels();

        selGrid.Controls.Add(_cmbWarehouseInline, 0, 1);
        selGrid.Controls.Add(_cmbPayment, 1, 1);

        // Conditional Panels: Wallet, Employee Advance, Customer, New Customer, Loyalty
        _pnlWallet = ErpTheme.CreateStyledCard(rightAccent: ErpTheme.Indigo, padding: new Padding(8));
        _pnlWallet.BackColor = ErpTheme.IndigoBg;
        _pnlWallet.Dock = DockStyle.Top;
        _pnlWallet.AutoSize = true;
        _pnlWallet.Visible = false;
        _pnlWallet.Margin = new Padding(0, 0, 0, 6);
        var wFlow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = true };
        _txtWalletName = new TextBox { Width = 140, PlaceholderText = "مثال: جيب / كريمي / حوالة" };
        _txtTransferRef = new TextBox { Width = 140, PlaceholderText = "رقم الإشعار أو المرجع" };
        wFlow.Controls.AddRange(new Control[]
        {
            new Label { Text = "المحفظة:", AutoSize = true, Font = ErpTheme.BoldFont, Margin = new Padding(4, 6, 4, 0) }, _txtWalletName,
            new Label { Text = "المرجع:", AutoSize = true, Font = ErpTheme.BoldFont, Margin = new Padding(6, 6, 4, 0) }, _txtTransferRef
        });
        _pnlWallet.Controls.Add(wFlow);

        _pnlEmployee = ErpTheme.CreateStyledCard(rightAccent: ErpTheme.Amber, padding: new Padding(8));
        _pnlEmployee.BackColor = ErpTheme.WarnBg;
        _pnlEmployee.Dock = DockStyle.Top;
        _pnlEmployee.AutoSize = true;
        _pnlEmployee.Visible = false;
        _pnlEmployee.Margin = new Padding(0, 0, 0, 6);
        var eFlow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = true };
        _cmbEmployee = new ComboBox { Width = 230, DropDownStyle = ComboBoxStyle.DropDownList };
        eFlow.Controls.AddRange(new Control[] { new Label { Text = "الموظف المستلم:", AutoSize = true, Font = ErpTheme.BoldFont, Margin = new Padding(4, 6, 4, 0) }, _cmbEmployee });
        _pnlEmployee.Controls.Add(eFlow);

        var custWrap = new Panel { Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
        _cmbCustomer = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList, Font = ErpTheme.BodyFont };
        _cmbCustomer.SelectedIndexChanged += (_, _) => TogglePaymentPanels();
        custWrap.Controls.Add(_cmbCustomer);
        custWrap.Controls.Add(new Label { Text = "اختيار العميل (اختياري للنقدي والمحفظة — إلزامي للآجل):", Dock = DockStyle.Top, Height = 22, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Navy });

        _pnlNewCust = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Visible = false, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 2, 0, 6) };
        _txtNewCustName = new TextBox { Width = 170, PlaceholderText = "اسم العميل الجديد" };
        _txtNewCustPhone = new TextBox { Width = 135, PlaceholderText = "رقم الهاتف" };
        _pnlNewCust.Controls.AddRange(new Control[] { _txtNewCustName, _txtNewCustPhone });

        _pnlLoyalty = ErpTheme.CreateStyledCard(rightAccent: Color.FromArgb(219, 39, 119), padding: new Padding(8));
        _pnlLoyalty.BackColor = Color.FromArgb(253, 242, 248);
        _pnlLoyalty.Dock = DockStyle.Top;
        _pnlLoyalty.AutoSize = true;
        _pnlLoyalty.Visible = false;
        _pnlLoyalty.Margin = new Padding(0, 0, 0, 6);
        var loyFlow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = true };
        _lblCustLoyalty = new Label { Text = "نقاطه: 0", AutoSize = true, ForeColor = Color.FromArgb(157, 23, 77), Font = ErpTheme.BoldFont, Margin = new Padding(6, 6, 4, 0) };
        _numRedeemPts = new NumericUpDown { Width = 90, Maximum = 999999, DecimalPlaces = 2 };
        _numRedeemPts.ValueChanged += (_, _) => UpdateTotalsSummary();
        loyFlow.Controls.AddRange(new Control[] { _lblCustLoyalty, new Label { Text = "استبدال نقاط:", AutoSize = true, Margin = new Padding(4, 6, 4, 0) }, _numRedeemPts });
        _pnlLoyalty.Controls.Add(loyFlow);

        // Action Submit Row
        var actionsGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 46,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0, 4, 0, 2),
        };
        actionsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));
        actionsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24f));
        actionsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28f));

        _btnSubmit = ErpTheme.CreateButton("اعتماد وترحيل الفاتورة (F9)", ErpTheme.Emerald, height: 40);
        _btnSubmit.Dock = DockStyle.Fill;
        var btnHold = ErpTheme.CreateOutlineButton("تعليق (F6)", ErpTheme.Navy, height: 40);
        btnHold.Dock = DockStyle.Fill;
        var btnPrintLast = ErpTheme.CreateOutlineButton("🖨️ آخر فاتورة", ErpTheme.RoyalBlue, height: 40);
        btnPrintLast.Dock = DockStyle.Fill;

        _btnSubmit.Click += async (_, _) => await SubmitSaleAsync();
        btnHold.Click += (_, _) => HoldCurrentInvoice();
        btnPrintLast.Click += async (_, _) => await PreviewLastReceiptAsync(ReceiptPaperFormat.Thermal80mm);

        actionsGrid.Controls.Add(_btnSubmit, 0, 0);
        actionsGrid.Controls.Add(btnHold, 1, 0);
        actionsGrid.Controls.Add(btnPrintLast, 2, 0);

        // Add bottom-to-top for Dock=Top
        card.Controls.Add(actionsGrid);
        card.Controls.Add(_pnlLoyalty);
        card.Controls.Add(_pnlNewCust);
        card.Controls.Add(custWrap);
        card.Controls.Add(_pnlEmployee);
        card.Controls.Add(_pnlWallet);
        card.Controls.Add(selGrid);
        card.Controls.Add(summaryBox);
        card.Controls.Add(cartWrap);
        card.Controls.Add(hdr);

        return card;
    }

    private Panel MakeDigiBox(string title, string sub, Color numColor, out Label valueLabel, Action? onClick)
    {
        var box = new CardPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            BorderColor = Color.FromArgb(199, 212, 228),
            Margin = new Padding(3),
            Padding = new Padding(4),
            Cursor = onClick is null ? Cursors.Default : Cursors.Hand,
        };
        var lTitle = new Label { Text = title, Dock = DockStyle.Top, Height = 18, AutoEllipsis = true, Font = ErpTheme.SmallFont, ForeColor = ErpTheme.TextMuted, TextAlign = ContentAlignment.MiddleCenter };
        valueLabel = new Label { Text = "0.00", Dock = DockStyle.Fill, AutoEllipsis = true, Font = new Font(ErpTheme.BoldFont.FontFamily, 11.5f, FontStyle.Bold), ForeColor = numColor, TextAlign = ContentAlignment.MiddleCenter };
        var lSub = new Label { Text = sub, Dock = DockStyle.Bottom, Height = 16, AutoEllipsis = true, Font = new Font(ErpTheme.SmallFont.FontFamily, 7.5f), ForeColor = ErpTheme.TextSoft, TextAlign = ContentAlignment.MiddleCenter };

        if (onClick is not null)
        {
            void Hover(bool enter) => box.BackColor = enter ? Color.FromArgb(240, 247, 255) : Color.White;
            foreach (Control c in new Control[] { box, lTitle, valueLabel, lSub })
            {
                c.Click += (_, _) => onClick();
                c.MouseEnter += (_, _) => Hover(true);
                c.MouseLeave += (_, _) => Hover(false);
            }
        }

        box.Controls.Add(valueLabel);
        box.Controls.Add(lTitle);
        box.Controls.Add(lSub);
        return box;
    }

    public async Task RefreshDataAsync()
    {
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var data = await _pos.GetPosInitDataAsync();
            _items = data.Items;
            _customers = data.Customers;
            _employees = data.Employees;

            _suppressWarehouseChange = true;
            _cmbWarehouseInline.Items.Clear();
            int whSel = 0;
            for (int i = 0; i < _session.StoreWarehouses.Count; i++)
            {
                var w = _session.StoreWarehouses[i];
                _cmbWarehouseInline.Items.Add(new Opt(w.Id.ToString(), w.Name));
                if (w.Id == _session.ActiveWarehouseId) whSel = i;
            }
            if (_cmbWarehouseInline.Items.Count > 0) _cmbWarehouseInline.SelectedIndex = whSel;
            _suppressWarehouseChange = false;

            _cmbCustomer.Items.Clear();
            _cmbCustomer.Items.Add(new Opt("none", "-- عميل عابر (بدون ربط أو نقاط) --"));
            _cmbCustomer.Items.Add(new Opt("new", "+ تسجيل عميل جديد"));
            foreach (var c in _customers)
                _cmbCustomer.Items.Add(new Opt(c.Id.ToString(), $"{c.Name} ({c.Phone}) — دين: {c.TotalDebt:N0}"));
            _cmbCustomer.SelectedIndex = 0;

            _cmbEmployee.Items.Clear();
            foreach (var e in _employees)
                _cmbEmployee.Items.Add(new Opt(e.Id.ToString(), e.Name));
            if (_cmbEmployee.Items.Count > 0) _cmbEmployee.SelectedIndex = 0;

            UpdateParkedBadge();
            BindCatalogGrid();
            RefreshCartDisplay();
            TogglePaymentPanels();
        });
    }

    private void UpdateParkedBadge()
    {
        int cnt = LoadHeldList().Count;
        _btnParked.Text = $"الفواتير المعلقة ( {cnt} )";
    }

    private void BindCatalogGrid()
    {
        string q = _txtItemSearch.Text.Trim();
        var filtered = _items.Where(i =>
            string.IsNullOrEmpty(q) ||
            i.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            i.SerialNumber.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            i.Model.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            i.PartNumber.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(120).ToList();

        var dt = new DataTable();
        dt.Columns.Add("ID", typeof(int));
        dt.Columns.Add("الصنف");
        dt.Columns.Add("السعر");
        dt.Columns.Add("المتوفر");
        dt.Columns.Add("الوحدة");
        dt.Columns.Add("باركود / موديل");

        foreach (var it in filtered)
            dt.Rows.Add(it.Id, it.Name, it.CurrentPrice.ToString("N2"), it.Quantity.ToString("0.##"), it.UnitName,
                !string.IsNullOrWhiteSpace(it.SerialNumber) ? it.SerialNumber : it.Model);

        _gridCatalog.DataSource = dt;
        if (_gridCatalog.Columns.Contains("ID")) _gridCatalog.Columns["ID"]!.Visible = false;
    }

    private void LoadSelectedGridRowIntoConsole()
    {
        if (_gridCatalog.SelectedRows.Count == 0) return;
        object? val = _gridCatalog.SelectedRows[0].Cells["ID"].Value;
        if (val is null || val == DBNull.Value) return;
        int id = Convert.ToInt32(val);
        var it = _items.FirstOrDefault(x => x.Id == id);
        if (it is not null) LoadItemIntoConsole(it);
    }

    private void LoadItemIntoConsole(ItemRecord it)
    {
        _selectedItem = it;
        _lblDigiName.Text = $"{it.Name} ({it.UnitName})";
        _lblDigiQty.Text = it.Quantity.ToString("0.##");
        _lblDigiQty.ForeColor = it.Quantity <= 1 ? ErpTheme.Crimson : (it.Quantity < 5 ? ErpTheme.Amber : ErpTheme.Emerald);
        _lblDigiCost.Text = it.PurchasePrice.ToString("N2");
        _lblDigiMin.Text = (it.MinSellingPrice > 0 ? it.MinSellingPrice : it.CurrentPrice).ToString("N2");
        _lblDigiAvg.Text = (it.AvgSellingPrice > 0 ? it.AvgSellingPrice : it.CurrentPrice).ToString("N2");
        _lblDigiMax.Text = (it.MaxSellingPrice > 0 ? it.MaxSellingPrice : it.CurrentPrice).ToString("N2");

        if (it.WholesalePrice > 0)
        {
            _btnWholesalePill.Visible = true;
            _btnWholesalePill.Text = $"سعر الجملة لهذا الصنف: {it.WholesalePrice:N2} — انقر لاعتماده";
        }
        else
        {
            _btnWholesalePill.Visible = false;
        }

        _btnSubUnit.Visible = it.SubUnitsPerUnit > 1;
        if (_btnSubUnit.Visible)
            _btnSubUnit.Text = $"💊 {(string.IsNullOrWhiteSpace(it.SubUnitName) ? "تجزئة" : it.SubUnitName)} (1/{it.SubUnitsPerUnit})";

        double targetPrice = _chkWholesale.Checked && it.WholesalePrice > 0 ? it.WholesalePrice : it.CurrentPrice;
        ApplyConsolePrice(targetPrice);
        if (_pnlSerialInput.Visible) _txtSerialInput.Text = it.SerialNumber;
    }

    private void ApplyConsolePrice(double price)
    {
        if (price < 0) price = 0;
        _numPrice.Value = Math.Min(_numPrice.Maximum, (decimal)Math.Round(price, 2));
        CheckPriceWarning();
    }

    private void CheckPriceWarning()
    {
        if (_selectedItem is null) { _lblPriceWarning.Visible = false; return; }
        double p = (double)_numPrice.Value;
        if (_selectedItem.PurchasePrice > 0 && p < _selectedItem.PurchasePrice)
        {
            _lblPriceWarning.Visible = true;
            _lblPriceWarning.ForeColor = ErpTheme.Crimson;
            _lblPriceWarning.Text = "⚠️ تنبيه: سعر البيع أقل من سعر الشراء (التكلفة)!";
        }
        else if (_selectedItem.MinSellingPrice > 0 && p < _selectedItem.MinSellingPrice)
        {
            _lblPriceWarning.Visible = true;
            _lblPriceWarning.ForeColor = ErpTheme.Amber;
            _lblPriceWarning.Text = "⚠️ تنبيه: السعر أقل من الحد الأدنى المعتمد للبيع.";
        }
        else
        {
            _lblPriceWarning.Visible = false;
        }
    }

    private void HandleSearchEnter()
    {
        string q = _txtItemSearch.Text.Trim();
        var exactBarcode = _items.FirstOrDefault(i =>
            !string.IsNullOrEmpty(q) &&
            (string.Equals(i.SerialNumber, q, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(i.PartNumber, q, StringComparison.OrdinalIgnoreCase)));

        if (exactBarcode is not null)
        {
            LoadItemIntoConsole(exactBarcode);
            AddCurrentConsoleItemToCart();
            _txtItemSearch.SelectAll();
            return;
        }

        if (_chkQuickScan.Checked && _gridCatalog.Rows.Count > 0)
        {
            _gridCatalog.Rows[0].Selected = true;
            LoadSelectedGridRowIntoConsole();
            AddCurrentConsoleItemToCart();
            _txtItemSearch.SelectAll();
        }
        else if (_selectedItem is not null)
        {
            AddCurrentConsoleItemToCart();
        }
        else if (_gridCatalog.Rows.Count > 0)
        {
            _gridCatalog.Rows[0].Selected = true;
            LoadSelectedGridRowIntoConsole();
            AddCurrentConsoleItemToCart();
        }
    }

    private void AddCurrentConsoleItemToCart(bool subUnit = false)
    {
        if (_selectedItem is null)
        {
            if (_gridCatalog.Rows.Count > 0)
            {
                _gridCatalog.Rows[0].Selected = true;
                LoadSelectedGridRowIntoConsole();
            }
            if (_selectedItem is null)
            {
                ErpTheme.ShowError("اختر صنفاً أولاً لإضافته إلى الفاتورة.");
                return;
            }
        }

        var it = _selectedItem;
        double qty = (double)_numQty.Value;
        double price = (double)_numPrice.Value;
        if (price <= 0) price = it.CurrentPrice;

        string unitLbl = it.UnitName;
        if (subUnit && it.SubUnitsPerUnit > 1)
        {
            qty = Math.Round(1.0 / it.SubUnitsPerUnit, 4);
            unitLbl = string.IsNullOrWhiteSpace(it.SubUnitName) ? "تجزئة" : it.SubUnitName;
        }

        string serial = _pnlSerialInput.Visible ? _txtSerialInput.Text.Trim() : it.SerialNumber;
        var existing = _cart.FirstOrDefault(c => c.ItemId == it.Id && Math.Abs(c.Price - price) < 0.005 && c.Unit == unitLbl);
        if (existing is not null)
            existing.Qty = Math.Round(existing.Qty + qty, 4);
        else
            _cart.Add(new CartRow { ItemId = it.Id, Name = it.Name, Qty = qty, Price = price, Serial = serial, Unit = unitLbl });

        _numQty.Value = 1;
        RefreshCartDisplay();
        _txtItemSearch.Focus();
    }

    private void RefreshCartDisplay()
    {
        _gridCart.Columns.Clear();
        _gridCart.DataSource = null;

        _gridCart.Columns.Add(new DataGridViewTextBoxColumn { Name = "colName", HeaderText = "الصنف", ReadOnly = true, FillWeight = 135 });
        if (_session.CurrentStore.EnableSerial)
            _gridCart.Columns.Add(new DataGridViewTextBoxColumn { Name = "colSerial", HeaderText = "السيريال", FillWeight = 80 });
        _gridCart.Columns.Add(new DataGridViewTextBoxColumn { Name = "colQty", HeaderText = "الكمية", FillWeight = 55 });
        _gridCart.Columns.Add(new DataGridViewTextBoxColumn { Name = "colPrice", HeaderText = "السعر", FillWeight = 65 });
        _gridCart.Columns.Add(new DataGridViewTextBoxColumn { Name = "colTot", HeaderText = "الإجمالي", ReadOnly = true, FillWeight = 75 });
        _gridCart.Columns.Add(new DataGridViewButtonColumn { Name = "colDel", HeaderText = "حذف", Text = "✖", UseColumnTextForButtonValue = true, Width = 46, FillWeight = 36 });

        foreach (var c in _cart)
        {
            if (_session.CurrentStore.EnableSerial)
                _gridCart.Rows.Add($"{c.Name} ({c.Unit})", c.Serial, c.Qty, c.Price, c.LineTotal.ToString("N2"));
            else
                _gridCart.Rows.Add($"{c.Name} ({c.Unit})", c.Qty, c.Price, c.LineTotal.ToString("N2"));
        }

        _lblCartCountBadge.Text = $"{_cart.Count} أصناف";
        UpdateTotalsSummary();
    }

    private void OnCartCellEdited(int rowIdx, int colIdx)
    {
        if (rowIdx < 0 || rowIdx >= _cart.Count) return;
        var row = _cart[rowIdx];
        var colName = _gridCart.Columns[colIdx].Name;
        var raw = Convert.ToString(_gridCart.Rows[rowIdx].Cells[colIdx].Value) ?? "";

        if (colName == "colQty" && double.TryParse(raw, out var q) && q > 0)
            row.Qty = Math.Round(q, 4);
        else if (colName == "colPrice" && double.TryParse(raw, out var p) && p > 0)
            row.Price = Math.Round(p, 2);
        else if (colName == "colSerial")
            row.Serial = raw.Trim();

        _gridCart.Rows[rowIdx].Cells["colTot"].Value = row.LineTotal.ToString("N2");
        UpdateTotalsSummary();
    }

    private void TogglePaymentPanels()
    {
        string pt = (_cmbPayment.SelectedItem as Opt)?.Key ?? "cash";
        string cKey = (_cmbCustomer.SelectedItem as Opt)?.Key ?? "none";

        _pnlWallet.Visible = pt == "wallet";
        _pnlEmployee.Visible = pt == "employee_advance";
        _pnlNewCust.Visible = cKey == "new";

        bool showLoyalty = _session.CurrentStore.LoyaltyEnabled && int.TryParse(cKey, out _) && pt is "cash" or "wallet" or "credit";
        _pnlLoyalty.Visible = showLoyalty;
        if (showLoyalty && int.TryParse(cKey, out int cIdParsed))
        {
            var c = _customers.FirstOrDefault(x => x.Id == cIdParsed);
            _lblCustLoyalty.Text = $"نقاطه المتاحة: {(c?.LoyaltyPoints ?? 0):N1}";
            _numRedeemPts.Maximum = (decimal)Math.Max(0, c?.LoyaltyPoints ?? 0);
        }
        else
        {
            _numRedeemPts.Value = 0;
        }
        UpdateTotalsSummary();
    }

    private void UpdateTotalsSummary()
    {
        double sub = _cart.Sum(c => c.LineTotal);
        double disc = Math.Min(sub, (double)_numDiscount.Value + (double)_numRedeemPts.Value * _session.CurrentStore.LoyaltyPointValue);
        double taxable = Math.Max(0, sub - disc);
        double tax = _session.CurrentStore.TaxEnabled && _session.CurrentStore.TaxRate > 0
            ? Math.Round(taxable * (_session.CurrentStore.TaxRate / 100.0), 2)
            : 0;
        double grand = Math.Round(taxable + tax, 2);
        string cur = _session.CurrentStore.Currency;

        _lblGrossTotal.Text = $"{sub:N2} {cur}";
        _lblTaxRow.Text = _session.CurrentStore.TaxEnabled ? $"{tax:N2} {cur}" : "معفاة";
        _lblNetTotal.Text = $"{grand:N2} {cur}";

        if (!string.IsNullOrWhiteSpace(_session.CurrentStore.SecondaryCurrency) && _session.CurrentStore.ExchangeRate > 0)
            _lblSecondaryTotal.Text = $"المعادل: {grand / _session.CurrentStore.ExchangeRate:N2} {_session.CurrentStore.SecondaryCurrency}";
        else
            _lblSecondaryTotal.Text = "";

        double tendered = (double)_numTendered.Value;
        double change = tendered > 0 ? Math.Max(0, Math.Round(tendered - grand, 2)) : 0;
        _lblChangeDue.Text = $"{change:N2} {cur}";
    }

    public async Task SubmitSaleAsync()
    {
        if (_cart.Count == 0)
        {
            ErpTheme.ShowError("السلة فارغة؛ أضف صنفاً قبل حفظ الفاتورة.");
            return;
        }

        string pt = (_cmbPayment.SelectedItem as Opt)?.Key ?? "cash";
        string cKey = (_cmbCustomer.SelectedItem as Opt)?.Key ?? "none";
        int? empId = int.TryParse((_cmbEmployee.SelectedItem as Opt)?.Key, out int eid) ? eid : null;

        var req = new SaleSubmissionRequest
        {
            CartLines = _cart.Select(c => new CartLineRequest { ItemId = c.ItemId, Quantity = c.Qty, Price = c.Price, SerialNumber = c.Serial, ItemName = c.Name }).ToList(),
            PaymentType = pt,
            WalletName = _txtWalletName.Text,
            TransferRef = _txtTransferRef.Text,
            EmployeeUserId = empId,
            CustomerChoice = cKey,
            NewCustomerName = _txtNewCustName.Text,
            NewCustomerPhone = _txtNewCustPhone.Text,
            Discount = (double)_numDiscount.Value,
            RedeemPoints = (double)_numRedeemPts.Value,
            WarehouseId = _session.ActiveWarehouseId,
        };

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var res = await _pos.SubmitSaleAsync(req);
            _lastReceiptNumber = res.ReceiptNumber;
            _cart.Clear();
            _numDiscount.Value = 0;
            _numRedeemPts.Value = 0;
            _numTendered.Value = 0;
            _txtNewCustName.Clear();
            _txtNewCustPhone.Clear();
            await RefreshDataAsync();
            ErpTheme.ShowSuccess(res.Message);
        });
    }

    private async Task PreviewLastReceiptAsync(ReceiptPaperFormat fmt)
    {
        if (string.IsNullOrWhiteSpace(_lastReceiptNumber))
        {
            ErpTheme.ShowError("أتمم عملية بيع أولاً أو اطبع فاتورة سابقة من شاشة سجل المبيعات.");
            return;
        }
        var doc = await _pos.GetReceiptDocumentAsync(_lastReceiptNumber);
        if (doc is null) { ErpTheme.ShowError("الفاتورة غير متاحة حالياً للطباعة."); return; }
        PrintAndExportService.PreviewOrPrintReceipt(doc, _session.CurrentStore, fmt);
    }

    public void HoldCurrentInvoice()
    {
        if (_cart.Count == 0) { ErpTheme.ShowError("السلة فارغة لا يمكن تعليقها."); return; }
        var held = LoadHeldList();
        held.Add(new HeldInvoiceDto(DateTime.Now.ToString("yyyy-MM-dd HH:mm"), _cart.ToList(), (double)_numDiscount.Value));
        File.WriteAllText(HeldInvoicesPath, JsonSerializer.Serialize(held));
        _cart.Clear();
        _numDiscount.Value = 0;
        UpdateParkedBadge();
        RefreshCartDisplay();
        ErpTheme.ShowSuccess("تم تعليق الفاتورة بنجاح.");
    }

    private void OpenParkedInvoicesModal()
    {
        var held = LoadHeldList();
        if (held.Count == 0) { ErpTheme.ShowError("لا توجد فواتير معلقة حالياً."); return; }
        var latest = held[^1];
        if (!ErpTheme.Confirm($"استرجاع الفاتورة المعلقة بتاريخ {latest.HeldAt} ({latest.Lines.Count} أصناف)؟\n(سيتم استبدال السلة الحالية بها)"))
            return;

        held.RemoveAt(held.Count - 1);
        File.WriteAllText(HeldInvoicesPath, JsonSerializer.Serialize(held));
        _cart.Clear();
        _cart.AddRange(latest.Lines);
        _numDiscount.Value = (decimal)latest.Discount;
        UpdateParkedBadge();
        RefreshCartDisplay();
    }

    private static List<HeldInvoiceDto> LoadHeldList()
    {
        try
        {
            if (File.Exists(HeldInvoicesPath))
                return JsonSerializer.Deserialize<List<HeldInvoiceDto>>(File.ReadAllText(HeldInvoicesPath)) ?? new();
        }
        catch { /* ignore */ }
        return new();
    }

    private sealed record HeldInvoiceDto(string HeldAt, List<CartRow> Lines, double Discount);
    private sealed record Opt(string Key, string Label) { public override string ToString() => Label; }
}

public sealed class SalesHistoryView : UserControl
{
    private readonly SessionContext _session;
    private readonly PosSalesService _pos;
    private readonly DateRangeFilterBar _dateBar;
    private readonly ComboBox _cmbPayFilter;
    private readonly TextBox _txtSearch;
    private readonly DataGridView _grid;
    private List<SaleListRowDto> _rows = new();

    public SalesHistoryView(SessionContext session, PosSalesService pos)
    {
        _session = session;
        _pos = pos;
        Dock = DockStyle.Fill;
        BackColor = ErpTheme.Canvas;
        Padding = new Padding(14, 10, 14, 12);
        RightToLeft = RightToLeft.Yes;

        var btnRefresh = ErpTheme.CreateButton("🔄 تحديث السجل", ErpTheme.RoyalBlue);
        btnRefresh.Click += async (_, _) => await RefreshDataAsync();

        var header = ErpTheme.CreatePageHeader(
            "سجل المبيعات والفواتير والمرتجعات",
            "بحث وتصفية الفواتير، طباعة 80mm / A4، إرجاع جزئي أو كامل، وحذف الفواتير للمشرفين",
            "🧾",
            btnRefresh);

        var filterCard = ErpTheme.CreateStyledCard(padding: new Padding(10));
        filterCard.Dock = DockStyle.Top;
        filterCard.AutoSize = true;
        filterCard.Margin = new Padding(0, 0, 0, 8);

        var filterRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, FlowDirection = FlowDirection.RightToLeft };
        _txtSearch = new TextBox { Width = 220, PlaceholderText = "رقم فاتورة / عميل / صنف / سيريال" };
        _cmbPayFilter = new ComboBox { Width = 140, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbPayFilter.Items.AddRange(new object[] { "كل طرق الدفع", "cash (نقدي)", "wallet (محفظة)", "credit (آجل)", "employee_advance (سحب)" });
        _cmbPayFilter.SelectedIndex = 0;
        _dateBar = new DateRangeFilterBar(defaultActive: false, defaultDaysBack: 30);
        _dateBar.FilterChanged += async () => await RefreshDataAsync();
        _cmbPayFilter.SelectedIndexChanged += async (_, _) => await RefreshDataAsync();
        _txtSearch.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await RefreshDataAsync(); } };

        var btnEdit = ErpTheme.CreateOutlineButton("✏️ تعديل الفاتورة", ErpTheme.Navy);
        var btnReturn = ErpTheme.CreateOutlineButton("↩️ مرتجع مبيعات", ErpTheme.Amber);
        var btnPrint80 = ErpTheme.CreateOutlineButton("🖨️ طباعة 80mm", ErpTheme.Emerald);
        var btnPrintA4 = ErpTheme.CreateOutlineButton("📄 طباعة A4/PDF", ErpTheme.RoyalBlue);
        var btnDelete = ErpTheme.CreateOutlineButton("🗑️ حذف الفاتورة", ErpTheme.Crimson);

        btnEdit.Click += async (_, _) => await EditSelectedAsync();
        btnReturn.Click += async (_, _) => await ReturnSelectedAsync();
        btnPrint80.Click += async (_, _) => await PrintSelectedAsync(ReceiptPaperFormat.Thermal80mm);
        btnPrintA4.Click += async (_, _) => await PrintSelectedAsync(ReceiptPaperFormat.A4);
        btnDelete.Click += async (_, _) => await DeleteSelectedAsync();

        filterRow.Controls.AddRange(new Control[]
        {
            _txtSearch, _cmbPayFilter, btnEdit, btnReturn, btnPrint80, btnPrintA4, btnDelete
        });

        _grid = ErpTheme.CreateGrid();
        var expBar = ErpTheme.CreateExportToolbar(_grid, "سجل المبيعات والفواتير");
        expBar.Dock = DockStyle.Top;

        filterCard.Controls.Add(expBar);
        filterCard.Controls.Add(_dateBar);
        filterCard.Controls.Add(filterRow);

        var gridCard = ErpTheme.CreateStyledCard(padding: new Padding(8));
        gridCard.Dock = DockStyle.Fill;
        gridCard.Controls.Add(_grid);

        Controls.Add(gridCard);
        Controls.Add(filterCard);
        Controls.Add(header);
    }

    public async Task RefreshDataAsync()
    {
        string pt = _cmbPayFilter.SelectedIndex switch { 1 => "cash", 2 => "wallet", 3 => "credit", 4 => "employee_advance", _ => "" };
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            _rows = await _pos.GetSalesListAsync(_dateBar.DateFrom, _dateBar.DateTo, pt, _txtSearch.Text);
            var dt = new DataTable();
            dt.Columns.Add("ID", typeof(int));
            dt.Columns.Add("رقم الفاتورة");
            dt.Columns.Add("التاريخ");
            dt.Columns.Add("الصنف");
            dt.Columns.Add("الكمية");
            dt.Columns.Add("السعر");
            dt.Columns.Add("الصافي");
            dt.Columns.Add("طريقة الدفع");
            dt.Columns.Add("العميل");
            dt.Columns.Add("المحفظة / المرجع");
            dt.Columns.Add("البائع");

            foreach (var s in _rows)
                dt.Rows.Add(s.Id, s.ReceiptNumber, s.Date, s.ItemName, s.QuantitySold.ToString("0.##"),
                    s.SellingPrice.ToString("N2"), s.NetTotal.ToString("N2"), s.PaymentType,
                    s.CustomerName, $"{s.WalletName} {s.TransferRef}".Trim(), s.SellerUsername);

            _grid.DataSource = dt;
            if (_grid.Columns.Contains("ID")) _grid.Columns["ID"]!.Visible = false;
        });
    }

    private SaleListRowDto? GetSelected()
    {
        if (_grid.SelectedRows.Count == 0) return null;
        int id = Convert.ToInt32(_grid.SelectedRows[0].Cells["ID"].Value);
        return _rows.FirstOrDefault(x => x.Id == id);
    }

    private async Task PrintSelectedAsync(ReceiptPaperFormat fmt)
    {
        var row = GetSelected();
        if (row is null) { ErpTheme.ShowError("اختر فاتورة من الجدول."); return; }
        var doc = await _pos.GetReceiptDocumentAsync(row.ReceiptNumber);
        if (doc is null) { ErpTheme.ShowError("تعذر جلب بيانات الفاتورة."); return; }
        PrintAndExportService.PreviewOrPrintReceipt(doc, _session.CurrentStore, fmt);
    }

    private async Task EditSelectedAsync()
    {
        var row = GetSelected();
        if (row is null) { ErpTheme.ShowError("اختر بند فاتورة لتعديله."); return; }
        string? qtyStr = ErpTheme.PromptInput("تعديل الفاتورة", $"تعديل الكمية للصنف ({row.ItemName}):", row.QuantitySold.ToString("0.##"));
        if (qtyStr is null || !double.TryParse(qtyStr, out double nq) || nq <= 0) return;
        string? priceStr = ErpTheme.PromptInput("تعديل الفاتورة", "سعر الوحدة الجديد:", row.SellingPrice.ToString("0.##"));
        if (priceStr is null || !double.TryParse(priceStr, out double np) || np <= 0) return;

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _pos.EditSaleLineAsync(row.Id, nq, np);
            await RefreshDataAsync();
        }, "تم تعديل الفاتورة وتحديث المخزون والقيود المحاسبية.");
    }

    private async Task ReturnSelectedAsync()
    {
        var row = GetSelected();
        if (row is null) { ErpTheme.ShowError("اختر بند فاتورة لإرجاعه."); return; }
        string? qtyStr = ErpTheme.PromptInput("مرتجع مبيعات", $"الكمية المرتجعة من ({row.ItemName}) (الحد الأقصى {row.QuantitySold:0.##}):", row.QuantitySold.ToString("0.##"));
        if (qtyStr is null || !double.TryParse(qtyStr, out double rq) || rq <= 0) return;
        string reason = ErpTheme.PromptInput("سبب المرتجع", "أدخل سبب الإرجاع:", "مرتجع عميل") ?? "مرتجع عميل";

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _pos.ReturnSaleLineAsync(row.Id, rq, reason);
            await RefreshDataAsync();
        }, "تم تنفيذ المرتجع واسترداد القيمة للمخزون والقيود بنجاح.");
    }

    private async Task DeleteSelectedAsync()
    {
        var row = GetSelected();
        if (row is null) { ErpTheme.ShowError("اختر بند فاتورة لحذفه."); return; }
        if (!ErpTheme.Confirm($"هل أنت متأكد من حذف بند الفاتورة #{row.Id} ({row.ItemName})؟ سيتم عكس الأثر المخزني والمحاسبي بالكامل.")) return;
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _pos.DeleteSaleLineAsync(row.Id);
            await RefreshDataAsync();
        }, "تم حذف البند وعكس أثره المالي والمخزني.");
    }
}
