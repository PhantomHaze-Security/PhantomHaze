using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace PhantomHaze;

[Flags]
internal enum PrivacyFeature
{
    None = 0,
    Preferences = 1,
    Appearance = 1 << 1,
    Users = 1 << 2,
    Logs = 1 << 3,
    MasterLog = 1 << 4,
    History = 1 << 5,
    Cookies = 1 << 6,
    Favorites = 1 << 7,
    BrowserFiles = 1 << 8,
    Fonts = 1 << 9,
    Extensions = 1 << 10,
    Backups = 1 << 11,
    HazeGate = 1 << 12,
    CloudExtensions = 1 << 13,
    All = (1 << 14) - 1,
}

internal enum PrivacyMode { Cloud, Compatibility, Lite, Core, Custom }

internal sealed record TyCoPrivacy(PrivacyMode Mode, PrivacyFeature Custom)
{
    internal const string BlockedMessage = "This setting has been disabled by TyCo Privacy Settings, change these settings to enable this feature";
    internal const PrivacyFeature Essential = PrivacyFeature.Appearance | PrivacyFeature.Users | PrivacyFeature.Logs | PrivacyFeature.MasterLog;
    internal const PrivacyFeature SettingsFields = PrivacyFeature.Preferences | PrivacyFeature.Appearance | PrivacyFeature.History |
        PrivacyFeature.Cookies | PrivacyFeature.Favorites | PrivacyFeature.Fonts | PrivacyFeature.Extensions;

    internal static readonly (PrivacyFeature Feature, string Label)[] Options =
    [
        (PrivacyFeature.Preferences, "General settings and update checks"),
        (PrivacyFeature.Appearance, "Look, colours and top bar"),
        (PrivacyFeature.Users, "Users, profiles and PINs"),
        (PrivacyFeature.Logs, "Activity logs"),
        (PrivacyFeature.MasterLog, "Master Log archives"),
        (PrivacyFeature.History, "Browsing history"),
        (PrivacyFeature.Cookies, "Saved WebView2 sign-ins"),
        (PrivacyFeature.Favorites, "Favourites"),
        (PrivacyFeature.BrowserFiles, "Temporary browser files"),
        (PrivacyFeature.Fonts, "Downloaded fonts"),
        (PrivacyFeature.Extensions, "Installed extensions"),
        (PrivacyFeature.Backups, "Settings backups"),
        (PrivacyFeature.HazeGate, "HazeGate and usage limits"),
        (PrivacyFeature.CloudExtensions, "Cloud-based extension features"),
    ];

    [JsonIgnore]
    public PrivacyFeature Allowed => Mode switch
    {
        PrivacyMode.Cloud => PrivacyFeature.All,
        PrivacyMode.Compatibility => PrivacyFeature.All & ~(PrivacyFeature.HazeGate | PrivacyFeature.CloudExtensions),
        PrivacyMode.Lite => Essential,
        PrivacyMode.Custom => Custom & PrivacyFeature.All,
        _ => PrivacyFeature.None,
    };

    public bool Allows(PrivacyFeature feature) => (Allowed & feature) == feature;

    public bool AllowsProtocol(string id)
    {
        if (id.Equals(WebProtocolCatalog.HazeGateId, StringComparison.OrdinalIgnoreCase)) return Allows(PrivacyFeature.HazeGate);
        if (id.Equals(WebProtocolCatalog.WebView2Id, StringComparison.OrdinalIgnoreCase) ||
            id.Equals(WebProtocolCatalog.LegacyId, StringComparison.OrdinalIgnoreCase)) return Allows(PrivacyFeature.BrowserFiles);
        return id.Equals(WebProtocolCatalog.HtmlRendererId, StringComparison.OrdinalIgnoreCase) || Allows(PrivacyFeature.Extensions);
    }

    public string FallbackProtocol => Allows(PrivacyFeature.BrowserFiles) ? WebProtocolCatalog.WebView2Id : WebProtocolCatalog.HtmlRendererId;

    public bool AllowsExtension(PhantomExtensionDefinition extension)
    {
        if (!Allows(PrivacyFeature.Extensions)) return false;
        if (!Allows(PrivacyFeature.BrowserFiles) && (extension.Ui.HasUi || extension.Pages.Count != 0 ||
            extension.Protocols.Any(p => p.Engine != PhantomExtensionProtocolEngine.HtmlRenderer))) return false;
        if (Allows(PrivacyFeature.CloudExtensions)) return true;

        return !extension.RequiresCloudAccess;
    }

