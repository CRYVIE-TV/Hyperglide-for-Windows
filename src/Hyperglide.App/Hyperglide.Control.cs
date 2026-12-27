using System.Security.Cryptography;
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
    private readonly DataCopies copies = NewCopies();

    internal static DataCopies NewCopies() => new(ProductName.DataFolder, (Environment.ProcessPath is { } path ? System.Diagnostics.FileVersionInfo.GetVersionInfo(path).ProductVersion : null) ?? "");

    private void MakeControl()
    {
        facts = new(Path.Combine(ProductName.DataFolder, "Memory", "facts.bin"), d => ProtectedData.Protect(d, null, DataProtectionScope.CurrentUser), d => ProtectedData.Unprotect(d, null, DataProtectionScope.CurrentUser), () => settings.UseFacts);
        _ = Task.Run(copies.MakeIfDue);
    }

    private ControlOptions Control => new(() => settings.Halted, on => { if (on) Halt(); else Resume(); }, facts, actions, copies,
        () => { settings.Flush(); if (!Platform.Permissions.Restart()) return false; Quit(); return true; });

    /// <summary>Everything ends now, and nothing begins again until the user says so, not even after a restart. Pressed twice it still only stops.</summary>
    private void Halt()
    {
        if (!settings.Halted) actions.Write(LogKind.Halted, "");
        settings.Halted = true;
        StopTask();
        agent.Stop();
        executor.CancelAll();
        promise.Drop();
        if (clips.Status != AstraClipStatus.Idle) CancelClip();
        CancelVoice();
        speaker.Stop();
        desk.Say("jarvis", L10n.Tr("app.halted"));
        desk.StopTalking();
        if (calls.Phase != CallPhase.Idle) calls.HangUp();
        settings.Flush();
        TellHalted();
    }
    private void TellHalted() { panel.Show(); panel.ShowLocalMessage(L10n.Tr("app.halted")); }

    private void Resume()
    {
        if (!settings.Halted) return;
        settings.Halted = false;
        actions.Write(LogKind.Resumed, "");
        Tell(L10n.Tr("app.resumed"), "At your service, sir.");
    }

    /// <summary>True: it was for the app itself, or he is stopped and takes nothing else.</summary>
    private bool TakeControlRequest(string input)
    {
        var request = ControlRequest.Of(input);
        if (request?.Wish == ControlWish.Halt) { Halt(); return true; }
        if (settings.Halted)
        {
            if (request?.Wish == ControlWish.Resume) { Resume(); return true; }
            panel.ClearVoiceTranscribing();
            TellHalted();
            desk.Say("jarvis", L10n.Tr("app.halted"));
            if (callTalk.IsOn) fanout.Say("I am stopped, sir. Say: resume.");
            return true;
        }
        switch (request?.Wish)
        {
            case ControlWish.Remember or ControlWish.Recall when callTalk.IsOn: // Whoever holds the phone.
                Tell(L10n.Tr("app.memory.not_in_calls"), "That I do only at the computer, sir.");
                return true;
            case ControlWish.Remember:
                var outcome = facts.Add(request.Text);
                if (outcome == LastingMemory.Outcome.Kept) actions.Write(LogKind.Memory, "+ " + request.Text);
                Tell(L10n.Format("app.memory." + outcome.ToString().ToLowerInvariant(), request.Text, LastingMemory.Longest), outcome switch
                {
                    LastingMemory.Outcome.Kept => "I shall remember that, sir.", LastingMemory.Outcome.Known => "I know that already, sir.", LastingMemory.Outcome.Secret => "I don't keep secrets of that kind, sir.", _ => "I could not note that, sir.",
                }, outcome is not (LastingMemory.Outcome.Kept or LastingMemory.Outcome.Known));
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

    private void Tell(string text, string aloud, bool failed = false)
    {
        panel.ClearVoiceTranscribing();
        if (!agent.Phase.IsBusy && !panel.HasPendingConfirmation) panel.Show();
        panel.ShowLocalMessage(text, failed);
        desk.Say("jarvis", text);
        if (settings.JarvisMode || callTalk.IsOn) fanout.Say(aloud);
    }
}
