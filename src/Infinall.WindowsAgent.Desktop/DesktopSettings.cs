using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Infinall.WindowsAgent.Desktop;

internal sealed class DesktopSettings
{
    public const string InfinallAppUrl = "https://app.infinall.ai";

    /// <summary>Cartella predefinita per i percorsi relativi; l'agente può usare percorsi assoluti in tutto il PC.</summary>
    public string Workspace { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public string AccessToken { get; set; } = string.Empty;
    public int McpPort { get; set; } = 4876;
    public int PanelPort { get; set; } = 4877;

    // Dominio e credenziali persistono anche dopo spegnimento e riavvio del PC.
    public string NgrokAuthToken { get; set; } = string.Empty;
    public string NgrokDomain { get; set; } = string.Empty;

    /// <summary>Modalita' di sicurezza scelta in Impostazioni: free, prudent, blocked, paused.</summary>
    public string SecurityMode { get; set; } = "free";

    public static string SettingsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "InfinallWindowsAgent");

    public static string SettingsPath => Path.Combine(SettingsDirectory, "desktop-settings.json");

    public string NormalizedNgrokDomain => NormalizeDomain(NgrokDomain);

    public bool NgrokConfigured =>
        !string.IsNullOrWhiteSpace(NgrokAuthToken) &&
        !string.IsNullOrWhiteSpace(NormalizedNgrokDomain);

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
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                DesktopLog.Write("settings", ex);
            }
        }

        settings ??= new DesktopSettings();

        // Il token MCP è fisso: si genera una sola volta e resta uguale dopo riavvii e spegnimenti.
        if (string.IsNullOrWhiteSpace(settings.AccessToken) || settings.AccessToken.Length < 32)
            settings.AccessToken = GenerateToken();

        var legacyWorkspace = @"C:\InfinallWorkspace";
        if (string.IsNullOrWhiteSpace(settings.Workspace) ||
            settings.Workspace.Equals(legacyWorkspace, StringComparison.OrdinalIgnoreCase))
            settings.Workspace = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        settings.NgrokAuthToken = settings.NgrokAuthToken.Trim();
        settings.NgrokDomain = NormalizeDomain(settings.NgrokDomain);

        Directory.CreateDirectory(settings.Workspace);
        settings.Save();
        return settings;
    }

    public void Save()
    {
        Directory.CreateDirectory(SettingsDirectory);
        NgrokAuthToken = NgrokAuthToken.Trim();
        NgrokDomain = NormalizeDomain(NgrokDomain);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        DesktopLog.Write("settings", $"Impostazioni salvate. Dominio ngrok configurato: {!string.IsNullOrWhiteSpace(NgrokDomain)}; porta MCP: {McpPort}.");
    }

    public static string NormalizeDomain(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

        var value = raw.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return uri.Host.Trim().ToLowerInvariant();

        var slash = value.IndexOf('/');
        if (slash >= 0) value = value[..slash];

        return value
            .Replace("https://", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("http://", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Trim()
            .TrimEnd('/')
            .ToLowerInvariant();
    }

    private static string GenerateToken()
    {
        Span<byte> bytes = stackalloc byte[48];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }
}
