# BlockTree: how nested blocks and groups work

## 1. Scope

A library for Rhino plugins, with two layers:

- **Structure:** walk, create and change nested blocks and groups, with no edit mode.
- **Sessions:** open any depth for the user to edit, then save or cancel.

It uses RhinoCommon and has no buttons or double-click handling; an editor is one client of it.
One source builds for Rhino 8 and Rhino 9.

## 2. Terms

| Term | Meaning |
|---|---|
| Definition | A Rhino block definition |
| Instance | One placement of a definition |
| Path | A top-level object in the document, then the **position** of one object per level down to the target. Valid until a definition on the path is reordered or gains or loses objects; BlockTree's writes keep order |
| Level | One open step of a session: one block or group |
| Session | The stack of open levels. One per document |

## 3. Structure

- Containers are blocks and groups. Both can be walked and opened the same way.
- Nesting has no fixed depth. A definition may never contain itself, directly or indirectly.

Rules for every write:

1. Check for recursion first. Refuse with a message; change nothing.
2. Change a definition in place, keeping its definition ID.
3. Never rely on the IDs of objects inside a definition. Replacing geometry gives them new IDs.
4. Preserve attributes and user text. Restore group membership after writing, because Rhino 8's add and
   replace calls drop it.
5. Write objects that were not changed from their original definition geometry, so repeated edits through
   scaled instances cannot drift.
6. Prepare everything before touching the document, so a failure changes nothing.

Changing a nested definition changes every instance of it. **Make unique** on a path copies each
definition along that path as needed, so only the chosen occurrence changes. A definition counts as
shared when it shows in more than one place, or when a block that is placed nowhere holds it.

## 4. Names

- The library never renames a user's definition.
- A copy it makes is named `<name>_2`, `_3`, and so on.
- A plugin that creates definitions should start their names with its own prefix, such as `MyPlugin_`.

## 5. Metadata

All data lives in the document, so it follows save, copy and undo. The library's keys start `BlockTree.`.

| Key | Where | Holds |
|---|---|---|
| `BlockTree.Groups` | Object inside a definition | Group membership as JSON `[{Id, Name}]`. Groups are always stripped before Rhino's write call and added back after, which avoids Rhino 8 dropping them and Rhino 9 duplicating them |
| `BlockTree.Owner` | Instance or definition | Plugin that claims it |
| `BlockTree.OpenCommand` | Instance or definition | Command that opens it |
| `BlockTree.Temp` | Temporary copy | Which session, level and position it stands for |
| `BlockTree.Session` | Document | Open levels and everything changed, for recovery |

User text on definition objects and on definitions survives writing and reopening a file. Plugins keep
their own keys under their own prefix. The library copies them and does not read them.

## 6. Sessions

**Open** one level: put temporary copies of the contents in place using the combined transform of all
levels above, hide the opened object, lock or hide the rest, and record every change in
`BlockTree.Session`. Nested blocks stay blocks, so a level copies only what is directly in it.

**Holding the outside.** Rhino's Show, Unlock and similar commands reach everything, including what a
session holds. When a command ends, anything outside the current level that has become visible and unlocked
is hidden or locked again: what the session holds, and what was already hidden or locked when the level
opened. The objects being edited are left alone, as are objects drawn or moved out during the level. Code
that shows or unlocks objects without a command calls `Sessions.HoldOutside`; `RevealOutside` suspends it.
Turning a layer on or unlocking one is not reversed.
Rhino reports every object it shows, unlocks, adds, replaces or brings back, so only those are checked and
the cost does not grow with the size of the model or the block. Headless documents report nothing; there
every held object is checked.

**Save** one level: apply the write rules above, remove the temporary objects, restore the earlier hidden
and locked states. Model-space objects added during the level go into it, if they are visible and
unlocked. A level saved with nothing changed writes nothing.

**What counts as changed.** A copy is stored again when its geometry was replaced (new serial number), its
groups changed, or its attributes changed. Rhino keeps the serial number when only attributes change (layer,
colour, linetype, print width and every override, name, user text), so a live document's attribute events
mark the copy as edited; a change of mode alone (hide, lock) is not an edit. Headless documents report no
events, so there the attributes are compared with how they were when the copy was made.

