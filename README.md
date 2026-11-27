# TurboQuant Launcher for Windows

[Документация на русском](README.ru.md)

TurboQuant Launcher 0.2.1 starts a separately installed `llama-server.exe` on Windows. It adds the runtime directory and, when configured, a CUDA library directory to the child process's `PATH`. It forwards standard streams and uses a Windows Job Object to stop the server when the launcher exits.

## Build

Install the .NET 9 SDK and run from the repository directory:

```powershell
dotnet build -c Release
```

## Runtime requirements

Set these optional environment variables before starting the launcher:

| Variable | Purpose and default |
|---|---|
| `TURBOQUANT_RUNTIME_DIR` | Directory containing `llama-server.exe` and its runtime files. Default: `C:\TurboQuant_Test\runtime`. |
| `TURBOQUANT_CUDA_DIR` | Additional directory containing CUDA DLLs compatible with your server build. Leave unset if the DLLs are next to the server or already on `PATH`. |

Supply a compatible server, its dependencies, and a GGUF model separately. Check the server's help for supported cache types. The launcher writes its log to `%LOCALAPPDATA%\TurboQuantLauncher\logs\TurboQuantLauncher.log`.

## Run

With the runtime in place, replace the model path and run:

```powershell
dotnet run -c Release --no-build -- --model 'C:\path\to\model.gguf' --host 127.0.0.1 --port 8080 --ctx-size 4096 --flash-attn on --cache-type-k turbo3 --cache-type-v turbo3
```

Check the runtime log for `llama_kv_cache: size` to verify the actual K and V types. For a version check, use `dotnet run -c Release --no-build -- --launcher-version`.

The launcher forwards both cache options and their values as supplied. It removes `--lazy-mode auto` and translates `--load-mode mmap` and `--load-mode mmap+mlock` into the corresponding server flags. Unsupported values for those two launcher-translated options cause startup to fail.

## Observed results

### Launcher 0.2.1

Test model: Qwen3.5-9B Q4_K_M. Both K and V used `turbo3`.

| Inference | Context capacity | Input tokens | Result |
|---|---:|---:|---|
| CPU | 512 | 27 | HTTP 200, correct answer to `17 + 25` |
| Partial CUDA offload (4 of 33 layers) | 512 | 27 | HTTP 200, correct answer to `17 + 25` |
| Partial CUDA offload (4 of 33 layers) | 262,144 | 262,105 | HTTP 200, no truncation, correctly retrieved the code `42817` from the beginning of the prompt |

The long run used 1,600 MiB of KV cache (800 MiB each for K and V), with 200 MiB of KV buffer on CUDA. It took about 61 minutes in this configuration. Full GPU offload and generation with `turbo2` have yet to be tested with 0.2.1.

### Launcher 0.2.0

| K | V | Context | KV cache | Result |
|---|---|---:|---:|---|
| `turbo3` | `turbo3` | 65,024 | 396.88 MiB | Qwen3.5-9B loaded and generated text |
| `turbo4` | `turbo3` | 65,024 | 292.70 MiB | A separate model run loaded and generated text |

These observations were recorded with launcher 0.2.0 in two different configurations. The cache sizes should not be used as a comparison between quantization types. `turbo2` appeared in the tested server's help but was not validated by a generation run in this project.

## Sources

For the tested Windows `turbo4` runtime fix, see the [source patch, build instructions and test results](RUNTIME-TURBO4.md).

- [atomicmilkshake/llama-cpp-turboquant](https://github.com/atomicmilkshake/llama-cpp-turboquant) is the fork used to build the tested TurboQuant + TriAttention runtime.
- [ggml-org/llama.cpp](https://github.com/ggml-org/llama.cpp) is the upstream project. Its [server documentation](https://github.com/ggml-org/llama.cpp/tree/master/tools/server) describes `llama-server` and its options.
- [Windows x64 CUDA 13 build on Hugging Face](https://huggingface.co/atomicmilkshake/llama-cpp-turboquant-binaries/blob/main/llama-turboquant-triattention-win-cu13-x64.zip) is the runtime archive used for testing. Its published SHA-256 matches the local archive.

This project contains the launcher source and build files. The LM Studio application, menu patch, third-party runtime binaries, model files, and raw logs are excluded.

The launcher source is available under the [MIT License](LICENSE).
