// The texts of the page. The HTML names them with data-t (the text) and data-label (the name of a control).
const texts = {
  canvas: ['Visualizer', 'Визуализатор'], loading: ['Loading', 'Загрузка'], close: ['Close', 'Закрыть'], clear: ['Clear', 'Очистить'],
  file: ['File', 'Файл'], link: ['YouTube or link', 'YouTube или ссылка'], microphone: ['Microphone', 'Микрофон'], screen: ['Screen or tab', 'Экран или вкладка'], beat: ['Test beat', 'Тестовый ритм'],
  sources: ['Sound', 'Звук'], noSource: ['No sound yet: choose a source', 'Звука пока нет: выберите источник'],
  back: ['Previous preset', 'Предыдущий пресет'], next: ['Next preset', 'Следующий пресет'], presets: ['Presets', 'Пресеты'], full: ['Full screen', 'На весь экран'],
  settings: ['Settings', 'Настройки'], star: ['Favorite', 'Избранное'], browse: ['Browse presets…', 'Выбрать пресет…'],
  rotate: ['Rotate favorites only', 'Показывать только избранные'], random: ['Random preset', 'Случайный пресет'], change: ['Change presets', 'Смена пресетов'],
  never: ['Never', 'Не менять'], timer: ['Every {n} seconds', 'Каждые {n} с'], parts: ['With song parts', 'По частям песни'], mood: ['Match the mood', 'Под настроение музыки'],
  every: ['Every', 'Как часто'], everyParts: ['When nothing changes in the music, every', 'Если в музыке ничего не меняется, каждые'], seconds: ['{n} seconds', '{n} с'],
  changeHint: ['Song parts: a preset changes when the music does, for example at a chorus. Mood: the next preset is as calm or lively, dark or bright, soft or tense as the music. Both need sound.',
    'По частям: пресет меняется вместе с музыкой, например на припеве. Настроение: следующий пресет такой же спокойный или живой, тёмный или светлый, мягкий или напряжённый, как музыка. Для обоих нужен звук.'],
  order: ['Next preset', 'Следующий пресет'], shuffled: ['Random', 'Случайный'], alphabetical: ['Alphabetical', 'По алфавиту'], blend: ['Blend time', 'Время перехода'], cut: ['Cut', 'Сразу'], short: ['{n} s', '{n} с'],
  flashing: ['Reduce flashing', 'Меньше вспышек'], flashingHint: ['Leaves out presets that flashed too much in a test for photosensitive epilepsy.', 'Убирает пресеты, которые слишком сильно мигали в проверке на светочувствительную эпилепсию.'],
  limit: ['Limit brightness changes', 'Сглаживать яркость'], limitHint: ['A shader turns sudden flashes into short fades. Without it the picture is exactly that of MilkDrop.', 'Шейдер превращает резкие вспышки в короткие переходы. Без него картинка точно как у MilkDrop.'],
  mode: ['Compatibility', 'Совместимость'], profile: ['Render profile', 'Профиль картинки'], performance: ['Performance', 'Быстрый'], original: ['Original', 'Как в оригинале'], exact: ['Exact, slow', 'Точный, медленный'],
  quality: ['Quality', 'Качество'], low: ['Low', 'Низкое'], normal: ['Normal', 'Обычное'], retina: ['Every pixel of the screen', 'Каждый пиксель экрана'],
  rate: ['Effect rate', 'Частота эффектов'], rateValue: ['{n} steps per second', '{n} шагов в секунду'],
  builtIn: ['Include built-in presets', 'Встроенные пресеты MusicSync'], broken: ['Include broken presets', 'Сломанные пресеты'], import: ['Open .milk presets', 'Открыть пресеты .milk'],
  copy: ['Copy the link', 'Скопировать ссылку'], copied: ['The link is copied', 'Ссылка скопирована'], noCopy: ['The link was not copied', 'Ссылка не скопировалась'],
  keys: ['Keys: ← and → change the preset, B opens the list, F full screen.', 'Клавиши: ← и → меняют пресет, B открывает список, F – на весь экран.'], compare: ['Comparison with MilkDrop', 'Сравнение с MilkDrop'],
  sectionChange: ['Changes', 'Смена'], sectionFlash: ['Flashing', 'Вспышки'], sectionPicture: ['Picture', 'Картинка'],
  all: ['All presets', 'Все пресеты'], favorites: ['Favorites', 'Избранное'], own: ['My presets', 'Мои пресеты'], 'Built-in': ['Built-in', 'Встроенные'], category: ['Category', 'Категория'], search: ['Search presets', 'Поиск пресетов'],
  addStar: ['Add to favorites', 'Добавить в избранное'], removeStar: ['Remove from favorites', 'Убрать из избранного'], flashes: ['Flashes too much for people sensitive to flashing lights', 'Мигает слишком сильно для людей со светочувствительностью'],
  code: ['A part of its code is damaged', 'Часть кода повреждена'], shader: ['A shader is missing or damaged', 'Шейдера нет, или он повреждён'], image: ['An image is missing', 'Нет картинки, которая ему нужна'], blank: ['The picture is empty', 'Картинка пустая'],
  count: ['Presets: {n}', 'Пресетов: {n}'], hover: ['Hover to see it live, click to choose', 'Наведите, чтобы увидеть вживую, нажмите, чтобы выбрать'], reduced: ['Reduce flashing is on', '«Меньше вспышек» включено'],
  empty: ['No matching presets', 'Ничего не нашлось'], emptyStars: ['Star a preset to see it here', 'Отметьте пресет звёздочкой, и он появится здесь'],
  noWebGL: ['The visualizer does not work here', 'Визуализатор здесь не работает'], noPreset: ['This preset did not load', 'Этот пресет не загрузился'], noCache: ['The preset cache is not available', 'Кэш пресетов недоступен'], noneLeft: ['The settings leave no presets', 'С такими настройками не осталось ни одного пресета'],
  unknown: ['The cache does not have this preset, and the link has no address of the file', 'Такого пресета нет в кэше, а адреса файла в ссылке нет'], other: ['The file at this address is not the one that the link names', 'Файл по этому адресу не тот, на который указывает ссылка'],
  address: ['The address of the file must start with https', 'Адрес файла должен начинаться с https'],
  noSound: ['The sound did not start', 'Звук не включился'], noAudio: ['What you shared has no sound. Turn on the sharing of sound in the window of the browser.', 'В том, чем вы поделились, нет звука. Включите передачу звука в окне браузера.'],
  noScreen: ['This browser shares a screen without its sound. Use Chrome or Edge on a computer. Or press Microphone and choose an input that records the computer, such as Stereo Mix.', 'Этот браузер передаёт экран без звука. Откройте страницу в Chrome или Edge на компьютере. Или нажмите «Микрофон» и выберите вход, который пишет звук компьютера, например «Стерео микшер».'],
  linkLabel: ['Link', 'Ссылка'], linkHint: ['A YouTube video, or an address of an mp3, ogg, wav or another file. For YouTube the browser asks you to share this tab: that is how the page hears the video.',
    'Видео YouTube или адрес файла mp3, ogg, wav и другого. Для YouTube браузер попросит поделиться этой вкладкой: так страница слышит видео.'], play: ['Play', 'Включить'], stop: ['Stop', 'Остановить'], player: ['Player', 'Плеер'],
  notLink: ['This is not a link to YouTube or an https address of a file', 'Это не ссылка на YouTube и не https-адрес файла'],
  chrome: ['The page can hear YouTube only in Chrome, Edge or Opera on a computer. Here, open an audio file or use the microphone.', 'Услышать YouTube страница может только в Chrome, Edge или Opera на компьютере. Здесь откройте аудиофайл или включите микрофон.'],
  refused: ['The video plays, but the page does not hear it', 'Видео играет, но страница его не слышит'], refusedHint: ['Allow the sharing of this tab with its sound.', 'Разрешите поделиться этой вкладкой вместе со звуком.'],
  noFile: ['The file did not open. Its site may not allow access from other pages: then download the file and open it.', 'Файл не открылся. Возможно, его сайт не разрешает доступ с других страниц: тогда скачайте файл и откройте его.'],
}
export const ru = (new URLSearchParams(location.search).get('lang') ?? navigator.language).toLowerCase().startsWith('ru')
const number = new Intl.NumberFormat(ru ? 'ru' : 'en')
export const format = value => number.format(value)
export const say = (key, n) => texts[key][ru ? 1 : 0].replace('{n}', typeof n === 'number' ? format(n) : n)
export const translate = root => {
  document.documentElement.lang = ru ? 'ru' : 'en'
  for (const node of root.querySelectorAll('[data-t]')) node.textContent = say(node.dataset.t, node.dataset.n)
  for (const node of root.querySelectorAll('[data-label]')) {
    node.setAttribute('aria-label', say(node.dataset.label))
    if (node.matches('button')) node.title = say(node.dataset.label)
  }
}
