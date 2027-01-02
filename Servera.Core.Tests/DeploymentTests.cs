using System.Globalization;
using System.Text.Json;
using Servera.Core.Model;

namespace Servera.Core.Tests;

/// <summary>What a deployment says about itself: the cases of the dashboard's <c>deployment.test.ts</c>.</summary>
public class DeploymentTests
{
    private static readonly DateTimeOffset Noon = new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly ServiceConfig Repo = new(new("repo", "https://github.com/acme/api", null, "main"));
    private static readonly ServiceConfig Image = new(new("image", null, "acme/tool"));
    private static readonly ServiceConfig Function = new(new("code", null, null));
    private static readonly ServiceConfig Request = new(new("http", null, null));

    private static DateTimeOffset At(double seconds) => Noon.AddSeconds(seconds);

    private static readonly Deployment Live = new(
        Guid.NewGuid(), "active", At(0), "", "push", null,
        new(Repo: "https://github.com/acme/api", Branch: "main", Commit: "3f2c1abdeadbeef", Message: "Fix the total\n\nWith a coupon it was wrong.", AuthorName: "Ada Lovelace"),
        "servera/api:3f2c1ab", Config: Repo, UpdatedAt: At(60), BuildStartedAt: At(1), BuildFinishedAt: At(40), StartedAt: At(41), LiveAt: At(50));

    private static Deployment Failed(string detail) => Live with { Status = "failed", StatusDetail = detail, LiveAt = null };

    private static CanvasService Service(Deployment? deployment) => new(new(Guid.NewGuid(), "api", "app", null, null, null, null), Repo, null, null, null, null, null, null, null, deployment);

    [Fact]
    public void ItIsCalledAfterWhatItBrought()
    {
        Assert.Equal("More memory", (Live with { ChangeMessage = "More memory" }).Title("Ada"));
        Assert.Equal("Fix the total", Live.Title("Ada"));
        Assert.Equal("Commit 3f2c1ab", (Live with { Source = new(Commit: "3f2c1abdeadbeef") }).Title("Ada"));
        Assert.Equal("acme/api:2.1", (Live with { Source = new(Image: "ghcr.io/acme/api:2.1"), Config = Image }).Title("Ada"));
        // Where nothing names it, who deployed it does.
        var code = Live with { Trigger = "manual", Config = Function };
        Assert.Equal("index.ts +3 −1", (code with { Source = new(Message: "index.ts +3 −1") }).Title("you"));
        Assert.Equal("Deployment by Grace", (code with { Source = new(Message: "Function code") }).Title("Grace"));
        Assert.Equal("Deployment", (code with { Source = new() }).Title(null));
    }

    [Fact]
    public void OneOfTheSameCodeIsCalledAfterWhatElseItChanged()
    {
        var d = Live with { Trigger = "config", Source = new(Image: "acme/api:2.1"), Config = Image };
        string Title(string settings, string variables = "", bool code = false) => (d with { Changes = Changes(settings, variables, code) }).Title("you");
        Assert.Equal("Port 9999", Title("""{"path":"networking.port","from":null,"to":9999}"""));
        Assert.Equal("Start command removed, GREETING added", Title("""{"path":"deploy.startCommand","to":null}""", """{"key":"GREETING","change":"added"}"""));
        Assert.Equal("Start command changed", Title($$"""{"path":"deploy.startCommand","to":"node {{new string('x', 40)}}"}"""));
        Assert.Equal("Start command: npm start", Title("""{"path":"deploy.startCommand","to":"npm\n  start\n"}"""));
        Assert.Equal("Replicas 1, Memory limit removed", Title("""{"path":"deploy.replicas","to":null},{"path":"deploy.resources.memoryMB","to":null}"""));
        Assert.Equal("Branch: next and 2 more", Title("""{"path":"source.branch","to":"next"},{"path":"deploy.replicas","to":3}""", """{"key":"A","change":"removed"}"""));
        Assert.Equal("A deleted", Title("", """{"key":"A","change":"removed"}"""));
        // The image is the title where it is what changed, and a commit where there is another one.
        Assert.Equal("acme/api:2.1", Title("""{"path":"source.image","to":"acme/api:2.1"},{"path":"networking.port","to":80}"""));
        Assert.Equal("Fix", (d with { Changes = Changes("", "", true), Source = new(Commit: "3f2c1abdeadbeef", Message: "Fix") }).Title("you"));
        Assert.Equal("Redeploy", (d with { Changes = Changes(""), Trigger = "redeploy" }).Title(null));
        Assert.Equal("Redeploy by Ada", (d with { Changes = Changes(""), Trigger = "redeploy" }).Title("Ada"));
        Assert.Equal("Code changed", (d with { Changes = Changes("", "", true), Trigger = "manual", Source = new(Message: "Function code"), Config = Function }).Title("you"));
        Assert.Equal("Back to 80", (d with { Changes = Changes("""{"path":"networking.port","to":80}"""), ChangeMessage = "Back to 80" }).Title("you"));
    }

    private static DeploymentChanges Changes(string settings, string variables = "", bool code = false) =>
        JsonSerializer.Deserialize($$"""{"code":{{(code ? "true" : "false")}},"settings":[{{settings}}],"variables":[{{variables}}] }""", typeof(DeploymentChanges), Answers.Default) as DeploymentChanges ?? throw new JsonException();

