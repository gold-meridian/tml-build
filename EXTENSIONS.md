# Extending tml-build

**tml-build** offers several APIs that developers may want to use/build upon to further improve their developer experience in specialized ways that would not be appropriate to put into the main project. Examples of this are custom asset generators and bootstrap plugins.

You can use an asset generator to add members to a mod's generated asset tree. A bootstrap plugin is used to intercept and modify the launch of tModLoader within your IDE.

> [!CAUTION]
> Plugins may run arbitrary code on your system. As with all things, please exercise caution and only install extensions that you trust.
>
> Note that source generators can run when opening a project in your IDE without triggering a build.

Extension projects should be kept outside the source directories of any mod. For convenience, please ensure they are within a directory that includes the `global.json` file mentioned in the [README](README.md). This ensures your extensions use the expected SDK version and don't fall out of sync with your mods.

```json
{
  "msbuild-sdks": {
    "Tomat.Terraria.ModLoader.Sdk": "2.1.3"
  }
}
```

## Asset generators

For this example, we'll build a basic asset generator that can load 3D models.

First, create a class library named `ModelAssets`, then configure it to reference the SDK:

```xml
<Project Sdk="Microsoft.NET.Sdk">

    <PropertyGroup>
        <TargetFramework>netstandard2.0</TargetFramework>
    </PropertyGroup>

    <Import Sdk="Tomat.Terraria.ModLoader.Sdk" Project="AssetGenerator.targets"/>

</Project>
```

The import allows you to reference the SDK's asset generators API without depending on all the other stuff you don't need. This also configures packing for later.

Moving on to implementing the generator itself, you can either directly implement `IAssetGenerator` for full control, or derive from `AssetGenerator` to handle common defaults such as ignoring variant support.

The generator host will create a parameterless instance for each concrete generator implementation.

This simple example mod `ModelAssets` can handle `.obj` files, the generator assumes `MyMod.ObjModel` is already defined by the mod and has a registered Asset reader:

```cs
using System;
using Tomat.TML.Build.Analyzers.SourceGeneration;

public sealed class ModelAssets : AssetGenerator
{
    public override bool Eligible(AssetPath path)
    {
        return path.RelativeOrFullPath.EndsWith(".obj", StringComparison.OrdinalIgnoreCase);
    }

    public override string GenerateCode(string assemblyName, AssetFile asset, string indent)
    {
        return asset.GenerateAssetAccessors("global::MyMod.ObjModel", indent);
    }
}
```

Then, to use the generator, register the project and include the new file types in the mod project

```xml
<ItemGroup>
    <TmlAssetGeneratorProject Include="../ModelAssets/ModelAssets.csproj"/>
    <AdditionalFiles Include="**/*.obj"/>
</ItemGroup>
```

> [!IMPORTANT]
> While `TmlAssetGeneratorProject` is specific to project references, the `AdditionalFiles` directive needs to be kept even when switching to a NuGet package.

After referencing the generator in your mod and building it, you should have access to generated asset members from it just like the officially-supported asset generators.

## Bootstrap plugins

Create a class library named `LaunchTools` and set `TmlVersion` to the same version as your mod. The SDK infers the target framework from tModLoader.

```xml
<Project Sdk="Tomat.Terraria.ModLoader.Sdk">
    
    <PropertyGroup>
        <TmlVersion>stable</TmlVersion>
        <TmlBuildBootstrapPlugin>true</TmlBuildBootstrapPlugin>
    </PropertyGroup>

    <ItemGroup>
        <TmlBuildBootstrapPlugins Include="demo.info"/>
    </ItemGroup>

</Project>
```

> [!IMPORTANT]
> The SDK supplies game references like normal, but `TmlBuildBootstrapPlugin` configures it to understand this project is a bootstrap plugin rather than a mod, giving it access to the bootstrapper API.

Create a new class deriving `LaunchPlugin`:

```cs
using System;
using System.Collections.Generic;
using Tomat.TML.ClientBootstrap.Framework;

public sealed class LaunchInfo : LaunchPlugin
{
    public override LaunchPluginMetadata Metadata { get; } =
        new("demo.info", "Launch info", "1.0", "Demo", "Prints the resolved game version.");

    public override void Load(LaunchContext ctx, List<LaunchPlugin> plugins)
    {
        Console.WriteLine($"{ctx.RequestedModName} on {ctx.TmlVersionResolved}");
    }
}
```

In the plugin project, define enabled-by-default IDs. Each `TmlBuildBootstrapPlugins` entry must match a plugin's ID.

In the mod project, the following reference enables `demo.info` automatically.

```xml
<ItemGroup>
    <TmlBootstrapPluginProject Include="../LaunchTools/LaunchTools.csproj"/>
</ItemGroup>
```

To disable the ID while keeping the reference, use `<TmlBuildBootstrapPlugins Remove="demo.info"/>`. Use `Include=""` to enable an opt-in plugin.

Build the mod before launching the generated Terraria Client or Terraria Server profile.

### Supporting multiple Terraria versions

A plugin project can compile multiple assemblies to support different game/loader versions like regular mods. Add `TmlBuildTarget` items to the project and keep the same plugin ID across builds:

```xml
<ItemGroup>
    <TmlBuildTarget Include="stable" TerrariaVersion="1.4.4.*"/>
    <TmlBuildTarget Include="dev" TerrariaVersion="1.4.5.*" TmlVersion="[2026.10,)"/>
    <TmlBuildTarget Include="steam"/>
</ItemGroup>
```

`Include` selects the installation/release to compile against. The optional `TerrariaVersion` and `TmlVersion` constraitns control the range of valid versions to support loading the plugin against.

## Referencing projects locally

`TmlAssetGeneratorProject` and `TmlBootstrapPluginProject` are shortcuts for project references. You can also use `ProjectReference` directly and set `OutputItemType` to tell the SDK which host should load the extension.

```xml
<ItemGroup>
    <ProjectReference Include="../ModelAssets/ModelAssets.csproj" OutputItemType="TmlAssetGenerator"/>
    <ProjectReference Include="../LaunchTools/LaunchTools.csproj" OutputItemType="TmlBootstrapPlugin"/>

    <!-- or -->

    <TmlAssetGeneratorProject Include="../ModelAssets/ModelAssets.csproj"/>
    <TmlBootstrapPluginProject Include="../LaunchTools/LaunchTools.csproj"/>
</ItemGroup>
```

## Distribution

While local extensions work well as project references, there may be times when you want to distribute the extensions. In this case, you should prefer using a NuGet package to do so.

Extensions automatically support being packed into NuGet packaged. You can pack an extension using `dotnet pack -c Release`. It's recommended to look into additional NuGet metadata to set if you wish to publish your package.

After packaging and uploading to a NuGet source, you can reference it through a `PackageReference`:

```xml
<ItemGroup>
    <PackageReference Include="ModelAssets" Version="1.0.0" PrivateAssets="all"/>
    <PackageReference Include="LaunchTools" Version="1.0.0" PrivateAssets="all"/>
</ItemGroup>
```

This works for both asset generators and bootstrap plugins.

If you wish to include an existing DLL rather than a NuGet package or project, you can use:

- `<TmlAssetGenerator Include="../tools/ModelAssets.dll"/>`
- `<TmlBootstrapPlugin Include="../tools/LaunchTools.dll"/>`

Keep managed dependencies beside the DLLs. If a bootstrap plugin declares default IDs, copy the generated `LaunchTools.tmlpluginids` file alongside `LaunchTools.dll` to preserve them. Project references and NuGet packages handle this automatically.

