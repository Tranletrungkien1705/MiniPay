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
using VinaCore.Core.Auth;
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
builder.Services.AddScoped<DunningService>();
builder.Services.AddScoped<RecurringBillingService>();
builder.Services.AddHostedService<AutoRenewalWorker>();
builder.Services.AddSingleton<ExportService>();

// SSO chung: tin token MiniSSO (OIDC RS256).
var ssoAuthority = Environment.GetEnvironmentVariable("SSO_AUTHORITY");
if (string.IsNullOrWhiteSpace(ssoAuthority))
{
    if (builder.Environment.IsDevelopment()) ssoAuthority = "http://localhost:5099";
    else throw new InvalidOperationException("Missing required environment variable SSO_AUTHORITY (MiniSSO base URL).");
}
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
    opts.ReadOnlyPostPaths = ["/api/v1/export/table.xlsx", "/api/v1/export/table.pdf"]; // chỉ tính và xuất, không ghi dữ liệu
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
            await using var startupLock = await VinaCore.Core.Data.VinaSafeMigrator.LockStartupAsync(activeConn, "minipay");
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
// Hai người bấm cùng lúc: lần sau nhận 409, không ghi tiền hai lần (xem IsConcurrencyToken trong AppDbContext).
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (DbUpdateException ex) when (!ctx.Response.HasStarted && (ex is DbUpdateConcurrencyException || (ex.InnerException?.Message ?? "").Contains("unique", StringComparison.OrdinalIgnoreCase)))
    {
        ctx.Response.StatusCode = StatusCodes.Status409Conflict;
        await ctx.Response.WriteAsJsonAsync(new { error = "Bản ghi vừa được người khác xử lý. Hãy tải lại." });
    }
});
FleetObs.ReportLicense(ssoAuthority, "minipay");
app.UseAuthentication();
app.UseAuthorization();
app.Use(MiniPay.Services.AccountGate.InvokeAsync);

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

// SSO chung: OIDC Authorization Code + PKCE (vinacore-fleet-sso) qua MiniSSO + cookie HttpOnly
var ssoClientSecret = Environment.GetEnvironmentVariable("SSO_CLIENT_SECRET") ?? string.Empty;
app.MapVinaSsoAuthEndpoints(o =>
{
    o.Authority = ssoAuthority;
    o.LegacyPasswordClientSecret = ssoClientSecret;
});

// Multi-tenant (merchant): org = header X-Api-Key / cookie org_key.
app.Use(async (ctx, next) =>
{
    var headerKey = ctx.Request.Headers["X-Api-Key"].FirstOrDefault();
    var key = headerKey;
    if (string.IsNullOrWhiteSpace(key)) ctx.Request.Cookies.TryGetValue(TenantContext.CookieName, out key);
    if (!string.IsNullOrWhiteSpace(key))
    {
        using var lookup = app.Services.CreateScope();
        var ldb = lookup.ServiceProvider.GetRequiredService<AppDbContext>();
        var org = await ldb.Orgs.FirstOrDefaultAsync(o => o.ApiKey == key);
        if (org is null && !string.IsNullOrWhiteSpace(headerKey) || org is { IsActive: false })
        {
            // Khóa sai mà đi tiếp thì dữ liệu sẽ rơi vào đơn vị mặc định.
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await ctx.Response.WriteAsJsonAsync(new { error = "Khóa API không đúng hoặc đơn vị đã ngừng hoạt động." });
            return;
        }
        if (org != null) ctx.RequestServices.GetRequiredService<ITenantContext>().OrgId = org.Id;
    }
    await next();
});
app.Use(MiniPay.Services.SessionTenant.InvokeAsync);

app.UseDefaultFiles();
app.UseStaticFiles();

// ===== Cổng thanh toán VNPay =====

app.MapPost("/api/pay/create", async (CreatePayDto dto, VnPayService vnp, AppDbContext db, ITenantContext tenant, HttpContext ctx) =>
{
    if (!vnp.Configured) return Results.BadRequest(new { error = VnPayService.NotConfigured });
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
    await using var tx = await db.Database.BeginTransactionAsync();
    if (rsp == "00") await VietQrService.MarkPaidAsync(db, p);
    else p.Status = PayStatus.Failed;
    await db.SaveChangesAsync();
    await tx.CommitAsync();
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
        message = !vnp.Configured ? VnPayService.NotConfigured : !ok ? "Sai chữ ký" : rsp == "00" ? "Thanh toán thành công" : "Thanh toán thất bại/hủy"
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
    if (!momo.Configured) return Results.BadRequest(new { error = MomoService.NotConfigured });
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
    await using var tx = await db.Database.BeginTransactionAsync();
    if (dto.resultCode == 0) await VietQrService.MarkPaidAsync(db, p);
    else p.Status = PayStatus.Failed;
    await db.SaveChangesAsync();
    await tx.CommitAsync();
    return Results.Json(new { RspCode = "00", Message = "Confirm Success" });
}).AllowAnonymous();

