# doc-reader

## GPU acceleration

The Docker launch profile passes all NVIDIA GPUs into the app container. Requests ask Ollama to offload all model layers, including both the Qwen answer model and the embedding model, to GPU VRAM. Ollama needs enough free VRAM for the model and its working context; if it does not fit, inference can fail with an out-of-memory error. The host must have a compatible NVIDIA GPU, current NVIDIA drivers, and Docker configured with the NVIDIA Container Toolkit. The Visual Studio container profile uses `--gpus all`; when starting the image manually, use the same Docker option:

```sh
docker run --gpus all -p 5080:8080 \
  -v ./documents:/app/documents \
  -v doc-reader-qdrant:/var/lib/qdrant/storage \
  -v doc-reader-ollama:/var/lib/ollama/models \
  doc-reader
```

Ollama logs GPU detection and model offloading at startup and during inference. If no compatible GPU is exposed to Docker, Ollama falls back to CPU. See the [Ollama Docker GPU instructions](https://github.com/ollama/ollama/blob/main/docs/docker.mdx) for host setup.