    [Theory]
    [InlineData("deploy.replicas", "null", null)]
    [InlineData("deploy.replicas", "3", "3")]
    [InlineData("deploy.restartPolicy", "\"never\"", "Never")]
    [InlineData("deploy.restartPolicy", "\"on-failure\"", "On failure")]
    [InlineData("build.builder", "null", "Automatic")]
    [InlineData("deploy.resources.memoryMB", "1536", "1.5 GB")]
    [InlineData("deploy.resources.cpus", "0.5", "0.5 vCPU")]
    [InlineData("deploy.scale.minInstances", "0", "on")]
    [InlineData("deploy.scale.minInstances", "2", "2 always running")]
    [InlineData("deploy.scale.minInstances", "null", "off")]
    [InlineData("deploy.pageCheck", "null", "on")]
    [InlineData("deploy.pageCheck", "false", "off")]
    [InlineData("source.autoDeploy", "null", "off")]
    [InlineData("source.watchPaths", """["src/**","web"]""", "src/**, web")]
    [InlineData("source.watchPaths", "[]", null)]
    [InlineData("deploy.startCommand", """["/app","two words","it's"]""", @"/app 'two words' 'it'\''s'")]
    [InlineData("deploy.startCommand", """["/app","--key=${{ KEY }}!"]""", """/app --key="$KEY"'!'""")]
    [InlineData("deploy.soon", "true", "on")]
    public void AValueInWords(string path, string value, string? says) => Assert.Equal(says, ChangeWords.Value(path, JsonDocument.Parse(value).RootElement));

    [Fact]
    public void OneThatPutsAnOlderOneBackIsCalledAfterThatOne()
    {
        var first = Live with { Id = Guid.NewGuid(), ChangeMessage = "More memory" };
        var second = Live with { Id = Guid.NewGuid(), Trigger = "rollback", Source = new(Commit: "3f2c1ab", PutBack: first.Id) };
        var third = Live with { Id = Guid.NewGuid(), Trigger = "rollback", Source = new(Commit: "3f2c1ab", Message: "Fix the total", PutBack: second.Id) };
        Assert.Equal("Put back: More memory", second.Title("you", [second, first]));
        Assert.Equal("Put back: More memory", third.Title("you", [third, second, first]));
        // One that is no longer in the list is told by its code, and two that name each other end somewhere.
        Assert.Equal("Put back: Fix the total", third.Title("you", [third]));
        Assert.StartsWith("Put back: ", (first with { Source = new(PutBack: second.Id) }).Title("you", [second, first]));
        // One that was sent is called by what it brought, which is not what putting it back does.
        var sentAt = new DateTimeOffset(new DateTime(2026, 12, 22, 17, 4, 0, DateTimeKind.Local));
        string Back(string message) => second.Title("you", [second, first with { ChangeMessage = null, Trigger = "cli", CreatedAt = sentAt, Source = new(Upload: "u", Message: message) }]);
        foreach (var named in new[] { "server.js changed", "Dockerfile added", "price list.csv deleted", "3 files changed", "Uploaded shop", "Uploaded" }) Assert.Equal("Put back: 22 Dec, 17:04", Back(named));
        foreach (var own in new[] { "Fix the price", "The price changed" }) Assert.Equal($"Put back: {own}", Back(own));
    }

    [Theory]
    [InlineData("postgres:16", "postgres:16", "Docker Hub")]
    [InlineData("ghcr.io/acme/api:2.1", "acme/api:2.1", "ghcr.io")]
    [InlineData("localhost:5000/api", "api", "localhost:5000")]
    [InlineData("docker.io/acme/api", "acme/api", "Docker Hub")]
    [InlineData("redis@sha256:1699d99cb4b9acc17f74", "redis@1699d99cb4b9", "Docker Hub")]
    [InlineData("redis:8@sha256:1699d99c", "redis:8", "Docker Hub")]
    public void AnImageWithoutItsRegistryAndDigest(string reference, string name, string registry) => Assert.Equal((name, registry), (DeploymentWords.ImageName(reference), DeploymentWords.Registry(reference)));

    [Fact]
    public void ByWhom()
    {
        Deployment By(string trigger) => Live with { Trigger = trigger, TriggeredBy = Guid.NewGuid() };
        Assert.Equal("Pushed by Ada Lovelace", Live.Who(null));
        Assert.Equal("Put back", By("rollback").Who(null));
        Assert.Equal("Put back by Grace", By("rollback").Who("Grace"));
        Assert.Equal("Deployed", By("manual").Who(null));
        Assert.Equal("After a settings change", By("config").Who(null));
        Assert.Equal("On schedule", By("schedule").Who("Grace"));
        Assert.Equal([null, "Deployed by Grace"], [By("manual").ByWhom(null), By("manual").ByWhom("Grace")]);
        Assert.Equal("To a newer image", By("image-update").ByWhom(null));
    }

    [Theory]
    [InlineData("https://github.com/acme/api.git", "https://github.com/acme/api/commit/3f2c1ab", "https://github.com/acme/api/commit/3f2c1ab/checks", "acme/api, by Ada")]
    [InlineData("acme/api", "https://github.com/acme/api/commit/3f2c1ab", "https://github.com/acme/api/commit/3f2c1ab/checks", "acme/api, by Ada")]
    [InlineData("https://gitlab.acme.dev/shop/api", "https://gitlab.acme.dev/shop/api/-/commit/3f2c1ab", "https://gitlab.acme.dev/shop/api/-/commit/3f2c1ab/pipelines", "gitlab.acme.dev/shop/api, by Ada")]
    [InlineData("https://codeberg.org/shop/api", "https://codeberg.org/shop/api/commit/3f2c1ab", "https://codeberg.org/shop/api/commit/3f2c1ab", "codeberg.org/shop/api, by Ada")]
    [InlineData("https://git.acme.dev/shop/api", null, null, "git.acme.dev/shop/api, by Ada")]
    [InlineData("file://gitlab/shop/api", null, null, "file://gitlab/shop/api, by Ada")]
    public void WhereItsCommitIsRead(string repo, string? commit, string? checks, string hint)
    {
        var d = Live with { Trigger = "manual", Source = new(Repo: repo, Commit: "3f2c1ab", AuthorName: "Ada") };
        Assert.Equal((commit, checks, hint), (d.CommitUrl?.ToString(), d.ChecksUrl?.ToString(), d.CommitHint));
        Assert.Null((d with { Source = new(Repo: repo) }).CommitUrl);
    }

