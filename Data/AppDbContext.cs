using Microsoft.EntityFrameworkCore;
using MiniPay.Models;

namespace MiniPay.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> opt) : DbContext(opt)
{
    public DbSet<Org> Orgs => Set<Org>();
    public DbSet<PaymentIntent> Payments => Set<PaymentIntent>();
    public DbSet<ReconcileBatch> ReconcileBatches => Set<ReconcileBatch>();
    public DbSet<ReconcileDetail> ReconcileDetails => Set<ReconcileDetail>();

    public DbSet<BankAccount> BankAccounts => Set<BankAccount>();
    public DbSet<PaymentChannelConfig> PaymentChannelConfigs => Set<PaymentChannelConfig>();
    public DbSet<FeeSchedule> FeeSchedules => Set<FeeSchedule>();
    public DbSet<SettlementSchedule> SettlementSchedules => Set<SettlementSchedule>();
    public DbSet<BankCatalogParser> BankCatalogAndParsers => Set<BankCatalogParser>();
    public DbSet<ReasonCode> ReasonCodes => Set<ReasonCode>();
    public DbSet<RiskRule> RiskRules => Set<RiskRule>();

    public DbSet<RefundRequest> RefundRequests => Set<RefundRequest>();
    public DbSet<ChargebackCase> ChargebackCases => Set<ChargebackCase>();
    public DbSet<LedgerAccount> LedgerAccounts => Set<LedgerAccount>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<SettlementBatch> SettlementBatches => Set<SettlementBatch>();
    public DbSet<PayoutOrder> PayoutOrders => Set<PayoutOrder>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<SplitPayoutRule> SplitPayoutRules => Set<SplitPayoutRule>();
    public DbSet<SplitDisbursement> SplitDisbursements => Set<SplitDisbursement>();
    public DbSet<RollingReserveHold> RollingReserveHolds => Set<RollingReserveHold>();
    public DbSet<OutboundWebhookLog> OutboundWebhookLogs => Set<OutboundWebhookLog>();
    public DbSet<BankFeeAuditItem> BankFeeAuditItems => Set<BankFeeAuditItem>();
    public DbSet<ChargebackEvidence> ChargebackEvidences => Set<ChargebackEvidence>();
    public DbSet<DunningRule> DunningRules => Set<DunningRule>();
    public DbSet<DunningExecutionLog> DunningExecutionLogs => Set<DunningExecutionLog>();
    public DbSet<DunningInvoicePause> DunningInvoicePauses => Set<DunningInvoicePause>();

    public DbSet<SubscriptionPlan> SubscriptionPlans => Set<SubscriptionPlan>();
    public DbSet<BillingSchedule> BillingSchedules => Set<BillingSchedule>();
    public DbSet<RecurringInvoice> RecurringInvoices => Set<RecurringInvoice>();
    public DbSet<RecurringRunHistory> RecurringRunHistories => Set<RecurringRunHistory>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Org>().HasIndex(x => x.ApiKey).IsUnique();
        b.Entity<Org>().Property(x => x.KybStatus).HasConversion<int>();
        b.Entity<Org>().Property(x => x.RiskTier).HasConversion<int>();

        b.Entity<PaymentIntent>().HasIndex(x => x.TxnRef).IsUnique();
        b.Entity<PaymentIntent>().HasIndex(x => new { x.OrgId, x.IdempotencyKey });
        b.Entity<PaymentIntent>().Property(x => x.Status).HasConversion<int>();

        b.Entity<ReconcileBatch>().HasIndex(x => new { x.OrgId, x.BatchCode }).IsUnique();
        b.Entity<ReconcileBatch>().Property(x => x.Status).HasConversion<int>();
        b.Entity<ReconcileBatch>()
            .HasMany(x => x.Details)
            .WithOne()
            .HasForeignKey(d => d.BatchId)
            .OnDelete(DeleteBehavior.Cascade);

        b.Entity<ReconcileDetail>().Property(x => x.MatchStatus).HasConversion<int>();
        b.Entity<ReconcileDetail>().HasIndex(x => x.BatchId);
        b.Entity<ReconcileDetail>().HasIndex(x => new { x.OrgId, x.TxnRef });

