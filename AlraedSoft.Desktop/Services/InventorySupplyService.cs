using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using AlraedSoft.Desktop.Data;
using AlraedSoft.Desktop.Models;
using Npgsql;

namespace AlraedSoft.Desktop.Services;

public sealed record RestockLineInput(int? ItemId, string ItemName, double Quantity, double PurchasePrice, double SellingPrice, string ExpiryDate, string BatchCode, string UnitName);
public sealed record ScannedInvoiceItemDto(string Name, double Quantity, double PurchasePrice, double SellingPrice, string ExpiryDate);
public sealed record ScannedInvoiceDto(string InvoiceNumber, string SupplierName, List<ScannedInvoiceItemDto> Items);
public sealed record BatchRowDto(int Id, int ItemId, string ItemName, string BatchCode, string ExpiryDate, double Quantity, double UnitCost, string WarehouseName, bool IsExpired);
public sealed record SpoilageRowDto(int Id, string ItemName, double Quantity, double UnitCost, double TotalLoss, string Reason, string Notes, string Username, string CreatedAt);
public sealed record StagnantItemDto(int Id, string Name, double Quantity, double PurchasePrice, double CurrentPrice, double StockValue, string LastSoldDate, int DaysStagnant);
public sealed record PurchaseOrderDto(int Id, string ItemName, int RequiredQuantity, string Priority, string Status, string DateRequested, string Notes);
public sealed record StockTransferDto(int Id, string FromWarehouse, string ToWarehouse, string ItemName, double Quantity, string Notes, string Username, string CreatedAt);
public sealed record StockAuditDto(int Id, string WarehouseName, string ItemName, double SystemQty, double ActualQty, double Variance, string Notes, string Username, string CreatedAt);
public sealed record SupplierDto(int Id, string Name, string Phone, string Address, double TotalDebt, string Notes, string UpdatedAt);
public sealed record SupplierStatementDto(SupplierDto Supplier, List<(string Date, string Kind, string Reference, double Debit, double Credit, string Notes)> Movements);