    [Fact]
    public void WhatIsOverSaysHow()
    {
        var now = At(600);
        var stopped = Live with { Status = "removed", StatusDetail = "stopped by user" };
        Assert.Equal(("Stopped", "Live", true), (stopped.Word(Service(stopped)).Label, Live.Word(Service(Live)).Label, stopped.WasLive));
        // Started since: it is one of the past.
        Assert.Equal(("Removed", "live for 10 s"), (stopped.Word(Service(Live with { Id = Guid.NewGuid() })).Label, stopped.Aside(now)));
        string? Aside(string status, string detail, double updated = 60) => (Live with { Status = status, StatusDetail = detail, UpdatedAt = At(updated) }).Aside(now);
        Assert.Equal("for a newer one", Aside("cancelled", "superseded by a newer deployment"));
        Assert.Equal("for a newer commit", Aside("skipped", "a newer commit was pushed"));
        Assert.Equal("to move to hel1-b", Aside("removed", "moving to hel1-b"));
        Assert.Equal("live for 2 hr", Aside("removed", "replaced by a newer deployment", 50 + 7200));
        Assert.Equal("promoted to be its database", Aside("removed", "promoted to be its database"));
        Assert.Equal("10 min ago", Aside("crashed", "out of memory", 0));
        Assert.Null(Aside("active", ""));
    }

    [Theory]
    [InlineData("waiting", "Waiting for unit tests", "Unit tests")]
    [InlineData("waiting", "Waiting for unit tests, lint, build", "Unit tests, lint and build")]
    [InlineData("waiting", "Waiting for CI", null)]
    [InlineData("waiting", "Waiting for Checks", null)]
    [InlineData("queued", "Waiting for Postgres", "Waiting for Postgres")]
    [InlineData("deploying", "port 9999 is not accepting connections", "Port 9999 does not answer")]
    [InlineData("deploying", "health check /up returned 503", "/up answers 503")]
    [InlineData("deploying", "health check /: Get \"http://srv-web-01a2-0:3000/\": dial tcp 10.129.21.9:3000: connect: connection refused", "Port 3000 does not answer")]
    [InlineData("deploying", "health check /up: connection refused", "/up does not answer")]
    [InlineData("deploying", "starting containers", null)]
    [InlineData("active", "port 9999 is not accepting connections", null)]
    public void WhatItWaitsFor(string status, string detail, string? says) => Assert.Equal(says, (Live with { Status = status, StatusDetail = detail }).WaitsFor);

    [Fact]
    public void WhatIsPulledIsNotBuilt()
    {
        string Word(string status, ServiceConfig config, DeploymentSource? source = null, string detail = "") =>
            (Live with { Status = status, StatusDetail = detail, Config = config, Source = source ?? new() }).Word(Service(null)).Label;
        Assert.Equal(("Deploying", "Queued"), (Word("building", Image), Word("queued", Image)));
        // It has no place on a build server yet, so nothing is built.
        Assert.Equal(("Queued", "Building"), (Word("building", Repo, detail: "Waiting for a build server"), Word("building", Repo, detail: "Copying the image to hel1")));
        // A folder that was sent is built, whatever the service has as its source.
        Assert.Equal(("Deploying", "Building", "Building"), (Word("building", Request), Word("building", Request, new(Upload: "u1")), Word("building", Image, new(Upload: "u1"))));
    }

    [Fact]
    public void AFolderThatWasSentIsNoImage()
    {
        var sent = Live with { Trigger = "cli", Source = new(Upload: "u1"), Image = "servera/shop:9f31", Config = new(new("", null, null)) };
        Assert.Equal((null, "Deployment"), (sent.Pulled, sent.Title(null)));
        Assert.Null((sent with { Config = Image }).Pulled);
        Assert.Equal("acme/tool", (sent with { Source = new(), Config = Image }).Pulled);
    }

    [Theory]
    [InlineData("Copying the data to hel1-b: 72 MB of 118 MB", 0.61)]
    [InlineData("Copying the data to hel1-b: 512 KB of 1 MB", 0.5)]
    [InlineData("Copying the data to hel1-b: 900 bytes of 1.5 GB", 0.0)]
    [InlineData("Copying the data to hel1-b: 3 GB of 2 GB", 1.0)]
    [InlineData("Copying the data to hel1-b", null)]
    public void HowMuchHasMoved(string detail, double? share)
    {
        var moved = (Live with { Status = "moving", StatusDetail = detail }).Moved;
        Assert.Equal(share, moved is { } part ? Math.Round(part, 2) : null);
    }