    internal static PrivacyFeature FeatureForProperty(string name) => name switch
    {
        "Theme" or "CustomThemeColor" or "GradientStartColor" or "GradientEndColor" or "GradientDirection" or
        "TextColorMode" or "CustomTextColor" or "TopBarStyle" or "AccessibilityFontName" or
        "AccessibilityFontSize" or "AccessibilityHighContrast" or "AccessibilityLargerControls" =>
            PrivacyFeature.Appearance,
        "Extensions" or "ExtensionsEnabled" => PrivacyFeature.Extensions,
        "PersistCookiesAcrossSessions" or "CookieRetentionDays" => PrivacyFeature.Cookies,
        "PersistHistoryAcrossSessions" or "HistoryRetentionDays" => PrivacyFeature.History,
        "ShowFavoritesBar" => PrivacyFeature.Favorites,
        "CustomFontUrl" => PrivacyFeature.Fonts,
        _ => PrivacyFeature.Preferences,
    };

    public void PurgeDisallowedData(string root)
    {
        foreach (string directory in DataDirectories(root))
        {
            DeleteIfDisallowed(directory, "history.json", PrivacyFeature.History);
            DeleteIfDisallowed(directory, "favorites.json", PrivacyFeature.Favorites);
            DeleteIfDisallowed(directory, "cookies.dat", PrivacyFeature.Cookies);
            DeleteIfDisallowed(directory, "update-reminder.json", PrivacyFeature.Preferences);
            SanitizeSettings(directory);
            if (!Allows(PrivacyFeature.Fonts)) DeleteDirectory(Path.Combine(directory, "fonts"));
            if (!Allows(PrivacyFeature.Extensions)) DeleteDirectory(Path.Combine(directory, "extensions"));
            else if (!Allows(PrivacyFeature.CloudExtensions)) DeleteBlockedExtensionFiles(Path.Combine(directory, "extensions"));
        }

        if (!Allows(PrivacyFeature.Logs)) DeleteDirectory(Path.Combine(root, "logs"));
        if (!Allows(PrivacyFeature.HazeGate)) DeleteFile(Path.Combine(root, "hazegate-usage.json"));
        if (!Allows(PrivacyFeature.Users)) DeleteDirectory(Path.Combine(root, "profiles"));
        if (!Allows(PrivacyFeature.BrowserFiles))
            DeleteDirectory(Path.Combine(Path.GetTempPath(), "PhantomHaze", "webview-session"));
    }

    private IEnumerable<string> DataDirectories(string root)
    {
        yield return root;
        string unprofiled = Path.Combine(root, "unprofiled");
        if (Directory.Exists(unprofiled)) yield return unprofiled;
        string profiles = Path.Combine(root, "profiles");
        if (!Directory.Exists(profiles)) yield break;
        foreach (string profile in Directory.EnumerateDirectories(profiles)) yield return profile;
    }

    private void DeleteIfDisallowed(string directory, string fileName, PrivacyFeature feature)
    {
        if (!Allows(feature)) DeleteFile(Path.Combine(directory, fileName));
    }

    private void SanitizeSettings(string directory)
    {
        if (!Directory.Exists(directory)) return;
        foreach (string path in Directory.EnumerateFiles(directory, "settings*.json*"))
        {
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
                !path.Contains(".json.unreadable-", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                JsonObject? data = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
                if (data is null)
                {
                    DeleteFile(path);
                    continue;
                }

                foreach (string key in data.Select(pair => pair.Key).ToArray())
                    if (!Allows(FeatureForProperty(key))) data.Remove(key);
                SanitizeExtensions(directory, data);
                if (data.Count == 0) DeleteFile(path);
                else WriteFile(path, data.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                DeleteFile(path);
            }
        }
    }

    private void SanitizeExtensions(string directory, JsonObject data)
    {
        if (!data.TryGetPropertyValue("Extensions", out JsonNode? node) || node is not JsonArray entries)
        {
            return;
        }
        string extensionDirectory = Path.Combine(directory, "extensions");
        for (int index = entries.Count - 1; index >= 0; index--)
        {
            JsonNode? fileNameNode = (entries[index] as JsonObject)?["FileName"];
            if (fileNameNode?.GetValueKind() != JsonValueKind.String ||
                fileNameNode.GetValue<string>() is not string fileName ||
                !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
                !fileName.EndsWith(".phext", StringComparison.OrdinalIgnoreCase))
            {
                entries.RemoveAt(index);
                continue;
            }

            try
            {
                string source = File.ReadAllText(Path.Combine(extensionDirectory, fileName));
                PhantomExtensionDefinition definition = PhextParser.Parse(source, fileName);
                if (!AllowsExtension(definition)) throw new InvalidDataException("Extension is blocked by privacy settings.");
            }
            catch (PhextParseException)
            {
                continue;
            }
            catch (IOException) when (!File.Exists(Path.Combine(extensionDirectory, fileName)))
            {
                continue;
            }
            catch (InvalidDataException)
            {
                entries.RemoveAt(index);
                DeleteFile(Path.Combine(extensionDirectory, fileName));
            }
        }
    }

    private void DeleteBlockedExtensionFiles(string directory)
    {
        if (!Directory.Exists(directory)) return;
        foreach (string path in Directory.EnumerateFiles(directory, "*.phext"))
        {
            try
            {
                PhantomExtensionDefinition definition = PhextParser.Parse(File.ReadAllText(path), Path.GetFileName(path));
                if (!AllowsExtension(definition)) DeleteFile(path);
            }
            catch (PhextParseException)
            {
                // Broken extensions are normal stored extension data and can still be uninstalled manually.
            }
            catch (IOException) when (!File.Exists(path))
            {
                // Removed while another settings projection was being checked.
            }
        }
    }

    private static void WriteFile(string path, string contents)
    {
        string temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, contents);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            DeleteFile(temp);
        }
    }

    private static void DeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"PhantomHaze could not delete stored data at '{path}'. Close other programs using it and try again.", ex);
        }
    }

    private static void DeleteDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        try { Directory.Delete(path, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"PhantomHaze could not delete stored data at '{path}'. Close other programs using it and try again.", ex);
        }
    }
}

