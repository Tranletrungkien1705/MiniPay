using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MiniPay.Data;
using Xunit;

namespace MiniPay.Tests;

/// <summary>Lệnh chi, hoàn tiền, ghi sổ cái: chỉ Kế toán, Quản lý, Admin có danh tính thật; gọi lặp không chi hai lần.</summary>
public class MoneyRoleTests
{
    private sealed class ClaimAuth(IOptionsMonitor<AuthenticationSchemeOptions> o, ILoggerFactory l, UrlEncoder e)
        : AuthenticationHandler<AuthenticationSchemeOptions>(o, l, e)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Claims", out var raw)) return Task.FromResult(AuthenticateResult.NoResult());
            var id = new ClaimsIdentity(raw.ToString().Split(';').Select(p => p.Split('=', 2)).Select(p => new Claim(p[0], p[1])), "T", "name", "role");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(id), "T")));
        }
    }

    private static async Task Run(Func<WebApplicationFactory<Program>, Func<string, HttpClient>, Task> body)
    {
        var file = Path.Combine(Path.GetTempPath(), $"mp_money_{Guid.NewGuid():N}.db");
        try
        {
            await using var f = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            {
                b.UseSetting("ConnectionStrings:DefaultConnection", $"Data Source={file}");
                b.ConfigureServices(s => s.AddAuthentication(x => { x.DefaultAuthenticateScheme = "T"; x.DefaultChallengeScheme = "T"; x.DefaultForbidScheme = "T"; })
                    .AddScheme<AuthenticationSchemeOptions, ClaimAuth>("T", _ => { }));
            });
            await body(f, claims =>
            {
                var c = f.CreateClient();
                if (claims.Length > 0) c.DefaultRequestHeaders.Add("X-Claims", claims);
                return c;
            });
        }
        finally { try { File.Delete(file); } catch (IOException) { } }
    }

    private const string Accountant = "sub=kt1;email=kt1@x.vn;role=Accountant";
    private const string Split = "/api/v1/split-payouts/calculate-and-disburse";
    private static object Order(string src, long amount = 10_000_000) =>
        new { ruleCode = "SPL-DROPSHIP-85", grossAmount = amount, sourceRefType = "PaymentIntent", sourceRefCode = src, executeNow = true };

    [Fact]
    public Task Split_payout_needs_a_money_role_and_a_real_person() => Run(async (_, As) =>
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await As("").PostAsJsonAsync(Split, Order("A"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As("sub=v;email=v@x.vn;role=Viewer").PostAsJsonAsync(Split, Order("A"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As("sub=u;email=u@x.vn;role=User").PostAsJsonAsync(Split, Order("A"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As("role=Accountant").PostAsJsonAsync(Split, Order("A"))).StatusCode);
        var ok = await As(Accountant).PostAsJsonAsync(Split, Order("A"));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("kt1@x.vn", (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("item").GetProperty("createdBy").GetString());
    });

    [Fact]
    public Task Repeated_split_payout_pays_once() => Run(async (f, As) =>
    {
        var kt = As(Accountant);
        Assert.Equal(HttpStatusCode.BadRequest, (await kt.PostAsJsonAsync(Split, Order(" "))).StatusCode);
        // Hai lần bấm cùng lúc rồi thêm một lần gọi lại: chỉ một cặp lệnh chi, một cặp bút toán.
        var both = await Task.WhenAll(kt.PostAsJsonAsync(Split, Order("B")), kt.PostAsJsonAsync(Split, Order("B")));
        Assert.Contains(both, r => r.StatusCode == HttpStatusCode.OK);
        Assert.All(both, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, r.StatusCode.ToString()));
        var again = await kt.PostAsJsonAsync(Split, Order("B"));
        Assert.True((await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("duplicate").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await kt.PostAsJsonAsync(Split, Order("B", 20_000_000))).StatusCode);

        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var batch = Assert.Single(db.SplitDisbursements.Where(x => x.SourceRefCode == "B").ToList());
        Assert.Equal(2, db.PayoutOrders.Count(p => p.Remark.EndsWith(batch.SplitBatchCode)));
        Assert.Equal(2, db.LedgerEntries.Count(l => l.RefId == batch.SplitBatchCode));
    });

    [Theory]
    [InlineData("/api/v1/payments/1/authorize")]
    [InlineData("/api/v1/payments/1/capture")]
    [InlineData("/api/v1/payments/1/cancel")]
    [InlineData("/api/v1/payments/1/settle-to-bank")]
    [InlineData("/api/v1/refunds")]
    [InlineData("/api/v1/refunds/1/approve")]
    [InlineData("/api/v1/refunds/1/execute")]
    [InlineData("/api/v1/refunds/1/reject")]
    [InlineData("/api/v1/chargebacks")]
    [InlineData("/api/v1/chargebacks/1/resolve")]
    [InlineData("/api/v1/reconcile/batches/1/details/1/resolve")]
    [InlineData("/api/v1/reconcile/batches/1/approve")]
    [InlineData("/api/v1/settlements/generate")]
    [InlineData("/api/v1/settlements/1/approve")]
    [InlineData("/api/v1/settlements/1/payout")]
    [InlineData("/api/v1/escrow/reserves/1/release")]
    [InlineData("/api/v1/escrow/reserves/release-matured")]
    [InlineData("/api/v1/dunning/logs/1/settle")]
    [InlineData("/api/v1/masters/bank-accounts")]
    [InlineData("/api/import/payments")]
    [InlineData("/api/reconcile/batches")]
    [InlineData("/api/reconcile/batches/1/re-run")]
    [InlineData("/api/spa/payments/1/confirm")]
    [InlineData("/api/spa/reconcile/batches/1/resolve/1")]
    public Task Ordinary_user_cannot_move_money(string path) => Run(async (_, As) =>
        Assert.Equal(HttpStatusCode.Forbidden, (await As("sub=u;email=u@x.vn;role=User").PostAsJsonAsync(path, new { })).StatusCode));
}
