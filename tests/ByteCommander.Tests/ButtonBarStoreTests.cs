using ByteCommander.Core.ButtonBars;
using ByteCommander.Services;

namespace ByteCommander.Tests;

public sealed class ButtonBarStoreTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("bc-bars-").FullName;
    string Program => Directory.CreateDirectory(Path.Combine(root, "app")).FullName;
    string Data => Path.Combine(root, "data");

    public void Dispose() => Directory.Delete(root, true);

    static ButtonBarSet Set(string name) => new() { Bars = [new() { Id = "a", Name = name }] };

    [Fact]
    public void Writable_program_directory_keeps_the_file_next_to_the_program()
    {
        var store = new ButtonBarStore(Program, Data);

        Assert.Null(store.Save(Set("перша")));

        Assert.Equal(Path.Combine(Program, "buttonbars.json"), store.FilePath);
        Assert.Equal("перша", store.Load(out var problem).Bars[0].Name);
        Assert.Null(problem);
    }

    [Fact]
    public void Previous_content_stays_in_bak()
    {
        var store = new ButtonBarStore(Program, Data);
        store.Save(Set("перша"));
        store.Save(Set("друга"));

        Assert.Equal("перша", ButtonBarSet.Parse(File.ReadAllText(store.FilePath + ".bak")).Bars[0].Name);
    }

    [Fact]
    public void Broken_file_is_copied_aside_and_reported()
    {
        var store = new ButtonBarStore(Program, Data);
        File.WriteAllText(store.FilePath, "{ це не json");

        Assert.Empty(store.Load(out var problem).Bars);

        Assert.NotNull(problem);
        Assert.Equal("{ це не json", File.ReadAllText(store.FilePath + ".broken"));
    }

    [Fact]
    public void Newer_version_is_never_overwritten()
    {
        var store = new ButtonBarStore(Program, Data);
        File.WriteAllText(store.FilePath, "{\"SchemaVersion\":99}");

        store.Load(out var problem);

        Assert.NotNull(problem);
        Assert.NotNull(store.Save(Set("x")));
        Assert.Equal("{\"SchemaVersion\":99}", File.ReadAllText(store.FilePath));
    }
}
