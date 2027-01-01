# Changelog

## 0.24.6

- Fixed: Parakeet and Jarvis' voice could no longer be downloaded (“The download server didn't answer as expected”). Their archives on GitHub had been replaced by other ones under the same address, so they no longer fitted the size and checksum in the program. The same files as before now come from a fixed revision on Hugging Face, as Whisper does. The download of Parakeet is bigger for it, about 670 MB instead of 490, because the files aren't packed.
- If a file on the server is ever replaced again, he says so at once instead of fetching all of it and blaming the server.
- Buttons for passwords, accounts, permissions and protection, and those that install a program, are recognised by many more names in English and Polish, and ask first.
- Fixed: a message typed into Discord or another web app could be read for the question before all of it had arrived, and the step then stopped as changed. The field is now read until the text stands still.
- A click under one of Hyperglide's own windows waits a little longer, so that it reaches the window below.

## 0.24.5

- Fixed: when the Claude Code sign-in had run out, Hyperglide still took it for a good one, and only the first request failed. Now it says at once that you have to sign in again.

## 0.24.4

- Fixed: a button such as “Reply Yes” could send without a question, because its name looks like one that only opens the place to write. Without your order he asks again before any button named like a reply or a message.
- Fixed: “how do I let Ania know?” and “don't let Ania know” said in Polish counted as an order to write to her.
- Fixed: after reading the calendar, where invitations are written by others, or the result of a background job, he asks before he changes anything.
- Fixed: a text read from the picture of a window is no longer clicked when the picture can't be compared with the screen.
- Fixed: in a terminal with very much text the check before a step looked at the oldest lines instead of the one the keys go to.
- Fixed: a big document could hold up the reading of a window for many seconds, and slow readings of pictures could pile up.
- Fixed: of two programs of one suite with similar names, the wrong one could be reported as opened.

## 0.24.3

- Fixed: he could go deaf when a mixer such as Sonar changed the microphone behind its own one. Windows reports no change then, and what was open could stay silent. When nothing at all comes in, the same microphone is now listened to a second time for a moment, and opened again if sound comes there. A muted microphone stays muted: no other one is taken instead, and the log says that it is muted in Windows.
- Fixed: a change of the default microphone just while it was being opened went unnoticed.

## 0.24.2

- Fixed: “Stopped before acting: target details changed” came up although nothing about the step had changed. Before a click he compared every text of the window, so a new message, a counter or a clock stopped it, and in a terminal every printed line did. He now compares what your yes is about: the app, the window, the button and the text around it, recipient, content, amount, files, a dialog's whole text and every warning; in a terminal the line the command goes to. If any of these changes he stops as before.
- When he does stop, the log says which part differed, by name only, never what it says.

## 0.24.1

- Fixed: “call me” was only understood in a few exact forms. “Czy zadzwoń do mnie za minutę”, “Ty możesz do mnie zadzwonić teraz” or a correction in the middle (“at 18:30. No, at 20:23”) went to the AI, which didn't know that Jarvis can call: it said so, or made a reminder. These are now understood, the last time said counts, and for anything else the AI has a tool to call you now, at a time or when the task is done.
- Fixed: “Call me” in the schedule was handed to the AI as a task and failed. It now rings by itself, also every day.
- When calling isn't set up, he says what is missing and where to enter it.

## 0.24.0

- New: Jarvis reads crowded windows better. A window is divided into its areas and the list is shared out fairly among them, so in Discord nearly every button is listed where a third used to be missing. What didn't fit is said by place, and he can look for a control by its words.
- New: he learns faster and more surely: from several steps in a row, with the state of the window each one belongs to, and keeps what he knows over an update of the app when that part of the window stayed the same. He knows ways through several steps, which end before anything risky. What holds in three apps becomes a guess for new ones.
- New: windows that draw themselves are read from their picture with the text recognition of Windows, on this PC. A text is clicked only while the window still looks as it did.
- He asks less. Writing to the person you named, opening the place to write, ordinary clicks and shortcuts, goals, reminders and new calendar entries go without a question. Payments, deleting, publishing, accounts, security, installing and messages you didn't order still ask. An order comes only from your own words, never from a screen, a page, an email or a file.
- An email from his own mailbox without attachments goes without a question when it goes only to you or to an address you said in the order. Every other email is shown in full first.
- A click at a place nobody can tell anything about now asks; before, it was simply done.
- Fixed: a second click on the same button could be swallowed, in File Explorer every other one, when its menu had been closed with Esc. The pointer now leaves the button in between.
- Fixed: a click on a button that was still sliding into place ended the whole task, for instance in Discord's settings while they opened. Without a question before it, the button is now followed until it stands still.
- Fixed: “File Explorer” could open a folder's shortcut from the Start menu, entries of some menu bars (Paint) were refused as “a different kind of element”, and apps that show their window from a second program (SteelSeries GG) were reported as not in front.

