# TurboQuant Launcher для Windows

[English documentation](README.md)

TurboQuant Launcher 0.2.1 запускает отдельно установленный `llama-server.exe` в Windows. Лаунчер добавляет каталог рантайма и, если он задан, каталог библиотек CUDA в `PATH` дочернего процесса. Он передаёт серверу стандартные потоки ввода и вывода. Windows Job Object завершает сервер при выходе из лаунчера.

## Сборка

Установите .NET 9 SDK и выполните команду из каталога репозитория.

```powershell
dotnet build -c Release
```

## Требования к запуску

Перед запуском можно задать следующие переменные окружения.

| Переменная | Назначение и значение по умолчанию |
|---|---|
| `TURBOQUANT_RUNTIME_DIR` | Каталог с `llama-server.exe` и файлами рантайма. По умолчанию используется `C:\TurboQuant_Test\runtime`. |
| `TURBOQUANT_CUDA_DIR` | Дополнительный каталог с DLL CUDA, совместимыми со сборкой сервера. Если DLL лежат рядом с сервером или доступны через `PATH`, задавать переменную не нужно. |

Совместимый сервер, его зависимости и модель GGUF нужно подготовить отдельно. Список поддерживаемых типов кэша приведён в справке сервера. Лаунчер пишет журнал в `%LOCALAPPDATA%\TurboQuantLauncher\logs\TurboQuantLauncher.log`.

## Запуск

Подставьте путь к модели и выполните команду.

```powershell
dotnet run -c Release --no-build -- --model 'C:\path\to\model.gguf' --host 127.0.0.1 --port 8080 --ctx-size 4096 --flash-attn on --cache-type-k turbo3 --cache-type-v turbo3
```

Чтобы проверить фактические типы K и V, найдите в журнале сервера строку `llama_kv_cache: size`. Версию лаунчера можно проверить командой `dotnet run -c Release --no-build -- --launcher-version`.

Лаунчер передаёт параметры K и V вместе с заданными значениями. Он удаляет `--lazy-mode auto` и преобразует `--load-mode mmap` и `--load-mode mmap+mlock` в соответствующие параметры сервера. Неподдерживаемые значения `--lazy-mode` и `--load-mode` приводят к ошибке запуска.

## Результаты проверок

| K | V | Контекст, токенов | KV-кэш | Результат |
|---|---|---:|---:|---|
| `turbo3` | `turbo3` | 65 024 | 396,88 МиБ | Qwen3.5-9B загрузилась и сгенерировала ответ |
| `turbo4` | `turbo3` | 65 024 | 292,70 МиБ | В отдельном прогоне модель загрузилась и сгенерировала ответ |

Прогоны выполнены с лаунчером 0.2.0 при разных конфигурациях, поэтому по этим размерам нельзя сравнивать типы кэша между собой. Тип `turbo2` указан в справке проверенного сервера. Генерацию с ним в этом проекте пока не проверяли.

## Источники

- [atomicmilkshake/llama-cpp-turboquant](https://github.com/atomicmilkshake/llama-cpp-turboquant) — форк, из которого собран проверенный рантайм с TurboQuant и TriAttention.
- [ggml-org/llama.cpp](https://github.com/ggml-org/llama.cpp) — исходный проект. В [документации сервера](https://github.com/ggml-org/llama.cpp/tree/master/tools/server) описаны `llama-server` и его параметры.
- [Сборка Windows x64 CUDA 13 на Hugging Face](https://huggingface.co/atomicmilkshake/llama-cpp-turboquant-binaries/blob/main/llama-turboquant-triattention-win-cu13-x64.zip) — архив рантайма, который использовался для проверок. Опубликованная SHA-256 совпадает с хешем локального архива.

В репозитории находятся исходники лаунчера, файл проекта и документация. LM Studio, патч её меню, сторонние исполняемые файлы, модели и исходные журналы в комплект не входят.

Исходники лаунчера распространяются по [лицензии MIT](LICENSE).
