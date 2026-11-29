using System;
using System.Globalization;

namespace VehicleComponents.Acoustics
{
    /// <summary>
    /// Byte-string helpers for the modem serial and on-air formats.
    /// Strings map byte-for-char both ways (0-255), so a binary payload survives a trip through string;
    /// the protocol text itself is ASCII.
    /// </summary>
    internal static class AsciiBytes
    {
        public static byte[] FromString(string text)
        {
            var bytes = new byte[text.Length];
            for(int i = 0; i < text.Length; i++) bytes[i] = (byte)text[i];
            return bytes;
        }

        public static string ToText(byte[] bytes)
        {
            var chars = new char[bytes.Length];
            for(int i = 0; i < bytes.Length; i++) chars[i] = (char)bytes[i];
            return new string(chars);
        }

        public static byte[] Concat(byte[] head, byte[] tail)
        {
            var all = new byte[head.Length + tail.Length];
            Buffer.BlockCopy(head, 0, all, 0, head.Length);
            Buffer.BlockCopy(tail, 0, all, head.Length, tail.Length);
            return all;
        }

        /// <summary>bytes[start..end), end defaulting to the end of the array.</summary>
        public static byte[] Slice(byte[] bytes, int start, int end = -1)
        {
            if(end < 0) end = bytes.Length;
            var part = new byte[end - start];
            Buffer.BlockCopy(bytes, start, part, 0, part.Length);
            return part;
        }

        /// <summary>The ASCII decimal number in bytes[offset..offset+count), or false if any byte is not a digit or it runs off the end.</summary>
        public static bool TryDigits(byte[] bytes, int offset, int count, out int value)
        {
            value = 0;
            if(offset + count > bytes.Length) return false;
            for(int i = offset; i < offset + count; i++)
            {
                if(bytes[i] < '0' || bytes[i] > '9') return false;
                value = value * 10 + (bytes[i] - '0');
            }
            return true;
        }

        /// <summary>A whole string of decimal digits, no sign or spaces, as strtoul would accept it for these commands.</summary>
        public static bool TryUnsigned(string text, out ulong value)
        {
            return ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        /// <summary>A whole string of hex digits, no prefix or sign.</summary>
        public static bool TryHex(string text, out ulong value)
        {
            return ulong.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }
    }
}
