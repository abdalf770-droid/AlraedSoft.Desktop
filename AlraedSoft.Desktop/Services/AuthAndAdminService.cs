using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using AlraedSoft.Desktop.Data;
using AlraedSoft.Desktop.Models;
using AlraedSoft.Desktop.Security;
using Npgsql;

namespace AlraedSoft.Desktop.Services;

public sealed record LoginResult(bool Success, string ErrorMessage, bool OfflineModeUsed, bool RequiresSetup);

public sealed record SuperAdminStoreDto(
    int Id, string StoreName, string OwnerName, string Phone, string BusinessType,
    string PlanType, string SubscriptionStatus, string SubscriptionEnd,
    int MaxUsers, int MaxWarehouses, int UsersCount, int ItemsCount, int InvoicesCount, string AdminUsername);

public sealed record TrialRequestDto(
    int Id, string BusinessName, string OwnerName, string Phone, string BusinessType,
    string Notes, string Status, string CreatedAt);

public sealed class AuthAndAdminService
{
    private readonly SessionContext _session;
    private readonly OfflineSyncService _sync;

    public AuthAndAdminService(SessionContext session, OfflineSyncService sync)
    {
        _session = session;
        _sync = sync;
    }

    public async Task<LoginResult> LoginAsync(string username, string password)
    {
        username = (username ?? "").Trim();
        if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
            return new LoginResult(false, "أدخل اسم المستخدم وكلمة المرور.", false, false);

        if (!_session.Db.IsConfigured)
        {
            return new LoginResult(false, "يرجى إعداد رابط قاعدة بيانات PostgreSQL (Neon) أولاً من زر إعداد الاتصال.", false, true);
        }

        string clientIp = SessionContext.GetLocalClientIp();
        bool cloudConnected = false;

        try
        {
            // Verify actual cloud TCP/TLS connectivity first before heavy work
            await using var conn = await _session.Db.OpenConnectionAsync();
            cloudConnected = true;

            try
            {
                await _session.Schema.EnsureInitializedAsync();
            }
            catch
            {
                // If schema check/migration hits a non-fatal warning on an already-provisioned Web DB,
                // allow user authentication to proceed against existing tables.
            }

            // 1. Check IP lockout (5 failed attempts -> 15 min)
            double nowTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            try
            {
                await using var lockCmd = new NpgsqlCommand("SELECT attempts, locked_until FROM ip_login_attempts WHERE ip_address = @ip", conn);
                lockCmd.Parameters.AddWithValue("@ip", clientIp);
                await using var r = await lockCmd.ExecuteReaderAsync();
                if (await r.ReadAsync())
                {
                    double lockedUntil = r.GetDouble(1);
                    if (lockedUntil > nowTs)
                    {
                        int mins = Math.Max(1, (int)Math.Ceiling((lockedUntil - nowTs) / 60.0));
                        return new LoginResult(false, $"تم قفل محاولات الدخول مؤقتاً بسبب تكرار الأخطاء. أعد المحاولة بعد {mins} دقيقة.", false, false);
                    }
                }
            }
            catch (PostgresException)
            {
                // Ensure ip_login_attempts table exists if missing
                await _session.Schema.EnsureInitializedAsync(force: true);
            }

            // 2. Fetch user (exact match prioritized, with case-insensitive fallback matching Neon Web accounts)
            UserSession? matchedUser = null;
            string storedHash = "";
            await using (var uCmd = new NpgsqlCommand(
                @"SELECT id, username, password, COALESCE(fullname, '') AS fullname, COALESCE(role, 'employee') AS role, permissions, COALESCE(store_id, 1) AS store_id
                  FROM users
                  WHERE username = @u OR LOWER(TRIM(username)) = LOWER(@u)
                  ORDER BY CASE WHEN username = @u THEN 0 ELSE 1 END, id ASC
                  LIMIT 1",
                conn))
            {
                uCmd.Parameters.AddWithValue("@u", username);
                await using var r = await uCmd.ExecuteReaderAsync();
                if (await r.ReadAsync())
                {
                    storedHash = DbConnectionManager.GetString(r, "password");
                    var perms = SessionContext.ParsePermissionsColumn(r.GetValue(r.GetOrdinal("permissions")));
                    var dbRole = DbConnectionManager.GetString(r, "role", "employee");
                    if (string.Equals(dbRole, "admin", StringComparison.OrdinalIgnoreCase))
                        dbRole = "store_admin";

                    matchedUser = new UserSession
                    {
                        UserId = DbConnectionManager.GetInt(r, "id"),
                        Username = DbConnectionManager.GetString(r, "username"),
                        Fullname = DbConnectionManager.GetString(r, "fullname"),
                        Role = dbRole,
                        Permissions = perms,
                        StoreId = DbConnectionManager.GetInt(r, "store_id", 1),
                    };
                }
            }

            if (matchedUser is null || !PasswordHasher.VerifyPassword(password, storedHash))
            {
                int remAttempts = 5;
                try { remAttempts = await RecordIpFailureAsync(conn, clientIp, nowTs); } catch { }
                if (remAttempts <= 0)
                    return new LoginResult(false, "تم قفل محاولات الدخول مؤقتاً لمدة 15 دقيقة بعد استنفاد 5 محاولات خاطئة.", false, false);
                return new LoginResult(false, $"بيانات الدخول غير صحيحة. المحاولات المتبقية قبل الحظر المؤقت: {remAttempts} من 5.", false, false);
            }

            // Clear failures on success & upgrade legacy plaintext hash (identical to app.py)
            try
            {
                await using var clr = new NpgsqlCommand("DELETE FROM ip_login_attempts WHERE ip_address = @ip", conn);
                clr.Parameters.AddWithValue("@ip", clientIp);
                await clr.ExecuteNonQueryAsync();
            }
            catch { }

            string effectiveHash = storedHash;
            if (!PasswordHasher.LooksHashed(storedHash))
            {
                effectiveHash = PasswordHasher.HashPassword(password);
                await using var upg = new NpgsqlCommand("UPDATE users SET password = @h WHERE id = @id", conn);
                upg.Parameters.AddWithValue("@h", effectiveHash);
                upg.Parameters.AddWithValue("@id", matchedUser.UserId);
                await upg.ExecuteNonQueryAsync();
            }

            // Check Maintenance Mode & Store Status (Super Admin bypasses store lock/maintenance)
            var platform = await _session.ReadPlatformSettingsAsync();
            if (!matchedUser.IsSuperAdmin)
            {
                if (platform.MaintenanceMode)
                    return new LoginResult(false, string.IsNullOrWhiteSpace(platform.MaintenanceMessage) ? "النظام تحت الصيانة والتحديث المجدول حالياً." : platform.MaintenanceMessage, false, false);

                var storeCfg = await _session.ReadStoreSettingsAsync(matchedUser.StoreId);
                if (storeCfg.IsSuspended)
                    return new LoginResult(false, "حساب هذا المتجر معلّق حالياً. يرجى التواصل مع إدارة المنصة.", false, false);
                if (!string.IsNullOrWhiteSpace(storeCfg.SubscriptionEnd) &&
                    DateTime.TryParse(storeCfg.SubscriptionEnd, CultureInfo.InvariantCulture, DateTimeStyles.None, out var endDt) &&
                    DateTime.Today > endDt.Date)
                {
                    return new LoginResult(false, $"انتهى اشتراك المتجر بتاريخ {endDt:yyyy-MM-dd}. يرجى التجديد للمتابعة.", false, false);
                }
            }

            // Activate ONLINE cloud session
            _session.SetSession(matchedUser, offlineMode: false);
            try { await _session.Offline.CacheUserSessionAsync(matchedUser, effectiveHash); } catch { }
            try { await _session.RefreshStoreMetaAsync(); } catch { }
            _ = _sync.DownloadSnapshotAsync();
            try { await _session.LogActivityAsync("تسجيل دخول", "دخول عبر تطبيق سطح المكتب"); } catch { }
            return new LoginResult(true, "", false, false);
        }
        catch (Exception ex) when (!cloudConnected || ex is System.Net.Sockets.SocketException or TimeoutException)
        {
            try
            {
                var logPath = System.IO.Path.Combine(DbConfig.LocalDataFolder, "auth_diagnostics.log");
                System.IO.File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Offline fallback: {ex.GetType().Name}: {ex.Message}\n");
            }
            catch { }

            // Fallback to Offline SQLite cached login ONLY when cloud connection itself failed
            var (cachedUser, cachedHash) = await _session.Offline.GetCachedUserAsync(username);
            if (cachedUser is not null && PasswordHasher.VerifyPassword(password, cachedHash))
            {
                _session.SetSession(cachedUser, offlineMode: true);
                try { await _session.RefreshStoreMetaAsync(); } catch { }
                return new LoginResult(
                    true,
                    $"تم الدخول بالوضع المحلي (غير متصل بالسحابة) بسبب تعذر الوصول إلى Neon:\n{ex.Message}\n\nسيتم مزامنة العمليات تلقائياً فور استعادة الاتصال.",
                    true,
                    false);
            }

            return new LoginResult(false, $"تعذر الاتصال بقاعدة البيانات السحابية ولا توجد جلسة مخبأة لهذا المستخدم.\nالتفاصيل: {ex.Message}", false, false);
        }
        catch (Exception ex)
        {
            return new LoginResult(false, $"خطأ في الاتصال بقاعدة البيانات أو التحقق:\n{ex.Message}", false, false);
        }
    }

