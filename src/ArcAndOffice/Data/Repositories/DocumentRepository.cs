using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ArcAndOffice.Models;
using ArcAndOffice.Security;
using ArcAndOffice.Services;

namespace ArcAndOffice.Data.Repositories;

/// <summary>Raised when an action would break a document rule. The message is written for the user.</summary>
public sealed class DocumentRuleException(string message) : InvalidOperationException(message);

public interface IDocumentRepository
{
    Task<List<DocumentSummary>> GetAllAsync();
    Task<DocumentDetail?> GetDetailAsync(int id);

    /// <summary>Drafts an invoice from an approved quotation and returns its id (or that of the existing draft).</summary>
    Task<int> CreateInvoiceAsync(int quotationId);

    /// <summary>Drafts a delivery order for whatever the invoice still has to deliver.</summary>
    Task<int> CreateDeliveryOrderAsync(int invoiceId);

    /// <summary>Drafts a credit note for whatever has not been credited yet.</summary>
    Task<int> CreateCreditNoteAsync(int invoiceId);

    Task SaveDraftAsync(DocumentDraftEdit edit);

    /// <summary>Numbers the draft and locks it. Returns the number.</summary>
    Task<string> IssueAsync(int id);

    /// <summary>Issues an official receipt for a payment on an invoice and returns its id.</summary>
    Task<int> RecordPaymentAsync(int invoiceId, decimal amount, DateTime date, string? method, string? reference);

    Task VoidAsync(int id, string reason);
    Task DeleteDraftAsync(int id);
}

