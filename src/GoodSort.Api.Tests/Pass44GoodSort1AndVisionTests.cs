using System.Net;
using System.Text;
using System.Text.Json;
using GoodSort.Api.Data;
using GoodSort.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace GoodSort.Api.Tests;

/// <summary>
/// Pins Tailor-AUS/GoodSort#1 (QLD Containers for Change 1 Nov 2023 glass wine &amp;
/// pure spirit bottle eligibility) across Tailor Vision, PACT gateway, and Azure OpenAI:
/// 1. Tailor Vision returning Cds.Eligible=false for a 750ml Penfolds Pinot Noir glass
///    bottle is promoted to Eligible=true with non-contradictory copy.
/// 2. LLM JSON parsing promotes 150mL-3L glass wine &amp; pure spirit bottles and rewrites
///    contradictory "not eligible" banners without leaking money words.
/// 3. QLD exclusions stay Eligible=false: <150mL minis, >3L bottles, cask wine / goon
///    bags, cooking vinegars/sauces, drinking glasses, and non-glass pouches.
/// 4. Vision prompt explicitly encodes QLD Nov 2023 wine &amp; spirit rules and exclusions.
/// </summary>
public class Pass44GoodSort1AndVisionTests
{
    private static readonly string ValidSampleBase64 =
        Convert.ToBase64String(Encoding.UTF8.GetBytes("synthetic-jpeg-bytes"));

    private static GoodSortDbContext NewDb() =>
        new(new DbContextOptionsBuilder<GoodSortDbContext>()
            .UseInMemoryDatabase($"pass44-vision-{Guid.NewGuid():N}")
            .Options);

    [Theory]
    [InlineData("Penfolds Max's Pinot Noir 2024 — 750ml glass bottle", "glass", true)]
    [InlineData("Jacob's Creek Shiraz 750ml", "glass", true)]
    [InlineData("Absolut Vodka 700ml", "glass", true)]
    [InlineData("Bundaberg Rum 1L bottle", "glass", true)]
    [InlineData("Moet & Chandon Champagne 1.5L Magnum", "glass", true)]
    [InlineData("Hendrick's Gin 700 ml", "glass_brown", true)]
    [InlineData("2024 L. Pinot Gris 750ml", "glass", true)]
    [InlineData("Brown Brothers Moscato 200ml bottle", "glass", true)]
    [InlineData("Aperol Spritz Liqueur 70cl bottle", "glass", true)]
    [InlineData("Jacob's Creek Rosé 750ml", "glass", true)]
    [InlineData("Rose 750ml", "glass", true)]
    [InlineData("Squealing Pig Rose 750ml glass bottle", "glass", true)]
    [InlineData("Whispering Angel Rose Wine 750ml", "glass", true)]
    [InlineData("Dry Rose 750ml glass bottle", "glass", true)]
    [InlineData("Sparkling Wine 750ml", "glass", true)]
    [InlineData("Fortified Wine 750ml", "glass", true)]
    [InlineData("Rose Water 250ml glass bottle", "glass", false)]
    [InlineData("Organic Rosewater 500ml", "glass", false)]
    [InlineData("Rose Lemonade 330ml glass bottle", "glass", false)]
    [InlineData("Rose Botanical Toner 200ml", "glass", false)]
    [InlineData("Rosehip Syrup 200ml", "glass", false)]
    [InlineData("Fortified Oat Milk 1L", "glass", false)]
    [InlineData("Sparkling Apple Juice 1L", "glass", false)]
    [InlineData("Methylated Spirits 1L glass bottle", "glass", false)]
    [InlineData("Jack Daniel's Whiskey 50ml mini bottle", "glass", false)]
    [InlineData("Vodka 100ml nip bottle", "glass", false)]
    [InlineData("Mini Shiraz bottle", "glass", false)]
    [InlineData("5L Wine Demijohn", "glass", false)]
    [InlineData("4L Cask Wine", "glass", false)]
    [InlineData("Red Wine Vinegar 500ml", "glass", false)]
    [InlineData("Cooking Wine 750ml", "glass", false)]
    [InlineData("Empty wine glass", "glass", false)]
    [InlineData("Champagne flute glassware", "glass", false)]
    [InlineData("Wine cask goon bag 2L", "other", false)]
    [InlineData("Full Cream Milk 2L", "hdpe", false)]
    public void IsQldEligibleWineOrSpiritBottle_enforces_QLD_Nov_2023_rules(
        string name, string material, bool expectedEligible)
    {
        Assert.Equal(expectedEligible, VisionService.IsQldEligibleWineOrSpiritBottle(name, material));
    }

