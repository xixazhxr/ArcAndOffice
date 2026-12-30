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

`dotnet test` runs the calculation tests (worked examples plus randomised invariant checks), the data, migration and backup tests, and the PDF/XLSX/CSV export tests.

On first launch the app applies the EF Core migrations and seeds sample data: a company profile, 4 customers, 7 catalog items, 3 terms templates and 5 quotations.

- **Database:** `%LOCALAPPDATA%\QuotationCalculationGenerator\quotations.db`. Delete this file to start fresh.
- **Backups:** `%LOCALAPPDATA%\QuotationCalculationGenerator\Backups`. See [Backups](#backups).
- **Another data folder:** set the `QCG_DATA_DIR` environment variable, e.g. to try an upgrade on a copy of real data.
- **PDF previews:** written to `%TEMP%\QuotationCalculationGenerator\Preview`.

## Features

| Area | What it does |
|---|---|
| **Dashboard** | Shows Total Quotations, Pending/Sent Value, Approved Value and Conversion Rate (approved ÷ non-draft). The recent-quotations grid has search and a status filter. Open a quotation by double-clicking it or pressing Enter. Each row can also be exported to PDF or deleted. Sent quotations past their expiry date are automatically marked **Expired**. |
| **Quotation editor** | Numbers are auto-generated (`PREFIX-YYYY-XXXX`). Validity days set the expiry date. Includes status, a client picker with inline editing and "Save to customers", and a line-item grid where you can add, quick-pick from the catalog, duplicate, reorder and remove rows. Each item can have a % or fixed discount and its own **tax rate** (taken from the catalog item, or the quotation's default rate for blank lines; **Apply to all lines** resets them). A live summary shows discount, net amount, shipping, other fees, tax per rate (e.g. *SST 8% on RM 1,000.00*) and the grand total. Terms templates can be applied or saved from here. |
| **Issued quotations are locked** | Once a quotation has been saved as Sent, Approved, Rejected or Expired, its contents can't change: it has to match the copy the customer has. Only its status can still move on (e.g. Sent → Approved), and it can't go back to Draft. To change prices, items or terms, use **New Revision**. The rule is enforced in the repository, not just the screen. |
| **Invoices & Documents** | **Create Invoice** on a saved, approved quotation drafts an invoice. From an issued invoice you can record payments (each issues an official receipt), and raise delivery orders and credit notes, in full or in part. The list shows what is owed and how late it is. |
| **Issued documents are locked** | A number (`INV-`, `DO-`, `OR-`, `CN-` + year + sequence) is given on issue. After that a document can only be voided, with a reason; its number is never reused. A quotation family (original and revisions) can have one live invoice. The rules are enforced in `DocumentRepository`. |
| **Actions** | Save Draft, Save (`Ctrl+S`), Clone (new number), New Revision (`-R1`, `-R2`…, linked to the original), Preview PDF (`Ctrl+P`), and **Export**. Export asks where to save, and you pick PDF, Excel or CSV from the "Save as type" list. You're warned about unsaved changes before navigating away. |
| **Exports** | *Single quotation* (editor **Export**, or the export icon on a dashboard row): **PDF** gives the A4 document. **XLSX** gives a formatted sheet with company and client details, line items, totals, notes, terms and bank details, using an `"RM"#,##0.00` number format. **CSV** gives a header block, the line items and the totals. *Quotation list* (Dashboard **Export List**): **XLSX** is an Excel table with filters and a totals row. **CSV** is a flat table. The list export only includes the quotations matching the current search and status filter. |
| **Currency** | RM is the default (`CompanySettings.DefaultCurrencySymbol`) and can be changed in Company Settings. The `SetCurrencyToRinggit` migration switches existing databases from `$` to `RM`. CSV numbers are written without the symbol, with a `.` decimal point, so they import cleanly into other tools; the currency is named in the column headers instead (e.g. `Grand Total (RM)`). |
| **Customers / Products & Services** | Searchable list plus a detail form with full CRUD. Each catalog item has a tax rate. The catalog shows the margin %, and inactive items are hidden from quick-pick. |
| **Company settings** | Company name, logo, address, phone, email, website, tax ID, bank details, default tax % (8), tax name printed on documents (SST), currency symbol, number prefix, default validity and default terms. Terms templates and backups are also managed here. |

### Calculation rules (`Services/CalculationService.cs`)

```
Line total     = Qty × Unit price − item discount      (% of gross, or fixed; capped at gross)
Subtotal       = Σ line totals
Discount       = % of subtotal, or fixed (capped at subtotal)
Net amount     = Subtotal − Discount
Tax, per rate  = rate × (lines at that rate − their share of the discount
                         [+ shipping and other fees, if they are taxed at that rate])
Grand total    = Net amount + Σ tax + Shipping + Other fees
```

- Each line has its own tax rate; lines at the same rate are taxed together (tax is rounded per rate, not per line).
- The overall discount is shared across rates in proportion to their amounts, in whole sen: each share is rounded down and the sen left over go to the rates with the largest fractions, so the shares add up to the discount exactly.
- Shipping and other fees are untaxed unless **Tax on shipping & fees (%)** is set. Negative fees are rejected.
- With a single rate the result is identical to the earlier formula *Tax = (Subtotal − Discount) × rate*; a randomised test checks this.
- All amounts are rounded to 2 decimal places, with halves rounded away from zero.

Tax rates are not built in: check current SST rates with the Royal Malaysian Customs Department (RMCD) and set them on your catalog items and in Company Settings. The sample catalog uses 8% for services and 0% for goods only as an example.

## Theme

Cream surfaces, near-black ink, orange accent. Screen colours are in `Views/Theme.xaml`, status badge colours in `Converters.cs`, PDF colours in `PdfExportService.cs`. PDFs stay black on white. The roadmap is in [docs/IMPLEMENTATION_PLAN.md](docs/IMPLEMENTATION_PLAN.md).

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

## Backups

- Every time the app starts, before any database upgrade runs, it makes that day's backup (`Backups\quotations-YYYY-MM-DD.db`) and keeps the newest 14.
- **Company Settings → Data & Backups → Back up now…** saves a copy anywhere you like (e.g. a USB drive or cloud folder; the automatic backups sit on the same disk as the database).
- Backups use SQLite's online backup API, so they are consistent even while the app is running.
- **To restore:** close the app, then copy the backup over `quotations.db` in the data folder (delete any `quotations.db-wal` / `quotations.db-shm` next to it first).

## Schema changes

```powershell
dotnet tool install --global dotnet-ef   # once
cd src\QuotationCalculationGenerator
dotnet ef migrations add <Name> --output-dir Data/Migrations
```

New migrations are applied automatically at the next app start.

## App icon

The logo ("Aurora") is a white receipt with a torn edge and a gradient total bar, on an indigo → violet → pink tile. The files are:
- `src/QuotationCalculationGenerator/Assets/app.ico`: the multi-size icon embedded in the `.exe` (16–256 px, each size drawn natively)
- `Assets/logo.png`: the 256 px image used in the title bar

Both files are drawn in code by `tools/make-icon.ps1`. Edit the colours or shapes there, then run it again to regenerate them:

```powershell
powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1                    # Aurora (current)
powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1 -Style Monogram    # other designs: Monogram, Fintech, Classic
```

The script also writes a preview of every size on light and dark backgrounds to `%TEMP%\qcg-icon-preview-<Style>.png`.

## PDF fonts

QuestPDF 2026.9+ no longer falls back to system fonts. The template therefore uses the **Lato** font that ships with QuestPDF, so PDFs look identical on every machine. To use a different font, place its `.ttf` files next to the executable and change `FontFamily(...)` in `PdfExportService.cs`.