    /// <summary>Its title, its line or else its detail, and where it is mended.</summary>
    [Theory]
    // A build on a build server.
    [InlineData("there is no build server: turn off Build on a build server, or make a server one in Servers", "There is no build server", null, "source")]
    [InlineData("Temporary Build Servers adds no build server: no cx33 is free in nbg1", "Temporary Build Servers adds no build server", "No cx33 is free in nbg1.", "source")]
    [InlineData("Temporary Build Servers did not add a build server within 5 minutes", "Temporary Build Servers did not add a build server", null, "source")]
    [InlineData("the build server of Temporary Build Servers did not connect within 10 minutes", "The build server of Temporary Build Servers did not connect", null, "source")]
    [InlineData("no build server is online: deploy again when one is back", "No build server is online", "Deploy again when one is back.", "source")]
    [InlineData("no build server has the processor of hel1 (amd64): turn off Build on a build server, or add one that has it", "No build server fits hel1", "hel1 is amd64.", "source")]
    [InlineData("fsn1 needs an update before it can build for other servers: update Servera on it (Settings → Updates → Update Servers), then deploy again", "The build server needs an update first", null, "Updates")]
    [InlineData("fsn1 does not reach hel1: the firewall of hel1 has to let in UDP 51820", "fsn1 does not reach hel1", "The firewall of hel1 has to let in UDP 51820.", null)]
    [InlineData("copy the image from fsn1: the server it runs on is offline", "The image could not be copied from fsn1", "The server it runs on is offline.", null)]
    [InlineData("the disk of fsn1 is full. Make room on it, then deploy again", "The disk of fsn1 is full", "Make room on it, then deploy again.", "Servers")]
    [InlineData("the disk of the build server tmp-1 is full", "The disk of tmp-1 is full", "Choose a larger kind on the page of its extension, then deploy again.", null)]
    [InlineData("fsn1: the agent restarted", "fsn1 does not answer", null, null)]
    // A build.
    [InlineData("the server's disk is full. Make room on it, then deploy again", "The server's disk is full", "Make room on it, then deploy again.", "Servers")]
    [InlineData("build failed: process \"/bin/sh -c npm run build\" did not complete successfully: exit code: 2", "The build failed", "“npm run build” ended with exit code 2.", "build")]
    [InlineData("build failed: failed to solve: process \"/bin/bash -o pipefail -c make\" did not complete successfully: exit code: 137", "The build failed", "“make” was killed, usually for lack of memory.", "build")]
    [InlineData("build failed: failed to solve: dockerfile parse error on line 3", "The build failed", "Dockerfile parse error on line 3.", "build")]
    [InlineData("railpack could not determine how to build the app", "Servera cannot tell how to build this app", "Add a Dockerfile to it, or set its build and start commands.", "build")]
    [InlineData("railpack: no plan", "The build could not be planned", "No plan.", "build")]
    [InlineData("root directory \"apps/api\" does not exist in the repository", "There is no folder apps/api in the repository", null, "source")]
    [InlineData("dockerfile \"Dockerfile.web\" not found", "There is no Dockerfile.web in the repository", null, "build")]
    [InlineData("the directory to serve, \"dist\", does not exist", "There is no folder dist to serve", null, "build")]
    [InlineData("branch, tag or commit \"next\" not found", "There is no branch, tag or commit next", null, "source")]
    [InlineData("main is now at 9f8e7d6, not the commit 3f2c1ab this deployment builds", "main has moved on", "Its newest commit is 9f8e7d6.", null)]
    [InlineData("cannot build acme/api: a pull request from a fork", "The repository cannot be built", "A pull request from a fork.", "Sources")]
    [InlineData("preparing the function failed (exit code 1); it last printed: index.ts: Failed to scan imports", "The function could not be prepared", "index.ts: Failed to scan imports", "Code")]
    [InlineData("preparing the function failed (exit code 1)", "The function could not be prepared", "Exit code 1.", "Code")]
    [InlineData("the function has no files yet", "The function has no code yet", null, "Code")]
    // What cannot be reached.
    [InlineData("cannot access https://github.com/acme/api.git: not found, or this installation may not read it", "The repository cannot be read", "acme/api is private or does not exist.", "Sources")]
    [InlineData("pull image: ghcr.io/acme/api:3 is private or does not exist: check the name", "The image cannot be pulled", "ghcr.io/acme/api:3 is private or does not exist.", "source")]
    [InlineData("pull image: pull acme/api:9: Error response from daemon: failed to resolve reference \"docker.io/acme/api:9\": docker.io/acme/api:9: not found", "There is no acme/api:9", null, "source")]
    [InlineData("pull image: pull ghcr.io/acme/api:9: Error response from daemon: manifest unknown", "There is no acme/api:9", null, "source")]
    [InlineData("pull image: there is no image acme/api:9 (Error response from daemon: docker.io/acme/api:9: not found)", "There is no acme/api:9", null, "source")]
    [InlineData("pull image: acme/api:9 has no build for this server's processor", "The image does not run on this server's processor", "acme/api:9 has no build for it.", "source")]
    [InlineData("pull image: pull nginx:1: Error response from daemon: toomanyrequests: You have reached your unauthenticated pull rate limit. https://www.docker.com/increase-rate-limit", "Docker Hub lets no more be pulled for now", "Wait a while, or give it an account.", "Sources")]
    [InlineData("pull image: Docker Hub limits how often images can be pulled: try again later", "Docker Hub lets no more be pulled for now", "Wait a while, or give it an account.", "Sources")]
    [InlineData("pull image: pull ghcr.io/acme/api:3: Error response from daemon: toomanyrequests: retry-after: 1s", "ghcr.io lets no more be pulled for now", "Wait a while, or give it an account.", "Sources")]
    [InlineData("pull image: pull nginx:1: Error response from daemon: Get \"https://registry-1.docker.io/v2/\": dial tcp: lookup registry-1.docker.io: no such host", "The image cannot be pulled", "Get \"https://registry-1.docker.io/v2/\": dial tcp: lookup registry-1.docker.io: no such host.", null)]
    [InlineData("pull image: the registry refused the saved credentials for ghcr.io/acme/api:3, or they cannot read it: check them under Settings → Sources (denied)", "ghcr.io refused the saved password", null, "Sources")]
    [InlineData("pull image: the registry refused the saved credentials for acme/api:3, or they cannot read it: check them under Settings → Sources (denied)", "Docker Hub refused the saved password", null, "Sources")]
    [InlineData("pull image: the registry refused the saved credentials", "The registry refused the saved password", null, "Sources")]
    [InlineData("server offline: node hel1-b is not connected", "No server could take it", "Node hel1-b is not connected.", "Servers")]
    [InlineData("server offline: the server holding this service's volume is offline", "The server its volume is on does not answer", null, "Servers")]
    [InlineData("this server's agent is older than 1.0: update it", "Its server needs an update first", null, "Updates")]
    // A container that stops says it in its own words, and where it is mended.
    [InlineData("deployment failed: container exited with code 1; it last printed: Error: DATABASE_URL is not set", "It stopped while starting", "Error: DATABASE_URL is not set", "Variables")]
    [InlineData("deployment failed: container exited with code 1; it last printed: connect ECONNREFUSED 10.0.0.2:5432", "It stopped while starting", "connect ECONNREFUSED 10.0.0.2:5432", "Variables")]
    [InlineData("deployment failed: container exited with code 1; it last printed: Error: Cannot find module '/app/server.js'", "It stopped while starting", "Error: Cannot find module '/app/server.js'", "deploy.startCommand")]
    [InlineData("deployment failed: container exited with code 1; it last printed: TypeError: x is not a function", "It stopped while starting", "TypeError: x is not a function", null)]
    [InlineData("deployment failed: container exited with code 127", "It stopped while starting", "Exit code 127.", "deploy.startCommand")]
    [InlineData("deployment failed: container exited with code 127; it last printed: [FATAL tini (7)] exec /bin/sh failed: No such file or directory", "This image has no shell, so it cannot run a start command", null, "deploy.startCommand")]
    [InlineData("pre-deploy command exited with code 127; it last printed: exec: \"sh\": executable file not found in $PATH", "This image has no shell, so it cannot run a pre-deploy command", null, "deploy.preDeployCommand")]
    [InlineData("pre-deploy command exited with code 1; it last printed: ERROR: relation \"orders\" already exists", "The pre-deploy command failed", "ERROR: relation \"orders\" already exists", "deploy.preDeployCommand")]
    [InlineData("pre-deploy command exited with code 2", "The pre-deploy command failed", "Exit code 2.", "deploy.preDeployCommand")]
    [InlineData("deployment failed: the container could not start: unable to find user app", "The container could not start", "Unable to find user app.", null)]
    [InlineData("deployment failed: the container crashed 3 times while starting; check the deploy logs", "It keeps stopping while it starts", "3 times in a row.", null)]
    [InlineData("deployment failed: container was killed: out of memory", "It ran out of memory", null, "scale")]
    [InlineData("deployment failed: container exited with code 0; it last printed: done", "It finished at once", "Nothing in it keeps running.", "deploy.startCommand")]
    [InlineData("the previous deployment did not stop within 2 minutes", "The previous deployment did not stop", "Its volume can only be used by one at a time.", null)]
    [InlineData("resolve variables: ${{db.URL}} leads nowhere", "A variable cannot be resolved", "${{db.URL}} leads nowhere.", "Variables")]
    [InlineData("the start command uses ${{NOPE}}, which is not a variable of this service: add one under Variables and write ${{NAME}}", "The start command cannot run", "The start command uses ${{NOPE}}, which is not a variable of this service: add one under Variables and write ${{NAME}}.", "Variables")]
    [InlineData("the header X-Key is empty once its variables are filled in", "The request cannot be sent", "The header X-Key is empty once its variables are filled in.", "Variables")]
    [InlineData("the request uses ${{BASE}} in its URL, with a space or a line break in the value: a URL has none", "The request cannot be sent", "The request uses ${{BASE}} in its URL, with a space or a line break in the value: a URL has none.", "Variables")]
    [InlineData("the service has no source", "There is nothing to deploy yet", "Connect a repository or an image.", "source")]
    // A check that never passes.
    [InlineData("deployment failed: not healthy before timeout: health check /health returned 503", "It never passed its health check", "/health answered 503.", "deploy.healthcheckPath")]
    [InlineData("deployment failed: not healthy before timeout: health check /health: Get \"http://x:3000/health\": dial tcp 10.0.0.2:3000: connect: connection refused", "Nothing answers on port 3000", null, "networking")]
    [InlineData("deployment failed: not healthy before timeout: health check /health: context deadline exceeded", "Nothing answered at /health", "It took too long.", "deploy.healthcheckPath")]
    [InlineData("deployment failed: not healthy before timeout: port 3000 is not accepting connections", "Nothing answers on port 3000", null, "networking")]
    [InlineData("deployment failed: not healthy before timeout: port 9999 is not accepting connections; it last printed: Listening on :80", "Nothing answers on port 9999", "Listening on :80", "networking")]
    [InlineData("deployment failed: not healthy before timeout: port 8080 is not accepting connections; it listens on 9000, 9001", "Nothing answers on port 8080", "It listens on 9000, 9001.", "networking")]
    [InlineData("deployment failed: not healthy before timeout: health command exited with code 1: database is locked", "It never passed its health check", "database is locked", "deploy.healthcheckPath")]
    [InlineData("deployment failed: not healthy before timeout: starting", "It was not ready in time", "Starting.", "deploy.healthcheckPath")]
    [InlineData("deployment did not become healthy in time", "It was not ready in time", null, "deploy.healthcheckPath")]
    // Whatever else the server says.
    [InlineData("deployment failed: something new", "The deployment failed", "Something new.", null)]
    [InlineData("servera.json: \"replicas\" must be a number", "servera.json has a mistake", "\"replicas\" must be a number.", null)]
    [InlineData("", "The deployment failed", null, null)]
    public void WhyItFailed(string detail, string title, string? says, string? mended)
    {
        var problem = DeployProblem.Of(Failed(detail))!;
        Assert.Equal((title, says, mended), (problem.Title, problem.Line ?? problem.Detail, Where(problem.Fix)));
        Assert.Equal((false, Tone.Danger), (problem.Held, problem.Tone));
    }