    [Fact]
    public void IsQldEligibleWineOrSpiritBottle_rejects_excluded_container_types()
    {
        Assert.False(VisionService.IsQldEligibleWineOrSpiritBottle("Shiraz 750ml", "glass", containerType: "cask"));
        Assert.False(VisionService.IsQldEligibleWineOrSpiritBottle("Pinot Noir", "glass", containerType: "wine glass"));
        Assert.True(VisionService.IsQldEligibleWineOrSpiritBottle("Pinot Noir 750ml", "glass", containerType: "bottle"));
    }

    [Fact]
    public async Task Tailor_vision_wine_bottle_with_stale_eligible_false_is_promoted_to_eligible_true()
    {
        var tvPayload = JsonSerializer.Serialize(new
        {
            classification = new
            {
                material = "glass",
                containerType = "bottle",
                description = "Penfolds Max's Pinot Noir 2024 — 750ml glass bottle",
                confidence = 0.96,
            },
            cds = new
            {
                eligible = false,
                refundValue = 0,
                currency = "AUD",
            },
            barcode = new
            {
                detected = false,
            },
        });

        var factory = new StubHttpClientFactory(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(tvPayload, Encoding.UTF8, "application/json"),
        });

        await using var db = NewDb();
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TAILOR_VISION_API_KEY"] = "test-tv-key",
            })
            .Build();

        var svc = new VisionService(cfg, NullLogger<VisionService>.Instance, factory, db);
        var result = await svc.IdentifyContainers(ValidSampleBase64);

        Assert.Single(result.Containers);
        Assert.Equal("glass", result.Containers[0].Material);
        Assert.True(result.Containers[0].Eligible);
        Assert.DoesNotContain("not CDS eligible", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Penfolds Max's Pinot Noir", result.Message);
    }

    [Fact]
    public void ParseChatVisionJson_promotes_wine_and_spirit_bottles_and_rewrites_contradictory_banner()
    {
        var raw = JsonSerializer.Serialize(new
        {
            containers = new[]
            {
                new { name = "Penfolds Max's Pinot Noir 750ml glass bottle", material = "glass", count = 2, eligible = false },
            },
            message = "Spotted 2 wine bottles, but wine bottles are not eligible under CDS.",
        });

        var parsed = VisionService.ParseChatVisionJson(raw);
        Assert.NotNull(parsed);
        Assert.Single(parsed!.Containers);
        Assert.True(parsed.Containers[0].Eligible);
        Assert.DoesNotContain("not eligible", parsed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("QLD-eligible", parsed.Message);
    }

    [Fact]
    public void ParseChatVisionJson_rewrites_contradictory_banner_on_mixed_eligible_and_excluded_scans()
    {
        var raw = JsonSerializer.Serialize(new
        {
            containers = new[]
            {
                new { name = "Penfolds Max's Pinot Noir 750ml glass bottle", material = "glass", count = 1, eligible = false },
                new { name = "Pauls Full Cream Milk 2L", material = "hdpe", count = 1, eligible = false },
            },
            message = "Neither the wine bottle nor the milk bottle is eligible under CDS.",
        });

        var parsed = VisionService.ParseChatVisionJson(raw);
        Assert.NotNull(parsed);
        Assert.Equal(2, parsed!.Containers.Count);
        Assert.True(parsed.Containers[0].Eligible);
        Assert.False(parsed.Containers[1].Eligible);
        Assert.DoesNotContain("neither", parsed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1 QLD-eligible container", parsed.Message);
        Assert.Contains("1 excluded item skipped", parsed.Message);
    }

    [Fact]
    public void Vision_prompt_explicitly_encodes_QLD_wine_and_spirit_eligibility_rules()
    {
        var payload = VisionService.BuildPactChatPayload("gpt-4.1-mini", ValidSampleBase64, "low");
        Assert.Contains("1 Nov 2023", payload);
        Assert.Contains("glass wine bottles", payload);
        Assert.Contains("glass pure spirit bottles", payload);
        Assert.Contains("cask wine", payload);
        Assert.Contains("50ml mini spirit bottles", payload);
    }

    private sealed class StubHttpClientFactory(Func<HttpRequestMessage, HttpResponseMessage> handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new DelegateHandler(handler))
        {
            BaseAddress = new Uri("https://api.tailor.au"),
        };

        private sealed class DelegateHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(handler(request));
        }
    }
}
