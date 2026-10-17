using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Yousuf_Enterprise_system.Data;
using Yousuf_Enterprise_system.Extensions;
using Yousuf_Enterprise_system.Models;
using Yousuf_Enterprise_system.Services;
using Yousuf_Enterprise_system.ViewModels;

namespace Yousuf_Enterprise_system.Controllers;

[Authorize]
[ModulePermission(Modules.Loans)]
public class LoansController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly ILoanService _loans;

    public LoansController(ApplicationDbContext db, ILoanService loans)
    {
        _db = db;
        _loans = loans;
    }

    // ---------- Consolidated accounts ----------

    public async Task<IActionResult> Index(string? q)
    {
        var summaries = await _loans.GetSummariesAsync();
        if (!string.IsNullOrWhiteSpace(q))
        {
            summaries = summaries.Where(s => s.PartyName.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        ViewBag.Query = q;
        return View(summaries);
    }

    public async Task<IActionResult> Ledger(int partyId)
    {
        var summary = await _loans.GetSummaryAsync(partyId);
        if (summary is null)
        {
            return NotFound();
        }

        ViewBag.Summary = summary;
        return View(await _loans.GetLedgerAsync(partyId));
    }

    public async Task<IActionResult> LedgerExport(int partyId, string format)
    {
        var summary = await _loans.GetSummaryAsync(partyId);
        if (summary is null)
        {
            return NotFound();
        }

        var lines = await _loans.GetLedgerAsync(partyId);
        var report = new TabularReport
        {
            Title = "Party Loan Ledger",
            FileStem = $"LoanLedger_{SafeName(summary.PartyName)}",
            Subtitles =
            {
                string.IsNullOrWhiteSpace(summary.Contact) ? summary.PartyName : $"{summary.PartyName} · {summary.Contact}",
                $"Principal {summary.Principal:N0} · Commission/Extra {summary.Charges:N0} · Payable {summary.TotalPayable:N0} · Returned {summary.Returned:N0} · Outstanding {summary.Outstanding:N0}"
            },
            Headers = { "Date", "Type", "Reference", "Description", "Principal", "Commission / Extra", "Returned", "Balance" },
            Rows = lines.Select(l => new object?[]
            {
                l.Date,
                l.IsLoan ? "Loan received" : "Return payment",
                l.Reference,
                l.IsVoided ? l.Description + " (VOIDED)" : l.Description,
                l.IsLoan ? l.Principal : null,
                l.IsLoan ? l.Charges : null,
                l.IsLoan ? null : l.Returned,
                l.Balance
            }).ToList()
        };
        return ExportOrNotFound(report, format);
    }

    [HttpGet]
    public async Task<IActionResult> PartyBalance(int partyId)
    {
        var summary = await _loans.GetSummaryAsync(partyId);
        if (summary is null)
        {
            return NotFound();
        }

        return Json(new { payable = summary.TotalPayable, returned = summary.Returned, outstanding = summary.Outstanding });
    }

    // ---------- Loan received ----------

    public async Task<IActionResult> Create(int? partyId)
    {
        await FillPartiesAsync();
        return View("LoanForm", new LoanReceived { PartyId = partyId ?? 0 });
    }

    [ModulePermission(Modules.Loans, edit: true)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create([Bind("PartyId,LoanDate,Amount,CommissionPercentage,ExtraPayment,Purpose,ExpectedReturnDate,Remarks")] LoanReceived loan)
    {
        ModelState.Remove(nameof(LoanReceived.LoanNumber));
        if (ModelState.IsValid)
        {
            var error = await _loans.CreateLoanAsync(loan, User.Identity?.Name);
            if (error is null)
            {
                TempData["Message"] = $"Loan {loan.LoanNumber} recorded.";
                return RedirectToAction(nameof(Ledger), new { partyId = loan.PartyId });
            }

            ModelState.AddModelError(string.Empty, error);
        }

        await FillPartiesAsync();
        return View("LoanForm", loan);
    }

    // ---------- Return payment ----------

    public async Task<IActionResult> Return(int? partyId)
    {
        await FillPartiesAsync();
        return View("ReturnForm", new LoanRepayment { PartyId = partyId ?? 0 });
    }

    [ModulePermission(Modules.Loans, edit: true)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Return([Bind("PartyId,PaymentDate,Amount,Remarks")] LoanRepayment repayment)
    {
        ModelState.Remove(nameof(LoanRepayment.RepaymentNumber));
        if (ModelState.IsValid)
        {
            var error = await _loans.CreateRepaymentAsync(repayment, User.Identity?.Name);
            if (error is null)
            {
                TempData["Message"] = $"Return payment {repayment.RepaymentNumber} recorded.";
                return RedirectToAction(nameof(Ledger), new { partyId = repayment.PartyId });
            }

            ModelState.AddModelError(string.Empty, error);
        }

        await FillPartiesAsync();
        return View("ReturnForm", repayment);
    }

    // ---------- Corrections (Super Admin, reason required, audit-logged) ----------

    [Authorize(Roles = AppRoles.SuperAdmin)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> VoidLoan(int id, string? reason)
    {
        var partyId = await _db.LoansReceived.Where(l => l.Id == id).Select(l => (int?)l.PartyId).FirstOrDefaultAsync();
        if (partyId is null)
        {
            return NotFound();
        }

        var error = await _loans.VoidLoanAsync(id, reason, User.Identity?.Name);
        if (error is null) TempData["Message"] = "Loan voided and recorded in the audit log.";
        else TempData["Error"] = error;
        return RedirectToAction(nameof(Ledger), new { partyId });
    }

    [Authorize(Roles = AppRoles.SuperAdmin)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> VoidRepayment(int id, string? reason)
    {
        var partyId = await _db.LoanRepayments.Where(r => r.Id == id).Select(r => (int?)r.PartyId).FirstOrDefaultAsync();
        if (partyId is null)
        {
            return NotFound();
        }

        var error = await _loans.VoidRepaymentAsync(id, reason, User.Identity?.Name);
        if (error is null) TempData["Message"] = "Return payment voided and recorded in the audit log.";
        else TempData["Error"] = error;
        return RedirectToAction(nameof(Ledger), new { partyId });
    }

    [Authorize(Roles = AppRoles.SuperAdmin)]
    public async Task<IActionResult> AuditLog(int page = 1, int pageSize = 25)
    {
        return View(await _db.AuditLogs.AsNoTracking()
            .OrderByDescending(a => a.Timestamp).ThenByDescending(a => a.Id)
            .ToPagedResultAsync(page, pageSize));
    }

    // ---------- Reports ----------

    public async Task<IActionResult> LoanReceivedReport(int? partyId, DateTime? from, DateTime? to, string? format)
    {
        (from, to) = OrderRange(from, to);
        var rows = await _loans.GetLoanReportAsync(partyId, from, to);
        var report = new TabularReport
        {
            Title = "Loan Received Report",
            FileStem = "LoanReceivedReport",
            Subtitles = await SubtitlesAsync(partyId, from, to, "Filtered by loan date"),
            Headers = { "Loan Date", "Loan #", "Party", "Principal Amount", "Commission / Extra Payment", "Total Payable", "Expected Return Date" },
            Rows = rows.Select(r => new object?[]
            {
                r.Loan.LoanDate.Date, r.Loan.LoanNumber, r.PartyName, r.Loan.Amount, r.Loan.Charges, r.Loan.TotalPayable, r.Loan.ExpectedReturnDate?.Date
            }).ToList(),
            Totals = rows.Count == 0 ? null : new object?[]
            {
                "Total", null, null, rows.Sum(r => r.Loan.Amount), rows.Sum(r => r.Loan.Charges), rows.Sum(r => r.Loan.TotalPayable), null
            }
        };
        return await ReportResultAsync(report, "received", partyId, from, to, format);
    }

    public async Task<IActionResult> ReturnPaymentReport(int? partyId, DateTime? from, DateTime? to, string? format)
    {
        (from, to) = OrderRange(from, to);
        var rows = await _loans.GetRepaymentReportAsync(partyId, from, to);
        var report = new TabularReport
        {
            Title = "Return Payment Report",
            FileStem = "ReturnPaymentReport",
            Subtitles = await SubtitlesAsync(partyId, from, to, "Filtered by payment date"),
            Headers = { "Payment Date", "Payment #", "Party", "Total Payable Before Payment", "Repayment Amount", "Outstanding Balance After Payment", "Remarks" },
            Rows = rows.Select(r => new object?[]
            {
                r.Repayment.PaymentDate.Date, r.Repayment.RepaymentNumber, r.PartyName, r.PayableBefore, r.Repayment.Amount, r.BalanceAfter, r.Repayment.Remarks
            }).ToList(),
            Totals = rows.Count == 0 ? null : new object?[]
            {
                "Total", null, null, null, rows.Sum(r => r.Repayment.Amount), null, null
            }
        };
        return await ReportResultAsync(report, "returns", partyId, from, to, format);
    }

    // ---------- helpers ----------

    private async Task<IActionResult> ReportResultAsync(TabularReport report, string kind, int? partyId, DateTime? from, DateTime? to, string? format)
    {
        if (!string.IsNullOrWhiteSpace(format))
        {
            return ExportOrNotFound(report, format);
        }

        await FillPartiesAsync(partyId);
        ViewBag.Kind = kind;
        ViewBag.PartyId = partyId;
        ViewBag.From = from?.ToString("yyyy-MM-dd");
        ViewBag.To = to?.ToString("yyyy-MM-dd");
        return View("Report", report);
    }

    private IActionResult ExportOrNotFound(TabularReport report, string? format)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd");
        switch (format?.ToLowerInvariant())
        {
            case "csv":
                return File(TabularReportExporter.ToCsv(report), TabularReportExporter.CsvType, $"{report.FileStem}_{stamp}.csv");
            case "xlsx":
                return File(TabularReportExporter.ToXlsx(report), TabularReportExporter.XlsxType, $"{report.FileStem}_{stamp}.xlsx");
            case "pdf":
                var settings = _db.SystemSettings.AsNoTracking().First();
                return File(TabularReportExporter.ToPdf(report, settings), TabularReportExporter.PdfType, $"{report.FileStem}_{stamp}.pdf");
            default:
                return BadRequest("Format must be csv, xlsx or pdf.");
        }
    }

    private async Task<List<string>> SubtitlesAsync(int? partyId, DateTime? from, DateTime? to, string basis)
    {
        var range = from.HasValue || to.HasValue
            ? $"Period: {(from.HasValue ? from.Value.ToString("dd-MMM-yyyy") : "Start")} to {(to.HasValue ? to.Value.ToString("dd-MMM-yyyy") : "Today")}"
            : "Period: All time";
        var party = partyId.HasValue
            ? await _db.Parties.IgnoreQueryFilters().AsNoTracking().Where(p => p.Id == partyId.Value).Select(p => p.FullName).FirstOrDefaultAsync()
            : null;
        return new List<string> { range + $" ({basis})", $"Party: {party ?? "All parties"}" };
    }

    private static (DateTime? From, DateTime? To) OrderRange(DateTime? from, DateTime? to) =>
        from.HasValue && to.HasValue && from > to ? (to, from) : (from, to);

    private static string SafeName(string name) =>
        string.Concat(name.Select(c => char.IsLetterOrDigit(c) ? c : '_'));

    private async Task FillPartiesAsync(int? selected = null)
    {
        ViewBag.Parties = new SelectList(
            await _db.Parties.AsNoTracking().OrderBy(p => p.FullName).ToListAsync(),
            "Id", "FullName", selected);
    }
}
