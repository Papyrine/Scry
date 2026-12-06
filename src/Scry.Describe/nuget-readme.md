# Scry.Describe

A .NET tool that writes a [Scry](https://github.com/Papyrine/Scry) server's description from its model DLL, with no server running. The description is the document the query explorer's introspection endpoint serves, and the [TypeScript client](https://www.npmjs.com/package/scry-client) generates its model from it.

Install it in the server's repository as a local tool, at the version of the server's Scry packages (in place of `<version>`):

```bash
dotnet new tool-manifest
dotnet tool install Scry.Describe --version <version>
```

Then run it after the model compiles, for example from a target in the server's project:

```xml
<Target Name="WriteScryDescription" AfterTargets="Build">
  <Exec Command="dotnet scry-describe --model &quot;$(TargetDir)Model.dll&quot; --output &quot;$(MSBuildProjectDirectory)\..\client\scry.description.json&quot;" />
</Target>
```

| Option | |
| --- | --- |
| `--model` | The model assembly that declares the `[Queryable]` types. |
| `--output` | Where to write the description. |
| `--max-page-size` | The server's `ScryOptions.MaxPageSize`, if it sets one. |
| `--query-url-limit` | The server's `ScryOptions.QueryUrlLimit`, if it sets one. |

It reads the DLL as metadata with the source generator's reader, never loading it, and stamps it the way the generator does, so it writes the description the server gives of the same model. The versions have to match, because the description carries the schema stamp the server compares every request with. It writes the file only when the description has changed. A fresh clone, or a CI job, runs `dotnet tool restore` before building.

Docs: [Generating the model](https://github.com/Papyrine/Scry/blob/main/docs/typescript.md#generating-the-model)
