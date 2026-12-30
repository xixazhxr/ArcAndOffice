namespace ArcAndOffice.Models;

/// <summary>A folder in Company Documents ("Tax Documents", "Contracts & Agreements", ...).</summary>
public class FileCategory
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>The folder name on disk. Made once from letters and digits only, never taken from user input as typed.</summary>
    public string FolderName { get; set; } = string.Empty;

    public int SortOrder { get; set; }

    /// <summary>Only users with <c>ViewProtectedFiles</c> may see or open files in a protected category.</summary>
    public bool IsProtected { get; set; }

    /// <summary>An archived category is hidden from new uploads; its files stay readable.</summary>
    public bool IsArchived { get; set; }

    public FileCategory Clone() => (FileCategory)MemberwiseClone();
}

/// <summary>
/// The record of an uploaded file. The file itself lives on disk under a generated name; this row holds what
/// the person typed (name, description), what we measured (size, SHA-256) and who uploaded it.
/// </summary>
public class CompanyFile
{
    public int Id { get; set; }

    /// <summary>The name people see and search for. Not used as a file name on disk.</summary>
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    public int CategoryId { get; set; }
    public FileCategory? Category { get; set; }

    /// <summary>The name of the file as uploaded, kept for the download's suggested name.</summary>
    public string OriginalFileName { get; set; } = string.Empty;

    /// <summary>The generated name on disk (a GUID plus the extension), inside the category folder.</summary>
    public string StoredFileName { get; set; } = string.Empty;

    /// <summary>Lower-case with the dot, e.g. ".pdf".</summary>
    public string Extension { get; set; } = string.Empty;
    public long SizeBytes { get; set; }

    /// <summary>Lower-case hex SHA-256 of the content, used to spot duplicates and damaged or replaced files.</summary>
    public string Sha256 { get; set; } = string.Empty;

    public int? UploadedByUserId { get; set; }
    public string UploadedByUsername { get; set; } = string.Empty;
    public DateTime UploadedUtc { get; set; }

    public bool IsArchived { get; set; }

    // Optional links. If the other record is deleted the link is simply cleared; the file is kept.
    public int? CustomerId { get; set; }
    public int? SupplierId { get; set; }
    public int? QuotationId { get; set; }
    public int? BusinessDocumentId { get; set; }
}
