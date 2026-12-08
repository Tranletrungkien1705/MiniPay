namespace MiniPay.Models;

public enum KybStatus { Pending = 0, Verified = 1, Suspended = 2, Rejected = 3 }
public enum RiskTier { Low = 0, Medium = 1, High = 2 }

/// <summary>Tổ chức / Merchant tenant. Mỗi org có ApiKey và cấu hình KYB/Settlement riêng.</summary>
public sealed class Org
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    // Enterprise KYB & Risk fields
    public string MerchantCode { get; set; } = "";
    public string LegalName { get; set; } = "";
    public string TradeName { get; set; } = "";
    public string TaxCode { get; set; } = "";
    public string BusinessLicenseNo { get; set; } = "";
    public string MccCode { get; set; } = "5999";
    public string RepresentativeName { get; set; } = "";
    public string RepresentativeIdNo { get; set; } = "";
    public KybStatus KybStatus { get; set; } = KybStatus.Verified;
    public RiskTier RiskTier { get; set; } = RiskTier.Low;
    public long? SettlementScheduleId { get; set; }
    public decimal RollingReservePercent { get; set; } = 0m;
    public int ReserveHoldDays { get; set; } = 30;
    public long DailyPayInLimit { get; set; } = 2_000_000_000;
    public long DailyPayoutLimit { get; set; } = 1_000_000_000;
    public string? WebhookUrl { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime? UpdatedAt { get; set; }
}

public enum PayStatus
{
    Pending = 0,
    Paid = 1,
    Failed = 2,
    Refunded = 3,
    Initiated = 4,
    Authorized = 5,
    SettledToBank = 6,
    Expired = 7,
    Cancelled = 8,
    PartialPaid = 9,
    PartiallyRefunded = 10,
    Disputed = 11,
    ChargebackLost = 12
}

public enum ReconcileStatus { Pending = 0, Completed = 1, Discrepant = 2 }

public enum MatchStatus { Pending = 0, Matched = 1, AmountMismatch = 2, NotFound = 3 }

public enum RefundStatus { Requested = 0, Approved = 1, Refunded = 2, Rejected = 3, Failed = 4 }

public enum ChargebackStatus { Opened = 0, EvidenceRequested = 1, SubmittedToIssuer = 2, Won = 3, Lost = 4 }

public enum SettlementBatchStatus { Open = 0, CutOffLocked = 1, PendingReview = 2, Approved = 3, PayoutInitiated = 4, Settled = 5, Failed = 6 }

public enum PayoutStatus { Queued = 0, PendingMakerChecker = 1, Approved = 2, SentToBank = 3, Succeeded = 4, Failed = 5, Reversed = 6 }

public enum LedgerBucket
{
    PendingUnreconciled = 0,
    Available = 1,
    RollingReserve = 2,
    DisputeHold = 3,
    RefundHold = 4,
    PayoutInTransit = 5,
    EscrowAsset = 6,
    PlatformFeeRevenue = 7,
    Suspense = 8
}

