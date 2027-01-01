using Apps2Samsung.Extensions;
using Avalonia.Threading;
using Apps2Samsung.Helpers;
using Apps2Samsung.Helpers.Core;
using Apps2Samsung.Remote;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Apps2Samsung.ViewModels
{
    /// <summary>
    /// Drives the desktop remote over the shared Core client (#544) — the same
    /// <see cref="SamsungRemoteClient"/> the mobile head uses, so the protocol, pairing and wake
    /// behaviour are identical on both heads and only the UI differs.
    /// </summary>
    public partial class RemoteViewModel : ViewModelBase, IAsyncDisposable
    {
        private readonly string _tvIp;
        private SamsungRemoteClient? _remote;
        // Play/pause: newer sets take the single toggle, older ones only the separate keys. Once the
        // toggle is refused we stop trying it and alternate Play/Pause for the rest of the session.
        private bool _toggleUnsupported;
        private bool _lastWasPlay;

        public string TvLabel { get; }

        [ObservableProperty]
        private string statusText = string.Empty;

        [ObservableProperty]
        private bool isBusy;

        [ObservableProperty]
        private bool isConnected;

        [ObservableProperty]
        private string textToSend = string.Empty;

        /// <summary>
        /// Type by walking the app's own on-screen keyboard with the d-pad instead of sending
        /// <c>SendInputString</c>. Off by default because it is slower and it needs the app's keyboard
        /// on screen, but it is the only way into apps that draw their own — YouTube and everything
        /// built on it, TizenTube included — whose grids take nothing from the TV's IME. The layout
        /// is YouTube's alphabetical grid, so other apps would need one of their own; see
        /// <see cref="SamsungRemoteKeyboard"/> for why.
        /// </summary>
        [ObservableProperty]
        private bool typeOnAppKeyboard;

        /// <summary>
        /// The app whose keyboard is being typed into. A grid walk is only right for the app its profile
        /// was measured on, so the choice is explicit and remembered, never inferred from "it is
        /// probably YouTube".
        /// </summary>
        [ObservableProperty]
        private string keyboardProfileAppId = AppSettings.Default.KeyboardProfileAppId;

        /// <summary>The selected app's profile as editable JSON — built-in until the user saves their own.</summary>
        [ObservableProperty]
        private string keyboardProfileJson = string.Empty;

        /// <summary>How live typing reaches the TV: pressed on the app's own keyboard, or sent as text.</summary>
        public enum LiveKeyboardMode { Off, Dpad, Direct }

        [ObservableProperty]
        private LiveKeyboardMode liveMode = LiveKeyboardMode.Off;

        /// <summary>True while the laptop keyboard is being forwarded to the TV in d-pad mode.</summary>
        public bool IsLiveDpad
        {
            get => LiveMode == LiveKeyboardMode.Dpad;
            set => LiveMode = value ? LiveKeyboardMode.Dpad : LiveKeyboardMode.Off;
        }

        /// <summary>True while the laptop keyboard is being forwarded to the TV as text.</summary>
        public bool IsLiveDirect
        {
            get => LiveMode == LiveKeyboardMode.Direct;
            set => LiveMode = value ? LiveKeyboardMode.Direct : LiveKeyboardMode.Off;
        }

        /// <summary>
        /// What the TV's field is believed to hold in direct mode. Emptied when the mode changes and when
        /// the TV closes its keyboard or opens it for a field (#1313).
        /// </summary>
        private readonly LiveTextBuffer _liveText = new();

        /// <summary>Serialises live keystrokes so a fast typist cannot interleave two key runs.</summary>
        private LiveTypingQueue? _liveQueue;

        /// <summary>
        /// The profile live typing should use, resolved once when the mode or the app changes. Resolving it
        /// per keystroke read <see cref="AppSettings.Default"/>'s dictionary from the pump thread while the
        /// UI thread can be writing it, and re-parsed the profile JSON every character.
        /// </summary>
        private volatile SamsungRemoteKeyboardProfile? _liveProfile;

        partial void OnLiveModeChanged(LiveKeyboardMode value)
        {
            _liveText.Reset();

            _liveProfile = value == LiveKeyboardMode.Off
                ? null
                : SamsungRemoteKeyboardProfiles.Resolve(KeyboardProfileAppId, AppSettings.Default.KeyboardProfiles);
            OnPropertyChanged(nameof(IsLiveDpad));
            OnPropertyChanged(nameof(IsLiveDirect));

            if (value == LiveKeyboardMode.Off)
            {
                StatusText = "lblRemoteLiveOff".Localized();
                return;
            }

            Tone = StatusTone.Ok;
            StatusText = value == LiveKeyboardMode.Dpad
                ? "lblRemoteLiveOnDpad".Localized()
                : "lblRemoteLiveOnDirect".Localized();
        }

        /// <summary>
        /// One keystroke from the laptop keyboard, while live typing is on. D-pad mode **homes before every
        /// character**: with human-speed gaps the app moves focus to its suggestion row after a letter, so a
        /// plan that reuses the cursor lands the next ENTER on a suggestion (typing `hi` gave `helloi` on
        /// the set). Homing costs a few presses and makes each character independent of what the app did in
        /// between. Direct mode keeps a buffer and re-sends the whole field, because `SendInputString`
        /// replaces it.
        /// </summary>
        internal Task SendLiveKeyAsync(string character)
        {
            if (_remote is null || LiveMode == LiveKeyboardMode.Off)
                return Task.CompletedTask;

            _liveQueue ??= new LiveTypingQueue(SendLiveKeyNowAsync);
            _liveQueue.Enqueue(character);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Status updates that may arrive on the queue's pump thread. The toolbar binds these, and every
        /// other write in this class happens on the UI thread, so the pump posts rather than assigns.
        /// </summary>
        /// <summary>How a keystroke or cell name reads in a status message.</summary>
        private static string Describe(string key) => key switch
        {
            "\b" => "Backspace",
            "\r" => "Enter",
            " " => "Space",
            _ => key,
        };

        private void SetStatus(StatusTone tone, string text)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                Tone = tone;
                StatusText = text;
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                Tone = tone;
                StatusText = text;
            });
        }

        /// <summary>The actual send for one keystroke — always called from the queue, never concurrently.</summary>
        private async Task SendLiveKeyNowAsync(string character, CancellationToken cancellationToken)
        {
            var remote = _remote;
            if (remote is null || LiveMode == LiveKeyboardMode.Off)
                return;

            if (LiveMode == LiveKeyboardMode.Direct)
            {
                var buffer = _liveText.Apply(character);

                if (character == "\r")
                {
                    await remote.SendKeyAsync(SamsungRemoteKeys.Enter, cancellationToken);
                    return;
                }
                if (await remote.SendTextAsync(buffer, cancellationToken))
                {
                    SetStatus(StatusTone.Ok, "lblRemoteKeyboardTyped".Localized());
                }

                return;
            }

            // Cached by LoadProfileJson/OnLiveModeChanged, negatives included: resolving here would read the
            // settings dictionary off the pump thread and re-parse the JSON on every keystroke.
            var profile = _liveProfile;
            if (profile is null)
            {
                SetStatus(StatusTone.Warn, string.Format(
                    "lblRemoteKeyboardNoProfile".Localized(),
                    SamsungRemoteKeyboardProfiles.LabelFor(KeyboardProfileAppId)));
                return;
            }

            var keyboard = SamsungRemoteKeyboard.For(profile);
            SamsungRemoteKeyboardPlan plan;

            if (character == "\b")
                plan = keyboard.PlanPress(SamsungRemoteKeyboard.DeleteCell);
            else if (character == "\r")
                plan = keyboard.PlanPress(SamsungRemoteKeyboard.SubmitCell);
            else
                plan = keyboard.PlanFromAnywhere(character);

            if (plan.IsEmpty)
            {
                SetStatus(StatusTone.Warn, string.Format("lblRemoteKeyboardUnsupported".Localized(), Describe(character)));
                return;
            }

            if (await remote.SendKeysAsync(plan.Keys, gap: null, cancellationToken))
            {
                SetStatus(
                    plan.SkippedCells.Count == 0 ? StatusTone.Ok : StatusTone.Warn,
                    plan.SkippedCells.Count == 0
                        ? "lblRemoteKeyboardTyped".Localized()
                        : string.Format(
                            "lblRemoteKeyboardSkipped".Localized(),
                            string.Join(", ", plan.SkippedCells.Select(Describe))));
            }
            else
            {
                SetStatus(StatusTone.Warn, "lblRemoteKeyFailed".Localized());
            }
        }

        /// <summary>Empty the field first (the app appends otherwise).</summary>
        [ObservableProperty]
        private bool clearBeforeTyping = AppSettings.Default.KeyboardClearBeforeTyping;

        partial void OnClearBeforeTypingChanged(bool value)
        {
            AppSettings.Default.KeyboardClearBeforeTyping = value;
            AppSettings.Default.Save();
        }

        /// <summary>Press the app's search cell afterwards — typing alone does not search.</summary>
        [ObservableProperty]
        private bool submitAfterTyping = AppSettings.Default.KeyboardSubmitAfterTyping;

        partial void OnSubmitAfterTypingChanged(bool value)
        {
            AppSettings.Default.KeyboardSubmitAfterTyping = value;
            AppSettings.Default.Save();
        }

        /// <summary>The dot beside the status line once nothing is in flight: green with the channel
        /// up, amber when a press or a text didn't get through, red when there is no channel.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsStatusOk), nameof(IsStatusWarn), nameof(IsStatusBad))]
        private StatusTone tone = StatusTone.Bad;

        public enum StatusTone { Ok, Warn, Bad }

        public bool IsStatusOk => Tone == StatusTone.Ok;
        public bool IsStatusWarn => Tone == StatusTone.Warn;
        public bool IsStatusBad => Tone == StatusTone.Bad;

        public event Action? OnRequestClose;

        public RemoteViewModel(string tvIp, string tvLabel)
        {
            _tvIp = tvIp;
            TvLabel = tvLabel;

            var settings = AppSettings.Default;
            if (string.IsNullOrWhiteSpace(settings.KeyboardProfileAppId))
                settings.KeyboardProfileAppId = SamsungRemoteKeyboardProfiles.DefaultAppId;
            keyboardProfileAppId = settings.KeyboardProfileAppId;
            selectedKeyboardProfile = KeyboardProfileChoices
                .FirstOrDefault(c => string.Equals(c.AppId, keyboardProfileAppId, StringComparison.OrdinalIgnoreCase));
            LoadProfileJson();
        }

        /// <summary>What the picker shows: a friendly name plus the app id it maps to.</summary>
        public sealed record KeyboardProfileChoice(string AppId, string Label)
        {
            public override string ToString() => Label;
        }

        /// <summary>
        /// Every app the remote can offer a profile for: all built-ins (YouTube and TizenTube), then any
        /// the user has saved a profile for.
        /// </summary>
        public IReadOnlyList<KeyboardProfileChoice> KeyboardProfileChoices
        {
            get
            {
                var choices = SamsungRemoteKeyboardProfiles.BuiltIn
                    .Select(p => new KeyboardProfileChoice(p.AppId!, SamsungRemoteKeyboardProfiles.LabelFor(p.AppId!)))
                    .ToList();

                foreach (var id in AppSettings.Default.KeyboardProfiles.Keys)
                {
                    if (!choices.Any(c => string.Equals(c.AppId, id, StringComparison.OrdinalIgnoreCase)))
                        choices.Add(new KeyboardProfileChoice(id, SamsungRemoteKeyboardProfiles.LabelFor(id)));
                }

                return choices;
            }
        }

        [ObservableProperty]
        private KeyboardProfileChoice? selectedKeyboardProfile;

        partial void OnSelectedKeyboardProfileChanged(KeyboardProfileChoice? value)
        {
            if (value is null)
                return;

            KeyboardProfileAppId = value.AppId;
        }

        /// <summary>
        /// Validates the pasted JSON and stores it against the selected app, so another app's grid can
        /// be filled in once instead of shipping a layout that only suits YouTube.
        /// </summary>
        [RelayCommand]
        private void SaveKeyboardProfile()
        {
            if (!SamsungRemoteKeyboardJson.TryParse(KeyboardProfileJson, out _, out var error))
            {
                Tone = StatusTone.Warn;
                StatusText = string.Format("lblRemoteKeyboardProfileInvalid".Localized(), error);
                return;
            }

            var settings = AppSettings.Default;
            settings.KeyboardProfiles[KeyboardProfileAppId] = KeyboardProfileJson;
            settings.Save();

            // Refresh the cache: otherwise live typing keeps walking the previous grid until the mode or the
            // app changes — the "types the wrong letters silently" failure this whole feature avoids.
            LoadProfileJson();
            Tone = StatusTone.Ok;
            StatusText = "lblRemoteKeyboardProfileSaved".Localized();
        }

        private void LoadProfileJson()
        {
            _liveProfile = SamsungRemoteKeyboardProfiles.Resolve(KeyboardProfileAppId, AppSettings.Default.KeyboardProfiles);
            var settings = AppSettings.Default;
            KeyboardProfileJson = settings.KeyboardProfiles.TryGetValue(KeyboardProfileAppId, out var saved) && !string.IsNullOrWhiteSpace(saved)
                ? saved
                : SamsungRemoteKeyboardProfiles.Resolve(KeyboardProfileAppId) is { } builtIn
                    ? SamsungRemoteKeyboardJson.ToJson(builtIn)
                    : string.Empty;
        }

        partial void OnKeyboardProfileAppIdChanged(string value)
        {
            AppSettings.Default.KeyboardProfileAppId = value;
            AppSettings.Default.Save();
            LoadProfileJson();
            OnPropertyChanged(nameof(KeyboardProfileChoices));
        }

        [RelayCommand]
        private void Close() => OnRequestClose?.Invoke();

        /// <summary>
        /// Opens the channel, waking the TV first when it isn't answering and we know its MAC. Called
        /// when the window opens, and again by the reconnect button. The sequence itself lives in
        /// Core (<see cref="RemoteSession"/>) — the TV toolbox needs the same one.
        /// </summary>
        [RelayCommand]
        private async Task Connect()
        {
            IsBusy = true;
            try
            {
                var progress = new Progress<string>(key => StatusText = key.Localized());
                var session = await RemoteSession.ConnectAsync(_tvIp, RemoteStore.Credentials.Instance, progress);

                if (!session.Connected)
                {
                    Tone = StatusTone.Bad;
                    StatusText = RemoteStore.StatusKeyFor(session.Outcome).Localized();
                    return;
                }

                _remote = session.Client;
                Listen(_remote);
                IsConnected = true;
                Tone = StatusTone.Ok;
                StatusText = "lblRemoteConnected".Localized();
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// Wake: a set in standby serves no remote channel, so the way back is a fresh connect, which
        /// sends the magic packet when the probe finds the TV asleep (<see cref="RemoteSession"/>).
        /// Also the reconnect after a refused pairing or a dropped link. With the channel up the TV is
        /// awake already and there is nothing to do.
        /// </summary>
        [RelayCommand]
        private async Task Wake()
        {
            if (IsBusy)
                return;
            if (_remote is { IsConnected: true })
            {
                IsConnected = true;
                Tone = StatusTone.Ok;
                StatusText = "lblRemoteConnected".Localized();
                return;
            }

            var stale = _remote;
            _remote = null;
            IsConnected = false;
            if (stale is not null)
            {
                Unlisten(stale);
                await stale.DisposeAsync();
            }
            await Connect();
        }

        /// <summary>
        /// The one power key (#755, option C): with the channel up it switches the TV off, without one
        /// it is Wake, the way a sleeping TV comes back.
        /// </summary>
        [RelayCommand]
        private async Task PowerOrWake()
        {
            if (IsConnected && _remote is { IsConnected: true })
                await PressAsync(SamsungRemoteKeys.Power);
            else
                await Wake();
        }

        /// <summary>Sends one key code (the buttons pass it as the command parameter).</summary>
        [RelayCommand]
        private async Task SendKey(string? key)
        {
            if (!string.IsNullOrEmpty(key))
                await PressAsync(key);
        }

        [RelayCommand]
        private async Task PlayPause()
        {
            if (!_toggleUnsupported)
            {
                if (await PressAsync(SamsungRemoteKeys.PlayPause))
                    return;
                _toggleUnsupported = true;
            }

            _lastWasPlay = !_lastWasPlay;
            await PressAsync(_lastWasPlay ? SamsungRemoteKeys.Play : SamsungRemoteKeys.Pause);
        }

        /// <summary>
        /// Cancellable on purpose: a d-pad run is tens of presses at a fixed pace, so the user has to be
        /// able to stop it — the command's token is handed all the way down to the key loop.
        /// </summary>
        [RelayCommand]
        private async Task SendText(CancellationToken cancellationToken)
        {
            var text = TextToSend;
            if (string.IsNullOrEmpty(text))
                return;

            var remote = _remote;
            if (remote is null)
            {
                StatusText = "lblRemoteNotConnected".Localized();
                return;
            }

            if (TypeOnAppKeyboard)
            {
                await TypeOnAppKeyboardAsync(remote, text, cancellationToken);
                return;
            }

            if (await remote.SendTextAsync(text, cancellationToken))
            {
                TextToSend = string.Empty;
                Tone = StatusTone.Ok;
                StatusText = "lblRemoteTextSent".Localized();
            }
            else
            {
                Tone = StatusTone.Warn;
                StatusText = "lblRemoteTextFailed".Localized();
            }
        }

        /// <summary>
        /// Types <paramref name="text"/> by pressing the keys the app's own on-screen keyboard
        /// understands. The plan starts with the profile's measured home presses, so it does not matter
        /// where the app left the cursor — but the app's keyboard does have to be open and in front,
        /// which is the caller's job and the honest caveat in the UI.
        /// </summary>
        private async Task TypeOnAppKeyboardAsync(SamsungRemoteClient remote, string text, CancellationToken cancellationToken)
        {
            var profile = SamsungRemoteKeyboardProfiles.Resolve(
                KeyboardProfileAppId, AppSettings.Default.KeyboardProfiles);
            if (profile is null)
            {
                // No profile for this app: say so and press nothing. Guessing YouTube's grid here is
                // exactly how the wrong letters get typed.
                Tone = StatusTone.Warn;
                StatusText = string.Format(
                    "lblRemoteKeyboardNoProfile".Localized(),
                    SamsungRemoteKeyboardProfiles.LabelFor(KeyboardProfileAppId));
                return;
            }

            var plan = SamsungRemoteKeyboard.For(profile)
                .PlanQuery(text, ClearBeforeTyping, SubmitAfterTyping);
            if (plan.IsEmpty)
            {
                // Nothing typeable: say so without moving the cursor. (An empty plan must not be sent —
                // it used to fire thirteen park presses and then report that nothing was typed.)
                Tone = StatusTone.Warn;
                StatusText = string.Format("lblRemoteKeyboardUnsupported".Localized(), text);
                return;
            }

            IsBusy = true;
            try
            {
                if (await remote.SendKeysAsync(plan.Keys, gap: null, cancellationToken))
                {
                    Tone = StatusTone.Ok;
                    // A grid that cannot spell the whole string types what it can; say so rather than
                    // claiming the lot went in, and keep the box so the rest can be fixed up by hand.
                    if (plan.Unsupported is null)
                    {
                        TextToSend = string.Empty;
                        StatusText = "lblRemoteKeyboardTyped".Localized();
                    }
                    else
                    {
                        StatusText = string.Format("lblRemoteKeyboardUnsupported".Localized(), plan.Unsupported);
                    }
                }
                else
                {
                    IsConnected = remote.IsConnected;
                    Tone = StatusTone.Warn;
                    StatusText = "lblRemoteKeyFailed".Localized();
                }
            }
            catch (OperationCanceledException)
            {
                Tone = StatusTone.Warn;
                StatusText = "lblRemoteKeyFailed".Localized();
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// Presses the app keyboard's CLEAR cell now — the same run the automatic clear uses, exposed so a
        /// field can be emptied between searches without typing anything.
        /// </summary>
        [RelayCommand]
        private async Task ClearField(CancellationToken cancellationToken)
        {
            var remote = _remote;
            if (remote is null)
            {
                StatusText = "lblRemoteNotConnected".Localized();
                return;
            }

            var profile = SamsungRemoteKeyboardProfiles.Resolve(
                KeyboardProfileAppId, AppSettings.Default.KeyboardProfiles);
            if (profile is null)
            {
                Tone = StatusTone.Warn;
                StatusText = string.Format(
                    "lblRemoteKeyboardNoProfile".Localized(),
                    SamsungRemoteKeyboardProfiles.LabelFor(KeyboardProfileAppId));
                return;
            }

            var plan = SamsungRemoteKeyboard.For(profile).PlanPress(SamsungRemoteKeyboard.ClearCell);
            if (plan.IsEmpty)
            {
                // No CLEAR cell in this profile: say so instead of reporting a clear that pressed nothing.
                SetStatus(StatusTone.Warn, string.Format("lblRemoteKeyboardUnsupported".Localized(), "CLEAR"));
                return;
            }

            IsBusy = true;
            try
            {
                if (await remote.SendKeysAsync(plan.Keys, gap: null, cancellationToken))
                {
                    Tone = StatusTone.Ok;
                    StatusText = "lblRemoteKeyboardCleared".Localized();
                }
                else
                {
                    Tone = StatusTone.Warn;
                    StatusText = "lblRemoteKeyFailed".Localized();
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task<bool> PressAsync(string key)
        {
            var remote = _remote;
            if (remote is null)
            {
                Tone = StatusTone.Bad;
                StatusText = "lblRemoteNotConnected".Localized();
                return false;
            }

            if (await remote.SendKeyAsync(key))
                return true;

            // The client reconnects on its own, so a single miss is worth reporting but not fatal.
            IsConnected = remote.IsConnected;
            Tone = IsConnected ? StatusTone.Warn : StatusTone.Bad;
            StatusText = "lblRemoteKeyFailed".Localized();
            return false;
        }

        public async ValueTask DisposeAsync()
        {
            if (_liveQueue is not null)
                await _liveQueue.DisposeAsync();

            var remote = _remote;
            _remote = null;
            IsConnected = false;
            if (remote is not null)
            {
                Unlisten(remote);
                await remote.DisposeAsync();
            }
        }

        /// <summary>
        /// The TV's keyboard opening or closing ends what direct mode believes the field holds: the text
        /// typed so far went into a field that is gone, or a new field has come up (#1313). Enter alone
        /// is not that signal, it can also press a key on the TV's keyboard while the field stays open.
        /// Whether a TV ever repeats the open event while one field stays open is not known; if one
        /// does, the next keystroke would replace that field's text instead of adding to it.
        /// </summary>
        private void Listen(SamsungRemoteClient? remote)
        {
            if (remote is null)
                return;

            remote.TextFieldOpened += _liveText.Reset;
            remote.TextFieldClosed += _liveText.Reset;
            remote.TextFieldChanged += AdoptTvText;
        }

        private void Unlisten(SamsungRemoteClient remote)
        {
            remote.TextFieldOpened -= _liveText.Reset;
            remote.TextFieldClosed -= _liveText.Reset;
            remote.TextFieldChanged -= AdoptTvText;
        }

        // A field that opens with text in it: the next keystroke is added to that text.
        private void AdoptTvText(string text) => _liveText.Adopt(text);
    }
}
