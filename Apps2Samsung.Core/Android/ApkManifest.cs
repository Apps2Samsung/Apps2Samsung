using static Apps2Samsung.Android.AndroidBinary;

namespace Apps2Samsung.Android
{
    /// <summary>
    /// The fields of one APK's <c>AndroidManifest.xml</c> that an install on a TV goes by (#1262).
    /// The rules follow the TizenForge APK wrapper (GPL-3.0-only), which follows Android 12.
    /// </summary>
    internal sealed record ApkManifest(
        string Package,
        string? Split,
        bool SplitRequired,
        long VersionCode,
        string VersionName,
        int MinSdk,
        int TargetSdk,
        Value Label,
        Value Icon,
        Value Banner,
        bool Watch)
    {
        private const uint LabelId = 0x0101_0001;
        private const uint IconId = 0x0101_0002;
        private const uint NameId = 0x0101_0003;
        private const uint MinSdkId = 0x0101_020c;
        private const uint VersionCodeId = 0x0101_021b;
        private const uint VersionNameId = 0x0101_021c;
        private const uint TargetSdkId = 0x0101_0270;
        private const uint RequiredId = 0x0101_028e;
        private const uint BannerId = 0x0101_03f2;
        private const uint VersionCodeMajorId = 0x0101_0576;
        private const uint SplitRequiredId = 0x0101_0591;

        private const string WatchFeature = "android.hardware.type.watch";
        private const string LeanbackLauncher = "android.intent.category.LEANBACK_LAUNCHER";
        /// <summary>Android gives this number to the code name of an unreleased version.</summary>
        private const int Unreleased = 10000;

        public static ApkManifest Read(ReadOnlyMemory<byte> xml)
        {
            var elements = AndroidBinaryXml.Elements(xml, "manifest", "uses-sdk", "uses-feature", "application")
                ?? throw Damaged("AndroidManifest.xml is not valid");
            if (elements.Count == 0 || elements[0].Name != "manifest")
                throw Damaged("AndroidManifest.xml has no manifest");
            var root = elements[0];

            Value? Plain(string name)
            {
                foreach (var attribute in root.Attributes)
                    if (attribute.Id == 0 && attribute.Name == name)
                        return attribute.Value;
                return null;
            }

            if (Plain("package") is not { Kind: ValueKind.Text, Text: { } package } || !ValidPackage(package))
                throw Damaged("the package name is not valid");

            string? split = null;
            if (Plain("split") is { } splitValue)
            {
                if (splitValue is not { Kind: ValueKind.Text, Text: { } splitName } || !ValidSplit(splitName))
                    throw Damaged("the split name is not valid");
                split = splitName;
            }

            if ((Number(root, VersionCodeMajorId) ?? 0) != 0)
                throw new ApkException(ApkProblem.Unsupported, "the version code has more than 32 bits");

            int minSdk = 1;
            int? targetSdk = null;
            foreach (var element in elements)
            {
                if (element.Depth != 1 || element.Name != "uses-sdk")
                    continue;
                minSdk = Math.Max(minSdk, SdkLevel(element, MinSdkId) ?? 1);
                targetSdk = SdkLevel(element, TargetSdkId) ?? targetSdk;
            }

            // A feature is required when android:required is missing.
            bool watch = elements.Any(element => element.Depth == 1 && element.Name == "uses-feature"
                && element.Find(NameId) is { Kind: ValueKind.Text, Text: WatchFeature }
                && element.Find(RequiredId) is not { Kind: ValueKind.Number, Number: 0 });

            var app = elements.FirstOrDefault(element => element.Depth == 1 && element.Name == "application");
            if (app is null && split is null)
                throw Damaged("the manifest has no application");

            var banner = app?.Find(BannerId) ?? Value.None;
            if (banner.Kind == ValueKind.Other)
                banner = ActivityBanner(xml);

            return new ApkManifest(
                package,
                split,
                root.Find(SplitRequiredId) is { Kind: ValueKind.Number, Number: not 0 },
                Number(root, VersionCodeId) ?? 0,
                root.Find(VersionNameId) is { Kind: ValueKind.Text, Text: { } versionName } ? versionName : string.Empty,
                minSdk,
                targetSdk ?? minSdk,
                app?.Find(LabelId) ?? Value.None,
                app?.Find(IconId) ?? Value.None,
                banner,
                watch);
        }

        private static long? Number(AndroidBinaryXml.Element element, uint id) => element.Find(id) switch
        {
            null => null,
            { Kind: ValueKind.Number } value => value.Number,
            _ => throw Damaged("a number in the manifest has another type"),
        };

        private static int? SdkLevel(AndroidBinaryXml.Element element, uint id)
        {
            if (element.Find(id) is { Kind: ValueKind.Text, Text: { } text })
                return uint.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var level) && level <= int.MaxValue
                    ? (int)level
                    : Unreleased;
            return Number(element, id) is { } number ? (int)Math.Min(number, int.MaxValue) : null;
        }

        /// <summary>
        /// The banner of the first activity that the TV launcher lists, else of the first activity
        /// with a banner. Many TV apps give the banner only to that activity.
        /// </summary>
        private static Value ActivityBanner(ReadOnlyMemory<byte> xml)
        {
            Value? current = null, launcher = null, first = null;
            AndroidBinaryXml.Visit(xml, 4, (depth, name) => depth == 2 || (depth == 4 && name == "category"), element =>
            {
                if (element.Depth == 2)
                {
                    current = element.Name is "activity" or "activity-alias" ? element.Find(BannerId) : null;
                    first ??= current;
                }
                else if (launcher is null && element.Find(NameId) is { Kind: ValueKind.Text, Text: LeanbackLauncher })
                {
                    launcher = current;
                }
                return true;
            });
            return launcher ?? first ?? Value.None;
        }

        private static bool ValidPackage(string name)
        {
            static bool Part(string part) => part.Length > 0 && char.IsAsciiLetter(part[0]) && part.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
            return name.Length <= 223 && name.Contains('.') && name.Split('.').All(Part);
        }

        private static bool ValidSplit(string name) =>
            name.Length is >= 1 and <= 200 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.');

        private static ApkException Damaged(string message) => new(ApkProblem.Damaged, message);
    }
}
