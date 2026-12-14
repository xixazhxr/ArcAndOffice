# Quotation Calculation Generator

A Windows desktop app (WPF, .NET 10) for creating, calculating, and managing business quotations. Amounts are in Malaysian Ringgit (**RM**). Quotations can be exported to **PDF, Excel (.xlsx) and CSV**.

**Stack:** WPF · strict MVVM with CommunityToolkit.Mvvm · WPF-UI (Fluent design) · EF Core + SQLite · Microsoft.Extensions.DependencyInjection · QuestPDF (Community license) · ClosedXML (MIT) · xUnit

## Requirements

- Windows 10/11
- .NET 10 SDK (`dotnet --list-sdks` should list a `10.0.x` SDK)

## Build & run

```powershell
cd D:\SOURCE_CODE_PERSONAL\QuotationCalculationGenerator
dotnet restore
dotnet build
dotnet run --project src\QuotationCalculationGenerator
dotnet test
```

`dotnet test` runs the calculation, data and PDF tests.

On first launch the app applies the EF Core migrations and seeds sample data: a company profile, 4 customers, 7 catalog items, 3 terms templates and 5 quotations.

- **Database:** `%LOCALAPPDATA%\QuotationCalculationGenerator\quotations.db`. Delete this file to start fresh.
- **PDF previews:** written to `%TEMP%\QuotationCalculationGenerator\Preview`.

## Features

| Area | What it does |
|---|---|
| **Dashboard** | Shows Total Quotations, Pending/Sent Value, Approved Value and Conversion Rate (approved ÷ non-draft). The recent-quotations grid has search and a status filter. Open a quotation by double-clicking it or pressing Enter. Each row can also be exported to PDF or deleted. Sent quotations past their expiry date are automatically marked **Expired**. |
| **Quotation editor** | Numbers are auto-generated (`PREFIX-YYYY-XXXX`). Validity days set the expiry date. Includes status, a client picker with inline editing and "Save to customers", and a line-item grid where you can add, quick-pick from the catalog, duplicate, reorder and remove rows. Each item can have a % or fixed discount. A live summary shows discount, tax, shipping, other fees and the grand total. Terms templates can be applied or saved from here. |
| **Actions** | Save Draft, Save (`Ctrl+S`), Clone (new number), New Revision (`-R1`, `-R2`…, linked to the original), Preview PDF (`Ctrl+P`), and **Export**. Export asks where to save, and you pick PDF, Excel or CSV from the "Save as type" list. You're warned about unsaved changes before navigating away. |
| **Exports** | *Single quotation* (editor **Export**, or the export icon on a dashboard row): **PDF** gives the A4 document. **XLSX** gives a formatted sheet with company and client details, line items, totals, notes, terms and bank details, using an `"RM"#,##0.00` number format. **CSV** gives a header block, the line items and the totals. *Quotation list* (Dashboard **Export List**): **XLSX** is an Excel table with filters and a totals row. **CSV** is a flat table. The list export only includes the quotations matching the current search and status filter. |
| **Currency** | RM is the default (`CompanySettings.DefaultCurrencySymbol`) and can be changed in Company Settings. The `SetCurrencyToRinggit` migration switches existing databases from `$` to `RM`. CSV numbers are written without the symbol, with a `.` decimal point, so they import cleanly into other tools; the currency is named in the column headers instead (e.g. `Grand Total (RM)`). |
| **Customers / Products & Services** | Searchable list plus a detail form with full CRUD. The catalog shows the margin %, and inactive items are hidden from quick-pick. |
| **Company settings** | Company name, logo, address, phone, email, website, tax ID, bank details, default tax %, currency symbol, number prefix, default validity and default terms. Terms templates are also managed here. |

### Calculation rules (`Services/CalculationService.cs`)

```
Line total  = Qty × Unit price − item discount      (% of gross, or fixed; capped at gross)
Subtotal    = Σ line totals
Discount    = % of subtotal, or fixed (capped at subtotal)
Tax         = (Subtotal − Discount) × tax rate
Grand total = (Subtotal − Discount) + Tax + Shipping + Other fees
```

All amounts are rounded to 2 decimal places, with halves rounded away from zero.

## Solution layout

```
QuotationCalculationGenerator.sln
src/QuotationCalculationGenerator/
  App.xaml(.cs)        Composition root: DI registration, DB init, theme resources
  Models/              Quotation, QuotationItem, Customer, CatalogItem, CompanySettings, TermsTemplate, enums
  Data/                AppDbContext, DbInitializer (migrate + seed), AppPaths, design-time factory
    Repositories/      Quotation / Customer / Catalog / Settings repositories (IDbContextFactory-based)
    Migrations/        EF Core migrations
  Services/            CalculationService, PdfExportService (QuestPDF), SpreadsheetExportService (ClosedXML/CSV),
                       QuotationExportService (routes .pdf/.xlsx/.csv), NavigationService, DialogService
  ViewModels/          Main, Dashboard, QuotationEditor, QuotationItem, Customer, Catalog, Settings
  Views/               MainWindow + page UserControls, Styles.xaml (styles, converters, VM→View DataTemplates)
  Converters/  Helpers/
tests/QuotationCalculationGenerator.Tests/   xUnit tests (calculations, repositories on a temp SQLite DB, PDF/XLSX/CSV output)
```

### MVVM notes

- Navigation is view-model-first. `NavigationService.CurrentViewModel` is bound to a `ContentControl`, and implicit `DataTemplate`s in `Views/Styles.xaml` pick the matching view.
- Page view models implement `INavigationAware`, which loads data when the page is opened. The editor also implements `INavigationGuard`, which prompts about unsaved changes before you leave.
- `.xaml.cs` files contain only `InitializeComponent()`. `MainWindow` additionally receives its view model through DI. All behaviour lives in `[RelayCommand]`s and `[ObservableProperty]`s.
- Dialogs (message boxes, file pickers, shell-open) go through `IDialogService`, so view models never touch WPF types.

## Schema changes

```powershell
dotnet tool install --global dotnet-ef   # once
cd src\QuotationCalculationGenerator
dotnet ef migrations add <Name> --output-dir Data/Migrations
```

New migrations are applied automatically at the next app start.

## App icon

The logo is a quotation sheet with a gold RM coin. The files are:
- `src/QuotationCalculationGenerator/Assets/app.ico`: the multi-size icon embedded in the `.exe`
- `Assets/logo.png`: the 256 px image used in the title bar

Both files are drawn in code by `tools/make-icon.ps1`. Edit the colours or shapes there, then run it again to regenerate them:

```powershell
powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
```

## PDF fonts

QuestPDF 2026.9+ no longer falls back to system fonts. The template therefore uses the **Lato** font that ships with QuestPDF, so PDFs look identical on every machine. To use a different font, place its `.ttf` files next to the executable and change `FontFamily(...)` in `PdfExportService.cs`.
