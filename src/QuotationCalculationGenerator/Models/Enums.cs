namespace QuotationCalculationGenerator.Models;

public enum QuotationStatus
{
    Draft = 0,
    Sent = 1,
    Approved = 2,
    Rejected = 3,
    Expired = 4
}

public static class QuotationStatusExtensions
{
    /// <summary>True once the quotation has left Draft: its content is then locked and changes need a new revision.</summary>
    public static bool IsIssued(this QuotationStatus status) => status != QuotationStatus.Draft;
}

public enum DiscountType
{
    Percentage = 0,
    Fixed = 1
}
