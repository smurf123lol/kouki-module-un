# kouki-module-un

Модуль слуха Kouki: распознавание речи (`POST /api/transcribe`) и озвучивание ответов
(`POST /api/speech`) поверх [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx).

Отдельный репозиторий (T149 П1): ядро не ссылается на модуль; модуль ссылается
только на библиотеки ядра через `KoukiRoot` (по умолчанию `../../Kouki`) —
`Kouki.Shimi`, `Kouki.Kagedama.Contracts`, `Kouki.PluginHost`.

## Что делает модуль

- **Распознавание**: `POST /api/transcribe` — тело WAV (`Content-Type: audio/wav`
  или любой), ответ `{transcript, confidence, durationSec}`. Ошибки — 1:1 с ядром:
  пустое тело `400`, не WAV `415`, запись больше `MaxVoiceBytes`/`MaxVoiceSeconds` `413`,
  речь не распознана `422`, движок не подключён `503 {error}`.
- **Озвучивание**: `POST /api/speech` `{text, voice?}` → `audio/wav` (`speech.wav`).
  `400` — нет `text`, пустой или недопустимый `voice`; `503` — синтез не подключён;
  `500` — ошибка синтеза.
- **Веб-эндпоинты** монтируются самим модулем через `IKoukiWebModule.MapEndpoints`
  в группе с политикой `RequireRateLimiting("api")`. `/api/*` закрыт хостовым токеном
  (fail-closed), DTO запроса (`SpeechRequest`) живёт в модуле — в ядре его больше нет.
- **Жизненный цикл**: `UnLifecycle : IModuleLifecycle` (T146) при старте логирует
  настройки слуха и источники (env/legacy/дефолт), проверяет наличие модели и голоса
  и предупреждает, что `/api/transcribe` или `/api/speech` будет отвечать `503`.
  Модуль при этом **не падает** — он остаётся `loaded`, а `failed` будет только при
  битой конфигурации (некорректный `MaxLoadedVoices`). `StopAsync` ничего не освобождает
  вручную: нативные ресурсы sherpa — это `IDisposable`-синглтоны, их освобождает DI хоста.

## Сборка

```bash
# как остальные модули: без sherpa — заглушки (503 с причиной)
dotnet build kouki-module-un.slnx
dotnet test  kouki-module-un.slnx

# с настоящим движком (нужны пакеты org.k2fsa.sherpa.onnx и модели)
dotnet restore kouki-module-un.slnx -p:KoukiEnableSherpa=true
dotnet build   kouki-module-un.slnx -p:KoukiEnableSherpa=true
```

Флаг `KoukiEnableSherpa=true` — тот же, что у ядра: при нём подключается пакет sherpa
и компилируется `src/Kouki.Un/Sherpa/`. Без флага `Sherpa/**` исключается из компиляции,
а `ISpeechTranscriber`/`ISpeechSynthesizer` остаются заглушками
(`UnavailableSpeechTranscriber`, `UnavailableSpeechSynthesizer`) — ядро стартует,
эндпоинты отвечают `503` с причиной.

Модели и голоса — это данные, в git их не кладём:

| Что | По умолчанию | Размер |
| --- | --- | --- |
| модель распознавания (`tokens.txt`, `*encoder*.onnx`, `*decoder*.onnx`) | `Kouki/models/asr` (рекомендуется), по env — каталог | ~114 МБ |
| голоса `vits-piper-<voice>` | `Kouki/models/tts` | зависит от голоса |

## Настройки

Все настройки читаются из окружения (конфигурация хоста их не знает). Относительные
пути резолвятся от каталога сборки хоста (как `KoukiPaths` в ядре). Приоритет:
**новая переменная → legacy-имя (как было в ядре) → дефолт**; источник попадает
в стартовый лог `un: настройки слуха — …`.

| Переменная | Legacy-имя | Дефолт | Что задаёт |
| --- | --- | --- | --- |
| `Kouki__Speech__ModelDirectory` | `Kouki__SpeechModelDirectory` | `models` | каталог модели распознавания |
| `Kouki__Speech__Language` | `Kouki__SpeechLanguage` | `ru` | язык распознавания |
| `Kouki__Speech__VoiceDirectory` | `Kouki__SpeechVoiceDirectory` | `models/tts` | каталог голосов синтеза |
| `Kouki__Speech__Voice` | `Kouki__SpeechVoice` | `ru_RU-dmitri-medium` | голос по умолчанию |
| `Kouki__Speech__MaxLoadedVoices` | `Kouki__SpeechMaxLoadedVoices` | `2` | сколько голосов держать загруженными (`>= 1`) |

Лимиты записи (`MaxVoiceBytes`, `MaxVoiceSeconds`) — из `IModuleHostSettings` хоста,
как и было в ядре.

## Деплой

Модуль ставится в stage и на сервер общими скриптами ядра:
`tools/stage-modules.sh`, `deploy/deploy-all-modules.sh`. Манифест — `module.json`:
`id = "un"`, `entryAssembly = "Kouki.Un.dll"`, `entryType = "Kouki.Un.UnModule"`.

⚠️ **Ядро хоста пока содержит `Kouki.Un`** (П1 переноса): пока ядро не вычищено (П2,
task-100), у хоста и модуля пересекаются типы `ISpeechTranscriber`/`ISpeechSynthesizer`.
Поэтому в stage кладётся только модуль, а включение модуля `un` в хосте — после П2;
до этого `/api/transcribe` и `/api/speech` обслуживает ядро.

## Тесты

- `tests/Kouki.Un.Tests` — `SpeechOptionsTests` (цепочка env → legacy → дефолт, резолв
  путей), `UnModuleTests` (метаданные модуля, регистрации DI, однократные старт/стоп),
  `SpeechWebEndpointsTests` (коды и тексты ошибок, успешные ответы на подставных
  распознавателе/синтезаторе), `ModuleManifestTests` (`module.json` совпадает со сборкой
  и `entryType` создаётся без DI), плюс перенесённые из ядра `SpeechModelCheckTests`,
  `SpeechRegistrationTests`, `SpeechVoiceTests`.
- `tools/Kouki.SpeechLab` — ручной стенд (say/hear/roundtrip/dump), перенесён из ядра.
