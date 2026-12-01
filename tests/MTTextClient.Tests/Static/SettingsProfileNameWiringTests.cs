using System.IO;
using FluentAssertions;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Static;

/// <summary>
/// O3 wiring: <c>settings profile-get</c> must resolve the caller's profile
/// name against the canonical name before it reaches
/// <c>CoreConnection.GetProfileSettings</c>. The resolver itself is covered
/// by <c>ProfileNameResolutionTests</c>; this test proves the command calls it
/// and calls it first.
/// </summary>
[Trait("Category", TraitCategories.Static)]
public sealed class SettingsProfileNameWiringTests
{
    [Fact]
    public void Profile_get_resolves_the_name_before_sending_it_to_core()
    {
        string source = File.ReadAllText(Path.Combine(RepoPaths.Root, "Commands", "SettingsCommand.cs"));

        int methodStart = source.IndexOf(
            "private CommandResult GetProfileSettings(string[] subArgs, string? targetProfile)",
            StringComparison.Ordinal);
        methodStart.Should().BeGreaterThan(-1, because: "GetProfileSettings must exist in Commands/SettingsCommand.cs");

        int resolve = source.IndexOf("ResolveProfileName(profileName)", methodStart, StringComparison.Ordinal);
        int send = source.IndexOf("conn.GetProfileSettings(profileName)", methodStart, StringComparison.Ordinal);

        resolve.Should().BeGreaterThan(-1,
            because: "O3: the command must resolve the profile name case-insensitively");
        send.Should().BeGreaterThan(-1, because: "the command must still send a name to Core");
        resolve.Should().BeLessThan(send,
            because: "resolving after the send would leave the ordinal mismatch in place");
    }
}
