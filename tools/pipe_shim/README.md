# PipeShim

Lightweight `.NET 11` stdin/stdout forwarding shim (`PipeShim.csproj`) for wrapping UCI engine executables.

## Behavior

When launched, `PipeShim` resolves the target executable in one of two ways:
1. If `args[0]` ends with `.exe`, it uses `Path.GetFullPath(args[0])`.
2. Otherwise, it looks for `<current_exe_dir>/<current_exe_name>_real.exe`.

It then spawns the target process with redirected `stdin`/`stdout` (leaving `stderr` inherited) and forwards streams in real time with immediate flushes, returning the child process exit code.

## Build

```powershell
dotnet build tools/pipe_shim/PipeShim.csproj -c Release
```
