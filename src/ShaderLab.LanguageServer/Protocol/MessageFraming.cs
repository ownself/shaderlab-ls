using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ShaderLab.LanguageServer.Protocol
{
    /// <summary>Reads LSP headers without buffering past the current message.</summary>
    public static class MessageFraming
    {
        public const int MaximumHeaderBytes = 8192;
        public const int MaximumContentBytes = 16 * 1024 * 1024;

        public static async Task<byte[]?> ReadAsync(Stream input, CancellationToken cancellationToken)
        {
            using MemoryStream header = new MemoryStream();
            byte[] single = new byte[1];
            int matched = 0;
            byte[] terminator = { 13, 10, 13, 10 };
            while (matched < terminator.Length)
            {
                int read = await input.ReadAsync(single.AsMemory(), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    if (header.Length == 0)
                    {
                        return null;
                    }

                    throw new InvalidDataException("Unexpected EOF in message headers.");
                }

                byte value = single[0];
                if (value > 127)
                {
                    throw new InvalidDataException("Headers must be ASCII.");
                }

                header.WriteByte(value);
                if (header.Length > MaximumHeaderBytes)
                {
                    throw new InvalidDataException("Message headers exceed the size limit.");
                }

                matched = value == terminator[matched] ? matched + 1 : value == 13 ? 1 : 0;
            }

            string text = Encoding.ASCII.GetString(header.ToArray());
            string[] lines = text.Substring(0, text.Length - 4).Split(new[] { "\r\n" }, StringSplitOptions.None);
            int? length = null;
            foreach (string line in lines)
            {
                int colon = line.IndexOf(':');
                if (colon <= 0)
                {
                    throw new InvalidDataException("Malformed message header.");
                }

                if (string.Equals(line.Substring(0, colon), "Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    if (length.HasValue || !int.TryParse(line.Substring(colon + 1).Trim(), NumberStyles.None,
                        CultureInfo.InvariantCulture, out int parsed) || parsed > MaximumContentBytes)
                    {
                        throw new InvalidDataException("Invalid or duplicate Content-Length.");
                    }

                    length = parsed;
                }
            }

            if (!length.HasValue)
            {
                throw new InvalidDataException("Content-Length is required.");
            }

            byte[] body = new byte[length.Value];
            int offset = 0;
            while (offset < body.Length)
            {
                int read = await input.ReadAsync(body.AsMemory(offset), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new InvalidDataException("Unexpected EOF in message body.");
                }

                offset += read;
            }

            return body;
        }

        // Callers must serialize concurrent writes to the same output stream.
        public static async Task WriteAsync(Stream output, byte[] body, CancellationToken cancellationToken)
        {
            if (body.Length > MaximumContentBytes)
            {
                throw new InvalidDataException("Message body exceeds the size limit.");
            }

            byte[] header = Encoding.ASCII.GetBytes("Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n");
            await output.WriteAsync(header.AsMemory(), cancellationToken).ConfigureAwait(false);
            await output.WriteAsync(body.AsMemory(), cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
