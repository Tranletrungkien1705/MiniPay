using System.Security.Claims;
using MiniPay.Data;
using MiniPay.Services;

namespace MiniPay.Endpoints;

public static class DunningEndpoints
{
    public sealed record DunningRunRequest(bool DryRun = false);
    public sealed record DunningLogActionRequest(string? Note = null);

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
        });

        return endpoints;
    }

    private static string ResolveActor(ClaimsPrincipal user) =>
        user.FindFirst("email")?.Value
        ?? user.Identity?.Name
        ?? "treasurer@minipay.vn";
}
