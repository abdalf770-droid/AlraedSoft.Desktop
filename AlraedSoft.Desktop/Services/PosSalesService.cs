using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AlraedSoft.Desktop.Data;
using AlraedSoft.Desktop.Models;
using Npgsql;

namespace AlraedSoft.Desktop.Services;

public sealed record PosInitDataDto(
    List<ItemRecord> Items,
    List<CustomerRecord> Customers,
    List<(int Id, string DisplayName)> Employees,
    bool OfflineUsed);

public sealed record SaleListRowDto(
    int Id, string Date, string ReceiptNumber, int? ItemId, string ItemName,
    double QuantitySold, double SellingPrice, double Total, double Discount, double TaxAmount, double NetTotal,
    string PaymentType, string WalletName, string TransferRef, string CustomerName,
    string SerialNumber, string SellerUsername);

public sealed record ReturnLogRowDto(int Id, int SaleId, string ItemName, double ReturnQty, double ReturnAmount, string Reason, string ReturnDate);

public sealed record DailyCloseSummaryDto(
    string Date, string StoreName, string Currency,
    int InvoicesCount, double TotalSales, double CashSales, double WalletSales, double CreditSales, double AdvanceSales,
    double EstProfit, double CashDebtCollected, double WalletDebtCollected, double CashExpenses, double WalletExpenses,
    double DrawerNet, double WalletNet, int LowStockCount, string WhatsappText,
    double TotalInventoryCost = 0, double TotalInventorySelling = 0, double ExpectedInventoryProfit = 0, int CriticalStockCount = 0);

public sealed record ReportsDataDto(
    double TotalSales, double TotalCogs, double GrossProfit, double OperatingExpenses, double NetProfit,
    double TotalDiscount, double TotalTax, int InvoiceCount,
    List<(string Day, double Revenue, double Profit)> DailySeries,
    List<(string ItemName, double Qty, double Revenue, double EstProfit)> TopItems,
    List<(string PaymentType, double Amount)> PaymentBreakdown);

public sealed class PosSalesService
{
    private readonly SessionContext _session;

    public PosSalesService(SessionContext session)
    {
        _session = session;
    }

