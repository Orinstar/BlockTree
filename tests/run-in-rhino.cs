// Runs the BlockTree tests inside a live Rhino. Paste into RhinoAI's run_csharp (or Rhino's script editor).
// Build first:  dotnet build tests\BlockTree.Tests\BlockTree.Tests.csproj -o tests\bin
// The assemblies are loaded from memory into a throwaway load context, so they can be rebuilt
// without restarting Rhino. Set `filter` to run only tests whose name contains it.
using System;
using System.IO;
using System.Runtime.Loader;

string filter = null;
var dir = @"C:\path\to\BlockTree\tests\bin\"; // set to your copy
var context = new AssemblyLoadContext("blocktree-tests-" + Guid.NewGuid().ToString("N"), isCollectible: true);
var library = context.LoadFromStream(new MemoryStream(File.ReadAllBytes(dir + "BlockTree.dll")));
context.Resolving += (c, name) => name.Name == "BlockTree" ? library : null;
var tests = context.LoadFromStream(new MemoryStream(File.ReadAllBytes(dir + "BlockTree.Tests.dll")));
Console.WriteLine(tests.GetType("BlockTree.Tests.Runner").GetMethod("RunAll").Invoke(null, new object[] { filter }));
context.Unload();
