using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
namespace Hyperglide.Start;

/// <summary>Starts programs with the user's ordinary rights for a Hyperglide that may operate administrator windows: Windows would hand
/// that right on to everything it starts. The new process gets Explorer as its parent and with it Explorer's rights; they are checked
/// before it runs a single instruction, and when they aren't ordinary it never does.
/// --run folder exe args…    with this process's input, output and environment; ends with it, and ends it when this one is ended
/// --shell folder file line args… as if opened in Explorer; ends once it was handed over, with the Windows error code
/// --claude-notice    a hook of Claude Code: leaves word for Hyperglide what kind of notification came in, and nothing else of it</summary>
internal static unsafe partial class Program
{
    private const int NoOrdinaryRights = 1260; // ERROR_ACCESS_DISABLED_BY_POLICY
    private const uint Medium = 0x2000;

    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--run", var folder, var exe, .. var rest]) return Run(exe, [exe, .. rest], folder, true);
            if (args is ["--shell", _, _, _, ..]) return Run(Environment.ProcessPath!, [Environment.ProcessPath!, "--open", .. args[1..]], AppContext.BaseDirectory, false);
            if (args is ["--open", var at, var file, var raw, .. var more])
            {
                var info = new ProcessStartInfo(file) { UseShellExecute = true, WorkingDirectory = at };
                if (raw.Length > 0) info.Arguments = raw; else foreach (var a in more) info.ArgumentList.Add(a);
                using var _ = Process.Start(info);
                return 0;
            }
            if (args is ["--claude-notice"]) return ClaudeNotice();
            return 87;
        }
        catch (Win32Exception e) { return e.NativeErrorCode is 0 ? 31 : e.NativeErrorCode; }
    }

    private static int ClaudeNotice()
    {
        try
        {
            var text = new char[64 * 1024];
            int length = Console.In.ReadBlock(text, 0, text.Length);
            using var json = System.Text.Json.JsonDocument.Parse(text.AsMemory(0, length));
            var kind = json.RootElement.GetProperty("notification_type").GetString() switch { "permission_prompt" or "elicitation_dialog" or "elicitation_url_dialog" => "asks", "idle_prompt" => "idle", _ => null };
            if (kind is null) return 0;
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hyperglide", "Alerts");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "claude-" + kind), "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException) { }
        return 0; // A hook that fails would only bother Claude Code.
    }

    private static int Run(string exe, string[] line, string folder, bool pipes)
    {
        nint explorer = Explorer(), job = 0, list = 0;
        var given = new nint[3];
        ProcessInfo made = default;
        try
        {
            job = Check(CreateJobObjectW(0, 0));
            if (pipes) // Its helpers must not outlive it. What the shell opens lives on.
            {
                var limits = new ExtendedLimits { Flags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                Check(SetInformationJobObject(job, 9, &limits, sizeof(ExtendedLimits)));
            }
            // A child takes its handles from its parent, so Explorer holds ours for a moment.
            if (pipes)
                for (int i = 0; i < 3; i++)
                    Check(DuplicateHandle(-1, GetStdHandle(-10 - i), explorer, out given[i], 0, 1, 2));
            nint size = 0;
            InitializeProcThreadAttributeList(0, 2, 0, ref size);
            list = Marshal.AllocHGlobal(size);
            Check(InitializeProcThreadAttributeList(list, 2, 0, ref size));
            Check(UpdateProcThreadAttribute(list, 0, 0x20000, &explorer, sizeof(nint), 0, 0)); // PARENT_PROCESS
            fixed (nint* handles = given)
            fixed (char* command = CommandLine(line) + '\0')
            fixed (char* environment = EnvironmentBlock())
            {
                if (pipes) Check(UpdateProcThreadAttribute(list, 0, 0x20002, handles, 3 * sizeof(nint), 0, 0)); // HANDLE_LIST
                var start = new StartupInfoEx { Size = sizeof(StartupInfoEx), Attributes = list };
                if (pipes) (start.Flags, start.Input, start.Output, start.Error) = (0x100, given[0], given[1], given[2]);
                const uint suspended = 0x4, unicode = 0x400, extended = 0x80000, noWindow = 0x8000000;
                Check(CreateProcessW(exe, command, 0, 0, pipes ? 1 : 0, suspended | unicode | extended | noWindow, environment, folder.Length == 0 ? null : folder, &start, &made));
            }
            for (int i = 0; i < 3; i++) Release(explorer, ref given[i]);
            if (!IsOrdinary(made.Process) || pipes && AssignProcessToJobObject(job, made.Process) == 0)
            {
                TerminateProcess(made.Process, NoOrdinaryRights);
                return NoOrdinaryRights;
            }
            // Our own ends would keep the pipes open after the program has closed them.
            if (pipes) for (int i = 0; i < 3; i++) CloseHandle(GetStdHandle(-10 - i));
            else AllowSetForegroundWindow(made.ProcessId);
            ResumeThread(made.Thread);
            WaitForSingleObject(made.Process, uint.MaxValue);
            GetExitCodeProcess(made.Process, out uint code);
            return (int)code;
        }
        finally
        {
            for (int i = 0; i < 3; i++) Release(explorer, ref given[i]);
            if (list != 0) Marshal.FreeHGlobal(list);
            foreach (var h in new[] { made.Thread, made.Process, job, explorer }) if (h != 0) CloseHandle(h);
        }
    }

    private static void Release(nint owner, ref nint handle)
    {
        if (handle == 0) return;
        DuplicateHandle(owner, handle, 0, out _, 0, 0, 1); // DUPLICATE_CLOSE_SOURCE
        handle = 0;
    }

    /// <summary>The user's own shell. Any other window could claim to be it, so its program counts.</summary>
    private static nint Explorer()
    {
        GetWindowThreadProcessId(GetShellWindow(), out uint pid);
        nint process = pid == 0 ? 0 : OpenProcess(0x1000 | 0x80 | 0x40, 0, pid); // QUERY_LIMITED_INFORMATION, CREATE_PROCESS, DUP_HANDLE
        if (process == 0) throw new Win32Exception(NoOrdinaryRights);
        var path = new char[1024];
        uint length = (uint)path.Length;
        fixed (char* p = path)
            if (QueryFullProcessImageNameW(process, 0, p, ref length) != 0 && IsOrdinary(process)
                && new string(p, 0, (int)length).Equals(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), StringComparison.OrdinalIgnoreCase)) return process;
        CloseHandle(process);
        throw new Win32Exception(NoOrdinaryRights);
    }

    private static bool IsOrdinary(nint process)
    {
        if (OpenProcessToken(process, 8, out nint token) == 0) return false;
        try
        {
            uint ui = 1;
            byte* label = stackalloc byte[128];
            if (GetTokenInformation(token, 26, &ui, 4, out _) == 0 || ui != 0 || GetTokenInformation(token, 25, label, 128, out _) == 0) return false;
            nint sid = *(nint*)label;
            return *GetSidSubAuthority(sid, (uint)(*GetSidSubAuthorityCount(sid) - 1)) <= Medium;
        }
        finally { CloseHandle(token); }
    }

    private static string EnvironmentBlock()
    {
        var all = new StringBuilder();
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables()) all.Append(e.Key).Append('=').Append(e.Value).Append('\0');
        return all.Append('\0').ToString();
    }

    /// <summary>Quoted so that the program reads back the same arguments (the rules of CommandLineToArgvW).</summary>
    private static string CommandLine(string[] args)
    {
        var line = new StringBuilder();
        foreach (var a in args)
        {
            if (line.Length > 0) line.Append(' ');
            if (a.Length > 0 && a.AsSpan().IndexOfAny(" \t\n\v\"") < 0) { line.Append(a); continue; }
            line.Append('"');
            int slashes = 0;
            foreach (char c in a)
            {
                if (c == '\\') { slashes++; continue; }
                line.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
                slashes = 0;
            }
            line.Append('\\', slashes * 2).Append('"');
        }
        return line.ToString();
    }

    private static void Check(int ok) { if (ok == 0) throw new Win32Exception(); }
    private static nint Check(nint handle) => handle != 0 ? handle : throw new Win32Exception();

    [StructLayout(LayoutKind.Sequential)] private struct ProcessInfo { public nint Process, Thread; public uint ProcessId, ThreadId; }
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public int Size; public nint Reserved, Desktop, Title; public int X, Y, Width, Height, Columns, Rows, Fill, Flags; public short Show, Reserved2; public nint Reserved3, Input, Output, Error;
        public nint Attributes;
    }
    [StructLayout(LayoutKind.Explicit, Size = 144)] private struct ExtendedLimits { [FieldOffset(16)] public uint Flags; }

    [LibraryImport("kernel32", SetLastError = true)] private static partial nint CreateJobObjectW(nint attributes, nint name);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int SetInformationJobObject(nint job, int kind, void* info, int size);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int AssignProcessToJobObject(nint job, nint process);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int DuplicateHandle(nint from, nint handle, nint to, out nint copy, uint access, int inherit, uint options);
    [LibraryImport("kernel32", SetLastError = true)] private static partial nint GetStdHandle(int which);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int InitializeProcThreadAttributeList(nint list, int count, int flags, ref nint size);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int UpdateProcThreadAttribute(nint list, uint flags, nint attribute, void* value, nint size, nint previous, nint returned);
    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int CreateProcessW(string exe, char* command, nint process, nint thread, int inherit, uint flags, char* environment, string? folder, StartupInfoEx* start, ProcessInfo* made);
    [LibraryImport("kernel32", SetLastError = true)] private static partial nint OpenProcess(uint access, int inherit, uint pid);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int QueryFullProcessImageNameW(nint process, uint flags, char* path, ref uint length);
    [LibraryImport("kernel32")] private static partial int TerminateProcess(nint process, uint code);
    [LibraryImport("kernel32")] private static partial uint ResumeThread(nint thread);
    [LibraryImport("kernel32")] private static partial uint WaitForSingleObject(nint handle, uint milliseconds);
    [LibraryImport("kernel32")] private static partial int GetExitCodeProcess(nint process, out uint code);
    [LibraryImport("kernel32")] private static partial int CloseHandle(nint handle);
    [LibraryImport("user32")] private static partial nint GetShellWindow();
    [LibraryImport("user32")] private static partial uint GetWindowThreadProcessId(nint window, out uint pid);
    [LibraryImport("user32")] private static partial int AllowSetForegroundWindow(uint pid);
    [LibraryImport("advapi32", SetLastError = true)] private static partial int OpenProcessToken(nint process, uint access, out nint token);
    [LibraryImport("advapi32", SetLastError = true)] private static partial int GetTokenInformation(nint token, int kind, void* info, int size, out int needed);
    [LibraryImport("advapi32")] private static partial uint* GetSidSubAuthority(nint sid, uint index);
    [LibraryImport("advapi32")] private static partial byte* GetSidSubAuthorityCount(nint sid);
}
