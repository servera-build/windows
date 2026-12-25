using System.Diagnostics;
using Servera.Core.Host;

namespace Servera.Core.Tests;

/// <summary>An installation that moved away leaves a server behind, and nothing may be lost over that (HomeMovedTests.swift on the Mac, ADR 0115).</summary>
public class HostRoleTests
{
    private static readonly Guid Node = new("0b8e7c52-3c1b-4b0e-9d0a-5b7f7a3f9f10");
    private static readonly LinuxLook Home = new(new LinuxRole.Home());
    private static readonly LinuxLook Empty = new(new LinuxRole.Empty());
    private static readonly LinuxLook Worker = new(new LinuxRole.Worker("http://10.127.0.2:51880", Node, "https://k7f3q.servera.run"));
    private static readonly HostAsk Stop = new HostAsk.Stop(), Resize = new HostAsk.Resize(), RemoveUnread = new HostAsk.RemoveUnread(),
        RemoveInstallation = new HostAsk.Remove(HostMode.Installation), RemoveServer = new HostAsk.Remove(HostMode.Node);

    /// <summary>This PC with an installation of its own, as the helper keeps it.</summary>
    private static HostStatus Own(HostPhase phase = HostPhase.Running) => new()
    {
        Mode = HostMode.Installation,
        Phase = phase,
        Installed = true,
        Step = HostStep.Ready,
        NodeName = "pc",
        Size = new(4, 8, 100),
        PanelPort = 8080,
        AppsPort = 80,
        KeepAwake = false,
        ReachesHome = true,
    };

    private static HostStatus Moved(HostPhase phase = HostPhase.Running) => Own(phase).Settled(Worker, marked: true)!;

    // What the Linux answers when the helper asks what it is.

    [Fact]
    public void AServerSaysWhoseItIs() => Assert.Equal(Worker, LinuxLook.Read(
        $"there\r\nSERVERA_SERVER_URL=http://10.127.0.2:51880\r\nSERVERA_NODE_ID={Node.ToString().ToUpperInvariant()}\r\nSERVERA_INSTALLATION_URL=\"https://k7f3q.servera.run\"\r\nwhole\r\n"));

    [Fact]
    public void AnInstallationNamesNoOtherServer()
    {
        Assert.Equal(Home, LinuxLook.Read("there\n\nwhole"));
        Assert.Equal(Home, LinuxLook.Read("there\nSERVERA_SERVER_URL=\nwhole"));
        Assert.Equal(Home, LinuxLook.Read("there\nSERVERA_SERVER_URL=https://a.example\nSERVERA_SERVER_URL=\nwhole"));
        Assert.Equal(Home with { Moving = true }, LinuxLook.Read("there\n\nmoving\nwhole"));
        Assert.Equal(Empty, LinuxLook.Read("whole"));
    }

    [Fact]
    public void AServerThatJoinedByHandHasNoMoreThanItsAddress()
    {
        var look = new LinuxLook(new LinuxRole.Worker("https://a.example"));
        Assert.Equal(look, LinuxLook.Read("there\nSERVERA_SERVER_URL=https://a.example\nwhole"));
        Assert.Equal(look, LinuxLook.Read("there\nSERVERA_SERVER_URL=https://a.example\nSERVERA_NODE_ID=nonsense\nwhole"));
    }

    /// <summary>Cut off, it would be taken for an installation or for nothing at all. The last is wsl.exe's own words, which are UTF-16.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("there")]
    [InlineData("there\nSERVERA_SERVER_URL=http://10.127.0.2:51880")]
    [InlineData("T\0h\0e\0r\0e\0 \0i\0s\0 \0n\0o\0 \0d\0i\0s\0t\0r\0i\0b\0u\0t\0i\0o\0n\0\r\0\n\0")]
    public void AnAnswerThatIsNotWholeIsNone(string answer) => Assert.Null(LinuxLook.Read(answer));

    // Whatever cut the change off.

    [Fact]
    public void TheInstallationBecomesAServerAndKeepsWhatIsThePcs()
    {
        Assert.Equal(new HostStatus
        {
            Mode = HostMode.Node,
            Phase = HostPhase.Running,
            Joined = true,
            NodeId = Node,
            InstallationUrl = "https://k7f3q.servera.run",
            NodeName = "pc",
            Size = new(4, 8, 100),
            PanelPort = 8080,
            AppsPort = 80,
            KeepAwake = false,
            ReachesHome = true,
        }, Moved());
        Assert.True(Moved().PassesOn);
        Assert.Equal("k7f3q.servera.run", Moved().Elsewhere);
    }

    [Fact]
    public void NothingChangesWhereItIsThatAlready()
    {
        Assert.Null(Moved().Settled(Worker, marked: false));
        Assert.Null(Own().Settled(Home, marked: true));
        Assert.Null(Own().Settled(Empty, marked: true));
        var joined = new HostStatus { Phase = HostPhase.Running, Joined = true, NodeId = Guid.NewGuid(), InstallationUrl = "https://a.example" };
        Assert.Null(joined.Settled(new(new LinuxRole.Worker("https://a.example")), marked: false));
        Assert.False(joined.PassesOn);
    }

