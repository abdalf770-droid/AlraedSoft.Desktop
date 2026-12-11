using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using AlraedSoft.Desktop.Data;
using AlraedSoft.Desktop.Models;
using Npgsql;

namespace AlraedSoft.Desktop.Services;

public sealed record SubscriptionAlertInfo(string Level, string Title, string Message, bool Blocked);

public sealed class SessionContext
{
    public DbConnectionManager Db { get; }
    public PostgresSchemaInitializer Schema { get; }
    public SqliteOfflineStore Offline { get; }

    public UserSession? CurrentUser { get; private set; }
    public StoreSettings CurrentStore { get; private set; } = new();
    public PlatformSettings CurrentPlatform { get; private set; } = new();
    public List<WarehouseRecord> StoreWarehouses { get; private set; } = new();
    public int ActiveWarehouseId { get; private set; }
    public string ActiveWarehouseName { get; private set; } = "المخزن الرئيسي";
    public bool IsOfflineMode { get; set; }

    public int ActiveStoreId => CurrentUser?.StoreId > 0 ? CurrentUser.StoreId : 1;

    public event Action? StateChanged;
    public event Action<NavAlertsSummary>? NavAlertsUpdated;

    public SessionContext(DbConnectionManager db, PostgresSchemaInitializer schema, SqliteOfflineStore offline)
    {
        Db = db;
        Schema = schema;
        Offline = offline;
    }

    public void SetSession(UserSession user, bool offlineMode)
    {
        CurrentUser = user;
        IsOfflineMode = offlineMode;
        StateChanged?.Invoke();
    }

    public void ClearSession()
    {
        CurrentUser = null;
        CurrentStore = new StoreSettings();
        StoreWarehouses = new List<WarehouseRecord>();
        ActiveWarehouseId = 0;
        ActiveWarehouseName = "المخزن الرئيسي";
        IsOfflineMode = false;
        StateChanged?.Invoke();
    }

    public void SetActiveWarehouse(int warehouseId)
    {
        var match = StoreWarehouses.FirstOrDefault(w => w.Id == warehouseId);
        if (match is not null)
        {
            ActiveWarehouseId = match.Id;
            ActiveWarehouseName = match.Name;
            StateChanged?.Invoke();
        }
    }

    public async Task RefreshStoreMetaAsync()
    {
        if (CurrentUser is null) return;
        int storeId = ActiveStoreId;

        if (IsOfflineMode || !Db.IsConfigured)
        {
            var (cfg, whs) = await Offline.GetCachedStoreMetaAsync(storeId);
            CurrentStore = cfg;
            StoreWarehouses = whs;
            ResolveActiveWarehouse();
            StateChanged?.Invoke();
            return;
        }

        try
        {
            CurrentPlatform = await ReadPlatformSettingsAsync();
            CurrentStore = await ReadStoreSettingsAsync(storeId);
            StoreWarehouses = await ReadStoreWarehousesAsync(storeId);
            ResolveActiveWarehouse();
            StateChanged?.Invoke();
        }
        catch
        {
            var (cfg, whs) = await Offline.GetCachedStoreMetaAsync(storeId);
            CurrentStore = cfg;
            StoreWarehouses = whs;
            ResolveActiveWarehouse();
            StateChanged?.Invoke();
        }
    }

    private void ResolveActiveWarehouse()
    {
        if (StoreWarehouses.Count == 0)
        {
            ActiveWarehouseId = 0;
            ActiveWarehouseName = "المخزن الرئيسي";
            return;
        }

        var found = StoreWarehouses.FirstOrDefault(w => w.Id == ActiveWarehouseId)
                    ?? StoreWarehouses.FirstOrDefault(w => w.IsMain)
                    ?? StoreWarehouses[0];
        ActiveWarehouseId = found.Id;
        ActiveWarehouseName = found.Name;
    }

