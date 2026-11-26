# FullDPI 1.4.0

Windows 11 için .NET 8 / WPF / WPF-UI 4.0.2 tabanlı seçici DPI ve DNS yöneticisi.
Mica pencere, koyu/açık tema, yeşil/kırmızı koruma düğmesi, süre ve DNS göstergesi,
hedef/istisna listeleri, sistem tepsisi ve yükseltilmiş başlangıç görevi içerir.

Bu çalışma alanında hazır çıktı: `artifacts/installer/FullDPI-1.4.0-Setup.exe`.
Kurulumsuz self-contained çıktı: `artifacts/publish-v1.4.0/FullDPI.exe` (yanındaki dosyalarla birlikte).
Resmî GoodbyeDPI 0.2.3rc3-2 motoru (upstream ön sürüm) ve lisansları eklenmiştir; SHA-256 kayıtları
`engine/manifest.json` içindedir. Yayın çalışma zamanı .NET 8.0.33'tür.

## 1.4.0: seçilebilir C# paket motoru ve kompakt arayüz

Referans görseldeki tek panel düzeni, büyük yeşil/kırmızı düğme, DNS seçimi,
motor seçimi ve hedef/istisna sekmeleri eklendi. Diğer sayfalar sol üst menüden açılır.
Yeni C# WinDivert motoru tam SNI ortasından bölme, ters gönderim, düşük TTL/sahte
checksum, isteğe bağlı sistem geneli QUIC engeli ve açık IP listesiyle sınırlı
deneysel ses el sıkışması desteği sunar. Mevcut GoodbyeDPI varsayılan kalır.
Kuyruk ayarları 8192 paket / 2048 ms / 4 MB; normal şifreli veri çekirdekte kalır.
Tam kaynak, sınırlar ve doğrulama: [PACKET-ENGINE.md](PACKET-ENGINE.md).
Otomatik kalibrasyon ve Split-DNS değişiklikleri sonraki aşamaya bırakıldı.

## 1.3.0: kayan menü göstergesi ve daha az tekrar işleme

- Kenardaki seçim çubuğu tek bir öğe olarak menüler arasında 220 ms kayar.
  Hızlı tıklamalarda o anki konumdan yeni hedefe gider; Windows hareket azaltma tercihi korunur.
- Durum değişmedikçe kartlar yeniden güncellenmez; durum dosyası yalnızca
  değiştiğinde okunur. Gösterge açıkken süre saniyelik, diğer sayfalarda kontrol
  iki saniyelik, tepside beş saniyeliktir. Gözetmen kontrolleri saniyeliktir.
- Arka plandaki pahalı bulanıklık efektleri hafif radyal geçişlere dönüştürüldü.
- DNS önbelleği en fazla 128 cevap ve 1 MiB cevap verisi tutar; anahtar ve
  nesne ek yükü ayrıca vardır. Süre en küçük kayıt TTL'i veya 120 saniyeden
  kısa olanıdır. TTL yaşlandırılır, istek kimliği yenilenir; sıfır TTL, kesilmiş
  ve hata yanıtları saklanmaz. EDNS boyutu dikkate alınır. TCP bağlantısı birden
  fazla DNS sorusuna hizmet verir; uzunluk ve yanıt tek yazımla gönderilir.
- Otomatik mod önce sahte paket üretmeyen profilleri sınar; gerektiğinde daha
  uyumlu profillere geçer. Sadece tüm erişim testleri geçen profil ağın özetiyle
  24 saat saklanır ve yeniden doğrulanır. En fazla sekiz ağ kaydı tutulur.
- `--max-payload 1200` yalnızca dağıtılan yeni motorun **TLS el sıkışması
  istisnası doğrulandıktan sonra** kullanılır. Böylece büyük şifreli veri
  paketleri kullanıcı moduna taşınmaz; büyük ClientHello işlenmeye devam eder.
  Bu davranış eski 0.2.2 ile karıştırılmamalıdır. Hem başlangıç hem yayın betiği
  uyumsuz motoru reddeder. Native WinDivert filtre testleri 2/8/32 KiB TLS
  kayıtlarını ve normal veri akışının çekirdekte kalmasını doğrular.

