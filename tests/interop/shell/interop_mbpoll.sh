#!/usr/bin/env bash
# 仍由独立的 mbpoll 读写；两种互操作共用同一套安全的子进程生命周期。
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
exec python3 "$here/../python/interop_mbpoll.py"
