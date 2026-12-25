using System.Globalization;
using System.Text.Json;
using Servera.Core.Folder;

namespace Servera.Core.Tests;

/// <summary>The server's own cases of what a folder leaves behind (<c>shared/vectors.json</c>).</summary>
public class FolderRulesTests
{
    private static string Raw(FolderWhy? why) => why?.ToString().ToLowerInvariant() ?? "";

    [Fact]
    public void KnowsEveryKindOfCase() =>
        Assert.Equal(["beside", "env", "files", "folders", "ignore", "keys", "starts", "values"], Shared.Vectors.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));

    /// <summary>In Turkish a small I has no dot, which must not make a secret of a file or let one go.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("tr-TR")]
    public void LeavesTheSameBehind(string culture)
    {
        CultureInfo.CurrentCulture = new(culture);
        foreach (var one in Shared.Vectors.Cases("files")) Assert.Equal((one.Name, one.Value.GetString()), (one.Name, Raw(FolderRules.OfFile(one.Name))));
        foreach (var one in Shared.Vectors.Cases("folders")) Assert.Equal((one.Name, one.Value.GetString()), (one.Name, Raw(FolderRules.OfFolder(one.Name))));
        foreach (var one in Shared.Vectors.GetProperty("beside").EnumerateArray())
        {
            var files = one.GetProperty("files").EnumerateArray().Select(f => f.GetString()!);
            Assert.Equal((one.ToString(), one.GetProperty("why").GetString()), (one.ToString(), Raw(FolderRules.OfFolder(one.GetProperty("folder").GetString()!, files))));
        }
        Assert.Equal(FolderWhy.Secret, FolderRules.OfFile("ID_RSA"));
        Assert.Equal(FolderWhy.Secret, FolderRules.OfFile("PROD.TFVARS"));
    }

    [Fact]
    public void KnowsAKey()
    {
        foreach (var one in Shared.Vectors.Cases("keys")) Assert.Equal((one.Name, one.Value.GetBoolean()), (one.Name, FolderRules.HoldsKey(one.Name)));
        foreach (var one in Shared.Vectors.Cases("starts")) Assert.Equal((one.Name, one.Value.GetBoolean()), (one.Name, FolderRules.StartsAsKey(one.Name)));
    }

    [Fact]
    public void ReadsAndNamesAnEnv()
    {
        foreach (var one in Shared.Vectors.Cases("env")) Assert.Equal(one.Value.GetString(), FolderEnv.NamesOnly(one.Name));
        foreach (var one in Shared.Vectors.GetProperty("values").EnumerateArray())
            Assert.Equal(one.GetProperty("is").Deserialize<SortedDictionary<string, string>>(), new SortedDictionary<string, string>(FolderEnv.Read(one.GetProperty("env").GetString()!).ToDictionary()));
        Assert.Equal(
            "DATABASE_CONNECTION=postgres://\nDB_CONNECTION=[kept]\nDB_ENGINE=django.db.backends.postgresql\nDB_CLIENT=better-sqlite3\n",
            FolderEnv.NamesOnly("DATABASE_CONNECTION=postgres://u:p@db.example.com/shop\nDB_CONNECTION=mysql:host=db;password=x\nDB_ENGINE=django.db.backends.postgresql\nDB_CLIENT=better-sqlite3\n"));
        Assert.Equal(
            [("A", "x\ny"), ("B", "a#b"), ("C", "a#b"), ("KEY", "-----BEGIN\nabc==\n-----END"), ("D", "1"), ("E", "")],
            FolderEnv.Read("A=\"x\\ny\" # note\nB='a#b'\nC=a#b # note\nKEY=\"-----BEGIN\nabc==\n-----END\"\nexport D = 1 \nE=\n"));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void IgnoresAsGitDoes(string newline)
    {
        foreach (var one in Shared.Vectors.GetProperty("ignore").EnumerateArray())
        {
            var ignore = new FolderIgnore();
            foreach (var file in one.Cases("files").OrderBy(f => f.Name.Length))
                ignore.Add(file.Name == ".gitignore" ? "" : file.Name[..^"/.gitignore".Length], file.Value.GetString()!.Replace("\n", newline));
            foreach (var path in one.Cases("paths"))
            {
                var parts = path.Name.Split('/');
                var ignored = Enumerable.Range(1, parts.Length).Any(n => ignore.Has(string.Join('/', parts[..n]), dir: n < parts.Length));
                Assert.Equal((path.Name, one.GetProperty("files").ToString(), path.Value.GetBoolean()), (path.Name, one.GetProperty("files").ToString(), ignored));
            }
        }
    }

    [Fact]
    public void IgnoresANameWhoseAccentIsALetterOfItsOwn()
    {
        // As a Mac may write it; the names of the files are in NFC by then.
        var ignore = new FolderIgnore();
        ignore.Add("", "cafe\u0301.txt\ncafe\u0301-*.log\n");
        Assert.True(ignore.Has("caf\u00E9.txt", dir: false));
        Assert.True(ignore.Has("caf\u00E9-1.log", dir: false));
    }

    /// <summary>Git on Windows would never have shown these, so the person counts on them staying.</summary>
    [Fact]
    public void KeepsBackInEitherCaseAndTakesBackOnlyAsWritten()
    {
        var ignore = new FolderIgnore();
        ignore.Add("", "/Secrets.json\nPrivate/\n*.PEM\nDump-?.sql\nx[!a]\n*.md\n!README.md\n");
        foreach (var path in (string[])["secrets.json", "Secrets.json", "a/key.pem", "dump-1.SQL", "xA", "readme.md"]) Assert.True(ignore.Has(path, dir: false), path);
        Assert.True(ignore.Has("web/private", dir: true));
        foreach (var path in (string[])["README.md", "xa", "a/secrets.json", "private"]) Assert.False(ignore.Has(path, dir: false), path);
    }

    [Fact]
    public void ANameOfDotsIsAFileLikeAnyOther()
    {
        Assert.Null(FolderRules.OfFile("..."));
        Assert.Null(FolderRules.OfFile(" "));
        Assert.Null(FolderRules.OfFile("a/..."));
    }

    [Theory]
    [InlineData("x[!b]c")]
    [InlineData("x[^b]c")]
    [InlineData("/x[+-9a]c")]
    public void AClassIsNeverASlash(string line)
    {
        var ignore = new FolderIgnore();
        ignore.Add("", line);
        Assert.True(ignore.Has("xac", dir: false));
        Assert.False(ignore.Has("xbc", dir: false));
        Assert.False(ignore.Has("x/c", dir: false));
    }

    [Theory]
    [InlineData("*.[[:digit:]]", "dump.1", "dump.a")]
    [InlineData("x[!]a]", "xb", "x]")]
    [InlineData(@"x[\]]y", "x]y", @"x\y")]
    [InlineData("x[]-a]", "x^", "xb")]
    [InlineData("x[z-ab]", "xb", "xy")]
    public void ReadsAClassAsGitDoes(string line, string ignored, string kept)
    {
        var ignore = new FolderIgnore();
        ignore.Add("", line);
        Assert.True(ignore.Has(ignored, dir: false));
        Assert.False(ignore.Has(kept, dir: false));
    }

    [Theory]
    [InlineData("Password=abc;Data Source=shop.db", "[kept]")]
    [InlineData("file:shop.db;Password=abc", "[kept]")]
    [InlineData("sqlite:///shop.db;Password=abc", "sqlite://")]
    [InlineData("host=db user=shop password=abc dbname=shop.db", "[kept]")]
    [InlineData("\"abc\nshop.db\"", "[kept]")]
    [InlineData("./data/shop.db", "./data/shop.db")]
    [InlineData("file:./My App/dev.db", "file:./My App/dev.db")]
    public void AConnectionStringIsNoPath(string value, string told) =>
        Assert.Equal($"CONNECTION={told}\n", FolderEnv.NamesOnly($"CONNECTION={value}\n"));
}
