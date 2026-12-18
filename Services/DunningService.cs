using Microsoft.EntityFrameworkCore;
using MiniPay.Data;
using MiniPay.Models;

namespace MiniPay.Services;

public sealed record DunningCandidateDto(
    long PaymentIntentId,
    string InvoiceRef,
    string OrderId,
    string MerchantName,
    string OrderInfo,
    string PaymentStatus,
    long PrincipalAmount,
    int DaysOverdue,
    string? MatchedRuleCode,
    int? MatchedStageNo,
    string? MatchedStageLabel,
    string Channel,
    decimal LateFeePct,
    long LateFeeAmount,
    long TotalPayableAmount,
    bool AutoPaymentLink,
    string PaymentLinkUrl,
    string EscalateAction,
    bool RuleEnabled,
    bool AlreadySentForStage,
    bool Actionable);

public sealed record DunningRunItemResult(
    string InvoiceRef,
    string MerchantName,
    int StageNo,
    string RuleCode,
    int DaysOverdue,
    long PrincipalAmount,
    long LateFeeAmount,
    string Channel,
    string PaymentLinkUrl,
    string Outcome, // Created | DryRunMatch | SkippedAlreadySent
    long? LogId);

public sealed class DunningService(AppDbContext db)
{
    private static readonly PayStatus[] UnsettledStatuses =
    [
        PayStatus.Pending,
        PayStatus.Initiated,
        PayStatus.Authorized,
        PayStatus.Expired,
        PayStatus.PartialPaid,
        PayStatus.Failed
    ];

    public async Task<List<DunningRule>> GetRulesAsync(Guid orgId, CancellationToken ct = default) =>
        await db.DunningRules
            .AsNoTracking()
            .Where(r => r.OrgId == orgId)
            .OrderBy(r => r.StageNo)
            .ThenBy(r => r.Id)
            .ToListAsync(ct);

    public async Task<DunningRule?> ToggleRuleAsync(Guid orgId, long ruleId, string actorEmail, CancellationToken ct = default)
    {
        var rule = await db.DunningRules.FirstOrDefaultAsync(r => r.Id == ruleId && r.OrgId == orgId, ct);
        if (rule is null) return null;

        rule.IsEnabled = !rule.IsEnabled;
        db.AuditLogs.Add(new AuditLog
        {
            OrgId = orgId,
            UserEmail = actorEmail,
            Role = "Treasurer",
            Action = "ToggleDunningRule",
            EntityName = nameof(DunningRule),
            EntityId = rule.RuleCode,
            Detail = $"{(rule.IsEnabled ? "Bật" : "Tắt")} quy tắc {rule.RuleCode} ({rule.StageLabel})",
            CreatedAt = DateTime.Now
        });
        await db.SaveChangesAsync(ct);
        return rule;
    }

