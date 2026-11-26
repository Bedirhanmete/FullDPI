# FullDPI 1.4.0 — aşama 1: paket motoru ve kompakt arayüz

Mevcut watchdog, oturum günlüğü, NRPT/DoH, erişim doğrulaması ve güvenli kapanış korunur. `GoodbyeDPI` varsayılan motor olarak kalır. Ana ekrandaki ikinci seçenek veya Genel Ayarlar → Paket motoru ile `C# WinDivert` seçilebilir. İki motor aynı anda çalıştırılmaz. Motor ve alan adı ayarlarını değiştirmeden önce bağlantıyı kesin.

## Tam kaynak

- `src/FullDPI/Services/DpiBypassWorker.cs`: WinDivert yaşam döngüsü, kuyruk ayarları, paket döngüsü ve gönderim sırası.
- `src/FullDPI/Services/PacketManipulator.cs`: IPv4/IPv6 ayrıştırması, segment oluşturma ve sahte paketler.
- `src/FullDPI/Services/SniFilterEngine.cs`: TLS ClientHello SNI aralığı ve tahsis yapmayan hedef kontrolü.
- `src/FullDPI/Services/WinDivertNative.cs`: x64 WinDivert 2.2 ABI ve P/Invoke.
- `src/FullDPI/Services/PacketSettings.cs`: saklanan seçenekler.
- `src/FullDPI/Services/DpiEngineService.cs`: mevcut watchdog ile entegrasyon.

Bu dosyaların kesintisiz tam metinleri `artifacts/FullDPI-1.4.0-Paket-Motoru-Tam-Kod.md` içinde de sunulur. Derlemede `AllowUnsafeBlocks=true` ve uygulamanın `engine` dizinindeki x64 WinDivert DLL/sürücüsü kullanılır; DLL çalışma dizininden veya PATH üzerinden aranmaz.

## Uygulanan davranış