    private static async Task<int> RecordIpFailureAsync(NpgsqlConnection conn, string ip, double nowTs)
    {
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO ip_login_attempts (ip_address, attempts, locked_until, last_attempt)
            VALUES (@ip, 1, 0, @ts)
            ON CONFLICT (ip_address) DO UPDATE SET
                attempts = CASE WHEN ip_login_attempts.last_attempt < @ts - 900 THEN 1 ELSE ip_login_attempts.attempts + 1 END,
                locked_until = CASE
                    WHEN (CASE WHEN ip_login_attempts.last_attempt < @ts - 900 THEN 1 ELSE ip_login_attempts.attempts + 1 END) >= 5
                    THEN @ts + 900 ELSE 0 END,
                last_attempt = @ts
            RETURNING attempts", conn);
        cmd.Parameters.AddWithValue("@ip", ip);
        cmd.Parameters.AddWithValue("@ts", nowTs);
        int attempts = Convert.ToInt32(await cmd.ExecuteScalarAsync());
        return Math.Max(0, 5 - attempts);
    }

    public async Task SubmitTrialRequestAsync(string businessName, string ownerName, string phone, string businessType, string notes)
    {
        if (string.IsNullOrWhiteSpace(businessName) || string.IsNullOrWhiteSpace(ownerName) || string.IsNullOrWhiteSpace(phone))
            throw new InvalidOperationException("يرجى إدخال اسم النشاط، اسم المسؤول، ورقم الهاتف.");

        await _session.Schema.EnsureInitializedAsync();
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO trial_requests (business_name, owner_name, phone, business_type, notes, status)
            VALUES (@bn, @on, @ph, @bt, @n, 'pending')", conn);
        cmd.Parameters.AddWithValue("@bn", businessName.Trim());
        cmd.Parameters.AddWithValue("@on", ownerName.Trim());
        cmd.Parameters.AddWithValue("@ph", phone.Trim());
        cmd.Parameters.AddWithValue("@bt", string.IsNullOrWhiteSpace(businessType) ? "general" : businessType.Trim());
        cmd.Parameters.AddWithValue("@n", (notes ?? "").Trim());
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task ChangeOwnPasswordAsync(string currentPassword, string newPassword)
    {
        if (_session.CurrentUser is null) throw new InvalidOperationException("لا توجد جلسة نشطة.");
        if (string.IsNullOrEmpty(newPassword) || newPassword.Length < 4)
            throw new InvalidOperationException("كلمة المرور الجديدة يجب أن تكون 4 أحرف على الأقل.");

        await using var conn = await _session.Db.OpenConnectionAsync();
        await using (var sel = new NpgsqlCommand("SELECT password FROM users WHERE id = @id", conn))
        {
            sel.Parameters.AddWithValue("@id", _session.CurrentUser.UserId);
            var curHash = Convert.ToString(await sel.ExecuteScalarAsync()) ?? "";
            if (!PasswordHasher.VerifyPassword(currentPassword, curHash))
                throw new InvalidOperationException("كلمة المرور الحالية غير صحيحة.");
        }

        string newHash = PasswordHasher.HashPassword(newPassword);
        await using (var upd = new NpgsqlCommand("UPDATE users SET password = @h WHERE id = @id", conn))
        {
            upd.Parameters.AddWithValue("@h", newHash);
            upd.Parameters.AddWithValue("@id", _session.CurrentUser.UserId);
            await upd.ExecuteNonQueryAsync();
        }
        await _session.Offline.CacheUserSessionAsync(_session.CurrentUser, newHash);
        await _session.LogActivityAsync("تغيير كلمة المرور", "تم تحديث كلمة مرور الحساب الشخصي");
    }

    // ==================== Super Admin Console ====================

    public async Task<(List<SuperAdminStoreDto> Stores, PlatformSettings Settings, int ActiveLocksCount, List<TrialRequestDto> Trials)> GetSuperAdminDashboardAsync()
    {
        var stores = new List<SuperAdminStoreDto>();
        var trials = new List<TrialRequestDto>();
        await using var conn = await _session.Db.OpenConnectionAsync();

        await using (var cmd = new NpgsqlCommand(@"
            SELECT s.id, s.store_name, COALESCE(s.owner_name, '') AS owner_name, COALESCE(s.phone, '') AS phone,
                   COALESCE(s.business_type, 'general') AS business_type, COALESCE(s.plan_type, 'paid') AS plan_type,
                   COALESCE(s.subscription_status, 'active') AS subscription_status,
                   COALESCE(s.subscription_end::text, '') AS subscription_end,
                   COALESCE(s.max_users, 20) AS max_users, COALESCE(s.max_warehouses, 10) AS max_warehouses,
                   (SELECT COUNT(*) FROM users u WHERE u.store_id = s.id AND u.role <> 'super_admin') AS u_cnt,
                   (SELECT COUNT(*) FROM items i WHERE i.store_id = s.id) AS i_cnt,
                   (SELECT COUNT(DISTINCT receipt_number) FROM invoices inv WHERE inv.store_id = s.id) AS inv_cnt,
                   COALESCE((SELECT username FROM users u2 WHERE u2.store_id = s.id AND u2.role IN ('store_admin', 'admin') ORDER BY u2.id ASC LIMIT 1), '') AS admin_user
            FROM stores s ORDER BY s.id ASC", conn))
        {
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                stores.Add(new SuperAdminStoreDto(
                    DbConnectionManager.GetInt(r, "id"),
                    DbConnectionManager.GetString(r, "store_name"),
                    DbConnectionManager.GetString(r, "owner_name"),
                    DbConnectionManager.GetString(r, "phone"),
                    DbConnectionManager.GetString(r, "business_type"),
                    DbConnectionManager.GetString(r, "plan_type"),
                    DbConnectionManager.GetString(r, "subscription_status"),
                    DbConnectionManager.GetString(r, "subscription_end"),
                    DbConnectionManager.GetInt(r, "max_users", 20),
                    DbConnectionManager.GetInt(r, "max_warehouses", 10),
                    DbConnectionManager.GetInt(r, "u_cnt"),
                    DbConnectionManager.GetInt(r, "i_cnt"),
                    DbConnectionManager.GetInt(r, "inv_cnt"),
                    DbConnectionManager.GetString(r, "admin_user")));
            }
        }

        double nowTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int locksCount;
        await using (var lockCmd = new NpgsqlCommand("SELECT COUNT(*) FROM ip_login_attempts WHERE locked_until > @ts", conn))
        {
            lockCmd.Parameters.AddWithValue("@ts", nowTs);
            locksCount = Convert.ToInt32(await lockCmd.ExecuteScalarAsync());
        }

        await using (var trCmd = new NpgsqlCommand(
            "SELECT id, business_name, owner_name, phone, COALESCE(business_type, 'general') AS bt, COALESCE(notes, '') AS notes, status, COALESCE(created_at::text, '') AS created_at FROM trial_requests ORDER BY id DESC LIMIT 100", conn))
        {
            await using var r = await trCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                trials.Add(new TrialRequestDto(
                    DbConnectionManager.GetInt(r, "id"),
                    DbConnectionManager.GetString(r, "business_name"),
                    DbConnectionManager.GetString(r, "owner_name"),
                    DbConnectionManager.GetString(r, "phone"),
                    DbConnectionManager.GetString(r, "bt"),
                    DbConnectionManager.GetString(r, "notes"),
                    DbConnectionManager.GetString(r, "status"),
                    DbConnectionManager.GetString(r, "created_at")));
            }
        }

        var settings = await _session.ReadPlatformSettingsAsync();
        return (stores, settings, locksCount, trials);
    }

    public async Task<int> CreateStoreWithAdminAsync(
        string storeName, string ownerName, string phone, string currency, string businessType,
        string planType, int trialDays, int maxUsers, int maxWarehouses, string adminUsername, string adminPassword)
    {
        if (string.IsNullOrWhiteSpace(storeName) || string.IsNullOrWhiteSpace(adminUsername) || string.IsNullOrWhiteSpace(adminPassword))
            throw new InvalidOperationException("أدخل اسم المتجر، اسم المستخدم للمدير، وكلمة المرور.");

        var prof = BusinessTypes.GetOrDefault(businessType);
        DateTime? subEnd = planType == "trial"
            ? DateTime.Today.AddDays(Math.Max(1, trialDays))
            : null;

        int newStoreId = await _session.Db.RunTransactionAsync(async (conn, tx) =>
        {
            await using (var dup = new NpgsqlCommand("SELECT 1 FROM users WHERE username = @u", conn, tx))
            {
                dup.Parameters.AddWithValue("@u", adminUsername.Trim());
                if (await dup.ExecuteScalarAsync() is not null)
                    throw new InvalidOperationException("اسم المستخدم للمدير مستخدم بالفعل.");
            }

            int sid;
            await using (var insStore = new NpgsqlCommand(@"
                INSERT INTO stores (store_name, owner_name, phone, currency, business_type,
                                    enable_expiry, enable_serial, enable_fractions,
                                    plan_type, subscription_status, subscription_end, max_users, max_warehouses)
                VALUES (@sn, @on, @ph, @cur, @bt, @ee, @es, @ef, @pt, 'active', @se, @mu, @mw) RETURNING id", conn, tx))
            {
                insStore.Parameters.AddWithValue("@sn", storeName.Trim());
                insStore.Parameters.AddWithValue("@on", ownerName.Trim());
                insStore.Parameters.AddWithValue("@ph", phone.Trim());
                insStore.Parameters.AddWithValue("@cur", string.IsNullOrWhiteSpace(currency) ? "ريال يمني" : currency.Trim());
                insStore.Parameters.AddWithValue("@bt", prof.Code);
                insStore.Parameters.AddWithValue("@ee", prof.DefaultExpiry);
                insStore.Parameters.AddWithValue("@es", prof.DefaultSerial);
                insStore.Parameters.AddWithValue("@ef", prof.DefaultFractions);
                insStore.Parameters.AddWithValue("@pt", planType == "trial" ? "trial" : "paid");
                insStore.Parameters.AddWithValue("@se", (object?)subEnd ?? DBNull.Value);
                insStore.Parameters.AddWithValue("@mu", Math.Max(1, maxUsers));
                insStore.Parameters.AddWithValue("@mw", Math.Max(1, maxWarehouses));
                sid = Convert.ToInt32(await insStore.ExecuteScalarAsync());
            }

            await using (var insUser = new NpgsqlCommand(@"
                INSERT INTO users (store_id, username, password, fullname, role, permissions)
                VALUES (@sid, @u, @p, @fn, 'store_admin', @perms)", conn, tx))
            {
                insUser.Parameters.AddWithValue("@sid", sid);
                insUser.Parameters.AddWithValue("@u", adminUsername.Trim());
                insUser.Parameters.AddWithValue("@p", PasswordHasher.HashPassword(adminPassword));
                insUser.Parameters.AddWithValue("@fn", string.IsNullOrWhiteSpace(ownerName) ? storeName.Trim() : ownerName.Trim());
                insUser.Parameters.AddWithValue("@perms", PermissionKeys.All);
                await insUser.ExecuteNonQueryAsync();
            }

            await PostgresSchemaInitializer.EnsureStoreDefaultsAsync(conn, tx, sid);
            return sid;
        });

        await _session.LogActivityAsync("إنشاء متجر جديد", $"{storeName} (#{newStoreId}) - مدير: {adminUsername}");
        return newStoreId;
    }

    public async Task ToggleStoreSubscriptionAsync(int storeId)
    {
        if (storeId == 1) throw new InvalidOperationException("لا يمكن تعليق المتجر الرئيسي للمنصة.");
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "UPDATE stores SET subscription_status = CASE WHEN COALESCE(subscription_status, 'active') = 'active' THEN 'suspended' ELSE 'active' END WHERE id = @id",
            conn);
        cmd.Parameters.AddWithValue("@id", storeId);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task UpdateStorePlanAsync(int storeId, string planType, string subscriptionEnd, int maxUsers, int maxWarehouses)
    {
        DateTime? endDt = DateTime.TryParse(subscriptionEnd, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.Date : null;
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(@"
            UPDATE stores SET plan_type = @pt, subscription_end = @se, max_users = @mu, max_warehouses = @mw, subscription_status = 'active'
            WHERE id = @id", conn);
        cmd.Parameters.AddWithValue("@pt", planType);
        cmd.Parameters.AddWithValue("@se", (object?)endDt ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@mu", Math.Max(1, maxUsers));
        cmd.Parameters.AddWithValue("@mw", Math.Max(1, maxWarehouses));
        cmd.Parameters.AddWithValue("@id", storeId);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task ResetStoreAdminPasswordAsync(int storeId, string newPassword)
    {
        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 4)
            throw new InvalidOperationException("كلمة المرور يجب أن تكون 4 أحرف على الأقل.");
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "UPDATE users SET password = @p WHERE store_id = @s AND role IN ('store_admin', 'admin')",
            conn);
        cmd.Parameters.AddWithValue("@p", PasswordHasher.HashPassword(newPassword));
        cmd.Parameters.AddWithValue("@s", storeId);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task DeleteStorePermanentlyAsync(int storeId)
    {
        if (storeId == 1) throw new InvalidOperationException("لا يمكن حذف المتجر الرئيسي للمنصة.");
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("DELETE FROM stores WHERE id = @id", conn);
        cmd.Parameters.AddWithValue("@id", storeId);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task ImpersonateStoreAsync(int storeId)
    {
        if (_session.CurrentUser?.IsSuperAdmin != true)
            throw new InvalidOperationException("هذه الصلاحية لمالك المنصة فقط.");

        var origUser = _session.CurrentUser.Impersonating ? _session.CurrentUser.OriginalSuperAdmin : _session.CurrentUser.Username;
        _session.SetSession(new UserSession
        {
            UserId = _session.CurrentUser.UserId,
            Username = _session.CurrentUser.Username,
            Fullname = _session.CurrentUser.Fullname,
            Role = "store_admin",
            StoreId = storeId,
            Permissions = PermissionKeys.All.ToList(),
            Impersonating = true,
            OriginalSuperAdmin = origUser,
        }, offlineMode: false);
        await _session.RefreshStoreMetaAsync();
    }

    public async Task ExitImpersonationAsync()
    {
        if (_session.CurrentUser?.Impersonating != true) return;
        _session.SetSession(new UserSession
        {
            UserId = _session.CurrentUser.UserId,
            Username = _session.CurrentUser.OriginalSuperAdmin,
            Fullname = _session.CurrentUser.Fullname,
            Role = "super_admin",
            StoreId = 1,
            Permissions = new List<string> { "all" },
            Impersonating = false,
            OriginalSuperAdmin = "",
        }, offlineMode: false);
        await _session.RefreshStoreMetaAsync();
    }

    public async Task UpdatePlatformSettingsAsync(PlatformSettings s)
    {
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(@"
            UPDATE platform_settings
            SET support_whatsapp = @sw, support_name = @sn, gemini_api_key = @gk,
                maintenance_mode = @mm, maintenance_message = @mmsg,
                broadcast_banner = @bb, default_store_bg = @bg
            WHERE id = (SELECT id FROM platform_settings ORDER BY id ASC LIMIT 1)", conn);
        cmd.Parameters.AddWithValue("@sw", s.SupportWhatsapp ?? "");
        cmd.Parameters.AddWithValue("@sn", s.SupportName ?? "إدارة المنصة");
        cmd.Parameters.AddWithValue("@gk", s.GeminiApiKey ?? "");
        cmd.Parameters.AddWithValue("@mm", s.MaintenanceMode);
        cmd.Parameters.AddWithValue("@mmsg", s.MaintenanceMessage ?? "");
        cmd.Parameters.AddWithValue("@bb", s.BroadcastBanner ?? "");
        cmd.Parameters.AddWithValue("@bg", s.DefaultBg ?? "");
        await cmd.ExecuteNonQueryAsync();
        await _session.RefreshStoreMetaAsync();
    }

    public async Task ClearAllIpLocksAsync()
    {
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("DELETE FROM ip_login_attempts", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task UpdateTrialRequestStatusAsync(int id, string status)
    {
        await using var conn = await _session.Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("UPDATE trial_requests SET status = @st WHERE id = @id", conn);
        cmd.Parameters.AddWithValue("@st", status);
        cmd.Parameters.AddWithValue("@id", id);
        await cmd.ExecuteNonQueryAsync();
    }
}
