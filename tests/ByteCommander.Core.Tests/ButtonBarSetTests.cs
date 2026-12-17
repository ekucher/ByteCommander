using System.Text.Json;
using ByteCommander.Core.ButtonBars;

namespace ByteCommander.Core.Tests;

public sealed class ButtonBarSetTests
{
    [Theory]
    [InlineData("{\"Bars\":[null]}")]
    [InlineData("{\"Bars\":[{\"Id\":\"a\",\"Buttons\":null}]}")]
    [InlineData("{\"Bars\":[{\"Id\":\"a\",\"Buttons\":[{\"Title\":null}]}]}")]
    [InlineData("{\"Horizontal\":null}")]
    public void Missing_values_are_reported_as_broken_json(string json) =>
        Assert.Throws<JsonException>(() => ButtonBarSet.Parse(json));
}
