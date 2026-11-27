# Turbo4 runtime fix for Windows

The [source patch](turbo4-runtime-dde8cfae7.patch) applies to [atomicmilkshake/llama-cpp-turboquant at dde8cfae7](https://github.com/atomicmilkshake/llama-cpp-turboquant/commit/dde8cfae7). It changes the runtime, while TurboQuant Launcher 0.2.1 continues to pass through the cache flags.

## Issue and fix

The old binary produced incorrect responses with `turbo4` on Qwen3.5-9B when run directly or through the launcher. The CPU encoder and decoder used a different rotation convention from the attention graph. The patch writes 4-bit cache blocks in the same Walsh–Hadamard basis as CUDA and keeps the decoded values in that basis during attention. It also fixes Windows linkage needed for the tested builds.

## Build

Use a Visual Studio 2022 x64 developer prompt with CMake, Ninja and CUDA Toolkit 13.0. From a clean checkout of the upstream revision, apply the patch and configure a static Release build. The architecture below targets Ada GPUs, including RTX 4070 Ti.

```powershell
git apply C:\path\to\turbo4-runtime-dde8cfae7.patch
```

```powershell
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_C_FLAGS=/D_USE_MATH_DEFINES -DCMAKE_CXX_FLAGS=/D_USE_MATH_DEFINES -DCMAKE_CUDA_ARCHITECTURES=89 -DBUILD_SHARED_LIBS=OFF -DGGML_CUDA=ON -DLLAMA_CURL=OFF -DLLAMA_BUILD_TESTS=OFF -DLLAMA_BUILD_EXAMPLES=OFF -DLLAMA_BUILD_SERVER=ON
```

```powershell
cmake --build build --target llama-server
```

Set `TURBOQUANT_RUNTIME_DIR` to the directory containing the new server. If compatible CUDA libraries are in a separate directory, set `TURBOQUANT_CUDA_DIR` as described in the [launcher README](README.md).

## Verification

Qwen3.5-9B Q4_K_M returned the correct answer to a short arithmetic prompt with:

- CPU: `turbo4` in K, in V, and in both, with `q8_0` used for the other side in the mixed tests.
- CPU + CUDA: 4 of 33 layers on RTX 4070 Ti, with `turbo4` used alone or paired with `q8_0` and `turbo3`.
- Full CUDA: 33 of 33 layers on RTX 4070 Ti, with `turbo4` in K and V.

With a context capacity of 16,384 and `turbo4` for K and V, both CUDA configurations returned HTTP 200 and retrieved the correct code from the start of a 16,345-token prompt without truncation. The KV cache used 136 MiB. The full CUDA run took about 10 seconds, compared with about 192 seconds for the mixed configuration on the same machine.

TriAttention pruning was disabled during these tests. The patch has not been validated with TriAttention enabled or at the 262,144-token limit with `turbo4`.

Upstream code in the patch retains the [upstream MIT notice](LICENSE.llama.cpp).
