# FullDPI 1.3.0 — performans kaydı

7 Kasım 2026. Kurulu sürüm 1.3.0, bağlantı hazır ve Discord HTTP/2 API,
güncelleme manifesti ve Gateway sonucu başarılı. Profil: SniAutoTtl.

## Uygulanan değişiklikler

- Tek seçim göstergesi, 220 ms RenderTransform animasyonu; bitince sürekli animasyon çalışmaz.
- Değişmeyen kartlar ve listeler tekrar hesaplanmaz. Durum JSON'u değişmedikçe yeniden ayrıştırılmaz.
- Dashboard 1 s, diğer sayfalar 2 s, gizli/küçültülmüş pencere 5 s kontrol aralığı.
- Bulanıklık shader'ları yerine radyal geçişler; gözetmen kontrolleri 1 s.
- DNS: TTL yaşlandırmalı, süre dolumu denetimli 128 cevaplık önbellek; en çok
  1 MiB cevap verisi, ayrıca anahtar/nesne ek yükü. EDNS limiti ve TCP fallback
  korunur. TCP DNS bir bağlantıda çok soru taşır, uzunluk ve mesaj tek yazımla gönderilir.
- Otomatik profil sırası daha az sahte paket üreten seçeneklerle başlar.
  Yalnızca doğrulanan profil, ağ ve DNS sağlayıcısına göre 24 saat hatırlanır;
  sonraki bağlantıda tekrar doğrulanır. Başarısızsa diğer profiller denenir.
- Dağıtılan motorun TLS istisnalı `--max-payload 1200` filtresi büyük şifreli
  veri paketlerini kullanıcı moduna taşımadan geçirir. Büyük TLS el sıkışmaları
  ve HTTP GET/POST istisnadır. Uygulama, uyumlu istisnayı taşımayan motoru reddeder.

Filtre davranışı [resmî kaynakta](https://github.com/ValdikSS/GoodbyeDPI/blob/0.2.3rc3/src/goodbyedpi.c#L221)
incelendi; dağıtılan DLL'in saf WinDivertHelperEvalFilter işleviyle 8 senaryo
sınandı. Testler sürücü açmadı veya paket göndermedi. 2/8/32 KiB TLS kayıtları
işleme alındı; 1460 baytlık şifreli veri normal çekirdek yolunda kaldı.

## Kısa kaynak örnekleri

Her örnek yaklaşık 15 saniye; normal arka plan trafiği, 32 mantıksal işlemci.
CPU sütunları **tek çekirdek eşdeğeri** yüzdedir.

| İşlem | Önce CPU | Sonra CPU | Önce özel bellek | Sonra özel bellek |
| --- | ---: | ---: | ---: | ---: |
| WPF arayüz | %0,407 | %0,511 | 182,74 MiB | 152,24 MiB |
| Gözetmen/DNS | %0,305 | %0,102 | 25,87 MiB | 24,64 MiB |
| GoodbyeDPI | %0,509 | %0,715 | 0,98 MiB | 0,96 MiB |

Sistem kapasitesine göre toplam CPU iki örnekte de yaklaşık **%0,04**.
Trafik yükü kontrol edilmedi; süreçler yeniden başlatıldı. Nedensel CPU/hız
kazanımı için eş yükte, daha uzun test gerekir. Çalışma kümeleri paylaşılan DLL
sayfaları içerebildiği için yukarıda özel bellek kullanıldı.

93 DNS/politika/önbellek kontrolü, 14 WPF kapanış kontrolü ve 8 native filtre
kontrolü başarılı. Kurulu sürümün bağlantısı açık bırakıldı.

Ham kayıtlar:

- `artifacts/resources-before-v1.3.json`
- `artifacts/resources-after-v1.3.json`
- `artifacts/network-test-v1.3.0.json`
- `artifacts/installed-v1.3.0-status.json`
- `artifacts/native-filter-validation.txt`

Bu çalışma kontrollü bant genişliği veya gerçek ağ paket kaybı ölçümü içermez.
ISP kapasitesi, Wi-Fi, modem, uzak sunucu ve hat kaybı için garanti verilemez.
Sahte paketlerin tasarım gereği düşmesi kullanıcı verisi kaybı değildir.
