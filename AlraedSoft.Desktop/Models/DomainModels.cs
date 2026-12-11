using System;
using System.Collections.Generic;

namespace AlraedSoft.Desktop.Models;

public sealed record BusinessProfileDefinition(
    string Code,
    string Label,
    string Description,
    bool DefaultExpiry,
    bool DefaultSerial,
    bool DefaultFractions);

public static class BusinessTypes
{
    public static readonly IReadOnlyDictionary<string, BusinessProfileDefinition> All =
        new Dictionary<string, BusinessProfileDefinition>(StringComparer.OrdinalIgnoreCase)
        {
            ["general"] = new(
                "general",
                "تجارة عامة / قطع غيار / جملة",
                "مناسب للمحلات التجارية العامة، قطع الغيار، والبيع بالجملة والتجزئة مع دعم المخازن المتعددة.",
                DefaultExpiry: false, DefaultSerial: true, DefaultFractions: false),
            ["electronics"] = new(
                "electronics",
                "محلات الإلكترونيات والهواتف",
                "يدعم الرقم التسلسلي (IMEI/Serial)، رقم الموديل، ومدة الضمان بالأشهر في الفاتورة والمخزن.",
                DefaultExpiry: false, DefaultSerial: true, DefaultFractions: false),
            ["pharmacy"] = new(
                "pharmacy",
                "صيدليات ومستلزمات طبية",
                "يدعم تواريخ انتهاء الصلاحية وتنبيهاتها، وتجزئة الوحدات (علبة / شريط / حبة).",
                DefaultExpiry: true, DefaultSerial: false, DefaultFractions: true),
            ["grocery"] = new(
                "grocery",
                "سوبرماركت ومواد غذائية",
                "يدعم تواريخ انتهاء الصلاحية والبيع بالوزن والكسور العشرية (كيلو / نصف / ربع).",
                DefaultExpiry: true, DefaultSerial: false, DefaultFractions: true),
            ["clothing"] = new(
                "clothing",
                "محلات الملابس والأحذية",
                "يدعم المقاسات والألوان لكل صنف مع عرضها في شاشة البيع والمخزن.",
                DefaultExpiry: false, DefaultSerial: false, DefaultFractions: false),
            ["clinic"] = new(
                "clinic",
                "العيادات والمراكز الطبية",
                "يوفر ملفات المرضى (رقم الملف، التاريخ المرضي، الحساسية)، إدارة المواعيد والجلسات العلاجية والرسوم.",
                DefaultExpiry: false, DefaultSerial: false, DefaultFractions: false),
            ["hotel"] = new(
                "hotel",
                "الفنادق والشقق المفروشة",
                "يوفر لوحة الغرف والأجنحة، تسجيل دخول وخروج النزلاء، حساب الليالي والخدمات الإضافية والذمم.",
                DefaultExpiry: false, DefaultSerial: false, DefaultFractions: false),
        };

    public static BusinessProfileDefinition GetOrDefault(string? code)
        => !string.IsNullOrWhiteSpace(code) && All.TryGetValue(code.Trim(), out var def)
            ? def
            : All["general"];
}

public sealed record AccountTemplate(string Code, string Name, string AccountType);

public static class DefaultAccounts
{
    public static readonly IReadOnlyList<AccountTemplate> All = new List<AccountTemplate>
    {
        new("1001", "الصندوق والخزينة", "asset"),
        new("1002", "المحافظ الإلكترونية والحوالات", "asset"),
        new("1101", "ذمم العملاء والمرضى", "asset"),
        new("1105", "سلف وعهد الموظفين", "asset"),
        new("1201", "المخزون السلعي", "asset"),
        new("2001", "ذمم الموردين", "liability"),
        new("2201", "ضريبة القيمة المضافة المستحقة", "liability"),
        new("3001", "رأس المال والأرصدة الافتتاحية", "equity"),
        new("3101", "المسحوبات الشخصية", "equity"),
        new("4001", "إيرادات المبيعات", "revenue"),
        new("4002", "إيرادات أخرى ومقبوضات متنوعة", "revenue"),
        new("4101", "مردودات المبيعات", "revenue"),
        new("4201", "خصم مسموح به", "revenue"),
        new("4301", "إيرادات خدمات وأخرى", "revenue"),
        new("5001", "تكلفة البضاعة المباعة", "expense"),
        new("5101", "مصاريف تشغيلية وإدارية", "expense"),
        new("5102", "الرواتب والأجور", "expense"),
        new("5201", "عجز الصندوق وفروقات العملة", "expense"),
        new("5202", "خسائر التالف ومنتهي الصلاحية", "expense"),
    };
}

