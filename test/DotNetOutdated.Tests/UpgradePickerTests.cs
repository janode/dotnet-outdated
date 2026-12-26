using System;
using System.Collections.Generic;
using System.Linq;
using NuGet.Frameworks;
using NuGet.Versioning;
using Xunit;

namespace DotNetOutdated.Tests;

public class UpgradePickerTests
{
    private static readonly ConsolidatedPackage Both = Package("Both", "1.0.0", minor: "1.2.0", latest: "3.0.0");
    private static readonly ConsolidatedPackage MajorOnly = Package("MajorOnly", "1.0.0", minor: "1.0.0", latest: "2.0.0");
    private static readonly ConsolidatedPackage MinorOnly = Package("MinorOnly", "1.0.0", minor: "1.1.0", latest: "1.1.0");

    public static TheoryData<string, ConsoleKey[], string> Choices() => new()
    {
        // what is tested, the keys pressed before Enter, the version chosen for each package
        { "nothing is chosen at first", [], "1.0.0 1.0.0 1.0.0" },
        { "right moves to the next version", [ConsoleKey.RightArrow], "1.2.0 1.0.0 1.0.0" },
        { "and the next", [ConsoleKey.RightArrow, ConsoleKey.RightArrow], "3.0.0 1.0.0 1.0.0" },
        { "but no further", [ConsoleKey.RightArrow, ConsoleKey.RightArrow, ConsoleKey.RightArrow, ConsoleKey.LeftArrow], "1.2.0 1.0.0 1.0.0" },
        { "left stops at the current version", [ConsoleKey.LeftArrow, ConsoleKey.RightArrow], "1.2.0 1.0.0 1.0.0" },
        { "a missing minor version is skipped", [ConsoleKey.DownArrow, ConsoleKey.RightArrow], "1.0.0 2.0.0 1.0.0" },
        { "in both directions", [ConsoleKey.DownArrow, ConsoleKey.RightArrow, ConsoleKey.LeftArrow], "1.0.0 1.0.0 1.0.0" },
        { "down stops at the last package", [ConsoleKey.DownArrow, ConsoleKey.DownArrow, ConsoleKey.DownArrow, ConsoleKey.RightArrow], "1.0.0 1.0.0 1.1.0" },
        { "a missing latest version isn't chosen", [ConsoleKey.DownArrow, ConsoleKey.DownArrow, ConsoleKey.RightArrow, ConsoleKey.RightArrow], "1.0.0 1.0.0 1.1.0" },
        { "up stops at the first package", [ConsoleKey.DownArrow, ConsoleKey.UpArrow, ConsoleKey.UpArrow, ConsoleKey.RightArrow], "1.2.0 1.0.0 1.0.0" },
        { "L chooses the latest version, or else the minor one", [ConsoleKey.L], "3.0.0 2.0.0 1.1.0" },
        { "M chooses the minor version, or else the current one", [ConsoleKey.L, ConsoleKey.M], "1.2.0 1.0.0 1.1.0" },
        { "C chooses the current version", [ConsoleKey.L, ConsoleKey.C], "1.0.0 1.0.0 1.0.0" },
        { "other keys do nothing", [ConsoleKey.RightArrow, ConsoleKey.X, ConsoleKey.Spacebar], "1.2.0 1.0.0 1.0.0" },
    };

    [Theory]
    [MemberData(nameof(Choices))]
    public void Keys_ChooseTheVersionOfEachPackage(string because, ConsoleKey[] keys, string expected)
    {
        var chosen = Choose([Both, MajorOnly, MinorOnly], [.. keys, ConsoleKey.Enter]);

        Assert.True(expected == string.Join(' ', chosen.Select(package => package.LatestVersion)), because);
        Assert.Equal(["Both", "MajorOnly", "MinorOnly"], chosen.Select(package => package.Name));
    }

    [Fact]
    public void Packages_AreShownByName_ButReturnedInTheOrderGiven()
    {
        // Packages that share a version are upgraded one after the other, so the order decides which version stays.
        var terminal = new FakeTerminal().Press(ConsoleKey.RightArrow, ConsoleKey.Enter);

        var chosen = UpgradePicker.Choose(terminal, [MinorOnly, Both]);

        Assert.StartsWith("> Both ", terminal.Transcript[3], StringComparison.Ordinal);
        Assert.Equal(["MinorOnly 1.0.0", "Both 1.2.0"], chosen.Select(package => $"{package.Name} {package.LatestVersion}"));
    }