// The policy file doubles as the setup-complete marker. Each running process holds it open for reading.
// A policy change reserves exclusive access until the old browser and its profile have finished closing.
internal sealed class PrivacySession : IDisposable
{
    private readonly string _root;
    private readonly string _path;
    private readonly Mutex _gate;
    private FileStream? _lease;
    private bool _ownsGate;
    private TyCoPrivacy? _pending;
    public TyCoPrivacy Policy { get; private set; } = new(PrivacyMode.Core, PrivacyFeature.None);
    public bool Changing => _pending is not null;

    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false, namingPolicy: null) },
        WriteIndented = true,
    };

    public PrivacySession(string root)
    {
        _root = root;
        _path = Path.Combine(root, "tyco-privacy.json");
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())));
        _gate = new Mutex(false, @"Local\PhantomHaze-privacy-" + key);
    }

    private void Enter()
    {
        try { _gate.WaitOne(); }
        catch (AbandonedMutexException) { /* The previous process exited before releasing the mutex. */ }
        _ownsGate = true;
    }

    private void Leave()
    {
        if (!_ownsGate) return;
        _ownsGate = false;
        _gate.ReleaseMutex();
    }

    public SetupChoices? Open()
    {
        Enter();
        try
        {
            SetupChoices? choices = null;
            string? recovery = null;
            bool needsSetup = !File.Exists(_path);
            if (!needsSetup)
            {
                try
                {
                    using var stream = File.OpenRead(_path);
                    using var document = JsonDocument.Parse(stream);
                    if (document.RootElement.ValueKind != JsonValueKind.Object ||
                        !document.RootElement.TryGetProperty(nameof(TyCoPrivacy.Mode), out _) ||
                        !document.RootElement.TryGetProperty(nameof(TyCoPrivacy.Custom), out _))
                        throw new InvalidDataException("The TyCo privacy settings file is incomplete.");
                    Policy = document.Deserialize<TyCoPrivacy>(Json) ?? throw new InvalidDataException("Missing TyCo privacy settings.");
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException)
                {
                    needsSetup = true;
                    recovery = "Your saved privacy choice could not be read. Choose your settings again to open PhantomHaze.";
                }
            }
            if (needsSetup)
            {
                using var setup = new SetupWindow(recoveryMessage: recovery);
                if (setup.ShowDialog() != DialogResult.OK || setup.SelectedPolicy is not { } selected)
                    throw new OperationCanceledException();
                if (setup.Choices.ImportPackage is string package)
                    PhantomSettingsPackage.ImportForQuickStart(package, _root, selected);
                Save(selected);
                choices = setup.Choices;
            }
            _lease = File.OpenRead(_path);
            return choices;
        }
        finally { Leave(); }
    }

    public void BeginChange(TyCoPrivacy selected)
    {
        Enter();
        try
        {
            _lease?.Dispose();
            // Windows rejects this open if another window still holds its read lease.
            using var probe = File.Open(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            _pending = selected;
        }
        catch
        {
            try { _lease = File.OpenRead(_path); }
            finally { Leave(); }
            throw;
        }
    }

    public void FinishChange()
    {
        if (_pending is null) return;
        try
        {
            Save(_pending);
            _pending = null;
            _lease = File.OpenRead(_path);
        }
        finally { Leave(); }
    }

    private void Save(TyCoPrivacy policy)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        policy.PurgeDisallowedData(_root);
        string temp = _path + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(policy, Json));
            File.Move(temp, _path, overwrite: true);
            Policy = policy;
        }
        finally { File.Delete(temp); }
    }

    public void Dispose()
    {
        _lease?.Dispose();
        Leave();
        _gate.Dispose();
    }
}
