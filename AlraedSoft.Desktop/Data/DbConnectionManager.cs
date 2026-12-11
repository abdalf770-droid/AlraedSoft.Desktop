using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using Npgsql;

namespace AlraedSoft.Desktop.Data;

public sealed class DbConnectionManager
{
    public AppConfiguration Config { get; private set; }
    private string _connString = "";
    private NpgsqlDataSource? _dataSource;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_connString);
    public bool IsOnline { get; private set; }
    public string LastConnectionError { get; private set; } = "";

    public event Action<bool>? ConnectionStatusChanged;

    public DbConnectionManager(AppConfiguration config)
    {
        Config = config;
        RebuildDataSource();
    }

    public void UpdateDatabaseUrl(string databaseUrl, string? geminiApiKey = null)
    {
        Config.DatabaseUrl = databaseUrl.Trim();
        if (geminiApiKey is not null)
            Config.GeminiApiKey = geminiApiKey.Trim();
        DbConfig.Save(Config);
        RebuildDataSource();
    }

    private void RebuildDataSource()
    {
        _dataSource?.Dispose();
        _dataSource = null;
        _connString = DbConfig.BuildNpgsqlConnectionString(Config.DatabaseUrl);
        if (!string.IsNullOrWhiteSpace(_connString))
        {
            _dataSource = NpgsqlDataSource.Create(_connString);
        }
    }

    public async Task<(bool Ok, int LatencyMs, string Error)> TestConnectionAsync()
    {
        if (!IsConfigured || _dataSource is null)
        {
            SetOnline(false, "لم يتم إعداد رابط قاعدة بيانات PostgreSQL (Neon) بعد.");
            return (false, 0, LastConnectionError);
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand("SELECT 1", conn);
            await cmd.ExecuteScalarAsync();
            sw.Stop();
            SetOnline(true, "");
            return (true, (int)sw.ElapsedMilliseconds, "");
        }
        catch (Exception ex)
        {
            sw.Stop();
            SetOnline(false, ex.Message);
            return (false, (int)sw.ElapsedMilliseconds, ex.Message);
        }
    }

    public async Task<NpgsqlConnection> OpenConnectionAsync()
    {
        if (_dataSource is null)
            throw new InvalidOperationException("قاعدة البيانات السحابية غير مُعدّة.");
        try
        {
            var conn = await _dataSource.OpenConnectionAsync();
            SetOnline(true, "");
            return conn;
        }
        catch (Exception ex)
        {
            SetOnline(false, ex.Message);
            throw;
        }
    }

    public async Task<T> RunTransactionAsync<T>(Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> action)
    {
        await using var conn = await OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        try
        {
            var result = await action(conn, tx);
            await tx.CommitAsync();
            return result;
        }
        catch
        {
            try { await tx.RollbackAsync(); } catch { /* ignore */ }
            throw;
        }
    }

    public async Task RunTransactionAsync(Func<NpgsqlConnection, NpgsqlTransaction, Task> action)
    {
        await RunTransactionAsync<int>(async (conn, tx) =>
        {
            await action(conn, tx);
            return 0;
        });
    }

    private void SetOnline(bool online, string error)
    {
        bool changed = IsOnline != online;
        IsOnline = online;
        LastConnectionError = error;
        if (changed)
            ConnectionStatusChanged?.Invoke(online);
    }

    public static string GetString(IDataRecord r, string col, string fallback = "")
    {
        int idx = r.GetOrdinal(col);
        if (r.IsDBNull(idx)) return fallback;
        var val = r.GetValue(idx);
        if (val is DateTime dt) return dt.ToString("yyyy-MM-dd HH:mm:ss");
        if (val is DateOnly d) return d.ToString("yyyy-MM-dd");
        return Convert.ToString(val) ?? fallback;
    }

    public static double GetDouble(IDataRecord r, string col, double fallback = 0.0)
    {
        int idx = r.GetOrdinal(col);
        return r.IsDBNull(idx) ? fallback : Convert.ToDouble(r.GetValue(idx));
    }

    public static int GetInt(IDataRecord r, string col, int fallback = 0)
    {
        int idx = r.GetOrdinal(col);
        return r.IsDBNull(idx) ? fallback : Convert.ToInt32(r.GetValue(idx));
    }

    public static int? GetNullableInt(IDataRecord r, string col)
    {
        int idx = r.GetOrdinal(col);
        return r.IsDBNull(idx) ? null : Convert.ToInt32(r.GetValue(idx));
    }

    public static bool GetBool(IDataRecord r, string col, bool fallback = false)
    {
        int idx = r.GetOrdinal(col);
        return r.IsDBNull(idx) ? fallback : Convert.ToBoolean(r.GetValue(idx));
    }
}
