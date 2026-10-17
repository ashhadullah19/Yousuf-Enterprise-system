using Microsoft.EntityFrameworkCore;
using Yousuf_Enterprise_system.Data;
using Yousuf_Enterprise_system.Models;

namespace Yousuf_Enterprise_system.Services;

// One party's consolidated loan account.
public class PartyLoanSummary
{
    public int PartyId { get; set; }
    public string PartyName { get; set; } = string.Empty;
    public string Contact { get; set; } = string.Empty;
    public decimal Principal { get; set; }
    public decimal Charges { get; set; }
    public decimal TotalPayable => Principal + Charges;
    public decimal Returned { get; set; }
    public decimal Outstanding => TotalPayable - Returned;
    public int LoanCount { get; set; }
    public int RepaymentCount { get; set; }
    public DateTime? NextDueDate { get; set; }
}

public class LoanLedgerLine
{
    public DateTime Date { get; set; }
    public bool IsLoan { get; set; }
    public int Id { get; set; }
    public string Reference { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public decimal Principal { get; set; }
    public decimal Charges { get; set; }
    public decimal Returned { get; set; }
    public decimal Balance { get; set; }
    public bool IsVoided { get; set; }
    public string? VoidNote { get; set; }
}

public class LoanDueItem
{
    public int PartyId { get; set; }
    public string PartyName { get; set; } = string.Empty;
    public string LoanNumber { get; set; } = string.Empty;
    public DateTime DueDate { get; set; }
    public decimal Remaining { get; set; }
}

public class LoanReportRow
{
    public LoanReceived Loan { get; set; } = null!;
    public string PartyName { get; set; } = string.Empty;
}

public class RepaymentReportRow
{
    public LoanRepayment Repayment { get; set; } = null!;
    public string PartyName { get; set; } = string.Empty;
    public decimal PayableBefore { get; set; }
    public decimal BalanceAfter { get; set; }
}

public class LoanDashboardData
{
    public decimal TotalPrincipal { get; set; }
    public decimal TotalCharges { get; set; }
    public decimal TotalPayable { get; set; }
    public decimal TotalReturned { get; set; }
    public decimal TotalOutstanding { get; set; }
    public List<PartyLoanSummary> Parties { get; set; } = new();
    public List<LoanDueItem> DueToday { get; set; } = new();
    public List<LoanDueItem> Overdue { get; set; } = new();
    public List<LoanDueItem> Upcoming { get; set; } = new();
}

public interface ILoanService
{
    Task<List<PartyLoanSummary>> GetSummariesAsync();
    Task<PartyLoanSummary?> GetSummaryAsync(int partyId);
    Task<List<LoanLedgerLine>> GetLedgerAsync(int partyId);
    Task<List<LoanReportRow>> GetLoanReportAsync(int? partyId, DateTime? from, DateTime? to);
    Task<List<RepaymentReportRow>> GetRepaymentReportAsync(int? partyId, DateTime? from, DateTime? to);
    Task<LoanDashboardData> GetDashboardAsync();
    Task<string?> CreateLoanAsync(LoanReceived loan, string? userName);
    Task<string?> CreateRepaymentAsync(LoanRepayment repayment, string? userName);
    Task<string?> VoidLoanAsync(int id, string? reason, string? userName);
    Task<string?> VoidRepaymentAsync(int id, string? reason, string? userName);
}

// Every figure here is recalculated from the saved loan and repayment rows on each call — no balance is
// stored anywhere, so the totals can't drift from the transactions behind them. Voided rows stay in the
// history but are left out of every total.
public class LoanService : ILoanService
{
    private const int LoanKind = 0;
    private const int RepaymentKind = 1;

    private readonly ApplicationDbContext _db;
    private readonly IDocumentNumberService _numbers;

    public LoanService(ApplicationDbContext db, IDocumentNumberService numbers)
    {
        _db = db;
        _numbers = numbers;
    }

