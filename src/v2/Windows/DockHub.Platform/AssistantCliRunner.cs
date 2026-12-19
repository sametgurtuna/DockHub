using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using DockHub.Core.Assistant;
using DockHub.Core.Diagnostics;

namespace DockHub.Platform;

/// <summary>
/// Runs the assistant through a command line the user is signed in to (Claude Code, Codex, Antigravity, Gemini CLI):
/// one process per answer, in an empty folder under DockHub's data, with the program's own tools off
/// (<see cref="AssistantCli.Command"/>). The reply's actions become tool calls, so the chat, the OK and Undo work as
/// with an API key.
/// </summary>
public static class AssistantCliRunner
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);

    /// <summary>DockHub's data folder (the app sets it): the program runs in an empty folder under it.</summary>
    public static string DataDir { get; set; } = Path.GetTempPath();

    /// <summary>An empty folder to run in, so no project's settings, hooks or MCP servers are picked up.</summary>
    private static string WorkDir
    {
        get
        {
            string dir = Path.Combine(DataDir, "assistant-cli");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>The program's file: the one chosen in Settings, else the first found on PATH or in the installers' folders.</summary>
    public static string? Find(AssistantProvider provider, string? chosen)
    {
        if (!string.IsNullOrWhiteSpace(chosen)) return File.Exists(chosen.Trim()) ? chosen.Trim() : null;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(AssistantCli.ExtraFolders(home, windows: true,
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
        foreach (string folder in folders)
        {
            foreach (string name in AssistantCli.FileNames(provider, windows: true))
            {
                try
                {
                    string path = Path.Combine(folder.Trim().Trim('"'), name);
                    if (File.Exists(path)) return path;
                }
                catch (ArgumentException)
                {
                    // A PATH entry with characters a path can't have.
                }
            }
        }
        return null;
    }

    private static bool IsBatch(string path)
        => path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

    /// <summary>One answer, as the API providers give it: its text, its actions as tool calls, then done; or a failure in plain words.</summary>
    public static async IAsyncEnumerable<AssistantEvent> StreamAsync(AssistantProvider provider, string? chosenPath, string? model,
        string system, IReadOnlyList<AssistantMessage> messages, IReadOnlyList<AssistantToolSpec> tools,
        [EnumeratorCancellation] CancellationToken cancellation)
    {
        string name = AssistantCli.DisplayName(provider);
        string? path = Find(provider, chosenPath);
        if (path is null)
        {
            yield return new AssistantEvent.Failed(AssistantText.T("Couldn't find {0}. Install it, or choose its program in Settings › Assistant.", name));
            yield break;
        }
        var command = AssistantCli.Command(provider, model);
        string prompt = AssistantCli.Prompt(system, messages, tools);
        // A batch file goes through cmd.exe, which would read the prompt's & | < > as commands: only standard input is safe there.
        if (!command.PromptOnStdin && IsBatch(path))
        {
            yield return new AssistantEvent.Failed(AssistantText.T("{0} can't be started safely from a .cmd file. Choose its .exe in Settings › Assistant.", name));
            yield break;
        }

        (int Exit, string Out, string Err)? run = null;
        string? failure = null;
        try
        {
            run = await RunAsync(path, command, prompt, cancellation).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            failure = AssistantText.T("{0} gave no answer in time.", name);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            failure = AssistantText.T("Couldn't start {0}: {1}", name, ex.Message);
        }
        if (failure is not null || run is not { } result)
        {
            yield return new AssistantEvent.Failed(failure ?? AssistantText.T("{0} gave no answer in time.", name));
            yield break;
        }

        switch (AssistantCli.Classify(result.Exit, result.Out, result.Err))
        {
            case AssistantCli.FailureKind.SignedOut:
                yield return new AssistantEvent.Failed(AssistantText.T("{0} isn't signed in. Open a terminal, run {1} once and sign in.", name, AssistantCli.Program(provider)));
                yield break;
            case AssistantCli.FailureKind.Limit:
                yield return new AssistantEvent.Failed(AssistantText.T("You've reached your plan's limit in {0} for now. Try again later.", name));
                yield break;
            case AssistantCli.FailureKind.Other:
                string line = AssistantCli.LastLine(result.Out, result.Err);
                Log.Warn($"assistant: {name} exited with {result.Exit}: {line}");
                yield return new AssistantEvent.Failed(line.Length > 0 ? AssistantText.T("{0} stopped with an error: {1}", name, line) : AssistantText.T("{0} answered with nothing.", name));
                yield break;
        }

        var (text, calls) = AssistantCli.ParseReply(result.Out);
        if (text.Length > 0) yield return new AssistantEvent.Text(text);
        foreach (var call in calls) yield return new AssistantEvent.ToolCall(call);
        yield return new AssistantEvent.Done(calls.Count > 0 ? "tool_use" : "end", null);
    }

    private static async Task<(int, string, string)> RunAsync(string path, AssistantCliCommand command, string prompt, CancellationToken cancellation)
    {
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = WorkDir,
        };
        foreach (string arg in command.Arguments) info.ArgumentList.Add(arg);
        if (!command.PromptOnStdin) info.ArgumentList.Add(prompt);
        info.Environment["NO_COLOR"] = "1";
        info.Environment["CLAUDE_CODE_SKIP_PROMPT_HISTORY"] = "1";

        using var process = new Process { StartInfo = info };
        process.Start();
        var output = process.StandardOutput.ReadToEndAsync(cancellation);
        var errors = process.StandardError.ReadToEndAsync(cancellation);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(Timeout);
        try
        {
            try
            {
                if (command.PromptOnStdin) await process.StandardInput.WriteAsync(prompt.AsMemory(), timeout.Token).ConfigureAwait(false);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // The program ended before reading everything; its exit code and output tell why.
            }
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            if (cancellation.IsCancellationRequested) throw;
            throw new TimeoutException();
        }
        return (process.ExitCode, await output.ConfigureAwait(false), await errors.ConfigureAwait(false));
    }
}
