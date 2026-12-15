using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DesktopOrganizer.UI.Models;
using DesktopOrganizer.UI.State;
using DesktopOrganizer.UI.State.Dto;

namespace DesktopOrganizer.Tests.Unit.State;

/// <summary>
/// Persistence tests for the schema-v7 revision-1 key <c>pages.items[].systemMonitor</c>
/// (docs/PLANS/system-monitor-plan.md §1.2/§1.4): defaults, round trip including unknown block names and sub-keys,
/// byte-for-byte stability of a revision-0 document, and survival of the key in a revision-0 reader's <c>Extras</c>.
/// </summary>
[Trait(UnitTests, "DesktopOrganizer.UI")]
public class SystemMonitorStatePersistenceTests
{
    private static readonly string[] ExpectedDefaultBlocks =
        ["clock", "disks", "cpu", "net", "topCpu", "topGpu", "topRam", "ip", "ping", "map"];

    /// <summary>Verifies that an absent DTO (no monitor on the page) maps to <see langword="null"/> in both directions.</summary>
    [Fact]
    public void Mapper_Null_StaysNull()
    {
        Assert.Null(SystemMonitorStateMapper.FromDto(null));
        Assert.Null(SystemMonitorStateMapper.ToDto(null));
    }

    /// <summary>Verifies the documented defaults for an empty <c>systemMonitor</c> object.</summary>
    [Fact]
    public void FromDto_EmptyObject_AppliesDefaults()
    {
        var state = SystemMonitorStateMapper.FromDto(new SystemMonitorStateDto());

        Assert.NotNull(state);
        Assert.Equal("1.1.1.1", state.PingHost);
        Assert.False(state.WanIp);
        Assert.Equal(ExpectedDefaultBlocks, state.Blocks.ToArray());
        Assert.Null(state.Extras);
    }

    /// <summary>Verifies that a blank ping host falls back to the default and blank block names are dropped.</summary>
    [Fact]
    public void FromDto_BlankPingHostAndBlankBlocks_AreRepaired()
    {
        var dto = new SystemMonitorStateDto { PingHost = "  ", Blocks = ["clock", null, string.Empty, "cpu"] };

        var state = SystemMonitorStateMapper.FromDto(dto);

        Assert.NotNull(state);
        Assert.Equal("1.1.1.1", state.PingHost);
        Assert.Equal(new[] { "clock", "cpu" }, state.Blocks.ToArray());
    }

    /// <summary>Verifies that an explicitly empty block list is kept (the user disabled everything), not replaced by the default.</summary>
    [Fact]
    public void FromDto_EmptyBlockList_IsKept()
    {
        var state = SystemMonitorStateMapper.FromDto(new SystemMonitorStateDto { Blocks = [] });

        Assert.NotNull(state);
        Assert.Empty(state.Blocks);
    }

    /// <summary>Verifies that the revision-1 golden fixture round-trips with every key, unknown block and unknown sub-key intact.</summary>
    [Fact]
    public void R1Fixture_PagesSection_RoundTripsLosslessly()
    {
        var pagesNode = LoadFixturePages("v7-r1-full.json");

        var written = RoundTripPages(pagesNode);

        Assert.True(JsonNode.DeepEquals(pagesNode, written), written.ToJsonString());
    }

    /// <summary>Verifies the fixture's monitor is mapped onto the page descriptor with the unknown block name preserved.</summary>
    [Fact]
    public void R1Fixture_MapsMonitorOntoPageDescriptor()
    {
        var dto = LoadFixturePages("v7-r1-full.json").Deserialize<PagesStateDto>(StateJson.Options);

        var (pages, _) = PagesStateMapper.FromDto(dto);

        Assert.Null(pages.Single(p => p.Id == "default").SystemMonitor);
        var monitor = pages.Single(p => p.Id == "work").SystemMonitor;
        Assert.NotNull(monitor);
        Assert.Equal(1200, monitor.Geometry.X);
        Assert.Equal(720, monitor.Geometry.Height);
        Assert.Equal("8.8.8.8", monitor.PingHost);
        Assert.True(monitor.WanIp);
        Assert.Contains("futureSparkline", monitor.Blocks);
        Assert.NotNull(monitor.Extras);
        Assert.True(monitor.Extras.ContainsKey("futureOption"));
    }

