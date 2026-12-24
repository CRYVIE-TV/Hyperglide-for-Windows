# Changelog

## 0.19.0

- New in Settings › Phone: the link of a public GitHub issue you opened. When anyone else comments on it, Jarvis rings your phone, also while you are at the PC. In quiet hours it is only a notification. GitHub is asked every 3 minutes without signing in; the comment’s text is neither read aloud nor given to the AI.

## 0.18.2

- Fixed: buttons and links such as “Send message to Ala” on a profile, “Reply” or “Add a comment” always stopped the task (“could not verify the target”). They were judged as sending, but nothing is written yet. Hyperglide now asks to click that very button and says that it found no text. With a text on the page, or one it can’t read, the check is as strict as before.
- When a target can’t be read, it is read again for about a second before the task stops. A target that went away is looked for again, twice at most, as long as nothing was asked or done.

## 0.18.1

- Fixed: in Discord, Return in the Ctrl+K list always stopped the task ("could not verify the target"), because it was taken for sending a message. It now asks to open the highlighted conversation by its name, and still stops when that changes or isn’t certain.
- The log says why something was stopped, without names, titles or texts.
- Tests with two monitors, one of them upright, for Discord and for the sphere.

## 0.18.0

- The sphere has a real eye: an iris with a pupil, glowing rings and depth, on an eyeball that turns as a whole.
- It looks exactly at the mouse: the pupil is right under a near one and turned in the exact direction of a far one, on every screen, about a tenth of a second behind a jump instead of a third.

## 0.17.0

- The sphere’s eye follows the mouse across all screens. Before, it only looked at what Jarvis clicked himself, and its bright middle never moved.
- The sphere answers the mouse: where a click is taken it opens a little, a click makes it flash and sends a wave of light out, and dragged it leans into the way.

## 0.16.0

- Two modes to choose from in Settings › Behavior › How Hyperglide looks. Bar: along the top of the screen, as before. Avatar: Jarvis as a sphere with the same panel beside him for text, answers, approvals and the choice of a model, and nothing along the top.
- In avatar mode a click on the middle of the sphere opens or hides the panel, and the sphere and the panel are dragged together.
- If the sphere can’t start, hangs or ends, the bar takes its place at once, and what was on show stays.

## 0.15.0

- Jarvis on the desktop: a sphere of light that listens, works, asks and pulses with his voice. Off until you turn it on in Settings › Behavior. It lets clicks through, stays out of recordings and leaves for games and films in full screen.
- Fixed Settings › Voice crashing after an update of Windows Terminal took a font away.
- Picking another microphone in Windows or SteelSeries Sonar is now pointed out when Hyperglide is set to a certain one, with a button to follow Windows. Switching or losing a microphone no longer ends what you were saying.
- Echo suppression also hears Sonar's separate outputs.
- A window that keeps failing is closed instead of filling the log.
- Google Gemini: Helium is the new default model, Neon and Carbon can be chosen, and messages tell a short limit from the day’s, a model that isn’t free and an empty balance apart.

## 0.14.0 - 2026-12-23

First public release with a ready-made installer.

- Two-way phone calls with Jarvis over Linphone; risky steps need a call code.
- Automatic switch to another configured AI, such as Codex, when the Claude plan limit runs out.
- Fixed sending messages in Discord.
- Optional encrypted conversation memory, kept on your PC.

The phone call and AI switching features have so far been tested mainly in simulation.

## 0.8.2

- Talk over Jarvis to interrupt him.
- Longer explanations.
