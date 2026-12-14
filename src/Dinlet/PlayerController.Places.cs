using Dinlet.Core;

namespace Dinlet;

/// <summary>Son açılanlar: hangi klasör ve listelerin açıldığı ve her birinde hangi parçada kalındığı.</summary>
internal sealed partial class PlayerController
{
    /// <summary>Şu anki listenin geldiği yerleri son açılanlara yazar; parçalar açıldıktan sonra çağrılır.</summary>
    public void NotePlaces(IEnumerable<string> places)
    {
        foreach (string place in places)
        {
            Settings.RememberPlace(place);
            if (!Settings.OpenPlaces.Contains(place, StringComparer.OrdinalIgnoreCase)) Settings.OpenPlaces.Add(place);
        }
    }

    /// <summary>Geçerli parçayı, listenin geldiği yerin kaydına işler. Parça sonradan başka yerden eklenmişse eski kayıt kalır.</summary>
    public void RememberPlaces()
    {
        if (Playlist.Current is not { } track) return;
        for (int i = 0; i < Settings.RecentPlaces.Count; i++)
        {
            RecentPlace place = Settings.RecentPlaces[i];
            if (Settings.OpenPlaces.Contains(place.Path, StringComparer.OrdinalIgnoreCase) && place.MayContain(track.Path))
                Settings.RecentPlaces[i] = place with { Track = track.Path };
        }
    }

    /// <summary>Liste baştan değişiyor: eskisinde kalınan parça yazılır, yeni listenin yeri sonra bildirilir.</summary>
    private void LeavePlaces()
    {
        RememberPlaces();
        Settings.OpenPlaces.Clear();
    }

    /// <summary>Açılacak listede ilk çalınacak parça: kalınan parça, yoksa baştaki; karışıkta rastgele biri.</summary>
    private int FirstOf(int count, string? from)
    {
        int index = from is null ? -1 : Playlist.FindPath(from);
        return index >= 0 ? index : Playlist.Shuffle ? Random.Shared.Next(count) : 0;
    }
}
