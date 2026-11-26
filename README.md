# FullDPI

**Seçtiğiniz alan adları için şifreli DNS ve TLS bağlantı gizliliği sağlayan, internetinizin geri kalanına dokunmayan hafif bir ağ aracı.**

- 🖥️ **Windows 10/11** masaüstü uygulaması (FullDPI)
- 📱 **Android 10+** uygulaması (FullDPI Mobil), sesli görüşme dahil

> Trafiğiniz başka bir sunucuya gitmez. Her şey kendi cihazınızda işlenir ve hedef sunucuya doğrudan bağlanırsınız.

---

## Ne yapar?

Normal bir bağlantıda iki bilgi ağ üzerinde açık metin olarak görünür:

1. **DNS sorguları:** Hangi siteye gitmek istediğiniz, şifrelenmemiş DNS sorgularıyla iletilir.
2. **TLS SNI alanı:** HTTPS bağlantısının ilk paketinde (ClientHello) bağlandığınız alan adı açık metin olarak yer alır.

FullDPI bu iki noktayı **yalnızca seçtiğiniz alan adları için** korur: DNS sorgularını şifreli DNS (DoH) ile çözer, TLS ClientHello paketini ise SNI alanı tek pakette bütün olarak görünmeyecek şekilde böler.

| | FullDPI | Klasik VPN | Sadece DNS değiştirmek |
|---|---|---|---|
| Trafiğiniz başka sunucuya gider mi? | Hayır | Evet | Hayır |
| Hız kaybı | Yok denecek kadar az | Var | Yok |
| Yalnızca seçilen sitelere uygulanır mı? | Evet | Hayır | Hayır |
| SNI alanını korur mu? | Evet | Evet | Hayır |
| Ücret | Ücretsiz | Genelde ücretli | Ücretsiz |

## Özellikler

