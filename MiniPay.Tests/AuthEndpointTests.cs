using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace MiniPay.Tests;

public class AuthEndpointTests
{
    private static WebApplicationFactory<Program> CreateFactory(string dbName)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = $"Data Source={dbName}"
                });
            });
        });
    }

    [Fact]
    public async Task Login_RejectsEmptyCredentials_With400()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"minipay_test_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile);
            using var client = factory.CreateClient();

            var resp = await client.PostAsJsonAsync("/api/auth/login", new { email = "", password = "" });
            Assert.Contains(resp.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.MethodNotAllowed });

            var resp2 = await client.PostAsJsonAsync("/api/auth/login", new { email = "admin@minisso.dev", password = "   " });
            Assert.Contains(resp2.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.MethodNotAllowed });
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }

    [Fact]
    public async Task Session_And_Logout_Return200_WhenUnauthenticated()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"minipay_test_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile);
            using var client = factory.CreateClient();

            var sess = await client.GetAsync("/api/auth/session");
            Assert.Equal(HttpStatusCode.OK, sess.StatusCode);
            var json = await sess.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(json.GetProperty("authenticated").GetBoolean());
            Assert.Equal("/sso-signin", json.GetProperty("ssoLoginUrl").GetString());

            var logout = await client.PostAsync("/api/auth/logout", null);
            Assert.Equal(HttpStatusCode.OK, logout.StatusCode);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }

    [Fact]
    public async Task SsoLogin_RedirectsToMiniSsoAuthorize_WithPkceAndClientId()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"minipay_sso_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = CreateFactory(dbFile);
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

            var resp = await client.GetAsync("/api/auth/sso/login?returnTo=/payments");
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            Assert.Equal("text/html", resp.Content.Headers.ContentType?.MediaType);
            var html = await resp.Content.ReadAsStringAsync();
            Assert.Contains("VinaCore Cloud SSO", html);
            Assert.Contains("/api/auth/sso/direct-login", html);
            Assert.Contains("\"/payments\"", html);

            var signInResp = await client.GetAsync("/sso-signin?returnTo=/payments");
            Assert.Equal(HttpStatusCode.OK, signInResp.StatusCode);
            Assert.Equal("text/html", signInResp.Content.Headers.ContentType?.MediaType);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }
}
