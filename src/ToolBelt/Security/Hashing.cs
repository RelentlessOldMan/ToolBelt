// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ToolBelt.Security
{
    /// <summary>
    /// Cryptographic hashing over bytes, strings (UTF-8) and streams, returning raw bytes with hex/base64
    /// formatters. A string with an unpaired surrogate throws <see cref="ArgumentException"/> rather than hashing
    /// as U+FFFD. Uses the framework's audited SHA-2 primitives. <see cref="Md5"/> is included only for
    /// legacy non-cryptographic checksums and is clearly marked as such.
    /// </summary>
    public static class Hashing
    {
        public static byte[] Sha256(byte[] data) => Compute(SHA256.Create, data);
        public static byte[] Sha256(string text) => Sha256(Utf8(text));
        public static byte[] Sha256(Stream stream) => Compute(SHA256.Create, stream);

        public static byte[] Sha384(byte[] data) => Compute(SHA384.Create, data);
        public static byte[] Sha384(string text) => Sha384(Utf8(text));
        public static byte[] Sha384(Stream stream) => Compute(SHA384.Create, stream);

        public static byte[] Sha512(byte[] data) => Compute(SHA512.Create, data);
        public static byte[] Sha512(string text) => Sha512(Utf8(text));
        public static byte[] Sha512(Stream stream) => Compute(SHA512.Create, stream);

        /// <summary>MD5 — NOT cryptographically secure. Use only for legacy checksums / interop, never for security.</summary>
        public static byte[] Md5(byte[] data) => Compute(MD5.Create, data);

        /// <summary>SHA-256 of a file, streamed (any size).</summary>
        public static byte[] Sha256File(string path) { CheckPath(path); return HashFile(SHA256.Create(), path); }
        public static byte[] Sha512File(string path) { CheckPath(path); return HashFile(SHA512.Create(), path); }

        /// <summary>Lowercase hex SHA-256 of a file — the form <c>sha256sum</c> prints.</summary>
        public static string Sha256FileHex(string path) => ToHex(Sha256File(path));

        /// <summary>
        /// Hashes data that arrives in pieces (a socket, a capture loop, chunks you already have in memory) without
        /// buffering it: <c>using var h = Hashing.CreateIncremental(); h.Append(chunk); … h.GetHashAndReset()</c>.
        /// Null means SHA-256. A name that is empty (a default <see cref="HashAlgorithmName"/>) or not a hash the platform
        /// knows throws <see cref="ArgumentException"/> naming <paramref name="algorithm"/>.
        /// </summary>
        public static IncrementalHash CreateIncremental(HashAlgorithmName? algorithm = null)
        {
            var name = algorithm ?? HashAlgorithmName.SHA256;
            // A default name threw ArgumentNullException (ArgumentException with a bare resource key on .NET Framework)
            // naming hashAlgorithm, and an unknown one CryptographicException.
            if (string.IsNullOrEmpty(name.Name))
                throw new ArgumentException("The hash algorithm name is empty.", nameof(algorithm));
            try { return IncrementalHash.CreateHash(name); }
            // A hash the platform doesn't support (SHA3-256 on Windows before its SHA-3 support) threw
            // PlatformNotSupportedException on .NET 8, where .NET Framework threw this ArgumentException.
            catch (Exception ex) when (ex is CryptographicException || ex is PlatformNotSupportedException)
            {
                throw new ArgumentException("Unknown hash algorithm '" + name.Name + "'.", nameof(algorithm), ex);
            }
        }

        // Checked before the hash object is made (a null path left it undisposed). An empty, blank or malformed path
        // failed inside FileStream, with ParamName null on .NET Framework ("   ", "a|b") or an IOException on .NET.
        private static void CheckPath(string path)
        {
            if (path is null) throw new ArgumentNullException(nameof(path));
            if (path.Trim().Length == 0) throw new ArgumentException("The path is empty.", nameof(path));
            if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) throw new ArgumentException($"The path '{path}' contains a character not allowed in a path.", nameof(path));
        }

        private static byte[] HashFile(HashAlgorithm algorithm, string path)
        {
            using (algorithm)
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
                return algorithm.ComputeHash(fs);
        }

        /// <summary>Lowercase hex encoding of a hash.</summary>
        public static string ToHex(byte[] hash)
        {
            if (hash is null) throw new ArgumentNullException(nameof(hash));
            var sb = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        /// <summary>Base-64 encoding of a hash.</summary>
        public static string ToBase64(byte[] hash)
        {
            if (hash is null) throw new ArgumentNullException(nameof(hash));
            return Convert.ToBase64String(hash);
        }

        // The hash object is made after the argument check: made first, a null argument left it undisposed.
        private static byte[] Compute(Func<HashAlgorithm> create, byte[] data)
        {
            if (data is null) throw new ArgumentNullException(nameof(data));
            using (HashAlgorithm algorithm = create()) return algorithm.ComputeHash(data);
        }

        private static byte[] Compute(Func<HashAlgorithm> create, Stream stream)
        {
            if (stream is null) throw new ArgumentNullException(nameof(stream));
            using (HashAlgorithm algorithm = create()) return algorithm.ComputeHash(stream);
        }

        // Strict UTF-8: the default encoder turns a lone surrogate into U+FFFD, so different strings would give the
        // same bytes.
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private static byte[] Utf8(string text)
        {
            if (text is null) throw new ArgumentNullException(nameof(text));
            try { return StrictUtf8.GetBytes(text); }
            catch (EncoderFallbackException ex) { throw new ArgumentException("The text contains an unpaired surrogate.", nameof(text), ex); }
        }
    }
}
