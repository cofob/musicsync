# Веб-рендер — требования

Этапы 4 и 5 плана в `TASK.md`: сначала библиотека, потом совпадение с оригиналом на 100 %.

## Требования пользователя (24 декабря 2026)

- Веб-версия нашего рендера как встраиваемая библиотека.
- За образец API взять butterchurn.
- Сделать адаптер, который полностью заменяет butterchurn на наш рендер правкой пары строк в чужом проекте.
- После этого веб-рендер должен повторять оригинальный MilkDrop на 100 %.

## Что должен повторить адаптер

Публичный API butterchurn 2.6.7:

- `butterchurn.createVisualizer(audioContext, canvas, options)`
- `connectAudio(node)`, `disconnectAudio(node)`
- `loadPreset(preset, blendTime)`, `loadExtraImages(images)`
- `setRendererSize(width, height, options)`, `setInternalMeshSize(width, height)`, `setOutputAA(on)`
- `render(options)`
- `launchSongTitleAnim(text)`
- `toDataURL()`, `warpBufferToDataURL()`

Пресеты `butterchurn-presets` — это JSON с формулами на JavaScript и шейдерами на GLSL, а не `.milk`. Адаптер должен принимать и их, и текст `.milk`. Сделано иначе, чем казалось сначала: библиотека записывает JSON обратно в `.milk`, и все пресеты рисует один рендер. Переводятся все 1754 пресета `butterchurn-presets` 2.4.7.

## Предположения, не подтверждены пользователем

- То же ядро Swift и C++, собранное в WebAssembly, и WebGL2. Так и сделано.
- Публикация в `@cofob2/` на npm, только по команде пользователя. Пакет собран, но не опубликован.
- Профиль по умолчанию — `original` без точных функций видеокарты: 297 из 298 пресетов совпадают попиксельно, скорость обычная. Точный профиль включается опцией.

## Состояние (25 декабря 2026)

Готово. Результаты и команды в `Web/README.md`.
