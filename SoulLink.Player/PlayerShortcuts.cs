using System.Runtime.InteropServices;
using System.Text.Json;

namespace SoulLink.Player;

internal enum QuickAction
{
    Search = 1,
    Map,
    Wiki,
    Save,
    Load,
    Autosave,
}

internal sealed class PlayerShortcuts(string? path)
{
    public const Keys SearchKey = Keys.Control | Keys.K;

    public IReadOnlyDictionary<QuickAction, Keys> Bindings { get; private set; } = Load(path);

    public void Save(Dictionary<QuickAction, Keys> bindings, Func<Keys, bool>? isAvailable = null)
    {
        Validate(bindings);
        if (isAvailable is not null)
        {
            foreach (var shortcut in bindings.Values.Except(this.Bindings.Values))
            {
                if (!isAvailable(shortcut))
                    throw new InvalidDataException($"{Describe(shortcut)} ist in Windows bereits belegt.");
            }
        }
        if (path is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(staging, JsonSerializer.Serialize(bindings));
                File.Move(staging, path, overwrite: true);
            }
            finally { File.Delete(staging); }
        }
        this.Bindings = new Dictionary<QuickAction, Keys>(bindings);
    }

    public static bool IsShortcut(Keys value)
    {
        Keys key = value & Keys.KeyCode;
        Keys modifiers = value & Keys.Modifiers;
        return (modifiers & ~(Keys.Control | Keys.Alt | Keys.Shift)) == Keys.None &&
            (key is >= Keys.F1 and <= Keys.F11 || ((modifiers & (Keys.Control | Keys.Alt)) != 0 &&
                key is (>= Keys.A and <= Keys.Z) or (>= Keys.D0 and <= Keys.D9)));
    }

    public static string Describe(Keys value)
    {
        if (value == Keys.None) return string.Empty;
        Keys key = value & Keys.KeyCode;
        string prefix = ((value & Keys.Control) != 0 ? "Strg+" : "") +
            ((value & Keys.Alt) != 0 ? "Alt+" : "") + ((value & Keys.Shift) != 0 ? "Umschalt+" : "");
        return prefix + (key is >= Keys.D0 and <= Keys.D9 ? (key - Keys.D0).ToString() : key.ToString());
    }

    private static void Validate(Dictionary<QuickAction, Keys> bindings)
    {
        if (bindings.Any(binding => !Enum.IsDefined(binding.Key) || binding.Key == QuickAction.Search || !IsShortcut(binding.Value)))
            throw new InvalidDataException("Wähle Strg oder Alt mit einem Buchstaben oder einer Ziffer, oder F1 bis F11.");
        if (bindings.Values.Contains(SearchKey) || bindings.Values.Distinct().Count() != bindings.Count)
            throw new InvalidDataException("Ein Kürzel ist doppelt belegt. Strg+K bleibt für die Schnellaktionen reserviert.");
    }

    private static Dictionary<QuickAction, Keys> Load(string? path)
    {
        if (!File.Exists(path)) return [];
        try
        {
            var bindings = JsonSerializer.Deserialize<Dictionary<QuickAction, Keys>>(File.ReadAllText(path!)) ?? [];
            Validate(bindings);
            return bindings;
        }
        catch (Exception error) when (error is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

internal sealed class PlayerHotkeys : IDisposable
{
    internal const int Message = 0x0312;
    private readonly Form owner;
    private readonly Func<nint, bool> isDetachedGame;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 125 };
    private readonly Dictionary<QuickAction, Keys> registered = [];
    private IReadOnlyDictionary<QuickAction, Keys> bindings = new Dictionary<QuickAction, Keys>();
    private nint window;

    public PlayerHotkeys(Form owner, Func<nint, bool> isDetachedGame)
    {
        this.owner = owner;
        this.isDetachedGame = isDetachedGame;
        this.timer.Tick += (_, _) => this.Refresh();
        owner.Activated += (_, _) => this.Refresh();
        owner.Deactivate += (_, _) => this.Refresh();
        owner.EnabledChanged += (_, _) => this.Refresh();
        owner.HandleDestroyed += (_, _) => this.Clear();
        owner.Shown += (_, _) => { this.timer.Start(); this.Refresh(); };
    }

    public void SetBindings(IReadOnlyDictionary<QuickAction, Keys> value)
    {
        this.Clear();
        this.bindings = value;
        this.Refresh();
    }

    public bool CanDispatch(QuickAction action, nint packed)
    {
        uint value = unchecked((uint)packed.ToInt64());
        return this.IsInForeground() && this.registered.TryGetValue(action, out var keys) &&
            (value >> 16) == (uint)(keys & Keys.KeyCode) && (value & 7) == Modifiers(keys);
    }

    public static bool IsAvailable(Keys keys)
    {
        const int probeId = 0x7321;
        if (!RegisterHotKey(0, probeId, Modifiers(keys) | 0x4000, (uint)(keys & Keys.KeyCode))) return false;
        UnregisterHotKey(0, probeId);
        return true;
    }

    public void Dispose()
    {
        this.timer.Dispose();
        this.Clear();
    }

    private void Refresh()
    {
        if (!this.IsInForeground())
        {
            this.Clear();
            return;
        }

        this.window = this.owner.Handle;
        this.Register(QuickAction.Search, PlayerShortcuts.SearchKey);
        foreach (var binding in this.bindings) this.Register(binding.Key, binding.Value);
    }

    private bool IsInForeground()
    {
        if (!this.owner.IsHandleCreated || !this.owner.Visible || !this.owner.Enabled || this.owner.Disposing) return false;
        nint foreground = GetForegroundWindow();
        return foreground != 0 && (foreground == this.owner.Handle || this.isDetachedGame(foreground));
    }

    private void Register(QuickAction action, Keys keys)
    {
        if (this.registered.ContainsKey(action)) return;
        if (RegisterHotKey(this.window, (int)action, Modifiers(keys) | 0x4000, (uint)(keys & Keys.KeyCode)))
            this.registered.Add(action, keys);
    }

    private void Clear()
    {
        foreach (var action in this.registered.Keys) UnregisterHotKey(this.window, (int)action);
        this.registered.Clear();
        this.window = 0;
    }

    private static uint Modifiers(Keys keys) =>
        ((keys & Keys.Alt) != 0 ? 1u : 0u) | ((keys & Keys.Control) != 0 ? 2u : 0u) | ((keys & Keys.Shift) != 0 ? 4u : 0u);

    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint window, int id);
}
