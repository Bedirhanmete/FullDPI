# GoodbyeDPI motoru (Windows x64)

Bu çalışma alanına resmî GoodbyeDPI 0.2.3rc3-2 x64 ön sürümü ve arşivdeki lisanslar
eklenmiştir. Sürücü Authenticode denetimi `Valid` sonucu vermiştir. Motor bu
geliştirme oturumunda seçici DNS/HTTP2/gerçek Discord istemcisiyle test edilmiştir. SHA-256 kayıtları `manifest.json` içindedir.
İkili dosyalar git tarafından izlenmez. Temiz klonda resmî sürüm arşivini
https://github.com/ValdikSS/GoodbyeDPI/releases/tag/0.2.3rc3 adresinden edinin.
x86_64 klasöründeki şu dosyaları bu klasöre koyun:

- goodbyedpi.exe
- WinDivert.dll
- WinDivert64.sys

Kullandığınız sürümün `--blacklist`, `--native-frag`, `--reverse-frag`,
`--frag-by-sni`, `--auto-ttl`, `--wrong-seq`, `--wrong-chksum`, `--set-ttl`, `-f`, `-e` parametrelerini desteklediğini doğrulayın.
Paketlerken arşivin licenses klasöründeki bütün lisansları bu klasöre ekleyin.
İmzalı sürücüyü değiştirmeyin.
Sürüm ve SHA-256 özetlerini dağıtım kayıtlarınızda saklayın.

Motor yönetici yetkileriyle çalışır. Uygulama yalnızca bu klasördeki sabit
dosya yolunu kullanır; PATH üzerinden motor aramaz.
