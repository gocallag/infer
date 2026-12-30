# infer

Educational utilities for exploring LLM model files.

## Utilities

### ggufReader

`ggufReader` is a C# Native AOT console application that reads and displays the structure of a GGUF model file. It reports the GGUF version, metadata entries, tensor names, dimensions, tensor types, and offsets.

GGUF is a single-file format for transformer models. It contains:

1. A header with the `GGUF` magic and format version.
2. Metadata key/value pairs describing the architecture, tokenizer, and model dimensions.
3. Tensor descriptors containing tensor names, dimensions, data types, and offsets.
4. The aligned raw tensor data section.

## Download sample GGUF files

The following commands download the sample models into `/var/tmp`.

### TinyStories 15M

TinyStories 15M is a conventional LLaMA-style reference for explaining transformer blocks. The pinned GGUF reports six blocks, 288-wide embeddings, a 32,000-token vocabulary, and a 128-token context.

```bash
curl -L -o /var/tmp/stories15M.gguf \
  https://huggingface.co/Arkavo/tinystories-15m/resolve/5b4f9e1c94a559b40911a2c273a31a2dcb8dc5c2/stories15M.gguf
```

Model files: https://huggingface.co/Arkavo/tinystories-15m/tree/5b4f9e1c94a559b40911a2c273a31a2dcb8dc5c2

### EscarpmentLLM-100M base

EscarpmentLLM-100M base shows how an architecture can use model-specific processing units. The GGUF metadata identifies a custom `escarpment` architecture with a 512-token context, 512-wide embeddings, and eight blocks.

```bash
curl -L -o /var/tmp/EscarpmentLLM-100M-base-F32.gguf \
  https://huggingface.co/au-ai-soc/EscarpmentLLM-100M/resolve/9465a1726b2e3e401a062f392bfea8009e06e97d/gguf/EscarpmentLLM-100M-base-F32.gguf

curl -L -o /var/tmp/EscarpmentLLM-100M-base-Q8_0.gguf \
  https://huggingface.co/au-ai-soc/EscarpmentLLM-100M/resolve/9465a1726b2e3e401a062f392bfea8009e06e97d/gguf/EscarpmentLLM-100M-base-Q8_0.gguf
```

## Build ggufReader

Native AOT publishing requires a platform C/C++ toolchain. On Rocky Linux or other RHEL-based systems:

```bash
sudo dnf install gcc clang
```

Publish the reader as a Native AOT executable for Linux:

```bash
dotnet publish ggufReader/ggufReader.csproj -c Release -r linux-x64 -o /tmp/ggufReader
```

The executable is written to `/tmp/ggufReader/ggufReader`.

## Run ggufReader

Run with the .NET toolchain:

```bash
dotnet run --project ggufReader/ggufReader.csproj -- /var/tmp/stories15M.gguf
```

Or run the published Native AOT executable:

```bash
/tmp/ggufReader/ggufReader /var/tmp/stories15M.gguf
```

Other examples:

```bash
/tmp/ggufReader/ggufReader /var/tmp/EscarpmentLLM-100M-base-F32.gguf
/tmp/ggufReader/ggufReader /var/tmp/EscarpmentLLM-100M-base-Q8_0.gguf
```
