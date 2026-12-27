using System.Security.Cryptography;
using System.Windows.Threading;
using Hyperglide.Bar;
using Hyperglide.Core;
using Hyperglide.Phone;
using Hyperglide.Settings;
using Hyperglide.Voice;
namespace Hyperglide.App;

// What keeps the user in charge: the full stop, the log of all actions, what is remembered for good, and copies to go back to.
internal sealed partial class Hyperglide
{
    private readonly ActionLog actions = new(Path.Combine(ProductName.DataFolder, "Actions"), d => ProtectedData.Protect(d, null, DataProtectionScope.CurrentUser), d => ProtectedData.Unprotect(d, null, DataProtectionScope.CurrentUser));
    private LastingMemory facts = null!;
    private MemoryNotes notes = null!;
    private readonly DataCopies copies = NewCopies();

    internal static DataCopies NewCopies() => new(ProductName.DataFolder, (Environment.ProcessPath is { } path ? System.Diagnostics.FileVersionInfo.GetVersionInfo(path).ProductVersion : null) ?? "");

    private void MakeControl()
    {
        facts = new(Path.Combine(ProductName.DataFolder, "Memory", "facts.bin"), d => ProtectedData.Protect(d, null, DataProtectionScope.CurrentUser), d => ProtectedData.Unprotect(d, null, DataProtectionScope.CurrentUser), () => settings.UseFacts);
        notes = new(facts, () => settings.UseFacts && settings.LearnFacts);
        _ = Task.Run(copies.MakeIfDue);
    }

    private ControlOptions Control => new(() => settings.Halted, on => { if (on) Halt(); else Resume(); }, facts, actions, copies,
        () => { settings.Flush(); if (!Platform.Permissions.Restart()) return false; Quit(); return true; });

    /// <summary>Everything ends now, and nothing begins again until the user says so, not even after a restart. Pressed twice it still only stops.</summary>
    private void Halt()
    {
        bool isHere = !IsOnPhone && calls.Phase == CallPhase.Idle;
        if (!settings.Halted) actions.Write(LogKind.Halted, "");
        settings.Halted = true;
        StopTask(false);
        agent.Stop();
        executor.CancelAll();
        promise.Drop();
        halting.Cancel();
        features?.Halted();
        if (clips.Status != AstraClipStatus.Idle) CancelClip();
        CancelVoice();
        speaker.Stop();
        desk.Say("jarvis", L10n.Tr("app.halted"));
        desk.StopTalking();
        if (calls.Phase != CallPhase.Idle) calls.HangUp();
        settings.Flush();
        TellHalted();
        if (isHere) TellAloud("Stopped, sir. Say resume when you need me.");
    }
    private void TellHalted() { panel.Show(); panel.ShowLocalMessage(L10n.Tr("app.halted")); }

    /// <summary>The last task was stopped and nothing has begun since: "wznów" finishes it.</summary>
    private bool interrupted;
    private long refusedAloudAt = -RefusalGap;
    private const int RefusalGap = 10_000;

    /// <summary>After a stop, once everything it ends has gone quiet. A recording must not hear it: then only the bar tells.</summary>
    private void TellAloud(string text) => ui.BeginInvoke(DispatcherPriority.Background, () =>
    {
        if (disposed || agent.Phase.IsBusy || !settings.JarvisMode && !callTalk.IsOn || clips.IsRecording || studio.IsActive || studio.IsRecording) return;
        fanout.Say(text);
    });

    private void Resume()
    {
        if (!settings.Halted) return;
        settings.Halted = false;
        halting = new();
        actions.Write(LogKind.Resumed, "");
        Tell(L10n.Tr(interrupted ? "app.resumed_task" : "app.resumed"), "At your service, sir.");
    }

