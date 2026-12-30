using System.IO;
using System.IO.Compression;

namespace ArcAndOffice.Files;

/// <summary>
/// What may be uploaded. A file is accepted only if its extension is on the list, it is not too big, and its
/// first bytes (or, for Word and Excel, its inner structure) really are that kind of file, so a renamed program
/// does not pass as a PDF.
/// </summary>
public static class FileRules
{
    public const long MaxBytes = 25L * 1024 * 1024;

    private static readonly Dictionary<string, string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "PDF document",
        [".docx"] = "Word document",
        [".xlsx"] = "Excel workbook",
        [".csv"] = "CSV file",
        [".jpg"] = "JPEG image",
        [".jpeg"] = "JPEG image",
        [".png"] = "PNG image"
    };

    public static IReadOnlyCollection<string> AllowedExtensions => Allowed.Keys;

    /// <summary>The same list as a filter string for a file-open dialog.</summary>
    public const string DialogFilter =
        "Documents (*.pdf;*.docx;*.xlsx;*.csv;*.jpg;*.jpeg;*.png)|*.pdf;*.docx;*.xlsx;*.csv;*.jpg;*.jpeg;*.png";

    public static bool IsAllowedExtension(string? extension) =>
        !string.IsNullOrEmpty(extension) && Allowed.ContainsKey(extension);

    public static string TypeLabel(string? extension) =>
        extension is not null && Allowed.TryGetValue(extension, out var label) ? label : "File";

    /// <summary>Returns the extension in the form stored in the database (lower case, with the dot).</summary>
    public static string NormalizeExtension(string fileName) => Path.GetExtension(fileName).ToLowerInvariant();

    /// <summary>A plain-words problem with the file's name or size, or null.</summary>
    public static string? CheckNameAndSize(string fileName, long sizeBytes)
    {
        var extension = NormalizeExtension(fileName);
        if (!IsAllowedExtension(extension))
            return $"'{Path.GetFileName(fileName)}' is not an allowed file type. You can upload: " +
                   string.Join(", ", Allowed.Keys.Where(k => k != ".jpeg").OrderBy(k => k)) + ".";
        if (sizeBytes == 0) return "The file is empty.";
        if (sizeBytes > MaxBytes) return $"The file is {FormatSize(sizeBytes)}; the limit is {FormatSize(MaxBytes)}.";
        return null;
    }

    /// <summary>
    /// A plain-words problem if the content is not what the extension says, or null if it looks right.
    /// Reads from the start of <paramref name="content"/> and leaves its position unspecified.
    /// </summary>
    public static string? CheckContent(Stream content, string extension)
    {
        extension = extension.ToLowerInvariant();
        var head = new byte[1024];
        content.Position = 0;
        var read = content.Read(head, 0, head.Length);
        // (a byte[] and a count, not a Span: a local function cannot capture a Span)

        bool Starts(params byte[] magic) => read >= magic.Length && head.AsSpan(0, magic.Length).SequenceEqual(magic);
        var mismatch = $"The content is not a real {TypeLabel(extension)}; the file may be damaged or have the wrong extension.";

        switch (extension)
        {
            case ".pdf":
                // Some PDFs have a few bytes before the signature; the standard allows up to 1024.
                return head.AsSpan(0, read).IndexOf("%PDF-"u8) >= 0 ? null : mismatch;
            case ".png":
                return Starts(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A) ? null : mismatch;
            case ".jpg":
            case ".jpeg":
                return Starts(0xFF, 0xD8, 0xFF) ? null : mismatch;
            case ".docx":
                return CheckOfficeZip(content, "word/") is { } w ? w : null;
            case ".xlsx":
                return CheckOfficeZip(content, "xl/") is { } x ? x : null;
            case ".csv":
                // Plain text: no zero bytes, and not a program, an archive or a PDF with a CSV name.
                if (head.AsSpan(0, read).IndexOf((byte)0) >= 0 || Starts(0x4D, 0x5A) || Starts(0x50, 0x4B) || Starts(0x25, 0x50, 0x44, 0x46))
                    return "This does not look like a CSV text file.";
                return null;
            default:
                return $"'{extension}' files are not accepted.";
        }

        string? CheckOfficeZip(Stream stream, string folder)
        {
            var notOffice = $"The content is not a real {TypeLabel(extension)}; the file may be damaged or have the wrong extension.";
            if (!Starts(0x50, 0x4B, 0x03, 0x04)) return notOffice;
            try
            {
                stream.Position = 0;
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
                var names = zip.Entries.Select(e => e.FullName).ToList();   // names only: nothing is unpacked
                return names.Contains("[Content_Types].xml") && names.Any(n => n.StartsWith(folder, StringComparison.Ordinal))
                    ? null
                    : notOffice;
            }
            catch (InvalidDataException)
            {
                return notOffice;
            }
        }
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024.0):0.#} MB"
    };
}
