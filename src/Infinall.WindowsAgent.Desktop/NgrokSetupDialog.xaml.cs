using System;
using Microsoft.UI.Xaml.Controls;

namespace Infinall.WindowsAgent.Desktop;

internal sealed partial class NgrokSetupDialog : ContentDialog
{
    public string AuthToken => AuthTokenBox.Text.Trim();
    public string Domain => DomainBox.Text.Trim().ToLowerInvariant()
        .Replace("https://", "").Replace("http://", "").TrimEnd('/');

    public NgrokSetupDialog()
    {
        InitializeComponent();
    }

    public void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
    }

    public bool Validate()
    {
        if (string.IsNullOrWhiteSpace(AuthToken))
        {
            ShowError("Incolla l'Authtoken di ngrok nel campo 2.");
            return false;
        }
        if (string.IsNullOrWhiteSpace(Domain) || !Domain.Contains('.'))
        {
            ShowError("Incolla il dominio statico ngrok nel campo 3 (es. abc-def-123.ngrok-free.app).");
            return false;
        }
        return true;
    }
}
