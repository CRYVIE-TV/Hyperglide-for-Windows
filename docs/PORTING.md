# Hyperglide for Windows: porting guide

Goal: a COMPLETE Windows port of Hyperglide (macOS, Swift). The original source is in `upstream/` (read only, git-ignored).
Target: C# / .NET 10, WPF, Windows 11, x64. Machine: RTX 5070 Ti, Polish Windows. No stubs, no TODOs, no
NotImplementedException: every feature assigned to you works or is reported honestly as missing.

## Rules
1. FROZEN: `src/Hyperglide.Abstractions/*.cs`, `src/Hyperglide.Contracts/*.cs`, `Directory.Build.props`, other owners'
   projects. Read them first. If a contract is wrong or insufficient, work around it in your own project and say so in
   your final report. You may add NuGet packages and files to your own project and test project only.
2. Several agents build at the same time. ALWAYS build and test with your own artifacts folder:
   `dotnet build src/<Project> --artifacts-path artifacts/<you> --nologo -v q` and
   `dotnet test tests/<Project>.Tests --artifacts-path artifacts/<you> --nologo`.
   If a sibling project you reference doesn't compile yet, keep writing your code and retry later (a few minutes); don't fix it.
3. Don't commit; the coordinator does. Don't start other agents. Stop only processes you started.
4. Port behaviour, not Swift syntax. Read the upstream file, keep its rules, limits, edge cases and safety checks; write
   idiomatic, compact C#. Namespaces: `Hyperglide.<Project>`. Comments only where the reason isn't obvious.
5. Port the upstream tests that cover your logic (`upstream/Tests`), in xunit, choosing the ones that pin behaviour. Tests never
   need network, keys, a microphone, a real desktop or the user's data. Set HYPERGLIDE_DATA to a temp folder when needed.
6. This is the user's real PC. Never read their documents, browser data, or credentials. Don't type, click or move the mouse
   globally and don't change their settings, registry Run key or saved credentials from tests. Opening a small window of your own
   for a visual check is fine; close it after.
7. Text the user sees goes through L10n. Base keys come from upstream; many mention macOS, ⌘, Keychain, Finder, System Settings,
   Apple Speech. Override every such key you use in `Strings/<project>.en.json` and `.pl.json` with natural Windows wording,
   and add new keys there. Same keys in both. Polish must be natural and use correct diacritics. Placeholders are {0}, {1}.

## Windows equivalents
| macOS | Windows |
|---|---|
| Accessibility (AX) | UI Automation (COM, cached requests); roles mapped to the AX names, see UIElementInfo |
| ScreenCaptureKit | Windows.Graphics.Capture, GDI fallback |
| CGEvent | SendInput with SyntheticInput.EventTag |
| Quartz points | physical pixels, PerMonitorV2 |
| cmd (⌘) | ctrl for app shortcuts. The action language has ctrl, alt, shift, win. The parser also takes cmd/command/⌘ as ctrl, option/opt as alt, super/meta/windows as win |
| ⌘Q | alt+f4 |
| ⌘Return | ctrl+enter |
| Finder / Trash / Dock / Spotlight / menu bar | File Explorer / Recycle Bin / taskbar / Start search / the window's menu bar |
| bundle id | AppId: lower-case exe name without extension, or package family name |
| Keychain | Windows Credential Manager (ISecretStore) |
| Login item | HKCU Run key |
| Menu-bar icon | tray icon |
| Apple Speech | gone. Everything is local: Parakeet TDT v3 (default) and Whisper large-v3-turbo |
| Screen Studio | OBS Studio over obs-websocket v5 (chapter markers via CreateRecordChapter) |
| T3 Code for Mac | T3 Code for Windows (UI Automation instead of AX) |
| NSPasteboard | Win32 / WPF clipboard with sequence numbers |
| UserDefaults | AppSettings (settings.json) |

## Owners
| Project | Contents |
|---|---|
| Core | Action parser and descriptions, AgentController, observation formatting, all pure checks (RiskGate, ConsentGuard, SetFocusCheck, KeyboardTarget, BatchDrop, …), prompts, instant commands, voice decisions, PerfTrace |
| Backends | Claude Code CLI, Codex app-server, HTTP providers, OpenCode, account and login, provider presets, session router |
| Platform | Perception, capture, actuation, app launcher, input monitor, hotkeys, credentials, login item, permissions |
| Voice | Microphone, Parakeet, Whisper, live words, conversation, pre-roll, reply speaker, Astra clip recording and controller |
| Commands | Polish/English local commands, aliases, catalog, T3 Code, OBS, note shelf (archive, window), field paste, model interpretation of shelf requests |
| Bar | Command bar, overlay drawings, tray icon, effort dial, glyph dictation |
| Settings | Settings window, onboarding, provider center, model catalog and readiness, shortcut recorder, licenses |
| App | Coordinator: wiring, voice/stop/hotkey flow, debug modes, packaging |
