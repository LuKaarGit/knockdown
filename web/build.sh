#!/bin/sh
# Builds the browser version into docs/play. First: web/native/build.sh <Jolt> st and mt. usage: sh web/build.sh [mt|st|page]
set -e; cd "$(dirname "$0")/.."; export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_ROOT="$(cygpath -w "$PWD/.dotnet")"; O=docs/play; mkdir -p $O; node web/shaders.mjs src/Shaders.cs web/page/shaders.js
for t in mt st; do [ -z "$1" ] || [ "$1" = $t ] || continue; T=0; [ $t = mt ] && T=1; rm -rf web/game/obj web/game/bin/$t; .dotnet/dotnet.exe publish web/game/game.csproj -c Release -p:Threads=$T > web/game/$t.log 2>&1 || { grep -E "error" web/game/$t.log | sort -u | head -8 | cut -c1-400; exit 1; }; rm -rf $O/$t; mkdir -p $O/$t; cp -r "$(find web/game/bin/$t -type d -name _framework -path '*publish*' | head -1)" $O/$t/; rm -f $O/$t/_framework/*.br $O/$t/_framework/*.gz $O/$t/_framework/*.map; node web/clean.mjs $O/$t/_framework; done
cp -r web/page/. $O/; cp NOTICE.txt $O/; rm -rf $O/licenses; cp -r web/licenses $O/licenses; du -sh $O $O/*/
