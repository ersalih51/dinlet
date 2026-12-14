using Dinlet.Core;

namespace Dinlet;

/// <summary>Yedekleme, yedekten geri yükleme ve saklanan bilgileri temizleme (Tercihler, Gelişmiş).</summary>
internal sealed partial class MainForm
{
    private const string BackupFilter = "Dinlet yedeği|*.json|Bütün dosyalar|*.*";

    private void SaveBackup(Form owner)
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Yedekle",
            Filter = BackupFilter,
            DefaultExt = "json",
            FileName = $"Dinlet yedeği {DateTime.Now:yyyy-MM-dd}",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(owner) != DialogResult.OK) return;
        try
        {
            _player.CreateBackup().Save(dialog.FileName);
            Announcer.Say(owner, "Yedeklendi", false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(owner, "Dosya kaydedilemedi: " + e.Message, dialog.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <returns>Geri yüklendiyse doğru; açık duran Tercihler penceresi eski değerleri gösterdiği için kapanmalıdır.</returns>
    private bool LoadBackup(Form owner)
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Yedekten geri yükle",
            Filter = BackupFilter,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(owner) != DialogResult.OK) return false;
        Backup backup;
        try { backup = Backup.Load(dialog.FileName); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(owner, e is InvalidDataException ? "Bu dosya Dinlet'in yedeği değil ya da bozuk." : "Dosya okunamadı: " + e.Message,
                dialog.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        // Eski sürümlerin dışa aktardığı dosyada yalnızca yer imleri bulunur; o zaman ayarlar değişmez.
        if (backup.Settings is not null && MessageBox.Show(owner, "Şu anki ayarlarınızın ve kısayollarınızın yerine yedektekiler geçecek.\n"
                + "Yer imleriniz silinmez, yedektekiler onlara eklenir.\n\nYedek geri yüklensin mi?", dialog.Title,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
        RestoreBackup(backup);
        return true;
    }

    internal void RestoreBackup(Backup backup)
    {
        int added = _player.Restore(backup);
        if (backup.Settings is null)
        {
            Announcer.Say(this, added == 0 ? "Yeni yer imi yok, hepsi zaten vardı" : $"{added} yer imi eklendi", false);
            return;
        }
        ApplyShortcuts();
        ApplyPreferences();
        Announcer.Say(this, "Yedek geri yüklendi" + (added > 0 ? $", {added} yer imi eklendi" : ""), false);
    }

    /// <summary>Dinlet'in biriktirdiği bilgilerden seçilenleri siler. Ses dosyalarına ve tercihlere dokunmaz.</summary>
    private void CleanUp(Form owner)
    {
        List<Leftover> found = _player.Leftovers();
        if (found.Count == 0) { Announcer.Say(owner, "Temizlenecek bir şey yok", true); return; }
        using var dialog = new CleanDialog(found);
        if (dialog.ShowDialog(owner) != DialogResult.OK) return;
        foreach (Leftover item in dialog.Chosen) item.Clear();
        bool saved = _player.SaveCleaned();
        Announcer.Say(owner, saved ? "Temizlendi" : "Temizlendi ama diske yazılamadı", false);
    }

    private void ApplyPreferences()
    {
        _player.ApplySettings();
        TopMost = _player.Settings.AlwaysOnTop;
        ApplyGlobalKeys(tell: true);
    }
}
