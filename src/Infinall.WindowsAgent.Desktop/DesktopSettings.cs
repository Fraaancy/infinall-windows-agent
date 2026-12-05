using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Infinall.WindowsAgent.Desktop;

internal sealed class DesktopSettings
{
    public const string InfinallAppUrl = "https://app.infinall.ai";

    public string Workspace { get; set; } = @"C:\InfinallWorkspace";
    public string AccessToken { get; set; } = string.Empty;
    public int McpPort { get; set; } = 4876;
    public int PanelPort { get; set; } = 4877;

    public static string SettingsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "InfinallWindowsAgent");

    public static string SettingsPath => Path.Combine(SettingsDirectory, "desktop-settings.json");

    public static DesktopSettings LoadOrCreate()
    {
        Directory.CreateDirectory(SettingsDirectory);

        DesktopSettings? settings = null;
        if (File.Exists(SettingsPath))
        {
            try
            {
                settings = JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(SettingsPath));
            }
            catch (JsonException)
            {
                // Una configurazione corrotta viene rigenerata con valori sicuri.
            }
        }

        settings ??= new DesktopSettings();
        if (string.IsNullOrWhiteSpace(settings.AccessToken) || settings.AccessToken.Length < 32)
            settings.AccessToken = GenerateToken();

        if (string.IsNullOrWhiteSpace(settings.Workspace))
            settings.Workspace = @"C:\InfinallWorkspace";

        Directory.CreateDirectory(settings.Workspace);
        settings.Save();
        return settings;
    }

    public void Save()
    {
        Directory.CreateDirectory(SettingsDirectory);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static string GenerateToken()
    {
        Span<byte> bytes = stackalloc byte[48];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }
}
