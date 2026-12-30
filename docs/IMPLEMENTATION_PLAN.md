# Implementation plan: quotation app → Malaysian office suite

Status: 30 December 2026. Tick items as they land.

## 1. Approach

- Extend the existing WPF / EF Core / SQLite app. No rewrite.
- Ship in phases. Each phase is usable by itself and leaves existing quotations unchanged.
- Quotations keep their own tables. They already have revisions, locking and tests. Everything issued after a quotation uses one shared `Documents` table.
- Rules live in repositories, not screens, as the quotation lock does today.

```
Quotation (approved) ──> Invoice ──┬──> Delivery Order (partial allowed)
                                   ├──> Official Receipt (partial allowed)
                                   └──> Credit Note (partial allowed)
```

### Rules for every issued document

1. A number is assigned on issue, never to a draft, so deleting a draft leaves no gap.
2. After issue, content is locked. The only change allowed is voiding, with a reason.
3. Voided documents and their numbers are kept. Numbers are never reused.
4. Client details, lines and tax per rate are stored as issued. Later edits to customers or settings do not alter them.
5. A document cannot be voided while live documents depend on it.

## 2. Phases

| Phase | Result | Depends on |
|---|---|---|
| 1. Documents and theme | Bill, deliver, collect and credit from an approved quotation | – |
| 2. Compliance data | Every new invoice holds the fields e-Invoice needs | 1 |
| 3. MyInvois submission | Submit, track and cancel e-Invoices from the app | 2 |
| 4. Purchases and vault | Supplier POs and bills, stored files, expiry reminders | 1, decision 3 |
| 5. Bank and reports | Matched payments, SST summary, profit and loss, accountant export | 1, 4 |
| 6. Ready to sell | Installer, updates, licensing, neutral sample data | 1–3 |
| 7. Optional | Stock, multiple companies, users and roles, OCR | see §9 |

## 3. Phase 1: documents and theme (built, awaiting your trial)

**Foundation**
- [x] Models: `BusinessDocument`, items, stored tax lines, `DocumentSummary`, `ReceivablesAging`
- [x] `BusinessDocuments` migration (only adds tables and columns)
- [x] `DocumentRepository`: create, issue, record payment, void, delete draft
- [x] Quotations with an invoice cannot be deleted

**1a. Prove the rules**
- [x] Invoice totals equal the approved quotation's totals
- [x] One live invoice per quotation family, revisions included
- [x] Deliveries and credits cannot exceed what is left on the invoice
- [x] Several partial credit notes add up to the invoice exactly, to the sen (randomised test)
- [x] Payments cannot exceed the balance; paying in full gives *Paid*
- [x] Numbers: yearly reset, no gap after deleting a draft, no reuse after voiding
- [x] Void order and locking are enforced
- [x] Aging boundaries: 0, 1, 30, 31, 60, 61, 90, 91 days
- [x] Upgrading a database from the previous version keeps every quotation and total

**1b. PDF**
- [x] Turn the quotation layout into one shared layout for all five document types
- [x] Delivery orders show no prices; receipts show amount, method, reference and invoice number
- [x] Drafts and voided documents are clearly marked
- [x] White paper, black text, orange used only as a thin rule

**1c. Screens**
- [x] *Invoices & Documents* list: search, type and state filters, outstanding total, aging
- [x] Document page: edit draft, issue, record payment, create DO or CN, void, preview, export, related documents
- [x] *Create Invoice* in the quotation editor, enabled for saved, approved quotations
- [x] Settings: four number prefixes and payment terms. `SettingsViewModel.SaveAsync` must carry these fields, or saving resets them to defaults

**1d. Theme**
- [x] `Views/Theme.xaml` holds the palette and overrides the WPF-UI brushes; remove hex colours from views
- [x] Button text on orange is ink black. White on `#E35205` is 3.8:1, below the 4.5:1 minimum; black is 4.8:1
- [x] Orange only for primary actions, active navigation and selection
- [x] Tabular numerals on all amounts

**Not yet done:** Excel/CSV export of the document list; trial on a copy of real data.

**Finished when:** on a copy of real data, one quotation goes through invoice, two part deliveries, two part payments and a credit note, the balance is right, and every PDF has been checked by eye.

## 4. Phase 2: compliance data

Collect the data early; no connection to LHDN yet.

