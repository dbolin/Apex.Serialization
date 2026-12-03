using Apex.Serialization.Internal;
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
        /// Fills <paramref name="values"/> with the next values of a run <see cref="IBinaryWriter.WriteValues{T}"/>
        /// wrote, in one call or several whose lengths add up to its count.  When the data ends first, the
        /// serializer's own reader throws <see cref="EndOfStreamException"/> from this call, which can leave
        /// <paramref name="values"/> partly filled.  An implementation that inherits this member reads each value with
        /// <see cref="Read{T}()"/>, so it learns of the end of the data when and how that member reports it.  A
        /// <typeparamref name="T"/> that holds a pointer or a function pointer is refused with
        /// <see cref="NotSupportedException"/>.
        /// </summary>
        void ReadValues<T>(Span<T> values) where T : unmanaged
        {
            PointerCheck<T>.ThrowIfHoldsPointer();
            for (var i = 0; i < values.Length; ++i)
            {
                values[i] = Read<T>();
            }
        }

        /// <summary>
        /// Reads bytes <see cref="IBinaryWriter.WriteBytes"/> wrote and reports the end of the data as
        /// <see cref="ReadValues{T}"/> does.
        /// </summary>
        void ReadBytes(Span<byte> bytes)
        {
            ReadValues(bytes);
        }
    }
}