/// <summary>Ý định thanh toán (Payment Intent) — theo máy trạng thái Initiated/Pending -> Authorized -> Paid -> SettledToBank.</summary>
public sealed class PaymentIntent
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public string TxnRef { get; set; } = "";
    public string OrderId { get; set; } = "";
    public long Amount { get; set; }
    public string OrderInfo { get; set; } = "";
    public string Provider { get; set; } = "vnpay";
    public PayStatus Status { get; set; } = PayStatus.Pending;
    public string? ResponseCode { get; set; }
    public string? BankCode { get; set; }
    public string? VnpTransactionNo { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? PaidAt { get; set; }
    public DateTime? RefundedAt { get; set; }
    public string? RefundReason { get; set; }

    // Enterprise Pay-in & Settlement fields
    public string? IdempotencyKey { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime? AuthorizedAt { get; set; }
    public DateTime? SettledAt { get; set; }
    public long ReceivedAmount { get; set; }
    public long RefundedAmount { get; set; }
    public long PlatformFeeAmount { get; set; }
    public long VatOnFeeAmount { get; set; }
    public long NetAmount { get; set; }
    public string? VietQrPayload { get; set; }
    public bool IsReconciled { get; set; }
    public long? ReconciledBatchId { get; set; }
    public long? SettlementBatchId { get; set; }
}

/// <summary>Đợt đối soát sao kê ngân hàng (Reconcile Batch).</summary>
public sealed class ReconcileBatch
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public string BatchCode { get; set; } = "";
    public string BankCode { get; set; } = "";
    public string? AccountNo { get; set; }
    public DateTime StatementDate { get; set; } = DateTime.Today;
    public int TotalRecords { get; set; }
    public int MatchedCount { get; set; }
    public int MismatchedCount { get; set; }
    public int UnmatchedCount { get; set; }
    public long TotalAmount { get; set; }
    public long MatchedAmount { get; set; }
    public ReconcileStatus Status { get; set; } = ReconcileStatus.Pending;
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? CompletedAt { get; set; }

    public string SourceType { get; set; } = "JSON";
    public string? FileName { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }

    public List<ReconcileDetail> Details { get; set; } = [];
}

/// <summary>Chi tiết dòng sao kê đối soát.</summary>
public sealed class ReconcileDetail
{
    public long Id { get; set; }
    public long BatchId { get; set; }
    public Guid OrgId { get; set; }
    public string BankTxnNo { get; set; } = "";
    public string? TxnRef { get; set; }
    public DateTime TxnTime { get; set; } = DateTime.Now;
    public long Amount { get; set; }
    public string? SenderAccount { get; set; }
    public string? ReceiverAccount { get; set; }
    public string Remark { get; set; } = "";
    public MatchStatus MatchStatus { get; set; } = MatchStatus.Pending;
    public long? PaymentIntentId { get; set; }
    public long? SystemAmount { get; set; }
    public string? DiscrepancyReason { get; set; }
    public DateTime? MatchedAt { get; set; }

    public string Direction { get; set; } = "Credit";
    public string? ResolutionAction { get; set; }
    public string? ResolvedBy { get; set; }
    public DateTime? ResolvedAt { get; set; }
}