public static class PermissionKeys
{
    public static readonly string[] All =
    [
        "can_sell",
        "can_manage_inventory",
        "can_view_debtors",
        "can_view_cash_flow",
        "can_view_reports",
        "can_manage_returns",
    ];

    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        ["can_sell"] = "إنشاء وتعديل وحذف المبيعات",
        ["can_manage_inventory"] = "إدارة المخزون والأصناف والتوريد",
        ["can_view_debtors"] = "إدارة العملاء والمديونين والتحصيل",
        ["can_view_cash_flow"] = "عرض وإدارة الصندوق والمحافظ والقيود",
        ["can_view_reports"] = "عرض التقارير المالية والأرباح والأسعار",
        ["can_manage_returns"] = "إدارة مرتجعات المبيعات",
    };

    public static readonly IReadOnlyDictionary<string, string> LegacyMap = new Dictionary<string, string>
    {
        ["create_sale"] = "can_sell",
        ["edit_sale"] = "can_sell",
        ["change_price"] = "can_sell",
        ["add_item"] = "can_manage_inventory",
        ["restock"] = "can_manage_inventory",
        ["manage_debts"] = "can_view_debtors",
        ["view_profits"] = "can_view_reports",
        ["view_cost"] = "can_view_reports",
    };
}

public sealed class StoreSettings
{
    public int Id { get; set; } = 1;
    public string StoreName { get; set; } = "نظام إدارة المتجر";
    public string OwnerName { get; set; } = "";
    public string StorePhone { get; set; } = "";
    public string StoreAddress { get; set; } = "";
    public string Currency { get; set; } = "ريال يمني";
    public string PlanType { get; set; } = "paid";
    public string SubscriptionStatus { get; set; } = "active";
    public string SubscriptionEnd { get; set; } = "";
    public int MaxUsers { get; set; } = 20;
    public int MaxWarehouses { get; set; } = 10;
    public string BusinessType { get; set; } = "general";
    public bool EnableExpiry { get; set; } = true;
    public bool EnableSerial { get; set; } = false;
    public bool EnableFractions { get; set; } = false;
    public bool TaxEnabled { get; set; } = false;
    public double TaxRate { get; set; } = 0;
    public string TaxNumber { get; set; } = "";
    public string SecondaryCurrency { get; set; } = "";
    public double ExchangeRate { get; set; } = 1.0;
    public bool LoyaltyEnabled { get; set; } = false;
    public double LoyaltyAmountUnit { get; set; } = 1000.0;
    public double LoyaltyPointsPerUnit { get; set; } = 1.0;
    public double LoyaltyPointValue { get; set; } = 10.0;
    public string CustomBg { get; set; } = "";
    public bool BgUseDefault { get; set; } = true;

    public bool IsSuspended => !string.Equals(SubscriptionStatus, "active", StringComparison.OrdinalIgnoreCase);
    public string BusinessTypeLabel => BusinessTypes.GetOrDefault(BusinessType).Label;
}

public sealed class PlatformSettings
{
    public bool MaintenanceMode { get; set; } = false;
    public string MaintenanceMessage { get; set; } = "النظام قيد الصيانة والتحديث السريع حالياً، وسيعود للعمل خلال دقائق.";
    public string SupportWhatsapp { get; set; } = "";
    public string SupportName { get; set; } = "إدارة المنصة";
    public string BroadcastBanner { get; set; } = "";
    public string DefaultBg { get; set; } = "";
    public string GeminiApiKey { get; set; } = "";
}

public sealed class UserSession
{
    public int UserId { get; set; }
    public string Username { get; set; } = "";
    public string Fullname { get; set; } = "";
    public string Role { get; set; } = "employee";
    public int StoreId { get; set; } = 1;
    public List<string> Permissions { get; set; } = new();
    public bool Impersonating { get; set; }
    public string OriginalSuperAdmin { get; set; } = "";

    public bool IsSuperAdmin => string.Equals(Role, "super_admin", StringComparison.OrdinalIgnoreCase);
    public bool IsStoreAdmin => IsSuperAdmin || string.Equals(Role, "store_admin", StringComparison.OrdinalIgnoreCase) || string.Equals(Role, "admin", StringComparison.OrdinalIgnoreCase);

    public bool HasPermission(string perm)
    {
        if (IsStoreAdmin) return true;
        if (Permissions.Contains(perm)) return true;
        if (PermissionKeys.LegacyMap.TryGetValue(perm, out var mapped) && Permissions.Contains(mapped))
            return true;
        foreach (var kv in PermissionKeys.LegacyMap)
        {
            if (kv.Value == perm && Permissions.Contains(kv.Key))
                return true;
        }
        return false;
    }
}

public sealed class NavAlertsSummary
{
    public int CriticalCount { get; set; }
    public int ExpiryCount { get; set; }
    public int PendingOrders { get; set; }
    public int DebtorsCount { get; set; }
    public int TotalCount => CriticalCount + ExpiryCount + PendingOrders;
}