    public async Task<PlatformSettings> ReadPlatformSettingsAsync()
    {
        var ps = new PlatformSettings();
        if (!Db.IsConfigured) return ps;

        await using var conn = await Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(@"
            SELECT COALESCE(support_whatsapp, '') AS support_whatsapp,
                   COALESCE(support_name, 'إدارة المنصة') AS support_name,
                   COALESCE(gemini_api_key, '') AS gemini_api_key,
                   COALESCE(maintenance_mode, FALSE) AS maintenance_mode,
                   COALESCE(maintenance_message, '') AS maintenance_message,
                   COALESCE(broadcast_banner, '') AS broadcast_banner,
                   COALESCE(default_store_bg, '') AS default_store_bg
            FROM platform_settings ORDER BY id ASC LIMIT 1", conn);
        await using var r = await cmd.ExecuteReaderAsync();
        if (await r.ReadAsync())
        {
            ps.SupportWhatsapp = DbConnectionManager.GetString(r, "support_whatsapp");
            ps.SupportName = DbConnectionManager.GetString(r, "support_name", "إدارة المنصة");
            ps.GeminiApiKey = DbConnectionManager.GetString(r, "gemini_api_key");
            ps.MaintenanceMode = DbConnectionManager.GetBool(r, "maintenance_mode");
            ps.MaintenanceMessage = DbConnectionManager.GetString(r, "maintenance_message", ps.MaintenanceMessage);
            ps.BroadcastBanner = DbConnectionManager.GetString(r, "broadcast_banner");
            ps.DefaultBg = DbConnectionManager.GetString(r, "default_store_bg");
        }
        return ps;
    }

    public async Task<StoreSettings> ReadStoreSettingsAsync(int storeId)
    {
        var s = new StoreSettings { Id = storeId };
        if (!Db.IsConfigured) return s;

        await using var conn = await Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(@"
            SELECT id, store_name, COALESCE(owner_name, '') AS owner_name,
                   COALESCE(phone, '') AS phone, COALESCE(address, '') AS address,
                   COALESCE(currency, 'ريال يمني') AS currency,
                   COALESCE(plan_type, 'paid') AS plan_type,
                   COALESCE(subscription_status, 'active') AS subscription_status,
                   COALESCE(subscription_end::text, '') AS subscription_end,
                   COALESCE(max_users, 20) AS max_users,
                   COALESCE(max_warehouses, 10) AS max_warehouses,
                   COALESCE(business_type, 'general') AS business_type,
                   COALESCE(enable_expiry, TRUE) AS enable_expiry,
                   COALESCE(enable_serial, FALSE) AS enable_serial,
                   COALESCE(enable_fractions, FALSE) AS enable_fractions,
                   COALESCE(tax_enabled, FALSE) AS tax_enabled,
                   COALESCE(tax_rate, 0) AS tax_rate,
                   COALESCE(tax_number, '') AS tax_number,
                   COALESCE(secondary_currency, '') AS secondary_currency,
                   COALESCE(exchange_rate, 1.0) AS exchange_rate,
                   COALESCE(loyalty_enabled, FALSE) AS loyalty_enabled,
                   COALESCE(loyalty_amount_unit, 1000) AS loyalty_amount_unit,
                   COALESCE(loyalty_points_per_unit, 1) AS loyalty_points_per_unit,
                   COALESCE(loyalty_point_value, 10) AS loyalty_point_value,
                   COALESCE(custom_bg, '') AS custom_bg,
                   COALESCE(bg_use_default, TRUE) AS bg_use_default
            FROM stores WHERE id = @id LIMIT 1", conn);
        cmd.Parameters.AddWithValue("@id", storeId);

        await using var r = await cmd.ExecuteReaderAsync();
        if (await r.ReadAsync())
        {
            s.Id = DbConnectionManager.GetInt(r, "id", storeId);
            s.StoreName = DbConnectionManager.GetString(r, "store_name", s.StoreName);
            s.OwnerName = DbConnectionManager.GetString(r, "owner_name");
            s.StorePhone = DbConnectionManager.GetString(r, "phone");
            s.StoreAddress = DbConnectionManager.GetString(r, "address");
            s.Currency = DbConnectionManager.GetString(r, "currency", "ريال يمني");
            s.PlanType = DbConnectionManager.GetString(r, "plan_type", "paid");
            s.SubscriptionStatus = DbConnectionManager.GetString(r, "subscription_status", "active");
            s.SubscriptionEnd = DbConnectionManager.GetString(r, "subscription_end");
            s.MaxUsers = DbConnectionManager.GetInt(r, "max_users", 20);
            s.MaxWarehouses = DbConnectionManager.GetInt(r, "max_warehouses", 10);
            s.BusinessType = DbConnectionManager.GetString(r, "business_type", "general");
            s.EnableExpiry = DbConnectionManager.GetBool(r, "enable_expiry", true);
            s.EnableSerial = DbConnectionManager.GetBool(r, "enable_serial", false);
            s.EnableFractions = DbConnectionManager.GetBool(r, "enable_fractions", false);
            s.TaxEnabled = DbConnectionManager.GetBool(r, "tax_enabled", false);
            s.TaxRate = DbConnectionManager.GetDouble(r, "tax_rate", 0);
            s.TaxNumber = DbConnectionManager.GetString(r, "tax_number");
            s.SecondaryCurrency = DbConnectionManager.GetString(r, "secondary_currency");
            s.ExchangeRate = Math.Max(0.0001, DbConnectionManager.GetDouble(r, "exchange_rate", 1.0));
            s.LoyaltyEnabled = DbConnectionManager.GetBool(r, "loyalty_enabled", false);
            s.LoyaltyAmountUnit = DbConnectionManager.GetDouble(r, "loyalty_amount_unit", 1000.0);
            s.LoyaltyPointsPerUnit = DbConnectionManager.GetDouble(r, "loyalty_points_per_unit", 1.0);
            s.LoyaltyPointValue = DbConnectionManager.GetDouble(r, "loyalty_point_value", 10.0);
            s.CustomBg = DbConnectionManager.GetString(r, "custom_bg");
            s.BgUseDefault = DbConnectionManager.GetBool(r, "bg_use_default", true);
        }
        return s;
    }

    public async Task<List<WarehouseRecord>> ReadStoreWarehousesAsync(int storeId)
    {
        var list = new List<WarehouseRecord>();
        if (!Db.IsConfigured) return list;
        await using var conn = await Db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT id, store_id, name, COALESCE(location, '') AS location, COALESCE(is_main, FALSE) AS is_main FROM warehouses WHERE store_id = @s ORDER BY is_main DESC, id ASC",
            conn);
        cmd.Parameters.AddWithValue("@s", storeId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new WarehouseRecord
            {
                Id = DbConnectionManager.GetInt(r, "id"),
                StoreId = DbConnectionManager.GetInt(r, "store_id", storeId),
                Name = DbConnectionManager.GetString(r, "name", "المخزن الرئيسي"),
                Location = DbConnectionManager.GetString(r, "location"),
                IsMain = DbConnectionManager.GetBool(r, "is_main"),
            });
        }
        return list;
    }

