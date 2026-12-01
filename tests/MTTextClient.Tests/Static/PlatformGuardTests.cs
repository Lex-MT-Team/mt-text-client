using System;
using System.Collections.Generic;
using System.IO;
using FluentAssertions;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Static;

/// <summary>
/// File.SetUnixFileMode is a Unix-only API. On Windows it throws
/// PlatformNotSupportedException at runtime (and CA1416 flags it at build
/// time). Every call site must sit behind an explicit Windows guard so the
/// client can start and connect on a Windows runner.
/// </summary>
[Trait("Category", TraitCategories.Static)]
public sealed class PlatformGuardTests
{
    [Fact]
    public void Every_SetUnixFileMode_call_has_a_Windows_guard()
    {
        string root = RepoPaths.Root;
        var unguarded = new List<string>();

        foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}tests{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains("SetUnixFileMode", StringComparison.Ordinal)
                    || lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }

                int from = Math.Max(0, i - 15);
                bool guarded = false;
                for (int j = from; j <= i; j++)
                {
                    string line = lines[j];
                    if (line.Contains("IsOSPlatform(OSPlatform.Windows)", StringComparison.Ordinal)
                        || line.Contains("OperatingSystem.IsWindows()", StringComparison.Ordinal)
                        || line.Contains("[UnsupportedOSPlatform(\"windows\")]", StringComparison.Ordinal))
                    {
                        guarded = true;
                        break;
                    }
                }

                if (!guarded)
                {
                    unguarded.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        unguarded.Should().BeEmpty(
            because: "a Unix-only chmod call on Windows becomes a startup crash, not a permission tweak");
    }
}