public sealed class InventorySupplyService
{
    private readonly SessionContext _session;
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(45) };

    public InventorySupplyService(SessionContext session)
    {
        _session = session;
    }

    public async Task<List<ItemRecord>> GetInventoryAsync(string search = "", string sortBy = "name_asc")
    {
        var list = new List<ItemRecord>();
        await using var conn = await _session.Db.OpenConnectionAsync();
        string orderClause = sortBy switch
        {
            "qty_asc" => "quantity ASC, name ASC",
            "qty_desc" => "quantity DESC, name ASC",
            "expiry_asc" => "(expiry_date IS NULL) ASC, expiry_date ASC, name ASC",
            "price_desc" => "current_price DESC, name ASC",
            _ => "name ASC"
        };

        var conds = new List<string> { "store_id = @s" };
        if (!string.IsNullOrWhiteSpace(search))
            conds.Add("(name ILIKE @q OR COALESCE(serial_number, '') ILIKE @q OR COALESCE(model, '') ILIKE @q OR COALESCE(part_number, '') ILIKE @q)");

        await using var cmd = new NpgsqlCommand($@"
            SELECT id, store_id, name, purchase_price, min_selling_price, max_selling_price, avg_selling_price,
                   current_price, quantity, COALESCE(expiry_date::text, '') AS expiry_date,
                   COALESCE(serial_number, '') AS serial_number,
                   COALESCE(unit_name, 'حبة') AS unit_name,
                   COALESCE(sub_unit_name, '') AS sub_unit_name,
                   COALESCE(sub_units_per_unit, 1) AS sub_units_per_unit,
                   COALESCE(model, '') AS model,
                   COALESCE(warranty_months, 0) AS warranty_months,
                   COALESCE(size, '') AS size,
                   COALESCE(color, '') AS color,
                   COALESCE(part_number, '') AS part_number,
                   COALESCE(wholesale_price, 0) AS wholesale_price
            FROM items WHERE {string.Join(" AND ", conds)} ORDER BY {orderClause}", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        if (!string.IsNullOrWhiteSpace(search))
            cmd.Parameters.AddWithValue("@q", $"%{search.Trim()}%");

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(PosSalesService.ReadItemRecord(r));
        return list;
    }

    public async Task<int> SaveItemAsync(ItemRecord item, int? warehouseId = null, bool recordCashPurchase = false)
    {
        if (string.IsNullOrWhiteSpace(item.Name))
            throw new InvalidOperationException("أدخل اسم الصنف.");
        if (item.CurrentPrice <= 0)
            throw new InvalidOperationException("سعر البيع يجب أن يكون أكبر من صفر.");

        DateTime? expDate = DateTime.TryParse(item.ExpiryDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.Date : null;
        int storeId = _session.ActiveStoreId;
        int whId = warehouseId ?? _session.ActiveWarehouseId;

        int savedId = await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            if (whId <= 0) whId = await PostgresSchemaInitializer.EnsureStoreDefaultsAsync(conn, tx, storeId);

            if (item.Id <= 0)
            {
                int newId;
                await using (var ins = new NpgsqlCommand(@"
                    INSERT INTO items
                        (store_id, name, purchase_price, min_selling_price, max_selling_price, avg_selling_price,
                         current_price, quantity, expiry_date, serial_number, unit_name, sub_unit_name, sub_units_per_unit,
                         model, warranty_months, size, color, part_number, wholesale_price)
                    VALUES (@s, @n, @pp, @minp, @maxp, @avgp, @cp, @q, @exp, @sn, @un, @sun, @spu, @m, @wm, @sz, @col, @pn, @wp)
                    RETURNING id", conn, tx))
                {
                    ins.Parameters.AddWithValue("@s", storeId);
                    ins.Parameters.AddWithValue("@n", item.Name.Trim());
                    ins.Parameters.AddWithValue("@pp", Math.Round(item.PurchasePrice, 2));
                    ins.Parameters.AddWithValue("@minp", Math.Round(item.MinSellingPrice > 0 ? item.MinSellingPrice : item.CurrentPrice, 2));
                    ins.Parameters.AddWithValue("@maxp", Math.Round(item.MaxSellingPrice > 0 ? item.MaxSellingPrice : item.CurrentPrice, 2));
                    ins.Parameters.AddWithValue("@avgp", Math.Round(item.AvgSellingPrice > 0 ? item.AvgSellingPrice : item.CurrentPrice, 2));
                    ins.Parameters.AddWithValue("@cp", Math.Round(item.CurrentPrice, 2));
                    ins.Parameters.AddWithValue("@q", Math.Round(Math.Max(0, item.Quantity), 4));
                    ins.Parameters.AddWithValue("@exp", (object?)expDate ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@sn", (item.SerialNumber ?? "").Trim());
                    ins.Parameters.AddWithValue("@un", string.IsNullOrWhiteSpace(item.UnitName) ? "حبة" : item.UnitName.Trim());
                    ins.Parameters.AddWithValue("@sun", (item.SubUnitName ?? "").Trim());
                    ins.Parameters.AddWithValue("@spu", Math.Max(1, item.SubUnitsPerUnit));
                    ins.Parameters.AddWithValue("@m", (item.Model ?? "").Trim());
                    ins.Parameters.AddWithValue("@wm", Math.Max(0, item.WarrantyMonths));
                    ins.Parameters.AddWithValue("@sz", (item.Size ?? "").Trim());
                    ins.Parameters.AddWithValue("@col", (item.Color ?? "").Trim());
                    ins.Parameters.AddWithValue("@pn", (item.PartNumber ?? "").Trim());
                    ins.Parameters.AddWithValue("@wp", Math.Round(item.WholesalePrice, 2));
                    newId = Convert.ToInt32(await ins.ExecuteScalarAsync());
                }

                await AccountingHelper.SyncWarehouseStockAsync(conn, tx, storeId, whId, newId, item.Quantity);
                if (expDate is not null && item.Quantity > 0)
                    await AccountingHelper.SyncItemBatchOnStockInAsync(conn, tx, storeId, newId, whId, item.Quantity, item.PurchasePrice, expDate);

                double stockCost = Math.Round(item.PurchasePrice * Math.Max(0, item.Quantity), 2);
                if (stockCost > 0.005)
                {
                    string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                    if (recordCashPurchase)
                    {
                        await using var cf = new NpgsqlCommand(@"
                            INSERT INTO cash_flow (store_id, date, type, category, amount, notes, payment_method)
                            VALUES (@s, @d, 'OUT', 'شراء بضاعة', @amt, @n, 'cash')", conn, tx);
                        cf.Parameters.AddWithValue("@s", storeId);
                        cf.Parameters.AddWithValue("@d", nowStr);
                        cf.Parameters.AddWithValue("@amt", stockCost);
                        cf.Parameters.AddWithValue("@n", $"رصيد افتتاحي/شراء صنف جديد: {item.Name}");
                        await cf.ExecuteNonQueryAsync();
                    }

                    string creditAcc = recordCashPurchase ? "1001" : "3001";
                    await AccountingHelper.RecordJournalEntryAsync(conn, tx, storeId, nowStr,
                        $"إضافة صنف للمخزون: {item.Name}",
                        new()
                        {
                            new() { Code = "1201", Debit = stockCost, Memo = item.Name },
                            new() { Code = creditAcc, Credit = stockCost, Memo = recordCashPurchase ? "شراء نقدي" : "أرصدة مخزون افتتاحية" },
                        }, "add_item", newId.ToString(), _session.CurrentUser?.Username ?? "user");
                }
                return newId;
            }
            else
            {
                await using var upd = new NpgsqlCommand(@"
                    UPDATE items
                    SET name = @n, purchase_price = @pp, min_selling_price = @minp, max_selling_price = @maxp,
                        avg_selling_price = @avgp, current_price = @cp, quantity = @q, expiry_date = @exp,
                        serial_number = @sn, unit_name = @un, sub_unit_name = @sun, sub_units_per_unit = @spu,
                        model = @m, warranty_months = @wm, size = @sz, color = @col, part_number = @pn, wholesale_price = @wp
                    WHERE id = @id AND store_id = @s", conn, tx);
                upd.Parameters.AddWithValue("@n", item.Name.Trim());
                upd.Parameters.AddWithValue("@pp", Math.Round(item.PurchasePrice, 2));
                upd.Parameters.AddWithValue("@minp", Math.Round(item.MinSellingPrice, 2));
                upd.Parameters.AddWithValue("@maxp", Math.Round(item.MaxSellingPrice, 2));
                upd.Parameters.AddWithValue("@avgp", Math.Round(item.AvgSellingPrice, 2));
                upd.Parameters.AddWithValue("@cp", Math.Round(item.CurrentPrice, 2));
                upd.Parameters.AddWithValue("@q", Math.Round(Math.Max(0, item.Quantity), 4));
                upd.Parameters.AddWithValue("@exp", (object?)expDate ?? DBNull.Value);
                upd.Parameters.AddWithValue("@sn", (item.SerialNumber ?? "").Trim());
                upd.Parameters.AddWithValue("@un", string.IsNullOrWhiteSpace(item.UnitName) ? "حبة" : item.UnitName.Trim());
                upd.Parameters.AddWithValue("@sun", (item.SubUnitName ?? "").Trim());
                upd.Parameters.AddWithValue("@spu", Math.Max(1, item.SubUnitsPerUnit));
                upd.Parameters.AddWithValue("@m", (item.Model ?? "").Trim());
                upd.Parameters.AddWithValue("@wm", Math.Max(0, item.WarrantyMonths));
                upd.Parameters.AddWithValue("@sz", (item.Size ?? "").Trim());
                upd.Parameters.AddWithValue("@col", (item.Color ?? "").Trim());
                upd.Parameters.AddWithValue("@pn", (item.PartNumber ?? "").Trim());
                upd.Parameters.AddWithValue("@wp", Math.Round(item.WholesalePrice, 2));
                upd.Parameters.AddWithValue("@id", item.Id);
                upd.Parameters.AddWithValue("@s", storeId);
                await upd.ExecuteNonQueryAsync();
                return item.Id;
            }
        });

        await _session.LogActivityAsync(item.Id <= 0 ? "إضافة صنف جديد" : "تعديل صنف", $"{item.Name} (كمية: {item.Quantity})");
        return savedId;
    }

    public async Task DeleteItemAsync(int itemId)
    {
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("DELETE FROM items WHERE id = @id AND store_id = @s", conn);
        cmd.Parameters.AddWithValue("@id", itemId);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        await cmd.ExecuteNonQueryAsync();
        await _session.LogActivityAsync("حذف صنف", $"صنف رقم #{itemId}");
    }

    public async Task RestockBatchAsync(
        List<RestockLineInput> lines, int? supplierId, int? warehouseId, string paymentMode, string invoiceNumber, double paidCashNow = 0)
    {
        if (lines.Count == 0) throw new InvalidOperationException("أضف صنفاً واحداً على الأقل للتوريد.");
        int storeId = _session.ActiveStoreId;
        int whId = warehouseId ?? _session.ActiveWarehouseId;
        string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            if (whId <= 0) whId = await PostgresSchemaInitializer.EnsureStoreDefaultsAsync(conn, tx, storeId);

            double totalCost = 0;
            foreach (var line in lines)
            {
                if (line.Quantity <= 0 || line.PurchasePrice < 0)
                    throw new InvalidOperationException($"بيانات التوريد غير صالحة للصنف {line.ItemName}.");
                totalCost = Math.Round(totalCost + line.Quantity * line.PurchasePrice, 2);

                int targetItemId = line.ItemId ?? 0;
                DateTime? expDate = DateTime.TryParse(line.ExpiryDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.Date : null;

                if (targetItemId <= 0)
                {
                    await using var selByName = new NpgsqlCommand("SELECT id FROM items WHERE store_id = @s AND LOWER(TRIM(name)) = LOWER(@n) LIMIT 1 FOR UPDATE", conn, tx);
                    selByName.Parameters.AddWithValue("@s", storeId);
                    selByName.Parameters.AddWithValue("@n", line.ItemName.Trim());
                    var o = await selByName.ExecuteScalarAsync();
                    if (o is not null && o != DBNull.Value) targetItemId = Convert.ToInt32(o);
                }

                if (targetItemId > 0)
                {
                    await using var upd = new NpgsqlCommand(@"
                        UPDATE items SET quantity = quantity + @q,
                                         purchase_price = @pp,
                                         current_price = CASE WHEN @sp > 0 THEN @sp ELSE current_price END,
                                         expiry_date = COALESCE(@exp, expiry_date)
                        WHERE id = @id AND store_id = @s", conn, tx);
                    upd.Parameters.AddWithValue("@q", line.Quantity);
                    upd.Parameters.AddWithValue("@pp", Math.Round(line.PurchasePrice, 2));
                    upd.Parameters.AddWithValue("@sp", Math.Round(line.SellingPrice, 2));
                    upd.Parameters.AddWithValue("@exp", (object?)expDate ?? DBNull.Value);
                    upd.Parameters.AddWithValue("@id", targetItemId);
                    upd.Parameters.AddWithValue("@s", storeId);
                    await upd.ExecuteNonQueryAsync();
                }
                else
                {
                    double sp = line.SellingPrice > 0 ? line.SellingPrice : Math.Round(line.PurchasePrice * 1.2, 2);
                    await using var ins = new NpgsqlCommand(@"
                        INSERT INTO items (store_id, name, purchase_price, min_selling_price, max_selling_price, avg_selling_price, current_price, quantity, expiry_date, unit_name)
                        VALUES (@s, @n, @pp, @sp, @sp, @sp, @sp, @q, @exp, @un) RETURNING id", conn, tx);
                    ins.Parameters.AddWithValue("@s", storeId);
                    ins.Parameters.AddWithValue("@n", line.ItemName.Trim());
                    ins.Parameters.AddWithValue("@pp", Math.Round(line.PurchasePrice, 2));
                    ins.Parameters.AddWithValue("@sp", Math.Round(sp, 2));
                    ins.Parameters.AddWithValue("@q", line.Quantity);
                    ins.Parameters.AddWithValue("@exp", (object?)expDate ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@un", string.IsNullOrWhiteSpace(line.UnitName) ? "حبة" : line.UnitName);
                    targetItemId = Convert.ToInt32(await ins.ExecuteScalarAsync());
                }

                await AccountingHelper.SyncWarehouseStockAsync(conn, tx, storeId, whId, targetItemId, line.Quantity);
                if (expDate is not null)
                    await AccountingHelper.SyncItemBatchOnStockInAsync(conn, tx, storeId, targetItemId, whId, line.Quantity, line.PurchasePrice, expDate, line.BatchCode);

                await using var logCmd = new NpgsqlCommand(@"
                    INSERT INTO restock_logs (store_id, item_id, item_name, quantity, purchase_price, selling_price, expiry_date, total_cost, paid_from_cash, supplier_id, warehouse_id, payment_mode, invoice_number, username)
                    VALUES (@s, @iid, @in, @q, @pp, @sp, @exp, @tc, @pfc, @sid, @wh, @pm, @inv, @u)", conn, tx);
                logCmd.Parameters.AddWithValue("@s", storeId);
                logCmd.Parameters.AddWithValue("@iid", targetItemId);
                logCmd.Parameters.AddWithValue("@in", line.ItemName.Trim());
                logCmd.Parameters.AddWithValue("@q", line.Quantity);
                logCmd.Parameters.AddWithValue("@pp", Math.Round(line.PurchasePrice, 2));
                logCmd.Parameters.AddWithValue("@sp", Math.Round(line.SellingPrice, 2));
                logCmd.Parameters.AddWithValue("@exp", (object?)expDate ?? DBNull.Value);
                logCmd.Parameters.AddWithValue("@tc", Math.Round(line.Quantity * line.PurchasePrice, 2));
                logCmd.Parameters.AddWithValue("@pfc", paymentMode == "cash");
                logCmd.Parameters.AddWithValue("@sid", (object?)supplierId ?? DBNull.Value);
                logCmd.Parameters.AddWithValue("@wh", whId);
                logCmd.Parameters.AddWithValue("@pm", paymentMode);
                logCmd.Parameters.AddWithValue("@inv", invoiceNumber ?? "");
                logCmd.Parameters.AddWithValue("@u", _session.CurrentUser?.Username ?? "user");
                await logCmd.ExecuteNonQueryAsync();
            }

            if (totalCost > 0.005)
            {
                double paidAmt = paymentMode == "cash" ? totalCost : paymentMode == "partial" ? Math.Min(totalCost, Math.Max(0, paidCashNow)) : 0;
                double debtAmt = Math.Round(totalCost - paidAmt, 2);

                if (supplierId is > 0)
                {
                    await using var piCmd = new NpgsqlCommand(@"
                        INSERT INTO purchase_invoices (store_id, supplier_id, warehouse_id, invoice_number, total_amount, paid_amount, payment_mode, notes, username)
                        VALUES (@s, @sid, @wh, @inv, @tot, @paid, @pm, @n, @u)", conn, tx);
                    piCmd.Parameters.AddWithValue("@s", storeId);
                    piCmd.Parameters.AddWithValue("@sid", supplierId.Value);
                    piCmd.Parameters.AddWithValue("@wh", whId);
                    piCmd.Parameters.AddWithValue("@inv", string.IsNullOrWhiteSpace(invoiceNumber) ? $"PUR-{DateTime.Now:yyyyMMddHHmm}" : invoiceNumber.Trim());
                    piCmd.Parameters.AddWithValue("@tot", totalCost);
                    piCmd.Parameters.AddWithValue("@paid", paidAmt);
                    piCmd.Parameters.AddWithValue("@pm", paymentMode);
                    piCmd.Parameters.AddWithValue("@n", $"توريد {lines.Count} أصناف");
                    piCmd.Parameters.AddWithValue("@u", _session.CurrentUser?.Username ?? "user");
                    await piCmd.ExecuteNonQueryAsync();

                    if (debtAmt > 0.005)
                    {
                        await using var updSup = new NpgsqlCommand("UPDATE suppliers SET total_debt = COALESCE(total_debt, 0) + @d, updated_at = CURRENT_TIMESTAMP WHERE id = @sid AND store_id = @s", conn, tx);
                        updSup.Parameters.AddWithValue("@d", debtAmt);
                        updSup.Parameters.AddWithValue("@sid", supplierId.Value);
                        updSup.Parameters.AddWithValue("@s", storeId);
                        await updSup.ExecuteNonQueryAsync();
                    }
                }

                if (paidAmt > 0.005)
                {
                    await using var cfCmd = new NpgsqlCommand(@"
                        INSERT INTO cash_flow (store_id, date, type, category, amount, invoice_number, notes, payment_method)
                        VALUES (@s, @d, 'OUT', 'شراء بضاعة', @amt, @inv, @n, 'cash')", conn, tx);
                    cfCmd.Parameters.AddWithValue("@s", storeId);
                    cfCmd.Parameters.AddWithValue("@d", nowStr);
                    cfCmd.Parameters.AddWithValue("@amt", paidAmt);
                    cfCmd.Parameters.AddWithValue("@inv", invoiceNumber ?? "");
                    cfCmd.Parameters.AddWithValue("@n", $"توريد بضاعة ({lines.Count} أصناف)");
                    await cfCmd.ExecuteNonQueryAsync();
                }

                var jLines = new List<JournalLineInput> { new() { Code = "1201", Debit = totalCost, Memo = $"توريد بضاعة {invoiceNumber}" } };
                if (paidAmt > 0.005) jLines.Add(new() { Code = "1001", Credit = paidAmt, Memo = "سداد نقدي للمشتريات" });
                if (debtAmt > 0.005) jLines.Add(new() { Code = supplierId is > 0 ? "2001" : "3001", Credit = debtAmt, Memo = supplierId is > 0 ? "آجل للمورد" : "تمويل مخزون" });
                await AccountingHelper.RecordJournalEntryAsync(conn, tx, storeId, nowStr,
                    $"قيد توريد مخزني ({lines.Count} أصناف)", jLines, "restock", invoiceNumber ?? "", _session.CurrentUser?.Username ?? "user");
            }
        });

        await _session.LogActivityAsync("توريد بضاعة", $"{lines.Count} أصناف - فاتورة {invoiceNumber}");
    }

    public async Task<ScannedInvoiceDto> ScanInvoiceWithGeminiAsync(byte[] fileBytes, string mimeType)
    {
        string apiKey = _session.GetEffectiveGeminiApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("مفتاح Gemini API غير مضبوط في الإعدادات أو ملف .env.");

        string prompt = "Extract the purchase invoice details from this document/image and return ONLY valid JSON with keys: " +
                        "{\"invoice_number\":\"\", \"supplier_name\":\"\", \"items\":[{\"name\":\"\", \"quantity\":1, \"purchase_price\":0, \"selling_price\":0, \"expiry_date\":\"YYYY-MM-DD or empty\"}]}.";
        var body = new
        {
            contents = new[]
            {
                new
                {
                    parts = new object[]
                    {
                        new { text = prompt },
                        new { inline_data = new { mime_type = mimeType, data = Convert.ToBase64String(fileBytes) } }
                    }
                }
            }
        };

        string url = $"https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent?key={Uri.EscapeDataString(apiKey)}";
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        using var resp = await SharedHttp.SendAsync(req);
        string respJson = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"فشل قراءة الفاتورة عبر الذكاء الاصطناعي ({(int)resp.StatusCode}).");

        using var doc = JsonDocument.Parse(respJson);
        string rawText = doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString() ?? "{}";
        int firstBrace = rawText.IndexOf('{');
        int lastBrace = rawText.LastIndexOf('}');
        if (firstBrace >= 0 && lastBrace > firstBrace)
            rawText = rawText[firstBrace..(lastBrace + 1)];

        using var parsed = JsonDocument.Parse(rawText);
        var root = parsed.RootElement;
        string invNum = root.TryGetProperty("invoice_number", out var invEl) ? (invEl.GetString() ?? "") : "";
        string supName = root.TryGetProperty("supplier_name", out var supEl) ? (supEl.GetString() ?? "") : "";
        var items = new List<ScannedInvoiceItemDto>();

        if (root.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray())
            {
                string n = el.TryGetProperty("name", out var ne) ? (ne.GetString() ?? "") : "";
                if (string.IsNullOrWhiteSpace(n)) continue;
                double q = el.TryGetProperty("quantity", out var qe) && qe.TryGetDouble(out var qv) ? Math.Max(1, qv) : 1;
                double pp = el.TryGetProperty("purchase_price", out var pe) && pe.TryGetDouble(out var pv) ? Math.Max(0, pv) : 0;
                double sp = el.TryGetProperty("selling_price", out var se) && se.TryGetDouble(out var sv) ? Math.Max(0, sv) : Math.Round(pp * 1.2, 2);
                string exp = el.TryGetProperty("expiry_date", out var ee) ? (ee.GetString() ?? "") : "";
                items.Add(new ScannedInvoiceItemDto(n.Trim(), q, pp, sp, exp.Trim()));
            }
        }
        return new ScannedInvoiceDto(invNum, supName, items);
    }

    public async Task<(List<BatchRowDto> Batches, List<SpoilageRowDto> Logs)> GetSpoilageDashboardAsync()
    {
        var batches = new List<BatchRowDto>();
        var logs = new List<SpoilageRowDto>();
        await using var conn = await _session.Db.OpenConnectionAsync();

        await using (var cmd = new NpgsqlCommand(@"
            SELECT b.id, b.item_id, COALESCE(i.name, '') AS item_name, COALESCE(b.batch_code, '') AS bc,
                   COALESCE(b.expiry_date::text, '') AS exp, b.quantity, COALESCE(b.purchase_price, i.purchase_price, 0) AS uc,
                   COALESCE(w.name, 'المخزن الرئيسي') AS wn,
                   (b.expiry_date IS NOT NULL AND b.expiry_date < CURRENT_DATE) AS is_exp
            FROM item_batches b
            JOIN items i ON i.id = b.item_id
            LEFT JOIN warehouses w ON w.id = b.warehouse_id
            WHERE b.store_id = @s AND b.quantity > 0
            ORDER BY (b.expiry_date IS NULL) ASC, b.expiry_date ASC LIMIT 250", conn))
        {
            cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                batches.Add(new BatchRowDto(
                    DbConnectionManager.GetInt(r, "id"),
                    DbConnectionManager.GetInt(r, "item_id"),
                    DbConnectionManager.GetString(r, "item_name"),
                    DbConnectionManager.GetString(r, "bc"),
                    DbConnectionManager.GetString(r, "exp"),
                    DbConnectionManager.GetDouble(r, "quantity"),
                    Math.Round(DbConnectionManager.GetDouble(r, "uc"), 2),
                    DbConnectionManager.GetString(r, "wn"),
                    DbConnectionManager.GetBool(r, "is_exp")));
            }
        }

        await using (var lCmd = new NpgsqlCommand(@"
            SELECT id, item_name, quantity, unit_cost, total_loss, reason, COALESCE(notes, '') AS notes,
                   COALESCE(username, '') AS username, COALESCE(created_at::text, '') AS ca
            FROM spoilage_logs WHERE store_id = @s ORDER BY id DESC LIMIT 200", conn))
        {
            lCmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
            await using var r = await lCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                logs.Add(new SpoilageRowDto(
                    DbConnectionManager.GetInt(r, "id"),
                    DbConnectionManager.GetString(r, "item_name"),
                    DbConnectionManager.GetDouble(r, "quantity"),
                    Math.Round(DbConnectionManager.GetDouble(r, "unit_cost"), 2),
                    Math.Round(DbConnectionManager.GetDouble(r, "total_loss"), 2),
                    DbConnectionManager.GetString(r, "reason"),
                    DbConnectionManager.GetString(r, "notes"),
                    DbConnectionManager.GetString(r, "username"),
                    DbConnectionManager.GetString(r, "ca")));
            }
        }
        return (batches, logs);
    }

    public async Task WriteoffSpoilageAsync(int? batchId, int? itemId, double qty, string reason, string notes)
    {
        if (qty <= 0) throw new InvalidOperationException("كمية التالف يجب أن تكون أكبر من صفر.");
        string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            int storeId = _session.ActiveStoreId;
            int targetItemId = itemId ?? 0;
            int? whId = _session.ActiveWarehouseId > 0 ? _session.ActiveWarehouseId : null;
            double unitCost = 0;

            if (batchId is > 0)
            {
                await using var bSel = new NpgsqlCommand("SELECT item_id, warehouse_id, quantity, purchase_price FROM item_batches WHERE id = @bid AND store_id = @s FOR UPDATE", conn, tx);
                bSel.Parameters.AddWithValue("@bid", batchId.Value);
                bSel.Parameters.AddWithValue("@s", storeId);
                await using var r = await bSel.ExecuteReaderAsync();
                if (!await r.ReadAsync()) throw new InvalidOperationException("الدفعة غير موجودة.");
                targetItemId = r.GetInt32(0);
                whId = r.IsDBNull(1) ? whId : r.GetInt32(1);
                double avail = r.GetDouble(2);
                unitCost = r.GetDouble(3);
                if (qty > avail + 1e-6) throw new InvalidOperationException($"الكمية المطلوبة أكبر من المتبقي بالدفعة ({avail}).");
                await r.CloseAsync();

                await using var bUpd = new NpgsqlCommand("UPDATE item_batches SET quantity = GREATEST(0, quantity - @q) WHERE id = @bid", conn, tx);
                bUpd.Parameters.AddWithValue("@q", qty);
                bUpd.Parameters.AddWithValue("@bid", batchId.Value);
                await bUpd.ExecuteNonQueryAsync();
            }

            if (targetItemId <= 0) throw new InvalidOperationException("حدد الصنف المراد إتلافه.");

            string itemName = "";
            await using (var iSel = new NpgsqlCommand("SELECT name, purchase_price, quantity FROM items WHERE id = @id AND store_id = @s FOR UPDATE", conn, tx))
            {
                iSel.Parameters.AddWithValue("@id", targetItemId);
                iSel.Parameters.AddWithValue("@s", storeId);
                await using var r = await iSel.ExecuteReaderAsync();
                if (!await r.ReadAsync()) throw new InvalidOperationException("الصنف غير موجود.");
                itemName = r.GetString(0);
                if (unitCost <= 0) unitCost = r.GetDouble(1);
                double stock = r.GetDouble(2);
                if (qty > stock + 1e-6) throw new InvalidOperationException($"كمية الإتلاف أكبر من رصيد الصنف ({stock}).");
            }

            await using (var updIt = new NpgsqlCommand("UPDATE items SET quantity = GREATEST(0, quantity - @q) WHERE id = @id AND store_id = @s", conn, tx))
            {
                updIt.Parameters.AddWithValue("@q", qty);
                updIt.Parameters.AddWithValue("@id", targetItemId);
                updIt.Parameters.AddWithValue("@s", storeId);
                await updIt.ExecuteNonQueryAsync();
            }

            if (whId is > 0)
                await AccountingHelper.SyncWarehouseStockAsync(conn, tx, storeId, whId.Value, targetItemId, -qty);
            await AccountingHelper.RefreshItemEarliestExpiryAsync(conn, tx, storeId, targetItemId);

            double totalLoss = Math.Round(qty * unitCost, 2);
            await using (var insLog = new NpgsqlCommand(@"
                INSERT INTO spoilage_logs (store_id, item_id, item_name, batch_id, warehouse_id, quantity, unit_cost, total_loss, reason, notes, username)
                VALUES (@s, @iid, @in, @bid, @wh, @q, @uc, @tl, @rs, @n, @u)", conn, tx))
            {
                insLog.Parameters.AddWithValue("@s", storeId);
                insLog.Parameters.AddWithValue("@iid", targetItemId);
                insLog.Parameters.AddWithValue("@in", itemName);
                insLog.Parameters.AddWithValue("@bid", (object?)batchId ?? DBNull.Value);
                insLog.Parameters.AddWithValue("@wh", (object?)whId ?? DBNull.Value);
                insLog.Parameters.AddWithValue("@q", qty);
                insLog.Parameters.AddWithValue("@uc", Math.Round(unitCost, 2));
                insLog.Parameters.AddWithValue("@tl", totalLoss);
                insLog.Parameters.AddWithValue("@rs", string.IsNullOrWhiteSpace(reason) ? "منتهي الصلاحية" : reason.Trim());
                insLog.Parameters.AddWithValue("@n", (notes ?? "").Trim());
                insLog.Parameters.AddWithValue("@u", _session.CurrentUser?.Username ?? "user");
                await insLog.ExecuteNonQueryAsync();
            }

            if (totalLoss > 0.005)
            {
                await AccountingHelper.RecordJournalEntryAsync(conn, tx, storeId, nowStr,
                    $"إتلاف مخزون: {itemName} ({qty})",
                    new()
                    {
                        new() { Code = "5202", Debit = totalLoss, Memo = $"{reason} - {itemName}" },
                        new() { Code = "1201", Credit = totalLoss, Memo = $"خصم التالف من المخزون" },
                    }, "spoilage", targetItemId.ToString(), _session.CurrentUser?.Username ?? "user");
            }
        });
        await _session.LogActivityAsync("ترحيل تالف", $"صنف #{itemId} - كمية {qty}");
    }

    public async Task<List<StagnantItemDto>> GetStagnantItemsAsync(int daysThreshold = 30)
    {
        var list = new List<StagnantItemDto>();
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(@"
            SELECT i.id, i.name, i.quantity, i.purchase_price, i.current_price,
                   COALESCE((SELECT MAX(LEFT(inv.date::text, 10)) FROM invoices inv WHERE inv.store_id = @s AND inv.item_id = i.id), '') AS last_sold
            FROM items i WHERE i.store_id = @s AND i.quantity > 0 ORDER BY i.name ASC", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            string lastSold = DbConnectionManager.GetString(r, "last_sold");
            int days = 999;
            if (!string.IsNullOrWhiteSpace(lastSold) &&
                DateTime.TryParseExact(lastSold, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                days = Math.Max(0, (DateTime.Today - d.Date).Days);

            if (days >= daysThreshold)
            {
                double qty = DbConnectionManager.GetDouble(r, "quantity");
                double pp = DbConnectionManager.GetDouble(r, "purchase_price");
                list.Add(new StagnantItemDto(
                    DbConnectionManager.GetInt(r, "id"),
                    DbConnectionManager.GetString(r, "name"),
                    qty, Math.Round(pp, 2), Math.Round(DbConnectionManager.GetDouble(r, "current_price"), 2),
                    Math.Round(qty * pp, 2), string.IsNullOrEmpty(lastSold) ? "لم يُبع مطلقاً" : lastSold, days));
            }
        }
        return list.OrderByDescending(x => x.DaysStagnant).ToList();
    }

    public async Task ApplyClearanceDiscountAsync(int itemId, double discountPercent)
    {
        if (discountPercent <= 0 || discountPercent >= 95)
            throw new InvalidOperationException("أدخل نسبة خصم بين 1% و 94%.");
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(@"
            UPDATE items SET current_price = ROUND((current_price * (1.0 - (@pct / 100.0)))::numeric, 2)::real
            WHERE id = @id AND store_id = @s", conn);
        cmd.Parameters.AddWithValue("@pct", discountPercent);
        cmd.Parameters.AddWithValue("@id", itemId);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<(List<ItemRecord> Critical, List<ItemRecord> Expiring, List<PurchaseOrderDto> Orders, List<(int Id, string Name, double Qty)> Excluded)> GetShortagesDashboardAsync()
    {
        var critical = new List<ItemRecord>();
        var expiring = new List<ItemRecord>();
        var orders = new List<PurchaseOrderDto>();
        var excluded = new List<(int Id, string Name, double Qty)>();
        await using var conn = await _session.Db.OpenConnectionAsync();
        int storeId = _session.ActiveStoreId;

        await using (var cCmd = new NpgsqlCommand(@"
            SELECT id, store_id, name, purchase_price, min_selling_price, max_selling_price, avg_selling_price,
                   current_price, quantity, COALESCE(expiry_date::text, '') AS expiry_date, COALESCE(serial_number, '') AS serial_number,
                   COALESCE(unit_name, 'حبة') AS unit_name, COALESCE(sub_unit_name, '') AS sub_unit_name,
                   COALESCE(sub_units_per_unit, 1) AS sub_units_per_unit, COALESCE(model, '') AS model,
                   COALESCE(warranty_months, 0) AS warranty_months, COALESCE(size, '') AS size,
                   COALESCE(color, '') AS color, COALESCE(part_number, '') AS part_number, COALESCE(wholesale_price, 0) AS wholesale_price
            FROM items WHERE store_id = @s AND quantity <= 4 AND COALESCE(exclude_from_shortages, FALSE) = FALSE
            ORDER BY quantity ASC, name ASC", conn))
        {
            cCmd.Parameters.AddWithValue("@s", storeId);
            await using var r = await cCmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) critical.Add(PosSalesService.ReadItemRecord(r));
        }

        await using (var eCmd = new NpgsqlCommand(@"
            SELECT id, store_id, name, purchase_price, min_selling_price, max_selling_price, avg_selling_price,
                   current_price, quantity, COALESCE(expiry_date::text, '') AS expiry_date, COALESCE(serial_number, '') AS serial_number,
                   COALESCE(unit_name, 'حبة') AS unit_name, COALESCE(sub_unit_name, '') AS sub_unit_name,
                   COALESCE(sub_units_per_unit, 1) AS sub_units_per_unit, COALESCE(model, '') AS model,
                   COALESCE(warranty_months, 0) AS warranty_months, COALESCE(size, '') AS size,
                   COALESCE(color, '') AS color, COALESCE(part_number, '') AS part_number, COALESCE(wholesale_price, 0) AS wholesale_price
            FROM items WHERE store_id = @s AND expiry_date IS NOT NULL AND quantity > 0 AND expiry_date <= CURRENT_DATE + INTERVAL '30 days'
            ORDER BY expiry_date ASC", conn))
        {
            eCmd.Parameters.AddWithValue("@s", storeId);
            await using var r = await eCmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) expiring.Add(PosSalesService.ReadItemRecord(r));
        }

        await using (var oCmd = new NpgsqlCommand(
            "SELECT id, item_name, required_quantity, COALESCE(priority, 'متوسط') AS pr, COALESCE(status, 'مطلوب') AS st, COALESCE(date_requested, '') AS dr, COALESCE(notes, '') AS notes FROM purchase_orders WHERE store_id = @s ORDER BY id DESC", conn))
        {
            oCmd.Parameters.AddWithValue("@s", storeId);
            await using var r = await oCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                orders.Add(new PurchaseOrderDto(
                    DbConnectionManager.GetInt(r, "id"),
                    DbConnectionManager.GetString(r, "item_name"),
                    DbConnectionManager.GetInt(r, "required_quantity", 1),
                    DbConnectionManager.GetString(r, "pr"),
                    DbConnectionManager.GetString(r, "st"),
                    DbConnectionManager.GetString(r, "dr"),
                    DbConnectionManager.GetString(r, "notes")));
            }
        }

        await using (var exCmd = new NpgsqlCommand(
            "SELECT id, name, quantity FROM items WHERE store_id = @s AND COALESCE(exclude_from_shortages, FALSE) = TRUE ORDER BY name ASC", conn))
        {
            exCmd.Parameters.AddWithValue("@s", storeId);
            await using var r = await exCmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) excluded.Add((r.GetInt32(0), r.GetString(1), r.GetDouble(2)));
        }

        return (critical, expiring, orders, excluded);
    }

    public async Task AddPurchaseOrderAsync(string itemName, int qty, string priority, string notes)
    {
        if (string.IsNullOrWhiteSpace(itemName) || qty < 1) throw new InvalidOperationException("أدخل اسم الصنف وكمية صحيحة.");
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO purchase_orders (store_id, item_name, required_quantity, priority, status, date_requested, notes)
            VALUES (@s, @n, @q, @p, 'مطلوب', @d, @nt)", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        cmd.Parameters.AddWithValue("@n", itemName.Trim());
        cmd.Parameters.AddWithValue("@q", qty);
        cmd.Parameters.AddWithValue("@p", string.IsNullOrWhiteSpace(priority) ? "متوسط" : priority);
        cmd.Parameters.AddWithValue("@d", DateTime.Now.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("@nt", (notes ?? "").Trim());
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task SetPurchaseOrderPurchasedAsync(int orderId)
    {
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("UPDATE purchase_orders SET status = 'تم الشراء' WHERE id = @id AND store_id = @s", conn);
        cmd.Parameters.AddWithValue("@id", orderId);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task DeletePurchaseOrderAsync(int orderId)
    {
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("DELETE FROM purchase_orders WHERE id = @id AND store_id = @s", conn);
        cmd.Parameters.AddWithValue("@id", orderId);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task SetItemsExcludedFromShortagesAsync(IEnumerable<int> itemIds, bool excluded)
    {
        var ids = itemIds.Distinct().ToArray();
        if (ids.Length == 0) return;
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("UPDATE items SET exclude_from_shortages = @ex WHERE store_id = @s AND id = ANY(@ids)", conn);
        cmd.Parameters.AddWithValue("@ex", excluded);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        cmd.Parameters.AddWithValue("@ids", ids);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<(List<WarehouseRecord> Warehouses, List<StockTransferDto> Transfers, List<StockAuditDto> Audits)> GetWarehousesDashboardAsync()
    {
        var whs = new List<WarehouseRecord>();
        var transfers = new List<StockTransferDto>();
        var audits = new List<StockAuditDto>();
        await using var conn = await _session.Db.OpenConnectionAsync();
        int storeId = _session.ActiveStoreId;

        await using (var cmd = new NpgsqlCommand(@"
            SELECT w.id, w.store_id, w.name, COALESCE(w.location, '') AS loc, w.is_main,
                   COUNT(DISTINCT CASE WHEN ws.quantity > 0 THEN ws.item_id END) AS i_cnt,
                   COALESCE(SUM(ws.quantity), 0) AS t_units,
                   COALESCE(SUM(ws.quantity * COALESCE(i.purchase_price, 0)), 0) AS s_val
            FROM warehouses w
            LEFT JOIN warehouse_stock ws ON ws.warehouse_id = w.id AND ws.store_id = w.store_id
            LEFT JOIN items i ON i.id = ws.item_id
            WHERE w.store_id = @s
            GROUP BY w.id, w.store_id, w.name, w.location, w.is_main
            ORDER BY w.is_main DESC, w.id ASC", conn))
        {
            cmd.Parameters.AddWithValue("@s", storeId);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                whs.Add(new WarehouseRecord
                {
                    Id = DbConnectionManager.GetInt(r, "id"),
                    StoreId = storeId,
                    Name = DbConnectionManager.GetString(r, "name"),
                    Location = DbConnectionManager.GetString(r, "loc"),
                    IsMain = DbConnectionManager.GetBool(r, "is_main"),
                    ItemsCount = DbConnectionManager.GetInt(r, "i_cnt"),
                    TotalUnits = Math.Round(DbConnectionManager.GetDouble(r, "t_units"), 2),
                    StockValue = Math.Round(DbConnectionManager.GetDouble(r, "s_val"), 2),
                });
            }
        }

        await using (var tCmd = new NpgsqlCommand(@"
            SELECT t.id, COALESCE(fw.name, '') AS fn, COALESCE(tw.name, '') AS tn, t.item_name, t.quantity,
                   COALESCE(t.notes, '') AS notes, COALESCE(t.username, '') AS username, COALESCE(t.created_at::text, '') AS ca
            FROM stock_transfers t
            LEFT JOIN warehouses fw ON fw.id = t.from_warehouse_id
            LEFT JOIN warehouses tw ON tw.id = t.to_warehouse_id
            WHERE t.store_id = @s ORDER BY t.id DESC LIMIT 100", conn))
        {
            tCmd.Parameters.AddWithValue("@s", storeId);
            await using var r = await tCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                transfers.Add(new StockTransferDto(
                    DbConnectionManager.GetInt(r, "id"),
                    DbConnectionManager.GetString(r, "fn"),
                    DbConnectionManager.GetString(r, "tn"),
                    DbConnectionManager.GetString(r, "item_name"),
                    DbConnectionManager.GetDouble(r, "quantity"),
                    DbConnectionManager.GetString(r, "notes"),
                    DbConnectionManager.GetString(r, "username"),
                    DbConnectionManager.GetString(r, "ca")));
            }
        }

        await using (var aCmd = new NpgsqlCommand(@"
            SELECT a.id, COALESCE(w.name, 'المخزن الرئيسي') AS wn, a.item_name, a.system_quantity, a.actual_quantity, a.variance,
                   COALESCE(a.notes, '') AS notes, COALESCE(a.username, '') AS username, COALESCE(a.created_at::text, '') AS ca
            FROM stock_audits a LEFT JOIN warehouses w ON w.id = a.warehouse_id
            WHERE a.store_id = @s ORDER BY a.id DESC LIMIT 100", conn))
        {
            aCmd.Parameters.AddWithValue("@s", storeId);
            await using var r = await aCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                audits.Add(new StockAuditDto(
                    DbConnectionManager.GetInt(r, "id"),
                    DbConnectionManager.GetString(r, "wn"),
                    DbConnectionManager.GetString(r, "item_name"),
                    DbConnectionManager.GetDouble(r, "system_quantity"),
                    DbConnectionManager.GetDouble(r, "actual_quantity"),
                    DbConnectionManager.GetDouble(r, "variance"),
                    DbConnectionManager.GetString(r, "notes"),
                    DbConnectionManager.GetString(r, "username"),
                    DbConnectionManager.GetString(r, "ca")));
            }
        }

        return (whs, transfers, audits);
    }

    public async Task CreateWarehouseAsync(string name, string location)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("أدخل اسم المخزن الجديد.");
        await _session.EnforceQuotaAsync("warehouses");
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("INSERT INTO warehouses (store_id, name, location, is_main) VALUES (@s, @n, @l, FALSE)", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        cmd.Parameters.AddWithValue("@n", name.Trim());
        cmd.Parameters.AddWithValue("@l", (location ?? "").Trim());
        await cmd.ExecuteNonQueryAsync();
        await _session.RefreshStoreMetaAsync();
    }

    public async Task TransferStockAsync(int fromWhId, int toWhId, int itemId, double qty, string notes)
    {
        if (fromWhId == toWhId) throw new InvalidOperationException("اختر مخزنين مختلفين للتحويل.");
        if (qty <= 0) throw new InvalidOperationException("كمية التحويل يجب أن تكون أكبر من صفر.");

        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            int storeId = _session.ActiveStoreId;
            string itemName = "";
            await using (var sel = new NpgsqlCommand("SELECT name FROM items WHERE id = @id AND store_id = @s", conn, tx))
            {
                sel.Parameters.AddWithValue("@id", itemId);
                sel.Parameters.AddWithValue("@s", storeId);
                itemName = await sel.ExecuteScalarAsync() as string ?? throw new InvalidOperationException("الصنف غير موجود.");
            }

            await using (var wsCmd = new NpgsqlCommand("SELECT COALESCE(quantity, 0) FROM warehouse_stock WHERE store_id = @s AND warehouse_id = @wh AND item_id = @id", conn, tx))
            {
                wsCmd.Parameters.AddWithValue("@s", storeId);
                wsCmd.Parameters.AddWithValue("@wh", fromWhId);
                wsCmd.Parameters.AddWithValue("@id", itemId);
                var obj = await wsCmd.ExecuteScalarAsync();
                double avail = obj is null || obj == DBNull.Value ? 0 : Convert.ToDouble(obj);
                if (avail < qty - 1e-6)
                    throw new InvalidOperationException($"رصيد الصنف في المخزن المرسل ({avail}) أقل من الكمية المطلوبة.");
            }

            await AccountingHelper.SyncWarehouseStockAsync(conn, tx, storeId, fromWhId, itemId, -qty);
            await AccountingHelper.SyncWarehouseStockAsync(conn, tx, storeId, toWhId, itemId, qty);

            await using var ins = new NpgsqlCommand(@"
                INSERT INTO stock_transfers (store_id, from_warehouse_id, to_warehouse_id, item_id, item_name, quantity, notes, username)
                VALUES (@s, @f, @t, @iid, @in, @q, @n, @u)", conn, tx);
            ins.Parameters.AddWithValue("@s", storeId);
            ins.Parameters.AddWithValue("@f", fromWhId);
            ins.Parameters.AddWithValue("@t", toWhId);
            ins.Parameters.AddWithValue("@iid", itemId);
            ins.Parameters.AddWithValue("@in", itemName);
            ins.Parameters.AddWithValue("@q", qty);
            ins.Parameters.AddWithValue("@n", (notes ?? "").Trim());
            ins.Parameters.AddWithValue("@u", _session.CurrentUser?.Username ?? "user");
            await ins.ExecuteNonQueryAsync();
        });
        await _session.LogActivityAsync("تحويل مخزني", $"صنف #{itemId} كمية {qty}");
    }

    public async Task AuditWarehouseStockAsync(int warehouseId, int itemId, double actualQty, string notes)
    {
        if (actualQty < 0) throw new InvalidOperationException("الكمية الفعلية لا يمكن أن تكون سالبة.");
        string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            int storeId = _session.ActiveStoreId;
            string itemName = "";
            double purchasePrice = 0, sysQty = 0;

            await using (var iSel = new NpgsqlCommand("SELECT name, purchase_price, quantity FROM items WHERE id = @id AND store_id = @s FOR UPDATE", conn, tx))
            {
                iSel.Parameters.AddWithValue("@id", itemId);
                iSel.Parameters.AddWithValue("@s", storeId);
                await using var r = await iSel.ExecuteReaderAsync();
                if (!await r.ReadAsync()) throw new InvalidOperationException("الصنف غير موجود.");
                itemName = r.GetString(0);
                purchasePrice = r.GetDouble(1);
                sysQty = r.GetDouble(2);
            }

            await using (var wsCmd = new NpgsqlCommand("SELECT quantity FROM warehouse_stock WHERE store_id = @s AND warehouse_id = @w AND item_id = @id", conn, tx))
            {
                wsCmd.Parameters.AddWithValue("@s", storeId);
                wsCmd.Parameters.AddWithValue("@w", warehouseId);
                wsCmd.Parameters.AddWithValue("@id", itemId);
                var o = await wsCmd.ExecuteScalarAsync();
                if (o is not null && o != DBNull.Value) sysQty = Convert.ToDouble(o);
            }

            double variance = Math.Round(actualQty - sysQty, 4);
            await AccountingHelper.SyncWarehouseStockAsync(conn, tx, storeId, warehouseId, itemId, variance);
            await using (var updIt = new NpgsqlCommand("UPDATE items SET quantity = GREATEST(0, quantity + @v) WHERE id = @id AND store_id = @s", conn, tx))
            {
                updIt.Parameters.AddWithValue("@v", variance);
                updIt.Parameters.AddWithValue("@id", itemId);
                updIt.Parameters.AddWithValue("@s", storeId);
                await updIt.ExecuteNonQueryAsync();
            }

            await using (var ins = new NpgsqlCommand(@"
                INSERT INTO stock_audits (store_id, warehouse_id, item_id, item_name, system_quantity, actual_quantity, variance, notes, username)
                VALUES (@s, @w, @iid, @in, @sq, @aq, @v, @n, @u)", conn, tx))
            {
                ins.Parameters.AddWithValue("@s", storeId);
                ins.Parameters.AddWithValue("@w", warehouseId);
                ins.Parameters.AddWithValue("@iid", itemId);
                ins.Parameters.AddWithValue("@in", itemName);
                ins.Parameters.AddWithValue("@sq", sysQty);
                ins.Parameters.AddWithValue("@aq", actualQty);
                ins.Parameters.AddWithValue("@v", variance);
                ins.Parameters.AddWithValue("@n", (notes ?? "").Trim());
                ins.Parameters.AddWithValue("@u", _session.CurrentUser?.Username ?? "user");
                await ins.ExecuteNonQueryAsync();
            }

            double valDiff = Math.Round(Math.Abs(variance) * purchasePrice, 2);
            if (valDiff > 0.005)
            {
                var jLines = variance < 0
                    ? new List<JournalLineInput>
                    {
                        new() { Code = "5202", Debit = valDiff, Memo = $"عجز جرد: {itemName}" },
                        new() { Code = "1201", Credit = valDiff, Memo = "تسوية جرد مخزني" },
                    }
                    : new List<JournalLineInput>
                    {
                        new() { Code = "1201", Debit = valDiff, Memo = $"فائض جرد: {itemName}" },
                        new() { Code = "4002", Credit = valDiff, Memo = "تسوية فائض جرد مخزني" },
                    };
                await AccountingHelper.RecordJournalEntryAsync(conn, tx, storeId, nowStr, $"تسوية جرد الصنف: {itemName}", jLines, "stock_audit", itemId.ToString(), _session.CurrentUser?.Username ?? "user");
            }
        });
    }

    public async Task<List<SupplierDto>> GetSuppliersAsync()
    {
        var list = new List<SupplierDto>();
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(@"
            SELECT id, name, COALESCE(phone, '') AS phone, COALESCE(address, '') AS address,
                   COALESCE(total_debt, 0) AS td, COALESCE(notes, '') AS notes, COALESCE(updated_at::text, '') AS ua
            FROM suppliers WHERE store_id = @s ORDER BY name ASC", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new SupplierDto(
                DbConnectionManager.GetInt(r, "id"),
                DbConnectionManager.GetString(r, "name"),
                DbConnectionManager.GetString(r, "phone"),
                DbConnectionManager.GetString(r, "address"),
                Math.Round(DbConnectionManager.GetDouble(r, "td"), 2),
                DbConnectionManager.GetString(r, "notes"),
                DbConnectionManager.GetString(r, "ua")));
        }
        return list;
    }

    public async Task AddSupplierAsync(string name, string phone, string address, double openingDebt, string notes)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("أدخل اسم المورد.");
        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            int sid;
            await using (var cmd = new NpgsqlCommand(@"
                INSERT INTO suppliers (store_id, name, phone, address, total_debt, notes)
                VALUES (@s, @n, @ph, @ad, @td, @nt) RETURNING id", conn, tx))
            {
                cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
                cmd.Parameters.AddWithValue("@n", name.Trim());
                cmd.Parameters.AddWithValue("@ph", (phone ?? "").Trim());
                cmd.Parameters.AddWithValue("@ad", (address ?? "").Trim());
                cmd.Parameters.AddWithValue("@td", Math.Max(0, Math.Round(openingDebt, 2)));
                cmd.Parameters.AddWithValue("@nt", (notes ?? "").Trim());
                sid = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            }

            if (openingDebt > 0.005)
            {
                await AccountingHelper.RecordJournalEntryAsync(conn, tx, _session.ActiveStoreId, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    $"رصيد افتتاحي للمورد: {name.Trim()}",
                    new()
                    {
                        new() { Code = "3001", Debit = Math.Round(openingDebt, 2), Memo = "رصيد افتتاحي مورد" },
                        new() { Code = "2001", Credit = Math.Round(openingDebt, 2), Memo = name.Trim() },
                    }, "supplier_opening", sid.ToString(), _session.CurrentUser?.Username ?? "user");
            }
        });
    }

    public async Task RecordSupplierPaymentAsync(int supplierId, double amount, string paymentMethod, string walletName, string notes)
    {
        if (amount <= 0) throw new InvalidOperationException("مبلغ السداد يجب أن يكون أكبر من صفر.");
        string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        bool isWallet = paymentMethod == "wallet";

        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            int storeId = _session.ActiveStoreId;
            string sName = "";
            await using (var sel = new NpgsqlCommand("SELECT name FROM suppliers WHERE id = @id AND store_id = @s FOR UPDATE", conn, tx))
            {
                sel.Parameters.AddWithValue("@id", supplierId);
                sel.Parameters.AddWithValue("@s", storeId);
                sName = await sel.ExecuteScalarAsync() as string ?? throw new InvalidOperationException("المورد غير موجود.");
            }

            await using (var upd = new NpgsqlCommand("UPDATE suppliers SET total_debt = GREATEST(0, COALESCE(total_debt, 0) - @a), updated_at = CURRENT_TIMESTAMP WHERE id = @id AND store_id = @s", conn, tx))
            {
                upd.Parameters.AddWithValue("@a", amount);
                upd.Parameters.AddWithValue("@id", supplierId);
                upd.Parameters.AddWithValue("@s", storeId);
                await upd.ExecuteNonQueryAsync();
            }

            await using (var insPay = new NpgsqlCommand("INSERT INTO supplier_payments (store_id, supplier_id, payment_date, amount, notes, username) VALUES (@s, @sid, @pd, @a, @n, @u)", conn, tx))
            {
                insPay.Parameters.AddWithValue("@s", storeId);
                insPay.Parameters.AddWithValue("@sid", supplierId);
                insPay.Parameters.AddWithValue("@pd", nowStr);
                insPay.Parameters.AddWithValue("@a", amount);
                insPay.Parameters.AddWithValue("@n", (notes ?? "").Trim());
                insPay.Parameters.AddWithValue("@u", _session.CurrentUser?.Username ?? "user");
                await insPay.ExecuteNonQueryAsync();
            }

            await using (var cf = new NpgsqlCommand(@"
                INSERT INTO cash_flow (store_id, date, type, category, amount, notes, payment_method, wallet_name)
                VALUES (@s, @d, 'OUT', 'سداد ديون موردين', @amt, @n, @pm, @wn)", conn, tx))
            {
                cf.Parameters.AddWithValue("@s", storeId);
                cf.Parameters.AddWithValue("@d", nowStr);
                cf.Parameters.AddWithValue("@amt", amount);
                cf.Parameters.AddWithValue("@n", $"سداد دفعة للمورد {sName}: {notes}");
                cf.Parameters.AddWithValue("@pm", isWallet ? "wallet" : "cash");
                cf.Parameters.AddWithValue("@wn", isWallet ? walletName : "");
                await cf.ExecuteNonQueryAsync();
            }

            await AccountingHelper.RecordJournalEntryAsync(conn, tx, storeId, nowStr,
                $"سداد دفعة للمورد: {sName}",
                new()
                {
                    new() { Code = "2001", Debit = Math.Round(amount, 2), Memo = $"سداد {sName}" },
                    new() { Code = isWallet ? "1002" : "1001", Credit = Math.Round(amount, 2), Memo = notes ?? sName },
                }, "supplier_payment", supplierId.ToString(), _session.CurrentUser?.Username ?? "user");
        });
    }

    public async Task<SupplierStatementDto?> GetSupplierStatementAsync(int supplierId)
    {
        var sup = (await GetSuppliersAsync()).FirstOrDefault(s => s.Id == supplierId);
        if (sup is null) return null;

        var rows = new List<(string Date, string Kind, string Reference, double Debit, double Credit, string Notes)>();
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using (var pCmd = new NpgsqlCommand(@"
            SELECT COALESCE(created_at::text, '') AS dt, COALESCE(invoice_number, '') AS inv, total_amount, paid_amount, COALESCE(notes, '') AS notes
            FROM purchase_invoices WHERE store_id = @s AND supplier_id = @sid ORDER BY id ASC", conn))
        {
            pCmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
            pCmd.Parameters.AddWithValue("@sid", supplierId);
            await using var r = await pCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                rows.Add((
                    DbConnectionManager.GetString(r, "dt"),
                    "فاتورة مشتريات",
                    DbConnectionManager.GetString(r, "inv"),
                    Math.Round(DbConnectionManager.GetDouble(r, "paid_amount"), 2),
                    Math.Round(DbConnectionManager.GetDouble(r, "total_amount"), 2),
                    DbConnectionManager.GetString(r, "notes")));
            }
        }

        await using (var payCmd = new NpgsqlCommand(@"
            SELECT COALESCE(NULLIF(payment_date, ''), created_at::text, '') AS dt, amount, COALESCE(notes, '') AS notes
            FROM supplier_payments WHERE store_id = @s AND supplier_id = @sid ORDER BY id ASC", conn))
        {
            payCmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
            payCmd.Parameters.AddWithValue("@sid", supplierId);
            await using var r = await payCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                rows.Add((
                    DbConnectionManager.GetString(r, "dt"),
                    "دفعة سداد",
                    "-",
                    Math.Round(DbConnectionManager.GetDouble(r, "amount"), 2),
                    0,
                    DbConnectionManager.GetString(r, "notes")));
            }
        }

        return new SupplierStatementDto(sup, rows.OrderBy(x => x.Date).ToList());
    }
}
