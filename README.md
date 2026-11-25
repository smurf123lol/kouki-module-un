# kouki-module-un

Модуль входного канала Kouki («Ун», `id: "un"`, T149 + T168): речь (ASR/TTS), приём текстовых и голосовых фраз, классификация, автотеги, RAG-маршрутизация и команда `ask`.

## Возможности

- **Точка входа:** `Kouki.Un.UnModule` (`module.json`: `id: "un"`, `capabilities.db: "none"`, `auth: "host"`).
- **Слух и голос (`sherpa-onnx` при `-p:KoukiEnableSherpa=true`, иначе 503-заглушки):** `POST /api/transcribe`, `POST /api/speech`, `UnLifecycle`.
- **Приём и классификация:** `POST /api/intake`, `POST /api/classify`, `POST /api/voice`, `TaskIntakeService` (`ITaskIntake`), `IntakeRequestPolicy`, `VoiceIntakeService`, `IAudioStore`/`FileAudioStore`, `AudioRetentionService` (`IModuleLifecycle`).
- **Ответы (`ask`) и RAG (T166):** `AskHandler` (`ask`), `QueryRouter` (`Direct`/`Notes`/`Web`/`Hybrid`), `ContextPacker`, `SearXngClient`.
- **MCP:** `kouki_add_task` → служебная команда `intake`.

## Сборка и тесты

```bash
cd modules/kouki-module-un
# на заглушках
dotnet test kouki-module-un.slnx --artifacts-path ../../_scratch/art-un -m:1 -nodeReuse:false
# с sherpa-onnx (боевой слух)
dotnet test kouki-module-un.slnx -p:KoukiEnableSherpa=true --artifacts-path ../../_scratch/art-un-sherpa -m:1 -nodeReuse:false
```

Stage с рабочим слухом: `bash Kouki/tools/stage-modules.sh --with-sherpa`.
Подробная документация — в банке знаний [`kouki-knowledge/docs/modules/un.md`](../../kouki-knowledge/docs/modules/un.md).
