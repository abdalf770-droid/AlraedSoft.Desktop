using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AlraedSoft.Desktop.Data;
using AlraedSoft.Desktop.Models;
using AlraedSoft.Desktop.Security;
using Npgsql;

namespace AlraedSoft.Desktop.Services;

public sealed record EmployeeRowDto(int Id, string Fullname, string Username, string Role, List<string> Permissions, double BaseSalary, double CommissionRate);
public sealed record AdvanceRowDto(int Id, int UserId, string EmployeeName, double Amount, string AdvanceDate, string Notes, string Status, string AdvanceType, string ItemDetails, string ReceiptNumber);
public sealed record PayrollRunDto(int Id, string EmployeeName, string PayMonth, double BaseSalary, double Bonuses, double SalesCommission, double Deductions, double AdvancesDeducted, double NetPaid, string PaidDate, string Notes);
public sealed record ClinicAppointmentDto(int Id, int CustomerId, string PatientName, string AppointmentDate, string TreatmentPlan, string SessionNotes, double TotalFee, double PaidAmount, string Status);
public sealed record HotelRoomDto(int Id, string RoomNumber, string RoomType, double NightlyRate, string Status, string Notes, HotelBookingDto? ActiveBooking);
public sealed record HotelBookingDto(int Id, int RoomId, int? CustomerId, string GuestName, string GuestPhone, string CheckInDate, string CheckOutDate, int Nights, double NightlyRate, double ExtraServices, string ServicesNotes, double TotalAmount, double PaidAmount, string Status);
public sealed record AuditLogDto(int Id, string Username, string ActionType, string Section, string TargetRef, string Details, string IpAddress, string CreatedAt);
public sealed record ActivityLogDto(int Id, string Username, string Action, string Details, string IpAddress, string LogDate);
public sealed record BackupLogDto(int Id, string BackupDate, string BackupType, string FilePath);
public sealed record CustomerStatementDto(CustomerRecord Customer, List<(string Date, string Kind, string Reference, double Debit, double Credit, string Notes)> Movements);

public sealed class CustomersHrModulesService
{
    private readonly SessionContext _session;

    public CustomersHrModulesService(SessionContext session)
    {
        _session = session;
    }

    // ==================== Customers / Debtors / Loyalty ====================