    /// <summary>The three states a disk may be found in: before, with the state written, and with the mark gone too.</summary>
    [Fact]
    public void WhereverItIsCutOffTheNextLookEndsIt()
    {
        foreach (var (saved, marked) in new[] { (Own(), true), (Moved(), true), (Moved(), false) })
        {
            var (start, byMark) = HostStatus.TakenUp(saved, marked ? HostMark.Of(Own()) : null);
            Assert.False(byMark);
            var end = start.Settled(Worker, marked) ?? start;
            Assert.Equal(Moved(), end);
            Assert.Null(end.Settled(Worker, marked: false));
        }
    }

    [Fact]
    public void AStateThatIsLostIsReadFromTheMark()
    {
        var (status, byMark) = HostStatus.TakenUp(null, HostMark.Of(Own()));
        Assert.True(byMark);
        Assert.Equal(new HostStatus
        {
            Mode = HostMode.Installation,
            Phase = HostPhase.Stopped,
            Installed = true,
            NodeName = "pc",
            Size = new(4, 8, 100),
            PanelPort = 8080,
            AppsPort = 80,
        }, status);
        Assert.True(status.Settled(Worker, marked: true)?.PassesOn);
        Assert.Equal((new HostStatus(), false), HostStatus.TakenUp(null, null));
        Assert.Equal(HostPhase.Installing, HostStatus.TakenUp(null, new()).Status.Phase);
    }

    [Fact]
    public void ACopyMadeTheHomeAgainIsAnInstallation()
    {
        var back = Moved().Settled(Home, marked: false)!;
        Assert.Equal(Own() with { Step = null }, back);
        Assert.False(back.PassesOn);
    }

    // Stop, Resize and Remove, and the PC's sleep.

    [Fact]
    public void NothingTakesTheLinuxAwayInTheMiddle()
    {
        foreach (var ask in new[] { Stop, Resize, RemoveInstallation, RemoveServer, RemoveUnread })
        {
            Assert.Equal(HostAsk.Moving, ask.Refusal(Home with { Moving = true }, moving: true, joined: false));
            // The look says so itself, whatever the caller made of it.
            Assert.Equal(HostAsk.Moving, ask.Refusal(Home with { Moving = true }, moving: false, joined: false));
        }
        Assert.Null(Stop.Refusal(Home, moving: false, joined: false));
        Assert.Null(Resize.Refusal(Worker, moving: false, joined: true));
    }

    [Fact]
    public void RemoveTakesOnlyWhatItIsAskedFor()
    {
        Assert.Equal(HostAsk.Elsewhere, RemoveInstallation.Refusal(Worker, moving: false, joined: false));
        Assert.Null(RemoveInstallation.Refusal(Home, moving: false, joined: false));
        Assert.Null(RemoveServer.Refusal(Worker, moving: false, joined: true));
        Assert.Equal(HostAsk.HoldsInstallation, RemoveServer.Refusal(Home, moving: false, joined: true));
        // One that is broken, or whose setup was, can go.
        Assert.Null(RemoveInstallation.Refusal(null, moving: false, joined: false));
        Assert.Null(RemoveServer.Refusal(Home, moving: false, joined: false));
    }

    /// <summary>The move was seen, and ended or not since: only a look can say whose the Linux is by now.</summary>
    [Fact]
    public void OneThatWasMovingAndSaysNothingIsKeptUntilThePersonInsists()
    {
        Assert.Equal(HostAsk.Unread, RemoveInstallation.Refusal(null, moving: false, joined: false, unsettled: true));
        Assert.Equal(HostAsk.Moving, RemoveInstallation.Refusal(null, moving: true, joined: false, unsettled: true));
        Assert.Null(RemoveInstallation.Refusal(Home, moving: false, joined: false, unsettled: true));
        // It is not held for ever: it can be stopped, and removed by whoever was told.
        Assert.Null(Stop.Refusal(null, moving: false, joined: false, unsettled: true));
        Assert.Null(RemoveUnread.Refusal(null, moving: false, joined: false, unsettled: true));
        Assert.Equal(HostAsk.Moving, RemoveUnread.Refusal(null, moving: true, joined: false, unsettled: true));
        Assert.Equal(HostAsk.Elsewhere, RemoveUnread.Refusal(Worker, moving: false, joined: true));
    }

    /// <summary>A wsl.exe that hangs says nothing of the Linux: it may run, and hold what is on its way.</summary>
    [Fact]
    public void OnlyALinuxThatIsOffIsNotAsked()
    {
        Assert.True(HostAsk.AsksFirst(there: true, running: true));
        Assert.True(HostAsk.AsksFirst(there: true, running: null));
        Assert.False(HostAsk.AsksFirst(there: true, running: false));
        Assert.False(HostAsk.AsksFirst(there: false, running: null));
    }