    public bool IsSubscriptionActive(StoreSettings? store = null)
    {
        var st = store ?? CurrentStore;
        if (CurrentUser?.IsSuperAdmin == true) return true;
        if (st.IsSuspended) return false;
        if (!string.IsNullOrWhiteSpace(st.SubscriptionEnd) &&
            DateTime.TryParse(st.SubscriptionEnd, CultureInfo.InvariantCulture, DateTimeStyles.None, out var endDate))
        {
            return DateTime.Today <= endDate.Date;
        }
        return true;
    }

    public SubscriptionAlertInfo? GetSubscriptionAlert(StoreSettings? store = null)
    {
        var st = store ?? CurrentStore;
        if (CurrentUser?.IsSuperAdmin == true) return null;

        if (st.IsSuspended)
            return new("danger", "تم إيقاف الاشتراك مؤقتاً", "تم تعليق حساب المتجر من قبل إدارة المنصة. يرجى التواصل مع الدعم الفني.", true);

        if (!string.IsNullOrWhiteSpace(st.SubscriptionEnd) &&
            DateTime.TryParse(st.SubscriptionEnd, CultureInfo.InvariantCulture, DateTimeStyles.None, out var endDate))
        {
            int daysLeft = (endDate.Date - DateTime.Today).Days;
            if (daysLeft < 0)
                return new("danger", "انتهى الاشتراك", $"انتهت صلاحية الاشتراك بتاريخ {endDate:yyyy-MM-dd}. يرجى التجديد للاستمرار.", true);
            if (daysLeft <= 5)
                return new("warning", "تنبيه قرب انتهاء الاشتراك", $"متبقي {daysLeft} يوم/أيام على انتهاء اشتراك المتجر ({endDate:yyyy-MM-dd}).", false);
        }
        return null;
    }

