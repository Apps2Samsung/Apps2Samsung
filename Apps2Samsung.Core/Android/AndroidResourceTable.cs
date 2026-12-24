using static Apps2Samsung.Android.AndroidBinary;

namespace Apps2Samsung.Android
{
    /// <summary>The lookup of one resource in <c>resources.arsc</c> (#1262).</summary>
    internal sealed class AndroidResourceTable
    {
        private const ushort Table = 0x0002;
        private const ushort Package = 0x0200;
        private const ushort TypeChunk = 0x0201;

        /// <summary>The Android version the TizenForge runtime behaves as (Android 12): newer configurations are left out.</summary>
        private const int Sdk = 31;
        private const int MaxReferences = 8;
        private const int MaxValues = 512;

        /// <param name="AnyLanguage">The value is not for one language.</param>
        /// <param name="Density">The screen density it is for; 0xfffe and 0xffff mean any and none.</param>
        public readonly record struct Config(bool AnyLanguage, int Density, int SdkVersion);

        private readonly Strings _strings;
        private readonly List<Chunk> _packages;

        private AndroidResourceTable(Strings strings, List<Chunk> packages) => (_strings, _packages) = (strings, packages);

        public static AndroidResourceTable? Parse(ReadOnlyMemory<byte> data)
        {
            if (ReadChunk(data) is not { } root || root.Kind != Table)
                return null;
            Strings? strings = null;
            var packages = new List<Chunk>();
            foreach (var next in Chunks(root.Body))
            {
                if (next is not { } chunk)
                    return null;
                if (chunk.Kind == StringPool && strings is null)
                {
                    strings = Strings.Parse(chunk);
                    if (strings is null)
                        return null;
                }
                else if (chunk.Kind == Package)
                {
                    packages.Add(chunk);
                }
            }
            return strings is null ? null : new AndroidResourceTable(strings, packages);
        }

        /// <summary>All values of a resource for this Android version, after following references.</summary>
        public List<(Config Config, Value Value)> Values(uint id)
        {
            var result = new List<(Config, Value)>();
            var ids = new List<uint> { id };
            for (int round = 0; round < MaxReferences && ids.Count > 0; round++)
            {
                var current = ids;
                ids = new List<uint>();
                foreach (var resource in current)
                {
                    foreach (var (config, value) in DirectValues(resource))
                    {
                        if (value.Kind == ValueKind.Reference)
                        {
                            if (!ids.Contains(value.Number))
                                ids.Add(value.Number);
                        }
                        else if (result.Count < MaxValues)
                        {
                            result.Add((config, value));
                        }
                    }
                }
            }
            return result;
        }

        private List<(Config, Value)> DirectValues(uint id)
        {
            var result = new List<(Config, Value)>();
            foreach (var package in _packages)
            {
                if (U32(package.Data.Span, 8) != id >> 24)
                    continue;
                foreach (var next in Chunks(package.Body))
                {
                    if (next is not { } chunk)
                        break;
                    if (chunk.Kind != TypeChunk || chunk.Data.Length <= 8 || chunk.Data.Span[8] != (byte)(id >> 16))
                        continue;
                    if (TypeValue(chunk, (int)(id & 0xffff)) is { } found && found.Item1.SdkVersion <= Sdk)
                    {
                        result.Add(found);
                        if (result.Count >= MaxValues)
                            return result;
                    }
                }
            }
            return result;
        }

        private (Config, Value)? TypeValue(Chunk chunk, int index)
        {
            const int Sparse = 1, ShortOffsets = 2;
            var data = chunk.Data.Span;
            if (data.Length < 20 || chunk.Header < 20 || U32(data, 12) is not { } count || U32(data, 16) is not { } start)
                return null;
            int flags = data[9];

            var configData = data[20..chunk.Header];
            if (U16(configData, 8) is not { } language || U16(configData, 14) is not { } density)
                return null;
            var config = new Config(language == 0, density, U16(configData, 24) ?? 0);

            var offsets = data[chunk.Header..];
            long offset;
            if ((flags & Sparse) != 0)
            {
                long? found = null;
                long items = Math.Min(count, offsets.Length / 4);
                for (long i = 0; i < items; i++)
                {
                    if (U16(offsets, i * 4) == index)
                    {
                        found = U16(offsets, i * 4 + 2) * 4L;
                        break;
                    }
                }
                if (found is null)
                    return null;
                offset = found.Value;
            }
            else if (index >= count)
            {
                return null;
            }
            else if ((flags & ShortOffsets) != 0)
            {
                if (U16(offsets, index * 2L) is not { } small || small == 0xffff)
                    return null;
                offset = small * 4L;
            }
            else
            {
                if (U32(offsets, index * 4L) is not { } large || large == uint.MaxValue)
                    return null;
                offset = large;
            }

            long at = start + offset;
            if (at < 0 || at > data.Length)
                return null;
            var entry = data[(int)at..];
            if (U16(entry, 0) is not { } size || U16(entry, 2) is not { } entryFlags)
                return null;

            if ((entryFlags & 8) != 0)
            {
                // A compact entry has the type in its flags and the number in place of the key.
                if (U32(entry, 4) is not { } number)
                    return null;
                Span<byte> inline = stackalloc byte[8];
                inline[0] = 8;
                inline[3] = (byte)(entryFlags >> 8);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(inline[4..], number);
                return ReadValue(inline, _strings) is { } compact ? (config, compact) : null;
            }
            if ((entryFlags & 1) != 0)
                return null; // a map (a style, an array): not a single value
            if (size + 8L > entry.Length)
                return null;
            return ReadValue(entry.Slice(size, 8), _strings) is { } value ? (config, value) : null;
        }
    }
}
