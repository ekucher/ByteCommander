using System.Text;
using ByteCommander.Core.ButtonBars;

namespace ByteCommander.Core.Tests;

public sealed class TotalCommanderImportTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("bc-tc-").FullName;

    public void Dispose() => Directory.Delete(root, true);

    void Write(string name, string text, Encoding? encoding = null)
    {
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, encoding ?? new UTF8Encoding(true));
    }

    // Кожен рядок — кнопка: пари «ключ=значення», розділені табуляцією; порожній рядок — порожня кнопка.
    void Bar(string name, params string[] buttons)
    {
        var text = new StringBuilder("[Buttonbar]\r\nButtoncount=" + buttons.Length + "\r\n");
        for (int i = 0; i < buttons.Length; i++)
            foreach (var pair in buttons[i].Split('\t', StringSplitOptions.RemoveEmptyEntries))
                text.Append(pair.Insert(pair.IndexOf('='), (i + 1).ToString()) + "\r\n");
        Write(name, text.ToString());
    }

    List<BarButton> Horizontal(TotalCommanderImportResult result) => result.Set.Find(result.Set.Horizontal)!.Buttons;

    [Fact]
    public void Fields_are_mapped()
    {
        Bar("Default.bar", "button=%I%,5\tcmd=*%P%\\a.exe\tparam=%P%N\tpath=%P%\\\tmenu=Назва");
        Bar("VERTICAL.BAR", "cmd=\"\"%P%\\b c.exe\"\"");

        var result = TotalCommanderImport.Import(root);
        var button = Assert.Single(Horizontal(result));

        Assert.Equal((ButtonKind.Launch, "Назва", @"%P%\a.exe", "%P%N", @"%P%\", "%I%,5", true),
            (button.Kind, button.Title, button.Target, button.Arguments, button.WorkingDirectory, button.Icon, button.RunAsAdmin));
        Assert.Equal("b c", Assert.Single(result.Set.Find(result.Set.Vertical)!.Buttons).Title);
        Assert.Equal(root, result.Set.Variables["commander_path"]);
        Assert.Empty(result.Skipped);
    }

    [Theory]
    [InlineData("utf-16")]
    [InlineData("utf-8")]
    [InlineData("cp1251")]
    public void Encodings_are_detected(string name)
    {
        var encoding = name switch
        {
            "utf-16" => Encoding.Unicode,
            "utf-8" => new UTF8Encoding(true),
            _ => CodePagesEncodingProvider.Instance.GetEncoding(1251)!,
        };
        Write("Default.bar", "[Buttonbar]\r\nButtoncount=1\r\ncmd1=x.exe\r\nmenu1=Привіт\r\n", encoding);

        Assert.Equal("Привіт", Horizontal(TotalCommanderImport.Import(root))[0].Title);
    }

    [Fact]
    public void Separators_are_collapsed_and_internal_commands_skipped()
    {
        Bar("Default.bar", "", "cmd=a.exe", "", "cmd=cm_Exit", "cmd=em_x", "", "cmd=-2", "cmd=540",
            "cmd=LOADSEARCH x", "cmd=OPENBAR y.bar", "cmd=b.exe", "");

        var result = TotalCommanderImport.Import(root);

        Assert.Equal([ButtonKind.Launch, ButtonKind.Separator, ButtonKind.Launch], Horizontal(result).Select(b => b.Kind));
        // П’ять внутрішніх команд і відсутня вертикальна панель.
        Assert.Equal(6, result.Skipped.Count);
    }

    [Fact]
    public void Subbars_are_imported_once_despite_cycles()
    {
        Bar("Default.bar", "cmd=%COMMANDER_PATH%\\install\\bars\\a.bar", "cmd=missing.bar");
        Bar(Path.Combine("Install", "Bars", "a.bar"), "cmd=b.bar", "cmd=%COMMANDER_PATH%\\Default.bar");
        Bar(Path.Combine("Install", "Bars", "b.bar"), "cmd=\"\"%COMMANDER_PATH%\\Install\\Bars\\A.bar\"\"");

        var result = TotalCommanderImport.Import(root);

        Assert.Equal(["Default.bar", @"Install\Bars\a.bar", @"Install\Bars\b.bar"], result.Set.Bars.Select(b => b.Id));
        var button = Assert.Single(Horizontal(result));
        Assert.Equal((ButtonKind.Bar, @"Install\Bars\a.bar", "a"), (button.Kind, button.Target, button.Title));
        Assert.Equal(@"Install\Bars\a.bar", result.Set.Bars[2].Buttons[0].Target);
        Assert.Contains(result.Skipped, s => s.Contains("missing.bar"));
    }

    [Fact]
    public void Folders_and_relative_files_are_recognised()
    {
        Write("tool.exe", "");
        Write(Path.Combine("Icons", "i.dll"), "");
        Bar("Default.bar", "cmd=cd C:\\Temp\\", "cmd=tool.exe -x\tbutton=Icons\\i.dll,3", "cmd=notepad.exe\tbutton=wcmicons.dll",
            "cmd=cd \\\\\\Plugin");

        var buttons = Horizontal(TotalCommanderImport.Import(root));

        Assert.Equal((ButtonKind.Folder, @"C:\Temp\", "Temp"), (buttons[0].Kind, buttons[0].Target, buttons[0].Title));
        Assert.Equal((@"%COMMANDER_PATH%\tool.exe -x", @"%COMMANDER_PATH%\Icons\i.dll,3"), (buttons[1].Target, buttons[1].Icon));
        Assert.Equal(("notepad.exe", "wcmicons.dll"), (buttons[2].Target, buttons[2].Icon));
        Assert.Equal(3, buttons.Count);
    }

    [Theory]
    [InlineData("%L \"%P\" %C1", "%L %C")]
    [InlineData("?", "?")]
    [InlineData("\"@%WL\" \"%UL\"", "%WL %UL")]
    [InlineData("\"%P%O.%E\"", "%O %E")]
    [InlineData("%P%N %T%S %R% %DATE% %$DESKTOP%", "")]
    public void Unsupported_parameters_are_reported(string param, string expected)
    {
        Write(Path.Combine("Plugins", "wdx", "autorun", "autorun.cfg"), "SetEnv /EV R x.exe\r\n");
        Bar("Default.bar", "cmd=x.exe\tparam=" + param);
        Bar("VERTICAL.BAR");

        var result = TotalCommanderImport.Import(root);

        Assert.Equal(param, Horizontal(result)[0].Arguments);
        if (expected.Length == 0) Assert.Empty(result.Skipped);
        else Assert.Contains($"параметр {expected} не", Assert.Single(result.Skipped));
    }

    [Fact]
    public void Variables_come_from_autorun_config()
    {
        Write(Path.Combine("Plugins", "wdx", "autorun", "autorun.cfg"), """
            SetEnv /A /EV PATH ;%COMMANDER_PATH%
            SetEnv /EV P %commander_path%\Programm
            If %SYSINFO_OSARCH% = 64 Then
              SetEnv /EV B 64
            Else
              SetEnv /EV B 32
            EndIf
            If %OTHER% = 1 Then
              SetEnv /EV Z no
            EndIf
            """);
        Bar("Default.bar", "cmd=x.exe\tparam=-s %%P%% %%1");

        var result = TotalCommanderImport.Import(root);

        Assert.Equal(root + @"\Programm", result.Set.Variables["p"]);
        Assert.Equal(Environment.Is64BitOperatingSystem ? "64" : "32", result.Set.Variables["B"]);
        Assert.False(result.Set.Variables.ContainsKey("PATH"));
        Assert.False(result.Set.Variables.ContainsKey("Z"));
        Assert.Equal("-s %P% %%1", Horizontal(result)[0].Arguments);
    }

    [Fact]
    public void User_commands_that_open_a_bar_become_bar_switches()
    {
        var directory = Directory.CreateTempSubdirectory("bc-tc-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "Default.bar"),
                "[Buttonbar]\nButtoncount=2\ncmd1=C:\\x\\ButtonBar eXtended.exe\nparam1=em_bar1>1\ncmd2=em_other\n");
            File.WriteAllText(Path.Combine(directory, "second.bar"), "[Buttonbar]\nButtoncount=1\ncmd1=notepad.exe\n");
            File.WriteAllText(Path.Combine(directory, "Usercmd.ini"),
                "[em_bar1>1__1]\ncmd=openbar %COMMANDER_PATH%\\second.bar\n");

            var result = TotalCommanderImport.Import(directory);

            var button = Assert.Single(result.Set.Find("Default.bar")!.Buttons);
            Assert.Equal(ButtonKind.Bar, button.Kind);
            Assert.Equal("second.bar", button.Target);
            Assert.NotNull(result.Set.Find("second.bar"));
            Assert.Contains(result.Skipped, line => line.Contains("em_other"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