    public async Task EnforceQuotaAsync(string resourceType)
    {
        if (CurrentUser?.IsSuperAdmin == true || IsOfflineMode) return;
        await using var conn = await Db.OpenConnectionAsync();
        if (resourceType == "users")
        {
            await using var cmd = new NpgsqlCommand("SELECT COUNT(*) FROM users WHERE store_id = @s AND role <> 'super_admin'", conn);
            cmd.Parameters.AddWithValue("@s", ActiveStoreId);
            int cnt = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            if (cnt >= CurrentStore.MaxUsers)
                throw new InvalidOperationException($"تم بلوغ الحد الأقصى للمستخدمين ({CurrentStore.MaxUsers}) في باقتك الحالية.");
        }
        else if (resourceType == "warehouses")
        {
            await using var cmd = new NpgsqlCommand("SELECT COUNT(*) FROM warehouses WHERE store_id = @s", conn);
            cmd.Parameters.AddWithValue("@s", ActiveStoreId);
            int cnt = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            if (cnt >= CurrentStore.MaxWarehouses)
                throw new InvalidOperationException($"تم بلوغ الحد الأقصى للمخازن ({CurrentStore.MaxWarehouses}) في باقتك الحالية.");
        }
    }

    public async Task<NavAlertsSummary> GetNavAlertsAsync()
    {
        var empty = new NavAlertsSummary();
        if (CurrentUser is null) return empty;
        if (IsOfflineMode || !Db.IsConfigured)
        {
            var items = await Offline.GetCachedItemsAsync(ActiveStoreId);
            var custs = await Offline.GetCachedCustomersAsync(ActiveStoreId);
            int low = items.Count(i => i.Quantity <= 4);
            int exp = items.Count(i => !string.IsNullOrWhiteSpace(i.ExpiryDate) && DateTime.TryParse(i.ExpiryDate, out var d) && d.Date <= DateTime.Today.AddDays(30) && i.Quantity > 0);
            int debt = custs.Count(c => c.TotalDebt > 0);
            var summary = new NavAlertsSummary { CriticalCount = low, ExpiryCount = exp, DebtorsCount = debt };
            NavAlertsUpdated?.Invoke(summary);
            return summary;
        }

        try
        {
            await using var conn = await Db.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand(@"
                SELECT
                    (SELECT COUNT(*) FROM items WHERE store_id = @s AND quantity <= 4 AND COALESCE(exclude_from_shortages, FALSE) = FALSE) AS low_cnt,
                    (SELECT COUNT(*) FROM items WHERE store_id = @s AND expiry_date IS NOT NULL AND quantity > 0 AND expiry_date <= CURRENT_DATE + INTERVAL '30 days') AS exp_cnt,
                    (SELECT COUNT(*) FROM customers WHERE store_id = @s AND COALESCE(total_debt, 0) > 0) AS debt_cnt,
                    (SELECT COUNT(*) FROM purchase_orders WHERE store_id = @s AND status = 'مطلوب') AS ord_cnt", conn);
            cmd.Parameters.AddWithValue("@s", ActiveStoreId);
            await using var r = await cmd.ExecuteReaderAsync();
            if (await r.ReadAsync())
            {
                var summary = new NavAlertsSummary
                {
                    CriticalCount = DbConnectionManager.GetInt(r, "low_cnt"),
                    ExpiryCount = DbConnectionManager.GetInt(r, "exp_cnt"),
                    DebtorsCount = DbConnectionManager.GetInt(r, "debt_cnt"),
                    PendingOrders = DbConnectionManager.GetInt(r, "ord_cnt"),
                };
                NavAlertsUpdated?.Invoke(summary);
                return summary;
            }
        }
        catch
        {
            // Ignore transient alert query failure
        }
        return empty;
    }

    public async Task LogActivityAsync(string action, string details, int? storeIdOverride = null)
    {
        if (IsOfflineMode || !Db.IsConfigured) return;
        try
        {
            await using var conn = await Db.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand(@"
                INSERT INTO activity_logs (store_id, username, action, details, ip_address, log_date)
                VALUES (@s, @u, @a, @d, @ip, @dt)", conn);
            cmd.Parameters.AddWithValue("@s", storeIdOverride ?? ActiveStoreId);
            cmd.Parameters.AddWithValue("@u", CurrentUser?.Username ?? "system");
            cmd.Parameters.AddWithValue("@a", action);
            cmd.Parameters.AddWithValue("@d", details);
            cmd.Parameters.AddWithValue("@ip", GetLocalClientIp());
            cmd.Parameters.AddWithValue("@dt", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            await cmd.ExecuteNonQueryAsync();
        }
        catch { /* Non-blocking log */ }
    }

    public async Task LogAuditAsync(string actionType, string section, string targetRef = "", object? beforeData = null, object? afterData = null, string details = "")
    {
        if (IsOfflineMode || !Db.IsConfigured) return;
        try
        {
            await using var conn = await Db.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand(@"
                INSERT INTO audit_logs (store_id, username, action_type, section, target_ref, before_data, after_data, details, ip_address, created_at)
                VALUES (@s, @u, @at, @sec, @tr, @bf, @af, @dtl, @ip, @ca)", conn);
            cmd.Parameters.AddWithValue("@s", ActiveStoreId);
            cmd.Parameters.AddWithValue("@u", CurrentUser?.Username ?? "system");
            cmd.Parameters.AddWithValue("@at", actionType);
            cmd.Parameters.AddWithValue("@sec", section);
            cmd.Parameters.AddWithValue("@tr", targetRef);
            cmd.Parameters.AddWithValue("@bf", beforeData is null ? "" : JsonSerializer.Serialize(beforeData));
            cmd.Parameters.AddWithValue("@af", afterData is null ? "" : JsonSerializer.Serialize(afterData));
            cmd.Parameters.AddWithValue("@dtl", details);
            cmd.Parameters.AddWithValue("@ip", GetLocalClientIp());
            cmd.Parameters.AddWithValue("@ca", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            await cmd.ExecuteNonQueryAsync();
        }
        catch { /* Non-blocking audit */ }
    }

    public static string GetLocalClientIp()
    {
        try
        {
            var host = Dns.GetHostEntry(Dns.GetHostName());
            foreach (var ip in host.AddressList)
            {
                if (ip.AddressFamily == AddressFamily.InterNetwork)
                    return ip.ToString();
            }
        }
        catch { /* ignore */ }
        return "127.0.0.1";
    }

    public static List<string> ParsePermissionsColumn(object? raw)
    {
        if (raw is null || raw == DBNull.Value) return new();
        if (raw is string[] arr)
            return arr.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct().ToList();
        if (raw is IEnumerable<string> seq)
            return seq.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct().ToList();

        var str = Convert.ToString(raw)?.Trim() ?? "";
        if (string.IsNullOrEmpty(str)) return new();
        if (str.StartsWith("["))
        {
            try
            {
                return JsonSerializer.Deserialize<List<string>>(str) ?? new();
            }
            catch { /* fall through */ }
        }
        return str.Trim('{', '}')
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim().Trim('"'))
            .Where(p => !string.IsNullOrEmpty(p))
            .Distinct()
            .ToList();
    }

    public string GetEffectiveBackgroundSource()
    {
        if (CurrentStore.BgUseDefault)
            return (CurrentPlatform.DefaultBg ?? "").Trim();
        return (CurrentStore.CustomBg ?? "").Trim();
    }

    public string GetEffectiveGeminiApiKey()
    {
        if (!string.IsNullOrWhiteSpace(Db.Config.GeminiApiKey))
            return Db.Config.GeminiApiKey.Trim();
        return (CurrentPlatform.GeminiApiKey ?? "").Trim();
    }
}
