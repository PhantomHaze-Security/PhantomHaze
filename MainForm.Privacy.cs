using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PhantomHaze;

public partial class MainForm
{
    private readonly PrivacySession _privacySession;
    private readonly TyCoPrivacy _privacy;
    private readonly string _settingsDirectory;
    private PrivacyFeature AllowedSettingsFields => _privacy.Allowed & TyCoPrivacy.SettingsFields;
    private string SettingsFileName => AllowedSettingsFields == TyCoPrivacy.SettingsFields
        ? "settings.json" : $"settings.scope-{(int)AllowedSettingsFields:x}.json";

    // Restricted sessions write a projection in a separate file. This preserves a previous profile's
    // extension manifest and preferences for when those features are allowed again. A save is one atomic
    // rename, including when extension installation commits its manifest. Legacy settings.json is the full projection.
    private IEnumerable<FileInfo> SettingsSources()
    {
        if (AllowedSettingsFields == PrivacyFeature.None || !Directory.Exists(_settingsDirectory)) return [];
        var directory = new DirectoryInfo(_settingsDirectory);
        var full = new FileInfo(Path.Combine(_settingsDirectory, "settings.json"));
        var sources = directory.EnumerateFiles("settings.scope-*.json").Where(file =>
            int.TryParse(Path.GetFileNameWithoutExtension(file.Name)["settings.scope-".Length..],
                NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int scope) &&
            ((PrivacyFeature)scope & AllowedSettingsFields) != 0 && (!full.Exists || file.LastWriteTimeUtc >= full.LastWriteTimeUtc)).ToList();
        if (full.Exists) sources.Add(full);
        return sources.OrderByDescending(file => file.LastWriteTimeUtc).ThenBy(file => file.Name, StringComparer.Ordinal);
    }

    private static PrivacyFeature FeatureForProperty(string name) => name switch
    {
        nameof(AppSettings.Theme) or nameof(AppSettings.CustomThemeColor) or nameof(AppSettings.GradientStartColor) or
        nameof(AppSettings.GradientEndColor) or nameof(AppSettings.GradientDirection) or nameof(AppSettings.TextColorMode) or
        nameof(AppSettings.CustomTextColor) or nameof(AppSettings.TopBarStyle) => PrivacyFeature.Appearance,
        nameof(AppSettings.Extensions) or nameof(AppSettings.ExtensionsEnabled) => PrivacyFeature.Extensions,
        nameof(AppSettings.PersistCookiesAcrossSessions) or nameof(AppSettings.CookieRetentionDays) => PrivacyFeature.Cookies,
        nameof(AppSettings.PersistHistoryAcrossSessions) or nameof(AppSettings.HistoryRetentionDays) => PrivacyFeature.History,
        nameof(AppSettings.ShowFavoritesBar) => PrivacyFeature.Favorites,
        nameof(AppSettings.CustomFontUrl) => PrivacyFeature.Fonts,
        _ => PrivacyFeature.Preferences,
    };

    private AppSettings? ReadPermittedSettings()
    {
        var merged = new JsonObject();
        foreach (FileInfo file in SettingsSources())
        {
            using var stream = File.Open(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var source = JsonNode.Parse(stream) as JsonObject ?? throw new JsonException("Expected a settings object.");
            foreach (var (key, value) in source)
                if (_privacy.Allows(FeatureForProperty(key)) && !merged.ContainsKey(key))
                    merged.Add(key, value?.DeepClone());
        }
        return merged.Count == 0 ? null : merged.Deserialize<AppSettings>();
    }

    private string SerializePermittedSettings(AppSettings settings)
    {
        var data = JsonSerializer.SerializeToNode(settings)!.AsObject();
        foreach (string key in data.Select(pair => pair.Key).ToArray())
            if (!_privacy.Allows(FeatureForProperty(key))) data.Remove(key);
        return data.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private void EnforcePrivacy(AppSettings settings)
    {
        if (!_privacy.Allows(PrivacyFeature.Extensions))
        {
            settings.ExtensionsEnabled = false;
            settings.Extensions.Clear();
        }
        if (!_privacy.Allows(PrivacyFeature.Favorites)) settings.ShowFavoritesBar = false;
        if (!_privacy.Allows(PrivacyFeature.Fonts)) settings.CustomFontUrl = "";
        if (!_privacy.Allows(PrivacyFeature.History)) settings.PersistHistoryAcrossSessions = false;
        if (!_privacy.Allows(PrivacyFeature.Cookies | PrivacyFeature.BrowserFiles)) settings.PersistCookiesAcrossSessions = false;
        if (!_privacy.AllowsProtocol(settings.WebViewProtocol)) settings.WebViewProtocol = _privacy.FallbackProtocol;
    }

    private static Label PrivacyNotice() => new()
    {
        Text = TyCoPrivacy.BlockedMessage, AutoSize = true, Dock = DockStyle.Top,
        ForeColor = Color.Firebrick, BackColor = SystemColors.Control, Padding = new Padding(5),
        Tag = DialogThemeExemptTag, UseMnemonic = false,
    };

    private bool PrivacyBlocked(PrivacyFeature feature)
    {
        if (_privacy.Allows(feature)) return false;
        using var notice = new Form
        {
            Text = "TyCo Privacy Settings", StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
            ShowInTaskbar = false, ClientSize = new Size(425, 120), Padding = new Padding(12), AutoScaleMode = AutoScaleMode.Dpi,
        };
        var close = new Button { Text = "OK", Dock = DockStyle.Bottom, DialogResult = DialogResult.OK };
        notice.Controls.Add(PrivacyNotice());
        notice.Controls.Add(close);
        notice.AcceptButton = close;
        RegisterProtectedAuxiliaryWindow(notice, notice.Text);
        notice.ShowDialog(this);
        return true;
    }

    private void EditPrivacy(Form settingsWindow)
    {
        using var editor = new SetupWindow(_privacy);
        RegisterProtectedAuxiliaryWindow(editor, editor.Text);
        if (editor.ShowDialog(settingsWindow) != DialogResult.OK || editor.SelectedPolicy is not { } selected || selected == _privacy) return;
        try
        {
            _privacySession.BeginChange(selected);
            settingsWindow.DialogResult = DialogResult.Abort;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowCaptureProtectedDialog(() => MessageBox.Show(settingsWindow,
                $"The privacy settings could not be changed. Close any other PhantomHaze windows and try again.\n\n{ex.Message}",
                editor.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning));
        }
    }
}
