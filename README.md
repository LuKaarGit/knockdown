# Knockdown

A destruction game with real physics, for Windows and the browser. Walls get holes where you hit them, every support has a load it can carry, and every broken piece stays in the world.

**[Play in your browser](https://lukaargit.github.io/knockdown/play/)** or **[download it for Windows](https://lukaargit.github.io/knockdown/)**

![The office block after its ground floor went](docs/office.jpg)

## How it works

- Written in C# directly on [BRUTAL](https://github.com/ahwootech/BRUTAL), with Jolt for the physics. There is no game engine.
- Buildings are convex pieces glued together. A solver works out the load in every joint and support, and what is overloaded cracks and gives way (`src/Stress.cs`, `src/Break.cs`).
- The shape of a break comes from where, how hard and at what angle something hits. Metal dents, folds and tears, wood splits along its grain, stone sheds chunks, and glass stars (`src/Hit.cs`).
- Rubble that has come to rest is fixed in place until something disturbs it, so tens of thousands of still pieces cost almost nothing (`src/Rest.cs`).

## Build it

You need Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

    dotnet run -c Release

Checks: `Knockdown.exe --tests`, and `Knockdown.exe --bench` or `--bench town` for speed.

## The browser version

The same C# simulation is compiled to WebAssembly and runs on its own threads. The page (`web/page`) draws it with WebGL 2 and handles input and sound. `docs/play` is the built result; it is still the first version, without the pistol, the rifle and the breaking in `src/Hit.cs`.

    dotnet workload install wasm-tools
    sh web/native/build.sh <JoltPhysics checkout> st
    sh web/native/build.sh <JoltPhysics checkout> mt
    sh web/build.sh
    node web/serve.mjs docs 8080

- The scripts expect Git Bash, Node, and a .NET SDK with that workload in `.dotnet` inside this folder. `web/native/build.sh` names the Jolt commit.
- `mt` uses several processor cores. Browsers only allow that on pages with two special headers, which GitHub Pages cannot send, so `sw.js` adds them. Where that fails, the page falls back to `st`, which runs on one core.
- Add `?info` to the address for speed numbers, or `?one` to force the one-core version.

## Credits

BRUTAL game development framework is Copyright (c) 2024 Ahwoo Limited, used under the BRUTAL License v1.0 (see `NOTICE.txt`). Physics by Jolt. Textures from Poly Haven (CC0), listed in `assets/tex/CREDITS.txt`. The licences of everything in the download are in its `licenses` folder. OpenAL Soft (LGPL) ships as a separate, unmodified `OpenAL32.dll`; its source is at https://github.com/kcat/openal-soft.
