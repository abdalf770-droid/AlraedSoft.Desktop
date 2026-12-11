using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using AlraedSoft.Desktop.Models;
using AlraedSoft.Desktop.Services;
using AlraedSoft.Desktop.UI.Theme;

namespace AlraedSoft.Desktop.UI.Views;

// ==================== 1. Employees, Advances & Payroll ====================

public sealed class EmployeesAndPayrollView : UserControl
{
    private readonly SessionContext _session;
    private readonly CustomersHrModulesService _hrSvc;
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill, Font = ErpTheme.BoldFont };

    private readonly DataGridView _empGrid = ErpTheme.CreateGrid();
    private readonly DataGridView _advGrid = ErpTheme.CreateGrid();
    private readonly DataGridView _payGrid = ErpTheme.CreateGrid();
    private readonly TextBox _txtPayMonth = new() { Width = 100, Text = DateTime.Now.ToString("yyyy-MM"), Font = ErpTheme.BoldFont };
    private List<EmployeeRowDto> _employees = new();
    private Dictionary<int, (double SalesTotal, double CommissionEarned)> _liveComm = new();

    public EmployeesAndPayrollView(SessionContext session, CustomersHrModulesService hrSvc)
    {
        _session = session;
        _hrSvc = hrSvc;
        Dock = DockStyle.Fill;
        BackColor = ErpTheme.Canvas;
        RightToLeft = RightToLeft.Yes;
        BuildUi();
    }

    public void SelectTab(int idx)
    {
        if (idx >= 0 && idx < _tabs.TabPages.Count) _tabs.SelectedIndex = idx;
    }

    private void BuildUi()
    {
        Padding = new Padding(16, 12, 16, 14);
        var btnEmp = ErpTheme.CreateButton("👥 الموظفون والصلاحيات", ErpTheme.RoyalBlue);
        var btnPay = ErpTheme.CreateOutlineButton("💼 الرواتب والسلف والعمولات", ErpTheme.Emerald);
        btnEmp.Click += (_, _) => SelectTab(0);
        btnPay.Click += (_, _) => SelectTab(1);

        var header = ErpTheme.CreatePageHeader(
            "إدارة الموظفين والرواتب والعمولات",
            "إدارة حسابات الموظفين وصلاحيات الوصول، صرف السلف النقدية، واحتساب الرواتب والعمولات",
            "👔",
            btnEmp, btnPay);

        var t1 = new TabPage("👥 الموظفون والصلاحيات") { BackColor = ErpTheme.Canvas, Padding = new Padding(8) };
        var empBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White, Padding = new Padding(8) };
        var btnAdd = ErpTheme.CreateButton("➕ إضافة موظف", ErpTheme.Emerald);
        var btnEdit = ErpTheme.CreateOutlineButton("✏️ تعديل الصلاحيات والراتب", ErpTheme.RoyalBlue);
        var btnDel = ErpTheme.CreateOutlineButton("🗑️ حذف موظف", ErpTheme.Crimson);
        var btnRef = ErpTheme.CreateButton("🔄 تحديث", ErpTheme.Navy);

        btnAdd.Click += async (_, _) => await OpenEmployeeDialogAsync(null);
        btnEdit.Click += async (_, _) =>
        {
            var e = GetSelectedEmployee();
            if (e is null) { ErpTheme.ShowError("اختر موظفاً أولاً."); return; }
            await OpenEmployeeDialogAsync(e);
        };
        btnDel.Click += async (_, _) =>
        {
            var e = GetSelectedEmployee();
            if (e is null) return;
            if (!ErpTheme.Confirm($"حذف الموظف \"{e.Fullname}\"؟")) return;
            await ErpTheme.RunSafeAsync(this, async () => { await _hrSvc.DeleteEmployeeAsync(e.Id); await LoadAllAsync(); });
        };
        btnRef.Click += async (_, _) => await LoadAllAsync();

        empBar.Controls.AddRange(new Control[] { btnAdd, btnEdit, btnDel, btnRef, ErpTheme.CreateExportToolbar(_empGrid, "قائمة الموظفين") });
        _empGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "Id", HeaderText = "#", Width = 50, FillWeight = 30 },
            new DataGridViewTextBoxColumn { HeaderText = "الاسم الكامل", FillWeight = 120 },
            new DataGridViewTextBoxColumn { HeaderText = "اسم المستخدم", FillWeight = 90 },
            new DataGridViewTextBoxColumn { HeaderText = "الدور", FillWeight = 70 },
            new DataGridViewTextBoxColumn { HeaderText = "الراتب الأساسي", FillWeight = 85 },
            new DataGridViewTextBoxColumn { HeaderText = "نسبة العمولة %", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "مبيعات الشهر", FillWeight = 85 },
            new DataGridViewTextBoxColumn { HeaderText = "العمولة المستحقة", FillWeight = 85 },
            new DataGridViewTextBoxColumn { HeaderText = "الصلاحيات", FillWeight = 150 }
        );
        t1.Controls.Add(_empGrid);
        t1.Controls.Add(empBar);

        var t2 = new TabPage("💼 الرواتب والسلف والعمولات") { BackColor = ErpTheme.Canvas, Padding = new Padding(8) };
        var payBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White, Padding = new Padding(8), WrapContents = true };
        var btnLoadPay = ErpTheme.CreateButton("🔄 تحميل مسير الشهر", ErpTheme.RoyalBlue);
        var btnAdv = ErpTheme.CreateButton("💵 صرف سلفة نقدية", ErpTheme.Amber);
        var btnRunPay = ErpTheme.CreateButton("💳 صرف راتب الشهر", ErpTheme.Emerald);
        btnLoadPay.Click += async (_, _) => await LoadAllAsync();
        btnAdv.Click += async (_, _) => await OpenAdvanceDialogAsync();
        btnRunPay.Click += async (_, _) => await OpenRunPayrollDialogAsync();

        payBar.Controls.AddRange(new Control[]
        {
            new Label { Text = "الشهر (YYYY-MM):", AutoSize = true, Margin = new Padding(6, 7, 6, 0) },
            _txtPayMonth, btnLoadPay, btnAdv, btnRunPay,
            ErpTheme.CreateExportToolbar(_payGrid, "مسير الرواتب")
        });

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 240 };
        _advGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "#", FillWeight = 32 },
            new DataGridViewTextBoxColumn { HeaderText = "الموظف", FillWeight = 110 },
            new DataGridViewTextBoxColumn { HeaderText = "نوع السلفة", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "المبلغ", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "التاريخ", FillWeight = 90 },
            new DataGridViewTextBoxColumn { HeaderText = "التفاصيل / الفاتورة", FillWeight = 150 }
        );
        _payGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "#", FillWeight = 32 },
            new DataGridViewTextBoxColumn { HeaderText = "الموظف", FillWeight = 110 },
            new DataGridViewTextBoxColumn { HeaderText = "الشهر", FillWeight = 65 },
            new DataGridViewTextBoxColumn { HeaderText = "الأساسي", FillWeight = 70 },
            new DataGridViewTextBoxColumn { HeaderText = "العمولة", FillWeight = 70 },
            new DataGridViewTextBoxColumn { HeaderText = "المكافآت", FillWeight = 70 },
            new DataGridViewTextBoxColumn { HeaderText = "خصم السلف", FillWeight = 70 },
            new DataGridViewTextBoxColumn { HeaderText = "الصافي المدفوع", FillWeight = 85 },
            new DataGridViewTextBoxColumn { HeaderText = "تاريخ الصرف", FillWeight = 90 }
        );
        split.Panel1.Controls.Add(_payGrid);
        split.Panel2.Controls.Add(_advGrid);
        t2.Controls.Add(split);
        t2.Controls.Add(payBar);

        _tabs.TabPages.AddRange(new[] { t1, t2 });
        Controls.Add(_tabs);
        Controls.Add(header);
    }

    public async Task LoadAllAsync()
    {
        if (_session.IsOfflineMode) return;
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var (emps, advs, runs, comms) = await _hrSvc.GetPayrollDashboardAsync(_txtPayMonth.Text);
            _employees = emps;
            _liveComm = comms;

            _empGrid.Rows.Clear();
            foreach (var e in emps)
            {
                var (st, ce) = comms.TryGetValue(e.Id, out var c) ? c : (0, 0);
                string permsText = e.Role is "store_admin" or "admin"
                    ? "كامل صلاحيات المتجر"
                    : string.Join("، ", e.Permissions.Select(p => PermissionKeys.Labels.TryGetValue(p, out var l) ? l : p));
                _empGrid.Rows.Add(e.Id, e.Fullname, e.Username, e.Role, $"{e.BaseSalary:N2}", $"{e.CommissionRate:N1}%", $"{st:N2}", $"{ce:N2}", permsText);
            }

            _advGrid.Rows.Clear();
            foreach (var a in advs)
                _advGrid.Rows.Add(a.Id, a.EmployeeName, a.AdvanceType == "goods" ? "سحب بضاعة" : "سلفة نقدية", $"{a.Amount:N2}", a.AdvanceDate, $"{a.ReceiptNumber} {a.ItemDetails} {a.Notes}".Trim());

            _payGrid.Rows.Clear();
            foreach (var p in runs)
                _payGrid.Rows.Add(p.Id, p.EmployeeName, p.PayMonth, $"{p.BaseSalary:N2}", $"{p.SalesCommission:N2}", $"{p.Bonuses:N2}", $"{p.AdvancesDeducted:N2}", $"{p.NetPaid:N2}", p.PaidDate);
        });
    }

    private EmployeeRowDto? GetSelectedEmployee()
    {
        if (_empGrid.CurrentRow is null) return null;
        int id = Convert.ToInt32(_empGrid.CurrentRow.Cells["Id"].Value);
        return _employees.FirstOrDefault(e => e.Id == id);
    }

    private async Task OpenEmployeeDialogAsync(EmployeeRowDto? existing)
    {
        using var dlg = new Form
        {
            Text = existing is null ? "إضافة موظف جديد" : $"تعديل: {existing.Fullname}",
            Size = new Size(500, 490),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            BackColor = Color.White,
            Font = ErpTheme.BodyFont,
        };
        var pnl = new TableLayoutPanel { Dock = DockStyle.Top, Height = 205, ColumnCount = 2, Padding = new Padding(12) };
        pnl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        pnl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));

        var txtFull = new TextBox { Dock = DockStyle.Fill, Text = existing?.Fullname ?? "" };
        var txtUser = new TextBox { Dock = DockStyle.Fill, Text = existing?.Username ?? "", Enabled = existing is null };
        var txtPass = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true, PlaceholderText = existing is null ? "كلمة المرور" : "اتركه فارغاً للإبقاء" };
        var txtSal = new TextBox { Dock = DockStyle.Fill, Text = (existing?.BaseSalary ?? 0).ToString("0.##") };
        var txtComm = new TextBox { Dock = DockStyle.Fill, Text = (existing?.CommissionRate ?? 0).ToString("0.##") };

        pnl.Controls.Add(new Label { Text = "الاسم الكامل:", AutoSize = true }); pnl.Controls.Add(txtFull);
        pnl.Controls.Add(new Label { Text = "اسم المستخدم:", AutoSize = true }); pnl.Controls.Add(txtUser);
        pnl.Controls.Add(new Label { Text = "كلمة المرور:", AutoSize = true }); pnl.Controls.Add(txtPass);
        pnl.Controls.Add(new Label { Text = "الراتب الأساسي:", AutoSize = true }); pnl.Controls.Add(txtSal);
        pnl.Controls.Add(new Label { Text = "نسبة العمولة %:", AutoSize = true }); pnl.Controls.Add(txtComm);

        var chkBox = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, Font = ErpTheme.BodyFont };
        var permKeys = PermissionKeys.All;
        for (int i = 0; i < permKeys.Length; i++)
        {
            string k = permKeys[i];
            chkBox.Items.Add(PermissionKeys.Labels[k], existing?.Permissions.Contains(k) == true);
        }

        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(10) };
        var ok = ErpTheme.CreateButton("💾 حفظ", ErpTheme.Emerald, 110);
        var cancel = ErpTheme.CreateOutlineButton("إلغاء", ErpTheme.TextMuted, 90);
        ok.DialogResult = DialogResult.OK; cancel.DialogResult = DialogResult.Cancel;
        btns.Controls.AddRange(new Control[] { cancel, ok });

        dlg.Controls.Add(chkBox); dlg.Controls.Add(pnl); dlg.Controls.Add(btns);
        if (dlg.ShowDialog() != DialogResult.OK) return;

        var selectedPerms = new List<string>();
        for (int i = 0; i < permKeys.Length; i++)
            if (chkBox.GetItemChecked(i)) selectedPerms.Add(permKeys[i]);

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            double.TryParse(txtSal.Text, out double sal);
            double.TryParse(txtComm.Text, out double cm);
            await _hrSvc.SaveEmployeeAsync(existing?.Id, txtFull.Text, txtUser.Text, txtPass.Text, selectedPerms, sal, cm);
            await LoadAllAsync();
        }, "تم حفظ بيانات الموظف.");
    }

    private async Task OpenAdvanceDialogAsync()
    {
        if (_employees.Count == 0) { ErpTheme.ShowError("لا يوجد موظفون."); return; }
        using var dlg = new Form
        {
            Text = "صرف سلفة نقدية لموظف",
            Size = new Size(420, 230),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            BackColor = Color.White,
        };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));

        var cmbEmp = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        foreach (var e in _employees) cmbEmp.Items.Add(new EmpWrap(e.Id, e.Fullname));
        cmbEmp.SelectedIndex = 0;
        var txtAmt = new TextBox { Dock = DockStyle.Fill, Text = "0" };
        var txtNotes = new TextBox { Dock = DockStyle.Fill };

        grid.Controls.Add(new Label { Text = "الموظف:", AutoSize = true }); grid.Controls.Add(cmbEmp);
        grid.Controls.Add(new Label { Text = "مبلغ السلفة:", AutoSize = true }); grid.Controls.Add(txtAmt);
        grid.Controls.Add(new Label { Text = "ملاحظات:", AutoSize = true }); grid.Controls.Add(txtNotes);

        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(8) };
        var ok = ErpTheme.CreateButton("💵 صرف السلفة", ErpTheme.Amber, 120);
        var cancel = ErpTheme.CreateOutlineButton("إلغاء", ErpTheme.TextMuted, 80);
        ok.DialogResult = DialogResult.OK; cancel.DialogResult = DialogResult.Cancel;
        btns.Controls.AddRange(new Control[] { cancel, ok });

        dlg.Controls.Add(grid); dlg.Controls.Add(btns);
        if (dlg.ShowDialog() != DialogResult.OK) return;
        if (cmbEmp.SelectedItem is not EmpWrap ew || !double.TryParse(txtAmt.Text, out double amt) || amt <= 0) return;

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _hrSvc.RecordEmployeeAdvanceAsync(ew.Id, amt, txtNotes.Text);
            await LoadAllAsync();
        }, "تم صرف السلفة وتسجيل القيد المحاسبي.");
    }

    private async Task OpenRunPayrollDialogAsync()
    {
        if (_employees.Count == 0) { ErpTheme.ShowError("لا يوجد موظفون."); return; }
        using var dlg = new Form
        {
            Text = $"صرف راتب شهر {_txtPayMonth.Text}",
            Size = new Size(450, 310),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            BackColor = Color.White,
        };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));

        var cmbEmp = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        foreach (var e in _employees) cmbEmp.Items.Add(new EmpWrap(e.Id, e.Fullname));
        var txtBonus = new TextBox { Dock = DockStyle.Fill, Text = "0" };
        var txtComm = new TextBox { Dock = DockStyle.Fill, Text = "0" };
        var txtDed = new TextBox { Dock = DockStyle.Fill, Text = "0" };
        var txtNotes = new TextBox { Dock = DockStyle.Fill };
        cmbEmp.SelectedIndexChanged += (_, _) =>
        {
            if (cmbEmp.SelectedItem is EmpWrap ew && _liveComm.TryGetValue(ew.Id, out var c))
                txtComm.Text = c.CommissionEarned.ToString("0.00");
        };
        cmbEmp.SelectedIndex = 0;

        grid.Controls.Add(new Label { Text = "الموظف:", AutoSize = true }); grid.Controls.Add(cmbEmp);
        grid.Controls.Add(new Label { Text = "مكافآت وحوافز:", AutoSize = true }); grid.Controls.Add(txtBonus);
        grid.Controls.Add(new Label { Text = "عمولة المبيعات:", AutoSize = true }); grid.Controls.Add(txtComm);
        grid.Controls.Add(new Label { Text = "خصومات/جزاءات:", AutoSize = true }); grid.Controls.Add(txtDed);
        grid.Controls.Add(new Label { Text = "ملاحظات:", AutoSize = true }); grid.Controls.Add(txtNotes);

        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(8) };
        var ok = ErpTheme.CreateButton("💳 اعتماد وصرف الراتب", ErpTheme.Emerald, 160);
        var cancel = ErpTheme.CreateOutlineButton("إلغاء", ErpTheme.TextMuted, 80);
        ok.DialogResult = DialogResult.OK; cancel.DialogResult = DialogResult.Cancel;
        btns.Controls.AddRange(new Control[] { cancel, ok });

        dlg.Controls.Add(grid); dlg.Controls.Add(btns);
        if (dlg.ShowDialog() != DialogResult.OK) return;
        if (cmbEmp.SelectedItem is not EmpWrap ew) return;

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            double.TryParse(txtBonus.Text, out double b);
            double.TryParse(txtComm.Text, out double c);
            double.TryParse(txtDed.Text, out double d);
            await _hrSvc.RunEmployeePayrollAsync(ew.Id, _txtPayMonth.Text, b, c, d, txtNotes.Text);
            await LoadAllAsync();
        }, "تم اعتماد الراتب وتسوية السلف تلقائياً.");
    }

    private sealed record EmpWrap(int Id, string Name) { public override string ToString() => Name; }
}

