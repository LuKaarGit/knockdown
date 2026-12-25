# Knockdown

A destruction game for Windows with real physics. Walls get holes where you hit them, every support has a load it can carry, and every broken piece stays in the world.

**[Download and controls](https://lukaargit.github.io/knockdown/)**

![The office block after its ground floor went](docs/office.jpg)

## How it works

- Written in C# directly on [BRUTAL](https://github.com/ahwootech/BRUTAL), with Jolt for the physics. There is no game engine.
- Buildings are convex pieces glued together. A solver works out the load in every joint and support, and what is overloaded cracks and gives way (`src/Stress.cs`, `src/Break.cs`).
- Rubble that has come to rest is fixed in place until something disturbs it, so tens of thousands of still pieces cost almost nothing (`src/Rest.cs`).

## Build it

You need Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

    dotnet run -c Release

Checks: `Knockdown.exe --tests`, and `Knockdown.exe --bench` or `--bench town` for speed.

## Credits

BRUTAL game development framework is Copyright (c) 2024 Ahwoo Limited, used under the BRUTAL License v1.0 (see `NOTICE.txt`). Physics by Jolt. Textures from Poly Haven (CC0), listed in `assets/tex/CREDITS.txt`. The licences of everything in the download are in its `licenses` folder. OpenAL Soft (LGPL) ships as a separate, unmodified `OpenAL32.dll`; its source is at https://github.com/kcat/openal-soft.
