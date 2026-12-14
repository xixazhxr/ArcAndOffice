namespace QuotationCalculationGenerator.Models;

public class Customer
{
    public int Id { get; set; }
    public string CompanyName { get; set; } = string.Empty;
    public string? ContactPerson { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public string? TaxId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public ICollection<Quotation> Quotations { get; set; } = new List<Quotation>();

    public Customer Clone() => (Customer)MemberwiseClone();
}
