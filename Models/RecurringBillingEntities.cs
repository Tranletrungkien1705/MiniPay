namespace MiniPay.Models;

/// <summary>Gói cước định kỳ (Subscription Plan) dùng cho hóa đơn lặp lại.</summary>
public sealed class SubscriptionPlan
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public string PlanCode { get; set; } = "";
    public string PlanName { get; set; } = "";
    public string Description { get; set; } = "";
    public string IntervalUnit { get; set; } = "Monthly"; // Weekly | Monthly | Quarterly | Yearly
    public int IntervalCount { get; set; } = 1;
    public long AmountVnd { get; set; }
    public int TrialDays { get; set; }
    public bool AutoRenew { get; set; } = true;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Lịch thu phí / hợp đồng thuê bao định kỳ gắn với khách hàng.</summary>
public sealed class BillingSchedule
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public string ScheduleCode { get; set; } = "";
    public long? SubscriptionPlanId { get; set; }
    public string PlanCode { get; set; } = "";
    public string PlanName { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public string CustomerEmail { get; set; } = "";
    public string CustomerTaxCode { get; set; } = "";
    public long AmountVnd { get; set; }
    public string IntervalUnit { get; set; } = "Monthly"; // Weekly | Monthly | Quarterly | Yearly
    public int IntervalCount { get; set; } = 1;
    public int DayOfMonth { get; set; } = 1;
    public string Status { get; set; } = "Active"; // Active | Paused | Cancelled | PastDue
    public bool AutoRenew { get; set; } = true;
    public bool AutoIssuePaymentLink { get; set; } = true;
    public DateTime NextRunAtUtc { get; set; } = DateTime.UtcNow.AddDays(7);
    public DateTime? LastRunAtUtc { get; set; }
    public int TotalRunsCount { get; set; }
    public long TotalBilledVnd { get; set; }
    public string PauseReason { get; set; } = "";
    public DateTime? PausedAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Hóa đơn định kỳ được sinh tự động hoặc thủ công từ BillingSchedule.</summary>
public sealed class RecurringInvoice
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public long BillingScheduleId { get; set; }
    public string ScheduleCode { get; set; } = "";
    public string InvoiceCode { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public string PeriodLabel { get; set; } = "";
    public long AmountVnd { get; set; }
    public long VatAmountVnd { get; set; }
    public long TotalAmountVnd { get; set; }
    public long? PaymentIntentId { get; set; }
    public string PaymentTxnRef { get; set; } = "";
    public string PaymentLinkUrl { get; set; } = "";
    public string Status { get; set; } = "Issued"; // Issued | Paid | Overdue | Cancelled
    public DateTime IssuedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime DueAtUtc { get; set; } = DateTime.UtcNow.AddDays(7);
    public DateTime? PaidAtUtc { get; set; }
}

/// <summary>Lịch sử các đợt chạy phát hành hóa đơn định kỳ & gia hạn tự động.</summary>
public sealed class RecurringRunHistory
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public long? BillingScheduleId { get; set; }
    public string RunBatchCode { get; set; } = "";
    public string TriggerMode { get; set; } = "Manual"; // Manual | AutoWorker | SingleRun
    public int EvaluatedCount { get; set; }
    public int GeneratedCount { get; set; }
    public long TotalBilledVnd { get; set; }
    public string Status { get; set; } = "Success"; // Success | Partial | Skipped
    public string SummaryNote { get; set; } = "";
    public string ExecutedBy { get; set; } = "system";
    public DateTime ExecutedAtUtc { get; set; } = DateTime.UtcNow;
}