    public async Task<PosInitDataDto> GetPosInitDataAsync()
    {
        int storeId = _session.ActiveStoreId;
        if (_session.IsOfflineMode || !_session.Db.IsConfigured)
        {
            var offItems = await _session.Offline.GetCachedItemsAsync(storeId);
            var offCusts = await _session.Offline.GetCachedCustomersAsync(storeId);
            return new PosInitDataDto(offItems, offCusts, new(), true);
        }

        try
        {
            var items = new List<ItemRecord>();
            var customers = new List<CustomerRecord>();
            var employees = new List<(int Id, string DisplayName)>();
            int whId = _session.ActiveWarehouseId;

            await using var conn = await _session.Db.OpenConnectionAsync();
            await using (var cmd = new NpgsqlCommand(@"
                SELECT i.id, i.store_id, i.name, i.purchase_price, i.min_selling_price, i.max_selling_price,
                       i.avg_selling_price, i.current_price,
                       CASE WHEN @wh > 0 AND EXISTS(SELECT 1 FROM warehouse_stock ws WHERE ws.store_id = @s AND ws.warehouse_id = @wh AND ws.item_id = i.id)
                            THEN (SELECT ws.quantity FROM warehouse_stock ws WHERE ws.store_id = @s AND ws.warehouse_id = @wh AND ws.item_id = i.id LIMIT 1)
                            ELSE i.quantity END AS quantity,
                       COALESCE(i.expiry_date::text, '') AS expiry_date,
                       COALESCE(i.serial_number, '') AS serial_number,
                       COALESCE(i.unit_name, 'حبة') AS unit_name,
                       COALESCE(i.sub_unit_name, '') AS sub_unit_name,
                       COALESCE(i.sub_units_per_unit, 1) AS sub_units_per_unit,
                       COALESCE(i.model, '') AS model,
                       COALESCE(i.warranty_months, 0) AS warranty_months,
                       COALESCE(i.size, '') AS size,
                       COALESCE(i.color, '') AS color,
                       COALESCE(i.part_number, '') AS part_number,
                       COALESCE(i.wholesale_price, 0) AS wholesale_price
                FROM items i WHERE i.store_id = @s ORDER BY i.name ASC", conn))
            {
                cmd.Parameters.AddWithValue("@s", storeId);
                cmd.Parameters.AddWithValue("@wh", whId);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                    items.Add(ReadItemRecord(r));
            }

            await using (var cCmd = new NpgsqlCommand(@"
                SELECT id, store_id, name, COALESCE(phone, '') AS phone, COALESCE(total_debt, 0) AS total_debt,
                       COALESCE(loyalty_points, 0) AS loyalty_points, COALESCE(file_number, '') AS file_number,
                       COALESCE(medical_history, '') AS medical_history, COALESCE(allergies, '') AS allergies,
                       COALESCE(last_payment_date, '') AS last_payment_date, COALESCE(updated_at::text, '') AS updated_at
                FROM customers WHERE store_id = @s ORDER BY name ASC", conn))
            {
                cCmd.Parameters.AddWithValue("@s", storeId);
                await using var r = await cCmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    customers.Add(new CustomerRecord
                    {
                        Id = DbConnectionManager.GetInt(r, "id"),
                        StoreId = storeId,
                        Name = DbConnectionManager.GetString(r, "name"),
                        Phone = DbConnectionManager.GetString(r, "phone"),
                        TotalDebt = Math.Round(DbConnectionManager.GetDouble(r, "total_debt"), 2),
                        LoyaltyPoints = Math.Round(DbConnectionManager.GetDouble(r, "loyalty_points"), 2),
                        FileNumber = DbConnectionManager.GetString(r, "file_number"),
                        MedicalHistory = DbConnectionManager.GetString(r, "medical_history"),
                        Allergies = DbConnectionManager.GetString(r, "allergies"),
                        LastPaymentDate = DbConnectionManager.GetString(r, "last_payment_date"),
                        UpdatedAt = DbConnectionManager.GetString(r, "updated_at"),
                    });
                }
            }

            await using (var eCmd = new NpgsqlCommand(
                "SELECT id, COALESCE(NULLIF(fullname, ''), username) AS dname FROM users WHERE store_id = @s AND role <> 'super_admin' ORDER BY dname ASC", conn))
            {
                eCmd.Parameters.AddWithValue("@s", storeId);
                await using var r = await eCmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                    employees.Add((r.GetInt32(0), r.GetString(1)));
            }

            return new PosInitDataDto(items, customers, employees, false);
        }
        catch
        {
            var offItems = await _session.Offline.GetCachedItemsAsync(storeId);
            var offCusts = await _session.Offline.GetCachedCustomersAsync(storeId);
            return new PosInitDataDto(offItems, offCusts, new(), true);
        }
    }

    public static ItemRecord ReadItemRecord(NpgsqlDataReader r) => new()
    {
        Id = DbConnectionManager.GetInt(r, "id"),
        StoreId = DbConnectionManager.GetInt(r, "store_id", 1),
        Name = DbConnectionManager.GetString(r, "name"),
        PurchasePrice = Math.Round(DbConnectionManager.GetDouble(r, "purchase_price"), 2),
        MinSellingPrice = Math.Round(DbConnectionManager.GetDouble(r, "min_selling_price"), 2),
        MaxSellingPrice = Math.Round(DbConnectionManager.GetDouble(r, "max_selling_price"), 2),
        AvgSellingPrice = Math.Round(DbConnectionManager.GetDouble(r, "avg_selling_price"), 2),
        CurrentPrice = Math.Round(DbConnectionManager.GetDouble(r, "current_price"), 2),
        Quantity = Math.Round(DbConnectionManager.GetDouble(r, "quantity"), 4),
        ExpiryDate = DbConnectionManager.GetString(r, "expiry_date"),
        SerialNumber = DbConnectionManager.GetString(r, "serial_number"),
        UnitName = DbConnectionManager.GetString(r, "unit_name", "حبة"),
        SubUnitName = DbConnectionManager.GetString(r, "sub_unit_name"),
        SubUnitsPerUnit = DbConnectionManager.GetInt(r, "sub_units_per_unit", 1),
        Model = DbConnectionManager.GetString(r, "model"),
        WarrantyMonths = DbConnectionManager.GetInt(r, "warranty_months"),
        Size = DbConnectionManager.GetString(r, "size"),
        Color = DbConnectionManager.GetString(r, "color"),
        PartNumber = DbConnectionManager.GetString(r, "part_number"),
        WholesalePrice = Math.Round(DbConnectionManager.GetDouble(r, "wholesale_price"), 2),
    };

    public async Task<SaleSubmissionResult> SubmitSaleAsync(SaleSubmissionRequest req)
    {
        if (req.CartLines.Count == 0)
            throw new InvalidOperationException("السلة فارغة؛ أضف صنفاً واحداً على الأقل.");

        string paymentType = req.PaymentType is "credit" or "wallet" or "employee_advance" ? req.PaymentType : "cash";
        string walletName = (req.WalletName ?? "").Trim();
        string transferRef = (req.TransferRef ?? "").Trim();
        if (paymentType == "wallet" && string.IsNullOrEmpty(walletName))
            walletName = "محفظة إلكترونية";

        int storeId = _session.ActiveStoreId;
        int whId = req.WarehouseId ?? _session.ActiveWarehouseId;
        string saleDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

        // Offline fallback if offline mode or cloud unconfigured
        if (_session.IsOfflineMode || !_session.Db.IsConfigured)
        {
            return await SaveSaleOfflineAsync(req, storeId, whId, paymentType, walletName, transferRef, saleDate);
        }

        try
        {
            var result = await _session.Db.RunTransactionAsync(async (conn, tx) =>
            {
                if (whId <= 0) whId = await PostgresSchemaInitializer.EnsureStoreDefaultsAsync(conn, tx, storeId);

                var qtyByItem = new Dictionary<int, double>();
                foreach (var l in req.CartLines)
                {
                    if (l.Quantity <= 0) throw new InvalidOperationException("الكمية يجب أن تكون أكبر من صفر.");
                    qtyByItem[l.ItemId] = Math.Round(qtyByItem.GetValueOrDefault(l.ItemId) + l.Quantity, 4);
                }

                var lockedItems = new Dictionary<int, (string Name, double PurchasePrice, double CurrentPrice, double Qty, string Serial, DateTime? Expiry)>();
                foreach (var itemId in qtyByItem.Keys.OrderBy(k => k))
                {
                    await using var icmd = new NpgsqlCommand(
                        "SELECT id, name, purchase_price, current_price, quantity, COALESCE(serial_number, '') AS serial_number, expiry_date FROM items WHERE id = @id AND store_id = @s FOR UPDATE",
                        conn, tx);
                    icmd.Parameters.AddWithValue("@id", itemId);
                    icmd.Parameters.AddWithValue("@s", storeId);
                    await using var r = await icmd.ExecuteReaderAsync();
                    if (!await r.ReadAsync()) throw new InvalidOperationException("أحد الأصناف المحددة غير موجود.");
                    string name = r.GetString(1);
                    double pp = r.IsDBNull(2) ? 0 : r.GetDouble(2);
                    double cp = r.IsDBNull(3) ? 0 : r.GetDouble(3);
                    double q = r.IsDBNull(4) ? 0 : r.GetDouble(4);
                    string ser = r.GetString(5);
                    DateTime? exp = null;
                    if (!r.IsDBNull(6))
                    {
                        var val = r.GetValue(6);
                        if (val is DateTime dt) exp = dt.Date;
                        else if (val is DateOnly d) exp = d.ToDateTime(TimeOnly.MinValue);
                    }
                    if (qtyByItem[itemId] > q + 1e-6)
                        throw new InvalidOperationException($"الكمية المطلوبة من \"{name}\" أكبر من المتوفر ({q}).");
                    lockedItems[itemId] = (name, pp, cp, q, ser, exp);
                }

                int? advEmpId = null;
                string advEmpName = "";
                if (paymentType == "employee_advance")
                {
                    if (req.EmployeeUserId is null or <= 0)
                        throw new InvalidOperationException("يرجى اختيار الموظف لتسجيل المسحوبات على حسابه.");
                    await using var ecmd = new NpgsqlCommand(
                        "SELECT id, COALESCE(NULLIF(fullname, ''), username) AS ename FROM users WHERE id = @id AND store_id = @s FOR UPDATE",
                        conn, tx);
                    ecmd.Parameters.AddWithValue("@id", req.EmployeeUserId.Value);
                    ecmd.Parameters.AddWithValue("@s", storeId);
                    await using var r = await ecmd.ExecuteReaderAsync();
                    if (!await r.ReadAsync()) throw new InvalidOperationException("الموظف المحدد غير موجود.");
                    advEmpId = r.GetInt32(0);
                    advEmpName = r.GetString(1);
                }

                int? customerId = null;
                string customerName = "";
                double customerLoyaltyBal = 0;
                bool shouldResolveCustomer = paymentType == "credit" ||
                    ((paymentType is "cash" or "wallet") && !string.IsNullOrWhiteSpace(req.CustomerChoice) && req.CustomerChoice != "none");

                if (shouldResolveCustomer)
                {
                    if (req.CustomerChoice == "new")
                    {
                        string cn = (req.NewCustomerName ?? "").Trim();
                        string cp = (req.NewCustomerPhone ?? "").Trim();
                        if (string.IsNullOrEmpty(cn) || (paymentType == "credit" && string.IsNullOrEmpty(cp)))
                            throw new InvalidOperationException("أدخل اسم العميل ورقم هاتفه لإنشاء عميل جديد.");

                        await using (var chk = new NpgsqlCommand(@"
                            SELECT id, name, COALESCE(phone, '') AS phone, COALESCE(loyalty_points, 0) AS lp FROM customers
                            WHERE store_id = @s AND (LOWER(TRIM(name)) = LOWER(@cn) OR (@cp <> '' AND phone = @cp))
                            ORDER BY id ASC LIMIT 1 FOR UPDATE", conn, tx))
                        {
                            chk.Parameters.AddWithValue("@s", storeId);
                            chk.Parameters.AddWithValue("@cn", cn);
                            chk.Parameters.AddWithValue("@cp", cp);
                            await using var r = await chk.ExecuteReaderAsync();
                            if (await r.ReadAsync())
                            {
                                customerId = r.GetInt32(0);
                                customerName = r.GetString(1);
                                customerLoyaltyBal = r.GetDouble(3);
                            }
                        }

                        if (customerId is null)
                        {
                            await using var insC = new NpgsqlCommand(@"
                                INSERT INTO customers (store_id, name, phone, total_debt, loyalty_points)
                                VALUES (@s, @n, @ph, 0, 0) RETURNING id", conn, tx);
                            insC.Parameters.AddWithValue("@s", storeId);
                            insC.Parameters.AddWithValue("@n", cn);
                            insC.Parameters.AddWithValue("@ph", cp);
                            customerId = Convert.ToInt32(await insC.ExecuteScalarAsync());
                            customerName = cn;
                        }
                    }
                    else if (int.TryParse(req.CustomerChoice, out int cid))
                    {
                        await using var selC = new NpgsqlCommand(
                            "SELECT id, name, COALESCE(loyalty_points, 0) FROM customers WHERE id = @id AND store_id = @s FOR UPDATE",
                            conn, tx);
                        selC.Parameters.AddWithValue("@id", cid);
                        selC.Parameters.AddWithValue("@s", storeId);
                        await using var r = await selC.ExecuteReaderAsync();
                        if (!await r.ReadAsync()) throw new InvalidOperationException("العميل المحدد غير موجود.");
                        customerId = r.GetInt32(0);
                        customerName = r.GetString(1);
                        customerLoyaltyBal = r.GetDouble(2);
                    }
                    else if (paymentType == "credit")
                    {
                        throw new InvalidOperationException("يرجى تحديد العميل أو إدخال بيانات عميل جديد للبيع الآجل.");
                    }
                }

                long seq;
                await using (var seqCmd = new NpgsqlCommand("SELECT nextval('receipt_seq')", conn, tx))
                    seq = Convert.ToInt64(await seqCmd.ExecuteScalarAsync());
                string receiptNumber = $"INV-{DateTime.Now:yyyyMMdd}-{seq}";

                var storeCfg = _session.CurrentStore;
                double grossTotal = 0, totalCogs = 0;
                var prepared = new List<(int ItemId, string Name, double Qty, double Price, double Total, string Serial)>();
                foreach (var line in req.CartLines)
                {
                    var item = lockedItems[line.ItemId];
                    double sellingPrice = line.Price is > 0 ? line.Price.Value : item.CurrentPrice;
                    if (sellingPrice <= 0) throw new InvalidOperationException("سعر البيع يجب أن يكون أكبر من صفر.");
                    double lTotal = Math.Round(sellingPrice * line.Quantity, 2);
                    double lCost = item.PurchasePrice * line.Quantity;
                    string lSerial = !string.IsNullOrWhiteSpace(line.SerialNumber) ? line.SerialNumber.Trim() : item.Serial;
                    grossTotal = Math.Round(grossTotal + lTotal, 2);
                    totalCogs = Math.Round(totalCogs + lCost, 2);
                    prepared.Add((line.ItemId, item.Name, line.Quantity, sellingPrice, lTotal, lSerial));
                }

                double invoiceDiscount = Math.Round(Math.Max(0, req.Discount), 2);
                if (invoiceDiscount > grossTotal + 0.01)
                    throw new InvalidOperationException("قيمة الخصم أكبر من إجمالي الفاتورة.");

                bool loyaltyEnabled = storeCfg.LoyaltyEnabled;
                double pointsRedeemed = 0, loyaltyDiscount = 0;
                if (loyaltyEnabled && customerId is not null && paymentType is "cash" or "wallet" or "credit" && req.RedeemPoints > 0)
                {
                    if (req.RedeemPoints > customerLoyaltyBal + 0.005)
                        throw new InvalidOperationException($"نقاط العميل المتاحة ({customerLoyaltyBal:N2}) أقل من النقاط المطلوب استبدالها.");
                    double ptVal = Math.Max(0, storeCfg.LoyaltyPointValue);
                    if (ptVal <= 0) throw new InvalidOperationException("قيمة النقطة غير مضبوطة في إعدادات الولاء.");
                    double maxLDisc = Math.Round(Math.Max(0, grossTotal - invoiceDiscount), 2);
                    double rawLDisc = Math.Round(req.RedeemPoints * ptVal, 2);
                    if (rawLDisc > maxLDisc)
                    {
                        loyaltyDiscount = maxLDisc;
                        pointsRedeemed = Math.Round(loyaltyDiscount / ptVal, 2);
                    }
                    else
                    {
                        loyaltyDiscount = rawLDisc;
                        pointsRedeemed = Math.Round(req.RedeemPoints, 2);
                    }
                }

                double effectiveDiscount = Math.Round(invoiceDiscount + loyaltyDiscount, 2);
                double remDiscount = effectiveDiscount;
                bool taxEnabled = storeCfg.TaxEnabled && storeCfg.TaxRate > 0;
                double taxRate = taxEnabled ? storeCfg.TaxRate : 0;
                double totalTax = 0, netGrand = 0;

                var computed = new List<(int ItemId, string Name, double Qty, double Price, double Total, string Serial, double Disc, double Net, double Tax)>();
                for (int idx = 0; idx < prepared.Count; idx++)
                {
                    var pl = prepared[idx];
                    double lineDisc = effectiveDiscount <= 0 ? 0
                        : idx == prepared.Count - 1 ? Math.Min(pl.Total, remDiscount)
                        : Math.Min(pl.Total, Math.Round(effectiveDiscount * (grossTotal > 0 ? pl.Total / grossTotal : 0), 2));
                    remDiscount = Math.Round(remDiscount - lineDisc, 2);
                    double taxable = Math.Round(pl.Total - lineDisc, 2);
                    double lineTax = taxEnabled ? Math.Round(taxable * (taxRate / 100.0), 2) : 0;
                    double lineNet = Math.Round(taxable + lineTax, 2);
                    totalTax = Math.Round(totalTax + lineTax, 2);
                    netGrand = Math.Round(netGrand + lineNet, 2);
                    computed.Add((pl.ItemId, pl.Name, pl.Qty, pl.Price, pl.Total, pl.Serial, lineDisc, lineNet, lineTax));
                }

                double pointsEarned = 0;
                if (loyaltyEnabled && customerId is not null && paymentType is "cash" or "wallet" or "credit" && netGrand > 0)
                {
                    if (storeCfg.LoyaltyAmountUnit > 0 && storeCfg.LoyaltyPointsPerUnit > 0)
                        pointsEarned = Math.Round((netGrand / storeCfg.LoyaltyAmountUnit) * storeCfg.LoyaltyPointsPerUnit, 2);
                }

                string actorUser = _session.CurrentUser?.Username ?? "user";
                int? sellerUid = _session.CurrentUser?.UserId;

                for (int idx = 0; idx < computed.Count; idx++)
                {
                    var c = computed[idx];
                    await using (var insInv = new NpgsqlCommand(@"
                        INSERT INTO invoices
                            (store_id, date, item_id, quantity_sold, selling_price, total, discount, net_total,
                             tax_amount, payment_type, wallet_name, transfer_ref,
                             customer_id, customer_name, receipt_number, serial_number, warehouse_id,
                             seller_user_id, seller_username,
                             loyalty_points_earned, loyalty_points_redeemed, loyalty_discount)
                        VALUES (@s, @d, @iid, @q, @sp, @tot, @disc, @net, @tax, @pt, @wn, @tr, @cid, @cn, @rec, @ser, @wh, @suid, @su, @lpe, @lpr, @ld)", conn, tx))
                    {
                        insInv.Parameters.AddWithValue("@s", storeId);
                        insInv.Parameters.AddWithValue("@d", saleDate);
                        insInv.Parameters.AddWithValue("@iid", c.ItemId);
                        insInv.Parameters.AddWithValue("@q", c.Qty);
                        insInv.Parameters.AddWithValue("@sp", c.Price);
                        insInv.Parameters.AddWithValue("@tot", c.Total);
                        insInv.Parameters.AddWithValue("@disc", c.Disc);
                        insInv.Parameters.AddWithValue("@net", c.Net);
                        insInv.Parameters.AddWithValue("@tax", c.Tax);
                        insInv.Parameters.AddWithValue("@pt", paymentType);
                        insInv.Parameters.AddWithValue("@wn", walletName);
                        insInv.Parameters.AddWithValue("@tr", transferRef);
                        insInv.Parameters.AddWithValue("@cid", (object?)customerId ?? DBNull.Value);
                        insInv.Parameters.AddWithValue("@cn", paymentType == "employee_advance" ? advEmpName : customerName);
                        insInv.Parameters.AddWithValue("@rec", receiptNumber);
                        insInv.Parameters.AddWithValue("@ser", c.Serial);
                        insInv.Parameters.AddWithValue("@wh", whId);
                        insInv.Parameters.AddWithValue("@suid", (object?)sellerUid ?? DBNull.Value);
                        insInv.Parameters.AddWithValue("@su", actorUser);
                        insInv.Parameters.AddWithValue("@lpe", idx == 0 ? pointsEarned : 0);
                        insInv.Parameters.AddWithValue("@lpr", idx == 0 ? pointsRedeemed : 0);
                        insInv.Parameters.AddWithValue("@ld", idx == 0 ? loyaltyDiscount : 0);
                        await insInv.ExecuteNonQueryAsync();
                    }

                    await using (var updIt = new NpgsqlCommand("UPDATE items SET quantity = GREATEST(0, quantity - @q) WHERE id = @id AND store_id = @s", conn, tx))
                    {
                        updIt.Parameters.AddWithValue("@q", c.Qty);
                        updIt.Parameters.AddWithValue("@id", c.ItemId);
                        updIt.Parameters.AddWithValue("@s", storeId);
                        await updIt.ExecuteNonQueryAsync();
                    }

                    await AccountingHelper.SyncWarehouseStockAsync(conn, tx, storeId, whId, c.ItemId, -c.Qty);
                    await AccountingHelper.ConsumeFefoBatchesOnSaleAsync(
                        conn, tx, storeId, c.ItemId, c.Name, whId, c.Qty, storeCfg.EnableExpiry, lockedItems[c.ItemId].Expiry);
                }

                if (loyaltyEnabled && customerId is not null && (pointsEarned > 0 || pointsRedeemed > 0))
                {
                    await using var lpCmd = new NpgsqlCommand(@"
                        UPDATE customers SET loyalty_points = GREATEST(0, COALESCE(loyalty_points, 0) - @pr + @pe), updated_at = CURRENT_TIMESTAMP
                        WHERE id = @cid AND store_id = @s", conn, tx);
                    lpCmd.Parameters.AddWithValue("@pr", pointsRedeemed);
                    lpCmd.Parameters.AddWithValue("@pe", pointsEarned);
                    lpCmd.Parameters.AddWithValue("@cid", customerId.Value);
                    lpCmd.Parameters.AddWithValue("@s", storeId);
                    await lpCmd.ExecuteNonQueryAsync();
                }

                if (paymentType == "credit" && customerId is not null)
                {
                    await using var debtCmd = new NpgsqlCommand("UPDATE customers SET total_debt = COALESCE(total_debt, 0) + @amt, updated_at = CURRENT_TIMESTAMP WHERE id = @cid AND store_id = @s", conn, tx);
                    debtCmd.Parameters.AddWithValue("@amt", netGrand);
                    debtCmd.Parameters.AddWithValue("@cid", customerId.Value);
                    debtCmd.Parameters.AddWithValue("@s", storeId);
                    await debtCmd.ExecuteNonQueryAsync();
                }
                else if (paymentType == "wallet")
                {
                    string wNote = $"فاتورة محفظة ({walletName}) رقم {receiptNumber}" + (string.IsNullOrEmpty(transferRef) ? "" : $" | مرجع: {transferRef}");
                    await using var cfCmd = new NpgsqlCommand(@"
                        INSERT INTO cash_flow (store_id, date, type, category, amount, invoice_number, notes, customer_id, payment_method, wallet_name, transfer_ref)
                        VALUES (@s, @d, 'IN', 'مبيعات محفظة', @amt, @rec, @n, @cid, 'wallet', @wn, @tr)", conn, tx);
                    cfCmd.Parameters.AddWithValue("@s", storeId);
                    cfCmd.Parameters.AddWithValue("@d", saleDate);
                    cfCmd.Parameters.AddWithValue("@amt", netGrand);
                    cfCmd.Parameters.AddWithValue("@rec", receiptNumber);
                    cfCmd.Parameters.AddWithValue("@n", wNote);
                    cfCmd.Parameters.AddWithValue("@cid", (object?)customerId ?? DBNull.Value);
                    cfCmd.Parameters.AddWithValue("@wn", walletName);
                    cfCmd.Parameters.AddWithValue("@tr", transferRef);
                    await cfCmd.ExecuteNonQueryAsync();
                }
                else if (paymentType == "employee_advance")
                {
                    string summary = string.Join("، ", prepared.Select(x => $"{x.Name} ×{x.Qty}"));
                    if (summary.Length > 500) summary = summary[..500];
                    await using var advCmd = new NpgsqlCommand(@"
                        INSERT INTO employee_advances (store_id, user_id, employee_name, amount, advance_date, notes, status, username, advance_type, item_details, receipt_number)
                        VALUES (@s, @uid, @en, @amt, @d, @n, 'open', @u, 'goods', @idtl, @rec)", conn, tx);
                    advCmd.Parameters.AddWithValue("@s", storeId);
                    advCmd.Parameters.AddWithValue("@uid", advEmpId!.Value);
                    advCmd.Parameters.AddWithValue("@en", advEmpName);
                    advCmd.Parameters.AddWithValue("@amt", netGrand);
                    advCmd.Parameters.AddWithValue("@d", saleDate);
                    advCmd.Parameters.AddWithValue("@n", $"مسحوبات بضاعة على حساب الموظف - فاتورة {receiptNumber}");
                    advCmd.Parameters.AddWithValue("@u", actorUser);
                    advCmd.Parameters.AddWithValue("@idtl", summary);
                    advCmd.Parameters.AddWithValue("@rec", receiptNumber);
                    await advCmd.ExecuteNonQueryAsync();
                }
                else
                {
                    await using var cfCmd = new NpgsqlCommand(@"
                        INSERT INTO cash_flow (store_id, date, type, category, amount, invoice_number, notes, customer_id, payment_method)
                        VALUES (@s, @d, 'IN', 'مبيعات نقدية', @amt, @rec, @n, @cid, 'cash')", conn, tx);
                    cfCmd.Parameters.AddWithValue("@s", storeId);
                    cfCmd.Parameters.AddWithValue("@d", saleDate);
                    cfCmd.Parameters.AddWithValue("@amt", netGrand);
                    cfCmd.Parameters.AddWithValue("@rec", receiptNumber);
                    cfCmd.Parameters.AddWithValue("@n", $"فاتورة بيع نقدية رقم {receiptNumber} ({prepared.Count} أصناف)");
                    cfCmd.Parameters.AddWithValue("@cid", (object?)customerId ?? DBNull.Value);
                    await cfCmd.ExecuteNonQueryAsync();
                }

                string debitAcc = paymentType == "credit" ? "1101" : paymentType == "wallet" ? "1002" : paymentType == "employee_advance" ? "1105" : "1001";
                var jLines = new List<JournalLineInput>
                {
                    new() { Code = debitAcc, Debit = Math.Round(netGrand, 2), Memo = $"فاتورة {receiptNumber}" },
                    new() { Code = "4001", Credit = Math.Round(grossTotal, 2), Memo = $"مبيعات فاتورة {receiptNumber}" },
                };
                if (effectiveDiscount > 0.005)
                    jLines.Add(new() { Code = "4201", Debit = effectiveDiscount, Memo = $"خصم فاتورة {receiptNumber}" });
                if (totalTax > 0.005)
                    jLines.Add(new() { Code = "2201", Credit = totalTax, Memo = $"ضريبة القيمة المضافة {receiptNumber}" });
                if (totalCogs > 0.005)
                {
                    jLines.Add(new() { Code = "5001", Debit = Math.Round(totalCogs, 2), Memo = "تكلفة البضاعة المباعة" });
                    jLines.Add(new() { Code = "1201", Credit = Math.Round(totalCogs, 2), Memo = "تخفيض المخزون" });
                }

                await AccountingHelper.RecordJournalEntryAsync(
                    conn, tx, storeId, saleDate, $"قيد مبيعات ({paymentType}) - {receiptNumber}",
                    jLines, "sale", receiptNumber, actorUser);

                return new SaleSubmissionResult
                {
                    SavedOffline = false,
                    ReceiptNumber = receiptNumber,
                    NetTotal = netGrand,
                    TaxTotal = totalTax,
                    EarnedPoints = pointsEarned,
                    Message = $"تم تسجيل الفاتورة {receiptNumber} بنجاح ({netGrand:N2} {_session.CurrentStore.Currency}).",
                };
            });

            await _session.LogActivityAsync("بيع جديد", $"{result.ReceiptNumber} - {result.NetTotal:N2}");
            return result;
        }
        catch (NpgsqlException)
        {
            _session.IsOfflineMode = true;
            return await SaveSaleOfflineAsync(req, storeId, whId, paymentType, walletName, transferRef, saleDate);
        }
    }

    private async Task<SaleSubmissionResult> SaveSaleOfflineAsync(
        SaleSubmissionRequest req, int storeId, int whId, string paymentType, string walletName, string transferRef, string saleDate)
    {
        if (paymentType == "employee_advance")
            throw new InvalidOperationException("المسحوبات على حساب الموظف تتطلب اتصالاً مباشراً بالسحابة.");

        var cachedItems = await _session.Offline.GetCachedItemsAsync(storeId);
        var itemMap = cachedItems.ToDictionary(i => i.Id);
        double gross = 0;
        var resolvedLines = new List<CartLineRequest>();

        foreach (var l in req.CartLines)
        {
            if (!itemMap.TryGetValue(l.ItemId, out var it))
                throw new InvalidOperationException("الصنف غير موجود في الذاكرة المحلية.");
            if (l.Quantity > it.Quantity + 1e-6)
                throw new InvalidOperationException($"الكمية المطلوبة من {it.Name} أكبر من المتوفر محلياً ({it.Quantity}).");
            double price = l.Price is > 0 ? l.Price.Value : it.CurrentPrice;
            gross = Math.Round(gross + price * l.Quantity, 2);
            resolvedLines.Add(new CartLineRequest
            {
                ItemId = l.ItemId,
                Quantity = l.Quantity,
                Price = price,
                SerialNumber = l.SerialNumber,
                ItemName = it.Name
            });
            await _session.Offline.AdjustCachedItemQtyAsync(storeId, l.ItemId, -l.Quantity);
        }

        double disc = Math.Min(gross, Math.Max(0, Math.Round(req.Discount, 2)));
        double taxable = Math.Round(gross - disc, 2);
        double tax = _session.CurrentStore.TaxEnabled && _session.CurrentStore.TaxRate > 0
            ? Math.Round(taxable * (_session.CurrentStore.TaxRate / 100.0), 2)
            : 0;
        double net = Math.Round(taxable + tax, 2);

        int? custId = int.TryParse(req.CustomerChoice, out var cVal) ? cVal : null;
        if (paymentType == "credit" && custId is not null)
            await _session.Offline.AdjustCachedCustomerDebtAsync(storeId, custId.Value, net);

        string offReceipt = $"OFF-{DateTime.Now:yyyyMMddHHmmss}";
        var payload = new OfflineSyncService.OfflineSalePayload
        {
            ReceiptNumber = offReceipt,
            SaleDate = saleDate,
            PaymentType = paymentType,
            WalletName = walletName,
            TransferRef = transferRef,
            CustomerId = custId,
            NewCustomerName = req.NewCustomerName,
            NewCustomerPhone = req.NewCustomerPhone,
            Discount = disc,
            WarehouseId = whId,
            SellerUserId = _session.CurrentUser?.UserId,
            SellerUsername = _session.CurrentUser?.Username ?? "offline",
            CartLines = resolvedLines,
        };

        await _session.Offline.EnqueueOperationAsync(new PendingOfflineOp
        {
            ClientTxId = $"off-sale-{Guid.NewGuid():N}",
            OpType = "sale",
            StoreId = storeId,
            CreatedAt = saleDate,
            PayloadJson = JsonSerializer.Serialize(payload),
        });

        return new SaleSubmissionResult
        {
            SavedOffline = true,
            ReceiptNumber = offReceipt,
            NetTotal = net,
            TaxTotal = tax,
            EarnedPoints = 0,
            Message = $"تم حفظ الفاتورة محلياً برقم {offReceipt} (سيتم رفعها ومزامنتها تلقائياً عند توفر الاتصال).",
        };
    }

    public async Task<ReceiptDocumentData?> GetReceiptDocumentAsync(string receiptOrId)
    {
        int storeId = _session.ActiveStoreId;
        await using var conn = await _session.Db.OpenConnectionAsync();

        string filterSql = int.TryParse(receiptOrId, out int saleIdVal)
            ? "(i.receipt_number = @ref OR i.id = @id)"
            : "i.receipt_number = @ref";

        await using var cmd = new NpgsqlCommand($@"
            SELECT i.id, COALESCE(it.name, 'صنف') AS item_name, i.quantity_sold, i.selling_price, i.total,
                   COALESCE(i.discount, 0) AS discount, COALESCE(i.tax_amount, 0) AS tax_amount,
                   COALESCE(i.net_total, i.total) AS net_total, i.date, i.payment_type,
                   COALESCE(i.wallet_name, '') AS wallet_name, COALESCE(i.transfer_ref, '') AS transfer_ref,
                   COALESCE(i.receipt_number, i.id::text) AS receipt_number,
                   COALESCE(NULLIF(i.serial_number, ''), it.serial_number, '') AS serial_number,
                   COALESCE(it.model, '') AS model, COALESCE(it.warranty_months, 0) AS warranty_months,
                   COALESCE(it.size, '') AS size, COALESCE(it.color, '') AS color, COALESCE(it.part_number, '') AS part_number,
                   COALESCE(NULLIF(i.customer_name, ''), c.name, '') AS customer_name,
                   COALESCE(c.phone, '') AS customer_phone,
                   COALESCE(c.loyalty_points, 0) AS cust_lp,
                   COALESCE(i.seller_username, '') AS seller_username,
                   COALESCE(i.loyalty_points_earned, 0) AS lpe,
                   COALESCE(i.loyalty_points_redeemed, 0) AS lpr,
                   COALESCE(i.loyalty_discount, 0) AS ldisc
            FROM invoices i
            LEFT JOIN items it ON it.id = i.item_id
            LEFT JOIN customers c ON c.id = i.customer_id
            WHERE i.store_id = @s AND {filterSql}
            ORDER BY i.id ASC", conn);
        cmd.Parameters.AddWithValue("@s", storeId);
        cmd.Parameters.AddWithValue("@ref", receiptOrId);
        if (int.TryParse(receiptOrId, out saleIdVal))
            cmd.Parameters.AddWithValue("@id", saleIdVal);

        ReceiptDocumentData? doc = null;
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            doc ??= new ReceiptDocumentData
            {
                ReceiptNumber = DbConnectionManager.GetString(r, "receipt_number"),
                SaleDate = DbConnectionManager.GetString(r, "date"),
                PaymentType = DbConnectionManager.GetString(r, "payment_type", "cash"),
                WalletName = DbConnectionManager.GetString(r, "wallet_name"),
                TransferRef = DbConnectionManager.GetString(r, "transfer_ref"),
                CustomerName = DbConnectionManager.GetString(r, "customer_name"),
                CustomerPhone = DbConnectionManager.GetString(r, "customer_phone"),
                CustomerLoyaltyBalance = Math.Round(DbConnectionManager.GetDouble(r, "cust_lp"), 2),
                SellerUsername = DbConnectionManager.GetString(r, "seller_username"),
            };

            double tot = Math.Round(DbConnectionManager.GetDouble(r, "total"), 2);
            double disc = Math.Round(DbConnectionManager.GetDouble(r, "discount"), 2);
            double tax = Math.Round(DbConnectionManager.GetDouble(r, "tax_amount"), 2);
            double net = Math.Round(DbConnectionManager.GetDouble(r, "net_total"), 2);
            doc.GrossTotal = Math.Round(doc.GrossTotal + tot, 2);
            doc.DiscountTotal = Math.Round(doc.DiscountTotal + disc, 2);
            doc.TaxTotal = Math.Round(doc.TaxTotal + tax, 2);
            doc.GrandTotal = Math.Round(doc.GrandTotal + net, 2);
            doc.LoyaltyPointsEarned = Math.Round(doc.LoyaltyPointsEarned + DbConnectionManager.GetDouble(r, "lpe"), 2);
            doc.LoyaltyPointsRedeemed = Math.Round(doc.LoyaltyPointsRedeemed + DbConnectionManager.GetDouble(r, "lpr"), 2);
            doc.LoyaltyDiscount = Math.Round(doc.LoyaltyDiscount + DbConnectionManager.GetDouble(r, "ldisc"), 2);

            doc.Items.Add(new ReceiptLineItem
            {
                Id = DbConnectionManager.GetInt(r, "id"),
                ItemName = DbConnectionManager.GetString(r, "item_name"),
                QuantitySold = DbConnectionManager.GetDouble(r, "quantity_sold"),
                SellingPrice = Math.Round(DbConnectionManager.GetDouble(r, "selling_price"), 2),
                Total = tot,
                SerialNumber = DbConnectionManager.GetString(r, "serial_number"),
                Model = DbConnectionManager.GetString(r, "model"),
                WarrantyMonths = DbConnectionManager.GetInt(r, "warranty_months"),
                Size = DbConnectionManager.GetString(r, "size"),
                Color = DbConnectionManager.GetString(r, "color"),
                PartNumber = DbConnectionManager.GetString(r, "part_number"),
            });
        }

        if (doc is not null)
            doc.SubtotalAfterDiscount = Math.Round(Math.Max(0, doc.GrossTotal - doc.DiscountTotal), 2);
        return doc;
    }

    public async Task<List<SaleListRowDto>> GetSalesListAsync(string dateFrom = "", string dateTo = "", string paymentType = "", string search = "")
    {
        var list = new List<SaleListRowDto>();
        await using var conn = await _session.Db.OpenConnectionAsync();
        var conds = new List<string> { "i.store_id = @s" };
        if (!string.IsNullOrWhiteSpace(dateFrom)) conds.Add("LEFT(COALESCE(i.date::text, ''), 10) >= @df");
        if (!string.IsNullOrWhiteSpace(dateTo)) conds.Add("LEFT(COALESCE(i.date::text, ''), 10) <= @dt");
        if (!string.IsNullOrWhiteSpace(paymentType)) conds.Add("COALESCE(i.payment_type, 'cash') = @pt");
        if (!string.IsNullOrWhiteSpace(search)) conds.Add("(i.receipt_number ILIKE @q OR it.name ILIKE @q OR COALESCE(i.customer_name, c.name, '') ILIKE @q OR i.serial_number ILIKE @q)");

        await using var cmd = new NpgsqlCommand($@"
            SELECT i.id, i.date, COALESCE(i.receipt_number, i.id::text) AS receipt_number,
                   i.item_id, COALESCE(it.name, 'صنف') AS item_name,
                   i.quantity_sold, i.selling_price, i.total, COALESCE(i.discount, 0) AS discount,
                   COALESCE(i.tax_amount, 0) AS tax_amount, COALESCE(i.net_total, i.total) AS net_total,
                   COALESCE(i.payment_type, 'cash') AS payment_type,
                   COALESCE(i.wallet_name, '') AS wallet_name,
                   COALESCE(i.transfer_ref, '') AS transfer_ref,
                   COALESCE(NULLIF(i.customer_name, ''), c.name, 'عميل نقدي') AS customer_name,
                   COALESCE(i.serial_number, '') AS serial_number,
                   COALESCE(i.seller_username, '') AS seller_username
            FROM invoices i
            LEFT JOIN items it ON it.id = i.item_id
            LEFT JOIN customers c ON c.id = i.customer_id
            WHERE {string.Join(" AND ", conds)}
            ORDER BY i.id DESC LIMIT 400", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        if (!string.IsNullOrWhiteSpace(dateFrom)) cmd.Parameters.AddWithValue("@df", dateFrom);
        if (!string.IsNullOrWhiteSpace(dateTo)) cmd.Parameters.AddWithValue("@dt", dateTo);
        if (!string.IsNullOrWhiteSpace(paymentType)) cmd.Parameters.AddWithValue("@pt", paymentType);
        if (!string.IsNullOrWhiteSpace(search)) cmd.Parameters.AddWithValue("@q", $"%{search.Trim()}%");

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new SaleListRowDto(
                DbConnectionManager.GetInt(r, "id"),
                DbConnectionManager.GetString(r, "date"),
                DbConnectionManager.GetString(r, "receipt_number"),
                DbConnectionManager.GetNullableInt(r, "item_id"),
                DbConnectionManager.GetString(r, "item_name"),
                DbConnectionManager.GetDouble(r, "quantity_sold"),
                Math.Round(DbConnectionManager.GetDouble(r, "selling_price"), 2),
                Math.Round(DbConnectionManager.GetDouble(r, "total"), 2),
                Math.Round(DbConnectionManager.GetDouble(r, "discount"), 2),
                Math.Round(DbConnectionManager.GetDouble(r, "tax_amount"), 2),
                Math.Round(DbConnectionManager.GetDouble(r, "net_total"), 2),
                DbConnectionManager.GetString(r, "payment_type"),
                DbConnectionManager.GetString(r, "wallet_name"),
                DbConnectionManager.GetString(r, "transfer_ref"),
                DbConnectionManager.GetString(r, "customer_name"),
                DbConnectionManager.GetString(r, "serial_number"),
                DbConnectionManager.GetString(r, "seller_username")));
        }
        return list;
    }

    public Task EditSaleLineAsync(int saleId, double newQty, double newPrice) =>
        UpdateSaleLineAsync(saleId, newQty, newPrice);

    public async Task UpdateSaleLineAsync(int saleId, double newQty, double newPrice)
    {
        if (newQty <= 0 || newPrice <= 0)
            throw new InvalidOperationException("الكمية وسعر البيع يجب أن يكونا أكبر من صفر.");

        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            int storeId = _session.ActiveStoreId;
            double oldQty = 0, oldNet = 0;
            int? itemId = null, custId = null, whId = null;
            string pType = "cash", recNum = "";

            await using (var sel = new NpgsqlCommand("SELECT item_id, warehouse_id, quantity_sold, COALESCE(net_total, total), payment_type, customer_id, COALESCE(receipt_number, '') FROM invoices WHERE id = @id AND store_id = @s FOR UPDATE", conn, tx))
            {
                sel.Parameters.AddWithValue("@id", saleId);
                sel.Parameters.AddWithValue("@s", storeId);
                await using var r = await sel.ExecuteReaderAsync();
                if (!await r.ReadAsync()) throw new InvalidOperationException("الفاتورة غير موجودة.");
                itemId = r.IsDBNull(0) ? null : r.GetInt32(0);
                whId = r.IsDBNull(1) ? null : r.GetInt32(1);
                oldQty = r.GetDouble(2);
                oldNet = r.GetDouble(3);
                pType = r.IsDBNull(4) ? "cash" : r.GetString(4);
                custId = r.IsDBNull(5) ? null : r.GetInt32(5);
                recNum = r.GetString(6);
            }

            double qtyDiff = Math.Round(newQty - oldQty, 4);
            if (itemId is not null && Math.Abs(qtyDiff) > 1e-6)
            {
                await using (var itSel = new NpgsqlCommand("SELECT quantity FROM items WHERE id = @id AND store_id = @s FOR UPDATE", conn, tx))
                {
                    itSel.Parameters.AddWithValue("@id", itemId.Value);
                    itSel.Parameters.AddWithValue("@s", storeId);
                    double stock = Convert.ToDouble(await itSel.ExecuteScalarAsync());
                    if (qtyDiff > 0 && qtyDiff > stock + 1e-6)
                        throw new InvalidOperationException($"الكمية المتوفرة بالمخزون ({stock}) لا تكفي للزيادة المطلوبة.");
                }
                await using (var updIt = new NpgsqlCommand("UPDATE items SET quantity = GREATEST(0, quantity - @qd) WHERE id = @id AND store_id = @s", conn, tx))
                {
                    updIt.Parameters.AddWithValue("@qd", qtyDiff);
                    updIt.Parameters.AddWithValue("@id", itemId.Value);
                    updIt.Parameters.AddWithValue("@s", storeId);
                    await updIt.ExecuteNonQueryAsync();
                }
                if (whId is > 0)
                    await AccountingHelper.SyncWarehouseStockAsync(conn, tx, storeId, whId.Value, itemId.Value, -qtyDiff);
            }

            double newTotal = Math.Round(newQty * newPrice, 2);
            double newTax = _session.CurrentStore.TaxEnabled && _session.CurrentStore.TaxRate > 0
                ? Math.Round(newTotal * (_session.CurrentStore.TaxRate / 100.0), 2)
                : 0;
            double newNet = Math.Round(newTotal + newTax, 2);
            double amtDiff = Math.Round(newNet - oldNet, 2);

            await using (var updInv = new NpgsqlCommand(@"
                UPDATE invoices SET quantity_sold = @q, selling_price = @sp, total = @tot, discount = 0, tax_amount = @tax, net_total = @net
                WHERE id = @id AND store_id = @s", conn, tx))
            {
                updInv.Parameters.AddWithValue("@q", newQty);
                updInv.Parameters.AddWithValue("@sp", Math.Round(newPrice, 2));
                updInv.Parameters.AddWithValue("@tot", newTotal);
                updInv.Parameters.AddWithValue("@tax", newTax);
                updInv.Parameters.AddWithValue("@net", newNet);
                updInv.Parameters.AddWithValue("@id", saleId);
                updInv.Parameters.AddWithValue("@s", storeId);
                await updInv.ExecuteNonQueryAsync();
            }

            if (pType == "credit" && custId is not null && Math.Abs(amtDiff) > 0.005)
            {
                await using var updC = new NpgsqlCommand("UPDATE customers SET total_debt = GREATEST(0, COALESCE(total_debt, 0) + @d), updated_at = CURRENT_TIMESTAMP WHERE id = @cid AND store_id = @s", conn, tx);
                updC.Parameters.AddWithValue("@d", amtDiff);
                updC.Parameters.AddWithValue("@cid", custId.Value);
                updC.Parameters.AddWithValue("@s", storeId);
                await updC.ExecuteNonQueryAsync();
            }
            else if ((pType == "cash" || pType == "wallet") && !string.IsNullOrEmpty(recNum) && Math.Abs(amtDiff) > 0.005)
            {
                await using var updCf = new NpgsqlCommand("UPDATE cash_flow SET amount = GREATEST(0, amount + @d) WHERE store_id = @s AND type = 'IN' AND invoice_number = @rec", conn, tx);
                updCf.Parameters.AddWithValue("@d", amtDiff);
                updCf.Parameters.AddWithValue("@s", storeId);
                updCf.Parameters.AddWithValue("@rec", recNum);
                await updCf.ExecuteNonQueryAsync();
            }
        });
        await _session.LogActivityAsync("تعديل فاتورة", $"بند #{saleId} -> كمية {newQty} × سعر {newPrice:N2}");
    }

    public async Task DeleteSaleLineAsync(int saleId)
    {
        string recRef = "";
        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            int storeId = _session.ActiveStoreId;
            int? itemId = null, whId = null, custId = null;
            double qty = 0, effectiveAmt = 0, cogsAmt = 0;
            string pType = "cash", recNum = "";

            await using (var sel = new NpgsqlCommand("SELECT item_id, warehouse_id, quantity_sold, COALESCE(net_total, total), payment_type, customer_id, COALESCE(receipt_number, '') FROM invoices WHERE id = @id AND store_id = @s FOR UPDATE", conn, tx))
            {
                sel.Parameters.AddWithValue("@id", saleId);
                sel.Parameters.AddWithValue("@s", storeId);
                await using var r = await sel.ExecuteReaderAsync();
                if (!await r.ReadAsync()) throw new InvalidOperationException("الفاتورة غير موجودة.");
                itemId = r.IsDBNull(0) ? null : r.GetInt32(0);
                whId = r.IsDBNull(1) ? null : r.GetInt32(1);
                qty = r.GetDouble(2);
                effectiveAmt = Math.Round(r.GetDouble(3), 2);
                pType = r.IsDBNull(4) ? "cash" : r.GetString(4);
                custId = r.IsDBNull(5) ? null : r.GetInt32(5);
                recNum = r.GetString(6);
                recRef = string.IsNullOrEmpty(recNum) ? saleId.ToString() : recNum;
            }

            if (itemId is not null)
            {
                await using (var pCmd = new NpgsqlCommand("SELECT purchase_price FROM items WHERE id = @id AND store_id = @s FOR UPDATE", conn, tx))
                {
                    pCmd.Parameters.AddWithValue("@id", itemId.Value);
                    pCmd.Parameters.AddWithValue("@s", storeId);
                    var ppObj = await pCmd.ExecuteScalarAsync();
                    if (ppObj is not null && ppObj != DBNull.Value) cogsAmt = Math.Round(Convert.ToDouble(ppObj) * qty, 2);
                }
                await using (var upd = new NpgsqlCommand("UPDATE items SET quantity = quantity + @q WHERE id = @id AND store_id = @s", conn, tx))
                {
                    upd.Parameters.AddWithValue("@q", qty);
                    upd.Parameters.AddWithValue("@id", itemId.Value);
                    upd.Parameters.AddWithValue("@s", storeId);
                    await upd.ExecuteNonQueryAsync();
                }
                int resolvedWh = whId ?? await PostgresSchemaInitializer.EnsureStoreDefaultsAsync(conn, tx, storeId);
                await AccountingHelper.SyncWarehouseStockAsync(conn, tx, storeId, resolvedWh, itemId.Value, qty);
            }

            if (pType == "credit" && custId is not null)
            {
                await using var updC = new NpgsqlCommand("UPDATE customers SET total_debt = GREATEST(0, COALESCE(total_debt, 0) - @amt), updated_at = CURRENT_TIMESTAMP WHERE id = @cid AND store_id = @s", conn, tx);
                updC.Parameters.AddWithValue("@amt", effectiveAmt);
                updC.Parameters.AddWithValue("@cid", custId.Value);
                updC.Parameters.AddWithValue("@s", storeId);
                await updC.ExecuteNonQueryAsync();
            }
            else if (pType is "cash" or "wallet")
            {
                string cat = pType == "wallet" ? "مبيعات محفظة" : "مبيعات نقدية";
                await using var updCf = new NpgsqlCommand("UPDATE cash_flow SET amount = amount - @amt WHERE store_id = @s AND type = 'IN' AND category = @cat AND invoice_number = @rec", conn, tx);
                updCf.Parameters.AddWithValue("@amt", effectiveAmt);
                updCf.Parameters.AddWithValue("@s", storeId);
                updCf.Parameters.AddWithValue("@cat", cat);
                updCf.Parameters.AddWithValue("@rec", recRef);
                await updCf.ExecuteNonQueryAsync();

                await using var delZero = new NpgsqlCommand("DELETE FROM cash_flow WHERE store_id = @s AND type = 'IN' AND category = @cat AND invoice_number = @rec AND amount <= 0.001", conn, tx);
                delZero.Parameters.AddWithValue("@s", storeId);
                delZero.Parameters.AddWithValue("@cat", cat);
                delZero.Parameters.AddWithValue("@rec", recRef);
                await delZero.ExecuteNonQueryAsync();
            }

            string accRev = pType == "credit" ? "1101" : pType == "wallet" ? "1002" : pType == "employee_advance" ? "1105" : "1001";
            var revLines = new List<JournalLineInput>();
            if (effectiveAmt > 0.005)
            {
                revLines.Add(new() { Code = "4001", Debit = effectiveAmt, Memo = "عكس إيراد فاتورة محذوفة" });
                revLines.Add(new() { Code = accRev, Credit = effectiveAmt, Memo = "عكس تحصيل/ذمة" });
            }
            if (cogsAmt > 0.005)
            {
                revLines.Add(new() { Code = "1201", Debit = cogsAmt, Memo = "إرجاع بضاعة للمخزون" });
                revLines.Add(new() { Code = "5001", Credit = cogsAmt, Memo = "عكس تكلفة البضاعة" });
            }
            await AccountingHelper.RecordJournalEntryAsync(conn, tx, storeId, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                $"عكس قيد فاتورة محذوفة #{recRef}", revLines, "delete_sale", saleId.ToString(), _session.CurrentUser?.Username ?? "user");

            await using var del = new NpgsqlCommand("DELETE FROM invoices WHERE id = @id AND store_id = @s", conn, tx);
            del.Parameters.AddWithValue("@id", saleId);
            del.Parameters.AddWithValue("@s", storeId);
            await del.ExecuteNonQueryAsync();
        });
        await _session.LogActivityAsync("حذف فاتورة", $"فاتورة #{recRef}");
        await _session.LogAuditAsync("حذف فاتورة مبيعات", "المبيعات", recRef);
    }

    public async Task ReturnSaleLineAsync(int saleId, double returnQty, string reason)
    {
        if (returnQty <= 0) throw new InvalidOperationException("كمية الإرجاع يجب أن تكون أكبر من صفر.");
        string returnDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            int storeId = _session.ActiveStoreId;
            int? itemId = null, whId = null, custId = null;
            double oldQty = 0, sellPrice = 0, oldNet = 0;
            string pType = "cash", recNum = "", itemName = "صنف";

            await using (var sel = new NpgsqlCommand(@"
                SELECT i.item_id, i.warehouse_id, i.quantity_sold, i.selling_price, COALESCE(i.net_total, i.total),
                       COALESCE(i.payment_type, 'cash'), i.customer_id, COALESCE(i.receipt_number, ''), COALESCE(it.name, 'صنف')
                FROM invoices i LEFT JOIN items it ON it.id = i.item_id
                WHERE i.id = @id AND i.store_id = @s FOR UPDATE", conn, tx))
            {
                sel.Parameters.AddWithValue("@id", saleId);
                sel.Parameters.AddWithValue("@s", storeId);
                await using var r = await sel.ExecuteReaderAsync();
                if (!await r.ReadAsync()) throw new InvalidOperationException("بند الفاتورة غير موجود.");
                itemId = r.IsDBNull(0) ? null : r.GetInt32(0);
                whId = r.IsDBNull(1) ? null : r.GetInt32(1);
                oldQty = r.GetDouble(2);
                sellPrice = r.GetDouble(3);
                oldNet = r.GetDouble(4);
                pType = r.GetString(5);
                custId = r.IsDBNull(6) ? null : r.GetInt32(6);
                recNum = r.GetString(7);
                itemName = r.GetString(8);
            }

            if (returnQty > oldQty + 1e-6)
                throw new InvalidOperationException($"كمية الإرجاع ({returnQty}) أكبر من المباعة ({oldQty}).");

            double returnAmount = oldQty > 0 ? Math.Round(oldNet * (returnQty / oldQty), 2) : 0;
            double newQty = Math.Round(oldQty - returnQty, 4);
            double returnCogs = 0;

            if (itemId is not null)
            {
                await using (var pCmd = new NpgsqlCommand("SELECT purchase_price FROM items WHERE id = @id AND store_id = @s FOR UPDATE", conn, tx))
                {
                    pCmd.Parameters.AddWithValue("@id", itemId.Value);
                    pCmd.Parameters.AddWithValue("@s", storeId);
                    var pp = await pCmd.ExecuteScalarAsync();
                    if (pp is not null && pp != DBNull.Value) returnCogs = Math.Round(Convert.ToDouble(pp) * returnQty, 2);
                }
                await using (var updIt = new NpgsqlCommand("UPDATE items SET quantity = quantity + @q WHERE id = @id AND store_id = @s", conn, tx))
                {
                    updIt.Parameters.AddWithValue("@q", returnQty);
                    updIt.Parameters.AddWithValue("@id", itemId.Value);
                    updIt.Parameters.AddWithValue("@s", storeId);
                    await updIt.ExecuteNonQueryAsync();
                }
                int resolvedWh = whId ?? await PostgresSchemaInitializer.EnsureStoreDefaultsAsync(conn, tx, storeId);
                await AccountingHelper.SyncWarehouseStockAsync(conn, tx, storeId, resolvedWh, itemId.Value, returnQty);
            }

            await using (var insRet = new NpgsqlCommand(@"
                INSERT INTO returns_log (store_id, sale_id, item_name, return_quantity, return_amount, reason, return_date)
                VALUES (@s, @sid, @in, @rq, @ra, @rs, @rd)", conn, tx))
            {
                insRet.Parameters.AddWithValue("@s", storeId);
                insRet.Parameters.AddWithValue("@sid", saleId);
                insRet.Parameters.AddWithValue("@in", itemName);
                insRet.Parameters.AddWithValue("@rq", returnQty);
                insRet.Parameters.AddWithValue("@ra", returnAmount);
                insRet.Parameters.AddWithValue("@rs", reason ?? "");
                insRet.Parameters.AddWithValue("@rd", returnDate);
                await insRet.ExecuteNonQueryAsync();
            }

            if (pType == "credit" && custId is not null)
            {
                await using var updC = new NpgsqlCommand("UPDATE customers SET total_debt = GREATEST(0, COALESCE(total_debt, 0) - @amt), updated_at = CURRENT_TIMESTAMP WHERE id = @cid AND store_id = @s", conn, tx);
                updC.Parameters.AddWithValue("@amt", returnAmount);
                updC.Parameters.AddWithValue("@cid", custId.Value);
                updC.Parameters.AddWithValue("@s", storeId);
                await updC.ExecuteNonQueryAsync();
            }
            else if (pType is "cash" or "wallet")
            {
                string cfPm = pType == "wallet" ? "wallet" : "cash";
                await using var insCf = new NpgsqlCommand(@"
                    INSERT INTO cash_flow (store_id, date, type, category, amount, invoice_number, notes, payment_method)
                    VALUES (@s, @d, 'OUT', 'مرتجع مبيعات', @amt, @rec, @n, @pm)", conn, tx);
                insCf.Parameters.AddWithValue("@s", storeId);
                insCf.Parameters.AddWithValue("@d", returnDate);
                insCf.Parameters.AddWithValue("@amt", returnAmount);
                insCf.Parameters.AddWithValue("@rec", string.IsNullOrEmpty(recNum) ? saleId.ToString() : recNum);
                insCf.Parameters.AddWithValue("@n", $"مرتجع فاتورة رقم {(string.IsNullOrEmpty(recNum) ? saleId.ToString() : recNum)}: {reason}");
                insCf.Parameters.AddWithValue("@pm", cfPm);
                await insCf.ExecuteNonQueryAsync();
            }

            string retAcc = pType == "credit" ? "1101" : pType == "wallet" ? "1002" : pType == "employee_advance" ? "1105" : "1001";
            var retLines = new List<JournalLineInput>();
            if (returnAmount > 0.005)
            {
                retLines.Add(new() { Code = "4101", Debit = returnAmount, Memo = "مردودات مبيعات" });
                retLines.Add(new() { Code = retAcc, Credit = returnAmount, Memo = "رد قيمة المرتجع" });
            }
            if (returnCogs > 0.005)
            {
                retLines.Add(new() { Code = "1201", Debit = returnCogs, Memo = "إرجاع البضاعة للمخزون" });
                retLines.Add(new() { Code = "5001", Credit = returnCogs, Memo = "عكس تكلفة المرتجع" });
            }
            await AccountingHelper.RecordJournalEntryAsync(conn, tx, storeId, returnDate,
                $"قيد مرتجع مبيعات - فاتورة #{(string.IsNullOrEmpty(recNum) ? saleId.ToString() : recNum)}",
                retLines, "return_sale", saleId.ToString(), _session.CurrentUser?.Username ?? "user");

            if (newQty > 0.0001)
            {
                double newGross = Math.Round(newQty * sellPrice, 2);
                double newNet = Math.Max(0, Math.Round(oldNet - returnAmount, 2));
                double newDisc = Math.Max(0, Math.Round(newGross - newNet, 2));
                await using var updInv = new NpgsqlCommand("UPDATE invoices SET quantity_sold = @q, total = @tot, discount = @d, net_total = @net WHERE id = @id AND store_id = @s", conn, tx);
                updInv.Parameters.AddWithValue("@q", newQty);
                updInv.Parameters.AddWithValue("@tot", newGross);
                updInv.Parameters.AddWithValue("@d", newDisc);
                updInv.Parameters.AddWithValue("@net", newNet);
                updInv.Parameters.AddWithValue("@id", saleId);
                updInv.Parameters.AddWithValue("@s", storeId);
                await updInv.ExecuteNonQueryAsync();
            }
            else
            {
                await using var delInv = new NpgsqlCommand("DELETE FROM invoices WHERE id = @id AND store_id = @s", conn, tx);
                delInv.Parameters.AddWithValue("@id", saleId);
                delInv.Parameters.AddWithValue("@s", storeId);
                await delInv.ExecuteNonQueryAsync();
            }
        });

        await _session.LogActivityAsync("مرتجع مبيعات", $"بند #{saleId} - كمية {returnQty}");
    }

    public async Task<List<ReturnLogRowDto>> GetReturnsReportAsync(string dateFrom = "", string dateTo = "")
    {
        var list = new List<ReturnLogRowDto>();
        await using var conn = await _session.Db.OpenConnectionAsync();
        var conds = new List<string> { "store_id = @s" };
        if (!string.IsNullOrWhiteSpace(dateFrom)) conds.Add("LEFT(COALESCE(return_date, ''), 10) >= @df");
        if (!string.IsNullOrWhiteSpace(dateTo)) conds.Add("LEFT(COALESCE(return_date, ''), 10) <= @dt");

        await using var cmd = new NpgsqlCommand($@"
            SELECT id, COALESCE(sale_id, 0) AS sale_id, COALESCE(item_name, '') AS item_name,
                   COALESCE(return_quantity, 0) AS rq, COALESCE(return_amount, 0) AS ra,
                   COALESCE(reason, '') AS reason, COALESCE(return_date, '') AS rd
            FROM returns_log WHERE {string.Join(" AND ", conds)} ORDER BY id DESC LIMIT 300", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        if (!string.IsNullOrWhiteSpace(dateFrom)) cmd.Parameters.AddWithValue("@df", dateFrom);
        if (!string.IsNullOrWhiteSpace(dateTo)) cmd.Parameters.AddWithValue("@dt", dateTo);

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new ReturnLogRowDto(
                DbConnectionManager.GetInt(r, "id"),
                DbConnectionManager.GetInt(r, "sale_id"),
                DbConnectionManager.GetString(r, "item_name"),
                DbConnectionManager.GetDouble(r, "rq"),
                Math.Round(DbConnectionManager.GetDouble(r, "ra"), 2),
                DbConnectionManager.GetString(r, "reason"),
                DbConnectionManager.GetString(r, "rd")));
        }
        return list;
    }

    public async Task<DailyCloseSummaryDto> GetDailyCloseSummaryAsync()
    {
        int storeId = _session.ActiveStoreId;
        string today = DateTime.Now.ToString("yyyy-MM-dd");
        string todayPrefix = today + "%";
        await using var conn = await _session.Db.OpenConnectionAsync();

        int invCnt = 0, lowCnt = 0;
        double totS = 0, cashS = 0, walS = 0, crS = 0, advS = 0, estProf = 0;
        double cashDc = 0, walDc = 0, cashExp = 0, walExp = 0;

        await using (var invCmd = new NpgsqlCommand(@"
            SELECT COUNT(*) AS cnt,
                   COALESCE(SUM(COALESCE(i.net_total, i.total, 0)), 0) AS tot,
                   COALESCE(SUM(CASE WHEN COALESCE(i.payment_type, 'cash') = 'cash' THEN COALESCE(i.net_total, i.total, 0) ELSE 0 END), 0) AS cs,
                   COALESCE(SUM(CASE WHEN i.payment_type = 'wallet' THEN COALESCE(i.net_total, i.total, 0) ELSE 0 END), 0) AS ws,
                   COALESCE(SUM(CASE WHEN i.payment_type = 'credit' THEN COALESCE(i.net_total, i.total, 0) ELSE 0 END), 0) AS crs,
                   COALESCE(SUM(CASE WHEN i.payment_type = 'employee_advance' THEN COALESCE(i.net_total, i.total, 0) ELSE 0 END), 0) AS advs,
                   COALESCE(SUM(COALESCE(i.net_total, i.total, 0) - COALESCE(i.tax_amount, 0) - (COALESCE(i.quantity_sold, 0) * COALESCE(it.purchase_price, 0))), 0) AS prof
            FROM invoices i
            LEFT JOIN items it ON it.id = i.item_id AND it.store_id = @s
            WHERE i.store_id = @s AND COALESCE(i.date::text, '') LIKE @tp", conn))
        {
            invCmd.Parameters.AddWithValue("@s", storeId);
            invCmd.Parameters.AddWithValue("@tp", todayPrefix);
            await using var r = await invCmd.ExecuteReaderAsync();
            if (await r.ReadAsync())
            {
                invCnt = DbConnectionManager.GetInt(r, "cnt");
                totS = Math.Round(DbConnectionManager.GetDouble(r, "tot"), 2);
                cashS = Math.Round(DbConnectionManager.GetDouble(r, "cs"), 2);
                walS = Math.Round(DbConnectionManager.GetDouble(r, "ws"), 2);
                crS = Math.Round(DbConnectionManager.GetDouble(r, "crs"), 2);
                advS = Math.Round(DbConnectionManager.GetDouble(r, "advs"), 2);
                estProf = Math.Round(DbConnectionManager.GetDouble(r, "prof"), 2);
            }
        }

        await using (var cfCmd = new NpgsqlCommand(@"
            SELECT COALESCE(SUM(CASE WHEN type = 'IN' AND category IN ('تسديد دين', 'سداد ديون', 'سند قبض') AND COALESCE(payment_method, 'cash') <> 'wallet' THEN amount ELSE 0 END), 0) AS cdc,
                   COALESCE(SUM(CASE WHEN type = 'IN' AND category IN ('تسديد دين', 'سداد ديون', 'سند قبض') AND payment_method = 'wallet' THEN amount ELSE 0 END), 0) AS wdc,
                   COALESCE(SUM(CASE WHEN type = 'OUT' AND COALESCE(payment_method, 'cash') <> 'wallet' THEN amount ELSE 0 END), 0) AS cexp,
                   COALESCE(SUM(CASE WHEN type = 'OUT' AND payment_method = 'wallet' THEN amount ELSE 0 END), 0) AS wexp
            FROM cash_flow WHERE store_id = @s AND COALESCE(date::text, '') LIKE @tp", conn))
        {
            cfCmd.Parameters.AddWithValue("@s", storeId);
            cfCmd.Parameters.AddWithValue("@tp", todayPrefix);
            await using var r = await cfCmd.ExecuteReaderAsync();
            if (await r.ReadAsync())
            {
                cashDc = Math.Round(DbConnectionManager.GetDouble(r, "cdc"), 2);
                walDc = Math.Round(DbConnectionManager.GetDouble(r, "wdc"), 2);
                cashExp = Math.Round(DbConnectionManager.GetDouble(r, "cexp"), 2);
                walExp = Math.Round(DbConnectionManager.GetDouble(r, "wexp"), 2);
            }
        }

        int criticalCnt = 0;
        double invCost = 0, invSelling = 0;
        await using (var invValCmd = new NpgsqlCommand(@"
            SELECT COALESCE(SUM(GREATEST(quantity, 0) * COALESCE(purchase_price, 0)), 0) AS cost_val,
                   COALESCE(SUM(GREATEST(quantity, 0) * COALESCE(current_price, 0)), 0) AS sell_val,
                   COALESCE(SUM(CASE WHEN quantity <= 1 AND COALESCE(exclude_from_shortages, FALSE) = FALSE THEN 1 ELSE 0 END), 0) AS crit_cnt,
                   COALESCE(SUM(CASE WHEN quantity < 5 AND COALESCE(exclude_from_shortages, FALSE) = FALSE THEN 1 ELSE 0 END), 0) AS low_cnt
            FROM items WHERE store_id = @s", conn))
        {
            invValCmd.Parameters.AddWithValue("@s", storeId);
            await using var r = await invValCmd.ExecuteReaderAsync();
            if (await r.ReadAsync())
            {
                invCost = Math.Round(DbConnectionManager.GetDouble(r, "cost_val"), 2);
                invSelling = Math.Round(DbConnectionManager.GetDouble(r, "sell_val"), 2);
                criticalCnt = DbConnectionManager.GetInt(r, "crit_cnt");
                lowCnt = DbConnectionManager.GetInt(r, "low_cnt");
            }
        }
        double expInvProfit = Math.Round(invSelling - invCost, 2);

        string storeName = _session.CurrentStore.StoreName;
        string currency = _session.CurrentStore.Currency;
        string waText =
            $"تقرير الإقفال اليومي - {storeName}\n" +
            $"التاريخ: {today}\n" +
            $"عدد البنود المباعة: {invCnt}\n" +
            $"إجمالي المبيعات: {totS:N2} {currency}\n" +
            $"النقدي بالدرج: {cashS:N2} {currency}\n" +
            $"المحافظ والحوالات: {walS:N2} {currency}\n" +
            $"المبيعات الآجلة: {crS:N2} {currency}\n" +
            $"تحصيل الديون: {cashDc + walDc:N2} {currency}\n" +
            $"المنصرفات اليومية: {cashExp + walExp:N2} {currency}\n" +
            $"صافي الربح التقديري: {estProf:N2} {currency}\n" +
            $"أصناف منخفضة/نافدة: {lowCnt}";

        return new DailyCloseSummaryDto(
            today, storeName, currency, invCnt, totS, cashS, walS, crS, advS, estProf,
            cashDc, walDc, cashExp, walExp,
            Math.Round(cashS + cashDc - cashExp, 2),
            Math.Round(walS + walDc - walExp, 2),
            lowCnt, waText, invCost, invSelling, expInvProfit, criticalCnt);
    }

    public async Task<ReportsDataDto> GetFinancialReportsAsync(string dateFrom = "", string dateTo = "")
    {
        int storeId = _session.ActiveStoreId;
        await using var conn = await _session.Db.OpenConnectionAsync();

        var conds = new List<string> { "i.store_id = @s" };
        if (!string.IsNullOrWhiteSpace(dateFrom)) conds.Add("LEFT(COALESCE(i.date::text, ''), 10) >= @df");
        if (!string.IsNullOrWhiteSpace(dateTo)) conds.Add("LEFT(COALESCE(i.date::text, ''), 10) <= @dt");

        double totSales = 0, totCogs = 0, totDisc = 0, totTax = 0;
        var receipts = new HashSet<string>();
        var dayMap = new SortedDictionary<string, (double Rev, double Prof)>();
        var itemMap = new Dictionary<string, (double Qty, double Rev, double Prof)>();
        var payMap = new Dictionary<string, double>();

        await using (var cmd = new NpgsqlCommand($@"
            SELECT LEFT(COALESCE(i.date::text, ''), 10) AS day,
                   COALESCE(i.receipt_number, i.id::text) AS rec,
                   COALESCE(it.name, 'صنف') AS item_name,
                   COALESCE(i.quantity_sold, 0) AS qty,
                   COALESCE(i.net_total, i.total, 0) AS net,
                   COALESCE(i.discount, 0) AS disc,
                   COALESCE(i.tax_amount, 0) AS tax,
                   COALESCE(it.purchase_price, 0) AS pp,
                   COALESCE(i.payment_type, 'cash') AS pt
            FROM invoices i
            LEFT JOIN items it ON it.id = i.item_id AND it.store_id = @s
            WHERE {string.Join(" AND ", conds)}
            ORDER BY i.id DESC", conn))
        {
            cmd.Parameters.AddWithValue("@s", storeId);
            if (!string.IsNullOrWhiteSpace(dateFrom)) cmd.Parameters.AddWithValue("@df", dateFrom);
            if (!string.IsNullOrWhiteSpace(dateTo)) cmd.Parameters.AddWithValue("@dt", dateTo);

            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                string day = DbConnectionManager.GetString(r, "day");
                string rec = DbConnectionManager.GetString(r, "rec");
                string iName = DbConnectionManager.GetString(r, "item_name");
                double qty = DbConnectionManager.GetDouble(r, "qty");
                double net = DbConnectionManager.GetDouble(r, "net");
                double disc = DbConnectionManager.GetDouble(r, "disc");
                double tax = DbConnectionManager.GetDouble(r, "tax");
                double cogs = qty * DbConnectionManager.GetDouble(r, "pp");
                string pt = DbConnectionManager.GetString(r, "pt", "cash");
                double revExTax = Math.Max(0, net - tax);
                double prof = revExTax - cogs;

                receipts.Add(rec);
                totSales += net;
                totCogs += cogs;
                totDisc += disc;
                totTax += tax;

                if (!string.IsNullOrEmpty(day))
                {
                    var cur = dayMap.GetValueOrDefault(day);
                    dayMap[day] = (cur.Rev + net, cur.Prof + prof);
                }

                var ic = itemMap.GetValueOrDefault(iName);
                itemMap[iName] = (ic.Qty + qty, ic.Rev + net, ic.Prof + prof);
                payMap[pt] = payMap.GetValueOrDefault(pt) + net;
            }
        }

        var cfConds = new List<string> { "store_id = @s", "type = 'OUT'", "category NOT IN ('شراء بضاعة', 'مشتريات بضاعة', 'سداد ديون موردين', 'سداد ديون', 'مرتجع مبيعات')" };
        if (!string.IsNullOrWhiteSpace(dateFrom)) cfConds.Add("LEFT(COALESCE(date::text, ''), 10) >= @df");
        if (!string.IsNullOrWhiteSpace(dateTo)) cfConds.Add("LEFT(COALESCE(date::text, ''), 10) <= @dt");

        double opExp = 0;
        await using (var cfCmd = new NpgsqlCommand($"SELECT COALESCE(SUM(amount), 0) FROM cash_flow WHERE {string.Join(" AND ", cfConds)}", conn))
        {
            cfCmd.Parameters.AddWithValue("@s", storeId);
            if (!string.IsNullOrWhiteSpace(dateFrom)) cfCmd.Parameters.AddWithValue("@df", dateFrom);
            if (!string.IsNullOrWhiteSpace(dateTo)) cfCmd.Parameters.AddWithValue("@dt", dateTo);
            opExp = Math.Round(Convert.ToDouble(await cfCmd.ExecuteScalarAsync()), 2);
        }

        double grossProfit = Math.Round((totSales - totTax) - totCogs, 2);
        double netProfit = Math.Round(grossProfit - opExp, 2);

        return new ReportsDataDto(
            Math.Round(totSales, 2),
            Math.Round(totCogs, 2),
            grossProfit,
            opExp,
            netProfit,
            Math.Round(totDisc, 2),
            Math.Round(totTax, 2),
            receipts.Count,
            dayMap.Select(kv => (kv.Key, Math.Round(kv.Value.Rev, 2), Math.Round(kv.Value.Prof, 2))).TakeLast(31).ToList(),
            itemMap.OrderByDescending(kv => kv.Value.Rev).Take(15).Select(kv => (kv.Key, Math.Round(kv.Value.Qty, 2), Math.Round(kv.Value.Rev, 2), Math.Round(kv.Value.Prof, 2))).ToList(),
            payMap.Select(kv => (kv.Key, Math.Round(kv.Value, 2))).ToList());
    }
}