    private sealed record PartyInfo(string Name, string Contact);

    // Same-day entries: loans count before repayments, so a repayment on the day a loan arrives is valid.
    private sealed record Event(DateTime Date, int Kind, int Id, decimal Payable, decimal Returned);

    private static Event ToEvent(LoanReceived l) => new(l.LoanDate.Date, LoanKind, l.Id, l.TotalPayable, 0m);
    private static Event ToEvent(LoanRepayment r) => new(r.PaymentDate.Date, RepaymentKind, r.Id, 0m, r.Amount);

    private static IEnumerable<Event> Sorted(IEnumerable<Event> events) =>
        events.OrderBy(e => e.Date).ThenBy(e => e.Kind).ThenBy(e => e.Id);

    private static decimal LowestRunningBalance(IEnumerable<Event> events)
    {
        decimal running = 0, lowest = 0;
        foreach (var e in Sorted(events))
        {
            running += e.Payable - e.Returned;
            lowest = Math.Min(lowest, running);
        }

        return lowest;
    }

    private async Task<Dictionary<int, PartyInfo>> PartyInfoAsync(IEnumerable<int> ids)
    {
        var idList = ids.Distinct().ToList();
        // Soft-deleted parties keep their loan history, so the lookup ignores the delete filter.
        return await _db.Parties.IgnoreQueryFilters().AsNoTracking()
            .Where(p => idList.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => new PartyInfo(p.FullName, p.PrimaryContact));
    }

    // Repayments aren't tied to a loan, but reminders still need to know which loans are unpaid. They are
    // applied to the loans due soonest first; this affects reminders only, never any balance.
    private static List<(LoanReceived Loan, decimal Remaining)> RemainingByLoan(IEnumerable<LoanReceived> loans, decimal returned)
    {
        var result = new List<(LoanReceived, decimal)>();
        var left = returned;
        foreach (var loan in loans.OrderBy(l => l.ExpectedReturnDate ?? DateTime.MaxValue).ThenBy(l => l.LoanDate).ThenBy(l => l.Id))
        {
            var applied = Math.Min(left, loan.TotalPayable);
            left -= applied;
            result.Add((loan, loan.TotalPayable - applied));
        }

        return result;
    }

    private async Task<(List<LoanReceived> Loans, List<LoanRepayment> Repayments)> LoadActiveAsync(int? partyId = null)
    {
        var loans = _db.LoansReceived.AsNoTracking().Where(l => !l.IsVoided);
        var repayments = _db.LoanRepayments.AsNoTracking().Where(r => !r.IsVoided);
        if (partyId.HasValue)
        {
            loans = loans.Where(l => l.PartyId == partyId.Value);
            repayments = repayments.Where(r => r.PartyId == partyId.Value);
        }

        return (await loans.ToListAsync(), await repayments.ToListAsync());
    }

    private static List<PartyLoanSummary> BuildSummaries(
        List<LoanReceived> loans, List<LoanRepayment> repayments, Dictionary<int, PartyInfo> info)
    {
        var loansByParty = loans.ToLookup(l => l.PartyId);
        var repaymentsByParty = repayments.ToLookup(r => r.PartyId);
        var partyIds = loansByParty.Select(g => g.Key).Union(repaymentsByParty.Select(g => g.Key));

        var summaries = new List<PartyLoanSummary>();
        foreach (var id in partyIds)
        {
            var partyLoans = loansByParty[id].ToList();
            var returned = repaymentsByParty[id].Sum(r => r.Amount);
            var known = info.GetValueOrDefault(id);
            var due = RemainingByLoan(partyLoans, returned)
                .Where(x => x.Remaining > 0 && x.Loan.ExpectedReturnDate.HasValue)
                .Select(x => x.Loan.ExpectedReturnDate!.Value.Date)
                .OrderBy(d => d)
                .Cast<DateTime?>()
                .FirstOrDefault();

            summaries.Add(new PartyLoanSummary
            {
                PartyId = id,
                PartyName = known?.Name ?? "Unknown",
                Contact = known?.Contact ?? "",
                Principal = partyLoans.Sum(l => l.Amount),
                Charges = partyLoans.Sum(l => l.Charges),
                Returned = returned,
                LoanCount = partyLoans.Count,
                RepaymentCount = repaymentsByParty[id].Count(),
                NextDueDate = due
            });
        }

        return summaries.OrderByDescending(s => s.Outstanding).ThenBy(s => s.PartyName).ToList();
    }

