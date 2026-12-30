# ArcAndOffice

A Windows desktop app (WPF, .NET 10) for creating, calculating, and managing business quotations. Amounts are in Malaysian Ringgit (**RM**). Quotations can be exported to **PDF, Excel (.xlsx) and CSV**.

**Stack:** WPF · strict MVVM with CommunityToolkit.Mvvm · WPF-UI (Fluent design) · EF Core + SQLite · Microsoft.Extensions.DependencyInjection · QuestPDF (Community license) · ClosedXML (MIT) · xUnit

## Requirements

- Windows 10/11
- .NET 10 SDK (`dotnet --list-sdks` should list a `10.0.x` SDK)

## Build & run

```powershell
cd D:\SOURCE_CODE_PERSONAL\ArcAndOffice
dotnet restore
dotnet build
dotnet run --project src\ArcAndOffice
dotnet test
```

`dotnet test` runs the calculation tests (worked examples plus randomised invariant checks), the data, migration and backup tests, and the PDF/XLSX/CSV export tests.

On first launch the app applies the EF Core migrations and starts **empty**: a blank company profile with default terms and three terms templates, no customers, products or quotations. To try it with sample data (a company profile, 4 customers, 7 catalog items and 5 quotations), set `ARCANDOFFICE_DEMO_DATA=1` before the first start on a new data folder.