**Texture mappings** belong to an object together with a transform that moves the mapping with the object.
Geometry is moved into the model's coordinates on open and back on save, so the mapping transforms are too:
`ToWorld * transform` on open, `FromWorld * transform` on save, for objects that have mappings, in blocks not
at the origin. Items read from a block carry `DefinitionItem.Mappings`; `RemapMappings` asks a write to set
them again after the objects are stored. Without this the textures slide off their objects whenever the
block is placed away from the origin, turned, scaled or mirrored.

**Cancel** one level: discard its changes and restore states. Inner levels already saved stay saved.

**Lazy open** (`OpenMode.Lazy`; `Auto` picks it for blocks of `Sessions.LazyThreshold` objects or more).
Nothing is copied and the block stays on screen, locked, so Rhino picks only copies. What has not been
picked therefore looks locked. An object is copied out when picked (`Picking`, or `Sessions.Extract` from
code). When a copy is changed, moved or deleted, its original is moved to a temporary layer that is turned
off. Limits: selection commands that do not click (SelAll, SelLayer ...) see only picked objects
(`Sessions.ExtractAll` copies everything out); other instances of the same block do not show changed
originals until the level closes; crossing-window picks judge by bounding box.

**Undo.** Opening and closing make no undo steps. Edits are undoable while their level is open. Closing a
level removes its edit steps, so no later undo can bring back temporary objects. When the session ends,
each block that was saved gets one undo step. If a command is still recording, this waits for Rhino's idle
time (`Sessions.UndoPending`). Undoing back past the start of a session leaves it.

**Saving the file mid-edit** (`Sessions.SaveBlocksWithFile`, on by default): open levels are saved into
their blocks just before Rhino writes, so the file is clean and holds the edits; the levels reopen when the
save is done. Autosave and Export leave the session alone. `Sessions.Recover`, run on file open after
`Sessions.Attach`, puts right an autosave file or a crash: unsaved edits in open levels are lost, saved
levels stay saved.

**Claims.** Before opening a block, the claim keys are checked. A claimed block raises
`BlockClaimedException` naming the owner's command.

## 7. Groups inside blocks

Rhino 8 stores group membership of objects inside definitions but drops it on opening the file, and after a
second save and reopen the group itself is gone. BlockTree records the membership in `BlockTree.Groups` and
rebuilds the groups when a level is opened (or through `Definitions.RebuildGroups`). Rhino 8's own tools do
not show them after a reopen until then.

## 8. Several plugins

See [PLUGINS.md](PLUGINS.md).


## What Cancel discards (1.7.0)

Cancelling a level discards everything that happened at that level, not only the temporary copies: objects drawn,
pasted or copied while it was open are removed too, as are copies made by moving objects out of an inner level that
was saved. Before 1.7.0 they stayed in the model as loose objects, and in a nested edit the ones drawn in a cancelled
inner level were taken into the block above when that was saved. Blocks made for a unique save of an inner level are
deleted when the outer level is cancelled and nothing uses them. Marks that Make unique put on the levels above are
taken back when the level that put them there is cancelled. Group levels see changes to an object's attributes, so
Cancel reverts them and Save counts them.

## Recovery without the plugin loaded (1.7.0)

A session record in a file that no copy of BlockTree is keeping alive was left by a session that was cut short.
`IsOpenElsewhere` no longer reports it, and the next `Open` recovers the document first, so a plugin that loaded after
the file was opened does not refuse every edit.

## Moving the origin (1.7.0)

`OriginChange.MoveOrigin` (the default) changes where the origin is and leaves everything where it is on screen: the
contents shift in the block and every placement shifts to match. `OriginChange.MoveObjects` shifts the contents the
same way and leaves the placements, so the objects move and the picked point lands where the origin was. Either way a
texture mapping moves with its object. A block whose origin cannot be changed (it, or a block holding it, is linked)
is found out when the level is saved, before anything changes, and undoing an origin move reports a refusal instead of
throwing into Rhino's undo.
