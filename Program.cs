using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using MiniPay.Data;
using MiniPay.Endpoints;
using MiniPay.Models;
using MiniPay.Services;
using Serilog;
using VinaCore.Core;
using VinaCore.Core.Copilot;

ExportService.EnsureFontResolver();
JwtSecurityTokenHandler.DefaultMapInboundClaims = false;   // giữ claim gốc từ MiniSSO
AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
FleetObs.ConfigureLogger("minipay");

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();
builder.WebHost.UseUrls($"http://0.0.0.0:{Environment.GetEnvironmentVariable("PORT") ?? "8080"}");

static string ResolveConn(IConfiguration cfg) =>
    Environment.GetEnvironmentVariable("CONNECTION_STRING")
    ?? cfg.GetConnectionString("DefaultConnection")
    ?? "Data Source=minipay.db";

builder.Services.AddDbContext<AppDbContext>((sp, o) =>
{
    var conn = ResolveConn(sp.GetRequiredService<IConfiguration>());
    if (DbUtil.IsPostgres(conn)) o.UseNpgsql(DbUtil.ToNpgsql(conn));
    else o.UseSqlite(conn);
});
builder.Services.AddScoped<ITenantContext, TenantContext>();
builder.Services.AddHttpClient();
builder.Services.AddHttpClient("MiniSso", c => { c.Timeout = TimeSpan.FromSeconds(35); });
builder.Services.AddSingleton<VnPayService>();
builder.Services.AddSingleton<MomoService>();
builder.Services.AddScoped<ReconcileService>();
builder.Services.AddSingleton<ExportService>();

// SSO chung: tin token MiniSSO (OIDC RS256).
var ssoAuthority = Environment.GetEnvironmentVariable("SSO_AUTHORITY") ?? "https://minisso.onrender.com";
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.Authority = ssoAuthority;
    o.RequireHttpsMetadata = ssoAuthority.StartsWith("https");
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true, ValidIssuer = ssoAuthority,
        ValidateAudience = false, ValidateLifetime = true, NameClaimType = "name", RoleClaimType = "role"
    };
    o.Events = new JwtBearerEvents
    {
        OnMessageReceived = ctx =>
        {
            if (string.IsNullOrEmpty(ctx.Token) && ctx.Request.Cookies.TryGetValue("vc_access_token", out var c))
                ctx.Token = c;
            return Task.CompletedTask;
        }
    };
});
builder.Services.AddAuthorization();
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});
builder.Services.AddFleetObs();
builder.Services.AddVinaCorePlatform(opts =>
{
    opts.ConnectionString = ResolveConn(builder.Configuration);
    opts.SystemCode = "MiniPay";
    opts.GeminiModel = Environment.GetEnvironmentVariable("GEMINI_MODEL") ?? VinaGeminiOpenAiClient.DefaultGeminiModel;
    opts.Persona = new VinaCopilotPersona(
        BotName: "PayOpsCopilot",
        SystemCode: "MiniPay",
        RoleTitle: "Thủ quỹ · Đối soát thanh toán · Kế toán · Admin",
        WelcomeMessage: "Xin chào! Tôi là PayOpsCopilot (Gemini 3.5 Flash AI) — trợ lý Cổng Thanh toán & Escrow TT40 theo luồng 7 bước. Tôi hỗ trợ tra cứu số dư Escrow, liệt kê dòng sao kê chưa khớp, tạo mã VietQR và chạy kiểm toán phí MDR (qua Thẻ Xác Nhận).",
        SuggestedPrompts:
        [
            "Kiểm tra số dư Escrow và Rolling Reserve hiện tại",
            "Liệt kê các dòng sao kê ngân hàng chưa khớp đối soát",
            "Tạo mã VietQR 2.500.000đ cho đơn ORD-2026 ngân hàng VCB",
            "Chạy kiểm toán phí ngân hàng MDR"
        ],
        SystemInstruction: "Bạn là PayOpsCopilot vận hành trên Gemini 3.5 Flash. Luôn đối chiếu đúng tenant OrgId, kiểm tra quyền Thủ quỹ/Đối soát/Kế toán/Admin và dùng Thẻ Xác Nhận trước mọi thao tác ghi DB.");
    opts.ResolveActor = http =>
    {
        var actor = VinaCopilotEndpoints.DefaultResolveActor(http, null);
        var claimTenant = http.User.FindFirst("tenant")?.Value;
        var resolvedTenant = Guid.TryParse(claimTenant, out var ctid) && ctid != Guid.Empty
            ? ctid
            : http.RequestServices.GetService<ITenantContext>()?.OrgId ?? TenantContext.DefaultOrgId;
        return string.IsNullOrWhiteSpace(actor.TenantId)
            ? actor with { TenantId = resolvedTenant.ToString() }
            : actor;
    };
});
builder.Services.AddSingleton<IVinaCopilotTool, CheckPaymentAndEscrowBalanceTool>();
builder.Services.AddSingleton<IVinaCopilotTool, ListUnmatchedBankRecordsTool>();
builder.Services.AddSingleton<IVinaCopilotTool, CreateVietQrPaymentDraftTool>();
builder.Services.AddSingleton<IVinaCopilotTool, RunFeeAuditCheckTool>();

