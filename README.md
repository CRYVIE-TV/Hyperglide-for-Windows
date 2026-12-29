<div align="center">

<img src="docs/images/icon.png" width="112" alt="Hyperglide icon">

# Hyperglide for Windows

**A bar you talk or type to, and it does things on your PC.**<br>
It reads the window in front, clicks and types for you, or draws on the screen to show you how.

![Windows 11](https://img.shields.io/badge/Windows%2011-x64-0078D4)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
[![MIT license](https://img.shields.io/badge/license-MIT-FF6B2C)](LICENSE)

**English** · [Polski](README.pl.md)

<img src="docs/images/listening.en.png" width="720" alt="The Hyperglide bar listening and writing down spoken words">

</div>

This is an unofficial Windows port, in C# and WPF, of [Hyperglide](https://github.com/Szewowsky/Hyperglide) for macOS, which is based on [Glide](https://github.com/kendrekaran/glide).

## What it does

Say or type a task, and Hyperglide carries it out in the apps you already use. Its assistant is called **Jarvis**: he can talk, remember, look after the PC and reach you on the phone. Whatever goes further than a task in front of you can be switched off in Settings.

| It asks before risky steps | It points things out on the screen |
|:---:|:---:|
| <img src="docs/images/confirm.en.png" alt="Question before moving files to the Recycle Bin"> | <img src="docs/images/overlay.en.png" alt="Numbered hints drawn over a window"> |
| **It answers in the bar** | **It shows when it can't hear you** |
| <img src="docs/images/answer.en.png" alt="An answer in three numbered steps"> | <img src="docs/images/muted.en.png" alt="The bar with the microphone muted for Jarvis"> |

### In your apps

- **Works for you.** It reads the window's controls, then clicks, types and scrolls. Moving the mouse or typing yourself pauses it.
- **Shows you how.** It can circle buttons and number the steps right on your screen.
- **Asks first.** Sending, publishing, paying and deleting need your OK, and it refuses to type into password fields. When you tell it to write to a certain person, that is the OK for one message to that person.
- **Uses the AI you have.** Claude Code or Codex with your existing sign-in, OpenCode, Ollama, LM Studio, or your own API key. When Claude's plan is used up, another AI you have set up can finish the task, if you turn that on in Settings › AI.
- **Learns interfaces.** It notes what the buttons, tabs and shortcuts of apps and sites open, and uses that next time. Only common interface words are kept, never your texts.
- **Keeps a Shelf.** Save screenshots, selections and notes by voice, and paste them later.

### Voice

- **Understands speech locally.** Parakeet or Whisper runs on your PC, so your voice never leaves it.
- **Talks like Jarvis.** A calm British butler reads replies, questions and errors aloud, always in English; you can speak Polish to him. The voice is synthetic, made on your PC, and isn't a copy of the film actor's.
- **Hands-free, if you like.** Say “Jarvis, open Notepad”, then just keep talking: no name needed until a minute of silence or “that's all”. Talk over him and he stops to listen while his work goes on. Answer his questions with a spoken “yes” or “no”.
- **Mute only for him.** <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>J</kbd> or the button in the bar closes the microphone for Hyperglide, also after a restart. Discord and other programs keep theirs.
- **Listens to you, not to itself.** It takes what the loudspeakers play out of the microphone, and once you record a short sample, it obeys only your voice. The recording isn't kept. It is a convenience, not a lock.

### Bar or sphere

In Settings › Behavior you choose how Hyperglide looks: a bar along the top of the screen, or a sphere of light with the same panel beside it. Clicks go through the sphere, recordings leave it out, and it leaves for full-screen games and films.

<div align="center">
<img src="docs/images/sphere.png" width="820" alt="The sphere in four states: listening, working, speaking and waiting for an answer"><br>
<sub>Listening · working · speaking · waiting for your answer</sub>
</div>

### Assistant

Each part has its own card in Settings › Assistant.

- **Looks after the PC.** Temperatures, disks, busy programs, updates, autostart and large files. He only reads by himself and asks before every change.
- **Keeps your schedule.** “Remind me tomorrow at 9”, repeated work, a morning report, quiet hours, and a daily limit for the AI.
- **Finishes long tasks.** The plan and the progress outlive a restart, and he offers to go on. Every task ends as done, not done or not sure.
- **Looks things up.** He searches the internet in the background and names the sources he really read.
- **Uses tools.** He finds and reads files. Tidying files (with undo), Google Calendar, notes to your phone and your own connections stay off until you switch them on.
- **Works in the background.** Up to three tasks at once, without your mouse or keyboard. They only read and prepare; a change they want waits for your yes.
- **Learns procedures and follows goals.** You see and can edit the whole text of a procedure before it is kept. Once a week he looks at a goal and proposes one next step.
- **Proposes his own improvements.** At most once in two weeks, only with evidence, and each needs your yes. A set of test tasks, started only by you, measures whether he gets better.

### When you are away

- **On your phone.** Talk to Jarvis over a private page (Tailscale, never on the public internet) and approve risky steps with a button there.
- **By phone call.** “Call me when you're done” or “call me tomorrow at 8:30” rings your phone through a free Linphone account. You can also ring him and talk. In a call, a risky step is approved only by a code on the keypad, never by a spoken yes.
- **Notifications.** He can tell you about messages in the apps you choose, Discord first. Their words go to no AI. The phone gets a notice when a task fails, a decision waits or the PC has a problem.
- **A mailbox of his own.** A Gmail account whose address is fixed in the source. You see an email in full before it goes out, unless it has no attachment and goes only to you or to an address you said in the order.

All of this is off until you set it up in Settings › Phone and Settings › Behavior.

### Memory and control

- **Remembers what you tell him.** “My favourite food is pizza” is enough; he confirms it and you can undo it. Passwords and codes are never kept.
- **Stops at once.** <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>Q</kbd> or “stop everything” ends tasks, speech and calls. Nothing starts again, not even after a restart, until you say “resume”.
- **Shows what it did.** Settings › Control has the log of all actions, the memory, the rules on which data goes to the AI, and daily copies you can go back to.

The interface is in English and Polish. Most built-in local command phrases are Polish.

<details>
<summary><b>Settings: AI, Assistant and Control</b></summary>
<br>
<img src="docs/images/settings.en.png" width="760" alt="AI providers in the settings">
<br><br>
<img src="docs/images/assistant.en.png" width="760" alt="The parts of the assistant in the settings">
<br><br>
<img src="docs/images/control.en.png" width="760" alt="Stopping, memory, data, the log and the copies in the settings">
</details>

<sub>The pictures are drawn by the app's own views with made-up data.</sub>

## Getting started

**[Download the latest installer](https://github.com/CRYVIE-TV/Hyperglide-for-Windows/releases/latest)** for Windows 11 (x64), then follow the steps below. This page describes the current source, which can be ahead of the installer; the [changelog](CHANGELOG.md) lists what isn't released yet.

To build it yourself instead, you need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and PowerShell 7.

```powershell
git clone https://github.com/CRYVIE-TV/Hyperglide-for-Windows.git
cd Hyperglide-for-Windows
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
| <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>J</kbd> | Mute or unmute the microphone, for Jarvis only |
| <kbd>Esc</kbd> <kbd>Esc</kbd> | Stop the task |
| <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>Q</kbd> | Stop Jarvis completely, until you resume him |

Moving the mouse or typing pauses a running task. You can change the global shortcuts in Settings. If the main one is taken, setup picks another.

## Privacy

- Settings › Control says in plain words which data goes to the AI and which never does. The same page stops everything, shows the log of all actions and what Jarvis remembers, and goes back to an earlier copy of the memory and the settings.
- When you give a task, the text of the window and, if needed, a screenshot go to the AI you chose.
- What Jarvis reads with his tools goes there too: files (on by default, can be turned off), and, once you turn them on, your calendar and the services you connect. Tasks in the background and from the schedule read only what their words name; the weekly look sends the goal it is about, and Jarvis’s own improvements only counts and causes of failures.
- Looking things up sends the words of the search to Wikipedia and Mwmbl, or to Brave or your own SearXNG if you choose them, and the pages that are read see your internet address.
- Goals, procedures, the schedule, plans and results are encrypted on this PC. The daily copies hold them too; uninstalling offers to delete everything.
- Your voice is recognized on this PC. While - API keys are in Windows Credential Manager. Everything else is in `%LOCALAPPDATA%\Hyperglide`.
- If you give it the link of a GitHub issue to watch, GitHub is asked for new comments every 3 minutes, without signing in.
- The error log doesn't record your commands or what is on the screen. The log of actions does hold your instructions: it is encrypted, goes to no AI and is cleared after 90 days.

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
| `src/Hyperglide.Assistant` | The parts on the Assistant page: care, schedule, tools, goals and the rest |
| `src/Hyperglide.Backends` | Claude Code, Codex, OpenCode and HTTP providers |
| `src/Hyperglide.Platform` | Reading the screen, mouse, keyboard, shortcuts |
| `src/Hyperglide.Voice` | Microphone, speech models, Astra clips |
| `src/Hyperglide.Commands` | Local commands, Shelf, OBS, T3 Code |
| `src/Hyperglide.Phone`, `src/Hyperglide.Mail` | The page for the phone; the mailbox and the calendar |
| `src/Hyperglide.Bar`, `src/Hyperglide.Settings` | The interface |
| `src/Hyperglide.Avatar` | The sphere, a program of its own |
| `src/Hyperglide.Start` | Starts other programs with ordinary rights |
| `src/Hyperglide.Abstractions`, `src/Hyperglide.Contracts` | What the parts share |

The rules of the port are in [docs/PORTING.md](docs/PORTING.md). Some tests open small windows of their own, so leave the mouse and keyboard alone while they run, or leave them out with `--filter "Category!=Desktop"`. Ideas for later are in [docs/POMYSLY.md](docs/POMYSLY.md) (in Polish).

## Contact

- **Discord:** `cryvie`
- **Email:** [cryvie@outlook.com](mailto:cryvie@outlook.com)
- **Bugs and ideas:** [open an issue](https://github.com/CRYVIE-TV/Hyperglide-for-Windows/issues)

## Credits and license

[MIT](LICENSE). Thanks to the authors of [Hyperglide](https://github.com/Szewowsky/Hyperglide) and [Glide](https://github.com/kendrekaran/glide). Libraries and speech models are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