// ==================== 2. Clinic Appointments & Hotel Rooms ====================

public sealed class ClinicAndHotelView : UserControl
{
    private readonly SessionContext _session;
    private readonly CustomersHrModulesService _hrSvc;
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill, Font = ErpTheme.BoldFont };

    private readonly DataGridView _clinicGrid = ErpTheme.CreateGrid();
    private List<ClinicAppointmentDto> _appts = new();
    private List<CustomerRecord> _patients = new();

    private readonly DataGridView _roomsGrid = ErpTheme.CreateGrid();
    private readonly DataGridView _bookingsGrid = ErpTheme.CreateGrid();
    private List<HotelRoomDto> _rooms = new();

    public ClinicAndHotelView(SessionContext session, CustomersHrModulesService hrSvc)
    {
        _session = session;
        _hrSvc = hrSvc;
        Dock = DockStyle.Fill;
        BackColor = ErpTheme.Canvas;
        RightToLeft = RightToLeft.Yes;
        BuildUi();
    }

    public void SelectInitialSection(string businessType)
    {
        _tabs.SelectedIndex = string.Equals(businessType, "hotel", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    private void BuildUi()
    {
        Padding = new Padding(16, 12, 16, 14);
        var btnCl = ErpTheme.CreateButton("🩺 العيادات والمواعيد", ErpTheme.RoyalBlue);
        var btnHt = ErpTheme.CreateOutlineButton("🏨 الفنادق والغرف", ErpTheme.Navy);
        btnCl.Click += (_, _) => _tabs.SelectedIndex = 0;
        btnHt.Click += (_, _) => _tabs.SelectedIndex = 1;

        var header = ErpTheme.CreatePageHeader(
            "الأنشطة المتخصصة — العيادات والفنادق",
            "إدارة مواعيد وجلسات المرضى، أو غرف الفنادق وتسجيل الدخول والخروج",
            "🏥",
            btnCl, btnHt);

        var tClinic = new TabPage("🩺 العيادات والمواعيد الطبية") { BackColor = ErpTheme.Canvas, Padding = new Padding(8) };
        var cBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White, Padding = new Padding(8) };
        var btnNewAppt = ErpTheme.CreateButton("➕ حجز موعد / جلسة", ErpTheme.Emerald);
        var btnStatus = ErpTheme.CreateOutlineButton("🔄 تحديث الحالة والملاحظات", ErpTheme.RoyalBlue);
        var btnRefC = ErpTheme.CreateButton("تحديث", ErpTheme.Navy);
        btnNewAppt.Click += async (_, _) => await OpenAppointmentDialogAsync();
        btnStatus.Click += async (_, _) => await UpdateApptStatusAsync();
        btnRefC.Click += async (_, _) => await LoadAllAsync();
        cBar.Controls.AddRange(new Control[] { btnNewAppt, btnStatus, btnRefC, ErpTheme.CreateExportToolbar(_clinicGrid, "مواعيد العيادة") });

        _clinicGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "Id", HeaderText = "#", Width = 50, FillWeight = 30 },
            new DataGridViewTextBoxColumn { HeaderText = "المريض", FillWeight = 120 },
            new DataGridViewTextBoxColumn { HeaderText = "موعد الجلسة", FillWeight = 95 },
            new DataGridViewTextBoxColumn { HeaderText = "الخطة العلاجية", FillWeight = 130 },
            new DataGridViewTextBoxColumn { HeaderText = "الرسوم", FillWeight = 70 },
            new DataGridViewTextBoxColumn { HeaderText = "المدفوع", FillWeight = 70 },
            new DataGridViewTextBoxColumn { HeaderText = "الحالة", FillWeight = 70 },
            new DataGridViewTextBoxColumn { HeaderText = "ملاحظات", FillWeight = 110 }
        );
        tClinic.Controls.Add(_clinicGrid);
        tClinic.Controls.Add(cBar);

        var tHotel = new TabPage("🏨 الفنادق والغرف والنزلاء") { BackColor = ErpTheme.Canvas, Padding = new Padding(8) };
        var hBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White, Padding = new Padding(8), WrapContents = true };
        var btnAddRoom = ErpTheme.CreateButton("➕ إضافة غرفة / جناح", ErpTheme.RoyalBlue);
        var btnCheckin = ErpTheme.CreateButton("🔑 تسكين نزيل (Check-In)", ErpTheme.Emerald);
        var btnCheckout = ErpTheme.CreateButton("🧾 مغادرة وتصفية (Check-Out)", ErpTheme.Crimson);
        var btnCleanDone = ErpTheme.CreateOutlineButton("✨ جاهزة للتسكين", ErpTheme.Navy);
        btnAddRoom.Click += async (_, _) => await OpenAddRoomDialogAsync();
        btnCheckin.Click += async (_, _) => await OpenCheckinDialogAsync();
        btnCheckout.Click += async (_, _) => await OpenCheckoutDialogAsync();
        btnCleanDone.Click += async (_, _) => await MarkRoomAvailableAsync();

        hBar.Controls.AddRange(new Control[] { btnAddRoom, btnCheckin, btnCheckout, btnCleanDone, ErpTheme.CreateExportToolbar(_bookingsGrid, "حجوزات الفندق") });

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 240 };
        _roomsGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "Id", HeaderText = "#", Width = 50, FillWeight = 30 },
            new DataGridViewTextBoxColumn { HeaderText = "رقم الغرفة", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "النوع", FillWeight = 100 },
            new DataGridViewTextBoxColumn { HeaderText = "سعر الليلة", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "الحالة", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "النزيل الحالي", FillWeight = 120 },
            new DataGridViewTextBoxColumn { HeaderText = "ملاحظات", FillWeight = 100 }
        );
        _bookingsGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "#", FillWeight = 30 },
            new DataGridViewTextBoxColumn { HeaderText = "النزيل", FillWeight = 110 },
            new DataGridViewTextBoxColumn { HeaderText = "الهاتف", FillWeight = 85 },
            new DataGridViewTextBoxColumn { HeaderText = "الدخول", FillWeight = 90 },
            new DataGridViewTextBoxColumn { HeaderText = "الخروج", FillWeight = 90 },
            new DataGridViewTextBoxColumn { HeaderText = "الليالي", FillWeight = 50 },
            new DataGridViewTextBoxColumn { HeaderText = "الإجمالي", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "المدفوع", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "الحالة", FillWeight = 75 }
        );
        split.Panel1.Controls.Add(_roomsGrid);
        split.Panel2.Controls.Add(_bookingsGrid);
        tHotel.Controls.Add(split);
        tHotel.Controls.Add(hBar);

        _tabs.TabPages.AddRange(new[] { tClinic, tHotel });
        Controls.Add(_tabs);
        Controls.Add(header);
    }

    public async Task LoadAllAsync()
    {
        if (_session.IsOfflineMode) return;
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var (appts, patients) = await _hrSvc.GetClinicDashboardAsync();
            _appts = appts;
            _patients = patients;
            _clinicGrid.Rows.Clear();
            foreach (var a in appts)
                _clinicGrid.Rows.Add(a.Id, a.PatientName, a.AppointmentDate, a.TreatmentPlan, $"{a.TotalFee:N2}", $"{a.PaidAmount:N2}", a.Status, a.SessionNotes);

            var (rooms, history) = await _hrSvc.GetHotelDashboardAsync();
            _rooms = rooms;
            _roomsGrid.Rows.Clear();
            foreach (var r in rooms)
            {
                string st = r.Status == "occupied" ? "مشغولة" : r.Status == "cleaning" ? "تنظيف" : "متاحة";
                _roomsGrid.Rows.Add(r.Id, r.RoomNumber, r.RoomType, $"{r.NightlyRate:N2}", st, r.ActiveBooking?.GuestName ?? "-", r.Notes);
            }
            _bookingsGrid.Rows.Clear();
            foreach (var b in history)
                _bookingsGrid.Rows.Add(b.Id, b.GuestName, b.GuestPhone, b.CheckInDate, b.CheckOutDate, b.Nights, $"{b.TotalAmount:N2}", $"{b.PaidAmount:N2}", b.Status);
        });
    }

    private async Task OpenAppointmentDialogAsync()
    {
        if (_patients.Count == 0) { ErpTheme.ShowError("أضف مريضاً من شاشة العملاء أولاً."); return; }
        using var dlg = new Form
        {
            Text = "تسجيل موعد / جلسة علاجية",
            Size = new Size(460, 340),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            BackColor = Color.White,
        };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));

        var cmbPat = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        foreach (var p in _patients) cmbPat.Items.Add(new IdItem(p.Id, p.Name));
        cmbPat.SelectedIndex = 0;
        var txtDate = new TextBox { Dock = DockStyle.Fill, Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm") };
        var txtPlan = new TextBox { Dock = DockStyle.Fill };
        var txtFee = new TextBox { Dock = DockStyle.Fill, Text = "0" };
        var txtPaid = new TextBox { Dock = DockStyle.Fill, Text = "0" };
        var txtNotes = new TextBox { Dock = DockStyle.Fill };

        grid.Controls.Add(new Label { Text = "المريض:", AutoSize = true }); grid.Controls.Add(cmbPat);
        grid.Controls.Add(new Label { Text = "تاريخ الموعد:", AutoSize = true }); grid.Controls.Add(txtDate);
        grid.Controls.Add(new Label { Text = "خطة العلاج:", AutoSize = true }); grid.Controls.Add(txtPlan);
        grid.Controls.Add(new Label { Text = "إجمالي الرسوم:", AutoSize = true }); grid.Controls.Add(txtFee);
        grid.Controls.Add(new Label { Text = "المدفوع:", AutoSize = true }); grid.Controls.Add(txtPaid);
        grid.Controls.Add(new Label { Text = "ملاحظات:", AutoSize = true }); grid.Controls.Add(txtNotes);

        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(8) };
        var ok = ErpTheme.CreateButton("💾 حفظ الموعد", ErpTheme.Emerald, 120);
        var cancel = ErpTheme.CreateOutlineButton("إلغاء", ErpTheme.TextMuted, 80);
        ok.DialogResult = DialogResult.OK; cancel.DialogResult = DialogResult.Cancel;
        btns.Controls.AddRange(new Control[] { cancel, ok });

        dlg.Controls.Add(grid); dlg.Controls.Add(btns);
        if (dlg.ShowDialog() != DialogResult.OK) return;
        if (cmbPat.SelectedItem is not IdItem pit) return;

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            double.TryParse(txtFee.Text, out double fee);
            double.TryParse(txtPaid.Text, out double paid);
            await _hrSvc.SaveClinicAppointmentAsync(pit.Id, txtDate.Text, txtPlan.Text, txtNotes.Text, fee, paid, "مجدول");
            await LoadAllAsync();
        }, "تم حفظ الموعد الطبي.");
    }

    private async Task UpdateApptStatusAsync()
    {
        if (_clinicGrid.CurrentRow is null) return;
        int id = Convert.ToInt32(_clinicGrid.CurrentRow.Cells["Id"].Value);
        var ap = _appts.FirstOrDefault(x => x.Id == id);
        if (ap is null) return;
        var note = ErpTheme.PromptInput("تحديث حالة الجلسة إلى مكتملة", "أدخل ملاحظات الجلسة والوصفة:", ap.SessionNotes);
        if (note is null) return;
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _hrSvc.UpdateClinicAppointmentStatusAsync(id, "مكتمل", note);
            await LoadAllAsync();
        });
    }

    private HotelRoomDto? GetSelectedRoom()
    {
        if (_roomsGrid.CurrentRow is null) return null;
        int id = Convert.ToInt32(_roomsGrid.CurrentRow.Cells["Id"].Value);
        return _rooms.FirstOrDefault(r => r.Id == id);
    }

    private async Task OpenAddRoomDialogAsync()
    {
        var num = ErpTheme.PromptInput("إضافة غرفة", "أدخل رقم أو رمز الغرفة / الجناح:", "101");
        if (string.IsNullOrWhiteSpace(num)) return;
        var rateRaw = ErpTheme.PromptInput("سعر الليلة", $"أدخل سعر الليلة للغرفة {num}:", "50");
        if (!double.TryParse(rateRaw, out double rate) || rate <= 0) return;

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _hrSvc.AddHotelRoomAsync(num, "غرفة فندقية", rate, "");
            await LoadAllAsync();
        }, "تمت إضافة الغرفة.");
    }

    private async Task OpenCheckinDialogAsync()
    {
        var rm = GetSelectedRoom();
        if (rm is null) { ErpTheme.ShowError("اختر غرفة من الجدول."); return; }
        if (rm.Status == "occupied") { ErpTheme.ShowError("الغرفة مشغولة حالياً."); return; }

        var guest = ErpTheme.PromptInput($"تسكين غرفة {rm.RoomNumber}", "أدخل اسم النزيل الكامل:");
        if (string.IsNullOrWhiteSpace(guest)) return;
        var nightsRaw = ErpTheme.PromptInput("عدد الليالي", "أدخل عدد الليالي:", "1");
        int.TryParse(nightsRaw, out int nights);
        var advRaw = ErpTheme.PromptInput("دفعة مقدمة", $"الإجمالي المبدئي ({Math.Max(1, nights) * rm.NightlyRate:N2}). أدخل الدفعة المقدمة:", "0");
        double.TryParse(advRaw, out double adv);

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _hrSvc.CheckinGuestAsync(rm.Id, guest, "", Math.Max(1, nights), adv, "");
            await LoadAllAsync();
        }, "تم تسكين النزيل بنجاح.");
    }

    private async Task OpenCheckoutDialogAsync()
    {
        var rm = GetSelectedRoom();
        if (rm?.ActiveBooking is null) { ErpTheme.ShowError("اختر غرفة مشغولة لتسجيل المغادرة."); return; }
        var bk = rm.ActiveBooking;
        double rem = Math.Max(0, bk.TotalAmount - bk.PaidAmount);

        var extraRaw = ErpTheme.PromptInput($"مغادرة غرفة {rm.RoomNumber}", $"النزيل: {bk.GuestName} | المتبقي: {rem:N2}\nأدخل قيمة الخدمات الإضافية إن وجدت:", "0");
        if (extraRaw is null) return;
        double.TryParse(extraRaw, out double extra);
        var payRaw = ErpTheme.PromptInput("المبلغ المحصل عند المغادرة", $"الإجمالي المستحق الآن: {rem + extra:N2}\nأدخل المبلغ المحصل:", (rem + extra).ToString("0.00"));
        if (payRaw is null) return;
        double.TryParse(payRaw, out double pay);

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _hrSvc.CheckoutGuestAsync(bk.Id, extra, pay, "");
            await LoadAllAsync();
        }, "تم تسجيل المغادرة وتصفية الحساب.");
    }

    private async Task MarkRoomAvailableAsync()
    {
        var rm = GetSelectedRoom();
        if (rm is null || rm.Status == "occupied") return;
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _hrSvc.SetHotelRoomStatusAsync(rm.Id, "available");
            await LoadAllAsync();
        });
    }

    private sealed record IdItem(int Id, string Label) { public override string ToString() => Label; }
}

