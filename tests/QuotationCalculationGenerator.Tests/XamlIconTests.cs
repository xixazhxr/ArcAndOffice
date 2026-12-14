using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Wpf.Ui.Controls;

namespace QuotationCalculationGenerator.Tests;

/// <summary>
/// Icon names in XAML are only parsed when a page opens, so a typo crashes that page at runtime.
/// This checks every icon name used in the views against WPF-UI's icon list.
/// </summary>
public class XamlIconTests
{
    private static string ViewsDirectory([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "src", "QuotationCalculationGenerator", "Views"));

    [Fact]
    public void AllSymbolIconsExist()
    {
        var pattern = new Regex(@"SymbolIcon\s+(\w+)\}|Symbol=""(\w+)""");
        var used = Directory.GetFiles(ViewsDirectory(), "*.xaml")
            .SelectMany(f => pattern.Matches(File.ReadAllText(f))
                .Select(m => (File: Path.GetFileName(f), Name: m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)))
            .ToList();

        Assert.NotEmpty(used);
        var unknown = used.Where(u => !Enum.IsDefined(typeof(SymbolRegular), u.Name)).ToList();
        Assert.True(unknown.Count == 0, "Unknown icons: " + string.Join(", ", unknown.Select(u => $"{u.Name} ({u.File})")));
    }
}