Kaynak ölçümleri `artifacts/resources-before-v1.3.json` ve güncelleme sonrası
raporda bulunur. Bunlar normal arka plan trafiğindeki kısa örneklerdir;
kontrollü bant genişliği veya paket kaybı ölçümü değildir. Sıfır paket kaybı
ya da ISP hız artışı garanti edilmez. Sahte paketlerin tasarım gereği düşmesi,
kullanıcı verisinin kaybolduğu anlamına gelmez. TCP/MTU/IPv6 sistem ayarları değiştirilmez.
Ayrıntılı ölçüm ve doğrulama: [PERFORMANCE.md](PERFORMANCE.md).

## 1.2.2: referans simgeleri

İlk arayüz görselindeki biçimler temel alınarak ev, pencere/küre, veritabanı/kaide,
dişli, bilgi, güç ve yenileme simgeleri vektör olarak çizildi. Kaynak:
`src/FullDPI/Assets/ReferenceIcons.xaml`. İnce çizgi, yuvarlak uç ve sabit çizim
oranları font sürümünden bağımsızdır; menü simgeleri açık/koyu temaya uyar.
Sabit durum halkası ve sayfa geçişleri korunur.

## 1.2.1: sabit bağlantı halkası ve sayfa geçişleri

Bağlantı halkası tam bir çemberdir: bağlıyken yeşil, kapalıyken kırmızı; dönmez.
Ana menü sayfaları ve hedef/istisna sekmeleri arasında 220 ms kayma/solma geçişi
vardır. Hızlı seçimlerde önceki animasyon değiştirilir. Windows istemci alanı
animasyonları kapalıysa hareket azaltma tercihi izlenir. Ağ motoru ve DNS
davranışı 1.2.0 ile aynıdır.

## 1.2.0: gerçek Discord güncelleyicisi ve güvenli çıkış

1.1 sürümünde HTTP/1.1 kontrolleri geçerken HTTP/2 duyurusu içeren TLS
bağlantıları sıfırlanabiliyordu. Discord'un gerçek Rust güncelleyicisinde bu
fark `Update failed` döngüsüne yol açıyordu. Motor SNI bölme destekli resmî
0.2.3rc3-2 sürümüne yükseltildi. Yeni otomatik mod SNI ve birleşik sahte paket
profillerini de dener. Global QUIC/RST engellemesi eklenmedi.

Bağlantı testi artık HTTP/2, gerçek `/distributions/app/manifests/latest`
manifestinin şeması ve Gateway Hello kontrolünü içerir. Kök URL'nin 403/404
dönmesi güncellemenin çalıştığına kanıt sayılmaz. İstemci sürümü varsa yerel
updater günlüğünden yalnızca sayısal olarak okunur; test kullanıcının kurulum
kimliğini kopyalamaz. Güncelleme denetimi gerçekten geçip `launching` ve
Gateway `CONNECTED` aşamaları kullanıcının Discord günlüğünde görüldü.
Kanıt: `artifacts/discord-client-success.txt`.

Kapanışta WPF `Closing` olayı içinde yeniden `Close` çağrılması kaldırıldı.
Temizlik ve son kapatma olay bittikten sonra Background önceliğiyle çalışır;
kapalı pencere yeniden gösterilmez, tekrarlanan çıkış tek temizlik yapar.
14 gerçek WPF yaşam döngüsü kontrolü `artifacts/ui-lifecycle-tests-v1.2.txt`
dosyasındadır. Normal kullanıma ek olarak `--connect` uygulamayı açıp bağlanır;
bu seçenek başlangıç tercihini kalıcı olarak değiştirmez.

## 1.1.0 ile Discord düzeltmesi

