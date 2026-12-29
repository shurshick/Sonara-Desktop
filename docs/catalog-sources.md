# Происхождение каталога

Каталог не копировался из агрегатора. Для каждой записи использована главная страница вещателя и публичный URL его потоковой инфраструктуры. Авторизация, токены и обход географических ограничений не применяются.

Последняя техническая проверка: **23 сентября 2026 года**. Метод: `curl -L`, чтение тела 3 секунды. Успех — HTTP 200, аудио MIME и более 1 КБ полученных данных.

| Станция | Страница вещателя | Поток | Результат |
|---|---|---|---|
| Radio Record | https://www.radiorecord.ru/ | `radiorecord.hostingradio.ru/rr_main96.aacp` | 200, `audio/aac` |
| DFM | https://dfm.ru/ | `dfm.hostingradio.ru/dfm96.aacp` | 200, `audio/aac` |
| Европа Плюс | https://europaplus.ru/ | `ep256.hostingradio.ru:8052/europaplus256.mp3` | 200, `audio/mpeg` |
| НАШЕ Радио | https://www.nashe.ru/ | `nashe1.hostingradio.ru/nashe-128.mp3` | 200, `audio/mpeg` |
| Радио Маяк | https://radiomayak.ru/ | `icecast-vgtrk.cdnvideo.ru/mayakfm_mp3_192kbps` | 200, `audio/mpeg` |
| Вести FM | https://radiovesti.ru/ | `icecast-vgtrk.cdnvideo.ru/vestifm_mp3_192kbps` | 200, `audio/mpeg` |
| SomaFM Groove Salad | https://somafm.com/groovesalad/ | `ice1.somafm.com/groovesalad-128-mp3` | 200, `audio/mpeg` |
| Radio Paradise Main Mix | https://radioparadise.com/ | `stream.radioparadise.com/mp3-192` | 200, `audio/mpeg` |
| Radio Swiss Jazz | https://www.radioswissjazz.ch/ | `stream.srg-ssr.ch/m/rsj/mp3_128` | 200, `audio/mpeg`, редирект SRG SSR |

Потоки — внешняя живая инфраструктура: адрес, кодек и доступность могут измениться после проверки. Перед выпуском новой версии нужно запустить `scripts/Verify-Streams.ps1`, удалить неработающие записи и обновить дату. Доступность URL не передаёт права на название, логотип или аудиоконтент; приложение лишь подключается к открытому эфиру по выбору пользователя.
