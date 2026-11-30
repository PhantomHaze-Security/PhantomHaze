using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
        (PrivacyFeature.Preferences, "General preferences, Web View selection and update reminders"),
        (PrivacyFeature.Appearance, "Theme, colours and top bar style"),
        (PrivacyFeature.Users, "PhantomHaze Users, profile folders and PINs"),
        (PrivacyFeature.Logs, "Activity logs, including visited addresses"),
        (PrivacyFeature.MasterLog, "Master Log archives of saved activity logs"),
        (PrivacyFeature.History, "Saved browsing history"),
        (PrivacyFeature.Cookies, "Saved sign-in cookies for WebView2"),
        (PrivacyFeature.Favorites, "Saved favourites and their icons"),
        (PrivacyFeature.BrowserFiles, "Temporary browser files for WebView2, Legacy and curl"),
        (PrivacyFeature.Fonts, "Downloaded fonts and their local cache"),
        (PrivacyFeature.Extensions, "Installed extensions and their settings"),
        (PrivacyFeature.Backups, "Import and export of permitted data in settings backups"),
        (PrivacyFeature.HazeGate, "HazeGate cloud browsing and page-load quota records"),
        (PrivacyFeature.CloudExtensions, "Extensions with network-capable content"),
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

        // Arbitrary HTML, JS and CSS can make requests even without a literal URL in the source.
        return !extension.Ui.HasUi && extension.Pages.Count == 0 && extension.WebScripts.Count == 0 &&
            extension.StartPageOverride.Length == 0 && extension.SearchEngineOverride is null &&
            extension.MenuItems.All(item => item.Action?.Kind != PhantomExtensionActionKind.Url &&
                item.Options.All(option => option.Action.Kind != PhantomExtensionActionKind.Url)) &&
            extension.Protocols.All(p => p.ProxyServer is null && WebProtocolAddressTemplate.TryCreate(p.AddressTemplate, out var template, out _) && template.IsDirect);
    }
}

// The policy file doubles as the setup-complete marker. Each running process holds it open for reading.
// A policy change reserves exclusive access until the old browser and its profile have finished closing.
internal sealed class PrivacySession : IDisposable
{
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
            if (File.Exists(_path))
            {
                using var stream = File.OpenRead(_path);
                using var document = JsonDocument.Parse(stream);
                if (!document.RootElement.TryGetProperty(nameof(TyCoPrivacy.Mode), out _) ||
                    !document.RootElement.TryGetProperty(nameof(TyCoPrivacy.Custom), out _))
                    throw new InvalidDataException("The TyCo privacy settings file is incomplete.");
                Policy = document.Deserialize<TyCoPrivacy>(Json) ?? throw new InvalidDataException("Missing TyCo privacy settings.");
            }
            else
            {
                using var setup = new SetupWindow();
                if (setup.ShowDialog() != DialogResult.OK || setup.SelectedPolicy is not { } selected)
                    throw new OperationCanceledException();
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
