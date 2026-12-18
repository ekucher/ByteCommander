using ByteCommander.Core.ButtonBars;

namespace ByteCommander.Core.Tests;

public sealed class ButtonCommandTests
{
    static readonly ButtonBarSet Set = new()
    {
        Variables = new(StringComparer.OrdinalIgnoreCase) { ["P"] = @"F:\Programm", ["N"] = @"F:\nircmd.exe" },
    };
    static readonly PanelContext Panel = new(@"C:\dir", "a.txt", ["a.txt", "b c.txt"], @"D:\my docs");

    static LaunchRequest Build(string target, string arguments = "", IReadOnlyList<string>? dropped = null) =>
        ButtonCommand.Build(new BarButton { Target = target, Arguments = arguments }, Set, Panel, dropped,
            name => name == "WINDIR" ? @"C:\Windows" : null,
            path => path is @"F:\Programm\Button Bar.exe" or @"F:\nircmd.exe");

    [Theory]
    [InlineData("%N", "a.txt")]
    [InlineData("%P%N", @"C:\dir\a.txt")]
    [InlineData("\"%P%N\"", "\"C:\\dir\\a.txt\"")]
    [InlineData("%T", "\"D:\\my docs\\\\\"")]
    [InlineData("%S", "a.txt \"b c.txt\"")]
    [InlineData("%P%S", "C:\\dir\\a.txt \"C:\\dir\\b c.txt\"")]
    [InlineData(@"%P%\sub %WINDIR% %NOPE%", @"F:\Programm\sub C:\Windows %NOPE%")]
    public void Arguments_are_expanded(string arguments, string expected) =>
        Assert.Equal(expected, Build("x.exe", arguments).Arguments);

    [Fact]
    public void Unquoted_program_with_spaces_is_kept_whole() =>
        Assert.Equal(@"F:\Programm\Button Bar.exe", Build(@"%P%\Button Bar.exe").FileName);

    [Fact]
    public void Wrapper_variable_splits_into_program_and_arguments()
    {
        var request = Build("%N% execmd start x", "%N");

        Assert.Equal(@"F:\nircmd.exe", request.FileName);
        Assert.Equal("execmd start x a.txt", request.Arguments);
    }

    [Fact]
    public void Doubled_quotes_are_removed() =>
        Assert.Equal(@"C:\a b\x.exe", Build("\"\"C:\\a b\\x.exe\"\"").FileName);

    [Theory]
    [InlineData("", "\"C:\\x y\\f\"")]
    [InlineData("-o", "-o \"C:\\x y\\f\"")]
    [InlineData("%P%N", "\"C:\\x y\\f\"")]
    public void Dropped_files_are_passed(string arguments, string expected) =>
        Assert.Equal(expected, Build("x.exe", arguments, [@"C:\x y\f"]).Arguments);

    static string Arguments(PanelContext panel, string arguments, IReadOnlyList<string>? dropped = null) =>
        ButtonCommand.Build(new BarButton { Target = "x.bat", Arguments = arguments }, Set, panel, dropped,
            name => name == "WINDIR" ? @"C:\Windows" : null, _ => false).Arguments;

    // Метасимволи cmd в іменах файлів мають опинитися всередині лапок, інакше .bat чи cmd /c виконає решту як команду.
    [Theory]
    [InlineData("%N", "\"a&calc\"")]
    [InlineData("%S", "\"x^y\" \"p|q\" \"m<n>o\"")]
    [InlineData("%P%N", "\"C:\\a&b\\a&calc\"")]
    [InlineData("%P%S", "\"C:\\a&b\\x^y\" \"C:\\a&b\\p|q\" \"C:\\a&b\\m<n>o\"")]
    [InlineData("%T", "\"D:\\(x)\\\\\"")]
    public void Names_with_shell_metacharacters_are_quoted(string arguments, string expected) =>
        Assert.Equal(expected, Arguments(new(@"C:\a&b", "a&calc", ["x^y", "p|q", "m<n>o"], @"D:\(x)"), arguments));

    // Лапки користувача вже відкриті: друга пара лапок закрила б їх і випустила & назовні.
    [Theory]
    [InlineData("\"%P%N\"", "\"C:\\dir\\b c&calc\"")]
    [InlineData("\"%N\"", "\"b c&calc\"")]
    [InlineData("\"%S\"", "\"b c&calc\"")]
    public void Placeholders_inside_user_quotes_get_no_extra_quotes(string arguments, string expected) =>
        Assert.Equal(expected, Arguments(new(@"C:\dir", "b c&calc", ["b c&calc"], @"D:\"), arguments));

    // «"%P"» — кінцевий \ перед лапкою користувача інакше екранує її для CommandLineToArgvW.
    [Fact]
    public void Directory_inside_user_quotes_keeps_closing_quote() =>
        Assert.Equal("\"C:\\dir\\\\\" \"D:\\my docs\\\\\"", Build("x.exe", "\"%P\" \"%T\"").Arguments);

    [Fact]
    public void Directory_with_spaces_and_name_form_one_path() =>
        Assert.Equal("\"D:\\my docs\\a.txt\"", Build("x.exe", "%T%N").Arguments);

    // Перетягнуті файли — дані, а не шаблон: %WINDIR% у їхніх іменах не розгортається.
    [Fact]
    public void Dropped_files_are_not_expanded() =>
        Assert.Equal("-o \"C:\\%WINDIR%\\%P%.txt\"", Build("x.exe", "-o", [@"C:\%WINDIR%\%P%.txt"]).Arguments);

    [Fact]
    public void Working_directory_defaults_to_the_active_panel() =>
        Assert.Equal(@"C:\dir", Build("x.exe").WorkingDirectory);

    [Fact]
    public void Set_round_trips_and_refuses_newer_version()
    {
        var set = new ButtonBarSet { Bars = [new() { Id = "Main", Buttons = [new() { Kind = ButtonKind.Folder, Target = @"C:\" }] }] };

        Assert.Equal(ButtonKind.Folder, ButtonBarSet.Parse(set.ToJson()).Find("main")!.Buttons[0].Kind);
        Assert.Throws<NotSupportedException>(() => ButtonBarSet.Parse("{\"SchemaVersion\":99}"));
    }
}
