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
- **Remembers, if you like.** Turn on conversation memory in Settings › Behavior: after a restart it knows what you last talked about. Encrypted, on your PC, never the screen’s contents.
- **Hands-free, if you like.** Say “Jarvis, open Notepad”, and answer its questions with a spoken “yes” or “no”. After that, just keep talking: no name needed until a minute of silence or “that’s all”. Talk over Jarvis and he stops to listen while his work goes on. All of this is off until you turn them on in Settings › Voice. While “Jarvis” is on, the microphone stays open; the sound is recognized on your PC and never saved or sent.
- **Lives on your desktop, if you like.** Turn on the sphere in Settings › Behavior: rings of light that open when Jarvis listens, spin while he works and pulse with his voice. Clicks go through it, recordings leave it out, and it leaves for full-screen games and films.
- **Bar or avatar.** In Settings › Behavior you choose how Hyperglide looks: a bar along the top of the screen, or the sphere with the same panel beside it and nothing along the top. Both can do the same.
- **Reaches you when you are away.** Talk to Jarvis from your phone over a private page (Tailscale, never on the public internet) and approve risky steps with a button there. Say “call me when you’re done” and he rings your phone through a free Linphone account when the task ends, and briefly gives the result; “call me tomorrow at 8:30” plans a call, which outlives a restart. Unanswered, he tries only once more. When a task fails, a decision is waiting, a disk is nearly full or the graphics card overheats, a notification comes; if you allow it, he also rings on his own then, within quiet hours and limits. All of it is off until you set it up in Settings › Phone.
- **Talks on the phone.** When Jarvis calls you over Linphone, or you ring him, you can speak to him in that call and hear his answers. A risky step is approved only by a call code on the phone’s keypad, never by a spoken yes; sentences about passwords and codes are left out. Off until you turn it on in Settings › Phone.
- **Doesn’t stop at a limit.** When Claude’s plan is used up, another AI you have set up (Codex, for example) can finish the task: it gets the list of steps already done, doesn’t repeat them and asks for approval anew. Once the plan is renewed, Hyperglide goes back to Claude. Off until you turn it on in Settings › AI.
- **Listens to you, not to itself.** It takes what the loudspeakers play out of the microphone, and once you record a short sample in Settings › Voice, it obeys only your voice. The recording isn't kept; an encrypted description of the voice stays on this PC. It is a convenience, not a lock.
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

**[Download the latest installer](https://github.com/CRYVIE-TV/hyperglide-For-Windows/releases/latest)** for Windows 11 (x64), then follow the steps below.

To build it yourself instead, you need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and PowerShell 7.

```powershell
git clone https://github.com/CRYVIE-TV/hyperglide-For-Windows.git
cd hyperglide-For-Windows
pwsh packaging/build.ps1
```

1. Run the downloaded `Hyperglide-<version>-setup.exe` (your own build is in `artifacts\release`). It installs for you only, without administrator rights. The file isn't signed, so SmartScreen may warn you.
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

- Settings › Control says in plain words which data goes to the AI and which never does. The same page stops everything, shows the log of all actions and what Jarvis remembers, and goes back to an earlier copy of the memory and the settings.
- When you give a task, the text of the window and, if needed, a screenshot go to the AI you chose.
- What Jarvis reads with his tools goes there too: files (on by default, can be turned off), and, once you turn them on, your calendar and the services you connect. Tasks in the background and from the schedule read only what their words name; the weekly look sends the goal it is about, and Jarvis’s own improvements only counts and causes of failures.
- Looking things up sends the words of the search to Wikipedia and Mwmbl, or to Brave or your own SearXNG if you choose them, and the pages that are read see your internet address.
- Goals, procedures, the schedule, plans and results are encrypted on this PC. The daily copies hold them too; uninstalling offers to delete everything.
- Your voice is recognized on this PC.
- API keys are in Windows Credential Manager. Everything else is in `%LOCALAPPDATA%\Hyperglide`.
- If you give it the link of a GitHub issue to watch, GitHub is asked for new comments every 3 minutes, without signing in.
- The error log doesn't record your commands or what is on the screen.

## Good to know

- Real microphones, Astra clips, OBS Studio, T3 Code and API-key providers still need more testing in everyday use. Reports are welcome.
- Windows running as administrator can't be read or clicked unless Hyperglide runs as administrator too, or is installed with `packaging/install-administrator-windows.ps1`: that signs the build with a certificate only your PC trusts and puts it in Program Files, so it can operate those windows without being an administrator. The prompts of User Account Control always stay yours.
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
