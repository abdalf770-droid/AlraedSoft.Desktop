using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using AlraedSoft.Desktop.Models;
using AlraedSoft.Desktop.Services;
using AlraedSoft.Desktop.UI.Theme;
using AlraedSoft.Desktop.UI.Views;

namespace AlraedSoft.Desktop.UI.Forms;

public sealed class MainShellForm : Form
{
    private readonly SessionContext _session;
    private readonly OfflineSyncService _sync;
    private readonly AuthAndAdminService _auth;
    private readonly AccountingService _acc;
    private readonly PosSalesService _pos;
    private readonly InventorySupplyService _inv;
    private readonly CustomersHrModulesService _hr;

    private readonly Panel _topBar = new()
    {
        Dock = DockStyle.Top,
        AutoSize = false,
        Height = 84,
        BackColor = ErpTheme.Navy,
        Padding = new Padding(12, 6, 12, 6),
    };
    private readonly Panel _topNavBorder = new() { Dock = DockStyle.Top, Height = 2, BackColor = ErpTheme.RoyalBlue };
    private readonly Panel _bannerHost = new() { Dock = DockStyle.Top, AutoSize = false, Height = 0, Visible = false, BackColor = ErpTheme.Canvas };
    private readonly Panel _contentHost = new() { Dock = DockStyle.Fill, BackColor = ErpTheme.Canvas };
    private readonly Panel _shortcutsBar = new()
    {
        Dock = DockStyle.Bottom,
        AutoSize = false,
        Height = 36,
        BackColor = ErpTheme.Navy,
        Padding = new Padding(12, 4, 12, 4),
    };

    private TableLayoutPanel _barGrid = null!;

    private FlowLayoutPanel _navLinksFlow = null!;
    private Label _lblStoreTitle = null!;
    private Label _lblBizTypeSub = null!;
    private Label _lblUserPill = null!;
    private ComboBox _cmbWarehouse = null!;
    private Label _lblSyncChip = null!;
    private Button _btnSyncNow = null!;
    private Button _btnAlerts = null!;
    private Button _btnExitImpersonate = null!;
    private Label _lblBroadcast = null!;
    private Label _lblSubAlert = null!;
    private Label _lblShortcutCurrency = null!;
    private ContextMenuStrip _alertsMenu = null!;
    private bool _suppressWarehouseEvent;

    private readonly Dictionary<string, Button> _navButtons = new(StringComparer.OrdinalIgnoreCase);
    private string _activeRoute = "dashboard";

    // Cached lazy-loaded views
    private DashboardView? _vDashboard;
    private PosSalesView? _vPos;
    private SalesHistoryView? _vSalesHistory;
    private InventoryAndWarehouseView? _vInventory;
    private CustomersAndSuppliersView? _vCustomers;
    private FinanceAndAccountingView? _vFinance;
    private EmployeesAndPayrollView? _vEmployees;
    private ClinicAndHotelView? _vClinicHotel;
    private ReportsAndStatsView? _vReports;
    private SettingsAndSecurityView? _vSettings;
    private SuperAdminView? _vSuperAdmin;

    public bool ReloginRequested { get; private set; }

    public MainShellForm(
        SessionContext session, OfflineSyncService sync, AuthAndAdminService auth,
        AccountingService acc, PosSalesService pos, InventorySupplyService inv, CustomersHrModulesService hr)
    {
        _session = session;
        _sync = sync;
        _auth = auth;
        _acc = acc;
        _pos = pos;
        _inv = inv;
        _hr = hr;

        Text = "الرائد سوفت المحاسبي — نسخة سطح المكتب ERP (.NET 8)";
        WindowState = FormWindowState.Maximized;
        MinimumSize = new Size(960, 640);
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        KeyPreview = true;
        BackColor = ErpTheme.Canvas;
        Font = ErpTheme.BodyFont;
        Icon = ErpTheme.LoadAppIcon();

        BuildTopNavbar();
        BuildBannerHost();
        BuildShortcutsBar();
        BuildNavButtons();

        Controls.Add(_contentHost);
        Controls.Add(_shortcutsBar);
        Controls.Add(_bannerHost);
        Controls.Add(_topNavBorder);
        Controls.Add(_topBar);

        _session.StateChanged += OnSessionStateChanged;
        _session.NavAlertsUpdated += OnNavAlertsUpdated;
        KeyDown += OnGlobalKeyDown;
        Shown += async (_, _) => await InitializeShellAsync();
        FormClosed += (_, _) =>
        {
            _session.StateChanged -= OnSessionStateChanged;
            _session.NavAlertsUpdated -= OnNavAlertsUpdated;
        };
    }

