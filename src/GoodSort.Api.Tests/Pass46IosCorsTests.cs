using System.Net;
using GoodSort.Api.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace GoodSort.Api.Tests;

/// <summary>
/// Pins Pass 46 native iOS Capacitor CORS posture:
/// - Production CORS admits `capacitor://localhost` (native iOS WKWebView origin) and `https://thegoodsort.org`.
/// - Production CORS still rejects untrusted origins (`https://evil.example`).
/// </summary>
public class Pass46IosCorsTests : IClassFixture<Pass46IosCorsTests.ProdCorsHost>
{
    private readonly ProdCorsHost _host;
    public Pass46IosCorsTests(ProdCorsHost host) => _host = host;

    public class ProdCorsHost : WebApplicationFactory<Program>
    {
        public readonly string DbName = $"pass46-cors-{Guid.NewGuid():N}";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(Environments.Production);
            builder.UseSetting("ConnectionStrings:goodsortdb", string.Empty);
            builder.UseSetting("JWT_SECRET", "test-only-signing-key-not-a-real-secret-0123456789");

            builder.ConfigureServices(services =>
            {
                foreach (var d in services.Where(s => s.ServiceType.FullName?.Contains("GoodSortDbContext") == true).ToList())
                    services.Remove(d);
                services.AddDbContext<GoodSortDbContext>(o => o.UseInMemoryDatabase(DbName));
                services.RemoveAll<IHostedService>();
            });
        }
    }

    [Theory]
    [InlineData("capacitor://localhost", true)]
    [InlineData("https://thegoodsort.org", true)]
    [InlineData("https://evil.example", false)]
    public async Task Production_CORS_allows_Capacitor_iOS_origin_and_rejects_untrusted_origins(
        string origin, bool expectedAllowed)
    {
        var client = _host.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/version");
        req.Headers.Add("Origin", origin);

        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var hasAcao = res.Headers.TryGetValues("Access-Control-Allow-Origin", out var values);
        if (expectedAllowed)
        {
            Assert.True(hasAcao, $"Expected Access-Control-Allow-Origin for {origin}");
            Assert.Contains(origin, values!);
        }
        else
        {
            Assert.False(hasAcao, $"Did not expect Access-Control-Allow-Origin for untrusted origin {origin}");
        }
    }
}