Bu makinedeki incelemede sistem DNS'i `discord.com` ve `updates.discord.com`
için `195.175.254.2` döndürdü; uç noktanın sertifikası Discord'a ait değildi.
Cloudflare DoH farklı, gerçek Discord IP'leri döndürdü. Doğru IP'ye eski
motorla yapılan TLS bağlantısı da sıfırlandı. Şifreli DNS ve Otomatik TTL profili
ile yönetici olarak yapılan testte Discord API, güncelleme sunucularının TLS
erişimi ve Gateway WebSocket Hello doğrulandı. Test sonunda kurallar temizlendi.

Yeni sürümü kurup **Cloudflare + Otomatik** seçimiyle bağlanın; Discord'u tepsi
dahil tamamen kapatıp açın. `discordapp.net`, `discord.media`, `discordcdn.com`
hedeflere eklendi. Eski ayarlarda Discord hedefleniyorsa eksik alan adları
eklenir; istisnalar korunur. Alan adı yöneticisinde **Discord listesi** düğmesi
de bulunur. Başarısız test yeşil "AKTİF" olarak gösterilmez.

Bu sonuç tek Türk Telekom bağlantısına aittir. TurkNet, Superonline, Vodafone,
diğer Türk Telekom hatları ve mobil ağlar ayrıca test edilmelidir. Otomatik
profil seçimi bu ağlara uyarlanmak içindir; evrensel başarı garantisi değildir.
Güncelleme sunucusunun TLS erişimi, güncellemenin gerçekten kurulması veya
sesli görüşmenin çalışması anlamına gelmez.

## Derleme ve kurulum

Windows x64, .NET 8 SDK ve Inno Setup 6 gerekir.

1. `engine/README.md` uyarınca resmî GoodbyeDPI x64 dosyalarını ve lisanslarını ekleyin.
2. `dotnet build src/FullDPI/FullDPI.csproj -c Release`
3. `dotnet run --project tests/FullDPI.PolicyTests`
4. `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Publish.ps1`
5. `ISCC.exe installer/FullDPI.iss`

Üç sağlayıcıyla gerçek DoH testleri için:
`dotnet run --project tests/FullDPI.PolicyTests -- --network`.
Bu testler yüksek, geçici loopback portları kullanır; adaptör/NRPT değiştirmez.

Kurulum çıktısı `artifacts/installer` içindedir. Self-contained yayın .NET çalışma
zamanını içerir. Installer yönetici yetkisi ister; Program Files'a kurar ve
başlat menüsü/isteğe bağlı masaüstü kısayolu oluşturur. Üretim dağıtımında EXE,
kurulum ve üçüncü taraf bağımlılıklarını doğrulayın ve kendi dosyalarınızı imzalayın.

## Seçici politika

- Motor yalnızca etkin hedefleri içeren `%ProgramData%\FullDPI\custom_blacklist.txt`
  ile başlatılır. Hedef, HTTP Host/TLS SNI üzerinden alt alan adlarını da kapsar.
- İstisna ve hedef çakışırsa istisna kazanır. Örneğin `discord.com` hedefi ile
  `safe.discord.com` istisnası birlikteyse **discord.com hedefi tamamen devre dışıdır**.
  GoodbyeDPI negatif alt alan adı kuralları sunmadığından bu koruyucu davranış gereklidir.
- `.bank`/`.banka` ve bilinen Türk banka adresleri başlangıç istisnalarıdır;
  bütün bankaları otomatik tanıdığı iddia edilmez. Liste kullanıcı tarafından genişletilebilir.
- DNS yalnızca etkin hedefler için Windows NRPT kurallarıyla yerel
  `127.0.0.1:53` UDP/TCP dinleyicisine gönderilir. Bu dinleyici Cloudflare,
  Quad9 veya Google'a DoH (HTTPS/443) ile bağlanır. Sertifika doğrulaması açıktır;
  sağlayıcıya bilinen IP'leri üzerinden bağlanırken gerçek HTTPS adı/SNI korunur.
  Özel IP sağlayıcısı UDP/TCP 53 kullanır. Adaptör IPv4/IPv6 DNS ayarları
  değiştirilmez; istisnalar ve diğer alan adları mevcut DNS yolunu kullanır.
  Bu yolun mutlaka ISP DNS'i olması gerekmez: kullanıcı/VPN DNS'i olabilir.
