using System.Text.Json;
using Servera.Core.Host;

namespace Servera.Core.Tests;

/// <summary>What the app and the helper write to each other, also when one of them is older (HostStatusTests.swift on the Mac).</summary>
public class HostProtocolTests
{
    private static HostStatus Status(string json) => JsonSerializer.Deserialize(json, HostJson.Default.HostStatus)!;
    private static HostRequest Request(string json) => JsonSerializer.Deserialize(json, HostJson.Default.HostRequest)!;

    [Fact]
    public void WhatIsMissingIsAsInANewStatus()
    {
        Assert.Equal(new HostStatus(), Status("{}"));
        Assert.True(Status("{}").KeepAwake);
        var before = Status("""{"phase":"running","version":"0.1.0","somethingNew":{"a":[1]}}""");
        Assert.Equal(new HostStatus { Phase = HostPhase.Running, Version = "0.1.0" }, before);
        Assert.Null(before.ReachesHome);
        Assert.False(before.Moving);
    }

    [Fact]
    public void EverythingArrivesAsItWasSent()
    {
        var status = new HostStatus
        {
            Phase = HostPhase.Installing,
            Detail = "Installing Servera",
            Log = "one\ntwo",
            InstallationUrl = "https://a.example",
            NodeId = Guid.NewGuid(),
            NodeName = "pc",
            Size = new(4, 8, 100),
            KeepAwake = false,
            Joined = true,
            SizeProblem = "No",
            ReachesHome = true,
            HomeProblem = "Why",
            Mode = HostMode.Installation,
            Moving = true,
            Unsettled = true,
            IsCopy = true,
            Step = HostStep.Download,
            StepBegan = DateTimeOffset.UtcNow,
            Progress = 0.5,
            Installed = true,
            PanelPort = 8080,
            AppsPort = 80,
            Version = "0.2.0",
        };
        var json = JsonSerializer.Serialize(status, HostJson.Default.HostStatus);
        Assert.Equal(status, Status(json));
        // Every field is in it, so that a new one is not forgotten here.
        Assert.Equal(typeof(HostStatus).GetProperties().Count(p => p.CanWrite), JsonDocument.Parse(json).RootElement.EnumerateObject().Count());

        var mark = HostMark.Of(status);
        Assert.Equal(mark, JsonSerializer.Deserialize(JsonSerializer.Serialize(mark, HostJson.Default.HostMark), HostJson.Default.HostMark));
    }

    /// <summary>Taken for none, a server that is there would be cleared away for a new one.</summary>
    [Theory]
    [InlineData("""{"phase":"hibernating"}""")]
    [InlineData("""{"phase":"Running"}""")]
    [InlineData("""{"phase":"5"}""")]
    [InlineData("""{"phase":5}""")]
    [InlineData("""{"phase":null}""")]
    [InlineData("""{"phase":{"is":"running"}}""")]
    public void APhaseOfANewerVersionIsNotNone(string json) => Assert.Equal(HostPhase.Failed, Status(json).Phase);

    [Fact]
    public void OtherWordsOfANewerVersionAreLeftOut()
    {
        var status = Status("""{"phase":"running","mode":"cluster","step":"paint","installed":true}""");
        Assert.Equal(new HostStatus { Phase = HostPhase.Running, Installed = true }, status);
        Assert.Null(Request("""{"call":"paint","on":true}""").Call);
        Assert.Null(Request("{}").Call);
    }

    [Fact]
    public void ARequestIsShort()
    {
        Assert.Equal("""{"call":"setRunning","on":true}""", JsonSerializer.Serialize(new() { Call = HostCall.SetRunning, On = true }, HostJson.Default.HostRequest));
        foreach (var call in Enum.GetValues<HostCall>())
            Assert.Equal(call, Request(JsonSerializer.Serialize(new() { Call = call }, HostJson.Default.HostRequest)).Call);
        Assert.Equal(new HostSize(2, 4, 50), Request("""{"call":"resize","size":{"cpus":2,"memoryGB":4,"diskGB":50}}""").Size);
    }

