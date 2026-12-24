using System.Buffers.Binary;
using System.Text;

namespace Apps2Samsung.Android
{
    /// <summary>
    /// The chunk format that Android's compiled <c>AndroidManifest.xml</c> and <c>resources.arsc</c>
    /// share (#1262). Every read is bounds-checked and answers "not there" instead of throwing: the
    /// input is a file someone downloaded.
    /// </summary>
    internal static class AndroidBinary
    {
        public const ushort StringPool = 0x0001;

        /// <summary>Many elements can name the same string, so this bounds the memory.</summary>
        private const int MaxString = 32 << 10;

        public static int? U16(ReadOnlySpan<byte> data, long at) =>
            at >= 0 && at + 2 <= data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(data.Slice((int)at, 2)) : null;

        public static uint? U32(ReadOnlySpan<byte> data, long at) =>
            at >= 0 && at + 4 <= data.Length ? BinaryPrimitives.ReadUInt32LittleEndian(data.Slice((int)at, 4)) : null;

        /// <summary>One chunk: its type, the size of its header, and all its bytes (header included).</summary>
        public readonly record struct Chunk(ushort Kind, int Header, ReadOnlyMemory<byte> Data)
        {
            public ReadOnlyMemory<byte> Body => Data[Header..];
        }

        public static Chunk? ReadChunk(ReadOnlyMemory<byte> data)
        {
            var span = data.Span;
            if (U16(span, 0) is not { } kind || U16(span, 2) is not { } header || U32(span, 4) is not { } size)
                return null;
            if (header < 8 || size < header || size > data.Length)
                return null;
            return new Chunk((ushort)kind, header, data[..(int)size]);
        }

        /// <summary>The chunks in a block, in order. A wrong size ends the list with one null.</summary>
        public static IEnumerable<Chunk?> Chunks(ReadOnlyMemory<byte> data)
        {
            while (!data.IsEmpty)
            {
                var chunk = ReadChunk(data);
                yield return chunk;
                if (chunk is null)
                    yield break;
                data = data[chunk.Value.Data.Length..];
            }
        }

        /// <summary>A string pool chunk.</summary>
        public sealed class Strings
        {
            private readonly ReadOnlyMemory<byte> _data;
            private readonly int _header;
            private readonly uint _count;
            private readonly uint _start;
            private readonly bool _utf8;

            private Strings(ReadOnlyMemory<byte> data, int header, uint count, uint start, bool utf8) =>
                (_data, _header, _count, _start, _utf8) = (data, header, count, start, utf8);

            public static Strings? Parse(Chunk chunk)
            {
                var span = chunk.Data.Span;
                if (U32(span, 8) is not { } count || U32(span, 16) is not { } flags || U32(span, 20) is not { } start)
                    return null;
                return new Strings(chunk.Data, chunk.Header, count, start, (flags & 0x100) != 0);
            }

            public string? Get(uint index)
            {
                if (index >= _count)
                    return null;
                var span = _data.Span;
                if (U32(span, _header + (long)index * 4) is not { } offset)
                    return null;
                long at = (long)_start + offset;
                if (at < 0 || at > span.Length)
                    return null;
                var text = span[(int)at..];

                if (_utf8)
                {
                    // The length in characters, then the length in bytes; each one or two bytes long.
                    if (ShortLength(ref text) is null || ShortLength(ref text) is not { } length)
                        return null;
                    if (length > MaxString || length > text.Length)
                        return null;
                    return Encoding.UTF8.GetString(text[..length]);
                }

                if (U16(text, 0) is not { } first)
                    return null;
                int units, skip;
                if ((first & 0x8000) != 0)
                {
                    if (U16(text, 2) is not { } low)
                        return null;
                    (units, skip) = (((first & 0x7fff) << 16) | low, 4);
                }
                else
                {
                    (units, skip) = (first, 2);
                }
                if (units > MaxString || skip + (long)units * 2 > text.Length)
                    return null;
                return Encoding.Unicode.GetString(text.Slice(skip, units * 2));
            }

            private static int? ShortLength(ref ReadOnlySpan<byte> text)
            {
                if (text.IsEmpty)
                    return null;
                int first = text[0];
                if ((first & 0x80) == 0)
                {
                    text = text[1..];
                    return first;
                }
                if (text.Length < 2)
                    return null;
                int length = ((first & 0x7f) << 8) | text[1];
                text = text[2..];
                return length;
            }
        }

        public enum ValueKind { Other, Reference, Text, Number }

        /// <summary>A typed value (<c>Res_value</c>): a reference to a resource, a text or a number.</summary>
        public readonly record struct Value(ValueKind Kind, uint Number = 0, string? Text = null)
        {
            public static readonly Value None = new(ValueKind.Other);
        }

        /// <summary>Reads a <c>Res_value</c>: size (2), zero (1), type (1), data (4).</summary>
        public static Value? ReadValue(ReadOnlySpan<byte> data, Strings strings)
        {
            if (U32(data, 4) is not { } number)
                return null;
            switch (data[3])
            {
                case 0x01:
                    return new Value(ValueKind.Reference, number);
                case 0x03:
                    return strings.Get(number) is { } text ? new Value(ValueKind.Text, number, text) : null;
                case 0x10 or 0x11 or 0x12:
                    return new Value(ValueKind.Number, number);
                default:
                    return Value.None;
            }
        }
    }
}