    private static string? Where(Fix? fix) => fix switch
    {
        null => null,
        { Kind: FixKind.Place, Place: ServicePlace.Settings } => fix.Target is null or "build.buildServer" ? fix.Section : fix.Target,
        { Kind: FixKind.Place } => fix.Place.ToString(),
        _ => fix.Kind.ToString(),
    };

    [Fact]
    public void ItIsMendedWhereItCameFrom()
    {
        Fix? Fix(string detail, ServiceConfig config, DeploymentSource? source = null) => DeployProblem.Of(Failed(detail) with { Config = config, Source = source ?? new() })!.Fix;
        const string build = "build failed: exit 1", away = "no build server is online: deploy again when one is back", zero = "deployment failed: container exited with code 0";
        // A function is mended in its code, and an image has no build. Files from a computer have a build server's setting too.
        Assert.Equal(("Code", null, "build"), (Where(Fix(build, Function)), Where(Fix(build, Image)), Where(Fix(build, Repo))));
        Assert.Equal(("source", null), (Where(Fix(away, new(new("", null, null)), new(Upload: "u"))), Where(Fix(away, Image))));
        // One that ends at once has an image that does, or a command.
        Assert.Equal(("Set Start Command", "Nothing in this image keeps running."), (Fix(zero, Image)!.Label, DeployProblem.Of(Failed(zero) with { Config = Image, Source = new() })!.Detail));
        var started = Image with { Deploy = new(null, null, null, StartCommand: "true") };
        Assert.Equal("Change Start Command", Fix(zero, started)!.Label);
        Assert.Equal("Change Start Command", Fix(zero, started with { Deploy = new(null, null, null, StartArgs: ["/tool", "version"]) })!.Label);
        Assert.Equal("Edit Code", Fix(zero, Function)!.Label);
        // The image a request is sent with is not the service's.
        Assert.Null(Fix("pull image: curlimages/curl:8 is private or does not exist", Request));
    }

