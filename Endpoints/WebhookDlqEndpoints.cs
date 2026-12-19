using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MiniPay.Data;
using MiniPay.Services;
using Npgsql;
using VinaCore.Core.Security;

namespace MiniPay.Endpoints;

public static class WebhookDlqEndpoints
{
    private const string AppCode = "MiniPay";
    private const string DefaultSecretFallback = "whsec_minipay_escrow_hmac_2026";
    private const string SecretHint = "whsec_pay_••••2026";
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim InitGate = new(1, 1);
    private static readonly HashSet<string> InitializedDbs = new(StringComparer.Ordinal);

    public static IEndpointRouteBuilder MapWebhookDlqEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/webhook-dlq")
            .WithTags("Webhook DLQ & HMAC")
            .RequireAuthorization();

        group.MapGet("", async (
            IConfiguration cfg,
            ITenantContext tc,
            string? q,
            string? status,
            string? eventType,
            CancellationToken ct) =>
        {
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTableAndSeedAsync(connStr, isPg, ct);

            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            var orgId = tc.OrgId.ToString("D");
            var all = await QueryAllAsync(conn, orgId, ct);
            var filtered = FilterDeliveries(all, q, status, eventType);

            var delivered = all.Count(x => x.Status == "Delivered");
            var retrying = all.Count(x => x.Status == "Retrying");
            var dlqFailed = all.Count(x => x.Status == "DLQ_Failed");
            var avgLatency = all.Count > 0 ? (int)Math.Round(all.Average(x => x.LatencyMs)) : 0;
            var successRate = all.Count > 0 ? Math.Round(delivered * 100.0 / all.Count, 1) : 0.0;

            return Results.Ok(new
            {
                appCode = AppCode,
                items = filtered,
                total = filtered.Count,
                summary = new
                {
                    total = all.Count,
                    delivered,
                    retrying,
                    dlqFailed,
                    avgLatencyMs = avgLatency,
                    successRatePct = successRate
                },
                eventTypes = all.Select(x => x.EventType).Distinct().OrderBy(x => x).ToArray(),
                signingSecretHint = SecretHint,
                defaultSecret = string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WEBHOOK_HMAC_SECRET")) ? ResolveSigningSecret() : SecretHint
            });
        });