    public async Task<List<DunningCandidateDto>> GetCandidatesAsync(Guid orgId, CancellationToken ct = default)
    {
        var rules = await db.DunningRules
            .AsNoTracking()
            .Where(r => r.OrgId == orgId)
            .OrderBy(r => r.StageNo)
            .ToListAsync(ct);

        var org = await db.Orgs.AsNoTracking().FirstOrDefaultAsync(o => o.Id == orgId, ct);
        var defaultMerchant = !string.IsNullOrWhiteSpace(org?.TradeName)
            ? org.TradeName
            : (!string.IsNullOrWhiteSpace(org?.Name) ? org.Name : "MiniPay Standard Merchant");

        var unsettled = await db.Payments
            .AsNoTracking()
            .Where(p => p.OrgId == orgId && UnsettledStatuses.Contains(p.Status))
            .OrderBy(p => p.CreatedAt)
            .ToListAsync(ct);

        var existingLogs = await db.DunningExecutionLogs
            .AsNoTracking()
            .Where(l => l.OrgId == orgId)
            .Select(l => new { l.InvoiceRef, l.StageNo, l.Status })
            .ToListAsync(ct);

        var settledRefs = existingLogs
            .Where(l => l.Status == "Settled")
            .Select(l => l.InvoiceRef)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var sentStageKeys = existingLogs
            .Select(l => $"{l.InvoiceRef.ToUpperInvariant()}::{l.StageNo}")
            .ToHashSet(StringComparer.Ordinal);

        var now = DateTime.Now;
        var candidates = new List<DunningCandidateDto>();

        foreach (var p in unsettled)
        {
            if (settledRefs.Contains(p.TxnRef)) continue;

            var daysOverdue = (int)Math.Floor((now - p.CreatedAt).TotalDays);
            if (daysOverdue < 1) continue;

            var rule = MatchRule(rules, daysOverdue);
            var lateFee = rule is null
                ? 0L
                : (long)Math.Round(p.Amount * rule.LateFeePct / 100m, MidpointRounding.AwayFromZero);
            var totalPayable = p.Amount + lateFee;
            var payLink = rule is { AutoPaymentLink: true }
                ? BuildPayLinkUrl(p.TxnRef, totalPayable, rule.StageNo)
                : string.Empty;
            var alreadySent = rule is not null &&
                sentStageKeys.Contains($"{p.TxnRef.ToUpperInvariant()}::{rule.StageNo}");

            candidates.Add(new DunningCandidateDto(
                PaymentIntentId: p.Id,
                InvoiceRef: p.TxnRef,
                OrderId: p.OrderId,
                MerchantName: ResolveMerchantName(defaultMerchant, p.OrderInfo, p.OrderId),
                OrderInfo: p.OrderInfo,
                PaymentStatus: p.Status.ToString(),
                PrincipalAmount: p.Amount,
                DaysOverdue: daysOverdue,
                MatchedRuleCode: rule?.RuleCode,
                MatchedStageNo: rule?.StageNo,
                MatchedStageLabel: rule?.StageLabel,
                Channel: rule?.Channel ?? "Email",
                LateFeePct: rule?.LateFeePct ?? 0m,
                LateFeeAmount: lateFee,
                TotalPayableAmount: totalPayable,
                AutoPaymentLink: rule?.AutoPaymentLink ?? false,
                PaymentLinkUrl: payLink,
                EscalateAction: rule?.EscalateAction ?? "Chưa có quy tắc phù hợp",
                RuleEnabled: rule?.IsEnabled ?? false,
                AlreadySentForStage: alreadySent,
                Actionable: rule is { IsEnabled: true } && !alreadySent));
        }

        return candidates
            .OrderByDescending(c => c.DaysOverdue)
            .ThenByDescending(c => c.PrincipalAmount)
            .ToList();
    }

