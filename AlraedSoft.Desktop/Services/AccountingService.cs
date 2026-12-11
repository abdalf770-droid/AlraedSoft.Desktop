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

public static class AccountingHelper
{
    public static readonly HashSet<string> UndoableCashFlowCategories = new(StringComparer.Ordinal)
    {
        "شراء بضاعة", "مشتريات بضاعة", "مصاريف تشغيل", "مصاريف تشغيلية",
        "سداد ديون موردين", "سداد ديون", "مسحوبات شخصية", "إيداع إضافي", "تسديد دين", "أخرى"
    };

    public static string ResolveCashFlowCounterAccount(string typeOp, string category)
    {
        if (typeOp == "IN")
        {
            if (category == "إيداع إضافي") return "3001";
            if (category == "تسديد دين") return "1101";
            return "4301";
        }

        if (category is "شراء بضاعة" or "مشتريات بضاعة") return "1201";
        if (category is "سداد ديون موردين" or "سداد ديون") return "2001";
        if (category == "مسحوبات شخصية") return "3101";
        return "5101";
    }

    public static List<JournalLineInput> BuildCashFlowJournalLines(
        string typeOp, string category, double amount, string notes = "", string paymentMethod = "cash")
    {
        string cashOrWallet = paymentMethod == "wallet" ? "1002" : "1001";
        string counterCode = ResolveCashFlowCounterAccount(typeOp, category);
        if (typeOp == "IN")
        {
            return new List<JournalLineInput>
            {
                new() { Code = cashOrWallet, Debit = amount, Memo = category },
                new() { Code = counterCode, Credit = amount, Memo = string.IsNullOrWhiteSpace(notes) ? category : notes },
            };
        }
        return new List<JournalLineInput>
        {
            new() { Code = counterCode, Debit = amount, Memo = string.IsNullOrWhiteSpace(notes) ? category : notes },
            new() { Code = cashOrWallet, Credit = amount, Memo = category },
        };
    }

