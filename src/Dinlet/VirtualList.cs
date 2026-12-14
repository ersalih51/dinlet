using System.Runtime.InteropServices;

namespace Dinlet;

/// <summary>
/// Binlerce satırda da hızlı kalan liste. Windows'un standart liste denetimidir ama satırları önceden eklenmez;
/// yalnızca ekranda görünenler istendikçe üretilir.
/// </summary>
internal abstract class VirtualList : ListView
{
    /// <summary>
    /// Üretilen satırlar. Windows Forms "odak bu satırda mı" sorusunu nesneleri karşılaştırarak yanıtlar; her istekte yeni
    /// nesne verilirse yanıt hep hayır olur ve NVDA satırı okumaz.
    /// </summary>
    private readonly Dictionary<int, ListViewItem> _rows = [];
    private readonly int _stateWidth;

    protected VirtualList(string name, int stateWidth)
    {
        _stateWidth = stateWidth;
        AccessibleName = name;
        AccessibleRole = AccessibleRole.List; // yoksa Windows Forms sütunlu görünümü ekran okuyucuya "tablo" diye bildirir
        View = View.Details;
        VirtualMode = true;
        FullRowSelect = true;
        HideSelection = false;
        HeaderStyle = ColumnHeaderStyle.None;
        DoubleBuffered = true;
        Columns.Add("Parça");
        if (stateWidth > 0) Columns.Add("Durum", 0, HorizontalAlignment.Right);
        Theme.StyleInput(this);
        Theme.DarkScrollBars(this);
        RetrieveVirtualItem += (_, e) => e.Item = Build(e.ItemIndex);
    }

    protected abstract (string Name, string State, Color Color) Describe(int index);

    private ListViewItem Build(int index)
    {
        (string name, string state, Color color) = Describe(index);
        if (!_rows.TryGetValue(index, out ListViewItem? row) || row.Text != name)
            return _rows[index] = new ListViewItem(_stateWidth > 0 ? [name, state] : [name]) { ForeColor = color };
        if (_stateWidth > 0 && row.SubItems[1].Text != state) row.SubItems[1].Text = state;
        if (row.ForeColor != color) row.ForeColor = color;
        return row;
    }

    /// <summary>Bütün satırları tek istekle seçer; teker teker seçmek büyük listede saniyeler sürerdi.</summary>
    protected void SelectEverything()
    {
        const int setItemState = 0x102B, selected = 2;
        var item = new ItemState { State = selected, Mask = selected };
        SendMessage(Handle, setItemState, -1, ref item);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ItemState
    {
        public int Parts, Item, SubItem, State, Mask;
        public nint Text;
        public int TextMax, Image;
        public nint Param;
        public int Indent, GroupId, ColumnCount;
        public nint Columns, ColumnFormats;
        public int Group;
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, int message, nint index, ref ItemState item);

    /// <summary>Yalnızca bu satırı seçer ve odağı ona verir.</summary>
    protected void SelectOnly(int index)
    {
        if (SelectedIndices.Count == 1 && SelectedIndices[0] == index && FocusedItem?.Index == index) return;
        SelectedIndices.Clear();
        SelectedIndices.Add(index);
        FocusedItem = Items[index];
    }

    protected override void WndProc(ref Message m)
    {
        const int destroy = 2;
        // Windows Forms kapanırken her satırı ayrı ayrı ister; yüz binlerce satırda bu bir saniye sürer.
        if (m.Msg == destroy && !RecreatingHandle) VirtualListSize = 0;
        base.WndProc(ref m);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (Columns.Count == 0) return;
        int state = _stateWidth * DeviceDpi / 96;
        if (Columns.Count > 1) Columns[1].Width = state;
        Columns[0].Width = Math.Max(50, ClientSize.Width - state - SystemInformation.VerticalScrollBarWidth);
    }
}
