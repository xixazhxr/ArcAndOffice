using Microsoft.EntityFrameworkCore;
using QuotationCalculationGenerator.Models;

namespace QuotationCalculationGenerator.Data;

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

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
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
        });

        modelBuilder.Entity<BusinessDocument>(e =>
        {
            e.ToTable("Documents");
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Number).HasMaxLength(50);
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
