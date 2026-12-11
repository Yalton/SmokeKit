# SmokeKit (Godot C# addon)

A batch headless smoke-harness framework for Godot 4 / C#: a common
`SmokeHarness` base class, shared `Smoke.Check`/`Finish` assertion helpers,
and a `BatchSmokeHost` main loop that runs a whole bucket of harnesses inside
ONE Godot boot instead of one cold boot per harness. Dependency-free
(`GD.Print` logging, no other module or host-project references).

## Files

| File | Role |
|------|------|
| `SmokeHarness.cs` | Abstract base class a harness derives from — `_Initialize()`, `_Process()`/`_PhysicsProcess()`, `Quit(exitCode)`, proxies onto the live host `SceneTree`. |
| `Smoke.cs` | Shared `Check(cond, label)` / `Finish(harness, name)` assertion helpers with a vacuous-green guard (zero checks = failure). |
| `BatchSmokeHost.cs` | `SceneTree` main loop, invoked with `-s`, that discovers harnesses by name via reflection and runs them in one boot. |
| `Log.cs` | Internal `GD.Print` logging shim. |
| `KitLive.cs` | Prints the `[SmokeKit] live` marker once per process. |

## Install

```bash
git submodule add git@repo.billbert.co:artifactory/SmokeKit.git addons/SmokeKit
```

Submodule only: do not copy or edit the kit's files. If you already committed the
folder inline, `git rm -r --cached addons/SmokeKit` first; `git submodule add`
refuses a path that is already in the index.

## Wiring

No autoload and no setup step. Write a harness in your own project:

```csharp
using SmokeKit;

public class SaveLoadSmoke : SmokeHarness
{
    public override void _Initialize()
    {
        Smoke.Check(1 + 1 == 2, "arithmetic works");
        Smoke.Finish(this, nameof(SaveLoadSmoke));
    }
}
```

Then run one or more harnesses in a single headless boot:

```bash
godot --headless --path . -s res://addons/SmokeKit/BatchSmokeHost.cs -- SaveLoadSmoke
```

The batch host prints `[SmokeKit] live` once when it starts, then one
`[BATCH-RESULT] <Harness> rc=<code>` line per harness, and exits non-zero if
any harness failed.

## Setup

1. Install the submodule (see Install).
2. There is no autoload and nothing to register in Project Settings —
   SmokeKit is a library of types plus a main-loop entry point, not a
   plugin.
3. Write harnesses that derive `SmokeHarness` in your own project (they must
   live in your project's compiled assembly — see Porting caveats).
4. Invoke a batch of them headlessly:

   ```bash
   godot --headless --path . -s res://addons/SmokeKit/BatchSmokeHost.cs -- MyHarness AnotherHarness
   ```

## API

```csharp
using SmokeKit;

public class MyHarness : SmokeHarness
{
    public override void _Initialize()
    {
        Smoke.Check(1 + 1 == 2, "arithmetic works");
        Smoke.Finish(this, nameof(MyHarness));
    }
}
```

`BatchSmokeHost` reflects over its own assembly for non-abstract
`SmokeHarness` subclasses matching the names passed after `--`, runs each
one's `_Initialize()` (and pumps `_Process`/`_PhysicsProcess` frames if it
doesn't `Quit()` synchronously), and prints one result marker per harness:

```
[BATCH-RESULT] MyHarness rc=0
```

Process exit code is `0` when every harness passed, `1` if any failed, `2`
on a usage error (no harness names given, or an unresolved name).

## Porting caveats

Not an autoload — install the folder and reference the types.
`BatchSmokeHost` is a `SceneTree` main loop invoked with `-s`, not a scene.
Harnesses are discovered by name via reflection, so they must live in the
consuming assembly. Honours a `SMOKE_TIMEOUT` env var as a per-harness
watchdog. Exit codes: 0 = every harness passed, 1 = any failed, 2 = usage
error.
