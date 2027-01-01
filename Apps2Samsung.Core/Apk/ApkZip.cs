using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Apps2Samsung.Apk
{
    /// <summary>
    /// A strict reader for the ZIP archive an APK is (#1262). It refuses what two readers could
    /// understand in two ways: a name twice, headers that disagree, files that share data, unsafe
    /// names, more than one part. The signature check and the reading of the app both go through it,
    /// so what was verified is what is read. A port of the TizenForge APK wrapper's reader.
    /// </summary>
    internal sealed class ApkZip : IDisposable
    {
        public const ushort Stored = 0, Deflated = 8;
        private const ushort FlagEncrypted = 1, FlagDescriptor = 1 << 3;

        private const long MaxApk = 512L << 20;
        private const int MaxEntries = 65535;
        private const long MaxEntry = 512L << 20;
        private const long MaxUnpacked = 1L << 30;

        public sealed class Entry
        {
            public required string Name { get; init; }
            public ushort Flags { get; init; }
            public ushort Method { get; init; }
            public uint Crc { get; init; }
            public uint Packed { get; init; }
            public uint Size { get; init; }
            public uint Header { get; init; }
            /// <summary>Where the packed bytes start.</summary>
            public long Data { get; set; }
            public bool IsFolder => Name.EndsWith('/');
        }

        private readonly Dictionary<string, Entry> _byName;

        private ApkZip(FileStream file, List<Entry> entries, long directory, long end, byte[] endRecord)
        {
            File = file;
            Entries = entries;
            Directory = directory;
            End = end;
            EndRecord = endRecord;
            _byName = entries.ToDictionary(entry => entry.Name, StringComparer.Ordinal);
        }

        public FileStream File { get; }
        public IReadOnlyList<Entry> Entries { get; }
        /// <summary>The offset of the central directory.</summary>
        public long Directory { get; }
        /// <summary>The offset of the end record.</summary>
        public long End { get; }
        public byte[] EndRecord { get; }

        public Entry? Find(string name) => _byName.GetValueOrDefault(name);

        public static ApkZip Open(string path)
        {
            var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                return Open(file);
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }

        private static ApkZip Open(FileStream file)
        {
            long size = file.Length;
            if (size > MaxApk)
                throw new ApkException(ApkProblem.TooLarge, "the file is too large");

            // The end record is the last 22 bytes, plus a comment of at most 65535.
            int length = (int)Math.Min(size, 22 + 65535);
            var tail = ReadAt(file, size - length, length);
            int at = -1;
            for (int i = tail.Length - 22; i >= 0; i--)
            {
                if (tail.AsSpan(i).StartsWith("PK\x05\x06"u8) && U16(tail, i + 20) == tail.Length - i - 22)
                {
                    at = i;
                    break;
                }
            }
            if (at < 0)
                throw Damaged("it is not a ZIP archive");
            var endRecord = tail[at..];
            long end = size - length + at;

            int count = U16(endRecord, 10);
            long directoryLength = U32(endRecord, 12), directory = U32(endRecord, 16);
            if (U16(endRecord, 4) != 0 || U16(endRecord, 6) != 0 || U16(endRecord, 8) != count)
                throw Damaged("the archive has more than one part");
            if (directory + directoryLength != end)
                throw Damaged("the central directory does not end at the end record");
            if (count > MaxEntries)
                throw new ApkException(ApkProblem.TooLarge, "the APK has too many files");

            var records = ReadAt(file, directory, (int)directoryLength);
            var entries = new List<Entry>(count);
            var names = new HashSet<string>(StringComparer.Ordinal);
            int position = 0;
            long unpacked = 0;
            for (int i = 0; i < count; i++)
            {
                var entry = CentralRecord(records, ref position) ?? throw Damaged("the central directory is not complete");
                if (!names.Add(entry.Name))
                    throw Damaged($"two files have the name \"{entry.Name}\"");
                unpacked += entry.Size;
                if (entry.Size > MaxEntry)
                    throw new ApkException(ApkProblem.TooLarge, "a file in the APK is too large");
                if (unpacked > MaxUnpacked)
                    throw new ApkException(ApkProblem.TooLarge, "the files in the APK are too large together");
                entries.Add(entry);
            }
            if (position != records.Length)
                throw Damaged("the central directory has more data than files");

            foreach (var entry in entries)
                entry.Data = LocalHeader(file, entry, directory);
            var spans = entries.Select(entry => (Start: (long)entry.Header, End: entry.Data + entry.Packed)).OrderBy(span => span).ToList();
            for (int i = 1; i < spans.Count; i++)
                if (spans[i - 1].End > spans[i].Start)
                    throw Damaged("two files use the same data");

            return new ApkZip(file, entries, directory, end, endRecord);
        }

        private static Entry? CentralRecord(byte[] records, ref int at)
        {
            var record = records.AsSpan(at);
            if (record.Length < 46 || !record.StartsWith("PK\x01\x02"u8))
                return null;
            int name = U16(record, 28), rest = U16(record, 30) + U16(record, 32);
            if (record.Length < 46 + name + rest)
                return null;
            at += 46 + name + rest;

            string text;
            try
            {
                text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(record.Slice(46, name));
            }
            catch (ArgumentException)
            {
                throw Damaged("a file name is not safe");
            }
            if (!SafeName(text))
                throw Damaged($"the file name \"{Printable(text)}\" is not safe");

            var entry = new Entry
            {
                Name = text,
                Flags = (ushort)U16(record, 8),
                Method = (ushort)U16(record, 10),
                Crc = U32(record, 16),
                Packed = U32(record, 20),
                Size = U32(record, 24),
                Header = U32(record, 42),
            };
            if ((entry.Flags & FlagEncrypted) != 0)
                throw new ApkException(ApkProblem.Unsupported, $"\"{entry.Name}\" is encrypted");
            if (entry.Method != Stored && entry.Method != Deflated)
                throw new ApkException(ApkProblem.Unsupported, $"\"{entry.Name}\" has the compression method {entry.Method}");
            if ((entry.Method == Stored && entry.Packed != entry.Size) || (entry.IsFolder && entry.Size != 0))
                throw Damaged($"the size of \"{entry.Name}\" is wrong");
            return entry;
        }

        internal static bool SafeName(string name)
        {
            var path = name.EndsWith('/') ? name[..^1] : name;
            return path.Length > 0
                && !path.StartsWith('/')
                && !path.Any(c => char.IsControl(c) || c == '\\')
                && path.Split('/').All(part => part is not ("." or ".."));
        }

        private static string Printable(string text) => new(text.Select(c => char.IsControl(c) ? '?' : c).ToArray());

        /// <summary>Compares the local header with the central directory and gives the offset of the data.</summary>
        private static long LocalHeader(FileStream file, Entry entry, long directory)
        {
            ApkException Wrong() => Damaged($"the two headers of \"{entry.Name}\" are different");
            var name = Encoding.UTF8.GetBytes(entry.Name);
            long start = entry.Header;
            if (start + 30 + name.Length > directory)
                throw Wrong();
            var header = ReadAt(file, start, 30 + name.Length);
            bool same = header.AsSpan().StartsWith("PK\x03\x04"u8)
                && U16(header, 8) == entry.Method
                && U16(header, 26) == name.Length
                && header.AsSpan(30).SequenceEqual(name)
                && ((U16(header, 6) & FlagDescriptor) != 0
                    || (U32(header, 14) == entry.Crc && U32(header, 18) == entry.Packed && U32(header, 22) == entry.Size));
            long data = start + header.Length + U16(header, 28);
            if (!same || data + entry.Packed > directory)
                throw Wrong();
            return data;
        }

        /// <summary>The content of an entry, at most <paramref name="limit"/> bytes, with its size and checksum checked.</summary>
        public byte[] Read(Entry entry, long limit)
        {
            if (entry.Size > limit)
                throw new ApkException(ApkProblem.TooLarge, $"\"{entry.Name}\" is too large");
            var data = new MemoryStream((int)entry.Size);
            ReadContent(entry, chunk => data.Write(chunk));
            return data.ToArray();
        }

        /// <summary>
        /// Gives the content of an entry to <paramref name="sink"/> piece by piece. Throws when the
        /// size or the checksum is not what the directory says.
        /// </summary>
        public void ReadContent(Entry entry, Action<ReadOnlySpan<byte>>? sink)
        {
            ApkException Wrong(Exception? inner = null) => new(ApkProblem.Damaged, $"the content of \"{entry.Name}\" is wrong", inner);
            Stream source = new Section(File, entry.Data, entry.Data + entry.Packed);
            if (entry.Method == Deflated)
                source = new DeflateStream(source, CompressionMode.Decompress);
            using (source)
            {
                var buffer = new byte[64 << 10];
                uint crc = 0xFFFFFFFF;
                long left = entry.Size;
                while (true)
                {
                    int count;
                    try
                    {
                        count = source.Read(buffer, 0, buffer.Length);
                    }
                    catch (InvalidDataException e)
                    {
                        throw Wrong(e);
                    }
                    if (count == 0)
                        break;
                    if (count > left)
                        throw Wrong();
                    left -= count;
                    crc = Crc32(crc, buffer.AsSpan(0, count));
                    sink?.Invoke(buffer.AsSpan(0, count));
                }
                if (left != 0 || ~crc != entry.Crc)
                    throw Wrong();
            }
        }

        /// <summary>Reads every file once, so each one is whole.</summary>
        public void CheckFiles()
        {
            foreach (var entry in Entries)
                ReadContent(entry, null);
        }

        private static readonly uint[] CrcTable = MakeCrcTable();

        private static uint[] MakeCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                table[n] = c;
            }
            return table;
        }

        private static uint Crc32(uint crc, ReadOnlySpan<byte> data)
        {
            foreach (byte b in data)
                crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc;
        }

        public static byte[] ReadAt(FileStream file, long at, int length)
        {
            var data = new byte[length];
            file.Position = at;
            file.ReadExactly(data);
            return data;
        }

        private static int U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);

        private static uint U32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);

        private static ApkException Damaged(string message) => new(ApkProblem.Damaged, message);

        public void Dispose() => File.Dispose();

        /// <summary>A part of the file as a stream. It does not own the file.</summary>
        private sealed class Section : Stream
        {
            private readonly FileStream _file;
            private readonly long _end;
            private long _at;

            public Section(FileStream file, long at, long end) => (_file, _at, _end) = (file, at, end);

            public override int Read(byte[] buffer, int offset, int count)
            {
                int length = (int)Math.Min(count, _end - _at);
                if (length <= 0)
                    return 0;
                _file.Position = _at;
                int read = _file.Read(buffer, offset, length);
                if (read == 0)
                    throw new InvalidDataException("the file ends too early");
                _at += read;
                return read;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
