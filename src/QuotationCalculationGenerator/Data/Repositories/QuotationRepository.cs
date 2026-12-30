using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using QuotationCalculationGenerator.Models;

namespace QuotationCalculationGenerator.Data.Repositories;

public interface IQuotationRepository
{
    Task<List<Quotation>> GetAllAsync();
    Task<Quotation?> GetByIdAsync(int id);
    Task<Quotation> SaveAsync(Quotation quotation);
    Task DeleteAsync(int id);
    Task<bool> NumberExistsAsync(string number, int excludeId);
    Task<string> GenerateNextNumberAsync(string prefix, DateTime date);
    Task<(string Number, int Revision, int RootId)> GenerateRevisionNumberAsync(int quotationId);
    Task<int> MarkExpiredAsync();
    Task UpdateStatusAsync(int id, QuotationStatus status);
}

public partial class QuotationRepository : IQuotationRepository
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    public QuotationRepository(IDbContextFactory<AppDbContext> factory) => _factory = factory;

    public async Task<List<Quotation>> GetAllAsync()
    {
        await using var db = await _factory.CreateDbContextAsync();
        return await db.Quotations.AsNoTracking()
            .OrderByDescending(q => q.IssueDate)
            .ThenByDescending(q => q.Id)
            .ToListAsync();
    }

    public async Task<Quotation?> GetByIdAsync(int id)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var q = await db.Quotations.AsNoTracking()
            .Include(x => x.Items)
            .FirstOrDefaultAsync(x => x.Id == id);
        q?.Items.Sort((a, b) => a.SortOrder.CompareTo(b.SortOrder));
        return q;
    }

    public async Task<Quotation> SaveAsync(Quotation quotation)
    {
        await using var db = await _factory.CreateDbContextAsync();
        quotation.UpdatedAt = DateTime.Now;
        quotation.Customer = null;

        if (quotation.Id == 0)
        {
            quotation.CreatedAt = DateTime.Now;
            foreach (var item in quotation.Items) { item.Id = 0; item.QuotationId = 0; item.Quotation = null; }
            db.Quotations.Add(quotation);
            await db.SaveChangesAsync();
            return quotation;
        }

        var existing = await db.Quotations.Include(q => q.Items).FirstOrDefaultAsync(q => q.Id == quotation.Id)
                       ?? throw new InvalidOperationException($"Quotation {quotation.Id} no longer exists.");

        if (existing.Status.IsIssued())
        {
            // An issued quotation is a document the customer already holds: only its status may move on
            // (e.g. Sent → Approved). Content changes must go through a new revision.
            if (quotation.Status == QuotationStatus.Draft)
                throw new InvalidOperationException(
                    $"{existing.QuotationNumber} has been issued ({existing.Status}) and cannot go back to Draft. Create a new revision instead.");

            existing.Status = quotation.Status;
            existing.UpdatedAt = quotation.UpdatedAt;
            await db.SaveChangesAsync();
            return existing;
        }

        var createdAt = existing.CreatedAt;
        db.Entry(existing).CurrentValues.SetValues(quotation);
        existing.CreatedAt = createdAt;

        // Replace line items wholesale: simple and safe for a document editor.
        db.QuotationItems.RemoveRange(existing.Items);
        existing.Items = quotation.Items.Select(i => new QuotationItem
        {
            SortOrder = i.SortOrder,
            CatalogItemId = i.CatalogItemId,
            ItemName = i.ItemName,
            Description = i.Description,
            Quantity = i.Quantity,
            Unit = i.Unit,
            UnitPrice = i.UnitPrice,
            DiscountType = i.DiscountType,
            DiscountValue = i.DiscountValue,
            TaxRate = i.TaxRate,
            LineTotal = i.LineTotal
        }).ToList();

        await db.SaveChangesAsync();
        return existing;
    }

    /// <summary>Changes only the status. An issued quotation can never go back to Draft (same rule as <see cref="SaveAsync"/>).</summary>
    public async Task UpdateStatusAsync(int id, QuotationStatus status)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var q = await db.Quotations.FirstOrDefaultAsync(x => x.Id == id)
                ?? throw new InvalidOperationException($"Quotation {id} no longer exists.");
        if (q.Status == status) return;
        if (q.Status.IsIssued() && status == QuotationStatus.Draft)
            throw new InvalidOperationException(
                $"{q.QuotationNumber} has been issued ({q.Status}) and cannot go back to Draft. Create a new revision instead.");

        q.Status = status;
        q.UpdatedAt = DateTime.Now;
        await db.SaveChangesAsync();
    }

    public async Task DeleteAsync(int id)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var q = await db.Quotations.Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == id);
        if (q is null) return;
        if (await db.Documents.AnyAsync(d => d.SourceQuotationId == id))
            throw new InvalidOperationException(
                $"{q.QuotationNumber} has an invoice made from it, so it is kept for your records and cannot be deleted.");
        // Detach revisions from the deleted parent.
        await db.Quotations.Where(x => x.ParentQuotationId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ParentQuotationId, (int?)null));
        db.Quotations.Remove(q);
        await db.SaveChangesAsync();
    }

    public async Task<bool> NumberExistsAsync(string number, int excludeId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        return await db.Quotations.AnyAsync(q => q.QuotationNumber == number && q.Id != excludeId);
    }

    /// <summary>Returns the next number in the form PREFIX-YYYY-XXXX.</summary>
    public async Task<string> GenerateNextNumberAsync(string prefix, DateTime date)
    {
        prefix = string.IsNullOrWhiteSpace(prefix) ? "QT" : prefix.Trim();
        var stem = $"{prefix}-{date.Year}-";

        await using var db = await _factory.CreateDbContextAsync();
        var numbers = await db.Quotations.AsNoTracking()
            .Where(q => q.QuotationNumber.StartsWith(stem))
            .Select(q => q.QuotationNumber)
            .ToListAsync();

        var max = 0;
        foreach (var n in numbers)
        {
            var m = SequenceRegex().Match(n[stem.Length..]);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var seq) && seq > max) max = seq;
        }

        return $"{stem}{max + 1:D4}";
    }

    /// <summary>Returns the next revision number for the revision family of the given quotation, e.g. QT-2026-0004-R2.</summary>
    public async Task<(string Number, int Revision, int RootId)> GenerateRevisionNumberAsync(int quotationId)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var source = await db.Quotations.AsNoTracking().FirstAsync(q => q.Id == quotationId);
        var rootId = source.ParentQuotationId ?? source.Id;
        var root = await db.Quotations.AsNoTracking().FirstOrDefaultAsync(q => q.Id == rootId) ?? source;

        var maxRevision = await db.Quotations
            .Where(q => q.Id == rootId || q.ParentQuotationId == rootId)
            .MaxAsync(q => q.RevisionNumber);

        var baseNumber = RevisionSuffixRegex().Replace(root.QuotationNumber, string.Empty);
        var next = maxRevision + 1;
        return ($"{baseNumber}-R{next}", next, rootId);
    }

    /// <summary>Flags sent quotations whose validity period has lapsed as Expired.</summary>
    public async Task<int> MarkExpiredAsync()
    {
        await using var db = await _factory.CreateDbContextAsync();
        var today = DateTime.Today;
        return await db.Quotations
            .Where(q => q.Status == QuotationStatus.Sent && q.ExpiryDate < today)
            .ExecuteUpdateAsync(s => s.SetProperty(q => q.Status, QuotationStatus.Expired));
    }

    [GeneratedRegex(@"^(\d+)")]
    private static partial Regex SequenceRegex();

    [GeneratedRegex(@"-R\d+$")]
    private static partial Regex RevisionSuffixRegex();
}
