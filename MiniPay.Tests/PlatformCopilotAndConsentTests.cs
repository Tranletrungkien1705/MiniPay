using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MiniPay.Data;
using Xunit;

namespace MiniPay.Tests;

public class PlatformCopilotAndConsentTests
{
    private sealed class HeaderAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-User", out var uid) || string.IsNullOrWhiteSpace(uid))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var rolesRaw = Request.Headers.TryGetValue("X-Test-Roles", out var r) ? r.ToString() : "ThuQuy";
            var claims = new List<Claim>
            {
                new("sub", uid.ToString()),
                new("name", uid.ToString()),
                new("email", $"{uid}@minipay.vn")
            };
            foreach (var role in rolesRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                claims.Add(new Claim("role", role));
            }

            var identity = new ClaimsIdentity(claims, "TestScheme", "name", "role");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "TestScheme")));
        }
    }

    private static WebApplicationFactory<Program> CreateFactory(string dbFile) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:DefaultConnection", $"Data Source={dbFile}");
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = $"Data Source={dbFile}"
                });
            });
            builder.ConfigureServices(services =>
            {
                services.AddAuthentication(opts =>
                {
                    opts.DefaultAuthenticateScheme = "TestScheme";
                    opts.DefaultChallengeScheme = "TestScheme";
                }).AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>("TestScheme", _ => { });
            });
        });

    [Fact]
    public async Task ConsentEndpoints_EnforceTier1_And_PreLoginRoutesKeepZero401()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"mp_consent_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile);
            using var client = factory.CreateClient();

            // Pre-login landing & platform routes never emit 401
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/session")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/copilot/meta")).StatusCode);

            var policy = await client.GetFromJsonAsync<JsonElement>("/api/v1/consent/policy");
            Assert.Equal("2026.1", policy.GetProperty("policyVersion").GetString());

            // Missing Tier 1 -> 400 BadRequest
            var bad = await client.PostAsJsonAsync("/api/v1/consent/accept", new
            {
                userId = "u-pay-1",
                email = "thuquy@minipay.vn",
                fullName = "Trần Thủ Quỹ",
                consentProfileAndLogin = false,
                consentPreferencesAndAiHistory = true
            });
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

            // Tier 1 checked -> 200 OK
            var ok = await client.PostAsJsonAsync("/api/v1/consent/accept", new
            {
                userId = "u-pay-1",
                email = "thuquy@minipay.vn",
                fullName = "Trần Thủ Quỹ",
                role = "ThuQuy",
                systemCode = "MiniPay",
                consentProfileAndLogin = true,
                consentPreferencesAndAiHistory = true
            });
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

            // Đăng ký không cần đăng nhập, nhưng xem lại thì chỉ chính chủ.
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/consent/me?email=thuquy@minipay.vn")).StatusCode);
            using var owner = factory.CreateClient();
            owner.DefaultRequestHeaders.Add("X-Test-User", "thuquy");
            // Dòng do khách gửi kèm email này không tính cho tài khoản chưa xác minh email.
            var before = await owner.GetFromJsonAsync<JsonElement>("/api/v1/consent/me");
            Assert.False(before.GetProperty("hasAcceptedTier1").GetBoolean());
            var own = await owner.PostAsJsonAsync("/api/v1/consent/accept", new
            {
                email = "thuquy@minipay.vn",
                fullName = "Trần Thủ Quỹ",
                consentProfileAndLogin = true,
                consentPreferencesAndAiHistory = true
            });
            Assert.Equal(HttpStatusCode.OK, own.StatusCode);
            var me = await owner.GetFromJsonAsync<JsonElement>("/api/v1/consent/me");
            Assert.True(me.GetProperty("hasAcceptedTier1").GetBoolean());
            Assert.True(me.GetProperty("hasAcceptedTier2").GetBoolean());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }

    [Fact]
    public async Task PayOpsCopilot_EnforcesRbac_And_RunsAllFourRealToolsWithConfirmCard()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"mp_copilot_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile);

            // 1. Guest gets 0 tools & 401/403 on restricted prompt
            using var guest = factory.CreateClient();
            var guestMeta = await guest.GetFromJsonAsync<JsonElement>("/api/v1/copilot/meta");
            Assert.Empty(guestMeta.GetProperty("allowedTools").EnumerateArray());
            var guestDenied = await guest.PostAsJsonAsync("/api/v1/copilot/chat", new
            {
                message = "Kiểm tra số dư Escrow và Rolling Reserve hiện tại",
                role = "Admin"
            });
            Assert.Contains(guestDenied.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });

            // 2. Sales has create_vietqr_payment_draft only, blocked from run_fee_audit_check
            using var sales = factory.CreateClient();
            sales.DefaultRequestHeaders.Add("X-Test-User", "sales-pay");
            sales.DefaultRequestHeaders.Add("X-Test-Roles", "Sales");
            var salesBlocked = await sales.PostAsJsonAsync("/api/v1/copilot/chat", new
            {
                message = "Chạy kiểm toán phí ngân hàng MDR"
            });
            Assert.Equal(HttpStatusCode.Forbidden, salesBlocked.StatusCode);

            // 3. ThuQuy / DoiSoat executes ReadOnly + Mutating tools with Confirm Card
            using var treasury = factory.CreateClient();
            treasury.DefaultRequestHeaders.Add("X-Test-User", "thuquy-pay");
            treasury.DefaultRequestHeaders.Add("X-Test-Roles", "ThuQuy,DoiSoat");

            var meta = await treasury.GetFromJsonAsync<JsonElement>("/api/v1/copilot/meta");
            Assert.Equal("PayOpsCopilot", meta.GetProperty("persona").GetProperty("botName").GetString());
            var toolNames = meta.GetProperty("allowedTools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToList();
            Assert.Contains("check_payment_and_escrow_balance", toolNames);
            Assert.Contains("list_unmatched_bank_records", toolNames);
            Assert.Contains("create_vietqr_payment_draft", toolNames);
            Assert.Contains("run_fee_audit_check", toolNames);

            // Tool 1: check_payment_and_escrow_balance
            var balResp = await treasury.PostAsJsonAsync("/api/v1/copilot/chat", new
            {
                message = "Kiểm tra số dư Escrow và Rolling Reserve hiện tại"
            });
            Assert.Equal(HttpStatusCode.OK, balResp.StatusCode);
            var balJson = await balResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("check_payment_and_escrow_balance", balJson.GetProperty("toolExecuted").GetString());
            Assert.Equal(6, balJson.GetProperty("table").GetProperty("rows").GetArrayLength());

            // Tool 2: list_unmatched_bank_records
            var unmResp = await treasury.PostAsJsonAsync("/api/v1/copilot/chat", new
            {
                message = "Liệt kê các dòng sao kê ngân hàng chưa khớp đối soát"
            });
            Assert.Equal(HttpStatusCode.OK, unmResp.StatusCode);
            var unmJson = await unmResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("list_unmatched_bank_records", unmJson.GetProperty("toolExecuted").GetString());
            Assert.True(unmJson.GetProperty("table").GetProperty("rows").GetArrayLength() >= 1);

            // Tool 3: create_vietqr_payment_draft -> Confirm Card -> persists PaymentIntent
            var qrDraftResp = await treasury.PostAsJsonAsync("/api/v1/copilot/chat", new
            {
                message = "Tạo mã VietQR 2.500.000đ cho đơn ORD-COPILOT-99 ngân hàng VCB"
            });
            Assert.Equal(HttpStatusCode.OK, qrDraftResp.StatusCode);
            var qrDraftJson = await qrDraftResp.Content.ReadFromJsonAsync<JsonElement>();
            var qrActionId = qrDraftJson.GetProperty("pendingAction").GetProperty("actionId").GetString()!;

            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                Assert.False(await db.Payments.AnyAsync(p => p.OrderId == "ORD-COPILOT-99"));
            }

            var qrConfirmResp = await treasury.PostAsync($"/api/v1/copilot/confirm/{qrActionId}", null);
            Assert.Equal(HttpStatusCode.OK, qrConfirmResp.StatusCode);
            var qrConfirmJson = await qrConfirmResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("create_vietqr_payment_draft", qrConfirmJson.GetProperty("toolExecuted").GetString());
            var createdTxnRef = qrConfirmJson.GetProperty("entityCode").GetString()!;
            Assert.StartsWith("TXN-VQR-", createdTxnRef);

            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var savedPay = await db.Payments.FirstOrDefaultAsync(p => p.TxnRef == createdTxnRef);
                Assert.NotNull(savedPay);
                Assert.Equal(2_500_000, savedPay!.Amount);
                Assert.Equal("ORD-COPILOT-99", savedPay.OrderId);
                Assert.Contains(createdTxnRef, savedPay.VietQrPayload); // QR mang đủ mã để đối soát
            }

            // Tool 4: run_fee_audit_check -> Confirm Card -> persists AuditLog & BankFeeAuditItem
            var auditDraftResp = await treasury.PostAsJsonAsync("/api/v1/copilot/chat", new
            {
                message = "Chạy kiểm toán phí ngân hàng MDR"
            });
            Assert.Equal(HttpStatusCode.OK, auditDraftResp.StatusCode);
            var auditActionId = (await auditDraftResp.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("pendingAction").GetProperty("actionId").GetString()!;

            var auditConfirmResp = await treasury.PostAsync($"/api/v1/copilot/confirm/{auditActionId}", null);
            Assert.Equal(HttpStatusCode.OK, auditConfirmResp.StatusCode);
            var auditConfirmJson = await auditConfirmResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("run_fee_audit_check", auditConfirmJson.GetProperty("toolExecuted").GetString());
            Assert.StartsWith("AUDRUN-", auditConfirmJson.GetProperty("entityCode").GetString());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }
}
