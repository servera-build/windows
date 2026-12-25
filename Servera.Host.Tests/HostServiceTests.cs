using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;
using Servera.Core.Host;

namespace Servera.Host.Tests;

/// <summary>The helper with a WSL and a PC of the test's own: what it asks of them, and above all what it never does.</summary>
public sealed class HostServiceTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("servera-host ").FullName;
    private readonly HostPlace place;
    private readonly FakeWsl wsl;
    private readonly FakePc pc;
    private readonly FakeImage image;
    private HostService service;

    public HostServiceTests()
    {
        place = new("Servera", Path.Combine(folder, ".servera")) { Menu = Path.Combine(folder, "menu") };
        var file = Path.Combine(folder, "small.wsl");
        using (var gzip = new GZipStream(File.Create(file), CompressionLevel.Fastest))
        using (var tar = new TarWriter(gzip)) tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "etc/"));
        (wsl, image) = (new(place), new(file));
        pc = new(wsl);
        service = Helper();
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);

    /// <summary>A new run of the helper, over what the last one left on the disk.</summary>
    private HostService Helper() => new(place, wsl, pc, image, "0.1.0");

    private static HostRequest Setup => new() { Call = HostCall.Install, Install = new() { NodeName = "My PC-".Replace(' ', '-'), Size = new(4, 8, 100) } };

    private async Task<string?> Ask(HostCall call, bool? on = null) => (await service.Answer(new() { Call = call, On = on })).Error;

    /// <summary>A step goes on after it was asked for.</summary>
    private async Task<HostStatus> Done()
    {
        for (var i = 0; i < 1000; i++)
        {
            if (service.Status.Phase is HostPhase.None or HostPhase.Running or HostPhase.Stopped or HostPhase.Failed) return service.Status;
            await Task.Delay(5);
        }
        throw new TimeoutException(service.Status.ToString());
    }

    private async Task<HostStatus> Install()
    {
        Assert.Null((await service.Answer(Setup)).Error);
        return await Done();
    }

    // Making it

    [Fact]
    public async Task AnInstallationIsMadeAndServes()
    {
        var status = await Install();
        Assert.Equal((HostPhase.Running, "Serving", true, HostStep.Ready), (status.Phase, status.Detail, status.Installed, status.Step));
        Assert.Equal((8080, 80, "0.1.0", ""), (status.PanelPort, status.AppsPort, status.Version, status.Log));
        Assert.Equal(1, wsl.Installed);
        Assert.True(pc.Awake);
        Assert.True(File.Exists(place.Mark));
        // Nothing is left of what it was made from, and nothing may be published before there is a wall.
        Assert.Empty(Directory.EnumerateFiles(place.Folder, "linux-*"));
        Assert.False(File.Exists(place.Making));
        Assert.NotNull(status.HomeProblem);
        Assert.Contains(wsl.Asked, a => a.StartsWith("--install --from-file ", StringComparison.Ordinal) && a.EndsWith($" --name Servera --location {place.Linux} --vhd-size 100GB --no-launch", StringComparison.Ordinal));
        Assert.Equal("Servera is already on this PC", (await service.Answer(Setup)).Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheFolderWslLeavesInTheStartMenuGoesWhenItIsEmpty(bool holds)
    {
        Directory.CreateDirectory(place.Menu!);
        if (holds) File.WriteAllText(Path.Combine(place.Menu!, "a person's own.lnk"), "");
        await Install();
        Assert.Null(await Ask(HostCall.RemoveInstallation));
        Assert.Equal(HostPhase.None, (await Done()).Phase);
        Assert.Equal(holds, Directory.Exists(place.Menu));
    }

    /// <summary>The mark says from the start that there is something to lose, also when the state is gone.</summary>
    [Fact]
    public async Task TheMarkIsThereBeforeLinuxFirstRuns()
    {
        wsl.Before = what => { if (what.StartsWith("inside", StringComparison.Ordinal)) Assert.True(File.Exists(place.Mark) && !File.Exists(place.Making), what); };
        Assert.Equal(HostPhase.Running, (await Install()).Phase);
    }

    [Theory]
    [InlineData("", "wsl --install --no-distribution")]
    [InlineData("WSL-Version: 2.5.4.0\n", "2.5.4")]
    public async Task WhatIsMissingIsSaidBeforeAnythingIsChanged(string version, string said)
    {
        wsl.Version = version;
        var status = await Install();
        Assert.Equal(HostPhase.Failed, status.Phase);
        Assert.Contains(said, status.Detail, StringComparison.Ordinal);
        Assert.Equal(["--version"], wsl.Asked);
    }

    [Fact]
    public async Task PortsAndDiskAreLookedAtFirst()
    {
        (pc.Taken[80], pc.Taken[8080], pc.Taken[443]) = ("another Linux in WSL", "another Linux in WSL", "Docker Desktop");
        Assert.Equal("Servera needs ports 80 and 8080, which another Linux in WSL uses, and port 443, which Docker Desktop uses.", (await Install()).Detail);
        pc.Taken.Clear();
        pc.Free = 12L << 30;
        Assert.Equal("This PC has 12 GB of free disk space, and Servera needs 20.", (await Install()).Detail);
        Assert.Equal((0, 0), (image.Asked, wsl.Count("--install")));
        // The next try may ask for something else.
        Assert.Null((await service.Answer(Setup with { Install = Setup.Install! with { Size = new(2, 4, 40) } })).Error);
        Assert.Equal(40, (await Done()).Size!.DiskGB);
        // Nothing was made, so there is nothing to look after or to keep the PC awake for.
        await service.KeepUp();
        Assert.False(pc.Awake);
    }

    /// <summary>The guide for doing it by hand calls the distribution Servera as well.</summary>
    [Fact]
    public async Task AnotherLinuxOfThatNameIsLeftAlone()
    {
        (wsl.Folder, wsl.Up, wsl.HasEnv, wsl.HasServera) = (Path.Combine(folder, "somewhere else"), true, true, true);
        Assert.Contains("It was left alone", (await Install()).Detail, StringComparison.Ordinal);
        // Forgetting the try does not touch it either.
        Assert.Null(await Ask(HostCall.RemoveInstallation));
        Assert.Equal(HostPhase.None, (await Done()).Phase);
        Assert.All(wsl.Asked, a => Assert.True(a.StartsWith("--version", StringComparison.Ordinal) || a.StartsWith("--list", StringComparison.Ordinal), a));
        Assert.NotNull(wsl.Folder);
    }

    [Fact]
    public async Task AnInstallThatFailedSaysWhyAndGoesOnFromThere()
    {
        wsl.Installs = false;
        Assert.Equal((HostPhase.Failed, "Servera could not be installed: Pulling Servera"), ((await Install()).Phase, service.Status.Detail));
        // It waits for the person.
        pc.Now += TimeSpan.FromHours(1);
        await service.KeepUp();
        Assert.Equal(1, wsl.Installed);
        // What the first try started has the ports by now.
        (wsl.Installs, wsl.HasEnv, pc.Taken[8080]) = (true, true, "another Linux in WSL");
        Assert.Equal(HostPhase.Running, (await Install()).Phase);
        Assert.Equal((2, 1, 0), (wsl.Installed, wsl.Count("--install"), wsl.Count("--unregister")));
    }

    [Fact]
    public async Task AServeraThatWindowsDoesNotReachIsSaid()
    {
        pc.NoForwarding = true;
        Assert.Contains("localhostForwarding", (await Install()).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHelperThatWasEndedGoesOnByItself()
    {
        wsl.Installs = false;
        await Install();
        // As it is on the disk while the installer runs.
        var kept = JsonSerializer.Deserialize(File.ReadAllBytes(place.State), HostJson.Default.HostKept)!;
        File.WriteAllBytes(place.State, JsonSerializer.SerializeToUtf8Bytes(kept with { Status = kept.Status! with { Phase = HostPhase.Installing } }, HostJson.Default.HostKept));
        wsl.Installs = true;
        service = Helper();
        Assert.Equal(HostPhase.Installing, service.Status.Phase);
        await service.KeepUp();
        Assert.Equal((HostPhase.Running, true), (service.Status.Phase, service.Status.Installed));
        Assert.Equal(1, wsl.Count("--install"));
    }

    [Fact]
    public async Task OneThatWasCutOffWhileItWasMadeIsMadeAgain()
    {
        Directory.CreateDirectory(place.Linux);
        File.WriteAllText(place.Making, "");
        wsl.Folder = place.Linux;
        Assert.Equal(HostPhase.Running, (await Install()).Phase);
        Assert.Equal((1, 1), (wsl.Count("--unregister"), wsl.Count("--install")));
    }

    /// <summary>State and mark are gone, and the Linux is there: only one that says it is empty may go.</summary>
    [Theory]
    [InlineData(true, null, false, "This PC has a Servera of its own")]
    [InlineData(true, "http://10.127.0.2:51880", false, "so it was kept")]
    [InlineData(false, null, true, "so it was kept")]
    [InlineData(false, null, false, null)]
    public async Task AnEarlierLinuxIsAskedFirst(bool env, string? dials, bool hangs, string? refusal)
    {
        (wsl.Folder, wsl.HasEnv, wsl.Dials, wsl.LinuxHangs) = (place.Linux, env, dials, hangs);
        Directory.CreateDirectory(place.Linux);
        var status = await Install();
        Assert.Equal(refusal == null ? 1 : 0, wsl.Count("--unregister"));
        if (refusal == null) Assert.Equal(HostPhase.Running, status.Phase); else Assert.Contains(refusal, status.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALostStateIsReadFromTheMark()
    {
        await Install();
        File.WriteAllText(place.State, "{ half of");
        service = Helper();
        Assert.Equal((HostPhase.Stopped, HostMode.Installation, true), (service.Status.Phase, service.Status.Mode, service.Status.Installed));
        await service.KeepUp();
        Assert.Equal(HostPhase.Running, service.Status.Phase);
        // Also when the mark cannot be read.
        File.Delete(place.State);
        File.WriteAllText(place.Mark, "");
        service = Helper();
        await service.KeepUp();
        Assert.Equal((HostPhase.Running, 1), (service.Status.Phase, wsl.Installed));
    }

    [Fact]
    public async Task ALinuxThatCouldNotBeMadeLeavesNothing()
    {
        wsl.FailsToMake = true;
        Assert.Equal("Linux could not be made", (await Install()).Detail);
        Assert.False(File.Exists(place.Mark));
        Assert.Null(await Ask(HostCall.RemoveInstallation));
        Assert.Equal(new HostStatus { Version = "0.1.0", ReachesHome = false }, await Done());
    }

    // Keeping it up

    [Fact]
    public async Task OneThatWentDownIsStartedAgain()
    {
        await Install();
        wsl.Up = false; // somebody's wsl --shutdown, or the PC was restarted
        await service.KeepUp();
        Assert.Equal((HostPhase.Running, true, 2), (service.Status.Phase, wsl.Up, wsl.Holds));
        service = Helper();
        await service.KeepUp();
        Assert.Equal((HostPhase.Running, 3), (service.Status.Phase, wsl.Holds));
        await service.KeepUp();
        Assert.Equal(3, wsl.Holds);
    }

    [Fact]
    public async Task OneThatWasStoppedStaysOff()
    {
        await Install();
        Assert.Null(await Ask(HostCall.SetRunning, on: false));
        Assert.Equal(HostPhase.Stopped, (await Done()).Phase);
        Assert.Equal((1, 0, false, false), (wsl.Count("inside power off"), wsl.Count("--terminate"), wsl.Up, pc.Awake));
        service = Helper();
        await service.KeepUp();
        Assert.False(wsl.Up);
        wsl.Up = true; // a person looked into it
        await service.KeepUp();
        Assert.False(wsl.Up);
        Assert.Null(await Ask(HostCall.SetRunning, on: true));
        Assert.Equal((HostPhase.Running, 1), ((await Done()).Phase, wsl.Installed));
    }

    [Fact]
    public async Task ATakenPortIsSaidAndTriedAgainLater()
    {
        await Install();
        (wsl.Up, pc.Taken[8080]) = (false, "java");
        await service.KeepUp();
        Assert.Equal((HostPhase.Failed, "Servera needs port 8080, which java uses."), (service.Status.Phase, service.Status.Detail));
        pc.Taken.Clear();
        await service.KeepUp(); // not before a minute has gone by
        Assert.False(wsl.Up);
        pc.Now += TimeSpan.FromMinutes(2);
        await service.KeepUp();
        Assert.Equal(HostPhase.Running, service.Status.Phase);
    }

    /// <summary>A wsl.exe that hangs is not yet a server that hangs.</summary>
    [Fact]
    public async Task WhileTheDashboardAnswersLinuxIsLeftAlone()
    {
        await Install();
        (wsl.Hangs, pc.Serves) = (true, "{\"version\":\"1\"}");
        for (var i = 0; i < 10; i++) await service.KeepUp();
        Assert.Equal((HostPhase.Running, 0), (service.Status.Phase, wsl.Count("--terminate")));
        Assert.Contains("WSL does not answer", service.Status.Detail, StringComparison.Ordinal);
        (wsl.Hangs, pc.Serves) = (false, null);
        await service.KeepUp();
        Assert.Equal("Serving", service.Status.Detail);
    }

    [Fact]
    public async Task ALinuxThatHangsIsStartedAgainAtTheThirdLook()
    {
        await Install();
        wsl.LinuxHangs = true;
        await service.KeepUp();
        await service.KeepUp();
        Assert.Equal((HostPhase.Running, 0), (service.Status.Phase, wsl.Count("--terminate")));
        await service.KeepUp();
        Assert.Equal((HostPhase.Running, "Serving", 1), (service.Status.Phase, service.Status.Detail, wsl.Count("--terminate")));
    }

    [Fact]
    public async Task WhenAllOfWslHangsWindowsHasToRestart()
    {
        await Install();
        wsl.Hangs = true;
        for (var i = 0; i < 3; i++) await service.KeepUp();
        Assert.Equal(HostPhase.Failed, service.Status.Phase);
        Assert.StartsWith("WSL does not answer any more. Restart Windows", service.Status.Detail, StringComparison.Ordinal);
        wsl.Hangs = wsl.Up = false;
        pc.Now += TimeSpan.FromMinutes(20);
        await service.KeepUp();
        Assert.Equal(HostPhase.Running, service.Status.Phase);
    }

    /// <summary>It may be updating itself.</summary>
    [Fact]
    public async Task ADashboardThatIsAwayIsSaidAndNothingElse()
    {
        await Install();
        wsl.HasServera = false;
        for (var i = 0; i < 10; i++) await service.KeepUp();
        Assert.Equal((HostPhase.Running, "Linux runs, but Servera does not answer", 0), (service.Status.Phase, service.Status.Detail, wsl.Count("--terminate")));
    }

    [Fact]
    public async Task ThePcMaySleepWhenThePersonSaysSo()
    {
        await Install();
        Assert.Null(await Ask(HostCall.SetKeepAwake, on: false));
        Assert.False(pc.Awake);
        await service.KeepUp();
        Assert.False(pc.Awake);
        Assert.False(Helper().Status.KeepAwake);
    }

    // Moving away, and removing

    [Fact]
    public async Task NothingTakesItAwayInTheMiddleOfAMove()
    {
        await Install();
        await Ask(HostCall.SetKeepAwake, on: false);
        wsl.Moving = true; // since the last look
        Assert.Equal(HostAsk.Moving, await Ask(HostCall.SetRunning, on: false));
        Assert.Equal(HostAsk.Moving, await Ask(HostCall.RemoveInstallation));
        Assert.Equal(HostAsk.Moving, await Ask(HostCall.RemoveUnread));
        Assert.Equal((true, 0, 0), (service.Status.Moving, wsl.Count("--unregister"), wsl.Count("inside power off")));
        await service.KeepUp();
        Assert.True(pc.Awake);
        // It hangs, and is not ended either while the move counts.
        wsl.LinuxHangs = true;
        for (var i = 0; i < 5; i++) await service.KeepUp();
        Assert.Equal(0, wsl.Count("--terminate"));
    }

    [Fact]
    public async Task OnceMovedItIsAServerAndIsNotDeletedAsAnInstallation()
    {
        await Install();
        (wsl.Dials, wsl.HasServera) = ("http://10.127.0.2:51880", false);
        Assert.Equal(HostAsk.Elsewhere, await Ask(HostCall.RemoveInstallation));
        Assert.Equal((HostMode.Node, "k7f3q.servera.run", true), (service.Status.Mode, service.Status.Elsewhere, service.Status.PassesOn));
        Assert.False(File.Exists(place.Mark));
        // It goes on as one, without a dashboard here.
        wsl.Up = false;
        service = Helper();
        await service.KeepUp();
        Assert.Equal((HostPhase.Running, "Serving"), (service.Status.Phase, service.Status.Detail));
        Assert.Null(await Ask(HostCall.Remove));
        Assert.Equal((HostPhase.None, null), ((await Done()).Phase, wsl.Folder));
    }

    [Fact]
    public async Task AMoveNobodySawTheEndOfIsAskedWhenItIsRemoved()
    {
        await Install();
        wsl.Moving = true;
        await service.KeepUp();
        (wsl.Up, wsl.Moving, wsl.Dials) = (false, false, "http://10.127.0.2:51880");
        Assert.Null(await Ask(HostCall.RemoveInstallation)); // it is off, so it is only asked by the step
        Assert.Equal((HostPhase.Running, HostAsk.Elsewhere, 0), ((await Done()).Phase, service.Status.Detail, wsl.Count("--unregister")));
    }

    [Fact]
    public async Task RemovingLeavesNothingOfItAndNothingElseGoes()
    {
        await Install();
        var other = Path.Combine(place.Folder, "linux-notes.txt"); // a person's own
        File.WriteAllText(Path.Combine(place.Folder, "linux-0123456789ab.wsl.part"), "");
        File.WriteAllText(other, "");
        Assert.Equal(HostAsk.HoldsInstallation, await Ask(HostCall.Remove));
        Assert.Equal(0, wsl.Count("--unregister"));
        Assert.Null(await Ask(HostCall.RemoveInstallation));
        Assert.Equal((HostPhase.None, false), ((await Done()).Phase, pc.Awake));
        // Shut down before it was deleted.
        Assert.True(wsl.Asked.IndexOf("inside power off") < wsl.Asked.IndexOf("--unregister Servera") && wsl.Asked.Contains("inside power off"));
        Assert.Equal([other, place.State], Directory.EnumerateFileSystemEntries(place.Folder).Order());
        Assert.Equal(new HostStatus { Version = "0.1.0", ReachesHome = false }, Helper().Status);
        Assert.Equal("This PC is not a server", await Ask(HostCall.RemoveInstallation));
    }

    [Fact]
    public async Task RemovingThatWasCutOffIsAskedForAgain()
    {
        await Install();
        var kept = JsonSerializer.Deserialize(File.ReadAllBytes(place.State), HostJson.Default.HostKept)!;
        void Cut() => File.WriteAllBytes(place.State, JsonSerializer.SerializeToUtf8Bytes(kept with { Status = kept.Status! with { Phase = HostPhase.Removing } }, HostJson.Default.HostKept));
        Cut();
        service = Helper();
        await service.KeepUp();
        Assert.Equal((HostPhase.Failed, "Removing was interrupted", 1), (service.Status.Phase, service.Status.Detail, wsl.Holds));
        // Only the last word was missing.
        Cut();
        wsl.Folder = null;
        service = Helper();
        Assert.Equal(HostPhase.None, service.Status.Phase);
        Assert.False(File.Exists(place.Mark));
    }

    /// <summary>Everything the tests do is in this list. <c>--shutdown</c> would stop the person's other distributions.</summary>
    [Fact]
    public async Task ItNeverTouchesTheOtherDistributions()
    {
        await Install();
        wsl.LinuxHangs = true;
        for (var i = 0; i < 3; i++) await service.KeepUp();
        await Ask(HostCall.SetRunning, on: false);
        await Done();
        await Ask(HostCall.RemoveInstallation);
        await Done();
        Assert.All(wsl.Asked, a => Assert.True(a is "--version" or "--list --running --quiet" or "--terminate Servera" or "--unregister Servera" || a.StartsWith("inside ", StringComparison.Ordinal) || a.StartsWith("--install --from-file ", StringComparison.Ordinal), a));
    }

    // What only the app gets

    [Fact]
    public async Task TheKeysAreGivenOnlyWhenAskedForAndAreNowhereElse()
    {
        Assert.NotNull(await Ask(HostCall.SetupToken));
        await Install();
        Assert.Equal("0123456789abcdef0123456789abcdef", (await service.Answer(new() { Call = HostCall.SetupToken })).Token);
        Assert.Contains("SERVERA_SECRET_KEY=secret", (await service.Answer(new() { Call = HostCall.RecoveryFile })).File, StringComparison.Ordinal);
        await service.KeepUp();
        foreach (var file in Directory.EnumerateFiles(place.Folder, "*", SearchOption.AllDirectories))
            Assert.DoesNotMatch("secret|0123456789abcdef", File.ReadAllText(file));
    }

    [Fact]
    public async Task WhatThisVersionCannotDoIsSaid()
    {
        foreach (var call in new HostCall?[] { null, HostCall.SetUp, HostCall.Resize, HostCall.SetReachesHome })
            Assert.Equal("This version of Servera Host cannot do that yet", (await service.Answer(new() { Call = call })).Error);
        Assert.Equal("The request could not be read", await Ask(HostCall.SetRunning));
        Assert.Equal("This PC is not a server", await Ask(HostCall.SetRunning, on: true));
    }
}