    [Fact]
    public void WhereNothingWasDeployedForItsChecks()
    {
        DeployProblem? Skipped(string detail) => DeployProblem.Of(Live with { Status = "skipped", StatusDetail = detail, LiveAt = null });
        Assert.Equal(("Its checks failed", "Unit tests and lint did not pass.", FixKind.Checks), Skipped("CI failed: unit tests (failure), lint (timed out)") is { } failed ? (failed.Title, failed.Detail, failed.Fix!.Kind) : default);
        Assert.Equal("Its checks did not finish. They had 6 hours.", Skipped("CI did not finish within 6 hours")!.Summary);
        Assert.Equal("Its checks cannot be read. Forbidden.", Skipped("Servera cannot read this commit's checks: forbidden")!.Summary);
        Assert.Null(Skipped("a newer commit was pushed"));
        Assert.Null(DeployProblem.Of(Live));
        Assert.Equal("It stopped by itself. Exit code 1.", DeployProblem.Of(Live with { Status = "crashed", StatusDetail = "exited with code 1" })!.Summary);
        // One that ended without an error is mended where it is told to start again.
        DeployProblem Ended(ServiceConfig config) => DeployProblem.Of(Live with { Status = "crashed", StatusDetail = "exited with code 0", Config = config })!;
        Assert.Equal("It stopped by itself. It ended without an error, so it was not started again.", Ended(Repo).Summary);
        Assert.Equal(["deploy.restartPolicy", "deploy.restartPolicy", "deploy.restartPolicy"], new[] { Repo, Image, Function }.Select(config => Ended(config).Fix?.Target));
        // A function that runs while requests come has no such setting.
        Assert.Null(Ended(Function with { Deploy = new(null, null, new(null)) }).Fix);
    }

    [Theory]
    [InlineData("deployment failed: container exited with code 1; it last printed: Error: DATABASE_URL is not set", "Error: DATABASE_URL is not set")]
    [InlineData("deployment failed: not healthy before timeout: health check /health returned 503", "It never passed its health check. /health answered 503.")]
    // One that kept running did not say why.
    [InlineData("deployment failed: not healthy before timeout: port 9999 is not accepting connections; it last printed: Listening on :80", "Nothing answers on port 9999")]
    [InlineData("deployment failed: not healthy before timeout: health command exited with code 1: database is locked", "database is locked")]
    public void InARowTheAppsOwnWordsComeFirst(string detail, string says) => Assert.Equal(says, DeployProblem.Reason(Failed(detail)));

    [Fact]
    public void AFailureIsOverOnceSomethingNewerWasLive()
    {
        Deployment bad = Failed("x"), old = Failed("x") with { Id = Guid.NewGuid() };
        Assert.Same(bad, DeployProblem.BrokenNow([bad, Live, old]));
        Assert.Same(bad, DeployProblem.BrokenNow([Live with { Status = "queued" }, bad, old]));
        Assert.Null(DeployProblem.BrokenNow([Live, old]));
        Assert.Null(DeployProblem.BrokenNow([Live with { Status = "removed" }, old]));
        Assert.Null(DeployProblem.BrokenNow([]));
    }

    [Fact]
    public void ItIsMendedOnceTheServiceIsWell()
    {
        static CanvasService Is(string state, bool? failed = null) => Service(Live) with { State = new(state, null, failed, null) };
        Deployment bad = Failed("x"), skipped = Live with { Status = "skipped", StatusDetail = "CI failed: lint (failure)", LiveAt = null };
        Assert.Same(bad, DeployProblem.Unmended([bad, Live], Is("down")));
        Assert.Same(bad, DeployProblem.Unmended([bad, Live], Is("live", failed: true)));
        // Its change was put back: nothing newer was deployed, and the service is well.
        Assert.Null(DeployProblem.Unmended([bad, Live], Is("live")));
        Assert.Null(DeployProblem.Unmended([bad, Live], Service(Live)));
        // What was never deployed says nothing about the service.
        Assert.Same(skipped, DeployProblem.Unmended([skipped, Live], Is("live")));
        Assert.Null(DeployProblem.Unmended([Live, bad], Is("down", failed: true)));
    }