// ==================== 3. Settings, Security, Logs & Backups ====================

public sealed class SettingsAndSecurityView : UserControl
{
    private readonly SessionContext _session;
    private readonly AuthAndAdminService _authSvc;
    private readonly CustomersHrModulesService _hrSvc;
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill, Font = ErpTheme.BoldFont };

    // Store settings controls
    private TextBox _txtStoreName = null!, _txtOwnerName = null!, _txtPhone = null!, _txtAddress = null!, _txtCurrency = null!;
    private ComboBox _cmbBizType = null!;
    private CheckBox _chkExpiry = null!, _chkSerial = null!, _chkFractions = null!;
    private CheckBox _chkTax = null!, _chkLoyalty = null!, _chkBgDefault = null!;
    private TextBox _txtTaxRate = null!, _txtTaxNumber = null!, _txtSecCur = null!, _txtExRate = null!;
    private TextBox _txtLoyUnit = null!, _txtLoyPts = null!, _txtLoyVal = null!, _txtBgUrl = null!;

    // Logs & Backups
    private readonly TextBox _txtAuditSearch = new() { Width = 220, Font = ErpTheme.BodyFont, PlaceholderText = "بحث في سجل التدقيق..." };
    private readonly DataGridView _auditGrid = ErpTheme.CreateGrid();
    private readonly DataGridView _activityGrid = ErpTheme.CreateGrid();
    private readonly DataGridView _backupsGrid = ErpTheme.CreateGrid();

    public SettingsAndSecurityView(SessionContext session, AuthAndAdminService authSvc, CustomersHrModulesService hrSvc)
    {
        _session = session;
        _authSvc = authSvc;
        _hrSvc = hrSvc;
        Dock = DockStyle.Fill;
        BackColor = ErpTheme.Canvas;
        RightToLeft = RightToLeft.Yes;
        BuildUi();
    }

    public void SelectTab(int idx)
    {
        if (idx >= 0 && idx < _tabs.TabPages.Count) _tabs.SelectedIndex = idx;
    }

    private void BuildUi()
    {
        Padding = new Padding(16, 12, 16, 14);
        var btnCfg = ErpTheme.CreateButton("⚙️ إعدادات المتجر", ErpTheme.RoyalBlue);
        var btnAud = ErpTheme.CreateOutlineButton("🛡️ الرقابة والتدقيق", ErpTheme.Navy);
        var btnBak = ErpTheme.CreateOutlineButton("💾 النسخ الاحتياطي", ErpTheme.Emerald);
        btnCfg.Click += (_, _) => SelectTab(0);
        btnAud.Click += (_, _) => SelectTab(1);
        btnBak.Click += (_, _) => SelectTab(3);

        var header = ErpTheme.CreatePageHeader(
            "إعدادات المتجر والرقابة والنسخ الاحتياطي",
            "تخصيص نشاط المتجر، الضريبة، الولاء، العملة الثانوية، سجل التدقيق، والنسخ الاحتياطي",
            "⚙️",
            btnCfg, btnAud, btnBak);

        var tCfg = new TabPage("⚙️ إعدادات المتجر والضريبة والولاء") { BackColor = ErpTheme.Canvas, Padding = new Padding(10), AutoScroll = true };
        BuildStoreSettingsTab(tCfg);

        var tAudit = new TabPage("🔍 سجل الرقابة والتدقيق (Audit)") { BackColor = ErpTheme.Canvas, Padding = new Padding(8) };
        var aBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White, Padding = new Padding(6) };
        var btnAudSearch = ErpTheme.CreateButton("🔍 بحث", ErpTheme.RoyalBlue);
        btnAudSearch.Click += async (_, _) => await LoadLogsAsync();
        aBar.Controls.AddRange(new Control[] { _txtAuditSearch, btnAudSearch, ErpTheme.CreateExportToolbar(_auditGrid, "سجل الرقابة والتدقيق") });
        _auditGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "#", FillWeight = 32 },
            new DataGridViewTextBoxColumn { HeaderText = "التاريخ", FillWeight = 90 },
            new DataGridViewTextBoxColumn { HeaderText = "المستخدم", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "الإجراء", FillWeight = 95 },
            new DataGridViewTextBoxColumn { HeaderText = "القسم", FillWeight = 90 },
            new DataGridViewTextBoxColumn { HeaderText = "المرجع", FillWeight = 85 },
            new DataGridViewTextBoxColumn { HeaderText = "التفاصيل", FillWeight = 140 }
        );
        tAudit.Controls.Add(_auditGrid);
        tAudit.Controls.Add(aBar);

        var tAct = new TabPage("📜 سجل النشاطات") { BackColor = ErpTheme.Canvas, Padding = new Padding(8) };
        _activityGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "#", FillWeight = 32 },
            new DataGridViewTextBoxColumn { HeaderText = "التاريخ", FillWeight = 90 },
            new DataGridViewTextBoxColumn { HeaderText = "المستخدم", FillWeight = 80 },
            new DataGridViewTextBoxColumn { HeaderText = "الحدث", FillWeight = 110 },
            new DataGridViewTextBoxColumn { HeaderText = "التفاصيل", FillWeight = 160 },
            new DataGridViewTextBoxColumn { HeaderText = "IP", FillWeight = 75 }
        );
        tAct.Controls.Add(_activityGrid);

        var tBak = new TabPage("💾 النسخ الاحتياطي والاستعادة") { BackColor = ErpTheme.Canvas, Padding = new Padding(8) };
        var bBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White, Padding = new Padding(8), WrapContents = true };
        var btnJsonExp = ErpTheme.CreateButton("⬇️ تصدير نسخة JSON كاملة", ErpTheme.Navy);
        var btnExcelExp = ErpTheme.CreateButton("📊 تصدير أرشيف Excel شامل", ErpTheme.Emerald);
        var btnJsonImp = ErpTheme.CreateButton("⬆️ استعادة من ملف JSON", ErpTheme.Crimson);

        btnJsonExp.Click += async (_, _) => await ExportJsonBackupAsync();
        btnExcelExp.Click += async (_, _) => await ExportFullExcelBackupAsync();
        btnJsonImp.Click += async (_, _) => await RestoreJsonBackupAsync();

        bBar.Controls.AddRange(new Control[] { btnJsonExp, btnExcelExp, btnJsonImp });
        _backupsGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "#", FillWeight = 35 },
            new DataGridViewTextBoxColumn { HeaderText = "التاريخ", FillWeight = 100 },
            new DataGridViewTextBoxColumn { HeaderText = "النوع", FillWeight = 85 },
            new DataGridViewTextBoxColumn { HeaderText = "المسار / الملاحظة", FillWeight = 200 }
        );
        tBak.Controls.Add(_backupsGrid);
        tBak.Controls.Add(bBar);

        _tabs.TabPages.AddRange(new[] { tCfg, tAudit, tAct, tBak });
        Controls.Add(_tabs);
        Controls.Add(header);
    }

    private void BuildStoreSettingsTab(TabPage page)
    {
        var card = ErpTheme.CreateStyledCard(topAccent: ErpTheme.Navy, padding: new Padding(18));
        card.Dock = DockStyle.Top;
        card.AutoSize = true;
        card.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4 };
        for (int i = 0; i < 4; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, i % 2 == 0 ? 18 : 32));

        TextBox AddField(string lbl)
        {
            grid.Controls.Add(new Label { Text = lbl, AutoSize = true, Padding = new Padding(0, 7, 0, 0), Font = ErpTheme.BoldFont });
            var tb = new TextBox { Dock = DockStyle.Fill };
            grid.Controls.Add(tb);
            return tb;
        }

        _txtStoreName = AddField("اسم المتجر:");
        _txtOwnerName = AddField("اسم المالك:");
        _txtPhone = AddField("رقم الهاتف:");
        _txtAddress = AddField("العنوان:");
        _txtCurrency = AddField("العملة الرئيسية:");

        grid.Controls.Add(new Label { Text = "نوع النشاط:", AutoSize = true, Padding = new Padding(0, 7, 0, 0), Font = ErpTheme.BoldFont });
        _cmbBizType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        foreach (var bp in BusinessTypes.All.Values) _cmbBizType.Items.Add(new BizWrap(bp.Code, bp.Label));
        grid.Controls.Add(_cmbBizType);

        _txtSecCur = AddField("العملة الثانوية:");
        _txtExRate = AddField("سعر الصرف للثانوية:");
        _txtTaxRate = AddField("نسبة الضريبة %:");
        _txtTaxNumber = AddField("الرقم الضريبي (ZATCA):");
        _txtLoyUnit = AddField("مبلغ كسب النقاط:");
        _txtLoyPts = AddField("نقاط لكل وحدة:");
        _txtLoyVal = AddField("قيمة النقطة نقداً:");
        _txtBgUrl = AddField("رابط/Base64 الخلفية:");

        var flags = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(4, 10, 4, 10), WrapContents = true };
        _chkExpiry = new CheckBox { Text = "تفعيل الصلاحية", AutoSize = true };
        _chkSerial = new CheckBox { Text = "تفعيل السيريال/IMEI", AutoSize = true };
        _chkFractions = new CheckBox { Text = "تفعيل الكسور والأوزان", AutoSize = true };
        _chkTax = new CheckBox { Text = "تفعيل الضريبة (VAT)", AutoSize = true };
        _chkLoyalty = new CheckBox { Text = "تفعيل نقاط الولاء", AutoSize = true };
        _chkBgDefault = new CheckBox { Text = "استخدام الخلفية الافتراضية للمنصة", AutoSize = true };
        flags.Controls.AddRange(new Control[] { _chkExpiry, _chkSerial, _chkFractions, _chkTax, _chkLoyalty, _chkBgDefault });

        var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(4) };
        var btnSave = ErpTheme.CreateButton("💾 حفظ إعدادات المتجر", ErpTheme.Emerald);
        var btnPickBg = ErpTheme.CreateOutlineButton("🖼️ اختيار صورة خلفية", ErpTheme.RoyalBlue);
        var btnChangePass = ErpTheme.CreateOutlineButton("🔑 تغيير كلمة مروري", ErpTheme.Navy);

        btnPickBg.Click += (_, _) =>
        {
            using var ofd = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg" };
            if (ofd.ShowDialog() == DialogResult.OK)
            {
                var bytes = File.ReadAllBytes(ofd.FileName);
                _txtBgUrl.Text = "data:image/jpeg;base64," + Convert.ToBase64String(bytes);
                _chkBgDefault.Checked = false;
            }
        };
        btnSave.Click += async (_, _) => await SaveSettingsAsync();
        btnChangePass.Click += async (_, _) => await ChangePasswordAsync();

        actions.Controls.AddRange(new Control[] { btnSave, btnPickBg, btnChangePass });
        card.Controls.Add(actions);
        card.Controls.Add(flags);
        card.Controls.Add(grid);
        page.Controls.Add(card);
    }

    public async Task LoadAllAsync()
    {
        var s = _session.CurrentStore;
        _txtStoreName.Text = s.StoreName;
        _txtOwnerName.Text = s.OwnerName;
        _txtPhone.Text = s.StorePhone;
        _txtAddress.Text = s.StoreAddress;
        _txtCurrency.Text = s.Currency;
        for (int i = 0; i < _cmbBizType.Items.Count; i++)
        {
            if (((BizWrap)_cmbBizType.Items[i]!).Code == s.BusinessType) { _cmbBizType.SelectedIndex = i; break; }
        }
        _txtSecCur.Text = s.SecondaryCurrency;
        _txtExRate.Text = s.ExchangeRate.ToString("0.####");
        _txtTaxRate.Text = s.TaxRate.ToString("0.##");
        _txtTaxNumber.Text = s.TaxNumber;
        _txtLoyUnit.Text = s.LoyaltyAmountUnit.ToString("0.##");
        _txtLoyPts.Text = s.LoyaltyPointsPerUnit.ToString("0.##");
        _txtLoyVal.Text = s.LoyaltyPointValue.ToString("0.##");
        _txtBgUrl.Text = s.CustomBg;

        _chkExpiry.Checked = s.EnableExpiry;
        _chkSerial.Checked = s.EnableSerial;
        _chkFractions.Checked = s.EnableFractions;
        _chkTax.Checked = s.TaxEnabled;
        _chkLoyalty.Checked = s.LoyaltyEnabled;
        _chkBgDefault.Checked = s.BgUseDefault;

        if (!_session.IsOfflineMode)
            await LoadLogsAsync();
    }

    private async Task LoadLogsAsync()
    {
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var audits = await _hrSvc.GetAuditLogsAsync(_txtAuditSearch.Text);
            _auditGrid.Rows.Clear();
            foreach (var a in audits) _auditGrid.Rows.Add(a.Id, a.CreatedAt, a.Username, a.ActionType, a.Section, a.TargetRef, a.Details);

            var acts = await _hrSvc.GetActivityLogsAsync();
            _activityGrid.Rows.Clear();
            foreach (var a in acts) _activityGrid.Rows.Add(a.Id, a.LogDate, a.Username, a.Action, a.Details, a.IpAddress);

            var baks = await _hrSvc.GetBackupsLogAsync();
            _backupsGrid.Rows.Clear();
            foreach (var b in baks) _backupsGrid.Rows.Add(b.Id, b.BackupDate, b.BackupType, b.FilePath);
        });
    }

    private async Task SaveSettingsAsync()
    {
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var s = _session.CurrentStore;
            s.StoreName = _txtStoreName.Text;
            s.OwnerName = _txtOwnerName.Text;
            s.StorePhone = _txtPhone.Text;
            s.StoreAddress = _txtAddress.Text;
            s.Currency = _txtCurrency.Text;
            if (_cmbBizType.SelectedItem is BizWrap bw) s.BusinessType = bw.Code;
            s.SecondaryCurrency = _txtSecCur.Text;
            double.TryParse(_txtExRate.Text, out double er); s.ExchangeRate = er > 0 ? er : 1.0;
            double.TryParse(_txtTaxRate.Text, out double tr); s.TaxRate = Math.Max(0, tr);
            s.TaxNumber = _txtTaxNumber.Text;
            double.TryParse(_txtLoyUnit.Text, out double lu); s.LoyaltyAmountUnit = lu > 0 ? lu : 1000;
            double.TryParse(_txtLoyPts.Text, out double lp); s.LoyaltyPointsPerUnit = Math.Max(0, lp);
            double.TryParse(_txtLoyVal.Text, out double lv); s.LoyaltyPointValue = Math.Max(0, lv);
            s.CustomBg = _txtBgUrl.Text;
            s.EnableExpiry = _chkExpiry.Checked;
            s.EnableSerial = _chkSerial.Checked;
            s.EnableFractions = _chkFractions.Checked;
            s.TaxEnabled = _chkTax.Checked;
            s.LoyaltyEnabled = _chkLoyalty.Checked;
            s.BgUseDefault = _chkBgDefault.Checked;

            await _hrSvc.SaveStoreSettingsAsync(s);
        }, "تم حفظ إعدادات المتجر وتطبيقها فوراً.");
    }

    private async Task ChangePasswordAsync()
    {
        var cur = ErpTheme.PromptInput("تغيير كلمة المرور", "أدخل كلمة المرور الحالية:", "", isPassword: true);
        if (cur is null) return;
        var nw = ErpTheme.PromptInput("كلمة المرور الجديدة", "أدخل كلمة المرور الجديدة (4 أحرف على الأقل):", "", isPassword: true);
        if (nw is null) return;
        await ErpTheme.RunSafeAsync(this, async () => await _authSvc.ChangeOwnPasswordAsync(cur, nw), "تم تحديث كلمة المرور بنجاح.");
    }

    private async Task ExportJsonBackupAsync()
    {
        using var sfd = new SaveFileDialog { Filter = "JSON Backup|*.json", FileName = $"alraed_backup_store{_session.ActiveStoreId}_{DateTime.Now:yyyyMMdd_HHmm}.json" };
        if (sfd.ShowDialog() != DialogResult.OK) return;
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            string json = await _hrSvc.ExportStoreBackupJsonAsync();
            await File.WriteAllTextAsync(sfd.FileName, json);
            await _hrSvc.RecordBackupLogAsync("JSON يدوي", sfd.FileName);
            await LoadLogsAsync();
        }, "تم تصدير النسخة الاحتياطية JSON بنجاح.");
    }

    private async Task ExportFullExcelBackupAsync()
    {
        using var sfd = new SaveFileDialog { Filter = "Excel Workbook|*.xlsx", FileName = $"alraed_erp_workbook_{DateTime.Now:yyyyMMdd}.xlsx" };
        if (sfd.ShowDialog() != DialogResult.OK) return;
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var sheets = new Dictionary<string, DataTable>();
            var custs = await _hrSvc.GetCustomersAsync();
            var dtC = new DataTable();
            dtC.Columns.AddRange(new[] { new DataColumn("الاسم"), new DataColumn("الهاتف"), new DataColumn("الدين"), new DataColumn("النقاط") });
            foreach (var c in custs) dtC.Rows.Add(c.Name, c.Phone, c.TotalDebt, c.LoyaltyPoints);
            sheets["العملاء"] = dtC;

            var emps = await _hrSvc.GetEmployeesAsync();
            var dtE = new DataTable();
            dtE.Columns.AddRange(new[] { new DataColumn("الاسم"), new DataColumn("المستخدم"), new DataColumn("الراتب"), new DataColumn("العمولة") });
            foreach (var e in emps) dtE.Rows.Add(e.Fullname, e.Username, e.BaseSalary, e.CommissionRate);
            sheets["الموظفون"] = dtE;

            PrintAndExportService.ExportMultiSheetBackupExcel(sheets, sfd.FileName);
            await _hrSvc.RecordBackupLogAsync("Excel شامل", sfd.FileName);
            await LoadLogsAsync();
        }, "تم تصدير أرشيف Excel بنجاح.");
    }

    private async Task RestoreJsonBackupAsync()
    {
        if (!ErpTheme.Confirm("تحذير هام: استعادة النسخة الاحتياطية ستستبدل بيانات هذا المتجر بمحتوى الملف المحدد. هل تريد المتابعة؟")) return;
        using var ofd = new OpenFileDialog { Filter = "JSON Backup|*.json" };
        if (ofd.ShowDialog() != DialogResult.OK) return;

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            string json = await File.ReadAllTextAsync(ofd.FileName);
            await _hrSvc.RestoreStoreBackupJsonAsync(json);
            await LoadAllAsync();
        }, "تمت استعادة بيانات المتجر من النسخة الاحتياطية بنجاح.");
    }

    private sealed record BizWrap(string Code, string Label) { public override string ToString() => Label; }
}