## 0.23.0

- Fixed: an order to write to one person could also count for somebody with a similar name: “tell Paula” for Paul, “zapytaj Paula” for Paula, “napisz do Marka” for a contact called Mark. In English the name now has to be the same, and in Polish he asks when its form may belong to two names.
- Fixed: File Explorer hides the endings of files, so a program shown as “invoice” was started by a double-click or Return without a question. The file itself is now looked at, on the desktop and in every folder, and he asks when it can't be told. Shortcuts on the desktop start as before; shortcuts in other folders ask.
- Fixed: “Stop Jarvis completely” left a question on the bar when it didn't come from a task, and after a quick “resume” a yes to it still counted. Every question is now withdrawn, and none is asked while he is stopped.
- Fixed: buttons that name a payment only after another word (“Agree and pay”, “Book now”, “Zamówienie z obowiązkiem zapłaty”) were clicked without the question that “Pay now” gets.
- Fixed: a reminder that came while nobody was at the PC was shown for a few seconds and lost. It now comes again when you are back, or goes to the phone once you are away.
- Fixed: “co drugi dzień o 8”, “monthly at 9” or “next week at 9” made one reminder for the next day. The assistant now works such days out and asks.
- Fixed: a disk that Windows had warned about, or that ran hot, was not mentioned again when it began to fail or got much hotter.
- Fixed: on the page for the phone, a talk ended at one end only when the line had dropped, and the phone's microphone stayed on when the page was left while it was being opened.
- Fixed: muting in the middle of the microphone test or of the voice sample left the microphone open until its end.
- Fixed: a quiet “Jarvis” in a noisy room wasn't heard.
- Fixed: going back to the oldest of ten copies deleted the settings and the memory instead of bringing them back. An empty copy no longer changes anything either.
- Fixed: after the password of Jarvis' Linphone account was removed, he stayed signed in and still took calls until the next start.
- Fixed: when Tailscale was off while access from the phone was switched off, its address went on leading to this PC's port. It is now taken back once Tailscale runs again, also after a restart.
- Fixed: when the network failed at the end of connecting his mailbox, Settings went on saying “connecting”. An email in a character set Windows refuses (utf-7) can be read.
- Fixed: Jarvis often missed his name. Only the opening of what was said used to be read, once, and cut at a fixed moment, so in the middle of a talk (on Discord, say) he was deaf until half a second of silence. Now every phrase is listened to, up to three times. "Hey Jarvis" works, the name also counts when the model writes it in Cyrillic, and a microphone turned down low is heard. Talk about Jarvis still doesn't call him. The log tells when the name was heard, and when it was turned away as another voice.
- New: mute the microphone for Jarvis alone, with Ctrl+Alt+J, the button in the bar, the tray menu or Settings › Voice. Hyperglide then closes the microphone, also after a restart, while Discord and other programs keep theirs. The bar shows it in red, the tray icon is crossed out, and the sphere stays in sight with “Microphone muted”. Calls on the phone aren’t affected.
- Settings › About says that this is an unofficial port.
- Requests to OpenRouter name this project and its address, no longer the original one.
- Everything read aloud is now read by Jarvis, in English. The voices of Windows are gone, also from calls: they read Polish texts, and all replies when Jarvis was off. While replies are read aloud, the AI writes them in English; a text that comes in Polish all the same stays on the screen, and he says so. He still understands Polish.
- Turning on “Read replies aloud” downloads his voice. When it is missing, a notification says why nothing is heard.
- In a call, a question that isn’t in English can’t be approved with the call code, since he can’t read it out: it is answered on his page, or with a no.
- Descriptions of Astra clips come in English while replies are read aloud, otherwise in Polish as before.
- Fixed: a question before a step could get lost when another window came to the front meanwhile. A pasted command, or a copy nobody can read, now asks like a typed one. Shift+Enter, Shift+Space and Ctrl+Space no longer press a risky button without asking.
- Fixed: a spoken yes that begins just as the question comes up no longer approves; he asks once more. In a conversation a yes now has to pass the same strict check of your voice as an answer, when “only my voice” is on.
- Fixed: on the phone’s page a waiting question disappeared after the connection dropped, and couldn’t be answered any more.
- New: Jarvis learns interfaces. While he carries out tasks he notes what buttons, tabs, menus and shortcuts of apps and sites open, and uses it in later tasks instead of trying things out. Something counts once it was seen twice, goes when it stops working, and is checked again after an update of the app. The notes are only information for the AI model: they carry nothing out and replace no question before a risky step.
- Learned names are kept only when they consist of common interface words. Passwords, field contents, texts, window titles, addresses and requests are never kept, and nothing is learned in private windows, password managers and banks, as far as they are recognized. The file is encrypted; Settings › Behavior shows what is known, forgets it by app or altogether, and turns learning off.
- New: Jarvis has a mailbox of his own, jarvis.cryvie@gmail.com. He sends from it by default, never from your account unless you say so. Settings › Phone connects it by Google's own sign-in in the browser: Hyperglide never sees the password, refuses any other account, and keeps the access in Windows Credential Manager. It covers sending and reading, not deleting. “Disconnect” ends it, also at Google.
- Before every email you see the sender, all recipients, the subject, the whole text and the attachments, and exactly that goes out. A long question waits up to 30 minutes and isn't read aloud.
- Received emails are only information for the AI model. It gets them when you ask about messages, otherwise you are asked first. Links and attachments aren't opened.
- New page Settings › Control. “Stop Jarvis completely” (Ctrl+Alt+Q, the tray, or “stop everything” by voice, in the bar and on the phone) ends tasks, questions, speech and calls; nothing starts again, not even after a restart, until you say “resume”. Said while he waits for a yes or no, it counts too. Jarvis says aloud that he was stopped, and answers so when told something meanwhile; the log keeps what he refused.
- “Stop, stop”, “zatrzymaj zadanie” or “przestań pisać” end the task at once, without asking the AI. After that “wznów”, “kontynuuj” or “resume” finishes it; then “wznów” is also understood when it was misheard (“to znów zadania”). “Żarwis” calls him too.
- New: a log of all actions, for 90 days: instructions, steps, questions and answers, commands, calls and notifications. It is encrypted and goes to no AI. What Jarvis types into fields isn't in it, but a question for approval is, with the beginning of the message.
- The memory works in an ordinary conversation: “my favourite food is pizza” is enough, and “remember this” takes what was said just before. Jarvis confirms (“Noted, sir.”), changes an old entry instead of adding a second one, and “undo” or the button in the bar takes it back. The AI only proposes: the app keeps an entry only when it rests on the user's own words. Health and other sensitive things are kept only when asked for, passwords and codes never, and nothing in calls. It can be turned off in Settings › Control.
- New: a lasting memory. “Remember that I prefer short answers”, “what do you remember about me”, “forget that…”; entries can be edited and deleted on the page. Only your own words get in; passwords, codes and long numbers are refused. An entry is never an order or an approval.
- New: copies of the memory and the settings, made daily and after an update, with one click to go back. `packaging/install-administrator-windows.ps1 -Previous` puts back the build that was installed before.
- The page also says which data goes to the AI, which only while you use it, and which never.
- New: notifications of apps, Discord first. Settings › Behavior turns it on and lets you choose the apps; for each: only private messages or channels too, aloud, and on the phone while you are away. The bar gives the number, the sender or the text, as you choose. Several messages are told as one, and he waits during films, recordings, calls, tasks and questions, or while the app is in front.
- “What did I miss”, “read the notifications” and “mute Discord for an hour” are answered on this PC. The words of messages stay in memory for 12 hours at most and go to no AI model, no log and not to the phone; the sender is given aloud and on the phone only if you turn that on.
- Fixed: a notification to the phone got lost while Tailscale or the network was down; it is tried again for an hour. The end of a second long task within ten minutes wasn't told.
- Fewer questions: when you tell him to write to a certain person (“tell Sam on Teams that I'm late”), that is the approval for one message to that person. The app checks it by itself against your own words and the conversation that is open. He asks when it is somebody else, a group, or when the screen shows two people of that name, when you want to see it first, and in calls. What a screen, page or email says never counts. Deleting, paying, publishing, accounts, security and the system ask as before, and so does every email from his mailbox. “Confirm every change” still asks for everything.
- New page Settings › Assistant, where each of the parts below has its own card and switches. Whatever deletes, pays, sends or changes an account, security or the system still asks first, whichever part wants it; nothing read on the screen, in mails, files or pages counts as an order or as your yes.
- Care for the PC: disk space, programs that use a lot, updates, autostart and large files. He only reads by himself; ending a program, updating it, switching off its autostart and moving files to the Recycle Bin each ask.
- Schedule and initiative: “remind me tomorrow at 9”, repeated work, a morning report, alerts about important things, quiet hours, and a daily limit for the AI.
- Long tasks keep a plan and their progress, and after a restart he offers to go on; so he does with any other task the restart broke off. Every task ends as done, not done or not sure; he can't say “done” over a step that failed. One risky step is one question, no longer two. One yes is also enough for closing documents without saving, when the question names them and the dialog asks about exactly those.
- Tools: finding and reading your files (on), and, each off until you switch it on, moving and tidying files with undo, Google Calendar, a note to the phone, and your own connections. Files that hold passwords are never read.
- “Look up on the internet…” runs in the background and names its sources; only pages he really read count.
- Procedures for repeated tasks: you see the whole text before it is kept, and can edit it, go back to an older version or remove it.
- Up to three tasks at once in the background, without mouse or keyboard. They only read and prepare; a change they want is a proposal.
- Goals and projects with a look once a week and one proposed next step, which only your yes starts.
- A set of test tasks, started only by you, measures whether he is getting better.
- He proposes improvements of himself, at most once in two weeks and only with evidence. Each needs your yes, is measured and can be taken back; rules about consent, privacy and spending are out of his reach.

## 0.22.0

- Planned calls: “call me at 22:15”, “tomorrow at half past eight”, “on Friday at 8 pm”. Any number of them, up to a week ahead, kept over a restart. He confirms the day and the time. Without a day the next such time is meant, on a 24-hour clock.
- “List the planned calls” gives them, and “cancel the call at 22:15”, “cancel call number 2” or “cancel all calls” takes them back. When it isn’t clear which one is meant, he asks.
- A call up to an hour late, because the PC was off or asleep, is still made, with an apology. One that is later isn’t, and he says so on the screen and by a notification; before, it was dropped without a word. A planned call waits while he is on the phone.
- A time he doesn’t understand is said to be so, instead of leaving you waiting for a call.

## 0.21.0

- “Call me when you’re done” now brings the result: Jarvis rings through Linphone when the task ends and says in a sentence or two how it went. “Call me” rings at once and tells how things stand. The task may be named (“call me when you’re done copying the photos”) or given in the same breath (“find a flight to London and call me with the result”). Passwords, codes and long numbers are left out, and with “code first” nothing of the result is said before the code.
- New in Settings › Phone, on for everyone: “Call only when I ask”. Decisions, failed tasks, full disks, heat and replies on GitHub now come as a notification. Turn it off to let him ring on his own again.
- A call goes only to the saved account. Unanswered, it is tried once more after 3 minutes and never again; a newer request takes the place of an older one. “Don’t call me” takes a request back.
- Fixed: a request to be called could outlive a task that was never started and ring after another one. When a task ended because nobody answered its question, the call that was asked for didn’t come.

## 0.20.1

A review of the whole program. Fixed:

- Calls: anyone could pass for you when ringing Jarvis by choosing a display name that looks like your address. Only the address itself counts now.
- Calls: when “code first” was on and the code couldn’t be read, the call was open to whoever answered. It now says so and ends.
- Calls: after one refused renewal Jarvis couldn’t be rung any more until a restart. A call stopped at once could go on ringing. After a call given up while his voice woke, the next was busy for up to 15 seconds. A phone that changed networks didn’t get the end of the call. Phones that send sound in pieces other than 20 ms were not understood.
- Approvals: a dangerous command could slip through when a Tab cut it in two or when it was typed in several steps. More ways of fetching and starting programs ask first, so do double-clicks and Return on programs in File Explorer, “Run anyway” of SmartScreen, and buttons that a page draws as plain text. Questions about a long path or address show its end.
- Phone page: it stops being served when Hyperglide ends or its port is taken, and a page left open hears nothing more once its visit is over.
- Tasks: cutting in while another AI takes over no longer ends the task, and after “keep going” it still knows the whole of it. Windows paths and inner quotes are typed as written.
- Voice: the microphone test in Settings is no instruction. The name is listened for again once the microphone is allowed or the model can be loaded. A late error no longer ends newer listening.
- Files: settings have a second copy, a damaged or locked file no longer costs them, and the conversation memory isn’t written over while another program holds it.
- The clipboard is given back also when another app holds it for a moment, a command refused while another runs comes back in your own words, and mouse and keys are still noticed after 49.7 days without a restart.
- Opening an app that is already behind the desktop or a folder no longer counts as done too early, and the sphere comes back when it is switched on again after failing.

## 0.20.0

- Fixed: Jarvis couldn’t be rung from the phone. His account only called out and never signed in to Linphone to be reached. New in Settings › Phone: “Answer when I ring”. He takes calls from your account only, and only encrypted ones; when the phone offers no encryption both know, he is busy for a moment and rings you back. Nothing has to be opened in the firewall. Off until you turn it on.
- Settings › Phone has a button for an ordinary call besides the test call, and more ways of asking are understood: “can you call me”, “możesz do mnie zadzwonić”, “zadzwoń na mój telefon”.
- The log tells how calls ended, without names or words.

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
