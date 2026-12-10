# ShaderBundle

A minimal Unity project that compiles the menu's custom shaders into an asset bundle. Shaders can't be compiled at
runtime, so they're built here and embedded in the menu DLL.

- **Unity version:** 6000.2.9f1. It has to match the game exactly, or the bundle may not load.
- **Output:** `Resources/Client/seralythshaders` in the menu repo. The script copies it there automatically.

## Build

With Gorilla Tag's Unity version installed through Unity Hub:

```
"C:\Program Files\Unity\Hub\Editor\6000.2.9f1\Editor\Unity.exe" -batchmode -nographics -quit -projectPath ShaderBundle -executeMethod BuildBundle.Build -logFile ShaderBundle/build.log
```

Then rebuild the menu (`dotnet build SeralythMenu.csproj`) so the new bundle gets embedded.

You can also open the project in the editor and use **Seralyth → Build Shader Bundle**.