app.MapGet("/api/pay/momo/return", (MomoService momo, HttpContext ctx) =>
{
    var q = ctx.Request.Query;
    var hasResultCode = int.TryParse(q["resultCode"].ToString(), out var resultCode);
    var dto = new MomoIpn
    {
        partnerCode = q["partnerCode"].ToString(),
        orderId = q["orderId"].ToString(),
        requestId = q["requestId"].ToString(),
        amount = long.TryParse(q["amount"].ToString(), out var amt) ? amt : 0,
        orderInfo = q["orderInfo"].ToString(),
        orderType = q["orderType"].ToString(),
        transId = long.TryParse(q["transId"].ToString(), out var tid) ? tid : 0,
        resultCode = hasResultCode ? resultCode : -1,
        message = q["message"].ToString(),
        payType = q["payType"].ToString(),
        responseTime = long.TryParse(q["responseTime"].ToString(), out var rt) ? rt : 0,
        extraData = q["extraData"].ToString(),
        signature = q["signature"].ToString()
    };
    var ok = !string.IsNullOrWhiteSpace(dto.signature) && momo.ValidateIpn(dto);
    var success = ok && hasResultCode && resultCode == 0;
    return Results.Ok(new
    {
        verified = ok,
        orderId = dto.orderId,
        requestId = dto.requestId,
        transId = dto.transId,
        amount = dto.amount,
        resultCode = dto.resultCode,
        success,
        message = !momo.Configured ? MomoService.NotConfigured : !ok ? "Sai chữ ký" : success ? "Thanh toán thành công" : (string.IsNullOrWhiteSpace(dto.message) ? "Thanh toán thất bại/hủy" : dto.message)
    });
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
}).RequireAuthorization(p => p.RequireAssertion(c => MasterAndBiEndpoints.IsAdmin(c.User)));

// Import giao dịch thanh toán thật (ĐÃ KHÓA AUTH!)
app.MapPost("/api/import/payments", async (List<ImportPayDto> rows, AppDbContext db, ITenantContext tc) =>
{
    if (rows == null || rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu." });
    int added = 0, skipped = 0;
    var orgId = tc.OrgId;
    var existRefs = db.Payments.Where(p => p.OrgId == orgId).Select(p => p.TxnRef).ToHashSet();
    foreach (var row in rows)
    {
        if (string.IsNullOrWhiteSpace(row.TxnRef) || row.Amount <= 0) { skipped++; continue; }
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
}).RequireMoneyRole();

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
}).RequireMoneyRole();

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
        .AsNoTracking().ToListAsync();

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
        batch.Note, batch.SourceType, batch.FileName, batch.ApprovedBy, batch.ApprovedAt,
        batch.CreatedAt, batch.CompletedAt,
        details = batch.Details.OrderBy(d => d.Id).Select(d => new
        {
            d.Id, d.BankTxnNo, d.TxnRef, d.TxnTime, d.Amount, d.SenderAccount, d.ReceiverAccount,
            d.Remark, d.Direction, matchStatus = d.MatchStatus.ToString(), d.PaymentIntentId, d.SystemAmount,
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
}).RequireMoneyRole();

app.MapGet("/api/reconcile/summary", async (AppDbContext db, ITenantContext tc) =>
{
    var batches = await db.ReconcileBatches
        .Where(b => b.OrgId == tc.OrgId)
        .AsNoTracking().ToListAsync();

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
    }).AsNoTracking().ToListAsync();

    return Results.Ok(list);
}).RequireAuthorization();

app.MapPost("/api/spa/payments", async (CreatePayReqDto dto, VnPayService vnp, MomoService momo, AppDbContext db, ITenantContext tc, HttpContext ctx) =>
{
    if (dto.Amount <= 0) return Results.BadRequest(new { error = "Số tiền thanh toán phải > 0 VND." });
    var provider = string.IsNullOrWhiteSpace(dto.Provider) ? "vietqr" : dto.Provider.Trim().ToLowerInvariant();
    if (provider == "vnpay" && !vnp.Configured) return Results.BadRequest(new { error = VnPayService.NotConfigured });
    if (provider == "momo" && !momo.Configured) return Results.BadRequest(new { error = MomoService.NotConfigured });
    var txnRef = $"TXN-{DateTime.Now:yyyyMMddHHmmss}-{Random.Shared.Next(100, 999)}";
    var orderId = string.IsNullOrWhiteSpace(dto.OrderId) ? $"ORD-{DateTime.Now:HHmmss}" : dto.OrderId.Trim();
    var orderInfo = string.IsNullOrWhiteSpace(dto.OrderInfo) ? $"Thanh toan don {orderId}" : dto.OrderInfo.Trim();
    var bankCode = string.IsNullOrWhiteSpace(dto.BankCode) ? (provider is "bank_qr" or "vietqr" ? "VCB" : "VNPAYQR") : dto.BankCode.Trim();

    var qrContent = await VietQrService.BuildEscrowQrAsync(db, tc.OrgId, dto.Amount, txnRef, "MINIPAY");
    if (qrContent == "" && provider is ("vietqr" or "bank_qr")) return Results.BadRequest(new { error = VietQrService.NoEscrowAccount });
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
    var payUrl = !vnp.Configured ? null : vnp.BuildPaymentUrl(txnRef, dto.Amount, orderInfo, "127.0.0.1", $"{baseUrl}/api/pay/return", bankCode);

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

    p.ResponseCode = "00";
    p.BankCode = string.IsNullOrWhiteSpace(dto?.BankCode) ? (p.BankCode ?? "VCB") : dto!.BankCode!.Trim();
    p.VnpTransactionNo = string.IsNullOrWhiteSpace(dto?.BankTxnNo) ? $"GW-{DateTime.Now:HHmmssfff}" : dto!.BankTxnNo!.Trim();
    await VietQrService.MarkPaidAsync(db, p);
    await db.SaveChangesAsync();
    await tx.CommitAsync();

    return Results.Ok(new { p.Id, p.TxnRef, status = p.Status.ToString(), p.PaidAt, p.VnpTransactionNo, msg = "Đã xác nhận thanh toán thành công." });
}).RequireMoneyRole();