    /// <summary>A setup that is cut off must not begin.</summary>
    [Fact]
    public void ASetupIsWholeOrNone() =>
        Assert.Throws<JsonException>(() => Request("""{"call":"setUp","setUp":{"installationUrl":"https://a.example","nodeName":"pc"}}"""));

    [Fact]
    public void WhatASetupLeavesOutIsAsInANewOne()
    {
        var request = Request("""{"install":{"nodeName":"pc","size":{"cpus":2,"memoryGB":4,"diskGB":50}},"setUp":{"installationUrl":"https://a.example","nodeId":"0b8e7c52-3c1b-4b0e-9d0a-5b7f7a3f9f10","nodeName":"pc","joinCommand":"join","size":{"cpus":2,"memoryGB":4,"diskGB":50}}}""");
        Assert.True(request.Install!.KeepAwake);
        Assert.True(request.SetUp!.KeepAwake);
    }

    [Fact]
    public void NoSecretGetsIntoALog()
    {
        var setup = new HostSetup { InstallationUrl = "https://a.example", NodeId = Guid.NewGuid(), NodeName = "pc", JoinCommand = "join secret", Size = new(2, 4, 50) };
        Assert.DoesNotContain("secret", new HostRequest { Call = HostCall.SetUp, SetUp = setup }.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("secret", new HostReply { Token = "secret", File = "SERVERA_SECRET_KEY=secret" }.ToString(), StringComparison.Ordinal);
        // The app does get them.
        Assert.Contains("join secret", JsonSerializer.Serialize(new() { SetUp = setup }, HostJson.Default.HostRequest), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(10, 28, 500, null)]
    [InlineData(1, 2, 100, null)]
    [InlineData(11, 8, 100, "WSL has 10 processors on this PC")]
    [InlineData(0, 8, 100, "WSL has 10 processors on this PC")]
    [InlineData(4, 32, 100, "WSL has 32 GB of memory on this PC")]
    [InlineData(4, 1, 100, "WSL has 32 GB of memory on this PC")]
    [InlineData(4, 8, 50, "The disk cannot be made smaller")]
    public void WhatWslHasMayBeGiven(int cpus, int memory, int disk, string? refusal) =>
        Assert.Equal(refusal, new HostSize(cpus, memory, disk).Refusal(new(4, 8, 100), cores: 10, memory: 32));

    /// <summary>The person gave WSL less in .wslconfig since: the disk can grow all the same.</summary>
    [Fact]
    public void WhatItHasAlreadyIsNotRefused()
    {
        var now = new HostSize(8, 16, 100);
        Assert.Null((now with { DiskGB = 200 }).Refusal(now, cores: 4, memory: 8));
        Assert.Null(new HostSize(2, 4, 100).Refusal(now, cores: 4, memory: 8));
        Assert.NotNull((now with { Cpus = 9 }).Refusal(now, cores: 4, memory: 8));
        Assert.NotNull((now with { MemoryGB = 17 }).Refusal(now, cores: 4, memory: 8));
    }

    [Fact]
    public void AServerOfAnotherInstallationIsNamed()
    {
        var node = new HostStatus { InstallationUrl = "https://servera.example.com" };
        foreach (var phase in new[] { HostPhase.Running, HostPhase.Stopped, HostPhase.Failed, HostPhase.Joining })
            Assert.Equal("servera.example.com", (node with { Phase = phase }).Elsewhere);
        foreach (var url in new[] { null, "", "nonsense" })
            Assert.Equal("another Servera", (node with { Phase = HostPhase.Running, InstallationUrl = url }).Elsewhere);
    }

    [Fact]
    public void AFreePcAndItsOwnServeraAreNot()
    {
        Assert.Null(new HostStatus { InstallationUrl = "https://a.example" }.Elsewhere);
        Assert.Null(new HostStatus { InstallationUrl = "https://a.example", Phase = HostPhase.Removing }.Elsewhere);
        Assert.Null(new HostStatus { Phase = HostPhase.Running, Mode = HostMode.Installation }.Elsewhere);
    }
}