    [Fact]
    public void EscapeAndControlC_ChooseNothing()
    {
        var controlC = new ConsoleKeyInfo('\x03', ConsoleKey.C, shift: false, alt: false, control: true);

        foreach (var key in new[] { controlC, new ConsoleKeyInfo('\x1b', ConsoleKey.Escape, false, false, false) })
        {
            var terminal = new FakeTerminal().Press(ConsoleKey.L).Press(key);

            Assert.Empty(UpgradePicker.Choose(terminal, [Both]));
            Assert.False(terminal.IsReadingKeys);
        }
    }

    [Fact]
    public void AChosenPackage_HasTheSeverityOfItsNewVersion()
    {
        var chosen = Assert.Single(Choose([Both], [ConsoleKey.RightArrow, ConsoleKey.Enter]));

        Assert.Equal(Core.Models.DependencyUpgradeSeverity.Minor, chosen.UpgradeSeverity);
        Assert.Same(Both.Projects, chosen.Projects);
        Assert.Equal(new NuGetVersion("3.0.0"), Both.LatestVersion);
    }

    [Fact]
    public void WithoutAMinorLookup_TheLatestVersionIsStillOffered()
    {
        var chosen = Choose([Package("Package", "1.0.0", minor: null, latest: "1.1.0")], [ConsoleKey.RightArrow, ConsoleKey.Enter]);

        Assert.Equal(new NuGetVersion("1.1.0"), Assert.Single(chosen).LatestVersion);
    }

    [Fact]
    public void TheTable_IsRedrawnInPlace()
    {
        var terminal = new FakeTerminal().Press(ConsoleKey.RightArrow, ConsoleKey.DownArrow, ConsoleKey.RightArrow, ConsoleKey.Enter);
        terminal.WriteLine("before");

        UpgradePicker.Choose(terminal, [MinorOnly, Both, MajorOnly]);
        terminal.WriteLine("after");

        Assert.Equal(
            [
                "before",
                "Choose a version for each package. Nothing is upgraded until you press Enter.",
                "",
                "  Package    Current    Minor      Latest",
                "  Both       ( ) 1.0.0  (*) 1.2.0  ( ) 3.0.0",
                "> MajorOnly  ( ) 1.0.0             (*) 2.0.0",
                "  MinorOnly  (*) 1.0.0  ( ) 1.1.0",
                "",
                "2 of 3, used by MyProject [net8.0], Other [net10.0]",
                "",
                "Up/Down: package  Left/Right: version  C/M/L: all  Enter: upgrade  Esc: cancel",
                "after",
            ],
            terminal.Transcript);
    }

    [Fact]
    public void AtTheBottomOfTheScreen_TheTableIsStillRedrawnInPlace()
    {
        var terminal = new FakeTerminal(height: 14).Press(ConsoleKey.DownArrow, ConsoleKey.RightArrow, ConsoleKey.Enter);
        for (int line = 0; line < 20; line++)
        {
            terminal.WriteLine($"line {line}");
        }

        UpgradePicker.Choose(terminal, [Both, MajorOnly]);

        Assert.Single(terminal.Transcript, line => line.StartsWith("Choose a version", StringComparison.Ordinal));
        Assert.Equal(Enumerable.Range(0, 20).Select(line => $"line {line}"), terminal.Transcript.Take(20));
        Assert.Equal("> MajorOnly  ( ) 1.0.0             (*) 2.0.0", terminal.Transcript[24]);
    }

    [Theory]
    [InlineData(0, "Package00", "Package04")]
    [InlineData(4, "Package00", "Package04")]
    [InlineData(5, "Package01", "Package05")]
    [InlineData(19, "Package15", "Package19")]
    public void MorePackagesThanFit_ScrollWithTheFocus(int down, string first, string last)
    {
        var packages = Enumerable.Range(0, 20).Select(index => Package($"Package{index:00}", "1.0.0", "1.1.0", "2.0.0")).ToList();
        var terminal = new FakeTerminal(height: 13)
            .Press([.. Enumerable.Repeat(ConsoleKey.DownArrow, down)])
            .Press(ConsoleKey.Enter);

        UpgradePicker.Choose(terminal, packages);

        var rows = terminal.Screen.Where(line => line.Contains("Package0", StringComparison.Ordinal) || line.Contains("Package1", StringComparison.Ordinal)).ToList();
        Assert.Equal(5, rows.Count);
        Assert.Contains(first, rows[0], StringComparison.Ordinal);
        Assert.Contains(last, rows[^1], StringComparison.Ordinal);
        Assert.StartsWith($"> Package{down:00}", Assert.Single(rows, row => row.StartsWith('>')), StringComparison.Ordinal);
        Assert.Contains(terminal.Screen, line => line.StartsWith($"{down + 1} of 20, ", StringComparison.Ordinal));
        Assert.Single(terminal.Transcript, line => line.StartsWith("Choose a version", StringComparison.Ordinal));
    }