    public async Task<List<PartyLoanSummary>> GetSummariesAsync()
    {
        var (loans, repayments) = await LoadActiveAsync();
        var info = await PartyInfoAsync(loans.Select(l => l.PartyId).Union(repayments.Select(r => r.PartyId)));
        return BuildSummaries(loans, repayments, info);
    }

    public async Task<PartyLoanSummary?> GetSummaryAsync(int partyId)
    {
        var (loans, repayments) = await LoadActiveAsync(partyId);
        var info = await PartyInfoAsync(new[] { partyId });
        var summary = BuildSummaries(loans, repayments, info).FirstOrDefault();
        if (summary is not null)
        {
            return summary;
        }

        // A party with no activity yet still has a (zero) account.
        return info.TryGetValue(partyId, out var known)
            ? new PartyLoanSummary { PartyId = partyId, PartyName = known.Name, Contact = known.Contact }
            : null;
    }

    public async Task<List<LoanLedgerLine>> GetLedgerAsync(int partyId)
    {
        var loans = await _db.LoansReceived.AsNoTracking().Where(l => l.PartyId == partyId).ToListAsync();
        var repayments = await _db.LoanRepayments.AsNoTracking().Where(r => r.PartyId == partyId).ToListAsync();

        var rows = loans.Select(l => (Date: l.LoanDate.Date, Kind: LoanKind, l.Id, Loan: (LoanReceived?)l, Repayment: (LoanRepayment?)null))
            .Concat(repayments.Select(r => (Date: r.PaymentDate.Date, Kind: RepaymentKind, r.Id, Loan: (LoanReceived?)null, Repayment: (LoanRepayment?)r)))
            .OrderBy(x => x.Date).ThenBy(x => x.Kind).ThenBy(x => x.Id);

        var lines = new List<LoanLedgerLine>();
        decimal balance = 0;
        foreach (var row in rows)
        {
            if (row.Loan is { } loan)
            {
                if (!loan.IsVoided) balance += loan.TotalPayable;
                var details = new List<string>();
                if (!string.IsNullOrWhiteSpace(loan.Purpose)) details.Add(loan.Purpose!);
                if (loan.CommissionPercentage > 0) details.Add($"{loan.CommissionPercentage:0.##}% commission");
                if (loan.ExtraPayment > 0) details.Add("extra payment");
                if (loan.ExpectedReturnDate.HasValue) details.Add($"due {loan.ExpectedReturnDate:dd-MMM-yyyy}");
                lines.Add(new LoanLedgerLine
                {
                    Date = loan.LoanDate.Date,
                    IsLoan = true,
                    Id = loan.Id,
                    Reference = loan.LoanNumber,
                    Description = details.Count > 0 ? "Loan received — " + string.Join(", ", details) : "Loan received",
                    Principal = loan.Amount,
                    Charges = loan.Charges,
                    Balance = balance,
                    IsVoided = loan.IsVoided,
                    VoidNote = loan.IsVoided ? $"Voided {loan.VoidedAt:dd-MMM-yyyy} by {loan.VoidedBy}: {loan.VoidReason}" : null
                });
            }
            else if (row.Repayment is { } repayment)
            {
                if (!repayment.IsVoided) balance -= repayment.Amount;
                lines.Add(new LoanLedgerLine
                {
                    Date = repayment.PaymentDate.Date,
                    IsLoan = false,
                    Id = repayment.Id,
                    Reference = repayment.RepaymentNumber,
                    Description = string.IsNullOrWhiteSpace(repayment.Remarks) ? "Return payment" : "Return payment — " + repayment.Remarks,
                    Returned = repayment.Amount,
                    Balance = balance,
                    IsVoided = repayment.IsVoided,
                    VoidNote = repayment.IsVoided ? $"Voided {repayment.VoidedAt:dd-MMM-yyyy} by {repayment.VoidedBy}: {repayment.VoidReason}" : null
                });
            }
        }

        return lines;
    }

