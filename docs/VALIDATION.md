# FullDPI 1.3.0 doğrulama kaydı — 7 Kasım 2026

## 1.3.0 performans ve menü göstergesi

- 93 politika/DNS/önbellek/profil kontrolü başarılı: TTL yaşlandırma ve süre
  dolumu, kimlik yenileme, bellek sınırı, EDNS, kalıcı TCP ve üç sağlayıcıda gerçek önbellek isabeti dahil.
- 14 mevcut WPF kapanış/tepsi kontrolü başarılı.
- Dağıtılan WinDivert DLL'inin saf filtre değerlendirme işleviyle 8 kontrol
  başarılı; sürücü açılmadı veya paket gönderilmedi. Büyük TLS 2/8/32 KiB,
  büyük HTTP GET/POST ve ACK işleniyor; 1460 bayt şifreli veri çekirdekte kalıyor.
  Rapor: `artifacts/native-filter-validation.txt`.
- Canlı ağ testi: `artifacts/network-test-v1.3.0.json`; SniAutoTtl ile
  HTTP/2 API, gerçek güncelleme manifesti ve Gateway başarılı, temizlik çıkışı 0.
- Görsel önizleme: `artifacts/ui-preview-v1.3.0.png`.
- Başlangıç örneği: `artifacts/resources-before-v1.3.json`, 15 saniye normal
  arka plan trafiği. CPU değerleri tek çekirdek yüzdesidir; 32 mantıksal işlemcili
  sistem yüzdesi için 32'ye bölünür. Çalışma kümeleri ortak DLL sayfaları içerebilir;
  toplamları benzersiz fiziksel bellek tüketimi değildir.
- Kontrollü bant genişliği veya gerçek ağ paket kaybı testi yapılmadı; böyle
  bir hız artışı/kayıpsızlık iddiası yoktur.
- 1.3.0 installer çıkışı 0; kurulu arayüz ve motor yeniden açıldı. Canlı durum
  hazır/doğrulanmış, profil SniAutoTtl. `artifacts/installed-v1.3.0-status.json`.
- Güncelleme sonrası 15 saniyelik kaynak örneği alındı. Özel arayüz belleği
  182,74→152,24 MiB; iki örnekte toplam sistem CPU'su yaklaşık %0,04.
  Kontrolsüz trafik ve süreçlerin yeniden başlaması nedeniyle nedensel kazanç
  çıkarılmadı. Ayrıntılı tablo ve sınırlar PERFORMANCE.md içindedir.

## 1.2.2 simge güncellemesi

- Referans görsele göre çizilen vektör simgeleri gerçek WPF önizlemesinde incelendi:
  `artifacts/ui-preview-v1.2.2.png`.
- Release/self-contained win-x64 derlemesi ve mevcut 14 WPF kapanış/tepsi kontrolü başarılı.
- Ağ ve DNS kodu değişmedi; sabit yeşil/kırmızı halka ve sayfa animasyonları korundu.

## 1.2.1 arayüz güncellemesi

- Release/self-contained win-x64 yayını: 0 hata, 0 uyarı.
- Dönen yay yerine tam, sabit bağlantı çemberi; bağlıyken yeşil, kapalıyken kırmızı.
- Ana sayfalarda ve alan adı sekmelerinde 220 ms kayma/solma; Windows hareket azaltma tercihi korunur.
- Mevcut 14 gerçek WPF kapanış/tepsi kontrolü tekrar başarılı.
- Kapalı durum gerçek WPF çiziminde görsel olarak incelendi: `artifacts/ui-preview-v1.2.1.png`.
- Motor ikililerinin SHA-256 değerleri 1.2.0 ile aynı. Ağ/politika kodu değişmedi.

## 1.2.0 güncel sonuç

- Release/self-contained win-x64 derlemesi: 0 hata, 0 uyarı; EXE sürümü 1.2.0.0.
- 74 politika/DNS/profil/manifest/süreç testi başarılı. Üç sağlayıcıyla canlı DoH sorguları dahil.
- 14 gerçek WPF pencere yaşam döngüsü kontrolü başarılı; hızlı ve gecikmeli
  temizlik, üst üste çıkış, hata sonrası yeniden deneme, tepsi, işlem sırasında
  çıkış ve kapalı pencereyi yeniden göstermeme senaryoları kapsandı.
- Hatanın kökü: WPF Closing sırasında iç içe Close, ardından kapanan pencereye
  Restore/Show çağrısı. Temizlik ve son Close, Background önceliğiyle olayı
  izleyen Dispatcher turuna taşındı. WPF-UI TitleBar'ın ContentRendered
  sırasında sıfır HWND görmesi de bu sıralamayla önlendi.
- Önceki sürümde HTTP/1.1 testi başarılıyken HTTP/2 ALPN içeren TLS bağlantısı
  sıfırlanıyordu. Discord Rust güncelleyicisinde aynı hata canlı olarak tekrarlandı.
- GoodbyeDPI 0.2.3rc3-2 resmî ön sürümü ve SNI bölme profilleri eklendi.
  WinDivert sürücüsünün Authenticode durumu Valid; dağıtılan dosya özetleri manifestle eşleşiyor.
- Son geçici canlı test: 18:14:50 Türkiye saati; SniAutoTtl, HTTP/2 API, gerçek
  manifest (full/modules/required_modules/metadata_version şeması), TLS ve
  Gateway Hello başarılı; temizlik sonrası süreç çıkışı 0.
