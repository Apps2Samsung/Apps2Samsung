namespace Apps2Samsung.Remote
{
    /// <summary>
    /// What the TV's text field is believed to hold while live typing sends text (direct mode). The
    /// channel cannot read a field back and <c>SendInputString</c> replaces the whole field, so the
    /// text sent last is the only state there is.
    /// <para>
    /// The belief ends with the field: once the TV closes its keyboard, or opens it for another field,
    /// the text typed before belongs to a field that is gone, and sending it again would put it in front
    /// of the new text (#1313). <see cref="Reset"/> is that rule; the heads call it from
    /// <see cref="SamsungRemoteClient.TextFieldOpened"/> and <see cref="SamsungRemoteClient.TextFieldClosed"/>.
    /// </para>
    /// <para>
    /// Safe to use from several threads: keystrokes arrive on the typing queue's pump, resets on the
    /// channel's receive loop or the UI thread.
    /// </para>
    /// </summary>
    public sealed class LiveTextBuffer
    {
        /// <summary>The keystroke that removes the last character.</summary>
        public const string Backspace = "\b";

        /// <summary>The keystroke that is sent as the Enter key and never becomes text.</summary>
        public const string Enter = "\r";

        private readonly object _gate = new();
        private string _text = string.Empty;
        private bool _untouched = true;

        /// <summary>The text the field is believed to hold.</summary>
        public string Text
        {
            get
            {
                lock (_gate)
                    return _text;
            }
        }

        /// <summary>
        /// Takes one keystroke and returns the whole text to send. Backspace drops the last character,
        /// Enter changes nothing (it is a key press, and it can also land on a key of the TV's own
        /// keyboard while the field stays open, so it is no reason to forget the text).
        /// </summary>
        public string Apply(string keystroke)
        {
            lock (_gate)
            {
                _untouched = false;
                if (keystroke == Backspace)
                    _text = _text.Length > 0 ? _text[..^1] : string.Empty;
                else if (keystroke != Enter)
                    _text += keystroke;

                return _text;
            }
        }

        /// <summary>Forgets the text: the field it was typed into is gone, or a new one has opened.</summary>
        public void Reset()
        {
            lock (_gate)
            {
                _text = string.Empty;
                _untouched = true;
            }
        }

        /// <summary>
        /// Takes the text the TV says its field holds, but only while nothing was typed since the last
        /// <see cref="Reset"/>: a field that opens with text in it (a search opened again) then gets
        /// the next keystroke added to that text and not in its place. Once a keystroke went out the
        /// TV's word is ignored: it also echoes what was sent, and an echo that arrives late would put
        /// an older text back over a newer one. Returns whether the text was taken.
        /// </summary>
        public bool Adopt(string text)
        {
            lock (_gate)
            {
                if (!_untouched)
                    return false;

                _text = text ?? string.Empty;
                return true;
            }
        }
    }
}