    /// <summary>True: it was for the app itself, or he is stopped and takes nothing else.</summary>
    private bool TakeControlRequest(string input, InputSource from)
    {
        var request = ControlRequest.Of(input, settings.Halted || interrupted);
        if (request?.Wish == ControlWish.Halt) { Halt(); return true; }
        if (settings.Halted)
        {
            if (request?.Wish == ControlWish.Resume) { Resume(); return true; }
            actions.Write(LogKind.Refused, input);
            panel.ClearVoiceTranscribing();
            TellHalted();
            desk.Say("jarvis", L10n.Tr("app.halted"));
            // Not after every word of a conversation in the room.
            if (callTalk.IsOn || Environment.TickCount64 - refusedAloudAt >= RefusalGap)
            {
                refusedAloudAt = Environment.TickCount64;
                TellAloud("I am stopped, sir. Say: resume.");
            }
            return true;
        }
        // In a call it may be anyone who holds the phone: nothing said there is noted or taken back.
        if (callTalk.IsOn) notes.Forget();
        else if (notes.CanUndo && ControlRequest.IsUndo(input, notes.IsNewest)) { UndoNote(); return true; }
        else notes.Heard(input);
        switch (request?.Wish)
        {
            case ControlWish.Stop when agent.Phase.IsBusy || commands.IsBusy:
                panel.ClearVoiceTranscribing();
                StopTask();
                return true;
            case ControlWish.Resume when interrupted && !agent.Phase.IsBusy && !commands.IsBusy:
                source = from;
                commands.SupersedeInterpretation();
                SupersedeClip();
                ToAgent(L10n.Tr("app.finish_task"), from); // Not the old words: an order to send counts once.
                return true;
            case ControlWish.Remember or ControlWish.Recall when callTalk.IsOn: // Whoever holds the phone.
                Tell(L10n.Tr("app.memory.not_in_calls"), "That I do only at the computer, sir.");
                return true;
            case ControlWish.Remember:
                notes.Owe(request.Text);
                // With earlier entries there may be one to change: that takes the model. A secret never gets to it.
                if (settings.UseFacts && facts.All.Count > 0 && !agent.Phase.IsBusy && !ConversationMemory.HoldsSecret(request.Text) && request.Text.Length <= LastingMemory.Longest && Refusal is null) return false;
                KeepOwed();
                return true;
            case ControlWish.Recall:
                Tell(facts.All.Count == 0 ? L10n.Tr("app.memory.empty") : L10n.Tr("app.memory.list") + "\n" + string.Join("\n", facts.All.TakeLast(12).Select(f => "• " + f.Text)) + (facts.All.Count > 12 ? "\n" + L10n.Format("app.memory.more", facts.All.Count - 12) : ""),
                    facts.All.Count == 0 ? "Nothing yet, sir." : "It is on the screen, sir.");
                return true;
            case ControlWish.Forget when !callTalk.IsOn && facts.Find(request.Text) is { Count: > 0 } found:
                if (found.Count > 1) { Tell(L10n.Tr("app.memory.which") + "\n" + string.Join("\n", found.Take(8).Select(f => "• " + f.Text)), "Which one do you mean, sir?"); return true; }
                bool gone = facts.Remove(found[0].Id) == LastingMemory.Outcome.Kept;
                if (gone) actions.Write(LogKind.Memory, "– " + found[0].Text);
                Tell(L10n.Format(gone ? "app.memory.forgotten" : "app.memory.unavailable", found[0].Text), gone ? "Forgotten, sir." : "I could not do that, sir.", !gone);
                return true;
        }
        return false; // "Zapomnij o tym" and the like are the assistant's.
    }

    private void KeepOwed() { if (notes.KeepOwed() is { } note) TellNote(note); }

    /// <summary>Unasked, only what was really noted is told.</summary>
    private void TellNote(MemoryNotes.Note note)
    {
        if (note.Result is NoteResult.Kept or NoteResult.Updated)
        {
            bool isNew = note.Result == NoteResult.Kept;
            actions.Write(LogKind.Memory, isNew ? "+ " + note.Text : $"✎ {note.Before} → {note.Text}");
            var text = L10n.Format(isNew ? "app.memory.kept" : "app.memory.updated", note.Text);
            panel.ClearVoiceTranscribing();
            panel.ShowMemoryNote(text, UndoNote);
            desk.Say("jarvis", text);
            if (settings.JarvisMode) fanout.Say(isNew ? "Noted, sir." : "Updated, sir.");
        }
        else if (note.WasAsked) Tell(L10n.Format("app.memory." + note.Result.ToString().ToLowerInvariant(), note.Text, LastingMemory.Longest), note.Result switch
        {
            NoteResult.Known => "I know that already, sir.", NoteResult.Secret => "I don't keep secrets of that kind, sir.", NoteResult.Unclear => "What shall I remember, sir?", _ => "I could not note that, sir.",
        }, note.Result != NoteResult.Known);
    }

    private void UndoNote()
    {
        panel.ClearMemoryNote();
        if (notes.Undo() is not { } undone) { Tell(L10n.Tr("app.memory.unavailable"), "I could not do that, sir.", true); return; }
        actions.Write(LogKind.Memory, undone.Back is null ? "– " + undone.Gone : $"↶ {undone.Gone} → {undone.Back}");
        Tell(undone.Back is null ? L10n.Format("app.memory.forgotten", undone.Gone) : L10n.Format("app.memory.back", undone.Back), undone.Back is null ? "Forgotten, sir." : "As it was, sir.");
    }

    private void Tell(string text, string aloud, bool failed = false)
    {
        panel.ClearVoiceTranscribing();
        if (!agent.Phase.IsBusy && !panel.HasPendingConfirmation) panel.Show();
        panel.ShowLocalMessage(text, failed);
        desk.Say("jarvis", text);
        if (settings.JarvisMode || callTalk.IsOn) fanout.Say(aloud);
    }
}