// Hoàn tiền chỉ đi qua /api/v1/refunds (người lập và người duyệt tách biệt).
app.MapPost("/api/spa/reconcile/batches/{id:long}/resolve/{detailId:long}", async (long id, long detailId, ResolveDto? dto, ReconcileService recService, ITenantContext tc, ClaimsPrincipal user) =>
{
    var (ok, msg, batch) = await recService.ResolveDiscrepancyAsync(id, detailId, tc.OrgId, dto?.Note, null, EnterpriseFlowEndpoints.GetActorEmail(user));
    if (!ok) return Results.BadRequest(new { error = msg });
    return Results.Ok(new { ok, msg, batchStatus = batch!.Status.ToString(), batch.MatchedCount, batch.MismatchedCount, batch.UnmatchedCount, batch.MatchedAmount });
}).RequireMoneyRole();

app.MapGet("/api/spa/settlement", async (AppDbContext db, ITenantContext tc) =>
{
    var payments = await db.Payments.AsNoTracking().Where(p => p.OrgId == tc.OrgId).OrderByDescending(p => p.CreatedAt).ToListAsync();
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

static string FormatExportCell(System.Text.Json.JsonElement cell) => cell.ValueKind switch
{
    System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined => "",
    System.Text.Json.JsonValueKind.String => cell.GetString() ?? "",
    _ => cell.ToString()
};

app.MapPost("/api/v1/export/table.xlsx", (CustomTableExportRequest req, ExportService exp) =>
{
    var title = string.IsNullOrWhiteSpace(req.Title) ? "Báo cáo MiniPay" : req.Title!.Trim();
    var slug = string.IsNullOrWhiteSpace(req.FileName) ? "minipay-bao-cao" : req.FileName!.Trim();
    var cols = (req.Columns ?? []).ToArray();
    var rows = (req.Rows ?? []).Select(r => (r ?? []).Select(FormatExportCell).ToList()).ToList();
    var bytes = exp.BuildCustomTableExcel(title, cols, rows);
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{slug}.xlsx");
}).RequireAuthorization();

app.MapPost("/api/v1/export/table.pdf", (CustomTableExportRequest req, ExportService exp) =>
{
    var title = string.IsNullOrWhiteSpace(req.Title) ? "Báo cáo MiniPay" : req.Title!.Trim();
    var slug = string.IsNullOrWhiteSpace(req.FileName) ? "minipay-bao-cao" : req.FileName!.Trim();
    var cols = (req.Columns ?? []).ToArray();
    var rows = (req.Rows ?? []).Select(r => (r ?? []).Select(FormatExportCell).ToList()).ToList();
    var bytes = exp.BuildCustomTablePdf(title, cols, rows);
    return Results.File(bytes, "application/pdf", $"{slug}.pdf");
}).RequireAuthorization();

// Enterprise Flows, 8 Master Data Screens, BI Reports & Wave 2-3 Modules
app.MapEnterpriseFlowEndpoints();
app.MapMasterAndBiEndpoints();
app.MapWave23Endpoints();
app.MapWebhookDlqEndpoints();
app.MapDunningEndpoints();
app.MapRecurringBillingEndpoints();
app.UseVinaCorePlatform();

// React BrowserRouter SPA Fallback
app.MapFallbackToFile("index.html");

app.Run();

record CreatePayDto(long Amount, string? OrderId, string? OrderInfo, string? BankCode);
record CreatePayReqDto(long Amount, string? OrderId, string? OrderInfo, string? Provider, string? BankCode);
record ConfirmPayDto(string? BankCode, string? BankTxnNo);
record ResolveDto(string? Note);
record RegisterOrgDto(string Name);
record ImportPayDto(string? TxnRef, string? OrderId, long Amount, string? OrderInfo, string? BankCode, bool IsPaid, DateTime? CreatedAt);
record CreateReconcileBatchDto(string? BatchCode, string? BankCode, string? AccountNo, DateTime? StatementDate, string? Note, List<BankStatementInputDto> Items);

public partial class Program { }
