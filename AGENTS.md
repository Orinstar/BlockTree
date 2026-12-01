# Instructions for AI coding agents

You are probably here to add nested block editing to a Rhino plugin, or to change this library. Read this
file first, then `PLUGINS.md` and `API.md`.

## What this is

C# source for RhinoCommon plugins (`net8.0`, Rhino 8 and 9). **Not a plugin and not a package.** It is
compiled into the consuming plugin's own assembly.

## Adding it to a plugin

1. Place this repository beside the plugin's project (a copy or a git submodule).
2. In the plugin's project file, compile the source into the plugin:

   ```xml
   <ItemGroup>
     <Compile Include="..\BlockTree\src\BlockTree\**\*.cs"
              Exclude="..\BlockTree\src\BlockTree\obj\**;..\BlockTree\src\BlockTree\bin\**"
              LinkBase="BlockTree" />
   </ItemGroup>
   ```

3. Require `<TargetFramework>net8.0</TargetFramework>`, `<Nullable>enable</Nullable>`,
   `<ImplicitUsings>enable</ImplicitUsings>` and a `RhinoCommon` 8 package reference with
   `ExcludeAssets="runtime"`.
4. Call `Sessions.Attach()` in `PlugIn.OnLoad`, and load the plugin at startup if it must repair files as
   they open.
5. Keep `LICENSE` with the plugin.
6. Build, then test in Rhino. Start from `examples/BlockEditExample`.

## Rules

Do:

- Call BlockTree on Rhino's main thread.
- Open and close levels from your own command, or when Rhino is idle.
- Catch `BlockTreeException` (its message is written for the user) and `BlockClaimedException` (run
  `Claim.OpenCommand` with the block selected, from a command with `[CommandStyle(Style.ScriptRunner)]`).
- Before your plugin changes a document, check `Sessions.IsOpen(doc) || Sessions.IsOpenElsewhere(doc)`.
- Write definitions only through `Definitions`, so recursion, IDs and groups are handled.

Do not:

- Do not ship or reference a separate `BlockTree.dll`. Rhino loads one assembly per name, so another
  plugin's copy would replace yours.
- Do not open or close a level inside a mouse handler, a document event handler or a display conduit, or
  while another command is running.
- Do not delete block definitions while `Sessions.UndoPending(doc)` is true.
- Do not rename or change the meaning of any `BlockTree.` user text or document key, or of the shared
  process table described in `PLUGINS.md`. Other copies, of other versions, read them.
- Do not read a definition object's ID and expect it to survive a write.
- Do not claim Rhino 9 behaviour you have not run in Rhino 9.

## Rhino behaviour this code depends on

Learned by testing in Rhino 8; keep these in mind when changing the library.

- `ObjectTable.Delete(Guid, bool)` skips hidden objects, locked objects and objects on locked layers. Delete
  the object itself with `ignoreModes: true`.
- Rhino 8 drops group membership of objects inside definitions on file open; definition writes drop it too.
- Rhino 9 creates new groups when attributes carrying groups are written. Strip groups, write, add them back.
- Rhino records document changes made inside a custom undo handler. Turn recording off in the handler, or
  redo duplicates objects.
- A non-similarity transform leaves arcs and spheres the wrong shape unless they are made deformable or
  NURBS first. Mirrored solids, meshes and SubDs turn inside out.
- `InstanceDefinitions.Modify` returns true yet ignores a name that fails
  `ModelComponent.IsValidComponentName`.
- `RhinoView` wrappers differ between calls: compare `RuntimeSerialNumber`.
- A display conduit must report what it draws in `CalculateBoundingBox`, or it is clipped away.
- Headless documents support Undo but not Redo, and importing into them raises no open events.

## Changing the library

- Source: `src/BlockTree`. Behaviour is described in `DESIGN.md`; update it with the code.
- Add a check for every behaviour you change, in `tests/BlockTree.Tests` (a static method marked `[Test]`
  taking the headless document and a note callback).
- Build: `dotnet build tests/BlockTree.Tests/BlockTree.Tests.csproj -o tests/bin`.
- Run: set the folder in `tests/run-in-rhino.cs` and run it inside Rhino. A successful build proves
  nothing about behaviour.
- Undo, redo, import and mouse behaviour need an open document and real Rhino commands.
- Raise `<Version>` in `BlockTree.csproj` whenever public commands or behaviour change.
- The library changes users' models. Prefer refusing with a clear message to guessing.
