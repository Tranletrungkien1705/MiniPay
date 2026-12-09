using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MiniPay.Data;
using Xunit;

namespace MiniPay.Tests;

public class ExportTests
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
                new Claim("sub", "test-user"),
                new Claim("name", "Test User"),
                new Claim("role", "Admin")
            };
            var identity = new ClaimsIdentity(claims, "Test");
            var principal = new ClaimsPrincipal(identity);
            var ticket = new AuthenticationTicket(principal, "Test");
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    private static WebApplicationFactory<Program> CreateFactory(string dbFile, bool withTestAuth)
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
            if (withTestAuth)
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
    public async Task ExportEndpoints_RequireAuthorization_WhenUnauthenticated()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"minipay_exp_unauth_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile, withTestAuth: false);
            using var client = factory.CreateClient();

            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/export/payments.xlsx")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/export/payments.pdf")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/export/payments/1/receipt.pdf")).StatusCode);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }

    [Fact]
    public async Task ExportPaymentsExcel_ReturnsValidWorkbookWithStyledSheets()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"minipay_exp_xlsx_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile, withTestAuth: true);
            using var client = factory.CreateClient();

            var resp = await client.GetAsync("/api/v1/export/payments.xlsx");
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

            var bytes = await resp.Content.ReadAsByteArrayAsync();
            Assert.True(bytes.Length > 4);
            Assert.Equal((byte)'P', bytes[0]);
            Assert.Equal((byte)'K', bytes[1]);
            Assert.Equal(0x03, bytes[2]);
            Assert.Equal(0x04, bytes[3]);

            using var ms = new MemoryStream(bytes);
            using var wb = new XLWorkbook(ms);
            Assert.True(wb.Worksheets.Contains("GiaoDich"));
            Assert.True(wb.Worksheets.Contains("DotDoiSoat"));
            Assert.True(wb.Worksheets.Contains("ChiTietDoiSoat"));

            var ws = wb.Worksheet("GiaoDich");
            Assert.True((ws.LastRowUsed()?.RowNumber() ?? 0) >= 18);
            Assert.Equal(XLColor.FromHtml("#0F766E"), ws.Cell(1, 1).Style.Fill.BackgroundColor);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }

    [Fact]
    public async Task ExportPaymentsPdf_And_ReceiptPdf_ReturnValidPdf_And404WhenMissing()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"minipay_exp_pdf_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile, withTestAuth: true);
            using var client = factory.CreateClient();

            var pdfResp = await client.GetAsync("/api/v1/export/payments.pdf");
            Assert.Equal(HttpStatusCode.OK, pdfResp.StatusCode);
            var pdfBytes = await pdfResp.Content.ReadAsByteArrayAsync();
            Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, Math.Min(8, pdfBytes.Length)));

            long firstId;
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                firstId = await db.Payments.Select(p => p.Id).FirstAsync();
            }

            var recResp = await client.GetAsync($"/api/v1/export/payments/{firstId}/receipt.pdf");
            Assert.Equal(HttpStatusCode.OK, recResp.StatusCode);
            var recBytes = await recResp.Content.ReadAsByteArrayAsync();
            Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(recBytes, 0, Math.Min(8, recBytes.Length)));

            var missingResp = await client.GetAsync("/api/v1/export/payments/999999/receipt.pdf");
            Assert.Equal(HttpStatusCode.NotFound, missingResp.StatusCode);

            var customPayload = new
            {
                title = "Tổng quan Cổng Thanh toán & Escrow TT40",
                fileName = "minipay-tong-quan-escrow-tt40",
                columns = new[] { "Mã GD", "Kênh", "Số tiền (VND)", "Trạng thái" },
                rows = new[] { new[] { "TXN-001", "VietQR", "2500000", "Đã thanh toán" } }
            };
            var tblXlsx = await client.PostAsJsonAsync("/api/v1/export/table.xlsx", customPayload);
            Assert.Equal(HttpStatusCode.OK, tblXlsx.StatusCode);
            var tblXlsxBytes = await tblXlsx.Content.ReadAsByteArrayAsync();
            Assert.True(tblXlsxBytes.Length > 4 && tblXlsxBytes[0] == (byte)'P' && tblXlsxBytes[1] == (byte)'K');

            var tblPdf = await client.PostAsJsonAsync("/api/v1/export/table.pdf", customPayload);
            Assert.Equal(HttpStatusCode.OK, tblPdf.StatusCode);
            var tblPdfBytes = await tblPdf.Content.ReadAsByteArrayAsync();
            Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(tblPdfBytes, 0, Math.Min(8, tblPdfBytes.Length)));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }
}
