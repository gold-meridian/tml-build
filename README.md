# tml-build

> tModLoader mod development toolkit (SDK).
 
**tml-build** encompasses a CLI tool and MSBuild SDK which enable you to quickly and easily develop tModLoader mods.

It reimplements the entire build toolchain, allowing for strong control over how your mod is built and packaged, as well as what tML version your mod targets.

## features

See the [feature guide](FEATURES.md) or [write an asset generator or bootstrap plugin](EXTENSIONS.md).

---

There are a lot, but here's a quick rundown (unchecked items are not yet implemented):

- [x] no need to place the mod in `ModSources`, it can resolve tModLoader from *anywhere*,
- [x] easy tModLoader version referencing/switching,
  - [x] reference locally-installed `steam` or `dev` version, as well as `stable`, `preview`, or a custom version (`x.y.z.w`),
- [x] `.tmod` archive packaging on build,
  - [ ] configurable packing and compression,
  - [ ] configurable handling of image file formats (`.rawimg` vs PNG),
- [x] sophisticated launch profile generation,
  - [x] runs tModLoader through a program in charge of wrapping it and patching it for development use (see more in [FEATURES.md](FEATURES.md)),
- [x] built-in support for access transformers,
- [ ] optional support for the [proposed TOML rework](https://github.com/tModLoader/tModLoader/issues/4170) to `build.txt`,
- [x] much easier CI integration (no more boilerplate setup; the build system installs tML for you),
- [ ] easily supports NuGet dependencies without needing to copy references yourself,
- [ ] easily reference existing mods in your project by including their workshop IDs,
- [x] type-safe references to all sorts of assets,
  - [x] images,
  - [x] sounds,
  - [x] shaders (effects),
  - [x] and localization,
- [and more!](FEATURES.md)

## how do I use this?

Change your project file to reference our SDK:

```diff
-<Project Sdk="Microsoft.NET.Sdk">
+<Project Sdk="Tomat.Terraria.ModLoader.Sdk">
```

And pin the SDK version in `global.json` file in your project's root:

```json
{
  "msbuild-sdks": {
    "Tomat.Terraria.ModLoader.Sdk": "2.2.0"
  }
}
```

It's that simple; base configuration uses sane defaults that replicate tML.

With this change, you should be good to remove all of tMod's default configuration values as well.

## building

tml-build currently requires a copy of the 1.4.5+ developer version of tModLoader to build.  If your developer build is outside the expected Steam `tModLoaderDev` directory, set `TML_BUILD_GAME_DIR_tModLoaderDev` to the correct directory.

tml-build requires both .NET 10 and .NET 8. Installing just the .NET 10 SDK should be sufficient.

Once you have acquired these dependencies, run:

```sh
git submodule update --init --recursive
dotnet build
```

This builds the SDK solution, runs what few unit tests we have, and builds the TestMod against the now-staged SDK.

- To build just the SDK and its NuGet package, run `dotnet build src/Tomat.Terraria.ModLoader.Sdk -c Release`.
- To build and install the TestMod (for whatever reason) into the real Mods directory, run `dotnet build src/Tomat.TML.TestMod`.
- To verify just the unit tests, run `dotnet test src/Tomat.TML.Build.Tests`.

## troubleshooting

When in doubt, always run `dotnet build <your-project>.csproj` in the directory of your project.

Initial setups and resolution of new versions will always require this due to limitations to MSBuild.  If switching versions in your editor also causes issues, please try reloading the project or running `dotnet restore`.

## 1.4.5 support

Use `<TmlVersion>dev</TmlVersion>` to reference a locally-built developer installation or use `<TmlVersion>steam</TmlVersion>` if you have the Steam beta enabled.

Please note that the target framework has changed in 1.4.5+. Leave `TargetFramework` unset to use the framework automatically or explicitly set it to `<TargetFramework>net10.0</TargetFramework>`.

## license

Source code is licensed under AGPL 3.0; your projects do not need to be under the same license to use this package (unless you replicate code). See [LICENSE](LICENSE) for more details.