    [Fact]
    public void WhereItWasHeldBackVisitorsHaveTheOneBefore()
    {
        var held = Failed("Not switched: / answers 500 on the new version. Visitors still have the version before.") with { CreatedAt = At(100) };
        Assert.True(DeployProblem.LeftTheOneBefore(held, Service(Live)));
        Assert.True(DeployProblem.LeftTheOneBefore(held, Service(Live) with { Next = held }));
        Assert.False(DeployProblem.LeftTheOneBefore(Failed("container exited with code 1") with { CreatedAt = At(100) }, Service(Live)));
        Assert.False(DeployProblem.LeftTheOneBefore(held, Service(null)));
        Assert.False(DeployProblem.LeftTheOneBefore(held, Service(Live with { Status = "removed" })));
        // Something newer is live, or on its way. One that waits for its checks is not yet.
        Assert.False(DeployProblem.LeftTheOneBefore(held, Service(Live with { CreatedAt = At(200) })));
        Assert.False(DeployProblem.LeftTheOneBefore(held, Service(Live) with { Next = Live with { Status = "building", CreatedAt = At(200) } }));
        Assert.True(DeployProblem.LeftTheOneBefore(held, Service(Live) with { Next = Live with { Status = "waiting", CreatedAt = At(200) } }));
    }

    [Fact]
    public void RowsThatReadTheSameSayWhoseTheyAre()
    {
        Guid ada = Guid.NewGuid(), grace = Guid.NewGuid();
        Deployment One(string trigger, Guid? by = null, string? message = null) => Live with { Id = Guid.NewGuid(), Trigger = trigger, TriggeredBy = by, Source = Live.Source! with { Message = message ?? Live.Source.Message } };
        Deployment pushed = One("push"), again = One("push"), put = One("redeploy", ada), other = One("redeploy", grace), another = One("push", message: "Another");
        Assert.Empty(DeploymentWords.Alike([pushed, again, another]));
        Assert.Equal(new HashSet<Guid> { pushed.Id, again.Id, put.Id }, DeploymentWords.Alike([pushed, again, put, another]));
        Assert.Equal(new HashSet<Guid> { put.Id, other.Id }, DeploymentWords.Alike([put, other]));
        // Those that nothing names have their person in the title.
        Assert.Empty(DeploymentWords.Alike([.. new[] { ada, grace }.Select(by => One("manual", by) with { Source = new(), Config = Function })]));
        Assert.Empty(DeploymentWords.Alike([]));
    }

    [Fact]
    public void OneThatWasHeldBackIsNoFailure()
    {
        static Deployment Held(string what, params string[]? lines) =>
            Failed($"Not switched: {what}. Visitors still have the version before.") with { FinishedAt = At(55), Check = new([new("/", null, null), new("/checkout", true, lines)]) };
        var checkout = Held("/checkout answers 500 on the new version", "GET /checkout", "TypeError: total is undefined", "    at render (/app/checkout.js:12:9)");
        Assert.Equal(new("Held back", "/checkout answers 500 on the new version.", "TypeError: total is undefined", Held: true), DeployProblem.Of(checkout));
        Assert.Equal(("Held back. /checkout answers 500 on the new version.", Tone.Warning), (DeployProblem.Reason(checkout), DeployProblem.Of(checkout)!.Tone));
        Assert.Equal(StepState.Held, DeployStep.Of(checkout, [])[^1].State);
        string? Line(params string[]? lines) => DeployProblem.Of(Held("/a answers 500 on the new version", lines))!.Line;
        Assert.Equal("KeyError: 'total'", Line("Traceback (most recent call last):", "  File \"app.py\", line 3", "KeyError: 'total'"));
        Assert.Equal("java.lang.NullPointerException: total", Line("java.lang.NullPointerException: total", "\tat shop.Cart"));
        Assert.Equal("panic: runtime error: index out of range", Line("panic: runtime error: index out of range"));
        Assert.Null(Line("GET /a 500"));
        Assert.Null(Line(null));
        // The whole finding, whatever is in it.
        Assert.Equal("KEY can be read in /assets/app.js; the source code can be read in /.git", DeployProblem.HeldFor("Not switched: KEY can be read in /assets/app.js; the source code can be read in /.git"));
        Assert.Equal([null, null, null], [DeployProblem.HeldFor("container exited with code 1"), DeployProblem.HeldFor("Visitors still have the version before."), DeployProblem.HeldFor(null)]);
    }

    private static readonly DeploymentLine[] Log =
    [
        Line(1, 1, "Cloning https://github.com/acme/api", "build"), Line(2, 38, "Image is ready: 118 MB", "build"), Line(3, 41, "Starting 1 container"),
        Line(4, 43, "Checking /health"), Line(5, 50, "✔ Deployment is live"),
    ];

    private static DeploymentLine Line(long seq, double at, string text, string stream = "deploy") => new(seq, At(at), stream, null, text);

    /// <summary>"Build done 40, Start now".</summary>
    private static string Steps(Deployment one, params DeploymentLine[] lines) => string.Join(", ", DeployStep.Of(one, lines)
        .Select(step => $"{step.Label} {step.State.ToString().ToLowerInvariant()}{(step.Took is { } took ? " " + took.TotalSeconds.ToString(CultureInfo.InvariantCulture) : "")}"));

