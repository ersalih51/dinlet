# Dinlet

**Dinlet'te dinleyin, dinlerken dinlenin.**

Dinlet; müzik, sesli kitap, podcast ve internet yayını dinlemek için yapılmış ücretsiz ve açık kaynaklı bir Windows ses çalarıdır. Sadedir, hafiftir ve hızlı açılır. Baştan sona klavyeyle kullanılır; ekran okuyucu kullananlar için tasarlanmış ve NVDA ile denenmiştir. Kısayolları Winamp düzenindedir.

## İndirme ve kurulum

1. **[Sürümler sayfasından](https://github.com/ersalih51/dinlet/releases/latest)** adı `Dinlet-` ile başlayıp `-Kurulum.exe` ile biten dosyayı indirin.
2. Dosyayı açın ve yardımcıyı izleyin. Başka bir program kurmanız gerekmez.

Windows 10 (1809 ve sonrası) ya da Windows 11'in 64 bit sürümü gerekir.

Dosya henüz dijital olarak imzalı değildir. Windows ilk açılışta "Windows bilgisayarınızı korudu" diye uyarabilir; **Ek bilgi**, ardından **Yine de çalıştır** ile devam edebilirsiniz. Her sürümün yanındaki özet dosyası (SHA-256), indirdiğiniz dosyanın bozulmadığını doğrulamaya yarar.

## Neler yapabilirsiniz?

- **Dosya ve klasör dinleme:** MP3, FLAC, WAV, M4A, M4B, AAC, OGG, OPUS, WMA ve başka biçimler. On binlerce dosyalık listelerde de hızlıdır.
- **Kaldığınız yerden sürdürme:** Sesli kitaplarda ve uzun kayıtlarda kaldığı yeri hatırlar, adlı yer imi koyabilirsiniz.
- **Hızlı arama:** Çalma listesinde yazdıkça arar, parçaları sıraya alır.
- **Canlı yayın akışı:** Yayının ya da sitesinin adresini yapıştırırsınız; çalan parçanın adını söyler, isterseniz yayını kaydeder.
- **Hız ayarı:** Sesi inceltmeden ya da kalınlaştırmadan yavaşlatır ve hızlandırır.
- **Efektler:** Ekolayzer, bas, yankı, gürültü azaltma, ses dengeleme ve başkaları. Dosyanız hiçbir zaman değişmez.
- **Arka plan sesi:** Dinlediğinizin altında yağmur gibi bir ses çalabilir.
- **Uyku zamanlayıcısı, parçalar arası geçiş, genel kısayollar** ve Windows bağlam menüsü.

Dinlet'in içinde Shift+F1 kullanım kılavuzunu, F1 kısayol listesini açar. Kılavuzu [buradan](docs/kullanim-kilavuzu.md) da okuyabilirsiniz.

## Gizlilik

Dinlet kişisel veri toplamaz ve hiçbir yere bilgi göndermez. İnternete yalnızca sizin açtığınız bağlantılar için bağlanır. Ayarlarınız kendi bilgisayarınızda, `%APPDATA%\Dinlet` klasöründe durur.

## Kaldırma

Windows'un Yüklü uygulamalar bölümünden kaldırabilirsiniz. Ayarlarınızın, çalma listenizin ve yer imlerinizin de silinip silinmeyeceği sorulur; Evet derseniz Dinlet'in ayarları ve Windows'a eklediği kayıtlar da silinir. Ses dosyalarınıza ve yayın kayıtlarınıza dokunulmaz.

## Geri bildirim

Hata ve önerilerinizi [Sorunlar sayfasından](https://github.com/ersalih51/dinlet/issues) yazabilirsiniz. Dinlet'in Yardım menüsündeki **Geri bildirim gönder** de aynı yere götürür.

## Geliştiriciler için

Gereken: .NET 10 SDK, kurulum dosyası için Inno Setup 6.

- Derleme: `dotnet build`
- Testler: `dotnet test tests/Dinlet.Tests`
- Kurulum dosyası: `powershell -ExecutionPolicy Bypass -File kurulum\paketle.ps1` (çıktı `kurulum\Cikti` klasöründedir)
- Gezgin yardımcısı: `src/Dinlet.Kabuk/derle.cmd` (yalnızca `kabuk.cpp` değişince; hazır `DinletKabuk.dll` depoda durur)

Sürüm numarası yıl ve aydır: 2026.12. Aynı ay içindeki sonraki sürümler 2026.12.1, 2026.12.2 diye gider.

## Lisans

Dinlet [MIT lisansıyla](LICENSE) dağıtılır. Kullandığı NAudio, NVorbis, Concentus, SoundTouch.Net ve .NET kendi lisanslarıyla gelir; metinleri kurulumla birlikte `Lisanslar` klasörüne konur.
