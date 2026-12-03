# Contributing to OpenGoTo

Thanks for helping. The most useful thing right now is **reports from real telescopes**: the code has only run against the built-in simulators.

## Reporting a bug or a night's results

Open an issue with the *Bug report* or *Field report* template. Please include:

- Your mount (e.g. NexStar Evolution 8, SE 6, a Sky-Watcher via ASCOM) and how it was connected (Evolution WiFi, AUX port, hand controller over USB, ASCOM driver, Alpaca).
- The hand controller or WiFi module firmware, if you know it.
- The desktop app or the server, which OS, and which OpenGoTo version (the release name, or the commit).
- What you did, what happened, and what you expected. The **Log** page (☰ → Log) is the best help: paste the lines around the problem.

Please don't paste your exact location, admin key or telescope keys (the `#k=` or `#admin=` part of page addresses).

## Changing the code

You need the **.NET 10 SDK**. The desktop app is Windows-only (WPF); everything else builds and runs on Linux and macOS too.

```powershell
dotnet build OpenGoTo.slnx
dotnet test
```

- The built-in simulators (Settings → Connection → *Simulator*) let you try everything without a telescope.
- Keep the app's logic in `src/OpenGoTo.Core` (no UI) so the desktop app, the server and the phone page share it, and add a test in `tests/OpenGoTo.Tests` for what you change.
- Anything that moves the mount must stay safe: keep the GoTo altitude limits, the Sun checks and "Esc / Stop stops everything".
- User-facing text is plain and short. Say what happens, not how it's implemented.
- CI builds and tests every pull request on Windows and Linux.

By contributing, you agree that your contribution is licensed under the project's [MIT License](LICENSE).

## Releases

Maintainers push a version tag (`git tag v0.2.0 && git push origin v0.2.0`). The *Release* workflow then builds the desktop app and the server for every platform and publishes a GitHub release with the downloads.
