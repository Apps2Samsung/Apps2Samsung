namespace Apps2Samsung.Apk
{
    /// <summary>Reads DER elements from a span: just enough for a certificate and a PKCS #7 block (#1262).</summary>
    internal ref struct ApkDer
    {
        public const byte Sequence = 0x30, Set = 0x31, Octets = 0x04, Oid = 0x06, Integer = 0x02, Bits = 0x03;

        public ReadOnlySpan<byte> Data;

        public ApkDer(ReadOnlySpan<byte> data) => Data = data;

        public readonly bool IsEmpty => Data.IsEmpty;

        public readonly byte? PeekTag => Data.IsEmpty ? null : Data[0];

        /// <summary>Takes one element off the front: its tag, its content, and all its bytes.</summary>
        public bool Next(out byte tag, out ReadOnlySpan<byte> content, out ReadOnlySpan<byte> whole)
        {
            tag = 0;
            content = whole = default;
            var data = Data;
            if (data.Length < 2)
                return false;
            tag = data[0];
            int first = data[1];
            int start;
            long length;
            if (first <= 0x7f)
            {
                (start, length) = (2, first);
            }
            else if (first is >= 0x81 and <= 0x84)
            {
                int count = first & 0x7f;
                if (data.Length < 2 + count)
                    return false;
                length = 0;
                for (int i = 0; i < count; i++)
                    length = (length << 8) | data[2 + i];
                start = 2 + count;
            }
            else
            {
                return false;
            }
            if (length > data.Length - start)
                return false;
            int end = start + (int)length;
            content = data[start..end];
            whole = data[..end];
            Data = data[end..];
            return true;
        }

        public bool Skip() => Next(out _, out _, out _);

        public bool Expect(byte tag, out ReadOnlySpan<byte> content) => Next(out byte found, out content, out _) && found == tag;

        public bool Enter(byte tag, out ApkDer inner)
        {
            bool ok = Expect(tag, out var content);
            inner = new ApkDer(content);
            return ok;
        }

        /// <summary>
        /// The parts of an X.509 certificate that name its key: the serial number, the issuer and the
        /// SubjectPublicKeyInfo, each byte for byte as the certificate has it. Read by hand: a library
        /// would hand back its own encoding, and the rules compare the bytes.
        /// </summary>
        public static bool Certificate(ReadOnlySpan<byte> der, out ReadOnlySpan<byte> serial, out ReadOnlySpan<byte> issuer, out ReadOnlySpan<byte> key)
        {
            serial = issuer = key = default;
            var outer = new ApkDer(der);
            if (!outer.Enter(Sequence, out var certificate) || !outer.IsEmpty)
                return false;
            if (!certificate.Enter(Sequence, out var body))
                return false;
            if (body.PeekTag == 0xa0 && !body.Skip())
                return false; // the version
            return body.Expect(Integer, out serial)
                && body.Expect(Sequence, out _)             // the signature algorithm
                && body.Next(out _, out _, out issuer)
                && body.Expect(Sequence, out _)             // the validity
                && body.Skip()                              // the subject
                && body.Next(out _, out _, out key);
        }

        public static bool CertificateKey(ReadOnlySpan<byte> der, out ReadOnlySpan<byte> key) => Certificate(der, out _, out _, out key);

        private static ReadOnlySpan<byte> RsaOid => [0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 1, 1, 1];

        /// <summary>Whether a SubjectPublicKeyInfo holds an RSA key.</summary>
        public static bool IsRsaKey(ReadOnlySpan<byte> spki)
        {
            var outer = new ApkDer(spki);
            return outer.Enter(Sequence, out var info) && info.Enter(Sequence, out var algorithm)
                && algorithm.Expect(Oid, out var oid) && oid.SequenceEqual(RsaOid);
        }
    }
}
