using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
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

public sealed class DomainWorkflowE2ETests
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
                new Claim("sub", "e2e-admin"),
                new Claim("name", "E2E Admin"),
                new Claim("email", Request.Headers.TryGetValue("X-Test-Email", out var mail) ? mail.ToString() : "e2e-admin@minipay.vn"),
                new Claim("role", "Admin")
            };
            var identity = new ClaimsIdentity(claims, "Test");
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), "Test");
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    private static WebApplicationFactory<Program> CreateFactory(string dbFile, bool withAuth) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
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

    private static string SignVnPayParams(SortedDictionary<string, string> p, string hashSecret)
    {
        var sb = new StringBuilder();
        foreach (var kv in p)
        {
            if (string.IsNullOrEmpty(kv.Value)) continue;
            if (sb.Length > 0) sb.Append('&');
            sb.Append(kv.Key).Append('=').Append(WebUtility.UrlEncode(kv.Value));
        }
        using var h = new HMACSHA512(Encoding.UTF8.GetBytes(hashSecret));
        var hash = h.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
        var hex = new StringBuilder(hash.Length * 2);
        foreach (var b in hash) hex.Append(b.ToString("x2"));
        return $"{sb}&vnp_SecureHash={hex}";
    }

    private static void AssertExcelMagic(byte[] bytes)
    {
        Assert.True(bytes.Length > 100);
        Assert.Equal((byte)'P', bytes[0]);
        Assert.Equal((byte)'K', bytes[1]);
    }

    private static void AssertPdfMagic(byte[] bytes)
    {
        Assert.True(bytes.Length > 100);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
    }

    [Fact]
    public async Task Guest_CannotAccessProtectedDomainEndpoints_Returns401()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"minipay_e2e_guest_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile, withAuth: false);
            using var client = factory.CreateClient();

            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/payments")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/payments", new { amount = 100_000 })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/reports/bi")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/settlements")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/export/payments.xlsx")).StatusCode);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }

    [Fact]
    public async Task DomainWorkflow_PaymentOrderQr_WebhookVerify_AgingSchedule_RefundSettle_And_Exports()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"minipay_e2e_wf_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile, withAuth: true);
            using var client = factory.CreateClient();

            // 1. Payment Order & VietQR Link + VNPay Payment URL
            var qrResp = await client.PostAsJsonAsync("/api/v1/payments", new
            {
                amount = 5_000_000,
                orderId = "ORD-E2E-QR-001",
                orderInfo = "Don hang E2E VietQR",
                provider = "vietqr",
                bankCode = "VCB",
                idempotencyKey = "IDEM-E2E-QR-001",
                startAsInitiated = false
            });
            Assert.Equal(HttpStatusCode.OK, qrResp.StatusCode);
            var qrJson = await qrResp.Content.ReadFromJsonAsync<JsonElement>();
            var qrContent = qrJson.GetProperty("qrContent").GetString() ?? "";
            Assert.StartsWith("000201010212", qrContent);
            Assert.Contains("A000000727", qrContent);

            var vnpCreateResp = await client.PostAsJsonAsync("/api/pay/create", new
            {
                amount = 3_000_000L,
                orderId = "ORD-E2E-VNP-001",
                orderInfo = "Don hang E2E VNPay",
                bankCode = "NCB"
            });
            Assert.Equal(HttpStatusCode.OK, vnpCreateResp.StatusCode);
            var vnpCreated = await vnpCreateResp.Content.ReadFromJsonAsync<JsonElement>();
            var vnpTxnRef = vnpCreated.GetProperty("txnRef").GetString()!;
            var payUrl = vnpCreated.GetProperty("payUrl").GetString() ?? "";
            Assert.Contains("vnp_SecureHash=", payUrl);

            // 2. Webhook Callback Verify (VNPay IPN invalid + valid signature & Webhook DLQ HMAC verify)
            var badIpn = await client.GetAsync($"/api/pay/ipn?vnp_TxnRef={vnpTxnRef}&vnp_Amount=300000000&vnp_ResponseCode=00&vnp_SecureHash=bad_sig");
            Assert.Equal(HttpStatusCode.OK, badIpn.StatusCode);
            Assert.Equal("97", (await badIpn.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("rspCode").GetString());

            var ipnParams = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["vnp_Amount"] = "300000000",
                ["vnp_BankCode"] = "NCB",
                ["vnp_ResponseCode"] = "00",
                ["vnp_TmnCode"] = "2QXUI4J4",
                ["vnp_TransactionNo"] = "14567890",
                ["vnp_TxnRef"] = vnpTxnRef
            };
            var signedQuery = SignVnPayParams(ipnParams, "RAOEXHYVSDDIIENYWSLDIIZTANRPADBB");
            var goodIpn = await client.GetAsync($"/api/pay/ipn?{signedQuery}");
            Assert.Equal(HttpStatusCode.OK, goodIpn.StatusCode);
            Assert.Equal("00", (await goodIpn.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("rspCode").GetString());

            var statusResp = await client.GetAsync($"/api/pay/status?txnRef={Uri.EscapeDataString(vnpTxnRef)}");
            Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
            Assert.Equal("Paid", (await statusResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

            var dlqListResp = await client.GetAsync("/api/v1/webhook-dlq");
            Assert.Equal(HttpStatusCode.OK, dlqListResp.StatusCode);
            var dlqJson = await dlqListResp.Content.ReadFromJsonAsync<JsonElement>();
            var firstWh = dlqJson.GetProperty("items")[0];
            var verifyOk = await client.PostAsJsonAsync("/api/v1/webhook-dlq/verify-hmac", new
            {
                payload = firstWh.GetProperty("requestPayloadJson").GetString(),
                secret = dlqJson.GetProperty("defaultSecret").GetString(),
                signature = firstWh.GetProperty("signatureHeader").GetString()
            });
            Assert.Equal(HttpStatusCode.OK, verifyOk.StatusCode);
            Assert.True((await verifyOk.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("valid").GetBoolean());

            // 3. Dunning / Aging Schedule & Escrow Reserve Maturity
            var biResp = await client.GetAsync("/api/v1/reports/bi");
            Assert.Equal(HttpStatusCode.OK, biResp.StatusCode);
            var biJson = await biResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(4, biJson.GetProperty("reconcileAging").GetArrayLength());
            Assert.Equal(3, biJson.GetProperty("settlementAging").GetArrayLength());

            var schedResp = await client.GetAsync("/api/v1/masters/settlement-schedules");
            Assert.Equal(HttpStatusCode.OK, schedResp.StatusCode);
            Assert.True((await schedResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").GetArrayLength() >= 1);

            var escrowResp = await client.GetAsync("/api/v1/escrow/reserves");
            Assert.Equal(HttpStatusCode.OK, escrowResp.StatusCode);
            Assert.True((await escrowResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reserves").GetProperty("items").GetArrayLength() >= 1);

            // 4. Refund + Settlement Payout Workflow
            var payLookupResp = await client.GetAsync($"/api/v1/payments?q={Uri.EscapeDataString(vnpTxnRef)}");
            Assert.Equal(HttpStatusCode.OK, payLookupResp.StatusCode);
            var vnpPayId = (await payLookupResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items")[0].GetProperty("id").GetInt64();

            var rfCreate = await client.PostAsJsonAsync("/api/v1/refunds", new
            {
                paymentIntentId = vnpPayId,
                amount = 500_000L,
                reasonCode = "RF-CUST-CANCEL",
                reasonNote = "Hoàn một phần E2E"
            });
            Assert.Equal(HttpStatusCode.OK, rfCreate.StatusCode);
            var rfId = (await rfCreate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();

            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/v1/refunds/{rfId}/approve", null)).StatusCode); // không được tự duyệt
            using var rfIdChecker = factory.CreateClient();
            rfIdChecker.DefaultRequestHeaders.Add("X-Test-Email", "checker@minipay.vn");
            Assert.Equal(HttpStatusCode.OK, (await rfIdChecker.PostAsync($"/api/v1/refunds/{rfId}/approve", null)).StatusCode);
            var rfExec = await client.PostAsync($"/api/v1/refunds/{rfId}/execute", null);
            Assert.Equal(HttpStatusCode.OK, rfExec.StatusCode);
            Assert.Equal("PartiallyRefunded", (await rfExec.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("paymentStatus").GetString());

            // Create a fresh Paid payment to settle in a batch
            var settlePayResp = await client.PostAsJsonAsync("/api/v1/payments", new
            {
                amount = 4_000_000L,
                orderId = "ORD-E2E-STL-001",
                orderInfo = "Don hang cho quyet toan E2E",
                provider = "vietqr",
                bankCode = "VCB",
                idempotencyKey = "IDEM-E2E-STL-001",
                startAsInitiated = true
            });
            Assert.Equal(HttpStatusCode.OK, settlePayResp.StatusCode);
            var settlePayId = (await settlePayResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/v1/payments/{settlePayId}/authorize", null)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/api/v1/payments/{settlePayId}/capture", new { bankCode = "VCB", bankTxnNo = "VCB-E2E-1" })).StatusCode);

            var genStl = await client.PostAsync("/api/v1/settlements/generate", null);
            Assert.Equal(HttpStatusCode.OK, genStl.StatusCode);
            var stlId = (await genStl.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();

            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/v1/settlements/{stlId}/approve", null)).StatusCode); // không được tự duyệt
            using var stlIdChecker = factory.CreateClient();
            stlIdChecker.DefaultRequestHeaders.Add("X-Test-Email", "checker@minipay.vn");
            Assert.Equal(HttpStatusCode.OK, (await stlIdChecker.PostAsync($"/api/v1/settlements/{stlId}/approve", null)).StatusCode);
            var payoutResp = await client.PostAsync($"/api/v1/settlements/{stlId}/payout", null);
            Assert.Equal(HttpStatusCode.OK, payoutResp.StatusCode);
            Assert.Equal("Settled", (await payoutResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

            // 5. Real Excel (.xlsx) & PDF (.pdf) Exports
            AssertExcelMagic(await client.GetByteArrayAsync("/api/v1/export/payments.xlsx"));
            AssertPdfMagic(await client.GetByteArrayAsync("/api/v1/export/payments.pdf"));
            AssertExcelMagic(await client.GetByteArrayAsync("/api/v1/reports/bi/export.xlsx"));
            AssertPdfMagic(await client.GetByteArrayAsync("/api/v1/reports/bi/export.pdf"));
            AssertExcelMagic(await client.GetByteArrayAsync("/api/v1/settlements/export.xlsx"));
            AssertPdfMagic(await client.GetByteArrayAsync("/api/v1/settlements/export.pdf"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }
}