    public async Task<object> RunSweepAsync(Guid orgId, bool dryRun, string actorEmail, CancellationToken ct = default)
    {
        var candidates = await GetCandidatesAsync(orgId, ct);
        var evaluated = candidates.Where(c => c.MatchedStageNo.HasValue && c.RuleEnabled).ToList();

        var results = new List<DunningRunItemResult>();
        var createdLogs = new List<DunningExecutionLog>();
        var skippedCount = 0;

        foreach (var c in evaluated)
        {
            if (c.AlreadySentForStage)
            {
                skippedCount++;
                results.Add(new DunningRunItemResult(
                    c.InvoiceRef,
                    c.MerchantName,
                    c.MatchedStageNo!.Value,
                    c.MatchedRuleCode!,
                    c.DaysOverdue,
                    c.PrincipalAmount,
                    c.LateFeeAmount,
                    c.Channel,
                    c.PaymentLinkUrl,
                    "SkippedAlreadySent",
                    null));
                continue;
            }

            if (dryRun)
            {
                results.Add(new DunningRunItemResult(
                    c.InvoiceRef,
                    c.MerchantName,
                    c.MatchedStageNo!.Value,
                    c.MatchedRuleCode!,
                    c.DaysOverdue,
                    c.PrincipalAmount,
                    c.LateFeeAmount,
                    c.Channel,
                    c.PaymentLinkUrl,
                    "DryRunMatch",
                    null));
                continue;
            }

            var log = new DunningExecutionLog
            {
                OrgId = orgId,
                RuleCode = c.MatchedRuleCode!,
                StageNo = c.MatchedStageNo!.Value,
                InvoiceRef = c.InvoiceRef,
                MerchantName = c.MerchantName,
                PrincipalAmount = c.PrincipalAmount,
                LateFeeAmount = c.LateFeeAmount,
                DaysOverdue = c.DaysOverdue,
                Channel = c.Channel,
                PaymentLinkUrl = c.PaymentLinkUrl,
                Status = "Sent",
                Note = c.EscalateAction,
                ExecutedAtUtc = DateTime.UtcNow
            };
            db.DunningExecutionLogs.Add(log);
            createdLogs.Add(log);
        }

        if (!dryRun && createdLogs.Count > 0)
        {
            await db.SaveChangesAsync(ct);

            foreach (var log in createdLogs)
            {
                results.Add(new DunningRunItemResult(
                    log.InvoiceRef,
                    log.MerchantName,
                    log.StageNo,
                    log.RuleCode,
                    log.DaysOverdue,
                    log.PrincipalAmount,
                    log.LateFeeAmount,
                    log.Channel,
                    log.PaymentLinkUrl,
                    "Created",
                    log.Id));
            }

            db.AuditLogs.Add(new AuditLog
            {
                OrgId = orgId,
                UserEmail = actorEmail,
                Role = "Treasurer",
                Action = "RunDunningSweep",
                EntityName = nameof(DunningExecutionLog),
                EntityId = $"SWEEP-{DateTime.UtcNow:yyyyMMddHHmmss}",
                Detail = $"Quét dunning tạo {createdLogs.Count} thông báo quá hạn, bỏ qua {skippedCount} đã gửi cùng giai đoạn.",
                CreatedAt = DateTime.Now
            });
            await db.SaveChangesAsync(ct);
        }

        var matchedCount = results.Count(r => r.Outcome is "DryRunMatch" or "Created");
        var totalPrincipal = results.Where(r => r.Outcome is "DryRunMatch" or "Created").Sum(r => r.PrincipalAmount);
        var totalLateFee = results.Where(r => r.Outcome is "DryRunMatch" or "Created").Sum(r => r.LateFeeAmount);

        var msg = dryRun
            ? $"Dry-Run: phát hiện {matchedCount} hóa đơn quá hạn cần gửi nhắc (bỏ qua {skippedCount} đã gửi)."
            : $"Đã thực thi quét dunning: tạo {createdLogs.Count} thông báo & PayLink mới (bỏ qua {skippedCount} đã gửi).";

        return new
        {
            dryRun,
            evaluatedCount = evaluated.Count,
            matchedCount,
            createdCount = createdLogs.Count,
            skippedCount,
            totalPrincipalAmount = totalPrincipal,
            totalLateFeeAmount = totalLateFee,
            items = results,
            message = msg
        };
    }

