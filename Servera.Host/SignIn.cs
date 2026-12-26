using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;

namespace Servera.Host;

/// <summary>
/// The task that starts the helper when the person signs in, and again within a minute should it ever end. It is the person's
/// own, and needs no administrator.
/// </summary>
public static class SignIn
{
    /// <summary>
    /// What the Task Scheduler is told. Of its defaults, these would end or slow down a server: three days at most, not on
    /// battery, and a low priority, which everything the task starts gets too. Its restart after a failure is for tasks that do
    /// not start, not for a program that ended (tried): so it starts every minute, which does nothing while the helper runs.
    /// </summary>
    public static string Task(string program, string arguments, string user)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        return new XDocument(new XElement(ns + "Task", new XAttribute("version", "1.2"),
            new XElement(ns + "RegistrationInfo", new XElement(ns + "Description", "Keeps Servera running on this PC")),
            new XElement(ns + "Triggers",
                new XElement(ns + "LogonTrigger", new XElement(ns + "UserId", user)),
                new XElement(ns + "TimeTrigger", new XElement(ns + "Repetition", new XElement(ns + "Interval", "PT1M")), new XElement(ns + "StartBoundary", "2026-01-01T00:00:00"))),
            new XElement(ns + "Principals", new XElement(ns + "Principal", new XAttribute("id", "Author"),
                new XElement(ns + "UserId", user), new XElement(ns + "LogonType", "InteractiveToken"), new XElement(ns + "RunLevel", "LeastPrivilege"))),
            new XElement(ns + "Settings",
                new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(ns + "DisallowStartIfOnBatteries", false),
                new XElement(ns + "StopIfGoingOnBatteries", false),
                new XElement(ns + "ExecutionTimeLimit", "PT0S"),
                new XElement(ns + "Priority", 5)),
            new XElement(ns + "Actions", new XAttribute("Context", "Author"),
                new XElement(ns + "Exec", new XElement(ns + "Command", program), new XElement(ns + "Arguments", arguments))))).ToString();
    }

    /// <summary>Why it could not be, or null.</summary>
    public static string? Add(string name, string program, string arguments)
    {
        var file = Path.GetTempFileName();
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            File.WriteAllText(file, Task(program, arguments, user.Name), Encoding.Unicode);
            return Run("/Create", "/F", "/TN", name, "/XML", file);
        }
        finally { File.Delete(file); }
    }

    public static string? Start(string name) => Run("/Run", "/TN", name);
    public static string? Remove(string name) => Run("/Delete", "/F", "/TN", name);

    private static string? Run(params string[] args)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        var said = process.StandardOutput.ReadToEndAsync();
        var problem = process.StandardError.ReadToEnd().Trim();
        process.WaitForExit();
        return process.ExitCode == 0 ? null : problem.Length > 0 ? problem : said.Result.Trim();
    }
}
