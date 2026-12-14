namespace Dinlet.Core.Audio.Effects;

/// <summary>Sese yerinde uygulanan bir işlem. Örnekler kanal kanal iç içedir.</summary>
internal interface IEffect
{
    void Process(Span<float> samples);
    /// <summary>Çıkışın girişten kaç kare geride kaldığı.</summary>
    int Latency => 0;
    /// <summary>Yeni kayda geçildi; önceki kaydın ölçümleri geçersiz.</summary>
    void NewTrack() { }
}

/// <summary>
/// Efektlerin sırası. Bir efekt açılıp kapanırken ya da ayarı değişirken eski ve yeni hali kısa bir süre üst üste biner;
/// çıt sesi olmaz. Hiçbir efekt açık değilse örneklere dokunulmaz.
/// </summary>
internal sealed class EffectChain(int sampleRate, int channels)
{
    private const int FadeMs = 60;

    // Sıra önemlidir: önce temizle ve düzelt, sonra renk ve mekân kat, en sonda düzeyi ayarla ve taşmayı önle.
    private readonly Slot[] _slots = [.. Enumerable.Range(0, 9).Select(_ => new Slot(channels, sampleRate * FadeMs / 1000))];
    private EffectSettings _settings = new();
    private bool _running;      // ses akmaya başladı mı; başlamadıysa geçişe gerek yok

    public bool Active => Array.Exists(_slots, s => s.Active);

    public void Apply(EffectSettings s)
    {
        _settings = s;
        int[]? bands = s.ActiveBands;
        int slot = 0;
        Set(s.Noise > 0 ? $"{s.Noise}" : null, () => new NoiseReducer(sampleRate, channels, s.Noise));
        Set(s.Mono && channels > 1 ? "" : null, () => new Mono(channels));
        Set(bands?.Any(v => v != 0) == true ? string.Join(',', bands) : null, () => new Equalizer(sampleRate, channels, bands!));
        Set(s.Bass > 0 ? $"{s.Bass}" : null, () => new BassBoost(sampleRate, channels, s.Bass));
        Set(s.Width > 0 && channels == 2 ? $"{s.Width}" : null, () => new StereoWidener(sampleRate, s.Width));
        Set(s.Echo > 0 ? $"{s.Echo}" : null, () => new Echo(sampleRate, channels, s.Echo));
        Set(s.Reverb > 0 ? $"{s.Reverb}" : null, () => new Reverb(sampleRate, channels, s.Reverb));
        Set(s.Leveling > 0 ? $"{s.Leveling}" : null, () => new Leveler(sampleRate, channels, within: s.Leveling == 2));
        bool louder = bands is not null || s.Bass + s.Width + s.Echo + s.Reverb + s.Leveling > 0;
        Set(louder ? "" : null, () => new Limiter(sampleRate, channels));

        void Set(string? key, Func<IEffect> create) => _slots[slot++].Set(key, create, immediately: !_running);
    }

    public void Process(Span<float> samples)
    {
        _running = true;
        foreach (Slot slot in _slots) slot.Process(samples);
    }

    public void NewTrack() { foreach (Slot slot in _slots) slot.Current?.NewTrack(); }

    /// <summary>Kaydın önceden ölçülen ses yüksekliğini dengeleyiciye bildirir.</summary>
    public void SetTrackLoudness(double loudness) { foreach (Slot slot in _slots) slot.SetTrackLoudness(loudness); }

    /// <summary>Çalma durdu: yankı kuyruğu gibi kalıntılar sonraki kayda taşınmasın.</summary>
    public void Reset()
    {
        _running = false;
        foreach (Slot slot in _slots) slot.Set(null, null!, immediately: true);
        Apply(_settings);
    }

    /// <summary>Zincirde bir yer. Efektin eski halinden yenisine yumuşak geçişi yürütür.</summary>
    private sealed class Slot(int channels, int fadeFrames)
    {
        private string? _key;
        private IEffect? _next, _pending;
        private bool _changing, _waiting;   // geçiş sürüyor; sırada bir değişiklik daha var
        private int _position;
        private float[] _scratch = [];

        public IEffect? Current { get; private set; }
        public bool Active => Current is not null || _changing || _waiting;

        public void SetTrackLoudness(double loudness)
        {
            (Current as Leveler)?.SetTrackLoudness(loudness);
            (_next as Leveler)?.SetTrackLoudness(loudness);
            (_pending as Leveler)?.SetTrackLoudness(loudness);
        }

        public void Set(string? key, Func<IEffect> create, bool immediately)
        {
            if (key == _key && !immediately) return;
            _key = key;
            IEffect? effect = key is null ? null : create();
            if (!immediately) { _pending = effect; _waiting = true; return; }
            Current = effect;
            _next = _pending = null;
            _changing = _waiting = false;
        }

        public void Process(Span<float> samples)
        {
            if (!_changing && _waiting)
            {
                (_next, _pending) = (_pending, null);
                (_changing, _waiting) = (true, false);
                _position = -(_next?.Latency ?? 0); // yeni efektin ilk sesi çıkana kadar eskisi duyulsun
            }
            if (!_changing) { Current?.Process(samples); return; }

            if (_scratch.Length < samples.Length) _scratch = new float[samples.Length];
            Span<float> fresh = _scratch.AsSpan(0, samples.Length);
            samples.CopyTo(fresh);
            Current?.Process(samples);
            _next?.Process(fresh);
            for (int i = 0; i < samples.Length; i += channels, _position++)
            {
                float t = Math.Clamp((float)_position / fadeFrames, 0, 1), mix = t * t * (3 - 2 * t);
                for (int c = 0; c < channels; c++) samples[i + c] += (fresh[i + c] - samples[i + c]) * mix;
            }
            if (_position < fadeFrames) return;
            (Current, _next) = (_next, null);
            _changing = false;
        }
    }
}