### Masaüstü (Windows)
- **Seçici çalışma:** Şifreli DNS ve paket bölme yalnızca hedef listesindeki alan adlarına uygulanır. Geri kalan internetiniz olduğu gibi kalır.
- **Önce istisnalar:** Banka ve e-Devlet adresleri baştan istisnadır ve hiçbir zaman değiştirilmez.
- **Yalnızca hedefler için şifreli DNS:** Ağ kartınızın DNS ayarı değişmez. Sadece hedef alan adlarının sorguları Cloudflare, Google veya Quad9'a HTTPS üzerinden (DoH) gider.
- **Otomatik profil seçimi:** Uygulama farklı paket işleme yöntemlerini sırayla dener. Her birinde bağlantının gerçekten kurulup kurulmadığını test eder ve çalışanı o ağ için 7 gün hatırlar.
- **Dürüst durum göstergesi:** Bağlantı testi geçmezse uygulama "bağlı" demez, sorunu açıkça gösterir.
- **İki motor:** [GoodbyeDPI](https://github.com/ValdikSS/GoodbyeDPI) veya projenin kendi C# WinDivert paket motoru.
- **İz bırakmaz:** Uygulama çökse ya da elektrik kesilse bile, bir sonraki açılışta DNS kuralları ve sürücü temizlenir.
- **Tanılama kaydı:** Hangi yöntemin denendiği, DNS'in hangi IP'yi döndürdüğü ve hatanın sebebi kaydedilir.

### Mobil (Android)
- **Uygulama bazında çalışma:** Şu an yalnızca Discord uygulaması yönlendirilir. Diğer uygulamalar normal internetinizi kullanır.
- **Root gerekmez.**
- **Sesli görüşme desteği:** Ses (UDP) trafiği aktarılır, isteğe bağlı olarak sahte paket de gönderilir.
- **Şifreli DNS:** Yönlendirilen uygulamanın tüm DNS sorguları DoH ile çözülür.
- **Kendi kendini test eder:** Bağlanınca bağlantıyı dener ve sonucu gösterir.

## Kurulum

### Windows
1. [Releases](../../releases) sayfasından `FullDPI-x.y.z-Setup.exe` dosyasını indirin.
2. Kurulumu çalıştırın. Uygulama ağ ayarlarıyla çalıştığı için yönetici izni ister.
3. FullDPI'ı açın, DNS sağlayıcısını seçin ve ortadaki büyük düğmeye basın.
4. Düğme **yeşil** olup "Bağlı" yazınca, hedef listesindeki uygulamaları (tepsi simgesi dahil) tamamen kapatıp yeniden açın.

> Windows SmartScreen "tanınmayan uygulama" uyarısı verebilir, çünkü kurulum dosyası imzalı değil. **Ek bilgi → Yine de çalıştır** ile devam edebilirsiniz.

### Android
1. [Releases](../../releases) sayfasından `FullDPI-Mobil-x.y.apk` dosyasını telefonunuza indirin.
2. Dosyayı açın. "Bilinmeyen kaynaklardan yükleme" izni istenirse verin.
3. **FullDPI Mobil**'i açın, büyük düğmeye basın ve VPN iznini onaylayın.
4. Yönlendirilen uygulamayı tamamen kapatıp yeniden açın.

Sesli görüşme bağlanmazsa **"Ses için sahte paket"** seçeneğini kapatıp açarak deneyin. Bağlantı kurulmazsa alttaki **Yöntem** seçeneğini değiştirin.

## Nasıl çalışır?

### Masaüstü

```
Uygulama ──► Windows DNS ──NRPT kuralı──► FullDPI yerel DNS (127.0.0.1:53) ──DoH──► Cloudflare
   │
   └──► TLS bağlantısı ──► WinDivert (paket yakalama) ──► ClientHello bölünür / sahte paket ──► Hedef sunucu
```

1. **DNS:** Windows'un NRPT (Name Resolution Policy Table) kurallarıyla yalnızca hedef alan adlarının DNS sorguları uygulamanın yerel DNS sunucusuna yönlendirilir. Bu sunucu sorguları şifreli DNS (DoH) ile çözer. İstisnalar ve diğer siteler normal DNS'inizi kullanır.
2. **TLS:** WinDivert sürücüsü, hedef sitelere giden TLS el sıkışmasının ilk paketini (ClientHello) yakalar. Paket, alan adının (SNI) ortasından bölünerek ya da düşük TTL'li sahte paketlerle birlikte gönderilir. Sahte paketler sunucuya ulaşmadan yolda düşer, gerçek veri değişmez.
3. **Doğrulama:** Her yöntemde bağlantı (API, HTTP/2, WebSocket) test edilir. Çalışan ilk yöntem kullanılır.

### Mobil

```
Uygulama ──► VPN (yalnızca seçili uygulama) ──HTTP proxy──► FullDPI Mobil yerel proxy ──► ClientHello bölünür ──► Hedef sunucu
                              │
                              └── UDP (ses) / DNS ──► UDP aktarıcı / DoH ──► Ses sunucusu
```

1. Android `VpnService` ile yalnızca seçili uygulama için bir VPN açılır ve bu VPN'e bir HTTP proxy tanımlanır.
2. Uygulamanın HTTPS ve WebSocket trafiği uygulama içindeki proxy'ye gelir. Proxy adresi DoH ile çözer ve TLS ClientHello'yu SNI'nin ortasından iki TLS kaydına ve/veya iki TCP parçasına böler.
3. Ses (UDP) paketleri VPN'den okunur ve uygulamanın kendi soketiyle ses sunucusuna iletilir, cevaplar geri yazılır. DNS sorguları DoH ile cevaplanır.

## Kaynaktan derleme

### Masaüstü
Gereksinimler: Windows x64, .NET 8 SDK, Inno Setup 6.

1. `engine/README.md`'deki yönergelere göre resmî GoodbyeDPI 0.2.3rc3-2 x64 dosyalarını (`goodbyedpi.exe`, `WinDivert.dll`, `WinDivert64.sys`) `engine/` klasörüne koyun. Özetler `engine/manifest.json` dosyasında.
2. Derleme ve testler:
   ```powershell
   dotnet build src/FullDPI/FullDPI.csproj -c Release
   dotnet run --project tests/FullDPI.PolicyTests
   ```
3. Yayın ve kurulum dosyası:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Publish.ps1
   ISCC.exe installer/FullDPI.iss
   ```

### Android
Gereksinimler: Android Studio (JDK 17+), Android SDK 36.

```powershell
cd android
.\gradlew.bat testDebugUnitTest assembleDebug
```
APK: `android/app/build/outputs/apk/debug/app-debug.apk`. Ayrıntılar: [android/README.md](android/README.md).

## Proje yapısı

```
src/FullDPI/        Windows uygulaması (.NET 8, WPF, WPF-UI)
  Services/         Paket motoru, seçici DNS proxy, bağlantı testi, C# paket motoru
tests/              Politika, DNS ve paket testleri
scripts/            NRPT kuralları ve yayın betikleri
installer/          Inno Setup kurulum betiği
engine/             GoodbyeDPI / WinDivert (üçüncü taraf, lisanslarıyla)
android/            Android uygulaması (Kotlin, harici kütüphane yok)
docs/               Teknik notlar, performans ve doğrulama kayıtları
```

## Sınırlar

- **VPN değildir.** IP adresinizi gizlemez.
- **Ağdan ağa fark olabilir.** Testler tek bir İSS hattında yapıldı. Otomatik profil seçimi farklı ağlara uyum sağlamak için var.
- **Tarayıcıda Güvenli DNS** açıksa masaüstündeki DNS yönlendirmesi atlanabilir.
- **Android:** Yalnızca Android 10 ve üstü. Ses desteği deneyseldir. Yalnızca IPv4 desteklenir.
- **iPhone desteklenmez.**
- **WinDivert kullanan başka bir aracı** aynı anda çalıştırmayın.

## Kaldırma

Windows'ta **Ayarlar → Uygulamalar** üzerinden kaldırın. Kaldırıcı önce ağ kurallarını temizler. Elle temizlik gerekirse yönetici olarak:

```powershell
& 'C:\Program Files\FullDPI\FullDPI.exe' --cleanup
```

## Üçüncü taraf yazılımlar

- [GoodbyeDPI](https://github.com/ValdikSS/GoodbyeDPI) (Apache 2.0)
- [WinDivert](https://github.com/basil00/WinDivert) (LGPL v3 / GPL v2)
- [WPF-UI](https://github.com/lepoco/wpfui) (MIT)

Lisans metinleri `engine/` klasöründe ve `THIRD-PARTY-NOTICES.md` dosyasında.

## Sorumluluk reddi

Bu proje eğitim ve kişisel kullanım amaçlıdır. Kullanımından doğan sorumluluk kullanıcıya aittir. Bulunduğunuz yerdeki yasalara uymak sizin sorumluluğunuzdadır.