- GoodbyeDPI'nin `--dns-addr` seçeneği alan adına göre seçici değildir. Bu yüzden
  global DNS yönlendirmesi eklenmez. Yerel dinleyici hedef dışı soruları reddeder.
- Otomatik mod önce SNI bölme ve yalnızca bölme; ardından otomatik TTL ve
  gerekirse sıra numarası, sağlama toplamı ve birleşik sahte paket
  profillerini dener. Her profilde Discord DNS/HTTP2/manifest/Gateway
  testi yapılır. Başarılı profilde durur. Sonuç başarısızsa motor çalışır durumda
  kalabilir, ancak arayüz erişimin doğrulanamadığını açıkça gösterir.
- Profiller `-f 2 -e 2 --native-frag --reverse-frag --blacklist <dosya>` tabanını
  kullanır. Yeni motorda TLS istisnası olan `--max-payload 1200` filtresi toplu
  verinin çekirdekte kalmasını sağlar; büyük TLS ClientHello atlanmaz.
  Sabit TTL yalnızca kullanıcı ilgili profili seçerse uygulanır.
- Tarayıcı uyumluluğu açıkken yalnızca hedeflerde SVCB/HTTPS (64/65) DNS
  sorularına boş başarılı yanıt döner. Bu, ECH duyurusunun SNI eşleştirmesini
  engellemesini azaltır. A/AAAA ve istisnalar değişmez. Global QUIC engeli yoktur.
- Liste ve ağ ayarları bağlantı açıkken kilitlenir; değişiklik için bağlantıyı kesin.
  Mevcut NRPT/kurum/VPN kuralları bulunursa bağlantı güvenli biçimde reddedilir.

## Yaşam döngüsü ve kurtarma

Arayüz, motoru bağımsız bir yükseltilmiş gözetmen (`FullDPI.exe --worker`) üzerinden
başlatır. Gözetmen ana işlemin PID ve başlangıç zamanını doğrular. Gizli motor
`UseShellExecute=false`, `CreateNoWindow=true` ile çalışır. Win32 Job Object motoru
gözetmen öldüğünde sonlandırır. Gözetmen arayüz kaybolduğunda normal temizliği yapar;
motor kendiliğinden durursa arayüz de bağlantıyı pasif gösterir.
Yerel DNS proxy gözetmenin içinde çalışır. Temizlik NRPT kurallarını kaldırdıktan
sonra proxy kapatılır. Bağlantı kontrolü `connection.json` dosyasına yazılır;
tanılama sayfası kayıtları gösterebilir ve metin dosyası olarak dışarı aktarabilir.

DNS kuralları eklenmeden önce kalıcı oturum günlüğü yazılır. Temizlik yalnızca
oturum etiketine ait NRPT kurallarını kaldırır ve `ipconfig /flushdns` çalıştırır.
WinDivert sürücüsü sadece bu kurulumun tam sürücü yoluna aitse ve bağlantı öncesinde
mevcut değilse durdurulup silinmek üzere işaretlenir. Başka uygulamaların mevcut
WinDivert servisi durdurulmaz. WinDivert kullanan başka araçları aynı anda
başlatmayın; sürücü kaynakları Windows'ta paylaşılabilir.

Elektrik kesilmesi, tüm süreçlerin birlikte öldürülmesi veya işletim sistemi
çökmesi anında kullanıcı modu kodunun temizliği garanti edilemez. Yarım kalan
oturum sonraki uygulama açılışında, yeniden bağlantıdan önce temizlenir.
Elle kurtarma için yönetici olarak:

```powershell
& 'C:\Program Files\FullDPI\FullDPI.exe' --cleanup
```

Bu komut çalışan arayüze çıkış bildirir, gözetmenin temizliğini bekler, kalmış
uygulama kurallarını kaldırır ve başlangıç görevini siler. Başarısızsa sıfırdan
farklı çıkış kodu döner. Kaldırıcı aynı komutu dosyaları silmeden önce çalıştırır;
temizlik başarısızsa kaldırmayı durdurur. Genel `taskkill /IM goodbyedpi.exe` veya
başkalarının WinDivert servislerini körlemesine silmez.