    public async Task<List<LoanReportRow>> GetLoanReportAsync(int? partyId, DateTime? from, DateTime? to)
    {
        var query = _db.LoansReceived.AsNoTracking().Where(l => !l.IsVoided);
        if (partyId.HasValue) query = query.Where(l => l.PartyId == partyId.Value);
        if (from.HasValue) query = query.Where(l => l.LoanDate >= from.Value.Date);
        if (to.HasValue) query = query.Where(l => l.LoanDate <= to.Value.Date);

        var loans = await query.OrderBy(l => l.LoanDate).ThenBy(l => l.Id).ToListAsync();
        var info = await PartyInfoAsync(loans.Select(l => l.PartyId));
        return loans.Select(l => new LoanReportRow
        {
            Loan = l,
            PartyName = info.GetValueOrDefault(l.PartyId)?.Name ?? "Unknown"
        }).ToList();
    }

    public async Task<List<RepaymentReportRow>> GetRepaymentReportAsync(int? partyId, DateTime? from, DateTime? to)
    {
        // Balances before/after each payment depend on the party's whole history, so that is loaded
        // unfiltered by date and only the resulting rows are cut down to the requested range.
        var (loans, repayments) = await LoadActiveAsync(partyId);
        var info = await PartyInfoAsync(loans.Select(l => l.PartyId).Union(repayments.Select(r => r.PartyId)));
        var repaymentById = repayments.ToDictionary(r => r.Id);

        var rows = new List<RepaymentReportRow>();
        foreach (var group in loans.Select(l => (l.PartyId, Event: ToEvent(l)))
                     .Concat(repayments.Select(r => (r.PartyId, Event: ToEvent(r))))
                     .GroupBy(x => x.PartyId))
        {
            decimal payable = 0, balance = 0;
            foreach (var e in Sorted(group.Select(x => x.Event)))
            {
                payable += e.Payable;
                balance += e.Payable - e.Returned;
                if (e.Kind != RepaymentKind) continue;

                var repayment = repaymentById[e.Id];
                rows.Add(new RepaymentReportRow
                {
                    Repayment = repayment,
                    PartyName = info.GetValueOrDefault(group.Key)?.Name ?? "Unknown",
                    PayableBefore = payable,
                    BalanceAfter = balance
                });
            }
        }

        return rows
            .Where(r => (!from.HasValue || r.Repayment.PaymentDate.Date >= from.Value.Date)
                     && (!to.HasValue || r.Repayment.PaymentDate.Date <= to.Value.Date))
            .OrderBy(r => r.Repayment.PaymentDate).ThenBy(r => r.Repayment.Id)
            .ToList();
    }

