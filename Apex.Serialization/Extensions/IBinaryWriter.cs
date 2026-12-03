using Apex.Serialization.Internal;
using System;

namespace Apex.Serialization.Extensions
{
    public interface IBinaryWriter
    {
        void Write(string input);
        void Write<T>(T value) where T : struct;

        void WriteObject<T>(T value);

        /// <summary>
        /// Writes <paramref name="values"/> as one copy of their memory and no length, so the reader has to learn the
        /// count some other way.  Padding is written as zeros and a struct with a declared size
        /// (<c>StructLayout.Size</c>) as it lies, as in an array that is written as one copy.  Unlike an array, every
        /// field is written, one marked <c>[NonSerialized]</c> included, and no custom serializer runs for
        /// <typeparamref name="T"/> or for a value inside it.  A <typeparamref name="T"/> that holds a pointer or a
        /// function pointer is refused with <see cref="NotSupportedException"/>.  A run has no framing, so several
        /// calls write the bytes one call over the same values would.  An implementation that inherits this member
        /// writes value by value through <see cref="Write{T}(T)"/>, so the bytes are that member's.
        /// </summary>
        void WriteValues<T>(ReadOnlySpan<T> values) where T : unmanaged
        {
            PointerCheck<T>.ThrowIfHoldsPointer();
            foreach (ref readonly var value in values)
            {
                Write(value);
            }
        }

        /// <summary>
        /// Writes <paramref name="bytes"/> as they are and no length, to be read back with
        /// <see cref="IBinaryReader.ReadBytes"/> in one call or several whose lengths add up to the same count.
        /// </summary>
        void WriteBytes(ReadOnlySpan<byte> bytes)
        {
            WriteValues(bytes);
        }
    }
}
