namespace ArcAndOffice.Models;

/// <summary>A company we buy from. Mirrors <see cref="Customer"/>; used for expenses and to file documents against.</summary>
public class Supplier
{
    public int Id { get; set; }
    public string CompanyName { get; set; } = string.Empty;
    public string? RegistrationNumber { get; set; }
    public string? ContactPerson { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public string? TaxId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public Supplier Clone() => (Supplier)MemberwiseClone();
}