        b.Entity<BankAccount>().HasIndex(x => x.AccountCode).IsUnique();
        b.Entity<PaymentChannelConfig>().HasIndex(x => x.ConfigCode).IsUnique();
        b.Entity<FeeSchedule>().HasIndex(x => x.FeeCode).IsUnique();
        b.Entity<SettlementSchedule>().HasIndex(x => x.ScheduleCode).IsUnique();
        b.Entity<BankCatalogParser>().HasIndex(x => x.BankCode).IsUnique();
        b.Entity<ReasonCode>().HasIndex(x => x.Code).IsUnique();
        b.Entity<RiskRule>().HasIndex(x => x.RuleCode).IsUnique();

        b.Entity<RefundRequest>().HasIndex(x => x.RefundCode).IsUnique();
        b.Entity<RefundRequest>().Property(x => x.Status).HasConversion<int>();

        b.Entity<ChargebackCase>().HasIndex(x => x.CaseCode).IsUnique();
        b.Entity<ChargebackCase>().Property(x => x.Status).HasConversion<int>();

        b.Entity<LedgerAccount>().HasIndex(x => x.AccountNo).IsUnique();
        b.Entity<LedgerAccount>().Property(x => x.BucketType).HasConversion<int>();
        b.Entity<LedgerEntry>().HasIndex(x => x.JournalBatchId);

        b.Entity<SettlementBatch>().HasIndex(x => x.SettlementCode).IsUnique();
        b.Entity<SettlementBatch>().Property(x => x.Status).HasConversion<int>();

        b.Entity<PayoutOrder>().HasIndex(x => x.PayoutCode).IsUnique();
        b.Entity<PayoutOrder>().Property(x => x.Status).HasConversion<int>();

        b.Entity<SplitPayoutRule>().HasIndex(x => x.RuleCode).IsUnique();
        b.Entity<SplitDisbursement>().HasIndex(x => x.SplitBatchCode).IsUnique();
        b.Entity<RollingReserveHold>().HasIndex(x => x.HoldCode).IsUnique();
        b.Entity<OutboundWebhookLog>().HasIndex(x => x.EventCode).IsUnique();
        b.Entity<BankFeeAuditItem>().HasIndex(x => x.AuditCode).IsUnique();
        b.Entity<ChargebackEvidence>().HasIndex(x => x.EvidenceCode).IsUnique();

        b.Entity<DunningRule>().HasIndex(x => new { x.OrgId, x.RuleCode }).IsUnique();
        b.Entity<DunningRule>().HasIndex(x => new { x.OrgId, x.StageNo });
        b.Entity<DunningExecutionLog>().HasIndex(x => new { x.OrgId, x.InvoiceRef, x.StageNo });
        b.Entity<DunningExecutionLog>().HasIndex(x => new { x.OrgId, x.ExecutedAtUtc });
        b.Entity<DunningInvoicePause>().HasIndex(x => new { x.OrgId, x.InvoiceRef }).IsUnique();

        b.Entity<SubscriptionPlan>().HasIndex(x => new { x.OrgId, x.PlanCode }).IsUnique();
        b.Entity<BillingSchedule>().HasIndex(x => new { x.OrgId, x.ScheduleCode }).IsUnique();
        b.Entity<BillingSchedule>().HasIndex(x => new { x.OrgId, x.Status, x.NextRunAtUtc });
        b.Entity<RecurringInvoice>().HasIndex(x => new { x.OrgId, x.InvoiceCode }).IsUnique();
        b.Entity<RecurringInvoice>().HasIndex(x => new { x.OrgId, x.BillingScheduleId });
        b.Entity<RecurringRunHistory>().HasIndex(x => new { x.OrgId, x.ExecutedAtUtc });

        // Chặn thu, hoàn, chi hai lần khi hai yêu cầu chạy cùng lúc.
        b.Entity<PaymentIntent>().Property(x => x.Status).IsConcurrencyToken();
        b.Entity<PaymentIntent>().Property(x => x.SettlementBatchId).IsConcurrencyToken();
        b.Entity<PaymentIntent>().Property(x => x.RefundedAmount).IsConcurrencyToken();
        b.Entity<RefundRequest>().Property(x => x.Status).IsConcurrencyToken();
        b.Entity<ChargebackCase>().Property(x => x.Status).IsConcurrencyToken();
        b.Entity<SettlementBatch>().Property(x => x.Status).IsConcurrencyToken();
        b.Entity<RollingReserveHold>().Property(x => x.Status).IsConcurrencyToken();
        b.Entity<DunningExecutionLog>().Property(x => x.Status).IsConcurrencyToken();
        b.Entity<LedgerAccount>().Property(x => x.Balance).IsConcurrencyToken();
    }
}
