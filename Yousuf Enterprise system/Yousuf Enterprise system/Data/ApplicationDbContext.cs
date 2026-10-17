using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Yousuf_Enterprise_system.Models;

namespace Yousuf_Enterprise_system.Data;

public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options)
    {
    }

    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<Party> Parties => Set<Party>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<OwnedPurchase> OwnedPurchases => Set<OwnedPurchase>();
    public DbSet<ConsignmentReceipt> ConsignmentReceipts => Set<ConsignmentReceipt>();
    public DbSet<SalesInvoice> SalesInvoices => Set<SalesInvoice>();
    public DbSet<SalesInvoiceAllocation> SalesInvoiceAllocations => Set<SalesInvoiceAllocation>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<BackupLog> BackupLogs => Set<BackupLog>();
    public DbSet<BankAccount> BankAccounts => Set<BankAccount>();
    public DbSet<BankTransaction> BankTransactions => Set<BankTransaction>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<ExpenseType> ExpenseTypes => Set<ExpenseType>();
    public DbSet<DastiEntry> DastiEntries => Set<DastiEntry>();
    public DbSet<LoanReceived> LoansReceived => Set<LoanReceived>();
    public DbSet<LoanRepayment> LoanRepayments => Set<LoanRepayment>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<Party>().HasQueryFilter(p => !p.IsDeleted);
        builder.Entity<Product>().HasQueryFilter(p => !p.IsDeleted);
        builder.Entity<OwnedPurchase>()
            .HasOne(p => p.Vendor)
            .WithMany()
            .HasForeignKey(p => p.VendorId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<OwnedPurchase>()
            .HasOne(p => p.Product)
            .WithMany()
            .HasForeignKey(p => p.ProductId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<SalesInvoice>()
            .HasOne(s => s.Buyer)
            .WithMany()
            .HasForeignKey(s => s.BuyerId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<SalesInvoice>()
            .HasOne(s => s.Product)
            .WithMany()
            .HasForeignKey(s => s.ProductId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<SalesInvoice>()
            .HasOne(s => s.BankAccount)
            .WithMany()
            .HasForeignKey(s => s.BankAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<SalesInvoice>()
            .HasOne(s => s.Agent)
            .WithMany()
            .HasForeignKey(s => s.AgentId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<SalesInvoiceAllocation>()
            .HasOne(a => a.SalesInvoice)
            .WithMany(s => s.Allocations)
            .HasForeignKey(a => a.SalesInvoiceId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Entity<SalesInvoiceAllocation>()
            .HasOne(a => a.OwnedPurchase)
            .WithMany()
            .HasForeignKey(a => a.OwnedPurchaseId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<LedgerEntry>()
            .HasOne(v => v.Party)
            .WithMany()
            .HasForeignKey(v => v.PartyId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<LedgerEntry>()
            .HasOne(v => v.SalesInvoice)
            .WithMany()
            .HasForeignKey(v => v.SalesInvoiceId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<LedgerEntry>()
            .HasOne(v => v.OwnedPurchase)
            .WithMany()
            .HasForeignKey(v => v.OwnedPurchaseId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<LedgerEntry>()
            .HasOne(v => v.BankAccount)
            .WithMany()
            .HasForeignKey(v => v.BankAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<Expense>()
            .HasOne(e => e.BankAccount)
            .WithMany()
            .HasForeignKey(e => e.BankAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<Expense>()
            .HasOne(e => e.ExpenseType)
            .WithMany()
            .HasForeignKey(e => e.ExpenseTypeId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<ExpenseType>().HasIndex(t => t.Name).IsUnique();
        builder.Entity<LoanReceived>()
            .HasOne(l => l.Party)
            .WithMany()
            .HasForeignKey(l => l.PartyId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<LoanReceived>().HasIndex(l => l.LoanNumber).IsUnique();
        builder.Entity<LoanRepayment>()
            .HasOne(r => r.Party)
            .WithMany()
            .HasForeignKey(r => r.PartyId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<LoanRepayment>().HasIndex(r => r.RepaymentNumber).IsUnique();
        builder.Entity<AuditLog>().HasIndex(a => a.Timestamp);
        builder.Entity<BankTransaction>()
            .HasOne(t => t.BankAccount)
            .WithMany()
            .HasForeignKey(t => t.BankAccountId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<RolePermission>()
            .HasIndex(p => new { p.RoleId, p.Module })
            .IsUnique();
        builder.Entity<RolePermission>()
            .HasOne<Microsoft.AspNetCore.Identity.IdentityRole>()
            .WithMany()
            .HasForeignKey(p => p.RoleId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<OwnedPurchase>().Property(p => p.Quantity).HasPrecision(18, 4);
        builder.Entity<OwnedPurchase>().Property(p => p.GrossWeight).HasPrecision(18, 4);
        builder.Entity<SalesInvoice>().Property(i => i.GrossWeight).HasPrecision(18, 4);
        builder.Entity<Product>().Property(p => p.MinimumStockAlertQty).HasPrecision(18, 4);
        builder.Entity<SystemSetting>().Property(s => s.DefaultGstPercentage).HasPrecision(5, 2);
        builder.Entity<SystemSetting>().Property(s => s.BagWeightKg).HasPrecision(18, 4);
    }
}
