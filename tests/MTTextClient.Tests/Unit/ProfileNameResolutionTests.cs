using System.Reflection;
using FluentAssertions;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// O3 — <c>settings profile-get Demo_Profile_001</c> passed the name verbatim
/// to Core, which compares profile names ordinally and answered the
/// "non-current profile" rejection for a name that differs only by case from
/// the connected profile. The store now resolves a case-only variant to the
/// canonical name Core reported before the request is sent.
///
/// Reflection keeps the test compiling against the pre-fix tree, where
/// <c>ResolveProfileName</c> does not exist.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class ProfileNameResolutionTests
{
    private static readonly MethodInfo? ResolveMethod =
        typeof(ProfileSettingsStore).GetMethod("ResolveProfileName", new[] { typeof(string) });

    private static string Resolve(ProfileSettingsStore store, string requested)
    {
        ResolveMethod.Should().NotBeNull(
            because: "O3 requires ProfileSettingsStore.ResolveProfileName to normalise Core's ordinal comparison");
        return (string)ResolveMethod!.Invoke(store, new object[] { requested })!;
    }

    private static ProfileSettingsStore StoreFor(string canonicalName)
    {
        var store = new ProfileSettingsStore();
        store.Update(canonicalName, new Dictionary<string, string> { ["algo.enabled"] = "true" });
        return store;
    }

    [Theory]
    [InlineData("Demo_Profile_001")]
    [InlineData("DEMO_PROFILE_001")]
    [InlineData("demo_profile_001")]
    public void Case_variants_resolve_to_the_name_core_reported(string requested)
    {
        Resolve(StoreFor("demo_profile_001"), requested).Should().Be("demo_profile_001");
    }

    [Fact]
    public void A_different_profile_is_passed_through_unchanged()
    {
        Resolve(StoreFor("demo_profile_001"), "other_profile").Should().Be("other_profile",
            because: "a genuinely different name is Core's call, not the client's");
    }

    [Fact]
    public void An_empty_store_passes_the_name_through()
    {
        Resolve(new ProfileSettingsStore(), "Demo_Profile_001").Should().Be("Demo_Profile_001",
            because: "without a cached canonical name there is nothing to resolve against");
    }

    [Fact]
    public void An_empty_request_stays_empty()
    {
        Resolve(StoreFor("demo_profile_001"), "").Should().Be("",
            because: "empty means 'current profile' and must not be rewritten");
    }

    [Fact]
    public void A_cleared_store_passes_the_name_through()
    {
        ProfileSettingsStore store = StoreFor("demo_profile_001");
        store.Clear();

        Resolve(store, "Demo_Profile_001").Should().Be("Demo_Profile_001",
            because: "disconnect clears the canonical name; the resolver must not use stale data");
    }
}
