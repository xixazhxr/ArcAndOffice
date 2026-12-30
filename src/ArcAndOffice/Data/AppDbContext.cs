using Microsoft.EntityFrameworkCore;
using ArcAndOffice.Models;

namespace ArcAndOffice.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Quotation> Quotations => Set<Quotation>();
    public DbSet<QuotationItem> QuotationItems => Set<QuotationItem>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CatalogItem> CatalogItems => Set<CatalogItem>();
    public DbSet<CompanySettings> CompanySettings => Set<CompanySettings>();
    public DbSet<TermsTemplate> TermsTemplates => Set<TermsTemplate>();

    public DbSet<BusinessDocument> Documents => Set<BusinessDocument>();

    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<AccountCategory> AccountCategories => Set<AccountCategory>();
    public DbSet<IncomeTransaction> IncomeTransactions => Set<IncomeTransaction>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<SupplierBill> SupplierBills => Set<SupplierBill>();
    public DbSet<FileCategory> FileCategories => Set<FileCategory>();
    public DbSet<CompanyFile> CompanyFiles => Set<CompanyFile>();

    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<AuditLogEntry> AuditLogs => Set<AuditLogEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AppUser>(e =>
        {
            e.ToTable("Users");
            e.Property(x => x.Username).IsRequired().HasMaxLength(50);
            e.Property(x => x.NormalizedUsername).IsRequired().HasMaxLength(50);
            e.HasIndex(x => x.NormalizedUsername).IsUnique();
            e.Property(x => x.DisplayName).IsRequired().HasMaxLength(100);
            e.Property(x => x.Email).HasMaxLength(150);
            e.Property(x => x.PasswordHash).IsRequired().HasMaxLength(200);
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            e.Ignore(x => x.RoleLabel);
            e.Ignore(x => x.StatusLabel);
            e.Ignore(x => x.LastLoginLabel);
        });

        modelBuilder.Entity<Supplier>(e =>
        {
            e.Property(x => x.CompanyName).IsRequired().HasMaxLength(200);
            e.Property(x => x.RegistrationNumber).HasMaxLength(50);
            e.Property(x => x.ContactPerson).HasMaxLength(150);
            e.Property(x => x.Email).HasMaxLength(150);
            e.Property(x => x.Phone).HasMaxLength(50);
            e.Property(x => x.Address).HasMaxLength(500);
            e.Property(x => x.TaxId).HasMaxLength(50);
            e.HasIndex(x => x.CompanyName);
        });

        modelBuilder.Entity<FileCategory>(e =>
        {
            e.Property(x => x.Name).IsRequired().HasMaxLength(100);
            e.Property(x => x.FolderName).IsRequired().HasMaxLength(50);
            e.HasIndex(x => x.Name).IsUnique();
            e.HasIndex(x => x.FolderName).IsUnique();
            // The ten categories from the spec. Ids are fixed so the seed is identical on every machine.
            e.HasData(
                new FileCategory { Id = 1, Name = "Invoices", FolderName = "Invoices", SortOrder = 1 },
                new FileCategory { Id = 2, Name = "Quotations", FolderName = "Quotations", SortOrder = 2 },
                new FileCategory { Id = 3, Name = "Tax Documents", FolderName = "Tax", SortOrder = 3 },
                new FileCategory { Id = 4, Name = "Financial Documents", FolderName = "Financial", SortOrder = 4 },
                new FileCategory { Id = 5, Name = "Company Registration", FolderName = "Company", SortOrder = 5 },
                new FileCategory { Id = 6, Name = "Contracts & Agreements", FolderName = "Contracts", SortOrder = 6, IsProtected = true },
                new FileCategory { Id = 7, Name = "Employee Documents", FolderName = "HR", SortOrder = 7, IsProtected = true },
                new FileCategory { Id = 8, Name = "Project Documents", FolderName = "Projects", SortOrder = 8 },
                new FileCategory { Id = 9, Name = "Important Company Documents", FolderName = "Important", SortOrder = 9, IsProtected = true },
                new FileCategory { Id = 10, Name = "Others", FolderName = "Others", SortOrder = 10 });
        });

        modelBuilder.Entity<CompanyFile>(e =>
        {
            e.Property(x => x.Name).IsRequired().HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.OriginalFileName).IsRequired().HasMaxLength(260);
            e.Property(x => x.StoredFileName).IsRequired().HasMaxLength(100);
            e.Property(x => x.Extension).IsRequired().HasMaxLength(10);
            e.Property(x => x.Sha256).IsRequired().HasMaxLength(64);
            e.Property(x => x.UploadedByUsername).IsRequired().HasMaxLength(50);
            e.HasIndex(x => x.CategoryId);
            e.HasIndex(x => x.UploadedUtc);
            e.HasIndex(x => x.Sha256);

            // A category that still holds files cannot be removed; the other links are cleared if their record goes.
            e.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Supplier>().WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Quotation>().WithMany().HasForeignKey(x => x.QuotationId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<BusinessDocument>().WithMany().HasForeignKey(x => x.BusinessDocumentId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<AccountCategory>(e =>
        {
            e.Property(x => x.Name).IsRequired().HasMaxLength(100);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(10);
            e.HasIndex(x => new { x.Kind, x.Name }).IsUnique();
            e.HasData(
                new AccountCategory { Id = 1, Kind = AccountKind.Expense, Name = "Office Rental", SortOrder = 1 },
                new AccountCategory { Id = 2, Kind = AccountKind.Expense, Name = "Utilities", SortOrder = 2 },
                new AccountCategory { Id = 3, Kind = AccountKind.Expense, Name = "Equipment", SortOrder = 3 },
                new AccountCategory { Id = 4, Kind = AccountKind.Expense, Name = "Maintenance", SortOrder = 4 },
                new AccountCategory { Id = 5, Kind = AccountKind.Expense, Name = "Transportation", SortOrder = 5 },
                new AccountCategory { Id = 6, Kind = AccountKind.Expense, Name = "Employee Expenses", SortOrder = 6 },
                new AccountCategory { Id = 7, Kind = AccountKind.Expense, Name = "Material Purchases", SortOrder = 7 },
                new AccountCategory { Id = 8, Kind = AccountKind.Expense, Name = "Other Expenses", SortOrder = 8 },
                new AccountCategory { Id = 9, Kind = AccountKind.Income, Name = "Other Income", SortOrder = 1 },
                new AccountCategory { Id = 10, Kind = AccountKind.Income, Name = "Interest Received", SortOrder = 2 },
                new AccountCategory { Id = 11, Kind = AccountKind.Income, Name = "Refunds Received", SortOrder = 3 },
                new AccountCategory { Id = 12, Kind = AccountKind.Income, Name = "Grants & Subsidies", SortOrder = 4 },
                new AccountCategory { Id = 13, Kind = AccountKind.Income, Name = "Sale of Assets", SortOrder = 5 });
        });

        modelBuilder.Entity<IncomeTransaction>(e =>
        {
            e.ToTable("IncomeTransactions");
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.CreatedBy).IsRequired().HasMaxLength(50);
            e.Property(x => x.ReversalReason).HasMaxLength(500);
            e.Ignore(x => x.IsReversal);
            e.Ignore(x => x.StatusLabel);
            e.HasIndex(x => x.Date);
            e.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<CompanyFile>().WithMany().HasForeignKey(x => x.FileId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<IncomeTransaction>().WithMany().HasForeignKey(x => x.ReversalOfId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SupplierBill>(e =>
        {
            e.Property(x => x.Reference).IsRequired().HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.CreatedBy).IsRequired().HasMaxLength(50);
            e.Property(x => x.CancelReason).HasMaxLength(500);
            e.HasIndex(x => x.DueDate);
            // A supplier that has bills cannot be removed: the bills are financial records.
            e.HasOne(x => x.Supplier).WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<CompanyFile>().WithMany().HasForeignKey(x => x.FileId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Expense>(e =>
        {
            e.ToTable("Expenses");
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.Reference).HasMaxLength(100);
            e.Property(x => x.CreatedBy).IsRequired().HasMaxLength(50);
            e.Property(x => x.ReversalReason).HasMaxLength(500);
            e.Ignore(x => x.IsReversal);
            e.Ignore(x => x.StatusLabel);
            e.HasIndex(x => x.Date);
            e.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Supplier>().WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<SupplierBill>().WithMany().HasForeignKey(x => x.SupplierBillId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<CompanyFile>().WithMany().HasForeignKey(x => x.FileId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Expense>().WithMany().HasForeignKey(x => x.ReversalOfId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AuditLogEntry>(e =>
        {
            e.ToTable("AuditLogs");
            e.Property(x => x.Username).IsRequired().HasMaxLength(50);
            e.Property(x => x.Action).IsRequired().HasMaxLength(100);
            e.Property(x => x.Details).HasMaxLength(1000);
            e.HasIndex(x => x.TimestampUtc);
        });

        modelBuilder.Entity<Customer>(e =>
        {
            e.Property(x => x.CompanyName).IsRequired().HasMaxLength(200);
            e.Property(x => x.ContactPerson).HasMaxLength(150);
            e.Property(x => x.Email).HasMaxLength(150);
            e.Property(x => x.Phone).HasMaxLength(50);
            e.Property(x => x.Address).HasMaxLength(500);
            e.Property(x => x.TaxId).HasMaxLength(50);
            e.HasIndex(x => x.CompanyName);
        });

        modelBuilder.Entity<CatalogItem>(e =>
        {
            e.Property(x => x.Code).HasMaxLength(50);
            e.Property(x => x.Name).IsRequired().HasMaxLength(200);
            e.Property(x => x.Unit).HasMaxLength(30);
            e.Ignore(x => x.DisplayName);
            e.Ignore(x => x.Margin);
            e.Ignore(x => x.MarginPercent);
            e.HasIndex(x => x.Code);
        });

        modelBuilder.Entity<Quotation>(e =>
        {
            e.Property(x => x.QuotationNumber).IsRequired().HasMaxLength(50);
            e.Property(x => x.ProjectName).HasMaxLength(200);
            e.Property(x => x.ProjectDescription).HasMaxLength(1000);
            e.HasIndex(x => x.QuotationNumber).IsUnique();
            e.Property(x => x.ClientCompanyName).HasMaxLength(200);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.DiscountType).HasConversion<string>().HasMaxLength(20);

            e.HasOne(x => x.Customer)
             .WithMany(c => c.Quotations)
             .HasForeignKey(x => x.CustomerId)
             .OnDelete(DeleteBehavior.SetNull);

            e.HasMany(x => x.Items)
             .WithOne(i => i.Quotation)
             .HasForeignKey(i => i.QuotationId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<QuotationItem>(e =>
        {
            e.Property(x => x.ItemName).IsRequired().HasMaxLength(200);
            e.Property(x => x.Unit).HasMaxLength(30);
            e.Property(x => x.DiscountType).HasConversion<string>().HasMaxLength(20);
        });

        modelBuilder.Entity<CompanySettings>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.CompanyName).IsRequired().HasMaxLength(200);
            e.Property(x => x.CurrencySymbol).HasMaxLength(10);
            e.Property(x => x.QuotationPrefix).HasMaxLength(10);
            e.Property(x => x.TaxLabel).HasMaxLength(20);
            // Defaults here also fill the new columns of a database made by an earlier version.
            e.Property(x => x.InvoicePrefix).HasMaxLength(10).HasDefaultValue("INV");
            e.Property(x => x.DeliveryOrderPrefix).HasMaxLength(10).HasDefaultValue("DO");
            e.Property(x => x.ReceiptPrefix).HasMaxLength(10).HasDefaultValue("OR");
            e.Property(x => x.CreditNotePrefix).HasMaxLength(10).HasDefaultValue("CN");
            e.Property(x => x.DefaultPaymentTermDays).HasDefaultValue(30).HasSentinel(-1);
            e.Property(x => x.DocumentStoragePath).HasMaxLength(500);
        });

        modelBuilder.Entity<BusinessDocument>(e =>
        {
            e.ToTable("Documents");
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Number).HasMaxLength(50);
            e.Property(x => x.ProjectName).HasMaxLength(200);
            e.HasIndex(x => x.Number).IsUnique();
            e.Property(x => x.ClientCompanyName).HasMaxLength(200);

            // Restrict: a quotation or invoice that other documents refer to must stay for the audit trail.
            e.HasOne(x => x.SourceQuotation).WithMany().HasForeignKey(x => x.SourceQuotationId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.ParentDocument).WithMany().HasForeignKey(x => x.ParentDocumentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.Items).WithOne(i => i.Document).HasForeignKey(i => i.DocumentId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.TaxLines).WithOne().HasForeignKey(t => t.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BusinessDocumentItem>(e =>
        {
            e.ToTable("DocumentItems");
            e.Property(x => x.ItemName).IsRequired().HasMaxLength(200);
            e.Property(x => x.Unit).HasMaxLength(30);
            e.Property(x => x.DiscountType).HasConversion<string>().HasMaxLength(20);
        });

        modelBuilder.Entity<DocumentTaxLine>(e => e.ToTable("DocumentTaxLines"));

        modelBuilder.Entity<TermsTemplate>(e =>
        {
            e.Property(x => x.Name).IsRequired().HasMaxLength(100);
            e.HasIndex(x => x.Name).IsUnique();
        });
    }
}
