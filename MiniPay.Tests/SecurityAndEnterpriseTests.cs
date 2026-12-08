using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace MiniPay.Tests;

public class SecurityAndEnterpriseTests
{
    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var claims = new[]
            {
                new Claim("sub", "test-admin"),
                new Claim("name", "Admin Tester"),
                new Claim("email", "admin@minipay.vn"),
                new Claim("role", "Admin")
            };
            var identity = new ClaimsIdentity(claims, "Test");
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), "Test");
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    private static WebApplicationFactory<Program> CreateFactory(string dbFile, bool withAuth)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = $"Data Source={dbFile}"
                });
            });
            if (withAuth)
            {
                builder.ConfigureTestServices(services =>
                {
                    services.AddAuthentication(o =>
                    {
                        o.DefaultAuthenticateScheme = "Test";
                        o.DefaultChallengeScheme = "Test";
                    }).AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
                });
            }
        });
    }

    [Fact]
    public async Task Reconcile_Import_Orgs_And_V1Routes_RequireAuthorization()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"minipay_sec_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile, withAuth: false);
            using var client = factory.CreateClient();

            // Public routes stay accessible
            var health = await client.GetAsync("/healthz");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);

            // Previously exposed routes now strictly require auth
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/reconcile/summary")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/reconcile/batches")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/reconcile/batches/1")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/reconcile/batches/1/re-run", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/reconcile/batches", new { bankCode = "VCB", items = Array.Empty<object>() })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/import/payments", Array.Empty<object>())).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/orgs/register", new { name = "Rogue" })).StatusCode);

            // Enterprise v1 endpoints require auth
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/payments")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/refunds")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/masters/merchants")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/reports/bi")).StatusCode);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }

    [Fact]
    public async Task PaymentStateMachine_RefundWorkflow_And_Chargeback_WorkEndToEnd()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"minipay_flow_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile, withAuth: true);
            using var client = factory.CreateClient();

            // 1. Create Payment with real VietQR EMVCo CRC16 & Idempotency
            var createResp = await client.PostAsJsonAsync("/api/v1/payments", new
            {
                amount = 10_000_000,
                orderId = "ORD-FLOW-1",
                orderInfo = "Test flow state machine",
                provider = "vietqr",
                bankCode = "VCB",
                idempotencyKey = "IDEM-FLOW-1",
                startAsInitiated = true
            });
            Assert.Equal(HttpStatusCode.OK, createResp.StatusCode);
            var created = await createResp.Content.ReadFromJsonAsync<JsonElement>();
            var payId = created.GetProperty("id").GetInt64();
            var qrContent = created.GetProperty("qrContent").GetString() ?? "";
            Assert.StartsWith("000201010212", qrContent);
            Assert.Contains("A000000727", qrContent);
            Assert.Equal("Initiated", created.GetProperty("status").GetString());

            // 2. Authorize -> Capture -> Paid
            var authResp = await client.PostAsync($"/api/v1/payments/{payId}/authorize", null);
            Assert.Equal(HttpStatusCode.OK, authResp.StatusCode);
            Assert.Equal("Authorized", (await authResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

            var capResp = await client.PostAsJsonAsync($"/api/v1/payments/{payId}/capture", new { bankCode = "VCB", bankTxnNo = "VCB-CAP-1" });
            Assert.Equal(HttpStatusCode.OK, capResp.StatusCode);
            Assert.Equal("Paid", (await capResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

            // 3. Partial Refund Workflow: Requested -> Approved -> Refunded
            var rfReq = await client.PostAsJsonAsync("/api/v1/refunds", new
            {
                paymentIntentId = payId,
                amount = 4_000_000,
                reasonCode = "RF-CUST-CANCEL",
                reasonNote = "Hoàn 4 triệu theo thỏa thuận"
            });
            Assert.Equal(HttpStatusCode.OK, rfReq.StatusCode);
            var rfJson = await rfReq.Content.ReadFromJsonAsync<JsonElement>();
            var rfId = rfJson.GetProperty("id").GetInt64();
            Assert.Equal("Requested", rfJson.GetProperty("status").GetString());

            var rfApprove = await client.PostAsync($"/api/v1/refunds/{rfId}/approve", null);
            Assert.Equal(HttpStatusCode.OK, rfApprove.StatusCode);
            Assert.Equal("Approved", (await rfApprove.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

            var rfExec = await client.PostAsync($"/api/v1/refunds/{rfId}/execute", null);
            Assert.Equal(HttpStatusCode.OK, rfExec.StatusCode);
            var execJson = await rfExec.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Refunded", execJson.GetProperty("status").GetString());
            Assert.Equal("PartiallyRefunded", execJson.GetProperty("paymentStatus").GetString());

            // 4. Chargeback Queue: Open -> Submit Evidence -> Won
            var cbCreate = await client.PostAsJsonAsync("/api/v1/chargebacks", new
            {
                paymentIntentId = payId,
                disputeAmount = 6_000_000,
                reasonCode = "CB-10.4",
                evidenceSummary = "Cung cấp hóa đơn và chữ ký giao nhận"
            });
            Assert.Equal(HttpStatusCode.OK, cbCreate.StatusCode);
            var cbId = (await cbCreate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();

            var cbEv = await client.PostAsJsonAsync($"/api/v1/chargebacks/{cbId}/submit-evidence", new { evidenceSummary = "Đã nộp đủ hồ sơ" });
            Assert.Equal(HttpStatusCode.OK, cbEv.StatusCode);
            Assert.Equal("SubmittedToIssuer", (await cbEv.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

            var cbResolve = await client.PostAsJsonAsync($"/api/v1/chargebacks/{cbId}/resolve", new { won = true, note = "Thắng kiện" });
            Assert.Equal(HttpStatusCode.OK, cbResolve.StatusCode);
            Assert.Equal("Won", (await cbResolve.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }

    [Fact]
    public async Task MasterData_Settlement_And_BiReports_Export_WorkWithAuth()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"minipay_bi_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile, withAuth: true);
            using var client = factory.CreateClient();

            // Reconcile summary works when authenticated
            var recSum = await client.GetAsync("/api/reconcile/summary");
            Assert.Equal(HttpStatusCode.OK, recSum.StatusCode);

            // Master CRUD (Merchants)
            var mcList = await client.GetAsync("/api/v1/masters/merchants?page=1&pageSize=15");
            Assert.Equal(HttpStatusCode.OK, mcList.StatusCode);
            var mcJson = await mcList.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(mcJson.GetProperty("totalCount").GetInt32() >= 3);

            var mcAdd = await client.PostAsJsonAsync("/api/v1/masters/merchants", new
            {
                name = "Merchant Test CRUD",
                taxCode = "0109988776",
                kybStatus = "Verified",
                riskTier = "Low",
                rollingReservePercent = 2
            });
            Assert.Equal(HttpStatusCode.OK, mcAdd.StatusCode);

            // Generate Settlement Batch -> Approve -> Payout
            var stlGen = await client.PostAsync("/api/v1/settlements/generate", null);
            Assert.Equal(HttpStatusCode.OK, stlGen.StatusCode);
            var stlId = (await stlGen.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/v1/settlements/{stlId}/approve", null)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/v1/settlements/{stlId}/payout", null)).StatusCode);

            // BI Report JSON + XLSX + PDF
            var biResp = await client.GetAsync("/api/v1/reports/bi");
            Assert.Equal(HttpStatusCode.OK, biResp.StatusCode);
            var biJson = await biResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(biJson.GetProperty("grossVolume").GetInt64() > 0);

            var xlsx = await client.GetByteArrayAsync("/api/v1/reports/bi/export.xlsx");
            Assert.Equal((byte)'P', xlsx[0]);
            Assert.Equal((byte)'K', xlsx[1]);

            var pdf = await client.GetByteArrayAsync("/api/v1/reports/bi/export.pdf");
            Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdf, 0, 8));

            var mcPdf = await client.GetByteArrayAsync("/api/v1/masters/merchants/export.pdf");
            Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(mcPdf, 0, 8));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }
}
