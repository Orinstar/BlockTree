# Using BlockTree in your plugin, beside other plugins that use it

## Build the source into your plugin

Compile BlockTree's source files into your own plugin assembly. In your project file:

```xml
<PropertyGroup>
  <TargetFramework>net8.0</TargetFramework>
  <Nullable>enable</Nullable>
  <ImplicitUsings>enable</ImplicitUsings>
</PropertyGroup>
<ItemGroup>
  <Compile Include="path\to\BlockTree\src\BlockTree\**\*.cs"
           Exclude="path\to\BlockTree\src\BlockTree\obj\**;path\to\BlockTree\src\BlockTree\bin\**"
           LinkBase="BlockTree" />
</ItemGroup>
```

Keep the MIT notice from `LICENSE` with your plugin. Rhino 7 and other .NET Framework hosts are not
supported.

**Do not ship a separate `BlockTree.dll`.** Rhino loads one assembly per name: the first plugin to load
would supply the library to every other, and a plugin built against a newer version would fail. Built into
each plugin, every plugin runs exactly the version it was tested with, and nobody has to update together.

## How the copies work together

Each plugin then has its own copy, with its own memory. They cooperate through the document and through a
small table shared inside the Rhino process.

| Situation | What happens |
|---|---|
| One plugin has a block open | The others cannot open one: `IsOpenElsewhere` is true |
| A file is opened, imported or pasted into | Only a session that was really cut short is recovered, never another copy's live one |
| Closed blocks still waiting for their undo steps | `UndoPending` is true in every copy |
| A plugin claims a block | Every copy refuses to open it and names the owner's command |
| Groups inside blocks | Every copy reads and writes the same record |

## What your plugin should do

- Call `Sessions.Attach()` when it loads.
- Before changing the document, check `Sessions.IsOpen(doc) || Sessions.IsOpenElsewhere(doc)`. Closing a
  session removes the undo steps made while it was open, and anything new may be saved into the block.
- Do not delete block definitions while `Sessions.UndoPending(doc)` is true.
- Claim blocks (`Claims.Set`) if only your plugin should edit them.
- Never change the meaning of the `BlockTree.` keys. Copies of different versions read them.

## What one copy cannot see about another's session

`IsOpen` is false, `Current` and `CurrentObjects` are empty and `IsTemporary` is false for another copy's
session. To recognise the objects of a block another copy has open, look for the `BlockTree.Temp` user text.
The members of a group another copy has open carry no mark: treat them as not yours to change. A large
block opened lazily elsewhere has objects that are not in the model at all.

If two plugins both handle double-click, that is for those plugins to settle. BlockTree handles no
double-clicks; `Picking.Enable` watches the mouse only for its own copy's lazy sessions.

## Plugins that do not use the library

A plugin can stay out of BlockTree's way without building it in:

| To | Do this |
|---|---|
| Have editors hand your block to your own command | Set user text `BlockTree.Owner` and `BlockTree.OpenCommand` on the definition or instance |
| Know that a block or group is open | The document string `BlockTree.Session` is not empty: change nothing, or only objects you know are yours to change |
| Recognise the objects of an open block | They carry the user text `BlockTree.Temp` |
| Know that a closed session still needs its undo steps | `AppDomain.CurrentDomain.GetData("BlockTree.Shared.PendingUndo")` is a `ConcurrentDictionary<string, bool>`, or null. While a key starts with the document's runtime serial number and `/`, do not delete block definitions |

## Versions

Use 1.4.0 or later. Earlier copies do not tell the others about their sessions or pending undo steps, and
copies before 1.3.1 can take apart another copy's live edit when a file is imported.