    /// <summary>Verifies that unknown sub-keys of <c>geometry</c> and unknown enum strings survive a round trip.</summary>
    [Fact]
    public void RoundTrip_UnknownGeometryKeyAndEnumString_ArePreserved()
    {
        var pagesNode = JsonNode.Parse("""
            { "items": [ { "id": "default", "systemMonitor": {
                "geometry": { "x": 1, "y": 2, "width": 3, "height": 4, "windowState": "Weird",
                              "isRolledUp": false, "isVisible": true, "geometryMode": "Hexagonal",
                              "sizingMode": "Manual", "futureGeometryKey": [1, 2] },
                "blocks": [ "mystery" ], "pingHost": "example.org", "wanIp": false } } ],
              "currentPageId": "default" }
            """)!;

        var written = RoundTripPages(pagesNode);

        Assert.True(JsonNode.DeepEquals(pagesNode, written), written.ToJsonString());
    }

    /// <summary>Verifies that a revision-0 document (no <c>systemMonitor</c> key) is written back without the key and unchanged.</summary>
    [Fact]
    public void R0Fixture_PagesSection_HasNoMonitorKeyAndIsUnchanged()
    {
        var pagesNode = LoadFixturePages("v7-r0-full.json");

        var written = RoundTripPages(pagesNode);

        Assert.True(JsonNode.DeepEquals(pagesNode, written), written.ToJsonString());
        Assert.DoesNotContain("systemMonitor", written.ToJsonString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies that the revision-1 fixture differs from revision 0 only by <c>schemaRevision</c> and the one
    /// <c>systemMonitor</c> key (additive-only rule).
    /// </summary>
    [Fact]
    public void R1Fixture_DiffersFromR0_OnlyByRevisionAndMonitorKey()
    {
        var r0 = LoadFixture("v7-r0-full.json");
        var r1 = LoadFixture("v7-r1-full.json");

        r0.Remove("schemaRevision");
        r1.Remove("schemaRevision");
        foreach (var item in r1["pages"]!["items"]!.AsArray())
        {
            item!.AsObject().Remove("systemMonitor");
        }

        Assert.True(JsonNode.DeepEquals(r0, r1));
    }

    /// <summary>
    /// Simulates a revision-0 reader (a page DTO that does not know <c>systemMonitor</c> but has the extension-data bag):
    /// the key must land in <c>Extras</c> and be written back byte-for-byte equal.
    /// </summary>
    [Fact]
    public void R0Reader_KeepsSystemMonitorKeyViaExtras()
    {
        var pagesNode = LoadFixturePages("v7-r1-full.json");
        var json = pagesNode.ToJsonString();

        var legacy = JsonSerializer.Deserialize<LegacyPagesDto>(json, StateJson.Options)!;
        var work = legacy.Items.Single(i => i.Id == "work");

        Assert.NotNull(work.Extras);
        Assert.True(work.Extras.ContainsKey("systemMonitor"));

        var rewritten = JsonNode.Parse(JsonSerializer.Serialize(legacy, StateJson.Options))!;
        Assert.True(JsonNode.DeepEquals(pagesNode, rewritten), rewritten.ToJsonString());
    }

    /// <summary>Verifies that the current schema revision is 3 and writes the monitor key only when a page has one (no appearance key while it follows the theme).</summary>
    [Fact]
    public void ToDto_PageWithoutMonitor_OmitsKey_PageWithMonitor_WritesIt()
    {
        var state = new SystemMonitorState { WanIp = true, PingHost = "9.9.9.9" };
        var pages = new List<PageDescriptor> { new("default", null), new("work", "Work", state) };

        var json = JsonNode.Parse(JsonSerializer.Serialize(PagesStateMapper.ToDto(pages, "default"), StateJson.Options))!;

        var items = json["items"]!.AsArray();
        Assert.False(items[0]!.AsObject().ContainsKey("systemMonitor"));
        var monitor = items[1]!["systemMonitor"]!;
        Assert.Equal("9.9.9.9", monitor["pingHost"]!.GetValue<string>());
        Assert.True(monitor["wanIp"]!.GetValue<bool>());
        Assert.Equal(ExpectedDefaultBlocks, monitor["blocks"]!.AsArray().Select(b => b!.GetValue<string>()).ToArray());
        Assert.False(monitor.AsObject().ContainsKey("appearance"));
        Assert.False(monitor.AsObject().ContainsKey("widgets"));
        Assert.Equal(3, DesktopOrganizer.Services.Storage.StateEnvelope.CurrentSchemaRevision);
    }

    /// <summary>Verifies that the revision-2 golden fixture round-trips with the appearance object, including its unknown sub-key, intact.</summary>
    [Fact]
    public void R2Fixture_PagesSection_RoundTripsLosslessly()
    {
        var pagesNode = LoadFixturePages("v7-r2-full.json");

        var written = RoundTripPages(pagesNode);

        Assert.True(JsonNode.DeepEquals(pagesNode, written), written.ToJsonString());
    }

    /// <summary>Verifies the revision-2 appearance is mapped onto the model, and that the revision-1 fixture follows the theme.</summary>
    [Fact]
    public void R2Fixture_MapsAppearance_R1FollowsTheme()
    {
        var r2 = PagesStateMapper.FromDto(LoadFixturePages("v7-r2-full.json").Deserialize<PagesStateDto>(StateJson.Options)).Pages
            .Single(p => p.Id == "work").SystemMonitor!;
        var r1 = PagesStateMapper.FromDto(LoadFixturePages("v7-r1-full.json").Deserialize<PagesStateDto>(StateJson.Options)).Pages
            .Single(p => p.Id == "work").SystemMonitor!;

        Assert.Equal("#FF8C00", r2.Appearance.AccentColor);
        Assert.Equal("#F0F0F0", r2.Appearance.TextColor);
        Assert.Equal(0.7, r2.Appearance.SurfaceOpacity);
        Assert.True(r2.Appearance.Extras!.ContainsKey("futureGlow"));
        Assert.True(r1.Appearance.IsTheme);
        Assert.Equal(SystemMonitorAppearance.DefaultSurfaceOpacity, r1.Appearance.EffectiveSurfaceOpacity());
    }

    /// <summary>Verifies the revision-2 fixture differs from revision 1 only by the revision number and the appearance key.</summary>
    [Fact]
    public void R2Fixture_DiffersFromR1_OnlyByRevisionAndAppearanceKey()
    {
        var r1 = LoadFixture("v7-r1-full.json");
        var r2 = LoadFixture("v7-r2-full.json");

        r1.Remove("schemaRevision");
        r2.Remove("schemaRevision");
        foreach (var item in r2["pages"]!["items"]!.AsArray())
        {
            (item!["systemMonitor"] as JsonObject)?.Remove("appearance");
        }

        Assert.True(JsonNode.DeepEquals(r1, r2));
    }

    /// <summary>Verifies that the revision-3 golden fixture round-trips: widget geometries (an unknown widget and its unknown key included) and every color.</summary>
    [Fact]
    public void R3Fixture_PagesSection_RoundTripsLosslessly()
    {
        var pagesNode = LoadFixturePages("v7-r3-full.json");

        var written = RoundTripPages(pagesNode);

        Assert.True(JsonNode.DeepEquals(pagesNode, written), written.ToJsonString());
    }

    /// <summary>Verifies the revision-3 widgets and colors are mapped onto the model.</summary>
    [Fact]
    public void R3Fixture_MapsWidgetsAndColors()
    {
        var monitor = PagesStateMapper.FromDto(LoadFixturePages("v7-r3-full.json").Deserialize<PagesStateDto>(StateJson.Options)).Pages
            .Single(p => p.Id == "work").SystemMonitor!;

        Assert.Equal(40, monitor.Widgets["clock"].X);
        Assert.Equal(278, monitor.Widgets["clock"].Width);
        Assert.True(monitor.Widgets.ContainsKey("futureWidget"));
        Assert.Equal("#202020", monitor.Appearance.BackgroundColor);
        Assert.Equal("#FF4040", monitor.Appearance.DotColor);
        Assert.Equal("#FF99A4", monitor.Appearance.LoadHighColor);
    }

    /// <summary>Verifies the revision-3 fixture differs from revision 2 only by the revision number, the widgets key and the new colors.</summary>
    [Fact]
    public void R3Fixture_DiffersFromR2_OnlyByRevisionWidgetsAndColors()
    {
        var r2 = LoadFixture("v7-r2-full.json");
        var r3 = LoadFixture("v7-r3-full.json");

        r2.Remove("schemaRevision");
        r3.Remove("schemaRevision");
        foreach (var item in r3["pages"]!["items"]!.AsArray())
        {
            if (item!["systemMonitor"] is JsonObject monitor)
            {
                monitor.Remove("widgets");
                var appearance = monitor["appearance"]!.AsObject();
                foreach (var key in new[] { "backgroundColor", "uploadColor", "mapColor", "dotColor", "loadLowColor", "loadMediumColor", "loadHighColor" })
                {
                    appearance.Remove(key);
                }
            }
        }

        Assert.True(JsonNode.DeepEquals(r2, r3));
    }

    /// <summary>Verifies the effective card opacity is clamped and that non-finite values fall back to the default.</summary>
    /// <param name="stored">The persisted opacity.</param>
    /// <param name="expected">The opacity the renderer uses.</param>
    [Theory]
    [InlineData(0.05, SystemMonitorAppearance.MinSurfaceOpacity)]
    [InlineData(1.5, 1.0)]
    [InlineData(0.5, 0.5)]
    [InlineData(double.NaN, SystemMonitorAppearance.DefaultSurfaceOpacity)]
    public void Appearance_EffectiveSurfaceOpacity_IsClamped(double stored, double expected)
    {
        Assert.Equal(expected, new SystemMonitorAppearance { SurfaceOpacity = stored }.EffectiveSurfaceOpacity());
    }

    private static JsonNode RoundTripPages(JsonNode pagesNode)
    {
        var dto = pagesNode.Deserialize<PagesStateDto>(StateJson.Options);
        var (pages, currentPageId) = PagesStateMapper.FromDto(dto);
        var back = PagesStateMapper.ToDto(pages, currentPageId);

        // Page-level extras are carried by the ledger in the real service, not by the mapper; copy them across here.
        for (var i = 0; i < back.Items.Count; i++)
        {
            back.Items[i].Extras = dto!.Items.First(p => p.Id == back.Items[i].Id).Extras;
        }

        back.Extras = dto!.Extras;
        return JsonNode.Parse(JsonSerializer.Serialize(back, StateJson.Options))!;
    }

    private static JsonNode LoadFixturePages(string fixtureName) => LoadFixture(fixtureName)["pages"]!.DeepClone();

    private static JsonObject LoadFixture(string fixtureName)
    {
        var path = Path.Combine("Resources", "Storage", "golden", fixtureName);
        return JsonNode.Parse(File.ReadAllText(path))!.AsObject();
    }

    private sealed class LegacyPagesDto
    {
        public List<LegacyPageDto> Items { get; set; } = [];

        public string CurrentPageId { get; set; } = string.Empty;
    }

    private sealed class LegacyPageDto
    {
        public string Id { get; set; } = string.Empty;

        public string? Name { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extras { get; set; }
    }
}