- **Database:** `%LOCALAPPDATA%\ArcAndOffice\quotations.db`. Delete this file to start fresh.
- **Upgrading from Quotation Calculation Generator:** on first launch the old `%LOCALAPPDATA%\QuotationCalculationGenerator` folder is moved to `%LOCALAPPDATA%\ArcAndOffice`. If it can't be moved (for example, the old app is still open), the app keeps using the old folder.
- **Backups:** `%LOCALAPPDATA%\ArcAndOffice\Backups`. See [Backups](#backups).
- **Another data folder:** set the `ARCANDOFFICE_DATA_DIR` environment variable, e.g. to try an upgrade on a copy of real data.
- **Log:** `%LOCALAPPDATA%\ArcAndOffice\Logs` (one file a day, 14 kept; *Company Settings → Open log folder*). Start-up, unexpected errors and backup problems are written there.
- **Installing and running it for real:** see [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md). `tools\publish.ps1` builds a single-file release (zip and checksum) in `artifacts\`.
- **PDF previews:** written to `%TEMP%\ArcAndOffice\Preview`.

## Features

| Area | What it does |
|---|---|
| **Dashboard** | Click a count (Draft, Sent, Approved, Rejected, Expired, **Converted to invoice**) to filter the list; clicking it again clears the filter. A quotation counts as converted while it has a draft or issued invoice that is not voided. Search also finds the project name. Shows Total Quotations, Pending/Sent Value, Approved Value and Conversion Rate (approved ÷ non-draft). The recent-quotations grid has search and a status filter. Open a quotation by double-clicking it or pressing Enter. Each row can also be exported to PDF or deleted. Sent quotations past their expiry date are automatically marked **Expired**. |
| **Quotation editor** | A **Project** card holds a project name and description; they print under the client details, appear in Excel and CSV exports, and the name is copied onto the invoice and its delivery orders and credit notes. Numbers are auto-generated (`PREFIX-YYYY-XXXX`). Validity days set the expiry date. Includes status, a client picker with inline editing and "Save to customers", and a line-item grid where you can add, quick-pick from the catalog, duplicate, reorder and remove rows. Each item can have a % or fixed discount and its own **tax rate** (taken from the catalog item, or the quotation's default rate for blank lines; **Apply to all lines** resets them). A live summary shows discount, net amount, shipping, other fees, tax per rate (e.g. *SST 8% on RM 1,000.00*) and the grand total. Terms templates can be applied or saved from here. |
| **Issued quotations are locked** | Once a quotation has been saved as Sent, Approved, Rejected or Expired, its contents can't change: it has to match the copy the customer has. Only its status can still move on (e.g. Sent → Approved), and it can't go back to Draft. To change prices, items or terms, use **New Revision**. The rule is enforced in the repository, not just the screen. |
| **Invoices & Documents** | The page shows invoices issued, paid, unpaid (not yet due), overdue and the total invoiced (issued invoices before credit notes). Each row has **Open**, **Download PDF** and **Print**; recording a payment is done on the invoice page. **Create Invoice** on a saved, approved quotation drafts an invoice. From an issued invoice you can record payments (each issues an official receipt), and raise delivery orders and credit notes, in full or in part. The list shows what is owed and how late it is. |
| **Issued documents are locked** | A number (`INV-`, `DO-`, `OR-`, `CN-` + year + sequence) is given on issue. After that a document can only be voided, with a reason; its number is never reused. A quotation family (original and revisions) can have one live invoice. The rules are enforced in `DocumentRepository`. |
| **Actions** | Save Draft, Save (`Ctrl+S`), Clone (new number), New Revision (`-R1`, `-R2`…, linked to the original), Preview PDF (`Ctrl+P`), and **Export**. Export asks where to save, and you pick PDF, Excel or CSV from the "Save as type" list. You're warned about unsaved changes before navigating away. |
| **Exports** | *Single quotation* (editor **Export**, or the export icon on a dashboard row): **PDF** gives the A4 document. **XLSX** gives a formatted sheet with company and client details, line items, totals, notes, terms and bank details, using an `"RM"#,##0.00` number format. **CSV** gives a header block, the line items and the totals. *Quotation list* (Dashboard **Export List**): **XLSX** is an Excel table with filters and a totals row. **CSV** is a flat table. The list export only includes the quotations matching the current search and status filter. |
| **Currency** | RM is the default (`CompanySettings.DefaultCurrencySymbol`) and can be changed in Company Settings. The `SetCurrencyToRinggit` migration switches existing databases from `$` to `RM`. CSV numbers are written without the symbol, with a `.` decimal point, so they import cleanly into other tools; the currency is named in the column headers instead (e.g. `Grand Total (RM)`). |
| **Customers / Products & Services** | Searchable list plus a detail form with full CRUD. Each catalog item has a tax rate. The catalog shows the margin %, and inactive items are hidden from quick-pick. |
| **Suppliers** | The companies you buy from: searchable list and detail form (name, registration number, contact, tax ID, address). Documents can be filed against a supplier. |
| **Company Documents** | A file explorer for the company's papers: ten default categories (Invoices, Quotations, Tax, Financial, Company Registration, Contracts, Employee, Project, Important, Others) plus your own. Upload, search (every word must match name, description, original file name or uploader), filter by type, sort, **open** (a read-only copy in your usual program), **download**, rename, describe, **archive / restore**, and link a document to a customer, supplier, quotation or invoice. See [Company Documents](#company-documents). |
| **Account Management** | Five tabs. **Overview**: invoiced, received, spent, net result, receivable and payable for a year, with a month-by-month table; the definitions are printed on the page. **Income**: customer payments appear by themselves (from receipts) next to other income you enter. **Expenses**: eight categories, optional supplier, reference and receipt. **Payables**: supplier bills with due dates; pay them in full or in parts; overdue ones are flagged. **Receivables**: invoices customers still owe. See [Account Management](#account-management). |
| **Reports** | Monthly income, monthly expense, annual income summary, annual expense summary, outstanding invoices and customer payments. Each can be saved as PDF or Excel (real numbers and dates, so Excel can total them). |
| **Company settings** | Company name, logo, address, phone, email, website, tax ID, bank details, default tax % (8), tax name printed on documents (SST), currency symbol, number prefix, default validity and default terms. Terms templates and backups are also managed here. |

### Sign-in and roles

Nothing opens until someone has signed in. On a fresh install, or when upgrading a database made before sign-in existed, the first screen creates the **first administrator** (there is no default password). Passwords need at least 10 characters and are stored as salted PBKDF2-SHA256 hashes, never as text.

| Role | Can do |
|---|---|
| **Administrator** | Everything: users, company settings and backups, the activity log, document categories, plus all of the below |
| **Manager** | Create and edit quotations, **approve / reject** and delete them, view invoices and documents, manage customers, suppliers and products, rename / archive company documents, **open protected documents**, view the accounts and reports (read only) |
| **Accountant** | View quotations, create / issue / void invoices, delivery orders and credit notes, **record payments**, view customers and products, manage suppliers, upload and manage company documents (not protected ones), **record income, expenses and supplier bills, pay bills, reverse entries**, view the accounts and reports |
| **Staff** | Create and edit quotations (send them, not approve them), view customers, suppliers and products, view and upload company documents (not protected ones) |

- **Enforced in the data layer.** The repositories check the signed-in user's permission on every call (`Security/Permissions.cs` is the one place the matrix lives). Hiding a menu item is only a convenience; a refused action shows a message such as "Your role (Staff) is not allowed to approve or reject quotations."
- **Accounts** (administrators, *Users* page): add people, change roles, edit (name, email, role), deactivate, delete, or reset a password. Delete is permanent; the activity log keeps the person's name against what they did. You cannot delete your own account or the last active administrator, and deactivating is the gentler choice for someone who may return. New and reset accounts get a random one-time password that is shown once and must be changed at first sign-in. There is always at least one active administrator, and nobody can deactivate themselves.
- **First-time guide:** the first time someone signs in, a step-by-step popup walks them through the app: signing in, company set-up, the team, customers and products, writing a quotation, following it on the dashboard, invoicing and payments, the accounts, company documents and backups. Each step shows its page behind the popup, and only covers what that person's role can use. **Skip guide** (or Esc) closes it at any step and it will not open by itself again; the **?** button on the sidebar card opens it again whenever it is wanted. Whether someone has seen it is stored on their account (people who already existed before the guide was added are treated as having seen it).
- **Lockout:** 5 wrong passwords in a row lock the account for 15 minutes. An administrator's reset clears it.
- **Session timeout:** after 15 minutes with no keyboard or mouse use the app locks. The screen is covered but the open page and unsaved edits are kept, and the same person unlocks with their password. Set `ARCANDOFFICE_IDLE_MINUTES` (e.g. `0.2`) to try it.
- **Activity Log** (administrators): sign-ins, failed attempts, locks, password changes and account changes, newest first. Entries are only ever added.
- **What this does not protect against:** the data is one SQLite file. Someone who can open the data folder on the PC (or a shared copy of it) can read or edit the database without signing in, so roles guard against mistakes and casual access, not a determined insider. Keep the folder on a PC only the right people can log in to. Protection against that needs a shared server database, which is a later phase.
- **Lost administrator password:** another administrator can reset it. If the only administrator forgets theirs, the app has no back door. Close the app, back up `quotations.db`, then delete the rows of the `Users` table with any SQLite tool (e.g. DB Browser for SQLite); the next start shows the first-run setup again and all quotations and documents are kept.
- **Upgrading:** a database from before sign-in existed gains the two new tables (`Users`, `AuditLogs`) on first start, keeps all its quotations and documents, and asks for the first administrator.

### Company Documents

- **Where files live:** in the folder set under *Company Settings → Company Documents Storage*, or `Files` inside the data folder if blank. A network folder works if every PC can reach it. Inside it there is one folder per category (`Tax`, `HR`, ...). The database holds only the record (name, description, size, checksum, who uploaded it, links), never the file.
- **What can be uploaded:** PDF, DOCX, XLSX, CSV, JPG and PNG, up to 25 MB. The file's real content is checked, not just its name: a program renamed to `.pdf`, an ordinary zip renamed to `.docx`, or a CSV with binary data is refused with a message saying why.
- **Safe storage:** on disk a file gets a generated name (a GUID plus the extension). Neither the name a person types nor the name of the file they chose is ever used as a path, category folders are made from letters and digits only, and every path is checked to stay inside the storage folder.
- **Duplicates:** the same content in the same category is refused and points to the existing document (even if archived). Two different documents with the same name get "(2)", "(3)".
- **Protected categories:** *Contracts & Agreements*, *Employee Documents* and *Important Company Documents* are protected by default. Only managers and administrators can see them, search them, open them or upload into them; for everyone else they do not exist. An administrator can protect or unprotect any category.
- **Opening a document:** a read-only copy is made in `%TEMP%\ArcAndOffice\Documents` and opened in your usual program. These copies are deleted at sign-out and when the app starts or exits (a viewer that is still open keeps its copy until the next time).
- **Integrity:** every time a document is opened or downloaded its checksum is compared with the one recorded at upload. A missing file is flagged as **Missing** in the list; a changed file is refused with an explanation and the attempt is logged. **Check files** (managers, accountants, administrators) re-checks everything at once.
- **Archive, don't delete:** documents are archived and restored, never deleted by the app, so the record stays complete. Categories are archived the same way, and renaming one never moves its files.
- **Backups:** *Company Settings → Back up documents…* copies the stored files to another folder (only what is not there yet). The database backup does not include the files, so do both. To restore, copy the files back into the storage folder; the checksums confirm they are the right ones.
- **Changing the storage folder** does not move existing files. Copy the old folder's contents to the new one first, or they show as Missing until you do.
- **Activity Log:** uploads, opens, downloads, renames, archives, category changes, failed integrity checks and backups are recorded with who did them.

### Account Management

This is simple bookkeeping for monitoring the business. It is **not** a statutory accounting or tax system: it has no double-entry ledger, chart of accounts, balance sheet, depreciation or tax returns, and its figures should be checked by a qualified person before they are relied on for tax or audit.

- **What the figures mean** (also printed on the Overview tab): *Invoiced* is issued invoices minus issued credit notes, by invoice date. *Received* is customer payments plus other income. *Spent* is expenses plus bill payments. *Net result* is Received minus Spent, so it follows the money that actually moved. An unpaid invoice raises *Invoiced* and *Receivable* but not *Received*. *Receivable* and *Payable* are as of today, whichever year is chosen.
- **Customer payments are never entered twice.** They come from the receipts that *Record payment* makes on an invoice, and appear on the Income tab by themselves. The Income form is only for other income (interest, refunds, grants, asset sales). To cancel a customer payment, void its receipt on the invoice.
- **Entries can be corrected or deleted, and every change is logged.** The pencil in the list loads an entry into the form to change it; the bin deletes it (after asking). The activity log records who did it, with the old and new values of an edit and what a deleted entry held. Customer payments are not entered here (change them by voiding the receipt on the invoice). A bill payment keeps its supplier and cannot push the bill above its amount; a bill's amount cannot go below what was paid, and a bill with payments cannot be deleted. When the original must stay on record, use **Reverse entry…** instead, which asks for a reason and adds an opposite entry linked to the original. Both stay on the list ("Reversed" and "Reversal of #3"), the totals net out, and the activity log records who did it. A reversed entry and its reversal are locked (neither can be edited or deleted), so a pair is never left half-undone. After reversing, enter the correct entry again. A reversal is dated the day it is made, so a correction in a later month shows in that month.
- **Supplier bills** record what you owe, with the supplier's invoice number, bill and due dates. You pay a bill by recording payments against it; each payment is also an expense, so spending and payables always agree. You cannot pay more than is owed, enter the same supplier invoice number twice, or cancel a bill that has payments (reverse them first). A cancelled bill stays on record. A supplier that has bills cannot be deleted.
- **Receipts and bills** can be attached to any entry. The file is filed in Company Documents under *Financial Documents* (so the same safety rules apply) and opened from the entry.
- **Dates** cannot be in the future, and amounts are rounded to the sen. Categories are the eight expense headings from the brief plus five income ones; adding your own is not built yet.
- **Reports** are built from the same figures as the pages, so their totals match. Customer, supplier and category names in a report are the names at the time you run it.
- **Who can do what:** Accountants and Administrators record and reverse; Managers see everything but change nothing; Staff do not see Account Management or Reports at all.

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

Cream surfaces, near-black ink, and the burnt orange `#E35205` shared with ArcAndLab Professionals as the accent. Screen colours are in `Views/Theme.xaml`, status badge colours in `Converters.cs`, PDF colours in `PdfExportService.cs`. PDFs stay black on white. The roadmap is in [docs/IMPLEMENTATION_PLAN.md](docs/IMPLEMENTATION_PLAN.md).

## Solution layout

```
ArcAndOffice.sln
src/ArcAndOffice/
  App.xaml(.cs)        Composition root: DI registration, DB init, theme resources
  Models/              Quotation, QuotationItem, Customer, Supplier, IncomeTransaction, Expense, SupplierBill, AccountCategory, CatalogItem, CompanySettings, TermsTemplate, AppUser, AuditLogEntry, FileCategory, CompanyFile, enums
  Data/                AppDbContext, DbInitializer (migrate + seed), AppPaths, design-time factory
    Repositories/      Quotation / Customer / Supplier / Catalog / Settings repositories (IDbContextFactory-based)
    Migrations/        EF Core migrations
  Accounting/          AccountingService (entries, reversals, bills, overview), ReportService + ReportExportService (six reports, PDF / Excel)
  Files/               FileRules (what may be uploaded), LocalFileStorage (generated names, path checks, backup), CompanyFileService (records, permissions, integrity)
  Security/            Roles + permission matrix, PasswordHasher, SessionService (who is signed in), AuthService, UserService, AuditService, idle-timeout monitor
  Services/            CalculationService, PdfExportService (QuestPDF), SpreadsheetExportService (ClosedXML/CSV),
                       QuotationExportService (routes .pdf/.xlsx/.csv), NavigationService, DialogService
  ViewModels/          Main, Login, ChangePassword, Dashboard, QuotationEditor, QuotationItem, Customer, Suppliers, Catalog, CompanyDocuments, AccountManagement (+ Overview, Income, Expenses, Payables, Receivables), Reports, Settings, Users, ActivityLog
  Views/               MainWindow + page UserControls, Styles.xaml (styles, converters, VM→View DataTemplates)
  Converters/  Helpers/
tests/ArcAndOffice.Tests/   xUnit tests (calculations, repositories on a temp SQLite DB, PDF/XLSX/CSV output)
```

### MVVM notes

- Navigation is view-model-first. `NavigationService.CurrentViewModel` is bound to a `ContentControl`, and implicit `DataTemplate`s in `Views/Styles.xaml` pick the matching view.
- Page view models implement `INavigationAware`, which loads data when the page is opened. The editor also implements `INavigationGuard`, which prompts about unsaved changes before you leave.
- `.xaml.cs` files contain only `InitializeComponent()`. `MainWindow` additionally receives its view model through DI. All behaviour lives in `[RelayCommand]`s and `[ObservableProperty]`s.
- Dialogs (message boxes, file pickers, shell-open) go through `IDialogService`, so view models never touch WPF types.

## Backups

- Every time the app starts, before any database upgrade runs, it makes that day's backup (`Backups\quotations-YYYY-MM-DD.db`), checks that the copy opens and passes SQLite's integrity check, and keeps the newest 14. A copy that fails the check is deleted and a warning is shown.
- If the new version needs to change the database, a `Backups\before-upgrade-<time>.db` copy is saved first; if it cannot be saved, the upgrade is not run.
- **Company Settings → Data & Backups → Back up now…** saves a copy anywhere you like (e.g. a USB drive or cloud folder; the automatic backups sit on the same disk as the database).
- Backups use SQLite's online backup API, so they are consistent even while the app is running.
- **To restore:** *Company Settings → Restore from backup…* (administrators). The file is checked first (damaged, foreign or newer-version files are refused), you are shown what it holds and what will be replaced, your current data is saved as `Backups\before-restore-<time>.db`, and the app restarts with the restored data. Sign-in then uses the accounts in the backup. Copying a backup over `quotations.db` by hand (after deleting the `-wal` and `-shm` files) still works with the app closed.

## Schema changes

```powershell
dotnet tool install --global dotnet-ef   # once
cd src\ArcAndOffice
dotnet ef migrations add <Name> --output-dir Data/Migrations
```

New migrations are applied automatically at the next app start.

## Logo and app icon

ArcAndOffice uses the "Ampersand Seal" from its sister app ArcAndLab Professionals: the italic ampersand of the Fraunces typeface, in burnt orange `#E35205` on a rounded near-black tile, and the wordmark "Arc & Office" in Fraunces with the ampersand in orange. Only the colours differ from ArcAndLab, which uses deep green.

- `src/ArcAndOffice/Assets/AppIcon.ico`: the multi-size icon embedded in the `.exe` and used for the window
- `Assets/AppIcon.svg`, `AppIcon-{256,512,1024}.png`, `Logo(-OnDark).svg/.png`: master artwork and the horizontal logo for light and dark backgrounds
- `src/ArcAndOffice/Views/Brand.xaml`: the mark and wordmark as vector shapes (`Brand.Mark`, `Brand.Wordmark` styles), drawn in the title bar

All of these are generated by `tools/brand/make_brand.py`. See [tools/brand/README.md](tools/brand/README.md) for how to regenerate them.

## PDF fonts

QuestPDF 2026.9+ no longer falls back to system fonts. The template therefore uses the **Lato** font that ships with QuestPDF, so PDFs look identical on every machine. To use a different font, place its `.ttf` files next to the executable and change `FontFamily(...)` in `PdfExportService.cs`.