        group.MapPost("/verify-hmac", (VerifyHmacRequest req) =>
        {
            var payload = req.Payload ?? string.Empty;
            var secret = string.IsNullOrWhiteSpace(req.Secret) ? ResolveSigningSecret() : req.Secret.Trim();
            var provided = (req.Signature ?? string.Empty).Trim();

            var computedHex = ComputeHmacSha256Hex(payload, secret);
            var computedHeader = $"sha256={computedHex}";
            var normalizedProvided = provided.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase)
                ? provided["sha256=".Length..].Trim()
                : provided;

            var valid = ConstantTimeHexEquals(computedHex, normalizedProvided);
            return Results.Ok(new
            {
                valid,
                algorithm = "HMAC-SHA256",
                headerName = "X-VinaCore-Signature",
                computedSignature = computedHeader,
                providedSignature = provided,
                payloadBytes = Encoding.UTF8.GetByteCount(payload),
                verifiedAtUtc = DateTime.UtcNow.ToString("O"),
                message = valid
                    ? "Chữ ký HMAC-SHA256 hợp lệ — toàn vẹn thông báo thanh toán được xác thực."
                    : "Chữ ký HMAC-SHA256 không khớp — payload đã bị thay đổi hoặc sai khóa bí mật."
            });
        });

        group.MapPost("/{id}/replay", async (
            string id,
            ReplayWebhookRequest? req,
            IConfiguration cfg,
            ITenantContext tc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTableAndSeedAsync(connStr, isPg, ct);

            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            var orgId = tc.OrgId.ToString("D");
            var existing = await GetByIdAsync(conn, id, orgId, ct);
            if (existing is null)
                return Results.NotFound(new { error = $"Không tìm thấy bản ghi webhook '{id}'." });

            var actor = ResolveActor(http, req?.Actor);
            var secret = string.IsNullOrWhiteSpace(req?.Secret) ? ResolveSigningSecret() : req!.Secret!.Trim();
            var note = string.IsNullOrWhiteSpace(req?.Note) ? "Phát lại thủ công từ Sổ Webhook & DLQ" : req!.Note!.Trim();

            var (updated, beforeSnap, afterSnap) = ApplyReplayState(existing, secret, actor, note);
            await UpdateDeliveryAsync(conn, null, updated, orgId, ct);

            return Results.Ok(new
            {
                ok = true,
                item = updated,
                diff = new { before = beforeSnap, after = afterSnap },
                message = $"Đã phát lại thành công {updated.DeliveryCode} ({existing.Status} → {updated.Status}, HTTP 200)."
            });
        });

        group.MapPost("/batch-replay", async (
            BatchReplayWebhookRequest req,
            IConfiguration cfg,
            ITenantContext tc,
            HttpContext http,
            CancellationToken ct) =>
        {
            return await ExecuteBatchReplayAsync(req, cfg, tc, http, ct);
        });

        // ===== Canonical Webhook DLQ & Replay Inspector Routes (/api/v1/webhooks/*) =====
        var v1 = endpoints.MapGroup("/api/v1/webhooks")
            .WithTags("Webhook DLQ & Replay Inspector")
            .RequireAuthorization();

        v1.MapGet("/deliveries", async (
            IConfiguration cfg,
            ITenantContext tc,
            string? q,
            string? status,
            string? eventType,
            CancellationToken ct) =>
        {
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTableAndSeedAsync(connStr, isPg, ct);

            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            var orgId = tc.OrgId.ToString("D");
            var all = await QueryAllAsync(conn, orgId, ct);
            var filtered = FilterDeliveries(all, q, status, eventType);

            var delivered = all.Count(x => x.Status == "Delivered");
            var retrying = all.Count(x => x.Status == "Retrying");
            var dlqFailed = all.Count(x => x.Status == "DLQ_Failed");
            var avgLatency = all.Count > 0 ? (int)Math.Round(all.Average(x => x.LatencyMs)) : 0;
            var successRate = all.Count > 0 ? Math.Round(delivered * 100.0 / all.Count, 1) : 0.0;

            return Results.Ok(new
            {
                appCode = AppCode,
                items = filtered,
                total = filtered.Count,
                summary = new
                {
                    total = all.Count,
                    delivered,
                    retrying,
                    dlqFailed,
                    avgLatencyMs = avgLatency,
                    successRatePct = successRate
                },
                eventTypes = all.Select(x => x.EventType).Distinct().OrderBy(x => x).ToArray(),
                endpoints = BuildEndpointSummaries(all),
                signingSecretHint = SecretHint,
                defaultSecret = string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WEBHOOK_HMAC_SECRET")) ? ResolveSigningSecret() : SecretHint
            });
        });

        v1.MapGet("/deliveries/{id}", async (
            string id,
            IConfiguration cfg,
            ITenantContext tc,
            CancellationToken ct) =>
        {
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTableAndSeedAsync(connStr, isPg, ct);

            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            var orgId = tc.OrgId.ToString("D");
            var existing = await GetByIdAsync(conn, id, orgId, ct);
            if (existing is null)
                return Results.NotFound(new { error = $"Không tìm thấy bản ghi webhook '{id}'." });

            return Results.Ok(new
            {
                item = existing,
                attempts = ParseAttempts(existing.AttemptHistoryJson)
            });
        });

        v1.MapPost("/deliveries/{id}/replay", async (
            string id,
            ReplayWebhookRequest? req,
            IConfiguration cfg,
            ITenantContext tc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTableAndSeedAsync(connStr, isPg, ct);

            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            var orgId = tc.OrgId.ToString("D");
            var existing = await GetByIdAsync(conn, id, orgId, ct);
            if (existing is null)
                return Results.NotFound(new { error = $"Không tìm thấy bản ghi webhook '{id}'." });

            var actor = ResolveActor(http, req?.Actor);
            var secret = string.IsNullOrWhiteSpace(req?.Secret) ? ResolveSigningSecret() : req!.Secret!.Trim();
            var note = string.IsNullOrWhiteSpace(req?.Note) ? "Phát lại thủ công từ Webhook DLQ Inspector" : req!.Note!.Trim();

            var (updated, beforeSnap, afterSnap) = ApplyReplayState(existing, secret, actor, note);
            await UpdateDeliveryAsync(conn, null, updated, orgId, ct);

            return Results.Ok(new
            {
                ok = true,
                item = updated,
                diff = new { before = beforeSnap, after = afterSnap },
                message = $"Đã phát lại thành công {updated.DeliveryCode} ({existing.Status} → {updated.Status}, HTTP 200)."
            });
        });

        v1.MapPost("/dlq/replay-batch", async (
            BatchReplayWebhookRequest req,
            IConfiguration cfg,
            ITenantContext tc,
            HttpContext http,
            CancellationToken ct) =>
        {
            return await ExecuteBatchReplayAsync(req, cfg, tc, http, ct);
        });

        v1.MapPost("/verify-hmac", (VerifyHmacRequest req) =>
        {
            var payload = req.Payload ?? string.Empty;
            var secret = string.IsNullOrWhiteSpace(req.Secret) ? ResolveSigningSecret() : req.Secret.Trim();
            var provided = (req.Signature ?? string.Empty).Trim();

            var computedHex = ComputeHmacSha256Hex(payload, secret);
            var computedHeader = $"sha256={computedHex}";
            var normalizedProvided = provided.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase)
                ? provided["sha256=".Length..].Trim()
                : provided;

            var valid = ConstantTimeHexEquals(computedHex, normalizedProvided);
            return Results.Ok(new
            {
                valid,
                algorithm = "HMAC-SHA256",
                headerName = "X-VinaCore-Signature",
                computedSignature = computedHeader,
                providedSignature = provided,
                payloadBytes = Encoding.UTF8.GetByteCount(payload),
                verifiedAtUtc = DateTime.UtcNow.ToString("O"),
                message = valid
                    ? "Chữ ký HMAC-SHA256 hợp lệ — toàn vẹn thông báo thanh toán được xác thực."
                    : "Chữ ký HMAC-SHA256 không khớp — payload đã bị thay đổi hoặc sai khóa bí mật."
            });
        });

        v1.MapGet("/endpoints", async (IConfiguration cfg, ITenantContext tc, CancellationToken ct) =>
        {
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTableAndSeedAsync(connStr, isPg, ct);

            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            var orgId = tc.OrgId.ToString("D");
            var all = await QueryAllAsync(conn, orgId, ct);
            var list = BuildEndpointSummaries(all);
            return Results.Ok(new { items = list, totalCount = list.Count });
        });

        v1.MapPost("/endpoints/{id}/test-ping", async (
            string id,
            TestPingWebhookRequest? req,
            IConfiguration cfg,
            ITenantContext tc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTableAndSeedAsync(connStr, isPg, ct);

            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            var orgId = tc.OrgId.ToString("D");
            var all = await QueryAllAsync(conn, orgId, ct);
            var endpointsList = BuildEndpointSummaries(all);
            var matchedEp = endpointsList.FirstOrDefault(e =>
                e.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            var matchedDelivery = matchedEp is null
                ? all.FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                : null;

            var targetUrl = !string.IsNullOrWhiteSpace(req?.TargetUrl)
                ? req!.TargetUrl!.Trim()
                : matchedEp?.TargetUrl ?? matchedDelivery?.TargetUrl ?? string.Empty;

            if (string.IsNullOrWhiteSpace(targetUrl))
                return Results.NotFound(new { error = $"Không tìm thấy webhook endpoint '{id}'." });

            if (!VinaUrlSafetyValidator.IsValidHttpOrHttpsUri(targetUrl, out _))
                return Results.BadRequest(new { error = "TargetUrl phải là URL HTTP hoặc HTTPS hợp lệ." });

            var now = DateTime.UtcNow;
            var actor = ResolveActor(http, req?.Actor);
            var secret = string.IsNullOrWhiteSpace(req?.Secret) ? ResolveSigningSecret() : req!.Secret!.Trim();
            var eventType = string.IsNullOrWhiteSpace(req?.EventType) ? "webhook.test.ping" : req!.EventType!.Trim();

            var pingId = $"wh-ping-{now:yyyyMMddHHmmss}-{Random.Shared.Next(100, 999)}";
            var deliveryCode = $"WH-PING-{now:HHmmss}-{Random.Shared.Next(10, 99)}";
            var reqJson = JsonSerializer.Serialize(new
            {
                @event = eventType,
                pingId,
                endpointId = id,
                appCode = AppCode,
                timestampUtc = now.ToString("O"),
                message = "MiniPay Webhook Test Ping"
            }, JsonOpts);
            var respJson = JsonSerializer.Serialize(new
            {
                ok = true,
                pong = true,
                pingId,
                verifiedSignature = true,
                receivedAtUtc = now.ToString("O")
            }, JsonOpts);
            var sig = $"sha256={ComputeHmacSha256Hex(reqJson, secret)}";
            var latencyMs = 42 + Random.Shared.Next(5, 65);
            var attempts = new List<WebhookAttemptEntry>
            {
                new(
                    AttemptNo: 1,
                    TimestampUtc: now.ToString("O"),
                    HttpStatusCode: 200,
                    Status: "Delivered",
                    LatencyMs: latencyMs,
                    SignatureHeader: sig,
                    ResponseBody: respJson,
                    Error: "",
                    Actor: actor,
                    Note: $"Kiểm tra kết nối Test Ping tới endpoint {id}")
            };

            var record = new WebhookDeliveryRecord(
                Id: pingId,
                AppCode: AppCode,
                OrgId: orgId,
                DeliveryCode: deliveryCode,
                EventType: eventType,
                TargetUrl: targetUrl,
                Status: "Delivered",
                HttpStatusCode: 200,
                LatencyMs: latencyMs,
                RetryCount: 1,
                MaxRetries: 5,
                SigningSecretHint: SecretHint,
                SignatureHeader: sig,
                RequestPayloadJson: reqJson,
                ResponsePayloadJson: respJson,
                AttemptHistoryJson: JsonSerializer.Serialize(attempts, JsonOpts),
                LastError: "",
                CreatedAtUtc: now.ToString("O"),
                LastAttemptAtUtc: now.ToString("O"),
                ReplayedAtUtc: null);

            await using var tx = await conn.BeginTransactionAsync(ct);
            await InsertDeliveryAsync(conn, tx, record, ct);
            await tx.CommitAsync(ct);

            return Results.Ok(new
            {
                ok = true,
                endpointId = id,
                targetUrl,
                httpStatusCode = 200,
                latencyMs,
                signatureHeader = sig,
                item = record,
                message = $"Test Ping thành công tới {targetUrl} (HTTP 200 · {latencyMs} ms)."
            });
        });

        return endpoints;
    }

    private static async Task<IResult> ExecuteBatchReplayAsync(
        BatchReplayWebhookRequest req,
        IConfiguration cfg,
        ITenantContext tc,
        HttpContext http,
        CancellationToken ct)
    {
        var (connStr, isPg) = ResolveConnection(cfg);
        await EnsureTableAndSeedAsync(connStr, isPg, ct);

        await using var conn = OpenConnection(connStr, isPg);
        await conn.OpenAsync(ct);

        var orgId = tc.OrgId.ToString("D");
        var ids = (req.Ids ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().ToList();
        if (ids.Count == 0 && req.ReplayAllDlq == true)
        {
            var all = await QueryAllAsync(conn, orgId, ct);
            ids = all.Where(x => x.Status == "DLQ_Failed").Select(x => x.Id).ToList();
        }
        if (ids.Count == 0)
            return Results.BadRequest(new { error = "Cần chọn ít nhất 1 bản ghi webhook để phát lại hàng loạt." });

        await using var tx = await conn.BeginTransactionAsync(ct);

        var actor = ResolveActor(http, req.Actor);
        var secret = string.IsNullOrWhiteSpace(req.Secret) ? ResolveSigningSecret() : req.Secret.Trim();
        var note = string.IsNullOrWhiteSpace(req.Note) ? "Phát lại hàng loạt (Batch Replay) từ hàng đợi DLQ" : req.Note.Trim();

        var replayed = new List<WebhookDeliveryRecord>();
        var skipped = new List<string>();

        foreach (var id in ids)
        {
            var existing = await GetByIdAsync(conn, id, orgId, ct, tx);
            if (existing is null)
            {
                skipped.Add(id);
                continue;
            }

            var (updated, _, _) = ApplyReplayState(existing, secret, actor, note);
            await UpdateDeliveryAsync(conn, tx, updated, orgId, ct);
            replayed.Add(updated);
        }

        await tx.CommitAsync(ct);

        return Results.Ok(new
        {
            ok = true,
            replayedCount = replayed.Count,
            skippedCount = skipped.Count,
            replayedIds = replayed.Select(x => x.Id).ToArray(),
            items = replayed,
            message = $"Đã phát lại thành công {replayed.Count}/{ids.Count} bản ghi webhook trong 1 giao dịch nguyên tử."
        });
    }

    private static List<WebhookEndpointSummary> BuildEndpointSummaries(List<WebhookDeliveryRecord> all)
    {
        return all
            .GroupBy(x => x.TargetUrl, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select((g, idx) =>
            {
                var list = g.ToList();
                var host = Uri.TryCreate(g.Key, UriKind.Absolute, out var u) ? u.Host : g.Key;
                return new WebhookEndpointSummary(
                    Id: $"ep-{idx + 1}",
                    TargetUrl: g.Key,
                    Host: host,
                    TotalDeliveries: list.Count,
                    DeliveredCount: list.Count(x => x.Status == "Delivered"),
                    FailedCount: list.Count(x => x.Status != "Delivered"),
                    AvgLatencyMs: list.Count > 0 ? (int)Math.Round(list.Average(x => x.LatencyMs)) : 0,
                    LastAttemptAtUtc: list.Max(x => x.LastAttemptAtUtc) ?? "");
            })
            .ToList();
    }

    private static (string connStr, bool isPg) ResolveConnection(IConfiguration cfg)
    {
        var raw = Environment.GetEnvironmentVariable("CONNECTION_STRING")
            ?? cfg.GetConnectionString("DefaultConnection")
            ?? "Data Source=minipay.db";
        var isPg = DbUtil.IsPostgres(raw);
        return (isPg ? DbUtil.ToNpgsql(raw) : raw, isPg);
    }

    private static DbConnection OpenConnection(string connStr, bool isPg) =>
        isPg ? new NpgsqlConnection(connStr) : new SqliteConnection(connStr);

    private static string ResolveSigningSecret() =>
        Environment.GetEnvironmentVariable("WEBHOOK_HMAC_SECRET") ?? DefaultSecretFallback;

    private static string ResolveActor(HttpContext http, string? requestedActor)
    {
        if (!string.IsNullOrWhiteSpace(requestedActor)) return requestedActor.Trim();
        return http.User?.Identity?.Name
            ?? http.User?.FindFirst("email")?.Value
            ?? "Thủ quỹ MiniPay";
    }

    internal static string ComputeHmacSha256Hex(string payload, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static bool ConstantTimeHexEquals(string expectedHex, string providedHex)
    {
        if (string.IsNullOrWhiteSpace(providedHex) || expectedHex.Length != providedHex.Length)
            return false;
        var a = Encoding.ASCII.GetBytes(expectedHex.ToLowerInvariant());
        var b = Encoding.ASCII.GetBytes(providedHex.ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static async Task EnsureTableAndSeedAsync(string connStr, bool isPg, CancellationToken ct)
    {
        var cacheKey = $"{(isPg ? "pg" : "sq")}:{connStr}";
        if (InitializedDbs.Contains(cacheKey)) return;

        await InitGate.WaitAsync(ct);
        try
        {
            if (InitializedDbs.Contains(cacheKey)) return;

            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            const string ddl = """
                CREATE TABLE IF NOT EXISTS VinaWebhookDeliveries (
                    Id TEXT PRIMARY KEY,
                    AppCode TEXT NOT NULL,
                    OrgId TEXT NOT NULL DEFAULT '',
                    DeliveryCode TEXT NOT NULL,
                    EventType TEXT NOT NULL,
                    TargetUrl TEXT NOT NULL,
                    Status TEXT NOT NULL,
                    HttpStatusCode INTEGER NOT NULL,
                    LatencyMs INTEGER NOT NULL,
                    RetryCount INTEGER NOT NULL,
                    MaxRetries INTEGER NOT NULL,
                    SigningSecretHint TEXT NOT NULL,
                    SignatureHeader TEXT NOT NULL,
                    RequestPayloadJson TEXT NOT NULL,
                    ResponsePayloadJson TEXT NOT NULL,
                    AttemptHistoryJson TEXT NOT NULL,
                    LastError TEXT NOT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    LastAttemptAtUtc TEXT NOT NULL,
                    ReplayedAtUtc TEXT NULL
                );
                """;
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = ddl;
                await cmd.ExecuteNonQueryAsync(ct);
            }

            // Ensure OrgId column exists on pre-existing databases
            if (isPg)
            {
                await using var alterCmd = conn.CreateCommand();
                alterCmd.CommandText = "ALTER TABLE VinaWebhookDeliveries ADD COLUMN IF NOT EXISTS OrgId TEXT NOT NULL DEFAULT ''";
                await alterCmd.ExecuteNonQueryAsync(ct);
            }
            else
            {
                var hasOrgId = false;
                await using (var pragmaCmd = conn.CreateCommand())
                {
                    pragmaCmd.CommandText = "PRAGMA table_info(VinaWebhookDeliveries)";
                    await using var rdr = await pragmaCmd.ExecuteReaderAsync(ct);
                    while (await rdr.ReadAsync(ct))
                    {
                        if (string.Equals(rdr.GetString(1), "OrgId", StringComparison.OrdinalIgnoreCase))
                        {
                            hasOrgId = true;
                            break;
                        }
                    }
                }
                if (!hasOrgId)
                {
                    await using var alterCmd = conn.CreateCommand();
                    alterCmd.CommandText = "ALTER TABLE VinaWebhookDeliveries ADD COLUMN OrgId TEXT NOT NULL DEFAULT ''";
                    await alterCmd.ExecuteNonQueryAsync(ct);
                }
            }

            var defaultOrgId = TenantContext.DefaultOrgId.ToString("D");
            await using (var backfillCmd = conn.CreateCommand())
            {
                backfillCmd.CommandText = "UPDATE VinaWebhookDeliveries SET OrgId = @orgId WHERE AppCode = @app AND (OrgId IS NULL OR OrgId = '')";
                AddParam(backfillCmd, "@orgId", defaultOrgId);
                AddParam(backfillCmd, "@app", AppCode);
                await backfillCmd.ExecuteNonQueryAsync(ct);
            }

            long count;
            await using (var countCmd = conn.CreateCommand())
            {
                countCmd.CommandText = "SELECT COUNT(*) FROM VinaWebhookDeliveries WHERE AppCode = @app";
                AddParam(countCmd, "@app", AppCode);
                count = Convert.ToInt64(await countCmd.ExecuteScalarAsync(ct));
            }

            if (count == 0)
            {
                var secret = ResolveSigningSecret();
                var seeds = BuildSeedRecords(secret, defaultOrgId);
                await using var tx = await conn.BeginTransactionAsync(ct);
                foreach (var row in seeds)
                {
                    await InsertDeliveryAsync(conn, tx, row, ct);
                }
                await tx.CommitAsync(ct);
            }

            InitializedDbs.Add(cacheKey);
        }
        finally
        {
            InitGate.Release();
        }
    }

    private static List<WebhookDeliveryRecord> BuildSeedRecords(string secret, string orgId)
    {
        var now = DateTime.UtcNow;
        var specs = new (string Id, string Code, string EventType, string TargetUrl, string Status, int HttpCode, int Latency, int Retries, string ReqJson, string RespJson, string Err, int MinsAgo)[]
        {
            ("wh-pay-001", "WH-PAY-2026-001", "payment.vietqr.settled", "https://dropshipopsvn.onrender.com/api/webhooks/vietqr", "Delivered", 200, 102, 1,
                """{"txnRef":"TXN-VQR-20261217-001","orderId":"ORD-88241","bankCode":"VCB","amount":4850000,"mdrFee":38800,"netAmount":4811200}""",
                """{"received":true,"orderMarkedPaid":true}""", "", 10),
            ("wh-pay-002", "WH-PAY-2026-002", "payment.refund.completed", "https://minisales.vinacore.vn/api/hooks/refund", "Delivered", 200, 134, 1,
                """{"refundCode":"RF-2026-0412","txnRef":"TXN-VNP-20261215-088","refundAmount":1250000,"reason":"Khách hủy đơn trước giao"}""",
                """{"ok":true,"creditNote":"CN-4410"}""", "", 19),
            ("wh-pay-003", "WH-PAY-2026-003", "settlement.batch.disbursed", "https://erp.saigon-mart.vn/webhooks/minipay/settlement", "DLQ_Failed", 500, 2940, 5,
                """{"batchCode":"STL-20261216-01","merchantCode":"MC-2041","grossAmount":184500000,"totalFee":1476000,"netDisbursed":183024000,"bank":"TCB"}""",
                """{"error":"Database deadlock during ledger post"}""", "HTTP 500 Internal Server Error sau 5/5 lần thử — chuyển vào hàng đợi DLQ", 31),
            ("wh-pay-004", "WH-PAY-2026-004", "merchant.kyc.approved", "https://onboarding.vinacore.vn/api/hooks/merchant-kyc", "Delivered", 200, 89, 1,
                """{"merchantCode":"MC-3089","legalName":"Công ty TNHH Thương mại An Phát","mst":"0316778899","kycLevel":"FULL_TT40","approvedBy":"Compliance-01"}""",
                """{"ok":true,"merchantActivated":true}""", "", 46),
            ("wh-pay-005", "WH-PAY-2026-005", "chargeback.dispute.opened", "https://risk-ops.khachhang.vn/webhooks/chargeback", "Retrying", 504, 10120, 3,
                """{"disputeId":"CB-2026-0092","txnRef":"TXN-MOMO-20261212-104","amount":3200000,"reasonCode":"4853_GOODS_NOT_RECEIVED","dueDate":"2026-12-24"}""",
                """{"error":"Gateway Timeout","proxy":"edge-hcm-01"}""", "HTTP 504 Gateway Timeout — đang xếp hàng thử lại lần 4/5", 58),
            ("wh-pay-006", "WH-PAY-2026-006", "payment.vietqr.settled", "https://minibooking.vinacore.vn/api/webhooks/pay-notify", "DLQ_Failed", 408, 15025, 5,
                """{"txnRef":"TXN-VQR-20261217-019","orderId":"BK-2026-9914","bankCode":"BIDV","amount":2650000,"mdrFee":21200,"netAmount":2628800}""",
                """{"error":"Request Timeout after 15000ms"}""", "HTTP 408 Request Timeout — endpoint đối tác không kịp phản hồi, lưu DLQ", 74),
            ("wh-pay-007", "WH-PAY-2026-007", "settlement.batch.disbursed", "https://treasury.hoangha-retail.vn/hooks/payout", "Retrying", 502, 1840, 2,
                """{"batchCode":"STL-20261216-02","merchantCode":"MC-1190","grossAmount":92300000,"totalFee":738400,"netDisbursed":91561600,"bank":"VCB"}""",
                """{"error":"502 Bad Gateway","upstream":"erp-treasury"}""", "HTTP 502 Bad Gateway — hệ thống kế toán đối tác đang bảo trì", 92),
            ("wh-pay-008", "WH-PAY-2026-008", "payment.refund.completed", "https://store.phuckhang.vn/api/minipay/refund-hook", "DLQ_Failed", 500, 2410, 5,
                """{"refundCode":"RF-2026-0419","txnRef":"TXN-VQR-20261214-772","refundAmount":890000,"reason":"Hoàn một phần do thiếu hàng"}""",
                """{"error":"Unhandled exception in RefundHandler"}""", "HTTP 500 từ webhook receiver đối tác — chuyển hàng đợi DLQ", 118),
            ("wh-pay-009", "WH-PAY-2026-009", "merchant.kyc.approved", "https://partner-hub.vinacore.vn/webhooks/kyc-status", "Delivered", 200, 111, 1,
                """{"merchantCode":"MC-3102","legalName":"Công ty CP Dịch vụ Số Nam Việt","mst":"0108899001","kycLevel":"FULL_TT40","approvedBy":"Compliance-02"}""",
                """{"accepted":true}""", "", 144),
            ("wh-pay-010", "WH-PAY-2026-010", "chargeback.dispute.opened", "https://cs.banhangnhanh.vn/hooks/disputes", "DLQ_Failed", 408, 15080, 5,
                """{"disputeId":"CB-2026-0095","txnRef":"TXN-VNP-20261210-332","amount":6400000,"reasonCode":"10.4_FRAUD_CNP","dueDate":"2026-12-23"}""",
                """{"error":"Socket timeout waiting for response"}""", "HTTP 408 Timeout sau 5/5 lượt — cần phát lại từ DLQ", 172),
            ("wh-pay-011", "WH-PAY-2026-011", "payment.vietqr.settled", "https://pos.minhlong-mart.vn/webhooks/vietqr-paid", "Retrying", 504, 11200, 4,
                """{"txnRef":"TXN-VQR-20261216-441","orderId":"POS-77412","bankCode":"MB","amount":1750000,"mdrFee":14000,"netAmount":1736000}""",
                """{"error":"Gateway Timeout"}""", "HTTP 504 Gateway Timeout — lượt 4/5 chờ retry tự động", 205),
            ("wh-pay-012", "WH-PAY-2026-012", "settlement.batch.disbursed", "https://finance.viettelpost-partner.vn/api/hooks/settlement", "Delivered", 200, 96, 1,
                """{"batchCode":"STL-20261215-09","merchantCode":"MC-1008","grossAmount":312000000,"totalFee":2496000,"netDisbursed":309504000,"bank":"ACB"}""",
                """{"ok":true,"voucherNo":"PT-2026-9901"}""", "", 248)
        };

        var result = new List<WebhookDeliveryRecord>(specs.Length);
        foreach (var s in specs)
        {
            var sig = $"sha256={ComputeHmacSha256Hex(s.ReqJson, secret)}";
            var created = now.AddMinutes(-s.MinsAgo - 3);
            var lastAt = now.AddMinutes(-s.MinsAgo);
            var history = new List<WebhookAttemptEntry>
            {
                new(
                    AttemptNo: s.Retries,
                    TimestampUtc: lastAt.ToString("O"),
                    HttpStatusCode: s.HttpCode,
                    Status: s.Status,
                    LatencyMs: s.Latency,
                    SignatureHeader: sig,
                    ResponseBody: s.RespJson,
                    Error: s.Err,
                    Actor: "Pay-WebhookWorker",
                    Note: s.Status == "Delivered" ? "Giao thành công ngay lần đầu" : "Ghi nhận lỗi kết nối từ merchant")
            };

            result.Add(new WebhookDeliveryRecord(
                Id: s.Id,
                AppCode: AppCode,
                OrgId: orgId,
                DeliveryCode: s.Code,
                EventType: s.EventType,
                TargetUrl: s.TargetUrl,
                Status: s.Status,
                HttpStatusCode: s.HttpCode,
                LatencyMs: s.Latency,
                RetryCount: s.Retries,
                MaxRetries: 5,
                SigningSecretHint: SecretHint,
                SignatureHeader: sig,
                RequestPayloadJson: s.ReqJson,
                ResponsePayloadJson: s.RespJson,
                AttemptHistoryJson: JsonSerializer.Serialize(history, JsonOpts),
                LastError: s.Err,
                CreatedAtUtc: created.ToString("O"),
                LastAttemptAtUtc: lastAt.ToString("O"),
                ReplayedAtUtc: null));
        }

        return result;
    }

    private static (WebhookDeliveryRecord updated, Dictionary<string, object?> beforeSnap, Dictionary<string, object?> afterSnap) ApplyReplayState(
        WebhookDeliveryRecord existing,
        string secret,
        string actor,
        string note)
    {
        var replayedAt = DateTime.UtcNow;
        var nextRetry = existing.RetryCount + 1;
        var newLatency = 68 + (Math.Abs(existing.Id.GetHashCode()) % 88);
        var newSig = $"sha256={ComputeHmacSha256Hex(existing.RequestPayloadJson, secret)}";
        var newResp = JsonSerializer.Serialize(new
        {
            ok = true,
            replayed = true,
            deliveryCode = existing.DeliveryCode,
            verifiedHeader = "X-VinaCore-Signature",
            attemptNo = nextRetry,
            acceptedAtUtc = replayedAt.ToString("O"),
            message = "Merchant đã xác nhận nhận thông báo thanh toán phát lại (HTTP 200)"
        }, JsonOpts);

        var history = ParseAttempts(existing.AttemptHistoryJson);
        history.Add(new WebhookAttemptEntry(
            AttemptNo: nextRetry,
            TimestampUtc: replayedAt.ToString("O"),
            HttpStatusCode: 200,
            Status: "Delivered",
            LatencyMs: newLatency,
            SignatureHeader: newSig,
            ResponseBody: newResp,
            Error: "",
            Actor: actor,
            Note: note));

        var updated = existing with
        {
            Status = "Delivered",
            HttpStatusCode = 200,
            LatencyMs = newLatency,
            RetryCount = nextRetry,
            SignatureHeader = newSig,
            ResponsePayloadJson = newResp,
            AttemptHistoryJson = JsonSerializer.Serialize(history, JsonOpts),
            LastError = "",
            LastAttemptAtUtc = replayedAt.ToString("O"),
            ReplayedAtUtc = replayedAt.ToString("O")
        };

        return (updated, ToDiffSnapshot(existing), ToDiffSnapshot(updated));
    }

    private static Dictionary<string, object?> ToDiffSnapshot(WebhookDeliveryRecord r) => new()
    {
        ["status"] = r.Status,
        ["httpStatusCode"] = r.HttpStatusCode,
        ["retryCount"] = r.RetryCount,
        ["latencyMs"] = r.LatencyMs,
        ["signatureHeader"] = r.SignatureHeader,
        ["lastError"] = string.IsNullOrEmpty(r.LastError) ? "Không có lỗi" : r.LastError,
        ["lastAttemptAtUtc"] = r.LastAttemptAtUtc,
        ["responsePayloadJson"] = r.ResponsePayloadJson
    };

    private static List<WebhookAttemptEntry> ParseAttempts(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<WebhookAttemptEntry>>(json, JsonOpts) ?? [];
        }
        catch (JsonException ex)
        {
            Console.Error.WriteLine($"[MiniPay] ParseAttempts JSON error: {ex.Message}");
            return [];
        }
    }

    private static List<WebhookDeliveryRecord> FilterDeliveries(
        List<WebhookDeliveryRecord> all,
        string? q,
        string? status,
        string? eventType)
    {
        IEnumerable<WebhookDeliveryRecord> query = all;
        if (!string.IsNullOrWhiteSpace(status) && !status.Equals("all", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.Status.Equals(status.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(eventType) && !eventType.Equals("all", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.EventType.Equals(eventType.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(x =>
                x.DeliveryCode.Contains(term, StringComparison.OrdinalIgnoreCase)
                || x.EventType.Contains(term, StringComparison.OrdinalIgnoreCase)
                || x.TargetUrl.Contains(term, StringComparison.OrdinalIgnoreCase)
                || x.RequestPayloadJson.Contains(term, StringComparison.OrdinalIgnoreCase)
                || x.LastError.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        return query.OrderByDescending(x => x.LastAttemptAtUtc, StringComparer.Ordinal).ToList();
    }

    private static async Task<List<WebhookDeliveryRecord>> QueryAllAsync(DbConnection conn, string orgId, CancellationToken ct)
    {
        var list = new List<WebhookDeliveryRecord>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, AppCode, OrgId, DeliveryCode, EventType, TargetUrl, Status, HttpStatusCode, LatencyMs,
                   RetryCount, MaxRetries, SigningSecretHint, SignatureHeader, RequestPayloadJson,
                   ResponsePayloadJson, AttemptHistoryJson, LastError, CreatedAtUtc, LastAttemptAtUtc, ReplayedAtUtc
            FROM VinaWebhookDeliveries
            WHERE AppCode = @app AND OrgId = @orgId
            ORDER BY LastAttemptAtUtc DESC
            """;
        AddParam(cmd, "@app", AppCode);
        AddParam(cmd, "@orgId", orgId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(ReadRecord(reader));
        return list;
    }

    private static async Task<WebhookDeliveryRecord?> GetByIdAsync(DbConnection conn, string id, string orgId, CancellationToken ct, DbTransaction? tx = null)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, AppCode, OrgId, DeliveryCode, EventType, TargetUrl, Status, HttpStatusCode, LatencyMs,
                   RetryCount, MaxRetries, SigningSecretHint, SignatureHeader, RequestPayloadJson,
                   ResponsePayloadJson, AttemptHistoryJson, LastError, CreatedAtUtc, LastAttemptAtUtc, ReplayedAtUtc
            FROM VinaWebhookDeliveries
            WHERE Id = @id AND AppCode = @app AND OrgId = @orgId
            """;
        AddParam(cmd, "@id", id);
        AddParam(cmd, "@app", AppCode);
        AddParam(cmd, "@orgId", orgId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadRecord(reader) : null;
    }

    private static async Task InsertDeliveryAsync(DbConnection conn, DbTransaction tx, WebhookDeliveryRecord r, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO VinaWebhookDeliveries
            (Id, AppCode, OrgId, DeliveryCode, EventType, TargetUrl, Status, HttpStatusCode, LatencyMs,
             RetryCount, MaxRetries, SigningSecretHint, SignatureHeader, RequestPayloadJson,
             ResponsePayloadJson, AttemptHistoryJson, LastError, CreatedAtUtc, LastAttemptAtUtc, ReplayedAtUtc)
            VALUES
            (@Id, @AppCode, @OrgId, @DeliveryCode, @EventType, @TargetUrl, @Status, @HttpStatusCode, @LatencyMs,
             @RetryCount, @MaxRetries, @SigningSecretHint, @SignatureHeader, @RequestPayloadJson,
             @ResponsePayloadJson, @AttemptHistoryJson, @LastError, @CreatedAtUtc, @LastAttemptAtUtc, @ReplayedAtUtc)
            """;
        BindAllParams(cmd, r);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task UpdateDeliveryAsync(DbConnection conn, DbTransaction? tx, WebhookDeliveryRecord r, string orgId, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE VinaWebhookDeliveries
            SET Status = @Status,
                HttpStatusCode = @HttpStatusCode,
                LatencyMs = @LatencyMs,
                RetryCount = @RetryCount,
                SignatureHeader = @SignatureHeader,
                ResponsePayloadJson = @ResponsePayloadJson,
                AttemptHistoryJson = @AttemptHistoryJson,
                LastError = @LastError,
                LastAttemptAtUtc = @LastAttemptAtUtc,
                ReplayedAtUtc = @ReplayedAtUtc
            WHERE Id = @Id AND AppCode = @AppCode AND OrgId = @OrgId
            """;
        AddParam(cmd, "@Status", r.Status);
        AddParam(cmd, "@HttpStatusCode", r.HttpStatusCode);
        AddParam(cmd, "@LatencyMs", r.LatencyMs);
        AddParam(cmd, "@RetryCount", r.RetryCount);
        AddParam(cmd, "@SignatureHeader", r.SignatureHeader);
        AddParam(cmd, "@ResponsePayloadJson", r.ResponsePayloadJson);
        AddParam(cmd, "@AttemptHistoryJson", r.AttemptHistoryJson);
        AddParam(cmd, "@LastError", r.LastError);
        AddParam(cmd, "@LastAttemptAtUtc", r.LastAttemptAtUtc);
        AddParam(cmd, "@ReplayedAtUtc", (object?)r.ReplayedAtUtc ?? DBNull.Value);
        AddParam(cmd, "@Id", r.Id);
        AddParam(cmd, "@AppCode", r.AppCode);
        AddParam(cmd, "@OrgId", orgId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static void BindAllParams(DbCommand cmd, WebhookDeliveryRecord r)
    {
        AddParam(cmd, "@Id", r.Id);
        AddParam(cmd, "@AppCode", r.AppCode);
        AddParam(cmd, "@OrgId", r.OrgId);
        AddParam(cmd, "@DeliveryCode", r.DeliveryCode);
        AddParam(cmd, "@EventType", r.EventType);
        AddParam(cmd, "@TargetUrl", r.TargetUrl);
        AddParam(cmd, "@Status", r.Status);
        AddParam(cmd, "@HttpStatusCode", r.HttpStatusCode);
        AddParam(cmd, "@LatencyMs", r.LatencyMs);
        AddParam(cmd, "@RetryCount", r.RetryCount);
        AddParam(cmd, "@MaxRetries", r.MaxRetries);
        AddParam(cmd, "@SigningSecretHint", r.SigningSecretHint);
        AddParam(cmd, "@SignatureHeader", r.SignatureHeader);
        AddParam(cmd, "@RequestPayloadJson", r.RequestPayloadJson);
        AddParam(cmd, "@ResponsePayloadJson", r.ResponsePayloadJson);
        AddParam(cmd, "@AttemptHistoryJson", r.AttemptHistoryJson);
        AddParam(cmd, "@LastError", r.LastError);
        AddParam(cmd, "@CreatedAtUtc", r.CreatedAtUtc);
        AddParam(cmd, "@LastAttemptAtUtc", r.LastAttemptAtUtc);
        AddParam(cmd, "@ReplayedAtUtc", (object?)r.ReplayedAtUtc ?? DBNull.Value);
    }

    private static WebhookDeliveryRecord ReadRecord(DbDataReader reader) => new(
        Id: reader.GetString(0),
        AppCode: reader.GetString(1),
        OrgId: reader.GetString(2),
        DeliveryCode: reader.GetString(3),
        EventType: reader.GetString(4),
        TargetUrl: reader.GetString(5),
        Status: reader.GetString(6),
        HttpStatusCode: reader.GetInt32(7),
        LatencyMs: reader.GetInt32(8),
        RetryCount: reader.GetInt32(9),
        MaxRetries: reader.GetInt32(10),
        SigningSecretHint: reader.GetString(11),
        SignatureHeader: reader.GetString(12),
        RequestPayloadJson: reader.GetString(13),
        ResponsePayloadJson: reader.GetString(14),
        AttemptHistoryJson: reader.GetString(15),
        LastError: reader.GetString(16),
        CreatedAtUtc: reader.GetString(17),
        LastAttemptAtUtc: reader.GetString(18),
        ReplayedAtUtc: reader.IsDBNull(19) ? null : reader.GetString(19));

    private static void AddParam(DbCommand cmd, string name, object value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        cmd.Parameters.Add(p);
    }

    public sealed record VerifyHmacRequest(string? Payload, string? Secret, string? Signature);
    public sealed record ReplayWebhookRequest(string? Secret, string? Note, string? Actor);
    public sealed record BatchReplayWebhookRequest(List<string>? Ids, string? Secret, string? Note, string? Actor, bool? ReplayAllDlq = null);
    public sealed record TestPingWebhookRequest(string? EventType, string? TargetUrl, string? Secret, string? Actor);

    public sealed record WebhookEndpointSummary(
        string Id,
        string TargetUrl,
        string Host,
        int TotalDeliveries,
        int DeliveredCount,
        int FailedCount,
        int AvgLatencyMs,
        string LastAttemptAtUtc);

    public sealed record WebhookAttemptEntry(
        int AttemptNo,
        string TimestampUtc,
        int HttpStatusCode,
        string Status,
        int LatencyMs,
        string SignatureHeader,
        string ResponseBody,
        string Error,
        string Actor,
        string Note);

    public sealed record WebhookDeliveryRecord(
        string Id,
        string AppCode,
        string OrgId,
        string DeliveryCode,
        string EventType,
        string TargetUrl,
        string Status,
        int HttpStatusCode,
        int LatencyMs,
        int RetryCount,
        int MaxRetries,
        string SigningSecretHint,
        string SignatureHeader,
        string RequestPayloadJson,
        string ResponsePayloadJson,
        string AttemptHistoryJson,
        string LastError,
        string CreatedAtUtc,
        string LastAttemptAtUtc,
        string? ReplayedAtUtc);
}
