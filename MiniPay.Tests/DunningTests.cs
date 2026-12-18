using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MiniPay.Data;
using Xunit;

namespace MiniPay.Tests;

public sealed class DunningTests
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

    private static WebApplicationFactory<Program> CreateFactory(string dbFile, bool withAuth = true) =>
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

    [Fact]
    public async Task DunningEndpoints_RequireAuthorization()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"minipay_dun_auth_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile, withAuth: false);
            using var client = factory.CreateClient();

            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/dunning/rules")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/dunning/candidates")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/dunning/run", new { dryRun = true })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/dunning/logs")).StatusCode);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }

    [Fact]
    public async Task DunningWorkflow_SeedsRules_DryRun_SweepIdempotency_AndTransitions()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"minipay_dun_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile);
            using var client = factory.CreateClient();

            // 1. Verify 4 seeded rules & 5 seeded execution logs
            var rulesResp = await client.GetAsync("/api/v1/dunning/rules");
            Assert.Equal(HttpStatusCode.OK, rulesResp.StatusCode);
            var rulesJson = await rulesResp.Content.ReadFromJsonAsync<JsonElement>();
            var rules = rulesJson.GetProperty("items").EnumerateArray().ToList();
            Assert.Equal(4, rules.Count);
            Assert.Equal(new[] { 1, 2, 3, 4 }, rules.Select(r => r.GetProperty("stageNo").GetInt32()).ToArray());

            var initialLogsJson = await client.GetFromJsonAsync<JsonElement>("/api/v1/dunning/logs?page=1&pageSize=15");
            var initialLogCount = initialLogsJson.GetProperty("totalCount").GetInt32();
            Assert.Equal(5, initialLogCount);

            // 2. Verify overdue candidates exist across stages
            var candResp = await client.GetAsync("/api/v1/dunning/candidates");
            Assert.Equal(HttpStatusCode.OK, candResp.StatusCode);
            var candJson = await candResp.Content.ReadFromJsonAsync<JsonElement>();
            var candidates = candJson.GetProperty("items").EnumerateArray().ToList();
            Assert.True(candidates.Count >= 5);
            Assert.Contains(candidates, c => c.GetProperty("matchedStageNo").GetInt32() >= 2 && c.GetProperty("lateFeeAmount").GetInt64() > 0);

            // 3. Dry-run returns overdue stage matches without DB writes
            var dryResp = await client.PostAsJsonAsync("/api/v1/dunning/run", new { dryRun = true });
            Assert.Equal(HttpStatusCode.OK, dryResp.StatusCode);
            var dryJson = await dryResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(dryJson.GetProperty("dryRun").GetBoolean());
            Assert.Equal(0, dryJson.GetProperty("createdCount").GetInt32());
            var dryMatched = dryJson.GetProperty("matchedCount").GetInt32();
            Assert.True(dryMatched >= 4);

            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                Assert.Equal(initialLogCount, await db.DunningExecutionLogs.CountAsync());
            }

            // 4. Execute live sweep persists logs with PayLink + late fee
            var runResp = await client.PostAsJsonAsync("/api/v1/dunning/run", new { dryRun = false });
            Assert.Equal(HttpStatusCode.OK, runResp.StatusCode);
            var runJson = await runResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(runJson.GetProperty("dryRun").GetBoolean());
            var createdCount = runJson.GetProperty("createdCount").GetInt32();
            Assert.Equal(dryMatched, createdCount);

            var runItems = runJson.GetProperty("items").EnumerateArray().ToList();
            Assert.Contains(runItems, x =>
                x.GetProperty("outcome").GetString() == "Created"
                && x.GetProperty("stageNo").GetInt32() is 2 or 3
                && x.GetProperty("lateFeeAmount").GetInt64() > 0
                && !string.IsNullOrWhiteSpace(x.GetProperty("paymentLinkUrl").GetString()));

            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                Assert.Equal(initialLogCount + createdCount, await db.DunningExecutionLogs.CountAsync());
            }

            // 5. Duplicate run skips already-sent stage
            var dupResp = await client.PostAsJsonAsync("/api/v1/dunning/run", new { dryRun = false });
            Assert.Equal(HttpStatusCode.OK, dupResp.StatusCode);
            var dupJson = await dupResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(0, dupJson.GetProperty("createdCount").GetInt32());
            Assert.True(dupJson.GetProperty("skippedCount").GetInt32() >= createdCount);

            // 6. Toggle rule off & back on works
            var stage1RuleId = rules[0].GetProperty("id").GetInt64();
            var toggleOffResp = await client.PutAsync($"/api/v1/dunning/rules/{stage1RuleId}/toggle", null);
            Assert.Equal(HttpStatusCode.OK, toggleOffResp.StatusCode);
            Assert.False((await toggleOffResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("item").GetProperty("isEnabled").GetBoolean());

            var toggleOnResp = await client.PutAsync($"/api/v1/dunning/rules/{stage1RuleId}/toggle", null);
            Assert.Equal(HttpStatusCode.OK, toggleOnResp.StatusCode);
            Assert.True((await toggleOnResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("item").GetProperty("isEnabled").GetBoolean());

            // 7. Escalate & Settle transitions on a Sent log
            var sentLogsJson = await client.GetFromJsonAsync<JsonElement>("/api/v1/dunning/logs?status=Sent&page=1&pageSize=15");
            var sentItems = sentLogsJson.GetProperty("items").EnumerateArray().ToList();
            Assert.NotEmpty(sentItems);
            var targetLogId = sentItems[0].GetProperty("id").GetInt64();

            var escResp = await client.PostAsJsonAsync($"/api/v1/dunning/logs/{targetLogId}/escalate", new { note = "Chuyển trưởng bộ phận công nợ" });
            Assert.Equal(HttpStatusCode.OK, escResp.StatusCode);
            var escBody = await escResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Escalated", escBody.GetProperty("item").GetProperty("status").GetString());

            var settleResp = await client.PostAsJsonAsync($"/api/v1/dunning/logs/{targetLogId}/settle", new { note = "Đã nhận tiền qua VietQR" });
            Assert.Equal(HttpStatusCode.OK, settleResp.StatusCode);
            var settleBody = await settleResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Settled", settleBody.GetProperty("item").GetProperty("status").GetString());

            // Escalate on already-settled log is rejected
            var badEscResp = await client.PostAsJsonAsync($"/api/v1/dunning/logs/{targetLogId}/escalate", new { note = "Should fail" });
            Assert.Equal(HttpStatusCode.BadRequest, badEscResp.StatusCode);

            // 8. Schedules, Cadence Update, Run-Preview, Pause/Resume Invoice & Chase History
            var schedJson = await client.GetFromJsonAsync<JsonElement>("/api/v1/dunning/schedules");
            Assert.Equal(4, schedJson.GetProperty("items").GetArrayLength());

            var editRuleId = rules[1].GetProperty("id").GetInt64();
            var editSchedResp = await client.PutAsJsonAsync($"/api/v1/dunning/schedules/{editRuleId}", new
            {
                stageLabel = "STAGE2 T+4..7 ZNS/Email (Đã chỉnh sửa)",
                minOverdueDays = 4,
                maxOverdueDays = 7,
                channel = "Zalo",
                lateFeePct = 0.75m,
                autoPaymentLink = true,
                escalateAction = "Gửi Zalo ZNS + Email nhắc hạn",
                isEnabled = true
            });
            Assert.Equal(HttpStatusCode.OK, editSchedResp.StatusCode);
            Assert.Equal(0.75m, (await editSchedResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("item").GetProperty("lateFeePct").GetDecimal());

            var previewGet = await client.GetFromJsonAsync<JsonElement>("/api/v1/dunning/run-preview");
            Assert.True(previewGet.GetProperty("dryRun").GetBoolean());

            var targetCand = candidates.First(c => c.GetProperty("matchedStageNo").GetInt32() >= 2);
            var targetPayId = targetCand.GetProperty("paymentIntentId").GetInt64();
            var targetInvRef = targetCand.GetProperty("invoiceRef").GetString()!;

            var pauseResp = await client.PostAsJsonAsync($"/api/v1/invoices/{targetPayId}/dunning/pause", new { paused = true, reason = "Đang đối soát sao kê ngân hàng" });
            Assert.Equal(HttpStatusCode.OK, pauseResp.StatusCode);
            Assert.True((await pauseResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isPaused").GetBoolean());

            var candAfterPause = (await client.GetFromJsonAsync<JsonElement>("/api/v1/dunning/candidates")).GetProperty("items").EnumerateArray().ToList();
            var pausedCand = candAfterPause.First(c => c.GetProperty("invoiceRef").GetString() == targetInvRef);
            Assert.True(pausedCand.GetProperty("isPaused").GetBoolean());
            Assert.False(pausedCand.GetProperty("actionable").GetBoolean());

            var historyJson = await client.GetFromJsonAsync<JsonElement>($"/api/v1/dunning/invoices/{Uri.EscapeDataString(targetInvRef)}/history");
            Assert.True(historyJson.GetProperty("isPaused").GetBoolean());
            Assert.True(historyJson.GetProperty("audits").GetArrayLength() >= 1);

            var resumeResp = await client.PostAsJsonAsync($"/api/v1/invoices/{targetPayId}/dunning/pause", new { paused = false });
            Assert.Equal(HttpStatusCode.OK, resumeResp.StatusCode);
            Assert.False((await resumeResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isPaused").GetBoolean());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }
}
