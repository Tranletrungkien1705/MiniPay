namespace MiniPay.Models;

/// <summary>Quy tắc nhắc nợ quá hạn đa tầng (Stage 1..4).</summary>
public sealed class DunningRule
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public string RuleCode { get; set; } = "";
    public int StageNo { get; set; }
    public string StageLabel { get; set; } = "";
    public int MinOverdueDays { get; set; }
    public int? MaxOverdueDays { get; set; }
    public string Channel { get; set; } = "Email"; // Email | Zalo | Sms | Webhook
    public decimal LateFeePct { get; set; }
    public bool AutoPaymentLink { get; set; } = true;
    public string EscalateAction { get; set; } = "";
    public bool IsEnabled { get; set; } = true;
}

/// <summary>Nhật ký thực thi nhắc nợ, áp phí trễ hạn và phát hành PayLink.</summary>
public sealed class DunningExecutionLog
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public string RuleCode { get; set; } = "";
    public int StageNo { get; set; }
    public string InvoiceRef { get; set; } = "";
    public string MerchantName { get; set; } = "";
    public long PrincipalAmount { get; set; }
    public long LateFeeAmount { get; set; }
    public int DaysOverdue { get; set; }
    public string Channel { get; set; } = "Email";
    public string PaymentLinkUrl { get; set; } = "";
    public string Status { get; set; } = "Sent"; // Sent | Escalated | Settled
    public string Note { get; set; } = "";
    public DateTime ExecutedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Trạng thái tạm dừng nhắc nợ (Pause Dunning) cho từng hóa đơn / giao dịch quá hạn.</summary>
public sealed class DunningInvoicePause
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public long? PaymentIntentId { get; set; }
    public string InvoiceRef { get; set; } = "";
    public bool IsPaused { get; set; } = true;
    public string PauseReason { get; set; } = "";
    public string PausedBy { get; set; } = "";
    public DateTime PausedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ResumedAtUtc { get; set; }
}
