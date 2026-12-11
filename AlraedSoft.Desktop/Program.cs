using System;
using System.Windows.Forms;
using AlraedSoft.Desktop.Data;
using AlraedSoft.Desktop.Services;
using AlraedSoft.Desktop.UI.Forms;

namespace AlraedSoft.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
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
}