    public async Task<LoanDashboardData> GetDashboardAsync()
    {
        var today = DateTime.Today;
        var (loans, repayments) = await LoadActiveAsync();
        var info = await PartyInfoAsync(loans.Select(l => l.PartyId).Union(repayments.Select(r => r.PartyId)));
        var summaries = BuildSummaries(loans, repayments, info);

        var data = new LoanDashboardData
        {
            TotalPrincipal = summaries.Sum(s => s.Principal),
            TotalCharges = summaries.Sum(s => s.Charges),
            TotalPayable = summaries.Sum(s => s.TotalPayable),
            TotalReturned = summaries.Sum(s => s.Returned),
            TotalOutstanding = summaries.Sum(s => s.Outstanding),
            Parties = summaries.Where(s => s.Outstanding > 0).ToList()
        };

        var returnedByParty = repayments.GroupBy(r => r.PartyId).ToDictionary(g => g.Key, g => g.Sum(r => r.Amount));
        var due = new List<LoanDueItem>();
        foreach (var group in loans.GroupBy(l => l.PartyId))
        {
            foreach (var (loan, remaining) in RemainingByLoan(group, returnedByParty.GetValueOrDefault(group.Key)))
            {
                if (remaining <= 0 || !loan.ExpectedReturnDate.HasValue) continue;
                due.Add(new LoanDueItem
                {
                    PartyId = group.Key,
                    PartyName = info.GetValueOrDefault(group.Key)?.Name ?? "Unknown",
                    LoanNumber = loan.LoanNumber,
                    DueDate = loan.ExpectedReturnDate.Value.Date,
                    Remaining = remaining
                });
            }
        }

        data.Overdue = due.Where(d => d.DueDate < today).OrderBy(d => d.DueDate).ToList();
        data.DueToday = due.Where(d => d.DueDate == today).ToList();
        data.Upcoming = due.Where(d => d.DueDate > today).OrderBy(d => d.DueDate).Take(10).ToList();
        return data;
    }

    public async Task<string?> CreateLoanAsync(LoanReceived loan, string? userName)
    {
        var party = await _db.Parties.AsNoTracking().FirstOrDefaultAsync(p => p.Id == loan.PartyId);
        if (party is null) return "Select a valid party.";
        if (loan.LoanDate.Date > DateTime.Today) return "Loan date can't be in the future.";
        if (loan.ExpectedReturnDate.HasValue && loan.ExpectedReturnDate.Value.Date < loan.LoanDate.Date)
            return "Expected return date can't be before the loan date.";

        loan.LoanDate = loan.LoanDate.Date;
        loan.ExpectedReturnDate = loan.ExpectedReturnDate?.Date;
        loan.LoanNumber = await _numbers.NextAsync("LN", db => db.LoansReceived.Select(l => l.LoanNumber));
        loan.CreatedAt = DateTime.UtcNow;
        loan.CreatedBy = userName;
        loan.IsVoided = false;
        _db.LoansReceived.Add(loan);
        _db.AuditLogs.Add(new AuditLog
        {
            UserName = userName,
            Action = "LoanCreated",
            EntityType = nameof(LoanReceived),
            Reference = loan.LoanNumber,
            Details = $"{party.FullName}: principal {loan.Amount:N0}, commission {loan.CommissionPercentage:0.##}% ({loan.CommissionAmount:N0}), extra {loan.ExtraPayment:N0}, total payable {loan.TotalPayable:N0}, loan date {loan.LoanDate:dd-MMM-yyyy}"
        });
        await _db.SaveChangesAsync();
        return null;
    }