- [ ] Company: TIN, registration number (BRN), SST number, MSIC code, business activity
- [ ] Customer: TIN, ID type and value (BRN, NRIC, passport), SST number, structured address with state and country codes
- [ ] Catalog and document lines: classification code, tax type, exemption reason
- [ ] Copy these onto the document at issue (rule 4)
- [ ] LHDN code lists stored as data files, so they can be updated without a code change
- [ ] Readiness check listing the missing fields per customer and per invoice
- [ ] Debit notes, using the credit note pattern
- [ ] Deposit and progress invoices. Replaces "one live invoice per quotation" with "invoiced total cannot exceed the quotation"
- [ ] Foreign currency: currency code and exchange rate stored on the document

**Finished when:** the readiness check passes for an invoice with all fields filled, and names each missing field otherwise.

## 5. Phase 3: MyInvois submission

- [ ] `IEInvoiceGateway` with two versions: *manual* (record the UUID from the portal) and *API*
- [ ] Payload builder tested against LHDN's published samples
- [ ] Digital signature, if the document version in force requires it
- [ ] Client secret and certificate protected with Windows DPAPI, never stored in plain text or in backups
- [ ] Submission queue with retries that cannot submit the same invoice twice
- [ ] Status, UUID, validation link and QR code on the PDF
- [ ] Cancel within 72 hours of validation; afterwards the app offers a credit note. Local voiding follows the same rule
- [ ] Consolidated e-Invoices, if you sell to buyers who do not request one

**Finished when:** the sandbox accepts an invoice, a credit note and a cancellation.

## 6. Phase 4: purchases and document vault

- [x] Suppliers (list, detail form, permissions). Purchase orders, supplier bills with due dates and payables aging are not built yet
- [x] Standalone files in categories (Company Documents), each optionally linked to a customer, supplier, quotation or invoice. Not built: attaching files from inside an invoice or customer page, and tags
- [x] Files are copied into a configurable folder under a generated name with a recorded SHA-256; the database holds only metadata. (Stored by GUID rather than by content hash so the same file may exist in two categories)
- [ ] **Backups must include the vault.** Today they copy only the database
- [ ] Expiry dates and a dashboard reminder list (SSM, licences, insurance, tenancy)
- [ ] Search by name, tag and note (SQLite full-text search)

**Finished when:** a backup restored to an empty folder opens with all its files.

## 7. Phase 5: bank and reports

- [ ] CSV import with a saved column mapping per bank; importing a file twice adds nothing
- [ ] Suggested matches by amount, date and reference; the user confirms each one
- [ ] Expenses with categories
- [ ] Reports: SST summary by rate and period, sales, receivables, payables, profit and loss
- [ ] Excel pack for the accountant or tax agent

**Finished when:** report totals agree with the underlying documents, checked by an automated test, and your accountant has reviewed a sample pack.

## 8. Phase 6: ready to sell

