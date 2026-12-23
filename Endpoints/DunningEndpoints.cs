using System.Security.Claims;
using MiniPay.Data;
using MiniPay.Services;
using static MiniPay.Endpoints.EnterpriseFlowEndpoints;

namespace MiniPay.Endpoints;

public static class DunningEndpoints
{
    public sealed record DunningRunRequest(bool DryRun = false);
    public sealed record DunningLogActionRequest(string? Note = null);
    public sealed record PauseInvoiceDunningRequest(bool? Paused = null, string? Reason = null);

    public static IEndpointRouteBuilder MapDunningEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var g = endpoints.MapGroup("/api/v1/dunning")
            .WithTags("Dunning & Overdue Chase")
            .RequireAuthorization();

        g.MapGet("/rules", async (DunningService svc, ITenantContext tc, CancellationToken ct) =>
        {
            var rules = await svc.GetRulesAsync(tc.OrgId, ct);
            return Results.Ok(new
            {
                items = rules,
                totalCount = rules.Count,
                enabledCount = rules.Count(r => r.IsEnabled)
            });
        });

        g.MapGet("/schedules", async (DunningService svc, ITenantContext tc, CancellationToken ct) =>
        {
            var rules = await svc.GetRulesAsync(tc.OrgId, ct);
            return Results.Ok(new
            {
                items = rules,
                totalCount = rules.Count,
                enabledCount = rules.Count(r => r.IsEnabled)
            });
        });

        g.MapPut("/schedules/{id:long}", async (
            long id,
            UpdateDunningScheduleDto req,
            DunningService svc,
            ITenantContext tc,
            ClaimsPrincipal user,
            CancellationToken ct) =>
        {
            var actor = ResolveActor(user);
            var (found, error, rule) = await svc.UpdateScheduleAsync(tc.OrgId, id, req, actor, ct);
            if (!found) return Results.NotFound(new { error });
            if (error is not null) return Results.BadRequest(new { error });

            return Results.Ok(new
            {
                ok = true,
                item = rule,
                message = $"Đã cập nhật lịch trình nhắc nợ {rule!.RuleCode} ({rule.StageLabel})."
            });
        });

        g.MapPut("/schedules/{id:long}/toggle", async (
            long id,
            DunningService svc,
            ITenantContext tc,
            ClaimsPrincipal user,
            CancellationToken ct) =>
        {
            var actor = ResolveActor(user);
            var rule = await svc.ToggleRuleAsync(tc.OrgId, id, actor, ct);
            if (rule is null)
                return Results.NotFound(new { error = $"Không tìm thấy lịch trình nhắc nợ #{id}." });

            return Results.Ok(new
            {
                ok = true,
                item = rule,
                message = $"Đã {(rule.IsEnabled ? "bật" : "tắt")} lịch trình {rule.RuleCode} ({rule.StageLabel})."
            });
        });

        g.MapPut("/rules/{id:long}/toggle", async (
            long id,
            DunningService svc,
            ITenantContext tc,
            ClaimsPrincipal user,
            CancellationToken ct) =>
        {
            var actor = ResolveActor(user);
            var rule = await svc.ToggleRuleAsync(tc.OrgId, id, actor, ct);
            if (rule is null)
                return Results.NotFound(new { error = $"Không tìm thấy quy tắc nhắc nợ #{id}." });

            return Results.Ok(new
            {
                ok = true,
                item = rule,
                message = $"Đã {(rule.IsEnabled ? "bật" : "tắt")} quy tắc {rule.RuleCode} ({rule.StageLabel})."
            });
        });

        g.MapGet("/candidates", async (DunningService svc, ITenantContext tc, CancellationToken ct) =>
        {
            var candidates = await svc.GetCandidatesAsync(tc.OrgId, ct);
            return Results.Ok(new
            {
                items = candidates,
                totalCount = candidates.Count,
                summary = new
                {
                    totalCandidates = candidates.Count,
                    actionableCount = candidates.Count(c => c.Actionable),
                    totalPrincipalAmount = candidates.Sum(c => c.PrincipalAmount),
                    totalEstimatedLateFee = candidates.Sum(c => c.LateFeeAmount)
                }
            });
        });

        g.MapPost("/run", async (
            DunningRunRequest? req,
            DunningService svc,
            ITenantContext tc,
            ClaimsPrincipal user,
            CancellationToken ct) =>
        {
            var dryRun = req?.DryRun ?? false;
            var actor = ResolveActor(user);
            var result = await svc.RunSweepAsync(tc.OrgId, dryRun, actor, ct);
            return Results.Ok(result);
        });

        g.MapGet("/run-preview", async (
            DunningService svc,
            ITenantContext tc,
            ClaimsPrincipal user,
            CancellationToken ct) =>
        {
            var actor = ResolveActor(user);
            var result = await svc.RunSweepAsync(tc.OrgId, dryRun: true, actor, ct);
            return Results.Ok(result);
        });

