using System;

namespace MTTextClient.Core;

/// <summary>
/// One resolved home directory for every client path (profiles, clipboard,
/// folders, reports, snapshots).
///
/// <para><c>MTC_HOME</c> overrides the OS user profile. The test fixture sets it
/// to an empty temporary directory so a Static run cannot read the developer's
/// <c>profiles.json</c>. An environment override is used because .NET resolves
/// <see cref="Environment.SpecialFolder.UserProfile"/> through the platform API
/// (on Windows, <c>SHGetKnownFolderPath</c>), which ignores <c>HOME</c> and
/// <c>USERPROFILE</c> changes made for a child process.</para>
/// </summary>
public static class HomePaths
{
    public const string OverrideVariable = "MTC_HOME";

    private static readonly string Overridden =
        Environment.GetEnvironmentVariable(OverrideVariable) ?? string.Empty;

    /// <summary>The override when set, otherwise the OS user profile.</summary>
    public static string UserProfile =>
        Overridden.Length > 0
            ? Overridden
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
}
