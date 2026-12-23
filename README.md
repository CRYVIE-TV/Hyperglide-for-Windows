<div align="center">

<img src="docs/images/icon.png" width="112" alt="Hyperglide icon">

# Hyperglide for Windows

**A bar you talk or type to, and it does things on your PC.**<br>
It reads the window in front, clicks and types for you, or draws on the screen to show you how.

![Windows 11](https://img.shields.io/badge/Windows%2011-x64-0078D4)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
[![MIT license](https://img.shields.io/badge/license-MIT-FF6B2C)](LICENSE)

**English** · [Polski](README.pl.md)

<img src="docs/images/listening.png" width="720" alt="The Hyperglide bar listening and writing down spoken words">

</div>

This is an unofficial Windows port, in C# and WPF, of [Hyperglide](https://github.com/Szewowsky/Hyperglide) for macOS, which is based on [Glide](https://github.com/kendrekaran/glide).

## What it does

- **Works in your apps.** Say or type a task. Hyperglide reads the window's controls, then clicks, types and scrolls.
- **Shows you how.** It can circle buttons and number the steps right on your screen.
- **Understands speech locally.** Parakeet or Whisper runs on your PC, so your voice never leaves it.
- **Talks like Jarvis.** Turn it on in Settings › Voice: replies, questions and errors are read aloud by a calm British butler, in English. The voice is synthetic, made on your PC, and isn't a copy of the film actor's.
- **Hands-free, if you like.** Say “Jarvis, open Notepad”, and answer its questions with a spoken “yes” or “no”. Talk over Jarvis and he stops to listen while his work goes on. All of this is off until you turn them on in Settings › Voice. While “Jarvis” is on, the microphone stays open; the sound is recognized on your PC and never saved or sent.
- **Uses the AI you have.** Claude Code or Codex with your existing sign-in, OpenCode, Ollama, LM Studio, or your own API key.
- **Asks first.** Sending, publishing, paying and deleting need your OK. It refuses to type into password fields.
- **Keeps a Shelf.** Save screenshots, selections and notes by voice, and paste them later.
- **Speaks English and Polish.** The interface is in both languages. Most built-in local command phrases are Polish.

| It asks before risky steps | It points things out on the screen |
|:---:|:---:|
| <img src="docs/images/confirm.png" alt="Question before moving files to the Recycle Bin"> | <img src="docs/images/overlay.png" alt="Numbered hints drawn over a window"> |

<details>
<summary><b>Settings: choosing the AI</b></summary>
<br>
<img src="docs/images/settings.en.png" width="760" alt="AI providers in the settings">
</details>

## Getting started

You need Windows 11 (x64), the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and PowerShell 7.

```powershell
git clone https://github.com/CRYVIE-TV/hyperglide-For-Windows.git
cd hyperglide-For-Windows
pwsh packaging/build.ps1
```

1. Run `artifacts\release\Hyperglide-0.8.2-setup.exe`. It installs for you only, without administrator rights. The file isn't signed, so SmartScreen may warn you.
2. Choose your AI in the setup window. Claude Code and Codex use the account you are signed in to in the terminal.
3. Download a speech model if you want to talk (Parakeet, about 670 MB).

## Shortcuts

| Shortcut | Action |
|---|---|
| <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>Space</kbd>, tap | Show or hide the bar |
| <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>Space</kbd>, hold | Talk; letting go sends it |
| <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>D</kbd> | Hands-free conversation |
| <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>V</kbd>, hold | Astra clip: up to 10 s of screen and sound, described by Codex (off until you turn it on) |
| <kbd>Esc</kbd> <kbd>Esc</kbd> | Stop the task |

Moving the mouse or typing pauses a running task. You can change the global shortcuts in Settings. If the main one is taken, setup picks another.

## Privacy

- When you give a task, the text of the window and, if needed, a screenshot go to the AI you chose.
- Your voice is recognized on this PC.
- API keys are in Windows Credential Manager. Everything else is in `%LOCALAPPDATA%\Hyperglide`.
- The error log doesn't record your commands or what is on the screen.

## Good to know

- Real microphones, Astra clips, OBS Studio, T3 Code and API-key providers still need more testing in everyday use. Reports are welcome.
- Windows running as administrator can't be read or clicked unless Hyperglide runs as administrator too.
- Recording is controlled through OBS Studio, not Screen Studio as on the Mac.
- If windows are blank, start the app with `--software-rendering`.

## Development

```powershell
dotnet build Hyperglide.slnx
dotnet test Hyperglide.slnx
```

| Folder | Contents |
|---|---|
| `src/Hyperglide.App` | Start-up, and how the parts are connected |
| `src/Hyperglide.Core` | The agent loop and safety checks |
| `src/Hyperglide.Backends` | Claude Code, Codex, OpenCode and HTTP providers |
| `src/Hyperglide.Platform` | Reading the screen, mouse, keyboard, shortcuts |
| `src/Hyperglide.Voice` | Microphone, speech models, Astra clips |
| `src/Hyperglide.Commands` | Local commands, Shelf, OBS, T3 Code |
| `src/Hyperglide.Bar`, `src/Hyperglide.Settings` | The interface |

The rules of the port are in [docs/PORTING.md](docs/PORTING.md). Some tests open small windows of their own, so leave the mouse and keyboard alone while they run.

## Contact

- **Discord:** `cryvie`
- **Email:** [cryvie@outlook.com](mailto:cryvie@outlook.com)
- **Bugs and ideas:** [open an issue](https://github.com/CRYVIE-TV/hyperglide-For-Windows/issues)

## Credits and license

[MIT](LICENSE). Thanks to the authors of [Hyperglide](https://github.com/Szewowsky/Hyperglide) and [Glide](https://github.com/kendrekaran/glide). Libraries and speech models are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
