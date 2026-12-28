# 115US · Source snapshot and engineering notes

[中文首页](README.md) · [Engineering notes](reference/README.md) · [Scope and omissions](docs/scope.md) · [Platform comparison](docs/platforms.md)

The December 24, 2026 snapshot covers the [Windows server](windows/server), [Linux server](linux/server), [player launcher](windows/launcher), [desktop GM and bridge](windows/launcher/gm), [web administration](windows/server/cmd/gmtool) and [Windows workbench](tools/cloud-manager). The launcher under [linux](linux/launcher) is a Windows client paired with the Linux server branch.

This source release is intended for code review and comparison. A full build requires additional source and embedded resources. No compilation, automated tests, service startup or gameplay verification were performed for this publication. The repository excludes game binaries, live configuration, database files, credentials and player logs.

The server, launcher and nested GM modules declare Go 1.26.0. The desktop workbench targets .NET 10 Windows Forms. Read the module manifests and the scope document before using any original build scripts. Historical notes are in Chinese. They distinguish design proposals, candidate changes and confirmed observations.

The repository retains its original [root license](LICENSE) and the server project's [GPLv3 text](windows/LICENSE). Check each component's own notices and upstream terms. The root license does not relicense third-party material. See the [Chinese README](README.md) for attribution and a directory-by-directory guide.
