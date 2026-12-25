using System.Text.Json;

namespace Servera.Core.Tests;

/// <summary>The cases every Servera app and the server answer alike.</summary>
internal static class Shared
{
    public static JsonElement Vectors { get; } = Read("vectors.json");
    public static JsonElement Words { get; } = Read("words.json");

    private static JsonElement Read(string name) => JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name))).RootElement;

    /// <summary>The members of an object, of which there must be some.</summary>
    public static List<JsonProperty> Cases(this JsonElement of, string name)
    {
        var cases = of.GetProperty(name).EnumerateObject().ToList();
        Assert.NotEmpty(cases);
        return cases;
    }
}
