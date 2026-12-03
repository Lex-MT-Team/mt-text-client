using System.Text.Json;
using FluentAssertions;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Static;

/// <summary>
/// The MCP child process must not see the developer's saved profiles during a
/// Static|Unit run: it resolves every client path through
/// <c>HomePaths</c>, and the fixture points that at an empty temporary
/// directory unless <c>MTC_TESTING_ENV=1</c>. This test exercises the child's
/// own profile list, so it covers the Windows path where HOME/USERPROFILE are
/// not the source of the resolved user profile.
/// </summary>
[Collection(McpCollection.Name)]
[Trait("Category", TraitCategories.Static)]
public sealed class HomeIsolationTests
{
    private readonly McpFixture _mcp;
    public HomeIsolationTests(McpFixture mcp) => _mcp = mcp;

    [SkippableFact]
    public async Task The_mcp_child_sees_no_saved_profiles()
    {
        Skip.If(EnvFlags.TestingEnv,
            "the testing environment deliberately uses the host's real profiles");

        var resp = await _mcp.CallTool("mt_profiles_list", new { });

        resp.InnerSuccess.Should().BeTrue();
        resp.ParsedBody!.Value.TryGetProperty("data", out JsonElement data).Should().BeTrue();
        data.GetProperty("Count").GetInt32().Should().Be(0,
            "the fixture's child must read its profiles from the isolated home");
    }
}
