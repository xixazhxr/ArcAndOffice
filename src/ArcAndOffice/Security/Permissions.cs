namespace ArcAndOffice.Security;

/// <summary>Roles from least to most privileged. Stored as text in the database, so names must not change.</summary>
public enum UserRole
{
    Staff,
    Accountant,
    Manager,
    Administrator
}

/// <summary>Everything a user can be allowed to do. Checked in the data layer, not only by hiding buttons.</summary>
public enum Permission
{
    ViewQuotations,
    EditQuotations,
    /// <summary>Move a quotation to Approved or Rejected.</summary>
    ApproveQuotations,
    DeleteQuotations,

    /// <summary>Invoices, delivery orders, receipts and credit notes.</summary>
    ViewDocuments,
    ManageDocuments,
    RecordPayments,

    ViewCustomers,
    ManageCustomers,

    ViewCatalog,
    ManageCatalog,

    /// <summary>Company settings, terms templates and backups.</summary>
    ManageSettings,

    /// <summary>Income, expenses, payables, receivables, the financial overview and the reports.</summary>
    ViewAccounts,

    /// <summary>Record income, expenses and supplier bills, make payments, reverse entries.</summary>
    ManageAccounts,

    ViewSuppliers,
    ManageSuppliers,

    /// <summary>Company Documents: see and download files in the ordinary categories.</summary>
    ViewFiles,
    UploadFiles,

    /// <summary>Rename, re-describe, archive and restore files.</summary>
    ManageFiles,

    /// <summary>See and open files in protected categories (HR, contracts, important company papers).</summary>
    ViewProtectedFiles,

    /// <summary>Add, rename, protect and archive document categories.</summary>
    ManageFileCategories,

    ManageUsers,
    ViewAuditLog
}

/// <summary>Which role gets which permissions. Least privilege: a role has only what its work needs.</summary>
public static class RolePermissions
{
    private static readonly Permission[] StaffSet =
    {
        Permission.ViewQuotations, Permission.EditQuotations,
        Permission.ViewCustomers, Permission.ViewCatalog,
        Permission.ViewSuppliers, Permission.ViewFiles, Permission.UploadFiles
    };

    private static readonly Permission[] AccountantSet =
    {
        Permission.ViewQuotations,
        Permission.ViewDocuments, Permission.ManageDocuments, Permission.RecordPayments,
        Permission.ViewCustomers, Permission.ViewCatalog,
        Permission.ViewSuppliers, Permission.ManageSuppliers,
        Permission.ViewFiles, Permission.UploadFiles, Permission.ManageFiles,
        Permission.ViewAccounts, Permission.ManageAccounts
    };

    private static readonly Permission[] ManagerSet =
        StaffSet.Concat(new[]
        {
            Permission.ApproveQuotations, Permission.DeleteQuotations,
            Permission.ViewDocuments,
            Permission.ManageCustomers, Permission.ManageCatalog,
            Permission.ManageSuppliers, Permission.ManageFiles, Permission.ViewProtectedFiles,
            Permission.ViewAccounts
        }).ToArray();

    public static IReadOnlySet<Permission> For(UserRole role) => role switch
    {
        UserRole.Administrator => Enum.GetValues<Permission>().ToHashSet(),
        UserRole.Manager => ManagerSet.ToHashSet(),
        UserRole.Accountant => AccountantSet.ToHashSet(),
        _ => StaffSet.ToHashSet()
    };

    public static bool Has(UserRole role, Permission permission) => For(role).Contains(permission);

    /// <summary>What the permission lets someone do, in words, for "you are not allowed to ..." messages.</summary>
    public static string Describe(Permission permission) => permission switch
    {
        Permission.ViewQuotations => "view quotations",
        Permission.EditQuotations => "create or edit quotations",
        Permission.ApproveQuotations => "approve or reject quotations",
        Permission.DeleteQuotations => "delete quotations",
        Permission.ViewDocuments => "view invoices and other documents",
        Permission.ManageDocuments => "create, issue or void invoices and other documents",
        Permission.RecordPayments => "record payments",
        Permission.ViewCustomers => "view customers",
        Permission.ManageCustomers => "add, edit or delete customers",
        Permission.ViewCatalog => "view products and services",
        Permission.ManageCatalog => "add, edit or delete products and services",
        Permission.ManageSettings => "change company settings",
        Permission.ViewAccounts => "view the accounts and financial reports",
        Permission.ManageAccounts => "record income, expenses or supplier bills",
        Permission.ViewSuppliers => "view suppliers",
        Permission.ManageSuppliers => "add, edit or delete suppliers",
        Permission.ViewFiles => "view company documents",
        Permission.UploadFiles => "upload company documents",
        Permission.ManageFiles => "rename, archive or restore company documents",
        Permission.ViewProtectedFiles => "open protected company documents",
        Permission.ManageFileCategories => "manage document categories",
        Permission.ManageUsers => "manage users",
        Permission.ViewAuditLog => "view the activity log",
        _ => permission.ToString()
    };
}
