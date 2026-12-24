using Microsoft.EntityFrameworkCore;
using MiniPay.Data;
using MiniPay.Models;

namespace MiniPay.Services;

public sealed record UpsertBillingScheduleRequest(
    long? SubscriptionPlanId,
    string? PlanCode,
    string? PlanName,
    string CustomerName,
    string? CustomerEmail,
    string? CustomerTaxCode,
    long AmountVnd,
    string? IntervalUnit,
    int IntervalCount = 1,
    int DayOfMonth = 1,
    bool AutoRenew = true,
    bool AutoIssuePaymentLink = true,
    DateTime? NextRunAtUtc = null);

public sealed record CreateSubscriptionPlanRequest(
    string? PlanCode,
    string PlanName,
    string? Description,
    string? IntervalUnit,
    int IntervalCount = 1,
    long AmountVnd = 0,
    int TrialDays = 0,
    bool AutoRenew = true);

public sealed record PauseScheduleRequest(string? Reason);

public sealed class RecurringBillingService(AppDbContext db, ILogger<RecurringBillingService> logger)
{
    private static readonly HashSet<string> ValidIntervals = new(StringComparer.OrdinalIgnoreCase)
    {
        "Weekly", "Monthly", "Quarterly", "Yearly"
    };

    public async Task<List<SubscriptionPlan>> GetPlansAsync(Guid orgId, CancellationToken ct = default) =>
        await db.SubscriptionPlans
            .AsNoTracking()
            .Where(p => p.OrgId == orgId)
            .OrderBy(p => p.AmountVnd)
            .ThenBy(p => p.Id)
            .ToListAsync(ct);