    public async Task<List<CustomerRecord>> GetCustomersAsync(string search = "", bool debtorsOnly = false)
    {
        int storeId = _session.ActiveStoreId;
        if (_session.IsOfflineMode || !_session.Db.IsConfigured)
        {
            var off = await _session.Offline.GetCachedCustomersAsync(storeId);
            return off
                .Where(c => (!debtorsOnly || c.TotalDebt > 0.005) &&
                            (string.IsNullOrWhiteSpace(search) || c.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || c.Phone.Contains(search, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        var list = new List<CustomerRecord>();
        await using var conn = await _session.Db.OpenConnectionAsync();
        var conds = new List<string> { "store_id = @s" };
        if (debtorsOnly) conds.Add("COALESCE(total_debt, 0) > 0.005");
        if (!string.IsNullOrWhiteSpace(search)) conds.Add("(name ILIKE @q OR COALESCE(phone, '') ILIKE @q OR COALESCE(file_number, '') ILIKE @q)");

        await using var cmd = new NpgsqlCommand($@"
            SELECT id, store_id, name, COALESCE(phone, '') AS phone, COALESCE(total_debt, 0) AS total_debt,
                   COALESCE(loyalty_points, 0) AS loyalty_points, COALESCE(last_payment_date, '') AS last_payment_date,
                   COALESCE(file_number, '') AS file_number, COALESCE(medical_history, '') AS medical_history,
                   COALESCE(allergies, '') AS allergies, COALESCE(updated_at::text, '') AS updated_at
            FROM customers WHERE {string.Join(" AND ", conds)}
            ORDER BY total_debt DESC, name ASC", conn);
        cmd.Parameters.AddWithValue("@s", storeId);
        if (!string.IsNullOrWhiteSpace(search)) cmd.Parameters.AddWithValue("@q", $"%{search.Trim()}%");

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new CustomerRecord
            {
                Id = DbConnectionManager.GetInt(r, "id"),
                StoreId = storeId,
                Name = DbConnectionManager.GetString(r, "name"),
                Phone = DbConnectionManager.GetString(r, "phone"),
                TotalDebt = Math.Round(DbConnectionManager.GetDouble(r, "total_debt"), 2),
                LoyaltyPoints = Math.Round(DbConnectionManager.GetDouble(r, "loyalty_points"), 2),
                LastPaymentDate = DbConnectionManager.GetString(r, "last_payment_date"),
                FileNumber = DbConnectionManager.GetString(r, "file_number"),
                MedicalHistory = DbConnectionManager.GetString(r, "medical_history"),
                Allergies = DbConnectionManager.GetString(r, "allergies"),
                UpdatedAt = DbConnectionManager.GetString(r, "updated_at"),
            });
        }
        return list;
    }

    public async Task<int> SaveCustomerAsync(CustomerRecord cust)
    {
        if (string.IsNullOrWhiteSpace(cust.Name))
            throw new InvalidOperationException("أدخل اسم العميل / المريض.");
        int storeId = _session.ActiveStoreId;

        int id = await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            if (cust.Id <= 0)
            {
                int newId;
                await using (var ins = new NpgsqlCommand(@"
                    INSERT INTO customers (store_id, name, phone, total_debt, file_number, medical_history, allergies, loyalty_points)
                    VALUES (@s, @n, @ph, @td, @fn, @mh, @al, @lp) RETURNING id", conn, tx))
                {
                    ins.Parameters.AddWithValue("@s", storeId);
                    ins.Parameters.AddWithValue("@n", cust.Name.Trim());
                    ins.Parameters.AddWithValue("@ph", (cust.Phone ?? "").Trim());
                    ins.Parameters.AddWithValue("@td", Math.Max(0, Math.Round(cust.TotalDebt, 2)));
                    ins.Parameters.AddWithValue("@fn", (cust.FileNumber ?? "").Trim());
                    ins.Parameters.AddWithValue("@mh", (cust.MedicalHistory ?? "").Trim());
                    ins.Parameters.AddWithValue("@al", (cust.Allergies ?? "").Trim());
                    ins.Parameters.AddWithValue("@lp", Math.Max(0, Math.Round(cust.LoyaltyPoints, 2)));
                    newId = Convert.ToInt32(await ins.ExecuteScalarAsync());
                }

                if (cust.TotalDebt > 0.005)
                {
                    await AccountingHelper.RecordJournalEntryAsync(conn, tx, storeId, DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                        $"رصيد افتتاحي للعميل: {cust.Name.Trim()}",
                        new()
                        {
                            new() { Code = "1101", Debit = Math.Round(cust.TotalDebt, 2), Memo = cust.Name.Trim() },
                            new() { Code = "3001", Credit = Math.Round(cust.TotalDebt, 2), Memo = "رصيد ذمم افتتاحي" },
                        }, "customer_opening", newId.ToString(), _session.CurrentUser?.Username ?? "user");
                }
                return newId;
            }
            else
            {
                await using var upd = new NpgsqlCommand(@"
                    UPDATE customers SET name = @n, phone = @ph, file_number = @fn, medical_history = @mh, allergies = @al, updated_at = CURRENT_TIMESTAMP
                    WHERE id = @id AND store_id = @s", conn, tx);
                upd.Parameters.AddWithValue("@n", cust.Name.Trim());
                upd.Parameters.AddWithValue("@ph", (cust.Phone ?? "").Trim());
                upd.Parameters.AddWithValue("@fn", (cust.FileNumber ?? "").Trim());
                upd.Parameters.AddWithValue("@mh", (cust.MedicalHistory ?? "").Trim());
                upd.Parameters.AddWithValue("@al", (cust.Allergies ?? "").Trim());
                upd.Parameters.AddWithValue("@id", cust.Id);
                upd.Parameters.AddWithValue("@s", storeId);
                await upd.ExecuteNonQueryAsync();
                return cust.Id;
            }
        });
        await _session.LogActivityAsync(cust.Id <= 0 ? "إضافة عميل" : "تعديل عميل", cust.Name);
        return id;
    }

    public async Task<bool> RecordCustomerDebtPaymentAsync(int customerId, double amount, string notes, string paymentMethod = "cash", string walletName = "", string transferRef = "")
    {
        if (amount <= 0) throw new InvalidOperationException("مبلغ التسديد يجب أن يكون أكبر من صفر.");
        int storeId = _session.ActiveStoreId;
        string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        paymentMethod = paymentMethod == "wallet" ? "wallet" : "cash";
        if (paymentMethod == "wallet" && string.IsNullOrWhiteSpace(walletName)) walletName = "محفظة إلكترونية";

        if (_session.IsOfflineMode || !_session.Db.IsConfigured)
        {
            var cList = await _session.Offline.GetCachedCustomersAsync(storeId);
            var cust = cList.FirstOrDefault(c => c.Id == customerId) ?? throw new InvalidOperationException("العميل غير موجود محلياً.");
            await _session.Offline.AdjustCachedCustomerDebtAsync(storeId, customerId, -amount);
            await _session.Offline.EnqueueOperationAsync(new PendingOfflineOp
            {
                ClientTxId = $"off-pay-{Guid.NewGuid():N}",
                OpType = "debt_payment",
                StoreId = storeId,
                CreatedAt = nowStr,
                PayloadJson = JsonSerializer.Serialize(new OfflineSyncService.OfflineDebtPaymentPayload
                {
                    CustomerId = customerId,
                    CustomerName = cust.Name,
                    Amount = Math.Round(amount, 2),
                    PaymentDate = nowStr,
                    Notes = notes ?? "",
                    PaymentMethod = paymentMethod,
                    WalletName = walletName,
                    TransferRef = transferRef,
                    Username = _session.CurrentUser?.Username ?? "offline",
                }),
            });
            return true;
        }

        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            string cName = "";
            await using (var sel = new NpgsqlCommand("SELECT name FROM customers WHERE id = @id AND store_id = @s FOR UPDATE", conn, tx))
            {
                sel.Parameters.AddWithValue("@id", customerId);
                sel.Parameters.AddWithValue("@s", storeId);
                cName = await sel.ExecuteScalarAsync() as string ?? throw new InvalidOperationException("العميل غير موجود.");
            }

            await using (var upd = new NpgsqlCommand(@"
                UPDATE customers SET total_debt = GREATEST(0, COALESCE(total_debt, 0) - @amt),
                                     last_payment_date = @d, updated_at = CURRENT_TIMESTAMP
                WHERE id = @id AND store_id = @s", conn, tx))
            {
                upd.Parameters.AddWithValue("@amt", Math.Round(amount, 2));
                upd.Parameters.AddWithValue("@d", nowStr);
                upd.Parameters.AddWithValue("@id", customerId);
                upd.Parameters.AddWithValue("@s", storeId);
                await upd.ExecuteNonQueryAsync();
            }

            await using (var cf = new NpgsqlCommand(@"
                INSERT INTO cash_flow (store_id, date, type, category, amount, notes, customer_id, payment_method, wallet_name, transfer_ref)
                VALUES (@s, @d, 'IN', 'تسديد دين', @amt, @n, @cid, @pm, @wn, @tr)", conn, tx))
            {
                cf.Parameters.AddWithValue("@s", storeId);
                cf.Parameters.AddWithValue("@d", nowStr);
                cf.Parameters.AddWithValue("@amt", Math.Round(amount, 2));
                cf.Parameters.AddWithValue("@n", $"سداد دين العميل {cName}: {notes}");
                cf.Parameters.AddWithValue("@cid", customerId);
                cf.Parameters.AddWithValue("@pm", paymentMethod);
                cf.Parameters.AddWithValue("@wn", paymentMethod == "wallet" ? walletName : "");
                cf.Parameters.AddWithValue("@tr", paymentMethod == "wallet" ? transferRef : "");
                await cf.ExecuteNonQueryAsync();
            }

            await AccountingHelper.RecordJournalEntryAsync(conn, tx, storeId, nowStr,
                $"تحصيل دين العميل: {cName}",
                new()
                {
                    new() { Code = paymentMethod == "wallet" ? "1002" : "1001", Debit = Math.Round(amount, 2), Memo = $"سداد {cName}" },
                    new() { Code = "1101", Credit = Math.Round(amount, 2), Memo = notes ?? cName },
                }, "debt_payment", customerId.ToString(), _session.CurrentUser?.Username ?? "user");
        });

        await _session.LogActivityAsync("تسديد دين عميل", $"عميل #{customerId} مبلغ {amount:N2}");
        return false;
    }

    public async Task AdjustLoyaltyPointsAsync(int customerId, double deltaPoints)
    {
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(@"
            UPDATE customers SET loyalty_points = GREATEST(0, COALESCE(loyalty_points, 0) + @d), updated_at = CURRENT_TIMESTAMP
            WHERE id = @id AND store_id = @s", conn);
        cmd.Parameters.AddWithValue("@d", Math.Round(deltaPoints, 2));
        cmd.Parameters.AddWithValue("@id", customerId);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<CustomerStatementDto?> GetCustomerStatementAsync(int customerId)
    {
        var cust = (await GetCustomersAsync()).FirstOrDefault(c => c.Id == customerId);
        if (cust is null) return null;

        var rows = new List<(string Date, string Kind, string Reference, double Debit, double Credit, string Notes)>();
        await using var conn = await _session.Db.OpenConnectionAsync();

        await using (var invCmd = new NpgsqlCommand(@"
            SELECT date, COALESCE(receipt_number, id::text) AS rec, COALESCE(net_total, total, 0) AS amt, payment_type
            FROM invoices WHERE store_id = @s AND customer_id = @cid ORDER BY id ASC", conn))
        {
            invCmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
            invCmd.Parameters.AddWithValue("@cid", customerId);
            await using var r = await invCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                string pt = DbConnectionManager.GetString(r, "payment_type");
                double amt = Math.Round(DbConnectionManager.GetDouble(r, "amt"), 2);
                rows.Add((DbConnectionManager.GetString(r, "date"), pt == "credit" ? "فاتورة آجلة" : "فاتورة مدفوعة",
                    DbConnectionManager.GetString(r, "rec"), pt == "credit" ? amt : 0, pt == "credit" ? 0 : amt, pt));
            }
        }

        await using (var cfCmd = new NpgsqlCommand(@"
            SELECT date, category, COALESCE(invoice_number, '') AS rec, amount, COALESCE(notes, '') AS notes
            FROM cash_flow WHERE store_id = @s AND customer_id = @cid AND category IN ('تسديد دين', 'سداد ديون', 'سند قبض') ORDER BY id ASC", conn))
        {
            cfCmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
            cfCmd.Parameters.AddWithValue("@cid", customerId);
            await using var r = await cfCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                rows.Add((DbConnectionManager.GetString(r, "date"), DbConnectionManager.GetString(r, "category"),
                    DbConnectionManager.GetString(r, "rec"), 0, Math.Round(DbConnectionManager.GetDouble(r, "amount"), 2),
                    DbConnectionManager.GetString(r, "notes")));
            }
        }

        return new CustomerStatementDto(cust, rows.OrderBy(x => x.Date).ToList());
    }

    // ==================== Employees & Payroll ====================

    public async Task<List<EmployeeRowDto>> GetEmployeesAsync()
    {
        var list = new List<EmployeeRowDto>();
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(@"
            SELECT id, COALESCE(fullname, '') AS fn, username, COALESCE(role, 'employee') AS role,
                   permissions, COALESCE(base_salary, 0) AS bs, COALESCE(commission_rate, 0) AS cr
            FROM users WHERE store_id = @s AND role <> 'super_admin' ORDER BY id ASC", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new EmployeeRowDto(
                DbConnectionManager.GetInt(r, "id"),
                DbConnectionManager.GetString(r, "fn"),
                DbConnectionManager.GetString(r, "username"),
                DbConnectionManager.GetString(r, "role"),
                SessionContext.ParsePermissionsColumn(r.GetValue(r.GetOrdinal("permissions"))),
                Math.Round(DbConnectionManager.GetDouble(r, "bs"), 2),
                Math.Round(DbConnectionManager.GetDouble(r, "cr"), 2)));
        }
        return list;
    }

    public async Task SaveEmployeeAsync(int? id, string fullname, string username, string password, List<string> permissions, double baseSalary, double commissionRate)
    {
        if (string.IsNullOrWhiteSpace(fullname) || string.IsNullOrWhiteSpace(username))
            throw new InvalidOperationException("أدخل الاسم الكامل واسم المستخدم للموظف.");

        var cleanPerms = permissions.Where(p => PermissionKeys.All.Contains(p)).Distinct().ToArray();
        await using var conn = await _session.Db.OpenConnectionAsync();

        if (id is null or <= 0)
        {
            if (string.IsNullOrEmpty(password) || password.Length < 4)
                throw new InvalidOperationException("كلمة مرور الموظف يجب أن تكون 4 أحرف على الأقل.");
            await _session.EnforceQuotaAsync("users");

            await using (var dup = new NpgsqlCommand("SELECT 1 FROM users WHERE username = @u", conn))
            {
                dup.Parameters.AddWithValue("@u", username.Trim());
                if (await dup.ExecuteScalarAsync() is not null)
                    throw new InvalidOperationException("اسم المستخدم مستخدم بالفعل.");
            }

            await using var ins = new NpgsqlCommand(@"
                INSERT INTO users (store_id, fullname, username, password, role, permissions, base_salary, commission_rate)
                VALUES (@s, @fn, @u, @pw, 'employee', @p, @bs, @cr)", conn);
            ins.Parameters.AddWithValue("@s", _session.ActiveStoreId);
            ins.Parameters.AddWithValue("@fn", fullname.Trim());
            ins.Parameters.AddWithValue("@u", username.Trim());
            ins.Parameters.AddWithValue("@pw", PasswordHasher.HashPassword(password));
            ins.Parameters.AddWithValue("@p", cleanPerms);
            ins.Parameters.AddWithValue("@bs", Math.Max(0, Math.Round(baseSalary, 2)));
            ins.Parameters.AddWithValue("@cr", Math.Clamp(Math.Round(commissionRate, 2), 0, 100));
            await ins.ExecuteNonQueryAsync();
            await _session.LogActivityAsync("إضافة موظف", username.Trim());
        }
        else
        {
            if (!string.IsNullOrEmpty(password))
            {
                await using var upd = new NpgsqlCommand(@"
                    UPDATE users SET fullname = @fn, permissions = @p, base_salary = @bs, commission_rate = @cr, password = @pw
                    WHERE id = @id AND store_id = @s AND role <> 'super_admin'", conn);
                upd.Parameters.AddWithValue("@fn", fullname.Trim());
                upd.Parameters.AddWithValue("@p", cleanPerms);
                upd.Parameters.AddWithValue("@bs", Math.Max(0, Math.Round(baseSalary, 2)));
                upd.Parameters.AddWithValue("@cr", Math.Clamp(Math.Round(commissionRate, 2), 0, 100));
                upd.Parameters.AddWithValue("@pw", PasswordHasher.HashPassword(password));
                upd.Parameters.AddWithValue("@id", id.Value);
                upd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
                await upd.ExecuteNonQueryAsync();
            }
            else
            {
                await using var upd = new NpgsqlCommand(@"
                    UPDATE users SET fullname = @fn, permissions = @p, base_salary = @bs, commission_rate = @cr
                    WHERE id = @id AND store_id = @s AND role <> 'super_admin'", conn);
                upd.Parameters.AddWithValue("@fn", fullname.Trim());
                upd.Parameters.AddWithValue("@p", cleanPerms);
                upd.Parameters.AddWithValue("@bs", Math.Max(0, Math.Round(baseSalary, 2)));
                upd.Parameters.AddWithValue("@cr", Math.Clamp(Math.Round(commissionRate, 2), 0, 100));
                upd.Parameters.AddWithValue("@id", id.Value);
                upd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
                await upd.ExecuteNonQueryAsync();
            }
            await _session.LogActivityAsync("تعديل بيانات موظف", fullname.Trim());
        }
    }

    public async Task DeleteEmployeeAsync(int id)
    {
        if (_session.CurrentUser?.UserId == id)
            throw new InvalidOperationException("لا يمكنك حذف حسابك النشط.");
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("DELETE FROM users WHERE id = @id AND store_id = @s AND role NOT IN ('store_admin', 'admin', 'super_admin')", conn);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<(List<EmployeeRowDto> Employees, List<AdvanceRowDto> OpenAdvances, List<PayrollRunDto> Runs, Dictionary<int, (double SalesTotal, double CommissionEarned)> LiveCommissions)>
        GetPayrollDashboardAsync(string payMonth)
    {
        var emps = await GetEmployeesAsync();
        var advs = new List<AdvanceRowDto>();
        var runs = new List<PayrollRunDto>();
        var comms = new Dictionary<int, (double SalesTotal, double CommissionEarned)>();
        int storeId = _session.ActiveStoreId;
        string monthPrefix = (string.IsNullOrWhiteSpace(payMonth) ? DateTime.Now.ToString("yyyy-MM") : payMonth.Trim()) + "%";

        await using var conn = await _session.Db.OpenConnectionAsync();
        await using (var aCmd = new NpgsqlCommand(@"
            SELECT id, user_id, employee_name, amount, advance_date, COALESCE(notes, '') AS notes, status,
                   COALESCE(advance_type, 'cash') AS at, COALESCE(item_details, '') AS idtl, COALESCE(receipt_number, '') AS rec
            FROM employee_advances WHERE store_id = @s AND status = 'open' ORDER BY id DESC", conn))
        {
            aCmd.Parameters.AddWithValue("@s", storeId);
            await using var r = await aCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                advs.Add(new AdvanceRowDto(
                    DbConnectionManager.GetInt(r, "id"),
                    DbConnectionManager.GetInt(r, "user_id"),
                    DbConnectionManager.GetString(r, "employee_name"),
                    Math.Round(DbConnectionManager.GetDouble(r, "amount"), 2),
                    DbConnectionManager.GetString(r, "advance_date"),
                    DbConnectionManager.GetString(r, "notes"),
                    DbConnectionManager.GetString(r, "status"),
                    DbConnectionManager.GetString(r, "at", "cash"),
                    DbConnectionManager.GetString(r, "idtl"),
                    DbConnectionManager.GetString(r, "rec")));
            }
        }

        await using (var rCmd = new NpgsqlCommand(@"
            SELECT id, employee_name, pay_month, base_salary, bonuses, COALESCE(sales_commission, 0) AS sc,
                   deductions, advances_deducted, net_paid, paid_date, COALESCE(notes, '') AS notes
            FROM payroll_runs WHERE store_id = @s ORDER BY id DESC LIMIT 100", conn))
        {
            rCmd.Parameters.AddWithValue("@s", storeId);
            await using var r = await rCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                runs.Add(new PayrollRunDto(
                    DbConnectionManager.GetInt(r, "id"),
                    DbConnectionManager.GetString(r, "employee_name"),
                    DbConnectionManager.GetString(r, "pay_month"),
                    Math.Round(DbConnectionManager.GetDouble(r, "base_salary"), 2),
                    Math.Round(DbConnectionManager.GetDouble(r, "bonuses"), 2),
                    Math.Round(DbConnectionManager.GetDouble(r, "sc"), 2),
                    Math.Round(DbConnectionManager.GetDouble(r, "deductions"), 2),
                    Math.Round(DbConnectionManager.GetDouble(r, "advances_deducted"), 2),
                    Math.Round(DbConnectionManager.GetDouble(r, "net_paid"), 2),
                    DbConnectionManager.GetString(r, "paid_date"),
                    DbConnectionManager.GetString(r, "notes")));
            }
        }

        foreach (var e in emps)
        {
            await using var cCmd = new NpgsqlCommand(@"
                SELECT COALESCE(SUM(COALESCE(net_total, total, 0)), 0)
                FROM invoices
                WHERE store_id = @s AND (seller_user_id = @uid OR seller_username = @un) AND COALESCE(date::text, '') LIKE @mp", conn);
            cCmd.Parameters.AddWithValue("@s", storeId);
            cCmd.Parameters.AddWithValue("@uid", e.Id);
            cCmd.Parameters.AddWithValue("@un", e.Username);
            cCmd.Parameters.AddWithValue("@mp", monthPrefix);
            double salesTot = Math.Round(Convert.ToDouble(await cCmd.ExecuteScalarAsync()), 2);
            double comm = Math.Round(salesTot * (e.CommissionRate / 100.0), 2);
            comms[e.Id] = (salesTot, comm);
        }

        return (emps, advs, runs, comms);
    }

    public async Task RecordEmployeeAdvanceAsync(int userId, double amount, string notes)
    {
        if (amount <= 0) throw new InvalidOperationException("مبلغ السلفة يجب أن يكون أكبر من صفر.");
        string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            int storeId = _session.ActiveStoreId;
            string empName = "";
            await using (var sel = new NpgsqlCommand("SELECT COALESCE(NULLIF(fullname, ''), username) FROM users WHERE id = @id AND store_id = @s", conn, tx))
            {
                sel.Parameters.AddWithValue("@id", userId);
                sel.Parameters.AddWithValue("@s", storeId);
                empName = await sel.ExecuteScalarAsync() as string ?? throw new InvalidOperationException("الموظف غير موجود.");
            }

            int advId;
            await using (var ins = new NpgsqlCommand(@"
                INSERT INTO employee_advances (store_id, user_id, employee_name, amount, advance_date, notes, status, username, advance_type)
                VALUES (@s, @uid, @en, @amt, @d, @n, 'open', @u, 'cash') RETURNING id", conn, tx))
            {
                ins.Parameters.AddWithValue("@s", storeId);
                ins.Parameters.AddWithValue("@uid", userId);
                ins.Parameters.AddWithValue("@en", empName);
                ins.Parameters.AddWithValue("@amt", Math.Round(amount, 2));
                ins.Parameters.AddWithValue("@d", nowStr);
                ins.Parameters.AddWithValue("@n", (notes ?? "").Trim());
                ins.Parameters.AddWithValue("@u", _session.CurrentUser?.Username ?? "user");
                advId = Convert.ToInt32(await ins.ExecuteScalarAsync());
            }

            await using (var cf = new NpgsqlCommand(@"
                INSERT INTO cash_flow (store_id, date, type, category, amount, invoice_number, notes, payment_method)
                VALUES (@s, @d, 'OUT', 'سلفة موظف', @amt, @inv, @n, 'cash')", conn, tx))
            {
                cf.Parameters.AddWithValue("@s", storeId);
                cf.Parameters.AddWithValue("@d", nowStr);
                cf.Parameters.AddWithValue("@amt", Math.Round(amount, 2));
                cf.Parameters.AddWithValue("@inv", $"ADV-{advId}");
                cf.Parameters.AddWithValue("@n", $"صرف سلفة للموظف {empName}: {notes}");
                await cf.ExecuteNonQueryAsync();
            }

            await AccountingHelper.RecordJournalEntryAsync(conn, tx, storeId, nowStr,
                $"سلفة موظف: {empName}",
                new()
                {
                    new() { Code = "1105", Debit = Math.Round(amount, 2), Memo = empName },
                    new() { Code = "1001", Credit = Math.Round(amount, 2), Memo = $"سلفة ADV-{advId}" },
                }, "advance", advId.ToString(), _session.CurrentUser?.Username ?? "user");
        });
    }

    public async Task RunEmployeePayrollAsync(int userId, string payMonth, double bonuses, double commission, double deductions, string notes)
    {
        string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        if (string.IsNullOrWhiteSpace(payMonth)) payMonth = DateTime.Now.ToString("yyyy-MM");

        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            int storeId = _session.ActiveStoreId;
            string empName = "";
            double baseSalary = 0;
            await using (var sel = new NpgsqlCommand("SELECT COALESCE(NULLIF(fullname, ''), username), COALESCE(base_salary, 0) FROM users WHERE id = @id AND store_id = @s", conn, tx))
            {
                sel.Parameters.AddWithValue("@id", userId);
                sel.Parameters.AddWithValue("@s", storeId);
                await using var r = await sel.ExecuteReaderAsync();
                if (!await r.ReadAsync()) throw new InvalidOperationException("الموظف غير موجود.");
                empName = r.GetString(0);
                baseSalary = Math.Round(r.GetDouble(1), 2);
            }

            double openAdvSum = 0;
            await using (var advSel = new NpgsqlCommand("SELECT COALESCE(SUM(amount), 0) FROM employee_advances WHERE store_id = @s AND user_id = @uid AND status = 'open'", conn, tx))
            {
                advSel.Parameters.AddWithValue("@s", storeId);
                advSel.Parameters.AddWithValue("@uid", userId);
                openAdvSum = Math.Round(Convert.ToDouble(await advSel.ExecuteScalarAsync()), 2);
            }

            double gross = Math.Round(baseSalary + Math.Max(0, bonuses) + Math.Max(0, commission), 2);
            double netPaid = Math.Round(Math.Max(0, gross - Math.Max(0, deductions) - openAdvSum), 2);

            int runId;
            await using (var ins = new NpgsqlCommand(@"
                INSERT INTO payroll_runs (store_id, user_id, employee_name, pay_month, base_salary, bonuses, sales_commission, deductions, advances_deducted, net_paid, notes, paid_date, username)
                VALUES (@s, @uid, @en, @pm, @bs, @bon, @sc, @ded, @adv, @net, @nt, @pd, @u) RETURNING id", conn, tx))
            {
                ins.Parameters.AddWithValue("@s", storeId);
                ins.Parameters.AddWithValue("@uid", userId);
                ins.Parameters.AddWithValue("@en", empName);
                ins.Parameters.AddWithValue("@pm", payMonth);
                ins.Parameters.AddWithValue("@bs", baseSalary);
                ins.Parameters.AddWithValue("@bon", Math.Max(0, bonuses));
                ins.Parameters.AddWithValue("@sc", Math.Max(0, commission));
                ins.Parameters.AddWithValue("@ded", Math.Max(0, deductions));
                ins.Parameters.AddWithValue("@adv", openAdvSum);
                ins.Parameters.AddWithValue("@net", netPaid);
                ins.Parameters.AddWithValue("@nt", (notes ?? "").Trim());
                ins.Parameters.AddWithValue("@pd", nowStr);
                ins.Parameters.AddWithValue("@u", _session.CurrentUser?.Username ?? "user");
                runId = Convert.ToInt32(await ins.ExecuteScalarAsync());
            }

            if (openAdvSum > 0)
            {
                await using var closeAdv = new NpgsqlCommand("UPDATE employee_advances SET status = 'settled', payroll_run_id = @rid WHERE store_id = @s AND user_id = @uid AND status = 'open'", conn, tx);
                closeAdv.Parameters.AddWithValue("@rid", runId);
                closeAdv.Parameters.AddWithValue("@s", storeId);
                closeAdv.Parameters.AddWithValue("@uid", userId);
                await closeAdv.ExecuteNonQueryAsync();
            }

            if (netPaid > 0.005)
            {
                await using var cf = new NpgsqlCommand(@"
                    INSERT INTO cash_flow (store_id, date, type, category, amount, invoice_number, notes, payment_method)
                    VALUES (@s, @d, 'OUT', 'رواتب وأجور', @amt, @inv, @n, 'cash')", conn, tx);
                cf.Parameters.AddWithValue("@s", storeId);
                cf.Parameters.AddWithValue("@d", nowStr);
                cf.Parameters.AddWithValue("@amt", netPaid);
                cf.Parameters.AddWithValue("@inv", $"PAY-{runId}");
                cf.Parameters.AddWithValue("@n", $"راتب {empName} لشهر {payMonth}");
                await cf.ExecuteNonQueryAsync();
            }

            var jLines = new List<JournalLineInput>
            {
                new() { Code = "5102", Debit = Math.Round(netPaid + openAdvSum, 2), Memo = $"راتب {empName} ({payMonth})" }
            };
            if (netPaid > 0.005) jLines.Add(new() { Code = "1001", Credit = netPaid, Memo = $"صرف راتب PAY-{runId}" });
            if (openAdvSum > 0.005) jLines.Add(new() { Code = "1105", Credit = openAdvSum, Memo = $"تسوية سلف {empName}" });
            await AccountingHelper.RecordJournalEntryAsync(conn, tx, storeId, nowStr,
                $"مسير راتب: {empName} ({payMonth})", jLines, "payroll", runId.ToString(), _session.CurrentUser?.Username ?? "user");
        });
    }

    // ==================== Clinic Appointments & Patients ====================

    public async Task<(List<ClinicAppointmentDto> Appointments, List<CustomerRecord> Patients)> GetClinicDashboardAsync()
    {
        var appts = new List<ClinicAppointmentDto>();
        var patients = await GetCustomersAsync();
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(@"
            SELECT id, customer_id, patient_name, appointment_date, COALESCE(treatment_plan, '') AS tp,
                   COALESCE(session_notes, '') AS sn, total_fee, paid_amount, status
            FROM clinic_appointments WHERE store_id = @s ORDER BY id DESC LIMIT 200", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            appts.Add(new ClinicAppointmentDto(
                DbConnectionManager.GetInt(r, "id"),
                DbConnectionManager.GetInt(r, "customer_id"),
                DbConnectionManager.GetString(r, "patient_name"),
                DbConnectionManager.GetString(r, "appointment_date"),
                DbConnectionManager.GetString(r, "tp"),
                DbConnectionManager.GetString(r, "sn"),
                Math.Round(DbConnectionManager.GetDouble(r, "total_fee"), 2),
                Math.Round(DbConnectionManager.GetDouble(r, "paid_amount"), 2),
                DbConnectionManager.GetString(r, "status")));
        }
        return (appts, patients);
    }

    public async Task SaveClinicAppointmentAsync(int customerId, string apptDate, string treatmentPlan, string notes, double totalFee, double paidAmount, string status)
    {
        if (customerId <= 0) throw new InvalidOperationException("اختر المريض أولاً.");
        string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            int storeId = _session.ActiveStoreId;
            string pName = "";
            await using (var sel = new NpgsqlCommand("SELECT name FROM customers WHERE id = @id AND store_id = @s FOR UPDATE", conn, tx))
            {
                sel.Parameters.AddWithValue("@id", customerId);
                sel.Parameters.AddWithValue("@s", storeId);
                pName = await sel.ExecuteScalarAsync() as string ?? throw new InvalidOperationException("المريض غير موجود.");
            }

            int aid;
            await using (var ins = new NpgsqlCommand(@"
                INSERT INTO clinic_appointments (store_id, customer_id, patient_name, appointment_date, treatment_plan, session_notes, total_fee, paid_amount, status, username)
                VALUES (@s, @cid, @pn, @ad, @tp, @sn, @tf, @pa, @st, @u) RETURNING id", conn, tx))
            {
                ins.Parameters.AddWithValue("@s", storeId);
                ins.Parameters.AddWithValue("@cid", customerId);
                ins.Parameters.AddWithValue("@pn", pName);
                ins.Parameters.AddWithValue("@ad", string.IsNullOrWhiteSpace(apptDate) ? nowStr : apptDate.Trim());
                ins.Parameters.AddWithValue("@tp", (treatmentPlan ?? "").Trim());
                ins.Parameters.AddWithValue("@sn", (notes ?? "").Trim());
                ins.Parameters.AddWithValue("@tf", Math.Max(0, Math.Round(totalFee, 2)));
                ins.Parameters.AddWithValue("@pa", Math.Max(0, Math.Round(paidAmount, 2)));
                ins.Parameters.AddWithValue("@st", string.IsNullOrWhiteSpace(status) ? "مجدول" : status);
                ins.Parameters.AddWithValue("@u", _session.CurrentUser?.Username ?? "user");
                aid = Convert.ToInt32(await ins.ExecuteScalarAsync());
            }

            double debt = Math.Max(0, Math.Round(totalFee - paidAmount, 2));
            if (debt > 0.005)
            {
                await using var updC = new NpgsqlCommand("UPDATE customers SET total_debt = COALESCE(total_debt, 0) + @d, updated_at = CURRENT_TIMESTAMP WHERE id = @cid AND store_id = @s", conn, tx);
                updC.Parameters.AddWithValue("@d", debt);
                updC.Parameters.AddWithValue("@cid", customerId);
                updC.Parameters.AddWithValue("@s", storeId);
                await updC.ExecuteNonQueryAsync();
            }

            if (paidAmount > 0.005)
            {
                await using var cf = new NpgsqlCommand(@"
                    INSERT INTO cash_flow (store_id, date, type, category, amount, invoice_number, notes, customer_id, payment_method)
                    VALUES (@s, @d, 'IN', 'رسوم كشفية وجلسات', @amt, @inv, @n, @cid, 'cash')", conn, tx);
                cf.Parameters.AddWithValue("@s", storeId);
                cf.Parameters.AddWithValue("@d", nowStr);
                cf.Parameters.AddWithValue("@amt", Math.Round(paidAmount, 2));
                cf.Parameters.AddWithValue("@inv", $"CLINIC-{aid}");
                cf.Parameters.AddWithValue("@n", $"رسوم جلسة طبية للمريض {pName}: {treatmentPlan}");
                cf.Parameters.AddWithValue("@cid", customerId);
                await cf.ExecuteNonQueryAsync();
            }

            if (totalFee > 0.005)
            {
                var jLines = new List<JournalLineInput>
                {
                    new() { Code = "4301", Credit = Math.Round(totalFee, 2), Memo = $"إيراد عيادة - {pName}" }
                };
                if (paidAmount > 0.005) jLines.Add(new() { Code = "1001", Debit = Math.Round(paidAmount, 2), Memo = "تحصيل نقدي عيادة" });
                if (debt > 0.005) jLines.Add(new() { Code = "1101", Debit = debt, Memo = $"ذمة المريض {pName}" });
                await AccountingHelper.RecordJournalEntryAsync(conn, tx, storeId, nowStr,
                    $"جلسة طبية #{aid}: {pName}", jLines, "clinic", aid.ToString(), _session.CurrentUser?.Username ?? "user");
            }
        });
    }

    public async Task UpdateClinicAppointmentStatusAsync(int apptId, string status, string sessionNotes)
    {
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("UPDATE clinic_appointments SET status = @st, session_notes = @sn WHERE id = @id AND store_id = @s", conn);
        cmd.Parameters.AddWithValue("@st", status);
        cmd.Parameters.AddWithValue("@sn", sessionNotes ?? "");
        cmd.Parameters.AddWithValue("@id", apptId);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        await cmd.ExecuteNonQueryAsync();
    }

    // ==================== Hotel Rooms & Bookings ====================

    public async Task<(List<HotelRoomDto> Rooms, List<HotelBookingDto> History)> GetHotelDashboardAsync()
    {
        var rooms = new List<HotelRoomDto>();
        var bookings = new List<HotelBookingDto>();
        int storeId = _session.ActiveStoreId;
        await using var conn = await _session.Db.OpenConnectionAsync();

        await using (var bCmd = new NpgsqlCommand(@"
            SELECT id, room_id, customer_id, guest_name, COALESCE(guest_phone, '') AS gp,
                   check_in_date, COALESCE(check_out_date, '') AS co, nights, nightly_rate,
                   extra_services, COALESCE(services_notes, '') AS sn, total_amount, paid_amount, status
            FROM hotel_bookings WHERE store_id = @s ORDER BY id DESC LIMIT 200", conn))
        {
            bCmd.Parameters.AddWithValue("@s", storeId);
            await using var r = await bCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                bookings.Add(new HotelBookingDto(
                    DbConnectionManager.GetInt(r, "id"),
                    DbConnectionManager.GetInt(r, "room_id"),
                    DbConnectionManager.GetNullableInt(r, "customer_id"),
                    DbConnectionManager.GetString(r, "guest_name"),
                    DbConnectionManager.GetString(r, "gp"),
                    DbConnectionManager.GetString(r, "check_in_date"),
                    DbConnectionManager.GetString(r, "co"),
                    DbConnectionManager.GetInt(r, "nights", 1),
                    Math.Round(DbConnectionManager.GetDouble(r, "nightly_rate"), 2),
                    Math.Round(DbConnectionManager.GetDouble(r, "extra_services"), 2),
                    DbConnectionManager.GetString(r, "sn"),
                    Math.Round(DbConnectionManager.GetDouble(r, "total_amount"), 2),
                    Math.Round(DbConnectionManager.GetDouble(r, "paid_amount"), 2),
                    DbConnectionManager.GetString(r, "status")));
            }
        }

        await using (var rCmd = new NpgsqlCommand("SELECT id, room_number, room_type, nightly_rate, status, COALESCE(notes, '') AS notes FROM hotel_rooms WHERE store_id = @s ORDER BY room_number ASC", conn))
        {
            rCmd.Parameters.AddWithValue("@s", storeId);
            await using var r = await rCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                int rid = DbConnectionManager.GetInt(r, "id");
                var activeBk = bookings.FirstOrDefault(b => b.RoomId == rid && b.Status == "checked_in");
                rooms.Add(new HotelRoomDto(
                    rid,
                    DbConnectionManager.GetString(r, "room_number"),
                    DbConnectionManager.GetString(r, "room_type"),
                    Math.Round(DbConnectionManager.GetDouble(r, "nightly_rate"), 2),
                    DbConnectionManager.GetString(r, "status"),
                    DbConnectionManager.GetString(r, "notes"),
                    activeBk));
            }
        }
        return (rooms, bookings);
    }

    public async Task AddHotelRoomAsync(string roomNumber, string roomType, double nightlyRate, string notes)
    {
        if (string.IsNullOrWhiteSpace(roomNumber) || nightlyRate <= 0)
            throw new InvalidOperationException("أدخل رقم الغرفة وسعر الليلة.");
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO hotel_rooms (store_id, room_number, room_type, nightly_rate, status, notes)
            VALUES (@s, @rn, @rt, @nr, 'available', @n)", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        cmd.Parameters.AddWithValue("@rn", roomNumber.Trim());
        cmd.Parameters.AddWithValue("@rt", string.IsNullOrWhiteSpace(roomType) ? "غرفة مفردة" : roomType.Trim());
        cmd.Parameters.AddWithValue("@nr", Math.Round(nightlyRate, 2));
        cmd.Parameters.AddWithValue("@n", (notes ?? "").Trim());
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task SetHotelRoomStatusAsync(int roomId, string status)
    {
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("UPDATE hotel_rooms SET status = @st WHERE id = @id AND store_id = @s", conn);
        cmd.Parameters.AddWithValue("@st", status);
        cmd.Parameters.AddWithValue("@id", roomId);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task CheckinGuestAsync(int roomId, string guestName, string guestPhone, int nights, double advancePaid, string notes)
    {
        if (string.IsNullOrWhiteSpace(guestName) || nights < 1)
            throw new InvalidOperationException("أدخل اسم النزيل وعدد الليالي.");
        string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            int storeId = _session.ActiveStoreId;
            double rate = 0;
            string roomNum = "";
            await using (var sel = new NpgsqlCommand("SELECT room_number, nightly_rate, status FROM hotel_rooms WHERE id = @id AND store_id = @s FOR UPDATE", conn, tx))
            {
                sel.Parameters.AddWithValue("@id", roomId);
                sel.Parameters.AddWithValue("@s", storeId);
                await using var r = await sel.ExecuteReaderAsync();
                if (!await r.ReadAsync()) throw new InvalidOperationException("الغرفة غير موجودة.");
                roomNum = r.GetString(0);
                rate = r.GetDouble(1);
                if (r.GetString(2) == "occupied") throw new InvalidOperationException("الغرفة مشغولة حالياً.");
            }

            double totalAmt = Math.Round(rate * nights, 2);
            int bkId;
            await using (var ins = new NpgsqlCommand(@"
                INSERT INTO hotel_bookings (store_id, room_id, guest_name, guest_phone, check_in_date, nights, nightly_rate, extra_services, services_notes, total_amount, paid_amount, status, username)
                VALUES (@s, @rid, @gn, @gp, @ci, @ng, @nr, 0, @sn, @ta, @pa, 'checked_in', @u) RETURNING id", conn, tx))
            {
                ins.Parameters.AddWithValue("@s", storeId);
                ins.Parameters.AddWithValue("@rid", roomId);
                ins.Parameters.AddWithValue("@gn", guestName.Trim());
                ins.Parameters.AddWithValue("@gp", (guestPhone ?? "").Trim());
                ins.Parameters.AddWithValue("@ci", nowStr);
                ins.Parameters.AddWithValue("@ng", nights);
                ins.Parameters.AddWithValue("@nr", rate);
                ins.Parameters.AddWithValue("@sn", (notes ?? "").Trim());
                ins.Parameters.AddWithValue("@ta", totalAmt);
                ins.Parameters.AddWithValue("@pa", Math.Max(0, Math.Round(advancePaid, 2)));
                ins.Parameters.AddWithValue("@u", _session.CurrentUser?.Username ?? "user");
                bkId = Convert.ToInt32(await ins.ExecuteScalarAsync());
            }

            await using (var updR = new NpgsqlCommand("UPDATE hotel_rooms SET status = 'occupied' WHERE id = @id", conn, tx))
            {
                updR.Parameters.AddWithValue("@id", roomId);
                await updR.ExecuteNonQueryAsync();
            }

            if (advancePaid > 0.005)
            {
                await using var cf = new NpgsqlCommand(@"
                    INSERT INTO cash_flow (store_id, date, type, category, amount, invoice_number, notes, payment_method)
                    VALUES (@s, @d, 'IN', 'إيرادات إقامة وفنادق', @amt, @inv, @n, 'cash')", conn, tx);
                cf.Parameters.AddWithValue("@s", storeId);
                cf.Parameters.AddWithValue("@d", nowStr);
                cf.Parameters.AddWithValue("@amt", Math.Round(advancePaid, 2));
                cf.Parameters.AddWithValue("@inv", $"HTL-{bkId}");
                cf.Parameters.AddWithValue("@n", $"دفعة تسكين غرفة {roomNum} - {guestName.Trim()}");
                await cf.ExecuteNonQueryAsync();

                await AccountingHelper.RecordJournalEntryAsync(conn, tx, storeId, nowStr,
                    $"دفعة حجز غرفة {roomNum} - {guestName.Trim()}",
                    new()
                    {
                        new() { Code = "1001", Debit = Math.Round(advancePaid, 2), Memo = $"حجز HTL-{bkId}" },
                        new() { Code = "4301", Credit = Math.Round(advancePaid, 2), Memo = $"إيراد إقامة غرفة {roomNum}" },
                    }, "hotel", bkId.ToString(), _session.CurrentUser?.Username ?? "user");
            }
        });
    }

    public async Task CheckoutGuestAsync(int bookingId, double extraServices, double additionalPayment, string servicesNotes)
    {
        string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            int storeId = _session.ActiveStoreId;
            int roomId = 0;
            double totalAmt = 0, paidAmt = 0;
            string guestName = "";
            await using (var sel = new NpgsqlCommand("SELECT room_id, guest_name, total_amount, paid_amount FROM hotel_bookings WHERE id = @id AND store_id = @s AND status = 'checked_in' FOR UPDATE", conn, tx))
            {
                sel.Parameters.AddWithValue("@id", bookingId);
                sel.Parameters.AddWithValue("@s", storeId);
                await using var r = await sel.ExecuteReaderAsync();
                if (!await r.ReadAsync()) throw new InvalidOperationException("الحجز غير موجود أو مغلق.");
                roomId = r.GetInt32(0);
                guestName = r.GetString(1);
                totalAmt = r.GetDouble(2);
                paidAmt = r.GetDouble(3);
            }

            double newTotal = Math.Round(totalAmt + Math.Max(0, extraServices), 2);
            double payNow = Math.Max(0, Math.Round(additionalPayment, 2));
            double newPaid = Math.Round(paidAmt + payNow, 2);

            await using (var updB = new NpgsqlCommand(@"
                UPDATE hotel_bookings SET extra_services = extra_services + @es, services_notes = TRIM(COALESCE(services_notes, '') || ' ' || @sn),
                                          total_amount = @ta, paid_amount = @pa, check_out_date = @co, status = 'checked_out'
                WHERE id = @id AND store_id = @s", conn, tx))
            {
                updB.Parameters.AddWithValue("@es", Math.Max(0, extraServices));
                updB.Parameters.AddWithValue("@sn", (servicesNotes ?? "").Trim());
                updB.Parameters.AddWithValue("@ta", newTotal);
                updB.Parameters.AddWithValue("@pa", newPaid);
                updB.Parameters.AddWithValue("@co", nowStr);
                updB.Parameters.AddWithValue("@id", bookingId);
                updB.Parameters.AddWithValue("@s", storeId);
                await updB.ExecuteNonQueryAsync();
            }

            await using (var updR = new NpgsqlCommand("UPDATE hotel_rooms SET status = 'cleaning' WHERE id = @rid AND store_id = @s", conn, tx))
            {
                updR.Parameters.AddWithValue("@rid", roomId);
                updR.Parameters.AddWithValue("@s", storeId);
                await updR.ExecuteNonQueryAsync();
            }

            if (payNow > 0.005)
            {
                await using var cf = new NpgsqlCommand(@"
                    INSERT INTO cash_flow (store_id, date, type, category, amount, invoice_number, notes, payment_method)
                    VALUES (@s, @d, 'IN', 'إيرادات إقامة وفنادق', @amt, @inv, @n, 'cash')", conn, tx);
                cf.Parameters.AddWithValue("@s", storeId);
                cf.Parameters.AddWithValue("@d", nowStr);
                cf.Parameters.AddWithValue("@amt", payNow);
                cf.Parameters.AddWithValue("@inv", $"HTL-{bookingId}");
                cf.Parameters.AddWithValue("@n", $"تسوية مغادرة النزيل {guestName}");
                await cf.ExecuteNonQueryAsync();

                await AccountingHelper.RecordJournalEntryAsync(conn, tx, storeId, nowStr,
                    $"تسوية مغادرة {guestName} (HTL-{bookingId})",
                    new()
                    {
                        new() { Code = "1001", Debit = payNow, Memo = $"تحصيل مغادرة HTL-{bookingId}" },
                        new() { Code = "4301", Credit = payNow, Memo = "إيراد إقامة وخدمات فندقية" },
                    }, "hotel", bookingId.ToString(), _session.CurrentUser?.Username ?? "user");
            }
        });
    }

    // ==================== Settings, Audit Logs & Backups ====================

    public async Task SaveStoreSettingsAsync(StoreSettings s)
    {
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(@"
            UPDATE stores
            SET store_name = @sn, owner_name = @on, phone = @ph, address = @ad, currency = @cur,
                business_type = @bt, enable_expiry = @ee, enable_serial = @es, enable_fractions = @ef,
                tax_enabled = @te, tax_rate = @tr, tax_number = @tn,
                secondary_currency = @sc, exchange_rate = @er,
                loyalty_enabled = @le, loyalty_amount_unit = @lau, loyalty_points_per_unit = @lpu, loyalty_point_value = @lpv,
                custom_bg = @cbg, bg_use_default = @bud
            WHERE id = @id", conn);
        cmd.Parameters.AddWithValue("@sn", s.StoreName.Trim());
        cmd.Parameters.AddWithValue("@on", s.OwnerName.Trim());
        cmd.Parameters.AddWithValue("@ph", s.StorePhone.Trim());
        cmd.Parameters.AddWithValue("@ad", s.StoreAddress.Trim());
        cmd.Parameters.AddWithValue("@cur", string.IsNullOrWhiteSpace(s.Currency) ? "ريال يمني" : s.Currency.Trim());
        cmd.Parameters.AddWithValue("@bt", s.BusinessType);
        cmd.Parameters.AddWithValue("@ee", s.EnableExpiry);
        cmd.Parameters.AddWithValue("@es", s.EnableSerial);
        cmd.Parameters.AddWithValue("@ef", s.EnableFractions);
        cmd.Parameters.AddWithValue("@te", s.TaxEnabled);
        cmd.Parameters.AddWithValue("@tr", Math.Max(0, s.TaxRate));
        cmd.Parameters.AddWithValue("@tn", s.TaxNumber.Trim());
        cmd.Parameters.AddWithValue("@sc", s.SecondaryCurrency.Trim());
        cmd.Parameters.AddWithValue("@er", Math.Max(0.0001, s.ExchangeRate));
        cmd.Parameters.AddWithValue("@le", s.LoyaltyEnabled);
        cmd.Parameters.AddWithValue("@lau", Math.Max(1, s.LoyaltyAmountUnit));
        cmd.Parameters.AddWithValue("@lpu", Math.Max(0, s.LoyaltyPointsPerUnit));
        cmd.Parameters.AddWithValue("@lpv", Math.Max(0, s.LoyaltyPointValue));
        cmd.Parameters.AddWithValue("@cbg", s.CustomBg ?? "");
        cmd.Parameters.AddWithValue("@bud", s.BgUseDefault);
        cmd.Parameters.AddWithValue("@id", _session.ActiveStoreId);
        await cmd.ExecuteNonQueryAsync();
        await _session.RefreshStoreMetaAsync();
        await _session.LogActivityAsync("تحديث إعدادات المتجر", s.StoreName);
    }

    public async Task<List<ActivityLogDto>> GetActivityLogsAsync(string search = "")
    {
        var list = new List<ActivityLogDto>();
        await using var conn = await _session.Db.OpenConnectionAsync();
        string cond = string.IsNullOrWhiteSpace(search) ? "" : "AND (username ILIKE @q OR action ILIKE @q OR details ILIKE @q)";
        await using var cmd = new NpgsqlCommand($"SELECT id, COALESCE(username, '') AS u, action, COALESCE(details, '') AS d, COALESCE(ip_address, '') AS ip, COALESCE(log_date, '') AS ld FROM activity_logs WHERE store_id = @s {cond} ORDER BY id DESC LIMIT 300", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        if (!string.IsNullOrWhiteSpace(search)) cmd.Parameters.AddWithValue("@q", $"%{search.Trim()}%");
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new ActivityLogDto(
                DbConnectionManager.GetInt(r, "id"), DbConnectionManager.GetString(r, "u"),
                DbConnectionManager.GetString(r, "action"), DbConnectionManager.GetString(r, "d"),
                DbConnectionManager.GetString(r, "ip"), DbConnectionManager.GetString(r, "ld")));
        }
        return list;
    }

    public async Task<List<AuditLogDto>> GetAuditLogsAsync(string search = "")
    {
        var list = new List<AuditLogDto>();
        await using var conn = await _session.Db.OpenConnectionAsync();
        string cond = string.IsNullOrWhiteSpace(search) ? "" : "AND (username ILIKE @q OR action_type ILIKE @q OR section ILIKE @q OR target_ref ILIKE @q OR details ILIKE @q)";
        await using var cmd = new NpgsqlCommand($"SELECT id, username, action_type, section, target_ref, details, ip_address, created_at FROM audit_logs WHERE store_id = @s {cond} ORDER BY id DESC LIMIT 300", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        if (!string.IsNullOrWhiteSpace(search)) cmd.Parameters.AddWithValue("@q", $"%{search.Trim()}%");
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new AuditLogDto(
                DbConnectionManager.GetInt(r, "id"), DbConnectionManager.GetString(r, "username"),
                DbConnectionManager.GetString(r, "action_type"), DbConnectionManager.GetString(r, "section"),
                DbConnectionManager.GetString(r, "target_ref"), DbConnectionManager.GetString(r, "details"),
                DbConnectionManager.GetString(r, "ip_address"), DbConnectionManager.GetString(r, "created_at")));
        }
        return list;
    }

    public async Task<List<BackupLogDto>> GetBackupsLogAsync()
    {
        var list = new List<BackupLogDto>();
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("SELECT id, backup_date, backup_type, file_path FROM backups_log WHERE store_id = @s ORDER BY id DESC LIMIT 100", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new BackupLogDto(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3)));
        return list;
    }

    public async Task RecordBackupLogAsync(string backupType, string filePath)
    {
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("INSERT INTO backups_log (store_id, backup_date, backup_type, file_path) VALUES (@s, @bd, @bt, @fp)", conn);
        cmd.Parameters.AddWithValue("@s", _session.ActiveStoreId);
        cmd.Parameters.AddWithValue("@bd", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("@bt", backupType);
        cmd.Parameters.AddWithValue("@fp", filePath);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<string> ExportStoreBackupJsonAsync()
    {
        int storeId = _session.ActiveStoreId;
        await using var conn = await _session.Db.OpenConnectionAsync();
        var root = new Dictionary<string, object?>
        {
            ["backup_version"] = "3.0-desktop-csharp",
            ["exported_at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            ["store_id"] = storeId,
            ["store_settings"] = _session.CurrentStore,
        };

        string[] tables =
        [
            "warehouses", "suppliers", "customers", "items", "warehouse_stock", "item_batches",
            "invoices", "cash_flow", "purchase_orders", "returns_log", "vouchers",
            "accounts", "journal_entries", "journal_entry_lines", "cash_shifts",
            "employee_advances", "payroll_runs", "clinic_appointments", "hotel_rooms", "hotel_bookings"
        ];

        foreach (var tbl in tables)
        {
            var rows = new List<Dictionary<string, object?>>();
            await using var cmd = new NpgsqlCommand($"SELECT * FROM {tbl} WHERE store_id = @s ORDER BY id ASC", conn);
            cmd.Parameters.AddWithValue("@s", storeId);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var row = new Dictionary<string, object?>();
                for (int i = 0; i < r.FieldCount; i++)
                {
                    var val = r.IsDBNull(i) ? null : r.GetValue(i);
                    if (val is DateTime dt) val = dt.ToString("yyyy-MM-dd HH:mm:ss");
                    else if (val is DateOnly d) val = d.ToString("yyyy-MM-dd");
                    row[r.GetName(i)] = val;
                }
                rows.Add(row);
            }
            root[tbl] = rows;
        }

        return JsonSerializer.Serialize(root, new JsonSerializerOptions { WriteIndented = true });
    }

    public async Task RestoreStoreBackupJsonAsync(string jsonContent)
    {
        using var doc = JsonDocument.Parse(jsonContent);
        var root = doc.RootElement;
        int storeId = _session.ActiveStoreId;

        await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            string[] clearOrder =
            [
                "hotel_bookings", "hotel_rooms", "clinic_appointments", "payroll_runs", "employee_advances",
                "vouchers", "cash_shifts", "journal_entry_lines", "journal_entries", "returns_log",
                "purchase_orders", "cash_flow", "invoices", "item_batches", "warehouse_stock",
                "items", "customers", "suppliers", "warehouses"
            ];
            foreach (var tbl in clearOrder)
            {
                await using var del = new NpgsqlCommand($"DELETE FROM {tbl} WHERE store_id = @s", conn, tx);
                del.Parameters.AddWithValue("@s", storeId);
                await del.ExecuteNonQueryAsync();
            }

            var whMap = new Dictionary<int, int>();
            if (root.TryGetProperty("warehouses", out var whArr))
            {
                foreach (var el in whArr.EnumerateArray())
                {
                    int oldId = GetJsonInt(el, "id");
                    await using var ins = new NpgsqlCommand("INSERT INTO warehouses (store_id, name, location, is_main) VALUES (@s, @n, @l, @m) RETURNING id", conn, tx);
                    ins.Parameters.AddWithValue("@s", storeId);
                    ins.Parameters.AddWithValue("@n", GetJsonStr(el, "name", "المخزن الرئيسي"));
                    ins.Parameters.AddWithValue("@l", GetJsonStr(el, "location"));
                    ins.Parameters.AddWithValue("@m", GetJsonBool(el, "is_main"));
                    int newId = Convert.ToInt32(await ins.ExecuteScalarAsync());
                    if (oldId > 0) whMap[oldId] = newId;
                }
            }
            if (whMap.Count == 0)
            {
                int defWh = await PostgresSchemaInitializer.EnsureStoreDefaultsAsync(conn, tx, storeId);
                whMap[0] = defWh;
            }

            var custMap = new Dictionary<int, int>();
            if (root.TryGetProperty("customers", out var cArr))
            {
                foreach (var el in cArr.EnumerateArray())
                {
                    int oldId = GetJsonInt(el, "id");
                    await using var ins = new NpgsqlCommand(@"
                        INSERT INTO customers (store_id, name, phone, total_debt, loyalty_points, file_number, medical_history, allergies)
                        VALUES (@s, @n, @ph, @td, @lp, @fn, @mh, @al) RETURNING id", conn, tx);
                    ins.Parameters.AddWithValue("@s", storeId);
                    ins.Parameters.AddWithValue("@n", GetJsonStr(el, "name", "عميل"));
                    ins.Parameters.AddWithValue("@ph", GetJsonStr(el, "phone"));
                    ins.Parameters.AddWithValue("@td", GetJsonDouble(el, "total_debt"));
                    ins.Parameters.AddWithValue("@lp", GetJsonDouble(el, "loyalty_points"));
                    ins.Parameters.AddWithValue("@fn", GetJsonStr(el, "file_number"));
                    ins.Parameters.AddWithValue("@mh", GetJsonStr(el, "medical_history"));
                    ins.Parameters.AddWithValue("@al", GetJsonStr(el, "allergies"));
                    int newId = Convert.ToInt32(await ins.ExecuteScalarAsync());
                    if (oldId > 0) custMap[oldId] = newId;
                }
            }

            var itemMap = new Dictionary<int, int>();
            if (root.TryGetProperty("items", out var iArr))
            {
                foreach (var el in iArr.EnumerateArray())
                {
                    int oldId = GetJsonInt(el, "id");
                    DateTime? exp = DateTime.TryParse(GetJsonStr(el, "expiry_date"), out var dt) ? dt.Date : null;
                    await using var ins = new NpgsqlCommand(@"
                        INSERT INTO items (store_id, name, purchase_price, min_selling_price, max_selling_price, avg_selling_price, current_price, quantity, expiry_date, serial_number, unit_name, model, warranty_months, size, color, part_number, wholesale_price)
                        VALUES (@s, @n, @pp, @minp, @maxp, @avgp, @cp, @q, @exp, @sn, @un, @m, @wm, @sz, @col, @pn, @wp) RETURNING id", conn, tx);
                    ins.Parameters.AddWithValue("@s", storeId);
                    ins.Parameters.AddWithValue("@n", GetJsonStr(el, "name", "صنف"));
                    ins.Parameters.AddWithValue("@pp", GetJsonDouble(el, "purchase_price"));
                    ins.Parameters.AddWithValue("@minp", GetJsonDouble(el, "min_selling_price"));
                    ins.Parameters.AddWithValue("@maxp", GetJsonDouble(el, "max_selling_price"));
                    ins.Parameters.AddWithValue("@avgp", GetJsonDouble(el, "avg_selling_price"));
                    ins.Parameters.AddWithValue("@cp", GetJsonDouble(el, "current_price"));
                    ins.Parameters.AddWithValue("@q", GetJsonDouble(el, "quantity"));
                    ins.Parameters.AddWithValue("@exp", (object?)exp ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@sn", GetJsonStr(el, "serial_number"));
                    ins.Parameters.AddWithValue("@un", GetJsonStr(el, "unit_name", "حبة"));
                    ins.Parameters.AddWithValue("@m", GetJsonStr(el, "model"));
                    ins.Parameters.AddWithValue("@wm", GetJsonInt(el, "warranty_months"));
                    ins.Parameters.AddWithValue("@sz", GetJsonStr(el, "size"));
                    ins.Parameters.AddWithValue("@col", GetJsonStr(el, "color"));
                    ins.Parameters.AddWithValue("@pn", GetJsonStr(el, "part_number"));
                    ins.Parameters.AddWithValue("@wp", GetJsonDouble(el, "wholesale_price"));
                    int newId = Convert.ToInt32(await ins.ExecuteScalarAsync());
                    if (oldId > 0) itemMap[oldId] = newId;
                }
            }

            if (root.TryGetProperty("invoices", out var invArr))
            {
                foreach (var el in invArr.EnumerateArray())
                {
                    int oldIid = GetJsonInt(el, "item_id");
                    int oldCid = GetJsonInt(el, "customer_id");
                    await using var ins = new NpgsqlCommand(@"
                        INSERT INTO invoices (store_id, date, item_id, quantity_sold, selling_price, total, discount, tax_amount, net_total, payment_type, wallet_name, customer_id, customer_name, receipt_number, serial_number)
                        VALUES (@s, @d, @iid, @q, @sp, @tot, @disc, @tax, @net, @pt, @wn, @cid, @cn, @rec, @ser)", conn, tx);
                    ins.Parameters.AddWithValue("@s", storeId);
                    ins.Parameters.AddWithValue("@d", GetJsonStr(el, "date"));
                    ins.Parameters.AddWithValue("@iid", itemMap.TryGetValue(oldIid, out int newIid) ? newIid : DBNull.Value);
                    ins.Parameters.AddWithValue("@q", GetJsonDouble(el, "quantity_sold"));
                    ins.Parameters.AddWithValue("@sp", GetJsonDouble(el, "selling_price"));
                    ins.Parameters.AddWithValue("@tot", GetJsonDouble(el, "total"));
                    ins.Parameters.AddWithValue("@disc", GetJsonDouble(el, "discount"));
                    ins.Parameters.AddWithValue("@tax", GetJsonDouble(el, "tax_amount"));
                    ins.Parameters.AddWithValue("@net", GetJsonDouble(el, "net_total"));
                    ins.Parameters.AddWithValue("@pt", GetJsonStr(el, "payment_type", "cash"));
                    ins.Parameters.AddWithValue("@wn", GetJsonStr(el, "wallet_name"));
                    ins.Parameters.AddWithValue("@cid", custMap.TryGetValue(oldCid, out int newCid) ? newCid : DBNull.Value);
                    ins.Parameters.AddWithValue("@cn", GetJsonStr(el, "customer_name"));
                    ins.Parameters.AddWithValue("@rec", GetJsonStr(el, "receipt_number"));
                    ins.Parameters.AddWithValue("@ser", GetJsonStr(el, "serial_number"));
                    await ins.ExecuteNonQueryAsync();
                }
            }

            if (root.TryGetProperty("cash_flow", out var cfArr))
            {
                foreach (var el in cfArr.EnumerateArray())
                {
                    int oldCid = GetJsonInt(el, "customer_id");
                    await using var ins = new NpgsqlCommand(@"
                        INSERT INTO cash_flow (store_id, date, type, category, amount, invoice_number, notes, customer_id, payment_method, wallet_name)
                        VALUES (@s, @d, @t, @cat, @amt, @inv, @n, @cid, @pm, @wn)", conn, tx);
                    ins.Parameters.AddWithValue("@s", storeId);
                    ins.Parameters.AddWithValue("@d", GetJsonStr(el, "date"));
                    ins.Parameters.AddWithValue("@t", GetJsonStr(el, "type", "IN"));
                    ins.Parameters.AddWithValue("@cat", GetJsonStr(el, "category"));
                    ins.Parameters.AddWithValue("@amt", GetJsonDouble(el, "amount"));
                    ins.Parameters.AddWithValue("@inv", GetJsonStr(el, "invoice_number"));
                    ins.Parameters.AddWithValue("@n", GetJsonStr(el, "notes"));
                    ins.Parameters.AddWithValue("@cid", custMap.TryGetValue(oldCid, out int newCid) ? newCid : DBNull.Value);
                    ins.Parameters.AddWithValue("@pm", GetJsonStr(el, "payment_method", "cash"));
                    ins.Parameters.AddWithValue("@wn", GetJsonStr(el, "wallet_name"));
                    await ins.ExecuteNonQueryAsync();
                }
            }

            await PostgresSchemaInitializer.EnsureStoreDefaultsAsync(conn, tx, storeId);
        });
        await _session.RefreshStoreMetaAsync();
        await _session.LogActivityAsync("استعادة نسخة احتياطية", "تم استيراد واستعادة بيانات المتجر بنجاح");
    }

    private static string GetJsonStr(JsonElement el, string prop, string fallback = "")
        => el.TryGetProperty(prop, out var v) && v.ValueKind != JsonValueKind.Null ? (v.ValueKind == JsonValueKind.String ? (v.GetString() ?? fallback) : v.ToString()) : fallback;
    private static int GetJsonInt(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.TryGetInt32(out int i) ? i : 0;
    private static double GetJsonDouble(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.TryGetDouble(out double d) ? d : 0;
    private static bool GetJsonBool(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.Number && v.GetInt32() != 0));
}
