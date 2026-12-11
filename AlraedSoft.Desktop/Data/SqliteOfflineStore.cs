using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using AlraedSoft.Desktop.Models;
using Microsoft.Data.Sqlite;

namespace AlraedSoft.Desktop.Data;

/// <summary>
/// Local SQLite offline cache & queue mirroring offline-sync.js + /api/offline_snapshot + /api/sync.
/// Enables offline login (using last cached verified credentials), offline POS sales,
/// offline debt collection, and offline cash flow transactions with automatic idempotent sync.
/// </summary>
public sealed class SqliteOfflineStore
{
    private readonly string _connString;

    public SqliteOfflineStore()
    {
        _connString = $"Data Source={DbConfig.OfflineSqlitePath}";
        InitializeSchema();
    }

    public void InitializeSchema()
    {
        using var conn = new SqliteConnection(_connString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS offline_users (
                username TEXT PRIMARY KEY,
                user_id INTEGER NOT NULL,
                password_hash TEXT NOT NULL,
                fullname TEXT NOT NULL,
                role TEXT NOT NULL,
                permissions_json TEXT NOT NULL,
                store_id INTEGER NOT NULL,
                cached_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS store_snapshot (
                store_id INTEGER PRIMARY KEY,
                settings_json TEXT NOT NULL,
                warehouses_json TEXT NOT NULL,
                synced_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS items_cache (
                store_id INTEGER NOT NULL,
                id INTEGER NOT NULL,
                name TEXT NOT NULL,
                purchase_price REAL NOT NULL DEFAULT 0,
                min_selling_price REAL NOT NULL DEFAULT 0,
                max_selling_price REAL NOT NULL DEFAULT 0,
                avg_selling_price REAL NOT NULL DEFAULT 0,
                current_price REAL NOT NULL DEFAULT 0,
                quantity REAL NOT NULL DEFAULT 0,
                serial_number TEXT DEFAULT '',
                expiry_date TEXT DEFAULT '',
                unit_name TEXT DEFAULT 'حبة',
                sub_unit_name TEXT DEFAULT '',
                sub_units_per_unit INTEGER DEFAULT 1,
                model TEXT DEFAULT '',
                warranty_months INTEGER DEFAULT 0,
                size TEXT DEFAULT '',
                color TEXT DEFAULT '',
                part_number TEXT DEFAULT '',
                wholesale_price REAL DEFAULT 0,
                PRIMARY KEY (store_id, id)
            );

            CREATE TABLE IF NOT EXISTS customers_cache (
                store_id INTEGER NOT NULL,
                id INTEGER NOT NULL,
                name TEXT NOT NULL,
                phone TEXT DEFAULT '',
                total_debt REAL NOT NULL DEFAULT 0,
                loyalty_points REAL NOT NULL DEFAULT 0,
                file_number TEXT DEFAULT '',
                PRIMARY KEY (store_id, id)
            );

            CREATE TABLE IF NOT EXISTS pending_operations (
                client_tx_id TEXT PRIMARY KEY,
                op_type TEXT NOT NULL,
                store_id INTEGER NOT NULL,
                created_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );
        ";
        cmd.ExecuteNonQuery();
    }

    public async Task CacheUserSessionAsync(UserSession user, string passwordHash)
    {
        await using var conn = new SqliteConnection(_connString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO offline_users (username, user_id, password_hash, fullname, role, permissions_json, store_id, cached_at)
            VALUES (@u, @uid, @ph, @fn, @r, @p, @s, @dt)
            ON CONFLICT(username) DO UPDATE SET
                user_id = excluded.user_id,
                password_hash = excluded.password_hash,
                fullname = excluded.fullname,
                role = excluded.role,
                permissions_json = excluded.permissions_json,
                store_id = excluded.store_id,
                cached_at = excluded.cached_at";
        cmd.Parameters.AddWithValue("@u", user.Username);
        cmd.Parameters.AddWithValue("@uid", user.UserId);
        cmd.Parameters.AddWithValue("@ph", passwordHash);
        cmd.Parameters.AddWithValue("@fn", user.Fullname);
        cmd.Parameters.AddWithValue("@r", user.Role);
        cmd.Parameters.AddWithValue("@p", JsonSerializer.Serialize(user.Permissions));
        cmd.Parameters.AddWithValue("@s", user.StoreId);
        cmd.Parameters.AddWithValue("@dt", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<(UserSession? User, string PasswordHash)> GetCachedUserAsync(string username)
    {
        await using var conn = new SqliteConnection(_connString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT user_id, password_hash, fullname, role, permissions_json, store_id FROM offline_users WHERE LOWER(username) = LOWER(@u) LIMIT 1";
        cmd.Parameters.AddWithValue("@u", username.Trim());
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return (null, "");

        var perms = JsonSerializer.Deserialize<List<string>>(r.GetString(4)) ?? new();
        var user = new UserSession
        {
            UserId = r.GetInt32(0),
            Username = username.Trim(),
            Fullname = r.GetString(2),
            Role = r.GetString(3),
            Permissions = perms,
            StoreId = r.GetInt32(5),
        };
        return (user, r.GetString(1));
    }

    public async Task SaveSnapshotAsync(int storeId, StoreSettings settings, List<WarehouseRecord> warehouses, List<ItemRecord> items, List<CustomerRecord> customers)
    {
        await using var conn = new SqliteConnection(_connString);
        await conn.OpenAsync();
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();

        await using (var snapCmd = conn.CreateCommand())
        {
            snapCmd.Transaction = tx;
            snapCmd.CommandText = @"
                INSERT INTO store_snapshot (store_id, settings_json, warehouses_json, synced_at)
                VALUES (@s, @cfg, @wh, @dt)
                ON CONFLICT(store_id) DO UPDATE SET
                    settings_json = excluded.settings_json,
                    warehouses_json = excluded.warehouses_json,
                    synced_at = excluded.synced_at";
            snapCmd.Parameters.AddWithValue("@s", storeId);
            snapCmd.Parameters.AddWithValue("@cfg", JsonSerializer.Serialize(settings));
            snapCmd.Parameters.AddWithValue("@wh", JsonSerializer.Serialize(warehouses));
            snapCmd.Parameters.AddWithValue("@dt", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            await snapCmd.ExecuteNonQueryAsync();
        }

        await using (var delItems = conn.CreateCommand())
        {
            delItems.Transaction = tx;
            delItems.CommandText = "DELETE FROM items_cache WHERE store_id = @s";
            delItems.Parameters.AddWithValue("@s", storeId);
            await delItems.ExecuteNonQueryAsync();
        }

        foreach (var it in items)
        {
            await using var insItem = conn.CreateCommand();
            insItem.Transaction = tx;
            insItem.CommandText = @"
                INSERT INTO items_cache
                    (store_id, id, name, purchase_price, min_selling_price, max_selling_price, avg_selling_price,
                     current_price, quantity, serial_number, expiry_date, unit_name, sub_unit_name, sub_units_per_unit,
                     model, warranty_months, size, color, part_number, wholesale_price)
                VALUES (@s, @id, @n, @pp, @minp, @maxp, @avgp, @cp, @q, @sn, @exp, @un, @sun, @spu, @m, @wm, @sz, @col, @pn, @wp)";
            insItem.Parameters.AddWithValue("@s", storeId);
            insItem.Parameters.AddWithValue("@id", it.Id);
            insItem.Parameters.AddWithValue("@n", it.Name);
            insItem.Parameters.AddWithValue("@pp", it.PurchasePrice);
            insItem.Parameters.AddWithValue("@minp", it.MinSellingPrice);
            insItem.Parameters.AddWithValue("@maxp", it.MaxSellingPrice);
            insItem.Parameters.AddWithValue("@avgp", it.AvgSellingPrice);
            insItem.Parameters.AddWithValue("@cp", it.CurrentPrice);
            insItem.Parameters.AddWithValue("@q", it.Quantity);
            insItem.Parameters.AddWithValue("@sn", it.SerialNumber);
            insItem.Parameters.AddWithValue("@exp", it.ExpiryDate);
            insItem.Parameters.AddWithValue("@un", it.UnitName);
            insItem.Parameters.AddWithValue("@sun", it.SubUnitName);
            insItem.Parameters.AddWithValue("@spu", it.SubUnitsPerUnit);
            insItem.Parameters.AddWithValue("@m", it.Model);
            insItem.Parameters.AddWithValue("@wm", it.WarrantyMonths);
            insItem.Parameters.AddWithValue("@sz", it.Size);
            insItem.Parameters.AddWithValue("@col", it.Color);
            insItem.Parameters.AddWithValue("@pn", it.PartNumber);
            insItem.Parameters.AddWithValue("@wp", it.WholesalePrice);
            await insItem.ExecuteNonQueryAsync();
        }

        await using (var delCust = conn.CreateCommand())
        {
            delCust.Transaction = tx;
            delCust.CommandText = "DELETE FROM customers_cache WHERE store_id = @s";
            delCust.Parameters.AddWithValue("@s", storeId);
            await delCust.ExecuteNonQueryAsync();
        }

        foreach (var c in customers)
        {
            await using var insCust = conn.CreateCommand();
            insCust.Transaction = tx;
            insCust.CommandText = @"
                INSERT INTO customers_cache (store_id, id, name, phone, total_debt, loyalty_points, file_number)
                VALUES (@s, @id, @n, @ph, @td, @lp, @fn)";
            insCust.Parameters.AddWithValue("@s", storeId);
            insCust.Parameters.AddWithValue("@id", c.Id);
            insCust.Parameters.AddWithValue("@n", c.Name);
            insCust.Parameters.AddWithValue("@ph", c.Phone);
            insCust.Parameters.AddWithValue("@td", c.TotalDebt);
            insCust.Parameters.AddWithValue("@lp", c.LoyaltyPoints);
            insCust.Parameters.AddWithValue("@fn", c.FileNumber);
            await insCust.ExecuteNonQueryAsync();
        }

        await tx.CommitAsync();
    }

    public async Task<(StoreSettings Settings, List<WarehouseRecord> Warehouses)> GetCachedStoreMetaAsync(int storeId)
    {
        await using var conn = new SqliteConnection(_connString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT settings_json, warehouses_json FROM store_snapshot WHERE store_id = @s LIMIT 1";
        cmd.Parameters.AddWithValue("@s", storeId);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync())
            return (new StoreSettings { Id = storeId }, new List<WarehouseRecord>());

        var settings = JsonSerializer.Deserialize<StoreSettings>(r.GetString(0)) ?? new StoreSettings { Id = storeId };
        var warehouses = JsonSerializer.Deserialize<List<WarehouseRecord>>(r.GetString(1)) ?? new();
        return (settings, warehouses);
    }

    public async Task<List<ItemRecord>> GetCachedItemsAsync(int storeId)
    {
        var list = new List<ItemRecord>();
        await using var conn = new SqliteConnection(_connString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT id, name, purchase_price, min_selling_price, max_selling_price, avg_selling_price,
                   current_price, quantity, serial_number, expiry_date, unit_name, sub_unit_name, sub_units_per_unit,
                   model, warranty_months, size, color, part_number, wholesale_price
            FROM items_cache WHERE store_id = @s ORDER BY name ASC";
        cmd.Parameters.AddWithValue("@s", storeId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new ItemRecord
            {
                Id = r.GetInt32(0),
                StoreId = storeId,
                Name = r.GetString(1),
                PurchasePrice = r.GetDouble(2),
                MinSellingPrice = r.GetDouble(3),
                MaxSellingPrice = r.GetDouble(4),
                AvgSellingPrice = r.GetDouble(5),
                CurrentPrice = r.GetDouble(6),
                Quantity = r.GetDouble(7),
                SerialNumber = r.IsDBNull(8) ? "" : r.GetString(8),
                ExpiryDate = r.IsDBNull(9) ? "" : r.GetString(9),
                UnitName = r.IsDBNull(10) ? "حبة" : r.GetString(10),
                SubUnitName = r.IsDBNull(11) ? "" : r.GetString(11),
                SubUnitsPerUnit = r.IsDBNull(12) ? 1 : r.GetInt32(12),
                Model = r.IsDBNull(13) ? "" : r.GetString(13),
                WarrantyMonths = r.IsDBNull(14) ? 0 : r.GetInt32(14),
                Size = r.IsDBNull(15) ? "" : r.GetString(15),
                Color = r.IsDBNull(16) ? "" : r.GetString(16),
                PartNumber = r.IsDBNull(17) ? "" : r.GetString(17),
                WholesalePrice = r.IsDBNull(18) ? 0 : r.GetDouble(18),
            });
        }
        return list;
    }

    public async Task<List<CustomerRecord>> GetCachedCustomersAsync(int storeId)
    {
        var list = new List<CustomerRecord>();
        await using var conn = new SqliteConnection(_connString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, phone, total_debt, loyalty_points, file_number FROM customers_cache WHERE store_id = @s ORDER BY name ASC";
        cmd.Parameters.AddWithValue("@s", storeId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new CustomerRecord
            {
                Id = r.GetInt32(0),
                StoreId = storeId,
                Name = r.GetString(1),
                Phone = r.IsDBNull(2) ? "" : r.GetString(2),
                TotalDebt = r.GetDouble(3),
                LoyaltyPoints = r.GetDouble(4),
                FileNumber = r.IsDBNull(5) ? "" : r.GetString(5),
            });
        }
        return list;
    }

    public async Task EnqueueOperationAsync(PendingOfflineOp op)
    {
        await using var conn = new SqliteConnection(_connString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT OR REPLACE INTO pending_operations (client_tx_id, op_type, store_id, created_at, payload_json)
            VALUES (@id, @type, @s, @dt, @p)";
        cmd.Parameters.AddWithValue("@id", op.ClientTxId);
        cmd.Parameters.AddWithValue("@type", op.OpType);
        cmd.Parameters.AddWithValue("@s", op.StoreId);
        cmd.Parameters.AddWithValue("@dt", op.CreatedAt);
        cmd.Parameters.AddWithValue("@p", op.PayloadJson);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task AdjustCachedItemQtyAsync(int storeId, int itemId, double delta)
    {
        await using var conn = new SqliteConnection(_connString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE items_cache SET quantity = MAX(0, quantity + @d) WHERE store_id = @s AND id = @id";
        cmd.Parameters.AddWithValue("@d", delta);
        cmd.Parameters.AddWithValue("@s", storeId);
        cmd.Parameters.AddWithValue("@id", itemId);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task AdjustCachedCustomerDebtAsync(int storeId, int customerId, double delta)
    {
        await using var conn = new SqliteConnection(_connString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE customers_cache SET total_debt = MAX(0, total_debt + @d) WHERE store_id = @s AND id = @id";
        cmd.Parameters.AddWithValue("@d", delta);
        cmd.Parameters.AddWithValue("@s", storeId);
        cmd.Parameters.AddWithValue("@id", customerId);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<List<PendingOfflineOp>> GetPendingOperationsAsync(int storeId)
    {
        var list = new List<PendingOfflineOp>();
        await using var conn = new SqliteConnection(_connString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT client_tx_id, op_type, store_id, created_at, payload_json FROM pending_operations WHERE store_id = @s ORDER BY created_at ASC";
        cmd.Parameters.AddWithValue("@s", storeId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new PendingOfflineOp
            {
                ClientTxId = r.GetString(0),
                OpType = r.GetString(1),
                StoreId = r.GetInt32(2),
                CreatedAt = r.GetString(3),
                PayloadJson = r.GetString(4),
            });
        }
        return list;
    }

    public async Task<int> GetPendingCountAsync(int storeId)
    {
        await using var conn = new SqliteConnection(_connString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM pending_operations WHERE store_id = @s";
        cmd.Parameters.AddWithValue("@s", storeId);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    public Task<int> CountPendingOperationsAsync(int storeId) => GetPendingCountAsync(storeId);

    public async Task DeletePendingOperationsAsync(IEnumerable<string> clientTxIds)
    {
        await using var conn = new SqliteConnection(_connString);
        await conn.OpenAsync();
        foreach (var id in clientTxIds)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM pending_operations WHERE client_tx_id = @id";
            cmd.Parameters.AddWithValue("@id", id);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