    [Fact]
    public void ScrollingBackUp_KeepsTheFocusOnScreen()
    {
        var packages = Enumerable.Range(0, 20).Select(index => Package($"Package{index:00}", "1.0.0", "1.1.0", "2.0.0")).ToList();
        var terminal = new FakeTerminal(height: 13)
            .Press([.. Enumerable.Repeat(ConsoleKey.DownArrow, 10), .. Enumerable.Repeat(ConsoleKey.UpArrow, 7), ConsoleKey.Enter]);

        UpgradePicker.Choose(terminal, packages);

        Assert.StartsWith("> Package03", terminal.Screen[3], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(48)]
    [InlineData(20)]
    public void ANarrowWindow_NeverWrapsALine(int width)
    {
        var package = Package("Contoso.A.Package.With.A.Rather.Long.Name", "1.0.0", "1.1.0", "2.0.0");
        var terminal = new FakeTerminal(width).Press(ConsoleKey.RightArrow, ConsoleKey.Enter);

        UpgradePicker.Choose(terminal, [package]);

        Assert.Equal(8, terminal.Transcript.Length);
        Assert.All(terminal.Transcript, line => Assert.True(line.Length < width));
    }

    [Fact]
    public void ALongName_IsCutOffBeforeTheVersions()
    {
        var package = Package("Contoso.A.Package.With.A.Rather.Long.Name", "1.0.0", "1.1.0", "2.0.0");
        var terminal = new FakeTerminal(width: 60).Press(ConsoleKey.Enter);

        UpgradePicker.Choose(terminal, [package]);

        Assert.Contains("> Contoso.A.Package.W...  (*) 1.0.0  ( ) 1.1.0  ( ) 2.0.0", terminal.Transcript);
    }

    [Fact]
    public void AfterTheWindowIsResized_TheTableIsDrawnAgainBelow()
    {
        var terminal = new FakeTerminal(height: 30);
        terminal
            .Press(new ConsoleKeyInfo('\0', ConsoleKey.RightArrow, false, false, false), before: () => terminal.Resize(70, 12))
            .Press(ConsoleKey.RightArrow, ConsoleKey.Enter);

        UpgradePicker.Choose(terminal, [Both]);

        Assert.Equal(2, terminal.Transcript.Count(line => line.StartsWith("Choose a version", StringComparison.Ordinal)));
        Assert.Equal("> Both  ( ) 1.0.0  ( ) 1.2.0  (*) 3.0.0", terminal.Transcript[^5]);
    }

    [Fact]
    public void AVeryLowWindow_StillShowsTheFocusedPackage()
    {
        var terminal = new FakeTerminal(height: 4).Press(ConsoleKey.DownArrow, ConsoleKey.RightArrow, ConsoleKey.Enter);

        var chosen = UpgradePicker.Choose(terminal, [Both, MajorOnly]);

        Assert.Equal(["1.0.0", "2.0.0"], chosen.Select(package => package.LatestVersion.ToString()));
    }

    private static IReadOnlyList<ConsolidatedPackage> Choose(IReadOnlyList<ConsolidatedPackage> packages, ConsoleKey[] keys) =>
        UpgradePicker.Choose(new FakeTerminal().Press(keys), packages);

    private static ConsolidatedPackage Package(string name, string current, string minor, string latest) => new()
    {
        Name = name,
        ResolvedVersion = new NuGetVersion(current),
        LatestVersion = new NuGetVersion(latest),
        LatestVersionInMajor = minor == null ? null : new NuGetVersion(minor),
        Projects =
        [
            new PackageProjectReference { Project = "MyProject", Framework = NuGetFramework.Parse("net8.0") },
            new PackageProjectReference { Project = "Other", Framework = NuGetFramework.Parse("net10.0") },
        ],
    };
}
