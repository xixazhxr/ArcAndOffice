namespace QuotationCalculationGenerator.Models;

public enum QuotationStatus
{
    Draft = 0,
    Sent = 1,
    Approved = 2,
    Rejected = 3,
    Expired = 4
}

public enum DiscountType
{
    Percentage = 0,
    Fixed = 1
}
