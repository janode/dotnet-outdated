using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DotNetOutdated.Core.Models;
using DotNetOutdated.Core.Services;
using NSubstitute;
using NuGet.Frameworks;
using NuGet.Versioning;
using Xunit;

namespace DotNetOutdated.Tests;

public class InteractiveUpgradeTests
{
    private const string AppPath = "/src/App/App.csproj";
    private const string LibPath = "/src/Lib/Lib.csproj";
    private const string NothingChosen = "No upgrades were chosen, so nothing was changed.";

    private readonly IOutdatedDependencyService _outdated = Substitute.For<IOutdatedDependencyService>();
    private readonly IReporter _reporter = Substitute.For<IReporter>();
    private readonly IReferenceUpgrader _upgrader = Substitute.For<IReferenceUpgrader>();
    private readonly INuGetPackageInfoService _nuget = Substitute.For<INuGetPackageInfoService>();

    public InteractiveUpgradeTests()
    {
        _upgrader.Upgrade(Arg.Any<ReferenceUpgrade>()).Returns(call => call.Arg<ReferenceUpgrade>().Projects
            .Select(project => new ProjectUpgradeResult { ProjectPath = project.Path, Outcome = UpgradeOutcome.Upgraded })
            .ToList());
    }

    [Fact]
    public async Task OnlyTheChosenPackages_AreUpgraded_ToTheVersionsChosen()
    {
        var terminal = new FakeTerminal().Press(ConsoleKey.RightArrow, ConsoleKey.DownArrow, ConsoleKey.DownArrow, ConsoleKey.RightArrow, ConsoleKey.RightArrow, ConsoleKey.Enter);

        bool success = await Upgrade(terminal, Project("App", AppPath, "net10.0", Outdated("A"), Outdated("B"), Outdated("C")));

        Assert.True(success);
        _upgrader.Received(2).Upgrade(Arg.Any<ReferenceUpgrade>());
        _upgrader.Received(1).Upgrade(Arg.Is<ReferenceUpgrade>(upgrade => upgrade.Name == "A" && upgrade.Version == new NuGetVersion("1.1.0")));
        _upgrader.Received(1).Upgrade(Arg.Is<ReferenceUpgrade>(upgrade => upgrade.Name == "C" && upgrade.Version == new NuGetVersion("2.0.0")));
        Assert.DoesNotContain(NothingChosen, terminal.Transcript);
    }

    [Theory]
    [InlineData(ConsoleKey.Enter)]
    [InlineData(ConsoleKey.Escape)]
    public async Task WhenNothingIsChosen_NothingIsUpgradedAndTheUserIsTold(ConsoleKey key)
    {
        // Escape cancels after a version was chosen; Enter confirms without one.
        var terminal = new FakeTerminal().Press(key == ConsoleKey.Escape ? [ConsoleKey.L, key] : [key]);

        bool success = await Upgrade(terminal, Project("App", AppPath, "net10.0", Outdated("A")));

        Assert.True(success);
        _upgrader.DidNotReceiveWithAnyArgs().Upgrade(default!);
        Assert.Single(terminal.Transcript, NothingChosen);
    }

    [Fact]
    public async Task WithNothingToUpgrade_TheUserIsNotAsked()
    {
        // As with --include-up-to-date. Reading a key would throw, as none is pressed.
        var upToDate = Outdated("A") with { LatestVersion = new NuGetVersion("1.0.0") };

        Assert.True(await Upgrade(new FakeTerminal(), Project("App", AppPath, "net10.0", upToDate)));
    }

