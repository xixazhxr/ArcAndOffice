using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ArcAndOffice.Models;
using ArcAndOffice.Security;

namespace ArcAndOffice.Data.Repositories;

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

    /// <summary>Ids of quotations that have an invoice (draft or issued, not voided) made from them.</summary>
    Task<HashSet<int>> GetInvoicedQuotationIdsAsync();
}

public partial class QuotationRepository : IQuotationRepository
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly ICurrentUser _user;
    private readonly IAuditService? _audit;

    public QuotationRepository(IDbContextFactory<AppDbContext> factory, ICurrentUser user, IAuditService? audit = null)
    {
        _factory = factory;
        _user = user;
        _audit = audit;
    }

    /// <summary>Approving or rejecting is a manager's decision, so it needs more than the right to edit.</summary>
    private void RequireForStatus(QuotationStatus status, QuotationStatus? current)
    {
        if (status != current && status is QuotationStatus.Approved or QuotationStatus.Rejected)
            _user.Require(Permission.ApproveQuotations);
    }

    public async Task<List<Quotation>> GetAllAsync()
    {
        _user.Require(Permission.ViewQuotations);
        await using var db = await _factory.CreateDbContextAsync();
        return await db.Quotations.AsNoTracking()
            .OrderByDescending(q => q.IssueDate)
            .ThenByDescending(q => q.Id)
            .ToListAsync();
    }

    public async Task<Quotation?> GetByIdAsync(int id)
    {
        _user.Require(Permission.ViewQuotations);
        await using var db = await _factory.CreateDbContextAsync();
        var q = await db.Quotations.AsNoTracking()
            .Include(x => x.Items)
            .FirstOrDefaultAsync(x => x.Id == id);
        q?.Items.Sort((a, b) => a.SortOrder.CompareTo(b.SortOrder));
        return q;
    }

    public async Task<Quotation> SaveAsync(Quotation quotation)
    {
        _user.Require(Permission.EditQuotations);
        await using var db = await _factory.CreateDbContextAsync();
        quotation.UpdatedAt = DateTime.Now;
        quotation.Customer = null;

        if (quotation.Id == 0)
        {
            RequireForStatus(quotation.Status, current: null);
            quotation.CreatedAt = DateTime.Now;
            foreach (var item in quotation.Items) { item.Id = 0; item.QuotationId = 0; item.Quotation = null; }
            db.Quotations.Add(quotation);
            await db.SaveChangesAsync();
            await _audit.TryLogAsync("Quotation created", Describe(quotation));
            return quotation;
        }

        var existing = await db.Quotations.Include(q => q.Items).FirstOrDefaultAsync(q => q.Id == quotation.Id)
                       ?? throw new InvalidOperationException($"Quotation {quotation.Id} no longer exists.");

        RequireForStatus(quotation.Status, existing.Status);

        if (existing.Status.IsIssued())
        {
            // An issued quotation is a document the customer already holds: only its status may move on
            // (e.g. Sent → Approved). Content changes must go through a new revision.
            if (quotation.Status == QuotationStatus.Draft)
                throw new InvalidOperationException(
                    $"{existing.QuotationNumber} has been issued ({existing.Status}) and cannot go back to Draft. Create a new revision instead.");

            var before = existing.Status;
            existing.Status = quotation.Status;
            existing.UpdatedAt = quotation.UpdatedAt;
            await db.SaveChangesAsync();
            if (before != existing.Status)
                await _audit.TryLogAsync("Quotation status changed", $"{existing.QuotationNumber}: {before} to {existing.Status}");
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
        await _audit.TryLogAsync("Quotation saved", Describe(existing));
        return existing;
    }

    /// <summary>Changes only the status. An issued quotation can never go back to Draft (same rule as <see cref="SaveAsync"/>).</summary>
    public async Task UpdateStatusAsync(int id, QuotationStatus status)
    {
        _user.Require(Permission.EditQuotations);
        await using var db = await _factory.CreateDbContextAsync();
        var q = await db.Quotations.FirstOrDefaultAsync(x => x.Id == id)
                ?? throw new InvalidOperationException($"Quotation {id} no longer exists.");
        if (q.Status == status) return;
        RequireForStatus(status, q.Status);
        if (q.Status.IsIssued() && status == QuotationStatus.Draft)
            throw new InvalidOperationException(
                $"{q.QuotationNumber} has been issued ({q.Status}) and cannot go back to Draft. Create a new revision instead.");

        var previous = q.Status;
        q.Status = status;
        q.UpdatedAt = DateTime.Now;
        await db.SaveChangesAsync();
        await _audit.TryLogAsync("Quotation status changed", $"{q.QuotationNumber}: {previous} to {status}");
    }

    public async Task DeleteAsync(int id)
    {
        _user.Require(Permission.DeleteQuotations);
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
        await _audit.TryLogAsync("Quotation deleted", $"{q.QuotationNumber} for {q.ClientCompanyName}, {q.GrandTotal.ToString("N2", System.Globalization.CultureInfo.InvariantCulture)}");
    }

    private static string Describe(Quotation q) =>
        $"{q.QuotationNumber} for {q.ClientCompanyName}, {q.Status}, {q.GrandTotal.ToString("N2", System.Globalization.CultureInfo.InvariantCulture)}";

    public async Task<bool> NumberExistsAsync(string number, int excludeId)
    {
        _user.Require(Permission.EditQuotations);
        await using var db = await _factory.CreateDbContextAsync();
        return await db.Quotations.AnyAsync(q => q.QuotationNumber == number && q.Id != excludeId);
    }

    /// <summary>Returns the next number in the form PREFIX-YYYY-XXXX.</summary>
    public async Task<string> GenerateNextNumberAsync(string prefix, DateTime date)
    {
        _user.Require(Permission.EditQuotations);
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
        _user.Require(Permission.EditQuotations);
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

    public async Task<HashSet<int>> GetInvoicedQuotationIdsAsync()
    {
        _user.Require(Permission.ViewQuotations);
        await using var db = await _factory.CreateDbContextAsync();
        var ids = await db.Documents.AsNoTracking()
            .Where(d => d.Type == DocumentType.Invoice && d.Status != DocumentStatus.Voided && d.SourceQuotationId != null)
            .Select(d => d.SourceQuotationId!.Value)
            .ToListAsync();
        return ids.ToHashSet();
    }

    /// <summary>Flags sent quotations whose validity period has lapsed as Expired.</summary>
    public async Task<int> MarkExpiredAsync()
    {
        _user.Require(Permission.ViewQuotations);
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
