# The commands your code calls

All in the `BlockTree` namespace. Every method that takes a document is for Rhino's main thread. Refusals
throw `BlockTreeException`. The source comments give the full detail.

## Edit sessions: `Sessions`

| Member | What it does |
|---|---|
| `Attach()` / `Detach()` | Start or stop watching documents: recovery on file open, saving open blocks with the file |
| `OpenObject(doc, objectId, outside?, ignoreClaims, mode)` | Open a placed block: in the model, or among the objects of the current level |
| `Open(doc, path, outside, ignoreClaims, mode)` | Open the block at a `BlockPath`, opening each level above it |
| `OpenGroup(doc, groupIndex, outside?)` | Open a group |
| `Save(doc)`, `Cancel(doc)`, `CloseAll(doc, save)` | Close the current level, or all of them |
| `IsOpen(doc)`, `IsOpenElsewhere(doc)` | Is a session open in this copy, or in another plugin's |
| `Current(doc)`, `Levels(doc)` | The open level or levels, as `EditLevel` |
| `CurrentObjects(doc)`, `IsTemporary(obj)` | The editable objects of the current level |
| `Add(doc, ids)`, `Release(doc, ids)`, `RevealOutside(doc)` | Move objects into or out of the level |
| `SetOutside(doc, Outside.Lock or Outside.Hide)` | How everything outside is held |
| `HoldOutside(doc)`, `KeepOutsideHeld` | Put the outside back after Show or Unlock; runs by itself after each Rhino command |
| `CurrentOtherUses(doc)`, `CurrentIsShared(doc)` | Whether saving changes other places too |
| `MakeCurrentUnique(doc, name)`, `SuggestUniqueName(doc)` | Save into a new block used only here |
| `RenameCurrent(doc, name)`, `SetCurrentOrigin(doc, point, change)` | Applied when the level is saved. `change` is `OriginChange.MoveOrigin` (default: the origin moves, everything stays where it is) or `MoveObjects` (placements stay, the objects move) |
| `UndoPending(doc)` | Closed sessions still have undo steps to make; do not delete definitions |
| `Recover(doc)` | Repair a document whose session was cut short |
| `SaveBlocksWithFile`, `LazyThreshold` | Settings |
| `Extract(doc, positions)`, `ExtractAll(doc)`, `Refresh(doc)`, `LazyBlock(doc)` | Lazy levels |

`OpenMode`: `Copy` copies every object out; `Lazy` copies objects as they are picked; `Auto` chooses by
`LazyThreshold`.

## Blocks without an edit: `Definitions`

| Member | What it does |
|---|---|
| `Read(doc, definition)` | Contents as `DefinitionItem(Geometry, Attributes)`; `Mappings` lists each object's texture mappings (`MappingRef`: channel, mapping, object transform). Set `RemapMappings` on an item you make from an object you moved yourself, and a write sets those mappings again after storing it |
| `Write(doc, definition, items)` | Replace contents, keeping the ID, name and instances |
| `Add(doc, name, description, items)` | A new definition |
| `Copy(doc, definition[, name])` | A copy under a new name |
| `Rename(doc, definition, name)` | Rename |
| `ChangeOrigin(doc, definition, point, change)` | Move the origin; by default nothing appears to move (`OriginChange.MoveOrigin`). `MoveObjects` leaves the placements and moves the objects. Texture mappings follow their objects. `RequireOriginChangeable` says beforehand whether it can be done |
| `Sessions.AnyOpen` | True when any document has a session open: for event handlers that must do nothing otherwise |
| `SetAttributes(doc, definitionObject, attributes)` | Change one object's attributes without a rewrite |
| `RebuildGroups(doc, definition)` | Restore groups Rhino 8 dropped |
| `Occurrences(definition, counts?)` | How many places show it |
| `IsShared(definition)`, `IsInUnusedBlock(definition)` | Whether a change reaches further than one place |
| `UnusedName(doc, name)` | The next free `name_2`, `name_3` ... |
| `RequireNoRecursion(doc, target, items)` | Refuse a block inside itself |

## Make unique: `Unique`

| Member | What it does |
|---|---|
| `MakeUnique(doc, instanceIds, name)` | Give these placements of one block their own copy |
| `MakeUnique(doc, path)` | Make one nested occurrence, and the blocks above it, its own |

## Walking: `Tree`, `BlockPath`, `BlockNode`

```csharp
var tree = new Tree(doc);
foreach (var node in tree.Walk(tree.Top(instanceId)))
    RhinoApp.WriteLine($"{node.Depth} {node.Object.Attributes.Name} {node.Definition?.Name}");
```

`Top`, `Resolve(path)`, `Children(node)`, `Contents(definition)`, `Walk(start, maxDepth)`. A node gives
`Path`, `Parent`, `ToWorld`, `ContentsToWorld`, `IsBlock`. Each definition is read once per `Tree`.

## Owning a block: `Claims`

```csharp
Claims.Set(definition, new Claim("My plugin", "MyOpenCommand"));
Claim? owner = Claims.Find(instance);
```

Opening a claimed block throws `BlockClaimedException`, whose `Claim` names your command.

## Picking in lazy levels: `Picking`

`Enable()` copies objects out as the user clicks or drags. `Pick` and `PickWindow` return positions for
your own tools.

## Timing: `Diagnostics`

Set `Diagnostics.Timer` to receive the duration of internal steps.
