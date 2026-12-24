using static Apps2Samsung.Android.AndroidBinary;

namespace Apps2Samsung.Android
{
    /// <summary>The compiled XML of <c>AndroidManifest.xml</c> (#1262): only the starts of elements.</summary>
    internal static class AndroidBinaryXml
    {
        private const ushort Xml = 0x0003;
        private const ushort StartElement = 0x0102;
        private const ushort EndElement = 0x0103;
        private const ushort ResourceMap = 0x0180;

        private const int MaxAttributes = 256;
        // An app has one element for each permission and feature, and those have few attributes.
        private const int MaxAllAttributes = 16 * MaxAttributes;
        private const int MaxElements = 1024;

        /// <param name="Id">The resource number of one of Android's attributes, or 0.</param>
        public sealed record Attribute(uint Id, string Name, Value Value);

        public sealed record Element(int Depth, string Name, IReadOnlyList<Attribute> Attributes)
        {
            public Value? Find(uint id)
            {
                foreach (var attribute in Attributes)
                    if (attribute.Id == id)
                        return attribute.Value;
                return null;
            }
        }

        /// <summary>
        /// The start of each element at the top and one level below it that has one of the names, in
        /// the order of the file. Null when the file is not valid or has too many of them.
        /// </summary>
        public static List<Element>? Elements(ReadOnlyMemory<byte> data, params string[] names)
        {
            var result = new List<Element>();
            int allAttributes = 0;
            bool ok = Visit(data, 1, (_, name) => Array.IndexOf(names, name) >= 0, element =>
            {
                allAttributes += element.Attributes.Count;
                result.Add(element);
                return result.Count <= MaxElements && allAttributes <= MaxAllAttributes;
            });
            return ok ? result : null;
        }

        /// <summary>
        /// Gives <paramref name="found"/> the start of each element up to <paramref name="maxDepth"/>
        /// that <paramref name="wanted"/> accepts, in the order of the file. False when the file is
        /// not valid or when <paramref name="found"/> returns false.
        /// </summary>
        public static bool Visit(ReadOnlyMemory<byte> data, int maxDepth, Func<int, string, bool> wanted, Func<Element, bool> found)
        {
            if (ReadChunk(data) is not { } root || root.Kind != Xml)
                return false;

            Strings? strings = null;
            ReadOnlyMemory<byte> ids = default;
            int depth = 0;
            foreach (var next in Chunks(root.Body))
            {
                if (next is not { } chunk)
                    return false;
                switch (chunk.Kind)
                {
                    case StringPool when strings is null:
                        strings = Strings.Parse(chunk);
                        if (strings is null)
                            return false;
                        break;
                    case ResourceMap:
                        ids = chunk.Body;
                        break;
                    case StartElement:
                        if (depth <= maxDepth)
                        {
                            if (strings is null)
                                return false;
                            var body = chunk.Body;
                            if (U32(body.Span, 4) is not { } nameIndex || strings.Get(nameIndex) is not { } name)
                                return false;
                            if (wanted(depth, name))
                            {
                                if (ReadElement(body.Span, name, depth, strings, ids.Span) is not { } element || !found(element))
                                    return false;
                            }
                        }
                        depth++;
                        break;
                    case EndElement:
                        if (--depth < 0)
                            return false;
                        break;
                }
            }
            return true;
        }

        private static Element? ReadElement(ReadOnlySpan<byte> body, string name, int depth, Strings strings, ReadOnlySpan<byte> ids)
        {
            if (U16(body, 8) is not { } start || U16(body, 10) is not { } size || U16(body, 12) is not { } count)
                return null;
            if (size < 20 || count > MaxAttributes)
                return null;

            var attributes = new List<Attribute>(count);
            for (int index = 0; index < count; index++)
            {
                long at = start + (long)index * size;
                if (at + size > body.Length)
                    return null;
                var data = body.Slice((int)at, size);
                if (U32(data, 4) is not { } nameIndex || strings.Get(nameIndex) is not { } attributeName)
                    return null;
                if (ReadValue(data[12..], strings) is not { } value)
                    return null;
                uint id = U32(ids, (long)nameIndex * 4) ?? 0;
                attributes.Add(new Attribute(id, attributeName, value));
            }
            return new Element(depth, name, attributes);
        }
    }
}