/// <summary>Master 2: Tài khoản Ngân hàng & Thụ hưởng quyết toán.</summary>
public sealed class BankAccount
{
    public long Id { get; set; }
    public Guid? OrgId { get; set; }
    public string AccountCode { get; set; } = "";
    public string OwnerType { get; set; } = "MerchantPayout"; // PlatformEscrow | PlatformFeeRevenue | MerchantPayout
    public string BankCode { get; set; } = "VCB";
    public string BankBin { get; set; } = "970436";
    public string AccountNumber { get; set; } = "";
    public string AccountHolderName { get; set; } = "";
    public string BranchName { get; set; } = "";
    public string Purpose { get; set; } = "Payout"; // Collection | Escrow | Payout | FeeRevenue
    public string VietQrTemplate { get; set; } = "compact2";
    public string VerificationStatus { get; set; } = "PennyDropVerified"; // Unverified | NapasNameMatched | PennyDropVerified
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

/// <summary>Master 3: Cấu hình Kênh & Khóa Cổng Thanh toán.</summary>
public sealed class PaymentChannelConfig
{
    public long Id { get; set; }
    public Guid? OrgId { get; set; }
    public string ConfigCode { get; set; } = "";
    public string ChannelCode { get; set; } = "VIETQR"; // VIETQR | VNPAY | MOMO | NAPAS_PAYOUT
    public string DisplayName { get; set; } = "";
    public string MethodType { get; set; } = "QR"; // QR | DomesticATM | CreditCard | EWallet | Bank247
    public string Environment { get; set; } = "Sandbox"; // Sandbox | Production
    public string PartnerOrTmnCode { get; set; } = "";
    public string AccessKey { get; set; } = "";
    public string SecretKeyMasked { get; set; } = "********";
    public string EndpointUrl { get; set; } = "";
    public string ReturnUrl { get; set; } = "";
    public string IpnUrl { get; set; } = "";
    public int PaymentTimeoutMinutes { get; set; } = 15;
    public long MaxSingleTxAmount { get; set; } = 499_999_999;
    public int RoutingPriority { get; set; } = 1;
    public bool IsMaintenance { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>Master 4: Bảng Biểu phí MDR & Chiết khấu Kênh.</summary>
public sealed class FeeSchedule
{
    public long Id { get; set; }
    public Guid? OrgId { get; set; }
    public string FeeCode { get; set; } = "";
    public string FeeName { get; set; } = "";
    public string ChannelCode { get; set; } = "VIETQR";
    public string TxType { get; set; } = "PayIn"; // PayIn | Refund | Payout | ChargebackPenalty
    public string CalcMode { get; set; } = "Hybrid"; // PercentageOnly | FixedOnly | Hybrid
    public decimal MdrPercent { get; set; } = 1.100m;
    public long FixedFeeVnd { get; set; } = 1_100;
    public long MinFeeVnd { get; set; } = 1_100;
    public long? MaxFeeVnd { get; set; }
    public decimal CostRatePercent { get; set; } = 0.650m;
    public long CostFixedVnd { get; set; } = 500;
    public decimal VatPercent { get; set; } = 10.0m;
    public string FeeBearer { get; set; } = "Merchant"; // Merchant | EndUser
    public string RefundFeePolicy { get; set; } = "KeepFee"; // KeepFee | ReturnFullFee | ReturnPartial
    public DateTime EffectiveFrom { get; set; } = DateTime.Today.AddMonths(-1);
    public DateTime? EffectiveTo { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>Master 5: Lịch Cắt phiên & Chu kỳ Quyết toán.</summary>
public sealed class SettlementSchedule
{
    public long Id { get; set; }
    public string ScheduleCode { get; set; } = "";
    public string ScheduleName { get; set; } = "";
    public string Frequency { get; set; } = "Daily_T1"; // Realtime_T0 | Daily_T1 | Batch_T3 | Weekly | Monthly
    public int SettlementLagDays { get; set; } = 1;
    public string CutOffTime { get; set; } = "17:00";
    public string PayoutExecutionTime { get; set; } = "09:30";
    public bool SkipWeekends { get; set; } = true;
    public bool SkipVnHolidays { get; set; } = true;
    public long MinPayoutThresholdVnd { get; set; } = 100_000;
    public bool AutoGenerateSettlement { get; set; } = true;
    public bool AutoTriggerPayout { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>Master 6: Danh mục Ngân hàng NAPAS & Quy tắc Parser Sao kê.</summary>
public sealed class BankCatalogParser
{
    public long Id { get; set; }
    public string BankCode { get; set; } = "";
    public string NapasBin { get; set; } = "";
    public string ShortName { get; set; } = "";
    public string FullNameVi { get; set; } = "";
    public bool SupportVietQr247 { get; set; } = true;
    public bool SupportPayout247 { get; set; } = true;
    public long Max247SingleLimit { get; set; } = 499_999_999;
    public string StatementFileFormat { get; set; } = "XLSX";
    public int HeaderRowIndex { get; set; } = 1;
    public string ColBankTxnNo { get; set; } = "BankTxnNo";
    public string ColTxnTime { get; set; } = "TxnTime";
    public string ColCreditAmount { get; set; } = "CreditAmount";
    public string ColDebitAmount { get; set; } = "DebitAmount";
    public string ColRemark { get; set; } = "Remark";
    public string ColCounterpartyAcc { get; set; } = "SenderAccount";
    public string TxnRefExtractRegex { get; set; } = @"TXN-[A-Z0-9-]+|ORD-[A-Z0-9-]+";
    public bool IsActive { get; set; } = true;
}

/// <summary>Master 7: Danh mục Mã Lý do Hoàn tiền & Tranh chấp.</summary>
public sealed class ReasonCode
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string Category { get; set; } = "Refund"; // Refund | Chargeback | DiscrepancyAdjust
    public string NetworkScheme { get; set; } = "Domestic_NAPAS"; // Domestic_NAPAS | Visa | Mastercard | EWallet | Internal
    public string TitleVi { get; set; } = "";
    public string DescriptionVi { get; set; } = "";
    public int SlaResponseDays { get; set; } = 3;
    public bool RequireEvidenceAttachment { get; set; }
    public bool RequireCheckerApproval { get; set; } = true;
    public long DefaultPenaltyFeeVnd { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>Master 8: Quy tắc Kiểm soát Rủi ro & Cảnh báo Gian lận.</summary>
public sealed class RiskRule
{
    public long Id { get; set; }
    public string RuleCode { get; set; } = "";
    public string RuleName { get; set; } = "";
    public string RuleType { get; set; } = "SingleTxCap"; // VelocityCount | SingleTxCap | DailyMerchantCap | NightHighValue | DuplicateTxWindow | BlacklistAccount
    public string TargetFlow { get; set; } = "All"; // PayIn | Refund | Payout | All
    public string? ChannelFilter { get; set; }
    public long ThresholdValue { get; set; }
    public int WindowMinutes { get; set; } = 5;
    public string Action { get; set; } = "RequireMakerChecker2FA"; // AllowAndLog | FlagForReview | RequireMakerChecker2FA | AutoBlock
    public string Severity { get; set; } = "High"; // Low | Medium | High | Critical
    public long HitCount { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>Yêu cầu hoàn tiền (Full / Partial Refund) theo luồng Maker-Checker Requested -> Approved -> Refunded.</summary>
public sealed class RefundRequest
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public long PaymentIntentId { get; set; }
    public string RefundCode { get; set; } = "";
    public string RefundType { get; set; } = "Full"; // Full | Partial
    public long Amount { get; set; }
    public string ReasonCode { get; set; } = "RF-CUST-CANCEL";
    public string ReasonNote { get; set; } = "";
    public string RefundChannel { get; set; } = "Gateway"; // Gateway | Payout247
    public string? TargetBankCode { get; set; }
    public string? TargetAccountNo { get; set; }
    public RefundStatus Status { get; set; } = RefundStatus.Requested;
    public string? GatewayRefundRef { get; set; }
    public long FeeReturnedAmount { get; set; }
    public string MakerUser { get; set; } = "operator@minipay.vn";
    public string? CheckerUser { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? ApprovedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? FailureReason { get; set; }
}

/// <summary>Hồ sơ Khiếu nại & Tranh chấp (Chargeback / Dispute Queue).</summary>
public sealed class ChargebackCase
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public long PaymentIntentId { get; set; }
    public string CaseCode { get; set; } = "";
    public string NetworkCaseRef { get; set; } = "";
    public string ReasonCode { get; set; } = "CB-10.4";
    public long DisputeAmount { get; set; }
    public long PenaltyFeeAmount { get; set; } = 250_000;
    public ChargebackStatus Status { get; set; } = ChargebackStatus.Opened;
    public string? EvidenceSummary { get; set; }
    public string? EvidenceFilesJson { get; set; }
    public DateTime SlaDeadlineAt { get; set; } = DateTime.Now.AddDays(5);
    public DateTime OpenedAt { get; set; } = DateTime.Now;
    public DateTime? SubmittedAt { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public string? ResolutionNote { get; set; }
}

/// <summary>Tài khoản Sổ cái Kép theo Merchant & Ngăn số dư.</summary>
public sealed class LedgerAccount
{
    public long Id { get; set; }
    public Guid? OrgId { get; set; }
    public string AccountNo { get; set; } = "";
    public LedgerBucket BucketType { get; set; } = LedgerBucket.Available;
    public string Currency { get; set; } = "VND";
    public long Balance { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

/// <summary>Bút toán Sổ cái Kép (Double-Entry Ledger Journal).</summary>
public sealed class LedgerEntry
{
    public long Id { get; set; }
    public string JournalBatchId { get; set; } = "";
    public Guid? OrgId { get; set; }
    public long LedgerAccountId { get; set; }
    public string Direction { get; set; } = "Credit"; // Debit | Credit
    public long Amount { get; set; }
    public long BalanceBefore { get; set; }
    public long BalanceAfter { get; set; }
    public string RefType { get; set; } = ""; // PaymentIntent | RefundRequest | ChargebackCase | SettlementBatch | PayoutOrder
    public string RefId { get; set; } = "";
    public string Description { get; set; } = "";
    public string CreatedBy { get; set; } = "system";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>Kỳ Quyết toán T+N (Settlement Batch).</summary>
public sealed class SettlementBatch
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public string SettlementCode { get; set; } = "";
    public DateTime PeriodFrom { get; set; }
    public DateTime PeriodTo { get; set; }
    public DateTime CutOffAt { get; set; }
    public int TxCount { get; set; }
    public long GrossAmount { get; set; }
    public long MdrFeeTotal { get; set; }
    public long VatTotal { get; set; }
    public long RefundDeducted { get; set; }
    public long ChargebackDeducted { get; set; }
    public long ReserveHeld { get; set; }
    public long ReserveReleased { get; set; }
    public long AdjustmentAmount { get; set; }
    public long NetPayoutAmount { get; set; }
    public SettlementBatchStatus Status { get; set; } = SettlementBatchStatus.PendingReview;
    public long? PayoutOrderId { get; set; }
    public string? EInvoiceRef { get; set; }
    public string MakerUser { get; set; } = "system";
    public string? CheckerUser { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? ApprovedAt { get; set; }
    public DateTime? SettledAt { get; set; }
}

/// <summary>Lệnh Chi hộ (NAPAS 247 / CITAD) cho Quyết toán hoặc Hoàn tiền chuyển khoản.</summary>
public sealed class PayoutOrder
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public long? SettlementBatchId { get; set; }
    public long? RefundRequestId { get; set; }
    public string PayoutCode { get; set; } = "";
    public string PayoutType { get; set; } = "Settlement"; // Settlement | DirectPayout | RefundPayout
    public long Amount { get; set; }
    public long FeeAmount { get; set; }
    public string DestBankCode { get; set; } = "VCB";
    public string DestBankBin { get; set; } = "970436";
    public string DestAccountNo { get; set; } = "";
    public string DestAccountName { get; set; } = "";
    public string Remark { get; set; } = "";
    public string Channel { get; set; } = "NAPAS247"; // NAPAS247 | CITAD
    public string? BankTraceNo { get; set; }
    public PayoutStatus Status { get; set; } = PayoutStatus.PendingMakerChecker;
    public bool RequiresTwoFactor { get; set; }
    public string MakerUser { get; set; } = "system";
    public string? CheckerUser { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? ApprovedAt { get; set; }
    public DateTime? ExecutedAt { get; set; }
    public string? FailureReason { get; set; }
}

/// <summary>Nhật ký kiểm toán bất biến.</summary>
public sealed class AuditLog
{
    public long Id { get; set; }
    public Guid? OrgId { get; set; }
    public string UserEmail { get; set; } = "";
    public string Role { get; set; } = "";
    public string Action { get; set; } = "";
    public string EntityName { get; set; } = "";
    public string EntityId { get; set; } = "";
    public string Detail { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>Quy tắc chia tiền Marketplace đa bên (Platform / Merchant chính / Đối tác phụ).</summary>
public sealed class SplitPayoutRule
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public string RuleCode { get; set; } = "";
    public string RuleName { get; set; } = "";
    public string ChannelFilter { get; set; } = "ALL";
    public decimal PlatformFeePct { get; set; } = 1.5m;
    public decimal PrimaryMerchantPct { get; set; } = 85.0m;
    public string PartnerCode { get; set; } = "";
    public string PartnerName { get; set; } = "";
    public string PartnerBankCode { get; set; } = "TCB";
    public string PartnerBankBin { get; set; } = "970407";
    public string PartnerAccountNo { get; set; } = "";
    public string PartnerAccountName { get; set; } = "";
    public decimal PartnerSharePct { get; set; } = 13.5m;
    public bool AutoExecuteOnSettlement { get; set; } = true;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>Lệnh chia tiền & giải ngân đa bên Marketplace.</summary>
public sealed class SplitDisbursement
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public string SplitBatchCode { get; set; } = "";
    public string RuleCode { get; set; } = "";
    public string SourceRefType { get; set; } = "SettlementBatch";
    public string SourceRefCode { get; set; } = "";
    public long GrossAmount { get; set; }
    public long PlatformFeeAmount { get; set; }
    public long PrimaryMerchantAmount { get; set; }
    public long PartnerShareAmount { get; set; }
    public string PartnerName { get; set; } = "";
    public long? PrimaryPayoutOrderId { get; set; }
    public long? PartnerPayoutOrderId { get; set; }
    public string Status { get; set; } = "Disbursed"; // Calculated | Disbursed
    public string CreatedBy { get; set; } = "system";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? DisbursedAt { get; set; }
}

/// <summary>Khoản ký quỹ dự phòng Rolling Reserve theo kỳ quyết toán & ngày đáo hạn giải tỏa.</summary>
public sealed class RollingReserveHold
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public string HoldCode { get; set; } = "";
    public string SettlementBatchCode { get; set; } = "";
    public long HoldAmount { get; set; }
    public decimal ReservePercent { get; set; } = 2.0m;
    public int HoldDays { get; set; } = 30;
    public DateTime ReleaseDueAt { get; set; } = DateTime.Now.AddDays(30);
    public string Status { get; set; } = "Held"; // Held | Matured | Released
    public DateTime? ReleasedAt { get; set; }
    public string? ReleasedBy { get; set; }
    public string? JournalBatchId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>Nhật ký gửi Outbound Webhook ký HMAC-SHA256 & mô phỏng retry exponential backoff.</summary>
public sealed class OutboundWebhookLog
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public string EventCode { get; set; } = "";
    public string EventType { get; set; } = "payment.paid";
    public string RefId { get; set; } = "";
    public string TargetUrl { get; set; } = "";
    public string PayloadJson { get; set; } = "{}";
    public string Signature { get; set; } = "";
    public int AttemptCount { get; set; } = 1;
    public int MaxAttempts { get; set; } = 5;
    public string Status { get; set; } = "Delivered"; // Delivered | Retrying | Failed | DeadLetter
    public int HttpStatusCode { get; set; } = 200;
    public int LatencyMs { get; set; } = 48;
    public string ResponseBody { get; set; } = "{\"ok\":true}";
    public DateTime? NextRetryAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? LastAttemptAt { get; set; }
}

/// <summary>Kiểm toán đối chiếu phí ngân hàng/cổng thực tế vs Biểu phí MDR chuẩn.</summary>
public sealed class BankFeeAuditItem
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public string AuditCode { get; set; } = "";
    public string PaymentTxnRef { get; set; } = "";
    public string BankCode { get; set; } = "VCB";
    public string ChannelCode { get; set; } = "VIETQR";
    public long TxAmount { get; set; }
    public long ExpectedFeeVnd { get; set; }
    public long ExpectedCogsVnd { get; set; }
    public long ActualChargedFeeVnd { get; set; }
    public long VarianceVnd { get; set; }
    public string AuditStatus { get; set; } = "Matched"; // Matched | Overcharged | Undercharged | Resolved
    public string Note { get; set; } = "";
    public DateTime AuditedAt { get; set; } = DateTime.Now;
}

/// <summary>Hồ sơ chứng từ kháng cáo Chargeback / Dispute Evidence Pack.</summary>
public sealed class ChargebackEvidence
{
    public long Id { get; set; }
    public Guid OrgId { get; set; }
    public long ChargebackCaseId { get; set; }
    public string EvidenceCode { get; set; } = "";
    public string DocumentType { get; set; } = "InvoiceTT78"; // InvoiceTT78 | DeliveryPOD | CustomerChat | IpDeviceLog | Contract
    public string FileName { get; set; } = "";
    public string Summary { get; set; } = "";
    public string UploadedBy { get; set; } = "operator@minipay.vn";
    public DateTime UploadedAt { get; set; } = DateTime.Now;
}
