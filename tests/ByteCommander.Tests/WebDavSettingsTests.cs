using System.Text.Json;
using ByteCommander.Core.Vfs;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>WebDAV-профілі не повинні ламати читання налаштувань старішою версією (ADR-0025).</summary>
public sealed class WebDavSettingsTests
{
    [Fact]
    public void WebDav_profiles_are_stored_apart_and_read_back_together()
    {
        var settings = new AppSettings();
        settings.Connections.Add(new() { Name = "ssh", Protocol = RemoteProtocol.Sftp, Host = "a" });
        settings.Connections.Add(new() { Name = "cloud", Protocol = RemoteProtocol.WebDavs, Host = "b", Port = 443 });

        var json = JsonSerializer.Serialize(settings);
        using var document = JsonDocument.Parse(json);

        string Names(string list) => string.Join(",", document.RootElement.GetProperty(list).EnumerateArray()
            .Select(e => e.GetProperty("Name").GetString()));
        Assert.Equal(("ssh", "cloud"), (Names("Connections"), Names("WebDavConnections")));
        Assert.Equal(["ssh", "cloud"], JsonSerializer.Deserialize<AppSettings>(json)!.Connections.Select(p => p.Name));
    }
}
