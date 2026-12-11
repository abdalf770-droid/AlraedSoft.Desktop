using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AlraedSoft.Desktop.Models;
using AlraedSoft.Desktop.Security;
using Npgsql;

namespace AlraedSoft.Desktop.Data;

/// <summary>
/// 100% Schema parity with app.py init_db() — creates/verifies all 26+ Multi-Tenant PostgreSQL tables,
/// exact column names & types (TEXT[] permissions, cash_shifts, ip_login_attempts, restock_logs, etc.),
/// sequences, migration columns, indexes, and store defaults.
/// </summary>
public sealed class PostgresSchemaInitializer
{
    private readonly DbConnectionManager _db;
    private volatile bool _initialized;

    public PostgresSchemaInitializer(DbConnectionManager db)
    {
        _db = db;
    }

    public async Task EnsureInitializedAsync(bool force = false)
    {
        if (_initialized && !force) return;
        if (!_db.IsConfigured) return;

        await using var conn = await _db.OpenConnectionAsync();

        if (!force)
        {
            const string fastCheckSql = @"
                SELECT (to_regclass('public.users') IS NOT NULL
                    AND to_regclass('public.stores') IS NOT NULL
                    AND to_regclass('public.platform_settings') IS NOT NULL
                    AND to_regclass('public.ip_login_attempts') IS NOT NULL
                    AND to_regclass('public.cash_shifts') IS NOT NULL
                    AND to_regclass('public.synced_transactions') IS NOT NULL
                    AND to_regclass('public.audit_logs') IS NOT NULL) AS tables_ok,
                    (SELECT COUNT(*) FROM information_schema.columns
                     WHERE table_schema = 'public' AND table_name = 'stores'
                       AND column_name IN ('custom_bg', 'bg_use_default', 'loyalty_enabled', 'business_type')) AS cols_ok";

            await using var chk = new NpgsqlCommand(fastCheckSql, conn);
            await using var r = await chk.ExecuteReaderAsync();
            if (await r.ReadAsync())
            {
                bool tablesOk = !r.IsDBNull(0) && r.GetBoolean(0);
                int colsOk = r.IsDBNull(1) ? 0 : Convert.ToInt32(r.GetValue(1));
                if (tablesOk && colsOk >= 4)
                {
                    _initialized = true;
                    return;
                }
            }
        }

        await RunSchemaStatementsAsync(conn);
        _initialized = true;
    }