var app = builder.Build();
app.UseForwardedHeaders();

// Health check tức thì (không bị block bởi DB seeding)
app.MapGet("/healthz", () => Results.Ok("ok")).AllowAnonymous();

// Non-blocking background PostgreSQL seeding; SQLite synchronous (<50ms)
var activeConn = ResolveConn(app.Configuration);
app.Services.GetRequiredService<VinaCoreOptions>().ConnectionString = activeConn;
Task seedTask = Task.CompletedTask;
if (DbUtil.IsPostgres(activeConn))
{
    seedTask = Task.Run(async () =>
    {
        try
        {
            using var scope = app.Services.CreateScope();
            await Seeder.SeedAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Background PostgreSQL seeding error");
        }
    });
}
else
{
    using var scope = app.Services.CreateScope();
    await Seeder.SeedAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
}

app.UseFleetObs();
FleetObs.ReportLicense(ssoAuthority, "minipay");
app.UseAuthentication();
app.UseAuthorization();

// Đảm bảo DB seed hoàn tất trước khi xử lý các route /api/* cần DB (không block /healthz)
app.Use(async (ctx, next) =>
{
    if (!seedTask.IsCompleted && ctx.Request.Path.StartsWithSegments("/api"))
        await seedTask;
    await next();
});

// SSO chung: endpoint xác thực bằng token MiniSSO.
app.MapGet("/api/whoami", (ClaimsPrincipal u) => Results.Ok(new
{
    app = "minipay",
    sub = u.FindFirst("sub")?.Value, name = u.Identity?.Name ?? u.FindFirst("name")?.Value,
    email = u.FindFirst("email")?.Value, tenant = u.FindFirst("tenant")?.Value,
    roles = u.FindAll("role").Select(c => c.Value)
})).RequireAuthorization();

// Đăng nhập Email + Mật khẩu qua MiniSSO (Password Grant server-side + cookie HttpOnly)
app.MapPost("/api/auth/login", async (LoginDto dto, IHttpClientFactory httpFactory, HttpContext ctx) =>
{
    var email = dto.Email?.Trim() ?? "";
    var password = dto.Password ?? "";
    if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        return Results.BadRequest(new { error = "Vui lòng nhập đầy đủ email và mật khẩu." });

    var clientSecret = Environment.GetEnvironmentVariable("SSO_CLIENT_SECRET") ?? "service-secret-demo";
    var baseAuthority = ssoAuthority.TrimEnd('/');
    var isLocalSso = baseAuthority.StartsWith("http://127.0.0.1", StringComparison.OrdinalIgnoreCase)
                  || baseAuthority.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase);

    var http = httpFactory.CreateClient("MiniSso");
    string? accessToken = null;
    HttpStatusCode? lastStatus = null;
    Exception? lastEx = null;

    for (var attempt = 0; attempt < 2; attempt++)
    {
        if (attempt > 0) await Task.Delay(2000);
        try
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "password",
                ["username"] = email,
                ["password"] = password,
                ["client_id"] = "fleet-service",
                ["client_secret"] = clientSecret,
                ["scope"] = "openid profile email roles api"
            });
            using var resp = await http.PostAsync($"{baseAuthority}/oauth/token", form);
            lastStatus = resp.StatusCode;

            if (resp.StatusCode == HttpStatusCode.NotFound && isLocalSso)
            {
                var sub = Uri.EscapeDataString(email);
                var name = Uri.EscapeDataString(email.Split('@')[0]);
                var role = Uri.EscapeDataString(email.StartsWith("admin", StringComparison.OrdinalIgnoreCase) ? "Admin" : "Sales");
                var tok = (await http.GetStringAsync($"{baseAuthority}/token?sub={sub}&name={name}&role={role}&raw=1")).Trim();
                if (!string.IsNullOrWhiteSpace(tok)) { accessToken = tok; break; }
            }

            if (resp.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
                return Results.Json(new { error = "Sai email hoặc mật khẩu. Vui lòng kiểm tra lại." }, statusCode: 401);

            if ((int)resp.StatusCode >= 500) continue;

            if (!resp.IsSuccessStatusCode)
                return Results.Json(new { error = "Không thể xác thực tài khoản với MiniSSO." }, statusCode: 502);

            var body = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("access_token", out var atEl))
                accessToken = atEl.GetString();
            break;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            lastEx = ex;
        }
    }

    if (string.IsNullOrWhiteSpace(accessToken))
    {
        var msg = lastEx != null || (lastStatus.HasValue && (int)lastStatus >= 500)
            ? "Máy chủ xác thực MiniSSO đang khởi động hoặc tạm gián đoạn. Vui lòng thử lại sau giây lát."
            : "Không nhận được token hợp lệ từ MiniSSO.";
        return Results.Json(new { error = msg }, statusCode: 502);
    }

    ctx.Response.Cookies.Append("vc_access_token", accessToken, new CookieOptions
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = ctx.Request.IsHttps,
        Expires = DateTimeOffset.UtcNow.AddHours(8),
        Path = "/"
    });
    return Results.Ok(new { access_token = accessToken, token_type = "Bearer", email });
}).AllowAnonymous();

