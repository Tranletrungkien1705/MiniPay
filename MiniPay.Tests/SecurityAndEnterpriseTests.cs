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
                new Claim("email", Request.Headers.TryGetValue("X-Test-Email", out var mail) ? mail.ToString() : "admin@minipay.vn"),
                new Claim("role", "Admin")
            };
            var identity = new ClaimsIdentity(claims, "Test");
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), "Test");
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    // Windows can hold the file a moment after the host stops; a leftover temp file must not fail a passing test
    private static void DeleteDb(string dbFile)
    {
        SqliteConnection.ClearAllPools();
        for (var i = 0; i < 20; i++)
        {
            try { File.Delete(dbFile); return; }
            catch (IOException) { Thread.Sleep(100); }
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
            DeleteDb(dbFile);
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

            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/v1/refunds/{rfId}/approve", null)).StatusCode); // không được tự duyệt
            using var rfIdChecker = factory.CreateClient();
            rfIdChecker.DefaultRequestHeaders.Add("X-Test-Email", "checker@minipay.vn");
            var rfApprove = await rfIdChecker.PostAsync($"/api/v1/refunds/{rfId}/approve", null);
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
            DeleteDb(dbFile);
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
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/v1/settlements/{stlId}/approve", null)).StatusCode); // không được tự duyệt
            using var stlIdChecker = factory.CreateClient();
            stlIdChecker.DefaultRequestHeaders.Add("X-Test-Email", "checker@minipay.vn");
            Assert.Equal(HttpStatusCode.OK, (await stlIdChecker.PostAsync($"/api/v1/settlements/{stlId}/approve", null)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/v1/settlements/{stlId}/payout", null)).StatusCode);

            // BI Report JSON + XLSX + PDF
            var biResp = await client.GetAsync("/api/v1/reports/bi");
            Assert.Equal(HttpStatusCode.OK, biResp.StatusCode);
            var biJson = await biResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(biJson.GetProperty("grossVolume").GetInt64() > 0);
            // Overview must see every escrow bucket, or it reports a false variance
            Assert.True(biJson.GetProperty("pendingBalance").GetInt64() > 0);
            Assert.True(biJson.TryGetProperty("refundHoldBalance", out _) && biJson.TryGetProperty("payoutInTransitBalance", out _));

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
            DeleteDb(dbFile);
        }
    }

    [Fact]
    public async Task Wave23_SplitPayout_EscrowReserve_WebhookRetry_FeeAudit_And_EvidencePack_Work()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"minipay_w23_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile, withAuth: true);
            using var client = factory.CreateClient();

            // 1. Split Payouts
            var splitResp = await client.PostAsJsonAsync("/api/v1/split-payouts/calculate-and-disburse", new
            {
                ruleCode = "SPL-DROPSHIP-85",
                grossAmount = 10_000_000,
                sourceRefType = "PaymentIntent",
                sourceRefCode = "TXN-SPLIT-TEST",
                executeNow = true
            });
            Assert.Equal(HttpStatusCode.OK, splitResp.StatusCode);
            var splitJson = await splitResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Disbursed", splitJson.GetProperty("item").GetProperty("status").GetString());
            Assert.Equal(8_500_000, splitJson.GetProperty("item").GetProperty("primaryMerchantAmount").GetInt64());
            Assert.Equal(1_350_000, splitJson.GetProperty("item").GetProperty("partnerShareAmount").GetInt64());
            Assert.Equal(150_000, splitJson.GetProperty("item").GetProperty("platformFeeAmount").GetInt64());

            var splitPdf = await client.GetByteArrayAsync("/api/v1/split-payouts/export.pdf");
            Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(splitPdf, 0, 8));

            // 2. Escrow & Rolling Reserve Release + Statement Reconcile
            var escRes = await client.GetFromJsonAsync<JsonElement>("/api/v1/escrow/reserves?page=1&pageSize=15");
            var escrowAsset = escRes.GetProperty("summary").GetProperty("escrowAsset").GetInt64();
            var recStmt = await client.PostAsJsonAsync("/api/v1/escrow/reconcile-statement", new { actualBankClosingBalance = escrowAsset });
            Assert.Equal(HttpStatusCode.OK, recStmt.StatusCode);
            Assert.True((await recStmt.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("compliant").GetBoolean());

            var relMatured = await client.PostAsync("/api/v1/escrow/reserves/release-matured", null);
            Assert.Equal(HttpStatusCode.OK, relMatured.StatusCode);
            Assert.True((await relMatured.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("releasedCount").GetInt32() >= 1);

            // 3. Webhook Simulator & Retry
            var simWh = await client.PostAsJsonAsync("/api/v1/webhooks/simulate", new
            {
                eventType = "payment.paid",
                refId = "TXN-WH-TEST",
                targetUrl = "https://merchant.demo.vn/hooks",
                amount = 2_500_000,
                simulateHttpStatus = 504
            });
            Assert.Equal(HttpStatusCode.OK, simWh.StatusCode);
            var whLog = (await simWh.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("log");
            var whId = whLog.GetProperty("id").GetInt64();
            Assert.Equal("Retrying", whLog.GetProperty("status").GetString());
            Assert.StartsWith("sha256=", whLog.GetProperty("signature").GetString() ?? "");

            var retryWh = await client.PostAsJsonAsync($"/api/v1/webhooks/outbound/{whId}/retry", new { forceFail = false });
            Assert.Equal(HttpStatusCode.OK, retryWh.StatusCode);
            Assert.Equal("Delivered", (await retryWh.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("log").GetProperty("status").GetString());

            // 4. Automated Bank Fee Audit
            var runAudit = await client.PostAsync("/api/v1/fee-audit/run", null);
            Assert.Equal(HttpStatusCode.OK, runAudit.StatusCode);
            var auditXlsx = await client.GetByteArrayAsync("/api/v1/fee-audit/export.xlsx");
            Assert.Equal((byte)'P', auditXlsx[0]);
            Assert.Equal((byte)'K', auditXlsx[1]);

            // 5. Chargeback Evidence Pack PDF
            var cbList = await client.GetFromJsonAsync<JsonElement>("/api/v1/chargebacks?page=1&pageSize=15");
            var cbId = cbList.GetProperty("items")[0].GetProperty("id").GetInt64();
            var addEv = await client.PostAsJsonAsync($"/api/v1/chargebacks/{cbId}/evidences", new
            {
                documentType = "DeliveryPOD",
                fileName = "POD_Signed_Test.pdf",
                summary = "Khách hàng ký nhận"
            });
            Assert.Equal(HttpStatusCode.OK, addEv.StatusCode);
            var evPackPdf = await client.GetByteArrayAsync($"/api/v1/chargebacks/{cbId}/evidence-pack.pdf");
            Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(evPackPdf, 0, 8));

            // 6. Full-Page Detail Endpoints: Payment Detail (5 tabs), Settlement Detail (5 tabs), Reconcile Batch Detail
            var payList = await client.GetFromJsonAsync<JsonElement>("/api/v1/payments?page=1&pageSize=15");
            var firstPayId = payList.GetProperty("items")[0].GetProperty("id").GetInt64();
            var payDetail = await client.GetFromJsonAsync<JsonElement>($"/api/v1/payments/{firstPayId}");
            Assert.True(payDetail.TryGetProperty("payment", out _));
            Assert.True(payDetail.TryGetProperty("reconcileDetails", out _));
            Assert.True(payDetail.TryGetProperty("feeAudits", out _));
            Assert.True(payDetail.TryGetProperty("webhooks", out _));
            Assert.True(payDetail.TryGetProperty("auditLogs", out _));

            var stlList = await client.GetFromJsonAsync<JsonElement>("/api/v1/settlements?page=1&pageSize=15");
            var firstStlId = stlList.GetProperty("items")[0].GetProperty("id").GetInt64();
            var stlDetail = await client.GetFromJsonAsync<JsonElement>($"/api/v1/settlements/{firstStlId}");
            Assert.True(stlDetail.TryGetProperty("batch", out _));
            Assert.True(stlDetail.TryGetProperty("payments", out _));
            Assert.True(stlDetail.TryGetProperty("payoutOrders", out _));
            Assert.True(stlDetail.TryGetProperty("splits", out _));
            Assert.True(stlDetail.TryGetProperty("reserves", out _));
            Assert.True(stlDetail.TryGetProperty("ledger", out _));
        }
        finally
        {
            DeleteDb(dbFile);
        }
    }
}
