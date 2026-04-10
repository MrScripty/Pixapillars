# PantographHeadless

## Purpose
This directory contains the generated C# UniFFI binding source consumed by the
native Pantograph bridge.

## Contents
| File/Folder | Description |
|-------------|-------------|
| `pantograph_headless.cs` | Generated C# binding for the `pantograph_headless` native library. |

## Ownership
Do not edit generated binding files manually. Regenerate them from the same
Pantograph build that produced the native `pantograph_headless` shared library.

## Runtime Contract
The generated C# binding must match the loaded native library exactly. During
local development, `launcher.sh` points native-library resolution at the
Pantograph build output.
