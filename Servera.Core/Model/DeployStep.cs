using System.Text.RegularExpressions;

namespace Servera.Core.Model;

public enum StepKind { Move, Build, Prepare, Start, Check, Live }

public enum StepState { Done, Now, Later, Failed, Held, Stopped }

/// <summary>A part of a deployment.</summary>
/// <param name="Took">How long, once it is over.</param>
/// <param name="Seq">Its first line in the log.</param>
public sealed partial record DeployStep(StepKind Kind, string Label, StepState State, TimeSpan? Took = null, long? Seq = null)
{
    private sealed record Part(StepKind Kind, string Label, DateTimeOffset? From, DateTimeOffset? To, long? Seq);

    /// <summary>
    /// The steps and how long each took. The server records when it was built, started and live; what lies between (the command
    /// before it starts, the check) is where the log says it began. While it is under way the steps to come are there too; once
    /// it is over, only those it took.
    /// </summary>
    public static IReadOnlyList<DeployStep> Of(Deployment one, IReadOnlyList<DeploymentLine> lines)
    {
        DeploymentLine? First(DateTimeOffset? from, Func<DeploymentLine, bool> fits) => from is { } since ? lines.FirstOrDefault(line => line.Ts >= since && fits(line)) : null;
        static bool Says(DeploymentLine line, string words) => line.Line.StartsWith(words, StringComparison.Ordinal);
        var over = one.InProgress ? null : one.LiveAt ?? one.FinishedAt ?? one.UpdatedAt;

        // The build ends at the deploy's first words; the lines a deployment ends with are not among them.
        var next = First(one.BuildStartedAt, line => line.Stream == "deploy" && !Says(line, "✖") && !Says(line, "Cancelled") && !Says(line, "Superseded"));
        var prepare = First(one.BuildStartedAt, line => Prepares().IsMatch(line.Line));
        var check = First(one.StartedAt, line => Says(line, "Checking "));
        var start = prepare == null ? next : First(prepare.Ts, line => line.Stream == "deploy" && Says(line, "Starting "));
        var built = next?.Ts ?? (one.StartedAt != null || one.LiveAt != null ? one.BuildFinishedAt : null);

        var all = new List<Part>();
        if (one is { Trigger: "move", Status: "moving" }) all.Add(new(StepKind.Move, "Move", one.CreatedAt, null, lines.FirstOrDefault()?.Seq));
        all.Add(new(StepKind.Build, one.Fetched ? "Pull" : "Build", one.BuildStartedAt, built, one.BuildStartedAt == null ? null : lines.FirstOrDefault()?.Seq));
        // Its settings have such a command, or its Procfile has.
        if (prepare != null || over == null && (!string.IsNullOrEmpty(one.Config?.Deploy?.PreDeployCommand) || !string.IsNullOrEmpty(one.Source?.Release)))
        {
            all.Add(new(StepKind.Prepare, "Pre-Deploy", prepare?.Ts, start?.Ts ?? one.StartedAt, prepare?.Seq));
        }
        if (string.IsNullOrEmpty(one.Config?.Deploy?.CronSchedule))
        {
            all.Add(new(StepKind.Start, "Start", prepare == null ? built : start?.Ts ?? one.StartedAt, check?.Ts ?? one.LiveAt, start?.Seq));
            all.Add(new(StepKind.Check, "Check", check?.Ts, one.LiveAt, check?.Seq));
        }
        // The step it is in, or where it ended: the last one that began.
        var last = all.LastOrDefault(part => part.From != null)?.Kind;
        if (!one.InProgress)
        {
            var end = DeployProblem.HeldFor(one.StatusDetail) != null ? StepState.Held : one.Status switch { "failed" => StepState.Failed, "cancelled" => StepState.Stopped, _ => StepState.Done };
            return [.. all.Where(part => part.From != null).Select(part =>
                new DeployStep(part.Kind, part.Label, part.Kind == last && one.LiveAt == null ? end : StepState.Done, Between(part.From!.Value, part.To ?? over ?? part.From.Value), part.Seq))];
        }
        return
        [
            .. all.Select(part => part.From is not { } from ? new DeployStep(part.Kind, part.Label, StepState.Later, Seq: part.Seq)
                : part.Kind == last ? new(part.Kind, part.Label, StepState.Now, Seq: part.Seq)
                : new(part.Kind, part.Label, StepState.Done, Between(from, part.To ?? from), part.Seq)),
            new(StepKind.Live, "Live", StepState.Later),
        ];

        static TimeSpan Between(DateTimeOffset from, DateTimeOffset to) => to > from ? to - from : TimeSpan.Zero;
    }

    /// <summary>
    /// How far around its ring is, 0 to 1; null while there is no end in sight. One that ended before it was live stopped where
    /// it was.
    /// </summary>
    public static double? Reach(Deployment one, IReadOnlyList<DeployStep> steps)
    {
        if (one.InProgress) return one.Status == "moving" ? one.Moved : null;
        if (DeployProblem.Of(one) == null && (one.Status == "active" || one.WasLive)) return 1;
        return steps.LastOrDefault()?.Kind switch { StepKind.Check => 0.8, StepKind.Start => 0.6, StepKind.Prepare => 0.5, StepKind.Build => 0.35, _ => 0.12 };
    }

    [GeneratedRegex("^Running pre-deploy command( from the Procfile)?: ")]
    private static partial Regex Prepares();
}
