namespace Servera.Core.Tests;

public class FormatTests
{
    [Fact]
    public void WritesNumbersAsTheOtherAppsDo()
    {
        var format = Shared.Words.GetProperty("format");
        foreach (var one in format.GetProperty("bytes").EnumerateArray()) Assert.Equal(one.GetProperty("text").GetString(), Format.Bytes(one.GetProperty("bytes").GetInt64()));
        foreach (var one in format.GetProperty("count").EnumerateArray()) Assert.Equal(one.GetProperty("text").GetString(), Format.Count(one.GetProperty("value").GetInt64()));
    }
}