    private async Task RunSchemaStatementsAsync(NpgsqlConnection conn)
    {
        var statements = new[]
        {
            @"CREATE TABLE IF NOT EXISTS stores (
                    id SERIAL PRIMARY KEY,
                    store_name TEXT NOT NULL DEFAULT 'نظام إدارة المتجر',
                    owner_name TEXT DEFAULT '',
                    phone TEXT DEFAULT '',
                    address TEXT DEFAULT '',
                    currency TEXT NOT NULL DEFAULT 'ريال يمني',
                    enable_expiry BOOLEAN NOT NULL DEFAULT TRUE,
                    enable_serial BOOLEAN NOT NULL DEFAULT FALSE,
                    enable_fractions BOOLEAN NOT NULL DEFAULT FALSE,
                    plan_type TEXT NOT NULL DEFAULT 'paid',
                    subscription_status TEXT NOT NULL DEFAULT 'active',
                    subscription_end DATE NULL,
                    max_users INTEGER NOT NULL DEFAULT 20,
                    max_warehouses INTEGER NOT NULL DEFAULT 10,
                    business_type TEXT NOT NULL DEFAULT 'general',
                    tax_enabled BOOLEAN NOT NULL DEFAULT FALSE,
                    tax_rate REAL NOT NULL DEFAULT 0,
                    tax_number TEXT DEFAULT '',
                    secondary_currency TEXT DEFAULT '',
                    exchange_rate REAL NOT NULL DEFAULT 1,
                    loyalty_enabled BOOLEAN NOT NULL DEFAULT FALSE,
                    loyalty_amount_unit REAL NOT NULL DEFAULT 1000,
                    loyalty_points_per_unit REAL NOT NULL DEFAULT 1,
                    loyalty_point_value REAL NOT NULL DEFAULT 10,
                    custom_bg TEXT DEFAULT '',
                    bg_use_default BOOLEAN NOT NULL DEFAULT TRUE,
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS platform_settings (
                    id SERIAL PRIMARY KEY,
                    support_whatsapp TEXT DEFAULT '',
                    support_name TEXT DEFAULT 'إدارة المنصة',
                    gemini_api_key TEXT DEFAULT '',
                    maintenance_mode BOOLEAN NOT NULL DEFAULT FALSE,
                    maintenance_message TEXT DEFAULT 'النظام قيد الصيانة والتحديث السريع حالياً، وسيعود للعمل خلال دقائق.',
                    broadcast_banner TEXT DEFAULT '',
                    default_store_bg TEXT DEFAULT ''
                )",

                @"INSERT INTO platform_settings (id, support_whatsapp, support_name)
                  SELECT 1, '', 'إدارة المنصة'
                  WHERE NOT EXISTS (SELECT 1 FROM platform_settings)",

                @"CREATE TABLE IF NOT EXISTS ip_login_attempts (
                    ip_address TEXT PRIMARY KEY,
                    attempts INTEGER NOT NULL DEFAULT 0,
                    locked_until DOUBLE PRECISION NOT NULL DEFAULT 0,
                    last_attempt DOUBLE PRECISION NOT NULL DEFAULT 0
                )",

                @"CREATE TABLE IF NOT EXISTS users (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    username TEXT UNIQUE NOT NULL,
                    password TEXT NOT NULL,
                    fullname TEXT DEFAULT '',
                    role TEXT DEFAULT 'employee',
                    permissions TEXT[] DEFAULT '{}',
                    base_salary REAL NOT NULL DEFAULT 0,
                    commission_rate REAL NOT NULL DEFAULT 0,
                    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS customers (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    name TEXT NOT NULL,
                    phone TEXT DEFAULT '',
                    total_debt REAL NOT NULL DEFAULT 0,
                    last_payment_date TEXT DEFAULT '',
                    file_number TEXT DEFAULT '',
                    medical_history TEXT DEFAULT '',
                    allergies TEXT DEFAULT '',
                    loyalty_points REAL NOT NULL DEFAULT 0,
                    updated_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS warehouses (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    name TEXT NOT NULL,
                    location TEXT DEFAULT '',
                    is_main BOOLEAN NOT NULL DEFAULT FALSE,
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS suppliers (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    name TEXT NOT NULL,
                    phone TEXT DEFAULT '',
                    address TEXT DEFAULT '',
                    total_debt REAL NOT NULL DEFAULT 0,
                    notes TEXT DEFAULT '',
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS items (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    name TEXT NOT NULL,
                    purchase_price REAL NOT NULL DEFAULT 0,
                    min_selling_price REAL NOT NULL DEFAULT 0,
                    max_selling_price REAL NOT NULL DEFAULT 0,
                    avg_selling_price REAL NOT NULL DEFAULT 0,
                    current_price REAL NOT NULL DEFAULT 0,
                    quantity REAL NOT NULL DEFAULT 0,
                    expiry_date DATE NULL,
                    serial_number TEXT DEFAULT '',
                    unit_name TEXT DEFAULT 'حبة',
                    sub_unit_name TEXT DEFAULT '',
                    sub_units_per_unit INTEGER DEFAULT 1,
                    model TEXT DEFAULT '',
                    warranty_months INTEGER DEFAULT 0,
                    size TEXT DEFAULT '',
                    color TEXT DEFAULT '',
                    part_number TEXT DEFAULT '',
                    wholesale_price REAL DEFAULT 0,
                    exclude_from_shortages BOOLEAN NOT NULL DEFAULT FALSE
                )",

                @"CREATE TABLE IF NOT EXISTS warehouse_stock (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    warehouse_id INTEGER REFERENCES warehouses(id) ON DELETE CASCADE,
                    item_id INTEGER REFERENCES items(id) ON DELETE CASCADE,
                    quantity REAL NOT NULL DEFAULT 0,
                    updated_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    UNIQUE (warehouse_id, item_id)
                )",

                @"CREATE TABLE IF NOT EXISTS stock_transfers (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    from_warehouse_id INTEGER REFERENCES warehouses(id) ON DELETE SET NULL,
                    to_warehouse_id INTEGER REFERENCES warehouses(id) ON DELETE SET NULL,
                    item_id INTEGER REFERENCES items(id) ON DELETE SET NULL,
                    item_name TEXT NOT NULL DEFAULT '',
                    quantity REAL NOT NULL,
                    notes TEXT DEFAULT '',
                    username TEXT DEFAULT '',
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS stock_audits (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    warehouse_id INTEGER REFERENCES warehouses(id) ON DELETE SET NULL,
                    item_id INTEGER REFERENCES items(id) ON DELETE SET NULL,
                    item_name TEXT NOT NULL DEFAULT '',
                    system_quantity REAL NOT NULL DEFAULT 0,
                    actual_quantity REAL NOT NULL DEFAULT 0,
                    variance REAL NOT NULL DEFAULT 0,
                    notes TEXT DEFAULT '',
                    username TEXT DEFAULT '',
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS item_batches (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    item_id INTEGER REFERENCES items(id) ON DELETE CASCADE,
                    warehouse_id INTEGER REFERENCES warehouses(id) ON DELETE SET NULL,
                    batch_code TEXT DEFAULT '',
                    expiry_date DATE NULL,
                    quantity REAL NOT NULL DEFAULT 0,
                    purchase_price REAL NOT NULL DEFAULT 0,
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS spoilage_logs (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    item_id INTEGER REFERENCES items(id) ON DELETE SET NULL,
                    item_name TEXT NOT NULL,
                    batch_id INTEGER REFERENCES item_batches(id) ON DELETE SET NULL,
                    warehouse_id INTEGER REFERENCES warehouses(id) ON DELETE SET NULL,
                    quantity REAL NOT NULL,
                    unit_cost REAL NOT NULL DEFAULT 0,
                    total_loss REAL NOT NULL DEFAULT 0,
                    reason TEXT NOT NULL DEFAULT 'منتهي الصلاحية',
                    notes TEXT DEFAULT '',
                    username TEXT DEFAULT '',
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS restock_logs (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    item_id INTEGER REFERENCES items(id) ON DELETE SET NULL,
                    item_name TEXT NOT NULL,
                    quantity REAL NOT NULL,
                    purchase_price REAL NOT NULL,
                    selling_price REAL NOT NULL,
                    expiry_date DATE NULL,
                    total_cost REAL NOT NULL,
                    paid_from_cash BOOLEAN NOT NULL DEFAULT FALSE,
                    supplier_id INTEGER,
                    warehouse_id INTEGER,
                    payment_mode TEXT DEFAULT 'none',
                    invoice_number TEXT DEFAULT '',
                    username TEXT DEFAULT '',
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS purchase_invoices (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    supplier_id INTEGER REFERENCES suppliers(id) ON DELETE SET NULL,
                    warehouse_id INTEGER REFERENCES warehouses(id) ON DELETE SET NULL,
                    invoice_number TEXT DEFAULT '',
                    total_amount REAL NOT NULL DEFAULT 0,
                    paid_amount REAL NOT NULL DEFAULT 0,
                    payment_mode TEXT NOT NULL DEFAULT 'cash',
                    notes TEXT DEFAULT '',
                    username TEXT DEFAULT '',
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS supplier_payments (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    supplier_id INTEGER REFERENCES suppliers(id) ON DELETE CASCADE,
                    payment_date TEXT DEFAULT '',
                    amount REAL NOT NULL,
                    notes TEXT DEFAULT '',
                    username TEXT DEFAULT '',
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS invoices (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    date TEXT NOT NULL,
                    item_id INTEGER REFERENCES items(id) ON DELETE SET NULL,
                    warehouse_id INTEGER,
                    quantity_sold REAL,
                    selling_price REAL,
                    total REAL,
                    discount REAL DEFAULT 0,
                    tax_amount REAL NOT NULL DEFAULT 0,
                    net_total REAL,
                    payment_type TEXT DEFAULT 'cash',
                    wallet_name TEXT DEFAULT '',
                    transfer_ref TEXT DEFAULT '',
                    customer_id INTEGER REFERENCES customers(id) ON DELETE SET NULL,
                    customer_name TEXT DEFAULT '',
                    receipt_number TEXT DEFAULT '',
                    serial_number TEXT DEFAULT '',
                    seller_user_id INTEGER,
                    seller_username TEXT DEFAULT '',
                    loyalty_points_earned REAL NOT NULL DEFAULT 0,
                    loyalty_points_redeemed REAL NOT NULL DEFAULT 0,
                    loyalty_discount REAL NOT NULL DEFAULT 0
                )",

                @"CREATE TABLE IF NOT EXISTS cash_flow (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    date TEXT NOT NULL,
                    type TEXT NOT NULL,
                    category TEXT NOT NULL,
                    amount REAL NOT NULL,
                    invoice_number TEXT DEFAULT '',
                    notes TEXT DEFAULT '',
                    customer_id INTEGER REFERENCES customers(id) ON DELETE SET NULL,
                    payment_method TEXT NOT NULL DEFAULT 'cash',
                    wallet_name TEXT DEFAULT '',
                    transfer_ref TEXT DEFAULT ''
                )",

                @"CREATE TABLE IF NOT EXISTS recurring_expenses (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    title TEXT NOT NULL,
                    category TEXT NOT NULL DEFAULT 'مصاريف تشغيل',
                    default_amount REAL NOT NULL DEFAULT 0,
                    due_day INTEGER NOT NULL DEFAULT 1,
                    notes TEXT DEFAULT '',
                    last_paid_month TEXT DEFAULT '',
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS purchase_orders (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    item_name TEXT NOT NULL,
                    required_quantity INTEGER NOT NULL,
                    priority TEXT DEFAULT 'متوسط',
                    status TEXT DEFAULT 'مطلوب',
                    date_requested TEXT NOT NULL,
                    notes TEXT DEFAULT ''
                )",

                @"CREATE TABLE IF NOT EXISTS returns_log (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    sale_id INTEGER,
                    item_name TEXT DEFAULT '',
                    return_quantity REAL DEFAULT 0,
                    return_amount REAL DEFAULT 0,
                    reason TEXT DEFAULT '',
                    return_date TEXT DEFAULT ''
                )",

                @"CREATE TABLE IF NOT EXISTS activity_logs (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    username TEXT DEFAULT '',
                    action TEXT NOT NULL,
                    details TEXT DEFAULT '',
                    ip_address TEXT DEFAULT '',
                    log_date TEXT NOT NULL
                )",

                @"CREATE TABLE IF NOT EXISTS backups_log (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    backup_date TEXT NOT NULL,
                    backup_type TEXT NOT NULL,
                    file_path TEXT NOT NULL
                )",

                @"CREATE TABLE IF NOT EXISTS accounts (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    code TEXT NOT NULL,
                    name TEXT NOT NULL,
                    account_type TEXT NOT NULL,
                    is_system BOOLEAN NOT NULL DEFAULT TRUE,
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    UNIQUE (store_id, code)
                )",

                @"CREATE TABLE IF NOT EXISTS journal_entries (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    entry_date TEXT NOT NULL,
                    description TEXT NOT NULL,
                    reference_type TEXT DEFAULT '',
                    reference_id TEXT DEFAULT '',
                    username TEXT DEFAULT '',
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS journal_entry_lines (
                    id SERIAL PRIMARY KEY,
                    entry_id INTEGER REFERENCES journal_entries(id) ON DELETE CASCADE,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    account_id INTEGER REFERENCES accounts(id) ON DELETE CASCADE,
                    account_code TEXT NOT NULL,
                    debit REAL NOT NULL DEFAULT 0,
                    credit REAL NOT NULL DEFAULT 0,
                    memo TEXT DEFAULT ''
                )",

                @"CREATE TABLE IF NOT EXISTS cash_shifts (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    warehouse_id INTEGER REFERENCES warehouses(id) ON DELETE SET NULL,
                    cashier_username TEXT NOT NULL,
                    opening_balance REAL NOT NULL DEFAULT 0,
                    expected_cash REAL NOT NULL DEFAULT 0,
                    actual_cash REAL NOT NULL DEFAULT 0,
                    variance REAL NOT NULL DEFAULT 0,
                    status TEXT NOT NULL DEFAULT 'open',
                    notes TEXT DEFAULT '',
                    opened_at TEXT NOT NULL,
                    closed_at TEXT DEFAULT '',
                    closed_by TEXT DEFAULT ''
                )",

                @"CREATE TABLE IF NOT EXISTS vouchers (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    voucher_number TEXT NOT NULL,
                    voucher_type TEXT NOT NULL,
                    party_type TEXT NOT NULL DEFAULT 'general',
                    party_id INTEGER NULL,
                    party_name TEXT NOT NULL,
                    amount REAL NOT NULL,
                    account_code TEXT NOT NULL DEFAULT '1001',
                    payment_method TEXT NOT NULL DEFAULT 'نقدي',
                    wallet_name TEXT DEFAULT '',
                    transfer_ref TEXT DEFAULT '',
                    notes TEXT DEFAULT '',
                    voucher_date TEXT NOT NULL,
                    username TEXT DEFAULT '',
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS employee_advances (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    user_id INTEGER REFERENCES users(id) ON DELETE CASCADE,
                    employee_name TEXT NOT NULL,
                    amount REAL NOT NULL,
                    advance_date TEXT NOT NULL,
                    notes TEXT DEFAULT '',
                    status TEXT NOT NULL DEFAULT 'open',
                    payroll_run_id INTEGER NULL,
                    username TEXT DEFAULT '',
                    advance_type TEXT NOT NULL DEFAULT 'cash',
                    item_details TEXT DEFAULT '',
                    receipt_number TEXT DEFAULT '',
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS payroll_runs (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    user_id INTEGER REFERENCES users(id) ON DELETE CASCADE,
                    employee_name TEXT NOT NULL,
                    pay_month TEXT NOT NULL,
                    base_salary REAL NOT NULL DEFAULT 0,
                    bonuses REAL NOT NULL DEFAULT 0,
                    sales_commission REAL NOT NULL DEFAULT 0,
                    deductions REAL NOT NULL DEFAULT 0,
                    advances_deducted REAL NOT NULL DEFAULT 0,
                    net_paid REAL NOT NULL DEFAULT 0,
                    notes TEXT DEFAULT '',
                    paid_date TEXT NOT NULL,
                    username TEXT DEFAULT '',
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS clinic_appointments (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    customer_id INTEGER REFERENCES customers(id) ON DELETE CASCADE,
                    patient_name TEXT NOT NULL,
                    appointment_date TEXT NOT NULL,
                    treatment_plan TEXT DEFAULT '',
                    session_notes TEXT DEFAULT '',
                    total_fee REAL NOT NULL DEFAULT 0,
                    paid_amount REAL NOT NULL DEFAULT 0,
                    status TEXT NOT NULL DEFAULT 'مجدول',
                    username TEXT DEFAULT '',
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS hotel_rooms (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    room_number TEXT NOT NULL,
                    room_type TEXT NOT NULL DEFAULT 'غرفة مفردة',
                    nightly_rate REAL NOT NULL DEFAULT 0,
                    status TEXT NOT NULL DEFAULT 'available',
                    notes TEXT DEFAULT '',
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    UNIQUE (store_id, room_number)
                )",

                @"CREATE TABLE IF NOT EXISTS hotel_bookings (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    room_id INTEGER REFERENCES hotel_rooms(id) ON DELETE CASCADE,
                    customer_id INTEGER REFERENCES customers(id) ON DELETE SET NULL,
                    guest_name TEXT NOT NULL,
                    guest_phone TEXT DEFAULT '',
                    check_in_date TEXT NOT NULL,
                    check_out_date TEXT DEFAULT '',
                    nights INTEGER NOT NULL DEFAULT 1,
                    nightly_rate REAL NOT NULL DEFAULT 0,
                    extra_services REAL NOT NULL DEFAULT 0,
                    services_notes TEXT DEFAULT '',
                    total_amount REAL NOT NULL DEFAULT 0,
                    paid_amount REAL NOT NULL DEFAULT 0,
                    status TEXT NOT NULL DEFAULT 'checked_in',
                    username TEXT DEFAULT '',
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE TABLE IF NOT EXISTS synced_transactions (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    client_tx_id TEXT NOT NULL,
                    op_type TEXT NOT NULL,
                    receipt_number TEXT DEFAULT '',
                    synced_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    UNIQUE (store_id, client_tx_id)
                )",

                @"CREATE TABLE IF NOT EXISTS audit_logs (
                    id SERIAL PRIMARY KEY,
                    store_id INTEGER REFERENCES stores(id) ON DELETE CASCADE,
                    username TEXT NOT NULL DEFAULT '',
                    action_type TEXT NOT NULL DEFAULT '',
                    section TEXT NOT NULL DEFAULT '',
                    target_ref TEXT DEFAULT '',
                    before_data TEXT DEFAULT '',
                    after_data TEXT DEFAULT '',
                    details TEXT DEFAULT '',
                    ip_address TEXT DEFAULT '',
                    created_at TEXT NOT NULL DEFAULT ''
                )",

                @"CREATE TABLE IF NOT EXISTS trial_requests (
                    id SERIAL PRIMARY KEY,
                    business_name TEXT NOT NULL,
                    owner_name TEXT NOT NULL,
                    phone TEXT NOT NULL,
                    business_type TEXT DEFAULT 'general',
                    notes TEXT DEFAULT '',
                    status TEXT NOT NULL DEFAULT 'pending',
                    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                )",

                @"CREATE SEQUENCE IF NOT EXISTS receipt_seq START 1001",
                @"CREATE SEQUENCE IF NOT EXISTS voucher_seq START 1001",

                // Safe ALTER upgrades for older schemas
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS owner_name TEXT DEFAULT ''",
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS phone TEXT DEFAULT ''",
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS address TEXT DEFAULT ''",
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS max_users INTEGER NOT NULL DEFAULT 20",
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS max_warehouses INTEGER NOT NULL DEFAULT 10",
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS business_type TEXT NOT NULL DEFAULT 'general'",
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS enable_fractions BOOLEAN NOT NULL DEFAULT FALSE",
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS tax_enabled BOOLEAN NOT NULL DEFAULT FALSE",
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS tax_rate REAL NOT NULL DEFAULT 0",
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS tax_number TEXT DEFAULT ''",
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS secondary_currency TEXT DEFAULT ''",
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS exchange_rate REAL NOT NULL DEFAULT 1",
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS custom_bg TEXT DEFAULT ''",
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS bg_use_default BOOLEAN NOT NULL DEFAULT TRUE",
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS loyalty_enabled BOOLEAN NOT NULL DEFAULT FALSE",
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS loyalty_amount_unit REAL NOT NULL DEFAULT 1000",
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS loyalty_points_per_unit REAL NOT NULL DEFAULT 1",
                @"ALTER TABLE stores ADD COLUMN IF NOT EXISTS loyalty_point_value REAL NOT NULL DEFAULT 10",
                @"ALTER TABLE platform_settings ADD COLUMN IF NOT EXISTS gemini_api_key TEXT DEFAULT ''",
                @"ALTER TABLE platform_settings ADD COLUMN IF NOT EXISTS default_store_bg TEXT DEFAULT ''",
                @"ALTER TABLE users ADD COLUMN IF NOT EXISTS base_salary REAL NOT NULL DEFAULT 0",
                @"ALTER TABLE users ADD COLUMN IF NOT EXISTS commission_rate REAL NOT NULL DEFAULT 0",
                @"ALTER TABLE customers ADD COLUMN IF NOT EXISTS last_payment_date TEXT DEFAULT ''",
                @"ALTER TABLE customers ADD COLUMN IF NOT EXISTS file_number TEXT DEFAULT ''",
                @"ALTER TABLE customers ADD COLUMN IF NOT EXISTS medical_history TEXT DEFAULT ''",
                @"ALTER TABLE customers ADD COLUMN IF NOT EXISTS allergies TEXT DEFAULT ''",
                @"ALTER TABLE customers ADD COLUMN IF NOT EXISTS loyalty_points REAL NOT NULL DEFAULT 0",
                @"ALTER TABLE items ADD COLUMN IF NOT EXISTS exclude_from_shortages BOOLEAN NOT NULL DEFAULT FALSE",
                @"ALTER TABLE items ADD COLUMN IF NOT EXISTS wholesale_price REAL DEFAULT 0",
                @"ALTER TABLE items ADD COLUMN IF NOT EXISTS unit_name TEXT DEFAULT 'حبة'",
                @"ALTER TABLE items ADD COLUMN IF NOT EXISTS sub_unit_name TEXT DEFAULT ''",
                @"ALTER TABLE items ADD COLUMN IF NOT EXISTS sub_units_per_unit INTEGER DEFAULT 1",
                @"ALTER TABLE items ADD COLUMN IF NOT EXISTS model TEXT DEFAULT ''",
                @"ALTER TABLE items ADD COLUMN IF NOT EXISTS warranty_months INTEGER DEFAULT 0",
                @"ALTER TABLE items ADD COLUMN IF NOT EXISTS size TEXT DEFAULT ''",
                @"ALTER TABLE items ADD COLUMN IF NOT EXISTS color TEXT DEFAULT ''",
                @"ALTER TABLE items ADD COLUMN IF NOT EXISTS part_number TEXT DEFAULT ''",
                @"ALTER TABLE invoices ADD COLUMN IF NOT EXISTS customer_name TEXT DEFAULT ''",
                @"ALTER TABLE invoices ADD COLUMN IF NOT EXISTS wallet_name TEXT DEFAULT ''",
                @"ALTER TABLE invoices ADD COLUMN IF NOT EXISTS transfer_ref TEXT DEFAULT ''",
                @"ALTER TABLE invoices ADD COLUMN IF NOT EXISTS seller_user_id INTEGER",
                @"ALTER TABLE invoices ADD COLUMN IF NOT EXISTS seller_username TEXT DEFAULT ''",
                @"ALTER TABLE invoices ADD COLUMN IF NOT EXISTS loyalty_points_earned REAL NOT NULL DEFAULT 0",
                @"ALTER TABLE invoices ADD COLUMN IF NOT EXISTS loyalty_points_redeemed REAL NOT NULL DEFAULT 0",
                @"ALTER TABLE invoices ADD COLUMN IF NOT EXISTS loyalty_discount REAL NOT NULL DEFAULT 0",
                @"ALTER TABLE cash_flow ADD COLUMN IF NOT EXISTS payment_method TEXT NOT NULL DEFAULT 'cash'",
                @"ALTER TABLE cash_flow ADD COLUMN IF NOT EXISTS wallet_name TEXT DEFAULT ''",
                @"ALTER TABLE cash_flow ADD COLUMN IF NOT EXISTS transfer_ref TEXT DEFAULT ''",
                @"ALTER TABLE vouchers ADD COLUMN IF NOT EXISTS wallet_name TEXT DEFAULT ''",
                @"ALTER TABLE vouchers ADD COLUMN IF NOT EXISTS transfer_ref TEXT DEFAULT ''",
                @"ALTER TABLE supplier_payments ADD COLUMN IF NOT EXISTS payment_date TEXT DEFAULT ''",
                @"ALTER TABLE employee_advances ADD COLUMN IF NOT EXISTS advance_type TEXT NOT NULL DEFAULT 'cash'",
                @"ALTER TABLE employee_advances ADD COLUMN IF NOT EXISTS item_details TEXT DEFAULT ''",
                @"ALTER TABLE employee_advances ADD COLUMN IF NOT EXISTS receipt_number TEXT DEFAULT ''",
                @"ALTER TABLE payroll_runs ADD COLUMN IF NOT EXISTS sales_commission REAL NOT NULL DEFAULT 0",
                @"ALTER TABLE synced_transactions ADD COLUMN IF NOT EXISTS receipt_number TEXT DEFAULT ''",

                // Indexes matching app.py
                @"CREATE INDEX IF NOT EXISTS idx_items_store_qty ON items (store_id, quantity)",
                @"CREATE INDEX IF NOT EXISTS idx_items_store_expiry ON items (store_id, expiry_date)",
                @"CREATE INDEX IF NOT EXISTS idx_invoices_store_date ON invoices (store_id, date)",
                @"CREATE INDEX IF NOT EXISTS idx_invoices_store_receipt ON invoices (store_id, receipt_number)",
                @"CREATE INDEX IF NOT EXISTS idx_invoices_seller ON invoices (store_id, seller_user_id, date)",
                @"CREATE INDEX IF NOT EXISTS idx_customers_store ON customers (store_id)",
                @"CREATE INDEX IF NOT EXISTS idx_cash_flow_store_date ON cash_flow (store_id, date)",
                @"CREATE INDEX IF NOT EXISTS idx_item_batches_fefo ON item_batches (store_id, item_id, expiry_date)",
                @"CREATE INDEX IF NOT EXISTS idx_journal_entries_store_date ON journal_entries (store_id, entry_date)",
                @"CREATE INDEX IF NOT EXISTS idx_journal_lines_store_code ON journal_entry_lines (store_id, account_code)",
            };

        foreach (var sql in statements)
        {
            try
            {
                await using var cmd = new NpgsqlCommand(sql, conn);
                await cmd.ExecuteNonQueryAsync();
            }
            catch (NpgsqlException)
            {
                // Ignore harmless ALTER/index differences on pre-existing Web tables
            }
        }

        // Ensure default Store #1 exists
        await using (var checkCmd = new NpgsqlCommand("SELECT COUNT(*) FROM stores WHERE id = 1", conn))
        {
            var count = Convert.ToInt64(await checkCmd.ExecuteScalarAsync());
            if (count == 0)
            {
                await using var insStore = new NpgsqlCommand(
                    "INSERT INTO stores (id, store_name, owner_name, currency, plan_type, subscription_status, subscription_end) VALUES (1, 'المتجر الرئيسي', 'الإدارة', 'ريال يمني', 'paid', 'active', NULL) ON CONFLICT (id) DO NOTHING",
                    conn);
                await insStore.ExecuteNonQueryAsync();
                await using var syncSeq = new NpgsqlCommand(
                    "SELECT setval(pg_get_serial_sequence('stores', 'id'), COALESCE((SELECT MAX(id) FROM stores), 1), true)",
                    conn);
                await syncSeq.ExecuteNonQueryAsync();
            }
        }

        await EnsureStoreDefaultsAsync(conn, null, 1);

        if (!string.IsNullOrWhiteSpace(_db.Config.SuperAdminUser) &&
            !string.IsNullOrWhiteSpace(_db.Config.SuperAdminPass))
        {
            await using var saCheck = new NpgsqlCommand("SELECT id FROM users WHERE username = @u", conn);
            saCheck.Parameters.AddWithValue("@u", _db.Config.SuperAdminUser);
            var existing = await saCheck.ExecuteScalarAsync();
            if (existing is null)
            {
                await using var insSa = new NpgsqlCommand(
                    "INSERT INTO users (username, password, fullname, role, permissions, store_id) VALUES (@u, @p, 'مالك المنصة', 'super_admin', ARRAY['all']::text[], 1)",
                    conn);
                insSa.Parameters.AddWithValue("@u", _db.Config.SuperAdminUser);
                insSa.Parameters.AddWithValue("@p", PasswordHasher.HashPassword(_db.Config.SuperAdminPass));
                await insSa.ExecuteNonQueryAsync();
            }
        }
    }

    public static async Task<int> EnsureStoreDefaultsAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, int storeId)
    {
        foreach (var acc in DefaultAccounts.All)
        {
            await using var cmd = new NpgsqlCommand(
                "INSERT INTO accounts (store_id, code, name, account_type, is_system) VALUES (@s, @c, @n, @t, TRUE) ON CONFLICT (store_id, code) DO NOTHING",
                conn, tx);
            cmd.Parameters.AddWithValue("@s", storeId);
            cmd.Parameters.AddWithValue("@c", acc.Code);
            cmd.Parameters.AddWithValue("@n", acc.Name);
            cmd.Parameters.AddWithValue("@t", acc.AccountType);
            await cmd.ExecuteNonQueryAsync();
        }

        await using var whCmd = new NpgsqlCommand(
            "SELECT id FROM warehouses WHERE store_id = @s ORDER BY is_main DESC, id ASC LIMIT 1",
            conn, tx);
        whCmd.Parameters.AddWithValue("@s", storeId);
        var whObj = await whCmd.ExecuteScalarAsync();
        if (whObj is int whId) return whId;
        if (whObj is not null && whObj != DBNull.Value) return Convert.ToInt32(whObj);

        await using var insWh = new NpgsqlCommand(
            "INSERT INTO warehouses (store_id, name, location, is_main) VALUES (@s, 'المخزن الرئيسي', 'الفرع الرئيسي', TRUE) RETURNING id",
            conn, tx);
        insWh.Parameters.AddWithValue("@s", storeId);
        return Convert.ToInt32(await insWh.ExecuteScalarAsync());
    }
}
