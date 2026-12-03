using System;
using System.IO;

namespace Apex.Serialization.Extensions
{
    public interface IBinaryReader
    {
        string? Read();
        T Read<T>() where T : struct;

        T ReadObject<T>();

        /// <summary>
        /// Fills <paramref name="values"/> with what <see cref="IBinaryWriter.WriteValues{T}"/> wrote for a span of the
        /// same length.  Throws <see cref="EndOfStreamException"/> when the data ends first, which can leave
        /// <paramref name="values"/> partly filled.
        /// </summary>
        void ReadValues<T>(Span<T> values) where T : unmanaged
        {
            for (var i = 0; i < values.Length; ++i)
            {
                values[i] = Read<T>();
            }
        }

        /// <summary>
        /// Fills <paramref name="bytes"/> with what <see cref="IBinaryWriter.WriteBytes"/> wrote for a span of the same
        /// length.  Throws <see cref="EndOfStreamException"/> when the data ends first, which can leave
        /// <paramref name="bytes"/> partly filled.
        /// </summary>
        void ReadBytes(Span<byte> bytes)
        {
            ReadValues(bytes);
        }
    }
}
