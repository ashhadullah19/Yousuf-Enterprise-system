using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Yousuf_Enterprise_system.Models;

// A loan received from a party. Each one is kept as its own row, but all of a party's loans roll up
// into one consolidated account (see LoanService). Financial fields are never edited after saving —
// a mistake is corrected by voiding the row (Super Admin, with a reason, audit-logged) and re-entering it.
public class LoanReceived
{
    public int Id { get; set; }

    [Required, StringLength(50), Display(Name = "Loan Number")]
    public string LoanNumber { get; set; } = string.Empty;

    [Range(1, int.MaxValue, ErrorMessage = "Party is required."), Display(Name = "Party")]
    public int PartyId { get; set; }
    public Party? Party { get; set; }

    [Display(Name = "Loan Date"), DataType(DataType.Date)]
    public DateTime LoanDate { get; set; } = DateTime.Today;

    [Range(0.01, 100000000000, ErrorMessage = "Loan amount must be greater than 0."), Column(TypeName = "decimal(18,2)"), Display(Name = "Loan Amount")]
    public decimal Amount { get; set; }

    [Range(0, 100, ErrorMessage = "Commission must be between 0 and 100%."), Column(TypeName = "decimal(5,2)"), Display(Name = "Commission %")]
    public decimal CommissionPercentage { get; set; }

    [Range(0, 100000000000, ErrorMessage = "Extra payment can't be negative."), Column(TypeName = "decimal(18,2)"), Display(Name = "Extra Payment")]
    public decimal ExtraPayment { get; set; }

    [StringLength(500), Display(Name = "Loan Purpose / Details")]
    public string? Purpose { get; set; }

    [Display(Name = "Expected Return Date"), DataType(DataType.Date)]
    public DateTime? ExpectedReturnDate { get; set; }

    [StringLength(1000)]
    public string? Remarks { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [StringLength(256)]
    public string? CreatedBy { get; set; }

    public bool IsVoided { get; set; }
    public DateTime? VoidedAt { get; set; }

    [StringLength(256)]
    public string? VoidedBy { get; set; }

    [StringLength(500)]
    public string? VoidReason { get; set; }

    // Always derived from the saved principal and percentage, so it can't drift out of step with them.
    [NotMapped]
    public decimal CommissionAmount => Math.Round(Amount * CommissionPercentage / 100m, 2);

    [NotMapped]
    public decimal Charges => CommissionAmount + ExtraPayment;

    [NotMapped]
    public decimal TotalPayable => Amount + Charges;
}

// Money handed back to a party. Applies to the party's consolidated balance, never to one specific loan.
public class LoanRepayment
{
    public int Id { get; set; }

    [Required, StringLength(50), Display(Name = "Repayment Number")]
    public string RepaymentNumber { get; set; } = string.Empty;

    [Range(1, int.MaxValue, ErrorMessage = "Party is required."), Display(Name = "Party")]
    public int PartyId { get; set; }
    public Party? Party { get; set; }

    [Display(Name = "Payment Date"), DataType(DataType.Date)]
    public DateTime PaymentDate { get; set; } = DateTime.Today;

    [Range(0.01, 100000000000, ErrorMessage = "Return amount must be greater than 0."), Column(TypeName = "decimal(18,2)"), Display(Name = "Return Payment Amount")]
    public decimal Amount { get; set; }

    [StringLength(1000)]
    public string? Remarks { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [StringLength(256)]
    public string? CreatedBy { get; set; }

    public bool IsVoided { get; set; }
    public DateTime? VoidedAt { get; set; }

    [StringLength(256)]
    public string? VoidedBy { get; set; }

    [StringLength(500)]
    public string? VoidReason { get; set; }
}

// Append-only record of who did what to the loan books.
public class AuditLog
{
    public int Id { get; set; }

    public DateTime Timestamp { get; set; } = DateTime.UtcNow;

    [StringLength(256)]
    public string? UserName { get; set; }

    [Required, StringLength(50)]
    public string Action { get; set; } = string.Empty;

    [Required, StringLength(50)]
    public string EntityType { get; set; } = string.Empty;

    public int? EntityId { get; set; }

    [StringLength(100)]
    public string? Reference { get; set; }

    [StringLength(1000)]
    public string? Details { get; set; }
}