    public async Task<(bool ok, string? error, SubscriptionPlan? plan)> CreatePlanAsync(
        Guid orgId, CreateSubscriptionPlanRequest req, string actor, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.PlanName))
            return (false, "Tên gói cước không được để trống.", null);
        if (req.AmountVnd <= 0)
            return (false, "Giá gói cước phải > 0 VND.", null);

        var interval = NormalizeInterval(req.IntervalUnit);
        var code = string.IsNullOrWhiteSpace(req.PlanCode)
            ? $"PLAN-{DateTime.UtcNow:MMdd}-{Random.Shared.Next(100, 999)}"
            : req.PlanCode.Trim().ToUpperInvariant();

        var exists = await db.SubscriptionPlans.AsNoTracking()
            .AnyAsync(p => p.OrgId == orgId && p.PlanCode == code, ct);
        if (exists)
            return (false, $"Mã gói cước {code} đã tồn tại.", null);

        var plan = new SubscriptionPlan
        {
            OrgId = orgId,
            PlanCode = code,
            PlanName = req.PlanName.Trim(),
            Description = req.Description?.Trim() ?? "",
            IntervalUnit = interval,
            IntervalCount = Math.Max(1, req.IntervalCount),
            AmountVnd = req.AmountVnd,
            TrialDays = Math.Max(0, req.TrialDays),
            AutoRenew = req.AutoRenew,
            IsActive = true,
            CreatedAtUtc = DateTime.UtcNow
        };
        db.SubscriptionPlans.Add(plan);
        db.AuditLogs.Add(new AuditLog
        {
            OrgId = orgId,
            UserEmail = actor,
            Role = "Treasurer",
            Action = "CreateSubscriptionPlan",
            EntityName = nameof(SubscriptionPlan),
            EntityId = plan.PlanCode,
            Detail = $"Tạo gói thuê bao {plan.PlanName} ({plan.AmountVnd:N0} đ / {plan.IntervalUnit})",
            CreatedAt = DateTime.Now
        });
        await db.SaveChangesAsync(ct);
        return (true, null, plan);
    }

    public async Task<object> GetSchedulesAsync(
        Guid orgId,
        string? status,
        string? interval,
        string? q,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = pageSize is 10 or 15 or 25 or 50 ? pageSize : 15;

        var allSchedules = await db.BillingSchedules
            .AsNoTracking()
            .Where(s => s.OrgId == orgId)
            .OrderByDescending(s => s.UpdatedAtUtc)
            .ThenByDescending(s => s.Id)
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        var activeSchedules = allSchedules.Where(s => s.Status == "Active").ToList();
        var mrrVnd = activeSchedules.Sum(ComputeMonthlyEquivalent);
        var arrVnd = mrrVnd * 12;
        var dueCount = activeSchedules.Count(s => s.NextRunAtUtc <= now);
        var upcoming7dCount = activeSchedules.Count(s => s.NextRunAtUtc > now && s.NextRunAtUtc <= now.AddDays(7));
        var totalInvoicesCount = await db.RecurringInvoices.AsNoTracking().CountAsync(i => i.OrgId == orgId, ct);

        IEnumerable<BillingSchedule> query = allSchedules;
        if (!string.IsNullOrWhiteSpace(status) && !status.Equals("all", StringComparison.OrdinalIgnoreCase))
            query = query.Where(s => s.Status.Equals(status.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(interval) && !interval.Equals("all", StringComparison.OrdinalIgnoreCase))
            query = query.Where(s => s.IntervalUnit.Equals(interval.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(s =>
                s.ScheduleCode.Contains(term, StringComparison.OrdinalIgnoreCase)
                || s.CustomerName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || s.PlanName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || s.PlanCode.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        var filtered = query.ToList();
        var totalCount = filtered.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
        if (page > totalPages) page = totalPages;

        var items = filtered.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        return new
        {
            items,
            totalCount,
            page,
            pageSize,
            totalPages,
            summary = new
            {
                totalSchedules = allSchedules.Count,
                activeCount = activeSchedules.Count,
                pausedCount = allSchedules.Count(s => s.Status == "Paused"),
                dueCount,
                upcoming7dCount,
                mrrVnd,
                arrVnd,
                totalBilledVnd = allSchedules.Sum(s => s.TotalBilledVnd),
                totalInvoicesCount
            }
        };
    }

    public async Task<(bool ok, string? error, BillingSchedule? item)> CreateScheduleAsync(
        Guid orgId, UpsertBillingScheduleRequest req, string actor, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.CustomerName))
            return (false, "Cần nhập tên khách hàng / đối tác thuê bao.", null);
        if (req.AmountVnd <= 0)
            return (false, "Số tiền mỗi chu kỳ phải > 0 VND.", null);

        SubscriptionPlan? plan = null;
        if (req.SubscriptionPlanId.HasValue)
        {
            plan = await db.SubscriptionPlans.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == req.SubscriptionPlanId.Value && p.OrgId == orgId, ct);
        }
        else if (!string.IsNullOrWhiteSpace(req.PlanCode))
        {
            var code = req.PlanCode.Trim();
            plan = await db.SubscriptionPlans.AsNoTracking()
                .FirstOrDefaultAsync(p => p.OrgId == orgId && p.PlanCode == code, ct);
        }

        var interval = NormalizeInterval(req.IntervalUnit ?? plan?.IntervalUnit);
        var intervalCount = Math.Max(1, req.IntervalCount);
        var dayOfMonth = Math.Clamp(req.DayOfMonth, 1, 28);
        var now = DateTime.UtcNow;
        var nextRun = req.NextRunAtUtc ?? ComputeInitialNextRun(now, interval, intervalCount, dayOfMonth, plan?.TrialDays ?? 0);

        var schedule = new BillingSchedule
        {
            OrgId = orgId,
            ScheduleCode = $"SUB-{now:yyyyMMdd}-{Random.Shared.Next(100, 999)}",
            SubscriptionPlanId = plan?.Id,
            PlanCode = string.IsNullOrWhiteSpace(req.PlanCode) ? (plan?.PlanCode ?? "CUSTOM") : req.PlanCode.Trim().ToUpperInvariant(),
            PlanName = string.IsNullOrWhiteSpace(req.PlanName) ? (plan?.PlanName ?? $"Gói định kỳ {interval}") : req.PlanName.Trim(),
            CustomerName = req.CustomerName.Trim(),
            CustomerEmail = req.CustomerEmail?.Trim() ?? "",
            CustomerTaxCode = req.CustomerTaxCode?.Trim() ?? "",
            AmountVnd = req.AmountVnd,
            IntervalUnit = interval,
            IntervalCount = intervalCount,
            DayOfMonth = dayOfMonth,
            Status = "Active",
            AutoRenew = req.AutoRenew,
            AutoIssuePaymentLink = req.AutoIssuePaymentLink,
            NextRunAtUtc = nextRun,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        db.BillingSchedules.Add(schedule);
        db.AuditLogs.Add(new AuditLog
        {
            OrgId = orgId,
            UserEmail = actor,
            Role = "Treasurer",
            Action = "CreateBillingSchedule",
            EntityName = nameof(BillingSchedule),
            EntityId = schedule.ScheduleCode,
            Detail = $"Tạo lịch thu định kỳ {schedule.ScheduleCode} cho {schedule.CustomerName} ({schedule.AmountVnd:N0} đ / {schedule.IntervalUnit})",
            CreatedAt = DateTime.Now
        });
        await db.SaveChangesAsync(ct);
        return (true, null, schedule);
    }

    public async Task<(bool found, string? error, BillingSchedule? item)> UpdateScheduleAsync(
        Guid orgId, long id, UpsertBillingScheduleRequest req, string actor, CancellationToken ct = default)
    {
        var schedule = await db.BillingSchedules.FirstOrDefaultAsync(s => s.Id == id && s.OrgId == orgId, ct);
        if (schedule is null) return (false, $"Không tìm thấy lịch thu định kỳ #{id}.", null);

        if (string.IsNullOrWhiteSpace(req.CustomerName))
            return (true, "Tên khách hàng / đối tác không được để trống.", null);
        if (req.AmountVnd <= 0)
            return (true, "Số tiền mỗi chu kỳ phải > 0 VND.", null);

        schedule.CustomerName = req.CustomerName.Trim();
        schedule.CustomerEmail = req.CustomerEmail?.Trim() ?? schedule.CustomerEmail;
        schedule.CustomerTaxCode = req.CustomerTaxCode?.Trim() ?? schedule.CustomerTaxCode;
        if (!string.IsNullOrWhiteSpace(req.PlanName))
            schedule.PlanName = req.PlanName.Trim();
        if (!string.IsNullOrWhiteSpace(req.PlanCode))
            schedule.PlanCode = req.PlanCode.Trim().ToUpperInvariant();
        schedule.AmountVnd = req.AmountVnd;
        schedule.IntervalUnit = NormalizeInterval(req.IntervalUnit ?? schedule.IntervalUnit);
        schedule.IntervalCount = Math.Max(1, req.IntervalCount);
        schedule.DayOfMonth = Math.Clamp(req.DayOfMonth, 1, 28);
        schedule.AutoRenew = req.AutoRenew;
        schedule.AutoIssuePaymentLink = req.AutoIssuePaymentLink;
        if (req.NextRunAtUtc.HasValue)
            schedule.NextRunAtUtc = req.NextRunAtUtc.Value;
        schedule.UpdatedAtUtc = DateTime.UtcNow;

        db.AuditLogs.Add(new AuditLog
        {
            OrgId = orgId,
            UserEmail = actor,
            Role = "Treasurer",
            Action = "UpdateBillingSchedule",
            EntityName = nameof(BillingSchedule),
            EntityId = schedule.ScheduleCode,
            Detail = $"Cập nhật lịch thu định kỳ {schedule.ScheduleCode}: {schedule.AmountVnd:N0} đ / {schedule.IntervalUnit}",
            CreatedAt = DateTime.Now
        });

        await db.SaveChangesAsync(ct);
        return (true, null, schedule);
    }

    public async Task<(bool found, string? error, BillingSchedule? item)> PauseScheduleAsync(
        Guid orgId, long id, string? reason, string actor, CancellationToken ct = default)
    {
        var schedule = await db.BillingSchedules.FirstOrDefaultAsync(s => s.Id == id && s.OrgId == orgId, ct);
        if (schedule is null) return (false, $"Không tìm thấy lịch thu định kỳ #{id}.", null);
        if (schedule.Status == "Paused") return (true, "Thuê bao đã ở trạng thái Tạm dừng.", schedule);

        schedule.Status = "Paused";
        schedule.PauseReason = string.IsNullOrWhiteSpace(reason) ? "Tạm dừng theo yêu cầu thủ quỹ / khách hàng" : reason.Trim();
        schedule.PausedAtUtc = DateTime.UtcNow;
        schedule.UpdatedAtUtc = DateTime.UtcNow;

        db.AuditLogs.Add(new AuditLog
        {
            OrgId = orgId,
            UserEmail = actor,
            Role = "Treasurer",
            Action = "PauseSubscription",
            EntityName = nameof(BillingSchedule),
            EntityId = schedule.ScheduleCode,
            Detail = $"Tạm dừng lịch thu định kỳ {schedule.ScheduleCode} ({schedule.PauseReason})",
            CreatedAt = DateTime.Now
        });

        await db.SaveChangesAsync(ct);
        return (true, null, schedule);
    }

    public async Task<(bool found, string? error, BillingSchedule? item)> ResumeScheduleAsync(
        Guid orgId, long id, string actor, CancellationToken ct = default)
    {
        var schedule = await db.BillingSchedules.FirstOrDefaultAsync(s => s.Id == id && s.OrgId == orgId, ct);
        if (schedule is null) return (false, $"Không tìm thấy lịch thu định kỳ #{id}.", null);
        if (schedule.Status == "Active") return (true, "Thuê bao đang hoạt động.", schedule);

        var now = DateTime.UtcNow;
        schedule.Status = "Active";
        schedule.PauseReason = "";
        schedule.PausedAtUtc = null;
        if (schedule.NextRunAtUtc < now)
            schedule.NextRunAtUtc = now.AddDays(1);
        schedule.UpdatedAtUtc = now;

        db.AuditLogs.Add(new AuditLog
        {
            OrgId = orgId,
            UserEmail = actor,
            Role = "Treasurer",
            Action = "ResumeSubscription",
            EntityName = nameof(BillingSchedule),
            EntityId = schedule.ScheduleCode,
            Detail = $"Kích hoạt lại lịch thu định kỳ {schedule.ScheduleCode}",
            CreatedAt = DateTime.Now
        });

        await db.SaveChangesAsync(ct);
        return (true, null, schedule);
    }

    public async Task<(bool found, string? error, BillingSchedule? schedule, RecurringInvoice? invoice, RecurringRunHistory? run)> RunScheduleNowAsync(
        Guid orgId, long id, string actor, CancellationToken ct = default)
    {
        var schedule = await db.BillingSchedules.FirstOrDefaultAsync(s => s.Id == id && s.OrgId == orgId, ct);
        if (schedule is null) return (false, $"Không tìm thấy lịch thu định kỳ #{id}.", null, null, null);
        if (schedule.Status == "Paused")
            return (true, "Thuê bao đang Tạm dừng. Vui lòng kích hoạt lại trước khi phát hành hóa đơn.", schedule, null, null);

        var invoice = await GenerateInvoiceForScheduleAsync(schedule, ct);
        if (invoice is null) return (true, "Lịch này vừa được phát hành, hãy tải lại.", schedule, null, null);
        var now = DateTime.UtcNow;
        var run = new RecurringRunHistory
        {
            OrgId = orgId,
            BillingScheduleId = schedule.Id,
            RunBatchCode = $"RUN-{now:yyyyMMddHHmmss}-{Random.Shared.Next(100, 999)}",
            TriggerMode = "SingleRun",
            EvaluatedCount = 1,
            GeneratedCount = 1,
            TotalBilledVnd = invoice.TotalAmountVnd,
            Status = "Success",
            SummaryNote = $"Phát hành ngay hóa đơn {invoice.InvoiceCode} cho {schedule.CustomerName}",
            ExecutedBy = actor,
            ExecutedAtUtc = now
        };
        db.RecurringRunHistories.Add(run);

        db.AuditLogs.Add(new AuditLog
        {
            OrgId = orgId,
            UserEmail = actor,
            Role = "Treasurer",
            Action = "RunRecurringScheduleNow",
            EntityName = nameof(BillingSchedule),
            EntityId = schedule.ScheduleCode,
            Detail = $"Phát hành hóa đơn định kỳ {invoice.InvoiceCode} ({invoice.TotalAmountVnd:N0} đ) cho {schedule.CustomerName}",
            CreatedAt = DateTime.Now
        });

        await db.SaveChangesAsync(ct);
        return (true, null, schedule, invoice, run);
    }

    public async Task<object> RunDueSchedulesAsync(
        Guid orgId, string triggerMode, string actor, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var dueSchedules = await db.BillingSchedules
            .Where(s => s.OrgId == orgId && s.Status == "Active" && s.AutoRenew && s.NextRunAtUtc <= now)
            .OrderBy(s => s.NextRunAtUtc)
            .ToListAsync(ct);

        var invoices = new List<RecurringInvoice>();
        foreach (var schedule in dueSchedules)
        {
            if (await GenerateInvoiceForScheduleAsync(schedule, ct) is { } inv) invoices.Add(inv);
        }

        var totalBilled = invoices.Sum(i => i.TotalAmountVnd);
        var run = new RecurringRunHistory
        {
            OrgId = orgId,
            BillingScheduleId = null,
            RunBatchCode = $"RUN-{now:yyyyMMddHHmmss}-{Random.Shared.Next(100, 999)}",
            TriggerMode = triggerMode,
            EvaluatedCount = dueSchedules.Count,
            GeneratedCount = invoices.Count,
            TotalBilledVnd = totalBilled,
            Status = invoices.Count > 0 ? "Success" : "Skipped",
            SummaryNote = invoices.Count > 0
                ? $"Đã phát hành {invoices.Count} hóa đơn định kỳ đến hạn ({totalBilled:N0} đ)"
                : "Không có lịch thu định kỳ nào đến hạn tại thời điểm kiểm tra",
            ExecutedBy = actor,
            ExecutedAtUtc = now
        };
        db.RecurringRunHistories.Add(run);

        if (invoices.Count > 0)
        {
            db.AuditLogs.Add(new AuditLog
            {
                OrgId = orgId,
                UserEmail = actor,
                Role = "Treasurer",
                Action = "RunDueRecurringSchedules",
                EntityName = nameof(RecurringRunHistory),
                EntityId = run.RunBatchCode,
                Detail = run.SummaryNote,
                CreatedAt = DateTime.Now
            });
        }

        await db.SaveChangesAsync(ct);
        return new
        {
            ok = true,
            run,
            generatedCount = invoices.Count,
            totalBilledVnd = totalBilled,
            invoices,
            message = run.SummaryNote
        };
    }

    public async Task<int> ProcessDueSchedulesAllOrgsAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var orgIds = await db.BillingSchedules
            .AsNoTracking()
            .Where(s => s.Status == "Active" && s.AutoRenew && s.NextRunAtUtc <= now)
            .Select(s => s.OrgId)
            .Distinct()
            .ToListAsync(ct);

        var totalGenerated = 0;
        foreach (var orgId in orgIds)
        {
            var due = await db.BillingSchedules
                .Where(s => s.OrgId == orgId && s.Status == "Active" && s.AutoRenew && s.NextRunAtUtc <= now)
                .ToListAsync(ct);
            if (due.Count == 0) continue;

            var generated = new List<RecurringInvoice>();
            foreach (var schedule in due)
            {
                if (await GenerateInvoiceForScheduleAsync(schedule, ct) is { } inv) generated.Add(inv);
            }
            if (generated.Count == 0) continue;
            totalGenerated += generated.Count;
            db.RecurringRunHistories.Add(new RecurringRunHistory
            {
                OrgId = orgId,
                RunBatchCode = $"AUTO-{now:yyyyMMddHHmmss}-{Random.Shared.Next(100, 999)}",
                TriggerMode = "AutoWorker",
                EvaluatedCount = due.Count,
                GeneratedCount = generated.Count,
                TotalBilledVnd = generated.Sum(x => x.TotalAmountVnd),
                Status = "Success",
                SummaryNote = $"AutoRenewalWorker tự động phát hành {generated.Count} hóa đơn định kỳ",
                ExecutedBy = "AutoRenewalWorker",
                ExecutedAtUtc = now
            });
            await db.SaveChangesAsync(ct);
        }

        if (totalGenerated > 0)
            logger.LogInformation("AutoRenewalWorker generated {Count} recurring invoices.", totalGenerated);
        return totalGenerated;
    }

    public async Task<object> GetForecastAsync(Guid orgId, int months = 6, CancellationToken ct = default)
    {
        months = Math.Clamp(months, 3, 12);
        var schedules = await db.BillingSchedules
            .AsNoTracking()
            .Where(s => s.OrgId == orgId)
            .ToListAsync(ct);

        var active = schedules.Where(s => s.Status == "Active").ToList();
        var mrrVnd = active.Sum(ComputeMonthlyEquivalent);
        var arrVnd = mrrVnd * 12;

        var startMonth = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var horizonEnd = startMonth.AddMonths(months);

        var monthBuckets = new Dictionary<string, (long ScheduledAmount, int RenewalCount)>();
        for (var i = 0; i < months; i++)
        {
            var m = startMonth.AddMonths(i);
            monthBuckets[m.ToString("yyyy-MM")] = (0L, 0);
        }

        foreach (var s in active)
        {
            var cursor = s.NextRunAtUtc;
            var guard = 0;
            while (cursor < horizonEnd && guard < 120)
            {
                guard++;
                if (cursor >= startMonth)
                {
                    var key = cursor.ToString("yyyy-MM");
                    if (monthBuckets.TryGetValue(key, out var cur))
                        monthBuckets[key] = (cur.ScheduledAmount + s.AmountVnd, cur.RenewalCount + 1);
                }
                cursor = AdvanceNextRun(cursor, s.IntervalUnit, s.IntervalCount, s.DayOfMonth);
            }
        }

        var timeline = Enumerable.Range(0, months).Select(i =>
        {
            var m = startMonth.AddMonths(i);
            var key = m.ToString("yyyy-MM");
            var (scheduledAmt, renewals) = monthBuckets[key];
            return new
            {
                month = key,
                label = $"Tháng {m:MM/yyyy}",
                scheduledRevenueVnd = scheduledAmt,
                normalizedMrrVnd = mrrVnd,
                expectedRenewals = renewals,
                projectedWithVatVnd = (long)Math.Round(scheduledAmt * 1.10m, MidpointRounding.AwayFromZero)
            };
        }).ToList();

        return new
        {
            mrrVnd,
            arrVnd,
            activeSubscriptions = active.Count,
            pausedSubscriptions = schedules.Count(s => s.Status == "Paused"),
            totalHorizonRevenueVnd = timeline.Sum(t => t.scheduledRevenueVnd),
            months,
            timeline
        };
    }

    public async Task<object> GetInvoicesAsync(
        Guid orgId, string? status, string? q, int page, int pageSize, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = pageSize is 10 or 15 or 25 or 50 ? pageSize : 15;

        var query = db.RecurringInvoices.AsNoTracking().Where(i => i.OrgId == orgId);
        if (!string.IsNullOrWhiteSpace(status) && !status.Equals("all", StringComparison.OrdinalIgnoreCase))
            query = query.Where(i => i.Status == status.Trim());
        if (!string.IsNullOrWhiteSpace(q))
        {
            var pat = $"%{q.Trim()}%";
            query = db.Database.IsNpgsql()
                ? query.Where(i => EF.Functions.ILike(i.InvoiceCode, pat) || EF.Functions.ILike(i.CustomerName, pat) || EF.Functions.ILike(i.ScheduleCode, pat))
                : query.Where(i => EF.Functions.Like(i.InvoiceCode, pat) || EF.Functions.Like(i.CustomerName, pat) || EF.Functions.Like(i.ScheduleCode, pat));
        }

        var totalCount = await query.CountAsync(ct);
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
        if (page > totalPages) page = totalPages;

        var items = await query
            .OrderByDescending(i => i.IssuedAtUtc)
            .ThenByDescending(i => i.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new { items, totalCount, page, pageSize, totalPages };
    }

    public async Task<object> GetRunHistoryAsync(
        Guid orgId, int page, int pageSize, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = pageSize is 10 or 15 or 25 or 50 ? pageSize : 15;

        var query = db.RecurringRunHistories.AsNoTracking().Where(h => h.OrgId == orgId);
        var totalCount = await query.CountAsync(ct);
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
        if (page > totalPages) page = totalPages;

        var items = await query
            .OrderByDescending(h => h.ExecutedAtUtc)
            .ThenByDescending(h => h.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new { items, totalCount, page, pageSize, totalPages };
    }

    /// <summary>Trả null khi lịch vừa được nơi khác (tác vụ nền, chạy lô, phát hành ngay) phát hành.</summary>
    private async Task<RecurringInvoice?> GenerateInvoiceForScheduleAsync(BillingSchedule schedule, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var next = AdvanceNextRun(now, schedule.IntervalUnit, schedule.IntervalCount, schedule.DayOfMonth);
        // Nhận lịch, khoản thanh toán và hóa đơn nằm chung một giao dịch: hỏng giữa chừng thì không còn lại gì.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var claimed = await db.BillingSchedules
            .Where(s => s.Id == schedule.Id && s.NextRunAtUtc == schedule.NextRunAtUtc && s.Status != "Paused")
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.NextRunAtUtc, next), ct);
        if (claimed == 0) return null;

        var vat = (long)Math.Round(schedule.AmountVnd * 0.10m, MidpointRounding.AwayFromZero);
        var total = schedule.AmountVnd + vat;
        var txnRef = VietQrService.NewTxnRef("SUB", now);
        var invCode = $"RINV-{now:yyyyMMdd}-{txnRef[^10..]}";

        var (mdr, mdrVat, net) = await VietQrService.ComputeMdrAsync(db, schedule.OrgId, "vietqr", total);
        var qrContent = await VietQrService.BuildEscrowQrAsync(db, schedule.OrgId, total, txnRef, "MINIPAY SUBSCRIPTION", ct);
        var payment = new PaymentIntent
        {
            OrgId = schedule.OrgId,
            TxnRef = txnRef,
            OrderId = invCode,
            Amount = total,
            OrderInfo = $"Thanh toán định kỳ {schedule.PlanName} - {schedule.CustomerName}",
            Provider = "vietqr",
            BankCode = "VCB",
            Status = PayStatus.Pending,
            PlatformFeeAmount = mdr,
            VatOnFeeAmount = mdrVat,
            NetAmount = net,
            VietQrPayload = qrContent,
            CreatedAt = DateTime.Now,
            ExpiresAt = DateTime.Now.AddDays(7)
        };
        db.Payments.Add(payment);
        await db.SaveChangesAsync(ct);

        var payLink = schedule.AutoIssuePaymentLink
            ? $"/payments?vietqr={Uri.EscapeDataString(txnRef)}&amount={total}"
            : string.Empty;

        var invoice = new RecurringInvoice
        {
            OrgId = schedule.OrgId,
            BillingScheduleId = schedule.Id,
            ScheduleCode = schedule.ScheduleCode,
            InvoiceCode = invCode,
            CustomerName = schedule.CustomerName,
            PeriodLabel = BuildPeriodLabel(now, schedule.IntervalUnit),
            AmountVnd = schedule.AmountVnd,
            VatAmountVnd = vat,
            TotalAmountVnd = total,
            PaymentIntentId = payment.Id,
            PaymentTxnRef = txnRef,
            PaymentLinkUrl = payLink,
            Status = "Issued",
            IssuedAtUtc = now,
            DueAtUtc = now.AddDays(7)
        };
        db.RecurringInvoices.Add(invoice);

        schedule.LastRunAtUtc = now;
        schedule.NextRunAtUtc = next;
        schedule.TotalRunsCount += 1;
        schedule.TotalBilledVnd += total;
        schedule.UpdatedAtUtc = now;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return invoice;
    }

    public static string NormalizeInterval(string? raw)
    {
        var candidate = (raw ?? "Monthly").Trim();
        return ValidIntervals.FirstOrDefault(v => v.Equals(candidate, StringComparison.OrdinalIgnoreCase)) ?? "Monthly";
    }

    private static long ComputeMonthlyEquivalent(BillingSchedule s)
    {
        var count = Math.Max(1, s.IntervalCount);
        return s.IntervalUnit.ToLowerInvariant() switch
        {
            "weekly" => (long)Math.Round(s.AmountVnd * 4.33m / count, MidpointRounding.AwayFromZero),
            "quarterly" => (long)Math.Round(s.AmountVnd / (3m * count), MidpointRounding.AwayFromZero),
            "yearly" => (long)Math.Round(s.AmountVnd / (12m * count), MidpointRounding.AwayFromZero),
            _ => (long)Math.Round(s.AmountVnd / (decimal)count, MidpointRounding.AwayFromZero)
        };
    }

    private static DateTime ComputeInitialNextRun(DateTime now, string interval, int intervalCount, int dayOfMonth, int trialDays)
    {
        if (trialDays > 0) return now.AddDays(trialDays);
        return AdvanceNextRun(now, interval, intervalCount, dayOfMonth);
    }

    public static DateTime AdvanceNextRun(DateTime fromUtc, string interval, int intervalCount, int dayOfMonth)
    {
        var step = Math.Max(1, intervalCount);
        return interval.ToLowerInvariant() switch
        {
            "weekly" => fromUtc.AddDays(7 * step),
            "quarterly" => ClampDay(fromUtc.AddMonths(3 * step), dayOfMonth),
            "yearly" => ClampDay(fromUtc.AddYears(step), dayOfMonth),
            _ => ClampDay(fromUtc.AddMonths(step), dayOfMonth)
        };
    }

    private static DateTime ClampDay(DateTime target, int dayOfMonth)
    {
        var daysInMonth = DateTime.DaysInMonth(target.Year, target.Month);
        var day = Math.Clamp(dayOfMonth, 1, daysInMonth);
        return new DateTime(target.Year, target.Month, day, target.Hour, target.Minute, target.Second, DateTimeKind.Utc);
    }

    private static string BuildPeriodLabel(DateTime utcNow, string interval) => interval.ToLowerInvariant() switch
    {
        "weekly" => $"Tuần {(utcNow.DayOfYear / 7) + 1}/{utcNow.Year}",
        "quarterly" => $"Quý {((utcNow.Month - 1) / 3) + 1}/{utcNow.Year}",
        "yearly" => $"Năm {utcNow.Year}",
        _ => $"Kỳ {utcNow:MM/yyyy}"
    };
}

/// <summary>Worker nền tự động kiểm tra và phát hành hóa đơn định kỳ đến hạn.</summary>
public sealed class AutoRenewalWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<AutoRenewalWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                // Hai tiến trình cùng chạy lúc deploy: tiến trình sau đợi rồi mới xét, để không làm trùng.
                await using var one = await VinaCore.Core.Data.VinaSafeMigrator.LockStartupAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.GetConnectionString()!, "minipay-recurring", stoppingToken);
                var svc = scope.ServiceProvider.GetRequiredService<RecurringBillingService>();
                await svc.ProcessDueSchedulesAllOrgsAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "AutoRenewalWorker cycle failed.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
