# DeepSeek Ajan

Windows için hafif bir masaüstü asistanı. Sohbet eder, dosya okur ve yazar, web'de arar, sayfa okur, istersen PowerShell komutu çalıştırır. Arkada AllModels üzerinden sansürsüz DeepSeek modeli (`deepseek/deepseek-v4.1-flash-abliterated`) çalışır.

Tek bir `DeepSeekAjan.exe` dosyasıdır. Kurulum, Python ya da ayrı bir ajan çatısı gerekmez. Yanıtlar kelime kelime akar, araçlar modelin kendi araç çağırma desteğiyle çalışır.

## Neler yapabilir

| Araç | Ne yapar | Onay ister mi |
|---|---|---|
| `read_file` | Metin dosyasını okur, uzun dosyaları parça parça | Hayır |
| `write_file` | Dosya oluşturur ya da değiştirir | Evet, önce farkı gösterir |
| `list_dir` | Klasör içeriğini listeler | Hayır |
| `search_files` | Ada ya da içeriğe göre dosya arar | Hayır |
| `open_file` | Dosyayı, klasörü ya da adresi varsayılan programla açar | Yalnızca program ve betiklerde |
| `web_search` | DuckDuckGo'da arar (anahtar gerekmez) | Hayır |
| `fetch_url` | Bir sayfayı indirip okunur metne çevirir | Hayır |
| `run_powershell` | PowerShell komutu çalıştırır | Her zaman, komutun tamamını gösterir |

DuckDuckGo bir doğrulama sayfası gösterirse bu atlatılmaya çalışılmaz, arama Wikipedia üzerinden yapılır.

Dosyaları pencereye sürükleyip bırakırsan içerikleri mesaja eklenir. Üstteki **Hızlı / Düşünerek** seçimi, modelin önce düşünüp düşünmeyeceğini belirler.

## İlk açılış

1. `DeepSeekAjan.exe`'yi çalıştır.
2. Ayarlar penceresi açılır. AllModels API anahtarını yapıştırıp **Kaydet**'e bas.

Anahtar programın içine gömülmez. Windows'un DPAPI şifrelemesiyle yalnızca senin kullanıcı hesabının açabileceği şekilde `%APPDATA%\DeepSeekAjan\key.bin` dosyasında durur. Sohbetler `%APPDATA%\DeepSeekAjan\chats` klasörüne kaydedilir.

Program kendini başlangıca eklemez ve hiçbir yere kullanım verisi göndermez. Ağ trafiği yalnızca AllModels API'sine ve araçların açtığı sayfalara gider.

## Proje yapısı

- `src/DeepSeekAjan.Core`: model istemcisi (akışlı yanıt), araç çağrısı ayrıştırıcı, araçlar, sohbet kaydı. Windows'a bağlı değildir.
- `src/DeepSeekAjan.App`: WPF arayüz (Mica, açık/koyu tema, Markdown görünümü).
- `src/DeepSeekAjan.Harness`: gerçek API'ye karşı uçtan uca deneme.
- `tests/DeepSeekAjan.Tests`: birim testleri.

## Derleme

.NET 8 SDK gerekir. Linux'tan da derlenir.

```bash
dotnet test tests/DeepSeekAjan.Tests
dotnet publish src/DeepSeekAjan.App -c Release -r win-x64 -o publish-out
```

Uçtan uca deneme (anahtar ekrana yazılmaz):

```bash
ALLMODELS_API_KEY_FILE=/anahtar/dosyasi dotnet run --project src/DeepSeekAjan.Harness
```

## Lisans

MIT. Ayrıntılar `LICENSE` dosyasında.