    public async Task<object> GetLogsAsync(
        Guid orgId,
        int? stage,
        string? status,
        string? q,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = pageSize is 10 or 15 or 25 or 50 ? pageSize : 15;

        var baseQuery = db.DunningExecutionLogs.AsNoTracking().Where(l => l.OrgId == orgId);
        var allSummaryRows = await baseQuery
            .Select(l => new { l.Status, l.PrincipalAmount, l.LateFeeAmount })
            .ToListAsync(ct);

        var query = baseQuery;
        if (stage.HasValue && stage.Value is >= 1 and <= 4)
            query = query.Where(l => l.StageNo == stage.Value);
        if (!string.IsNullOrWhiteSpace(status))
        {
            var st = status.Trim();
            query = query.Where(l => l.Status == st);
        }
        if (!string.IsNullOrWhiteSpace(q))
        {
            var pat = $"%{q.Trim()}%";
            query = db.Database.IsNpgsql()
                ? query.Where(l => EF.Functions.ILike(l.InvoiceRef, pat) || EF.Functions.ILike(l.MerchantName, pat) || EF.Functions.ILike(l.RuleCode, pat))
                : query.Where(l => EF.Functions.Like(l.InvoiceRef, pat) || EF.Functions.Like(l.MerchantName, pat) || EF.Functions.Like(l.RuleCode, pat));
        }

        var totalCount = await query.CountAsync(ct);
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
        if (page > totalPages) page = totalPages;

        var items = await query
            .OrderByDescending(l => l.ExecutedAtUtc)
            .ThenByDescending(l => l.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new
        {
            items,
            totalCount,
            page,
            pageSize,
            totalPages,
            summary = new
            {
                totalLogs = allSummaryRows.Count,
                sentCount = allSummaryRows.Count(x => x.Status == "Sent"),
                escalatedCount = allSummaryRows.Count(x => x.Status == "Escalated"),
                settledCount = allSummaryRows.Count(x => x.Status == "Settled"),
                totalPrincipalAmount = allSummaryRows.Sum(x => x.PrincipalAmount),
                totalLateFeeAmount = allSummaryRows.Sum(x => x.LateFeeAmount)
            }
        };
    }

    public async Task<(bool found, string? error, DunningExecutionLog? log)> EscalateLogAsync(
        Guid orgId, long logId, string? note, string actorEmail, CancellationToken ct = default)
    {
        var log = await db.DunningExecutionLogs.FirstOrDefaultAsync(l => l.Id == logId && l.OrgId == orgId, ct);
        if (log is null) return (false, "Không tìm thấy nhật ký nhắc nợ.", null);
        if (string.Equals(log.Status, "Settled", StringComparison.OrdinalIgnoreCase))
            return (true, "Hồ sơ đã tất toán, không thể chuyển cấp.", null);

        log.Status = "Escalated";
        log.Note = string.IsNullOrWhiteSpace(note)
            ? $"{log.Note} | Chuyển cấp xử lý bởi {actorEmail}".Trim(' ', '|')
            : note.Trim();

        db.AuditLogs.Add(new AuditLog
        {
            OrgId = orgId,
            UserEmail = actorEmail,
            Role = "Treasurer",
            Action = "EscalateDunningLog",
            EntityName = nameof(DunningExecutionLog),
            EntityId = log.InvoiceRef,
            Detail = $"Chuyển cấp hồ sơ quá hạn {log.InvoiceRef} (Giai đoạn {log.StageNo})",
            CreatedAt = DateTime.Now
        });

        await db.SaveChangesAsync(ct);
        return (true, null, log);
    }

    public async Task<(bool found, string? error, DunningExecutionLog? log)> SettleLogAsync(
        Guid orgId, long logId, string? note, string actorEmail, CancellationToken ct = default)
    {
        var log = await db.DunningExecutionLogs.FirstOrDefaultAsync(l => l.Id == logId && l.OrgId == orgId, ct);
        if (log is null) return (false, "Không tìm thấy nhật ký nhắc nợ.", null);

        log.Status = "Settled";
        log.Note = string.IsNullOrWhiteSpace(note)
            ? $"{log.Note} | Đã ghi nhận thu hồi đủ bởi {actorEmail}".Trim(' ', '|')
            : note.Trim();

        var payment = await db.Payments.FirstOrDefaultAsync(p => p.OrgId == orgId && p.TxnRef == log.InvoiceRef, ct);
        if (payment is not null && UnsettledStatuses.Contains(payment.Status))
        {
            payment.Status = PayStatus.Paid;
            payment.PaidAt = DateTime.Now;
            payment.ReceivedAmount = log.PrincipalAmount + log.LateFeeAmount;
        }

        db.AuditLogs.Add(new AuditLog
        {
            OrgId = orgId,
            UserEmail = actorEmail,
            Role = "Treasurer",
            Action = "SettleDunningLog",
            EntityName = nameof(DunningExecutionLog),
            EntityId = log.InvoiceRef,
            Detail = $"Xác nhận tất toán công nợ quá hạn {log.InvoiceRef} (Gốc {log.PrincipalAmount:N0} đ + Phí {log.LateFeeAmount:N0} đ)",
            CreatedAt = DateTime.Now
        });

        await db.SaveChangesAsync(ct);
        return (true, null, log);
    }

    private static DunningRule? MatchRule(List<DunningRule> rules, int daysOverdue) =>
        rules
            .Where(r => daysOverdue >= r.MinOverdueDays && (!r.MaxOverdueDays.HasValue || daysOverdue <= r.MaxOverdueDays.Value))
            .OrderByDescending(r => r.StageNo)
            .FirstOrDefault();

    private static string BuildPayLinkUrl(string invoiceRef, long totalPayable, int stageNo) =>
        $"/payments?vietqr={Uri.EscapeDataString(invoiceRef)}&amount={totalPayable}&stage={stageNo}";

    private static string ResolveMerchantName(string defaultMerchant, string orderInfo, string orderId)
    {
        if (orderInfo.Contains("Showroom", StringComparison.OrdinalIgnoreCase)) return "Showroom Ô tô Thủ Đô";
        if (orderInfo.Contains("DropshipOps", StringComparison.OrdinalIgnoreCase)) return "DropshipOps VN Fulfillment";
        return string.IsNullOrWhiteSpace(orderId) ? defaultMerchant : $"{defaultMerchant} ({orderId})";
    }
}