Oturum/günlük dizini `%ProgramData%\FullDPI` yalnızca Administrators ve SYSTEM
erişimiyle korunur. Kişisel listeler `%LocalAppData%\FullDPI\settings.json` içindedir.
Kaldırma tanılama ve kullanıcı ayarlarını saklar. Başlangıç tercihi mevcut yönetici
kullanıcı için etkileşimli, en yüksek yetkili Scheduled Task oluşturur; otomatik
başlatma otomatik bağlantı başlatmaz. Başlangıç görevini değiştirmek için ayarları kaydedin.

## Geliştirici tanılaması

Yönetici olarak `FullDPI.exe --network-test <tam-rapor-yolu.json>` mevcut FullDPI
oturumunu güvenli biçimde kapatır, geçici bağlantı testi yapar, JSON raporu yazar
ve test kurallarını temizler. Başarı kodu 0, doğrulanamayan erişim 2, hata 1'dir.
`--render-preview <tam-png-yolu>` pencere göstermeden varsayılan arayüzü çizer;
DNS, sürücü ve tepsi oluşturmaz. Önizleme: `artifacts/ui-preview-v1.1.png`.
`--ui-lifecycle-test <tam-rapor-yolu.txt>` DNS değiştirmeden WPF kapanışını sınar.
`--network-test <rapor.json> --hold-seconds 180` gerçek istemciyi gözlemek için
test bağlantısını en fazla 600 saniye açık tutar, ardından temizler.

## Sınırlar ve elle kabul testi

Bu bir VPN değildir; IP adresini gizlemez. Özel DoH kullanan tarayıcılar NRPT'yi
atlayabilir. Şifreli SNI/ECH, QUIC/HTTP3, SNI'siz TLS ve IP tabanlı engeller
alan adı seçimini sınırlar. Hedef dışı trafiği engellememek için global QUIC
engelleme ve `--allow-no-sni` kullanılmaz. Discord sesli görüşmesi gibi UDP
özellikleri veya ek CDN adresleri ayrıca değerlendirilmelidir.

Dağıtımdan önce Windows 11 test makinesinde:

1. Yönetici başlatma, Mica/tema, tepsi, normal kapatma ve başlangıç görevini doğrulayın.
2. Bağlanmadan önce/sonra `Get-DnsClientServerAddress` çıktısını karşılaştırın;
   adaptör DNS adresleri aynı kalmalı. `Get-DnsClientNrptRule` yalnızca etkin hedefleri göstermeli.
3. Bir hedefe ve e-Devlet/banka istisnasına erişin; gerçek DPI seçimini paket yakalamayla doğrulayın.
4. Hedef alt alanını istisnaya alın: üst hedefin etkin listeden kaldırıldığını doğrulayın.
5. Arayüzü Task Manager'dan sonlandırın; gözetmen, motor ve uygulama NRPT kuralları kapanmalı.
6. Motoru sonlandırın; arayüz pasif duruma dönmeli, kurallar temizlenmeli.
7. Gözetmeni ve arayüzü birlikte öldürün, yeniden açın; kalıcı günlük kurtarmasını doğrulayın.
8. Bağlıyken kaldırın; temizliğin, başlangıç görevinin silinmesinin ve sıfır çıkış kodunun doğrulanmasını sağlayın.

Kaynaklar: [GoodbyeDPI](https://github.com/ValdikSS/GoodbyeDPI),
[WPF-UI](https://github.com/lepoco/wpfui/tree/4.0.2),
[Microsoft NRPT](https://learn.microsoft.com/en-us/powershell/module/dnsclient/add-dnsclientnrptrule),
[Cloudflare DoH](https://developers.cloudflare.com/1.1.1.1/encryption/dns-over-https/make-api-requests/),
[Google DoH](https://developers.google.com/speed/public-dns/docs/doh),
[Quad9 DoH](https://www.quad9.org/news/blog/doh-with-quad9-dns-servers/),
[Discord Gateway](https://docs.discord.com/developers/events/gateway).
