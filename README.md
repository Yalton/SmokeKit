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

## Install

The repository is private, so whoever installs it needs access to
`repo.billbert.co`.

As a submodule, if you want `git pull` to bring updates:

```bash
git submodule add git@repo.billbert.co:yalt/SmokeKit.git addons/SmokeKit
```

Or copy the folder into `res://addons/SmokeKit/`. There is no build step and no
dependencies, so a plain copy works exactly as well and is easier to edit in
place — which the porting caveats below assume you may want to.

If you already committed the folder inline, `git rm -r --cached addons/SmokeKit`
first; `git submodule add` refuses a path that is already in the index.

## Setup

1. Copy/clone this folder to `res://addons/SmokeKit/`.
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