- **Gerçek Discord istemcisi** aynı ağda 18:06:37'de update-failure döngüsünden
  `launching` durumuna geçti; 18:06:40'ta kendi Gateway bağlantısı `CONNECTED`
  oldu. Ana pencere normal boyutu 1555×1080 idi; güncelleyici başlığı yoktu.
  Kullanıcı sohbetleri doğrulama için okunmadı.
- Inno Setup 1.2.0 paketi derlendi ve mevcut Program Files kurulumuna
  uygulandı. Installer çıkışı 0, kurulu EXE ProductVersion 1.2.0 ve
  FileVersion 1.2.0.0. Yeni kurulu arayüz `--connect` ile açıldı.
- Kurulu sürümde 18:16:44'te SniAutoTtl ile tüm erişim alanları doğrulandı;
  arayüz, gözetmen ve motor Program Files altından çalışır durumda bırakıldı.
  Kayıt: `artifacts/installed-v1.2-status.json`.

Kanıtlar: `artifacts/network-test-v1.2-final.json`,
`artifacts/discord-client-success.txt`, `artifacts/ui-lifecycle-tests-v1.2.txt`.
Diğer ISS'ler, yeni güncelleme paketinin gerçekten kurulması (bu istemci güncel
olabilir) ve sesli görüşme/UDP bu sonuçtan çıkarılamaz.

## Önceki 1.1.0 doğrulaması (tarihçe; masaüstü başarısı olarak yorumlanmamalı)

- .NET SDK 8.0.415 ile Release derlemesi ve self-contained win-x64 yayını başarılı.
- Son yayın derlemesi: 0 hata, 0 uyarı.
- Yayın .NETCore ve WindowsDesktop çalışma zamanları: 8.0.33.
- 56 otomatik doğrulama başarılı: alan adı normalizasyonu/IDN, URL/IP/geçersiz
  karakter reddi, alt alan istisnası, üst hedefin koruyucu elenmesi, alan adı sınırı,
  tekilleştirme, banka/kamu istisnaları, özel DNS ve komut girdisi doğrulaması;
  dört otomatik profilin seçiciliği; DNS paket ayrıştırma ve yanıt eşleşmesi;
  hatalı paketlere güvenli yanıt; loopback UDP ve TCP hedef dışı sorgu reddi;
  hedeflerde HTTPS/SVCB filtreleme; canlı Cloudflare/Google/Quad9 DoH sorguları.
- Win32 Job Object üzerinde gerçek bir zararsız PowerShell alt işlemiyle iki
  kontrol başarılı: açık handle sırasında süreç yaşar, handle kapanınca süreç sonlanır.
- PowerShell betiklerinin AST sözdizimi kontrolü başarılı.
- XAML XML denetimi ve yönetici manifesti denetimi başarılı.
- Yayındaki motor/lisans dosyalarının SHA-256 değerleri manifestle aynı.
- Resmî GoodbyeDPI 0.2.2 WinDivert64.sys Authenticode durumu: Valid.
- Inno Setup 6.7.3 ile kurulum betiği ve Pascal kaldırma kodu derlendi.
- Gönderilen logo PNG ve Windows çok boyutlu ICO olarak paketlendi; pencere,
  EXE, tepsi ve installer aynı logoyu kullanır.
- Gerçek WPF çizimiyle arayüz önizlemesi üretildi ve görsel olarak incelendi:
  `artifacts/ui-preview-v1.1.png`. Bu bir tasarım maketi değil, uygulamanın çizimidir.

## Canlı ağ sonucu

Kullanıcının bildirdiği Türk Telekom bağlantısında başlangıçta sistem DNS'i
`discord.com` / `updates.discord.com` için `195.175.254.2` döndürdü. Bu uç
noktanın sertifikası kendinden imzalı `localhost.localdomain` idi.
DoH gerçek Discord IP'leri döndürdü. Eski motorla doğru IP'ye TLS bağlantısı sıfırlandı.

Yeni sürüm yönetici olarak geçici testte çalıştırıldı. Otomatik TTL profili ile:

- Discord API JSON yanıtı doğrulandı.
- `updates.discord.com` ve `dl.discordapp.net` TLS erişimi doğrulandı.
- Gateway WebSocket bağlantısı açılıp Discord Hello (`op=10`) alındı.
- Normal durdurma ve NRPT temizliği tamamlandı; test süreci 0 koduyla çıktı.

Makine raporları: `artifacts/network-test-v1.1.json` ve son sürüm için
`artifacts/network-test-v1.1-final.json`. Son başarılı test 7 Kasım 2026,
17:45:51 Türkiye saati; tarayıcı uyumluluğu açık, ilk aday Otomatik TTL.
Testin ardından sistem DNS çözümü eski yoluna döndü;
test bağlantısı açık bırakılmadı.

Diğer internet sağlayıcılarında erişim, Discord güncellemesinin gerçekten
kurulması, sesli görüşme/UDP, tarayıcıda elle seçilmiş DoH/ECH davranışı,
Windows başlangıç görevi ve kurulum/kaldırmanın uçtan uca çalışması henüz
doğrulanmadı. Gerçek arayüz çökmesi/işletim sistemi çökmesi kabul testleri
README.md içinde belirtilmiştir. Adaptör DNS adresleri kod tarafından değiştirilmez.