    public static async Task SyncWarehouseStockAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, int storeId, int warehouseId, int itemId, double deltaQty)
    {
        if (itemId <= 0 || warehouseId <= 0) return;

        int? existingId = null;
        double currentQty = 0;
        await using (var sel = new NpgsqlCommand(
            "SELECT id, quantity FROM warehouse_stock WHERE store_id = @s AND warehouse_id = @w AND item_id = @i FOR UPDATE",
            conn, tx))
        {
            sel.Parameters.AddWithValue("@s", storeId);
            sel.Parameters.AddWithValue("@w", warehouseId);
            sel.Parameters.AddWithValue("@i", itemId);
            await using var r = await sel.ExecuteReaderAsync();
            if (await r.ReadAsync())
            {
                existingId = r.GetInt32(0);
                currentQty = r.IsDBNull(1) ? 0 : r.GetDouble(1);
            }
        }

        if (existingId is not null)
        {
            double newQty = Math.Round(Math.Max(0.0, currentQty + deltaQty), 4);
            await using var upd = new NpgsqlCommand(
                "UPDATE warehouse_stock SET quantity = @q, updated_at = CURRENT_TIMESTAMP WHERE id = @id", conn, tx);
            upd.Parameters.AddWithValue("@q", newQty);
            upd.Parameters.AddWithValue("@id", existingId.Value);
            await upd.ExecuteNonQueryAsync();
            return;
        }

        bool isMain = false;
        await using (var whCmd = new NpgsqlCommand("SELECT is_main FROM warehouses WHERE id = @w AND store_id = @s", conn, tx))
        {
            whCmd.Parameters.AddWithValue("@w", warehouseId);
            whCmd.Parameters.AddWithValue("@s", storeId);
            var obj = await whCmd.ExecuteScalarAsync();
            if (obj is bool b) isMain = b;
        }

        double baseQty = 0;
        if (isMain)
        {
            await using var itCmd = new NpgsqlCommand("SELECT COALESCE(quantity, 0) FROM items WHERE id = @i AND store_id = @s", conn, tx);
            itCmd.Parameters.AddWithValue("@i", itemId);
            itCmd.Parameters.AddWithValue("@s", storeId);
            var qObj = await itCmd.ExecuteScalarAsync();
            baseQty = qObj is null || qObj == DBNull.Value ? 0 : Convert.ToDouble(qObj);
        }
        else
        {
            baseQty = Math.Max(0.0, deltaQty);
        }

        await using var ins = new NpgsqlCommand(@"
            INSERT INTO warehouse_stock (store_id, warehouse_id, item_id, quantity)
            VALUES (@s, @w, @i, @q)
            ON CONFLICT (warehouse_id, item_id)
            DO UPDATE SET quantity = GREATEST(0, EXCLUDED.quantity), updated_at = CURRENT_TIMESTAMP", conn, tx);
        ins.Parameters.AddWithValue("@s", storeId);
        ins.Parameters.AddWithValue("@w", warehouseId);
        ins.Parameters.AddWithValue("@i", itemId);
        ins.Parameters.AddWithValue("@q", Math.Round(Math.Max(0.0, baseQty), 4));
        await ins.ExecuteNonQueryAsync();
    }

    public static async Task RefreshItemEarliestExpiryAsync(NpgsqlConnection conn, NpgsqlTransaction tx, int storeId, int itemId)
    {
        DateTime? minExp = null;
        await using (var cmd = new NpgsqlCommand(@"
            SELECT MIN(expiry_date) FROM item_batches
            WHERE store_id = @s AND item_id = @i AND quantity > 0 AND expiry_date IS NOT NULL", conn, tx))
        {
            cmd.Parameters.AddWithValue("@s", storeId);
            cmd.Parameters.AddWithValue("@i", itemId);
            var val = await cmd.ExecuteScalarAsync();
            if (val is DateTime dt) minExp = dt;
            else if (val is DateOnly d) minExp = d.ToDateTime(TimeOnly.MinValue);
        }

        if (minExp is not null)
        {
            await using var upd = new NpgsqlCommand("UPDATE items SET expiry_date = @e WHERE id = @i AND store_id = @s", conn, tx);
            upd.Parameters.AddWithValue("@e", minExp.Value.Date);
            upd.Parameters.AddWithValue("@i", itemId);
            upd.Parameters.AddWithValue("@s", storeId);
            await upd.ExecuteNonQueryAsync();
        }
    }

    public static async Task SyncItemBatchOnStockInAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, int storeId, int itemId, int? warehouseId,
        double qty, double purchasePrice, DateTime? expiryDate, string batchCode = "")
    {
        double qtyVal = Math.Round(qty, 4);
        if (itemId <= 0 || qtyVal <= 0 || expiryDate is null) return;

        int? existingId = null;
        await using (var sel = new NpgsqlCommand(@"
            SELECT id FROM item_batches
            WHERE store_id = @s AND item_id = @i AND warehouse_id IS NOT DISTINCT FROM @w AND expiry_date = @e
            ORDER BY id ASC LIMIT 1 FOR UPDATE", conn, tx))
        {
            sel.Parameters.AddWithValue("@s", storeId);
            sel.Parameters.AddWithValue("@i", itemId);
            sel.Parameters.AddWithValue("@w", (object?)warehouseId ?? DBNull.Value);
            sel.Parameters.AddWithValue("@e", expiryDate.Value.Date);
            var obj = await sel.ExecuteScalarAsync();
            if (obj is not null && obj != DBNull.Value) existingId = Convert.ToInt32(obj);
        }

        if (existingId is not null)
        {
            await using var upd = new NpgsqlCommand(@"
                UPDATE item_batches
                SET quantity = ROUND((quantity + @q)::numeric, 4)::real, purchase_price = @pp
                WHERE id = @id", conn, tx);
            upd.Parameters.AddWithValue("@q", qtyVal);
            upd.Parameters.AddWithValue("@pp", Math.Round(purchasePrice, 2));
            upd.Parameters.AddWithValue("@id", existingId.Value);
            await upd.ExecuteNonQueryAsync();
        }
        else
        {
            string codeClean = string.IsNullOrWhiteSpace(batchCode) ? $"B-{DateTime.Now:yyyyMMdd}" : batchCode.Trim();
            if (codeClean.Length > 40) codeClean = codeClean[..40];
            await using var ins = new NpgsqlCommand(@"
                INSERT INTO item_batches (store_id, item_id, warehouse_id, batch_code, expiry_date, quantity, purchase_price)
                VALUES (@s, @i, @w, @bc, @e, @q, @pp)", conn, tx);
            ins.Parameters.AddWithValue("@s", storeId);
            ins.Parameters.AddWithValue("@i", itemId);
            ins.Parameters.AddWithValue("@w", (object?)warehouseId ?? DBNull.Value);
            ins.Parameters.AddWithValue("@bc", codeClean);
            ins.Parameters.AddWithValue("@e", expiryDate.Value.Date);
            ins.Parameters.AddWithValue("@q", qtyVal);
            ins.Parameters.AddWithValue("@pp", Math.Round(purchasePrice, 2));
            await ins.ExecuteNonQueryAsync();
        }

        await RefreshItemEarliestExpiryAsync(conn, tx, storeId, itemId);
    }

    public static async Task ConsumeFefoBatchesOnSaleAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, int storeId, int itemId, string itemName,
        int? warehouseId, double qtyNeeded, bool enableExpiry, DateTime? itemExpiryDate)
    {
        double needed = Math.Round(qtyNeeded, 4);
        if (needed <= 0) return;

        var batches = new List<(int Id, DateTime? ExpiryDate, double Quantity)>();
        await using (var cmd = new NpgsqlCommand(@"
            SELECT id, expiry_date, quantity
            FROM item_batches
            WHERE store_id = @s AND item_id = @i AND quantity > 0
            ORDER BY (expiry_date IS NULL) ASC, expiry_date ASC, (warehouse_id = @w) DESC, id ASC
            FOR UPDATE", conn, tx))
        {
            cmd.Parameters.AddWithValue("@s", storeId);
            cmd.Parameters.AddWithValue("@i", itemId);
            cmd.Parameters.AddWithValue("@w", (object?)warehouseId ?? DBNull.Value);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                DateTime? exp = null;
                if (!r.IsDBNull(1))
                {
                    var v = r.GetValue(1);
                    if (v is DateTime dt) exp = dt.Date;
                    else if (v is DateOnly d) exp = d.ToDateTime(TimeOnly.MinValue);
                }
                batches.Add((r.GetInt32(0), exp, r.GetDouble(2)));
            }
        }

        var today = DateTime.Today;
        if (enableExpiry)
        {
            if (batches.Count > 0)
            {
                double validQty = batches.Where(b => b.ExpiryDate is null || b.ExpiryDate >= today).Sum(b => b.Quantity);
                double expiredQty = batches.Where(b => b.ExpiryDate is not null && b.ExpiryDate < today).Sum(b => b.Quantity);
                if (validQty + 1e-6 < needed && expiredQty > 0)
                {
                    throw new InvalidOperationException(
                        $"تنبيه الصلاحية (FEFO): الصنف \"{itemName}\" يحتوي على كمية منتهية الصلاحية ({expiredQty}) ولا تتوفر دفعة صالحة تكفي ({validQty}). قم بإتلاف المنتهي من شاشة التالف أولاً.");
                }
            }
            else if (itemExpiryDate is not null && itemExpiryDate.Value.Date < today)
            {
                throw new InvalidOperationException(
                    $"تنبيه الصلاحية: الصنف \"{itemName}\" منتهي الصلاحية بتاريخ {itemExpiryDate.Value:yyyy-MM-dd}، لا يمكن بيعه. قم بترحيله إلى شاشة التالف وإتلافه.");
            }
        }

        if (batches.Count == 0) return;

        double remaining = needed;
        var ordered = enableExpiry
            ? batches.Where(b => b.ExpiryDate is null || b.ExpiryDate >= today).ToList()
            : batches;

        foreach (var b in ordered)
        {
            if (remaining <= 1e-6) break;
            double take = Math.Min(b.Quantity, remaining);
            if (take > 0)
            {
                double newQty = Math.Round(Math.Max(0.0, b.Quantity - take), 4);
                await using var upd = new NpgsqlCommand("UPDATE item_batches SET quantity = @q WHERE id = @id", conn, tx);
                upd.Parameters.AddWithValue("@q", newQty);
                upd.Parameters.AddWithValue("@id", b.Id);
                await upd.ExecuteNonQueryAsync();
                remaining = Math.Round(remaining - take, 4);
            }
        }

        await RefreshItemEarliestExpiryAsync(conn, tx, storeId, itemId);
    }

    public static async Task<int?> RecordJournalEntryAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, int storeId, string entryDate,
        string description, List<JournalLineInput> lines, string referenceType = "",
        string referenceId = "", string username = "system")
    {
        if (lines is null || lines.Count == 0) return null;

        var cleaned = new List<JournalLineInput>();
        foreach (var l in lines)
        {
            string code = (l.Code ?? "").Trim();
            double debit = Math.Round(l.Debit, 2);
            double credit = Math.Round(l.Credit, 2);
            if (string.IsNullOrEmpty(code) || (debit <= 0.005 && credit <= 0.005)) continue;
            cleaned.Add(new JournalLineInput { Code = code, Debit = debit, Credit = credit, Memo = l.Memo ?? "" });
        }
        if (cleaned.Count == 0) return null;

        double totalDebit = Math.Round(cleaned.Sum(x => x.Debit), 2);
        double totalCredit = Math.Round(cleaned.Sum(x => x.Credit), 2);
        double diff = Math.Round(totalDebit - totalCredit, 2);
        if (Math.Abs(diff) > 0.02) return null;
        if (Math.Abs(diff) > 0)
        {
            for (int i = cleaned.Count - 1; i >= 0; i--)
            {
                if (cleaned[i].Credit > 0)
                {
                    cleaned[i].Credit = Math.Round(Math.Max(0.0, cleaned[i].Credit + diff), 2);
                    break;
                }
            }
        }

        await PostgresSchemaInitializer.EnsureStoreDefaultsAsync(conn, tx, storeId);
        var accountMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        await using (var accCmd = new NpgsqlCommand("SELECT id, code FROM accounts WHERE store_id = @s", conn, tx))
        {
            accCmd.Parameters.AddWithValue("@s", storeId);
            await using var r = await accCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                accountMap[r.GetString(1)] = r.GetInt32(0);
        }

        int entryId;
        await using (var insJe = new NpgsqlCommand(@"
            INSERT INTO journal_entries (store_id, entry_date, description, reference_type, reference_id, username)
            VALUES (@s, @ed, @d, @rt, @ri, @u) RETURNING id", conn, tx))
        {
            insJe.Parameters.AddWithValue("@s", storeId);
            insJe.Parameters.AddWithValue("@ed", entryDate);
            insJe.Parameters.AddWithValue("@d", description);
            insJe.Parameters.AddWithValue("@rt", referenceType);
            insJe.Parameters.AddWithValue("@ri", referenceId);
            insJe.Parameters.AddWithValue("@u", string.IsNullOrWhiteSpace(username) ? "system" : username);
            entryId = Convert.ToInt32(await insJe.ExecuteScalarAsync());
        }

        foreach (var l in cleaned)
        {
            if (!accountMap.TryGetValue(l.Code, out int accId)) continue;
            await using var insLine = new NpgsqlCommand(@"
                INSERT INTO journal_entry_lines (entry_id, store_id, account_id, account_code, debit, credit, memo)
                VALUES (@eid, @s, @aid, @ac, @db, @cr, @m)", conn, tx);
            insLine.Parameters.AddWithValue("@eid", entryId);
            insLine.Parameters.AddWithValue("@s", storeId);
            insLine.Parameters.AddWithValue("@aid", accId);
            insLine.Parameters.AddWithValue("@ac", l.Code);
            insLine.Parameters.AddWithValue("@db", l.Debit);
            insLine.Parameters.AddWithValue("@cr", l.Credit);
            insLine.Parameters.AddWithValue("@m", l.Memo);
            await insLine.ExecuteNonQueryAsync();
        }
        return entryId;
    }
}

public sealed record AccountBalanceDto(int Id, string Code, string Name, string AccountType, bool IsSystem, double TotalDebit, double TotalCredit, double NetBalance);
public sealed record JournalLineViewDto(string AccountCode, string AccountName, double Debit, double Credit, string Memo);
public sealed record JournalEntryViewDto(int Id, string EntryDate, string Description, string ReferenceType, string ReferenceId, string Username, List<JournalLineViewDto> Lines);
public sealed record TrialBalanceRowDto(string Code, string Name, string AccountType, double MoveDebit, double MoveCredit, double CloseDebit, double CloseCredit);
public sealed record TrialBalanceResultDto(List<TrialBalanceRowDto> Rows, double SumMoveDebit, double SumMoveCredit, double SumCloseDebit, double SumCloseCredit, bool IsBalanced);
public sealed record StatementLineDto(string Code, string Name, double Amount);
public sealed record IncomeStatementDto(List<StatementLineDto> Revenues, List<StatementLineDto> Expenses, double TotalRevenue, double TotalExpense, double NetProfit);
public sealed record BalanceSheetDto(List<StatementLineDto> Assets, List<StatementLineDto> Liabilities, List<StatementLineDto> Equity, double CurrentNetProfit, double TotalAssets, double TotalLiabilitiesEquity);
public sealed record LedgerLineDto(int EntryId, string EntryDate, string Description, string ReferenceType, string ReferenceId, string Memo, double Debit, double Credit, double RunningBalance);
public sealed record GeneralLedgerDto(List<AccountBalanceDto> Accounts, string SelectedCode, string SelectedName, double OpeningBalance, List<LedgerLineDto> Lines, double ClosingBalance);
public sealed record AgingRowDto(int EntityId, string Name, string Phone, double B0_30, double B31_60, double B61_90, double B90Plus, double Total);
public sealed record AgingSummaryDto(List<AgingRowDto> Rows, double Sum0_30, double Sum31_60, double Sum61_90, double Sum90Plus, double Total);
public sealed record CashFlowRowDto(int Id, string Date, string Type, string Category, double Amount, string InvoiceNumber, string Notes, string PaymentMethod, string WalletName, string TransferRef, bool Undoable);
public sealed record RecurringExpenseDto(int Id, string Title, string Category, double DefaultAmount, int DueDay, string Notes, string LastPaidMonth);
public sealed record CashFlowDashboardDto(double SafeBalance, double WalletBalance, double TodayDrawerIn, double TodayDrawerOut, double TodayWalletIn, double TodayWalletOut, double RangeIn, double RangeOut, double RangeNet, List<CashFlowRowDto> Transactions, List<RecurringExpenseDto> Recurring);
public sealed record CashShiftDto(int Id, string CashierUsername, string WarehouseName, double OpeningBalance, double ExpectedCash, double ActualCash, double Variance, string Status, string Notes, string OpenedAt, string ClosedAt, string ClosedBy);
public sealed record ShiftsDashboardDto(CashShiftDto? OpenShift, double LiveCashIn, double LiveCashOut, double LiveExpectedCash, double LiveWalletNet, List<CashShiftDto> PastShifts);

public sealed class AccountingService
{
    private readonly SessionContext _session;

    public AccountingService(SessionContext session)
    {
        _session = session;
    }

    public async Task<List<AccountBalanceDto>> GetAccountsAsync()
    {
        var list = new List<AccountBalanceDto>();
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(@"
            SELECT a.id, a.code, a.name, a.account_type, COALESCE(a.is_system, FALSE) AS is_system,
                   COALESCE(SUM(jl.debit), 0) AS total_debit,
                   COALESCE(SUM(jl.credit), 0) AS total_credit
            FROM accounts a
            LEFT JOIN journal_entry_lines jl ON jl.account_id = a.id AND jl.store_id = a.store_id
            WHERE a.store_id = @s
            GROUP BY a.id, a.code, a.name, a.account_type, a.is_system
            ORDER BY a.code ASC", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            double d = Math.Round(DbConnectionManager.GetDouble(r, "total_debit"), 2);
            double c = Math.Round(DbConnectionManager.GetDouble(r, "total_credit"), 2);
            string type = DbConnectionManager.GetString(r, "account_type");
            double net = type is "asset" or "expense" ? Math.Round(d - c, 2) : Math.Round(c - d, 2);
            list.Add(new AccountBalanceDto(
                DbConnectionManager.GetInt(r, "id"),
                DbConnectionManager.GetString(r, "code"),
                DbConnectionManager.GetString(r, "name"),
                type,
                DbConnectionManager.GetBool(r, "is_system"),
                d, c, net));
        }
        return list;
    }

    public async Task AddAccountAsync(string code, string name, string accountType)
    {
        code = (code ?? "").Trim();
        name = (name ?? "").Trim();
        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(name))
            throw new InvalidOperationException("أدخل رمز الحساب واسمه.");
        if (accountType is not ("asset" or "liability" or "equity" or "revenue" or "expense"))
            throw new InvalidOperationException("نوع الحساب غير صحيح.");

        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            await using var dup = new NpgsqlCommand("SELECT 1 FROM accounts WHERE store_id = @s AND code = @c", conn, tx);
            dup.Parameters.AddWithValue("@s", _session.ActiveStoreId);
            dup.Parameters.AddWithValue("@c", code);
            if (await dup.ExecuteScalarAsync() is not null)
                throw new InvalidOperationException($"يوجد حساب مسبقاً بالرمز {code}.");

            await using var ins = new NpgsqlCommand(@"
                INSERT INTO accounts (store_id, code, name, account_type, is_system)
                VALUES (@s, @c, @n, @t, FALSE)", conn, tx);
            ins.Parameters.AddWithValue("@s", _session.ActiveStoreId);
            ins.Parameters.AddWithValue("@c", code);
            ins.Parameters.AddWithValue("@n", name);
            ins.Parameters.AddWithValue("@t", accountType);
            await ins.ExecuteNonQueryAsync();
        });
        await _session.LogActivityAsync("إضافة حساب محاسبي", $"{code} - {name}");
    }

    public async Task<List<JournalEntryViewDto>> GetJournalEntriesAsync(string dateFrom = "", string dateTo = "", string search = "")
    {
        var entries = new List<JournalEntryViewDto>();
        await using var conn = await _session.Db.OpenConnectionAsync();

        var conds = new List<string> { "je.store_id = @s" };
        if (!string.IsNullOrWhiteSpace(dateFrom)) conds.Add("LEFT(je.entry_date, 10) >= @df");
        if (!string.IsNullOrWhiteSpace(dateTo)) conds.Add("LEFT(je.entry_date, 10) <= @dt");
        if (!string.IsNullOrWhiteSpace(search)) conds.Add("(je.description ILIKE @q OR je.reference_id ILIKE @q)");

        await using (var cmd = new NpgsqlCommand($@"
            SELECT id, entry_date, description, COALESCE(reference_type, '') AS reference_type,
                   COALESCE(reference_id, '') AS reference_id, COALESCE(username, '') AS username
            FROM journal_entries je
            WHERE {string.Join(" AND ", conds)}
            ORDER BY je.id DESC LIMIT 200", conn))
        {
            cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
            if (!string.IsNullOrWhiteSpace(dateFrom)) cmd.Parameters.AddWithValue("@df", dateFrom);
            if (!string.IsNullOrWhiteSpace(dateTo)) cmd.Parameters.AddWithValue("@dt", dateTo);
            if (!string.IsNullOrWhiteSpace(search)) cmd.Parameters.AddWithValue("@q", $"%{search.Trim()}%");

            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                entries.Add(new JournalEntryViewDto(
                    DbConnectionManager.GetInt(r, "id"),
                    DbConnectionManager.GetString(r, "entry_date"),
                    DbConnectionManager.GetString(r, "description"),
                    DbConnectionManager.GetString(r, "reference_type"),
                    DbConnectionManager.GetString(r, "reference_id"),
                    DbConnectionManager.GetString(r, "username"),
                    new List<JournalLineViewDto>()));
            }
        }

        if (entries.Count == 0) return entries;

        var entryMap = entries.ToDictionary(e => e.Id);
        var ids = entries.Select(e => e.Id).ToArray();
        await using (var lineCmd = new NpgsqlCommand(@"
            SELECT jl.entry_id, jl.account_code, COALESCE(a.name, jl.account_code) AS account_name,
                   jl.debit, jl.credit, COALESCE(jl.memo, '') AS memo
            FROM journal_entry_lines jl
            LEFT JOIN accounts a ON a.id = jl.account_id
            WHERE jl.store_id = @s AND jl.entry_id = ANY(@ids)
            ORDER BY jl.id ASC", conn))
        {
            lineCmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
            lineCmd.Parameters.AddWithValue("@ids", ids);
            await using var r = await lineCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                int eid = DbConnectionManager.GetInt(r, "entry_id");
                if (entryMap.TryGetValue(eid, out var je))
                {
                    je.Lines.Add(new JournalLineViewDto(
                        DbConnectionManager.GetString(r, "account_code"),
                        DbConnectionManager.GetString(r, "account_name"),
                        Math.Round(DbConnectionManager.GetDouble(r, "debit"), 2),
                        Math.Round(DbConnectionManager.GetDouble(r, "credit"), 2),
                        DbConnectionManager.GetString(r, "memo")));
                }
            }
        }
        return entries;
    }

    public async Task<int> AddManualJournalEntryAsync(string entryDate, string description, List<JournalLineInput> lines)
    {
        description = (description ?? "").Trim();
        if (string.IsNullOrEmpty(description))
            throw new InvalidOperationException("أدخل بيان القيد المحاسبي.");

        string dt = string.IsNullOrWhiteSpace(entryDate) ? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") : entryDate.Trim();
        if (dt.Length == 10) dt += " " + DateTime.Now.ToString("HH:mm:ss");

        var validLines = new List<JournalLineInput>();
        double totalD = 0, totalC = 0;
        foreach (var l in lines)
        {
            string c = (l.Code ?? "").Trim();
            double d = Math.Round(l.Debit, 2);
            double cr = Math.Round(l.Credit, 2);
            if (string.IsNullOrEmpty(c) || (d <= 0 && cr <= 0)) continue;
            if (d < 0 || cr < 0) throw new InvalidOperationException("لا يمكن أن تكون القيم سالبة.");
            if (d > 0 && cr > 0) throw new InvalidOperationException("السطر الواحد يجب أن يحتوي على مدين أو دائن فقط.");
            totalD = Math.Round(totalD + d, 2);
            totalC = Math.Round(totalC + cr, 2);
            validLines.Add(new JournalLineInput
            {
                Code = c, Debit = d, Credit = cr,
                Memo = string.IsNullOrWhiteSpace(l.Memo) ? description : l.Memo.Trim()
            });
        }

        if (validLines.Count < 2)
            throw new InvalidOperationException("يجب أن يتكون القيد من طرفين (سطرين) على الأقل.");
        if (Math.Abs(totalD - totalC) > 0.01 || totalD <= 0)
            throw new InvalidOperationException($"القيد غير متوازن: المدين ({totalD:N2}) لا يساوي الدائن ({totalC:N2}).");

        int entryId = await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            var eid = await AccountingHelper.RecordJournalEntryAsync(
                conn, tx, _session.ActiveStoreId, dt, description, validLines,
                "manual", "MANUAL", _session.CurrentUser?.Username ?? "user");
            if (eid is null) throw new InvalidOperationException("تعذر حفظ القيد؛ تأكد من صحة أرقام الحسابات.");
            return eid.Value;
        });

        await _session.LogActivityAsync("قيد يومي يدوي", $"قيد #{entryId}: {description} ({totalD:N2})");
        return entryId;
    }

    public async Task<TrialBalanceResultDto> GetTrialBalanceAsync(string dateFrom = "", string dateTo = "")
    {
        var rows = new List<TrialBalanceRowDto>();
        await using var conn = await _session.Db.OpenConnectionAsync();

        string dateClause = "";
        if (!string.IsNullOrWhiteSpace(dateFrom)) dateClause += " AND LEFT(je.entry_date, 10) >= @df";
        if (!string.IsNullOrWhiteSpace(dateTo)) dateClause += " AND LEFT(je.entry_date, 10) <= @dt";

        await using var cmd = new NpgsqlCommand($@"
            SELECT a.code, a.name, a.account_type,
                   COALESCE(SUM(CASE WHEN je.id IS NOT NULL {dateClause} THEN jl.debit ELSE 0 END), 0) AS debit,
                   COALESCE(SUM(CASE WHEN je.id IS NOT NULL {dateClause} THEN jl.credit ELSE 0 END), 0) AS credit
            FROM accounts a
            LEFT JOIN journal_entry_lines jl ON jl.account_id = a.id AND jl.store_id = a.store_id
            LEFT JOIN journal_entries je ON je.id = jl.entry_id AND je.store_id = a.store_id
            WHERE a.store_id = @s
            GROUP BY a.code, a.name, a.account_type
            ORDER BY a.code ASC", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        if (!string.IsNullOrWhiteSpace(dateFrom)) cmd.Parameters.AddWithValue("@df", dateFrom);
        if (!string.IsNullOrWhiteSpace(dateTo)) cmd.Parameters.AddWithValue("@dt", dateTo);

        double sumMd = 0, sumMc = 0, sumCd = 0, sumCc = 0;
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            double d = Math.Round(DbConnectionManager.GetDouble(r, "debit"), 2);
            double c = Math.Round(DbConnectionManager.GetDouble(r, "credit"), 2);
            double net = Math.Round(d - c, 2);
            double cd = net > 0 ? net : 0;
            double cc = net < 0 ? Math.Abs(net) : 0;
            sumMd = Math.Round(sumMd + d, 2);
            sumMc = Math.Round(sumMc + c, 2);
            sumCd = Math.Round(sumCd + cd, 2);
            sumCc = Math.Round(sumCc + cc, 2);
            rows.Add(new TrialBalanceRowDto(
                DbConnectionManager.GetString(r, "code"),
                DbConnectionManager.GetString(r, "name"),
                DbConnectionManager.GetString(r, "account_type"),
                d, c, cd, cc));
        }

        return new TrialBalanceResultDto(rows, sumMd, sumMc, sumCd, sumCc, Math.Abs(sumCd - sumCc) <= 0.05);
    }

    public async Task<IncomeStatementDto> GetIncomeStatementAsync(string dateFrom = "", string dateTo = "")
    {
        var tb = await GetTrialBalanceAsync(dateFrom, dateTo);
        var revenues = new List<StatementLineDto>();
        var expenses = new List<StatementLineDto>();
        double totalRev = 0, totalExp = 0;

        foreach (var r in tb.Rows)
        {
            if (r.AccountType == "revenue")
            {
                double val = Math.Round(r.MoveCredit - r.MoveDebit, 2);
                if (Math.Abs(val) > 0.005 || r.Code is "4001" or "4002")
                {
                    revenues.Add(new StatementLineDto(r.Code, r.Name, val));
                    totalRev = Math.Round(totalRev + val, 2);
                }
            }
            else if (r.AccountType == "expense")
            {
                double val = Math.Round(r.MoveDebit - r.MoveCredit, 2);
                if (Math.Abs(val) > 0.005 || r.Code is "5001" or "5101")
                {
                    expenses.Add(new StatementLineDto(r.Code, r.Name, val));
                    totalExp = Math.Round(totalExp + val, 2);
                }
            }
        }
        return new IncomeStatementDto(revenues, expenses, totalRev, totalExp, Math.Round(totalRev - totalExp, 2));
    }

    public async Task<BalanceSheetDto> GetBalanceSheetAsync(string asOfDate = "")
    {
        var tb = await GetTrialBalanceAsync("", asOfDate);
        var assets = new List<StatementLineDto>();
        var liabilities = new List<StatementLineDto>();
        var equity = new List<StatementLineDto>();
        double sumAssets = 0, sumLiabEq = 0, rev = 0, exp = 0;

        foreach (var r in tb.Rows)
        {
            if (r.AccountType == "asset")
            {
                double val = Math.Round(r.MoveDebit - r.MoveCredit, 2);
                assets.Add(new StatementLineDto(r.Code, r.Name, val));
                sumAssets = Math.Round(sumAssets + val, 2);
            }
            else if (r.AccountType == "liability")
            {
                double val = Math.Round(r.MoveCredit - r.MoveDebit, 2);
                liabilities.Add(new StatementLineDto(r.Code, r.Name, val));
                sumLiabEq = Math.Round(sumLiabEq + val, 2);
            }
            else if (r.AccountType == "equity")
            {
                double val = Math.Round(r.MoveCredit - r.MoveDebit, 2);
                equity.Add(new StatementLineDto(r.Code, r.Name, val));
                sumLiabEq = Math.Round(sumLiabEq + val, 2);
            }
            else if (r.AccountType == "revenue")
                rev = Math.Round(rev + (r.MoveCredit - r.MoveDebit), 2);
            else if (r.AccountType == "expense")
                exp = Math.Round(exp + (r.MoveDebit - r.MoveCredit), 2);
        }

        double netProfit = Math.Round(rev - exp, 2);
        sumLiabEq = Math.Round(sumLiabEq + netProfit, 2);
        return new BalanceSheetDto(assets, liabilities, equity, netProfit, sumAssets, sumLiabEq);
    }

    public async Task<GeneralLedgerDto> GetGeneralLedgerAsync(string accountCode = "1001", string dateFrom = "", string dateTo = "")
    {
        var accounts = await GetAccountsAsync();
        var acc = accounts.FirstOrDefault(a => a.Code == accountCode) ?? accounts.FirstOrDefault();
        if (acc is null)
            return new GeneralLedgerDto(accounts, accountCode, accountCode, 0, new(), 0);

        bool debitNormal = acc.AccountType is "asset" or "expense";
        double opening = 0;
        var lines = new List<LedgerLineDto>();

        await using var conn = await _session.Db.OpenConnectionAsync();
        if (!string.IsNullOrWhiteSpace(dateFrom))
        {
            await using var opCmd = new NpgsqlCommand(@"
                SELECT COALESCE(SUM(jl.debit), 0) AS d, COALESCE(SUM(jl.credit), 0) AS c
                FROM journal_entry_lines jl
                JOIN journal_entries je ON je.id = jl.entry_id
                WHERE jl.store_id = @s AND jl.account_code = @c AND LEFT(je.entry_date, 10) < @df", conn);
            opCmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
            opCmd.Parameters.AddWithValue("@c", acc.Code);
            opCmd.Parameters.AddWithValue("@df", dateFrom);
            await using var r = await opCmd.ExecuteReaderAsync();
            if (await r.ReadAsync())
            {
                double d = DbConnectionManager.GetDouble(r, "d");
                double c = DbConnectionManager.GetDouble(r, "c");
                opening = Math.Round(debitNormal ? d - c : c - d, 2);
            }
        }

        var conds = new List<string> { "jl.store_id = @s", "jl.account_code = @c" };
        if (!string.IsNullOrWhiteSpace(dateFrom)) conds.Add("LEFT(je.entry_date, 10) >= @df");
        if (!string.IsNullOrWhiteSpace(dateTo)) conds.Add("LEFT(je.entry_date, 10) <= @dt");

        double running = opening;
        await using (var cmd = new NpgsqlCommand($@"
            SELECT je.id AS entry_id, je.entry_date, je.description,
                   COALESCE(je.reference_type, '') AS reference_type,
                   COALESCE(je.reference_id, '') AS reference_id,
                   COALESCE(jl.memo, '') AS memo, jl.debit, jl.credit
            FROM journal_entry_lines jl
            JOIN journal_entries je ON je.id = jl.entry_id
            WHERE {string.Join(" AND ", conds)}
            ORDER BY je.entry_date ASC, je.id ASC, jl.id ASC", conn))
        {
            cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
            cmd.Parameters.AddWithValue("@c", acc.Code);
            if (!string.IsNullOrWhiteSpace(dateFrom)) cmd.Parameters.AddWithValue("@df", dateFrom);
            if (!string.IsNullOrWhiteSpace(dateTo)) cmd.Parameters.AddWithValue("@dt", dateTo);

            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                double d = Math.Round(DbConnectionManager.GetDouble(r, "debit"), 2);
                double c = Math.Round(DbConnectionManager.GetDouble(r, "credit"), 2);
                running = Math.Round(running + (debitNormal ? d - c : c - d), 2);
                lines.Add(new LedgerLineDto(
                    DbConnectionManager.GetInt(r, "entry_id"),
                    DbConnectionManager.GetString(r, "entry_date"),
                    DbConnectionManager.GetString(r, "description"),
                    DbConnectionManager.GetString(r, "reference_type"),
                    DbConnectionManager.GetString(r, "reference_id"),
                    DbConnectionManager.GetString(r, "memo"),
                    d, c, running));
            }
        }

        return new GeneralLedgerDto(accounts, acc.Code, acc.Name, opening, lines, running);
    }

    public async Task<AgingSummaryDto> GetAgingReportAsync(string tab = "customers")
    {
        bool isSup = string.Equals(tab, "suppliers", StringComparison.OrdinalIgnoreCase);
        var today = DateTime.Today;
        var rows = new List<AgingRowDto>();
        await using var conn = await _session.Db.OpenConnectionAsync();

        var entities = new List<(int Id, string Name, string Phone, double Debt, string UpdatedAt)>();
        string entSql = isSup
            ? "SELECT id, name, COALESCE(phone, '') AS phone, COALESCE(total_debt, 0) AS total_debt, COALESCE(updated_at::text, created_at::text, '') AS updated_at FROM suppliers WHERE store_id = @s AND COALESCE(total_debt, 0) > 0.005 ORDER BY total_debt DESC"
            : "SELECT id, name, COALESCE(phone, '') AS phone, COALESCE(total_debt, 0) AS total_debt, COALESCE(updated_at::text, created_at::text, '') AS updated_at FROM customers WHERE store_id = @s AND COALESCE(total_debt, 0) > 0.005 ORDER BY total_debt DESC";

        await using (var cmd = new NpgsqlCommand(entSql, conn))
        {
            cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                entities.Add((
                    DbConnectionManager.GetInt(r, "id"),
                    DbConnectionManager.GetString(r, "name"),
                    DbConnectionManager.GetString(r, "phone"),
                    Math.Round(DbConnectionManager.GetDouble(r, "total_debt"), 2),
                    DbConnectionManager.GetString(r, "updated_at")));
            }
        }

        var invByEntity = new Dictionary<int, List<(string DateStr, double Amt)>>();
        string invSql = isSup
            ? "SELECT supplier_id AS eid, COALESCE(created_at::text, '') AS dt, GREATEST(0, COALESCE(total_amount, 0) - COALESCE(paid_amount, 0)) AS amt FROM purchase_invoices WHERE store_id = @s AND supplier_id IS NOT NULL AND (COALESCE(total_amount, 0) - COALESCE(paid_amount, 0)) > 0 ORDER BY id DESC"
            : "SELECT customer_id AS eid, COALESCE(date::text, '') AS dt, COALESCE(net_total, total, 0) AS amt FROM invoices WHERE store_id = @s AND customer_id IS NOT NULL AND payment_type = 'credit' ORDER BY id DESC";

        await using (var icmd = new NpgsqlCommand(invSql, conn))
        {
            icmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
            await using var r = await icmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                int eid = DbConnectionManager.GetInt(r, "eid");
                if (!invByEntity.TryGetValue(eid, out var list))
                {
                    list = new();
                    invByEntity[eid] = list;
                }
                list.Add((DbConnectionManager.GetString(r, "dt"), Math.Round(DbConnectionManager.GetDouble(r, "amt"), 2)));
            }
        }

        double s0 = 0, s31 = 0, s61 = 0, s90 = 0, sTot = 0;
        foreach (var ent in entities)
        {
            double b0 = 0, b31 = 0, b61 = 0, b90 = 0;
            double remaining = ent.Debt;
            if (invByEntity.TryGetValue(ent.Id, out var invs))
            {
                foreach (var inv in invs)
                {
                    if (remaining <= 0.005) break;
                    if (inv.Amt <= 0) continue;
                    double alloc = Math.Min(remaining, inv.Amt);
                    int days = CalcDaysOld(today, inv.DateStr, 91);
                    if (days <= 30) b0 = Math.Round(b0 + alloc, 2);
                    else if (days <= 60) b31 = Math.Round(b31 + alloc, 2);
                    else if (days <= 90) b61 = Math.Round(b61 + alloc, 2);
                    else b90 = Math.Round(b90 + alloc, 2);
                    remaining = Math.Round(remaining - alloc, 2);
                }
            }
            if (remaining > 0.005)
            {
                int days = CalcDaysOld(today, ent.UpdatedAt, 0);
                if (days <= 30) b0 = Math.Round(b0 + remaining, 2);
                else if (days <= 60) b31 = Math.Round(b31 + remaining, 2);
                else if (days <= 90) b61 = Math.Round(b61 + remaining, 2);
                else b90 = Math.Round(b90 + remaining, 2);
            }

            s0 = Math.Round(s0 + b0, 2);
            s31 = Math.Round(s31 + b31, 2);
            s61 = Math.Round(s61 + b61, 2);
            s90 = Math.Round(s90 + b90, 2);
            sTot = Math.Round(sTot + ent.Debt, 2);
            rows.Add(new AgingRowDto(ent.Id, ent.Name, ent.Phone, b0, b31, b61, b90, ent.Debt));
        }

        return new AgingSummaryDto(rows, s0, s31, s61, s90, sTot);
    }

    private static int CalcDaysOld(DateTime today, string rawDate, int fallback)
    {
        if (string.IsNullOrWhiteSpace(rawDate) || rawDate.Length < 10) return fallback;
        if (DateTime.TryParseExact(rawDate[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return Math.Max(0, (today - d.Date).Days);
        return fallback;
    }

    public async Task<CashFlowDashboardDto> GetCashFlowDashboardAsync(string dateFrom = "", string dateTo = "", string categoryFilter = "", string typeFilter = "")
    {
        await using var conn = await _session.Db.OpenConnectionAsync();
        int storeId = _session.ActiveStoreId;
        string todayPrefix = DateTime.Now.ToString("yyyy-MM-dd") + "%";

        double safeBal = 0, walletBal = 0, tdIn = 0, tdOut = 0, twIn = 0, twOut = 0;
        await using (var balCmd = new NpgsqlCommand(@"
            SELECT
                COALESCE(SUM(CASE WHEN type = 'IN' AND COALESCE(payment_method, 'cash') <> 'wallet' THEN amount ELSE 0 END), 0) -
                COALESCE(SUM(CASE WHEN type = 'OUT' AND COALESCE(payment_method, 'cash') <> 'wallet' THEN amount ELSE 0 END), 0) AS safe_bal,
                COALESCE(SUM(CASE WHEN type = 'IN' AND payment_method = 'wallet' THEN amount ELSE 0 END), 0) -
                COALESCE(SUM(CASE WHEN type = 'OUT' AND payment_method = 'wallet' THEN amount ELSE 0 END), 0) AS wallet_bal,
                COALESCE(SUM(CASE WHEN COALESCE(date::text, '') LIKE @tp AND type = 'IN' AND COALESCE(payment_method, 'cash') <> 'wallet' THEN amount ELSE 0 END), 0) AS td_in,
                COALESCE(SUM(CASE WHEN COALESCE(date::text, '') LIKE @tp AND type = 'OUT' AND COALESCE(payment_method, 'cash') <> 'wallet' THEN amount ELSE 0 END), 0) AS td_out,
                COALESCE(SUM(CASE WHEN COALESCE(date::text, '') LIKE @tp AND type = 'IN' AND payment_method = 'wallet' THEN amount ELSE 0 END), 0) AS tw_in,
                COALESCE(SUM(CASE WHEN COALESCE(date::text, '') LIKE @tp AND type = 'OUT' AND payment_method = 'wallet' THEN amount ELSE 0 END), 0) AS tw_out
            FROM cash_flow WHERE store_id = @s", conn))
        {
            balCmd.Parameters.AddWithValue("@s", storeId);
            balCmd.Parameters.AddWithValue("@tp", todayPrefix);
            await using var r = await balCmd.ExecuteReaderAsync();
            if (await r.ReadAsync())
            {
                safeBal = Math.Round(DbConnectionManager.GetDouble(r, "safe_bal"), 2);
                walletBal = Math.Round(DbConnectionManager.GetDouble(r, "wallet_bal"), 2);
                tdIn = Math.Round(DbConnectionManager.GetDouble(r, "td_in"), 2);
                tdOut = Math.Round(DbConnectionManager.GetDouble(r, "td_out"), 2);
                twIn = Math.Round(DbConnectionManager.GetDouble(r, "tw_in"), 2);
                twOut = Math.Round(DbConnectionManager.GetDouble(r, "tw_out"), 2);
            }
        }

        var conds = new List<string> { "store_id = @s" };
        if (!string.IsNullOrWhiteSpace(dateFrom)) conds.Add("LEFT(COALESCE(date::text, ''), 10) >= @df");
        if (!string.IsNullOrWhiteSpace(dateTo)) conds.Add("LEFT(COALESCE(date::text, ''), 10) <= @dt");
        if (!string.IsNullOrWhiteSpace(categoryFilter)) conds.Add("category = @cat");
        if (!string.IsNullOrWhiteSpace(typeFilter)) conds.Add("type = @tp");

        var list = new List<CashFlowRowDto>();
        double rangeIn = 0, rangeOut = 0;

        await using (var txCmd = new NpgsqlCommand($@"
            SELECT id, COALESCE(date::text, '') AS date, type, category, amount,
                   COALESCE(invoice_number, '') AS invoice_number,
                   COALESCE(notes, '') AS notes, customer_id,
                   COALESCE(payment_method, 'cash') AS payment_method,
                   COALESCE(wallet_name, '') AS wallet_name,
                   COALESCE(transfer_ref, '') AS transfer_ref
            FROM cash_flow
            WHERE {string.Join(" AND ", conds)}
            ORDER BY id DESC LIMIT 300", conn))
        {
            txCmd.Parameters.AddWithValue("@s", storeId);
            if (!string.IsNullOrWhiteSpace(dateFrom)) txCmd.Parameters.AddWithValue("@df", dateFrom);
            if (!string.IsNullOrWhiteSpace(dateTo)) txCmd.Parameters.AddWithValue("@dt", dateTo);
            if (!string.IsNullOrWhiteSpace(categoryFilter)) txCmd.Parameters.AddWithValue("@cat", categoryFilter);
            if (!string.IsNullOrWhiteSpace(typeFilter)) txCmd.Parameters.AddWithValue("@tp", typeFilter);

            await using var r = await txCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                string type = DbConnectionManager.GetString(r, "type");
                string cat = DbConnectionManager.GetString(r, "category");
                double amt = Math.Round(DbConnectionManager.GetDouble(r, "amount"), 2);
                string inv = DbConnectionManager.GetString(r, "invoice_number");
                string notes = DbConnectionManager.GetString(r, "notes");
                int? custId = DbConnectionManager.GetNullableInt(r, "customer_id");
                bool undoable = custId is null && AccountingHelper.UndoableCashFlowCategories.Contains(cat)
                    && !inv.StartsWith("VCH-") && !inv.StartsWith("PAY-") && !inv.StartsWith("ADV-") && !inv.StartsWith("HTL-") && !inv.StartsWith("CLINIC-")
                    && !notes.StartsWith("سداد دفعة للمورد ") && !notes.StartsWith("صرف سلفة") && !notes.StartsWith("راتب ")
                    && !notes.StartsWith("ترحيل فاتورة") && !notes.StartsWith("توريد بضاعة ") && !notes.StartsWith("استيراد فاتورة مشتريات ");

                if (type == "IN") rangeIn = Math.Round(rangeIn + amt, 2);
                else rangeOut = Math.Round(rangeOut + amt, 2);

                list.Add(new CashFlowRowDto(
                    DbConnectionManager.GetInt(r, "id"),
                    DbConnectionManager.GetString(r, "date"),
                    type, cat, amt, inv, notes,
                    DbConnectionManager.GetString(r, "payment_method", "cash"),
                    DbConnectionManager.GetString(r, "wallet_name"),
                    DbConnectionManager.GetString(r, "transfer_ref"),
                    undoable));
            }
        }

        var recurring = new List<RecurringExpenseDto>();
        await using (var recCmd = new NpgsqlCommand(
            "SELECT id, title, category, default_amount, due_day, COALESCE(notes, '') AS notes, COALESCE(last_paid_month, '') AS last_paid_month FROM recurring_expenses WHERE store_id = @s ORDER BY due_day ASC, id DESC",
            conn))
        {
            recCmd.Parameters.AddWithValue("@s", storeId);
            await using var r = await recCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                recurring.Add(new RecurringExpenseDto(
                    DbConnectionManager.GetInt(r, "id"),
                    DbConnectionManager.GetString(r, "title"),
                    DbConnectionManager.GetString(r, "category"),
                    Math.Round(DbConnectionManager.GetDouble(r, "default_amount"), 2),
                    DbConnectionManager.GetInt(r, "due_day", 1),
                    DbConnectionManager.GetString(r, "notes"),
                    DbConnectionManager.GetString(r, "last_paid_month")));
            }
        }

        return new CashFlowDashboardDto(safeBal, walletBal, tdIn, tdOut, twIn, twOut, rangeIn, rangeOut, Math.Round(rangeIn - rangeOut, 2), list, recurring);
    }

    public async Task<bool> AddCashFlowTransactionAsync(string typeOp, string category, double amount, string notes, string paymentMethod = "cash", string walletName = "", string transferRef = "")
    {
        if (amount <= 0) throw new InvalidOperationException("المبلغ يجب أن يكون أكبر من صفر.");
        typeOp = typeOp == "OUT" ? "OUT" : "IN";
        paymentMethod = paymentMethod == "wallet" ? "wallet" : "cash";
        if (paymentMethod == "wallet" && string.IsNullOrWhiteSpace(walletName)) walletName = "محفظة إلكترونية";
        string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

        if (_session.IsOfflineMode || !_session.Db.IsConfigured)
        {
            var payload = new OfflineSyncService.OfflineCashFlowPayload
            {
                Date = nowStr,
                Type = typeOp,
                Category = category,
                Amount = Math.Round(amount, 2),
                Notes = notes,
                PaymentMethod = paymentMethod,
                WalletName = walletName,
                TransferRef = transferRef,
                Username = _session.CurrentUser?.Username ?? "offline"
            };
            await _session.Offline.EnqueueOperationAsync(new PendingOfflineOp
            {
                ClientTxId = $"off-cf-{Guid.NewGuid():N}",
                OpType = "cash_flow",
                StoreId = _session.ActiveStoreId,
                CreatedAt = nowStr,
                PayloadJson = JsonSerializer.Serialize(payload),
            });
            return true;
        }

        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            int cfId;
            await using (var cmd = new NpgsqlCommand(@"
                INSERT INTO cash_flow (store_id, date, type, category, amount, notes, payment_method, wallet_name, transfer_ref)
                VALUES (@s, @d, @t, @cat, @amt, @n, @pm, @wn, @tr) RETURNING id", conn, tx))
            {
                cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
                cmd.Parameters.AddWithValue("@d", nowStr);
                cmd.Parameters.AddWithValue("@t", typeOp);
                cmd.Parameters.AddWithValue("@cat", category);
                cmd.Parameters.AddWithValue("@amt", Math.Round(amount, 2));
                cmd.Parameters.AddWithValue("@n", notes ?? "");
                cmd.Parameters.AddWithValue("@pm", paymentMethod);
                cmd.Parameters.AddWithValue("@wn", walletName);
                cmd.Parameters.AddWithValue("@tr", transferRef);
                cfId = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            }

            var jLines = AccountingHelper.BuildCashFlowJournalLines(typeOp, category, Math.Round(amount, 2), notes ?? "", paymentMethod);
            await AccountingHelper.RecordJournalEntryAsync(
                conn, tx, _session.ActiveStoreId, nowStr,
                $"حركة صندوق{(paymentMethod == "wallet" ? "/محفظة" : "")}: {category}",
                jLines, "cash_flow", cfId.ToString(), _session.CurrentUser?.Username ?? "user");
        });

        await _session.LogActivityAsync(typeOp == "IN" ? "إيداع/مقبوضات" : "سحب/مصروفات", $"{category}: {amount:N2} ({notes})");
        return false;
    }

    public async Task UndoCashFlowAsync(int txId)
    {
        string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            string type = "", category = "", notes = "", inv = "", pm = "cash";
            double amount = 0;
            int? custId = null;

            await using (var sel = new NpgsqlCommand(@"
                SELECT type, category, amount, COALESCE(invoice_number, '') AS inv, COALESCE(notes, '') AS notes,
                       customer_id, COALESCE(payment_method, 'cash') AS pm
                FROM cash_flow WHERE id = @id AND store_id = @s FOR UPDATE", conn, tx))
            {
                sel.Parameters.AddWithValue("@id", txId);
                sel.Parameters.AddWithValue("@s", _session.ActiveStoreId);
                await using var r = await sel.ExecuteReaderAsync();
                if (!await r.ReadAsync()) throw new InvalidOperationException("الحركة المالية المطلوبة غير موجودة.");
                type = DbConnectionManager.GetString(r, "type");
                category = DbConnectionManager.GetString(r, "category");
                amount = Math.Round(DbConnectionManager.GetDouble(r, "amount"), 2);
                inv = DbConnectionManager.GetString(r, "inv");
                notes = DbConnectionManager.GetString(r, "notes");
                custId = DbConnectionManager.GetNullableInt(r, "customer_id");
                pm = DbConnectionManager.GetString(r, "pm", "cash");
            }

            if (custId is not null || !AccountingHelper.UndoableCashFlowCategories.Contains(category)
                || inv.StartsWith("VCH-") || inv.StartsWith("PAY-") || inv.StartsWith("ADV-") || inv.StartsWith("HTL-") || inv.StartsWith("CLINIC-")
                || notes.StartsWith("سداد دفعة للمورد ") || notes.StartsWith("صرف سلفة") || notes.StartsWith("راتب "))
            {
                throw new InvalidOperationException("هذه الحركة مرتبطة بفاتورة أو سند من قسم آخر، ولا يمكن التراجع عنها مباشرة من الصندوق.");
            }

            var revLines = new List<JournalLineInput>();
            int? jeId = null;
            await using (var jeCmd = new NpgsqlCommand(
                "SELECT id FROM journal_entries WHERE store_id = @s AND reference_type = 'cash_flow' AND reference_id = @rid ORDER BY id DESC LIMIT 1",
                conn, tx))
            {
                jeCmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
                jeCmd.Parameters.AddWithValue("@rid", txId.ToString());
                var o = await jeCmd.ExecuteScalarAsync();
                if (o is not null && o != DBNull.Value) jeId = Convert.ToInt32(o);
            }

            if (jeId is not null)
            {
                await using var jlCmd = new NpgsqlCommand(
                    "SELECT account_code, debit, credit, COALESCE(memo, '') AS memo FROM journal_entry_lines WHERE entry_id = @eid AND store_id = @s ORDER BY id ASC",
                    conn, tx);
                jlCmd.Parameters.AddWithValue("@eid", jeId.Value);
                jlCmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
                await using var r = await jlCmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    revLines.Add(new JournalLineInput
                    {
                        Code = r.GetString(0),
                        Debit = Math.Round(r.GetDouble(2), 2),
                        Credit = Math.Round(r.GetDouble(1), 2),
                        Memo = $"عكس: {(r.IsDBNull(3) ? category : r.GetString(3))}"
                    });
                }
            }
            else
            {
                foreach (var ol in AccountingHelper.BuildCashFlowJournalLines(type, category, amount, notes, pm))
                {
                    revLines.Add(new JournalLineInput
                    {
                        Code = ol.Code,
                        Debit = Math.Round(ol.Credit, 2),
                        Credit = Math.Round(ol.Debit, 2),
                        Memo = $"عكس: {ol.Memo}"
                    });
                }
            }

            await using (var del = new NpgsqlCommand("DELETE FROM cash_flow WHERE id = @id AND store_id = @s", conn, tx))
            {
                del.Parameters.AddWithValue("@id", txId);
                del.Parameters.AddWithValue("@s", _session.ActiveStoreId);
                await del.ExecuteNonQueryAsync();
            }

            await AccountingHelper.RecordJournalEntryAsync(
                conn, tx, _session.ActiveStoreId, nowStr,
                $"قيد عكسي (تراجع عن حركة صندوق #{txId}: {category})",
                revLines, "cash_flow_undo", txId.ToString(), _session.CurrentUser?.Username ?? "user");
        });

        await _session.LogActivityAsync("تراجع عن حركة صندوق", $"حركة #{txId}");
        await _session.LogAuditAsync("تراجع عن حركة صندوق", "الصندوق والخزينة", $"#{txId}");
    }

    public async Task AddRecurringExpenseAsync(string title, string category, double amount, int dueDay, string notes)
    {
        if (string.IsNullOrWhiteSpace(title) || amount <= 0)
            throw new InvalidOperationException("أدخل عنوان المصروف ومبلغاً صحيحاً.");
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO recurring_expenses (store_id, title, category, default_amount, due_day, notes)
            VALUES (@s, @t, @c, @a, @dd, @n)", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        cmd.Parameters.AddWithValue("@t", title.Trim());
        cmd.Parameters.AddWithValue("@c", string.IsNullOrWhiteSpace(category) ? "مصاريف تشغيل" : category.Trim());
        cmd.Parameters.AddWithValue("@a", Math.Round(amount, 2));
        cmd.Parameters.AddWithValue("@dd", Math.Clamp(dueDay, 1, 31));
        cmd.Parameters.AddWithValue("@n", (notes ?? "").Trim());
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task PayRecurringExpenseAsync(int recurringId, string paymentMethod = "cash", string walletName = "")
    {
        string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        string monthKey = DateTime.Now.ToString("yyyy-MM");
        paymentMethod = paymentMethod == "wallet" ? "wallet" : "cash";

        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            string title = "", cat = "مصاريف تشغيل", notes = "";
            double amt = 0;
            await using (var sel = new NpgsqlCommand(
                "SELECT title, category, default_amount, COALESCE(notes, '') FROM recurring_expenses WHERE id = @id AND store_id = @s FOR UPDATE",
                conn, tx))
            {
                sel.Parameters.AddWithValue("@id", recurringId);
                sel.Parameters.AddWithValue("@s", _session.ActiveStoreId);
                await using var r = await sel.ExecuteReaderAsync();
                if (!await r.ReadAsync()) throw new InvalidOperationException("المصروف المتكرر غير موجود.");
                title = r.GetString(0);
                cat = r.GetString(1);
                amt = Math.Round(r.GetDouble(2), 2);
                notes = r.GetString(3);
            }

            await using (var upd = new NpgsqlCommand("UPDATE recurring_expenses SET last_paid_month = @m WHERE id = @id AND store_id = @s", conn, tx))
            {
                upd.Parameters.AddWithValue("@m", monthKey);
                upd.Parameters.AddWithValue("@id", recurringId);
                upd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
                await upd.ExecuteNonQueryAsync();
            }

            int cfId;
            string fullNote = $"سداد مصروف متكرر ({monthKey}): {title}" + (string.IsNullOrWhiteSpace(notes) ? "" : $" - {notes}");
            await using (var ins = new NpgsqlCommand(@"
                INSERT INTO cash_flow (store_id, date, type, category, amount, notes, payment_method, wallet_name)
                VALUES (@s, @d, 'OUT', @cat, @amt, @n, @pm, @wn) RETURNING id", conn, tx))
            {
                ins.Parameters.AddWithValue("@s", _session.ActiveStoreId);
                ins.Parameters.AddWithValue("@d", nowStr);
                ins.Parameters.AddWithValue("@cat", cat);
                ins.Parameters.AddWithValue("@amt", amt);
                ins.Parameters.AddWithValue("@n", fullNote);
                ins.Parameters.AddWithValue("@pm", paymentMethod);
                ins.Parameters.AddWithValue("@wn", paymentMethod == "wallet" ? walletName : "");
                cfId = Convert.ToInt32(await ins.ExecuteScalarAsync());
            }

            var lines = AccountingHelper.BuildCashFlowJournalLines("OUT", cat, amt, fullNote, paymentMethod);
            await AccountingHelper.RecordJournalEntryAsync(conn, tx, _session.ActiveStoreId, nowStr, $"مصروف دوري: {title}", lines, "cash_flow", cfId.ToString(), _session.CurrentUser?.Username ?? "user");
        });
    }

    public async Task DeleteRecurringExpenseAsync(int id)
    {
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("DELETE FROM recurring_expenses WHERE id = @id AND store_id = @s", conn);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<ShiftsDashboardDto> GetShiftsDashboardAsync(string dateFrom = "", string dateTo = "")
    {
        await using var conn = await _session.Db.OpenConnectionAsync();
        int storeId = _session.ActiveStoreId;
        CashShiftDto? openShift = null;
        double liveIn = 0, liveOut = 0, liveExp = 0, liveWNet = 0;

        await using (var cmd = new NpgsqlCommand(@"
            SELECT cs.*, COALESCE(w.name, 'المخزن الرئيسي') AS wh_name
            FROM cash_shifts cs
            LEFT JOIN warehouses w ON w.id = cs.warehouse_id
            WHERE cs.store_id = @s AND cs.status = 'open'
            ORDER BY cs.id DESC LIMIT 1", conn))
        {
            cmd.Parameters.AddWithValue("@s", storeId);
            await using var r = await cmd.ExecuteReaderAsync();
            if (await r.ReadAsync())
                openShift = ReadShiftRow(r);
        }

        if (openShift is not null)
        {
            await using var cfCmd = new NpgsqlCommand(@"
                SELECT
                    COALESCE(SUM(CASE WHEN type = 'IN' AND COALESCE(payment_method, 'cash') <> 'wallet' THEN amount ELSE 0 END), 0) AS cin,
                    COALESCE(SUM(CASE WHEN type = 'OUT' AND COALESCE(payment_method, 'cash') <> 'wallet' THEN amount ELSE 0 END), 0) AS cout,
                    COALESCE(SUM(CASE WHEN type = 'IN' AND payment_method = 'wallet' THEN amount ELSE 0 END), 0) AS win,
                    COALESCE(SUM(CASE WHEN type = 'OUT' AND payment_method = 'wallet' THEN amount ELSE 0 END), 0) AS wout
                FROM cash_flow WHERE store_id = @s AND date >= @oa", conn);
            cfCmd.Parameters.AddWithValue("@s", storeId);
            cfCmd.Parameters.AddWithValue("@oa", openShift.OpenedAt);
            await using var r = await cfCmd.ExecuteReaderAsync();
            if (await r.ReadAsync())
            {
                liveIn = Math.Round(DbConnectionManager.GetDouble(r, "cin"), 2);
                liveOut = Math.Round(DbConnectionManager.GetDouble(r, "cout"), 2);
                liveExp = Math.Round(openShift.OpeningBalance + liveIn - liveOut, 2);
                liveWNet = Math.Round(DbConnectionManager.GetDouble(r, "win") - DbConnectionManager.GetDouble(r, "wout"), 2);
            }
        }

        var conds = new List<string> { "cs.store_id = @s" };
        if (!string.IsNullOrWhiteSpace(dateFrom)) conds.Add("LEFT(COALESCE(cs.opened_at::text, ''), 10) >= @df");
        if (!string.IsNullOrWhiteSpace(dateTo)) conds.Add("LEFT(COALESCE(cs.opened_at::text, ''), 10) <= @dt");

        var past = new List<CashShiftDto>();
        await using (var pCmd = new NpgsqlCommand($@"
            SELECT cs.*, COALESCE(w.name, 'المخزن الرئيسي') AS wh_name
            FROM cash_shifts cs
            LEFT JOIN warehouses w ON w.id = cs.warehouse_id
            WHERE {string.Join(" AND ", conds)}
            ORDER BY cs.id DESC LIMIT 100", conn))
        {
            pCmd.Parameters.AddWithValue("@s", storeId);
            if (!string.IsNullOrWhiteSpace(dateFrom)) pCmd.Parameters.AddWithValue("@df", dateFrom);
            if (!string.IsNullOrWhiteSpace(dateTo)) pCmd.Parameters.AddWithValue("@dt", dateTo);
            await using var r = await pCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                past.Add(ReadShiftRow(r));
        }

        return new ShiftsDashboardDto(openShift, liveIn, liveOut, liveExp, liveWNet, past);
    }

    private static CashShiftDto ReadShiftRow(NpgsqlDataReader r) => new(
        DbConnectionManager.GetInt(r, "id"),
        DbConnectionManager.GetString(r, "cashier_username"),
        DbConnectionManager.GetString(r, "wh_name", "المخزن الرئيسي"),
        Math.Round(DbConnectionManager.GetDouble(r, "opening_balance"), 2),
        Math.Round(DbConnectionManager.GetDouble(r, "expected_cash"), 2),
        Math.Round(DbConnectionManager.GetDouble(r, "actual_cash"), 2),
        Math.Round(DbConnectionManager.GetDouble(r, "variance"), 2),
        DbConnectionManager.GetString(r, "status"),
        DbConnectionManager.GetString(r, "notes"),
        DbConnectionManager.GetString(r, "opened_at"),
        DbConnectionManager.GetString(r, "closed_at"),
        DbConnectionManager.GetString(r, "closed_by"));

    public async Task<int> OpenShiftAsync(double openingBalance, string notes, int? warehouseId = null)
    {
        if (openingBalance < 0) throw new InvalidOperationException("الرصيد الافتتاحي لا يمكن أن يكون سالباً.");
        string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        int whId = warehouseId ?? _session.ActiveWarehouseId;

        int id = await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            await using (var chk = new NpgsqlCommand("SELECT id FROM cash_shifts WHERE store_id = @s AND status = 'open' LIMIT 1 FOR UPDATE", conn, tx))
            {
                chk.Parameters.AddWithValue("@s", _session.ActiveStoreId);
                if (await chk.ExecuteScalarAsync() is not null)
                    throw new InvalidOperationException("توجد وردية مفتوحة حالياً؛ يرجى إقفالها أولاً قبل فتح وردية جديدة.");
            }
            if (whId <= 0) whId = await PostgresSchemaInitializer.EnsureStoreDefaultsAsync(conn, tx, _session.ActiveStoreId);

            await using var ins = new NpgsqlCommand(@"
                INSERT INTO cash_shifts (store_id, warehouse_id, cashier_username, opening_balance, expected_cash, actual_cash, variance, status, notes, opened_at)
                VALUES (@s, @w, @u, @ob, @ob, 0, 0, 'open', @n, @oa) RETURNING id", conn, tx);
            ins.Parameters.AddWithValue("@s", _session.ActiveStoreId);
            ins.Parameters.AddWithValue("@w", whId);
            ins.Parameters.AddWithValue("@u", _session.CurrentUser?.Username ?? "user");
            ins.Parameters.AddWithValue("@ob", Math.Round(openingBalance, 2));
            ins.Parameters.AddWithValue("@n", (notes ?? "").Trim());
            ins.Parameters.AddWithValue("@oa", nowStr);
            return Convert.ToInt32(await ins.ExecuteScalarAsync());
        });

        await _session.LogActivityAsync("فتح وردية صندوق", $"وردية #{id} - رصيد افتتاحي: {openingBalance:N2}");
        return id;
    }

    public async Task<(double ExpectedCash, double Variance)> CloseShiftAsync(int shiftId, double actualCash, string notes)
    {
        if (actualCash < 0) throw new InvalidOperationException("النقدية الفعلية بالدرج يجب أن تكون صفراً أو أكبر.");
        string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

        var res = await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            double openBal = 0;
            string openedAt = "", existingNotes = "";
            await using (var sel = new NpgsqlCommand("SELECT opening_balance, opened_at, COALESCE(notes, '') FROM cash_shifts WHERE id = @id AND store_id = @s AND status = 'open' FOR UPDATE", conn, tx))
            {
                sel.Parameters.AddWithValue("@id", shiftId);
                sel.Parameters.AddWithValue("@s", _session.ActiveStoreId);
                await using var r = await sel.ExecuteReaderAsync();
                if (!await r.ReadAsync()) throw new InvalidOperationException("الوردية غير موجودة أو مغلقة مسبقاً.");
                openBal = r.GetDouble(0);
                openedAt = r.GetString(1);
                existingNotes = r.GetString(2);
            }

            double cIn = 0, cOut = 0;
            await using (var cfCmd = new NpgsqlCommand(@"
                SELECT COALESCE(SUM(CASE WHEN type = 'IN' AND COALESCE(payment_method, 'cash') <> 'wallet' THEN amount ELSE 0 END), 0),
                       COALESCE(SUM(CASE WHEN type = 'OUT' AND COALESCE(payment_method, 'cash') <> 'wallet' THEN amount ELSE 0 END), 0)
                FROM cash_flow WHERE store_id = @s AND date >= @oa", conn, tx))
            {
                cfCmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
                cfCmd.Parameters.AddWithValue("@oa", openedAt);
                await using var r = await cfCmd.ExecuteReaderAsync();
                if (await r.ReadAsync()) { cIn = r.GetDouble(0); cOut = r.GetDouble(1); }
            }

            double expected = Math.Round(openBal + cIn - cOut, 2);
            double variance = Math.Round(actualCash - expected, 2);
            string combinedNotes = string.IsNullOrWhiteSpace(notes)
                ? existingNotes
                : (string.IsNullOrWhiteSpace(existingNotes) ? notes.Trim() : $"{existingNotes} | {notes.Trim()}");

            await using (var upd = new NpgsqlCommand(@"
                UPDATE cash_shifts SET expected_cash = @exp, actual_cash = @act, variance = @var,
                       status = 'closed', notes = @n, closed_at = @ca, closed_by = @cb
                WHERE id = @id AND store_id = @s", conn, tx))
            {
                upd.Parameters.AddWithValue("@exp", expected);
                upd.Parameters.AddWithValue("@act", Math.Round(actualCash, 2));
                upd.Parameters.AddWithValue("@var", variance);
                upd.Parameters.AddWithValue("@n", combinedNotes);
                upd.Parameters.AddWithValue("@ca", nowStr);
                upd.Parameters.AddWithValue("@cb", _session.CurrentUser?.Username ?? "user");
                upd.Parameters.AddWithValue("@id", shiftId);
                upd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
                await upd.ExecuteNonQueryAsync();
            }

            if (Math.Abs(variance) > 0.005)
            {
                if (variance < 0)
                {
                    double shortage = Math.Round(Math.Abs(variance), 2);
                    await AccountingHelper.RecordJournalEntryAsync(conn, tx, _session.ActiveStoreId, nowStr,
                        $"تسوية عجز وردية #{shiftId}",
                        new()
                        {
                            new() { Code = "5201", Debit = shortage, Memo = $"عجز صندوق وردية #{shiftId}" },
                            new() { Code = "1001", Credit = shortage, Memo = $"تسوية درج وردية #{shiftId}" },
                        }, "shift", shiftId.ToString(), _session.CurrentUser?.Username ?? "user");
                }
                else
                {
                    double surplus = Math.Round(variance, 2);
                    await AccountingHelper.RecordJournalEntryAsync(conn, tx, _session.ActiveStoreId, nowStr,
                        $"تسوية فائض وردية #{shiftId}",
                        new()
                        {
                            new() { Code = "1001", Debit = surplus, Memo = $"فائض صندوق وردية #{shiftId}" },
                            new() { Code = "4002", Credit = surplus, Memo = $"فروقات إقفال وردية #{shiftId}" },
                        }, "shift", shiftId.ToString(), _session.CurrentUser?.Username ?? "user");
                }
            }
            return (expected, variance);
        });

        await _session.LogActivityAsync("إقفال وردية صندوق", $"وردية #{shiftId} - متوقع: {res.expected:N2} - فعلي: {actualCash:N2} - فرق: {res.variance:N2}");
        await _session.LogAuditAsync("إقفال وردية صندوق", "الورديات والصندوق", $"وردية #{shiftId}", null, new { res.expected, actualCash, res.variance });
        return res;
    }

    public async Task<List<VoucherPrintData>> GetVouchersAsync(string dateFrom = "", string dateTo = "", string voucherType = "")
    {
        var list = new List<VoucherPrintData>();
        await using var conn = await _session.Db.OpenConnectionAsync();
        var conds = new List<string> { "store_id = @s" };
        if (!string.IsNullOrWhiteSpace(dateFrom)) conds.Add("LEFT(voucher_date, 10) >= @df");
        if (!string.IsNullOrWhiteSpace(dateTo)) conds.Add("LEFT(voucher_date, 10) <= @dt");
        if (!string.IsNullOrWhiteSpace(voucherType)) conds.Add("voucher_type = @vt");

        await using var cmd = new NpgsqlCommand($@"
            SELECT id, voucher_number, voucher_type, party_type, party_name, amount, payment_method,
                   COALESCE(wallet_name, '') AS wallet_name, COALESCE(transfer_ref, '') AS transfer_ref,
                   COALESCE(notes, '') AS notes, voucher_date, COALESCE(username, '') AS username
            FROM vouchers
            WHERE {string.Join(" AND ", conds)}
            ORDER BY id DESC LIMIT 200", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        if (!string.IsNullOrWhiteSpace(dateFrom)) cmd.Parameters.AddWithValue("@df", dateFrom);
        if (!string.IsNullOrWhiteSpace(dateTo)) cmd.Parameters.AddWithValue("@dt", dateTo);
        if (!string.IsNullOrWhiteSpace(voucherType)) cmd.Parameters.AddWithValue("@vt", voucherType);

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new VoucherPrintData
            {
                Id = DbConnectionManager.GetInt(r, "id"),
                VoucherNumber = DbConnectionManager.GetString(r, "voucher_number"),
                VoucherType = DbConnectionManager.GetString(r, "voucher_type"),
                PartyType = DbConnectionManager.GetString(r, "party_type"),
                PartyName = DbConnectionManager.GetString(r, "party_name"),
                Amount = Math.Round(DbConnectionManager.GetDouble(r, "amount"), 2),
                PaymentMethod = DbConnectionManager.GetString(r, "payment_method", "نقدي"),
                WalletName = DbConnectionManager.GetString(r, "wallet_name"),
                TransferRef = DbConnectionManager.GetString(r, "transfer_ref"),
                Notes = DbConnectionManager.GetString(r, "notes"),
                VoucherDate = DbConnectionManager.GetString(r, "voucher_date"),
                Username = DbConnectionManager.GetString(r, "username"),
            });
        }
        return list;
    }

    public async Task<VoucherPrintData> CreateVoucherAsync(
        string voucherType, string partyType, int? partyId, string partyName,
        double amount, string paymentMethod, string walletName, string transferRef, string notes)
    {
        if (amount <= 0) throw new InvalidOperationException("مبلغ السند يجب أن يكون أكبر من صفر.");
        voucherType = voucherType == "payment" ? "payment" : "receipt";
        bool isWallet = paymentMethod == "wallet" || paymentMethod.Contains("محفظة");
        string pmLabel = isWallet ? "محفظة إلكترونية" : "نقدي";
        string cashCode = isWallet ? "1002" : "1001";
        string cfMethod = isWallet ? "wallet" : "cash";
        string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

        var created = await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            int storeId = _session.ActiveStoreId;
            string resolvedParty = (partyName ?? "").Trim();
            string counterCode = voucherType == "receipt" ? "4002" : "5101";

            if (partyType == "customer" && partyId is > 0)
            {
                await using var sel = new NpgsqlCommand("SELECT name FROM customers WHERE id = @id AND store_id = @s FOR UPDATE", conn, tx);
                sel.Parameters.AddWithValue("@id", partyId.Value);
                sel.Parameters.AddWithValue("@s", storeId);
                var n = await sel.ExecuteScalarAsync() as string ?? throw new InvalidOperationException("العميل المحدد غير موجود.");
                resolvedParty = n;
                counterCode = "1101";
                if (voucherType == "receipt")
                {
                    await using var upd = new NpgsqlCommand("UPDATE customers SET total_debt = GREATEST(0, COALESCE(total_debt, 0) - @a), last_payment_date = @d, updated_at = CURRENT_TIMESTAMP WHERE id = @id AND store_id = @s", conn, tx);
                    upd.Parameters.AddWithValue("@a", amount);
                    upd.Parameters.AddWithValue("@d", nowStr);
                    upd.Parameters.AddWithValue("@id", partyId.Value);
                    upd.Parameters.AddWithValue("@s", storeId);
                    await upd.ExecuteNonQueryAsync();
                }
                else
                {
                    await using var upd = new NpgsqlCommand("UPDATE customers SET total_debt = COALESCE(total_debt, 0) + @a, updated_at = CURRENT_TIMESTAMP WHERE id = @id AND store_id = @s", conn, tx);
                    upd.Parameters.AddWithValue("@a", amount);
                    upd.Parameters.AddWithValue("@id", partyId.Value);
                    upd.Parameters.AddWithValue("@s", storeId);
                    await upd.ExecuteNonQueryAsync();
                }
            }
            else if (partyType == "supplier" && partyId is > 0)
            {
                await using var sel = new NpgsqlCommand("SELECT name FROM suppliers WHERE id = @id AND store_id = @s FOR UPDATE", conn, tx);
                sel.Parameters.AddWithValue("@id", partyId.Value);
                sel.Parameters.AddWithValue("@s", storeId);
                var n = await sel.ExecuteScalarAsync() as string ?? throw new InvalidOperationException("المورد المحدد غير موجود.");
                resolvedParty = n;
                counterCode = "2001";
                if (voucherType == "payment")
                {
                    await using var upd = new NpgsqlCommand("UPDATE suppliers SET total_debt = GREATEST(0, COALESCE(total_debt, 0) - @a), updated_at = CURRENT_TIMESTAMP WHERE id = @id AND store_id = @s", conn, tx);
                    upd.Parameters.AddWithValue("@a", amount);
                    upd.Parameters.AddWithValue("@id", partyId.Value);
                    upd.Parameters.AddWithValue("@s", storeId);
                    await upd.ExecuteNonQueryAsync();

                    await using var insPay = new NpgsqlCommand("INSERT INTO supplier_payments (store_id, supplier_id, payment_date, amount, notes, username) VALUES (@s, @sid, @pd, @a, @n, @u)", conn, tx);
                    insPay.Parameters.AddWithValue("@s", storeId);
                    insPay.Parameters.AddWithValue("@sid", partyId.Value);
                    insPay.Parameters.AddWithValue("@pd", nowStr);
                    insPay.Parameters.AddWithValue("@a", amount);
                    insPay.Parameters.AddWithValue("@n", $"سند صرف - {notes}");
                    insPay.Parameters.AddWithValue("@u", _session.CurrentUser?.Username ?? "user");
                    await insPay.ExecuteNonQueryAsync();
                }
                else
                {
                    await using var upd = new NpgsqlCommand("UPDATE suppliers SET total_debt = COALESCE(total_debt, 0) + @a, updated_at = CURRENT_TIMESTAMP WHERE id = @id AND store_id = @s", conn, tx);
                    upd.Parameters.AddWithValue("@a", amount);
                    upd.Parameters.AddWithValue("@id", partyId.Value);
                    upd.Parameters.AddWithValue("@s", storeId);
                    await upd.ExecuteNonQueryAsync();
                }
            }

            if (string.IsNullOrWhiteSpace(resolvedParty))
                resolvedParty = voucherType == "receipt" ? "مقبوضات عامة" : "مدفوعات عامة";

            long seq;
            await using (var seqCmd = new NpgsqlCommand("SELECT nextval('voucher_seq')", conn, tx))
                seq = Convert.ToInt64(await seqCmd.ExecuteScalarAsync());
            string vNum = $"VCH-{DateTime.Now:yyyyMMdd}-{seq}";

            int vid;
            await using (var ins = new NpgsqlCommand(@"
                INSERT INTO vouchers (store_id, voucher_number, voucher_type, party_type, party_id, party_name,
                                      amount, account_code, payment_method, wallet_name, transfer_ref, notes, voucher_date, username)
                VALUES (@s, @vn, @vt, @pt, @pid, @pn, @amt, @ac, @pm, @wn, @tr, @n, @vd, @u) RETURNING id", conn, tx))
            {
                ins.Parameters.AddWithValue("@s", storeId);
                ins.Parameters.AddWithValue("@vn", vNum);
                ins.Parameters.AddWithValue("@vt", voucherType);
                ins.Parameters.AddWithValue("@pt", partyType);
                ins.Parameters.AddWithValue("@pid", (object?)partyId ?? DBNull.Value);
                ins.Parameters.AddWithValue("@pn", resolvedParty);
                ins.Parameters.AddWithValue("@amt", Math.Round(amount, 2));
                ins.Parameters.AddWithValue("@ac", counterCode);
                ins.Parameters.AddWithValue("@pm", pmLabel);
                ins.Parameters.AddWithValue("@wn", isWallet ? walletName : "");
                ins.Parameters.AddWithValue("@tr", isWallet ? transferRef : "");
                ins.Parameters.AddWithValue("@n", (notes ?? "").Trim());
                ins.Parameters.AddWithValue("@vd", nowStr);
                ins.Parameters.AddWithValue("@u", _session.CurrentUser?.Username ?? "user");
                vid = Convert.ToInt32(await ins.ExecuteScalarAsync());
            }

            await using (var cf = new NpgsqlCommand(@"
                INSERT INTO cash_flow (store_id, date, type, category, amount, invoice_number, notes, customer_id, payment_method, wallet_name, transfer_ref)
                VALUES (@s, @d, @t, @cat, @amt, @inv, @n, @cid, @pm, @wn, @tr)", conn, tx))
            {
                cf.Parameters.AddWithValue("@s", storeId);
                cf.Parameters.AddWithValue("@d", nowStr);
                cf.Parameters.AddWithValue("@t", voucherType == "receipt" ? "IN" : "OUT");
                cf.Parameters.AddWithValue("@cat", voucherType == "receipt" ? "سند قبض" : "سند صرف");
                cf.Parameters.AddWithValue("@amt", Math.Round(amount, 2));
                cf.Parameters.AddWithValue("@inv", vNum);
                cf.Parameters.AddWithValue("@n", $"{(voucherType == "receipt" ? "سند قبض من" : "سند صرف إلى")}: {resolvedParty} ({notes})");
                cf.Parameters.AddWithValue("@cid", partyType == "customer" && partyId is > 0 ? partyId.Value : DBNull.Value);
                cf.Parameters.AddWithValue("@pm", cfMethod);
                cf.Parameters.AddWithValue("@wn", isWallet ? walletName : "");
                cf.Parameters.AddWithValue("@tr", isWallet ? transferRef : "");
                await cf.ExecuteNonQueryAsync();
            }

            var jLines = voucherType == "receipt"
                ? new List<JournalLineInput>
                {
                    new() { Code = cashCode, Debit = amount, Memo = $"سند قبض {vNum}" },
                    new() { Code = counterCode, Credit = amount, Memo = $"{resolvedParty} - {notes}" },
                }
                : new List<JournalLineInput>
                {
                    new() { Code = counterCode, Debit = amount, Memo = $"{resolvedParty} - {notes}" },
                    new() { Code = cashCode, Credit = amount, Memo = $"سند صرف {vNum}" },
                };
            await AccountingHelper.RecordJournalEntryAsync(conn, tx, storeId, nowStr,
                $"{(voucherType == "receipt" ? "سند قبض" : "سند صرف")} {vNum} - {resolvedParty}",
                jLines, "voucher", vNum, _session.CurrentUser?.Username ?? "user");

            return new VoucherPrintData
            {
                Id = vid,
                VoucherNumber = vNum,
                VoucherType = voucherType,
                PartyType = partyType,
                PartyName = resolvedParty,
                Amount = Math.Round(amount, 2),
                PaymentMethod = pmLabel,
                WalletName = isWallet ? walletName : "",
                TransferRef = isWallet ? transferRef : "",
                Notes = (notes ?? "").Trim(),
                VoucherDate = nowStr,
                Username = _session.CurrentUser?.Username ?? "user",
            };
        });

        await _session.LogActivityAsync(voucherType == "receipt" ? "سند قبض" : "سند صرف", $"{created.VoucherNumber} - {created.PartyName} ({amount:N2})");
        return created;
    }
}
