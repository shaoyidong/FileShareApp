#!/usr/bin/env bash
# 在 WSL(Linux) 里编译发布 MewUI 版 FileShare.Desktop.MewUI 的 Linux AOT 版本，
# 产物直接落在仓库的
#   FileShare.Desktop.MewUI/bin/Release/net10.0/publish/linux-x64/
# 参照 tools/publish-linux-aot.sh（原 Avalonia 版脚本）编写，流程与坑完全一致：
#   1) 仓库 global.json 钉了 SDK 版本，脚本从 /tmp 发起构建，绕开按当前目录向上找 global.json；
#   2) nuget.config 里的本地源写的是 Windows 路径 D:\StudyNode\nuget-local，
#      这里用 /p:RestoreSources 覆盖成 WSL 挂载路径；
#   3) Windows 生成的 obj/ 记录了 VS fallback 包目录，Linux 复用会报错，
#      用 --artifacts-path 把中间产物全部隔离到 /tmp；
#   4) 发布完只把可执行文件拷到 ~/fileshare-mewui-test 并启动，
#      顺带验证「exe 同级没有任何原生库文件也能跑」（原生库按 RID 嵌入程序集，运行时解压到数据目录）。
#
# 用法（在 WSL 里）：
#   bash tools/publish-linux-aot-mewui.sh                    # 编译 + 拷贝 + 启动 GUI（后台）
#   bash tools/publish-linux-aot-mewui.sh --smoke            # 编译 + 拷贝 + 自检（渲染 8 秒后自动退出，退出码 0）
#   bash tools/publish-linux-aot-mewui.sh --publish-only     # 只编译发布，不拷贝测试目录、不启动（供一键发布脚本调用）

set -euo pipefail

PROJECT="/mnt/d/StudyNode/localsend/FileShare.Desktop.MewUI/FileShare.Desktop.MewUI.csproj"
LOCAL_FEED="/mnt/d/StudyNode/nuget-local"
ARTIFACTS="/tmp/fs-mewui-artifacts"
OUT_DIR="/mnt/d/StudyNode/localsend/FileShare.Desktop.MewUI/bin/Release/net10.0/publish/linux-x64"
DEST="$HOME/fileshare-mewui-test"
EXE_NAME="FileShare.Desktop.MewUI"
RUNLOG="/tmp/fileshare-mewui-run.log"
DATA_DIR="$HOME/.config/$EXE_NAME"
NATIVE_DIR="$DATA_DIR/native"

DOTNET="${DOTNET_ROOT:-$HOME/.dotnet}/dotnet"
[ -x "$DOTNET" ] || DOTNET="$(command -v dotnet || true)"
[ -x "$DOTNET" ] || { echo "找不到 dotnet（试过 \$HOME/.dotnet 和 PATH）"; exit 1; }

echo "==> dotnet: $DOTNET ($("$DOTNET" --version))"
echo "==> 输出目录: $OUT_DIR"

echo "==> 发布 AOT（中间产物隔离到 $ARTIFACTS）"
rm -rf "$ARTIFACTS"
rm -rf "$OUT_DIR"
mkdir -p "$OUT_DIR"
cd /tmp
"$DOTNET" publish "$PROJECT" \
    -c Release -r linux-x64 --self-contained true \
    -f net10.0 \
    /p:PublishAot=true \
    /p:PublishTrimmed=true \
    /p:TrimMode=full \
    /p:SuppressTrimAnalysisWarnings=false \
    /p:IlcDehydrate=true \
    /p:DebugType=None \
    /p:DebugSymbols=false \
    /p:RestoreSources="$LOCAL_FEED;https://api.nuget.org/v3/index.json" \
    --artifacts-path "$ARTIFACTS" \
    -o "$OUT_DIR"

EXE="$OUT_DIR/$EXE_NAME"
[ -f "$EXE" ] || { echo "找不到产物 $EXE"; exit 1; }
chmod +x "$EXE"
echo "==> 产物:"
file "$EXE" | head -1
ls -lh "$OUT_DIR"
echo "==> 发布目录中松散原生库/资源（应只有供漂移检查的 e_sqlite3，不应有 Assets 等散落资源）："
find "$OUT_DIR" -maxdepth 2 \( -name '*.so*' -o -name '*.dylib' -o -name 'Assets' -o -name 'runtimes' \) -print || true

if [ "${1:-}" = "--publish-only" ]; then
    echo "==> 仅发布完成（未拷贝测试目录、未启动应用）"
    exit 0
fi

echo "==> 清空 $DEST 并拷入可执行文件（只拷单个文件）"
rm -rf "$DEST"
mkdir -p "$DEST"
cp "$EXE" "$DEST/"
chmod +x "$DEST/$EXE_NAME"
ls -lh "$DEST/$EXE_NAME"

cd "$DEST"
if [ -n "${DISPLAY:-}" ]; then
    if [ "${1:-}" = "--smoke" ]; then
        echo "==> Smoke 自检：启动 $EXE_NAME --smoke（8 秒后自动退出）"
        SMOKE_RC=0
        timeout 60 "./$EXE_NAME" --smoke || SMOKE_RC=$?
        echo "==> Smoke 退出码: $SMOKE_RC"
        [ "$SMOKE_RC" -eq 0 ] || { echo "!! Smoke 失败，日志："; tail -n 60 "$DATA_DIR/logs/"*.log 2>/dev/null || true; exit 1; }
    else
        echo "==> 启动应用（后台运行，关闭窗口即退出）"
        pkill -f "$DEST/$EXE_NAME" 2>/dev/null || true
        nohup "./$EXE_NAME" >"$RUNLOG" 2>&1 &
        APP_PID=$!
        sleep 3
        if kill -0 "$APP_PID" 2>/dev/null; then
            echo "==> 已启动：PID=$APP_PID  路径=$DEST/$EXE_NAME  日志=$RUNLOG"
        else
            echo "!! 启动失败，日志如下："
            cat "$RUNLOG" 2>/dev/null || true
            exit 1
        fi
    fi
else
    echo "没有 DISPLAY，跳过运行（需要有 Linux 桌面环境或 WSLg）"
fi

echo
# 原生库与日志都在应用数据目录（Linux 为 ~/.config/<入口程序集名>）
echo "==> 数据目录 $DATA_DIR"
ls -A "$DATA_DIR" 2>/dev/null || echo "  (还没有数据目录)"
echo
echo "==> 原生库目录 $NATIVE_DIR"
ls -l "$NATIVE_DIR" 2>/dev/null || echo "  !! 没有 native/ 目录"
echo
echo "==> load_log.txt"
cat "$DATA_DIR/load_log.txt" 2>/dev/null || echo "  !! 没有 load_log.txt"
echo
echo "==> 最近日志"
ls -t "$DATA_DIR/logs/"*.log 2>/dev/null | head -1 | xargs -r tail -n 20