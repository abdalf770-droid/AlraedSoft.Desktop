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

public sealed class InventoryAndWarehouseView : UserControl
{
    private readonly SessionContext _session;
    private readonly InventorySupplyService _inv;
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill, Font = ErpTheme.BoldFont };

    // Inventory Tab
    private TextBox _txtInvSearch = null!;
    private ComboBox _cmbInvSort = null!;
    private DataGridView _gridInv = null!;
    private Label _lblStockValue = null!;
    private List<ItemRecord> _items = new();

    // Restock & AI Import Tab
    private readonly List<RestockLineInput> _restockLines = new();
    private DataGridView _gridRestock = null!;
    private ComboBox _cmbRestockItem = null!, _cmbRestockSupplier = null!, _cmbRestockWh = null!, _cmbRestockPay = null!;
    private TextBox _txtRestockInvNum = null!, _txtRestockBatch = null!;
    private NumericUpDown _numRestockQty = null!, _numRestockPur = null!, _numRestockSell = null!, _numRestockPaidNow = null!;
    private DateTimePicker _dtRestockExp = null!;
    private CheckBox _chkRestockExp = null!;
    private List<SupplierDto> _suppliers = new();

    // Spoilage Tab
    private DataGridView _gridBatches = null!, _gridSpoilageLogs = null!;
    private List<BatchRowDto> _batches = new();

    // Stagnant Tab
    private NumericUpDown _numStagnantDays = null!;
    private DataGridView _gridStagnant = null!;

    // Shortages Tab
    private DataGridView _gridCritical = null!, _gridExpiring = null!, _gridPOs = null!;

    // Warehouses Tab
    private DataGridView _gridWarehouses = null!, _gridTransfers = null!, _gridAudits = null!;
    private List<WarehouseRecord> _warehouses = new();

    // Barcodes Tab
    private ComboBox _cmbBarcodeItem = null!, _cmbBarcodeMode = null!;
    private NumericUpDown _numBarcodeCopies = null!;
    private Panel _barcodePreview = null!;

    public InventoryAndWarehouseView(SessionContext session, InventorySupplyService inv)
    {
        _session = session;
        _inv = inv;
        Dock = DockStyle.Fill;
        BackColor = ErpTheme.Canvas;
        Padding = new Padding(16, 12, 16, 14);
        RightToLeft = RightToLeft.Yes;

        var btnHdrAdd = ErpTheme.CreateButton("➕ إضافة صنف جديد", ErpTheme.RoyalBlue);
        var btnHdrRestock = ErpTheme.CreateButton("📥 توريد مشتريات / AI", ErpTheme.Emerald);
        var btnHdrShortages = ErpTheme.CreateOutlineButton("⚠️ النواقص (F4)", ErpTheme.Amber);
        var btnHdrWh = ErpTheme.CreateOutlineButton("🏭 المستودعات", ErpTheme.Navy);
        var btnHdrBarcodes = ErpTheme.CreateOutlineButton("🏷️ الباركود", ErpTheme.Navy);

        btnHdrAdd.Click += async (_, _) => await TriggerAddNewItemAsync();
        btnHdrRestock.Click += (_, _) => SelectTab(1);
        btnHdrShortages.Click += (_, _) => SelectTab(4);
        btnHdrWh.Click += (_, _) => SelectTab(5);
        btnHdrBarcodes.Click += (_, _) => SelectTab(6);

        var header = ErpTheme.CreatePageHeader(
            "إدارة المخزون والمستودعات والمشتريات",
            "جرد الأصناف والتسعير، توريد الفواتير، التالف والصلاحية (FEFO)، النواقص، وملصقات الباركود",
            "📦",
            btnHdrAdd, btnHdrRestock, btnHdrShortages, btnHdrWh, btnHdrBarcodes);

        BuildInventoryTab();
        BuildRestockTab();
        BuildSpoilageTab();
        BuildStagnantTab();
        BuildShortagesTab();
        BuildWarehousesTab();
        BuildBarcodesTab();
        Controls.Add(_tabs);
        Controls.Add(header);
    }

    public void SelectTab(int idx)
    {
        if (idx >= 0 && idx < _tabs.TabPages.Count) _tabs.SelectedIndex = idx;
    }

    public async Task TriggerAddNewItemAsync()
    {
        SelectTab(0);
        await OpenItemEditorAsync(null);
    }

    public async Task RefreshDataAsync()
    {
        await ErpTheme.RunSafeAsync(this, async () =>
        {
            _items = await _inv.GetInventoryAsync(_txtInvSearch.Text, GetSortKey());
            _suppliers = await _inv.GetSuppliersAsync();
            BindInventoryGrid();
            BindRestockSelectors();

            var (batches, logs) = await _inv.GetSpoilageDashboardAsync();
            _batches = batches;
            BindSpoilageGrids(batches, logs);

            await RefreshStagnantAsync();
            await RefreshShortagesAsync();
            await RefreshWarehousesAsync();
            BindBarcodeItems();
        });
    }

    private string GetSortKey() => _cmbInvSort.SelectedIndex switch
    {
        1 => "qty_asc",
        2 => "qty_desc",
        3 => "expiry_asc",
        4 => "price_desc",
        _ => "name_asc"
    };

    private void BuildInventoryTab()
    {
        var tab = new TabPage("المخزون والأصناف") { BackColor = Color.White, Padding = new Padding(10) };
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, FlowDirection = FlowDirection.RightToLeft };
        _txtInvSearch = new TextBox { Width = 210, PlaceholderText = "بحث بالاسم / السيريال / الموديل" };
        _txtInvSearch.TextChanged += (_, _) => BindInventoryGrid();
        _cmbInvSort = new ComboBox { Width = 170, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbInvSort.Items.AddRange(new object[] { "الأبجدي", "الأقل كمية أولاً", "الأعلى كمية", "الأقرب انتهاءً", "الأعلى سعراً" });
        _cmbInvSort.SelectedIndex = 0;
        _cmbInvSort.SelectedIndexChanged += async (_, _) => await RefreshDataAsync();

        var btnAdd = ErpTheme.CreateButton("➕ صنف جديد", ErpTheme.Emerald);
        var btnEdit = ErpTheme.CreateButton("✏️ تعديل", ErpTheme.RoyalBlue);
        var btnDel = ErpTheme.CreateButton("🗑️ حذف", ErpTheme.Crimson);
        btnAdd.Click += async (_, _) => await OpenItemEditorAsync(null);
        btnEdit.Click += async (_, _) =>
        {
            if (_gridInv.SelectedRows.Count == 0) return;
            int id = Convert.ToInt32(_gridInv.SelectedRows[0].Cells["ID"].Value);
            var item = _items.FirstOrDefault(x => x.Id == id);
            if (item is not null) await OpenItemEditorAsync(item);
        };
        btnDel.Click += async (_, _) =>
        {
            if (_gridInv.SelectedRows.Count == 0) return;
            int id = Convert.ToInt32(_gridInv.SelectedRows[0].Cells["ID"].Value);
            if (ErpTheme.Confirm("هل تريد حذف الصنف المحدد؟"))
                await ErpTheme.RunSafeAsync(this, async () => { await _inv.DeleteItemAsync(id); await RefreshDataAsync(); });
        };

        _gridInv = ErpTheme.CreateGrid();
        _lblStockValue = new Label { Dock = DockStyle.Bottom, Height = 28, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Navy, TextAlign = ContentAlignment.MiddleRight };
        var exp = ErpTheme.CreateExportToolbar(_gridInv, "جرد المخزون والأصناف");
        top.Controls.AddRange(new Control[] { _txtInvSearch, _cmbInvSort, btnAdd, btnEdit, btnDel, exp });

        tab.Controls.Add(_gridInv);
        tab.Controls.Add(_lblStockValue);
        tab.Controls.Add(top);
        _tabs.TabPages.Add(tab);
    }

    private void BindInventoryGrid()
    {
        string q = _txtInvSearch.Text.Trim();
        var filtered = _items.Where(i => string.IsNullOrEmpty(q) || i.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || i.SerialNumber.Contains(q, StringComparison.OrdinalIgnoreCase) || i.Model.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        var dt = new DataTable();
        dt.Columns.Add("ID", typeof(int));
        dt.Columns.Add("اسم الصنف");
        dt.Columns.Add("الكمية");
        dt.Columns.Add("الوحدة");
        dt.Columns.Add("سعر الشراء");
        dt.Columns.Add("سعر البيع");
        dt.Columns.Add("سعر الجملة");
        dt.Columns.Add("الصلاحية");
        dt.Columns.Add("الباركود/الموديل");
        dt.Columns.Add("إجمالي التكلفة");

        double totCost = 0, totSell = 0;
        foreach (var it in filtered)
        {
            double cVal = Math.Round(it.PurchasePrice * it.Quantity, 2);
            totCost += cVal;
            totSell += Math.Round(it.CurrentPrice * it.Quantity, 2);
            dt.Rows.Add(it.Id, it.Name, it.Quantity.ToString("0.##"), it.UnitName,
                it.PurchasePrice.ToString("N2"), it.CurrentPrice.ToString("N2"), it.WholesalePrice.ToString("N2"),
                it.ExpiryDate, !string.IsNullOrWhiteSpace(it.SerialNumber) ? it.SerialNumber : it.Model, cVal.ToString("N2"));
        }
        _gridInv.DataSource = dt;
        if (_gridInv.Columns.Contains("ID")) _gridInv.Columns["ID"]!.Visible = false;
        _lblStockValue.Text = $"عدد الأصناف: {filtered.Count}   |   إجمالي تكلفة المخزون: {totCost:N2} {_session.CurrentStore.Currency}   |   القيمة البيعية: {totSell:N2} {_session.CurrentStore.Currency}";
    }

    private async Task OpenItemEditorAsync(ItemRecord? existing)
    {
        using var dlg = new Form
        {
            Text = existing is null ? "إضافة صنف جديد" : $"تعديل الصنف: {existing.Name}",
            Size = new Size(540, 620),
            StartPosition = FormStartPosition.CenterParent,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            BackColor = Color.White,
            Font = ErpTheme.BodyFont,
        };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(16) };
        TextBox Field(string lbl, string val = "")
        {
            flow.Controls.Add(new Label { Text = lbl, AutoSize = true, Font = ErpTheme.BoldFont, Margin = new Padding(0, 6, 0, 2) });
            var tb = new TextBox { Text = val, Width = 460 };
            flow.Controls.Add(tb);
            return tb;
        }
        var tName = Field("اسم الصنف *:", existing?.Name ?? "");
        var tPur = Field("سعر الشراء:", (existing?.PurchasePrice ?? 0).ToString("0.##"));
        var tSell = Field("سعر البيع *:", (existing?.CurrentPrice ?? 0).ToString("0.##"));
        var tWhole = Field("سعر الجملة:", (existing?.WholesalePrice ?? 0).ToString("0.##"));
        var tQty = Field("الكمية الحالية:", (existing?.Quantity ?? 0).ToString("0.##"));
        var tUnit = Field("الوحدة الأساسية:", existing?.UnitName ?? "حبة");
        var tSubUnit = Field("الوحدة الصغرى (مثل شريط/حبة):", existing?.SubUnitName ?? "");
        var tSubCnt = Field("عدد الوحدات الصغرى في الكبرى:", (existing?.SubUnitsPerUnit ?? 1).ToString());
        var tExp = Field("تاريخ الانتهاء (YYYY-MM-DD اختياري):", existing?.ExpiryDate ?? "");
        var tSerial = Field("الرقم التسلسلي / الباركود:", existing?.SerialNumber ?? "");
        var tModel = Field("الموديل:", existing?.Model ?? "");
        var tWar = Field("الضمان (أشهر):", (existing?.WarrantyMonths ?? 0).ToString());
        var tSize = Field("المقاس (للملابس):", existing?.Size ?? "");
        var tColor = Field("اللون (للملابس):", existing?.Color ?? "");
        var tPart = Field("رقم القطعة:", existing?.PartNumber ?? "");
        var chkCash = new CheckBox { Text = "خصم تكلفة البضاعة من الصندوق (مشتريات نقدية)", AutoSize = true, Visible = existing is null, Margin = new Padding(0, 8, 0, 6) };
        flow.Controls.Add(chkCash);

        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12, 6, 12, 6) };
        var btnSave = ErpTheme.CreateButton("💾 حفظ الصنف", ErpTheme.Emerald, 140);
        var btnCancel = ErpTheme.CreateOutlineButton("إلغاء", ErpTheme.TextMuted, 90);
        btnCancel.Click += (_, _) => dlg.Close();
        btnSave.Click += async (_, _) =>
        {
            var rec = new ItemRecord
            {
                Id = existing?.Id ?? 0,
                Name = tName.Text,
                PurchasePrice = double.TryParse(tPur.Text, out var pp) ? pp : 0,
                CurrentPrice = double.TryParse(tSell.Text, out var sp) ? sp : 0,
                WholesalePrice = double.TryParse(tWhole.Text, out var wp) ? wp : 0,
                Quantity = double.TryParse(tQty.Text, out var q) ? q : 0,
                UnitName = tUnit.Text,
                SubUnitName = tSubUnit.Text,
                SubUnitsPerUnit = int.TryParse(tSubCnt.Text, out var su) ? su : 1,
                ExpiryDate = tExp.Text,
                SerialNumber = tSerial.Text,
                Model = tModel.Text,
                WarrantyMonths = int.TryParse(tWar.Text, out var wm) ? wm : 0,
                Size = tSize.Text,
                Color = tColor.Text,
                PartNumber = tPart.Text,
            };
            await ErpTheme.RunSafeAsync(dlg, async () =>
            {
                await _inv.SaveItemAsync(rec, _session.ActiveWarehouseId, chkCash.Checked);
                dlg.DialogResult = DialogResult.OK;
                dlg.Close();
            });
        };
        btns.Controls.AddRange(new Control[] { btnSave, btnCancel });
        dlg.Controls.Add(flow);
        dlg.Controls.Add(btns);
        if (dlg.ShowDialog(this) == DialogResult.OK) await RefreshDataAsync();
    }

    private void BuildRestockTab()
    {
        var tab = new TabPage("التوريد واستيراد الفواتير (AI)") { BackColor = Color.White, Padding = new Padding(10) };
        var entryBox = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, FlowDirection = FlowDirection.RightToLeft };

        _cmbRestockItem = new ComboBox { Width = 200, DropDownStyle = ComboBoxStyle.DropDown };
        _numRestockQty = new NumericUpDown { Width = 75, Maximum = 999999, DecimalPlaces = 2, Value = 1 };
        _numRestockPur = new NumericUpDown { Width = 90, Maximum = 99999999, DecimalPlaces = 2 };
        _numRestockSell = new NumericUpDown { Width = 90, Maximum = 99999999, DecimalPlaces = 2 };
        _txtRestockBatch = new TextBox { Width = 90, PlaceholderText = "رقم التشغيلة" };
        _chkRestockExp = new CheckBox { Text = "انتهاء:", AutoSize = true, Margin = new Padding(4, 7, 4, 0) };
        _dtRestockExp = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Width = 105, Value = DateTime.Today.AddMonths(12) };
        var btnAddLine = ErpTheme.CreateButton("➕ إضافة للدفعة", ErpTheme.RoyalBlue);
        var btnScanAi = ErpTheme.CreateButton("🤖 قراءة فاتورة بالذكاء الاصطناعي", Color.FromArgb(124, 58, 237));

        btnAddLine.Click += (_, _) =>
        {
            string name = _cmbRestockItem.Text.Trim();
            if (string.IsNullOrEmpty(name)) return;
            var matched = _items.FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            _restockLines.Add(new RestockLineInput(matched?.Id, name, (double)_numRestockQty.Value, (double)_numRestockPur.Value, (double)_numRestockSell.Value, _chkRestockExp.Checked ? _dtRestockExp.Value.ToString("yyyy-MM-dd") : "", _txtRestockBatch.Text, matched?.UnitName ?? "حبة"));
            BindRestockGrid();
        };

        btnScanAi.Click += async (_, _) =>
        {
            using var ofd = new OpenFileDialog { Filter = "Invoice Image/PDF|*.png;*.jpg;*.jpeg;*.webp;*.pdf" };
            if (ofd.ShowDialog() != DialogResult.OK) return;
            await ErpTheme.RunSafeAsync(this, async () =>
            {
                var bytes = File.ReadAllBytes(ofd.FileName);
                string ext = Path.GetExtension(ofd.FileName).ToLowerInvariant();
                string mime = ext == ".pdf" ? "application/pdf" : ext == ".png" ? "image/png" : ext == ".webp" ? "image/webp" : "image/jpeg";
                var res = await _inv.ScanInvoiceWithGeminiAsync(bytes, mime);
                if (!string.IsNullOrWhiteSpace(res.InvoiceNumber)) _txtRestockInvNum.Text = res.InvoiceNumber;
                foreach (var it in res.Items)
                {
                    var matched = _items.FirstOrDefault(x => x.Name.Equals(it.Name, StringComparison.OrdinalIgnoreCase));
                    _restockLines.Add(new RestockLineInput(matched?.Id, it.Name, it.Quantity, it.PurchasePrice, it.SellingPrice, it.ExpiryDate, "", matched?.UnitName ?? "حبة"));
                }
                BindRestockGrid();
                ErpTheme.ShowSuccess($"تم استخراج {res.Items.Count} أصناف من الفاتورة بنجاح! راجعها ثم اضغط اعتماد التوريد.");
            });
        };

        entryBox.Controls.AddRange(new Control[]
        {
            new Label { Text = "الصنف:", AutoSize = true, Margin = new Padding(3, 7, 3, 0) }, _cmbRestockItem,
            new Label { Text = "كمية:", AutoSize = true, Margin = new Padding(3, 7, 3, 0) }, _numRestockQty,
            new Label { Text = "شراء:", AutoSize = true, Margin = new Padding(3, 7, 3, 0) }, _numRestockPur,
            new Label { Text = "بيع:", AutoSize = true, Margin = new Padding(3, 7, 3, 0) }, _numRestockSell,
            _txtRestockBatch, _chkRestockExp, _dtRestockExp, btnAddLine, btnScanAi
        });

        _gridRestock = ErpTheme.CreateGrid();

        var bottomBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(4) };
        _cmbRestockSupplier = new ComboBox { Width = 170, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbRestockWh = new ComboBox { Width = 160, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbRestockPay = new ComboBox { Width = 140, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbRestockPay.Items.AddRange(new object[] { "cash - نقدي من الصندوق", "credit - آجل على المورد", "partial - سداد جزئي", "none - بدون أثر نقدي" });
        _cmbRestockPay.SelectedIndex = 0;
        _numRestockPaidNow = new NumericUpDown { Width = 95, Maximum = 99999999, DecimalPlaces = 2 };
        _txtRestockInvNum = new TextBox { Width = 120, PlaceholderText = "رقم فاتورة المورد" };
        var btnCommit = ErpTheme.CreateButton("✅ اعتماد التوريد والترحيل", ErpTheme.Emerald);
        var btnClear = ErpTheme.CreateOutlineButton("تفريغ", ErpTheme.Crimson);
        btnClear.Click += (_, _) => { _restockLines.Clear(); BindRestockGrid(); };
        btnCommit.Click += async (_, _) =>
        {
            int? supId = _cmbRestockSupplier.SelectedItem is IdLbl s && s.Id > 0 ? s.Id : null;
            int? whId = _cmbRestockWh.SelectedItem is IdLbl w && w.Id > 0 ? w.Id : null;
            string pMode = (_cmbRestockPay.SelectedItem?.ToString() ?? "cash").Split(' ')[0];
            await ErpTheme.RunSafeAsync(this, async () =>
            {
                await _inv.RestockBatchAsync(_restockLines, supId, whId, pMode, _txtRestockInvNum.Text, (double)_numRestockPaidNow.Value);
                _restockLines.Clear();
                BindRestockGrid();
                await RefreshDataAsync();
            }, "تم اعتماد التوريد وتحديث المخزون والدفعات والقيود بنجاح.");
        };

        bottomBar.Controls.AddRange(new Control[]
        {
            new Label { Text = "المورد:", AutoSize = true, Margin = new Padding(3, 7, 3, 0) }, _cmbRestockSupplier,
            new Label { Text = "المخزن:", AutoSize = true, Margin = new Padding(3, 7, 3, 0) }, _cmbRestockWh,
            new Label { Text = "الدفع:", AutoSize = true, Margin = new Padding(3, 7, 3, 0) }, _cmbRestockPay,
            new Label { Text = "المدفوع:", AutoSize = true, Margin = new Padding(3, 7, 3, 0) }, _numRestockPaidNow,
            _txtRestockInvNum, btnCommit, btnClear
        });

        tab.Controls.Add(_gridRestock);
        tab.Controls.Add(entryBox);
        tab.Controls.Add(bottomBar);
        _tabs.TabPages.Add(tab);
    }

    private void BindRestockSelectors()
    {
        _cmbRestockItem.Items.Clear();
        foreach (var it in _items) _cmbRestockItem.Items.Add(it.Name);
        _cmbRestockSupplier.Items.Clear();
        _cmbRestockSupplier.Items.Add(new IdLbl(0, "بدون مورد"));
        foreach (var s in _suppliers) _cmbRestockSupplier.Items.Add(new IdLbl(s.Id, s.Name));
        _cmbRestockSupplier.SelectedIndex = 0;
        _cmbRestockWh.Items.Clear();
        foreach (var w in _session.StoreWarehouses) _cmbRestockWh.Items.Add(new IdLbl(w.Id, w.Name));
        if (_cmbRestockWh.Items.Count > 0) _cmbRestockWh.SelectedIndex = 0;
    }

    private void BindRestockGrid()
    {
        var dt = new DataTable();
        dt.Columns.Add("الصنف");
        dt.Columns.Add("الكمية");
        dt.Columns.Add("الشراء");
        dt.Columns.Add("البيع");
        dt.Columns.Add("الصلاحية");
        dt.Columns.Add("التشغيلة");
        dt.Columns.Add("الإجمالي");
        foreach (var l in _restockLines)
            dt.Rows.Add(l.ItemName, l.Quantity, l.PurchasePrice.ToString("N2"), l.SellingPrice.ToString("N2"), l.ExpiryDate, l.BatchCode, (l.Quantity * l.PurchasePrice).ToString("N2"));
        _gridRestock.DataSource = dt;
    }

    private void BuildSpoilageTab()
    {
        var tab = new TabPage("التالف والصلاحية (FEFO)") { BackColor = Color.White, Padding = new Padding(10) };
        var split = ErpTheme.CreateSplitContainer(Orientation.Horizontal, 0.52);

        _gridBatches = ErpTheme.CreateGrid();
        var topAct = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowOnly, WrapContents = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(2) };
        var btnWriteoff = ErpTheme.CreateButton("🗑️ إتلاف الكمية المحددة وترحيل الخسارة", ErpTheme.Crimson);
        btnWriteoff.Click += async (_, _) =>
        {
            if (_gridBatches.SelectedRows.Count == 0) return;
            int bid = Convert.ToInt32(_gridBatches.SelectedRows[0].Cells["ID"].Value);
            var b = _batches.FirstOrDefault(x => x.Id == bid);
            if (b is null) return;
            string? qtyStr = ErpTheme.PromptInput("ترحيل تالف", $"أدخل الكمية المراد إتلافها من {b.ItemName} (متوفر: {b.Quantity}):", b.Quantity.ToString("0.##"));
            if (qtyStr is null || !double.TryParse(qtyStr, out double q)) return;
            string reason = ErpTheme.PromptInput("سبب الإتلاف", "أدخل سبب الإتلاف:", b.IsExpired ? "منتهي الصلاحية" : "تلف مخزني") ?? "تالف";
            await ErpTheme.RunSafeAsync(this, async () => { await _inv.WriteoffSpoilageAsync(b.Id, b.ItemId, q, reason, ""); await RefreshDataAsync(); }, "تم تسجيل الإتلاف وتحديث القيد المحاسبي.");
        };
        topAct.Controls.Add(btnWriteoff);
        split.Panel1.Controls.Add(_gridBatches);
        split.Panel1.Controls.Add(topAct);

        _gridSpoilageLogs = ErpTheme.CreateGrid();
        var exp = ErpTheme.CreateExportToolbar(_gridSpoilageLogs, "سجل التالف ومنتهي الصلاحية");
        exp.Dock = DockStyle.Top;
        split.Panel2.Controls.Add(_gridSpoilageLogs);
        split.Panel2.Controls.Add(exp);

        tab.Controls.Add(split);
        _tabs.TabPages.Add(tab);
    }

    private void BindSpoilageGrids(List<BatchRowDto> batches, List<SpoilageRowDto> logs)
    {
        var bDt = new DataTable();
        bDt.Columns.Add("ID", typeof(int));
        bDt.Columns.Add("الصنف");
        bDt.Columns.Add("التشغيلة");
        bDt.Columns.Add("تاريخ الانتهاء");
        bDt.Columns.Add("الكمية");
        bDt.Columns.Add("تكلفة الوحدة");
        bDt.Columns.Add("المخزن");
        bDt.Columns.Add("الحالة");
        foreach (var b in batches)
            bDt.Rows.Add(b.Id, b.ItemName, b.BatchCode, b.ExpiryDate, b.Quantity.ToString("0.##"), b.UnitCost.ToString("N2"), b.WarehouseName, b.IsExpired ? "منتهي!" : "صالح");
        _gridBatches.DataSource = bDt;
        if (_gridBatches.Columns.Contains("ID")) _gridBatches.Columns["ID"]!.Visible = false;

        var lDt = new DataTable();
        lDt.Columns.Add("الصنف");
        lDt.Columns.Add("الكمية");
        lDt.Columns.Add("الخسارة");
        lDt.Columns.Add("السبب");
        lDt.Columns.Add("المستخدم");
        lDt.Columns.Add("التاريخ");
        foreach (var l in logs)
            lDt.Rows.Add(l.ItemName, l.Quantity.ToString("0.##"), l.TotalLoss.ToString("N2"), l.Reason, l.Username, l.CreatedAt);
        _gridSpoilageLogs.DataSource = lDt;
    }

    private void BuildStagnantTab()
    {
        var tab = new TabPage("الأصناف الراكدة والعروض") { BackColor = Color.White, Padding = new Padding(10) };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowOnly, WrapContents = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(2) };
        _numStagnantDays = new NumericUpDown { Width = 75, Minimum = 1, Maximum = 3650, Value = 30 };
        var btnLoad = ErpTheme.CreateButton("تحديث الراكد", ErpTheme.RoyalBlue);
        var btnDisc = ErpTheme.CreateButton("🏷️ تطبيق خصم تصفية %", ErpTheme.Amber);
        btnLoad.Click += async (_, _) => await RefreshStagnantAsync();
        btnDisc.Click += async (_, _) =>
        {
            if (_gridStagnant.SelectedRows.Count == 0) return;
            int id = Convert.ToInt32(_gridStagnant.SelectedRows[0].Cells["ID"].Value);
            string? pct = ErpTheme.PromptInput("خصم تصفية", "أدخل نسبة الخصم (مثلاً 15):", "15");
            if (pct is not null && double.TryParse(pct, out double d))
                await ErpTheme.RunSafeAsync(this, async () => { await _inv.ApplyClearanceDiscountAsync(id, d); await RefreshDataAsync(); }, "تم تطبيق خصم التصفية على الصنف.");
        };
        _gridStagnant = ErpTheme.CreateGrid();
        bar.Controls.AddRange(new Control[] { new Label { Text = "أيام الركود:", AutoSize = true, Margin = new Padding(4, 7, 4, 0) }, _numStagnantDays, btnLoad, btnDisc, ErpTheme.CreateExportToolbar(_gridStagnant, "الأصناف الراكدة") });
        tab.Controls.Add(_gridStagnant);
        tab.Controls.Add(bar);
        _tabs.TabPages.Add(tab);
    }

    private async Task RefreshStagnantAsync()
    {
        var rows = await _inv.GetStagnantItemsAsync((int)_numStagnantDays.Value);
        var dt = new DataTable();
        dt.Columns.Add("ID", typeof(int));
        dt.Columns.Add("الصنف");
        dt.Columns.Add("الكمية");
        dt.Columns.Add("سعر الشراء");
        dt.Columns.Add("سعر البيع");
        dt.Columns.Add("رأس المال المجمد");
        dt.Columns.Add("آخر بيع");
        dt.Columns.Add("أيام الركود");
        foreach (var r in rows)
            dt.Rows.Add(r.Id, r.Name, r.Quantity.ToString("0.##"), r.PurchasePrice.ToString("N2"), r.CurrentPrice.ToString("N2"), r.StockValue.ToString("N2"), r.LastSoldDate, r.DaysStagnant);
        _gridStagnant.DataSource = dt;
        if (_gridStagnant.Columns.Contains("ID")) _gridStagnant.Columns["ID"]!.Visible = false;
    }

    private void BuildShortagesTab()
    {
        var tab = new TabPage("النواقص وأوامر الشراء") { BackColor = Color.White, Padding = new Padding(10) };
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowOnly, WrapContents = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(2) };
        var btnAddPo = ErpTheme.CreateButton("➕ إضافة أمر شراء", ErpTheme.RoyalBlue);
        var btnBuyPo = ErpTheme.CreateButton("✅ تم الشراء", ErpTheme.Emerald);
        var btnExclude = ErpTheme.CreateOutlineButton("🚫 استثناء المحدد من النواقص", ErpTheme.Amber);
        var btnDelPo = ErpTheme.CreateButton("🗑️ حذف الأمر", ErpTheme.Crimson);

        btnAddPo.Click += async (_, _) =>
        {
            string? name = ErpTheme.PromptInput("أمر شراء", "اسم الصنف المطلوب:");
            if (string.IsNullOrWhiteSpace(name)) return;
            string? q = ErpTheme.PromptInput("أمر شراء", "الكمية المطلوبة:", "10");
            if (q is null || !int.TryParse(q, out int qty)) return;
            await ErpTheme.RunSafeAsync(this, async () => { await _inv.AddPurchaseOrderAsync(name, qty, "عاجل", ""); await RefreshShortagesAsync(); });
        };
        btnBuyPo.Click += async (_, _) =>
        {
            if (_gridPOs.SelectedRows.Count == 0) return;
            int id = Convert.ToInt32(_gridPOs.SelectedRows[0].Cells["ID"].Value);
            await ErpTheme.RunSafeAsync(this, async () => { await _inv.SetPurchaseOrderPurchasedAsync(id); await RefreshShortagesAsync(); });
        };
        btnDelPo.Click += async (_, _) =>
        {
            if (_gridPOs.SelectedRows.Count == 0) return;
            int id = Convert.ToInt32(_gridPOs.SelectedRows[0].Cells["ID"].Value);
            await ErpTheme.RunSafeAsync(this, async () => { await _inv.DeletePurchaseOrderAsync(id); await RefreshShortagesAsync(); });
        };
        btnExclude.Click += async (_, _) =>
        {
            if (_gridCritical.SelectedRows.Count == 0) return;
            int id = Convert.ToInt32(_gridCritical.SelectedRows[0].Cells["ID"].Value);
            await ErpTheme.RunSafeAsync(this, async () => { await _inv.SetItemsExcludedFromShortagesAsync(new[] { id }, true); await RefreshShortagesAsync(); });
        };

        top.Controls.AddRange(new Control[] { btnAddPo, btnBuyPo, btnDelPo, btnExclude });

        var split = ErpTheme.CreateSplitContainer(Orientation.Horizontal, 0.48);
        _gridCritical = ErpTheme.CreateGrid();
        _gridPOs = ErpTheme.CreateGrid();
        _gridExpiring = ErpTheme.CreateGrid();
        split.Panel1.Controls.Add(_gridCritical);
        var subSplit = ErpTheme.CreateSplitContainer(Orientation.Vertical, 0.52);
        subSplit.Panel1.Controls.Add(_gridPOs);
        subSplit.Panel2.Controls.Add(_gridExpiring);
        split.Panel2.Controls.Add(subSplit);

        tab.Controls.Add(split);
        tab.Controls.Add(top);
        _tabs.TabPages.Add(tab);
    }

    private async Task RefreshShortagesAsync()
    {
        var (crit, exp, pos, _) = await _inv.GetShortagesDashboardAsync();
        var cDt = new DataTable();
        cDt.Columns.Add("ID", typeof(int)); cDt.Columns.Add("الصنف الناقص/الحرج"); cDt.Columns.Add("المتوفر"); cDt.Columns.Add("سعر الشراء");
        foreach (var it in crit) cDt.Rows.Add(it.Id, it.Name, it.Quantity.ToString("0.##"), it.PurchasePrice.ToString("N2"));
        _gridCritical.DataSource = cDt;
        if (_gridCritical.Columns.Contains("ID")) _gridCritical.Columns["ID"]!.Visible = false;

        var pDt = new DataTable();
        pDt.Columns.Add("ID", typeof(int)); pDt.Columns.Add("الصنف المطلوب"); pDt.Columns.Add("الكمية"); pDt.Columns.Add("الأولوية"); pDt.Columns.Add("الحالة");
        foreach (var p in pos) pDt.Rows.Add(p.Id, p.ItemName, p.RequiredQuantity, p.Priority, p.Status);
        _gridPOs.DataSource = pDt;
        if (_gridPOs.Columns.Contains("ID")) _gridPOs.Columns["ID"]!.Visible = false;

        var eDt = new DataTable();
        eDt.Columns.Add("الصنف القريب انتهاؤه"); eDt.Columns.Add("الانتهاء"); eDt.Columns.Add("الكمية");
        foreach (var it in exp) eDt.Rows.Add(it.Name, it.ExpiryDate, it.Quantity.ToString("0.##"));
        _gridExpiring.DataSource = eDt;
    }

    private void BuildWarehousesTab()
    {
        var tab = new TabPage("المخازن والتحويل والجرد") { BackColor = Color.White, Padding = new Padding(10) };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowOnly, WrapContents = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(2) };
        var btnNewWh = ErpTheme.CreateButton("➕ إضافة مخزن/فرع", ErpTheme.Emerald);
        var btnTransfer = ErpTheme.CreateButton("🔄 تحويل مخزني", ErpTheme.RoyalBlue);
        var btnAudit = ErpTheme.CreateButton("📋 جرد وتعديل كمية", ErpTheme.Amber);

        btnNewWh.Click += async (_, _) =>
        {
            string? n = ErpTheme.PromptInput("مخزن جديد", "اسم المخزن أو الفرع:");
            if (string.IsNullOrWhiteSpace(n)) return;
            string loc = ErpTheme.PromptInput("مخزن جديد", "الموقع / العنوان:") ?? "";
            await ErpTheme.RunSafeAsync(this, async () => { await _inv.CreateWarehouseAsync(n, loc); await RefreshWarehousesAsync(); }, "تم إنشاء المخزن بنجاح.");
        };
        btnTransfer.Click += async (_, _) => await RunTransferDialogAsync();
        btnAudit.Click += async (_, _) => await RunAuditDialogAsync();
        bar.Controls.AddRange(new Control[] { btnNewWh, btnTransfer, btnAudit });

        var split = ErpTheme.CreateSplitContainer(Orientation.Horizontal, 0.44);
        _gridWarehouses = ErpTheme.CreateGrid();
        _gridTransfers = ErpTheme.CreateGrid();
        _gridAudits = ErpTheme.CreateGrid();
        split.Panel1.Controls.Add(_gridWarehouses);
        var bSplit = ErpTheme.CreateSplitContainer(Orientation.Vertical, 0.50);
        bSplit.Panel1.Controls.Add(_gridTransfers);
        bSplit.Panel2.Controls.Add(_gridAudits);
        split.Panel2.Controls.Add(bSplit);

        tab.Controls.Add(split);
        tab.Controls.Add(bar);
        _tabs.TabPages.Add(tab);
    }

    private async Task RefreshWarehousesAsync()
    {
        var (whs, trs, auds) = await _inv.GetWarehousesDashboardAsync();
        _warehouses = whs;
        var wDt = new DataTable();
        wDt.Columns.Add("المخزن"); wDt.Columns.Add("الموقع"); wDt.Columns.Add("رئيسي؟"); wDt.Columns.Add("عدد الأصناف"); wDt.Columns.Add("إجمالي الوحدات"); wDt.Columns.Add("قيمة المخزون");
        foreach (var w in whs) wDt.Rows.Add(w.Name, w.Location, w.IsMain ? "نعم" : "لا", w.ItemsCount, w.TotalUnits.ToString("0.##"), w.StockValue.ToString("N2"));
        _gridWarehouses.DataSource = wDt;

        var tDt = new DataTable();
        tDt.Columns.Add("من"); tDt.Columns.Add("إلى"); tDt.Columns.Add("الصنف"); tDt.Columns.Add("الكمية"); tDt.Columns.Add("التاريخ");
        foreach (var t in trs) tDt.Rows.Add(t.FromWarehouse, t.ToWarehouse, t.ItemName, t.Quantity.ToString("0.##"), t.CreatedAt);
        _gridTransfers.DataSource = tDt;

        var aDt = new DataTable();
        aDt.Columns.Add("المخزن"); aDt.Columns.Add("الصنف"); aDt.Columns.Add("دفتري"); aDt.Columns.Add("فعلي"); aDt.Columns.Add("الفارق");
        foreach (var a in auds) aDt.Rows.Add(a.WarehouseName, a.ItemName, a.SystemQty.ToString("0.##"), a.ActualQty.ToString("0.##"), a.Variance.ToString("+0.##;-0.##;0"));
        _gridAudits.DataSource = aDt;
    }

    private async Task RunTransferDialogAsync()
    {
        if (_warehouses.Count < 2 || _items.Count == 0) { ErpTheme.ShowError("يجب توفر مخزنين على الأقل وصنف واحد للتحويل."); return; }
        using var dlg = new Form { Text = "تحويل مخزني بين المستودعات", Size = new Size(420, 290), StartPosition = FormStartPosition.CenterParent, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true, BackColor = Color.White, Font = ErpTheme.BodyFont };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, Padding = new Padding(16) };
        var cFrom = new ComboBox { Width = 360, DropDownStyle = ComboBoxStyle.DropDownList };
        var cTo = new ComboBox { Width = 360, DropDownStyle = ComboBoxStyle.DropDownList };
        var cItem = new ComboBox { Width = 360, DropDownStyle = ComboBoxStyle.DropDownList };
        foreach (var w in _warehouses) { cFrom.Items.Add(new IdLbl(w.Id, w.Name)); cTo.Items.Add(new IdLbl(w.Id, w.Name)); }
        foreach (var it in _items) cItem.Items.Add(new IdLbl(it.Id, $"{it.Name} ({it.Quantity})"));
        cFrom.SelectedIndex = 0; cTo.SelectedIndex = 1; cItem.SelectedIndex = 0;
        var numQ = new NumericUpDown { Width = 140, Maximum = 999999, DecimalPlaces = 2, Value = 1 };
        var btnOk = ErpTheme.CreateButton("تنفيذ التحويل", ErpTheme.RoyalBlue, 150);
        btnOk.Click += async (_, _) =>
        {
            await ErpTheme.RunSafeAsync(dlg, async () =>
            {
                await _inv.TransferStockAsync(((IdLbl)cFrom.SelectedItem!).Id, ((IdLbl)cTo.SelectedItem!).Id, ((IdLbl)cItem.SelectedItem!).Id, (double)numQ.Value, "");
                dlg.DialogResult = DialogResult.OK; dlg.Close();
            });
        };
        flow.Controls.AddRange(new Control[] { new Label { Text = "من مخزن:", AutoSize = true }, cFrom, new Label { Text = "إلى مخزن:", AutoSize = true }, cTo, new Label { Text = "الصنف:", AutoSize = true }, cItem, new Label { Text = "الكمية:", AutoSize = true }, numQ, btnOk });
        dlg.Controls.Add(flow);
        if (dlg.ShowDialog(this) == DialogResult.OK) await RefreshDataAsync();
    }

    private async Task RunAuditDialogAsync()
    {
        if (_warehouses.Count == 0 || _items.Count == 0) return;
        using var dlg = new Form { Text = "جرد وتعديل الكمية الفعلية", Size = new Size(420, 260), StartPosition = FormStartPosition.CenterParent, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true, BackColor = Color.White, Font = ErpTheme.BodyFont };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, Padding = new Padding(16) };
        var cWh = new ComboBox { Width = 360, DropDownStyle = ComboBoxStyle.DropDownList };
        var cItem = new ComboBox { Width = 360, DropDownStyle = ComboBoxStyle.DropDownList };
        foreach (var w in _warehouses) cWh.Items.Add(new IdLbl(w.Id, w.Name));
        foreach (var it in _items) cItem.Items.Add(new IdLbl(it.Id, $"{it.Name} (الحالي: {it.Quantity})"));
        cWh.SelectedIndex = 0; cItem.SelectedIndex = 0;
        var numQ = new NumericUpDown { Width = 140, Maximum = 999999, DecimalPlaces = 2, Value = 0 };
        var btnOk = ErpTheme.CreateButton("اعتماد الجرد", ErpTheme.Amber, 150);
        btnOk.Click += async (_, _) =>
        {
            await ErpTheme.RunSafeAsync(dlg, async () =>
            {
                await _inv.AuditWarehouseStockAsync(((IdLbl)cWh.SelectedItem!).Id, ((IdLbl)cItem.SelectedItem!).Id, (double)numQ.Value, "جرد مكتبي");
                dlg.DialogResult = DialogResult.OK; dlg.Close();
            });
        };
        flow.Controls.AddRange(new Control[] { new Label { Text = "المخزن:", AutoSize = true }, cWh, new Label { Text = "الصنف:", AutoSize = true }, cItem, new Label { Text = "الكمية الفعلية:", AutoSize = true }, numQ, btnOk });
        dlg.Controls.Add(flow);
        if (dlg.ShowDialog(this) == DialogResult.OK) await RefreshDataAsync();
    }

    private void BuildBarcodesTab()
    {
        var tab = new TabPage("طباعة ملصقات الباركود (Code128)") { BackColor = Color.White, Padding = new Padding(14) };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowOnly, WrapContents = true, FlowDirection = FlowDirection.RightToLeft };
        _cmbBarcodeItem = new ComboBox { Width = 250, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbBarcodeItem.SelectedIndexChanged += (_, _) => _barcodePreview.Invalidate();
        _numBarcodeCopies = new NumericUpDown { Width = 75, Minimum = 1, Maximum = 120, Value = 12 };
        _cmbBarcodeMode = new ComboBox { Width = 180, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbBarcodeMode.Items.AddRange(new object[] { "ورق A4 (3 أعمدة × 8 صفوف)", "رول حراري 50×25 مم" });
        _cmbBarcodeMode.SelectedIndex = 0;
        var btnPrint = ErpTheme.CreateButton("🖨️ معاينة وطباعة الملصقات", ErpTheme.Navy);
        btnPrint.Click += (_, _) =>
        {
            if (_cmbBarcodeItem.SelectedItem is not IdLbl sel) return;
            var it = _items.FirstOrDefault(x => x.Id == sel.Id);
            if (it is null) return;
            PrintAndExportService.PreviewBarcodeLabels(it, _session.CurrentStore, (int)_numBarcodeCopies.Value, _cmbBarcodeMode.SelectedIndex == 1);
        };
        bar.Controls.AddRange(new Control[]
        {
            new Label { Text = "الصنف:", AutoSize = true, Margin = new Padding(4, 7, 4, 0) }, _cmbBarcodeItem,
            new Label { Text = "النسخ:", AutoSize = true, Margin = new Padding(4, 7, 4, 0) }, _numBarcodeCopies,
            _cmbBarcodeMode, btnPrint
        });

        _barcodePreview = new Panel { Dock = DockStyle.Fill, BackColor = ErpTheme.Canvas, BorderStyle = BorderStyle.FixedSingle };
        _barcodePreview.Paint += (_, e) =>
        {
            if (_cmbBarcodeItem.SelectedItem is not IdLbl sel) return;
            var it = _items.FirstOrDefault(x => x.Id == sel.Id);
            if (it is null) return;
            string code = !string.IsNullOrWhiteSpace(it.SerialNumber) ? it.SerialNumber : !string.IsNullOrWhiteSpace(it.PartNumber) ? it.PartNumber : $"ERP-{it.Id:D5}";
            var box = new Rectangle(Math.Max(20, (_barcodePreview.Width - 280) / 2), 40, 280, 150);
            e.Graphics.FillRectangle(Brushes.White, box);
            e.Graphics.DrawRectangle(Pens.SlateGray, box);
            var cf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            e.Graphics.DrawString($"{_session.CurrentStore.StoreName} — {it.Name}", ErpTheme.BoldFont, Brushes.Black, new RectangleF(box.X, box.Y + 6, box.Width, 28), cf);
            PrintAndExportService.DrawCode128Barcode(e.Graphics, new RectangleF(box.X + 20, box.Y + 42, box.Width - 40, 56), code);
            e.Graphics.DrawString(code, ErpTheme.SmallFont, Brushes.DimGray, new RectangleF(box.X, box.Y + 102, box.Width, 20), cf);
            e.Graphics.DrawString($"{it.CurrentPrice:N2} {_session.CurrentStore.Currency}", ErpTheme.BoldFont, Brushes.DarkBlue, new RectangleF(box.X, box.Y + 122, box.Width, 24), cf);
        };

        tab.Controls.Add(_barcodePreview);
        tab.Controls.Add(bar);
        _tabs.TabPages.Add(tab);
    }

    private void BindBarcodeItems()
    {
        _cmbBarcodeItem.Items.Clear();
        foreach (var it in _items) _cmbBarcodeItem.Items.Add(new IdLbl(it.Id, it.Name));
        if (_cmbBarcodeItem.Items.Count > 0) _cmbBarcodeItem.SelectedIndex = 0;
    }

    private sealed record IdLbl(int Id, string Name) { public override string ToString() => Name; }
}
