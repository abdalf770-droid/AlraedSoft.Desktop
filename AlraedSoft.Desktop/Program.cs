using System;
using System.IO;
using System.Windows.Forms;
using AlraedSoft.Desktop.Data;
using AlraedSoft.Desktop.Services;
using AlraedSoft.Desktop.UI.Forms;
using AlraedSoft.Desktop.UI.Theme;

namespace AlraedSoft.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            LogCrash(e.Exception);
            ErpTheme.ShowError($"حدث خطأ غير متوقع:\n{e.Exception.Message}", "تنبيه النظام");
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) LogCrash(ex);
        };

        ApplicationConfiguration.Initialize();

        var dbManager = new DbConnectionManager(DbConfig.Load());
        var schemaInit = new PostgresSchemaInitializer(dbManager);
        var offlineStore = new SqliteOfflineStore();
        offlineStore.InitializeSchema();

        var session = new SessionContext(dbManager, schemaInit, offlineStore);
        var syncService = new OfflineSyncService(session);
        var authService = new AuthAndAdminService(session, syncService);
        var accountingService = new AccountingService(session);
        var posService = new PosSalesService(session);
        var inventoryService = new InventorySupplyService(session);
        var hrModulesService = new CustomersHrModulesService(session);

        while (true)
        {
            using var loginForm = new LoginForm(session, authService);
            Application.Run(loginForm);
            if (!loginForm.LoginSucceeded || session.CurrentUser is null)
                break;

            using var shell = new MainShellForm(
                session, syncService, authService,
                accountingService, posService, inventoryService, hrModulesService);
            Application.Run(shell);

            if (!shell.ReloginRequested)
                break;
        }
    }

    private static void LogCrash(Exception ex)
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AlraedSoft");
            Directory.CreateDirectory(dir);
            string logPath = Path.Combine(dir, "crash.log");
            string entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n{new string('-', 60)}\n";
            File.AppendAllText(logPath, entry);
        }
        catch
        {
            // Ignore logging errors during fatal crash handling
        }
    }
}