    [Fact]
    public async Task TargetFrameworkSupport_IsCheckedForTheChosenVersion()
    {
        // 2.0.0 dropped net8.0, but 1.1.0 supports it.
        _nuget.DeclaresTargetFrameworkUnsupportedAsync(
            Arg.Is<TargetFrameworkSupportQuery>(query => query.Version == new NuGetVersion("2.0.0")), Arg.Any<CancellationToken>()).Returns(true);
        var project = Project("App", AppPath, "net8.0", Outdated("A"));

        await Upgrade(new FakeTerminal().Press(ConsoleKey.M, ConsoleKey.Enter), project);
        _upgrader.Received(1).Upgrade(Arg.Is<ReferenceUpgrade>(upgrade => upgrade.Version == new NuGetVersion("1.1.0")));

        _upgrader.ClearReceivedCalls();
        var terminal = new FakeTerminal(width: 200).Press(ConsoleKey.L, ConsoleKey.Enter);
        await Upgrade(terminal, project);
        _upgrader.DidNotReceiveWithAnyArgs().Upgrade(default!);
        Assert.Contains("A 2.0.0 doesn't support net8.0, so App [net8.0] keeps 1.0.0. Move to a supported target framework to upgrade it.", terminal.Transcript);
    }

    [Fact]
    public async Task AProjectLeftAsItIs_ThatSharesItsVersionWithAnUpgradedOne_IsReportedAsChangedToo()
    {
        // App and Lib get different latest versions, so they are two rows, but share a central version, say.
        _upgrader.FindHeldBackSharingVersion(Arg.Any<ReferenceUpgrade>()).Returns(call => call.Arg<ReferenceUpgrade>().HeldBack);
        _upgrader.Upgrade(Arg.Any<ReferenceUpgrade>()).Returns(call =>
        [
            new ProjectUpgradeResult { ProjectPath = AppPath, Outcome = UpgradeOutcome.Upgraded },
            new ProjectUpgradeResult { ProjectPath = LibPath, Outcome = UpgradeOutcome.Upgraded, HeldBackUpgraded = call.Arg<ReferenceUpgrade>().HeldBack },
        ]);
        var terminal = new FakeTerminal(width: 200).Press(ConsoleKey.RightArrow, ConsoleKey.Enter);

        bool success = await Upgrade(
            terminal,
            Project("App", AppPath, "net8.0", Outdated("A"), Outdated("B")),
            Project("Lib", LibPath, "net10.0", Outdated("A") with { LatestVersion = new NuGetVersion("3.0.0") }));

        Assert.True(success);
        _upgrader.Received(1).Upgrade(Arg.Is<ReferenceUpgrade>(upgrade =>
            upgrade.Projects.Single() == new UpgradeProject(AppPath, "net8.0") &&
            upgrade.HeldBack.Single() == new UpgradeProject(LibPath, "net10.0")));
        Assert.Contains("Project Lib upgraded successfully", terminal.Transcript);
        Assert.Contains("Lib [net10.0] shares its version of A with a project that was upgraded, so it was changed to 1.1.0 too.", terminal.Transcript);
    }

