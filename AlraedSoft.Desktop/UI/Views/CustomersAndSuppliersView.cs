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

public sealed class CustomersAndSuppliersView : UserControl
{
    private readonly SessionContext _session;
    private readonly CustomersHrModulesService _hrSvc;
    private readonly InventorySupplyService _invSvc;

    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill, Font = ErpTheme.BoldFont };

    // Customers Tab
    private readonly TextBox _txtCustSearch = new() { Width = 220, Font = ErpTheme.BodyFont, PlaceholderText = "بحث بالاسم، الهاتف، أو رقم الملف..." };
    private readonly CheckBox _chkDebtorsOnly = new() { Text = "المديونون فقط", AutoSize = true, Font = ErpTheme.BoldFont, Margin = new Padding(8, 7, 8, 0) };
    private readonly DataGridView _custGrid = ErpTheme.CreateGrid();
    private Label _lblTotalCustDebt = null!;
    private Label _lblCustCount = null!;
    private Label _lblTotalLoyalty = null!;
    private List<CustomerRecord> _custRows = new();

    // Suppliers Tab
    private readonly DataGridView _supGrid = ErpTheme.CreateGrid();
    private Label _lblTotalSupDebt = null!;
    private Label _lblSupCount = null!;
    private List<SupplierDto> _supRows = new();

    public CustomersAndSuppliersView(SessionContext session, CustomersHrModulesService hrSvc, InventorySupplyService invSvc)
    {
        _session = session;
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
        string bt = _session.CurrentStore.BusinessType;
        string title = bt == "clinic" ? "ملفات المرضى والمدفوعات والموردون" : bt == "hotel" ? "النزلاء والمديونين والموردون" : "العملاء والمديونون ونقاط الولاء والموردون";

        var btnHdrCust = ErpTheme.CreateButton("👥 العملاء والذمم", ErpTheme.RoyalBlue);
        var btnHdrSup = ErpTheme.CreateOutlineButton("🏭 الموردون والمشتريات", ErpTheme.Navy);
        btnHdrCust.Click += (_, _) => SelectTab(0);
        btnHdrSup.Click += (_, _) => SelectTab(1);

        var header = ErpTheme.CreatePageHeader(
            title,
            "إدارة أرصدة العملاء والذمم، تحصيل الديون، نقاط الولاء، وحسابات الموردين",
            "👥",
            btnHdrCust, btnHdrSup);

        var tabCustomers = new TabPage("👥 العملاء والمديونين ونقاط الولاء") { BackColor = ErpTheme.Canvas, Padding = new Padding(8) };
        BuildCustomersTab(tabCustomers);

        var tabSuppliers = new TabPage("🏭 الموردين وحسابات الشراء") { BackColor = ErpTheme.Canvas, Padding = new Padding(8) };
        BuildSuppliersTab(tabSuppliers);

        _tabs.TabPages.AddRange(new[] { tabCustomers, tabSuppliers });
        Controls.Add(_tabs);
        Controls.Add(header);
    }

    public void SelectTab(int idx)
    {
        if (idx >= 0 && idx < _tabs.TabPages.Count) _tabs.SelectedIndex = idx;
    }

    private void BuildCustomersTab(TabPage page)
    {
        var kpiFlow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 108,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 8),
        };
        for (int i = 0; i < 3; i++) kpiFlow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        kpiFlow.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        kpiFlow.Controls.Add(ErpTheme.CreateKpiCard("عدد العملاء", out _lblCustCount, ErpTheme.Navy, fill: true), 0, 0);
        kpiFlow.Controls.Add(ErpTheme.CreateKpiCard("إجمالي ذمم العملاء", out _lblTotalCustDebt, ErpTheme.Crimson, fill: true), 1, 0);
        kpiFlow.Controls.Add(ErpTheme.CreateKpiCard("رصيد نقاط الولاء", out _lblTotalLoyalty, ErpTheme.Emerald, fill: true), 2, 0);

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            BackColor = Color.White,
            Padding = new Padding(8),
        };
        var btnSearch = ErpTheme.CreateButton("🔍 بحث", ErpTheme.RoyalBlue);
        var btnAdd = ErpTheme.CreateButton("➕ إضافة عميل/مريض", ErpTheme.Emerald);
        var btnEdit = ErpTheme.CreateOutlineButton("✏️ تعديل", ErpTheme.RoyalBlue);
        var btnPay = ErpTheme.CreateButton("💵 تسديد دين", ErpTheme.Navy);
        var btnPoints = ErpTheme.CreateOutlineButton("🎁 تعديل نقاط الولاء", ErpTheme.Amber);
        var btnStatement = ErpTheme.CreateOutlineButton("📄 كشف حساب عميل", ErpTheme.Navy);

        btnSearch.Click += async (_, _) => await LoadCustomersAsync();
        _chkDebtorsOnly.CheckedChanged += async (_, _) => await LoadCustomersAsync();
        _txtCustSearch.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await LoadCustomersAsync(); } };
        btnAdd.Click += async (_, _) => await OpenCustomerDialogAsync(null);
        btnEdit.Click += async (_, _) =>
        {
            var c = GetSelectedCustomer();
            if (c is null) { ErpTheme.ShowError("اختر عميلاً أولاً."); return; }
            await OpenCustomerDialogAsync(c);
        };
        btnPay.Click += async (_, _) => await PayCustomerDebtAsync();
        btnPoints.Click += async (_, _) => await AdjustPointsAsync();
        btnStatement.Click += async (_, _) => await ShowCustomerStatementAsync();

        var exportBar = ErpTheme.CreateExportToolbar(_custGrid, "سجل العملاء والذمم والنقاط", () => _session.CurrentStore.StoreName);
        toolbar.Controls.AddRange(new Control[]
        {
            _txtCustSearch, _chkDebtorsOnly, btnSearch, btnAdd, btnEdit, btnPay, btnPoints, btnStatement, exportBar
        });

        _custGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "Id", HeaderText = "#", Width = 55, FillWeight = 35 },
            new DataGridViewTextBoxColumn { Name = "Name", HeaderText = "اسم العميل / المريض", FillWeight = 140 },
            new DataGridViewTextBoxColumn { Name = "Phone", HeaderText = "رقم الهاتف", FillWeight = 90 },
            new DataGridViewTextBoxColumn { Name = "TotalDebt", HeaderText = "الرصيد المدين", FillWeight = 90 },
            new DataGridViewTextBoxColumn { Name = "Loyalty", HeaderText = "نقاط الولاء", FillWeight = 80 },
            new DataGridViewTextBoxColumn { Name = "FileNum", HeaderText = "رقم الملف الطبي", FillWeight = 80 },
            new DataGridViewTextBoxColumn { Name = "LastPay", HeaderText = "آخر سداد", FillWeight = 95 }
        );

        var gridCard = ErpTheme.CreateStyledCard(padding: new Padding(8));
        gridCard.Dock = DockStyle.Fill;
        gridCard.Controls.Add(_custGrid);

        page.Controls.Add(gridCard);
        page.Controls.Add(toolbar);
        page.Controls.Add(kpiFlow);
    }

    private void BuildSuppliersTab(TabPage page)
    {
        var kpiFlow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 108,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 8),
        };
        kpiFlow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        kpiFlow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        kpiFlow.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        kpiFlow.Controls.Add(ErpTheme.CreateKpiCard("عدد الموردين", out _lblSupCount, ErpTheme.Navy, fill: true), 0, 0);
        kpiFlow.Controls.Add(ErpTheme.CreateKpiCard("مستحقات الموردين", out _lblTotalSupDebt, ErpTheme.Crimson, fill: true), 1, 0);

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            BackColor = Color.White,
            Padding = new Padding(8),
        };
        var btnRefresh = ErpTheme.CreateButton("🔄 تحديث", ErpTheme.RoyalBlue);
        var btnAdd = ErpTheme.CreateButton("➕ إضافة مورد", ErpTheme.Emerald);
        var btnPay = ErpTheme.CreateButton("💸 سداد دفعة لمورد", ErpTheme.Navy);
        var btnStatement = ErpTheme.CreateOutlineButton("📄 كشف حساب مورد", ErpTheme.RoyalBlue);

        btnRefresh.Click += async (_, _) => await LoadSuppliersAsync();
        btnAdd.Click += async (_, _) => await OpenAddSupplierDialogAsync();
        btnPay.Click += async (_, _) => await PaySupplierAsync();
        btnStatement.Click += async (_, _) => await ShowSupplierStatementAsync();

        var exportBar = ErpTheme.CreateExportToolbar(_supGrid, "قائمة الموردين والمستحقات", () => _session.CurrentStore.StoreName);
        toolbar.Controls.AddRange(new Control[] { btnRefresh, btnAdd, btnPay, btnStatement, exportBar });

        _supGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "Id", HeaderText = "#", Width = 55, FillWeight = 35 },
            new DataGridViewTextBoxColumn { Name = "Name", HeaderText = "اسم المورد", FillWeight = 140 },
            new DataGridViewTextBoxColumn { Name = "Phone", HeaderText = "الهاتف", FillWeight = 95 },
            new DataGridViewTextBoxColumn { Name = "Address", HeaderText = "العنوان", FillWeight = 120 },
            new DataGridViewTextBoxColumn { Name = "TotalDebt", HeaderText = "المستحق له", FillWeight = 95 },
            new DataGridViewTextBoxColumn { Name = "Notes", HeaderText = "ملاحظات", FillWeight = 140 }
        );

        var gridCard = ErpTheme.CreateStyledCard(padding: new Padding(8));
        gridCard.Dock = DockStyle.Fill;
        gridCard.Controls.Add(_supGrid);

        page.Controls.Add(gridCard);
        page.Controls.Add(toolbar);
        page.Controls.Add(kpiFlow);
    }

    public async Task LoadAllAsync()
    {
        await LoadCustomersAsync();
        if (!_session.IsOfflineMode)
            await LoadSuppliersAsync();
    }

    private async Task LoadCustomersAsync()
    {
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            _custRows = await _hrSvc.GetCustomersAsync(_txtCustSearch.Text.Trim(), _chkDebtorsOnly.Checked);
            _custGrid.Rows.Clear();
            foreach (var c in _custRows)
            {
                _custGrid.Rows.Add(c.Id, c.Name, c.Phone, $"{c.TotalDebt:N2}", $"{c.LoyaltyPoints:N1}", c.FileNumber, c.LastPaymentDate);
            }
            _lblCustCount.Text = _custRows.Count.ToString();
            _lblTotalCustDebt.Text = $"{_custRows.Sum(x => x.TotalDebt):N2} {_session.CurrentStore.Currency}";
            _lblTotalLoyalty.Text = $"{_custRows.Sum(x => x.LoyaltyPoints):N1}";
        });
    }

    private async Task LoadSuppliersAsync()
    {
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            _supRows = await _invSvc.GetSuppliersAsync();
            _supGrid.Rows.Clear();
            foreach (var s in _supRows)
                _supGrid.Rows.Add(s.Id, s.Name, s.Phone, s.Address, $"{s.TotalDebt:N2}", s.Notes);

            _lblSupCount.Text = _supRows.Count.ToString();
            _lblTotalSupDebt.Text = $"{_supRows.Sum(x => x.TotalDebt):N2} {_session.CurrentStore.Currency}";
        });
    }

    private CustomerRecord? GetSelectedCustomer()
    {
        if (_custGrid.CurrentRow is null) return null;
        int id = Convert.ToInt32(_custGrid.CurrentRow.Cells["Id"].Value);
        return _custRows.FirstOrDefault(c => c.Id == id);
    }

    private SupplierDto? GetSelectedSupplier()
    {
        if (_supGrid.CurrentRow is null) return null;
        int id = Convert.ToInt32(_supGrid.CurrentRow.Cells["Id"].Value);
        return _supRows.FirstOrDefault(s => s.Id == id);
    }

    private async Task OpenCustomerDialogAsync(CustomerRecord? existing)
    {
        bool isClinic = string.Equals(_session.CurrentStore.BusinessType, "clinic", StringComparison.OrdinalIgnoreCase);
        using var dlg = new Form
        {
            Text = existing is null ? "إضافة عميل / مريض جديد" : $"تعديل بيانات: {existing.Name}",
            Size = new Size(490, isClinic ? 470 : 320),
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

        TextBox AddRow(string lbl, string val = "")
        {
            grid.Controls.Add(new Label { Text = lbl, AutoSize = true, Padding = new Padding(0, 8, 0, 0), Font = ErpTheme.BoldFont });
            var tb = new TextBox { Text = val, Dock = DockStyle.Fill };
            grid.Controls.Add(tb);
            return tb;
        }

        var txtName = AddRow("الاسم الكامل:", existing?.Name ?? "");
        var txtPhone = AddRow("رقم الهاتف:", existing?.Phone ?? "");
        var txtDebt = AddRow("الرصيد الافتتاحي (لإضافة جديد):", (existing?.TotalDebt ?? 0).ToString("0.##"));
        txtDebt.Enabled = existing is null;
        var txtLoyalty = AddRow("نقاط ولاء مبدئية:", (existing?.LoyaltyPoints ?? 0).ToString("0.##"));
        txtLoyalty.Enabled = existing is null;
        TextBox? txtFile = null, txtMed = null, txtAllergy = null;
        if (isClinic)
        {
            txtFile = AddRow("رقم الملف الطبي (للعيادات):", existing?.FileNumber ?? "");
            txtMed = AddRow("التاريخ المرضي:", existing?.MedicalHistory ?? "");
            txtAllergy = AddRow("الحساسية والأدوية الممنوعة:", existing?.Allergies ?? "");
        }

        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(12, 6, 12, 8) };
        var ok = ErpTheme.CreateButton("💾 حفظ", ErpTheme.Emerald, 110);
        var cancel = ErpTheme.CreateOutlineButton("إلغاء", ErpTheme.TextMuted, 90);
        ok.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        btns.Controls.AddRange(new Control[] { cancel, ok });

        dlg.AcceptButton = ok;
        dlg.Controls.Add(grid);
        dlg.Controls.Add(btns);

        if (dlg.ShowDialog() != DialogResult.OK) return;

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            double.TryParse(txtDebt.Text, out double td);
            double.TryParse(txtLoyalty.Text, out double lp);
            await _hrSvc.SaveCustomerAsync(new CustomerRecord
            {
                Id = existing?.Id ?? 0,
                Name = txtName.Text,
                Phone = txtPhone.Text,
                TotalDebt = td,
                LoyaltyPoints = lp,
                FileNumber = txtFile?.Text ?? (existing?.FileNumber ?? ""),
                MedicalHistory = txtMed?.Text ?? (existing?.MedicalHistory ?? ""),
                Allergies = txtAllergy?.Text ?? (existing?.Allergies ?? ""),
            });
            await LoadCustomersAsync();
        }, "تم حفظ بيانات العميل بنجاح.");
    }

    private async Task PayCustomerDebtAsync()
    {
        var cust = GetSelectedCustomer();
        if (cust is null) { ErpTheme.ShowError("اختر العميل أولاً."); return; }

        using var dlg = new Form
        {
            Text = $"تسديد دين: {cust.Name} (المتبقي: {cust.TotalDebt:N2})",
            Size = new Size(460, 320),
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

        var txtAmt = new TextBox { Text = cust.TotalDebt.ToString("0.00"), Dock = DockStyle.Fill };
        var cmbPm = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        cmbPm.Items.AddRange(new object[] { "نقدي (الصندوق 1001)", "محفظة إلكترونية / حوالة (1002)" });
        cmbPm.SelectedIndex = 0;
        var txtWallet = new TextBox { Dock = DockStyle.Fill, Enabled = false, PlaceholderText = "اسم المحفظة أو البنك" };
        var txtRef = new TextBox { Dock = DockStyle.Fill, Enabled = false, PlaceholderText = "رقم المرجع" };
        var txtNotes = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "ملاحظات التسديد" };
        cmbPm.SelectedIndexChanged += (_, _) => { bool w = cmbPm.SelectedIndex == 1; txtWallet.Enabled = w; txtRef.Enabled = w; };

        void Row(string l, Control c)
        {
            grid.Controls.Add(new Label { Text = l, AutoSize = true, Padding = new Padding(0, 6, 0, 0), Font = ErpTheme.BoldFont });
            grid.Controls.Add(c);
        }
        Row("مبلغ التسديد:", txtAmt);
        Row("طريقة الدفع:", cmbPm);
        Row("اسم المحفظة:", txtWallet);
        Row("رقم الحوالة:", txtRef);
        Row("ملاحظات:", txtNotes);

        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(10) };
        var ok = ErpTheme.CreateButton("💵 اعتماد التسديد", ErpTheme.Emerald, 140);
        var cancel = ErpTheme.CreateOutlineButton("إلغاء", ErpTheme.TextMuted, 90);
        ok.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        btns.Controls.AddRange(new Control[] { cancel, ok });

        dlg.Controls.Add(grid);
        dlg.Controls.Add(btns);
        if (dlg.ShowDialog() != DialogResult.OK) return;

        if (!double.TryParse(txtAmt.Text, out double amt) || amt <= 0)
        {
            ErpTheme.ShowError("أدخل مبلغاً صحيحاً.");
            return;
        }

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            string pm = cmbPm.SelectedIndex == 1 ? "wallet" : "cash";
            bool offline = await _hrSvc.RecordCustomerDebtPaymentAsync(cust.Id, amt, txtNotes.Text, pm, txtWallet.Text, txtRef.Text);
            await LoadCustomersAsync();
            _ = _session.GetNavAlertsAsync();
            ErpTheme.ShowSuccess(offline
                ? "تم حفظ التسديد في الذاكرة المحلية للمزامنة التلقائية."
                : $"تم تحصيل {amt:N2} {_session.CurrentStore.Currency} وتوليد القيد المحاسبي بنجاح.");
        });
    }

    private async Task AdjustPointsAsync()
    {
        var cust = GetSelectedCustomer();
        if (cust is null) { ErpTheme.ShowError("اختر العميل أولاً."); return; }
        var raw = ErpTheme.PromptInput("تعديل نقاط الولاء", $"رصيد النقاط الحالي لـ {cust.Name}: {cust.LoyaltyPoints:N1}\nأدخل مقدار الإضافة (+) أو الخصم (-):", "10");
        if (raw is null || !double.TryParse(raw, out double delta) || Math.Abs(delta) < 0.001) return;

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _hrSvc.AdjustLoyaltyPointsAsync(cust.Id, delta);
            await LoadCustomersAsync();
        }, "تم تحديث رصيد نقاط الولاء.");
    }

    private async Task ShowCustomerStatementAsync()
    {
        var cust = GetSelectedCustomer();
        if (cust is null) { ErpTheme.ShowError("اختر العميل أولاً."); return; }

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var st = await _hrSvc.GetCustomerStatementAsync(cust.Id);
            if (st is null) { ErpTheme.ShowError("تعذر تحميل كشف الحساب."); return; }

            using var dlg = new Form
            {
                Text = $"كشف حساب العميل: {st.Customer.Name}",
                Size = new Size(880, 560),
                StartPosition = FormStartPosition.CenterParent,
                RightToLeft = RightToLeft.Yes,
                RightToLeftLayout = true,
                BackColor = ErpTheme.Canvas,
                Font = ErpTheme.BodyFont,
            };

            var hdr = new Panel { Dock = DockStyle.Top, Height = 54, BackColor = Color.White, Padding = new Padding(12) };
            var lbl = new Label
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                Font = ErpTheme.BoldFont,
                ForeColor = ErpTheme.Navy,
                Text = $"العميل: {st.Customer.Name}  |  الهاتف: {st.Customer.Phone}  |  المديونية: {st.Customer.TotalDebt:N2}  |  النقاط: {st.Customer.LoyaltyPoints:N1}",
            };
            var grid = ErpTheme.CreateGrid();
            grid.Columns.AddRange(
                new DataGridViewTextBoxColumn { HeaderText = "التاريخ", FillWeight = 95 },
                new DataGridViewTextBoxColumn { HeaderText = "نوع الحركة", FillWeight = 90 },
                new DataGridViewTextBoxColumn { HeaderText = "المرجع", FillWeight = 90 },
                new DataGridViewTextBoxColumn { HeaderText = "مدين (+)", FillWeight = 75 },
                new DataGridViewTextBoxColumn { HeaderText = "دائن (-)", FillWeight = 75 },
                new DataGridViewTextBoxColumn { HeaderText = "البيان", FillWeight = 150 }
            );
            foreach (var m in st.Movements)
                grid.Rows.Add(m.Date, m.Kind, m.Reference, $"{m.Debit:N2}", $"{m.Credit:N2}", m.Notes);

            var btnWhatsapp = ErpTheme.CreateButton("📲 نسخ مطالبة واتساب", ErpTheme.Emerald);
            btnWhatsapp.Click += (_, _) =>
            {
                string msg = $"السلام عليكم {st.Customer.Name}،\nنود تذكيركم بأن رصيد حسابكم المستحق لدى {_session.CurrentStore.StoreName} هو {st.Customer.TotalDebt:N2} {_session.CurrentStore.Currency}.\nرصيد نقاطكم: {st.Customer.LoyaltyPoints:N1}.\nشكراً لتعاملكم معنا.";
                Clipboard.SetText(msg);
                ErpTheme.ShowSuccess("تم نسخ نص تذكير الواتساب إلى الحافظة.");
            };

            var topTools = new FlowLayoutPanel { Dock = DockStyle.Left, AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
            topTools.Controls.Add(btnWhatsapp);
            topTools.Controls.Add(ErpTheme.CreateExportToolbar(grid, $"كشف حساب {st.Customer.Name}", () => _session.CurrentStore.StoreName));

            hdr.Controls.Add(topTools);
            hdr.Controls.Add(lbl);
            dlg.Controls.Add(grid);
            dlg.Controls.Add(hdr);
            dlg.ShowDialog();
        });
    }

    private async Task OpenAddSupplierDialogAsync()
    {
        using var dlg = new Form
        {
            Text = "إضافة مورد جديد",
            Size = new Size(460, 340),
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

        TextBox AddRow(string l, string val = "")
        {
            grid.Controls.Add(new Label { Text = l, AutoSize = true, Padding = new Padding(0, 6, 0, 0), Font = ErpTheme.BoldFont });
            var tb = new TextBox { Text = val, Dock = DockStyle.Fill };
            grid.Controls.Add(tb);
            return tb;
        }
        var txtName = AddRow("اسم المورد / الشركة:");
        var txtPhone = AddRow("رقم الهاتف:");
        var txtAddr = AddRow("العنوان:");
        var txtDebt = AddRow("رصيد افتتاحي دائن له:", "0");
        var txtNotes = AddRow("ملاحظات:");

        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(10) };
        var ok = ErpTheme.CreateButton("💾 حفظ المورد", ErpTheme.Emerald, 120);
        var cancel = ErpTheme.CreateOutlineButton("إلغاء", ErpTheme.TextMuted, 90);
        ok.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        btns.Controls.AddRange(new Control[] { cancel, ok });

        dlg.Controls.Add(grid);
        dlg.Controls.Add(btns);
        if (dlg.ShowDialog() != DialogResult.OK) return;

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            double.TryParse(txtDebt.Text, out double d);
            await _invSvc.AddSupplierAsync(txtName.Text, txtPhone.Text, txtAddr.Text, d, txtNotes.Text);
            await LoadSuppliersAsync();
        }, "تمت إضافة المورد بنجاح.");
    }

    private async Task PaySupplierAsync()
    {
        var sup = GetSelectedSupplier();
        if (sup is null) { ErpTheme.ShowError("اختر المورد أولاً."); return; }

        using var dlg = new Form
        {
            Text = $"سداد دفعة للمورد: {sup.Name} (المستحق: {sup.TotalDebt:N2})",
            Size = new Size(440, 280),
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

        var txtAmt = new TextBox { Text = sup.TotalDebt.ToString("0.00"), Dock = DockStyle.Fill };
        var cmbPm = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        cmbPm.Items.AddRange(new object[] { "نقدي (1001)", "محفظة / حوالة بنكية (1002)" });
        cmbPm.SelectedIndex = 0;
        var txtWallet = new TextBox { Dock = DockStyle.Fill, Enabled = false };
        var txtNotes = new TextBox { Dock = DockStyle.Fill };
        cmbPm.SelectedIndexChanged += (_, _) => txtWallet.Enabled = cmbPm.SelectedIndex == 1;

        grid.Controls.Add(new Label { Text = "المبلغ:", AutoSize = true }); grid.Controls.Add(txtAmt);
        grid.Controls.Add(new Label { Text = "طريقة الدفع:", AutoSize = true }); grid.Controls.Add(cmbPm);
        grid.Controls.Add(new Label { Text = "اسم المحفظة:", AutoSize = true }); grid.Controls.Add(txtWallet);
        grid.Controls.Add(new Label { Text = "ملاحظات:", AutoSize = true }); grid.Controls.Add(txtNotes);

        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(10) };
        var ok = ErpTheme.CreateButton("💸 اعتماد السداد", ErpTheme.Navy, 130);
        var cancel = ErpTheme.CreateOutlineButton("إلغاء", ErpTheme.TextMuted, 90);
        ok.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        btns.Controls.AddRange(new Control[] { cancel, ok });

        dlg.Controls.Add(grid);
        dlg.Controls.Add(btns);
        if (dlg.ShowDialog() != DialogResult.OK) return;

        if (!double.TryParse(txtAmt.Text, out double amt) || amt <= 0)
        {
            ErpTheme.ShowError("أدخل مبلغاً صحيحاً.");
            return;
        }

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _invSvc.RecordSupplierPaymentAsync(sup.Id, amt, cmbPm.SelectedIndex == 1 ? "wallet" : "cash", txtWallet.Text, txtNotes.Text);
            await LoadSuppliersAsync();
        }, "تم تسجيل دفعة المورد وترحيل القيد المحاسبي.");
    }

    private async Task ShowSupplierStatementAsync()
    {
        var sup = GetSelectedSupplier();
        if (sup is null) { ErpTheme.ShowError("اختر المورد أولاً."); return; }

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var st = await _invSvc.GetSupplierStatementAsync(sup.Id);
            if (st is null) { ErpTheme.ShowError("تعذر تحميل كشف الحساب."); return; }

            using var dlg = new Form
            {
                Text = $"كشف حساب المورد: {st.Supplier.Name}",
                Size = new Size(860, 520),
                StartPosition = FormStartPosition.CenterParent,
                RightToLeft = RightToLeft.Yes,
                RightToLeftLayout = true,
                BackColor = ErpTheme.Canvas,
                Font = ErpTheme.BodyFont,
            };
            var hdr = new Panel { Dock = DockStyle.Top, Height = 52, BackColor = Color.White, Padding = new Padding(12) };
            var lbl = new Label
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                Font = ErpTheme.BoldFont,
                ForeColor = ErpTheme.Navy,
                Text = $"المورد: {st.Supplier.Name} | الهاتف: {st.Supplier.Phone} | الرصيد المستحق له: {st.Supplier.TotalDebt:N2}",
            };
            var grid = ErpTheme.CreateGrid();
            grid.Columns.AddRange(
                new DataGridViewTextBoxColumn { HeaderText = "التاريخ", FillWeight = 95 },
                new DataGridViewTextBoxColumn { HeaderText = "البيان", FillWeight = 90 },
                new DataGridViewTextBoxColumn { HeaderText = "المرجع", FillWeight = 90 },
                new DataGridViewTextBoxColumn { HeaderText = "مسدد (مدين)", FillWeight = 80 },
                new DataGridViewTextBoxColumn { HeaderText = "مشتريات (دائن)", FillWeight = 80 },
                new DataGridViewTextBoxColumn { HeaderText = "ملاحظات", FillWeight = 140 }
            );
            foreach (var m in st.Movements)
                grid.Rows.Add(m.Date, m.Kind, m.Reference, $"{m.Debit:N2}", $"{m.Credit:N2}", m.Notes);

            var tools = new FlowLayoutPanel { Dock = DockStyle.Left, AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
            tools.Controls.Add(ErpTheme.CreateExportToolbar(grid, $"كشف حساب مورد {st.Supplier.Name}", () => _session.CurrentStore.StoreName));
            hdr.Controls.Add(tools);
            hdr.Controls.Add(lbl);
            dlg.Controls.Add(grid);
            dlg.Controls.Add(hdr);
            dlg.ShowDialog();
        });
    }
}