    private void BuildTopNavbar()
    {
        _barGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Color.Transparent,
        };
        _barGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 280));   // Brand + Warehouse (Right in RTL)
        _barGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));   // Nav links (Center)
        _barGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 360));   // Meta pills & logout (Left in RTL)
        _barGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // 1. Brand + Store + Warehouse Selector
        var brandWrap = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = new Padding(2, 2, 6, 2),
        };
        brandWrap.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 46));
        brandWrap.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        brandWrap.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        var logoBox = new Panel
        {
            Size = new Size(36, 36),
            BackColor = Color.White,
            Padding = new Padding(3),
            Margin = new Padding(0, 4, 8, 0),
        };
        logoBox.Controls.Add(new PictureBox
        {
            Dock = DockStyle.Fill,
            SizeMode = PictureBoxSizeMode.Zoom,
            Image = ErpTheme.LoadAssetImage("logo.png"),
        });

        var brandTextWrap = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            BackColor = Color.Transparent,
            Margin = new Padding(0),
            Padding = new Padding(0, 4, 0, 0),
        };
        _lblStoreTitle = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 22,
            AutoEllipsis = true,
            Font = new Font(ErpTheme.BoldFont.FontFamily, 10.5f, FontStyle.Bold),
            ForeColor = Color.White,
            TextAlign = ContentAlignment.MiddleRight,
        };

        var subRow = new Panel
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 28,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 2, 0, 0),
        };
        _lblBizTypeSub = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            AutoEllipsis = true,
            Font = ErpTheme.SmallFont,
            ForeColor = Color.FromArgb(203, 213, 225),
            TextAlign = ContentAlignment.MiddleRight,
        };
        _cmbWarehouse = new ComboBox
        {
            Dock = DockStyle.Left,
            Width = 128,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = ErpTheme.SmallFont,
            BackColor = ErpTheme.NavySoft,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
        };
        _cmbWarehouse.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressWarehouseEvent) return;
            if (_cmbWarehouse.SelectedItem is WhItem w)
            {
                _session.SetActiveWarehouse(w.Id);
                UpdateShortcutsHint();
                if (_activeRoute == "pos" && _vPos is not null) _ = _vPos.RefreshDataAsync();
            }
        };
        subRow.Controls.Add(_lblBizTypeSub);
        subRow.Controls.Add(_cmbWarehouse);

        brandTextWrap.Controls.Add(subRow);
        brandTextWrap.Controls.Add(_lblStoreTitle);
        brandWrap.Controls.Add(logoBox, 0, 0);
        brandWrap.Controls.Add(brandTextWrap, 1, 0);

        // 2. Center Horizontal Nav Strip (AutoSize=false prevents WinForms PerformLayout loop)
        _navLinksFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            BackColor = Color.Transparent,
            Padding = new Padding(2, 2, 2, 0),
        };

        // 3. Left Meta Strip (Bell, Online Chip, Sync, User, Exit)
        var metaFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 14, 0, 0),
        };

        _alertsMenu = new ContextMenuStrip { RightToLeft = RightToLeft.Yes, Font = ErpTheme.BodyFont };
        _btnAlerts = MakeNavActionButton("🔔 0", ErpTheme.NavySoft, Color.White, ErpTheme.NavyBorder);
        _btnAlerts.Click += (_, _) => _alertsMenu.Show(_btnAlerts, new Point(0, _btnAlerts.Height));

        _lblSyncChip = new Label
        {
            AutoSize = true,
            Font = ErpTheme.SmallFont,
            BackColor = Color.FromArgb(21, 128, 90),
            ForeColor = Color.White,
            Padding = new Padding(8, 5, 8, 5),
            Margin = new Padding(4, 2, 4, 2),
            Text = "متصل",
        };

        _btnSyncNow = MakeNavActionButton("مزامنة", ErpTheme.RoyalBlue, Color.White, ErpTheme.RoyalBlue);
        _btnSyncNow.Click += async (_, _) => await RunManualSyncAsync();

        _btnExitImpersonate = MakeNavActionButton("العودة للمالك", ErpTheme.Amber, Color.White, ErpTheme.Amber);
        _btnExitImpersonate.Visible = false;
        _btnExitImpersonate.Click += async (_, _) =>
        {
            await ErpTheme.RunSafeAsync(this, async () =>
            {
                await _auth.ExitImpersonationAsync();
                RebuildNavAndRefreshShell();
                await NavigateToAsync("super_admin");
            });
        };

        _lblUserPill = new Label
        {
            AutoSize = true,
            Font = ErpTheme.SmallFont,
            BackColor = ErpTheme.NavySoft,
            ForeColor = Color.FromArgb(226, 232, 240),
            Padding = new Padding(9, 5, 9, 5),
            Margin = new Padding(4, 2, 4, 2),
        };

        var btnLogout = MakeNavActionButton("خروج", Color.FromArgb(127, 29, 29), Color.FromArgb(254, 202, 202), Color.FromArgb(248, 113, 113));
        btnLogout.FlatAppearance.MouseOverBackColor = ErpTheme.Crimson;
        btnLogout.Click += (_, _) =>
        {
            ReloginRequested = true;
            _session.ClearSession();
            Close();
        };

        metaFlow.Controls.AddRange(new Control[]
        {
            btnLogout, _lblUserPill, _btnExitImpersonate, _btnSyncNow, _lblSyncChip, _btnAlerts
        });

        _barGrid.Controls.Add(brandWrap, 0, 0);
        _barGrid.Controls.Add(_navLinksFlow, 1, 0);
        _barGrid.Controls.Add(metaFlow, 2, 0);
        _topBar.Controls.Add(_barGrid);
    }

    private static Button MakeNavActionButton(string text, Color bg, Color fg, Color border)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Height = 30,
            MinimumSize = new Size(0, 30),
            BackColor = bg,
            ForeColor = fg,
            FlatStyle = FlatStyle.Flat,
            Font = ErpTheme.SmallFont,
            Cursor = Cursors.Hand,
            Padding = new Padding(8, 2, 8, 2),
            Margin = new Padding(3, 1, 3, 1),
        };
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.BorderColor = border;
        return b;
    }

    private void BuildBannerHost()
    {
        _lblBroadcast = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 28,
            Visible = false,
            BackColor = Color.FromArgb(254, 243, 199),
            ForeColor = Color.FromArgb(146, 64, 14),
            Font = ErpTheme.BoldFont,
            TextAlign = ContentAlignment.MiddleCenter,
        };
        _lblSubAlert = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 30,
            Visible = false,
            BackColor = Color.FromArgb(254, 226, 226),
            ForeColor = Color.FromArgb(153, 27, 27),
            Font = ErpTheme.BoldFont,
            TextAlign = ContentAlignment.MiddleCenter,
        };
        _bannerHost.Controls.Add(_lblSubAlert);
        _bannerHost.Controls.Add(_lblBroadcast);
    }

    private void BuildShortcutsBar()
    {
        var border = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = ErpTheme.NavyBorder };
        var inner = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
        };
        inner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 74f));
        inner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26f));
        inner.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var chips = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = new Padding(0),
            Padding = new Padding(0, 2, 0, 0),
        };

        void AddChip(string kbd, string label, Action onClick)
        {
            var b = new Button
            {
                Text = $"{label} [{kbd}]",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Height = 24,
                MinimumSize = new Size(0, 24),
                FlatStyle = FlatStyle.Flat,
                BackColor = ErpTheme.NavySoft,
                ForeColor = Color.FromArgb(226, 232, 240),
                Font = ErpTheme.SmallFont,
                Cursor = Cursors.Hand,
                Padding = new Padding(6, 1, 6, 1),
                Margin = new Padding(2, 1, 2, 1),
            };
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = ErpTheme.NavyBorder;
            b.FlatAppearance.MouseOverBackColor = ErpTheme.RoyalBlue;
            b.Click += (_, _) => onClick();
            chips.Controls.Add(b);
        }

        AddChip("F1", "البيع", () => _ = NavigateToAsync("pos"));
        AddChip("F2", "المخزن", () => _ = NavigateToAsync("inventory"));
        AddChip("F3", "العملاء", () => _ = NavigateToAsync("customers"));
        AddChip("F4", "النواقص", () => _ = NavigateToAsync("shortages"));
        AddChip("F6", "تعليق", () => { if (_activeRoute == "pos") _vPos?.HoldCurrentInvoice(); });
        AddChip("F9", "حفظ", () => { if (_activeRoute == "pos" && _vPos is not null) _ = _vPos.SubmitSaleAsync(); });
        AddChip("Esc", "الرئيسية", () => _ = NavigateToAsync("dashboard"));

        _lblShortcutCurrency = new Label
        {
            Dock = DockStyle.Fill,
            AutoEllipsis = true,
            Font = ErpTheme.SmallFont,
            ForeColor = Color.FromArgb(203, 213, 225),
            TextAlign = ContentAlignment.MiddleLeft,
        };

        inner.Controls.Add(chips, 0, 0);
        inner.Controls.Add(_lblShortcutCurrency, 1, 0);
        _shortcutsBar.Controls.Add(inner);
        _shortcutsBar.Controls.Add(border);
    }

    private void BuildNavButtons()
    {
        _navLinksFlow.Controls.Clear();
        _navButtons.Clear();

        var user = _session.CurrentUser;
        if (user is null) return;
        string biz = _session.CurrentStore.BusinessType;

        void AddNav(string key, string label, bool visible = true, bool isPos = false)
        {
            if (!visible) return;
            var btn = new Button
            {
                Text = label,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Height = 32,
                MinimumSize = new Size(0, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = isPos ? Color.FromArgb(18, 92, 68) : Color.Transparent,
                ForeColor = isPos ? Color.FromArgb(167, 243, 208) : Color.FromArgb(226, 232, 240),
                Font = ErpTheme.SmallFont,
                Cursor = Cursors.Hand,
                Padding = new Padding(8, 3, 8, 3),
                Margin = new Padding(2, 2, 2, 2),
                Tag = isPos ? "POS" : "STD",
            };
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = isPos ? Color.FromArgb(52, 211, 153) : Color.Transparent;
            btn.FlatAppearance.MouseOverBackColor = isPos ? ErpTheme.Emerald : ErpTheme.NavySoft;
            btn.Click += async (_, _) => await NavigateToAsync(key);
            _navButtons[key] = btn;
            _navLinksFlow.Controls.Add(btn);
        }

        AddNav("dashboard", "🏠 الرئيسية", true);
        AddNav("pos", "💳 نقطة البيع F1", user.HasPermission("can_sell"), isPos: true);
        AddNav("sales_history", "🧾 سجل المبيعات", user.HasPermission("can_sell") || user.HasPermission("can_manage_returns"));
        AddNav("inventory", "📦 المخزن والأصناف F2", user.HasPermission("can_manage_inventory"));
        AddNav("customers",
            biz == "clinic" ? "👥 المرضى والمدفوعات F3" : (biz == "hotel" ? "👥 النزلاء والمديونون F3" : "👥 العملاء والمديونون F3"),
            user.HasPermission("can_view_debtors"));
        AddNav("suppliers", "🚚 الموردون", user.HasPermission("can_manage_inventory"));
        AddNav("shortages", "⚠️ النواقص F4", user.HasPermission("can_manage_inventory"));
        AddNav("shifts", "🕒 الورديات", user.HasPermission("can_sell") || user.HasPermission("can_view_reports") || user.IsStoreAdmin);
        AddNav("finance", "📒 الصندوق والقيود", user.HasPermission("can_view_cash_flow") || user.HasPermission("can_view_reports"));
        AddNav("reports", "📊 التقارير", user.HasPermission("can_view_reports"));
        AddNav("employees", "💼 الموظفون والرواتب", user.IsStoreAdmin);
        AddNav("verticals", biz == "hotel" ? "🏨 الفندق" : "🩺 العيادة", user.IsStoreAdmin && (biz is "clinic" or "hotel"));
        AddNav("settings", "⚙️ الإعدادات", user.IsStoreAdmin);
        AddNav("super_admin", "🛡️ مالك المنصة", user.IsSuperAdmin);
    }

    private void RebuildNavAndRefreshShell()
    {
        _vDashboard = null;
        _vPos = null;
        _vSalesHistory = null;
        _vInventory = null;
        _vCustomers = null;
        _vFinance = null;
        _vEmployees = null;
        _vClinicHotel = null;
        _vReports = null;
        _vSettings = null;
        _vSuperAdmin = null;
        BuildNavButtons();
        SyncTopBarFromSession();
    }

    private async Task InitializeShellAsync()
    {
        try
        {
            await Task.Yield();
            SyncTopBarFromSession();
            _ = ApplyCustomBackgroundAsync();
            await RefreshSyncBadgeAsync();
            _ = _session.GetNavAlertsAsync();

            string initialRoute = _session.CurrentUser?.IsSuperAdmin == true ? "super_admin" : "dashboard";
            if (!_navButtons.ContainsKey(initialRoute))
                initialRoute = _navButtons.Keys.FirstOrDefault() ?? "dashboard";
            await NavigateToAsync(initialRoute);
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
                ErpTheme.ShowError($"حدث خطأ أثناء تهيئة الشاشة الرئيسية:\n{ex.Message}", "خطأ في التهيئة");
        }
    }

    private void OnSessionStateChanged()
    {
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        if (InvokeRequired) { BeginInvoke(OnSessionStateChanged); return; }
        SyncTopBarFromSession();
        _ = ApplyCustomBackgroundAsync();
    }

    private void SyncTopBarFromSession()
    {
        var user = _session.CurrentUser;
        var st = _session.CurrentStore;
        if (user is null) return;

        _lblStoreTitle.Text = st.StoreName;
        _lblBizTypeSub.Text = st.BusinessTypeLabel;
        _lblUserPill.Text = $"👤 {user.Username}";
        _btnExitImpersonate.Visible = user.Impersonating;
        if (_barGrid.ColumnStyles.Count >= 3)
            _barGrid.ColumnStyles[2].Width = user.Impersonating ? 450 : 360;

        _suppressWarehouseEvent = true;
        _cmbWarehouse.Items.Clear();
        int selIdx = 0;
        for (int i = 0; i < _session.StoreWarehouses.Count; i++)
        {
            var w = _session.StoreWarehouses[i];
            _cmbWarehouse.Items.Add(new WhItem(w.Id, w.Name));
            if (w.Id == _session.ActiveWarehouseId) selIdx = i;
        }
        if (_cmbWarehouse.Items.Count > 0) _cmbWarehouse.SelectedIndex = selIdx;
        _suppressWarehouseEvent = false;

        UpdateShortcutsHint();

        string bMsg = _session.CurrentPlatform.BroadcastBanner;
        _lblBroadcast.Visible = !string.IsNullOrWhiteSpace(bMsg);
        _lblBroadcast.Text = "📢 إشعار إدارة المنصة: " + bMsg;

        var subAlert = _session.GetSubscriptionAlert();
        if (subAlert is not null)
        {
            _lblSubAlert.Visible = true;
            _lblSubAlert.Text = $"⚠️ {subAlert.Title}: {subAlert.Message}";
            _lblSubAlert.BackColor = subAlert.Level == "danger" ? Color.FromArgb(254, 226, 226) : Color.FromArgb(254, 243, 199);
            _lblSubAlert.ForeColor = subAlert.Level == "danger" ? Color.FromArgb(153, 27, 27) : Color.FromArgb(146, 64, 14);
        }
        else
        {
            _lblSubAlert.Visible = false;
        }

        int bh = (_lblBroadcast.Visible ? _lblBroadcast.Height : 0) + (_lblSubAlert.Visible ? _lblSubAlert.Height : 0);
        _bannerHost.Height = bh;
        _bannerHost.Visible = bh > 0;
    }

    private void UpdateShortcutsHint()
    {
        var st = _session.CurrentStore;
        string wh = (_cmbWarehouse.SelectedItem as WhItem)?.Name ?? "المخزن الرئيسي";
        string sec = string.IsNullOrWhiteSpace(st.SecondaryCurrency) ? "" : $" | {st.SecondaryCurrency}";
        _lblShortcutCurrency.Text = $"العملة: {st.Currency}{sec} — {wh}";
    }

    private void OnNavAlertsUpdated(NavAlertsSummary summary)
    {
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        if (InvokeRequired) { BeginInvoke(() => OnNavAlertsUpdated(summary)); return; }
        _btnAlerts.Text = $"🔔 {summary.TotalCount}";
        _btnAlerts.BackColor = summary.TotalCount > 0 ? ErpTheme.Amber : ErpTheme.NavySoft;
        _btnAlerts.FlatAppearance.BorderColor = summary.TotalCount > 0 ? Color.FromArgb(251, 191, 36) : ErpTheme.NavyBorder;

        _alertsMenu.Items.Clear();
        var hdr = new ToolStripMenuItem("مركز التنبيهات السريع") { Enabled = false };
        _alertsMenu.Items.Add(hdr);
        _alertsMenu.Items.Add(new ToolStripSeparator());
        _alertsMenu.Items.Add($"أصناف مخلصة / منخفضة: {summary.CriticalCount}", null, (_, _) => _ = NavigateToAsync("shortages"));
        _alertsMenu.Items.Add($"تنبيهات الصلاحية والتالف: {summary.ExpiryCount}", null, async (_, _) =>
        {
            await NavigateToAsync("inventory");
            _vInventory?.SelectTab(2);
        });
        _alertsMenu.Items.Add($"طلبات شراء معلقة: {summary.PendingOrders}", null, (_, _) => _ = NavigateToAsync("shortages"));
        _alertsMenu.Items.Add($"عملاء بذمم مستحقة: {summary.DebtorsCount}", null, (_, _) => _ = NavigateToAsync("customers"));
    }

    private async Task RefreshSyncBadgeAsync()
    {
        int pendingCount = 0;
        if (_session.CurrentUser is not null)
            pendingCount = await _session.Offline.CountPendingOperationsAsync(_session.ActiveStoreId);

        if (_session.IsOfflineMode)
        {
            _lblSyncChip.Text = $"محلي (معلق: {pendingCount})";
            _lblSyncChip.BackColor = ErpTheme.Amber;
        }
        else if (pendingCount > 0)
        {
            _lblSyncChip.Text = $"متصل | معلق: {pendingCount}";
            _lblSyncChip.BackColor = ErpTheme.Amber;
        }
        else
        {
            _lblSyncChip.Text = "متصل";
            _lblSyncChip.BackColor = ErpTheme.Emerald;
        }
    }

    private async Task ApplyCustomBackgroundAsync()
    {
        try
        {
            string src = _session.GetEffectiveBackgroundSource();
            if (string.IsNullOrWhiteSpace(src))
            {
                if (!IsDisposed && !Disposing) _contentHost.BackgroundImage = null;
                return;
            }
            var img = await ErpTheme.LoadBackgroundFromSourceAsync(src);
            if (!IsDisposed && !Disposing)
            {
                _contentHost.BackgroundImage = img;
                _contentHost.BackgroundImageLayout = ImageLayout.Stretch;
            }
        }
        catch
        {
            // Ignore optional background load error
        }
    }

    private async Task RunManualSyncAsync()
    {
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            _session.IsOfflineMode = false;
            var rep = await _sync.SyncPendingAsync();
            await RefreshSyncBadgeAsync();
            ErpTheme.ShowSuccess($"اكتملت المزامنة السحابية:\nتمت مزامنة: {rep.Synced}\nتم تخطي المكرر: {rep.Skipped}\nفشل: {rep.Failed}" +
                (rep.Errors.Count > 0 ? "\n\n" + string.Join("\n", rep.Errors.Take(3)) : ""));
        });
    }

    public async Task NavigateToAsync(string route)
    {
        string navHighlight = route switch
        {
            "inventory" or "add_item" or "restock" or "warehouses" or "barcodes" or "spoilage" or "stagnant" => "inventory",
            "shortages" or "low_stock" => _navButtons.ContainsKey("shortages") ? "shortages" : "inventory",
            "suppliers" => _navButtons.ContainsKey("suppliers") ? "suppliers" : "customers",
            "shifts" => _navButtons.ContainsKey("shifts") ? "shifts" : "finance",
            "finance" or "cash_flow" or "vouchers" or "accounts" or "journal" or "trial_balance" or "income_statement" or "balance_sheet" or "general_ledger" or "aging" => "finance",
            "employees" or "payroll" => "employees",
            "verticals" or "clinic" or "hotel" => "verticals",
            "reports" or "stats" or "returns" => "reports",
            "settings" or "audit_logs" or "activity_logs" or "backups" => "settings",
            "search" => "dashboard",
            _ => route,
        };
        if (!_navButtons.ContainsKey(navHighlight))
            navHighlight = _navButtons.Keys.FirstOrDefault() ?? "dashboard";

        _activeRoute = route;
        foreach (var kv in _navButtons)
        {
            bool active = string.Equals(kv.Key, navHighlight, StringComparison.OrdinalIgnoreCase);
            bool isPos = Equals(kv.Value.Tag, "POS");
            if (isPos)
            {
                kv.Value.BackColor = active ? ErpTheme.Emerald : Color.FromArgb(18, 92, 68);
                kv.Value.ForeColor = active ? Color.White : Color.FromArgb(167, 243, 208);
            }
            else
            {
                kv.Value.BackColor = active ? ErpTheme.RoyalBlue : Color.Transparent;
                kv.Value.ForeColor = active ? Color.White : Color.FromArgb(226, 232, 240);
                kv.Value.FlatAppearance.BorderColor = active ? ErpTheme.RoyalBlue : Color.Transparent;
            }
        }

        UserControl target = route switch
        {
            "pos" => _vPos ??= CreatePosView(),
            "sales_history" => _vSalesHistory ??= new SalesHistoryView(_session, _pos),
            "inventory" or "add_item" or "restock" or "spoilage" or "stagnant" or "shortages" or "low_stock" or "warehouses" or "barcodes"
                => _vInventory ??= new InventoryAndWarehouseView(_session, _inv),
            "customers" or "suppliers" => _vCustomers ??= new CustomersAndSuppliersView(_session, _hr, _inv),
            "finance" or "cash_flow" or "shifts" or "vouchers" or "accounts" or "journal" or "trial_balance" or "income_statement" or "balance_sheet" or "general_ledger" or "aging"
                => _vFinance ??= new FinanceAndAccountingView(_session, _acc, _hr, _inv),
            "employees" or "payroll" => _vEmployees ??= new EmployeesAndPayrollView(_session, _hr),
            "verticals" or "clinic" or "hotel" => _vClinicHotel ??= new ClinicAndHotelView(_session, _hr),
            "reports" or "stats" or "returns" => _vReports ??= new ReportsAndStatsView(_session, _pos),
            "settings" or "audit_logs" or "activity_logs" or "backups" => _vSettings ??= new SettingsAndSecurityView(_session, _auth, _hr),
            "super_admin" => _vSuperAdmin ??= new SuperAdminView(_session, _auth),
            _ => _vDashboard ??= CreateDashboardView(),
        };

        _contentHost.SuspendLayout();
        _contentHost.Controls.Clear();
        target.Dock = DockStyle.Fill;
        _contentHost.Controls.Add(target);
        _contentHost.ResumeLayout();

        switch (target)
        {
            case DashboardView d:
                await d.RefreshDataAsync();
                if (route == "search") d.FocusQuickSearch();
                break;
            case PosSalesView p:
                await p.RefreshDataAsync();
                break;
            case SalesHistoryView sh:
                await sh.RefreshDataAsync();
                break;
            case InventoryAndWarehouseView iv:
                await iv.RefreshDataAsync();
                int invTab = route switch
                {
                    "restock" => 1,
                    "spoilage" => 2,
                    "stagnant" => 3,
                    "shortages" or "low_stock" => 4,
                    "warehouses" => 5,
                    "barcodes" => 6,
                    _ => 0,
                };
                iv.SelectTab(invTab);
                if (route == "add_item") await iv.TriggerAddNewItemAsync();
                break;
            case CustomersAndSuppliersView cs:
                await cs.LoadAllAsync();
                cs.SelectTab(route == "suppliers" ? 1 : 0);
                break;
            case FinanceAndAccountingView fa:
                await fa.LoadAllAsync();
                switch (route)
                {
                    case "shifts": fa.SelectTab(1); break;
                    case "vouchers": fa.SelectTab(2); break;
                    case "accounts": fa.SelectAccountingSubTab(0); break;
                    case "journal": fa.SelectAccountingSubTab(1); break;
                    case "trial_balance": fa.SelectAccountingSubTab(2); break;
                    case "income_statement": fa.SelectAccountingSubTab(3); break;
                    case "balance_sheet": fa.SelectAccountingSubTab(4); break;
                    case "general_ledger": fa.SelectAccountingSubTab(5); break;
                    case "aging": fa.SelectAccountingSubTab(6); break;
                    default: fa.SelectTab(0); break;
                }
                break;
            case EmployeesAndPayrollView ep:
                await ep.LoadAllAsync();
                ep.SelectTab(route == "payroll" ? 1 : 0);
                break;
            case ClinicAndHotelView ch:
                ch.SelectInitialSection(route == "hotel" ? "hotel" : route == "clinic" ? "clinic" : _session.CurrentStore.BusinessType);
                await ch.LoadAllAsync();
                break;
            case ReportsAndStatsView rp:
                await rp.RefreshDataAsync();
                rp.SelectTab(route == "stats" ? 1 : route == "returns" ? 2 : 0);
                break;
            case SettingsAndSecurityView ss:
                await ss.LoadAllAsync();
                ss.SelectTab(route == "audit_logs" ? 1 : route == "activity_logs" ? 2 : route == "backups" ? 3 : 0);
                break;
            case SuperAdminView sa:
                await sa.LoadAllAsync();
                break;
        }
        await RefreshSyncBadgeAsync();
    }

    private DashboardView CreateDashboardView()
    {
        var d = new DashboardView(_session, _pos, _inv, _hr);
        d.NavigateRequested += async r => await NavigateToAsync(r);
        return d;
    }

    private PosSalesView CreatePosView()
    {
        var p = new PosSalesView(_session, _pos);
        p.NavigateRequested += async r => await NavigateToAsync(r);
        return p;
    }

    private void OnGlobalKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.F1 && _navButtons.ContainsKey("pos"))
        {
            e.Handled = true;
            _ = NavigateToAsync("pos");
        }
        else if (e.KeyCode == Keys.F2 && (_navButtons.ContainsKey("inventory") || _activeRoute == "pos"))
        {
            e.Handled = true;
            if (_activeRoute == "pos" && _vPos is not null) _vPos.FocusSearchBox();
            else _ = NavigateToAsync("inventory");
        }
        else if (e.KeyCode == Keys.F3 && _navButtons.ContainsKey("customers"))
        {
            e.Handled = true;
            _ = NavigateToAsync("customers");
        }
        else if (e.KeyCode == Keys.F4 && (_navButtons.ContainsKey("shortages") || _navButtons.ContainsKey("inventory")))
        {
            e.Handled = true;
            _ = NavigateToAsync("shortages");
        }
        else if (e.KeyCode == Keys.F6 && _activeRoute == "pos" && _vPos is not null)
        {
            e.Handled = true;
            _vPos.HoldCurrentInvoice();
        }
        else if (e.KeyCode == Keys.F9 && _activeRoute == "pos" && _vPos is not null)
        {
            e.Handled = true;
            _ = _vPos.SubmitSaleAsync();
        }
        else if (e.KeyCode == Keys.Escape && _activeRoute != "dashboard")
        {
            e.Handled = true;
            _ = NavigateToAsync("dashboard");
        }
    }

    private sealed record WhItem(int Id, string Name) { public override string ToString() => Name; }
}