- SNI başlangıç/bitiş indisleri TCP yüküne göredir. Bölme noktası `start + (end-start)/2` olur. Önce ikinci segment, sonra birinci segment gönderilebilir. Sıra numarası taşması modülerdir; FIN/PSH yalnızca son segmentte kalır. IP/TCP seçenekleri ve desteklenen IPv6 uzantıları korunur. Gerçek segmentlerin checksum değerleri tekrar hesaplanır.
- Sahte TLS paketi özgün sequence numarasını taşır, rastgele yük ve düşük TTL kullanır. İstenirse TCP checksum hesaplandıktan sonra kasıtlı bozulur ve tamamlanmış checksum bayrağı korunur. Gerçek yük değiştirilmez. TTL tek başına sunucuya ulaşmama garantisi değildir; yakın hedeflerde geçerli checksum ile sahte veri bağlantıyı bozabilir.
- QUIC seçeneği açıkken giden UDP 443 yeniden gönderilmez. **Sistem genelidir; alan adı istisnalarını da etkiler.** Varsayılan kapalıdır. TCP fallback zamanlaması istemciye bağlıdır; UDP-only uygulamalar çalışmayabilir. QUIC başlığından güvenilir SNI çıkarılmadığı için bu seçenek hedefe özgüymüş gibi gösterilmez.
- Deneysel ses seçeneği yalnızca kullanıcının verdiği Discord ses sunucusu IP adreslerinde, 50000–65535 portlarında tanınan IP-discovery/DTLS ClientHello paketlerini işler. Bütün yüksek UDP trafiği Discord varsayılmaz. 256 yuvalı sabit sınırlayıcı en fazla her yuvaya 60 saniyede bir sahte paket ekler; çakışma eklemeyi bastırır. Gerçek el sıkışması her zaman ayrıca gönderilir. RTP/ses yükü değiştirilmez. Otomatik ses sunucusu keşfi yapılmaz. Bu deneysel özellik RTC Connecting çözümü olarak doğrulanmadı.
- `WinDivertSetParam`: kuyruk uzunluğu 8192 paket, süre 2048 ms, kapasite 4194304 bayt. Bir ayar reddedilirse motor başlatılmaz. Süre ayarı paketlere 2048 ms kasıtlı gecikme eklemez; yoğunlukta kuyrukta kalabilme eşiğidir. 4 MB veya 8192 sınırının önce dolanı belirleyicidir; 1 Gbps/kayıpsızlık garantisi değildir.
- Dört tampon `ArrayPool<byte>` üzerinden başlangıçta kiralanır, döngü boyunca sabitlenir ve kapanışta temizlenerek iade edilir. Paket başına Task, string veya byte[] oluşturulmaz. Döngüde log yazılmaz; sayaçlar oturum sonunda yazılır. Tek alma iş parçacığı kullanılır; batch I/O henüz uygulanmadı.
- Verilen geniş örnek filtre yerine TCP ClientHello başlangıçlarına daraltılmış filtre kullanılır. ACK, normal şifreli veri ve düz HTTP 80 trafiği çekirdekte kalır. QUIC ve ses dalları yalnızca ilgili seçenek açıkken eklenir. Kullanıcı modunda SNI hedef listesi tekrar kontrol edilir; hedef dışı ClientHello değiştirilmeden gönderilir. İstisnalar mevcut `DomainPolicy.Effective` ile önceden çıkarılır.
- Tamamı tek TCP paketinde/tek TLS kaydında bulunmayan ClientHello, şifreli SNI/ECH, IP fragmentleri ve desteklenmeyen IPv6 başlıkları değiştirilmeden geçer. TCP akışı yeniden birleştirilmez; bu bağlantılarda aşım başarısı vaat edilmez. Bu özellikle büyük tarayıcı ClientHello mesajlarında önemlidir.
- Durdururken `WinDivertShutdown(RECV)` bloklanan okumayı açar; kuyruktaki gerçek paketler yeniden gönderilerek boşaltılır. Döngü hata alırsa kendi handle'ını hemen kapatır. Watchdog sonrasında yalnızca kendi DNS kurallarını ve sahip olduğu sürücü durumunu temizler. Sahte gönderim hataları gerçek paketin gönderilmesini engellemez; segment gönderimi başarısızsa özgün paket denenir. Sayaçlar gönderim hatalarını ölçer, uçtan uca paket kaybını ölçmez.

## Doğrulama — 10 Kasım 2026

- 138 politika/DNS/paket kontrolü ve 14 gerçek WPF pencere yaşam döngüsü kontrolü geçti.
- Sentetik IPv4/IPv6 paketlerinde özgün yükün tam yeniden birleşmesi, sıra numarası taşması, FIN/PSH, bağımsız TCP checksum doğrulaması ve kasıtlı bozuk checksum sınandı. Native WinDivert filtre yardımcısı gerçek DLL üzerinden test edildi; bu bir canlı trafik testi değildir.
- Isınma sonrası 10.000 SNI ayrıştırma + segment oluşturma tekrarında yönetilen bellek tahsisi sıfır ölçüldü. Bu, tüm uygulama veya işletim sisteminde sıfır GC garantisi değildir.
- Canlı C# motor testinde ters SNI bölme + TTL 5 + bozuk checksum sahte TLS kullanıldı. Discord HTTP/2 API, gerçek güncelleme manifesti ve Gateway başarılıydı: `artifacts/native-network-v1.4.0.json`.
- Motor günlüğü: 7 paket alındı, 5 SNI bölündü, 5 sahte gönderildi, 0 gönderim hatası. QUIC trafiği gözlenmedi; QUIC drop davranışı sentetik native filtre kontrolleriyle sınandı. Sesli görüşme ve 1000 Mbps yük testi yapılmadı. Diğer İSS hatları test edilmedi.
- Canlı test bitiminde FullDPI NRPT kuralları kalmadığı doğrulandı. Mevcut DNS çözümleyici değiştirilmedi; 4. ve 5. aşama başlatılmadı.

API kaynağı: https://reqrypt.org/windivert-doc.html (WinDivert 2.2, Address, Send, Shutdown, SetParam ve Performance bölümleri).
