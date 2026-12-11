using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace AlraedSoft.Desktop.Data;

public sealed class AppConfiguration
{
    public string DatabaseUrl { get; set; } = "";
    public string GeminiApiKey { get; set; } = "";
    public string SuperAdminUser { get; set; } = "";
    public string SuperAdminPass { get; set; } = "";
    public string MachineClientId { get; set; } = "";
}

public static class DbConfig
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static string LocalDataFolder
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AlraedSoftERP");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string ConfigFilePath => Path.Combine(LocalDataFolder, "config.json");
    public static string OfflineSqlitePath => Path.Combine(LocalDataFolder, "offline_cache.db");

    public static AppConfiguration Load()
    {
        var cfg = new AppConfiguration();

        // 1. Load saved local config first
        if (File.Exists(ConfigFilePath))
        {
            try
            {
                var raw = File.ReadAllText(ConfigFilePath);
                var parsed = JsonSerializer.Deserialize<AppConfiguration>(raw);
                if (parsed is not null) cfg = parsed;
            }
            catch
            {
                // Ignore corrupted local file; override via env if available
            }
        }

        // 2. Load .env beside executable if present
        foreach (var candidate in new[]
        {
            Path.Combine(AppContext.BaseDirectory, ".env"),
            Path.Combine(Directory.GetCurrentDirectory(), ".env"),
        })
        {
            if (File.Exists(candidate))
            {
                ApplyDotEnv(candidate, cfg);
                break;
            }
        }

        // 3. Process environment variables take top precedence
        var envDb = Environment.GetEnvironmentVariable("DATABASE_URL");
        if (!string.IsNullOrWhiteSpace(envDb)) cfg.DatabaseUrl = envDb.Trim();

        var envGemini = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        if (!string.IsNullOrWhiteSpace(envGemini)) cfg.GeminiApiKey = envGemini.Trim();

        var envSuperUser = Environment.GetEnvironmentVariable("SUPER_ADMIN_USER");
        if (!string.IsNullOrWhiteSpace(envSuperUser)) cfg.SuperAdminUser = envSuperUser.Trim();

        var envSuperPass = Environment.GetEnvironmentVariable("SUPER_ADMIN_PASS");
        if (!string.IsNullOrWhiteSpace(envSuperPass)) cfg.SuperAdminPass = envSuperPass.Trim();

        if (string.IsNullOrWhiteSpace(cfg.MachineClientId))
        {
            cfg.MachineClientId = $"desktop-{Environment.MachineName}".ToLowerInvariant();
            Save(cfg);
        }

        return cfg;
    }

    public static void Save(AppConfiguration cfg)
    {
        Directory.CreateDirectory(LocalDataFolder);
        File.WriteAllText(ConfigFilePath, JsonSerializer.Serialize(cfg, JsonOpts));
    }

    public static string BuildNpgsqlConnectionString(string rawDatabaseUrl)
    {
        var trimmed = (rawDatabaseUrl ?? "").Trim().Trim('"', '\'').Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return "";

        if (!trimmed.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        var normalized = trimmed.Replace("postgresql://", "postgres://", StringComparison.OrdinalIgnoreCase);
        var uri = new Uri(normalized);
        var userInfo = uri.UserInfo.Split(':', 2);
        var user = Uri.UnescapeDataString(userInfo[0]);
        var pass = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : "";
        var db = uri.AbsolutePath.TrimStart('/');
        var port = uri.Port > 0 ? uri.Port : 5432;

        var sslMode = "Require";
        var extraParams = ParseQuery(uri.Query);
        if (extraParams.TryGetValue("sslmode", out var qSsl))
        {
            sslMode = qSsl.ToLowerInvariant() switch
            {
                "disable" => "Disable",
                "prefer" => "Prefer",
                "require" => "Require",
                "verify-ca" => "VerifyCA",
                "verify-full" => "VerifyFull",
                _ => "Require"
            };
        }

        return $"Host={uri.Host};Port={port};Database={db};Username={user};Password={pass};SSL Mode={sslMode};Pooling=true;Timeout=30;Command Timeout=45;Keepalive=30;";
    }

    private static void ApplyDotEnv(string path, AppConfiguration cfg)
    {
        foreach (var rawLine in File.ReadAllLines(path))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#')) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var val = line[(eq + 1)..].Trim().Trim('"', '\'');
            if (string.IsNullOrEmpty(val)) continue;

            if (key == "DATABASE_URL" && !val.Contains("USER:PASSWORD"))
                cfg.DatabaseUrl = val;
            else if (key == "GEMINI_API_KEY" && val != "YOUR_GEMINI_API_KEY")
                cfg.GeminiApiKey = val;
            else if (key == "SUPER_ADMIN_USER")
                cfg.SuperAdminUser = val;
            else if (key == "SUPER_ADMIN_PASS" && val != "CHANGE_ME_STRONG_PASSWORD")
                cfg.SuperAdminPass = val;
        }
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query)) return dict;
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2)
                dict[Uri.UnescapeDataString(kv[0])] = Uri.UnescapeDataString(kv[1]);
        }
        return dict;
    }
}