public sealed class ItemRecord
{
    public int Id { get; set; }
    public int StoreId { get; set; }
    public string Name { get; set; } = "";
    public double PurchasePrice { get; set; }
    public double MinSellingPrice { get; set; }
    public double MaxSellingPrice { get; set; }
    public double AvgSellingPrice { get; set; }
    public double CurrentPrice { get; set; }
    public double Quantity { get; set; }
    public string ExpiryDate { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public string UnitName { get; set; } = "حبة";
    public string SubUnitName { get; set; } = "";
    public int SubUnitsPerUnit { get; set; } = 1;
    public string Model { get; set; } = "";
    public int WarrantyMonths { get; set; }
    public string Size { get; set; } = "";
    public string Color { get; set; } = "";
    public string PartNumber { get; set; } = "";
    public double WholesalePrice { get; set; }
}

public sealed class CustomerRecord
{
    public int Id { get; set; }
    public int StoreId { get; set; }
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
    public double TotalDebt { get; set; }
    public double LoyaltyPoints { get; set; }
    public string FileNumber { get; set; } = "";
    public string MedicalHistory { get; set; } = "";
    public string Allergies { get; set; } = "";
    public string LastPaymentDate { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
}

public sealed class WarehouseRecord
{
    public int Id { get; set; }
    public int StoreId { get; set; }
    public string Name { get; set; } = "";
    public string Location { get; set; } = "";
    public bool IsMain { get; set; }
    public int ItemsCount { get; set; }
    public double TotalUnits { get; set; }
    public double StockValue { get; set; }
}

public sealed class CartLineRequest
{
    public int ItemId { get; set; }
    public double Quantity { get; set; }
    public double? Price { get; set; }
    public string SerialNumber { get; set; } = "";
    public string ItemName { get; set; } = "";
    public string UnitLabel { get; set; } = "";
}

public sealed class SaleSubmissionRequest
{
    public List<CartLineRequest> CartLines { get; set; } = new();
    public string PaymentType { get; set; } = "cash"; // cash | wallet | credit | employee_advance
    public string WalletName { get; set; } = "";
    public string TransferRef { get; set; } = "";
    public int? EmployeeUserId { get; set; }
    public string CustomerChoice { get; set; } = ""; // "", "new", or id
    public string NewCustomerName { get; set; } = "";
    public string NewCustomerPhone { get; set; } = "";
    public double Discount { get; set; }
    public double RedeemPoints { get; set; }
    public int? WarehouseId { get; set; }
}

public sealed class SaleSubmissionResult
{
    public bool SavedOffline { get; set; }
    public string ReceiptNumber { get; set; } = "";
    public double NetTotal { get; set; }
    public double TaxTotal { get; set; }
    public double EarnedPoints { get; set; }
    public string Message { get; set; } = "";
}

public sealed class ReceiptLineItem
{
    public int Id { get; set; }
    public string ItemName { get; set; } = "";
    public double QuantitySold { get; set; }
    public double SellingPrice { get; set; }
    public double Total { get; set; }
    public string SerialNumber { get; set; } = "";
    public string Model { get; set; } = "";
    public int WarrantyMonths { get; set; }
    public string Size { get; set; } = "";
    public string Color { get; set; } = "";
    public string PartNumber { get; set; } = "";
}

public sealed class ReceiptDocumentData
{
    public string ReceiptNumber { get; set; } = "";
    public string SaleDate { get; set; } = "";
    public string PaymentType { get; set; } = "cash";
    public string WalletName { get; set; } = "";
    public string TransferRef { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public string CustomerPhone { get; set; } = "";
    public string SellerUsername { get; set; } = "";
    public List<ReceiptLineItem> Items { get; set; } = new();
    public double GrossTotal { get; set; }
    public double DiscountTotal { get; set; }
    public double LoyaltyDiscount { get; set; }
    public double LoyaltyPointsRedeemed { get; set; }
    public double LoyaltyPointsEarned { get; set; }
    public double CustomerLoyaltyBalance { get; set; }
    public double SubtotalAfterDiscount { get; set; }
    public double TaxTotal { get; set; }
    public double GrandTotal { get; set; }
}

public sealed class VoucherPrintData
{
    public int Id { get; set; }
    public string VoucherNumber { get; set; } = "";
    public string VoucherType { get; set; } = "receipt";
    public string PartyType { get; set; } = "customer";
    public string PartyName { get; set; } = "";
    public double Amount { get; set; }
    public string PaymentMethod { get; set; } = "نقدي";
    public string WalletName { get; set; } = "";
    public string TransferRef { get; set; } = "";
    public string Notes { get; set; } = "";
    public string VoucherDate { get; set; } = "";
    public string Username { get; set; } = "";
}

public sealed class JournalLineInput
{
    public string Code { get; set; } = "";
    public double Debit { get; set; }
    public double Credit { get; set; }
    public string Memo { get; set; } = "";
}

public sealed class PendingOfflineOp
{
    public string ClientTxId { get; set; } = "";
    public string OpType { get; set; } = ""; // sale | debt_payment | cash_flow
    public int StoreId { get; set; }
    public string CreatedAt { get; set; } = "";
    public string PayloadJson { get; set; } = "{}";
}
