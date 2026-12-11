using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AlraedSoft.Desktop.Data;
using AlraedSoft.Desktop.Models;
using Npgsql;

namespace AlraedSoft.Desktop.Services;

public sealed record SyncExecutionReport(int Synced, int Skipped, int Failed, List<string> Errors);

/// <summary>
/// Bidirectional SQLite &lt;-&gt; Neon PostgreSQL Offline Snapshot &amp; Idempotent Sync Engine.
/// Mirrors app.py /api/offline_snapshot and /api/sync with synced_transactions deduplication.
/// </summary>
public sealed class OfflineSyncService
{
    private readonly SessionContext _session;
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public OfflineSyncService(SessionContext session)
    {
        _session = session;
    }

    public async Task<bool> DownloadSnapshotAsync()
    {
        if (_session.CurrentUser is null || !_session.Db.IsConfigured)
            return false;

        int storeId = _session.ActiveStoreId;
        try
        {
            var settings = await _session.ReadStoreSettingsAsync(storeId);
            var warehouses = await _session.ReadStoreWarehousesAsync(storeId);
            var items = new List<ItemRecord>();
            var customers = new List<CustomerRecord>();

            await using var conn = await _session.Db.OpenConnectionAsync();
            await using (var itemCmd = new NpgsqlCommand(@"
                SELECT id, name, purchase_price, min_selling_price, max_selling_price, avg_selling_price,
                       current_price, quantity, COALESCE(serial_number, '') AS serial_number,
                       COALESCE(expiry_date::text, '') AS expiry_date,
                       COALESCE(unit_name, 'حبة') AS unit_name,
                       COALESCE(sub_unit_name, '') AS sub_unit_name,
                       COALESCE(sub_units_per_unit, 1) AS sub_units_per_unit,
                       COALESCE(model, '') AS model,
                       COALESCE(warranty_months, 0) AS warranty_months,
                       COALESCE(size, '') AS size,
                       COALESCE(color, '') AS color,
                       COALESCE(part_number, '') AS part_number,
                       COALESCE(wholesale_price, 0) AS wholesale_price
                FROM items WHERE store_id = @s ORDER BY name ASC LIMIT 5000", conn))
            {
                itemCmd.Parameters.AddWithValue("@s", storeId);
                await using var r = await itemCmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    items.Add(new ItemRecord
                    {
                        Id = DbConnectionManager.GetInt(r, "id"),
                        StoreId = storeId,
                        Name = DbConnectionManager.GetString(r, "name"),
                        PurchasePrice = DbConnectionManager.GetDouble(r, "purchase_price"),
                        MinSellingPrice = DbConnectionManager.GetDouble(r, "min_selling_price"),
                        MaxSellingPrice = DbConnectionManager.GetDouble(r, "max_selling_price"),
                        AvgSellingPrice = DbConnectionManager.GetDouble(r, "avg_selling_price"),
                        CurrentPrice = DbConnectionManager.GetDouble(r, "current_price"),
                        Quantity = DbConnectionManager.GetDouble(r, "quantity"),
                        SerialNumber = DbConnectionManager.GetString(r, "serial_number"),
                        ExpiryDate = DbConnectionManager.GetString(r, "expiry_date"),
                        UnitName = DbConnectionManager.GetString(r, "unit_name", "حبة"),
                        SubUnitName = DbConnectionManager.GetString(r, "sub_unit_name"),
                        SubUnitsPerUnit = DbConnectionManager.GetInt(r, "sub_units_per_unit", 1),
                        Model = DbConnectionManager.GetString(r, "model"),
                        WarrantyMonths = DbConnectionManager.GetInt(r, "warranty_months"),
                        Size = DbConnectionManager.GetString(r, "size"),
                        Color = DbConnectionManager.GetString(r, "color"),
                        PartNumber = DbConnectionManager.GetString(r, "part_number"),
                        WholesalePrice = DbConnectionManager.GetDouble(r, "wholesale_price"),
                    });
                }
            }

            await using (var custCmd = new NpgsqlCommand(@"
                SELECT id, name, COALESCE(phone, '') AS phone, COALESCE(total_debt, 0) AS total_debt,
                       COALESCE(loyalty_points, 0) AS loyalty_points, COALESCE(file_number, '') AS file_number
                FROM customers WHERE store_id = @s ORDER BY name ASC LIMIT 5000", conn))
            {
                custCmd.Parameters.AddWithValue("@s", storeId);
                await using var r = await custCmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    customers.Add(new CustomerRecord
                    {
                        Id = DbConnectionManager.GetInt(r, "id"),
                        StoreId = storeId,
                        Name = DbConnectionManager.GetString(r, "name"),
                        Phone = DbConnectionManager.GetString(r, "phone"),
                        TotalDebt = DbConnectionManager.GetDouble(r, "total_debt"),
                        LoyaltyPoints = DbConnectionManager.GetDouble(r, "loyalty_points"),
                        FileNumber = DbConnectionManager.GetString(r, "file_number"),
                    });
                }
            }

            await _session.Offline.SaveSnapshotAsync(storeId, settings, warehouses, items, customers);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<SyncExecutionReport> SyncPendingAsync()
    {
        if (_session.CurrentUser is null || !_session.Db.IsConfigured)
            return new SyncExecutionReport(0, 0, 0, new List<string>());

        int storeId = _session.ActiveStoreId;
        var pending = await _session.Offline.GetPendingOperationsAsync(storeId);
        if (pending.Count == 0)
            return new SyncExecutionReport(0, 0, 0, new List<string>());

        int synced = 0, skipped = 0, failed = 0;
        var syncedOrSkippedIds = new List<string>();
        var errors = new List<string>();

        foreach (var op in pending)
        {
            try
            {
                bool alreadyProcessed = await _session.Db.RunTransactionAsync(async (conn, tx) =>
                {
                    await using (var dupCmd = new NpgsqlCommand(
                        "SELECT id FROM synced_transactions WHERE store_id = @s AND client_tx_id = @tid", conn, tx))
                    {
                        dupCmd.Parameters.AddWithValue("@s", storeId);
                        dupCmd.Parameters.AddWithValue("@tid", op.ClientTxId);
                        if (await dupCmd.ExecuteScalarAsync() is not null)
                            return true;
                    }

                    string receiptNum = "";
                    if (op.OpType == "sale")
                    {
                        var payload = JsonSerializer.Deserialize<OfflineSalePayload>(op.PayloadJson, JsonOpts)
                            ?? throw new InvalidOperationException("بيانات الفاتورة المحلية غير صالحة.");
                        receiptNum = await ReplayOfflineSaleAsync(conn, tx, storeId, payload);
                    }
                    else if (op.OpType == "debt_payment")
                    {
                        var payload = JsonSerializer.Deserialize<OfflineDebtPaymentPayload>(op.PayloadJson, JsonOpts)
                            ?? throw new InvalidOperationException("بيانات تحصيل الدين المحلي غير صالحة.");
                        await ReplayOfflineDebtPaymentAsync(conn, tx, storeId, payload);
                    }
                    else if (op.OpType == "cash_flow")
                    {
                        var payload = JsonSerializer.Deserialize<OfflineCashFlowPayload>(op.PayloadJson, JsonOpts)
                            ?? throw new InvalidOperationException("بيانات حركة الصندوق المحلية غير صالحة.");
                        await ReplayOfflineCashFlowAsync(conn, tx, storeId, payload);
                    }
                    else
                    {
                        throw new InvalidOperationException($"نوع العملية غير مدعوم للمزامنة: {op.OpType}");
                    }

                    await using var insSync = new NpgsqlCommand(@"
                        INSERT INTO synced_transactions (store_id, client_tx_id, op_type, receipt_number)
                        VALUES (@s, @tid, @type, @rec)
                        ON CONFLICT (store_id, client_tx_id) DO NOTHING", conn, tx);
                    insSync.Parameters.AddWithValue("@s", storeId);
                    insSync.Parameters.AddWithValue("@tid", op.ClientTxId);
                    insSync.Parameters.AddWithValue("@type", op.OpType);
                    insSync.Parameters.AddWithValue("@rec", receiptNum);
                    await insSync.ExecuteNonQueryAsync();
                    return false;
                });

                syncedOrSkippedIds.Add(op.ClientTxId);
                if (alreadyProcessed) skipped++; else synced++;
            }
            catch (Exception ex)
            {
                failed++;
                errors.Add($"{op.OpType} ({op.ClientTxId}): {ex.Message}");
            }
        }

        if (syncedOrSkippedIds.Count > 0)
            await _session.Offline.DeletePendingOperationsAsync(syncedOrSkippedIds);

        await DownloadSnapshotAsync();
        await _session.RefreshStoreMetaAsync();
        await _session.GetNavAlertsAsync();

        return new SyncExecutionReport(synced, skipped, failed, errors);
    }

    private static async Task<string> ReplayOfflineSaleAsync(NpgsqlConnection conn, NpgsqlTransaction tx, int storeId, OfflineSalePayload p)
    {
        if (p.CartLines is null || p.CartLines.Count == 0)
            throw new InvalidOperationException("سلة المبيعات المحلية فارغة.");

        var storeCfg = await ReadStoreTaxLoyaltyAsync(conn, tx, storeId);
        int whId = p.WarehouseId > 0 ? p.WarehouseId : await PostgresSchemaInitializer.EnsureStoreDefaultsAsync(conn, tx, storeId);

        int? customerId = p.CustomerId;
        string customerName = p.CustomerName ?? "";
        if (customerId is null && !string.IsNullOrWhiteSpace(p.NewCustomerName))
        {
            await using var custCmd = new NpgsqlCommand(@"
                INSERT INTO customers (store_id, name, phone, total_debt, loyalty_points)
                VALUES (@s, @n, @ph, 0, 0) RETURNING id", conn, tx);
            custCmd.Parameters.AddWithValue("@s", storeId);
            custCmd.Parameters.AddWithValue("@n", p.NewCustomerName.Trim());
            custCmd.Parameters.AddWithValue("@ph", (p.NewCustomerPhone ?? "").Trim());
            customerId = Convert.ToInt32(await custCmd.ExecuteScalarAsync());
            customerName = p.NewCustomerName.Trim();
        }
        else if (customerId is not null)
        {
            await using var findCust = new NpgsqlCommand("SELECT name FROM customers WHERE id = @id AND store_id = @s", conn, tx);
            findCust.Parameters.AddWithValue("@id", customerId.Value);
            findCust.Parameters.AddWithValue("@s", storeId);
            var n = await findCust.ExecuteScalarAsync();
            if (n is string s) customerName = s;
        }

        long seq;
        await using (var seqCmd = new NpgsqlCommand("SELECT nextval('receipt_seq')", conn, tx))
        {
            seq = Convert.ToInt64(await seqCmd.ExecuteScalarAsync());
        }
        string receiptNumber = !string.IsNullOrWhiteSpace(p.ReceiptNumber)
            ? p.ReceiptNumber
            : $"INV-{DateTime.Now:yyyyMMdd}-{seq}";

        string saleDate = !string.IsNullOrWhiteSpace(p.SaleDate) ? p.SaleDate : DateTime.Now.ToString("yyyy-MM-dd HH:mm");

        double grossTotal = 0;
        double totalCogs = 0;
        var prepared = new List<(int ItemId, string Name, double Qty, double Price, double Total, string Serial)>();

        foreach (var line in p.CartLines)
        {
            await using var itemCmd = new NpgsqlCommand(
                "SELECT name, purchase_price, current_price, serial_number FROM items WHERE id = @id AND store_id = @s FOR UPDATE",
                conn, tx);
            itemCmd.Parameters.AddWithValue("@id", line.ItemId);
            itemCmd.Parameters.AddWithValue("@s", storeId);
            await using var r = await itemCmd.ExecuteReaderAsync();
            if (!await r.ReadAsync())
                throw new InvalidOperationException($"الصنف رقم {line.ItemId} غير موجود في السحابة.");
            string itemName = r.GetString(0);
            double purPrice = r.IsDBNull(1) ? 0 : r.GetDouble(1);
            double curPrice = r.IsDBNull(2) ? 0 : r.GetDouble(2);
            string itemSerial = r.IsDBNull(3) ? "" : r.GetString(3);
            await r.CloseAsync();

            double price = line.Price is > 0 ? line.Price.Value : curPrice;
            double lineTotal = Math.Round(price * line.Quantity, 2);
            grossTotal = Math.Round(grossTotal + lineTotal, 2);
            totalCogs = Math.Round(totalCogs + purPrice * line.Quantity, 2);
            prepared.Add((line.ItemId, itemName, line.Quantity, price, lineTotal, string.IsNullOrWhiteSpace(line.SerialNumber) ? itemSerial : line.SerialNumber));
        }

        double discount = Math.Min(grossTotal, Math.Max(0, Math.Round(p.Discount, 2)));
        double remDiscount = discount;
        double totalTax = 0, netGrand = 0;

        for (int idx = 0; idx < prepared.Count; idx++)
        {
            var pl = prepared[idx];
            double lineDisc = discount <= 0 ? 0
                : idx == prepared.Count - 1 ? Math.Min(pl.Total, remDiscount)
                : Math.Min(pl.Total, Math.Round(discount * (grossTotal > 0 ? pl.Total / grossTotal : 0), 2));
            remDiscount = Math.Round(remDiscount - lineDisc, 2);

            double taxable = Math.Round(pl.Total - lineDisc, 2);
            double lineTax = storeCfg.TaxEnabled && storeCfg.TaxRate > 0 ? Math.Round(taxable * (storeCfg.TaxRate / 100.0), 2) : 0;
            double lineNet = Math.Round(taxable + lineTax, 2);
            totalTax = Math.Round(totalTax + lineTax, 2);
            netGrand = Math.Round(netGrand + lineNet, 2);

            await using (var insInv = new NpgsqlCommand(@"
                INSERT INTO invoices
                    (store_id, date, item_id, quantity_sold, selling_price, total, discount, net_total, tax_amount,
                     payment_type, wallet_name, transfer_ref, customer_id, customer_name, receipt_number, serial_number,
                     warehouse_id, seller_user_id, seller_username)
                VALUES (@s, @d, @iid, @q, @sp, @tot, @disc, @net, @tax, @pt, @wn, @tr, @cid, @cn, @rec, @ser, @wh, @suid, @su)", conn, tx))
            {
                insInv.Parameters.AddWithValue("@s", storeId);
                insInv.Parameters.AddWithValue("@d", saleDate);
                insInv.Parameters.AddWithValue("@iid", pl.ItemId);
                insInv.Parameters.AddWithValue("@q", pl.Qty);
                insInv.Parameters.AddWithValue("@sp", pl.Price);
                insInv.Parameters.AddWithValue("@tot", pl.Total);
                insInv.Parameters.AddWithValue("@disc", lineDisc);
                insInv.Parameters.AddWithValue("@net", lineNet);
                insInv.Parameters.AddWithValue("@tax", lineTax);
                insInv.Parameters.AddWithValue("@pt", p.PaymentType);
                insInv.Parameters.AddWithValue("@wn", p.WalletName ?? "");
                insInv.Parameters.AddWithValue("@tr", p.TransferRef ?? "");
                insInv.Parameters.AddWithValue("@cid", (object?)customerId ?? DBNull.Value);
                insInv.Parameters.AddWithValue("@cn", customerName);
                insInv.Parameters.AddWithValue("@rec", receiptNumber);
                insInv.Parameters.AddWithValue("@ser", pl.Serial);
                insInv.Parameters.AddWithValue("@wh", whId);
                insInv.Parameters.AddWithValue("@suid", (object?)p.SellerUserId ?? DBNull.Value);
                insInv.Parameters.AddWithValue("@su", p.SellerUsername ?? "offline");
                await insInv.ExecuteNonQueryAsync();
            }

            await using (var updItem = new NpgsqlCommand(
                "UPDATE items SET quantity = GREATEST(0, quantity - @q) WHERE id = @id AND store_id = @s", conn, tx))
            {
                updItem.Parameters.AddWithValue("@q", pl.Qty);
                updItem.Parameters.AddWithValue("@id", pl.ItemId);
                updItem.Parameters.AddWithValue("@s", storeId);
                await updItem.ExecuteNonQueryAsync();
            }

            await AccountingHelper.SyncWarehouseStockAsync(conn, tx, storeId, whId, pl.ItemId, -pl.Qty);
        }

        if (p.PaymentType == "credit" && customerId is not null)
        {
            await using var updDebt = new NpgsqlCommand(
                "UPDATE customers SET total_debt = COALESCE(total_debt, 0) + @amt, updated_at = CURRENT_TIMESTAMP WHERE id = @cid AND store_id = @s",
                conn, tx);
            updDebt.Parameters.AddWithValue("@amt", netGrand);
            updDebt.Parameters.AddWithValue("@cid", customerId.Value);
            updDebt.Parameters.AddWithValue("@s", storeId);
            await updDebt.ExecuteNonQueryAsync();
        }
        else if (p.PaymentType == "wallet")
        {
            await using var insCf = new NpgsqlCommand(@"
                INSERT INTO cash_flow (store_id, date, type, category, amount, invoice_number, notes, customer_id, payment_method, wallet_name, transfer_ref)
                VALUES (@s, @d, 'IN', 'مبيعات محفظة', @amt, @rec, @n, @cid, 'wallet', @wn, @tr)", conn, tx);
            insCf.Parameters.AddWithValue("@s", storeId);
            insCf.Parameters.AddWithValue("@d", saleDate);
            insCf.Parameters.AddWithValue("@amt", netGrand);
            insCf.Parameters.AddWithValue("@rec", receiptNumber);
            insCf.Parameters.AddWithValue("@n", $"مزامنة فاتورة محفظة ({p.WalletName}) - {receiptNumber}");
            insCf.Parameters.AddWithValue("@cid", (object?)customerId ?? DBNull.Value);
            insCf.Parameters.AddWithValue("@wn", p.WalletName ?? "");
            insCf.Parameters.AddWithValue("@tr", p.TransferRef ?? "");
            await insCf.ExecuteNonQueryAsync();
        }
        else
        {
            await using var insCf = new NpgsqlCommand(@"
                INSERT INTO cash_flow (store_id, date, type, category, amount, invoice_number, notes, customer_id, payment_method)
                VALUES (@s, @d, 'IN', 'مبيعات نقدية', @amt, @rec, @n, @cid, 'cash')", conn, tx);
            insCf.Parameters.AddWithValue("@s", storeId);
            insCf.Parameters.AddWithValue("@d", saleDate);
            insCf.Parameters.AddWithValue("@amt", netGrand);
            insCf.Parameters.AddWithValue("@rec", receiptNumber);
            insCf.Parameters.AddWithValue("@n", $"مزامنة فاتورة نقدية رقم {receiptNumber}");
            insCf.Parameters.AddWithValue("@cid", (object?)customerId ?? DBNull.Value);
            await insCf.ExecuteNonQueryAsync();
        }

        string debitCode = p.PaymentType == "credit" ? "1101" : p.PaymentType == "wallet" ? "1002" : "1001";
        var jLines = new List<JournalLineInput>
        {
            new() { Code = debitCode, Debit = netGrand, Memo = $"فاتورة {receiptNumber} (مزامنة)" },
            new() { Code = "4001", Credit = grossTotal, Memo = $"مبيعات {receiptNumber}" },
        };
        if (discount > 0.005)
            jLines.Add(new() { Code = "4201", Debit = discount, Memo = $"خصم {receiptNumber}" });
        if (totalTax > 0.005)
            jLines.Add(new() { Code = "2201", Credit = totalTax, Memo = $"ضريبة {receiptNumber}" });
        if (totalCogs > 0.005)
        {
            jLines.Add(new() { Code = "5001", Debit = totalCogs, Memo = "تكلفة البضاعة المباعة" });
            jLines.Add(new() { Code = "1201", Credit = totalCogs, Memo = "تخفيض المخزون" });
        }

        await AccountingHelper.RecordJournalEntryAsync(
            conn, tx, storeId, saleDate,
            $"قيد مبيعات مزامنة ({p.PaymentType}) - {receiptNumber}",
            jLines, "sale", receiptNumber, p.SellerUsername ?? "offline");

        return receiptNumber;
    }

    private static async Task ReplayOfflineDebtPaymentAsync(NpgsqlConnection conn, NpgsqlTransaction tx, int storeId, OfflineDebtPaymentPayload p)
    {
        if (p.Amount <= 0) throw new InvalidOperationException("مبلغ التسديد غير صالح.");
        string date = !string.IsNullOrWhiteSpace(p.PaymentDate) ? p.PaymentDate : DateTime.Now.ToString("yyyy-MM-dd HH:mm");

        await using (var upd = new NpgsqlCommand(@"
            UPDATE customers
            SET total_debt = GREATEST(0, COALESCE(total_debt, 0) - @amt),
                last_payment_date = @d,
                updated_at = CURRENT_TIMESTAMP
            WHERE id = @cid AND store_id = @s", conn, tx))
        {
            upd.Parameters.AddWithValue("@amt", p.Amount);
            upd.Parameters.AddWithValue("@d", date);
            upd.Parameters.AddWithValue("@cid", p.CustomerId);
            upd.Parameters.AddWithValue("@s", storeId);
            await upd.ExecuteNonQueryAsync();
        }

        string method = p.PaymentMethod == "wallet" ? "wallet" : "cash";
        await using (var cf = new NpgsqlCommand(@"
            INSERT INTO cash_flow (store_id, date, type, category, amount, notes, customer_id, payment_method, wallet_name, transfer_ref)
            VALUES (@s, @d, 'IN', 'تسديد دين', @amt, @n, @cid, @pm, @wn, @tr)", conn, tx))
        {
            cf.Parameters.AddWithValue("@s", storeId);
            cf.Parameters.AddWithValue("@d", date);
            cf.Parameters.AddWithValue("@amt", p.Amount);
            cf.Parameters.AddWithValue("@n", $"مزامنة سداد دين العميل: {p.CustomerName} - {p.Notes}");
            cf.Parameters.AddWithValue("@cid", p.CustomerId);
            cf.Parameters.AddWithValue("@pm", method);
            cf.Parameters.AddWithValue("@wn", p.WalletName ?? "");
            cf.Parameters.AddWithValue("@tr", p.TransferRef ?? "");
            await cf.ExecuteNonQueryAsync();
        }

        string cashCode = method == "wallet" ? "1002" : "1001";
        await AccountingHelper.RecordJournalEntryAsync(conn, tx, storeId, date,
            $"تحصيل دين العميل {p.CustomerName} (مزامنة)",
            new List<JournalLineInput>
            {
                new() { Code = cashCode, Debit = p.Amount, Memo = $"سداد {p.CustomerName}" },
                new() { Code = "1101", Credit = p.Amount, Memo = $"تخفيض ذمة {p.CustomerName}" },
            },
            "debt_payment", p.CustomerId.ToString(), p.Username ?? "offline");
    }

    private static async Task ReplayOfflineCashFlowAsync(NpgsqlConnection conn, NpgsqlTransaction tx, int storeId, OfflineCashFlowPayload p)
    {
        if (p.Amount <= 0) throw new InvalidOperationException("مبلغ العملية المالية غير صالح.");
        string date = !string.IsNullOrWhiteSpace(p.Date) ? p.Date : DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        string method = p.PaymentMethod == "wallet" ? "wallet" : "cash";
        string type = p.Type == "OUT" ? "OUT" : "IN";

        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO cash_flow (store_id, date, type, category, amount, notes, payment_method, wallet_name, transfer_ref)
            VALUES (@s, @d, @t, @cat, @amt, @n, @pm, @wn, @tr) RETURNING id", conn, tx);
        cmd.Parameters.AddWithValue("@s", storeId);
        cmd.Parameters.AddWithValue("@d", date);
        cmd.Parameters.AddWithValue("@t", type);
        cmd.Parameters.AddWithValue("@cat", p.Category);
        cmd.Parameters.AddWithValue("@amt", p.Amount);
        cmd.Parameters.AddWithValue("@n", p.Notes ?? "");
        cmd.Parameters.AddWithValue("@pm", method);
        cmd.Parameters.AddWithValue("@wn", p.WalletName ?? "");
        cmd.Parameters.AddWithValue("@tr", p.TransferRef ?? "");
        int cfId = Convert.ToInt32(await cmd.ExecuteScalarAsync());

        string cashAcc = method == "wallet" ? "1002" : "1001";
        string counterAcc = AccountingHelper.ResolveCashFlowCounterAccount(type, p.Category);
        var lines = type == "IN"
            ? new List<JournalLineInput>
            {
                new() { Code = cashAcc, Debit = p.Amount, Memo = p.Category },
                new() { Code = counterAcc, Credit = p.Amount, Memo = p.Notes ?? p.Category },
            }
            : new List<JournalLineInput>
            {
                new() { Code = counterAcc, Debit = p.Amount, Memo = p.Notes ?? p.Category },
                new() { Code = cashAcc, Credit = p.Amount, Memo = p.Category },
            };

        await AccountingHelper.RecordJournalEntryAsync(conn, tx, storeId, date,
            $"{(type == "IN" ? "مقبوض" : "مصروف")} مزامنة - {p.Category}",
            lines, "cash_flow", cfId.ToString(), p.Username ?? "offline");
    }

    private static async Task<(bool TaxEnabled, double TaxRate)> ReadStoreTaxLoyaltyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, int storeId)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT COALESCE(tax_enabled, FALSE), COALESCE(tax_rate, 0) FROM stores WHERE id = @s", conn, tx);
        cmd.Parameters.AddWithValue("@s", storeId);
        await using var r = await cmd.ExecuteReaderAsync();
        if (await r.ReadAsync())
            return (r.GetBoolean(0), r.GetDouble(1));
        return (false, 0);
    }

    public sealed class OfflineSalePayload
    {
        public string ReceiptNumber { get; set; } = "";
        public string SaleDate { get; set; } = "";
        public string PaymentType { get; set; } = "cash";
        public string WalletName { get; set; } = "";
        public string TransferRef { get; set; } = "";
        public int? CustomerId { get; set; }
        public string CustomerName { get; set; } = "";
        public string NewCustomerName { get; set; } = "";
        public string NewCustomerPhone { get; set; } = "";
        public double Discount { get; set; }
        public int WarehouseId { get; set; }
        public int? SellerUserId { get; set; }
        public string SellerUsername { get; set; } = "";
        public List<CartLineRequest> CartLines { get; set; } = new();
    }

    public sealed class OfflineDebtPaymentPayload
    {
        public int CustomerId { get; set; }
        public string CustomerName { get; set; } = "";
        public double Amount { get; set; }
        public string PaymentDate { get; set; } = "";
        public string Notes { get; set; } = "";
        public string PaymentMethod { get; set; } = "cash";
        public string WalletName { get; set; } = "";
        public string TransferRef { get; set; } = "";
        public string Username { get; set; } = "";
    }

    public sealed class OfflineCashFlowPayload
    {
        public string Date { get; set; } = "";
        public string Type { get; set; } = "IN";
        public string Category { get; set; } = "";
        public double Amount { get; set; }
        public string Notes { get; set; } = "";
        public string PaymentMethod { get; set; } = "cash";
        public string WalletName { get; set; } = "";
        public string TransferRef { get; set; } = "";
        public string Username { get; set; } = "";
    }
}