    [Fact]
    public void AMoveHoldsThePcAndNotForEver()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.True(HostMove.Holds(now.AddSeconds(-60), HostPhase.Running, now));
        Assert.True(HostMove.Holds(now.AddSeconds(-60), HostPhase.Failed, now));
        Assert.False(HostMove.Holds(now.AddSeconds(-60), HostPhase.Stopped, now));
        Assert.False(HostMove.Holds(now.AddSeconds(-601), HostPhase.Running, now));
        Assert.False(HostMove.Holds(null, HostPhase.Running, now));
    }

    [Fact]
    public void ThePcStaysAwakeThroughAMoveWhateverIsSet()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.False(HostMove.KeepsAwake(Own(), null, now));
        Assert.True(HostMove.KeepsAwake(Own(), now, now));
        Assert.False(HostMove.KeepsAwake(Own(HostPhase.Stopped), now, now));
        Assert.True(HostMove.KeepsAwake(Moved() with { KeepAwake = true }, null, now));
    }
}

/// <summary>The question itself, asked by a shell over files of a test. The shell is the one that comes with Git.</summary>
public sealed class LinuxLookCommandTests : IDisposable
{
    private const string Worker = "SERVERA_NODE_TOKEN=secret\nSERVERA_SERVER_URL=http://10.127.0.2:51880\nSERVERA_NODE_ID=0b8e7c52-3c1b-4b0e-9d0a-5b7f7a3f9f10\nSERVERA_INSTALLATION_URL=https://k7f3q.servera.run";
    private const string Env = "opt/servera/.env", Move = "var/lib/servera/home/mover.json", Retired = "var/lib/docker/volumes/servera_servera-server-data/_data/retired.json";
    private static readonly LinuxLook Home = new(new LinuxRole.Home());
    private static readonly LinuxLook Server = new(new LinuxRole.Worker("http://10.127.0.2:51880", new("0b8e7c52-3c1b-4b0e-9d0a-5b7f7a3f9f10"), "https://k7f3q.servera.run"));
    private readonly string root = Directory.CreateTempSubdirectory("servera-look ").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private string Write(string path, string text)
    {
        var file = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }

    /// <param name="docker">What answers in the place of Docker.</param>
    private LinuxLook? Look(string docker = "echo 1a2b")
    {
        var (answer, problem) = Ask($"docker() {{ cat; {docker}; }}\n" + LinuxLook.Command(root.Replace('\\', '/')));
        Assert.Equal("", problem);
        return LinuxLook.Read(answer);
    }

    private static (string Answer, string Problem) Ask(string question)
    {
        var sh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "sh.exe");
        Assert.SkipUnless(File.Exists(sh), "Git for Windows is not here");
        // As it goes to wsl.exe: on the standard input.
        using var shell = Process.Start(new ProcessStartInfo(sh, "-s") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        shell.StandardInput.Write("PATH=/usr/bin:$PATH\ntimeout() { shift; \"$@\"; }\n" + question);
        shell.StandardInput.Close();
        var answer = shell.StandardOutput.ReadToEnd();
        var problem = shell.StandardError.ReadToEnd();
        Assert.DoesNotContain("secret", answer + problem, StringComparison.Ordinal);
        return (answer, problem);
    }

    [Fact]
    public void WhatIsThereIsWhatItSays()
    {
        Assert.Equal(new(new LinuxRole.Empty()), Look());
        Write(Env, "SERVERA_SECRET_KEY=secret\nSERVERA_NODE_NAME=pc\n");
        Assert.Equal(Home, Look());
        // Also without a line's end at the end of the file.
        Write(Env, Worker);
        Assert.Equal(Server, Look());
    }

    /// <summary>As wsl.exe does with what stands after "--". An installation must not pass for an empty Linux, which may be cleared away.</summary>
    [Fact]
    public void AQuestionThatAnotherShellFilledInGetsNoAnswer()
    {
        Write(Env, "SERVERA_SECRET_KEY=secret\n");
        var (answer, _) = Ask($"docker() {{ :; }}\nsh <<END\n{LinuxLook.Command(root.Replace('\\', '/'))}\nEND\n");
        Assert.Null(LinuxLook.Read(answer));
    }

    [Fact]
    public void ACopyBroughtBackFromABackupSaysThatItIsOne()
    {
        Write(Env, "A=1\n");
        Write(Retired, """{"term":2,"found":true}""");
        Assert.Equal(Home with { Retired = true }, Look());
        // A server that keeps the copy it was moved from is a server.
        Write(Env, Worker);
        Assert.Equal(Server, Look());
    }

    [Fact]
    public void AMoveCountsWhileItsProgramIsThere()
    {
        Write(Env, "A=1\n");
        var move = Write(Move, "{}");
        // It has just begun: its program may not be there yet.
        Assert.True(Look(docker: ":")?.Moving);
        File.SetLastWriteTimeUtc(move, DateTime.UtcNow.AddHours(-1));
        Assert.True(Look()?.Moving);
        Assert.True(Look(docker: "return 1")?.Moving);
        Assert.False(Look(docker: ":")?.Moving);
        File.Delete(move);
        Assert.False(Look()?.Moving);
    }
}
