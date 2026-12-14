using System.Runtime.InteropServices;

namespace Dinlet;

/// <summary>
/// Başka bir pencere öndeyken de çalışan kısayollar. Windows bu tuşları doğrudan Dinlet'e verir (RegisterHotKey);
/// klavye dinlenmez, başka hiçbir tuş görülmez.
/// </summary>
internal sealed class GlobalHotKeys(IntPtr window) : IDisposable
{
    public const int Message = 0x312;   // WM_HOTKEY
    private const uint NoRepeat = 0x4000;
    private readonly Dictionary<int, (Keys Keys, Action Run)> _active = [];

    /// <summary>Tuşu ister; başka bir program kullanıyorsa false döner.</summary>
    public bool Register(Keys keys, Action run, bool repeats)
    {
        uint modifiers = (keys.HasFlag(Keys.Alt) ? 1u : 0) | (keys.HasFlag(Keys.Control) ? 2u : 0) | (keys.HasFlag(Keys.Shift) ? 4u : 0);
        int id = _active.Count + 1;
        if (!RegisterHotKey(window, id, modifiers | (repeats ? 0 : NoRepeat), (uint)(keys & Keys.KeyCode))) return false;
        _active.Add(id, (keys, run));
        return true;
    }

    public void Clear()
    {
        foreach (int id in _active.Keys) UnregisterHotKey(window, id);
        _active.Clear();
    }

    public (Keys Keys, Action Run)? Find(int id) => _active.TryGetValue(id, out var found) ? found : null;

    public void Dispose() => Clear();

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
