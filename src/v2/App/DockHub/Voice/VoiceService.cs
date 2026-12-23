using DockHub.Core.Assistant;
using DockHub.Core.Diagnostics;
using DockHub.Core.Voice;
using DockHub.Platform;
using DockHub.Start;
using Windows.Globalization;
using Windows.Media.SpeechRecognition;

namespace DockHub.Voice;

/// <summary>
/// Voice commands: off by default, and never listening on its own. The shortcut or the Start menu's microphone button
/// opens the menu and listens for one sentence with Windows' own speech recognition (the user's Windows setting decides
/// whether that is allowed); the sentence is done if DockHub knows it, asked to the assistant if it says so and the
/// assistant is on, and searched for otherwise. No sound is kept, and none goes anywhere from DockHub itself.
/// </summary>
internal sealed class VoiceService(AppHost host)
{
    private const int PrivacyNotAccepted = unchecked((int)0x80045509);
    private CancellationTokenSource? _listening;

    public bool Listening => _listening is not null;

    /// <summary>Listens for one sentence; called again while listening, stops.</summary>
    public async Task ListenAsync()
    {
        if (_listening is { } running)
        {
            running.Cancel();
            return;
        }
        if (!host.V2.VoiceEnabled) return;
        var menu = StartMenuWindow.Current ?? StartMenuWindow.Open(host, host.Dock, host.Dock.StartRect);
        if (menu is null) return;
        using var stop = new CancellationTokenSource();
        _listening = stop;
        menu.SetVoice(Strings.VoiceListening, stop.Cancel);
        string? problem = null;
        string? spoken = null;
        try
        {
            spoken = await RecognizeAsync(menu, stop.Token);
            if (spoken is null) problem = Strings.VoiceNothing;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Log.Warn($"voice: 0x{e.HResult:X8} {e.Message}");
            problem = e.HResult == PrivacyNotAccepted ? Strings.VoicePrivacy
                : e is UnauthorizedAccessException ? Strings.VoiceMicrophone
                : Strings.VoiceFailed;
        }
        finally
        {
            _listening = null;
        }
        if (menu.IsClosed) return;
        menu.SetVoice(problem, null);
        // Typing meanwhile wins over what was heard.
        if (spoken is not null && !menu.HasText) await RunAsync(VoiceCommands.Parse(spoken), menu);
    }

    private static async Task<string?> RecognizeAsync(StartMenuWindow menu, CancellationToken stop)
    {
        using var recognizer = new SpeechRecognizer(PickLanguage());
        recognizer.Constraints.Add(new SpeechRecognitionTopicConstraint(SpeechRecognitionScenario.Dictation, "dictation"));
        var compiled = await recognizer.CompileConstraintsAsync().AsTask(stop);
        if (compiled.Status != SpeechRecognitionResultStatus.Success) throw new InvalidOperationException("constraints: " + compiled.Status);
        recognizer.HypothesisGenerated += (_, e) => menu.Heard(e.Hypothesis.Text);
        var result = await recognizer.RecognizeAsync().AsTask(stop);
        return result.Status switch
        {
            SpeechRecognitionResultStatus.Success => string.IsNullOrWhiteSpace(result.Text) ? null : result.Text,
            SpeechRecognitionResultStatus.TimeoutExceeded => null,
            SpeechRecognitionResultStatus.MicrophoneUnavailable => throw new UnauthorizedAccessException("microphone unavailable"),
            _ => throw new InvalidOperationException(result.Status.ToString()),
        };
    }

    /// <summary>DockHub's language when Windows can hear it, else the one Windows is set to listen in.</summary>
    private static Language PickLanguage()
    {
        string want = Strings.IsTurkish ? "tr" : "en";
        var system = SpeechRecognizer.SystemSpeechLanguage;
        if (system.LanguageTag.StartsWith(want, StringComparison.OrdinalIgnoreCase)) return system;
        return SpeechRecognizer.SupportedTopicLanguages.FirstOrDefault(l => l.LanguageTag.StartsWith(want, StringComparison.OrdinalIgnoreCase)) ?? system;
    }

    /// <summary>Does what was said; the notch says what was done. Returns that line (null: it went to the search or the assistant).</summary>
    public async Task<string?> RunAsync(VoiceCommand command, StartMenuWindow menu)
    {
        string? done = null;
        switch (command.Kind)
        {
            case VoiceKind.OpenApp:
                var apps = await StartMenuWindow.AppsAsync();
                if (AssistantTools.BestMatch(apps.Select(a => a.Name), command.Text) is { } name
                    && apps.First(a => a.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)) is { } app && ShellLaunch.Start(app.Launch))
                    done = Strings.VoiceOpened(app.Name);
                break;
            case VoiceKind.SetVolume or VoiceKind.ChangeVolume:
                if (Volume.Level is not { } level) break;
                int percent = Math.Clamp(command.Kind == VoiceKind.SetVolume ? command.Number : (int)Math.Round(level * 100) + command.Number, 0, 100);
                Volume.Set(percent / 100f);
                done = Strings.VoiceVolume(percent);
                break;
            case VoiceKind.Mute:
                if (Volume.Level is null) break;
                Volume.SetMuted(command.On);
                done = command.On ? Strings.VoiceMuted : Strings.VoiceUnmuted;
                break;
            case VoiceKind.PlayPause or VoiceKind.Next or VoiceKind.Previous:
                var media = host.EnsureMedia();
                await media.StartAsync();
                bool ok = await (command.Kind switch
                {
                    VoiceKind.Next => media.NextAsync(),
                    VoiceKind.Previous => media.PreviousAsync(),
                    _ => media.PlayPauseAsync(),
                });
                done = ok ? Strings.VoiceMedia : Strings.VoiceNoPlayer;
                break;
            case VoiceKind.Dark:
                DockHub.Assistant.AssistantToolRunner.SetDark(host, command.On);
                done = command.On ? Strings.VoiceDark : Strings.VoiceLight;
                break;
            case VoiceKind.AutoHide:
                host.Shared.AutoHide = command.On;
                done = command.On ? Strings.VoiceHides : Strings.VoiceStays;
                break;
            case VoiceKind.Workspace:
                var all = host.Workspaces.All;
                if (AssistantTools.BestMatch(all.Select(w => w.Name), command.Text) is { } workspace)
                {
                    host.Workspaces.Switch(all.First(w => w.Name == workspace).Id);
                    done = workspace;
                }
                break;
            case VoiceKind.Note:
                menu.AddSpokenNote(command.Text);
                done = Strings.VoiceNoted;
                break;
            case VoiceKind.Settings:
                menu.Close();
                DockHub.Settings.SettingsWindow.Open(host);
                return "settings";
            case VoiceKind.ControlCenter:
                menu.Close();
                DockHub.ControlCenter.ControlCenterWindow.Open(host);
                return "control center";
            case VoiceKind.Notifications:
                menu.Close();
                DockHub.Notifications.NotificationCenterWindow.Open(host);
                return "notifications";
            case VoiceKind.Ask when host.Assistant.NotReady() is null:
                menu.AskAloud(command.Text);
                return null;
        }
        if (done is null)
        {
            menu.Search(command.Text);
            return null;
        }
        menu.Close();
        host.Notch?.ShowMessage("\uE720", done, "");
        return done;
    }
}