    [Fact]
    public void ItsStepsAndHowLongEachTook()
    {
        Assert.Equal("Build done 40, Start done 2, Check done 7", Steps(Live, Log));
        Assert.Equal([1, 3, 4], DeployStep.Of(Live, Log).Select(step => step.Seq!.Value));
        // While it is under way, with what is still to come.
        var busy = Live with { LiveAt = null, StartedAt = null, BuildFinishedAt = null };
        Assert.Equal("Build later, Start later, Check later, Live later", Steps(busy with { Status = "queued", BuildStartedAt = null }));
        Assert.Equal("Build now, Start later, Check later, Live later", Steps(busy with { Status = "building" }, Log[..1]));
        Assert.Equal("Build done 40, Start done 2, Check now, Live later", Steps(Live with { Status = "deploying", LiveAt = null }, Log[..4]));
        Assert.StartsWith("Move now, Build later", Steps(busy with { Status = "moving", Trigger = "move", BuildStartedAt = null }));
        // Where it failed, and where it was stopped.
        Assert.Equal("Build failed 30", Steps(Failed("build failed: exit 1") with { StartedAt = null, BuildFinishedAt = null, FinishedAt = At(31) }, Log[0], Line(2, 31, "✖ build failed")));
        Assert.Equal("Build done 40, Start done 2, Check failed 15", Steps(Failed("deployment failed: x") with { FinishedAt = At(58) }, Log[..4]));
        Assert.Equal("Build stopped 30", Steps(busy with { Status = "cancelled", FinishedAt = At(31) }, Log[0], Line(2, 31, "Cancelled")));
        // It was live, and what went wrong came after.
        Assert.Equal("Build done 40, Start done 2, Check done 7", Steps(Live with { Status = "failed", StatusDetail = "x" }, Log));
    }

    [Fact]
    public void NotEveryOneHasTheSameSteps()
    {
        // The command before it starts has a step of its own.
        var prepared = Live with { Config = Repo with { Deploy = new(null, null, null, PreDeployCommand: "npm run migrate") }, StartedAt = At(45) };
        Assert.Equal("Build done 37, Pre-Deploy done 7, Start done 1, Check done 4", Steps(prepared, Log[0], Line(2, 38, "Running pre-deploy command: npm run migrate"), Line(3, 45, "Starting 1 container"), Line(4, 46, "Checking /health")));
        // An image is pulled, a cron job is not started, and without a log the server's times do.
        Assert.Equal("Pull done 39, Start done 10", Steps(Live with { Config = Image }));
        // The Procfile's release: line is such a command too, and one that failed did there.
        var released = Live with { Source = Live.Source! with { Release = "rake db:migrate" }, StartedAt = At(45) };
        var ran = Line(2, 38, "Running pre-deploy command from the Procfile: rake db:migrate");
        Assert.Equal("Build done 37, Pre-Deploy done 7, Start done 5", Steps(released, Log[0], ran, Line(3, 45, "Starting 1 container")));
        Assert.Equal("Build done 37, Pre-Deploy failed 6", Steps(released with { Status = "failed", StatusDetail = "pre-deploy command exited with code 1", StartedAt = null, BuildFinishedAt = null, LiveAt = null, FinishedAt = At(44) }, Log[0], ran));
        Assert.Equal("Build done 37, Pre-Deploy done 7, Start done 5", Steps(released with { Source = Live.Source }, Log[0], ran, Line(3, 45, "Starting 1 container")));
        Assert.Contains("Pre-Deploy later", Steps(released with { Status = "building", LiveAt = null, StartedAt = null, BuildFinishedAt = null }, Log[..1]));
        Assert.DoesNotContain("Pre-Deploy", Steps(released, Log));
        var job = new ServiceDeploy("0 4 * * *", null, null);
        Assert.Equal("Build done 39", Steps(Live with { Config = Repo with { Deploy = job }, StartedAt = null, LiveAt = At(40) }));
        // What sends a request is pulled, and a folder sent over it is built.
        Assert.StartsWith("Pull ", Steps(Live with { Config = Request with { Deploy = job }, Source = new() }));
        Assert.StartsWith("Build ", Steps(Live with { Config = Request with { Deploy = job }, Source = new(Upload: "u1") }));
    }

    [Fact]
    public void TheRingStopsWhereItEnded()
    {
        static double? Reach(Deployment one, params DeploymentLine[] lines) => DeployStep.Reach(one, DeployStep.Of(one, lines));
        var early = Reach(Failed("x") with { StartedAt = null, BuildFinishedAt = null, BuildStartedAt = null });
        var build = Reach(Failed("x") with { StartedAt = null, BuildFinishedAt = null }, Log[..1]);
        var check = Reach(Failed("x"), Log[..4]);
        Assert.True(early < build && build < check && check < 1);
        Assert.Equal((1, 1), (Reach(Live), Reach(Live with { Status = "removed" })));
        Assert.Equal((null, 0.5), (Reach(Live with { Status = "building" }), Reach(Live with { Status = "moving", StatusDetail = "1 MB of 2 MB" })));
    }

    /// <summary>The demo's own ones can be read as they are.</summary>
    [Fact]
    public void TheDemosDeployments()
    {
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "demo.json")));
        var lists = file.RootElement.GetProperty("answers").EnumerateObject().Where(one => one.Name.Contains("/deployments?") && one.Name.Contains("/services/")).ToList();
        Assert.NotEmpty(lists);
        foreach (var list in lists)
        {
            var all = JsonSerializer.Deserialize(list.Value.GetProperty("body").GetString()!, Answers.Default.IReadOnlyListDeployment)!;
            Assert.All(all, one => Assert.False(string.IsNullOrWhiteSpace(one.Title(null, all)) || one.CreatedAt == default));
            Assert.Null(DeployProblem.BrokenNow(all));
        }
    }
}
