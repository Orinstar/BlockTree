# BlockTree: edit nested Rhino blocks in place

C# source for Rhino plugin developers who need to walk, change and edit **nested blocks** and groups with
RhinoCommon, in Rhino 8 and Rhino 9.

BlockTree is **source code to build into your own plugin**. It is not a plugin: it adds no commands,
installs nothing in Rhino and is not offered as a package.

## What it does

- **Edit a block in place** at any depth, with ordinary Rhino tools, then save or cancel one level at a time.
- **Edit groups in place** the same way.
- **Open very large blocks quickly**, copying objects out only as they are picked.
- **Walk and write nested structures** in code with no edit mode, keeping definition IDs, user text and
  groups.
- **Make unique**, rename and move the origin of a block without anything moving in the model.
- **Undo** per saved block, and **recovery** after a crash, an autosave or a save made during an edit.
- **Several plugins** can each carry their own copy and stay out of each other's way. A plugin can claim a
  block as its own, so editors hand it back.

## Use it in your plugin

Put this folder beside your project and add its source to your project file:

```xml
<ItemGroup>
  <Compile Include="..\BlockTree\src\BlockTree\**\*.cs"
           Exclude="..\BlockTree\src\BlockTree\obj\**;..\BlockTree\src\BlockTree\bin\**"
           LinkBase="BlockTree" />
</ItemGroup>
```

Your project needs `net8.0`, `Nullable` and `ImplicitUsings` enabled, and a RhinoCommon 8 package
reference. Then:

```csharp
using BlockTree;

Sessions.Attach();                                   // once, when your plugin loads

Sessions.OpenObject(doc, blockInstanceId);           // the user now edits the block's objects
Sessions.Save(doc);                                  // or Sessions.Cancel(doc)
```

A complete small plugin is in [examples/BlockEditExample](examples/BlockEditExample/Example.cs).

## Documents

| File | For |
|---|---|
| [PLUGINS.md](PLUGINS.md) | Building it into a plugin, and living beside other plugins |
| [API.md](API.md) | The commands your code calls |
| [DESIGN.md](DESIGN.md) | How nesting, sessions, undo and groups behave, and why |
| [AGENTS.md](AGENTS.md) | Instructions for AI coding agents |

## Status

Young software that changes models: keep backups while you evaluate it.

- Rhino 8.37 and Rhino 9.1 on Windows: 121 checks pass in each.
- Rhino 7 is not supported. Mac is not tested.

## Build and test

    dotnet build tests\BlockTree.Tests\BlockTree.Tests.csproj -o tests\bin

`dotnet build` compiles the projects, and `-o tests\bin` puts the results in one folder. Then set the folder
path in `tests/run-in-rhino.cs` and run that script in Rhino's script editor. It prints PASS or FAIL per
check.

To check the code against Rhino 9's interface, add `-p:RhinoCommonVersion=9.0.26300.9401` and give `-o`
another folder.

| Folder | What |
|---|---|
| `src/BlockTree` | The library |
| `examples` | A small plugin that uses it |
| `tests/BlockTree.Tests` | Checks that run inside Rhino, each in its own headless document |

## Credits

BlockTree began from the work of **wucl12**, whose plugin
[Block Edit New](https://www.food4rhino.com/en/app/block-edit-new) ([author's page](https://wucl12.cn/BlockEditNew))
showed what editing nested blocks and groups in place could be. Thank you.

BlockTree was written by Claude, Anthropic's AI model, under Orinstar's direction. It is written
independently: no source or compiled code from Block Edit New was used or examined.

## License

MIT, copyright Orinstar. See [LICENSE](LICENSE). Keep the notice when you build the source into your plugin.

---

Keywords: Rhino, Rhino 8, Rhino 9, RhinoCommon, C#, nested blocks, edit block in place, block editor,
BlockEdit, instance definition, groups inside blocks.