/// <summary>Stores business documents and enforces their rules, so no screen can get around them.</summary>
public class DocumentRepository(IDbContextFactory<AppDbContext> factory, ICalculationService calc, ICurrentUser user,
    IAuditService? audit = null) : IDocumentRepository
{
    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    #region Reading

    public async Task<List<DocumentSummary>> GetAllAsync()
    {
        user.Require(Permission.ViewDocuments);
        await using var db = await factory.CreateDbContextAsync();
        return await LoadSummariesAsync(db);
    }

    private static async Task<List<DocumentSummary>> LoadSummariesAsync(AppDbContext db)
    {
        var documents = await db.Documents.AsNoTracking()
            .OrderByDescending(d => d.IssueDate).ThenByDescending(d => d.Id)
            .ToListAsync();
        var numbers = documents.ToDictionary(d => d.Id, d => d.Number);
        var quotationNumbers = await db.Documents.AsNoTracking()
            .Where(d => d.SourceQuotationId != null)
            .Select(d => new { d.Id, d.SourceQuotation!.QuotationNumber })
            .ToDictionaryAsync(d => d.Id, d => d.QuotationNumber);
        var children = documents
            .Where(d => d.Status == DocumentStatus.Issued && d.ParentDocumentId != null)
            .ToLookup(d => d.ParentDocumentId!.Value);

        return documents.Select(d => new DocumentSummary(
            d,
            d.ParentDocumentId is { } parent ? numbers.GetValueOrDefault(parent) : quotationNumbers.GetValueOrDefault(d.Id),
            children[d.Id].Where(c => c.Type == DocumentType.Receipt).Sum(c => c.GrandTotal),
            children[d.Id].Where(c => c.Type == DocumentType.CreditNote).Sum(c => c.GrandTotal))).ToList();
    }

    public async Task<DocumentDetail?> GetDetailAsync(int id)
    {
        user.Require(Permission.ViewDocuments);
        await using var db = await factory.CreateDbContextAsync();
        var full = await Load(db.Documents.AsNoTracking()).FirstOrDefaultAsync(d => d.Id == id);
        if (full is null) return null;
        full.Items.Sort((a, b) => a.SortOrder.CompareTo(b.SortOrder));
        full.TaxLines.Sort((a, b) => a.Rate.CompareTo(b.Rate));

        var all = await LoadSummariesAsync(db);
        var related = all.Where(s => full.Type == DocumentType.Invoice
            ? s.Document.ParentDocumentId == id
            : s.Id == full.ParentDocumentId).ToList();

        var remaining = new Dictionary<int, decimal>();
        if (full is { Status: DocumentStatus.Draft, Type: not DocumentType.Invoice })
        {
            var (invoice, previous) = await LoadInvoiceAsync(db, full.ParentDocumentId!.Value, full.Type);
            foreach (var item in full.Items)
                remaining[item.Id] = Remaining(invoice, previous, item.SourceItemId);
        }

        return new DocumentDetail(all.Single(s => s.Id == id) with { Document = full }, remaining, related);
    }

    private static IQueryable<BusinessDocument> Load(IQueryable<BusinessDocument> documents) =>
        documents.Include(d => d.Items).Include(d => d.TaxLines).AsSplitQuery();

    private static async Task<BusinessDocument> GetAsync(AppDbContext db, int id) =>
        await Load(db.Documents).FirstOrDefaultAsync(d => d.Id == id)
        ?? throw new DocumentRuleException("This document no longer exists.");

    /// <summary>The invoice, and the issued documents of one type that were already raised against it.</summary>
    private static async Task<(BusinessDocument Invoice, List<BusinessDocument> Previous)> LoadInvoiceAsync(
        AppDbContext db, int invoiceId, DocumentType childType)
    {
        var invoice = await GetAsync(db, invoiceId);
        if (invoice.Type != DocumentType.Invoice || invoice.Status != DocumentStatus.Issued)
            throw new DocumentRuleException("This can only be done for an issued invoice.");
        var previous = await Load(db.Documents)
            .Where(d => d.ParentDocumentId == invoiceId && d.Type == childType && d.Status == DocumentStatus.Issued)
            .ToListAsync();
        return (invoice, previous);
    }

    private static decimal UsedQuantity(IEnumerable<BusinessDocument> previous, int? sourceItemId) =>
        previous.SelectMany(d => d.Items).Where(i => i.SourceItemId == sourceItemId).Sum(i => i.Quantity);

    private static decimal Remaining(BusinessDocument invoice, IEnumerable<BusinessDocument> previous, int? sourceItemId) =>
        invoice.Items.Single(i => i.Id == sourceItemId).Quantity - UsedQuantity(previous, sourceItemId);

    #endregion

    #region Creating drafts

    public async Task<int> CreateInvoiceAsync(int quotationId)
    {
        user.Require(Permission.ManageDocuments);
        await using var db = await factory.CreateDbContextAsync();
        var q = await db.Quotations.AsNoTracking().Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == quotationId)
                ?? throw new DocumentRuleException("This quotation no longer exists.");
        if (q.Status != QuotationStatus.Approved)
            throw new DocumentRuleException($"{q.QuotationNumber} is {q.Status}. Only an approved quotation can be invoiced.");

        // Revisions replace each other, so the whole family may only be billed once.
        var rootId = q.ParentQuotationId ?? q.Id;
        var existing = await db.Documents.AsNoTracking()
            .Where(d => d.Type == DocumentType.Invoice && d.Status != DocumentStatus.Voided && d.SourceQuotationId != null &&
                        (d.SourceQuotationId == rootId || d.SourceQuotation!.ParentQuotationId == rootId))
            .Select(d => new { d.Id, d.Number, d.SourceQuotationId, d.SourceQuotation!.QuotationNumber })
            .FirstOrDefaultAsync();
        if (existing is { Number: null } && existing.SourceQuotationId == quotationId) return existing.Id;
        if (existing is not null)
            throw new DocumentRuleException(
                $"{existing.QuotationNumber} is already on {(existing.Number is null ? "a draft invoice" : $"invoice {existing.Number}")}. " +
                "Delete that draft or void that invoice first.");

        var settings = await db.CompanySettings.AsNoTracking().FirstAsync();
        var totals = calc.CalculateTotals(q);
        var invoice = new BusinessDocument
        {
            Type = DocumentType.Invoice,
            SourceQuotationId = q.Id,
            ProjectName = q.ProjectName,
            IssueDate = DateTime.Today,
            DueDate = DateTime.Today.AddDays(settings.DefaultPaymentTermDays),
            CustomerId = q.CustomerId,
            ClientCompanyName = q.ClientCompanyName,
            ClientContactPerson = q.ClientContactPerson,
            ClientEmail = q.ClientEmail,
            ClientPhone = q.ClientPhone,
            ClientAddress = q.ClientAddress,
            ClientTaxId = q.ClientTaxId,
            Items = q.Items.OrderBy(i => i.SortOrder).Select((i, index) => new BusinessDocumentItem
            {
                SortOrder = index,
                ItemName = i.ItemName,
                Description = i.Description,
                Quantity = i.Quantity,
                Unit = i.Unit,
                UnitPrice = i.UnitPrice,
                DiscountType = i.DiscountType,
                DiscountValue = i.DiscountValue,
                TaxRate = i.TaxRate,
                LineTotal = i.LineTotal
            }).ToList(),
            TaxLines = ToTaxLines(totals.TaxBreakdown),
            Subtotal = totals.Subtotal,
            DiscountAmount = totals.DiscountAmount,
            ShippingFee = totals.ShippingFee,
            OtherFees = totals.OtherFees,
            ChargesTaxRate = q.ChargesTaxRate,
            TaxAmount = totals.TaxAmount,
            GrandTotal = totals.GrandTotal,
            TermsAndConditions = q.TermsAndConditions,
            Notes = q.Notes
        };
        db.Documents.Add(invoice);
        await db.SaveChangesAsync();
        await audit.TryLogAsync("Invoice drafted", $"From quotation {q.QuotationNumber} for {invoice.ClientCompanyName}, total {Money(invoice.GrandTotal)}");
        return invoice.Id;
    }

    private static string Money(decimal value) => value.ToString("N2", CultureInfo.InvariantCulture);

    public Task<int> CreateDeliveryOrderAsync(int invoiceId) => CreateFromInvoiceAsync(invoiceId, DocumentType.DeliveryOrder);

    public Task<int> CreateCreditNoteAsync(int invoiceId) => CreateFromInvoiceAsync(invoiceId, DocumentType.CreditNote);

    private async Task<int> CreateFromInvoiceAsync(int invoiceId, DocumentType type)
    {
        user.Require(Permission.ManageDocuments);
        await using var db = await factory.CreateDbContextAsync();
        var (invoice, previous) = await LoadInvoiceAsync(db, invoiceId, type);

        var openDraft = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d =>
            d.ParentDocumentId == invoiceId && d.Type == type && d.Status == DocumentStatus.Draft);
        if (openDraft is not null) return openDraft.Id;

        var draft = NewChild(invoice, type);
        draft.Items = invoice.Items.OrderBy(i => i.SortOrder)
            .Select(i => (Item: i, Quantity: Remaining(invoice, previous, i.Id)))
            .Where(x => x.Quantity > 0)
            .Select(x => new BusinessDocumentItem
            {
                SourceItemId = x.Item.Id,
                SortOrder = x.Item.SortOrder,
                ItemName = x.Item.ItemName,
                Description = x.Item.Description,
                Quantity = x.Quantity,
                Unit = x.Item.Unit,
                UnitPrice = x.Item.UnitPrice,
                DiscountType = x.Item.DiscountType,
                DiscountValue = x.Item.DiscountValue,
                TaxRate = x.Item.TaxRate
            }).ToList();

        if (type == DocumentType.CreditNote)
        {
            draft.ShippingFee = invoice.ShippingFee - previous.Sum(c => c.ShippingFee);
            draft.OtherFees = invoice.OtherFees - previous.Sum(c => c.OtherFees);
            draft.ChargesTaxRate = invoice.ChargesTaxRate;
            CalculateCredit(invoice, previous, draft);
            if (draft.GrandTotal <= 0) throw new DocumentRuleException($"{invoice.Number} has already been credited in full.");
        }
        else if (draft.Items.Count == 0)
        {
            throw new DocumentRuleException($"Everything on {invoice.Number} has already been delivered.");
        }

        db.Documents.Add(draft);
        await db.SaveChangesAsync();
        await audit.TryLogAsync($"{type.Label()} drafted", $"From invoice {invoice.Number}");
        return draft.Id;
    }

    private static BusinessDocument NewChild(BusinessDocument invoice, DocumentType type) => new()
    {
        Type = type,
        ParentDocumentId = invoice.Id,
        ProjectName = invoice.ProjectName,
        IssueDate = DateTime.Today,
        CustomerId = invoice.CustomerId,
        ClientCompanyName = invoice.ClientCompanyName,
        ClientContactPerson = invoice.ClientContactPerson,
        ClientEmail = invoice.ClientEmail,
        ClientPhone = invoice.ClientPhone,
        ClientAddress = invoice.ClientAddress,
        ClientTaxId = invoice.ClientTaxId
    };

    private static List<DocumentTaxLine> ToTaxLines(IEnumerable<TaxLine> lines) => lines
        .Select(t => new DocumentTaxLine { Rate = t.Rate, TaxableAmount = t.TaxableAmount, TaxAmount = t.TaxAmount })
        .ToList();

    /// <summary>
    /// Works out a credit note as "everything credited so far including this one" minus "everything credited before".
    /// Rounding therefore never builds up: once all lines and charges are credited, the credits equal the invoice to the sen.
    /// </summary>
    private void CalculateCredit(BusinessDocument invoice, List<BusinessDocument> previous, BusinessDocument credit)
    {
        var cumulative = new List<TaxedAmount>();
        foreach (var source in invoice.Items)
        {
            var before = previous.SelectMany(c => c.Items).Where(i => i.SourceItemId == source.Id).ToList();
            var amountBefore = before.Sum(i => i.LineTotal);
            var amountAfter = amountBefore;

            if (credit.Items.FirstOrDefault(i => i.SourceItemId == source.Id) is { } line)
            {
                var quantityAfter = before.Sum(i => i.Quantity) + line.Quantity;
                if (line.Quantity > 0)
                    amountAfter = quantityAfter == source.Quantity
                        ? source.LineTotal
                        : Round(source.LineTotal * quantityAfter / source.Quantity);
                line.LineTotal = amountAfter - amountBefore;
                if (source.DiscountType == DiscountType.Fixed)
                    line.DiscountValue = Math.Max(0m, Round(line.Quantity * line.UnitPrice) - line.LineTotal);
            }
            cumulative.Add(new TaxedAmount(amountAfter, source.TaxRate));
        }

        var subtotal = cumulative.Sum(c => c.Amount);
        var discount = subtotal == invoice.Subtotal ? invoice.DiscountAmount
            : invoice.Subtotal == 0 ? 0m : Round(invoice.DiscountAmount * subtotal / invoice.Subtotal);
        var totals = calc.CalculateTotals(cumulative, DiscountType.Fixed, discount,
            previous.Sum(c => c.ShippingFee) + credit.ShippingFee,
            previous.Sum(c => c.OtherFees) + credit.OtherFees, invoice.ChargesTaxRate);

        credit.Subtotal = totals.Subtotal - previous.Sum(c => c.Subtotal);
        credit.DiscountAmount = totals.DiscountAmount - previous.Sum(c => c.DiscountAmount);
        credit.TaxAmount = totals.TaxAmount - previous.Sum(c => c.TaxAmount);
        credit.GrandTotal = totals.GrandTotal - previous.Sum(c => c.GrandTotal);

        var taxBefore = previous.SelectMany(c => c.TaxLines).ToLookup(t => t.Rate);
        credit.TaxLines.Clear();
        credit.TaxLines.AddRange(ToTaxLines(totals.TaxBreakdown
            .Select(t => new TaxLine(t.Rate,
                t.TaxableAmount - taxBefore[t.Rate].Sum(b => b.TaxableAmount),
                t.TaxAmount - taxBefore[t.Rate].Sum(b => b.TaxAmount)))
            .Where(t => t.TaxableAmount != 0 || t.TaxAmount != 0)));
    }

    #endregion

    #region Changing

    public async Task SaveDraftAsync(DocumentDraftEdit edit)
    {
        user.Require(Permission.ManageDocuments);
        await using var db = await factory.CreateDbContextAsync();
        var draft = await GetDraftAsync(db, edit.Id);

        draft.IssueDate = edit.IssueDate.Date;
        draft.Reference = Clean(edit.Reference);
        draft.Notes = Clean(edit.Notes);
        draft.UpdatedAt = DateTime.Now;

        if (draft.Type == DocumentType.Invoice)
        {
            if (edit.DueDate is not { } due || due.Date < draft.IssueDate)
                throw new DocumentRuleException("The due date cannot be before the invoice date.");
            draft.DueDate = due.Date;
        }
        else
        {
            foreach (var item in draft.Items)
                if (edit.Quantities.TryGetValue(item.Id, out var quantity)) item.Quantity = quantity;
            if (draft.Type == DocumentType.CreditNote)
            {
                draft.ShippingFee = Round(edit.ShippingFee);
                draft.OtherFees = Round(edit.OtherFees);
            }
            await CheckAgainstInvoiceAsync(db, draft);
        }
        await db.SaveChangesAsync();
    }

    /// <summary>Checks quantities and charges against what the invoice has left, and recalculates a credit note.</summary>
    private async Task CheckAgainstInvoiceAsync(AppDbContext db, BusinessDocument draft)
    {
        var (invoice, previous) = await LoadInvoiceAsync(db, draft.ParentDocumentId!.Value, draft.Type);
        foreach (var item in draft.Items)
        {
            var remaining = Remaining(invoice, previous, item.SourceItemId);
            if (item.Quantity < 0 || item.Quantity > remaining)
                throw new DocumentRuleException(
                    $"{item.ItemName}: the quantity must be between 0 and {remaining.ToString("0.##", CultureInfo.CurrentCulture)}.");
        }

        if (draft.Type != DocumentType.CreditNote) return;
        CheckCharge("Shipping", draft.ShippingFee, invoice.ShippingFee - previous.Sum(c => c.ShippingFee));
        CheckCharge("Other fees", draft.OtherFees, invoice.OtherFees - previous.Sum(c => c.OtherFees));
        CalculateCredit(invoice, previous, draft);

        static void CheckCharge(string name, decimal value, decimal remaining)
        {
            if (value < 0 || value > remaining)
                throw new DocumentRuleException(
                    $"{name}: the credit must be between 0 and {remaining.ToString("N2", CultureInfo.CurrentCulture)}.");
        }
    }

    public async Task<string> IssueAsync(int id)
    {
        user.Require(Permission.ManageDocuments);
        await using var db = await factory.CreateDbContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var draft = await GetDraftAsync(db, id);

        if (draft.Type != DocumentType.Invoice)
        {
            await CheckAgainstInvoiceAsync(db, draft);
            var unused = draft.Items.Where(i => i.Quantity == 0).ToList();
            draft.Items.RemoveAll(unused.Contains);
            db.RemoveRange(unused);
            if (draft.Type == DocumentType.DeliveryOrder && draft.Items.Count == 0)
                throw new DocumentRuleException("Enter a quantity for at least one item.");
            if (draft.Type == DocumentType.CreditNote && draft.GrandTotal <= 0)
                throw new DocumentRuleException("The credit note total must be more than zero.");
        }

        await MarkIssuedAsync(db, draft);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        await audit.TryLogAsync($"{draft.Type.Label()} issued",
            $"{draft.Number} for {draft.ClientCompanyName}{(draft.Type == DocumentType.DeliveryOrder ? "" : ", " + Money(draft.GrandTotal))}");
        return draft.Number!;
    }

    public async Task<int> RecordPaymentAsync(int invoiceId, decimal amount, DateTime date, string? method, string? reference)
    {
        user.Require(Permission.RecordPayments);
        await using var db = await factory.CreateDbContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var (invoice, receipts) = await LoadInvoiceAsync(db, invoiceId, DocumentType.Receipt);
        var (_, credits) = await LoadInvoiceAsync(db, invoiceId, DocumentType.CreditNote);
        var balance = invoice.GrandTotal - receipts.Sum(r => r.GrandTotal) - credits.Sum(c => c.GrandTotal);

        amount = Round(amount);
        if (amount <= 0) throw new DocumentRuleException("The amount received must be more than zero.");
        if (amount > balance)
            throw new DocumentRuleException(
                $"The amount is more than the {balance.ToString("N2", CultureInfo.CurrentCulture)} still owed on {invoice.Number}.");

        var receipt = NewChild(invoice, DocumentType.Receipt);
        receipt.IssueDate = date.Date;
        receipt.GrandTotal = amount;
        receipt.PaymentMethod = Clean(method);
        receipt.Reference = Clean(reference);
        await MarkIssuedAsync(db, receipt);
        db.Documents.Add(receipt);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        await audit.TryLogAsync("Payment recorded",
            $"{Money(amount)} on {invoice.Number} from {invoice.ClientCompanyName}, receipt {receipt.Number}" +
            (receipt.PaymentMethod is null ? "" : $", {receipt.PaymentMethod}"));
        return receipt.Id;
    }

    public async Task VoidAsync(int id, string reason)
    {
        user.Require(Permission.ManageDocuments);
        if (string.IsNullOrWhiteSpace(reason)) throw new DocumentRuleException("Enter a reason for voiding this document.");

        await using var db = await factory.CreateDbContextAsync();
        var document = await GetAsync(db, id);
        if (document.Status != DocumentStatus.Issued) throw new DocumentRuleException("Only an issued document can be voided.");

        var open = await db.Documents
            .Where(d => d.ParentDocumentId == id && d.Status != DocumentStatus.Voided)
            .Select(d => new { d.Number, d.Type })
            .ToListAsync();
        if (open.Count > 0)
            throw new DocumentRuleException(
                $"Void or delete these first: {string.Join(", ", open.Select(d => d.Number ?? $"draft {d.Type.Label().ToLowerInvariant()}"))}.");

        document.Status = DocumentStatus.Voided;
        document.VoidReason = reason.Trim();
        document.VoidedAt = document.UpdatedAt = DateTime.Now;
        await db.SaveChangesAsync();
        await audit.TryLogAsync($"{document.Type.Label()} voided", $"{document.Number} for {document.ClientCompanyName}: {document.VoidReason}");
    }

    public async Task DeleteDraftAsync(int id)
    {
        user.Require(Permission.ManageDocuments);
        await using var db = await factory.CreateDbContextAsync();
        var draft = await GetDraftAsync(db, id);
        db.Documents.Remove(draft);
        await db.SaveChangesAsync();
        await audit.TryLogAsync($"Draft {draft.Type.Label().ToLowerInvariant()} deleted", $"For {draft.ClientCompanyName}");
    }

    private static async Task<BusinessDocument> GetDraftAsync(AppDbContext db, int id)
    {
        var document = await GetAsync(db, id);
        return document.Status == DocumentStatus.Draft
            ? document
            : throw new DocumentRuleException($"{document.Number} has been issued and can no longer be changed or deleted. Void it instead.");
    }

    /// <summary>Gives the document the next number for its prefix and year, e.g. INV-2026-0001. Voided numbers are not reused.</summary>
    private static async Task MarkIssuedAsync(AppDbContext db, BusinessDocument document)
    {
        var settings = await db.CompanySettings.AsNoTracking().FirstAsync();
        var stem = $"{settings.GetPrefix(document.Type)}-{document.IssueDate.Year}-";
        var numbers = await db.Documents.AsNoTracking()
            .Where(d => d.Number != null && d.Number.StartsWith(stem))
            .Select(d => d.Number!)
            .ToListAsync();
        var last = numbers.Select(n => int.TryParse(n.AsSpan(stem.Length), out var sequence) ? sequence : 0).DefaultIfEmpty().Max();

        document.Number = $"{stem}{last + 1:D4}";
        document.Status = DocumentStatus.Issued;
        document.IssuedAt = document.UpdatedAt = DateTime.Now;
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    #endregion
}