    public async Task<string?> CreateRepaymentAsync(LoanRepayment repayment, string? userName)
    {
        var party = await _db.Parties.AsNoTracking().FirstOrDefaultAsync(p => p.Id == repayment.PartyId);
        if (party is null) return "Select a valid party.";
        if (repayment.Amount <= 0) return "Return amount must be greater than 0.";
        if (repayment.PaymentDate.Date > DateTime.Today) return "Payment date can't be in the future.";

        var (loans, repayments) = await LoadActiveAsync(repayment.PartyId);
        var outstanding = loans.Sum(l => l.TotalPayable) - repayments.Sum(r => r.Amount);
        if (loans.Count == 0) return $"{party.FullName} has no loans on record, so there's nothing to return.";
        if (repayment.Amount > outstanding)
            return $"Return amount ({repayment.Amount:N0}) is more than the outstanding balance ({outstanding:N0}).";

        repayment.PaymentDate = repayment.PaymentDate.Date;
        var events = loans.Select(ToEvent).Concat(repayments.Select(ToEvent))
            .Append(new Event(repayment.PaymentDate, RepaymentKind, int.MaxValue, 0m, repayment.Amount));
        if (LowestRunningBalance(events) < 0)
            return $"On {repayment.PaymentDate:dd-MMM-yyyy} {party.FullName} didn't yet owe this much. Use a later payment date.";

        repayment.RepaymentNumber = await _numbers.NextAsync("LR", db => db.LoanRepayments.Select(r => r.RepaymentNumber));
        repayment.CreatedAt = DateTime.UtcNow;
        repayment.CreatedBy = userName;
        repayment.IsVoided = false;
        _db.LoanRepayments.Add(repayment);
        _db.AuditLogs.Add(new AuditLog
        {
            UserName = userName,
            Action = "RepaymentCreated",
            EntityType = nameof(LoanRepayment),
            Reference = repayment.RepaymentNumber,
            Details = $"{party.FullName}: returned {repayment.Amount:N0} on {repayment.PaymentDate:dd-MMM-yyyy}; outstanding {outstanding:N0} -> {outstanding - repayment.Amount:N0}"
        });
        await _db.SaveChangesAsync();
        return null;
    }

    public async Task<string?> VoidLoanAsync(int id, string? reason, string? userName)
    {
        reason = reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length < 3) return "Enter a reason for voiding (at least 3 characters).";
        if (reason.Length > 500) return "Reason can't be longer than 500 characters.";

        var loan = await _db.LoansReceived.FirstOrDefaultAsync(l => l.Id == id);
        if (loan is null) return "Loan not found.";
        if (loan.IsVoided) return "This loan is already voided.";

        var (loans, repayments) = await LoadActiveAsync(loan.PartyId);
        var remaining = loans.Where(l => l.Id != id).Select(ToEvent).Concat(repayments.Select(ToEvent));
        if (LowestRunningBalance(remaining) < 0)
            return "Voiding this loan would leave the party's repayments higher than what they are owed. Void the related repayments first.";

        loan.IsVoided = true;
        loan.VoidedAt = DateTime.UtcNow;
        loan.VoidedBy = userName;
        loan.VoidReason = reason;
        _db.AuditLogs.Add(new AuditLog
        {
            UserName = userName,
            Action = "LoanVoided",
            EntityType = nameof(LoanReceived),
            EntityId = loan.Id,
            Reference = loan.LoanNumber,
            Details = $"Voided loan of {loan.Amount:N0} (total payable {loan.TotalPayable:N0}) dated {loan.LoanDate:dd-MMM-yyyy}. Reason: {reason}"
        });
        await _db.SaveChangesAsync();
        return null;
    }

    public async Task<string?> VoidRepaymentAsync(int id, string? reason, string? userName)
    {
        reason = reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length < 3) return "Enter a reason for voiding (at least 3 characters).";
        if (reason.Length > 500) return "Reason can't be longer than 500 characters.";

        var repayment = await _db.LoanRepayments.FirstOrDefaultAsync(r => r.Id == id);
        if (repayment is null) return "Repayment not found.";
        if (repayment.IsVoided) return "This repayment is already voided.";

        repayment.IsVoided = true;
        repayment.VoidedAt = DateTime.UtcNow;
        repayment.VoidedBy = userName;
        repayment.VoidReason = reason;
        _db.AuditLogs.Add(new AuditLog
        {
            UserName = userName,
            Action = "RepaymentVoided",
            EntityType = nameof(LoanRepayment),
            EntityId = repayment.Id,
            Reference = repayment.RepaymentNumber,
            Details = $"Voided return payment of {repayment.Amount:N0} dated {repayment.PaymentDate:dd-MMM-yyyy}. Reason: {reason}"
        });
        await _db.SaveChangesAsync();
        return null;
    }
}