app.MapPost("/api/auth/logout", (HttpContext ctx) =>
{
    ctx.Response.Cookies.Delete("vc_access_token", new CookieOptions
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = ctx.Request.IsHttps,
        Path = "/"
    });
    return Results.Ok(new { ok = true });
}).AllowAnonymous();

app.MapGet("/api/auth/session", (HttpContext ctx) =>
{
    var u = ctx.User;
    if (u.Identity?.IsAuthenticated != true)
        return Results.Ok(new { authenticated = false });

    return Results.Ok(new
    {
        authenticated = true,
        name = u.Identity?.Name ?? u.FindFirst("name")?.Value ?? u.FindFirst("email")?.Value,
        email = u.FindFirst("email")?.Value,
        roles = u.FindAll("role").Concat(u.FindAll("roles")).Select(c => c.Value).Distinct().ToArray()
    });
}).AllowAnonymous();

// Multi-tenant (merchant): org = header X-Api-Key / cookie org_key.
app.Use(async (ctx, next) =>
{
    var key = ctx.Request.Headers["X-Api-Key"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(key)) ctx.Request.Cookies.TryGetValue(TenantContext.CookieName, out key);
    if (!string.IsNullOrWhiteSpace(key))
    {
        using var lookup = app.Services.CreateScope();
        var ldb = lookup.ServiceProvider.GetRequiredService<AppDbContext>();
        var org = await ldb.Orgs.FirstOrDefaultAsync(o => o.ApiKey == key);
        if (org != null) ctx.RequestServices.GetRequiredService<ITenantContext>().OrgId = org.Id;
    }
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

// ===== Cổng thanh toán VNPay =====

app.MapPost("/api/pay/create", async (CreatePayDto dto, VnPayService vnp, AppDbContext db, ITenantContext tenant, HttpContext ctx) =>
{
    if (dto.Amount <= 0) return Results.BadRequest(new { error = "Amount phải > 0 (VND)." });
    var txnRef = DateTime.Now.ToString("yyyyMMddHHmmssfff") + Random.Shared.Next(100, 999);
    var orderInfo = string.IsNullOrWhiteSpace(dto.OrderInfo) ? $"ThanhToanDon{dto.OrderId}" : dto.OrderInfo!;
    var (mdr, vat, net) = await VietQrService.ComputeMdrAsync(db, tenant.OrgId, "vnpay", dto.Amount);
    var intent = new PaymentIntent
    {
        OrgId = tenant.OrgId, TxnRef = txnRef, OrderId = dto.OrderId ?? txnRef,
        Amount = dto.Amount, OrderInfo = orderInfo, Status = PayStatus.Pending,
        PlatformFeeAmount = mdr, VatOnFeeAmount = vat, NetAmount = net,
        ExpiresAt = DateTime.Now.AddMinutes(15)
    };
    db.Payments.Add(intent);
    await db.SaveChangesAsync();

    var baseUrl = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
    var returnUrl = Environment.GetEnvironmentVariable("VNP_RETURNURL") ?? $"{baseUrl}/api/pay/return";
    var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
    var payUrl = vnp.BuildPaymentUrl(txnRef, dto.Amount, orderInfo, ip, returnUrl, dto.BankCode);
    return Results.Ok(new { txnRef, amount = dto.Amount, payUrl, status = "Pending" });
}).RequireAuthorization();

app.MapGet("/api/pay/ipn", async (VnPayService vnp, AppDbContext db, HttpContext ctx) =>
{
    var q = ctx.Request.Query.Select(kv => new KeyValuePair<string, string>(kv.Key, kv.Value.ToString())).ToList();
    if (!vnp.ValidateSignature(q, out _))
        return Results.Json(new { RspCode = "97", Message = "Invalid signature" });

    var txnRef = ctx.Request.Query["vnp_TxnRef"].ToString();
    var rsp = ctx.Request.Query["vnp_ResponseCode"].ToString();
    var amount = ctx.Request.Query["vnp_Amount"].ToString();
    var p = await db.Payments.FirstOrDefaultAsync(x => x.TxnRef == txnRef);
    if (p is null) return Results.Json(new { RspCode = "01", Message = "Order not found" });
    if ((p.Amount * 100).ToString() != amount) return Results.Json(new { RspCode = "04", Message = "Invalid amount" });
    if (p.Status != PayStatus.Pending && p.Status != PayStatus.Authorized) return Results.Json(new { RspCode = "02", Message = "Order already confirmed" });

    p.ResponseCode = rsp;
    p.BankCode = ctx.Request.Query["vnp_BankCode"].ToString();
    p.VnpTransactionNo = ctx.Request.Query["vnp_TransactionNo"].ToString();
    if (rsp == "00") { p.Status = PayStatus.Paid; p.PaidAt = DateTime.Now; p.ReceivedAmount = p.Amount; }
    else p.Status = PayStatus.Failed;
    await db.SaveChangesAsync();
    return Results.Json(new { RspCode = "00", Message = "Confirm Success" });
}).AllowAnonymous();

app.MapGet("/api/pay/return", (VnPayService vnp, HttpContext ctx) =>
{
    var q = ctx.Request.Query.Select(kv => new KeyValuePair<string, string>(kv.Key, kv.Value.ToString())).ToList();
    var ok = vnp.ValidateSignature(q, out _);
    var rsp = ctx.Request.Query["vnp_ResponseCode"].ToString();
    return Results.Ok(new
    {
        verified = ok,
        txnRef = ctx.Request.Query["vnp_TxnRef"].ToString(),
        responseCode = rsp,
        success = ok && rsp == "00",
        message = !ok ? "Sai chữ ký" : rsp == "00" ? "Thanh toán thành công" : "Thanh toán thất bại/hủy"
    });
}).AllowAnonymous();

// Vá rò rỉ cross-tenant: lọc theo tenant.OrgId
app.MapGet("/api/pay/status", async (string txnRef, AppDbContext db, ITenantContext tenant) =>
{
    var p = await db.Payments.FirstOrDefaultAsync(x => x.TxnRef == txnRef && x.OrgId == tenant.OrgId);
    if (p is null) return Results.NotFound(new { txnRef, found = false });
    return Results.Ok(new
    {
        txnRef = p.TxnRef, orderId = p.OrderId, amount = p.Amount, status = p.Status.ToString(),
        responseCode = p.ResponseCode, bankCode = p.BankCode, transactionNo = p.VnpTransactionNo,
        createdAt = p.CreatedAt, paidAt = p.PaidAt
    });
}).RequireAuthorization();

// ===== Cổng thanh toán MoMo =====

app.MapPost("/api/pay/momo/create", async (CreatePayDto dto, MomoService momo, AppDbContext db, ITenantContext tenant, HttpContext ctx) =>
{
    if (dto.Amount <= 0) return Results.BadRequest(new { error = "Amount phải > 0 (VND)." });
    var orderId = (dto.OrderId ?? "OD") + "-" + DateTime.Now.ToString("yyyyMMddHHmmssfff");
    var requestId = orderId;
    var orderInfo = string.IsNullOrWhiteSpace(dto.OrderInfo) ? $"ThanhToanDon{dto.OrderId}" : dto.OrderInfo!;
    var (mdr, vat, net) = await VietQrService.ComputeMdrAsync(db, tenant.OrgId, "momo", dto.Amount);
    var intent = new PaymentIntent
    {
        OrgId = tenant.OrgId, TxnRef = orderId, OrderId = dto.OrderId ?? orderId,
        Amount = dto.Amount, OrderInfo = orderInfo, Provider = "momo", Status = PayStatus.Pending,
        PlatformFeeAmount = mdr, VatOnFeeAmount = vat, NetAmount = net,
        ExpiresAt = DateTime.Now.AddMinutes(15)
    };
    db.Payments.Add(intent);
    await db.SaveChangesAsync();

    var baseUrl = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
    var redirectUrl = Environment.GetEnvironmentVariable("MOMO_REDIRECTURL") ?? $"{baseUrl}/api/pay/momo/return";
    var ipnUrl = Environment.GetEnvironmentVariable("MOMO_IPNURL") ?? $"{baseUrl}/api/pay/momo/ipn";
    var (payUrl, deeplink, rc, msg, _) = await momo.CreateAsync(orderId, requestId, dto.Amount, orderInfo, redirectUrl, ipnUrl);
    return Results.Ok(new { orderId, amount = dto.Amount, resultCode = rc, message = msg, payUrl, deeplink, status = "Pending" });
}).RequireAuthorization();

app.MapPost("/api/pay/momo/ipn", async (MomoIpn dto, MomoService momo, AppDbContext db) =>
{
    if (!momo.ValidateIpn(dto)) return Results.Json(new { RspCode = "97", Message = "Invalid signature" });
    var p = await db.Payments.FirstOrDefaultAsync(x => x.TxnRef == dto.orderId);
    if (p is null) return Results.Json(new { RspCode = "01", Message = "Order not found" });
    if (p.Amount != dto.amount) return Results.Json(new { RspCode = "04", Message = "Invalid amount" });
    if (p.Status != PayStatus.Pending && p.Status != PayStatus.Authorized) return Results.Json(new { RspCode = "02", Message = "Order already confirmed" });
    p.ResponseCode = dto.resultCode.ToString();
    p.VnpTransactionNo = dto.transId.ToString();
    if (dto.resultCode == 0) { p.Status = PayStatus.Paid; p.PaidAt = DateTime.Now; p.ReceivedAmount = p.Amount; }
    else p.Status = PayStatus.Failed;
    await db.SaveChangesAsync();
    return Results.Json(new { RspCode = "00", Message = "Confirm Success" });
}).AllowAnonymous();

// Đăng ký merchant mới → ApiKey (ĐÃ KHÓA AUTH!)
app.MapPost("/api/orgs/register", async (RegisterOrgDto dto, AppDbContext db) =>
{
    if (string.IsNullOrWhiteSpace(dto.Name)) return Results.BadRequest(new { error = "Cần Name." });
    var org = new Org
    {
        Name = dto.Name.Trim(),
        LegalName = dto.Name.Trim(),
        TradeName = dto.Name.Trim(),
        MerchantCode = $"MC-{Random.Shared.Next(1000, 9999)}",
        ApiKey = "pay_" + Guid.NewGuid().ToString("N")
    };
    db.Orgs.Add(org); await db.SaveChangesAsync();
    return Results.Ok(new { orgId = org.Id, apiKey = org.ApiKey });
}).RequireAuthorization();

// Import giao dịch thanh toán thật (ĐÃ KHÓA AUTH!)
app.MapPost("/api/import/payments", async (List<ImportPayDto> rows, AppDbContext db, ITenantContext tc) =>
{
    if (rows == null || rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu." });
    int added = 0, skipped = 0;
    var orgId = tc.OrgId;
    var existRefs = db.Payments.Where(p => p.OrgId == orgId).Select(p => p.TxnRef).ToHashSet();
    foreach (var row in rows)
    {
        if (string.IsNullOrWhiteSpace(row.TxnRef)) { skipped++; continue; }
        if (existRefs.Contains(row.TxnRef.Trim())) { skipped++; continue; }
        var (mdr, vat, net) = await VietQrService.ComputeMdrAsync(db, orgId, "internal", row.Amount);
        db.Payments.Add(new PaymentIntent
        {
            OrgId = orgId, TxnRef = row.TxnRef.Trim(), OrderId = row.OrderId ?? row.TxnRef.Trim(),
            Amount = row.Amount, OrderInfo = row.OrderInfo ?? "", Provider = "internal",
            Status = row.IsPaid ? PayStatus.Paid : PayStatus.Pending,
            BankCode = row.BankCode, CreatedAt = row.CreatedAt ?? DateTime.Now,
            PaidAt = row.IsPaid ? row.CreatedAt : null,
            ReceivedAmount = row.IsPaid ? row.Amount : 0,
            PlatformFeeAmount = mdr, VatOnFeeAmount = vat, NetAmount = net
        });
        existRefs.Add(row.TxnRef.Trim()); added++;
    }
    await db.SaveChangesAsync();
    return Results.Ok(new { added, skipped, total = added + skipped });
}).RequireAuthorization();

// ===== Đối soát sao kê ngân hàng (TẤT CẢ ĐÃ KHÓA AUTH!) =====

app.MapPost("/api/reconcile/batches", async (CreateReconcileBatchDto dto, ReconcileService recService, ITenantContext tc) =>
{
    if (dto.Items == null || dto.Items.Count == 0)
        return Results.BadRequest(new { error = "Cần ít nhất 1 dòng giao dịch sao kê." });

    var batchCode = string.IsNullOrWhiteSpace(dto.BatchCode)
        ? $"REC-{DateTime.Now:yyyyMMddHHmmss}-{Random.Shared.Next(100, 999)}"
        : dto.BatchCode.Trim();

    var batch = await recService.ExecuteReconcileAsync(
        tc.OrgId,
        batchCode,
        dto.BankCode ?? "BANK",
        dto.AccountNo,
        dto.StatementDate ?? DateTime.Today,
        dto.Items,
        dto.Note
    );

    return Results.Ok(new
    {
        batch.Id, batch.BatchCode, batch.BankCode, batch.AccountNo, batch.StatementDate,
        batch.TotalRecords, batch.MatchedCount, batch.MismatchedCount, batch.UnmatchedCount,
        batch.TotalAmount, batch.MatchedAmount, status = batch.Status.ToString(),
        batch.CreatedAt, batch.CompletedAt,
        details = batch.Details.Select(d => new
        {
            d.Id, d.BankTxnNo, d.TxnRef, d.TxnTime, d.Amount, d.SenderAccount, d.ReceiverAccount,
            d.Remark, matchStatus = d.MatchStatus.ToString(), d.PaymentIntentId, d.SystemAmount,
            d.DiscrepancyReason, d.MatchedAt, d.ResolutionAction, d.ResolvedBy, d.ResolvedAt
        })
    });
}).RequireAuthorization();

app.MapGet("/api/reconcile/batches", async (AppDbContext db, ITenantContext tc, string? status, string? bankCode) =>
{
    var q = db.ReconcileBatches.Where(b => b.OrgId == tc.OrgId);
    if (!string.IsNullOrWhiteSpace(bankCode))
        q = q.Where(b => b.BankCode == bankCode);
    if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<ReconcileStatus>(status, true, out var st))
        q = q.Where(b => b.Status == st);

    var list = await q.OrderByDescending(b => b.CreatedAt)
        .Select(b => new
        {
            b.Id, b.BatchCode, b.BankCode, b.AccountNo, b.StatementDate,
            b.TotalRecords, b.MatchedCount, b.MismatchedCount, b.UnmatchedCount,
            b.TotalAmount, b.MatchedAmount, status = b.Status.ToString(),
            b.Note, b.SourceType, b.FileName, b.CreatedAt, b.CompletedAt
        })
        .ToListAsync();

    return Results.Ok(list);
}).RequireAuthorization();

app.MapGet("/api/reconcile/batches/{id:long}", async (long id, AppDbContext db, ITenantContext tc) =>
{
    var batch = await db.ReconcileBatches
        .Include(b => b.Details)
        .FirstOrDefaultAsync(b => b.Id == id && b.OrgId == tc.OrgId);

    if (batch == null) return Results.NotFound(new { error = $"Không tìm thấy đợt đối soát #{id}." });

    return Results.Ok(new
    {
        batch.Id, batch.BatchCode, batch.BankCode, batch.AccountNo, batch.StatementDate,
        batch.TotalRecords, batch.MatchedCount, batch.MismatchedCount, batch.UnmatchedCount,
        batch.TotalAmount, batch.MatchedAmount, status = batch.Status.ToString(),
        batch.Note, batch.SourceType, batch.FileName, batch.CreatedAt, batch.CompletedAt,
        details = batch.Details.OrderBy(d => d.Id).Select(d => new
        {
            d.Id, d.BankTxnNo, d.TxnRef, d.TxnTime, d.Amount, d.SenderAccount, d.ReceiverAccount,
            d.Remark, matchStatus = d.MatchStatus.ToString(), d.PaymentIntentId, d.SystemAmount,
            d.DiscrepancyReason, d.MatchedAt, d.ResolutionAction, d.ResolvedBy, d.ResolvedAt
        })
    });
}).RequireAuthorization();

app.MapPost("/api/reconcile/batches/{id:long}/re-run", async (long id, ReconcileService recService, ITenantContext tc) =>
{
    var batch = await recService.ReRunBatchAsync(id, tc.OrgId);
    if (batch == null) return Results.NotFound(new { error = $"Không tìm thấy đợt đối soát #{id}." });

    return Results.Ok(new
    {
        batch.Id, batch.BatchCode, batch.TotalRecords, batch.MatchedCount,
        batch.MismatchedCount, batch.UnmatchedCount, batch.TotalAmount, batch.MatchedAmount,
        status = batch.Status.ToString(), batch.CompletedAt
    });
}).RequireAuthorization();

app.MapGet("/api/reconcile/summary", async (AppDbContext db, ITenantContext tc) =>
{
    var batches = await db.ReconcileBatches
        .Where(b => b.OrgId == tc.OrgId)
        .ToListAsync();

    var totalBatches = batches.Count;
    var totalRecords = batches.Sum(b => b.TotalRecords);
    var matchedCount = batches.Sum(b => b.MatchedCount);
    var mismatchedCount = batches.Sum(b => b.MismatchedCount);
    var unmatchedCount = batches.Sum(b => b.UnmatchedCount);
    var totalAmount = batches.Sum(b => b.TotalAmount);
    var matchedAmount = batches.Sum(b => b.MatchedAmount);
    var matchRate = totalRecords > 0 ? Math.Round((double)matchedCount * 100.0 / totalRecords, 1) : 0;

    return Results.Ok(new
    {
        totalBatches, totalRecords, matchedCount, mismatchedCount, unmatchedCount,
        totalAmount, matchedAmount, matchRatePercent = matchRate,
        recentBatches = batches.OrderByDescending(b => b.CreatedAt).Take(5).Select(b => new
        {
            b.Id, b.BatchCode, b.BankCode, b.TotalRecords, b.MatchedCount, b.MismatchedCount,
            status = b.Status.ToString(), b.CreatedAt
        })
    });
}).RequireAuthorization();

// ===== SPA Legacy Compatibility Routes =====

app.MapGet("/api/spa/payments", async (AppDbContext db, ITenantContext tc, string? status, string? provider, string? q) =>
{
    var query = db.Payments.Where(p => p.OrgId == tc.OrgId);
    if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<PayStatus>(status, true, out var st))
        query = query.Where(p => p.Status == st);
    if (!string.IsNullOrWhiteSpace(provider))
        query = query.Where(p => p.Provider == provider);
    if (!string.IsNullOrWhiteSpace(q))
    {
        var pat = $"%{q.Trim()}%";
        query = db.Database.IsNpgsql()
            ? query.Where(p => EF.Functions.ILike(p.TxnRef, pat) || EF.Functions.ILike(p.OrderId, pat) || EF.Functions.ILike(p.OrderInfo, pat))
            : query.Where(p => EF.Functions.Like(p.TxnRef, pat) || EF.Functions.Like(p.OrderId, pat) || EF.Functions.Like(p.OrderInfo, pat));
    }

    var list = await query.OrderByDescending(p => p.CreatedAt).Take(200).Select(p => new
    {
        p.Id, p.TxnRef, p.OrderId, p.Amount, p.OrderInfo, p.Provider,
        status = p.Status.ToString(), p.ResponseCode, p.BankCode, p.VnpTransactionNo,
        p.CreatedAt, p.PaidAt, p.RefundedAt, p.RefundReason,
        p.PlatformFeeAmount, p.VatOnFeeAmount, p.NetAmount, p.VietQrPayload, p.IsReconciled
    }).ToListAsync();

    return Results.Ok(list);
}).RequireAuthorization();

app.MapPost("/api/spa/payments", async (CreatePayReqDto dto, VnPayService vnp, AppDbContext db, ITenantContext tc, HttpContext ctx) =>
{
    if (dto.Amount <= 0) return Results.BadRequest(new { error = "Số tiền thanh toán phải > 0 VND." });
    var provider = string.IsNullOrWhiteSpace(dto.Provider) ? "vietqr" : dto.Provider.Trim().ToLowerInvariant();
    var txnRef = $"TXN-{DateTime.Now:yyyyMMddHHmmss}-{Random.Shared.Next(100, 999)}";
    var orderId = string.IsNullOrWhiteSpace(dto.OrderId) ? $"ORD-{DateTime.Now:HHmmss}" : dto.OrderId.Trim();
    var orderInfo = string.IsNullOrWhiteSpace(dto.OrderInfo) ? $"Thanh toan don {orderId}" : dto.OrderInfo.Trim();
    var bankCode = string.IsNullOrWhiteSpace(dto.BankCode) ? (provider is "bank_qr" or "vietqr" ? "VCB" : "VNPAYQR") : dto.BankCode.Trim();

    var bankParser = await db.BankCatalogAndParsers.FirstOrDefaultAsync(b => b.BankCode == bankCode);
    var bankBin = bankParser?.NapasBin ?? "970436";
    var qrContent = VietQrService.BuildEmvCoPayload(bankBin, "0011004123456", dto.Amount, txnRef, "MINIPAY");
    var (mdr, vat, net) = await VietQrService.ComputeMdrAsync(db, tc.OrgId, provider, dto.Amount);

    var intent = new PaymentIntent
    {
        OrgId = tc.OrgId, TxnRef = txnRef, OrderId = orderId, Amount = dto.Amount, OrderInfo = orderInfo,
        Provider = provider, BankCode = bankCode, Status = PayStatus.Pending,
        PlatformFeeAmount = mdr, VatOnFeeAmount = vat, NetAmount = net,
        VietQrPayload = qrContent, ExpiresAt = DateTime.Now.AddMinutes(provider is "vietqr" or "bank_qr" ? 1440 : 15)
    };
    db.Payments.Add(intent);
    await db.SaveChangesAsync();

    var baseUrl = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
    var payUrl = vnp.BuildPaymentUrl(txnRef, dto.Amount, orderInfo, "127.0.0.1", $"{baseUrl}/api/pay/return", bankCode);

    return Results.Ok(new
    {
        intent.Id, intent.TxnRef, intent.OrderId, intent.Amount, intent.OrderInfo,
        intent.Provider, intent.BankCode, status = intent.Status.ToString(),
        payUrl, qrContent, intent.PlatformFeeAmount, intent.VatOnFeeAmount, intent.NetAmount, intent.CreatedAt
    });
}).RequireAuthorization();

app.MapPost("/api/spa/payments/{id:long}/confirm", async (long id, ConfirmPayDto? dto, AppDbContext db, ITenantContext tc) =>
{
    using var tx = await db.Database.BeginTransactionAsync();
    var p = await db.Payments.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
    if (p is null) return Results.NotFound(new { error = $"Không tìm thấy giao dịch #{id}." });
    if (p.Status is not (PayStatus.Pending or PayStatus.Initiated or PayStatus.Authorized))
        return Results.BadRequest(new { error = $"Chỉ xác nhận được giao dịch đang Chờ thanh toán (hiện tại: {p.Status})." });

    p.Status = PayStatus.Paid;
    p.PaidAt = DateTime.Now;
    p.ReceivedAmount = p.Amount;
    p.ResponseCode = "00";
    p.BankCode = string.IsNullOrWhiteSpace(dto?.BankCode) ? (p.BankCode ?? "VCB") : dto!.BankCode!.Trim();
    p.VnpTransactionNo = string.IsNullOrWhiteSpace(dto?.BankTxnNo) ? $"GW-{DateTime.Now:HHmmssfff}" : dto!.BankTxnNo!.Trim();
    await db.SaveChangesAsync();
    await tx.CommitAsync();

    return Results.Ok(new { p.Id, p.TxnRef, status = p.Status.ToString(), p.PaidAt, p.VnpTransactionNo, msg = "Đã xác nhận thanh toán thành công." });
}).RequireAuthorization();

app.MapPost("/api/spa/payments/{id:long}/refund", async (long id, RefundPayDto? dto, AppDbContext db, ITenantContext tc) =>
{
    using var tx = await db.Database.BeginTransactionAsync();
    var p = await db.Payments.FirstOrDefaultAsync(x => x.Id == id && x.OrgId == tc.OrgId);
    if (p is null) return Results.NotFound(new { error = $"Không tìm thấy giao dịch #{id}." });
    if (p.Status is not (PayStatus.Paid or PayStatus.SettledToBank))
        return Results.BadRequest(new { error = $"Chỉ hoàn tiền được giao dịch Đã thanh toán (hiện tại: {p.Status})." });

    p.Status = PayStatus.Refunded;
    p.RefundedAmount = p.Amount;
    p.RefundedAt = DateTime.Now;
    p.RefundReason = string.IsNullOrWhiteSpace(dto?.Reason) ? "Hoàn tiền theo yêu cầu khách hàng" : dto!.Reason!.Trim();
    await db.SaveChangesAsync();
    await tx.CommitAsync();

    return Results.Ok(new { p.Id, p.TxnRef, status = p.Status.ToString(), p.RefundedAt, p.RefundReason, msg = "Đã hoàn tiền giao dịch." });
}).RequireAuthorization();

app.MapPost("/api/spa/reconcile/batches/{id:long}/resolve/{detailId:long}", async (long id, long detailId, ResolveDto? dto, ReconcileService recService, ITenantContext tc) =>
{
    var (ok, msg, batch) = await recService.ResolveDiscrepancyAsync(id, detailId, tc.OrgId, dto?.Note);
    if (!ok) return Results.BadRequest(new { error = msg });
    return Results.Ok(new { ok, msg, batchStatus = batch!.Status.ToString(), batch.MatchedCount, batch.MismatchedCount, batch.UnmatchedCount, batch.MatchedAmount });
}).RequireAuthorization();

app.MapGet("/api/spa/settlement", async (AppDbContext db, ITenantContext tc) =>
{
    var payments = await db.Payments.Where(p => p.OrgId == tc.OrgId).OrderByDescending(p => p.CreatedAt).ToListAsync();
    var paidSet = new[] { PayStatus.Paid, PayStatus.SettledToBank, PayStatus.PartiallyRefunded, PayStatus.Refunded, PayStatus.Disputed };
    var grossPaid = payments.Where(p => paidSet.Contains(p.Status)).Sum(p => p.Amount);
    var refundedAmount = payments.Where(p => p.Status is PayStatus.Refunded or PayStatus.PartiallyRefunded).Sum(p => p.RefundedAmount > 0 ? p.RefundedAmount : p.Amount);
    var totalFees = payments.Where(p => paidSet.Contains(p.Status)).Sum(p => p.PlatformFeeAmount + p.VatOnFeeAmount);
    var netSettled = Math.Max(0, grossPaid - refundedAmount - totalFees);
    var pendingAmount = payments.Where(p => p.Status is PayStatus.Pending or PayStatus.Initiated or PayStatus.Authorized).Sum(p => p.Amount);

    var byProvider = payments.GroupBy(p => p.Provider)
        .Select(g => new
        {
            provider = g.Key,
            count = g.Count(),
            paidCount = g.Count(x => x.Status is PayStatus.Paid or PayStatus.SettledToBank),
            refundCount = g.Count(x => x.Status is PayStatus.Refunded or PayStatus.PartiallyRefunded),
            netAmount = g.Where(x => x.Status is PayStatus.Paid or PayStatus.SettledToBank).Sum(x => x.NetAmount > 0 ? x.NetAmount : x.Amount)
        }).ToList();

    return Results.Ok(new
    {
        grossPaid,
        refundedAmount,
        totalFees,
        netSettled,
        pendingAmount,
        totalCount = payments.Count,
        paidCount = payments.Count(p => p.Status is PayStatus.Paid or PayStatus.SettledToBank),
        pendingCount = payments.Count(p => p.Status is PayStatus.Pending or PayStatus.Initiated or PayStatus.Authorized),
        refundCount = payments.Count(p => p.Status is PayStatus.Refunded or PayStatus.PartiallyRefunded),
        byProvider
    });
}).RequireAuthorization();

// ===== Xuất Excel (.xlsx) & PDF (.pdf) =====

app.MapGet("/api/v1/export/payments.xlsx", async (AppDbContext db, ITenantContext tc, ExportService exp, string? status, string? provider) =>
{
    var bytes = await exp.BuildPaymentsExcelAsync(db, tc.OrgId, status, provider);
    return Results.File(
        bytes,
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        $"minipay-giao-dich-doi-soat-{DateTime.Now:yyyyMMdd}.xlsx");
}).RequireAuthorization();

app.MapGet("/api/v1/export/payments.pdf", async (AppDbContext db, ITenantContext tc, ExportService exp, string? status, string? provider) =>
{
    var bytes = await exp.BuildPaymentsPdfAsync(db, tc.OrgId, status, provider);
    return Results.File(
        bytes,
        "application/pdf",
        $"minipay-bao-cao-thanh-toan-{DateTime.Now:yyyyMMdd}.pdf");
}).RequireAuthorization();

app.MapGet("/api/v1/export/payments/{id:long}/receipt.pdf", async (long id, AppDbContext db, ITenantContext tc, ExportService exp) =>
{
    var bytes = await exp.BuildReceiptPdfAsync(db, tc.OrgId, id);
    if (bytes is null)
        return Results.NotFound(new { error = $"Không tìm thấy giao dịch #{id}." });

    return Results.File(
        bytes,
        "application/pdf",
        $"minipay-bien-lai-{id}.pdf");
}).RequireAuthorization();

// Enterprise Flows, 8 Master Data Screens, BI Reports & Wave 2-3 Modules
app.MapEnterpriseFlowEndpoints();
app.MapMasterAndBiEndpoints();
app.MapWave23Endpoints();
app.UseVinaCorePlatform();

// React BrowserRouter SPA Fallback
app.MapFallbackToFile("index.html");

app.Run();

record LoginDto(string? Email, string? Password);
record CreatePayDto(long Amount, string? OrderId, string? OrderInfo, string? BankCode);
record CreatePayReqDto(long Amount, string? OrderId, string? OrderInfo, string? Provider, string? BankCode);
record ConfirmPayDto(string? BankCode, string? BankTxnNo);
record RefundPayDto(string? Reason);
record ResolveDto(string? Note);
record RegisterOrgDto(string Name);
record ImportPayDto(string? TxnRef, string? OrderId, long Amount, string? OrderInfo, string? BankCode, bool IsPaid, DateTime? CreatedAt);
record CreateReconcileBatchDto(string? BatchCode, string? BankCode, string? AccountNo, DateTime? StatementDate, string? Note, List<BankStatementInputDto> Items);

public partial class Program { }
