using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniPay.Data;
using MiniPay.Services;

namespace MiniPay.Endpoints;

public static class RecurringBillingEndpoints
{
    public static IEndpointRouteBuilder MapRecurringBillingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        MapGroup(endpoints.MapGroup("/api/v1/recurring-schedules").WithTags("Recurring Billing").RequireAuthorization());
        MapGroup(endpoints.MapGroup("/api/v1/subscriptions").WithTags("Subscriptions").RequireAuthorization());
        return endpoints;
    }

    private static void MapGroup(RouteGroupBuilder g)
    {
        g.MapGet("", async (
            RecurringBillingService svc,
            ITenantContext tc,
            string? status,
            string? interval,
            string? q,
            int page = 1,
            int pageSize = 15,
            CancellationToken ct = default) =>
        {
            var result = await svc.GetSchedulesAsync(tc.OrgId, status, interval, q, page, pageSize, ct);
            return Results.Ok(result);
        });

        g.MapPost("", async (
            UpsertBillingScheduleRequest req,
            RecurringBillingService svc,
            ITenantContext tc,
            ClaimsPrincipal user,
            CancellationToken ct) =>
        {
            var actor = ResolveActor(user);
            var (ok, error, item) = await svc.CreateScheduleAsync(tc.OrgId, req, actor, ct);
            if (!ok) return Results.BadRequest(new { error });

            return Results.Ok(new
            {
                ok = true,
                item,
                message = $"Đã tạo lịch thu định kỳ {item!.ScheduleCode} cho {item.CustomerName}."
            });
        });

        g.MapPut("/{id:long}", async (
            long id,
            UpsertBillingScheduleRequest req,
            RecurringBillingService svc,
            ITenantContext tc,
            ClaimsPrincipal user,
            CancellationToken ct) =>
        {
            var actor = ResolveActor(user);
            var (found, error, item) = await svc.UpdateScheduleAsync(tc.OrgId, id, req, actor, ct);
            if (!found) return Results.NotFound(new { error });
            if (error is not null) return Results.BadRequest(new { error });

            return Results.Ok(new
            {
                ok = true,
                item,
                message = $"Đã cập nhật lịch thu định kỳ {item!.ScheduleCode}."
            });
        });

        g.MapPost("/{id:long}/pause", async (
            long id,
            PauseScheduleRequest? req,
            RecurringBillingService svc,
            ITenantContext tc,
            ClaimsPrincipal user,
            CancellationToken ct) =>
        {
            var actor = ResolveActor(user);
            var (found, error, item) = await svc.PauseScheduleAsync(tc.OrgId, id, req?.Reason, actor, ct);
            if (!found) return Results.NotFound(new { error });

            return Results.Ok(new
            {
                ok = true,
                item,
                message = error ?? $"Đã tạm dừng thuê bao {item!.ScheduleCode}."
            });
        });

        g.MapPost("/{id:long}/resume", async (
            long id,
            RecurringBillingService svc,
            ITenantContext tc,
            ClaimsPrincipal user,
            CancellationToken ct) =>
        {
            var actor = ResolveActor(user);
            var (found, error, item) = await svc.ResumeScheduleAsync(tc.OrgId, id, actor, ct);
            if (!found) return Results.NotFound(new { error });

            return Results.Ok(new
            {
                ok = true,
                item,
                message = error ?? $"Đã kích hoạt lại thuê bao {item!.ScheduleCode}."
            });
        });

        g.MapPost("/{id:long}/run-now", async (
            long id,
            RecurringBillingService svc,
            ITenantContext tc,
            ClaimsPrincipal user,
            CancellationToken ct) =>
        {
            var actor = ResolveActor(user);
            var (found, error, schedule, invoice, run) = await svc.RunScheduleNowAsync(tc.OrgId, id, actor, ct);
            if (!found) return Results.NotFound(new { error });
            if (error is not null) return Results.BadRequest(new { error });

            return Results.Ok(new
            {
                ok = true,
                schedule,
                invoice,
                run,
                message = $"Đã phát hành hóa đơn định kỳ {invoice!.InvoiceCode} ({invoice.TotalAmountVnd:N0} đ) kèm VietQR."
            });
        });

        g.MapPost("/run-due", async (
            RecurringBillingService svc,
            ITenantContext tc,
            ClaimsPrincipal user,
            CancellationToken ct) =>
        {
            var actor = ResolveActor(user);
            var result = await svc.RunDueSchedulesAsync(tc.OrgId, "Manual", actor, ct);
            return Results.Ok(result);
        });

        g.MapGet("/forecast", async (
            RecurringBillingService svc,
            ITenantContext tc,
            int months = 6,
            CancellationToken ct = default) =>
        {
            var result = await svc.GetForecastAsync(tc.OrgId, months, ct);
            return Results.Ok(result);
        });

        g.MapGet("/plans", async (
            RecurringBillingService svc,
            ITenantContext tc,
            CancellationToken ct) =>
        {
            var items = await svc.GetPlansAsync(tc.OrgId, ct);
            return Results.Ok(new { items, totalCount = items.Count });
        });

        g.MapPost("/plans", async (
            CreateSubscriptionPlanRequest req,
            RecurringBillingService svc,
            ITenantContext tc,
            ClaimsPrincipal user,
            CancellationToken ct) =>
        {
            var actor = ResolveActor(user);
            var (ok, error, plan) = await svc.CreatePlanAsync(tc.OrgId, req, actor, ct);
            if (!ok) return Results.BadRequest(new { error });
            return Results.Ok(new { ok = true, item = plan, message = $"Đã tạo gói cước {plan!.PlanCode}." });
        });

        g.MapGet("/invoices", async (
            RecurringBillingService svc,
            ITenantContext tc,
            string? status,
            string? q,
            int page = 1,
            int pageSize = 15,
            CancellationToken ct = default) =>
        {
            var result = await svc.GetInvoicesAsync(tc.OrgId, status, q, page, pageSize, ct);
            return Results.Ok(result);
        });

        g.MapGet("/history", async (
            RecurringBillingService svc,
            ITenantContext tc,
            int page = 1,
            int pageSize = 15,
            CancellationToken ct = default) =>
        {
            var result = await svc.GetRunHistoryAsync(tc.OrgId, page, pageSize, ct);
            return Results.Ok(result);
        });

        g.MapGet("/export.xlsx", async (AppDbContext db, ITenantContext tc, ExportService exp, CancellationToken ct) =>
        {
            var rows = await db.BillingSchedules.AsNoTracking()
                .Where(s => s.OrgId == tc.OrgId)
                .OrderByDescending(s => s.UpdatedAtUtc)
                .ToListAsync(ct);

            var bytes = exp.BuildGenericTableExcel(
                "ThuPhiDinhKy",
                ["Mã lịch", "Khách hàng", "Gói cước", "Chu kỳ", "Số tiền (VND)", "Trạng thái", "Kỳ tiếp theo", "Số kỳ đã chạy", "Tổng đã thu (VND)"],
                rows.Select(s => new object?[]
                {
                    s.ScheduleCode, s.CustomerName, s.PlanName, $"{s.IntervalCount} {s.IntervalUnit}",
                    s.AmountVnd, s.Status, s.NextRunAtUtc.ToString("yyyy-MM-dd HH:mm"), s.TotalRunsCount, s.TotalBilledVnd
                }));

            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"minipay-recurring-billing-{DateTime.Now:yyyyMMdd}.xlsx");
        });

        g.MapGet("/export.pdf", async (AppDbContext db, ITenantContext tc, ExportService exp, CancellationToken ct) =>
        {
            var rows = await db.BillingSchedules.AsNoTracking()
                .Where(s => s.OrgId == tc.OrgId)
                .OrderByDescending(s => s.UpdatedAtUtc)
                .ToListAsync(ct);

            var bytes = exp.BuildTablePdf(
                "BÁO CÁO LỊCH THU PHÍ ĐỊNH KỲ & THUÊ BAO (RECURRING BILLING)",
                $"Tổng lịch thu: {rows.Count} | Đang hoạt động: {rows.Count(r => r.Status == "Active")}",
                [
                    ("TỔNG THUÊ BAO", rows.Count.ToString(), "#0F766E"),
                    ("HOẠT ĐỘNG", rows.Count(r => r.Status == "Active").ToString(), "#059669"),
                    ("TẠM DỪNG", rows.Count(r => r.Status == "Paused").ToString(), "#D97706"),
                    ("TỔNG ĐÃ THU", $"{rows.Sum(r => r.TotalBilledVnd):N0} đ", "#0284C7")
                ],
                ["Mã lịch", "Khách hàng", "Gói cước", "Chu kỳ", "Giá trị/Kỳ", "Trạng thái", "Kỳ tới"],
                [1.3, 2.0, 2.0, 1.0, 1.2, 0.9, 1.2],
                [false, false, false, false, true, false, false],
                rows.Select(s => new[]
                {
                    s.ScheduleCode, s.CustomerName, s.PlanName, s.IntervalUnit,
                    $"{s.AmountVnd:N0}", s.Status, s.NextRunAtUtc.ToString("dd/MM/yyyy")
                }).ToList());

            return Results.File(bytes, "application/pdf", $"minipay-recurring-billing-{DateTime.Now:yyyyMMdd}.pdf");
        });
    }

    private static string ResolveActor(ClaimsPrincipal user) =>
        user.FindFirst("email")?.Value
        ?? user.Identity?.Name
        ?? "treasurer@minipay.vn";
}
