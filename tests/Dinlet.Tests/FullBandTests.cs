using Dinlet.Core.Audio;

namespace Dinlet.Tests;

public class FullBandTests
{
    /// <summary>NAudio yenilenince iç alan adları değişirse HE-AAC yayınlar sessizce boğuklaşmasın.</summary>
    [Fact]
    public void Tam_bant_ayari_kullanilabilir() => Assert.True(Decoders.FullBand.Available);
}
