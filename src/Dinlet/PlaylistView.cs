using Dinlet.Core;
using Dinlet.Core.Audio;

namespace Dinlet;

/// <summary>Ana penceredeki çalma listesi.</summary>
internal sealed class PlaylistView : VirtualList
{
    private readonly PlayerController _player;
    private bool _syncing;

    public PlaylistView(PlayerController player) : base("Çalma listesi", 120)
    {
        _player = player;
        MultiSelect = true;
        BorderStyle = BorderStyle.None;
        TabStop = false;
        BackColor = Theme.Back;
    }

    protected override (string Name, string State, Color Color) Describe(int index)
    {
        Playlist list = _player.Playlist;
        if (index >= list.Count) return ("", "", Theme.Text);
        bool current = index == list.CurrentIndex;
        int queued = list.PlaceInQueue(index);
        string state = queued > 0 ? $"sırada {queued}" : !current ? "" : _player.State switch
        {
            PlayState.Playing => "çalıyor",
            PlayState.Paused => "duraklatıldı",
            _ => "",
        };
        return (list.Items[index].Name, state, current ? Theme.Accent : Theme.Text);
    }

    /// <summary>Ctrl+A. Windows'un bu listesi tuşu kendiliğinden tanımaz.</summary>
    public int SelectAll()
    {
        _syncing = true;
        try { SelectEverything(); }
        finally { _syncing = false; }
        return SelectedIndices.Count;
    }

    /// <summary>Seçili kayıtlar; seçim yoksa odaktaki kayıt.</summary>
    public List<int> Selection() => SelectedIndices.Count == VirtualListSize ? [.. Enumerable.Range(0, VirtualListSize)] : SelectedIndices.Count > 0
        ? SelectedIndices.Cast<int>().ToList()
        : _player.SelectedIndex >= 0 && _player.SelectedIndex < _player.Playlist.Count ? [_player.SelectedIndex] : [];

    /// <summary>
    /// Liste içeriği ya da geçerli kayıt program tarafından değiştirildiğinde görünümü eşitler.
    /// Odak listede değilken satır seçilmez: Windows bunu odak değişimi gibi duyurur ve ekran okuyucu kaydı iki kez okurdu.
    /// </summary>
    /// <param name="select">Odak birazdan listeye verilecekse doğru satır önceden seçilir.</param>
    /// <param name="keep">Listenin içeriği değişmedi: kullanıcının seçtiği birden çok parça seçili kalsın.</param>
    public void Sync(bool select = false, bool keep = false)
    {
        _syncing = true;
        try
        {
            int count = _player.Playlist.Count, index = _player.SelectedIndex;
            if (VirtualListSize != count) VirtualListSize = count;
            bool valid = index >= 0 && index < count;
            if (!Focused && !select) SelectedIndices.Clear();
            else if (valid && !(keep && SelectedIndices.Count > 1)) SelectOnly(index);
            if (valid) EnsureVisible(index);
        }
        finally { _syncing = false; }
        Invalidate();
    }

    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        base.OnSelectedIndexChanged(e);
        StoreSelection();
    }

    protected override void OnVirtualItemsSelectionRangeChanged(ListViewVirtualItemsSelectionRangeChangedEventArgs e)
    {
        base.OnVirtualItemsSelectionRangeChanged(e);
        StoreSelection();
    }

    private void StoreSelection()
    {
        if (!_syncing && FocusedItem is { } item) _player.SelectedIndex = item.Index;
    }
}
