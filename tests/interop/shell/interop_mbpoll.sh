#!/usr/bin/env bash
# SimYard Modbus 从站的 mbpoll 互操作验证。
#
# mbpoll 是 Debian 上的第三方 Modbus 主站（epsilonrt/mbpoll），与 pymodbus、
# NModbus4 是彼此独立的实现。用它验证从站不是「只和自家客户端自洽」。
#
# 用法：
#   sudo apt install mbpoll
#   tests/interop/shell/interop_mbpoll.sh
#
# 环境变量：
#   SIMYARD_PORT      从站端口，默认 15022
#   SIMYARD_PROJECT   宿主项目路径，默认 src/SimYard.Host

set -uo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
PORT="${SIMYARD_PORT:-15022}"
PROJECT="${SIMYARD_PROJECT:-$REPO_ROOT/src/SimYard.Host}"
UNIT=1

PASSED=0
FAILED=0

if ! command -v mbpoll > /dev/null 2>&1; then
    echo "没有找到 mbpoll。Debian 上安装：sudo apt install mbpoll" >&2
    exit 2
fi

pass() {
    PASSED=$((PASSED + 1))
    echo "[PASS] $1"
}

fail() {
    FAILED=$((FAILED + 1))
    echo "[FAIL] $1${2:+    $2}"
}

# 读保持寄存器：返回以空格分隔的原始值
read_holding() {
    local address="$1" count="$2"
    mbpoll -m tcp 127.0.0.1 -p "$PORT" -a "$UNIT" -0 -1 -r "$address" -c "$count" -t 4 2>&1 \
        | grep -oE '\[[0-9]+\]:[[:space:]]+-?[0-9]+' \
        | sed -E 's/.*:[[:space:]]+//' \
        | tr '\n' ' '
}

read_coil() {
    local address="$1"
    mbpoll -m tcp 127.0.0.1 -p "$PORT" -a "$UNIT" -0 -1 -r "$address" -c 1 -t 0 2>&1 \
        | grep -oE '\[[0-9]+\]:[[:space:]]+-?[0-9]+' \
        | sed -E 's/.*:[[:space:]]+//' \
        | tr -d '\n'
}

write_coil() {
    mbpoll -m tcp 127.0.0.1 -p "$PORT" -a "$UNIT" -0 -1 -t 0 -r "$1" "$2" 2>&1
}

write_register() {
    mbpoll -m tcp 127.0.0.1 -p "$PORT" -a "$UNIT" -0 -1 -t 4 -r "$1" "$2" 2>&1
}

echo "启动仿真实例：dotnet run --project $PROJECT -- --console --port $PORT"
dotnet run --project "$PROJECT" -- --console --port "$PORT" > /tmp/simyard-mbpoll.log 2>&1 &
SERVER_PID=$!

cleanup() {
    kill "$SERVER_PID" > /dev/null 2>&1
    wait "$SERVER_PID" 2> /dev/null
}
trap cleanup EXIT

# 等待端口就绪
READY=0
for _ in $(seq 1 120); do
    if (echo > /dev/tcp/127.0.0.1/"$PORT") > /dev/null 2>&1; then
        READY=1
        break
    fi
    sleep 1
done

if [ "$READY" -ne 1 ]; then
    echo "从站没有在预期时间内就绪，日志见 /tmp/simyard-mbpoll.log" >&2
    exit 1
fi

# 1. 读保持寄存器 40001~40004
VALUES=$(read_holding 0 4)
COUNT=$(echo "$VALUES" | wc -w)
if [ "$COUNT" -eq 4 ]; then
    pass "读 40001~40004 返回 4 个值：$VALUES"
else
    fail "读 40001~40004" "实际得到：$VALUES"
fi

# 2. 读线圈 00001
COIL=$(read_coil 0)
if [ "$COIL" = "0" ] || [ "$COIL" = "1" ]; then
    pass "读线圈 00001 返回 $COIL"
else
    fail "读线圈 00001" "实际得到：$COIL"
fi

# 3. 写线圈 00001 = 1，读回
write_coil 0 1 > /dev/null
COIL=$(read_coil 0)
if [ "$COIL" = "1" ]; then
    pass "写线圈 00001 = 1 后读回为 1"
else
    fail "写线圈 00001" "读回 $COIL"
fi

# 4. 写保持寄存器 40003 = 80，读回
write_register 2 80 > /dev/null
VALUE=$(read_holding 2 1 | awk '{print $1}')
if [ "$VALUE" = "80" ]; then
    pass "写保持寄存器 40003 = 80 后读回为 80"
else
    fail "写保持寄存器 40003" "读回 $VALUE"
fi

# 5. 写只读点位 40001：协议回成功，但值不应变化
BEFORE=$(read_holding 0 1 | awk '{print $1}')
write_register 0 30 > /dev/null
AFTER=$(read_holding 0 1 | awk '{print $1}')
if [ "$BEFORE" = "$AFTER" ]; then
    pass "写只读点位 40001 被拒绝，值仍为 $AFTER"
else
    fail "写只读点位 40001" "写前 $BEFORE，写后 $AFTER"
fi

# 6. 越界地址应回异常码 02（非法数据地址）
EXCEPTION=$(mbpoll -m tcp 127.0.0.1 -p "$PORT" -a "$UNIT" -0 -1 -v -r 99 -c 1 -t 4 2>&1 \
    | grep -oE '<[0-9A-F]{2}>.*' | tail -1)
if echo "$EXCEPTION" | grep -q "83" && echo "$EXCEPTION" | grep -q "02"; then
    pass "越界地址返回异常码 02（功能码 0x83）"
else
    fail "越界地址应返回异常码 02" "实际响应：$EXCEPTION"
fi

# 7. 单元号不匹配：从站应不响应
SILENT=$(mbpoll -m tcp 127.0.0.1 -p "$PORT" -a 2 -0 -1 -o 2 -r 0 -c 1 -t 4 2>&1)
if echo "$SILENT" | grep -qiE "timed out|timeout" && ! echo "$SILENT" | grep -q "<"; then
    pass "单元号不匹配时不响应（客户端等到超时）"
else
    fail "单元号不匹配时应不响应" "实际输出：$SILENT"
fi

# 8. 写多个保持寄存器（功能码 16）
MULTI=$(mbpoll -m tcp 127.0.0.1 -p "$PORT" -a "$UNIT" -0 -1 -t 4 -r 0 30 60 2>&1)
if echo "$MULTI" | grep -q "Written 2 references"; then
    pass "写多个保持寄存器（功能码 16）成功"
else
    fail "写多个保持寄存器" "实际输出：$MULTI"
fi

echo
echo "通过 $PASSED 项，失败 $FAILED 项"
[ "$FAILED" -eq 0 ]
