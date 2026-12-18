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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MiniPay.Data;
using Xunit;

namespace MiniPay.Tests;

public sealed class RecurringBillingTests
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
    public async Task RecurringBillingEndpoints_RequireAuthorization()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"minipay_rec_auth_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile, withAuth: false);
            using var client = factory.CreateClient();

            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/recurring-schedules")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/subscriptions")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/recurring-schedules/forecast")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/subscriptions", new { customerName = "X", amountVnd = 100000 })).StatusCode);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }

    [Fact]
    public async Task RecurringBilling_Lifecycle_Crud_PauseResume_RunNow_RunDue_Forecast_AndExports()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"minipay_rec_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile);
            using var client = factory.CreateClient();

            // 1. Verify seeded plans, schedules, invoices, forecast
            var plansJson = await client.GetFromJsonAsync<JsonElement>("/api/v1/subscriptions/plans");
            Assert.True(plansJson.GetProperty("items").GetArrayLength() >= 4);

            var listJson = await client.GetFromJsonAsync<JsonElement>("/api/v1/recurring-schedules?page=1&pageSize=15");
            Assert.True(listJson.GetProperty("items").GetArrayLength() >= 6);
            Assert.True(listJson.GetProperty("summary").GetProperty("mrrVnd").GetInt64() > 0);
            Assert.True(listJson.GetProperty("summary").GetProperty("arrVnd").GetInt64() > 0);

            // 2. Create new subscription schedule via /api/v1/subscriptions
            var createResp = await client.PostAsJsonAsync("/api/v1/subscriptions", new
            {
                planCode = "PLAN-PRO-M",
                planName = "Gói Thuê bao Tích hợp Mới",
                customerName = "Công ty CP Công nghệ Minh Châu",
                customerEmail = "ap@minhchau.vn",
                customerTaxCode = "0109988776",
                amountVnd = 3_500_000,
                intervalUnit = "Monthly",
                intervalCount = 1,
                dayOfMonth = 15,
                autoRenew = true,
                autoIssuePaymentLink = true
            });
            Assert.Equal(HttpStatusCode.OK, createResp.StatusCode);
            var created = (await createResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("item");
            var createdId = created.GetProperty("id").GetInt64();
            Assert.Equal("Active", created.GetProperty("status").GetString());

            // 3. Update schedule via PUT /api/v1/recurring-schedules/{id}
            var updateResp = await client.PutAsJsonAsync($"/api/v1/recurring-schedules/{createdId}", new
            {
                customerName = "Công ty CP Công nghệ Minh Châu (VIP)",
                amountVnd = 4_000_000,
                intervalUnit = "Quarterly",
                intervalCount = 1,
                dayOfMonth = 20,
                autoRenew = true,
                autoIssuePaymentLink = true
            });
            Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
            var updatedItem = (await updateResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("item");
            Assert.Equal(4_000_000, updatedItem.GetProperty("amountVnd").GetInt64());
            Assert.Equal("Quarterly", updatedItem.GetProperty("intervalUnit").GetString());

            // 4. Pause -> RunNow rejected -> Resume -> RunNow succeeds
            var pauseResp = await client.PostAsJsonAsync($"/api/v1/subscriptions/{createdId}/pause", new { reason = "Chờ ký phụ lục hợp đồng" });
            Assert.Equal(HttpStatusCode.OK, pauseResp.StatusCode);
            Assert.Equal("Paused", (await pauseResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("item").GetProperty("status").GetString());

            var blockedRunResp = await client.PostAsJsonAsync($"/api/v1/subscriptions/{createdId}/run-now", new { });
            Assert.Equal(HttpStatusCode.BadRequest, blockedRunResp.StatusCode);

            var resumeResp = await client.PostAsJsonAsync($"/api/v1/subscriptions/{createdId}/resume", new { });
            Assert.Equal(HttpStatusCode.OK, resumeResp.StatusCode);
            Assert.Equal("Active", (await resumeResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("item").GetProperty("status").GetString());

            var runNowResp = await client.PostAsJsonAsync($"/api/v1/recurring-schedules/{createdId}/run-now", new { });
            Assert.Equal(HttpStatusCode.OK, runNowResp.StatusCode);
            var runNowJson = await runNowResp.Content.ReadFromJsonAsync<JsonElement>();
            var invCode = runNowJson.GetProperty("invoice").GetProperty("invoiceCode").GetString();
            var payTxnRef = runNowJson.GetProperty("invoice").GetProperty("paymentTxnRef").GetString();
            Assert.False(string.IsNullOrWhiteSpace(invCode));
            Assert.False(string.IsNullOrWhiteSpace(payTxnRef));
            Assert.Equal(4_400_000, runNowJson.GetProperty("invoice").GetProperty("totalAmountVnd").GetInt64());

            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                Assert.True(await db.Payments.AnyAsync(p => p.TxnRef == payTxnRef));
                Assert.True(await db.RecurringInvoices.AnyAsync(i => i.InvoiceCode == invCode));
            }

            // 5. Run due schedules processes seeded due schedules
            var runDueResp = await client.PostAsJsonAsync("/api/v1/recurring-schedules/run-due", new { });
            Assert.Equal(HttpStatusCode.OK, runDueResp.StatusCode);
            var runDueJson = await runDueResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(runDueJson.GetProperty("generatedCount").GetInt32() >= 2);

            // 6. Forecast returns 6 monthly buckets
            var forecastJson = await client.GetFromJsonAsync<JsonElement>("/api/v1/subscriptions/forecast?months=6");
            Assert.Equal(6, forecastJson.GetProperty("timeline").GetArrayLength());
            Assert.True(forecastJson.GetProperty("totalHorizonRevenueVnd").GetInt64() > 0);

            // 7. Invoices & history endpoints work
            var invList = await client.GetFromJsonAsync<JsonElement>("/api/v1/recurring-schedules/invoices?page=1&pageSize=15");
            Assert.True(invList.GetProperty("totalCount").GetInt32() >= 7);

            var histList = await client.GetFromJsonAsync<JsonElement>("/api/v1/recurring-schedules/history?page=1&pageSize=15");
            Assert.True(histList.GetProperty("totalCount").GetInt32() >= 4);

            // 8. Export Excel & PDF magic bytes
            var xlsxBytes = await client.GetByteArrayAsync("/api/v1/recurring-schedules/export.xlsx");
            Assert.True(xlsxBytes.Length > 100);
            Assert.Equal((byte)'P', xlsxBytes[0]);
            Assert.Equal((byte)'K', xlsxBytes[1]);

            var pdfBytes = await client.GetByteArrayAsync("/api/v1/recurring-schedules/export.pdf");
            Assert.True(pdfBytes.Length > 100);
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, 5));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }
}