        g.MapPost("/run-preview", async (
            DunningService svc,
            ITenantContext tc,
            ClaimsPrincipal user,
            CancellationToken ct) =>
        {
            var actor = ResolveActor(user);
            var result = await svc.RunSweepAsync(tc.OrgId, dryRun: true, actor, ct);
            return Results.Ok(result);
        });

        g.MapGet("/invoices/{invoiceRef}/history", async (
            string invoiceRef,
            DunningService svc,
            ITenantContext tc,
            CancellationToken ct) =>
        {
            var history = await svc.GetInvoiceChaseHistoryAsync(tc.OrgId, invoiceRef, ct);
            return Results.Ok(history);
        });

        g.MapGet("/logs", async (
            DunningService svc,
            ITenantContext tc,
            int? stage,
            string? status,
            string? q,
            int page = 1,
            int pageSize = 15,
            CancellationToken ct = default) =>
        {
            var result = await svc.GetLogsAsync(tc.OrgId, stage, status, q, page, pageSize, ct);
            return Results.Ok(result);
        });

        g.MapPost("/logs/{id:long}/escalate", async (
            long id,
            DunningLogActionRequest? req,
            DunningService svc,
            ITenantContext tc,
            ClaimsPrincipal user,
            CancellationToken ct) =>
        {
            var actor = ResolveActor(user);
            var (found, error, log) = await svc.EscalateLogAsync(tc.OrgId, id, req?.Note, actor, ct);
            if (!found) return Results.NotFound(new { error });
            if (error is not null) return Results.BadRequest(new { error });

            return Results.Ok(new
            {
                ok = true,
                item = log,
                message = $"Đã chuyển cấp xử lý hồ sơ {log!.InvoiceRef} sang trạng thái Escalated."
            });
        });

        g.MapPost("/logs/{id:long}/settle", async (
            long id,
            DunningLogActionRequest? req,
            DunningService svc,
            ITenantContext tc,
            ClaimsPrincipal user,
            CancellationToken ct) =>
        {
            var actor = ResolveActor(user);
            var (found, error, log) = await svc.SettleLogAsync(tc.OrgId, id, req?.Note, actor, ct);
            if (!found) return Results.NotFound(new { error });
            if (error is not null) return Results.BadRequest(new { error });

            return Results.Ok(new
            {
                ok = true,
                item = log,
                message = $"Đã ghi nhận tất toán công nợ quá hạn cho hóa đơn {log!.InvoiceRef}."
            });
        }).RequireMoneyRole();

        endpoints.MapPost("/api/v1/invoices/{id}/dunning/pause", async (
            string id,
            PauseInvoiceDunningRequest? req,
            DunningService svc,
            ITenantContext tc,
            ClaimsPrincipal user,
            CancellationToken ct) =>
        {
            var actor = ResolveActor(user);
            var (found, error, pauseState) = await svc.ToggleInvoicePauseAsync(tc.OrgId, id, req?.Paused, req?.Reason, actor, ct);
            if (!found) return Results.NotFound(new { error });
            if (error is not null) return Results.BadRequest(new { error });

            return Results.Ok(new
            {
                ok = true,
                item = pauseState,
                isPaused = pauseState!.IsPaused,
                message = pauseState.IsPaused
                    ? $"Đã tạm dừng nhắc nợ tự động cho hóa đơn {pauseState.InvoiceRef}."
                    : $"Đã kích hoạt lại nhắc nợ tự động cho hóa đơn {pauseState.InvoiceRef}."
            });
        }).WithTags("Dunning & Overdue Chase").RequireAuthorization();

        endpoints.MapPut("/api/v1/invoices/{id}/dunning/pause", async (
            string id,
            PauseInvoiceDunningRequest? req,
            DunningService svc,
            ITenantContext tc,
            ClaimsPrincipal user,
            CancellationToken ct) =>
        {
            var actor = ResolveActor(user);
            var (found, error, pauseState) = await svc.ToggleInvoicePauseAsync(tc.OrgId, id, req?.Paused, req?.Reason, actor, ct);
            if (!found) return Results.NotFound(new { error });
            if (error is not null) return Results.BadRequest(new { error });

            return Results.Ok(new
            {
                ok = true,
                item = pauseState,
                isPaused = pauseState!.IsPaused,
                message = pauseState.IsPaused
                    ? $"Đã tạm dừng nhắc nợ tự động cho hóa đơn {pauseState.InvoiceRef}."
                    : $"Đã kích hoạt lại nhắc nợ tự động cho hóa đơn {pauseState.InvoiceRef}."
            });
        }).WithTags("Dunning & Overdue Chase").RequireAuthorization();

        return endpoints;
    }

    private static string ResolveActor(ClaimsPrincipal user) => EnterpriseFlowEndpoints.GetActorEmail(user);
}