    [Fact]
    public async Task ChoosingEveryLatestVersion_MakesTheSameUpgradesAsAuto()
    {
        // App and Lib share a version, and the last upgrade decides which one it is.
        _upgrader.FindHeldBackSharingVersion(Arg.Any<ReferenceUpgrade>()).Returns(call => call.Arg<ReferenceUpgrade>().HeldBack);
        OutdatedProject[] projects =
        [
            Project("App", AppPath, "net10.0", Outdated("B"), Outdated("A") with { LatestVersion = new NuGetVersion("3.0.0") }),
            Project("Lib", LibPath, "net8.0", Outdated("A")),
        ];

        await CreateProgram(UpgradeType.Auto).UpgradePackagesAsync(projects, new FakeTerminal());
        var auto = Upgrades();
        _upgrader.ClearReceivedCalls();
        var terminal = new FakeTerminal(width: 200).Press(ConsoleKey.L, ConsoleKey.Enter);
        await Upgrade(terminal, projects);

        Assert.Equal(["B 2.0.0", "A 3.0.0", "A 2.0.0"], auto.Select(upgrade => $"{upgrade.Name} {upgrade.Version}"));
        Assert.Equivalent(auto, Upgrades(), strict: true);
        Assert.Equal(
            [
                "Lib [net8.0] shares its version of A with a project that was upgraded, so it was changed to 3.0.0 too.",
                "App [net10.0] shares its version of A with a project that was upgraded, so it was changed to 2.0.0 too.",
            ],
            terminal.Transcript.Where(line => line.Contains("shares its version", StringComparison.Ordinal)));

        List<ReferenceUpgrade> Upgrades() => _upgrader.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IReferenceUpgrader.Upgrade))
            .Select(call => (ReferenceUpgrade)call.GetArguments()[0])
            .ToList();
    }

    [Fact]
    public async Task AProjectLeftAsItIs_ThatHasAVersionOfItsOwn_IsNotMentioned()
    {
        var terminal = new FakeTerminal(width: 200).Press(ConsoleKey.RightArrow, ConsoleKey.Enter);

        await Upgrade(
            terminal,
            Project("App", AppPath, "net8.0", Outdated("A")),
            Project("Lib", LibPath, "net10.0", Outdated("A") with { LatestVersion = new NuGetVersion("3.0.0") }));

        Assert.Contains("Project App upgraded successfully", terminal.Transcript);
        Assert.DoesNotContain(terminal.Transcript, line => line.Contains("Lib", StringComparison.Ordinal) && !line.Contains(" of ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithoutATerminal_ItFailsBeforeTheAnalysis()
    {
        foreach (IConsole console in new IConsole[] { new RecordingConsole(), new FakeTerminal { IsTerminal = false } })
        {
            _reporter.ClearReceivedCalls();

            Assert.Equal(1, await CreateProgram().OnExecute(console));

            _reporter.Received(1).Error(Arg.Is<string>(message => message.Contains("-u:interactive needs a terminal")));
            await _outdated.DidNotReceiveWithAnyArgs().FindOutdatedAsync(default!, default, default, TestContext.Current.CancellationToken);
        }
    }

    [Theory]
    [InlineData(UpgradeType.Interactive, true)]
    [InlineData(UpgradeType.Prompt, false)]
    [InlineData(UpgradeType.Auto, false)]
    public async Task TheMinorVersions_AreOnlyLookedUpWhenTheyCanBeChosen(UpgradeType upgradeType, bool expected)
    {
        _outdated.FindOutdatedAsync(default!, default, default, TestContext.Current.CancellationToken).ReturnsForAnyArgs(new OutdatedReport { Projects = [] });

        Assert.Equal(0, await CreateProgram(upgradeType).OnExecute(new FakeTerminal()));

        await _outdated.Received(1).FindOutdatedAsync(
            AppPath, Arg.Is<OutdatedOptions>(options => options.IncludeLatestVersionInMajor == expected), Arg.Any<IProgress<OutdatedReportStage>>(), Arg.Any<CancellationToken>());
    }

    private Task<bool> Upgrade(FakeTerminal terminal, params OutdatedProject[] projects) => CreateProgram().UpgradePackagesAsync(projects, terminal);

    private Program CreateProgram(UpgradeType upgradeType = UpgradeType.Interactive) =>
        new(Substitute.For<System.IO.Abstractions.IFileSystem>(), _reporter, _outdated, _upgrader, _nuget, new DotNetRunnerOptions())
        {
            Path = AppPath,
            Upgrade = (true, upgradeType),
        };

    private static OutdatedProject Project(string name, string path, string framework, params OutdatedDependency[] dependencies) => new()
    {
        Name = name,
        FilePath = path,
        TargetFrameworks = [new OutdatedTargetFramework { Name = NuGetFramework.Parse(framework), Dependencies = dependencies }],
    };

    // From 1.0.0 to 1.1.0 or 2.0.0.
    private static OutdatedDependency Outdated(string name) => new()
    {
        Dependency = new Dependency { Name = name, VersionRange = VersionRange.Parse("1.0.0"), ResolvedVersion = new NuGetVersion("1.0.0") },
        LatestVersion = new NuGetVersion("2.0.0"),
        LatestVersionInMajor = new NuGetVersion("1.1.0"),
    };
}
