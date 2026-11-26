# FullDPI Mobil

Türkiye'de DNS zehirleme ve TLS (SNI) tabanlı DPI ile engellenen Discord mobil uygulamasını,
root gerektirmeden çalıştırmak için küçük bir Android uygulaması. Masaüstü FullDPI'nin mobil
karşılığıdır.

## Nasıl çalışır

- Yerel bir HTTP proxy (`127.0.0.1:18119`) açılır.
- Discord uygulamasının trafiği, VPN servisi üzerinden sistem HTTP proxy'sine yönlendirilir.
- Proxy, alan adlarını sistem DNS'i yerine DNS-over-HTTPS (Cloudflare / Google / Quad9) ile çözer.
  ISP'nin döndürdüğü `195.175.254.2` yanıtı kabul edilmez.
- TLS ClientHello kaydı, SNI alanının ortasından bölünerek gönderilir; böylece DPI, SNI'yi tek
  pakette göremez. Yöntem seçimine göre bölme TLS kaydı seviyesinde, TCP seviyesinde veya ikisinde
  birden yapılır.
- Root gerekmez. Diğer uygulamalar etkilenmez; yalnızca Discord VPN'e dahil edilir.

## Gereksinimler

- Android 10 veya üzeri (API 29+).
- Cihazda Discord uygulaması (`com.discord`) yüklü olmalı.

## Kurulum (APK ile)

1. `app-debug.apk` dosyasını telefona kopyalayın.
2. Dosya yöneticisinden APK'ya dokunun. Telefon "Bilinmeyen kaynaklardan uygulama yükleme" izni
   isterse, bu izni dosya yöneticisi veya tarayıcı için verin.
3. Kurulumu tamamlayın ve "FullDPI Mobil" uygulamasını açın.

## Kullanım

1. **DNS** seçeneğini seçin (varsayılan: Cloudflare).
2. **Yöntem** seçeneğini seçin. Önerilen: "TLS kaydı + TCP bölme".
3. **BAŞLAT** düğmesine basın. VPN izni ve (Android 13+ için) bildirim izni istenirse onaylayın.
4. Durum "Bağlı" olduğunda ve test sonucunda "Discord API erişimi başarılı" göründüğünde
   Discord'u açın.
5. Discord'u başlattıktan sonra tamamen kapatıp yeniden açın.
6. Bağlantıyı kesmek için **DURDUR** düğmesine basın.

**Ses (deneysel):** Discord ses sunucularına giden UDP paketleri (genellikle 50000–65535 ve
3478–3481 portları) VPN üzerinden iletilir. Ses sunucusu adları da DoH ile çözülür.

**Sahte paket (önerilen, varsayılan açık):** Yeni bir ses akışı açıldığında, gerçek paketten önce
düşük IP TTL değeriyle (4) 2 adet rastgele 64 baytlık sahte UDP paketi gönderilir; ardından TTL
normale (64) döndürülür. Bu, bazı ağlardaki ses DPI'ını atlatmak için kullanılır. Root gerekmez.
Ses hiç bağlanmıyorsa ana ekrandaki **"Ses için sahte paket (önerilen)"** kutusunu kaldırıp
(veya tersine işaretleyip) BAŞLAT'ı yeniden deneyin; hangi ayarın daha iyi çalıştığını deneyerek
bulun. Ayar telefonda saklanır.

Ses durumu ana ekranda "Ses/UDP: N akış · DNS: M" satırında görünür.

Yöntemler:
- **TLS kaydı + TCP bölme (önerilen):** ClientHello iki TLS kaydına bölünür ve her kayıt ayrı TCP
  yazımıyla gönderilir.
- **Yalnızca TCP bölme:** Ham baytlar SNI ortasından ikiye bölünür.
- **Yalnızca TLS kaydı bölme:** Handshake iki TLS kaydına bölünür, tek TCP yazımıyla gönderilir.

## Sınırlamalar

- Yalnızca Android 10 ve üzeri desteklenir (`VpnService.Builder.setHttpProxy` gereksinimi).
- Yalnızca Discord uygulaması yönlendirilir. Diğer uygulamalar etkilenmez.
- Ses sohbeti deneysel olarak desteklenir (sürüm 0.2). Discord'un ses motoru UDP kullanır; VPN
  üzerinden gelen UDP paketleri uygulama içinde iletilir ve DNS sorguları DoH ile çözülür. Ses
  çalışmazsa aşağıdaki "Sahte paket" seçeneğini değiştirip tekrar deneyin. Görüntülü arama ve
  IPv6 desteklenmez.
- TCP trafiği yalnızca proxy üzerinden çalışır; proxy'yi kullanmayan TCP bağlantıları RST ile
  hemen reddedilir.
- Discord, sistem HTTP proxy'sini kullanmalıdır. Proxy'yi kullanmayan bağlantılar VPN tünelinde
  atılır.
- iPhone desteklenmez.
- Uygulama henüz gerçek bir telefonda test edilmemiştir; yalnızca derlenmiş ve birim testleri
  geçmiştir.
- Ağ operatörünüz farklı bir engelleme yöntemi kullanıyorsa bağlantı kurulamayabilir.

## Derleme

```
gradlew.bat testDebugUnitTest assembleDebug
```

APK: `app\build\outputs\apk\debug\app-debug.apk`

Gerekli: JDK 17+ (Android Studio JBR önerilir), Android SDK (platform 36), build-tools 36.0.0.
`local.properties` içinde `sdk.dir` ayarlı olmalıdır.
