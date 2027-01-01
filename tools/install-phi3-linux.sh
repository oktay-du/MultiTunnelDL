#!/usr/bin/env bash
# Optional, private CPU setup for the Linux x86-64 preview.
set -euo pipefail
umask 077
[[ "$(uname -sm)" == "Linux x86_64" ]] || { echo "Linux x86-64 erforderlich" >&2; exit 1; }
root="${MULTITUNNELDL_DATA:-${XDG_DATA_HOME:-$HOME/.local/share}/MultiTunnelDL}"
mkdir -p "$root"
root="$(realpath "$root")"
runtime="$root/llama-b13171-linux-x64"
model="$root/model-phi3-gguf-Phi-3-mini-4k-instruct-q4.gguf"
if [[ -e "$runtime" || -e "$model" || -L "$runtime" || -L "$model" ]]; then
  echo "Vorhandenes Paket bleibt unverändert. Prüfe model-list." >&2
  exit 1
fi
stage="$(mktemp -d "$root/.phi3-XXXXXXXX")"
trap 'rm -rf -- "$stage"' EXIT
cd "$stage"
fetch() {
  curl --proto '=https' --proto-redir '=https' -fsSL --retry 2 "$1" -o "$2"
  printf '%s  %s\n' "$3" "$2" | sha256sum -c -
}
fetch https://github.com/ggml-org/llama.cpp/releases/download/b13171/llama-b13171-bin-ubuntu-x64.tar.gz llama.tar.gz 9dfd06783e12d2d03db426fa77497f380acea847b8b3ce1c24b9d6b11b401e9b
fetch https://huggingface.co/microsoft/Phi-3-mini-4k-instruct-gguf/resolve/a64113399c2f6b8ad3e11c394733a2ddadaa7f33/Phi-3-mini-4k-instruct-q4.gguf phi3.gguf 8a83c7fb9049a9b2e92266fa7ad04933bb53aa1e85136b7b30f1b8000ff2edef
mkdir source cpu
tar -xzf llama.tar.gz --strip-components=1 -C source
cp -L source/llama-completion source/*.so* cpu/
mv -Tn cpu "$runtime"
mv -Tn phi3.gguf "$model"
