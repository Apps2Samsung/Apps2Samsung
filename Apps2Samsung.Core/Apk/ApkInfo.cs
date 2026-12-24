namespace Apps2Samsung.Apk
{
    /// <summary>
    /// What an Android app says about itself (#1262): read from the base APK and its splits by
    /// <see cref="ApkReader"/>. Nothing here says the app is signed by who it claims; the signature
    /// is checked separately.
    /// </summary>
    /// <param name="Package">The Android package name, such as <c>org.example.app</c>.</param>
    /// <param name="VersionCode">The number Android compares versions by.</param>
    /// <param name="VersionName">The version as the developer writes it; empty when the app has none.</param>
    /// <param name="Label">The app's name, or its package name when it has none that can be read.</param>
    /// <param name="MinSdk">The lowest Android API level the app runs on.</param>
    /// <param name="TargetSdk">The API level the app was made for.</param>
    /// <param name="Abis">The processor types of its native code, sorted; empty for an app without native code.</param>
    /// <param name="Watch">The app needs a watch, so it does not start on a TV.</param>
    /// <param name="Splits">The names of its split APKs, sorted; empty for an app in one file.</param>
    /// <param name="Icon">The TV banner as a PNG file, else the app icon; null when neither is a PNG.</param>
    /// <param name="SquareIcon">The app icon as a PNG file when <paramref name="Icon"/> is the banner; else null.</param>
    public sealed record ApkInfo(
        string Package,
        long VersionCode,
        string VersionName,
        string Label,
        int MinSdk,
        int TargetSdk,
        IReadOnlyList<string> Abis,
        bool Watch,
        IReadOnlyList<string> Splits,
        byte[]? Icon,
        byte[]? SquareIcon)
    {
        /// <summary>The only processor type a Samsung TV runs.</summary>
        public const string TvAbi = "armeabi-v7a";

        /// <summary>The app has native code, and none of it for a TV's processor.</summary>
        public bool LacksTvCode => Abis.Count > 0 && !Abis.Contains(TvAbi);
    }

    /// <summary>Why an APK could not be read.</summary>
    public enum ApkProblem
    {
        /// <summary>The file is not a valid APK.</summary>
        Damaged,
        /// <summary>A valid APK that cannot be used: one part of an app without the rest, a version code over 32 bits.</summary>
        Unsupported,
        /// <summary>A part of the file is larger than this reader accepts.</summary>
        TooLarge,
        /// <summary>The signature is missing or wrong: the file is not what its developer signed.</summary>
        BadSignature,
    }

    public sealed class ApkException : Exception
    {
        public ApkException(ApkProblem problem, string message, Exception? inner = null) : base(message, inner) => Problem = problem;

        public ApkProblem Problem { get; }
    }
}