// ==================== 4. Super Admin Console ====================

public sealed class SuperAdminView : UserControl
{
    private readonly SessionContext _session;
    private readonly AuthAndAdminService _authSvc;
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill, Font = ErpTheme.BoldFont };

    private readonly DataGridView _storesGrid = ErpTheme.CreateGrid();
    private readonly DataGridView _trialsGrid = ErpTheme.CreateGrid();
    private List<SuperAdminStoreDto> _stores = new();

    private CheckBox _chkMaint = null!;
    private TextBox _txtMaintMsg = null!, _txtBanner = null!, _txtWhatsapp = null!, _txtSuppName = null!, _txtGemini = null!, _txtDefBg = null!;
    private Label _lblIpLocks = null!;

    public SuperAdminView(SessionContext session, AuthAndAdminService authSvc)
    {
        _session = session;
        _authSvc = authSvc;
        Dock = DockStyle.Fill;
        BackColor = ErpTheme.Canvas;
        RightToLeft = RightToLeft.Yes;
        BuildUi();
    }

    private void BuildUi()
    {
        Padding = new Padding(16, 12, 16, 14);
        var btnStores = ErpTheme.CreateButton("🏢 المتاجر", ErpTheme.RoyalBlue);
        var btnPlat = ErpTheme.CreateOutlineButton("🛡️ المنصة والأمان", ErpTheme.Navy);
        var btnTrials = ErpTheme.CreateOutlineButton("📩 طلبات التجربة", ErpTheme.Emerald);
        btnStores.Click += (_, _) => _tabs.SelectedIndex = 0;
        btnPlat.Click += (_, _) => _tabs.SelectedIndex = 1;
        btnTrials.Click += (_, _) => _tabs.SelectedIndex = 2;

        var header = ErpTheme.CreatePageHeader(
            "لوحة تحكم مالك المنصة (Super Admin Console)",
            "إدارة جميع المتاجر المستأجرة، الاشتراكات، الدخول الإداري، فك حظر IP، وطلبات التجربة",
            "👑",
            btnStores, btnPlat, btnTrials);

        var tStores = new TabPage("🏢 إدارة المتاجر والاشتراكات") { BackColor = ErpTheme.Canvas, Padding = new Padding(8) };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White, Padding = new Padding(8), WrapContents = true };
        var btnNew = ErpTheme.CreateButton("➕ إنشاء متجر جديد", ErpTheme.Emerald);
        var btnImp = ErpTheme.CreateButton("🚪 الدخول كمدير متجر", ErpTheme.RoyalBlue);
        var btnToggle = ErpTheme.CreateOutlineButton("⏸️ تعليق / تفعيل", ErpTheme.Amber);
        var btnResetPwd = ErpTheme.CreateOutlineButton("🔑 تغيير كلمة مرور المدير", ErpTheme.Navy);
        var btnPlan = ErpTheme.CreateOutlineButton("📦 تعديل الباقة", ErpTheme.RoyalBlue);
        var btnDel = ErpTheme.CreateOutlineButton("🗑️ حذف نهائي", ErpTheme.Crimson);

        btnNew.Click += async (_, _) => await OpenCreateStoreDialogAsync();
        btnImp.Click += async (_, _) =>
        {
            var s = GetSelectedStore();
            if (s is null) return;
            await ErpTheme.RunSafeAsync(this, async () => await _authSvc.ImpersonateStoreAsync(s.Id), $"تم الدخول الآن بصفة مدير المتجر: {s.StoreName}");
        };
        btnToggle.Click += async (_, _) =>
        {
            var s = GetSelectedStore();
            if (s is null) return;
            await ErpTheme.RunSafeAsync(this, async () => { await _authSvc.ToggleStoreSubscriptionAsync(s.Id); await LoadAllAsync(); });
        };
        btnResetPwd.Click += async (_, _) =>
        {
            var s = GetSelectedStore();
            if (s is null) return;
            var pw = ErpTheme.PromptInput($"إعادة تعيين كلمة مرور: {s.StoreName}", $"أدخل كلمة المرور الجديدة للمدير ({s.AdminUsername}):", "", true);
            if (pw is null) return;
            await ErpTheme.RunSafeAsync(this, async () => await _authSvc.ResetStoreAdminPasswordAsync(s.Id, pw), "تم تحديث كلمة مرور مدير المتجر.");
        };
        btnPlan.Click += async (_, _) => await UpdateStorePlanAsync();
        btnDel.Click += async (_, _) =>
        {
            var s = GetSelectedStore();
            if (s is null) return;
            if (!ErpTheme.Confirm($"تحذير نهائي: حذف المتجر \"{s.StoreName}\" وجميع بياناته بالكامل من السحابة؟")) return;
            await ErpTheme.RunSafeAsync(this, async () => { await _authSvc.DeleteStorePermanentlyAsync(s.Id); await LoadAllAsync(); }, "تم حذف المتجر نهائياً.");
        };

        bar.Controls.AddRange(new Control[] { btnNew, btnImp, btnToggle, btnPlan, btnResetPwd, btnDel });
        _storesGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "Id", HeaderText = "#", Width = 45, FillWeight = 28 },
            new DataGridViewTextBoxColumn { HeaderText = "اسم المتجر", FillWeight = 120 },
            new DataGridViewTextBoxColumn { HeaderText = "المالك", FillWeight = 85 },
            new DataGridViewTextBoxColumn { HeaderText = "النشاط", FillWeight = 75 },
            new DataGridViewTextBoxColumn { HeaderText = "الباقة", FillWeight = 60 },
            new DataGridViewTextBoxColumn { HeaderText = "الحالة", FillWeight = 60 },
            new DataGridViewTextBoxColumn { HeaderText = "الانتهاء", FillWeight = 80 },
            new DataGridViewTextBoxColumn { HeaderText = "المستخدمون", FillWeight = 65 },
            new DataGridViewTextBoxColumn { HeaderText = "الأصناف", FillWeight = 60 },
            new DataGridViewTextBoxColumn { HeaderText = "الفواتير", FillWeight = 60 }
        );
        tStores.Controls.Add(_storesGrid);
        tStores.Controls.Add(bar);

        var tPlatform = new TabPage("🛡️ إعدادات المنصة والأمان") { BackColor = ErpTheme.Canvas, Padding = new Padding(10), AutoScroll = true };
        var pCard = new Panel { Dock = DockStyle.Top, AutoSize = true, BackColor = Color.White, Padding = new Padding(16), BorderStyle = BorderStyle.FixedSingle };
        var pGrid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
        pGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
        pGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 72));

        TextBox AddP(string l) { pGrid.Controls.Add(new Label { Text = l, AutoSize = true, Font = ErpTheme.BoldFont }); var t = new TextBox { Dock = DockStyle.Fill }; pGrid.Controls.Add(t); return t; }
        _txtSuppName = AddP("اسم فريق الدعم:");
        _txtWhatsapp = AddP("رقم واتساب الدعم:");
        _txtBanner = AddP("شريط الإعلانات العام (Broadcast):");
        _txtMaintMsg = AddP("رسالة الصيانة:");
        _txtGemini = AddP("مفتاح Gemini AI المركزي:");
        _txtDefBg = AddP("رابط الخلفية الافتراضية للمتاجر:");
        _chkMaint = new CheckBox { Text = "تفعيل وضع الصيانة العامة (يمنع دخول المستأجرين مؤقتاً)", AutoSize = true, ForeColor = ErpTheme.Crimson, Font = ErpTheme.BoldFont };
        _lblIpLocks = new Label { AutoSize = true, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Navy, Padding = new Padding(0, 8, 0, 8) };

        var pBtns = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(4) };
        var btnSavePlat = ErpTheme.CreateButton("💾 حفظ إعدادات المنصة", ErpTheme.Emerald);
        var btnClearIp = ErpTheme.CreateOutlineButton("🔓 فك جميع حظر عناوين IP", ErpTheme.Crimson);
        btnSavePlat.Click += async (_, _) => await SavePlatformAsync();
        btnClearIp.Click += async (_, _) =>
        {
            await ErpTheme.RunSafeAsync(this, async () => { await _authSvc.ClearAllIpLocksAsync(); await LoadAllAsync(); }, "تمت إزالة كافة القيود عن عناوين IP.");
        };
        pBtns.Controls.AddRange(new Control[] { btnSavePlat, btnClearIp });
        pCard.Controls.AddRange(new Control[] { pBtns, _lblIpLocks, _chkMaint, pGrid });
        tPlatform.Controls.Add(pCard);

        var tTrials = new TabPage("📩 طلبات التجربة الواردة") { BackColor = ErpTheme.Canvas, Padding = new Padding(8) };
        var trBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White, Padding = new Padding(6) };
        var btnMarkContacted = ErpTheme.CreateButton("✅ تم التواصل / التفعيل", ErpTheme.Emerald);
        var btnMarkReject = ErpTheme.CreateOutlineButton("❌ رفض", ErpTheme.Crimson);
        btnMarkContacted.Click += async (_, _) => await UpdateTrialStatusAsync("converted");
        btnMarkReject.Click += async (_, _) => await UpdateTrialStatusAsync("rejected");
        trBar.Controls.AddRange(new Control[] { btnMarkContacted, btnMarkReject });
        _trialsGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "Id", HeaderText = "#", Width = 45, FillWeight = 28 },
            new DataGridViewTextBoxColumn { HeaderText = "النشاط", FillWeight = 120 },
            new DataGridViewTextBoxColumn { HeaderText = "المسؤول", FillWeight = 95 },
            new DataGridViewTextBoxColumn { HeaderText = "الهاتف", FillWeight = 90 },
            new DataGridViewTextBoxColumn { HeaderText = "النوع", FillWeight = 70 },
            new DataGridViewTextBoxColumn { HeaderText = "الحالة", FillWeight = 70 },
            new DataGridViewTextBoxColumn { HeaderText = "التاريخ", FillWeight = 90 },
            new DataGridViewTextBoxColumn { HeaderText = "ملاحظات", FillWeight = 130 }
        );
        tTrials.Controls.Add(_trialsGrid);
        tTrials.Controls.Add(trBar);

        _tabs.TabPages.AddRange(new[] { tStores, tPlatform, tTrials });
        Controls.Add(_tabs);
        Controls.Add(header);
    }

    public async Task LoadAllAsync()
    {
        if (_session.CurrentUser?.IsSuperAdmin != true) return;
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            var (stores, plat, locks, trials) = await _authSvc.GetSuperAdminDashboardAsync();
            _stores = stores;
            _storesGrid.Rows.Clear();
            foreach (var s in stores)
                _storesGrid.Rows.Add(s.Id, s.StoreName, s.OwnerName, s.BusinessType, s.PlanType, s.SubscriptionStatus, s.SubscriptionEnd, $"{s.UsersCount}/{s.MaxUsers}", s.ItemsCount, s.InvoicesCount);

            _txtSuppName.Text = plat.SupportName;
            _txtWhatsapp.Text = plat.SupportWhatsapp;
            _txtBanner.Text = plat.BroadcastBanner;
            _txtMaintMsg.Text = plat.MaintenanceMessage;
            _txtGemini.Text = plat.GeminiApiKey;
            _txtDefBg.Text = plat.DefaultBg;
            _chkMaint.Checked = plat.MaintenanceMode;
            _lblIpLocks.Text = $"عناوين IP المحظورة حالياً (بسبب 5 محاولات دخول فاشلة): {locks}";

            _trialsGrid.Rows.Clear();
            foreach (var t in trials)
                _trialsGrid.Rows.Add(t.Id, t.BusinessName, t.OwnerName, t.Phone, t.BusinessType, t.Status, t.CreatedAt, t.Notes);
        });
    }

    private SuperAdminStoreDto? GetSelectedStore()
    {
        if (_storesGrid.CurrentRow is null) { ErpTheme.ShowError("اختر متجراً أولاً."); return null; }
        int id = Convert.ToInt32(_storesGrid.CurrentRow.Cells["Id"].Value);
        return _stores.FirstOrDefault(s => s.Id == id);
    }

    private async Task OpenCreateStoreDialogAsync()
    {
        using var dlg = new Form
        {
            Text = "إنشاء متجر ومستأجر جديد",
            Size = new Size(480, 420),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            BackColor = Color.White,
        };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));

        TextBox Row(string l, string def = "") { grid.Controls.Add(new Label { Text = l, AutoSize = true }); var tb = new TextBox { Dock = DockStyle.Fill, Text = def }; grid.Controls.Add(tb); return tb; }
        var txtName = Row("اسم المتجر:");
        var txtOwner = Row("اسم المالك:");
        var txtPhone = Row("الهاتف:");
        var txtCur = Row("العملة:", "ريال يمني");
        var cmbBiz = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        foreach (var b in BusinessTypes.All.Values) cmbBiz.Items.Add(b.Code);
        cmbBiz.SelectedIndex = 0;
        grid.Controls.Add(new Label { Text = "النشاط:", AutoSize = true }); grid.Controls.Add(cmbBiz);

        var txtPlan = Row("الباقة (paid/trial):", "trial");
        var txtDays = Row("أيام التجربة:", "14");
        var txtAdmU = Row("اسم مستخدم المدير:");
        var txtAdmP = Row("كلمة مرور المدير:");

        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(8) };
        var ok = ErpTheme.CreateButton("➕ إنشاء المتجر", ErpTheme.Emerald, 130);
        var cancel = ErpTheme.CreateOutlineButton("إلغاء", ErpTheme.TextMuted, 80);
        ok.DialogResult = DialogResult.OK; cancel.DialogResult = DialogResult.Cancel;
        btns.Controls.AddRange(new Control[] { cancel, ok });

        dlg.Controls.Add(grid); dlg.Controls.Add(btns);
        if (dlg.ShowDialog() != DialogResult.OK) return;

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            int.TryParse(txtDays.Text, out int days);
            await _authSvc.CreateStoreWithAdminAsync(txtName.Text, txtOwner.Text, txtPhone.Text, txtCur.Text,
                cmbBiz.Text, txtPlan.Text, days, 20, 10, txtAdmU.Text, txtAdmP.Text);
            await LoadAllAsync();
        }, "تم إنشاء المتجر وحساب مدير المتجر بنجاح.");
    }

    private async Task UpdateStorePlanAsync()
    {
        var s = GetSelectedStore();
        if (s is null) return;
        var endDate = ErpTheme.PromptInput("تعديل الاشتراك", $"تاريخ انتهاء الاشتراك للمتجر ({s.StoreName}) بصيغة YYYY-MM-DD (أو اتركه فارغاً للاشتراك الدائم):", s.SubscriptionEnd);
        if (endDate is null) return;
        var usersRaw = ErpTheme.PromptInput("حد المستخدمين", "الحد الأقصى للمستخدمين:", s.MaxUsers.ToString());
        int.TryParse(usersRaw, out int mu);

        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _authSvc.UpdateStorePlanAsync(s.Id, string.IsNullOrWhiteSpace(endDate) ? "paid" : s.PlanType, endDate, Math.Max(1, mu), s.MaxWarehouses);
            await LoadAllAsync();
        }, "تم تحديث خطة المتجر.");
    }

    private async Task SavePlatformAsync()
    {
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _authSvc.UpdatePlatformSettingsAsync(new PlatformSettings
            {
                SupportName = _txtSuppName.Text,
                SupportWhatsapp = _txtWhatsapp.Text,
                BroadcastBanner = _txtBanner.Text,
                MaintenanceMessage = _txtMaintMsg.Text,
                MaintenanceMode = _chkMaint.Checked,
                GeminiApiKey = _txtGemini.Text,
                DefaultBg = _txtDefBg.Text,
            });
            await LoadAllAsync();
        }, "تم حفظ إعدادات المنصة العامة.");
    }

    private async Task UpdateTrialStatusAsync(string status)
    {
        if (_trialsGrid.CurrentRow is null) return;
        int id = Convert.ToInt32(_trialsGrid.CurrentRow.Cells["Id"].Value);
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            await _authSvc.UpdateTrialRequestStatusAsync(id, status);
            await LoadAllAsync();
        });
    }
}
