using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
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

public sealed class WebhookDlqTests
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
                new Claim("sub", "test-treasurer"),
                new Claim("name", "Treasurer Tester"),
                new Claim("email", "treasurer@minipay.vn"),
                new Claim("role", "Admin")
            };
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")), "Test");
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    private static WebApplicationFactory<Program> CreateFactory(string dbFile) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = $"Data Source={dbFile}"
                });
            });
            builder.ConfigureTestServices(services =>
            {
                services.AddAuthentication(o =>
                {
                    o.DefaultAuthenticateScheme = "Test";
                    o.DefaultChallengeScheme = "Test";
                }).AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
            });
        });

    [Fact]
    public async Task WebhookDlq_SeedsDomainEvents_VerifiesHmac_AndReplaysSingleAndBatch()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"minipay_wh_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile);
            using var client = factory.CreateClient();

            var listResp = await client.GetAsync("/api/v1/webhook-dlq");
            Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
            var listJson = await listResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(listJson.GetProperty("items").GetArrayLength() >= 10);
            Assert.Equal("MiniPay", listJson.GetProperty("appCode").GetString());

            var eventTypes = listJson.GetProperty("eventTypes").EnumerateArray().Select(x => x.GetString()).ToHashSet();
            Assert.Contains("payment.vietqr.settled", eventTypes);
            Assert.Contains("payment.refund.completed", eventTypes);
            Assert.Contains("settlement.batch.disbursed", eventTypes);
            Assert.Contains("merchant.kyc.approved", eventTypes);
            Assert.Contains("chargeback.dispute.opened", eventTypes);

            var secret = listJson.GetProperty("defaultSecret").GetString()!;

            var dlqResp = await client.GetAsync("/api/v1/webhook-dlq?status=DLQ_Failed");
            Assert.Equal(HttpStatusCode.OK, dlqResp.StatusCode);
            var dlqItems = (await dlqResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().ToList();
            Assert.True(dlqItems.Count >= 3);

            var first = dlqItems[0];
            var firstId = first.GetProperty("id").GetString()!;
            var payload = first.GetProperty("requestPayloadJson").GetString()!;
            var sig = first.GetProperty("signatureHeader").GetString()!;

            var okVerify = await client.PostAsJsonAsync("/api/v1/webhook-dlq/verify-hmac", new { payload, secret, signature = sig });
            Assert.True((await okVerify.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("valid").GetBoolean());

            var badVerify = await client.PostAsJsonAsync("/api/v1/webhook-dlq/verify-hmac", new { payload, secret = "wrong_secret", signature = sig });
            Assert.False((await badVerify.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("valid").GetBoolean());

            var oldRetry = first.GetProperty("retryCount").GetInt32();
            var replayResp = await client.PostAsJsonAsync($"/api/v1/webhook-dlq/{firstId}/replay", new { note = "Replay MiniPay DLQ" });
            Assert.Equal(HttpStatusCode.OK, replayResp.StatusCode);
            var replayBody = await replayResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Delivered", replayBody.GetProperty("item").GetProperty("status").GetString());
            Assert.Equal(200, replayBody.GetProperty("item").GetProperty("httpStatusCode").GetInt32());
            Assert.Equal(oldRetry + 1, replayBody.GetProperty("item").GetProperty("retryCount").GetInt32());

            var batchIds = dlqItems.Skip(1).Take(2).Select(x => x.GetProperty("id").GetString()!).ToList();
            var batchResp = await client.PostAsJsonAsync("/api/v1/webhook-dlq/batch-replay", new { ids = batchIds });
            Assert.Equal(HttpStatusCode.OK, batchResp.StatusCode);
            var batchBody = await batchResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(batchIds.Count, batchBody.GetProperty("replayedCount").GetInt32());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }
}
