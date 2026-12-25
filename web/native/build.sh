#!/bin/sh
# Builds jolt.a for the browser with the Emscripten that comes with the .NET wasm-tools workload.
# usage: build.sh <JoltPhysics checkout at e77f175595e64cb44218cc9d9d56fc365ad0e36a> [mt]
set -e; J="$(cygpath -m "$1")"; cd "$(dirname "$0")"; K="$(cygpath -m "$PWD/../..")/.dotnet/packs"
T="$(ls -d "$K"/Microsoft.NET.Runtime.Emscripten.3.1.56.Sdk.win-x64/*/tools)"; P="$(ls "$K"/Microsoft.NET.Runtime.Emscripten.3.1.56.Python.win-x64/*/tools/python.exe)"
export DOTNET_EMSCRIPTEN_LLVM_ROOT="$T/bin" DOTNET_EMSCRIPTEN_BINARYEN_ROOT="$T" DOTNET_EMSCRIPTEN_NODE_JS="$(ls "$K"/Microsoft.NET.Runtime.Emscripten.3.1.56.Node.win-x64/*/tools/bin/node.exe)" EM_CACHE="$(ls -d "$K"/Microsoft.NET.Runtime.Emscripten.3.1.56.Cache.win-x64/*/tools/emscripten/cache)" EM_CONFIG="$T/emscripten/.emscripten" PYTHONUTF8=1
X="${2:-st}"; O="obj$X"; mkdir -p "$O"; F="-O3 -std=c++17 -DNDEBUG -msimd128 -msse4.2 -fno-exceptions -fno-rtti -ffp-model=precise -ffp-contract=off -I$J"; M=; [ "$X" = mt ] && { F="$F -pthread"; M=semaphore_web.cpp; rm -f "$O/Jolt_Core_Semaphore.cpp.o"; }
one() { o="$O/$(echo "${1#$J/}" | tr '/' '_').o"; [ "$o" -nt "$1" ] || "$P" "$T/emscripten/em++.py" $F -c "$1" -o "$o" || echo "FAILED $1"; }
n=0; for c in jolt_web.cpp $M $(find "$J/Jolt" -name '*.cpp' | grep -v "/Compute/\|/Renderer/\|/Shaders/${M:+\|/Core/Semaphore.cpp}"); do one "$c" & n=$((n+1)); [ $((n % 10)) = 0 ] && wait; done; wait
mkdir -p "jolt$X"; rm -f "jolt$X/jolt.a"; "$P" "$T/emscripten/emar.py" rcs "jolt$X/jolt.a" "$O"/*.o; ls -la "jolt$X/jolt.a"