- [ ] Installer and signed executable; updates that back up before migrating
- [ ] First-run setup for the buyer's company. No sample customers or quotations in a buyer's database
- [x] Product name and icon that are not specific to quotations: ArcAndOffice, with the Ampersand Seal shared with ArcAndLab Professionals
- [ ] Licence keys, and what still works when one lapses (reading and exporting always should)
- [ ] Each buyer uses their own MyInvois credentials; none are shipped in the app
- [ ] Licence terms of every bundled library checked, QuestPDF first (its [free licence](https://www.questpdf.com/license/community.html) ends at USD 1m yearly revenue; whether it may ship inside software you sell is not confirmed)
- [ ] Error log the buyer can send, with customer data removed
- [ ] Terms of sale, privacy notice, user guide

**Finished when:** a clean Windows PC can install, set up, issue an invoice and update without help.

## 9. Phase 7: optional

| Item | Note |
|---|---|
| Stock | Deduct on an issued DO and restore on void. Only useful if you sell goods |
| Multiple companies | Simplest as one database per company, chosen at start |
| Users, roles, approvals | Sign-in, four roles, enforced permissions, lockout, idle lock and an activity log are built (see the README). **Limit:** with a local SQLite file, anyone who can open the data folder can still read or edit the database directly, so roles protect against mistakes and casual access, not a determined insider. Real protection needs a shared server database (PostgreSQL) and file permissions on the server. Approval workflows beyond quotation approve / reject are not built |
| OCR | The separate OCRT project may be reusable. Results only pre-fill a form that the user confirms |

## 10. Decisions

| # | Question | Decision (30 December 2026) |
|---|---|---|
| 1 | When is MyInvois needed? | Straight after phase 2 |
| 2 | Full ledger or reports? | Reports plus an export for the accountant |
| 3 | One user or several? | **Open.** Decide before phase 4. SQLite until then |
| 4 | Own use or for sale? | Both: own business first, then sell |

## 11. Regulatory points to confirm

Checked by web search on 30 December 2026. Mostly secondary sources, so confirm with LHDN, RMCD or a tax agent before coding any of it. Keep rates and thresholds as settings.

| Point | What was found | Confidence |
|---|---|---|
| e-Invoice exemption | Raised from RM1m to RM3m turnover (General Guideline v4.8, about 1 September 2026). Ownership conditions apply, and a business already mandated may not regain exemption | Consistent across secondary sources |
| Cancellation | 72 hours from validation, then a credit, debit or refund note | Consistent across secondary sources |
| Sales above RM10,000 | Need their own e-Invoice since 1 January 2026 | **Sources conflict** on whether the relaxation period exempts them |
| Service tax | 8% for most services; 6% for some; rental and leasing cut to 6% from 1 January 2026 | Consistent across secondary sources |
| MSME rental exemption | Threshold raised from RM1m to RM1.5m annual sales | Consistent across secondary sources |
| Digital signature | Requirement for invoice v1.1 not confirmed | **Open** |

Sources: [RM3m exemption](https://jomeinvoice.my/article/lhdn-e-invoice-general-guideline-v4-8-rm3-million-exemption/) · [change log](https://jomeinvoice.my/article/lhdn-e-invoice-implementation-update-2026/) · [RM10,000 rule](https://jomeinvoice.my/rm10000-e-invoice-rule-malaysia/) · [credit notes and cancellation](https://accountingmalaysia.com/guides/e-invoice-credit-note-malaysia/) · [BDO on SST](https://www.bdo.my/en-gb/insights/tax/malaysia-latest-indirect-tax-updates) · [MyInvois SDK](https://sdk.myinvois.hasil.gov.my/faq)

## 12. Risks

| Risk | Handling |
|---|---|
| An upgrade damages real data | Backup before migration (exists), a migration test per schema change, trial on a copy via `ARCANDOFFICE_DATA_DIR` |
| Sen-level rounding differences | One calculation service; credits worked out cumulatively; randomised tests |
| Tax rules change | Rates and code lists are data; tax is stored as issued |
| Scope grows | Finish a phase's "finished when" check before starting the next |

## 11. Progress against the OfficeHub brief

The brief (`OfficeHub_Master_Development_Prompt.md`) numbers its own phases; they are not the phases above. Decisions taken: keep the name **ArcAndOffice**, keep **SQLite** for now, keep the cream / black / orange look shared with ArcAndLab Professionals.

| Brief phase | State |
|---|---|
| 1. Foundation: login, dashboard, navigation, DI, logging | Done, including Serilog file logging (daily files in the data folder's `Logs`, 14 kept) |
| 2. Shared business data: customers, suppliers, company settings, numbering | Done. Document numbering existed already (prefixes in Company Settings) |
| 3. Company Document Management | Done: upload, categories, search, open, download, metadata, permissions, protected categories, integrity checks, backup. Not built: an in-app PDF viewer (documents open in the default program) |
| 4. Quotation generator | Existed, then closed against the brief: project name and description, per-status counts on the dashboard, "converted to invoice" view, Print |
| 5. Invoice generator | Existed, then closed against the brief: invoice summary counts (issued, paid, unpaid, overdue, total invoiced), Download PDF and Print on each row. A quotation is shown as "converted" while it has a live invoice; the stored status stays Approved |
| 6. Account management: income, expenses, receivables, payables, reports | Done: overview, income (customer payments automatic, other income entered), expenses, supplier bills and payables, receivables, six reports to PDF / Excel, reversals instead of edits, attachments via Company Documents. Not built: adding your own categories, budgets, bank reconciliation, double-entry |
| 7. Security and finalisation | Done except as listed below: roles, lockout, idle lock, activity log for sign-ins, invoice issue/void, payments, financial entries, reversals, customer/product/supplier/settings changes and backups; verified backups, restore from the app, safety backup before an upgrade, no sample data on a real install, large-database timings (3000 quotations, 2500 invoices, 12 000 expenses: every list under a second), a first-run-to-journey test of the real dependency graph, version number, single-file publish script, CI workflow and [docs/DEPLOYMENT.md](DEPLOYMENT.md). **Not built:** PostgreSQL (needed for several PCs at once), a notifications bell, global search, dark theme, code signing, an installer |

Still different from the brief: the navy sidebar and blue accent are not used (cream / black / orange instead), and the database is SQLite on one PC, not PostgreSQL.
